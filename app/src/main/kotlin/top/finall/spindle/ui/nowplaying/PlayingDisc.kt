package top.finall.spindle.ui.nowplaying

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.aritxonly.teak.common.material.TeakGlassSurface
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import top.finall.spindle.playback.PlayerConnection
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.Artwork
import top.finall.spindle.ui.components.pressScale
import top.finall.spindle.ui.components.trackArtUrl
import top.yukonga.miuix.kmp.theme.MiuixTheme

/** 每 [intervalMs] 刷新一次的播放进度。 */
@Composable
fun rememberPosition(player: PlayerConnection, playing: Boolean, intervalMs: Long = 250): Long {
    var pos by remember { mutableLongStateOf(player.position) }
    LaunchedEffect(playing, player) {
        pos = player.position
        while (isActive && playing) {
            delay(intervalMs)
            pos = player.position
        }
    }
    // 暂停时也在状态变化（跳转、切歌）后更新一次
    val state by player.state.collectAsState()
    LaunchedEffect(state.index, state.current?.mediaId, state.isPlaying, state.seekGeneration) { pos = player.position }
    return pos
}

/**
 * 正在播放的唱片按钮：圆形封面，播放时旋转，外圈是进度环。
 * 点击打开正在播放页（从这里展开），长按播放 / 暂停。
 */
@Composable
fun PlayingDisc(size: Dp, onOpen: () -> Unit, modifier: Modifier = Modifier) {
    val app = appState()
    val player = app.graph.player
    val state by player.state.collectAsState()
    val snap by app.graph.library.snapshot.collectAsState()
    val track = state.current?.let { snap.tracks[it.trackId] }
    val position = rememberPosition(player, state.isPlaying, 500)
    // 以 Emby 记录的时长为准：转码流的时长是估算值，不可靠
    val duration = track?.durationMs?.takeIf { it > 0 } ?: state.durationMs
    val progress = if (duration > 0) (position.toFloat() / duration).coerceIn(0f, 1f) else 0f
    val colors = MiuixTheme.colorScheme
    val haptics = LocalHapticFeedback.current
    val interaction = remember { MutableInteractionSource() }

    // 暂停时停在当前角度，继续播放时从这里接着转
    val rotation = remember { Animatable(0f) }
    LaunchedEffect(state.isPlaying) {
        if (state.isPlaying) while (isActive) {
            rotation.animateTo(rotation.value + 360f, tween(16_000, easing = LinearEasing))
            rotation.snapTo(rotation.value % 360f)
        }
    }

    TeakGlassSurface(
        modifier = modifier
            .size(size)
            .onGloballyPositioned { app.discBounds = it.boundsInWindow() }
            .pressScale(interaction, 0.9f)
            .combinedClickable(
                interactionSource = interaction, indication = null,
                onClick = onOpen,
                onLongClick = { haptics.performHapticFeedback(HapticFeedbackType.LongPress); player.togglePlay() },
            ),
        shape = CircleShape,
    ) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            val track1 = colors.onSurface.copy(alpha = 0.12f)
            Canvas(Modifier.fillMaxSize().padding(2.dp)) {
                val w = 2.5.dp.toPx()
                val inset = w / 2
                val arcSize = Size(this.size.width - w, this.size.height - w)
                drawArc(track1, 0f, 360f, false, Offset(inset, inset), arcSize, style = Stroke(w))
                drawArc(Accent, -90f, 360f * progress, false, Offset(inset, inset), arcSize, style = Stroke(w, cap = StrokeCap.Round))
            }
            Box(
                Modifier.padding(6.dp).fillMaxSize().clip(CircleShape)
                    .graphicsLayer { rotationZ = rotation.value },
                contentAlignment = Alignment.Center,
            ) {
                Artwork(track?.let { trackArtUrl(it, 200) }, Modifier.fillMaxSize(), CircleShape)
                // 黑胶中轴环
                Box(
                    Modifier
                        .size((size / 7.5f).coerceAtLeast(8.dp))
                        .clip(CircleShape)
                        .background(Color(0xFF141418).copy(alpha = 0.85f))
                        .border(1.dp, Color.White.copy(alpha = 0.48f), CircleShape),
                )
            }
        }
    }
}
