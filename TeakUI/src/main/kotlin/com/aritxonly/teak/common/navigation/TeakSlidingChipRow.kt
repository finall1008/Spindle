package com.aritxonly.teak.common.navigation

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.requiredWidth
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.LocalTextStyle
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Outline
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.translate
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.layout.layout
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.unit.Constraints
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.chrome.TeakMotion
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import top.yukonga.miuix.kmp.theme.MiuixTheme
import kotlin.math.abs
import kotlin.math.roundToInt

/** 独立胶囊标签：每个标签仍是一枚分开的胶囊，[TeakSlidingChipRow] 只负责让选中底色在它们之间滑动。 */
@Immutable
data class TeakChip(val key: Any, val label: String)

/**
 * 一条会滑动的选中底色：
 * - 位置用一根带轻微回弹的弹簧，撞到目标会「顿」一下（距离越远阻尼越大，不会冲过头）；
 * - 位移速度换成水平拉伸，前缘先探出去、速度归零就收回，同时按拉伸量轻微压扁高度，
 *   橡皮被甩出去的感觉来自形状变化，而不是把两个边缘拉断。
 *
 * 和分段控件（[AdaptiveScrollableTabs]）的区别只在观感：标签之间保留真实空隙、各自一枚胶囊，
 * 粉色块从一枚滑到另一枚时会经过空隙；但动效沿用分段那套弹簧，不再「点谁谁瞬间变色」。
 *
 * 位置在组合期就用 [rememberTextMeasurer] 量好，而不是等 `onGloballyPositioned` 回来：
 * 底色和胶囊都画在同一层 draw 里，首帧就得知道坐标，否则会先闪一帧没有底色的标签。
 *
 * [bleed] 用来抵消外层内容边距，让这一行能一直滚到屏幕边缘再被裁切（0 表示不扩）。
 * [contentStartPadding] 留在滚动区域内，让首枚标签经过这段空间时仍能完整绘制。
 * [elasticTravel] 让指示器接触时拉伸标签，并支持在标签间拖动选择。
 */
