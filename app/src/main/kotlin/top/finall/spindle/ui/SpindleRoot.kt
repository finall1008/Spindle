package top.finall.spindle.ui

import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.rememberVectorPainter
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.aritxonly.teak.common.material.LocalTeakBackdrop
import com.aritxonly.teak.common.material.TeakGlassIconButton
import com.aritxonly.teak.common.navigation.TeakFloatingTabBar
import com.aritxonly.teak.common.navigation.TeakFloatingTabBarDefaults
import com.aritxonly.teak.common.navigation.TeakFloatingTabItem
import com.aritxonly.teak.common.navigation.TeakFloatingTabLayout
import top.finall.spindle.AppGraph
import top.finall.spindle.ui.components.Glyph
import top.finall.spindle.ui.nowplaying.PlayingDisc
import top.finall.spindle.ui.nowplaying.NowPlayingScreen
import top.finall.spindle.ui.screens.AlbumScreen
import top.finall.spindle.ui.screens.ArtistScreen
import top.finall.spindle.ui.screens.EqualizerScreen
import top.finall.spindle.ui.screens.GenreScreen
import top.finall.spindle.ui.screens.HomeScreen
import top.finall.spindle.ui.screens.LibraryScreen
import top.finall.spindle.ui.screens.LoginScreen
import top.finall.spindle.ui.screens.PlaylistScreen
import top.finall.spindle.ui.screens.PlaylistsScreen
import top.finall.spindle.ui.screens.SearchScreen
import top.finall.spindle.ui.screens.SettingsScreen
import top.finall.spindle.ui.screens.TrackListScreen
import top.finall.spindle.ui.sheets.AddToPlaylistSheet
import top.finall.spindle.ui.sheets.EditMetadataSheet
import top.finall.spindle.ui.sheets.TrackMenuSheet
import top.yukonga.miuix.kmp.blur.layerBackdrop
import top.yukonga.miuix.kmp.blur.rememberLayerBackdrop
import top.yukonga.miuix.kmp.theme.MiuixTheme

@Composable
fun SpindleRoot(graph: AppGraph) {
    var forceDarkSystemBars by remember { mutableStateOf(false) }
    SpindleTheme(graph.settings, forceDarkSystemBars = { forceDarkSystemBars }) {
        val context = LocalContext.current
        val event by graph.library.events.collectAsState()
        LaunchedEffect(event) {
            event?.let { Toast.makeText(context, it, Toast.LENGTH_SHORT).show(); graph.library.consumeEvent() }
        }
        if (graph.settings.session == null) {
            LoginScreen(graph)
        } else {
            val state = remember(graph) { AppState(graph) }
            CompositionLocalProvider(LocalAppState provides state) {
                MainShell(state, onNowPlayingVisibleChange = { forceDarkSystemBars = it })
            }
        }
    }
}

