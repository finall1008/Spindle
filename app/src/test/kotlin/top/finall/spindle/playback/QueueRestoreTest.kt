package top.finall.spindle.playback

import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.lang.reflect.Proxy

class QueueRestoreTest {

    private class FakePlayerState {
        val items = mutableListOf<MediaItem>()
        var currentIndex = 0
        var positionMs = 0L
        var shuffle = false
        var repeat = Player.REPEAT_MODE_OFF
        var moveCalls = 0

        @Suppress("UNCHECKED_CAST")
        fun asPlayer(): Player = Proxy.newProxyInstance(
            Player::class.java.classLoader,
            arrayOf(Player::class.java),
        ) { _, method, args ->
            when (method.name) {
                "setMediaItems" -> {
                    val list = args[0] as List<MediaItem>
                    items.clear()
                    items.addAll(list)
                    when (args.size) {
                        3 -> {
                            currentIndex = args[1] as Int
                            positionMs = args[2] as Long
                        }
                        else -> {
                            currentIndex = 0
                            positionMs = 0L
                        }
                    }
                    null
                }
                "setMediaItem" -> {
                    items.clear()
                    items.add(args[0] as MediaItem)
                    currentIndex = 0
                    positionMs = if (args.size == 2 && args[1] is Long) args[1] as Long else 0L
                    null
                }
                "moveMediaItem" -> {
                    moveCalls++
                    val from = args[0] as Int
                    val to = args[1] as Int
                    val item = items.removeAt(from)
                    items.add(to, item)
                    currentIndex = when {
                        currentIndex == from -> to
                        from < currentIndex && to >= currentIndex -> currentIndex - 1
                        from > currentIndex && to <= currentIndex -> currentIndex + 1
                        else -> currentIndex
                    }
                    null
                }
                "getMediaItemCount" -> items.size
                "getMediaItemAt" -> items[args[0] as Int]
                "getCurrentMediaItemIndex" -> currentIndex
                "getCurrentMediaItem" -> items.getOrNull(currentIndex)
                "getShuffleModeEnabled" -> shuffle
                "setShuffleModeEnabled" -> {
                    shuffle = args[0] as Boolean
                    null
                }
                "getRepeatMode" -> repeat
                "setRepeatMode" -> {
                    repeat = args[0] as Int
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
    }

    private fun item(id: String): MediaItem = MediaItem.Builder().setMediaId(id).build()

    @Test
    fun resolveSavedQueueIndexKeepsExactTrackWhenEarlierItemsDropped() {
        val saved = listOf("a|1", "b|2", "c|3", "d|4", "e|5")
        val resolved = listOf("a|1", "d|4", "e|5")

        val (idx, matched) = resolveSavedQueueIndex(saved, savedIndex = 3, resolvedIds = resolved)
        assertEquals(1, idx)
        assertTrue(matched)
    }

    @Test
    fun resolveSavedQueueIndexFallsBackWithoutMatchingWhenCurrentDropped() {
        val saved = listOf("a|1", "b|2", "c|3")
        val resolved = listOf("a|1")

        val (idx, matched) = resolveSavedQueueIndex(saved, savedIndex = 2, resolvedIds = resolved)
        assertEquals(0, idx)
        assertFalse(matched)
    }

    @Test
    fun prepareResumptionRestoresShuffleOriginalAndRepeatWithoutReshuffling() {
        val state = FakePlayerState()
        val qp = QueuePlayer(state.asPlayer())
        val shuffled = List(200) { item("t$it|s$it") }
        val original = List(200) { "t${199 - it}|s${199 - it}" }

        qp.prepareResumption(shuffle = true, original = original, repeat = Player.REPEAT_MODE_ALL)
        qp.setMediaItems(shuffled.toMutableList(), startIndex = 12, startPositionMs = 45_000L)

        assertEquals(200, state.items.size)
        assertEquals(shuffled.map { it.mediaId }, state.items.map { it.mediaId })
        assertEquals(12, state.currentIndex)
        assertEquals(45_000L, state.positionMs)
        assertTrue(state.shuffle)
        assertEquals(Player.REPEAT_MODE_ALL, state.repeat)
        assertEquals(original, qp.originalOrder)
        assertEquals(0, state.moveCalls)
    }

    @Test
    fun prepareResumptionIsConsumedOnceAndDoesNotAffectSubsequentPlay() {
        val state = FakePlayerState()
        val qp = QueuePlayer(state.asPlayer())
        val first = List(5) { item("a$it|1") }
        val second = List(5) { item("b$it|2") }

        qp.prepareResumption(shuffle = true, original = first.map { it.mediaId }, repeat = Player.REPEAT_MODE_ONE)
        qp.setMediaItems(first.toMutableList(), startIndex = 2, startPositionMs = 1_000L)

        // 下一次普通 setMediaItems 应按正常逻辑清空旧 originalOrder 并重新打乱
        qp.setMediaItems(second.toMutableList(), startIndex = 3, startPositionMs = 0L)

        assertEquals(5, state.items.size)
        assertEquals(second.map { it.mediaId }, qp.originalOrder)
        assertEquals("b3|2", state.items[0].mediaId)
        assertEquals(0, state.currentIndex)
    }

    @Test
    fun setMediaItemClearsUnusedPendingResumption() {
        val state = FakePlayerState()
        val qp = QueuePlayer(state.asPlayer())

        qp.prepareResumption(shuffle = true, original = listOf("old|1"), repeat = Player.REPEAT_MODE_ALL)
        qp.setMediaItem(item("single|1"))

        assertFalse(state.shuffle)
        assertNull(qp.originalOrder)
        assertEquals(Player.REPEAT_MODE_OFF, state.repeat)
    }
}
