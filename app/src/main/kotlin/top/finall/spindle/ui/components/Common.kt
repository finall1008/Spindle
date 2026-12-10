package top.finall.spindle.ui.components

import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.rememberVectorPainter
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil3.compose.SubcomposeAsyncImage
import coil3.request.ImageRequest
import coil3.request.crossfade
import com.aritxonly.teak.common.chrome.TeakContinuousCornerShape
import top.finall.spindle.AppGraph
import top.finall.spindle.data.Album
import top.finall.spindle.data.Artist
import top.finall.spindle.data.Track
import top.finall.spindle.playback.MediaItems
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.appState
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.theme.MiuixTheme

fun formatDuration(ms: Long): String {
    val s = ms / 1000
    val h = s / 3600
    return if (h > 0) "%d:%02d:%02d".format(h, (s % 3600) / 60, s % 60) else "%d:%02d".format(s / 60, s % 60)
}

fun formatTotal(ms: Long): String {
    val min = ms / 60_000
    return if (min >= 60) "${min / 60} 小时 ${min % 60} 分钟" else "$min 分钟"
}

fun Track.qualityLabel(): String {
    val fmt = (codec.ifBlank { container }).uppercase().let { if (it == "MP3" || it == "AAC" || it == "OPUS" || it == "VORBIS") it else it }
    val parts = mutableListOf(fmt)
    if (bitDepth > 0 && sampleRate > 0) parts += "$bitDepth/${sampleRate / 1000.0}".removeSuffix(".0")
    else if (sampleRate > 0) parts += "${"%.1f".format(sampleRate / 1000.0).removeSuffix(".0")} kHz"
    if (bitrate > 0 && codec.lowercase() in setOf("mp3", "aac", "opus", "vorbis")) parts += "${bitrate / 1000} kbps"
    return parts.filter { it.isNotBlank() }.joinToString(" · ")
}

val CoverShapeSmall: Shape = TeakContinuousCornerShape(10.dp)
val CoverShapeMedium: Shape = TeakContinuousCornerShape(16.dp)
val CardShape: Shape = TeakContinuousCornerShape(20.dp)

@Composable
fun Artwork(
    url: String?,
    modifier: Modifier = Modifier,
    shape: Shape = CoverShapeSmall,
    placeholderIcon: ImageVector = SpindleIcons.Album,
    showBorder: Boolean = true,
) {
    val colors = MiuixTheme.colorScheme
    val isDark = colors.background.luminance() < 0.5f
    val rim = if (isDark) Color.White.copy(alpha = 0.12f) else Color.Black.copy(alpha = 0.08f)
    val context = LocalContext.current
    val request = remember(url, context) {
        url?.let { ImageRequest.Builder(context).data(it).crossfade(180).build() }
    }
    Box(
        modifier
            .clip(shape)
            .background(colors.surfaceContainerHigh)
            .then(if (showBorder) Modifier.border(0.5.dp, rim, shape) else Modifier),
        contentAlignment = Alignment.Center,
    ) {
        if (request != null) {
            SubcomposeAsyncImage(
                model = request, contentDescription = null, contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize(),
                error = { PlaceholderIcon(placeholderIcon) },
                loading = { },
            )
        } else PlaceholderIcon(placeholderIcon)
    }
}