@Composable
fun TeakSlidingChipRow(
    chips: List<TeakChip>,
    selectedKey: Any?,
    onSelect: (TeakChip) -> Unit,
    modifier: Modifier = Modifier,
    bleed: Dp = 0.dp,
    height: Dp = 32.dp,
    horizontalPadding: Dp = 16.dp,
    spacing: Dp = 8.dp,
    verticalPadding: Dp = 0.dp,
    fontSize: TextUnit = 13.sp,
    elasticTravel: Boolean = false,
    contentStartPadding: Dp = 0.dp,
    chipBackgroundColor: Color? = null,
) {
    if (chips.isEmpty()) return
    val colors = MiuixTheme.colorScheme
    val density = LocalDensity.current
    val measurer = rememberTextMeasurer()
    // 量宽度必须用「Text 真正会用的那份样式」：直接 new 一个 TextStyle 会丢掉主题字体/字距，
    // 胶囊就会比文字宽或窄一截。
    val baseLabelStyle = LocalTextStyle.current
    val labelStyle = remember(baseLabelStyle, fontSize) {
        baseLabelStyle.merge(TextStyle(fontSize = fontSize))
    }
    val padPx = with(density) { horizontalPadding.roundToPx() }
    val gapPx = with(density) { spacing.roundToPx() }
    val heightPx = with(density) { height.toPx() }
    // 走 bleed 时首枚胶囊还要再让出 bleed*2，和原来的横向卡片行同一套几何。
    val startSpace = bleed * 2 + contentStartPadding
    val startPx = with(density) { startSpace.roundToPx() }
    val chipWidths = remember(chips, labelStyle, density) {
        chips.map {
            measurer.measure(AnnotatedString(it.label), labelStyle, maxLines = 1).size.width + padPx * 2
        }
    }
    val offsets = remember(chipWidths, gapPx, startPx) {
        var x = startPx
        IntArray(chipWidths.size) { index ->
            val value = x
            x += chipWidths[index] + if (index == chipWidths.lastIndex) 0 else gapPx
            value
        }
    }
    val selectedIndex = chips.indexOfFirst { it.key == selectedKey }
    val stops = remember(chips, offsets, chipWidths) {
        chips.mapIndexed { i, chip -> TeakChipStop(chip.key, offsets[i].toFloat(), chipWidths[i].toFloat()) }
    }
    val elastic = if (elasticTravel) rememberElasticChipMotion(stops, selectedKey, density.density) else null
    val indicator = if (elastic == null) {
        rememberSlidingChipIndicator(stops.getOrNull(selectedIndex))
    } else {
        remember(elastic) { { ChipIndicatorBounds(elastic.indicatorLeft, elastic.indicatorWidth) } }
    }
    val latestChips by rememberUpdatedState(chips)
    val latestOnSelect by rememberUpdatedState(onSelect)
    val chipBackground = chipBackgroundColor ?: colors.surfaceContainer
    val indicatorColor = colors.primary.copy(alpha = 0.92f)
    val scrollState = rememberScrollState()

    BoxWithConstraints(modifier = modifier.fillMaxWidth()) {
        val viewport = maxWidth
        val viewportPx = with(density) { (viewport + bleed * 2).toPx() }
        val dragModifier = if (elastic == null) Modifier else {
            Modifier.elasticChipDrag(elastic, scrollState, viewportPx, density.density) { key ->
                latestChips.firstOrNull { it.key == key }?.let(latestOnSelect)
            }
        }
        Box(
            modifier = Modifier
                .padding(vertical = verticalPadding)
                .offset(x = -bleed)
                .requiredWidth(viewport + bleed * 2)
                .horizontalScroll(scrollState),
        ) {
            Row(
                modifier = Modifier.height(height).then(dragModifier),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Spacer(Modifier.width(startSpace))
                chips.forEachIndexed { index, chip ->
                    TeakChipLabel(
                        chip = chip,
                        selected = index == selectedIndex,
                        widthPx = chipWidths[index],
                        heightPx = heightPx.roundToInt(),
                        offsetPx = offsets[index].toFloat(),
                        style = labelStyle,
                        background = chipBackground,
                        indicator = indicatorColor,
                        indicatorBounds = indicator,
                        deformation = elastic?.let { motion -> { motion.deformation(chip.key) } },
                        onClick = { onSelect(chip) },
                    )
                    // 间距自己加而不是用 spacedBy：Row 里还有开头的 Spacer，spacedBy 会把它也算一段，
                    // 整排胶囊就会比量出来的坐标右移一个 spacing。
                    if (index != chips.lastIndex) Spacer(Modifier.width(spacing))
                }
            }
        }
    }
}

private data class ChipIndicatorBounds(val left: Float, val width: Float)

@Composable
private fun rememberElasticChipMotion(stops: List<TeakChipStop>, selectedKey: Any?, dpPx: Float): TeakElasticChipMotion {
    val scope = rememberCoroutineScope()
    val enabled = TeakMotion.enabled
    val motion = remember(scope) {
        TeakElasticChipMotion(scope).apply { sync(stops, selectedKey, dpPx, enabled) }
    }
    LaunchedEffect(stops, selectedKey, dpPx, enabled) {
        motion.sync(stops, selectedKey, dpPx, enabled)
    }
    return motion
}