@Composable
private fun MainShell(app: AppState, onNowPlayingVisibleChange: (Boolean) -> Unit) {
    val bg = MiuixTheme.colorScheme.background
    val backdrop = rememberLayerBackdrop { drawRect(bg); drawContent() }
    val player by app.graph.player.state.collectAsState()
    BackHandler(enabled = app.stack.isNotEmpty() || app.nowPlayingOpen || app.trackMenu != null || app.tab != Tab.Home) { app.back() }

    Box(Modifier.fillMaxSize().background(bg)) {
        Box(Modifier.fillMaxSize().layerBackdrop(backdrop)) {
            val key = app.top ?: app.tab
            AnimatedContent(
                targetState = key,
                transitionSpec = {
                    if (targetState is Tab && initialState is Tab) {
                        fadeIn(tween(220)) togetherWith fadeOut(tween(160))
                    } else if (app.navForward) {
                        (slideInHorizontally(tween(340)) { it } + fadeIn(tween(220))) togetherWith
                            (slideOutHorizontally(tween(340)) { -it / 4 } + fadeOut(tween(280)))
                    } else {
                        (slideInHorizontally(tween(340)) { -it / 4 } + fadeIn(tween(260))) togetherWith
                            (slideOutHorizontally(tween(340)) { it } + fadeOut(tween(220)))
                    }
                },
                label = "nav",
            ) { target ->
                when (target) {
                    Tab.Home -> HomeScreen()
                    Tab.Library -> LibraryScreen()
                    Tab.Playlists -> PlaylistsScreen()
                    is Route.Album -> AlbumScreen(target.id)
                    is Route.Artist -> ArtistScreen(target.id)
                    is Route.Genre -> GenreScreen(target.name)
                    is Route.Playlist -> PlaylistScreen(target.id)
                    is Route.Smart -> top.finall.spindle.ui.screens.SmartPlaylistScreen(target.id)
                    is Route.Tracks -> TrackListScreen(target.kind)
                    Route.Search -> SearchScreen()
                    Route.Settings -> SettingsScreen()
                    Route.Equalizer -> EqualizerScreen()
                }
            }
        }

        CompositionLocalProvider(LocalTeakBackdrop provides backdrop) {
            BottomDock(app, playing = player.current != null, Modifier.align(Alignment.BottomCenter))
        }

        NowPlayingScreen(
            open = app.nowPlayingOpen,
            onClose = { app.nowPlayingOpen = false },
            onVisibleChange = onNowPlayingVisibleChange,
        )

        TrackMenuSheet()
        AddToPlaylistSheet()
        EditMetadataSheet()
    }
}

/**
 * 底部：悬浮 Tab 栏 + 搜索键 + 正在播放唱片。二级页面只保留唱片，浮在右下角。
 */
@Composable
private fun BottomDock(app: AppState, playing: Boolean, modifier: Modifier) {
    val colors = MiuixTheme.colorScheme
    val home = rememberVectorPainter(SpindleIcons.Home)
    val library = rememberVectorPainter(SpindleIcons.Library)
    val playlists = rememberVectorPainter(SpindleIcons.Playlist)
    val items = remember(home, library, playlists) {
        listOf(
            TeakFloatingTabItem(Tab.Home.key, Tab.Home.label, home, home),
            TeakFloatingTabItem(Tab.Library.key, Tab.Library.label, library, library),
            TeakFloatingTabItem(Tab.Playlists.key, Tab.Playlists.label, playlists, playlists),
        )
    }
    val height = TeakFloatingTabBarDefaults.CurrentHeight
    val gap = TeakFloatingTabBarDefaults.DetachedSpacing
    Row(
        modifier.fillMaxWidth().navigationBarsPadding().padding(start = 16.dp, end = 16.dp, top = 6.dp, bottom = 8.dp),
        // 一级页面整体居中；二级页面只剩唱片，靠右下
        horizontalArrangement = if (app.stack.isEmpty()) Arrangement.Center else Arrangement.End,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        AnimatedVisibility(
            visible = app.stack.isEmpty(),
            modifier = Modifier.weight(1f, fill = false),
            enter = slideInVertically { it * 2 } + fadeIn(),
            exit = slideOutVertically { it * 2 } + fadeOut(),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                TeakFloatingTabBar(
                    items = items,
                    selectedKey = app.tab.key,
                    onItemSelected = { item -> app.selectTab(Tab.entries.first { it.key == item.key }) },
                    modifier = Modifier.weight(1f, fill = false),
                    layout = TeakFloatingTabLayout.Stacked,
                    selectedContentColor = Accent,
                )
                Spacer(Modifier.width(gap))
                TeakGlassIconButton(onClick = { app.push(Route.Search) }, size = height) {
                    Glyph(SpindleIcons.Search, colors.onSurface, size = TeakFloatingTabBarDefaults.DetachedIconSize)
                }
            }
        }
        AnimatedVisibility(
            visible = playing,
            enter = scaleIn(initialScale = 0.4f) + fadeIn(),
            exit = scaleOut(targetScale = 0.4f) + fadeOut(),
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Spacer(Modifier.width(gap))
                PlayingDisc(size = height, onOpen = { app.nowPlayingOpen = true })
            }
        }
    }
}
