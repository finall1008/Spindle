package top.finall.spindle.playback

import android.content.Context
import android.net.Uri
import android.util.Log
import androidx.annotation.OptIn
import androidx.media3.common.util.UnstableApi
import androidx.media3.database.StandaloneDatabaseProvider
import androidx.media3.datasource.DataSpec
import androidx.media3.datasource.cache.CacheDataSource
import androidx.media3.datasource.cache.CacheWriter
import androidx.media3.datasource.cache.NoOpCacheEvictor
import androidx.media3.datasource.cache.SimpleCache
import androidx.media3.datasource.okhttp.OkHttpDataSource
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import okhttp3.OkHttpClient
import top.finall.spindle.data.EmbyClient
import top.finall.spindle.data.Track
import java.io.File

sealed interface DownloadState {
    data object Queued : DownloadState
    data class Running(val progress: Float) : DownloadState
    data object Done : DownloadState
    data class Failed(val message: String) : DownloadState
}

@Serializable
private data class DownloadIndex(val done: Set<String> = emptySet(), val queued: List<String> = emptyList())

/**
 * 离线下载：原始文件按「track:<id>:false」的缓存键写入独立的、不自动清理的缓存，
 * 播放时数据源先查这里（见 [PlaybackService]）。下载在应用进程内顺序进行，进程被杀后下次启动继续。
 */
@OptIn(UnstableApi::class)
class Downloads(private val context: Context, private val http: OkHttpClient, private val client: EmbyClient) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val json = Json { ignoreUnknownKeys = true }
    private val indexFile = File(context.filesDir, "downloads.json")

    val cache: SimpleCache by lazy {
        SimpleCache(File(context.filesDir, "downloads"), NoOpCacheEvictor(), StandaloneDatabaseProvider(context))
    }

    private val _states = MutableStateFlow<Map<String, DownloadState>>(emptyMap())
    val states: StateFlow<Map<String, DownloadState>> = _states.asStateFlow()

    private val queue = ArrayDeque<String>()
    private var worker: Job? = null
    private var current: Pair<String, CacheWriter>? = null

    init {
        val idx = runCatching { json.decodeFromString<DownloadIndex>(indexFile.readText()) }.getOrDefault(DownloadIndex())
        _states.value = idx.done.associateWith { DownloadState.Done } + idx.queued.associateWith { DownloadState.Queued }
        queue.addAll(idx.queued)
    }

    fun isDownloaded(trackId: String) = _states.value[trackId] == DownloadState.Done

    fun cacheKey(trackId: String) = "track:$trackId:false"

    /** 应用启动且已登录后调用，继续上次没下完的。 */
    fun resume() = kick()

    fun enqueue(tracks: List<Track>) {
        val ids = tracks.map { it.id }.filter { _states.value[it] !is DownloadState.Done && _states.value[it] !is DownloadState.Running }
        if (ids.isEmpty()) return
        synchronized(queue) { ids.forEach { if (it !in queue) queue.addLast(it) } }
        _states.update { m -> m + ids.associateWith { DownloadState.Queued } }
        persist()
        kick()
    }

    fun remove(trackIds: Collection<String>) {
        synchronized(queue) { queue.removeAll(trackIds.toSet()) }
        current?.let { (id, writer) -> if (id in trackIds) writer.cancel() }
        scope.launch {
            trackIds.forEach { id -> runCatching { cache.removeResource(cacheKey(id)) } }
            _states.update { it - trackIds.toSet() }
            persist()
        }
    }

    fun removeAll() = remove(_states.value.keys.toList())

    fun usedBytes(): Long = runCatching { cache.cacheSpace }.getOrDefault(0L)

    private fun kick() {
        if (worker?.isActive == true || client.session == null) return
        worker = scope.launch {
            while (isActive) {
                val id = synchronized(queue) { queue.removeFirstOrNull() } ?: break
                download(id)
            }
        }
    }

    private fun download(trackId: String) {
        val url = runCatching { client.streamUrl(trackId, null) }.getOrNull() ?: return
        val dataSource = CacheDataSource.Factory()
            .setCache(cache)
            .setUpstreamDataSourceFactory(OkHttpDataSource.Factory(http))
            .createDataSource()
        val spec = DataSpec.Builder().setUri(Uri.parse(url)).setKey(cacheKey(trackId)).build()
        val writer = CacheWriter(dataSource, spec, null) { length, cached, _ ->
            if (length > 0) _states.update { it + (trackId to DownloadState.Running(cached.toFloat() / length)) }
        }
        current = trackId to writer
        _states.update { it + (trackId to DownloadState.Running(0f)) }
        val result = runCatching { writer.cache() }
        current = null
        if (_states.value[trackId] == null) return // 下载过程中被移除
        _states.update {
            it + (trackId to result.fold({ DownloadState.Done }, { e ->
                Log.w("Downloads", "download $trackId failed", e)
                DownloadState.Failed(e.message ?: "下载失败")
            }))
        }
        persist()
    }

    private fun persist() {
        val m = _states.value
        val idx = DownloadIndex(
            done = m.filterValues { it == DownloadState.Done }.keys,
            queued = m.filterValues { it is DownloadState.Queued || it is DownloadState.Running }.keys.toList(),
        )
        runCatching { indexFile.writeText(json.encodeToString(idx)) }
    }
}
