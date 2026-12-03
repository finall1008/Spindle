package top.finall.spindle.data

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.random.Random

/**
 * 模拟 Emby：每次修改后按位置重新编号条目 ID；移动语义为「移除后插入到 newIndex」。
 * [lossRate] > 0 时模拟文件型歌单的竞态：写入先生效，下一次读取后又被「从文件重新载入」覆盖回去。
 */
private class FakeEmby(initial: List<String>, private val lossRate: Double = 0.0, seed: Int = 1) : PlaylistRemote {
    private val rnd = Random(seed)
    var items = initial.toMutableList()
    var calls = 0
    private var epoch = 0
    private var revertTo: List<String>? = null
    private var readsUntilRevert = 0
    private fun renumber(): List<PlaylistEntry> = items.mapIndexed { i, t -> PlaylistEntry("${epoch}_$i", t) }
    override suspend fun entries(playlistId: String): List<PlaylistEntry> {
        val snap = renumber()
        revertTo?.let { if (--readsUntilRevert <= 0) { items = it.toMutableList(); epoch++; revertTo = null } }
        return snap
    }
    override suspend fun pause(ms: Long) {}
    private fun indexOf(entryId: String): Int {
        val (e, i) = entryId.split('_')
        check(e.toInt() == epoch) { "stale entry id $entryId" }
        return i.toInt()
    }
    private fun write(block: () -> Unit) {
        calls++
        val before = items.toList()
        block(); epoch++
        if (rnd.nextDouble() < lossRate) { revertTo = before; readsUntilRevert = 1 }
    }
    override suspend fun add(playlistId: String, trackIds: List<String>) = write { items.addAll(trackIds) }
    override suspend fun remove(playlistId: String, entryIds: List<String>) = write {
        entryIds.map(::indexOf).sortedDescending().forEach { items.removeAt(it) }
    }
    override suspend fun move(playlistId: String, entryId: String, newIndex: Int) = write {
        val t = items.removeAt(indexOf(entryId)); items.add(newIndex, t)
    }
}

class PlaylistReconcileTest {
    @Test
    fun planMovesProducesTargetForRandomPermutations() {
        val rnd = Random(42)
        repeat(500) {
            val n = rnd.nextInt(0, 40)
            val cur = List(n) { "t${rnd.nextInt(0, 15)}" }
            val tgt = cur.shuffled(rnd)
            val moves = PlaylistReconcile.planMoves(cur, tgt)
            val sim = cur.toMutableList()
            moves.forEach { (f, t) -> val x = sim.removeAt(f); sim.add(t, x) }
            assertEquals(tgt, sim)
        }
    }

    @Test
    fun singleDragIsOneMove() {
        val cur = listOf("a", "b", "c", "d", "e")
        assertEquals(1, PlaylistReconcile.planMoves(cur, listOf("b", "c", "d", "e", "a")).size)
        assertEquals(1, PlaylistReconcile.planMoves(cur, listOf("a", "d", "b", "c", "e")).size)
    }

    /** 复现 2026-12-04 的事故：写入被 Emby 从文件重新载入覆盖。必须最终收敛到目标，不能留下重复。 */
    @Test
    fun lostWritesStillConverge() = runTest {
        repeat(200) { round ->
            val rnd = Random(round)
            val start = List(rnd.nextInt(0, 260)) { "t${rnd.nextInt(0, 400)}" }
            val desired = start.shuffled(rnd).drop(rnd.nextInt(0, 3)) + List(rnd.nextInt(0, 3)) { "n$it" }
            val fake = FakeEmby(start, lossRate = 0.3, seed = round)
            val result = runCatching { fake.reconcile("p", start, desired) }
            // 要么成功且服务器等于目标，要么明确失败（交给下一次同步）；绝不能「成功」却留着错误状态
            result.onSuccess { assertEquals(desired, fake.items); assertEquals(desired, it.map { e -> e.trackId }) }
            result.onFailure { e ->
                e as ReconcileException
                assertEquals(fake.items, e.server)
                // 下一次同步：以失败时的服务器状态为 base 重试
                val again = FakeEmby(fake.items)
                assertEquals(desired, again.reconcile("p", e.server, e.target).map { it.trackId })
            }
        }
    }

    @Test
    fun fullResortIsTwoWrites() = runTest {
        val start = List(225) { "t$it" }
        val desired = start.shuffled(Random(9))
        val fake = FakeEmby(start)
        fake.reconcile("p", start, desired)
        assertEquals(desired, fake.items)
        assertEquals(2, fake.calls)
    }

    @Test
    fun mergeKeepsRemoteAdditionsAndDeletions() {
        val base = listOf("a", "b", "c")
        val server = listOf("a", "c", "x")      // 远端删了 b，加了 x
        val desired = listOf("c", "b", "a", "y") // 本地重排并加了 y
        assertEquals(listOf("c", "a", "y", "x"), PlaylistReconcile.merge(base, server, desired))
    }

    @Test
    fun reconcileAgainstFakeServer() = runTest {
        val rnd = Random(7)
        repeat(200) {
            val n = rnd.nextInt(0, 60)
            val start = List(n) { "t${rnd.nextInt(0, 30)}" }
            val desired = start.shuffled(rnd).drop(rnd.nextInt(0, 3)) + List(rnd.nextInt(0, 3)) { "n$it" }
            val fake = FakeEmby(start)
            val result = fake.reconcile("p", start, desired)
            assertEquals(desired, fake.items)
            assertEquals(desired, result.map { it.trackId })
            assertTrue("too many calls: ${fake.calls}", fake.calls <= 6)
        }
    }
}
