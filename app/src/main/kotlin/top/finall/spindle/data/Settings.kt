package top.finall.spindle.data

import android.content.Context
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import kotlinx.serialization.json.Json

/** 音质档位：null = 原始文件。 */
enum class StreamQuality(val label: String, val bitrate: Int?) {
    Original("原始音质", null),
    High("320 kbps", 320_000),
    Medium("192 kbps", 192_000),
    Low("128 kbps", 128_000),
}

enum class SyncInterval(val label: String, val minutes: Long) {
    Off("关闭", 0), M15("每 15 分钟", 15), H1("每小时", 60), H6("每 6 小时", 360), D1("每天", 1440),
}

class Settings(context: Context) {
    private val prefs = context.getSharedPreferences("settings", Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true }

    var session: ServerSession? by mutableStateOf(
        prefs.getString("session", null)?.let { runCatching { json.decodeFromString<ServerSession>(it) }.getOrNull() },
    )
        private set

    fun saveSession(s: ServerSession?) {
        session = s
        prefs.edit().apply { if (s == null) remove("session") else putString("session", json.encodeToString(s)) }.apply()
    }

    val deviceId: String = prefs.getString("device_id", null) ?: java.util.UUID.randomUUID().toString().also {
        prefs.edit().putString("device_id", it).apply()
    }

    private fun intPref(key: String, def: Int) = mutableIntStateOf(prefs.getInt(key, def))

    private val wifiQualityState = intPref("q_wifi", StreamQuality.Original.ordinal)
    var wifiQuality: StreamQuality
        get() = StreamQuality.entries[wifiQualityState.intValue]
        set(v) { wifiQualityState.intValue = v.ordinal; prefs.edit().putInt("q_wifi", v.ordinal).apply() }

    private val mobileQualityState = intPref("q_mobile", StreamQuality.High.ordinal)
    var mobileQuality: StreamQuality
        get() = StreamQuality.entries[mobileQualityState.intValue]
        set(v) { mobileQualityState.intValue = v.ordinal; prefs.edit().putInt("q_mobile", v.ordinal).apply() }

    private val syncIntervalState = intPref("sync_interval", SyncInterval.H1.ordinal)
    var syncInterval: SyncInterval
        get() = SyncInterval.entries[syncIntervalState.intValue]
        set(v) { syncIntervalState.intValue = v.ordinal; prefs.edit().putInt("sync_interval", v.ordinal).apply() }

    private val cacheSizeState = intPref("cache_mb", 2048)
    var cacheSizeMb: Int
        get() = cacheSizeState.intValue
        set(v) { cacheSizeState.intValue = v; prefs.edit().putInt("cache_mb", v).apply() }

    private val themeState = intPref("theme", 0)
    /** 0 跟随系统，1 浅色，2 深色 */
    var themeMode: Int
        get() = themeState.intValue
        set(v) { themeState.intValue = v; prefs.edit().putInt("theme", v).apply() }

    var blurEnabled by mutableStateOf(prefs.getBoolean("blur", true))
        private set
    fun updateBlur(v: Boolean) { blurEnabled = v; prefs.edit().putBoolean("blur", v).apply() }

    var reportPlayback by mutableStateOf(prefs.getBoolean("report", true))
        private set
    fun updateReport(v: Boolean) { reportPlayback = v; prefs.edit().putBoolean("report", v).apply() }

    var notificationLyrics by mutableStateOf(prefs.getBoolean("notification_lyrics", false))
        private set
    fun updateNotificationLyrics(v: Boolean) {
        notificationLyrics = v
        prefs.edit().putBoolean("notification_lyrics", v).apply()
    }

    var gapless by mutableStateOf(prefs.getBoolean("gapless", true))
        private set
    fun updateGapless(v: Boolean) { gapless = v; prefs.edit().putBoolean("gapless", v).apply() }

    private val replayGainState = intPref("rg_mode", 0)
    /** 0 关闭，1 曲目增益，2 专辑增益 */
    var replayGainMode: Int
        get() = replayGainState.intValue
        set(v) { replayGainState.intValue = v; prefs.edit().putInt("rg_mode", v).apply() }

    private val rgPreampState = intPref("rg_preamp", 0)
    var replayGainPreampDb: Int
        get() = rgPreampState.intValue
        set(v) { rgPreampState.intValue = v; prefs.edit().putInt("rg_preamp", v).apply() }

    private val rgFallbackState = intPref("rg_fallback", 0)
    /** 文件没有 ReplayGain 标签时使用的增益。 */
    var replayGainFallbackDb: Int
        get() = rgFallbackState.intValue
        set(v) { rgFallbackState.intValue = v; prefs.edit().putInt("rg_fallback", v).apply() }

    private var equalizerState by mutableStateOf(loadEqualizer())
    /** 全局均衡器：10 段增益 + 全局增益，持久化并在所有播放中生效。 */
    var equalizer: EqualizerConfig
        get() = equalizerState
        set(v) {
            val normalized = v.normalized()
            equalizerState = normalized
            prefs.edit().putString("equalizer", json.encodeToString(normalized)).apply()
        }

    private fun loadEqualizer(): EqualizerConfig {
        val raw = prefs.getString("equalizer", null) ?: return EqualizerConfig()
        return runCatching { json.decodeFromString<EqualizerConfig>(raw).normalized() }.getOrDefault(EqualizerConfig())
    }

    /** 首页「固定的歌单」，按固定顺序。Emby 歌单存 ID，智能歌单存「smart:<id>」。 */
    var pinnedPlaylists by mutableStateOf(
        prefs.getString("pinned_playlists", null)?.split('\n')?.filter { it.isNotBlank() } ?: emptyList(),
    )
        private set

    fun isPinned(key: String) = key in pinnedPlaylists

    fun togglePinned(key: String) {
        pinnedPlaylists = if (key in pinnedPlaylists) pinnedPlaylists - key else pinnedPlaylists + key
        prefs.edit().putString("pinned_playlists", pinnedPlaylists.joinToString("\n")).apply()
    }

    fun getString(key: String): String? = prefs.getString(key, null)
    fun putString(key: String, value: String?) = prefs.edit().apply { if (value == null) remove(key) else putString(key, value) }.apply()
}
