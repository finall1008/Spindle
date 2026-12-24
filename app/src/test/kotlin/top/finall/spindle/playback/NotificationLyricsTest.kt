package top.finall.spindle.playback

import androidx.media3.common.MediaMetadata
import androidx.media3.common.Player
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import top.finall.spindle.data.LyricLine
import java.lang.reflect.Proxy

class NotificationLyricsTest {

    private class FakeMetadataPlayer {
        var metadata: MediaMetadata = MediaMetadata.EMPTY
        val listeners = mutableListOf<Player.Listener>()

        @Suppress("UNCHECKED_CAST")
        fun asPlayer(): Player = Proxy.newProxyInstance(
            Player::class.java.classLoader,
            arrayOf(Player::class.java),
        ) { _, method, args ->
            when (method.name) {
                "getMediaMetadata" -> metadata
                "addListener" -> {
                    listeners.add(args[0] as Player.Listener)
                    null
                }
                "removeListener" -> {
                    listeners.remove(args[0] as Player.Listener)
                    null
                }
                else -> when (method.returnType) {
                    java.lang.Boolean.TYPE -> false
                    java.lang.Integer.TYPE -> 0
                    java.lang.Long.TYPE -> 0L
                    java.lang.Float.TYPE -> 0f
                    java.lang.Double.TYPE -> 0.0
                    else -> null
                }
            }
        } as Player

        fun emitMetadata(next: MediaMetadata) {
            metadata = next
            listeners.toList().forEach { it.onMediaMetadataChanged(next) }
        }

        fun emitPlaybackState(state: Int, playing: Boolean) {
            listeners.toList().forEach {
                it.onPlaybackStateChanged(state)
                it.onIsPlayingChanged(playing)
            }
        }
    }

    @Test
    fun buildCuesIgnoresUntimedAndBlankOnlyLyrics() {
        assertTrue(NotificationLyrics.buildCues(emptyList()).isEmpty())
        assertTrue(
            NotificationLyrics.buildCues(
                listOf(LyricLine(null, "纯文本第一行"), LyricLine(null, "纯文本第二行")),
            ).isEmpty(),
        )
        assertTrue(
            NotificationLyrics.buildCues(
                listOf(LyricLine(1_000L, "   "), LyricLine(2_000L, "")),
            ).isEmpty(),
        )
    }

    @Test
    fun buildCuesSortsDeduplicatesBilingualAndKeepsInterludeClears() {
        val cues = NotificationLyrics.buildCues(
            listOf(
                LyricLine(12_000L, "Second line"),
                LyricLine(5_000L, "First original"),
                LyricLine(5_000L, "第一句翻译"),
                LyricLine(9_000L, "   "),
            ),
        )
        assertEquals(
            listOf(
                LyricCue(5_000L, "First original"),
                LyricCue(9_000L, null),
                LyricCue(12_000L, "Second line"),
            ),
            cues,
        )
    }

    @Test
    fun evaluateHandlesIntroLeadInterludeSpeedAndEnd() {
        val cues = listOf(
            LyricCue(5_000L, "Line 1"),
            LyricCue(8_000L, null),
            LyricCue(12_000L, "Line 2"),
        )

        // 前奏阶段回退原标题，并把单次等待上限控制在 2000ms
        val intro = NotificationLyrics.evaluate(cues, positionMs = 0L, speed = 1f)
        assertNull(intro.text)
        assertEquals(2_000L, intro.nextDelayMs)

        // 提前 150ms 触发第一句歌词
        val justBeforeFirst = NotificationLyrics.evaluate(cues, positionMs = 4_850L, speed = 1f)
        assertEquals("Line 1", justBeforeFirst.text)
        assertEquals(2_000L, justBeforeFirst.nextDelayMs)

        // 2 倍速下，距下一句还有 1000ms 媒体时间时，真实等待约 500ms
        val fast = NotificationLyrics.evaluate(cues, positionMs = 6_850L, speed = 2f)
        assertEquals("Line 1", fast.text)
        assertEquals(500L, fast.nextDelayMs)

        // 间奏空行回退原标题
        val interlude = NotificationLyrics.evaluate(cues, positionMs = 8_000L, speed = 1f)
        assertNull(interlude.text)
        assertEquals(2_000L, interlude.nextDelayMs)

        // 最后一句之后不再继续轮询
        val last = NotificationLyrics.evaluate(cues, positionMs = 12_000L, speed = 1f)
        assertEquals("Line 2", last.text)
        assertNull(last.nextDelayMs)
    }

    @Test
    fun queuePlayerOverridesTitleNotifiesListenersAndRestoresOriginal() {
        val fake = FakeMetadataPlayer()
        val base = MediaMetadata.Builder()
            .setTitle("Song Title")
            .setArtist("Artist Name")
            .setAlbumTitle("Album Name")
            .build()
        fake.metadata = base

        val qp = QueuePlayer(fake.asPlayer())
        val metadataUpdates = mutableListOf<MediaMetadata>()
        var eventsCallbackCount = 0
        var lastPlaybackState = -1
        var lastIsPlaying = false
        val listener = object : Player.Listener {
            override fun onMediaMetadataChanged(mediaMetadata: MediaMetadata) {
                metadataUpdates.add(mediaMetadata)
            }

            override fun onPlaybackStateChanged(playbackState: Int) {
                lastPlaybackState = playbackState
            }

            override fun onIsPlayingChanged(isPlaying: Boolean) {
                lastIsPlaying = isPlaying
            }

            override fun onEvents(player: Player, events: Player.Events) {
                // JVM 单测中 android.util.SparseBooleanArray 为默认桩实现，这里核对回调触发次数与来源播放器
                assertEquals(qp, player)
                eventsCallbackCount++
            }
        }
        qp.addListener(listener)

        fake.emitPlaybackState(Player.STATE_READY, playing = true)
        assertEquals(Player.STATE_READY, lastPlaybackState)
        assertTrue(lastIsPlaying)

        qp.setLyricTitle("这一句是歌词")
        assertEquals("这一句是歌词", qp.mediaMetadata.title)
        assertEquals("这一句是歌词", qp.mediaMetadata.displayTitle)
        assertEquals("Artist Name", qp.mediaMetadata.artist)
        assertEquals("Album Name", qp.mediaMetadata.albumTitle)
        assertEquals(1, metadataUpdates.size)
        assertEquals(1, eventsCallbackCount)

        // 相同歌词不重复通知
        qp.setLyricTitle("  这一句是歌词  ")
        assertEquals(1, metadataUpdates.size)
        assertEquals(1, eventsCallbackCount)

        // 底层播放器更新元数据时，保持当前歌词标题不被冲掉
        val refreshed = base.buildUpon().setArtist("Updated Artist").build()
        fake.emitMetadata(refreshed)
        assertEquals(2, metadataUpdates.size)
        assertEquals("这一句是歌词", metadataUpdates.last().title)
        assertEquals("这一句是歌词", metadataUpdates.last().displayTitle)
        assertEquals("Updated Artist", metadataUpdates.last().artist)

        // 清空歌词后恢复原始歌曲标题
        qp.setLyricTitle(null)
        assertEquals("Song Title", qp.mediaMetadata.title)
        assertNull(qp.mediaMetadata.displayTitle)
        assertEquals(3, metadataUpdates.size)
        assertEquals(2, eventsCallbackCount)

        // 移除监听后不再收到通知
        qp.removeListener(listener)
        qp.setLyricTitle("下一句")
        assertEquals(3, metadataUpdates.size)
        assertEquals(2, eventsCallbackCount)
    }
}
