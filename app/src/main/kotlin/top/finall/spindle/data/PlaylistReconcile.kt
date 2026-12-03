package top.finall.spindle.data

/**
 * 播放列表的「目标序列对账」。
 *
 * Emby 每次改动播放列表后会按位置重新编号条目 ID，所以本地不保存条目 ID 级别的操作，
 * 只保存「编辑开始时的服务器序列 base」和「期望序列 desired」（均为曲目 ID）。
 * 写回时读取服务器当前序列，先三方合并，再用最少的接口调用把服务器改成目标序列。
 */
object PlaylistReconcile {

    /**
     * 三方合并：本地期望为主；服务器在 base 之后新增的曲目追加到末尾，服务器上删掉的曲目从期望中去掉。
     */
    fun merge(base: List<String>, server: List<String>, desired: List<String>): List<String> {
        if (server == base) return desired
        val baseCount = base.groupingBy { it }.eachCount()
        val serverCount = server.groupingBy { it }.eachCount()
        val result = desired.toMutableList()
        // 服务器删掉的（base 有、server 少了的数量）
        for ((id, n) in baseCount) {
            var removed = n - (serverCount[id] ?: 0)
            while (removed > 0) {
                val idx = result.lastIndexOf(id)
                if (idx < 0) break
                result.removeAt(idx); removed--
            }
        }
        // 服务器新加的（server 比 base 多出来的数量）
        for ((id, n) in serverCount) {
            repeat(n - (baseCount[id] ?: 0)) { result.add(id) }
        }
        return result
    }

    /** 多重集差：a 中去掉 b 的元素（按数量），返回 a 中被保留下来的「多余」元素的下标。 */
    fun surplusIndices(a: List<String>, b: List<String>): List<Int> {
        val need = b.groupingBy { it }.eachCount().toMutableMap()
        val surplus = mutableListOf<Int>()
        a.forEachIndexed { i, id ->
            val left = need[id] ?: 0
            if (left > 0) need[id] = left - 1 else surplus += i
        }
        return surplus
    }

    fun missing(a: List<String>, b: List<String>): List<String> {
        // b 中有而 a 中没有（按数量）
        val have = a.groupingBy { it }.eachCount().toMutableMap()
        val out = mutableListOf<String>()
        b.forEach { id ->
            val left = have[id] ?: 0
            if (left > 0) have[id] = left - 1 else out += id
        }
        return out
    }

    /**
     * 同一多重集的两个序列之间，按「移除后插入到 newIndex」语义求最少移动步骤。
     * 返回 (fromIndex, toIndex) 列表，按顺序在当前列表上执行即可得到 target。
     */
    fun planMoves(current: List<String>, target: List<String>): List<Pair<Int, Int>> {
        require(current.size == target.size)
        // 给重复元素编号，使每个元素唯一：第 k 次出现的 id 记为 id#k
        fun tag(list: List<String>): List<String> {
            val seen = HashMap<String, Int>()
            return list.map { val k = seen.merge(it, 1, Int::plus)!!; "$it#$k" }
        }
        val cur = tag(current).toMutableList()
        val tgt = tag(target)
        val targetPos = tgt.withIndex().associate { it.value to it.index }
        // current 中各元素的目标位置序列，求其最长递增子序列：这些元素不动
        val seq = cur.map { targetPos.getValue(it) }
        val keep = lisMembers(seq).map { cur[it] }.toHashSet()
        val moves = mutableListOf<Pair<Int, Int>>()
        for (i in tgt.indices) {
            val item = tgt[i]
            if (item in keep) continue
            val from = cur.indexOf(item)
            cur.removeAt(from)
            val to = if (i == 0) 0 else cur.indexOf(tgt[i - 1]) + 1
            cur.add(to, item)
            if (from != to) moves += from to to
            keep += item
        }
        check(cur == tgt)
        return moves
    }

    /** 最长递增子序列的成员下标。 */
    private fun lisMembers(seq: List<Int>): List<Int> {
        if (seq.isEmpty()) return emptyList()
        val tailsIdx = IntArray(seq.size)
        val prev = IntArray(seq.size) { -1 }
        var len = 0
        for (i in seq.indices) {
            var lo = 0; var hi = len
            while (lo < hi) {
                val mid = (lo + hi) ushr 1
                if (seq[tailsIdx[mid]] < seq[i]) lo = mid + 1 else hi = mid
            }
            if (lo > 0) prev[i] = tailsIdx[lo - 1]
            tailsIdx[lo] = i
            if (lo == len) len++
        }
        val out = ArrayList<Int>(len)
        var k = tailsIdx[len - 1]
        while (k >= 0) { out += k; k = prev[k] }
        return out.reversed()
    }

    /** 移动步数不超过该值时逐条移动，否则「追加新序列 + 删除旧条目」整体重建（两次写入）。 */
    const val MaxIncrementalMoves = 3

    /** 单次追加的曲目数：一次请求写完，尽量减少写入次数；URL 约 6 KB。 */
    const val AddChunk = 1000

