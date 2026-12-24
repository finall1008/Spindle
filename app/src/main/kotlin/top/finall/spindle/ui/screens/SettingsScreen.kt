package top.finall.spindle.ui.screens

import android.text.format.DateUtils
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.unit.dp
import com.aritxonly.teak.common.chrome.TeakChromeDefaults
import com.aritxonly.teak.common.chrome.TeakPageScaffold
import com.aritxonly.teak.common.chrome.rememberTeakPageScrollState
import com.aritxonly.teak.common.settings.TeakSettingsActionRow
import com.aritxonly.teak.common.settings.TeakSettingsCard
import com.aritxonly.teak.common.settings.TeakSettingsDropdownRow
import com.aritxonly.teak.common.settings.TeakSettingsPage
import com.aritxonly.teak.common.settings.TeakSettingsSwitchRow
import com.aritxonly.teak.common.settings.TeakSettingsValueRow
import kotlinx.coroutines.launch
import top.finall.spindle.BuildInfo
import top.finall.spindle.data.StreamQuality
import top.finall.spindle.data.SyncInterval
import top.finall.spindle.data.SyncState
import top.finall.spindle.playback.PlaybackService
import top.finall.spindle.ui.Accent
import top.finall.spindle.ui.Route
import top.finall.spindle.ui.appState
import top.finall.spindle.ui.sheets.ConfirmDialog

private val CacheSizes = listOf(512, 1024, 2048, 4096, 8192)

