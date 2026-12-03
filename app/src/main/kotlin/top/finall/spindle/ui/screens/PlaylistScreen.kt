package top.finall.spindle.ui.screens

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.state.ToggleableState
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.chrome.TeakTopGlassButton
import com.aritxonly.teak.common.material.TeakGlassSurface
import kotlinx.coroutines.launch
import sh.calvin.reorderable.ReorderableItem
import sh.calvin.reorderable.rememberReorderableLazyListState
import top.finall.spindle.data.SyncState
import top.finall.spindle.data.TrackSortKey
import top.finall.spindle.data.userMessage
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.AnchoredMenu
import top.finall.spindle.ui.components.CardShape
import top.finall.spindle.ui.components.EmptyState
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.ListPage
import top.finall.spindle.ui.components.MenuItem
import top.finall.spindle.ui.components.PillButton
import top.finall.spindle.ui.components.TrackMoreButton
import top.finall.spindle.ui.components.TrackRow
import top.finall.spindle.ui.components.formatTotal
import top.finall.spindle.ui.sheets.ConfirmDialog
import top.finall.spindle.ui.sheets.TextInputDialog
import top.yukonga.miuix.kmp.basic.Checkbox
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.theme.MiuixTheme

private data class EditRow(val key: Long, val trackId: String)

private val PlaylistSortKeys = listOf(
    TrackSortKey.Title, TrackSortKey.Artist, TrackSortKey.Album, TrackSortKey.AlbumArtist, TrackSortKey.Year,
    TrackSortKey.DateAdded, TrackSortKey.PlayCount, TrackSortKey.LastPlayed, TrackSortKey.Duration,
    TrackSortKey.Genre, TrackSortKey.Path, TrackSortKey.Random,
)