    /** 判断状态稳定的读取间隔。Emby 写文件后的二次载入约在 200~300 ms 内发生。 */
    const val SettleMs = 400L

    /** 最多几轮「写入—读回」。正常重排 2 轮，单首拖动 1 轮。 */
    const val MaxRounds = 10
}

/** 对账执行时用到的最小服务器接口，便于单测替身。 */
interface PlaylistRemote {
    suspend fun entries(playlistId: String): List<PlaylistEntry>
    suspend fun add(playlistId: String, trackIds: List<String>)
    suspend fun remove(playlistId: String, entryIds: List<String>)
    suspend fun move(playlistId: String, entryId: String, newIndex: Int)
    suspend fun pause(ms: Long) = kotlinx.coroutines.delay(ms)
}

/**
 * 对账没能收敛。[server] 是此刻服务器上的曲目，[target] 是要达到的顺序：
 * 调用方应把待写回状态改成 base = server、desired = target，
 * 下一次对账就不会把这次写了一半的内容误判成「服务器上新加的歌」。
 */
class ReconcileException(val server: List<String>, val target: List<String>) :
    java.io.IOException("服务器上的歌单与预期不一致（${server.size} 首，应为 ${target.size} 首），已保留修改稍后重试")

private fun List<PlaylistEntry>.ids() = map { it.trackId }
private fun sameMultiset(a: List<String>, b: List<String>) = a.size == b.size && a.sorted() == b.sorted()

/**
 * 写入后读到「稳定」的服务器状态：连续两次读取结果相同才算数。
 *
 * 文件型（m3u8）歌单每次写入 Emby 都会重写文件，随后可能再从文件重新载入一次；
 * 紧接着的下一次写入会在这个窗口里被覆盖丢失（2026-12-04 散听事故的根因）。
 * 所以每次写入之后都等状态稳定，再决定下一步。
 */
private suspend fun PlaylistRemote.settled(playlistId: String): List<PlaylistEntry> {
    var prev = entries(playlistId)
    repeat(12) {
        pause(PlaylistReconcile.SettleMs)
        val cur = entries(playlistId)
        if (cur.ids() == prev.ids()) return cur
        prev = cur
    }
    return prev
}

/**
 * 把服务器上的播放列表改成 [desired]，返回服务器最终条目（保证等于目标）。
 *
 * 每一步只做一次写入，写完等状态稳定后重新读取、重新判断，所以写入被服务器吞掉也能继续收敛；
 * 多轮仍对不上就抛出 [ReconcileException]，调用方保留待写回状态，不会悄悄放弃。
 *
 * 重排：移动步数少（拖动一首）时逐条移动；多时「先整份追加目标顺序、再一次删掉旧条目」，
 * 总共两次写入，几百首也只要一两秒，且任何时刻服务器上都不会少歌。
 */
suspend fun PlaylistRemote.reconcile(
    playlistId: String,
    base: List<String>,
    desired: List<String>,
    onProgress: (String) -> Unit = {},
): List<PlaylistEntry> {
    var entries = entries(playlistId)
    val target = PlaylistReconcile.merge(base, entries.ids(), desired)
    val n = target.size

    repeat(PlaylistReconcile.MaxRounds) {
        val cur = entries.ids()
        if (cur == target) return entries
        when {
            // 重建已追加完：旧条目 + 完整目标 → 一次删掉前面的旧条目
            cur.size == 2 * n && cur.drop(n) == target && sameMultiset(cur.take(n), target) -> {
                onProgress("整理中")
                remove(playlistId, entries.take(n).map { it.entryId })
            }
            // 只是顺序不同
            sameMultiset(cur, target) -> {
                val moves = PlaylistReconcile.planMoves(cur, target)
                if (moves.size <= PlaylistReconcile.MaxIncrementalMoves) {
                    val (from, to) = moves.first()
                    onProgress("调整顺序")
                    move(playlistId, entries[from].entryId, to)
                } else {
                    onProgress("重排 $n 首")
                    // 超长歌单分批追加，批与批之间等状态稳定，避免连续写入被覆盖
                    target.chunked(PlaylistReconcile.AddChunk).forEachIndexed { i, chunk ->
                        if (i > 0) settled(playlistId)
                        add(playlistId, chunk)
                    }
                }
            }
            else -> {
                val surplus = PlaylistReconcile.surplusIndices(cur, target)
                if (surplus.isNotEmpty()) {
                    onProgress("移除 ${surplus.size} 首")
                    remove(playlistId, surplus.map { entries[it].entryId })
                } else {
                    val missing = PlaylistReconcile.missing(cur, target)
                    onProgress("添加 ${missing.size} 首")
                    missing.chunked(PlaylistReconcile.AddChunk).forEachIndexed { i, chunk ->
                        if (i > 0) settled(playlistId)
                        add(playlistId, chunk)
                    }
                }
            }
        }
        entries = settled(playlistId)
    }
    if (entries.ids() == target) return entries
    throw ReconcileException(entries.ids(), target)
}
