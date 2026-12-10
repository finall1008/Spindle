package top.finall.spindle.ui.nowplaying

import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.foundation.shape.GenericShape
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.basicMarquee
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.ColorMatrix
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.media3.common.Player
import coil3.compose.AsyncImage
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import top.finall.spindle.data.Track
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.TrackMenu
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.AnchoredMenu
import top.finall.spindle.ui.components.Artwork
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.IconAction
import top.finall.spindle.ui.components.MenuItem
import top.finall.spindle.ui.components.formatDuration
import top.finall.spindle.ui.components.pressScale
import top.finall.spindle.ui.components.qualityLabel
import top.finall.spindle.ui.components.trackArtUrl
import top.finall.spindle.ui.screens.clickableNoRipple
import top.yukonga.miuix.kmp.basic.Text
import kotlin.math.abs

enum class NowPlayingMode { Cover, Lyrics, Queue }

private val OnArt = Color.White
private val OnArtDim = Color.White.copy(alpha = 0.62f)
private val CoverShape = com.aritxonly.teak.common.chrome.TeakContinuousCornerShape(22.dp)

/** 展开进度：0 = 收在唱片按钮里，1 = 完全展开。封面据此从唱片位置飞出。 */
internal val LocalRevealProgress = compositionLocalOf<() -> Float> { { 1f } }

@Composable
fun NowPlayingScreen(open: Boolean, onClose: () -> Unit, onVisibleChange: (Boolean) -> Unit = {}) {
    val app = appState()
    val state by app.graph.player.state.collectAsState()
    val snap by app.graph.library.snapshot.collectAsState()
    val track = state.current?.let { snap.tracks[it.trackId] }
    val scope = rememberCoroutineScope()
    val dragY = remember { Animatable(0f) }
    val reveal = remember { Animatable(0f) }
    var mounted by remember { mutableStateOf(false) }
    val visible = open && track != null

    DisposableEffect(visible) {
        onVisibleChange(visible)
        onDispose { if (visible) onVisibleChange(false) }
    }

    LaunchedEffect(visible) {
        if (visible) {
            mounted = true
            dragY.snapTo(0f)
            reveal.animateTo(1f, spring(dampingRatio = 0.9f, stiffness = 260f))
        } else if (mounted) {
            reveal.animateTo(0f, tween(340, easing = FastOutSlowInEasing))
            mounted = false
        }
    }
    BackHandler(open) { onClose() }
    if (!mounted) return
    val t = track ?: return
    val disc = app.discBounds

    BoxWithConstraints(
        Modifier.fillMaxSize()
            // 以唱片按钮为圆心的圆形展开 / 收回
            .graphicsLayer {
                val p = reveal.value
                if (p < 0.999f) {
                    val c = if (disc == Rect.Zero) Offset(size.width / 2, size.height) else disc.center
                    val far = maxOf(
                        (c - Offset(0f, 0f)).getDistance(), (c - Offset(size.width, 0f)).getDistance(),
                        (c - Offset(0f, size.height)).getDistance(), (c - Offset(size.width, size.height)).getDistance(),
                    )
                    val r0 = if (disc == Rect.Zero) 0f else disc.width / 2
                    val r = r0 + (far - r0) * p.coerceIn(0f, 1f)
                    shape = GenericShape { _, _ -> addOval(Rect(c, r)) }
                    clip = true
                } else clip = false
            }
            .graphicsLayer {
                translationY = dragY.value
                val p = (dragY.value / size.height).coerceIn(0f, 1f)
                scaleX = 1f - p * 0.08f; scaleY = 1f - p * 0.08f
                shape = RoundedCornerShape((p * 160).dp)
                clip = p > 0f
            }
            .pointerInput(Unit) {
                detectVerticalDragGestures(
                    onDragEnd = {
                        scope.launch {
                            if (dragY.value > size.height * 0.18f) onClose() else dragY.animateTo(0f, spring(dampingRatio = 0.8f))
                        }
                    },
                    onVerticalDrag = { change, d ->
                        if (dragY.value + d >= 0f) { change.consume(); scope.launch { dragY.snapTo(dragY.value + d) } }
                    },
                )
            },
    ) {
        CompositionLocalProvider(LocalRevealProgress provides { reveal.value }) {
            ArtBackground(t, playing = state.isPlaying)
            Box(Modifier.fillMaxSize().graphicsLayer { alpha = ((reveal.value - 0.15f) / 0.5f).coerceIn(0f, 1f) }) {
                NowPlayingContent(t, onClose)
            }
        }
    }
}

