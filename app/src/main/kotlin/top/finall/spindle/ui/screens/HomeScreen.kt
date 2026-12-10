package top.finall.spindle.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.chrome.TeakTopGlassButton
import top.finall.spindle.data.LibrarySnapshot
import top.finall.spindle.data.SyncState
import top.finall.spindle.data.evaluate
import top.finall.spindle.playback.DownloadState
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.TrackListKind
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.AlbumCard
import top.finall.spindle.ui.components.Artwork
import top.finall.spindle.ui.components.CardShape
import top.finall.spindle.ui.components.CoverShapeSmall
import top.finall.spindle.ui.components.EmptyState
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.ListPage
import top.finall.spindle.ui.components.SectionHeader
import top.finall.spindle.ui.components.pressScale
import top.finall.spindle.ui.components.trackArtUrl
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.theme.MiuixTheme

@Composable
fun HomeScreen() {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val sync by app.graph.library.syncState.collectAsState()
    val colors = MiuixTheme.colorScheme

    val recentAlbums = remember(snap) { snap.albums.values.sortedByDescending { it.dateCreated }.take(16) }
    val recentPlayed = remember(snap) { snap.tracks.values.filter { it.lastPlayed > 0 }.sortedByDescending { it.lastPlayed }.take(20) }
    val topPlayed = remember(snap) { snap.tracks.values.filter { it.playCount > 0 }.sortedByDescending { it.playCount }.take(20) }
    val randomAlbums = remember(snap.albums.size) { snap.albums.values.shuffled().take(12) }

    val subtitle = when (val s = sync) {
        is SyncState.Running -> s.message
        is SyncState.Failed -> "同步失败：${s.message}"
        SyncState.Idle -> if (snap.tracks.isEmpty()) "正在准备音乐库…" else "${snap.tracks.size} 首歌曲 · ${snap.albums.size} 张专辑"
    }

    ListPage(
        title = "首页",
        subtitle = subtitle,
        onBack = null,
        actions = {
            TeakTopGlassButton(onClick = { app.push(Route.Settings) }) {
                Glyph(SpindleIcons.Settings, colors.onSurface, size = 22.dp)
            }
        },
    ) {
        item {
            QuickActions(snap)
        }
        item { PinnedPlaylists() }
        if (snap.tracks.isEmpty()) {
            item { EmptyState(if (sync is SyncState.Running) "同步中…" else "音乐库为空") }
            return@ListPage
        }
        if (recentPlayed.isNotEmpty()) {
            item { SectionHeader("最近播放", action = "全部") { app.push(Route.Tracks(TrackListKind.RecentlyPlayed)) } }
            item { TrackShelf(recentPlayed.map { it.id }) }
        }
        item { SectionHeader("最近添加", action = "全部") { app.push(Route.Tracks(TrackListKind.RecentlyAdded)) } }
        item {
            LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                items(recentAlbums, key = { it.id }) { a ->
                    AlbumCard(a, { app.push(Route.Album(a.id)) }, Modifier.width(140.dp))
                }
            }
        }
        if (topPlayed.isNotEmpty()) {
            item { SectionHeader("最常播放", action = "全部") { app.push(Route.Tracks(TrackListKind.MostPlayed)) } }
            item { TrackShelf(topPlayed.map { it.id }) }
        }
        item { SectionHeader("随便听听") }
        item {
            LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                items(randomAlbums, key = { it.id }) { a ->
                    AlbumCard(a, { app.push(Route.Album(a.id)) }, Modifier.width(140.dp))
                }
            }
        }
    }
}

@Composable
private fun QuickActions(snap: LibrarySnapshot) {
    val app = appState()
    val downloads by app.graph.downloads.states.collectAsState()
    val favCount = remember(snap) { snap.tracks.values.count { it.favorite } }
    val dlCount = remember(downloads) { downloads.values.count { it == DownloadState.Done } }
    Row(
        Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        QuickTile(
            label = "随机播放",
            subtitle = if (snap.tracks.isEmpty()) "全部曲目" else "${snap.tracks.size} 首",
            icon = SpindleIcons.Shuffle,
            modifier = Modifier.weight(1f),
        ) {
            app.graph.player.play(snap.tracks.values.toList(), shuffle = true)
        }
        QuickTile("我喜欢", "$favCount 首", SpindleIcons.HeartFilled, Modifier.weight(1f)) { app.push(Route.Tracks(TrackListKind.Favorites)) }
        QuickTile("已下载", "$dlCount 首", SpindleIcons.Download, Modifier.weight(1f)) { app.push(Route.Tracks(TrackListKind.Downloaded)) }
    }
}

