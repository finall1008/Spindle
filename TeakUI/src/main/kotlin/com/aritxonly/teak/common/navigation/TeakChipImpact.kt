package com.aritxonly.teak.common.navigation

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sign
import kotlin.math.ceil

internal data class TeakChipStop(val key: Any, val left: Float, val width: Float) {
    val center: Float get() = left + width / 2f
    val right: Float get() = left + width
}

internal data class TeakChipDeformation(val translationPx: Float = 0f, val stretch: Float = 0f)

/** 指示器和各标签都使用行内坐标，标签弹簧在指示器脱离后独立归位。 */
internal class TeakElasticChipMotion(private val scope: CoroutineScope) {
    private class Body {
        var shift by mutableFloatStateOf(0f)
        var stretch by mutableFloatStateOf(0f)
        var shiftVelocity = 0f
        var stretchVelocity = 0f
    }

    private val bodies = mutableStateMapOf<Any, Body>()
    private var stops = emptyList<TeakChipStop>()
    private var selectedKey: Any? = null
    private var originKey: Any? = null
    private var targetKey: Any? = null
    private var dp = 1f
    private var enabled = true
    private var initialized = false
    private var center by mutableFloatStateOf(0f)
    private var width by mutableFloatStateOf(0f)
    private var centerVelocity = 0f
    private var widthVelocity = 0f
    private var approachDirection = 0f
    private var sourceReleased = false
    private var targetReleased = false
    private var dragStart = 0f
    private var dragMin = 0f
    private var dragMax = 0f
    private var stretchedEdge by mutableStateOf<Any?>(null)
    private var frameJob: Job? = null
    var dragging by mutableStateOf(false)
        private set

    private val edgeBody: Body? get() = bodies[stretchedEdge]
    val indicatorLeft: Float get() = center + (edgeBody?.shift ?: 0f) - indicatorWidth / 2f
    val indicatorWidth: Float get() = width * (1f + (edgeBody?.stretch ?: 0f))

    fun sync(stops: List<TeakChipStop>, selectedKey: Any?, dpPx: Float, enabled: Boolean) {
        val geometryChanged = this.stops != stops
        this.stops = stops
        dp = dpPx.coerceAtLeast(0.01f)
        this.enabled = enabled
        val selected = this.stops.firstOrNull { it.key == selectedKey }
        if (selected == null) return
        if (!initialized) {
            initialized = true
            this.selectedKey = selectedKey
            changeRoute(selectedKey, selectedKey)
            center = selected.center
            width = selected.width
            return
        } else if (!dragging && this.selectedKey != selectedKey) {
            stretchedEdge = null
            changeRoute(this.selectedKey, selectedKey)
            this.selectedKey = selectedKey
            approachDirection = (selected.center - center).sign
        } else if (geometryChanged && !dragging) {
            approachDirection = (selected.center - center).sign
        }
        if (!dragging) {
            if (enabled) startFrames() else snapTo(selected)
        }
    }

    fun tryStartDrag(pointerX: Float, direction: Float): Boolean {
        if (dragging || abs(direction) < 0.001f) return false
        val index = stops.indexOfFirst { it.key == selectedKey }
        if (index < 0) return false
        val selected = stops[index]
        val neighbor = stops.getOrNull(index + if (direction > 0f) 1 else -1)
        val inSelected = pointerX in selected.left..selected.right
        val inNeighbor = neighbor != null && pointerX in neighbor.left..neighbor.right
        if (!inSelected && !inNeighbor) return false
        dragging = true
        stretchedEdge = null
        changeRoute(selected.key, neighbor?.key ?: selected.key)
        dragStart = center
        dragMin = stops.first().center
        dragMax = stops.last().center
        centerVelocity = 0f
        if (enabled) startFrames()
        return true
    }

    fun dragBy(totalDelta: Float) {
        if (!dragging) return
        center = (dragStart + totalDelta).coerceIn(dragMin, dragMax)
        val direction = totalDelta.sign
        val targetIndex = if (direction >= 0f) stops.indexOfFirst { it.center >= center }.let { if (it < 0) stops.lastIndex else it }
            else stops.indexOfLast { it.center <= center }.coerceAtLeast(0)
        val target = stops[targetIndex]
        val origin = stops.getOrNull(targetIndex - direction.toInt()) ?: target
        changeRoute(origin.key, target.key)
        val excess = dragStart + totalDelta - center
        stretchedEdge = target.key.takeIf { enabled && abs(excess) > 0f }
        if (stretchedEdge != null) {
            val body = bodies.getOrPut(target.key) { Body() }
            body.shift = excess.sign * (abs(excess) * 0.18f).coerceAtMost(12f * dp)
            body.stretch = (abs(excess) / (150f * dp)).coerceAtMost(0.12f)
            body.shiftVelocity = 0f
            body.stretchVelocity = 0f
        }
        if (enabled) startFrames() else width = interpolatedWidth(center)
    }