@Composable
private fun rememberSlidingChipIndicator(target: TeakChipStop?): () -> ChipIndicatorBounds {
    val indicatorLeft = remember { Animatable(target?.left ?: 0f) }
    val indicatorWidth = remember { Animatable(target?.width ?: 0f) }
    val travelSpeed = remember { mutableFloatStateOf(0f) }
    LaunchedEffect(target, TeakMotion.enabled) {
        if (target == null) return@LaunchedEffect
        if (!TeakMotion.enabled) {
            indicatorLeft.snapTo(target.left)
            indicatorWidth.snapTo(target.width)
            travelSpeed.floatValue = 0f
            return@LaunchedEffect
        }
        val distance = abs(target.left - indicatorLeft.value)
        val damping = (0.78f + distance / 1200f * 0.10f).coerceIn(0.78f, 0.88f)
        var previous = indicatorLeft.value
        var previousAt = System.nanoTime()
        coroutineScope {
            launch {
                indicatorLeft.animateTo(target.left, spring(dampingRatio = damping, stiffness = 320f)) {
                    val now = System.nanoTime()
                    val dt = ((now - previousAt) / 1_000_000_000f).coerceIn(0.004f, 0.05f)
                    travelSpeed.floatValue =
                        travelSpeed.floatValue * 0.45f + ((value - previous) / dt) * 0.55f
                    previous = value
                    previousAt = now
                }
                travelSpeed.floatValue = 0f
            }
            launch {
                indicatorWidth.animateTo(target.width, spring(dampingRatio = 0.78f, stiffness = 420f))
            }
        }
    }
    return remember {
        {
            val speed = travelSpeed.floatValue.coerceIn(-4000f, 4000f)
            val stretch = (abs(speed) / 1000f * 24f).coerceIn(0f, 36f)
            ChipIndicatorBounds(indicatorLeft.value - stretch / 2f, (indicatorWidth.value + stretch).coerceAtLeast(4f))
        }
    }
}

/**
 * 一枚标签自己画灰底和粉色块、自己缩放。
 *
 * 底色和粉色块必须画在标签自己的 draw 里：选中时整枚胶囊要一起缩一下，
 * 如果胶囊还由外层 Row 画，缩放只作用到文字，粉色块也不会跟着胶囊收缩。
 *
 * 粉色块按胶囊路径裁切，只在标签内部可见。变形时把它的屏幕位置换算回标签坐标，
 * 保证位移和缩放改变的是遮罩轮廓，指示器仍沿同一条轨迹运动。
 */
