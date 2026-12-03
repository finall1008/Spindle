package com.aritxonly.teak.common.navigation

import androidx.compose.runtime.MonotonicFrameClock
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.yield
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class TeakElasticChipMotionTest {
    @Test fun dragCanCrossEveryStop() = runBlocking {
        val motion = TeakElasticChipMotion(this)
        val stops = (0..4).map { TeakChipStop(it, it * 120f, 100f) }
        motion.sync(stops, 0, dpPx = 1f, enabled = false)
        assertTrue(motion.tryStartDrag(50f, 1f))
        motion.dragBy(480f)
        assertEquals(4, motion.finishDrag(0f))
        motion.sync(stops, 4, dpPx = 1f, enabled = false)
        assertTrue(motion.tryStartDrag(530f, -1f))
        motion.dragBy(-480f)
        assertEquals(0, motion.finishDrag(0f))
    }

    @Test fun longTravelIncreasesTheElasticResponseWithoutUnboundedGrowth() {
        assertEquals(1f, chipTravelAmplitude(100f, 100f), 0.001f)
        assertTrue(chipTravelAmplitude(400f, 100f) > chipTravelAmplitude(200f, 100f))
        assertEquals(2.35f, chipTravelAmplitude(900f, 100f), 0.001f)
    }

    @Test fun pulledEdgeKeepsIndicatorAndCapsuleBoundsTogether() = runBlocking {
        val frames = Channel<Long>(Channel.UNLIMITED)
        val clock = object : MonotonicFrameClock {
            override suspend fun <R> withFrameNanos(onFrame: (Long) -> R): R = onFrame(frames.receive())
        }
        val scope = CoroutineScope(coroutineContext + clock + SupervisorJob())
        val motion = TeakElasticChipMotion(scope)
        try {
            motion.sync(listOf(TeakChipStop(0, 0f, 100f), TeakChipStop(1, 120f, 100f)), 0, 1f, true)
            assertTrue(motion.tryStartDrag(45f, -1f))
            motion.dragBy(-35f)
            repeat(8) { count ->
                frames.send(count * 16_666_667L)
                yield()
            }
            val capsule = motion.deformation(0)
            assertTrue(capsule.stretch > 0f)
            assertEquals(100f * (1f + capsule.stretch), motion.indicatorWidth, 0.001f)
            assertEquals(50f + capsule.translationPx - motion.indicatorWidth / 2f, motion.indicatorLeft, 0.001f)
        } finally {
            scope.cancel()
        }
    }

    @Test fun followsDragAndKeepsBothLabelSpringsUntilTheySettle() = runBlocking {
        val frames = Channel<Long>(Channel.UNLIMITED)
        val clock = object : MonotonicFrameClock {
            override suspend fun <R> withFrameNanos(onFrame: (Long) -> R): R = onFrame(frames.receive())
        }
        val scope = CoroutineScope(coroutineContext + clock + SupervisorJob())
        var frame = 0L
        suspend fun tick() {
            frames.send(++frame * 16_666_667L)
            yield()
        }
        val chips = listOf(TeakChipStop("old", 0f, 100f), TeakChipStop("new", 126f, 100f))
        val motion = TeakElasticChipMotion(scope)
        try {
            motion.sync(chips, "old", dpPx = 2f, enabled = true)
            assertTrue(motion.tryStartDrag(pointerX = 55f, direction = 1f))
            motion.dragBy(45f)
            assertEquals(45f, motion.indicatorLeft, 0.001f)
            repeat(10) { tick() }
            val stretchedOld = motion.deformation("old")
            assertTrue(stretchedOld.translationPx > 0f && stretchedOld.stretch > 0f)

            motion.dragBy(118f)
            assertEquals(stretchedOld, motion.deformation("old"))
            tick()
            assertTrue(motion.deformation("old").translationPx > 0f)
            repeat(5) { tick() }
            assertTrue(motion.deformation("new").stretch > 0f)
            assertEquals("new", motion.finishDrag(0f))
            motion.sync(chips, "new", dpPx = 2f, enabled = true)
            assertEquals(118f, motion.indicatorLeft, 0.001f)

            var furthest = motion.indicatorLeft
            var rebound = motion.deformation("new").translationPx
            repeat(120) {
                tick()
                furthest = maxOf(furthest, motion.indicatorLeft)
                rebound = minOf(rebound, motion.deformation("new").translationPx)
            }
            assertTrue(furthest in 126f..132f)
            assertTrue(rebound < 0f)
            assertEquals(126f, motion.indicatorLeft, 0.001f)
            assertEquals(TeakChipDeformation(), motion.deformation("old"))
            assertEquals(TeakChipDeformation(), motion.deformation("new"))
        } finally {
            scope.cancel()
        }
    }
}