    fun finishDrag(velocity: Float): Any? {
        if (!dragging) return null
        dragging = false
        val previous = selectedKey
        val projected = (center + velocity.coerceIn(-2500f * dp, 2500f * dp) * 0.10f).coerceIn(dragMin, dragMax)
        val target = stops.filter { it.center in dragMin..dragMax }.minByOrNull { abs(it.center - projected) }
        if (target != null) {
            changeRoute(previous, target.key)
            if (enabled && (target.center == dragMin || target.center == dragMax)) {
                val speed = abs(velocity)
                if (speed >= 250f * dp && abs(center - target.center) < target.width * 0.3f) {
                    stretchedEdge = target.key
                }
                val body = bodies.getOrPut(target.key) { Body() }
                body.shiftVelocity += velocity.coerceIn(-1800f * dp, 1800f * dp) * 0.12f
                body.stretchVelocity += abs(velocity).coerceAtMost(1800f * dp) / (1800f * dp) * 0.8f
            }
            selectedKey = target.key
            centerVelocity = velocity.coerceIn(-1800f * dp, 1800f * dp)
            approachDirection = (target.center - center).sign.takeIf { it != 0f } ?: centerVelocity.sign
        }
        if (enabled) startFrames() else target?.let(::snapTo)
        return target?.key?.takeIf { it != previous }
    }

    fun cancelDrag() {
        if (!dragging) return
        dragging = false
        changeRoute(originKey, selectedKey)
        val target = stops.firstOrNull { it.key == selectedKey }
        approachDirection = target?.let { (it.center - center).sign } ?: 0f
        centerVelocity = 0f
        if (enabled) startFrames() else target?.let(::snapTo)
    }

    fun deformation(key: Any): TeakChipDeformation {
        val body = bodies[key] ?: return TeakChipDeformation()
        return TeakChipDeformation(body.shift, body.stretch)
    }

    private fun changeRoute(from: Any?, to: Any?) {
        if (from == originKey && to == targetKey) return
        originKey = from
        targetKey = to
        sourceReleased = false
        targetReleased = false
    }

    private fun snapTo(target: TeakChipStop) {
        center = target.center
        width = target.width
        centerVelocity = 0f
        widthVelocity = 0f
        resetBodies()
        stretchedEdge = null
        changeRoute(target.key, target.key)
    }

    private fun startFrames() {
        if (frameJob?.isActive == true || !initialized) return
        frameJob = scope.launch {
            var previous = withFrameNanos { it }
            while (true) {
                val now = withFrameNanos { it }
                val dt = ((now - previous) / 1_000_000_000f).coerceIn(0f, 0.032f)
                previous = now
                val steps = ceil(dt / 0.008f).toInt().coerceAtLeast(1)
                var moving = false
                repeat(steps) { moving = step(dt / steps) }
                if (!moving) break
            }
        }
    }

