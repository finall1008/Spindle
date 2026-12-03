package top.finall.spindle.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.unit.dp
import top.finall.spindle.data.TextOrder
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.TrackMenu
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.components.AlbumCard
import top.finall.spindle.ui.components.ArtistRow
import top.finall.spindle.ui.components.EmptyState
import top.finall.spindle.ui.components.ListPage
import top.finall.spindle.ui.components.SectionHeader
import top.finall.spindle.ui.components.TrackMoreButton
import top.finall.spindle.ui.components.TrackRow
import top.yukonga.miuix.kmp.basic.TextField

private fun String.matches(q: List<String>) = q.all { contains(it, ignoreCase = true) }

@Composable
fun SearchScreen() {
    val app = appState()
    val snap by app.graph.library.snapshot.collectAsState()
    val player by app.graph.player.state.collectAsState()
    var query by rememberSaveable { mutableStateOf("") }
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }

    val terms = query.trim().split(Regex("\\s+")).filter { it.isNotBlank() }
    val tracks = remember(snap, query) {
        if (terms.isEmpty()) emptyList() else snap.tracks.values
            .filter { "${it.name} ${it.artistText} ${it.album} ${it.albumArtist}".matches(terms) }
            .sortedWith(compareByDescending<top.finall.spindle.data.Track> { it.name.startsWith(terms.first(), true) }.thenBy(TextOrder) { it.sortName })
            .take(200)
    }
    val albums = remember(snap, query) {
        if (terms.isEmpty()) emptyList() else snap.albums.values.filter { "${it.name} ${it.albumArtist}".matches(terms) }.take(30)
    }
    val artists = remember(snap, query) {
        if (terms.isEmpty()) emptyList() else snap.artists.values.filter { it.name.matches(terms) && (it.trackCount > 0 || it.albumCount > 0) }.take(20)
    }

    ListPage(title = "搜索", onBack = { app.back() }) {
        item("field") {
            TextField(
                value = query, onValueChange = { query = it }, label = "歌曲、专辑、艺术家", singleLine = true,
                modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp).focusRequester(focus),
            )
        }
        if (terms.isNotEmpty() && tracks.isEmpty() && albums.isEmpty() && artists.isEmpty()) {
            item { EmptyState("没有找到「$query」") }
        }
        if (artists.isNotEmpty()) {
            item("ar_h") { SectionHeader("艺术家") }
            items(artists, key = { "ar" + it.id }) { a -> ArtistRow(a, { app.push(Route.Artist(a.id)) }) }
        }
        if (albums.isNotEmpty()) {
            item("al_h") { SectionHeader("专辑") }
            item("al") {
                LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(14.dp)) {
                    items(albums, key = { it.id }) { a -> AlbumCard(a, { app.push(Route.Album(a.id)) }, Modifier.width(130.dp)) }
                }
            }
        }
        if (tracks.isNotEmpty()) {
            item("tr_h") { SectionHeader("歌曲") }
            itemsIndexed(tracks, key = { _, t -> "t" + t.id }) { i, t ->
                TrackRow(t, onClick = { app.graph.player.play(tracks, i) }, playing = player.current?.trackId == t.id, onLongClick = { app.trackMenu = TrackMenu(t) }) {
                    TrackMoreButton(t)
                }
            }
        }
    }
}
