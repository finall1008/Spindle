package top.finall.spindle.ui.screens

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.drag
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.chrome.TeakChromeDefaults
import com.aritxonly.teak.common.chrome.TeakPageScaffold
import com.aritxonly.teak.common.chrome.rememberTeakPageScrollState
import com.aritxonly.teak.common.settings.TeakSettingsCard
import com.aritxonly.teak.common.settings.TeakSettingsPage
import com.aritxonly.teak.common.settings.TeakSettingsSwitchRow
import top.finall.spindle.data.EqualizerBands
import top.finall.spindle.data.EqualizerConfig
import top.finall.spindle.data.EqualizerPreset
import top.finall.spindle.data.formatDb
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.appState
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.theme.MiuixTheme
import kotlin.math.roundToInt

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun EqualizerScreen() {
    val app = appState()
    val graph = app.graph
    val config = graph.settings.equalizer
    val colors = MiuixTheme.colorScheme
    val update: (EqualizerConfig) -> Unit = { graph.setEqualizer(it) }

    var activeBand by remember { mutableStateOf<Int?>(null) }
    val pageState = rememberTeakPageScrollState()

    TeakPageScaffold(title = "均衡器", onBack = { app.back() }, pageState = pageState) {
        TeakSettingsPage(
            title = "均衡器",
            pageState = pageState,
            contentPadding = PaddingValues(
                start = TeakChromeDefaults.ContentHorizontalPadding,
                end = TeakChromeDefaults.ContentHorizontalPadding,
                top = TeakChromeDefaults.ContentTopPadding,
                bottom = 160.dp,
            ),
        ) {
            item("switch") {
                TeakSettingsCard {
                    TeakSettingsSwitchRow(
                        title = "启用全局均衡器",
                        checked = config.enabled,
                    ) { enabled -> update(config.withEnabled(enabled)) }
                }
            }

            item("presets") {
                TeakSettingsCard {
                    FlowRow(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 14.dp),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        EqualizerPreset.entries.forEach { preset ->
                            PresetChip(
                                label = preset.label,
                                selected = config.preset == preset,
                                enabled = config.enabled,
                            ) {
                                update(config.withPreset(preset))
                            }
                        }
                    }
                }
            }

            item("graph") {
                TeakSettingsCard {
                    Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 14.dp)) {
                        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                            Text("频率响应", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = colors.onSurface)
                            Spacer(Modifier.weight(1f))
                            val selectedBand = activeBand
                            if (selectedBand != null && selectedBand in config.gains.indices) {
                                Text(
                                    "${EqualizerBands.labels[selectedBand]} Hz · ${formatDb(config.gains[selectedBand])}",
                                    fontSize = 12.sp,
                                    color = Accent,
                                    fontWeight = FontWeight.Medium,
                                )
                                Spacer(Modifier.width(14.dp))
                            }
                            Text(
                                "重置",
                                fontSize = 13.sp,
                                color = Accent,
                                modifier = Modifier
                                    .clip(RoundedCornerShape(8.dp))
                                    .clickable { update(config.reset()) }
                                    .padding(horizontal = 4.dp, vertical = 2.dp),
                            )
                        }
                        Spacer(Modifier.height(10.dp))
                        Row(Modifier.fillMaxWidth().height(200.dp)) {
                            Column(
                                Modifier.width(30.dp).fillMaxHeight().padding(vertical = 10.dp),
                                verticalArrangement = Arrangement.SpaceBetween,
                                horizontalAlignment = Alignment.End,
                            ) {
                                listOf("+12", "+6", "0", "-6", "-12").forEach { label ->
                                    Text(label, fontSize = 9.5.sp, color = colors.onSurfaceVariantSummary)
                                }
                            }
                            Spacer(Modifier.width(6.dp))
                            Box(Modifier.weight(1f).fillMaxHeight()) {
                                EqualizerGraph(
                                    gains = config.gains,
                                    enabled = config.enabled,
                                    onBandActive = { activeBand = it },
                                    onGainChange = { index, db -> update(config.withGain(index, db)) },
                                )
                            }
                        }
                        Row(Modifier.fillMaxWidth().padding(start = 36.dp, top = 6.dp)) {
                            EqualizerBands.labels.forEach { label ->
                                Text(
                                    label,
                                    modifier = Modifier.weight(1f),
                                    textAlign = TextAlign.Center,
                                    fontSize = 9.5.sp,
                                    color = colors.onSurfaceVariantSummary,
                                )
                            }
                        }
                    }
                }
            }

            item("preamp") {
                TeakSettingsCard {
                    Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 14.dp)) {
                        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                            Text("全局增益", fontSize = 15.sp, fontWeight = FontWeight.Medium, color = colors.onSurface)
                            Spacer(Modifier.weight(1f))
                            Text(
                                formatDb(config.preampDb),
                                fontSize = 14.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = if (config.preampDb != 0f) Accent else colors.onSurfaceVariantSummary,
                                modifier = Modifier
                                    .clip(RoundedCornerShape(50))
                                    .background(if (config.preampDb != 0f) Accent.copy(alpha = 0.12f) else colors.surfaceContainerHigh)
                                    .padding(horizontal = 11.dp, vertical = 4.dp),
                            )
                        }
                        Spacer(Modifier.height(10.dp))
                        GlobalGainSlider(
                            value = config.preampDb,
                            enabled = config.enabled,
                            onChange = { db -> update(config.withPreamp(db)) },
                        )
                        Row(Modifier.fillMaxWidth().padding(top = 2.dp), horizontalArrangement = Arrangement.SpaceBetween) {
                            Text("-12 dB", fontSize = 9.5.sp, color = colors.onSurfaceVariantSummary)
                            Text("0", fontSize = 9.5.sp, color = colors.onSurfaceVariantSummary)
                            Text("+12 dB", fontSize = 9.5.sp, color = colors.onSurfaceVariantSummary)
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun PresetChip(
    label: String,
    selected: Boolean,
    enabled: Boolean,
    onClick: () -> Unit,
) {
    val colors = MiuixTheme.colorScheme
    val background = if (selected) {
        if (enabled) Accent else Accent.copy(alpha = 0.62f)
    } else {
        colors.surfaceContainerHigh
    }
    val foreground = if (selected) Color.White else colors.onSurface
    Box(
        Modifier
            .clip(RoundedCornerShape(50))
            .background(background)
            .clickable(onClick = onClick)
            .padding(horizontal = 13.dp, vertical = 6.dp),
    ) {
        Text(label, fontSize = 13.sp, color = foreground, fontWeight = if (selected) FontWeight.Medium else FontWeight.Normal)
    }
}

@Composable
private fun EqualizerGraph(
    gains: List<Float>,
    enabled: Boolean,
    onBandActive: (Int?) -> Unit,
    onGainChange: (Int, Float) -> Unit,
) {
    val colors = MiuixTheme.colorScheme
    val accent = if (enabled) Accent else colors.onSurfaceVariantSummary.copy(alpha = 0.55f)
    val latestGains by rememberUpdatedState(gains)
    val latestOnChange by rememberUpdatedState(onGainChange)
    val latestOnActive by rememberUpdatedState(onBandActive)
    var dragBand by remember { mutableStateOf<Int?>(null) }

    val gesture = Modifier.pointerInput(Unit) {
        fun gainForY(y: Float): Float {
            val pad = 10.dp.toPx()
            val usable = (size.height - pad * 2f).coerceAtLeast(1f)
            val fraction = (1f - (y - pad) / usable).coerceIn(0f, 1f)
            val raw = EqualizerBands.MIN_DB + fraction * (EqualizerBands.MAX_DB - EqualizerBands.MIN_DB)
            return (raw * 2f).roundToInt() / 2f
        }
        fun update(band: Int, y: Float) {
            latestOnActive(band)
            latestOnChange(band, gainForY(y))
        }
        awaitEachGesture {
            val down = awaitFirstDown(requireUnconsumed = false)
            val band = ((down.position.x / size.width) * EqualizerBands.count)
                .toInt().coerceIn(0, EqualizerBands.count - 1)
            dragBand = band
            update(band, down.position.y)
            down.consume()
            drag(down.id) { change ->
                update(band, change.position.y)
                change.consume()
            }
            dragBand = null
            latestOnActive(null)
        }
    }

    Canvas(Modifier.fillMaxSize().then(gesture)) {
        val pad = 10.dp.toPx()
        val top = pad
        val bottom = size.height - pad
        val usable = (bottom - top).coerceAtLeast(1f)
        val colWidth = size.width / EqualizerBands.count
        val zeroY = top + (EqualizerBands.MAX_DB / (EqualizerBands.MAX_DB - EqualizerBands.MIN_DB)) * usable

        val gridColor = colors.outline.copy(alpha = 0.45f)
        for (i in 0..4) {
            val y = top + usable * i / 4f
            drawLine(
                color = if (i == 2) colors.outline else gridColor,
                start = Offset(0f, y),
                end = Offset(size.width, y),
                strokeWidth = if (i == 2) 1.4.dp.toPx() else 1.dp.toPx(),
            )
        }

        val trackColor = colors.onSurface.copy(alpha = if (enabled) 0.09f else 0.05f)
        val points = ArrayList<Offset>(EqualizerBands.count)
        for (band in 0 until EqualizerBands.count) {
            val x = colWidth * (band + 0.5f)
            val gain = latestGains.getOrElse(band) { 0f }
                .coerceIn(EqualizerBands.MIN_DB, EqualizerBands.MAX_DB)
            val fraction = (EqualizerBands.MAX_DB - gain) / (EqualizerBands.MAX_DB - EqualizerBands.MIN_DB)
            val y = top + usable * fraction
            points += Offset(x, y)
            drawLine(trackColor, Offset(x, top), Offset(x, bottom), strokeWidth = 3.dp.toPx(), cap = StrokeCap.Round)
            if (kotlin.math.abs(gain) > 0.01f) {
                drawLine(
                    color = accent.copy(alpha = if (enabled) 0.42f else 0.24f),
                    start = Offset(x, zeroY),
                    end = Offset(x, y),
                    strokeWidth = 4.5.dp.toPx(),
                    cap = StrokeCap.Round,
                )
            }
        }

        if (points.isNotEmpty()) {
            val curve = Path().apply {
                moveTo(points.first().x, points.first().y)
                for (i in 1 until points.size) {
                    val prev = points[i - 1]
                    val cur = points[i]
                    val midX = (prev.x + cur.x) / 2f
                    cubicTo(midX, prev.y, midX, cur.y, cur.x, cur.y)
                }
            }
            val area = Path().apply {
                addPath(curve)
                lineTo(points.last().x, bottom)
                lineTo(points.first().x, bottom)
                close()
            }
            drawPath(
                area,
                brush = Brush.verticalGradient(
                    colors = listOf(
                        accent.copy(alpha = if (enabled) 0.26f else 0.12f),
                        accent.copy(alpha = 0.01f),
                    ),
                    startY = top,
                    endY = bottom,
                ),
            )
            drawPath(
                curve,
                color = accent,
                style = Stroke(width = 2.2.dp.toPx(), cap = StrokeCap.Round, join = StrokeJoin.Round),
            )
        }

        for (band in 0 until EqualizerBands.count) {
            val point = points.getOrNull(band) ?: continue
            val isActive = dragBand == band
            if (isActive) {
                drawCircle(accent.copy(alpha = 0.18f), radius = 13.dp.toPx(), center = point)
            }
            drawCircle(Color.White, radius = 7.2.dp.toPx(), center = point)
            drawCircle(accent, radius = 7.2.dp.toPx(), center = point, style = Stroke(width = 2.4.dp.toPx()))
            drawCircle(accent, radius = 2.2.dp.toPx(), center = point)
        }
    }
}

@Composable
private fun GlobalGainSlider(
    value: Float,
    enabled: Boolean,
    onChange: (Float) -> Unit,
) {
    val colors = MiuixTheme.colorScheme
    val accent = if (enabled) Accent else colors.onSurfaceVariantSummary.copy(alpha = 0.55f)
    val latestValue by rememberUpdatedState(value)
    val latestOnChange by rememberUpdatedState(onChange)
    val min = EqualizerBands.PREAMP_MIN_DB
    val max = EqualizerBands.PREAMP_MAX_DB
    val step = EqualizerBands.PREAMP_STEP_DB

    val gesture = Modifier.pointerInput(Unit) {
        fun update(x: Float) {
            val pad = 12.dp.toPx()
            val usable = (size.width - pad * 2f).coerceAtLeast(1f)
            val fraction = ((x - pad) / usable).coerceIn(0f, 1f)
            val raw = min + fraction * (max - min)
            val stepped = kotlin.math.round(raw / step) * step
            latestOnChange(stepped.coerceIn(min, max))
        }
        awaitEachGesture {
            val down = awaitFirstDown(requireUnconsumed = false)
            update(down.position.x)
            down.consume()
            drag(down.id) { change ->
                update(change.position.x)
                change.consume()
            }
        }
    }

    Canvas(Modifier.fillMaxWidth().height(40.dp).then(gesture)) {
        val pad = 12.dp.toPx()
        val usable = (size.width - pad * 2f).coerceAtLeast(1f)
        val centerY = size.height / 2f
        val trackHeight = 6.dp.toPx()
        val trackRadius = androidx.compose.ui.geometry.CornerRadius(trackHeight / 2f, trackHeight / 2f)

        drawRoundRect(
            color = colors.surfaceContainerHigh,
            topLeft = Offset(pad, centerY - trackHeight / 2f),
            size = androidx.compose.ui.geometry.Size(usable, trackHeight),
            cornerRadius = trackRadius,
        )

        val zeroFraction = ((0f - min) / (max - min)).coerceIn(0f, 1f)
        val zeroX = pad + usable * zeroFraction
        drawLine(
            color = colors.outline.copy(alpha = 0.7f),
            start = Offset(zeroX, centerY - 9.dp.toPx()),
            end = Offset(zeroX, centerY + 9.dp.toPx()),
            strokeWidth = 1.2.dp.toPx(),
            cap = StrokeCap.Round,
        )

        val fraction = ((latestValue - min) / (max - min)).coerceIn(0f, 1f)
        val thumbX = pad + usable * fraction
        if (kotlin.math.abs(thumbX - zeroX) > 0.5f) {
            drawLine(
                color = accent,
                start = Offset(zeroX, centerY),
                end = Offset(thumbX, centerY),
                strokeWidth = trackHeight,
                cap = StrokeCap.Round,
            )
        }

        val radius = 10.dp.toPx()
        drawCircle(Color.Black.copy(alpha = 0.10f), radius = radius + 1.5.dp.toPx(), center = Offset(thumbX, centerY + 1.5.dp.toPx()))
        drawCircle(accent, radius = radius, center = Offset(thumbX, centerY))
        drawCircle(Color.White, radius = 5.2.dp.toPx(), center = Offset(thumbX, centerY))
    }
}