@Composable
fun SettingsScreen() {
    val app = appState()
    val graph = app.graph
    val settings = graph.settings
    val session = settings.session
    val snap by graph.library.snapshot.collectAsState()
    val sync by graph.library.syncState.collectAsState()
    val pending by graph.library.pending.collectAsState()
    val scope = rememberCoroutineScope()
    var confirmLogout by remember { mutableStateOf(false) }
    val pageState = rememberTeakPageScrollState()
    val context = androidx.compose.ui.platform.LocalContext.current

    TeakPageScaffold(title = "设置", onBack = { app.back() }, pageState = pageState) {
        TeakSettingsPage(
            title = "设置",
            pageState = pageState,
            contentPadding = androidx.compose.foundation.layout.PaddingValues(
                start = TeakChromeDefaults.ContentHorizontalPadding, end = TeakChromeDefaults.ContentHorizontalPadding,
                top = TeakChromeDefaults.ContentTopPadding, bottom = 160.dp,
            ),
        ) {
            item {
                TeakSettingsCard("服务器") {
                    TeakSettingsValueRow("服务器", session?.serverName?.ifBlank { null } ?: session?.baseUrl.orEmpty())
                    // 地址较长：放在标题下方作为摘要，避免挤在右侧换行
                    top.yukonga.miuix.kmp.basic.BasicComponent(
                        title = "地址",
                        summary = session?.baseUrl?.removeSuffix("/emby").orEmpty(),
                    )
                    TeakSettingsValueRow("用户", session?.userName.orEmpty())
                    TeakSettingsActionRow("退出登录", color = Accent) { confirmLogout = true }
                }
            }
            item {
                TeakSettingsCard("同步") {
                    val status = when (val s = sync) {
                        is SyncState.Running -> s.message
                        is SyncState.Failed -> "失败：${s.message}"
                        SyncState.Idle -> if (snap.lastSyncMs == 0L) "从未同步" else DateUtils.getRelativeTimeSpanString(snap.lastSyncMs).toString()
                    }
                    TeakSettingsValueRow("上次同步", status)
                    TeakSettingsValueRow("本地索引", "${snap.tracks.size} 首 · ${snap.albums.size} 专辑 · ${snap.playlists.size} 歌单")
                    val waiting = pending.playlists.size + pending.favorites.size
                    if (waiting > 0) TeakSettingsValueRow("待写回", "$waiting 项")
                    TeakSettingsActionRow("立即同步") { scope.launch { graph.library.sync() } }
                    TeakSettingsActionRow("完整重新同步") { scope.launch { graph.library.sync(full = true) } }
                    TeakSettingsDropdownRow(
                        title = "后台自动同步",
                        description = "前台时通过服务器推送实时同步",
                        options = SyncInterval.entries.map { it.label },
                        selected = settings.syncInterval.ordinal,
                        onSelected = { settings.syncInterval = SyncInterval.entries[it]; graph.sync.schedulePeriodic() },
                    )
                }
            }
            item {
                TeakSettingsCard("播放") {
                    TeakSettingsDropdownRow(
                        title = "Wi-Fi 音质", options = StreamQuality.entries.map { it.label },
                        selected = settings.wifiQuality.ordinal, onSelected = { settings.wifiQuality = StreamQuality.entries[it] },
                    )
                    TeakSettingsDropdownRow(
                        title = "移动网络音质", options = StreamQuality.entries.map { it.label },
                        selected = settings.mobileQuality.ordinal, onSelected = { settings.mobileQuality = StreamQuality.entries[it] },
                    )
                    TeakSettingsDropdownRow(
                        title = "边听边存缓存上限", description = "重启应用后生效",
                        options = CacheSizes.map { if (it >= 1024) "${it / 1024} GB" else "$it MB" },
                        selected = CacheSizes.indexOf(settings.cacheSizeMb).coerceAtLeast(0),
                        onSelected = { settings.cacheSizeMb = CacheSizes[it] },
                    )
                    val used = remember { runCatching { PlaybackService.cache(context, settings.cacheSizeMb).cacheSpace }.getOrDefault(0L) }
                    TeakSettingsValueRow("已缓存", "%.1f MB".format(used / 1024.0 / 1024.0))
                    TeakSettingsActionRow("全局均衡器", trailing = settings.equalizer.summary) { app.push(Route.Equalizer) }
                    TeakSettingsDropdownRow(
                        title = "ReplayGain", description = "读取文件中的响度标签，统一音量",
                        options = listOf("关闭", "按曲目", "按专辑"),
                        selected = settings.replayGainMode,
                        onSelected = { settings.replayGainMode = it; graph.player.refreshEqualizer() },
                    )
                    if (settings.replayGainMode != 0) {
                        val gains = listOf(-12, -9, -6, -3, 0)
                        TeakSettingsDropdownRow(
                            title = "无标签时的增益", options = gains.map { "$it dB" },
                            selected = gains.indexOf(settings.replayGainFallbackDb).coerceAtLeast(0),
                            onSelected = { settings.replayGainFallbackDb = gains[it]; graph.player.refreshEqualizer() },
                        )
                    }
                    TeakSettingsSwitchRow("向服务器上报播放", "更新 Emby 中的播放次数与最近播放", settings.reportPlayback) { settings.updateReport(it) }
                    TeakSettingsSwitchRow("通知显示歌词", "系统持续通知用实时歌词替代歌曲标题", settings.notificationLyrics) { graph.setNotificationLyrics(it) }
                }
            }
            item {
                val dl by graph.downloads.states.collectAsState()
                val done = dl.values.count { it == top.finall.spindle.playback.DownloadState.Done }
                val pendingDl = dl.values.count { it is top.finall.spindle.playback.DownloadState.Queued || it is top.finall.spindle.playback.DownloadState.Running }
                var confirmClear by remember { mutableStateOf(false) }
                TeakSettingsCard("离线下载") {
                    TeakSettingsValueRow("已下载", "$done 首 · %.0f MB".format(graph.downloads.usedBytes() / 1024.0 / 1024.0))
                    if (pendingDl > 0) TeakSettingsValueRow("下载中", "$pendingDl 首")
                    TeakSettingsActionRow("查看已下载") { app.push(top.finall.spindle.ui.Route.Tracks(top.finall.spindle.ui.TrackListKind.Downloaded)) }
                    if (dl.isNotEmpty()) TeakSettingsActionRow("删除全部下载", color = Accent) { confirmClear = true }
                }
                if (confirmClear) {
                    ConfirmDialog("删除全部下载", "已下载的 $done 首歌曲会从本机删除。", "删除", onDismiss = { confirmClear = false }) {
                        confirmClear = false; graph.downloads.removeAll()
                    }
                }
            }
            item {
                TeakSettingsCard("界面") {
                    TeakSettingsDropdownRow(
                        title = "深色模式", options = listOf("跟随系统", "浅色", "深色"),
                        selected = settings.themeMode, onSelected = { settings.themeMode = it },
                    )
                    TeakSettingsSwitchRow("玻璃材质", "底栏与按钮的模糊、折射效果", settings.blurEnabled) { settings.updateBlur(it) }
                }
            }
            item {
                TeakSettingsCard("关于") {
                    TeakSettingsValueRow("版本", BuildInfo.VERSION)
                    TeakSettingsValueRow("界面", "TeakUI · Miuix（GPLv3 / Apache-2.0）")
                }
            }
        }
    }

    if (confirmLogout) {
        ConfirmDialog("退出登录", "将清除本地音乐库索引和播放队列。", "退出", onDismiss = { confirmLogout = false }) {
            confirmLogout = false
            scope.launch { graph.logout() }
        }
    }
}