/** 正在播放指示音柱：播放时柔和跳动，暂停时静息停住。 */
@Composable
fun PlayingBars(active: Boolean, color: Color, modifier: Modifier = Modifier) {
    val heights = if (active) {
        val transition = rememberInfiniteTransition(label = "eq")
        val h1 by transition.animateFloat(0.26f, 0.96f, infiniteRepeatable(tween(460, easing = LinearEasing), RepeatMode.Reverse), label = "b1")
        val h2 by transition.animateFloat(0.92f, 0.28f, infiniteRepeatable(tween(600, easing = LinearEasing), RepeatMode.Reverse), label = "b2")
        val h3 by transition.animateFloat(0.32f, 0.86f, infiniteRepeatable(tween(520, easing = LinearEasing), RepeatMode.Reverse), label = "b3")
        listOf(h1, h2, h3)
    } else {
        listOf(0.30f, 0.54f, 0.36f)
    }
    Row(
        modifier.size(width = 14.dp, height = 13.dp),
        horizontalArrangement = Arrangement.spacedBy(2.dp),
        verticalAlignment = Alignment.Bottom,
    ) {
        heights.forEach { h ->
            Box(
                Modifier
                    .weight(1f)
                    .fillMaxHeight(h)
                    .clip(RoundedCornerShape(1.5.dp))
                    .background(color),
            )
        }
    }
}

@Composable
private fun PlaceholderIcon(icon: ImageVector) {
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        Image(
            rememberVectorPainter(icon), null,
            modifier = Modifier.fillMaxSize(0.4f),
            colorFilter = ColorFilter.tint(MiuixTheme.colorScheme.onSurfaceVariantSummary.copy(alpha = 0.5f)),
        )
    }
}

@Composable
fun trackArtUrl(t: Track, size: Int = 200): String? = MediaItems.artworkUrl(AppGraph.get(androidx.compose.ui.platform.LocalContext.current).client, t, size)

@Composable
fun albumArtUrl(a: Album, size: Int = 400): String? = AppGraph.get(androidx.compose.ui.platform.LocalContext.current).client.imageUrl(a.imageItemId ?: a.id, a.imageTag, size)

@Composable
fun artistArtUrl(a: Artist, size: Int = 300): String? = AppGraph.get(androidx.compose.ui.platform.LocalContext.current).client.imageUrl(a.id, a.imageTag, size)

@Composable
fun Glyph(icon: ImageVector, tint: Color, modifier: Modifier = Modifier, size: Dp = 22.dp) {
    Image(rememberVectorPainter(icon), null, modifier.size(size), colorFilter = ColorFilter.tint(tint))
}

/** 按压时轻微缩小的点击效果（HyperOS 风格）。 */
@Composable
fun Modifier.pressScale(interaction: MutableInteractionSource, pressed: Float = 0.94f): Modifier {
    val isPressed by interaction.collectIsPressedAsState()
    val s by animateFloatAsState(if (isPressed) pressed else 1f, spring(dampingRatio = 0.6f, stiffness = 600f), label = "press")
    return this.graphicsLayer { scaleX = s; scaleY = s }
}