@Composable
private fun TeakChipLabel(
    chip: TeakChip,
    selected: Boolean,
    widthPx: Int,
    heightPx: Int,
    offsetPx: Float,
    style: TextStyle,
    background: Color,
    indicator: Color,
    indicatorBounds: () -> ChipIndicatorBounds,
    deformation: (() -> TeakChipDeformation)?,
    onClick: () -> Unit,
) {
    val colors = MiuixTheme.colorScheme
    val spec = when {
        !TeakMotion.enabled -> snap<Color>()
        selected -> tween(durationMillis = 110, delayMillis = 60)
        else -> tween(durationMillis = 110)
    }
    val textColor by animateColorAsState(
        targetValue = if (selected) Color.White else colors.onBackgroundVariant,
        animationSpec = spec,
        label = "chip-label-color",
    )
    val shrink = remember { Animatable(1f) }
    var wasSelected by remember { mutableStateOf(selected) }
    var settledOnce by remember { mutableStateOf(false) }
    LaunchedEffect(selected, deformation != null) {
        if (deformation != null) return@LaunchedEffect
        // 首帧不播：进页面时选中项不该自己缩一下。
        if (!settledOnce) {
            settledOnce = true
            wasSelected = selected
            return@LaunchedEffect
        }
        if (!TeakMotion.enabled) {
            shrink.snapTo(1f)
            wasSelected = selected
            return@LaunchedEffect
        }
        if (selected) {
            // 整枚胶囊先缩一点，再带一点回弹回到原尺寸。
            shrink.animateTo(0.95f, spring(dampingRatio = 0.55f, stiffness = 700f))
            shrink.animateTo(1f, spring(dampingRatio = 0.8f, stiffness = 320f))
        } else if (wasSelected) {
            shrink.animateTo(0.98f, tween(durationMillis = 70))
            shrink.animateTo(1f, spring(dampingRatio = 0.85f, stiffness = 380f))
        }
        wasSelected = selected
    }
    // 连续圆角胶囊的路径只跟尺寸有关：记住它，别在每帧的 draw 里重新 createOutline。
    val density = LocalDensity.current
    val layoutDirection = LocalLayoutDirection.current
    val capsulePath = remember(widthPx, heightPx, layoutDirection) {
        continuousCapsulePath(Size(widthPx.toFloat(), heightPx.toFloat()), layoutDirection, density)
    }
    // 粉色块宽度动画时每帧都在变；复用同一个 Path，只在不宽的时候重画几何。
    val blockPath = remember { Path() }
    var cachedBlockWidth by remember { mutableFloatStateOf(-1f) }
    Box(
        modifier = Modifier
            // 宽高按量出来的像素写死，而不是 px→dp→px 绕一圈：每枚差一像素，
            // 一排放下来就会整体错位，粉色块和胶囊对不上。
            .chipSize(widthPx, heightPx)
            .clickable(interactionSource = null, indication = null, onClick = onClick)
            .graphicsLayer {
                val shape = deformation?.invoke()
                if (shape != null) {
                    scaleX = 1f + shape.stretch
                    scaleY = 1f / scaleX
                    translationX = shape.translationPx
                } else {
                    scaleX = shrink.value
                    scaleY = shrink.value
                }
            }
            .drawBehind {
                val h = heightPx.toFloat()
                // 连续圆角（Kyant Capsule / Miuix 同源），不是 drawRoundRect 的普通圆角。
                drawPath(capsulePath, background)
                val block = indicatorBounds()
                val shape = deformation?.invoke()
                val scale = 1f + (shape?.stretch ?: 0f)
                val midpoint = widthPx * 0.5f
                val left = (block.left - offsetPx - (shape?.translationPx ?: 0f) - midpoint) / scale + midpoint
                val blockW = block.width / scale
                if (blockW > 0f && left + blockW > 0f && left < widthPx) {
                    if (blockW != cachedBlockWidth) {
                        blockPath.rewind()
                        blockPath.addPath(continuousCapsulePath(Size(blockW, h), layoutDirection, density))
                        cachedBlockWidth = blockW
                    }
                    clipPath(capsulePath) {
                        translate(left, 0f) { drawPath(blockPath, indicator) }
                    }
                }
            },
        contentAlignment = Alignment.Center,
    ) {
        val tint = if (deformation == null) textColor else {
            val block = indicatorBounds()
            val overlap = minOf(block.left + block.width, offsetPx + widthPx) - maxOf(block.left, offsetPx)
            lerp(colors.onBackgroundVariant, Color.White, (overlap / widthPx).coerceIn(0f, 1f))
        }
        Text(
            text = chip.label,
            color = tint,
            style = style,
            maxLines = 1,
        )
    }
}

private fun Modifier.chipSize(widthPx: Int, heightPx: Int): Modifier = layout { measurable, _ ->
    val constraints = Constraints(
        minWidth = widthPx, maxWidth = widthPx,
        minHeight = heightPx, maxHeight = heightPx,
    )
    val placeable = measurable.measure(constraints)
    layout(widthPx, heightPx) { placeable.place(0, 0) }
}

/**
 * 连续圆角胶囊路径：和 Miuix 用的 `com.kyant.shapes.Capsule` 同一套形状（Continuous），
 * 不是普通圆角。调用方只在尺寸变化时构建一次。
 */
private fun continuousCapsulePath(
    size: Size,
    layoutDirection: androidx.compose.ui.unit.LayoutDirection,
    density: androidx.compose.ui.unit.Density,
): Path = Path().apply {
    val capsule = com.kyant.shapes.Capsule(com.kyant.shapes.RoundedCornerStyle.Continuous)
    when (val outline = capsule.createOutline(size, layoutDirection, density)) {
        is Outline.Generic -> addPath(outline.path)
        is Outline.Rounded -> addRoundRect(outline.roundRect)
        else -> addRect(androidx.compose.ui.geometry.Rect(0f, 0f, size.width, size.height))
    }
}
