package com.aritxonly.teak.common.navigation

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.EnterExitState
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.EaseOutCubic
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.wrapContentWidth
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.BlurEffect
import androidx.compose.ui.graphics.TileMode
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.layout
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.offset
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.chrome.TeakMotion
import kotlin.math.abs
import kotlin.math.roundToInt

@Composable
fun AnimatedFloatingTabBadge(label: String?, modifier: Modifier = Modifier) {
    val visible = label != null
    val animated = TeakMotion.enabled
    val progress = remember { Animatable(if (visible && !animated) 1f else 0f) }
    val exiting by remember { derivedStateOf { progress.value > 0f } }
    var lastLabel by remember { mutableStateOf(label) }
    SideEffect { if (label != null) lastLabel = label }
    LaunchedEffect(visible, animated) {
        val target = if (visible) 1f else 0f
        // 显隐共用时间线，退出时原路径倒放，半途切换也能从当前帧反向。
        val duration = (280 * abs(target - progress.value)).roundToInt()
        if (animated && duration > 0) {
            progress.animateTo(target, tween(duration, easing = LinearEasing))
        } else {
            progress.snapTo(target)
        }
    }
    val text = label ?: lastLabel ?: return
    if (!visible && !exiting) return
    val blurOutset = 8.dp
    FloatingTabBadge(text, animated, modifier
        .wrapContentWidth(Alignment.End, unbounded = true)
        .badgeBlurOutset(blurOutset)
        .graphicsLayer {
            val time = progress.value
            val rise = EaseOutCubic.transform((time / 0.68f).coerceIn(0f, 1f))
            val settle = FastOutSlowInEasing.transform(((time - 0.68f) / 0.32f).coerceIn(0f, 1f))
            val scale = 0.70f + 0.36f * rise - 0.06f * settle
            scaleX = scale
            scaleY = scale
            alpha = rise
            val focus = FastOutSlowInEasing.transform((time / 0.62f).coerceIn(0f, 1f))
            val blur = 2.5.dp.toPx() * (1f - focus)
            renderEffect = if (blur > 0.01f) BlurEffect(blur, blur, TileMode.Decal) else null
        }
        .padding(blurOutset),
    )
}

/** 让模糊在透明边距内均匀衰减，同时保持底栏中的角标位置与测量尺寸。 */
private fun Modifier.badgeBlurOutset(outset: Dp): Modifier = layout { measurable, constraints ->
    val inset = outset.roundToPx()
    val extra = 2 * inset
    val child = measurable.measure(constraints.offset(horizontal = extra, vertical = extra))
    layout(child.width - extra, child.height - extra) { child.place(-inset, -inset) }
}

@Composable
private fun FloatingTabBadge(label: String, animated: Boolean, modifier: Modifier) {
    val colors = MaterialTheme.colorScheme
    val shape = TeakFloatingTabBarDefaults.IndicatorShape
    if (label.isEmpty()) {
        Box(modifier.size(8.dp).clip(shape).background(colors.error))
        return
    }
    Box(
        modifier.height(18.dp).widthIn(min = 18.dp).clip(shape)
            .background(colors.error).padding(horizontal = 4.dp),
        contentAlignment = Alignment.Center,
    ) {
        if (animated) RollingBadgeNumber(label) else BadgeNumber(label)
    }
}

@Composable
private fun RollingBadgeNumber(label: String) {
    val duration = 220
    AnimatedContent(
        targetState = label,
        transitionSpec = {
            val motion = tween<androidx.compose.ui.unit.IntOffset>(duration, easing = FastOutSlowInEasing)
            val fade = tween<Float>(duration, easing = FastOutSlowInEasing)
            val incoming = slideInVertically(motion) { -it } + fadeIn(fade)
            val outgoing = slideOutVertically(motion) { it } + fadeOut(fade)
            (incoming togetherWith outgoing).using(SizeTransform(clip = false) { _, _ ->
                tween(duration, easing = FastOutSlowInEasing)
            })
        },
        contentAlignment = Alignment.Center,
        label = "badgeNumber",
    ) { current ->
        val blur by transition.animateFloat(
            transitionSpec = { tween(duration, easing = FastOutSlowInEasing) },
            label = "badgeNumberBlur",
        ) { if (it == EnterExitState.Visible) 0f else 3f }
        BadgeNumber(current, Modifier.graphicsLayer {
            val radius = blur.dp.toPx()
            renderEffect = if (radius > 0.01f) BlurEffect(radius, radius) else null
        })
    }
}

@Composable
private fun BadgeNumber(label: String, modifier: Modifier = Modifier) {
    Text(
        text = label,
        color = MaterialTheme.colorScheme.onError,
        fontSize = 10.sp,
        lineHeight = 12.sp,
        fontWeight = FontWeight.Medium,
        maxLines = 1,
        modifier = modifier,
    )
}
