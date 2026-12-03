package top.finall.spindle.ui.screens

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.aritxonly.teak.common.navigation.TeakPagerTabs
import top.finall.spindle.data.AlbumSortKey
import top.finall.spindle.data.TextOrder
import top.finall.spindle.data.TrackSortKey
import top.finall.spindle.data.sortedByKey
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.SpindleIcons
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.AlbumCard
import top.finall.spindle.ui.components.ArtistRow
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.components.GridPage
import top.finall.spindle.ui.components.SortBar
import top.finall.spindle.ui.components.TrackMoreButton
import top.finall.spindle.ui.components.TrackRow
import top.yukonga.miuix.kmp.basic.Text
import top.yukonga.miuix.kmp.theme.MiuixTheme

private val LibraryTabs = listOf("歌曲", "专辑", "艺术家", "流派")
private val TrackKeys = listOf(TrackSortKey.Title, TrackSortKey.Artist, TrackSortKey.Album, TrackSortKey.Year, TrackSortKey.DateAdded, TrackSortKey.PlayCount, TrackSortKey.Duration)

@Composable
fun LibraryScreen() {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val player by app.graph.player.state.collectAsState()
    var tab by rememberSaveable { mutableIntStateOf(1) }
    var trackKey by rememberSaveable { mutableIntStateOf(0) }
    var trackDesc by rememberSaveable { mutableStateOf(false) }
    var albumKey by rememberSaveable { mutableIntStateOf(1) }
    var albumDesc by rememberSaveable { mutableStateOf(false) }
    val colors = MiuixTheme.colorScheme

    val tracks = remember(snap, trackKey, trackDesc) { snap.tracks.values.toList().sortedByKey(TrackKeys[trackKey], trackDesc) }
    val albums = remember(snap, albumKey, albumDesc) { snap.albums.values.toList().sortedByKey(AlbumSortKey.entries[albumKey], albumDesc) }
    val artists = remember(snap) { snap.artists.values.filter { it.trackCount > 0 || it.albumCount > 0 }.sortedWith(compareBy(TextOrder) { it.sortName }) }
    val gridState = rememberLazyGridState()

    GridPage(
        title = "音乐库",
        subtitle = "${snap.tracks.size} 首 · ${snap.albums.size} 张专辑 · ${artists.size} 位艺术家",
        onBack = null,
        gridState = gridState,
        columns = GridCells.Adaptive(150.dp),
    ) {
        item(span = { GridItemSpan(maxLineSpan) }, key = "tabs") {
            Row(Modifier.fillMaxWidth().padding(bottom = 4.dp)) {
                TeakPagerTabs(options = LibraryTabs, selected = tab, onSelect = { tab = it }, plain = true, backdrop = null)
            }
        }
        when (tab) {
            0 -> {
                item(span = { GridItemSpan(maxLineSpan) }, key = "sort_t") {
                    SortBar(
                        TrackKeys.map { it.label }, trackKey, trackDesc, { trackKey = it }, { trackDesc = !trackDesc },
                        horizontalPadding = 0.dp,
                        trailing = {
                            Glyph(SpindleIcons.Shuffle, colors.onSurfaceVariantSummary, Modifier.clickable { app.graph.player.play(tracks, shuffle = true) }, 22.dp)
                        },
                    )
                }
                itemsIndexed(tracks, key = { _, t -> "t" + t.id }, span = { _, _ -> GridItemSpan(maxLineSpan) }) { i, t ->
                    TrackRow(
                        t, onClick = { app.graph.player.play(tracks, i) },
                        playing = player.current?.trackId == t.id,
                        horizontalPadding = 0.dp,
                        onLongClick = { app.trackMenu = top.finall.spindle.ui.TrackMenu(t) },
                    ) { TrackMoreButton(t) }
                }
            }
            1 -> {
                item(span = { GridItemSpan(maxLineSpan) }, key = "sort_a") {
                    SortBar(AlbumSortKey.entries.map { it.label }, albumKey, albumDesc, { albumKey = it }, { albumDesc = !albumDesc }, horizontalPadding = 0.dp)
                }
                items(albums, key = { "a" + it.id }) { a ->
                    AlbumCard(a, { app.push(Route.Album(a.id)) }, subtitle = listOfNotNull(a.albumArtist.ifBlank { null }, a.year?.toString()).joinToString(" · "))
                }
            }
            2 -> items(artists, key = { "r" + it.id }, span = { GridItemSpan(maxLineSpan) }) { a ->
                ArtistRow(a, { app.push(Route.Artist(a.id)) }, horizontalPadding = 0.dp)
            }
            else -> items(snap.genres, key = { "g$it" }, span = { GridItemSpan(maxLineSpan) }) { g ->
                val count = remember(snap, g) { snap.tracks.values.count { g in it.genres } }
                Row(
                    Modifier.fillMaxWidth().clickable { app.push(Route.Genre(g)) }.padding(vertical = 15.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(g, fontSize = 16.sp, color = colors.onSurface, modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text("$count 首", fontSize = 13.sp, color = colors.onSurfaceVariantSummary)
                }
            }
        }
    }
}
