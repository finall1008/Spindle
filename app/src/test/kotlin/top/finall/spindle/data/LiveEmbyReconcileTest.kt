package top.finall.spindle.data

import kotlinx.coroutines.runBlocking
import okhttp3.OkHttpClient
import org.junit.Assert.assertEquals
import org.junit.Assume.assumeTrue
import org.junit.Test
import kotlin.random.Random

/**
 * 对真实 Emby 的文件型歌单做重排压测。默认跳过；需要设置：
 * SPINDLE_LIVE_SERVER / SPINDLE_LIVE_USER / SPINDLE_LIVE_PASSWORD / SPINDLE_LIVE_PLAYLIST（一个可随意改动的空歌单）
 * / SPINDLE_LIVE_SOURCE（取曲目用的歌单，只读）。结束时把测试歌单清空。
 */
class LiveEmbyReconcileTest {
    @Test
    fun resortFileBackedPlaylist() = runBlocking {
        assumeTrue("live test disabled", System.getenv("SPINDLE_LIVE_SERVER") != null)
        fun env(k: String): String = System.getenv(k) ?: error("missing $k")
        val server = env("SPINDLE_LIVE_SERVER")
        val client = EmbyClient(OkHttpClient(), "spindle-live-test", "live-test", "test")
        client.session = client.login(server, env("SPINDLE_LIVE_USER"), env("SPINDLE_LIVE_PASSWORD"))
        val pid = env("SPINDLE_LIVE_PLAYLIST")
        val source = client.fetchPlaylistEntries(env("SPINDLE_LIVE_SOURCE")).map { it.trackId }
        val remote = object : PlaylistRemote {
            override suspend fun entries(playlistId: String) = client.fetchPlaylistEntries(playlistId)
            override suspend fun add(playlistId: String, trackIds: List<String>) = client.addToPlaylist(playlistId, trackIds)
            override suspend fun remove(playlistId: String, entryIds: List<String>) = client.removeFromPlaylist(playlistId, entryIds)
            override suspend fun move(playlistId: String, entryId: String, newIndex: Int) = client.movePlaylistEntry(playlistId, entryId, newIndex)
        }
        check(remote.entries(pid).isEmpty()) { "测试歌单必须为空" }
        try {
            var current = emptyList<String>()
            val rnd = Random(20261204)
            val plans = listOf("填充" to source) +
                List(6) { i -> "全量重排 #${i + 1}" to source.shuffled(rnd) } +
                listOf("拖动一首" to null)
            for ((name, planned) in plans) {
                val desired = planned ?: current.toMutableList().apply { add(10, removeAt(200)) }
                val t0 = System.currentTimeMillis()
                val result = remote.reconcile(pid, current, desired)
                val ms = System.currentTimeMillis() - t0
                assertEquals(desired, result.map { it.trackId })
                Thread.sleep(1500)
                assertEquals("$name 之后服务器状态被改回", desired, remote.entries(pid).map { it.trackId })
                println("LIVE $name: ${desired.size} 首, ${ms} ms")
                current = desired
            }
        } finally {
            val left = remote.entries(pid)
            if (left.isNotEmpty()) remote.reconcile(pid, left.map { it.trackId }, emptyList())
            Thread.sleep(1500)
            println("LIVE 清理后: ${remote.entries(pid).size} 首")
        }
    }
}
