package top.finall.spindle

import android.app.Application
import android.content.Context
import android.os.Build
import androidx.lifecycle.DefaultLifecycleObserver
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.ProcessLifecycleOwner
import androidx.work.Configuration
import androidx.work.WorkManager
import coil3.ImageLoader
import coil3.SingletonImageLoader
import coil3.disk.DiskCache
import coil3.disk.directory
import coil3.memory.MemoryCache
import coil3.network.okhttp.OkHttpNetworkFetcherFactory
import coil3.request.crossfade
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import top.finall.spindle.data.EmbyClient
import top.finall.spindle.data.EqualizerConfig
import top.finall.spindle.data.LibraryRepository
import top.finall.spindle.data.ServerSession
import top.finall.spindle.data.Settings
import top.finall.spindle.data.SyncScheduler
import top.finall.spindle.playback.PlayerConnection
import java.util.concurrent.TimeUnit

class AppGraph private constructor(val context: Context) {
    val settings = Settings(context)
    val http: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(30, TimeUnit.SECONDS)
        .pingInterval(25, TimeUnit.SECONDS)
        .build()
    val client = EmbyClient(http, settings.deviceId, "${Build.MANUFACTURER} ${Build.MODEL}", BuildInfo.VERSION).also {
        it.session = settings.session
    }
    val library = LibraryRepository(context, client, settings)
    val sync = SyncScheduler(context, http, client, library, settings)
    val player = PlayerConnection(context)
    val downloads = top.finall.spindle.playback.Downloads(context, http, client)
    val smart = top.finall.spindle.data.SmartPlaylistStore(context)
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)

    /** 保存全局均衡器设置并通知正在运行的播放服务立即应用。 */
    fun setEqualizer(config: EqualizerConfig) {
        settings.equalizer = config
        player.refreshEqualizer()
    }

    /** 保存通知显示歌词开关并通知正在运行的播放服务立即生效。 */
    fun setNotificationLyrics(enabled: Boolean) {
        settings.updateNotificationLyrics(enabled)
        player.refreshNotificationLyrics()
    }

    fun onLoggedIn(session: ServerSession) {
        settings.saveSession(session)
        client.session = session
        sync.schedulePeriodic()
        sync.onForeground()
        downloads.resume()
    }

    suspend fun logout() {
        player.stopAndClear()
        downloads.removeAll()
        sync.disconnect()
        client.logout()
        client.session = null
        settings.saveSession(null)
        library.clear()
        sync.schedulePeriodic()
    }

    companion object {
        @Volatile private var instance: AppGraph? = null
        fun get(context: Context): AppGraph = instance ?: synchronized(this) {
            instance ?: AppGraph(context.applicationContext).also { instance = it }
        }
    }
}

object BuildInfo {
    const val VERSION = "0.3.11"
}

class SpindleApp : Application(), SingletonImageLoader.Factory, Configuration.Provider {
    override val workManagerConfiguration: Configuration get() = Configuration.Builder().build()

    override fun onCreate() {
        super.onCreate()
        val graph = AppGraph.get(this)
        graph.scope.launch { graph.library.load(); graph.downloads.resume() }
        graph.sync.schedulePeriodic()
        ProcessLifecycleOwner.get().lifecycle.addObserver(object : DefaultLifecycleObserver {
            override fun onStart(owner: LifecycleOwner) = graph.sync.onForeground()
            override fun onStop(owner: LifecycleOwner) = graph.sync.onBackground()
        })
    }

    override fun newImageLoader(context: coil3.PlatformContext): ImageLoader {
        val graph = AppGraph.get(this)
        return ImageLoader.Builder(context)
            .components { add(OkHttpNetworkFetcherFactory(callFactory = { graph.http })) }
            .memoryCache { MemoryCache.Builder().maxSizePercent(context, 0.2).build() }
            .diskCache { DiskCache.Builder().directory(cacheDir.resolve("images")).maxSizeBytes(300L * 1024 * 1024).build() }
            .crossfade(true)
            .build()
    }
}
