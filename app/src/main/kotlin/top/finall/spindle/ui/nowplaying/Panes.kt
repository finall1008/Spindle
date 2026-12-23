package top.finall.spindle.ui.nowplaying

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.launch
import sh.calvin.reorderable.ReorderableItem
import sh.calvin.reorderable.rememberReorderableLazyListState
import top.finall.spindle.data.LyricLine
import top.finall.spindle.data.Track
import top.finall.spindle.playback.QueueEntry
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.Artwork
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.trackArtUrl
import top.yukonga.miuix.kmp.basic.Text
import kotlin.math.abs

private val OnArt = Color.White
private val OnArtDim = Color.White.copy(alpha = 0.6f)

/** 上下边缘渐隐。 */
private fun Modifier.fadingEdges(): Modifier = this
    .graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }
    .drawWithContent {
        drawContent()
        drawRect(
            Brush.verticalGradient(0f to Color.Transparent, 0.08f to Color.Black, 0.88f to Color.Black, 1f to Color.Transparent),
            blendMode = BlendMode.DstIn,
        )
    }

@Composable
fun LyricsPane(t: Track, positionMs: Long, modifier: Modifier = Modifier) {
    val app = appState()
    val lyrics by produceState<List<LyricLine>?>(initialValue = null, t.id) { value = app.graph.library.lyrics(t) ?: emptyList() }
    val lines = lyrics
    Box(modifier.fillMaxWidth()) {
        when {
            lines == null -> {}
            lines.isEmpty() -> Text(
                if (t.lyricsStreamIndex == null) "暂无歌词" else "歌词加载失败",
                color = OnArtDim, fontSize = 16.sp, modifier = Modifier.align(Alignment.Center),
            )
            else -> LyricsList(lines, positionMs) { app.graph.player.seekTo(it) }
        }
    }
}

@Composable
private fun LyricsList(lines: List<LyricLine>, positionMs: Long, onSeek: (Long) -> Unit) {
    val timed = lines.any { it.timeMs != null }
    // 提前 150ms 高亮，抵消渲染延迟
    val current = if (!timed) -1 else lines.indexOfLast { (it.timeMs ?: 0) <= positionMs + 150 }.coerceAtLeast(0)
    val listState = rememberLazyListState()
    // 只有用户手动拖动才暂停自动跟随；程序滚动不算
    var userScrolling by remember { mutableStateOf(false) }
    LaunchedEffect(listState) {
        var resume: kotlinx.coroutines.Job? = null
        listState.interactionSource.interactions.collect { i ->
            when (i) {
                is androidx.compose.foundation.interaction.DragInteraction.Start -> { resume?.cancel(); userScrolling = true }
                is androidx.compose.foundation.interaction.DragInteraction.Stop,
                is androidx.compose.foundation.interaction.DragInteraction.Cancel -> {
                    resume?.cancel()
                    resume = launch { kotlinx.coroutines.delay(3000); userScrolling = false }
                }
            }
        }
    }
    LaunchedEffect(current, userScrolling) {
        if (timed && !userScrolling && current >= 0) {
            val viewport = listState.layoutInfo.viewportSize.height
            listState.animateScrollToItem(current, -(viewport * 0.32f).toInt())
        }
    }
    LazyColumn(
        state = listState,
        modifier = Modifier.fillMaxSize().fadingEdges(),
        contentPadding = PaddingValues(top = 24.dp, bottom = 240.dp),
    ) {
        itemsIndexed(lines) { i, line ->
            val active = i == current
            val alpha by animateFloatAsState(if (!timed || active) 1f else if (abs(i - current) == 1) 0.5f else 0.32f, tween(400), label = "a")
            val scale by animateFloatAsState(if (active) 1f else 0.94f, tween(400), label = "s")
            Text(
                line.text.ifBlank { "♪" },
                color = OnArt.copy(alpha = alpha),
                fontSize = 23.sp, lineHeight = 31.sp,
                fontWeight = FontWeight.SemiBold,
                modifier = Modifier.fillMaxWidth()
                    .graphicsLayer { scaleX = scale; scaleY = scale; transformOrigin = androidx.compose.ui.graphics.TransformOrigin(0f, 0.5f) }
                    .clip(RoundedCornerShape(12.dp))
                    .clickable(enabled = line.timeMs != null) { line.timeMs?.let(onSeek) }
                    .padding(horizontal = 4.dp, vertical = 9.dp),
            )
        }
    }
}

