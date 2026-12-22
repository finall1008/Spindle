package top.finall.spindle.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import top.finall.spindle.AppGraph
import top.finall.spindle.data.Track

sealed interface Route {
    data class Album(val id: String) : Route
    data class Artist(val id: String) : Route
    data class Genre(val name: String) : Route
    data class Playlist(val id: String) : Route
    data class Smart(val id: String) : Route
    data class Tracks(val kind: TrackListKind) : Route
    data object Search : Route
    data object Settings : Route
    data object Equalizer : Route
}

enum class TrackListKind(val title: String) { Favorites("我喜欢"), RecentlyAdded("最近添加"), MostPlayed("最常播放"), RecentlyPlayed("最近播放"), Downloaded("已下载") }

enum class Tab(val key: String, val label: String) { Home("home", "首页"), Library("library", "音乐库"), Playlists("playlists", "歌单") }

/** 曲目操作菜单的上下文：来自播放列表时可以「从歌单移除」。 */
data class TrackMenu(val track: Track, val playlistId: String? = null, val playlistIndex: Int? = null, val queueIndex: Int? = null)

class AppState(val graph: AppGraph) {
    var tab by mutableStateOf(Tab.Home)
    val stack = mutableStateListOf<Route>()
    var nowPlayingOpen by mutableStateOf(false)
    var trackMenu by mutableStateOf<TrackMenu?>(null)
    var addToPlaylist by mutableStateOf<List<Track>?>(null)
    var editTrack by mutableStateOf<Track?>(null)
    /** 唱片按钮在窗口中的位置：正在播放页从这里展开、收回。 */
    var discBounds by mutableStateOf(androidx.compose.ui.geometry.Rect.Zero)
    /** 最近一次导航是否为前进（决定转场方向）。 */
    var navForward by mutableStateOf(true)
        private set

    val top: Route? get() = stack.lastOrNull()

    fun push(route: Route) {
        nowPlayingOpen = false
        navForward = true
        if (stack.lastOrNull() != route) stack.add(route)
    }

    fun back(): Boolean = when {
        trackMenu != null -> { trackMenu = null; true }
        nowPlayingOpen -> { nowPlayingOpen = false; true }
        stack.isNotEmpty() -> { navForward = false; stack.removeAt(stack.lastIndex); true }
        tab != Tab.Home -> { tab = Tab.Home; true }
        else -> false
    }

    fun selectTab(t: Tab) {
        navForward = false
        if (tab == t) stack.clear() else { tab = t; stack.clear() }
    }

    fun toast(msg: String) = graph.library.toast(msg)
}

val LocalAppState = staticCompositionLocalOf<AppState> { error("no app state") }

@Composable
fun appState(): AppState = LocalAppState.current
