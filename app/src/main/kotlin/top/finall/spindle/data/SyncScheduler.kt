package top.finall.spindle.data

import android.content.Context
import android.util.Log
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import top.finall.spindle.AppGraph
import java.util.concurrent.TimeUnit

class SyncWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        val graph = AppGraph.get(applicationContext)
        if (graph.client.session == null) return Result.success()
        return if (graph.library.sync()) Result.success() else Result.retry()
    }
}

/**
 * 自动同步：
 * - 前台时连 Emby WebSocket，收到库变更 / 用户数据变更推送后合并触发增量同步；
 * - 后台用 WorkManager 周期同步。
 */
class SyncScheduler(
    private val context: Context,
    private val http: OkHttpClient,
    private val client: EmbyClient,
    private val library: LibraryRepository,
    private val settings: Settings,
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var socket: WebSocket? = null
    private var keepAlive: Job? = null
    private var reconnect: Job? = null
    private var foreground = false
    private val json = Json { ignoreUnknownKeys = true }

    fun schedulePeriodic() {
        val wm = WorkManager.getInstance(context)
        val interval = settings.syncInterval
        if (interval == SyncInterval.Off || client.session == null) {
            wm.cancelUniqueWork(WORK); return
        }
        val req = PeriodicWorkRequestBuilder<SyncWorker>(interval.minutes, TimeUnit.MINUTES)
            .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
            .build()
        wm.enqueueUniquePeriodicWork(WORK, ExistingPeriodicWorkPolicy.UPDATE, req)
    }

    fun onForeground() {
        foreground = true
        if (client.session == null) return
        library.requestSync(300)
        connect()
    }

    fun onBackground() {
        foreground = false
        disconnect()
    }

    fun disconnect() {
        reconnect?.cancel(); keepAlive?.cancel()
        socket?.close(1000, null); socket = null
    }

    private fun connect() {
        if (socket != null) return
        val url = client.webSocketUrl() ?: return
        socket = http.newWebSocket(Request.Builder().url(url).build(), object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) {
                webSocket.send("""{"MessageType":"SessionsStart","Data":"0,1500"}""")
                keepAlive?.cancel()
                keepAlive = scope.launch {
                    while (isActive) {
                        delay(30_000)
                        webSocket.send("""{"MessageType":"KeepAlive"}""")
                    }
                }
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                val type = runCatching { json.parseToJsonElement(text).jsonObject.str("MessageType") }.getOrNull()
                when (type) {
                    "LibraryChanged", "UserDataChanged", "RefreshProgress" -> if (type != "RefreshProgress") library.requestSync(2500)
                }
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                Log.w("SyncScheduler", "ws failure: ${t.message}")
                retry(webSocket)
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) = retry(webSocket)
        })
    }

    private fun retry(old: WebSocket) {
        if (socket !== old) return
        socket = null
        keepAlive?.cancel()
        if (!foreground) return
        reconnect?.cancel()
        reconnect = scope.launch { delay(10_000); if (foreground) connect() }
    }

    companion object {
        private const val WORK = "library-sync"
    }
}
