package top.finall.spindle.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.items
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.chrome.TeakTopGlassButton
import kotlinx.coroutines.launch
import top.finall.spindle.AppGraph
import top.finall.spindle.data.Playlist
import top.finall.spindle.data.evaluate
import top.finall.spindle.data.userMessage
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.Artwork
import top.finall.spindle.ui.components.CoverShapeSmall
import top.finall.spindle.ui.components.EmptyState
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.ListPage
import top.finall.spindle.ui.components.formatTotal
import top.finall.spindle.ui.components.trackArtUrl
import top.finall.spindle.ui.sheets.TextInputDialog
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.theme.MiuixTheme

@Composable
fun PlaylistsScreen() {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val pending by app.graph.library.pending.collectAsState()
    val colors = MiuixTheme.colorScheme
    var creating by remember { mutableStateOf(false) }
    var creatingSmart by remember { mutableStateOf(false) }
    val smart by app.graph.smart.items.collectAsState()
    val scope = rememberCoroutineScope()

    ListPage(
        title = "歌单",
        subtitle = "${snap.playlists.size} 个播放列表" + if (smart.isNotEmpty()) " · ${smart.size} 个智能歌单" else "",
        onBack = null,
        actions = {
            top.finall.spindle.ui.components.AnchoredMenu(items = {
                listOf(
                    top.finall.spindle.ui.components.MenuItem("新建歌单", SpindleIcons.Playlist) { creating = true },
                    top.finall.spindle.ui.components.MenuItem("新建智能歌单", SpindleIcons.Smart) { creatingSmart = true },
                )
            }) { open -> TeakTopGlassButton(onClick = open) { Glyph(SpindleIcons.Add, colors.onSurface, size = 22.dp) } }
        },
    ) {
        if (smart.isNotEmpty()) {
            item("smart_h") { top.finall.spindle.ui.components.SectionHeader("智能歌单") }
            items(smart, key = { "s" + it.id }) { p ->
                val count = remember(snap, p) { p.evaluate(snap.tracks.values).size }
                Row(
                    Modifier.fillMaxWidth().clickable { app.push(Route.Smart(p.id)) }.padding(horizontal = 16.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    SmartIcon(Modifier.size(64.dp))
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        Text(p.name, fontSize = 16.sp, color = colors.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text("$count 首 · ${p.describe()}", fontSize = 12.5.sp, color = colors.onSurfaceVariantSummary, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                    Glyph(SpindleIcons.ChevronRight, colors.onSurfaceVariantSummary.copy(alpha = 0.6f), size = 18.dp)
                }
            }
            item("emby_h") { top.finall.spindle.ui.components.SectionHeader("Emby 歌单") }
        }
        if (snap.playlists.isEmpty()) item { EmptyState("还没有播放列表") }
        items(snap.playlists, key = { it.id }) { p ->
            val ids = pending.playlists[p.id]?.desired ?: p.entries.map { it.trackId }
            val tracks = remember(ids, snap) { app.graph.library.tracks(ids) }
            Row(
                Modifier.fillMaxWidth().clickable { app.push(Route.Playlist(p.id)) }.padding(horizontal = 16.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                PlaylistCover(p, tracks.take(16).map { it.id }, Modifier.size(64.dp), CoverShapeSmall)
                Spacer(Modifier.width(14.dp))
                Column(Modifier.weight(1f)) {
                    Text(p.name, fontSize = 16.sp, color = colors.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    val meta = buildList {
                        add("${ids.size} 首")
                        add(formatTotal(tracks.sumOf { it.durationMs }))
                        if (p.isFileBacked) add(p.path.substringAfterLast('/'))
                    }.joinToString(" · ")
                    Text(meta, fontSize = 12.5.sp, color = colors.onSurfaceVariantSummary, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (p.id in pending.playlists) Text("等待写回服务器", fontSize = 11.5.sp, color = top.finall.spindle.ui.Accent)
                }
                Glyph(SpindleIcons.ChevronRight, colors.onSurfaceVariantSummary.copy(alpha = 0.6f), size = 18.dp)
            }
        }
    }

    SmartPlaylistEditor(show = creatingSmart, initial = null, onDismiss = { creatingSmart = false })

    if (creating) {
        TextInputDialog(
            title = "新建播放列表", initial = "", hint = "名称",
            onDismiss = { creating = false },
            onConfirm = { name ->
                creating = false
                scope.launch {
                    app.graph.library.createPlaylist(name, emptyList())
                        .onSuccess { app.push(Route.Playlist(it)) }
                        .onFailure { app.toast("创建失败：${it.userMessage()}") }
                }
            },
        )
    }
}

/** 歌单封面：有自定义封面用封面，否则取前 4 张不同专辑封面拼成 2×2。 */
@Composable
fun PlaylistCover(p: Playlist, trackIds: List<String>, modifier: Modifier, shape: Shape) {
    val graph = AppGraph.get(androidx.compose.ui.platform.LocalContext.current)
    val own = graph.client.imageUrl(p.id, p.imageTag, 400)
    if (own != null) { Artwork(own, modifier, shape, SpindleIcons.Playlist); return }
    val snap = graph.library.snapshot.value
    val tracks = trackIds.mapNotNull { snap.tracks[it] }.distinctBy { it.albumId ?: it.id }.take(4)
    if (tracks.size < 4) {
        Artwork(tracks.firstOrNull()?.let { trackArtUrl(it, 400) }, modifier, shape, SpindleIcons.Playlist)
        return
    }
    Box(modifier.clip(shape).background(MiuixTheme.colorScheme.surfaceContainerHigh)) {
        Column(Modifier.fillMaxSize()) {
            for (r in 0..1) Row(Modifier.weight(1f)) {
                for (c in 0..1) Artwork(trackArtUrl(tracks[r * 2 + c], 200), Modifier.weight(1f).aspectRatio(1f), androidx.compose.ui.graphics.RectangleShape)
            }
        }
    }
}