/** 标题走马灯右侧边缘柔和渐隐（保留左侧首字母锐利与下方副标题对齐）。 */
private fun Modifier.trailingFadingEdge(): Modifier = this
    .graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }
    .drawWithContent {
        drawContent()
        drawRect(
            Brush.horizontalGradient(
                0f to Color.Black,
                0.93f to Color.Black,
                1f to Color.Transparent,
            ),
            blendMode = BlendMode.DstIn,
        )
    }

@Composable
private fun ArtBackground(t: Track, playing: Boolean) {
    val url = trackArtUrl(t, 300)
    val drift = remember { Animatable(0f) }
    LaunchedEffect(playing) {
        if (playing) while (isActive) {
            drift.animateTo(drift.value + 360f, tween(28_000, easing = LinearEasing))
            drift.snapTo(drift.value % 360f)
        }
    }
    val vivid = remember { ColorFilter.colorMatrix(ColorMatrix().apply { setToSaturation(1.38f) }) }
    Box(Modifier.fillMaxSize().background(Color(0xFF16161A))) {
        Crossfade(url, animationSpec = tween(700), label = "bg") { u ->
            Box(Modifier.fillMaxSize()) {
                AsyncImage(
                    model = u, contentDescription = null, contentScale = ContentScale.Crop,
                    colorFilter = vivid,
                    modifier = Modifier.fillMaxSize().graphicsLayer { scaleX = 1.55f; scaleY = 1.55f }.blur(110.dp),
                )
                AsyncImage(
                    model = u, contentDescription = null, contentScale = ContentScale.Crop,
                    colorFilter = vivid,
                    modifier = Modifier.fillMaxSize().graphicsLayer {
                        scaleX = 1.95f
                        scaleY = 1.95f
                        rotationZ = drift.value
                        alpha = 0.42f
                    }.blur(120.dp),
                )
            }
        }
        Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.32f)))
        Box(
            Modifier.fillMaxSize().background(
                Brush.verticalGradient(
                    0f to Color.Black.copy(alpha = 0.42f),
                    0.28f to Color.Black.copy(alpha = 0.14f),
                    0.55f to Color.Transparent,
                    1f to Color.Black.copy(alpha = 0.5f),
                ),
            ),
        )
    }
}

