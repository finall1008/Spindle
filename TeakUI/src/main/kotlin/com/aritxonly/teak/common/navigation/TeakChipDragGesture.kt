package com.aritxonly.teak.common.navigation

import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import kotlinx.coroutines.launch
import kotlinx.coroutines.coroutineScope
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.util.VelocityTracker
import kotlin.math.abs
import kotlin.math.sign

internal fun Modifier.elasticChipDrag(
    motion: TeakElasticChipMotion,
    scrollState: ScrollState,
    viewportWidth: Float,
    density: Float,
    onCommit: (Any) -> Unit,
): Modifier = pointerInput(motion, scrollState, viewportWidth, density) {
    val slop = viewConfiguration.touchSlop
    coroutineScope {
    awaitEachGesture {
        val down = awaitFirstDown(requireUnconsumed = false)
        val velocity = VelocityTracker()
        velocity.addPosition(down.uptimeMillis, down.position)
        var captured = false
        var viewportX = down.position.x - scrollState.value
        var autoScroll: kotlinx.coroutines.Job? = null
        try {
            while (true) {
                val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                viewportX = change.position.x - scrollState.value
                val delta = change.position - down.position
                if (!change.pressed) {
                    if (captured) {
                        change.consume()
                        velocity.addPosition(change.uptimeMillis, change.position)
                        motion.dragBy(delta.x.pastTouchSlop(slop))
                        motion.finishDrag(velocity.calculateVelocity().x)?.let(onCommit)
                    }
                    break
                }
                if (change.isConsumed) break
                if (!captured) {
                    if (abs(delta.y) > slop && abs(delta.y) > abs(delta.x)) break
                    if (abs(delta.x) <= slop) continue
                    // 未抓住当前或相邻胶囊时，把手势留给横向滚动容器。
                    if (!motion.tryStartDrag(down.position.x, delta.x)) break
                    captured = true
                    autoScroll = launch {
                        var previous = withFrameNanos { it }
                        while (true) {
                            val now = withFrameNanos { it }
                            val dt = ((now - previous) / 1_000_000_000f).coerceIn(0f, 0.05f)
                            previous = now
                            val edge = (48f * density).coerceAtMost(viewportWidth / 3f)
                            val intensity = when {
                                viewportX < edge -> -((edge - viewportX) / edge).coerceIn(0f, 1f)
                                viewportX > viewportWidth - edge -> ((viewportX - (viewportWidth - edge)) / edge).coerceIn(0f, 1f)
                                else -> 0f
                            }
                            if (intensity != 0f) {
                                scrollState.scrollBy(intensity * 600f * density * dt)
                                motion.dragBy((viewportX + scrollState.value - down.position.x).pastTouchSlop(slop))
                            }
                        }
                    }
                }
                velocity.addPosition(change.uptimeMillis, change.position)
                motion.dragBy(delta.x.pastTouchSlop(slop))
                change.consume()
            }
        } finally {
            autoScroll?.cancel()
            if (captured && motion.dragging) motion.cancelDrag()
        }
    }
    }
}

private fun Float.pastTouchSlop(slop: Float): Float = (abs(this) - slop).coerceAtLeast(0f) * sign