@Composable
fun PlaylistScreen(id: String) {
    val app = appState()
    val lib = app.graph.library
    val snap by lib.snapshot.collectAsState()
    val pending by lib.pending.collectAsState()
    val sync by lib.syncState.collectAsState()
    val player by app.graph.player.state.collectAsState()
    val colors = MiuixTheme.colorScheme
    val playlist = snap.playlists.firstOrNull { it.id == id }
    val ids = pending.playlists[id]?.desired ?: playlist?.entries?.map { it.trackId } ?: emptyList()
    val tracks = remember(ids, snap) { lib.tracks(ids) }
    val scope = rememberCoroutineScope()

    var editing by remember { mutableStateOf(false) }
    val rows = remember { mutableStateListOf<EditRow>() }
    val selected = remember { mutableStateListOf<Long>() }
    var sortDesc by remember { mutableStateOf(false) }
    var renaming by remember { mutableStateOf(false) }
    var deleting by remember { mutableStateOf(false) }
    var confirmSort by remember { mutableStateOf<TrackSortKey?>(null) }

    // 进入编辑模式时生成稳定 key（同一首歌可能出现多次）
    LaunchedEffect(editing, ids) {
        if (editing && rows.map { it.trackId } != ids) {
            var k = 0L
            rows.clear(); rows.addAll(ids.map { EditRow(k++, it) })
            selected.clear()
        }
    }

    val listState = rememberLazyListState()
    val reorder = rememberReorderableLazyListState(listState) { from, to ->
        val fi = rows.indexOfFirst { it.key == from.key }
        val ti = rows.indexOfFirst { it.key == to.key }
        if (fi >= 0 && ti >= 0) rows.add(ti, rows.removeAt(fi))
    }

    if (playlist == null) {
        ListPage("歌单", onBack = { app.back() }) { item { EmptyState("播放列表不存在或已删除") } }
        return
    }

    val pendingHere = id in pending.playlists
    val statusText = when {
        pendingHere && sync is SyncState.Running -> (sync as SyncState.Running).message
        pendingHere && sync is SyncState.Failed -> (sync as SyncState.Failed).message
        pendingHere -> "等待写回服务器…"
        else -> null
    }

    ListPage(
        title = playlist.name,
        onBack = { if (editing) editing = false else app.back() },
        listState = listState,
        showTitle = false,
        actions = {
            if (editing) {
                TeakTopGlassButton(onClick = { editing = false }) { Glyph(SpindleIcons.Check, Accent, size = 22.dp) }
            } else {
                AnchoredMenu(items = {
                    PlaylistSortKeys.map { k -> MenuItem("按${k.label}排序", SpindleIcons.Sort) { confirmSort = k } } +
                        MenuItem(if (sortDesc) "当前：降序" else "当前：升序", checked = sortDesc) { sortDesc = !sortDesc }
                }) { open ->
                    TeakTopGlassButton(onClick = open) { Glyph(SpindleIcons.Sort, colors.onSurface, size = 22.dp) }
                }
                Spacer(Modifier.width(8.dp))
                AnchoredMenu(items = {
                    buildList {
                        val pinned = app.graph.settings.isPinned(id)
                        add(MenuItem(if (pinned) "从首页取消固定" else "固定到首页", SpindleIcons.Pin) { app.graph.settings.togglePinned(id) })
                        add(MenuItem("编辑 / 排序", SpindleIcons.Edit) { editing = true })
                        add(MenuItem("全部加入队列", SpindleIcons.AddQueue) { app.graph.player.enqueue(tracks) })
                        add(MenuItem("下载全部", SpindleIcons.Download) { app.graph.downloads.enqueue(tracks); app.toast("已加入下载队列") })
                        add(MenuItem("重命名", SpindleIcons.Edit) { renaming = true })
                        if (playlist.canDelete) add(MenuItem("删除歌单", SpindleIcons.Delete, danger = true) { deleting = true })
                    }
                }) { open ->
                    TeakTopGlassButton(onClick = open) { Glyph(SpindleIcons.More, colors.onSurface, size = 22.dp) }
                }
            }
        },
        overlay = {
            AnimatedVisibility(
                visible = editing,
                modifier = Modifier.align(Alignment.BottomCenter),
                enter = slideInVertically { it } + fadeIn(), exit = slideOutVertically { it } + fadeOut(),
            ) {
                EditBar(
                    bottomInset = if (player.current != null) 72.dp else 0.dp,
                    selectedCount = selected.size,
                    allSelected = selected.size == rows.size && rows.isNotEmpty(),
                    onSelectAll = { if (selected.size == rows.size) selected.clear() else { selected.clear(); selected.addAll(rows.map { it.key }) } },
                    onRemove = {
                        val positions = rows.withIndex().filter { it.value.key in selected }.map { it.index }.toSet()
                        lib.removeFromPlaylist(id, positions)
                        rows.removeAll { it.key in selected }
                        selected.clear()
                    },
                )
            }
        },
    ) {
        item(key = "header") {
            Column(Modifier.fillMaxWidth().padding(top = 64.dp, bottom = 8.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                val coverSize by animateDpAsState(if (editing) 120.dp else 210.dp, label = "cover")
                PlaylistCover(playlist, ids.take(24), Modifier.size(coverSize).shadow(18.dp, CardShape, ambientColor = Accent.copy(alpha = 0.3f)), CardShape)
                Spacer(Modifier.height(16.dp))
                Text(playlist.name, fontSize = 24.sp, fontWeight = FontWeight.SemiBold, color = colors.onBackground, textAlign = TextAlign.Center, modifier = Modifier.padding(horizontal = 24.dp))
                Text(
                    "${ids.size} 首 · ${formatTotal(tracks.sumOf { it.durationMs })}" + if (playlist.isFileBacked) " · ${playlist.path.substringAfterLast('/')}" else "",
                    fontSize = 13.sp, color = colors.onSurfaceVariantSummary, modifier = Modifier.padding(top = 4.dp),
                )
                if (statusText != null) Text(statusText, fontSize = 12.sp, color = Accent, modifier = Modifier.padding(top = 4.dp))
                if (!editing) {
                    Row(Modifier.padding(top = 16.dp, start = 16.dp, end = 16.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        PillButton("播放", SpindleIcons.Play, { app.graph.player.play(tracks, 0, shuffle = false) }, Modifier.weight(1f))
                        PillButton("随机播放", SpindleIcons.Shuffle, { app.graph.player.play(tracks, shuffle = true) }, Modifier.weight(1f), primary = false)
                    }
                } else {
                    Text("拖动右侧手柄调整顺序，勾选后可批量移除", fontSize = 12.sp, color = colors.onSurfaceVariantSummary, modifier = Modifier.padding(top = 12.dp))
                }
            }
        }
        if (ids.isEmpty()) item { EmptyState("歌单是空的，在任意歌曲的菜单里选择「添加到歌单」") }

        if (!editing) {
            itemsIndexed(tracks, key = { i, t -> "$i-${t.id}" }) { i, t ->
                TrackRow(
                    t, onClick = { app.graph.player.play(tracks, i) },
                    playing = player.current?.trackId == t.id,
                    onLongClick = { editing = true },
                ) { TrackMoreButton(t, playlistId = id, playlistIndex = i) }
            }
        } else {
            itemsIndexed(rows, key = { _, r -> r.key }) { _, row ->
                ReorderableItem(reorder, key = row.key) { dragging ->
                    val t = snap.tracks[row.trackId] ?: return@ReorderableItem
                    val elevation by animateDpAsState(if (dragging) 10.dp else 0.dp, label = "drag")
                    Row(
                        Modifier.fillMaxWidth().shadow(elevation, CardShape).background(if (dragging) colors.surfaceContainer else colors.background),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Box(Modifier.padding(start = 12.dp)) {
                            Checkbox(
                                state = ToggleableState(row.key in selected),
                                onClick = { if (row.key in selected) selected.remove(row.key) else selected.add(row.key) },
                            )
                        }
                        TrackRow(t, onClick = { if (row.key in selected) selected.remove(row.key) else selected.add(row.key) }, modifier = Modifier.weight(1f), horizontalPadding = 12.dp) {
                            Box(
                                Modifier.size(44.dp).draggableHandle(
                                    onDragStopped = { lib.setPlaylistOrder(id, rows.map { it.trackId }) },
                                ),
                                contentAlignment = Alignment.Center,
                            ) { Glyph(SpindleIcons.Drag, colors.onSurfaceVariantSummary, size = 22.dp) }
                        }
                    }
                }
            }
        }
    }

    confirmSort?.let { key ->
        ConfirmDialog(
            title = "按${key.label}${if (key == TrackSortKey.Random) "打乱" else if (sortDesc) "降序排序" else "升序排序"}",
            message = "会直接修改服务器上的播放列表顺序${if (playlist.isFileBacked) "（${playlist.path.substringAfterLast('/')}）" else ""}。",
            confirm = "排序",
            onDismiss = { confirmSort = null },
            onConfirm = { confirmSort = null; lib.sortPlaylist(id, key, sortDesc) },
        )
    }
    if (renaming) {
        TextInputDialog("重命名", playlist.name, "名称", onDismiss = { renaming = false }) { name ->
            renaming = false
            scope.launch { lib.renamePlaylist(id, name).onFailure { app.toast("重命名失败：${it.userMessage()}") } }
        }
    }
    if (deleting) {
        ConfirmDialog("删除歌单", "确定删除「${playlist.name}」？此操作会删除服务器上的播放列表。", "删除", onDismiss = { deleting = false }) {
            deleting = false
            scope.launch {
                lib.deletePlaylist(id).onSuccess { app.back() }.onFailure { app.toast("删除失败：${it.userMessage()}") }
            }
        }
    }
}

@Composable
private fun EditBar(bottomInset: androidx.compose.ui.unit.Dp, selectedCount: Int, allSelected: Boolean, onSelectAll: () -> Unit, onRemove: () -> Unit) {
    val colors = MiuixTheme.colorScheme
    TeakGlassSurface(
        modifier = Modifier.navigationBarsPadding().padding(bottom = bottomInset).padding(16.dp).fillMaxWidth().height(60.dp),
        shape = androidx.compose.foundation.shape.RoundedCornerShape(50),
    ) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(
                if (allSelected) "取消全选" else "全选",
                color = colors.onSurface, fontSize = 15.sp,
                modifier = Modifier.clip(androidx.compose.foundation.shape.RoundedCornerShape(50)).clickable(onClick = onSelectAll).padding(horizontal = 16.dp, vertical = 10.dp),
            )
            Spacer(Modifier.weight(1f))
            Row(
                Modifier.clip(androidx.compose.foundation.shape.RoundedCornerShape(50))
                    .background(if (selectedCount > 0) Accent else colors.surfaceContainerHigh)
                    .clickable(enabled = selectedCount > 0, onClick = onRemove)
                    .padding(horizontal = 18.dp, vertical = 10.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Glyph(SpindleIcons.Delete, if (selectedCount > 0) androidx.compose.ui.graphics.Color.White else colors.onSurfaceVariantSummary, size = 18.dp)
                Spacer(Modifier.width(6.dp))
                Text(
                    if (selectedCount > 0) "移除 $selectedCount 首" else "移除",
                    color = if (selectedCount > 0) androidx.compose.ui.graphics.Color.White else colors.onSurfaceVariantSummary,
                    fontSize = 15.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}