@Composable
fun IconAction(
    icon: ImageVector,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    tint: Color = MiuixTheme.colorScheme.onSurfaceVariantSummary,
    size: Dp = 40.dp,
    iconSize: Dp = 22.dp,
    enabled: Boolean = true,
) {
    val interaction = remember { MutableInteractionSource() }
    Box(
        modifier
            .size(size)
            .pressScale(interaction, 0.86f)
            .clip(androidx.compose.foundation.shape.CircleShape)
            .clickable(interaction, null, enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) { Glyph(icon, if (enabled) tint else tint.copy(alpha = 0.35f), size = iconSize) }
}

@Composable
fun TrackRow(
    track: Track,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    playing: Boolean = false,
    leadingNumber: Int? = null,
    showArt: Boolean = true,
    subtitle: String = listOf(track.artistText, track.album).filter { it.isNotBlank() }.joinToString(" · "),
    onLongClick: (() -> Unit)? = null,
    horizontalPadding: Dp = 16.dp,
    trailing: @Composable RowScope.() -> Unit = {},
) {
    val colors = MiuixTheme.colorScheme
    val interaction = remember { MutableInteractionSource() }
    val isPlayingNow = if (playing) appState().graph.player.state.collectAsState().value.isPlaying else false
    Row(
        modifier
            .fillMaxWidth()
            .combinedClickable(interaction, null, onClick = onClick, onLongClick = onLongClick)
            .padding(horizontal = horizontalPadding, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (leadingNumber != null) {
            Box(Modifier.width(28.dp), contentAlignment = Alignment.CenterStart) {
                if (playing && !showArt) {
                    PlayingBars(active = isPlayingNow, color = Accent)
                } else {
                    Text(
                        leadingNumber.toString(),
                        color = if (playing) Accent else colors.onSurfaceVariantSummary, fontSize = 14.sp,
                    )
                }
            }
        }
        if (showArt) {
            Box(Modifier.size(48.dp), contentAlignment = Alignment.Center) {
                Artwork(trackArtUrl(track), Modifier.fillMaxSize())
                if (playing) {
                    Box(
                        Modifier.fillMaxSize().clip(CoverShapeSmall).background(Color.Black.copy(alpha = 0.42f)),
                        contentAlignment = Alignment.Center,
                    ) {
                        PlayingBars(active = isPlayingNow, color = Color.White)
                    }
                }
            }
            Spacer(Modifier.width(12.dp))
        }
        Column(Modifier.weight(1f)) {
            Text(
                track.name, maxLines = 1, overflow = TextOverflow.Ellipsis, fontSize = 15.5.sp,
                color = if (playing) Accent else colors.onSurface, fontWeight = if (playing) FontWeight.Medium else FontWeight.Normal,
            )
            if (subtitle.isNotBlank()) {
                Text(subtitle, maxLines = 1, overflow = TextOverflow.Ellipsis, fontSize = 12.5.sp, color = colors.onSurfaceVariantSummary)
            }
        }
        if (track.favorite) Glyph(SpindleIcons.HeartFilled, Accent.copy(alpha = 0.85f), Modifier.padding(start = 6.dp), size = 14.dp)
        DownloadBadge(track.id)
        trailing()
    }
}

/** 曲目的下载状态小标记：已下载 / 下载中。 */
@Composable
fun DownloadBadge(trackId: String) {
    val graph = AppGraph.get(androidx.compose.ui.platform.LocalContext.current)
    val states by graph.downloads.states.collectAsState()
    val colors = MiuixTheme.colorScheme
    when (val s = states[trackId]) {
        top.finall.spindle.playback.DownloadState.Done ->
            Glyph(SpindleIcons.Downloaded, colors.onSurfaceVariantSummary, Modifier.padding(start = 6.dp), size = 14.dp)
        is top.finall.spindle.playback.DownloadState.Running ->
            Text("${(s.progress * 100).toInt()}%", fontSize = 11.sp, color = Accent, modifier = Modifier.padding(start = 6.dp))
        top.finall.spindle.playback.DownloadState.Queued ->
            Glyph(SpindleIcons.Download, colors.onSurfaceVariantSummary.copy(alpha = 0.5f), Modifier.padding(start = 6.dp), size = 14.dp)
        else -> {}
    }
}

@Composable
fun TrackMoreButton(track: Track, playlistId: String? = null, playlistIndex: Int? = null) {
    val app = appState()
    IconAction(SpindleIcons.More, { app.trackMenu = top.finall.spindle.ui.TrackMenu(track, playlistId, playlistIndex) }, size = 36.dp, iconSize = 20.dp)
}

@Composable
fun AlbumCard(album: Album, onClick: () -> Unit, modifier: Modifier = Modifier, subtitle: String = album.albumArtist) {
    val colors = MiuixTheme.colorScheme
    val interaction = remember { MutableInteractionSource() }
    Column(modifier.pressScale(interaction, 0.96f).clickable(interaction, null, onClick = onClick)) {
        Artwork(albumArtUrl(album), Modifier.fillMaxWidth().aspectRatio(1f), CoverShapeMedium)
        Spacer(Modifier.height(8.dp))
        Text(album.name, maxLines = 1, overflow = TextOverflow.Ellipsis, fontSize = 14.sp, color = colors.onSurface, fontWeight = FontWeight.Medium)
        Text(subtitle, maxLines = 1, overflow = TextOverflow.Ellipsis, fontSize = 12.sp, color = colors.onSurfaceVariantSummary)
    }
}

@Composable
fun ArtistRow(artist: Artist, onClick: () -> Unit, horizontalPadding: Dp = 16.dp) {
    val colors = MiuixTheme.colorScheme
    Row(
        Modifier.fillMaxWidth().clickable(onClick = onClick).padding(horizontal = horizontalPadding, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Artwork(artistArtUrl(artist), Modifier.size(48.dp), androidx.compose.foundation.shape.CircleShape, SpindleIcons.Artist)
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(artist.name, maxLines = 1, overflow = TextOverflow.Ellipsis, fontSize = 15.5.sp, color = colors.onSurface)
            val sub = listOfNotNull(
                artist.albumCount.takeIf { it > 0 }?.let { "$it 张专辑" },
                artist.trackCount.takeIf { it > 0 }?.let { "$it 首歌曲" },
            ).joinToString(" · ")
            if (sub.isNotBlank()) Text(sub, fontSize = 12.5.sp, color = colors.onSurfaceVariantSummary)
        }
        Glyph(SpindleIcons.ChevronRight, colors.onSurfaceVariantSummary.copy(alpha = 0.6f), size = 18.dp)
    }
}

/** 胶囊按钮：主按钮实心强调色，次按钮浅色底。 */
@Composable
fun PillButton(
    text: String,
    icon: ImageVector?,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    primary: Boolean = true,
) {
    val colors = MiuixTheme.colorScheme
    val interaction = remember { MutableInteractionSource() }
    val bg = if (primary) Accent else colors.surfaceContainer
    val fg = if (primary) Color.White else Accent
    Row(
        modifier
            .pressScale(interaction, 0.95f)
            .height(46.dp)
            .clip(androidx.compose.foundation.shape.RoundedCornerShape(50))
            .background(bg)
            .clickable(interaction, null, onClick = onClick)
            .padding(horizontal = 20.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        if (icon != null) { Glyph(icon, fg, size = 18.dp); Spacer(Modifier.width(8.dp)) }
        Text(text, color = fg, fontSize = 15.sp, fontWeight = FontWeight.Medium)
    }
}

@Composable
fun SectionHeader(title: String, modifier: Modifier = Modifier, action: String? = null, onAction: () -> Unit = {}) {
    val colors = MiuixTheme.colorScheme
    Row(modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp, top = 18.dp, bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(title, fontSize = 19.sp, fontWeight = FontWeight.SemiBold, color = colors.onBackground, modifier = Modifier.weight(1f))
        if (action != null) {
            Text(
                action, fontSize = 13.sp, color = colors.onSurfaceVariantSummary,
                modifier = Modifier.clip(androidx.compose.foundation.shape.RoundedCornerShape(50)).clickable(onClick = onAction).padding(horizontal = 8.dp, vertical = 4.dp),
            )
        }
    }
}

@Composable
fun EmptyState(text: String, modifier: Modifier = Modifier) {
    Box(modifier.fillMaxWidth().padding(vertical = 64.dp), contentAlignment = Alignment.Center) {
        Text(text, color = MiuixTheme.colorScheme.onSurfaceVariantSummary, fontSize = 14.sp)
    }
}

/** 白色圆角卡片容器（HyperOS 列表分组）。 */
@Composable
fun CardSection(modifier: Modifier = Modifier, content: @Composable () -> Unit) {
    Column(
        modifier.fillMaxWidth().padding(horizontal = 12.dp).clip(CardShape).background(MiuixTheme.colorScheme.surfaceContainer).padding(vertical = 6.dp),
    ) { content() }
}

val ListBottomPadding = PaddingValues(bottom = 180.dp)

fun scrimBrush(color: Color) = Brush.verticalGradient(listOf(Color.Transparent, color))