@Composable
private fun NowPlayingContent(t: Track, onClose: () -> Unit) {
    val app = appState()
    val player = app.graph.player
    val state by player.state.collectAsState()
    var mode by rememberSaveable { mutableStateOf(NowPlayingMode.Cover) }
    val position = rememberPosition(player, state.isPlaying, 200)
    val sleepAt by player.sleepAt.collectAsState()

    Column(
        Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().padding(horizontal = 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        // 顶栏
        Row(Modifier.fillMaxWidth().height(52.dp), verticalAlignment = Alignment.CenterVertically) {
            IconAction(SpindleIcons.ChevronDown, onClose, tint = OnArt, size = 42.dp, iconSize = 26.dp)
            Spacer(Modifier.weight(1f))
            Box(
                Modifier.width(36.dp).height(5.dp).clip(RoundedCornerShape(50)).background(Color.White.copy(alpha = 0.35f)),
            )
            Spacer(Modifier.weight(1f))
            IconAction(SpindleIcons.More, { app.trackMenu = TrackMenu(t, queueIndex = state.index) }, tint = OnArt, size = 42.dp)
        }

        Box(Modifier.weight(1f).fillMaxWidth()) {
            AnimatedContent(
                targetState = mode,
                transitionSpec = { fadeIn(tween(260)) togetherWith fadeOut(tween(200)) },
                label = "mode",
            ) { m ->
                when (m) {
                    NowPlayingMode.Cover -> CoverPane(t, state.isPlaying)
                    NowPlayingMode.Lyrics -> Column {
                        CompactHeader(t)
                        LyricsPane(t, position, Modifier.weight(1f))
                    }
                    NowPlayingMode.Queue -> Column {
                        CompactHeader(t)
                        QueuePane(Modifier.weight(1f))
                    }
                }
            }
        }

        SeekBar(position, t.durationMs.takeIf { it > 0 } ?: state.durationMs, t.qualityLabel()) { player.seekTo(it) }
        Spacer(Modifier.height(6.dp))
        Controls(state.isPlaying, state.shuffle, state.repeat)
        Spacer(Modifier.height(10.dp))
        Row(Modifier.fillMaxWidth().padding(bottom = 8.dp), horizontalArrangement = Arrangement.SpaceEvenly, verticalAlignment = Alignment.CenterVertically) {
            ModeButton(SpindleIcons.Lyrics, mode == NowPlayingMode.Lyrics) { mode = if (mode == NowPlayingMode.Lyrics) NowPlayingMode.Cover else NowPlayingMode.Lyrics }
            AnchoredMenu(items = {
                val now = System.currentTimeMillis()
                buildList {
                    listOf(15, 30, 45, 60, 90).forEach { min -> add(MenuItem("$min 分钟后停止") { player.setSleepTimer(min * 60_000L) }) }
                    if (sleepAt != null) add(MenuItem("取消定时（剩 ${((sleepAt!! - now) / 60_000).coerceAtLeast(0) + 1} 分钟）", danger = true) { player.setSleepTimer(null) })
                }
            }) { openMenu -> ModeButton(SpindleIcons.Timer, sleepAt != null, openMenu) }
            ModeButton(if (t.favorite) SpindleIcons.HeartFilled else SpindleIcons.Heart, t.favorite) { app.graph.library.setFavorite(t.id, !t.favorite) }
            ModeButton(SpindleIcons.Queue, mode == NowPlayingMode.Queue) { mode = if (mode == NowPlayingMode.Queue) NowPlayingMode.Cover else NowPlayingMode.Queue }
        }
    }
}

@Composable
private fun ModeButton(icon: androidx.compose.ui.graphics.vector.ImageVector, active: Boolean, onClick: () -> Unit) {
    val interaction = remember { MutableInteractionSource() }
    val bg by animateFloatAsState(if (active) 0.22f else 0f, label = "bg")
    Box(
        Modifier.size(44.dp).pressScale(interaction, 0.86f).clip(CircleShape).background(Color.White.copy(alpha = bg))
            .clickable(interaction, null, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) { Glyph(icon, if (active) OnArt else OnArtDim, size = 22.dp) }
}

@Composable
private fun CoverPane(t: Track, playing: Boolean) {
    val app = appState()
    val player = app.graph.player
    val scope = rememberCoroutineScope()
    val swipe = remember { Animatable(0f) }
    val scale by animateFloatAsState(if (playing) 1f else 0.84f, spring(dampingRatio = 0.62f, stiffness = 260f), label = "cover")
    val shadow by animateDpAsState(if (playing) 36.dp else 14.dp, label = "shadow")

    Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally) {
        Box(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
            val revealProgress = LocalRevealProgress.current
            val disc = app.discBounds
            var coverBounds by remember { mutableStateOf(Rect.Zero) }
            Crossfade(t.id, animationSpec = tween(320), label = "art") { _ ->
                val small = trackArtUrl(t, 200)
                val big = trackArtUrl(t, 1000)
                val context = androidx.compose.ui.platform.LocalContext.current
                // 先用唱片按钮已加载的小图占位，大图到了再替换，展开时不会出现空白
                val request = remember(big, small) {
                    coil3.request.ImageRequest.Builder(context).data(big)
                        .apply { small?.let { placeholderMemoryCacheKey(it) } }
                        .build()
                }
                AsyncImage(
                    model = request, contentDescription = null, contentScale = ContentScale.Crop,
                    modifier = Modifier.widthIn(max = 420.dp).fillMaxWidth().aspectRatio(1f)
                        .onGloballyPositioned { coverBounds = it.boundsInWindow() }
                        .graphicsLayer {
                            // 封面从唱片按钮处弹出：位移 + 缩放 + 圆形渐变为圆角方形
                            val p = revealProgress().coerceIn(0f, 1.05f)
                            val fly = if (disc != Rect.Zero && coverBounds != Rect.Zero) 1f - p.coerceAtMost(1f) else 0f
                            val start = if (coverBounds.width > 0f) disc.width / coverBounds.width else 1f
                            val s = scale * (start + (1f - start) * (1f - fly))
                            scaleX = s; scaleY = s
                            translationX = swipe.value + (disc.center.x - coverBounds.center.x) * fly
                            translationY = (disc.center.y - coverBounds.center.y) * fly
                            rotationZ = swipe.value / 120f
                            // 还没量到位置的第一帧先不画，避免在终点闪一下
                            alpha = if (disc != Rect.Zero && coverBounds == Rect.Zero) 0f
                                else 1f - (abs(swipe.value) / 900f).coerceAtMost(0.6f)
                            shape = if (fly > 0.01f) RoundedCornerShape(percent = (50 * fly).toInt().coerceIn(0, 50)) else CoverShape
                            clip = true
                            shadowElevation = shadow.toPx()
                            ambientShadowColor = Color.Black; spotShadowColor = Color.Black
                        }
                        .background(Color.White.copy(alpha = 0.08f))
                        .pointerInput(Unit) {
                            detectHorizontalDragGestures(
                                onDragEnd = {
                                    scope.launch {
                                        val x = swipe.value
                                        if (abs(x) > size.width * 0.25f) {
                                            swipe.animateTo(if (x < 0) -size.width.toFloat() else size.width.toFloat(), tween(160))
                                            if (x < 0) player.next() else player.previous()
                                            swipe.snapTo(0f)
                                        } else swipe.animateTo(0f, spring(dampingRatio = 0.7f))
                                    }
                                },
                                onHorizontalDrag = { change, d -> change.consume(); scope.launch { swipe.snapTo(swipe.value + d) } },
                            )
                        },
                )
            }
        }
        // 标题区
        Row(Modifier.fillMaxWidth().padding(top = 8.dp, bottom = 14.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(
                    t.name, color = OnArt, fontSize = 23.sp, fontWeight = FontWeight.SemiBold, maxLines = 1,
                    modifier = Modifier.fillMaxWidth().trailingFadingEdge().basicMarquee(iterations = Int.MAX_VALUE, initialDelayMillis = 2500),
                )
                Spacer(Modifier.height(2.dp))
                Text(
                    t.artistText, color = OnArtDim, fontSize = 16.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.clickableNoRipple {
                        (t.artistIds.firstOrNull() ?: t.albumArtistId)?.let { app.push(Route.Artist(it)) }
                    },
                )
                if (t.album.isNotBlank()) Text(
                    t.album, color = OnArtDim.copy(alpha = 0.5f), fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.clickableNoRipple { t.albumId?.let { app.push(Route.Album(it)) } },
                )
            }
        }
    }
}

@Composable
private fun CompactHeader(t: Track) {
    Row(Modifier.fillMaxWidth().padding(vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        Artwork(trackArtUrl(t, 200), Modifier.size(56.dp), com.aritxonly.teak.common.chrome.TeakContinuousCornerShape(12.dp))
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(t.name, color = OnArt, fontSize = 17.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(t.artistText, color = OnArtDim, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

@Composable
private fun SeekBar(position: Long, duration: Long, quality: String, onSeek: (Long) -> Unit) {
    var dragging by remember { mutableStateOf(false) }
    var dragFraction by remember { mutableFloatStateOf(0f) }
    // 松手后保持在目标位置，直到播放器确认跳转（或 3 秒超时），避免进度条闪回旧位置
    var pendingSeek by remember { mutableStateOf<Long?>(null) }
    LaunchedEffect(pendingSeek) { if (pendingSeek != null) { kotlinx.coroutines.delay(3000); pendingSeek = null } }
    pendingSeek?.let { target -> if (kotlin.math.abs(position - target) < 1500) pendingSeek = null }
    val shownPosition = pendingSeek ?: position
    val seek: (Long) -> Unit = { ms -> pendingSeek = ms; onSeek(ms) }
    val fraction = if (dragging) dragFraction else if (duration > 0) (shownPosition.toFloat() / duration).coerceIn(0f, 1f) else 0f
    val height by animateDpAsState(if (dragging) 10.dp else 5.dp, spring(dampingRatio = 0.7f), label = "bar")
    Column(Modifier.fillMaxWidth()) {
        Box(
            Modifier.fillMaxWidth().height(28.dp)
                .pointerInput(duration) {
                    detectTapGestures { o -> if (duration > 0) seek((o.x / size.width * duration).toLong()) }
                }
                .pointerInput(duration) {
                    detectDragGestures(
                        onDragStart = { o -> dragging = true; dragFraction = (o.x / size.width).coerceIn(0f, 1f) },
                        onDragEnd = { dragging = false; if (duration > 0) seek((dragFraction * duration).toLong()) },
                        onDragCancel = { dragging = false },
                        onDrag = { change, d -> change.consume(); dragFraction = (dragFraction + d.x / size.width).coerceIn(0f, 1f) },
                    )
                },
            contentAlignment = Alignment.Center,
        ) {
            Canvas(Modifier.fillMaxWidth().height(height)) {
                val r = CornerRadius(size.height / 2, size.height / 2)
                drawRoundRect(Color.White.copy(alpha = 0.22f), cornerRadius = r)
                drawRoundRect(Color.White.copy(alpha = if (dragging) 1f else 0.88f), size = Size(size.width * fraction, size.height), cornerRadius = r)
            }
        }
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            val shown = if (dragging) (dragFraction * duration).toLong() else shownPosition
            val timeStyle = remember { TextStyle(fontSize = 12.sp, fontFeatureSettings = "tnum") }
            Text(formatDuration(shown), color = OnArtDim, style = timeStyle, modifier = Modifier.width(56.dp))
            Box(Modifier.weight(1f), contentAlignment = Alignment.Center) {
                if (quality.isNotBlank()) Text(
                    quality, color = OnArtDim, fontSize = 10.5.sp, fontWeight = FontWeight.Medium, maxLines = 1,
                    modifier = Modifier.clip(RoundedCornerShape(50)).background(Color.White.copy(alpha = 0.12f)).padding(horizontal = 9.dp, vertical = 2.dp),
                )
            }
            Text(
                "-" + formatDuration((duration - shown).coerceAtLeast(0)), color = OnArtDim, style = timeStyle,
                modifier = Modifier.width(56.dp), textAlign = androidx.compose.ui.text.style.TextAlign.End,
            )
        }
    }
}

@Composable
private fun Controls(playing: Boolean, shuffle: Boolean, repeat: Int) {
    val player = appState().graph.player
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
        ToggleIcon(SpindleIcons.Shuffle, shuffle) { player.toggleShuffle() }
        IconAction(SpindleIcons.Previous, { player.previous() }, tint = OnArt, size = 60.dp, iconSize = 34.dp)
        val interaction = remember { MutableInteractionSource() }
        Box(
            Modifier.size(78.dp).pressScale(interaction, 0.88f).clip(CircleShape)
                .clickable(interaction, null) { player.togglePlay() },
            contentAlignment = Alignment.Center,
        ) {
            AnimatedContent(playing, transitionSpec = { (scaleIn(initialScale = 0.6f) + fadeIn()) togetherWith (scaleOut(targetScale = 0.6f) + fadeOut()) }, label = "pp") { p ->
                Glyph(if (p) SpindleIcons.Pause else SpindleIcons.Play, OnArt, size = 52.dp)
            }
        }
        IconAction(SpindleIcons.Next, { player.next() }, tint = OnArt, size = 60.dp, iconSize = 34.dp)
        ToggleIcon(if (repeat == Player.REPEAT_MODE_ONE) SpindleIcons.RepeatOne else SpindleIcons.Repeat, repeat != Player.REPEAT_MODE_OFF) { player.cycleRepeat() }
    }
}

@Composable
private fun ToggleIcon(icon: androidx.compose.ui.graphics.vector.ImageVector, active: Boolean, onClick: () -> Unit) {
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        IconAction(icon, onClick, tint = if (active) OnArt else OnArt.copy(alpha = 0.42f), size = 46.dp, iconSize = 22.dp)
        Box(Modifier.offset(y = (-6).dp).size(4.dp).clip(CircleShape).background(if (active) OnArt else Color.Transparent))
    }
}
