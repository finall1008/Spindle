package top.finall.spindle.ui.screens

import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.ColorMatrix
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil3.compose.AsyncImage
import top.finall.spindle.data.AlbumTrackOrder
import top.finall.spindle.data.Track
import top.finall.spindle.data.TrackSortKey
import top.finall.spindle.data.sortedByKey
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.TrackListKind
import top.finall.spindle.ui.TrackMenu
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.AlbumCard
import top.finall.spindle.ui.components.Artwork
import top.finall.spindle.ui.components.CardShape
import top.finall.spindle.ui.components.EmptyState
import top.finall.spindle.ui.components.ListPage
import top.finall.spindle.ui.components.PillButton
import top.finall.spindle.ui.components.SectionHeader
import top.finall.spindle.ui.components.SortBar
import top.finall.spindle.ui.components.TrackMoreButton
import top.finall.spindle.ui.components.TrackRow
import top.finall.spindle.ui.components.albumArtUrl
import top.finall.spindle.ui.components.artistArtUrl
import top.finall.spindle.ui.components.formatTotal
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.theme.MiuixTheme

@Composable
private fun PlayButtons(tracks: List<Track>) {
    val app = appState()
    Row(Modifier.fillMaxWidth().padding(16.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        PillButton("播放", SpindleIcons.Play, { app.graph.player.play(tracks, 0, shuffle = false) }, Modifier.weight(1f))
        PillButton("随机播放", SpindleIcons.Shuffle, { app.graph.player.play(tracks, shuffle = true) }, Modifier.weight(1f), primary = false)
    }
}

/** 顶栏的「下载全部 / 删除下载」按钮。 */
@Composable
fun DownloadAction(tracks: List<Track>) {
    val app = appState()
    val states by app.graph.downloads.states.collectAsState()
    val all = tracks.isNotEmpty() && tracks.all { states[it.id] == top.finall.spindle.playback.DownloadState.Done }
    com.aritxonly.teak.common.chrome.TeakTopGlassButton(onClick = {
        if (all) app.graph.downloads.remove(tracks.map { it.id })
        else { app.graph.downloads.enqueue(tracks); app.toast("已加入下载队列") }
    }) {
        top.finall.spindle.ui.components.Glyph(if (all) SpindleIcons.Downloaded else SpindleIcons.Download, if (all) Accent else MiuixTheme.colorScheme.onSurface, size = 22.dp)
    }
}

/** 详情页顶部环境氛围光晕：按封面色调铺在状态栏与头图后，随列表上滑平滑淡出。 */
@Composable
private fun DetailAmbientBackdrop(imageUrl: String?, listState: LazyListState) {
    if (imageUrl == null) return
    val isDark = MiuixTheme.colorScheme.background.luminance() < 0.5f
    val maxAlpha = if (isDark) 0.30f else 0.22f
    val fadePx = with(LocalDensity.current) { 260.dp.toPx() }
    val scrollAlpha by remember(listState, fadePx) {
        derivedStateOf {
            if (listState.firstVisibleItemIndex > 0) 0f
            else (1f - listState.firstVisibleItemScrollOffset / fadePx).coerceIn(0f, 1f)
        }
    }
    if (scrollAlpha <= 0.01f) return
    val vivid = remember { ColorFilter.colorMatrix(ColorMatrix().apply { setToSaturation(1.3f) }) }
    Box(
        Modifier
            .fillMaxWidth()
            .height(380.dp)
            .graphicsLayer {
                alpha = maxAlpha * scrollAlpha
                compositingStrategy = CompositingStrategy.Offscreen
            }
            .drawWithContent {
                drawContent()
                drawRect(
                    Brush.verticalGradient(
                        0f to Color.Black.copy(alpha = 0.45f),
                        0.28f to Color.Black,
                        0.65f to Color.Black.copy(alpha = 0.48f),
                        1f to Color.Transparent,
                    ),
                    blendMode = BlendMode.DstIn,
                )
            },
    ) {
        AsyncImage(
            model = imageUrl, contentDescription = null, contentScale = ContentScale.Crop,
            colorFilter = vivid,
            modifier = Modifier.fillMaxSize().graphicsLayer { scaleX = 1.6f; scaleY = 1.6f }.blur(80.dp),
        )
    }
}

@Composable
fun AlbumScreen(id: String) {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val player by app.graph.player.state.collectAsState()
    val colors = MiuixTheme.colorScheme
    val album = snap.albums[id]
    val tracks = remember(snap, id) { snap.tracksByAlbum[id] ?: emptyList() }
    val multiDisc = tracks.mapNotNull { it.discNumber }.distinct().size > 1
    val listState = rememberLazyListState()

    ListPage(
        title = album?.name ?: "专辑", onBack = { app.back() }, showTitle = false,
        listState = listState,
        backdrop = { DetailAmbientBackdrop(album?.let { albumArtUrl(it, 300) }, listState) },
        actions = { DownloadAction(tracks) },
    ) {
        item("header") {
            Column(Modifier.fillMaxWidth().padding(top = 64.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                Artwork(
                    album?.let { albumArtUrl(it, 800) },
                    Modifier.size(230.dp).shadow(
                        20.dp, CardShape,
                        ambientColor = Color.Black.copy(alpha = 0.35f),
                        spotColor = Color.Black.copy(alpha = 0.45f),
                    ),
                    CardShape,
                )
                Spacer(Modifier.height(18.dp))
                Text(album?.name ?: "", fontSize = 23.sp, fontWeight = FontWeight.SemiBold, color = colors.onBackground, textAlign = TextAlign.Center, modifier = Modifier.padding(horizontal = 24.dp))
                val artistId = album?.albumArtistId
                Text(
                    album?.albumArtist ?: "", fontSize = 16.sp, color = Accent,
                    modifier = Modifier.padding(top = 4.dp).then(
                        if (artistId != null) Modifier.clickableNoRipple { app.push(Route.Artist(artistId)) } else Modifier,
                    ),
                )
                val meta = listOfNotNull(album?.year?.toString(), album?.genres?.firstOrNull(), "${tracks.size} 首", formatTotal(tracks.sumOf { it.durationMs })).joinToString(" · ")
                Text(meta, fontSize = 12.5.sp, color = colors.onSurfaceVariantSummary, modifier = Modifier.padding(top = 4.dp))
            }
        }
        item("buttons") { PlayButtons(tracks) }
        var lastDisc: Int? = null
        tracks.forEachIndexed { i, t ->
            if (multiDisc && t.discNumber != lastDisc) {
                lastDisc = t.discNumber
                item("disc${t.discNumber}") {
                    Text("碟 ${t.discNumber ?: 1}", fontSize = 13.sp, color = colors.onSurfaceVariantSummary, modifier = Modifier.padding(start = 20.dp, top = 12.dp, bottom = 4.dp))
                }
            }
            item(t.id) {
                TrackRow(
                    t, onClick = { app.graph.player.play(tracks, i) },
                    playing = player.current?.trackId == t.id,
                    leadingNumber = t.trackNumber ?: (i + 1), showArt = false,
                    subtitle = if (t.artistText != album?.albumArtist) t.artistText else "",
                    onLongClick = { app.trackMenu = TrackMenu(t) },
                ) { TrackMoreButton(t) }
            }
        }
    }
}

@Composable
fun ArtistScreen(id: String) {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val player by app.graph.player.state.collectAsState()
    val colors = MiuixTheme.colorScheme
    val artist = snap.artists[id]
    val tracks = remember(snap, id) {
        snap.tracks.values.filter { id in it.artistIds || it.albumArtistId == id }
            .sortedWith(compareByDescending<Track> { it.year ?: 0 }.thenBy { it.album }.then(AlbumTrackOrder))
    }
    val albums = remember(snap, id) {
        val ids = tracks.mapNotNull { it.albumId }.toSet()
        snap.albums.values.filter { it.id in ids || it.albumArtistId == id }.sortedByDescending { it.year ?: 0 }
    }
    val top = remember(tracks) { tracks.filter { it.playCount > 0 }.sortedByDescending { it.playCount }.take(5) }
    val listState = rememberLazyListState()

    ListPage(
        title = artist?.name ?: "艺术家", onBack = { app.back() }, showTitle = false,
        listState = listState,
        backdrop = { DetailAmbientBackdrop(artist?.let { artistArtUrl(it, 300) }, listState) },
    ) {
        item("header") {
            Column(Modifier.fillMaxWidth().padding(top = 64.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                Artwork(
                    artist?.let { artistArtUrl(it, 600) },
                    Modifier.size(170.dp).shadow(
                        16.dp, CircleShape,
                        ambientColor = Color.Black.copy(alpha = 0.3f),
                        spotColor = Color.Black.copy(alpha = 0.4f),
                    ),
                    CircleShape, SpindleIcons.Artist,
                )
                Spacer(Modifier.height(16.dp))
                Text(artist?.name ?: "", fontSize = 24.sp, fontWeight = FontWeight.SemiBold, color = colors.onBackground, textAlign = TextAlign.Center, modifier = Modifier.padding(horizontal = 24.dp))
                Text("${albums.size} 张专辑 · ${tracks.size} 首歌曲", fontSize = 13.sp, color = colors.onSurfaceVariantSummary, modifier = Modifier.padding(top = 4.dp))
            }
        }
        item("buttons") { PlayButtons(tracks) }
        if (top.isNotEmpty()) {
            item("top_h") { SectionHeader("热门") }
            itemsIndexed(top, key = { _, t -> "top" + t.id }) { i, t ->
                TrackRow(t, onClick = { app.graph.player.play(top, i) }, playing = player.current?.trackId == t.id, subtitle = t.album) { TrackMoreButton(t) }
            }
        }
        if (albums.isNotEmpty()) {
            item("albums_h") { SectionHeader("专辑") }
            item("albums") {
                LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                    items(albums, key = { it.id }) { a ->
                        AlbumCard(a, { app.push(Route.Album(a.id)) }, Modifier.width(140.dp), subtitle = a.year?.toString() ?: "")
                    }
                }
            }
        }
        item("all_h") { SectionHeader("全部歌曲") }
        itemsIndexed(tracks, key = { _, t -> t.id }) { i, t ->
            TrackRow(t, onClick = { app.graph.player.play(tracks, i) }, playing = player.current?.trackId == t.id, subtitle = t.album) { TrackMoreButton(t) }
        }
    }
}

@Composable
fun GenreScreen(name: String) {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val tracks = remember(snap, name) { snap.tracks.values.filter { name in it.genres }.sortedByKey(TrackSortKey.Artist, false) }
    SortedTrackList(name, "${tracks.size} 首", tracks)
}

@Composable
fun TrackListScreen(kind: TrackListKind) {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val downloads by app.graph.downloads.states.collectAsState()
    val tracks = remember(snap, kind, if (kind == TrackListKind.Downloaded) downloads else null) {
        val all = snap.tracks.values
        when (kind) {
            TrackListKind.Favorites -> all.filter { it.favorite }.sortedByDescending { it.dateCreated }
            TrackListKind.RecentlyAdded -> all.sortedByDescending { it.dateCreated }.take(300)
            TrackListKind.MostPlayed -> all.filter { it.playCount > 0 }.sortedByDescending { it.playCount }.take(300)
            TrackListKind.RecentlyPlayed -> all.filter { it.lastPlayed > 0 }.sortedByDescending { it.lastPlayed }.take(300)
            TrackListKind.Downloaded -> all.filter { downloads[it.id] == top.finall.spindle.playback.DownloadState.Done }.sortedWith(compareBy(top.finall.spindle.data.TextOrder) { it.sortName })
        }
    }
    SortedTrackList(kind.title, "${tracks.size} 首", tracks, sortable = kind == TrackListKind.Favorites || kind == TrackListKind.Downloaded)
}

private val ListSortKeys = listOf(TrackSortKey.DateAdded, TrackSortKey.Title, TrackSortKey.Artist, TrackSortKey.Album, TrackSortKey.Year, TrackSortKey.PlayCount)

@Composable
private fun SortedTrackList(title: String, subtitle: String, source: List<Track>, sortable: Boolean = true) {
    val app = appState()
    val player by app.graph.player.state.collectAsState()
    var key by rememberSaveable { mutableIntStateOf(-1) }
    var desc by rememberSaveable { mutableStateOf(false) }
    val tracks = remember(source, key, desc) { if (key < 0) source else source.sortedByKey(ListSortKeys[key], desc) }
    ListPage(title = title, subtitle = subtitle, onBack = { app.back() }) {
        if (tracks.isEmpty()) { item { EmptyState("这里还没有歌曲") }; return@ListPage }
        item("buttons") { PlayButtons(tracks) }
        if (sortable) item("sort") {
            SortBar(listOf("默认") + ListSortKeys.map { it.label }, key + 1, desc, { key = it - 1 }, { desc = !desc })
        }
        itemsIndexed(tracks, key = { _, t -> t.id }) { i, t ->
            TrackRow(t, onClick = { app.graph.player.play(tracks, i) }, playing = player.current?.trackId == t.id, onLongClick = { app.trackMenu = TrackMenu(t) }) {
                TrackMoreButton(t)
            }
        }
    }
}

@Composable
fun Modifier.clickableNoRipple(onClick: () -> Unit): Modifier =
    this.then(Modifier.clickable(remember { androidx.compose.foundation.interaction.MutableInteractionSource() }, null, onClick = onClick))