@Composable
fun QueuePane(modifier: Modifier = Modifier) {
    val app = appState()
    val player = app.graph.player
    val state by player.state.collectAsState()
    val snap by app.graph.library.snapshot.collectAsState()
    val items = remember { mutableStateListOf<QueueEntry>() }
    var dragging by remember { mutableStateOf(false) }
    var dragFrom by remember { mutableStateOf(-1) }
    LaunchedEffect(state.queue, dragging) { if (!dragging) { items.clear(); items.addAll(state.queue) } }

    val listState = rememberLazyListState()
    LaunchedEffect(Unit) { if (state.index > 0) listState.scrollToItem((state.index - 1).coerceAtLeast(0)) }
    val reorder = rememberReorderableLazyListState(listState) { from, to ->
        val fi = items.indexOfFirst { it.mediaId == from.key }
        val ti = items.indexOfFirst { it.mediaId == to.key }
        if (fi >= 0 && ti >= 0) items.add(ti, items.removeAt(fi))
    }
    val upcoming = (state.queue.size - state.index - 1).coerceAtLeast(0)
    val remainingMs = state.queue.drop(state.index + 1).sumOf { snap.tracks[it.trackId]?.durationMs ?: 0 }

    Column(modifier.fillMaxWidth()) {
        Column(Modifier.fillMaxWidth().padding(top = 4.dp, bottom = 8.dp)) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text("播放队列", color = OnArt, fontSize = 17.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                QueueChip(SpindleIcons.Shuffle, "随机", state.shuffle) { player.toggleShuffle() }
                if (state.shuffle) {
                    Spacer(Modifier.width(6.dp))
                    QueueChip(SpindleIcons.Refresh, "重洗", false) { player.reshuffle() }
                }
                Spacer(Modifier.width(6.dp))
                QueueChip(SpindleIcons.Delete, "清空", false) { player.clearUpcoming() }
            }
            Spacer(Modifier.height(4.dp))
            Text(
                "共 ${state.queue.size} 首 · 接下来 $upcoming 首 · ${top.finall.spindle.ui.components.formatTotal(remainingMs)}",
                color = OnArtDim, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.fillMaxWidth(),
            )
        }
        LazyColumn(state = listState, modifier = Modifier.fillMaxWidth().weight(1f).fadingEdges(), contentPadding = PaddingValues(vertical = 8.dp)) {
            itemsIndexed(items, key = { _, e -> e.mediaId }) { _, e ->
                ReorderableItem(reorder, key = e.mediaId) { isDragging ->
                    val t = snap.tracks[e.trackId]
                    val isCurrent = e.mediaId == state.current?.mediaId
                    val bg by animateFloatAsState(if (isDragging) 0.18f else if (isCurrent) 0.1f else 0f, label = "qbg")
                    SwipeToRemove(onRemove = { state.queue.indexOfFirst { it.mediaId == e.mediaId }.takeIf { it >= 0 }?.let(player::removeQueueItem) }) {
                        Row(
                            Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(Color.White.copy(alpha = bg))
                                .clickable { state.queue.indexOfFirst { it.mediaId == e.mediaId }.takeIf { it >= 0 }?.let(player::skipTo) }
                                .padding(start = 8.dp, top = 6.dp, bottom = 6.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            val past = state.queue.indexOfFirst { it.mediaId == e.mediaId } < state.index
                            Box(Modifier.graphicsLayer { alpha = if (past) 0.45f else 1f }) {
                                Artwork(t?.let { trackArtUrl(it, 120) }, Modifier.size(42.dp), RoundedCornerShape(9.dp))
                            }
                            Spacer(Modifier.width(12.dp))
                            Column(Modifier.weight(1f).graphicsLayer { alpha = if (past) 0.5f else 1f }) {
                                Text(t?.name ?: "未知曲目", color = OnArt, fontSize = 15.sp, fontWeight = if (isCurrent) FontWeight.SemiBold else FontWeight.Normal, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(t?.artistText ?: "", color = OnArtDim, fontSize = 12.5.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            }
                            if (isCurrent) Glyph(if (state.isPlaying) SpindleIcons.Play else SpindleIcons.Pause, OnArt, Modifier.padding(horizontal = 6.dp), 14.dp)
                            Box(
                                Modifier.size(44.dp).draggableHandle(
                                    onDragStarted = { dragging = true; dragFrom = state.queue.indexOfFirst { it.mediaId == e.mediaId } },
                                    onDragStopped = {
                                        val to = items.indexOfFirst { it.mediaId == e.mediaId }
                                        if (dragFrom >= 0 && to >= 0) player.moveQueueItem(dragFrom, to)
                                        dragging = false
                                    },
                                ),
                                contentAlignment = Alignment.Center,
                            ) { Glyph(SpindleIcons.Drag, OnArtDim, size = 20.dp) }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun QueueChip(icon: androidx.compose.ui.graphics.vector.ImageVector, label: String, active: Boolean, onClick: () -> Unit) {
    Row(
        Modifier.clip(RoundedCornerShape(50)).background(Color.White.copy(alpha = if (active) 0.28f else 0.12f))
            .clickable(onClick = onClick).padding(horizontal = 10.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Glyph(icon, OnArt, size = 14.dp)
        Spacer(Modifier.width(4.dp))
        Text(label, color = OnArt, fontSize = 12.sp)
    }
}

/** 左滑移除。 */
@Composable
private fun SwipeToRemove(onRemove: () -> Unit, content: @Composable () -> Unit) {
    val offset = remember { Animatable(0f) }
    val scope = rememberCoroutineScope()
    var width by remember { mutableStateOf(1f) }
    val removeAlpha by animateFloatAsState(if (offset.value < -60f) 1f else 0f, label = "ra")
    Box(
        Modifier.fillMaxWidth().onSizeChanged { width = it.width.toFloat() }.pointerInput(Unit) {
            detectHorizontalDragGestures(
                onDragEnd = {
                    scope.launch {
                        if (offset.value < -width * 0.35f) {
                            offset.animateTo(-width, tween(160)); onRemove(); offset.snapTo(0f)
                        } else offset.animateTo(0f)
                    }
                },
                onHorizontalDrag = { change, d ->
                    val next = (offset.value + d).coerceAtMost(0f)
                    change.consume(); scope.launch { offset.snapTo(next) }
                },
            )
        },
    ) {
        Row(Modifier.matchParentSize().padding(end = 20.dp), horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.graphicsLayer { alpha = removeAlpha }) { Glyph(SpindleIcons.Delete, Color(0xFFFF6B6B), size = 20.dp) }
        }
        Box(Modifier.graphicsLayer { translationX = offset.value }) { content() }
    }
}
