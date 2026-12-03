package top.finall.spindle.ui.sheets

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.modal.AlertDialog
import com.aritxonly.teak.common.modal.MiuixBottomSheet
import com.aritxonly.teak.common.modal.SheetHeight
import com.aritxonly.teak.common.modal.TextButton
import kotlinx.coroutines.launch
import top.finall.spindle.data.MetadataEdit
import top.finall.spindle.data.Track
import top.finall.spindle.data.userMessage
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.Artwork
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.formatDuration
import top.finall.spindle.ui.components.qualityLabel
import top.finall.spindle.ui.components.trackArtUrl
import top.finall.spindle.ui.screens.PlaylistCover
import top.finall.spindle.ui.components.CoverShapeSmall
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.basic.TextField
import top.yukonga.miuix.kmp.theme.MiuixTheme

@Composable
private fun SheetAction(icon: ImageVector, label: String, danger: Boolean = false, onClick: () -> Unit) {
    val colors = MiuixTheme.colorScheme
    val fg = if (danger) Accent else colors.onSurface
    Row(
        Modifier.fillMaxWidth().clickable(onClick = onClick).padding(horizontal = 24.dp, vertical = 14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Glyph(icon, fg, size = 21.dp)
        Spacer(Modifier.width(16.dp))
        Text(label, fontSize = 16.sp, color = fg)
    }
}

@Composable
fun TrackMenuSheet() {
    val app = appState()
    val menu = app.trackMenu
    val snap by app.graph.library.snapshot.collectAsState()
    var last by remember { mutableStateOf(menu) }
    if (menu != null) last = menu
    val m = last ?: return
    val track = snap.tracks[m.track.id] ?: m.track
    val colors = MiuixTheme.colorScheme
    val close = { app.trackMenu = null }
    val downloads by app.graph.downloads.states.collectAsState()
    val player by app.graph.player.state.collectAsState()
    val context = androidx.compose.ui.platform.LocalContext.current

    MiuixBottomSheet(show = menu != null, onDismissRequest = close, sheetHeight = SheetHeight.MEDIUM, contentFadeHeight = 8.dp) { pad ->
        LazyColumn(contentPadding = pad) {
            item {
                Row(Modifier.fillMaxWidth().padding(horizontal = 24.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Artwork(trackArtUrl(track), Modifier.size(56.dp))
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        Text(track.name, fontSize = 17.sp, fontWeight = FontWeight.Medium, color = colors.onSurface, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Text(track.artistText, fontSize = 13.sp, color = colors.onSurfaceVariantSummary, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(
                            listOf(track.qualityLabel(), formatDuration(track.durationMs), "播放 ${track.playCount} 次").filter { it.isNotBlank() }.joinToString(" · "),
                            fontSize = 11.5.sp, color = colors.onSurfaceVariantSummary,
                        )
                    }
                }
                Spacer(Modifier.height(6.dp))
            }
            item {
                SheetAction(SpindleIcons.PlayNext, "下一首播放") { app.graph.player.playNext(listOf(track)); app.toast("已添加到下一首"); close() }
                SheetAction(SpindleIcons.AddQueue, "添加到播放队列") { app.graph.player.enqueue(listOf(track)); app.toast("已加入队列"); close() }
                SheetAction(SpindleIcons.AddPlaylist, "添加到歌单") { close(); app.addToPlaylist = listOf(track) }
                val dl = downloads[track.id]
                when (dl) {
                    null, is top.finall.spindle.playback.DownloadState.Failed ->
                        SheetAction(SpindleIcons.Download, if (dl == null) "下载" else "重新下载") { app.graph.downloads.enqueue(listOf(track)); close() }
                    top.finall.spindle.playback.DownloadState.Done ->
                        SheetAction(SpindleIcons.Delete, "删除下载") { app.graph.downloads.remove(listOf(track.id)); close() }
                    else -> SheetAction(SpindleIcons.Close, "取消下载") { app.graph.downloads.remove(listOf(track.id)); close() }
                }
                if (m.queueIndex != null) {
                    val speeds = listOf(0.75f, 1f, 1.25f, 1.5f, 2f)
                    SheetAction(SpindleIcons.Speed, "播放速度 ${"%.2f".format(player.speed).trimEnd('0').trimEnd('.')}x（点按切换）") {
                        app.graph.player.setSpeed(speeds[(speeds.indexOfFirst { it >= player.speed - 0.01f } + 1) % speeds.size])
                    }
                    SheetAction(SpindleIcons.Equalizer, "均衡器") {
                        close()
                        val intent = android.content.Intent(android.media.audiofx.AudioEffect.ACTION_DISPLAY_AUDIO_EFFECT_CONTROL_PANEL).apply {
                            putExtra(android.media.audiofx.AudioEffect.EXTRA_AUDIO_SESSION, top.finall.spindle.playback.PlaybackService.audioSessionId)
                            putExtra(android.media.audiofx.AudioEffect.EXTRA_PACKAGE_NAME, context.packageName)
                            putExtra(android.media.audiofx.AudioEffect.EXTRA_CONTENT_TYPE, android.media.audiofx.AudioEffect.CONTENT_TYPE_MUSIC)
                        }
                        runCatching { context.startActivity(intent) }.onFailure { app.toast("系统没有可用的均衡器") }
                    }
                }
                if (m.playlistId != null && m.playlistIndex != null) {
                    SheetAction(SpindleIcons.Delete, "从此歌单移除", danger = true) {
                        app.graph.library.removeFromPlaylist(m.playlistId, setOf(m.playlistIndex)); close()
                    }
                }
                SheetAction(if (track.favorite) SpindleIcons.HeartFilled else SpindleIcons.Heart, if (track.favorite) "取消喜欢" else "喜欢") {
                    app.graph.library.setFavorite(track.id, !track.favorite); close()
                }
                SheetAction(SpindleIcons.Radio, "即时混音") {
                    close()
                    app.graph.scope.launch {
                        runCatching { app.graph.library.instantMix(track.id) }
                            .onSuccess { ids -> app.graph.player.play(listOf(track) + app.graph.library.tracks(ids).filter { it.id != track.id }, 0, shuffle = false) }
                            .onFailure { app.toast("获取混音失败：${it.userMessage()}") }
                    }
                }
                track.albumId?.let { aid -> SheetAction(SpindleIcons.Album, "查看专辑") { close(); app.push(Route.Album(aid)) } }
                (track.artistIds.firstOrNull() ?: track.albumArtistId)?.let { rid ->
                    SheetAction(SpindleIcons.Artist, "查看艺术家") { close(); app.push(Route.Artist(rid)) }
                }
                SheetAction(SpindleIcons.Edit, "编辑标签信息") { close(); app.editTrack = track }
                Spacer(Modifier.height(12.dp))
            }
        }
    }
}

@Composable
fun AddToPlaylistSheet() {
    val app = appState()
    val target = app.addToPlaylist
    var last by remember { mutableStateOf(target) }
    if (target != null) last = target
    val tracks = last ?: return
    val snap by app.graph.library.snapshot.collectAsState()
    val pending by app.graph.library.pending.collectAsState()
    var creating by remember { mutableStateOf(false) }
    val colors = MiuixTheme.colorScheme
    val scope = rememberCoroutineScope()
    val close = { app.addToPlaylist = null }

    MiuixBottomSheet(show = target != null, title = "添加到歌单", onDismissRequest = close, sheetHeight = SheetHeight.MEDIUM, contentFadeHeight = 8.dp) { pad ->
        LazyColumn(contentPadding = pad) {
            item { SheetAction(SpindleIcons.Add, "新建歌单") { creating = true } }
            items(snap.playlists, key = { it.id }) { p ->
                val ids = pending.playlists[p.id]?.desired ?: p.entries.map { it.trackId }
                val dup = tracks.size == 1 && tracks[0].id in ids
                Row(
                    Modifier.fillMaxWidth().clickable {
                        app.graph.library.addToPlaylist(p.id, tracks.map { it.id })
                        app.toast("已添加到「${p.name}」")
                        close()
                    }.padding(horizontal = 24.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    PlaylistCover(p, ids.take(16), Modifier.size(48.dp), CoverShapeSmall)
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        Text(p.name, fontSize = 16.sp, color = colors.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(if (dup) "${ids.size} 首 · 已包含这首歌" else "${ids.size} 首", fontSize = 12.5.sp, color = if (dup) Accent else colors.onSurfaceVariantSummary)
                    }
                }
            }
            item { Spacer(Modifier.height(16.dp)) }
        }
    }
    if (creating) {
        TextInputDialog("新建歌单", "", "名称", onDismiss = { creating = false }) { name ->
            creating = false
            scope.launch {
                app.graph.library.createPlaylist(name, tracks.map { it.id })
                    .onSuccess { app.toast("已创建「$name」"); close() }
                    .onFailure { app.toast("创建失败：${it.userMessage()}") }
            }
        }
    }
}

@Composable
fun EditMetadataSheet() {
    val app = appState()
    val target = app.editTrack
    var last by remember { mutableStateOf(target) }
    if (target != null) last = target
    val t = last ?: return
    val scope = rememberCoroutineScope()
    var saving by remember(t.id) { mutableStateOf(false) }
    var title by remember(t.id) { mutableStateOf(t.name) }
    var artists by remember(t.id) { mutableStateOf(t.artists.joinToString("; ")) }
    var album by remember(t.id) { mutableStateOf(t.album) }
    var albumArtist by remember(t.id) { mutableStateOf(t.albumArtist) }
    var genres by remember(t.id) { mutableStateOf(t.genres.joinToString("; ")) }
    var year by remember(t.id) { mutableStateOf(t.year?.toString() ?: "") }
    var trackNo by remember(t.id) { mutableStateOf(t.trackNumber?.toString() ?: "") }
    var discNo by remember(t.id) { mutableStateOf(t.discNumber?.toString() ?: "") }
    val close = { app.editTrack = null }
    val split = { s: String -> s.split(';', '；').map { it.trim() }.filter { it.isNotEmpty() } }

    MiuixBottomSheet(
        show = target != null, title = "编辑标签", onDismissRequest = close, sheetHeight = SheetHeight.FULL,
        endAction = {
            TextButton(onClick = {
                if (saving) return@TextButton
                saving = true
                scope.launch {
                    app.graph.library.editMetadata(
                        t.id,
                        MetadataEdit(
                            title = title.trim(), artists = split(artists), album = album.trim(), albumArtist = albumArtist.trim(),
                            genres = split(genres), year = year.trim().toIntOrNull(), trackNumber = trackNo.trim().toIntOrNull(),
                            discNumber = discNo.trim().toIntOrNull(),
                        ),
                    ).onSuccess { app.toast("已保存"); close() }
                        .onFailure { app.toast("保存失败：${it.userMessage()}") }
                    saving = false
                }
            }) { Text(if (saving) "保存中" else "保存", color = Accent, fontWeight = FontWeight.Medium) }
        },
    ) { pad ->
        Column(
            Modifier.verticalScroll(rememberScrollState()).padding(pad).padding(horizontal = 20.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            TextField(title, { title = it }, label = "标题", modifier = Modifier.fillMaxWidth())
            TextField(artists, { artists = it }, label = "艺术家（多位用 ; 分隔）", modifier = Modifier.fillMaxWidth())
            TextField(album, { album = it }, label = "专辑", modifier = Modifier.fillMaxWidth())
            TextField(albumArtist, { albumArtist = it }, label = "专辑艺术家", modifier = Modifier.fillMaxWidth())
            TextField(genres, { genres = it }, label = "流派（多个用 ; 分隔）", modifier = Modifier.fillMaxWidth())
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                val num = KeyboardOptions(keyboardType = KeyboardType.Number)
                TextField(year, { year = it }, label = "年份", modifier = Modifier.weight(1f), keyboardOptions = num, singleLine = true)
                TextField(trackNo, { trackNo = it }, label = "曲号", modifier = Modifier.weight(1f), keyboardOptions = num, singleLine = true)
                TextField(discNo, { discNo = it }, label = "碟号", modifier = Modifier.weight(1f), keyboardOptions = num, singleLine = true)
            }
            Text(
                "修改保存到 Emby 数据库；是否写入音频文件取决于服务器的媒体库设置。",
                fontSize = 12.sp, color = MiuixTheme.colorScheme.onSurfaceVariantSummary,
            )
            Spacer(Modifier.height(24.dp))
        }
    }
}

@Composable
fun TextInputDialog(title: String, initial: String, hint: String, onDismiss: () -> Unit, onConfirm: (String) -> Unit) {
    var text by remember { mutableStateOf(initial) }
    AlertDialog(
        show = true,
        onDismissRequest = onDismiss,
        miuixTitle = title,
        text = { TextField(text, { text = it }, label = hint, singleLine = true, modifier = Modifier.fillMaxWidth()) },
        renderTextContentInMiuix = true,
        dismissButton = { TextButton(onClick = onDismiss) { Text("取消") } },
        confirmButton = { TextButton(onClick = { if (text.isNotBlank()) onConfirm(text.trim()) }) { Text("确定", color = Accent) } },
    )
}

@Composable
fun ConfirmDialog(title: String, message: String, confirm: String, onDismiss: () -> Unit, onConfirm: () -> Unit) {
    AlertDialog(
        show = true,
        onDismissRequest = onDismiss,
        miuixTitle = title,
        miuixSummary = message,
        dismissButton = { TextButton(onClick = onDismiss) { Text("取消") } },
        confirmButton = { TextButton(onClick = onConfirm) { Text(confirm, color = Accent) } },
    )
}