    private fun step(dt: Float): Boolean {
        val target = stops.firstOrNull { it.key == targetKey } ?: stops.firstOrNull { it.key == selectedKey } ?: return false
        if (!dragging) {
            centerVelocity += ((target.center - center) * 320f - centerVelocity * 25f) * dt
            val next = center + centerVelocity * dt
            // 保留到达时的小幅过冲，快速松手也不会把指示器甩离目标。
            center = when {
                approachDirection > 0f -> min(next, target.center + 3f * dp)
                approachDirection < 0f -> max(next, target.center - 3f * dp)
                else -> next
            }
            if (center != next) centerVelocity = 0f
        }
        val origin = stops.firstOrNull { it.key == originKey }
        val destination = stops.firstOrNull { it.key == targetKey }
        val distance = if (origin != null && destination != null) destination.center - origin.center else 0f
        val amplitude = chipTravelAmplitude(distance, origin?.width ?: target.width)
        val speedStretch = if (!dragging) {
            (abs(centerVelocity) / (2800f * dp)).coerceAtMost(1f) * (amplitude - 1f) * 13f * dp
        } else 0f
        val desiredWidth = interpolatedWidth(center) + speedStretch
        widthVelocity += ((desiredWidth - width) * 420f - widthVelocity * 35f) * dt
        width += widthVelocity * dt

        val direction = distance.sign
        val departure = origin?.let { departurePressure(it, direction) } ?: 0f
        val arrival = destination?.let { arrivalPressure(it, direction) } ?: 0f
        if (origin != null) bodies.getOrPut(origin.key) { Body() }
        if (destination != null) bodies.getOrPut(destination.key) { Body() }
        var active = dragging || abs(target.center - center) > 0.05f || abs(centerVelocity) > 0.2f ||
            abs(desiredWidth - width) > 0.05f || abs(widthVelocity) > 0.2f
        for ((key, body) in bodies) {
            if (dragging && key == stretchedEdge) continue
            val pressure = when (key) { origin?.key -> departure; destination?.key -> arrival; else -> 0f }
            if (stepBody(body, pressure, direction, amplitude, dt)) active = true
        }
        if (!active) snapTo(target)
        return active
    }

    private fun departurePressure(origin: TeakChipStop, direction: Float): Float {
        if (direction == 0f || (!dragging && sourceReleased)) return 0f
        val body = bodies[origin.key]
        val edge = origin.center + (body?.shift ?: 0f) + origin.width / 2f *
            (1f + (body?.stretch ?: 0f)) * direction
        val trailing = center - width / 2f * direction
        val travel = (center - origin.center) * direction
        if ((trailing - edge) * direction >= 0f) {
            sourceReleased = !dragging
            return 0f
        }
        return (travel / (origin.width * 0.33f).coerceAtLeast(1f)).coerceIn(0f, 1f)
    }

    private fun arrivalPressure(destination: TeakChipStop, direction: Float): Float {
        if (direction == 0f || (!dragging && targetReleased)) return 0f
        val distance = (destination.center - center) * direction
        if (distance <= 0.5f * dp) {
            targetReleased = !dragging
            return 0f
        }
        val leading = center + width / 2f * direction
        val enteringEdge = if (direction > 0f) destination.left else destination.right
        val penetration = (leading - enteringEdge) * direction
        return (penetration / (destination.width * 0.48f).coerceAtLeast(1f)).coerceIn(0f, 1f)
    }

    private fun stepBody(body: Body, pressure: Float, direction: Float, amplitude: Float, dt: Float): Boolean {
        val shiftTarget = direction * 2.6f * dp * pressure * amplitude
        val stretchTarget = 0.04f * pressure * amplitude
        // 接触时较紧，脱离后降低阻尼，保留惯性和轻微回弹。
        val damping = if (pressure > 0f) 30f else 21f
        body.shiftVelocity += ((shiftTarget - body.shift) * 500f - body.shiftVelocity * damping) * dt
        body.shift += body.shiftVelocity * dt
        body.stretchVelocity += ((stretchTarget - body.stretch) * 460f - body.stretchVelocity * damping) * dt
        body.stretch += body.stretchVelocity * dt
        return abs(body.shift) > 0.02f || abs(body.shiftVelocity) > 0.1f ||
            abs(body.stretch) > 0.0002f || abs(body.stretchVelocity) > 0.001f
    }

    private fun resetBodies() {
        bodies.values.forEach {
            it.shift = 0f
            it.stretch = 0f
            it.shiftVelocity = 0f
            it.stretchVelocity = 0f
        }
    }

    private fun interpolatedWidth(position: Float): Float {
        if (stops.isEmpty()) return width
        val right = stops.indexOfFirst { it.center >= position }
        if (right <= 0) return if (right == 0) stops[0].width else stops.last().width
        val a = stops[right - 1]
        val b = stops[right]
        val fraction = ((position - a.center) / (b.center - a.center).coerceAtLeast(1f)).coerceIn(0f, 1f)
        return a.width + (b.width - a.width) * fraction
    }
}

internal fun chipTravelAmplitude(distance: Float, referenceWidth: Float): Float =
    1f + ((abs(distance) / referenceWidth.coerceAtLeast(1f) - 1f) * 0.38f).coerceIn(0f, 1.35f)