@Composable
private fun QuickTile(label: String, subtitle: String, icon: ImageVector, modifier: Modifier, onClick: () -> Unit) {
    val colors = MiuixTheme.colorScheme
    val interaction = remember { MutableInteractionSource() }
    Column(
        modifier
            .pressScale(interaction, 0.95f)
            .clip(CardShape)
            .background(colors.surfaceContainer)
            .clickable(interaction, null, onClick = onClick)
            .padding(14.dp),
    ) {
        Box(Modifier.size(34.dp).background(Accent.copy(alpha = 0.12f), CoverShapeSmall), contentAlignment = Alignment.Center) {
            Glyph(icon, Accent, size = 18.dp)
        }
        Spacer(Modifier.height(10.dp))
        Text(label, fontSize = 14.sp, fontWeight = FontWeight.Medium, color = colors.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Spacer(Modifier.height(2.dp))
        Text(subtitle, fontSize = 11.5.sp, color = colors.onSurfaceVariantSummary, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

/** 三行一列的横向曲目货架。 */
@Composable
private fun TrackShelf(ids: List<String>) {
    val app = appState()
    val tracks = app.graph.library.tracks(ids)
    val colors = MiuixTheme.colorScheme
    val columns = tracks.chunked(3)
    LazyRow(contentPadding = PaddingValues(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        items(columns.size) { c ->
            Column(Modifier.width(300.dp)) {
                columns[c].forEachIndexed { i, t ->
                    Row(
                        Modifier.fillMaxWidth().clip(CoverShapeSmall)
                            .clickable { app.graph.player.play(tracks, c * 3 + i) }
                            .padding(horizontal = 4.dp, vertical = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Artwork(trackArtUrl(t), Modifier.size(50.dp))
                        Spacer(Modifier.width(12.dp))
                        Column(Modifier.weight(1f)) {
                            Text(t.name, maxLines = 1, overflow = TextOverflow.Ellipsis, fontSize = 15.sp, color = colors.onSurface)
                            Text(t.artistText, maxLines = 1, overflow = TextOverflow.Ellipsis, fontSize = 12.5.sp, color = colors.onSurfaceVariantSummary)
                        }
                    }
                }
            }
        }
    }
}

/** 首页「固定的歌单」：在歌单详情的「更多」菜单里固定 / 取消。卡片右下角的按钮直接随机播放。 */
@Composable
private fun PinnedPlaylists() {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val pending by app.graph.library.pending.collectAsState()
    val smart by app.graph.smart.items.collectAsState()
    val colors = MiuixTheme.colorScheme

    data class Pinned(val key: String, val name: String, val trackIds: () -> List<String>, val open: () -> Unit, val cover: @Composable (Modifier) -> Unit)
    val items = app.graph.settings.pinnedPlaylists.mapNotNull { key ->
        if (key.startsWith("smart:")) {
            val p = smart.firstOrNull { it.id == key.removePrefix("smart:") } ?: return@mapNotNull null
            Pinned(key, p.name, { p.evaluate(snap.tracks.values).map { it.id } }, { app.push(Route.Smart(p.id)) }) { m -> SmartIcon(m) }
        } else {
            val p = snap.playlists.firstOrNull { it.id == key } ?: return@mapNotNull null
            val ids = pending.playlists[p.id]?.desired ?: p.entries.map { it.trackId }
            Pinned(key, p.name, { ids }, { app.push(Route.Playlist(p.id)) }) { m -> PlaylistCover(p, ids.take(16), m, CardShape) }
        }
    }
    if (items.isEmpty()) return

    SectionHeader("固定的歌单")
    LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
        items(items, key = { it.key }) { p ->
            val count = remember(p.key, snap, pending, smart) { p.trackIds().size }
            Column(Modifier.width(140.dp).clickable(remember { androidx.compose.foundation.interaction.MutableInteractionSource() }, null, onClick = p.open)) {
                Box {
                    p.cover(Modifier.size(140.dp))
                    Box(
                        Modifier.align(Alignment.BottomEnd).padding(8.dp).size(40.dp)
                            .clip(androidx.compose.foundation.shape.CircleShape)
                            .background(Accent)
                            .clickable { app.graph.player.play(app.graph.library.tracks(p.trackIds()), shuffle = true) },
                        contentAlignment = Alignment.Center,
                    ) { Glyph(SpindleIcons.Shuffle, androidx.compose.ui.graphics.Color.White, size = 20.dp) }
                }
                Spacer(Modifier.height(8.dp))
                Text(p.name, fontSize = 14.sp, fontWeight = FontWeight.Medium, color = colors.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text("$count 首", fontSize = 12.sp, color = colors.onSurfaceVariantSummary)
            }
        }
    }
}
