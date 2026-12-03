package com.aritxonly.teak.common.navigation

import androidx.compose.animation.core.EaseOutBack
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.tween
import androidx.compose.foundation.interaction.InteractionSource
import androidx.compose.foundation.interaction.PressInteraction
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.BlurEffect
import androidx.compose.ui.graphics.TileMode
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.unit.dp
import com.aritxonly.teak.common.chrome.TeakMotion
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/** 点赞统一使用缩放，视频其他操作可以保留原来的按压模糊。 */
fun Modifier.reactionPressVisual(blur: Boolean = false, press: () -> Float): Modifier = graphicsLayer {
    val value = press()
    val scale = 1f - 0.08f * value
    scaleX = scale
    scaleY = scale
    if (blur) {
        clip = true
        val radius = 2.8.dp.toPx() * value.coerceAtLeast(0f)
        renderEffect = if (radius > 0f) BlurEffect(radius, radius, TileMode.Clamp) else null
    }
}

suspend fun animateReactionRelease(initial: Float, onFrame: (Float) -> Unit) {
    if (TeakMotion.enabled) {
        animate(initial, 0f, animationSpec = tween(160, easing = EaseOutBack)) { value, _ ->
            onFrame(value)
        }
    }
    onFrame(0f)
}

class TeakReactionPressState internal constructor(private val scope: CoroutineScope) {
    private var press by mutableFloatStateOf(0f)
    private var settling: Job? = null

    val visual: Modifier get() = Modifier.reactionPressVisual { press }

    internal fun hold() {
        settling?.cancel()
        settling = null
        press = 1f
    }

    internal fun settle() {
        if (press <= 0f || settling?.isActive == true) return
        settling = scope.launch { animateReactionRelease(press) { press = it } }
    }

    /** 点击本身启动回弹，覆盖极短触摸以及键盘和无障碍点击。 */
    fun click() {
        hold()
        settle()
    }
}

@Composable
fun rememberTeakReactionPress(interaction: InteractionSource): TeakReactionPressState {
    val scope = rememberCoroutineScope()
    val state = remember(scope, interaction) { TeakReactionPressState(scope) }
    LaunchedEffect(interaction, state) {
        interaction.interactions.collect { event ->
            when (event) {
                is PressInteraction.Press -> state.hold()
                is PressInteraction.Release, is PressInteraction.Cancel -> state.settle()
                else -> Unit
            }
        }
    }
    return state
}
