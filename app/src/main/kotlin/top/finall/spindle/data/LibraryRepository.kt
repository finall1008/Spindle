package top.finall.spindle.data

import android.content.Context
import android.util.Log
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import java.io.File
import java.io.IOException
import java.time.Instant

sealed interface SyncState {
    data object Idle : SyncState
    data class Running(val message: String) : SyncState
    data class Failed(val message: String) : SyncState
}

@Serializable
data class PendingPlaylistEdit(val base: List<String>, val desired: List<String>)

@Serializable
data class PendingOps(
    val playlists: Map<String, PendingPlaylistEdit> = emptyMap(),
    val favorites: Map<String, Boolean> = emptyMap(),
)

/** 可编辑的元数据字段。 */
data class MetadataEdit(
    val title: String,
    val artists: List<String>,
    val album: String,
    val albumArtist: String,
    val genres: List<String>,
    val year: Int?,
    val trackNumber: Int?,
    val discNumber: Int?,
)

/**
 * 本地库镜像 + 写回队列 + 同步。
 *
 * 读：全部来自内存快照（持久化为 JSON）。写：先改本地快照并登记待同步操作，再尝试推送；
 * 推送失败的操作在下一次同步开头重试，播放列表以「期望序列」对账，见 [PlaylistReconcile]。
 */
class LibraryRepository(
    context: Context,
    private val client: EmbyClient,
    private val settings: Settings,
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = false }
    private val dir = File(context.filesDir, "library").apply { mkdirs() }
    private val libraryFile = File(dir, "library.json")
    private val pendingFile = File(dir, "pending.json")
    private val syncMutex = Mutex()
    private val writeMutex = Mutex()
    private val lyricsCache = object : LinkedHashMap<String, List<LyricLine>>(32, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, List<LyricLine>>?) = size > 32
    }

    private val _snapshot = MutableStateFlow(LibrarySnapshot())
    val snapshot: StateFlow<LibrarySnapshot> = _snapshot.asStateFlow()

    private val _pending = MutableStateFlow(PendingOps())
    val pending: StateFlow<PendingOps> = _pending.asStateFlow()

    private val _syncState = MutableStateFlow<SyncState>(SyncState.Idle)
    val syncState: StateFlow<SyncState> = _syncState.asStateFlow()

    private val _events = MutableStateFlow<String?>(null)
    /** 一次性的提示消息（UI 显示后清空）。 */
    val events: StateFlow<String?> = _events.asStateFlow()
    fun consumeEvent() { _events.value = null }
    fun toast(msg: String) { _events.value = msg }

    @Volatile private var loaded = false

    suspend fun load() = withContext(Dispatchers.IO) {
        if (loaded) return@withContext
        runCatching { if (libraryFile.exists()) _snapshot.value = json.decodeFromString(libraryFile.readText()) }
            .onFailure { Log.w(TAG, "library cache broken", it) }
        runCatching { if (pendingFile.exists()) _pending.value = json.decodeFromString(pendingFile.readText()) }
        loaded = true
    }

    private suspend fun persistSnapshot() = withContext(Dispatchers.IO) {
        writeMutex.withLock {
            val tmp = File(dir, "library.json.tmp")
            tmp.writeText(json.encodeToString(_snapshot.value))
            tmp.renameTo(libraryFile)
        }
    }

    private suspend fun persistPending() = withContext(Dispatchers.IO) {
        writeMutex.withLock { pendingFile.writeText(json.encodeToString(_pending.value)) }
    }

    suspend fun clear() = withContext(Dispatchers.IO) {
        _snapshot.value = LibrarySnapshot()
        _pending.value = PendingOps()
        synchronized(lyricsCache) { lyricsCache.clear() }
        libraryFile.delete(); pendingFile.delete()
    }

    // ---------- 查询 ----------

    fun playlistTrackIds(playlistId: String): List<String> {
        _pending.value.playlists[playlistId]?.let { return it.desired }
        return _snapshot.value.playlists.firstOrNull { it.id == playlistId }?.entries?.map { it.trackId } ?: emptyList()
    }

    fun tracks(ids: List<String>): List<Track> {
        val map = _snapshot.value.tracks
        return ids.mapNotNull { map[it] }
    }

    // ---------- 同步 ----------

    private var debounceJob: Job? = null

    /** 合并短时间内的多次触发（WebSocket 推送、前台恢复）。 */
    fun requestSync(delayMs: Long = 1500) {
        debounceJob?.cancel()
        debounceJob = scope.launch { delay(delayMs); sync() }
    }

    suspend fun sync(full: Boolean = false): Boolean {
        if (client.session == null) return false
        return syncMutex.withLock {
            load()
            runCatching { doSync(full) }
                .onSuccess { _syncState.value = SyncState.Idle }
                .onFailure {
                    Log.w(TAG, "sync failed", it)
                    _syncState.value = SyncState.Failed(it.message ?: it.javaClass.simpleName)
                }
                .isSuccess
        }
    }

    private suspend fun doSync(full: Boolean) {
        val started = Instant.now().minusSeconds(600).toString()
        flushPending()

        val prev = _snapshot.value
        val cursor = if (full || prev.schema != LibrarySnapshot.CurrentSchema) null else prev.syncCursor
        val tracks: MutableMap<String, Track>
        if (cursor == null || prev.tracks.isEmpty()) {
            tracks = LinkedHashMap()
            var start = 0
            while (true) {
                val (page, total) = client.fetchTracks(start, 500)
                page.forEach { tracks[it.id] = it }
                start += page.size
                _syncState.value = SyncState.Running("同步歌曲 $start/$total")
                if (page.isEmpty() || start >= total) break
            }
        } else {
            _syncState.value = SyncState.Running("增量同步")
            tracks = LinkedHashMap(prev.tracks)
            for (byUser in listOf(false, true)) {
                var start = 0
                while (true) {
                    val (page, total) = client.fetchTracks(
                        start, 500,
                        minDateLastSaved = cursor.takeIf { !byUser },
                        minDateLastSavedForUser = cursor.takeIf { byUser },
                    )
                    page.forEach { tracks[it.id] = it }
                    start += page.size
                    if (page.isEmpty() || start >= total) break
                }
            }
            val alive = client.fetchTrackIds()
            tracks.keys.retainAll(alive)
            // 服务器上有、本地没有的（例如游标之前漏掉的），补拉一次
            val missing = alive - tracks.keys
            if (missing.isNotEmpty()) {
                missing.forEach { id -> runCatching { client.fetchTrack(id) }.getOrNull()?.let { tracks[it.id] = it } }
            }
        }
        // 本地未推送的收藏状态覆盖服务器值
        _pending.value.favorites.forEach { (id, fav) -> tracks[id]?.let { tracks[id] = it.copy(favorite = fav) } }

        _syncState.value = SyncState.Running("同步专辑与艺术家")
        val albumPlays = tracks.values.groupBy { it.albumId }.mapValues { (_, v) -> v.sumOf { it.playCount } to (v.maxOfOrNull { it.lastPlayed } ?: 0) }
        val firstArtByAlbum = HashMap<String, Track>()
        tracks.values.forEach { t -> if (t.imageTag != null && t.albumId != null) firstArtByAlbum.putIfAbsent(t.albumId, t) }
        val albums = client.fetchAlbums().map {
            val (pc, lp) = albumPlays[it.id] ?: (0 to 0L)
            val borrowed = if (it.imageTag == null) firstArtByAlbum[it.id] else null
            it.copy(playCount = pc, lastPlayed = lp, imageTag = it.imageTag ?: borrowed?.imageTag, imageItemId = borrowed?.id)
        }.associateBy { it.id }
        // 没有内嵌封面的曲目借用专辑封面
        tracks.replaceAll { _, t ->
            if (t.imageTag != null) t else {
                val a = t.albumId?.let { albums[it] }
                if (a?.imageTag != null) t.copy(artItemId = a.imageItemId ?: a.id, artTag = a.imageTag) else t
            }
        }
        val trackCountByArtist = HashMap<String, Int>()
        tracks.values.forEach { t -> t.artistIds.forEach { trackCountByArtist.merge(it, 1, Int::plus) } }
        val albumCountByArtist = albums.values.groupingBy { it.albumArtistId }.eachCount()
        val artists = client.fetchArtists().map {
            it.copy(trackCount = trackCountByArtist[it.id] ?: 0, albumCount = albumCountByArtist[it.id] ?: 0)
        }.associateBy { it.id }

        _syncState.value = SyncState.Running("同步播放列表")
        val playlists = client.fetchPlaylists().map { p -> p.copy(entries = client.fetchPlaylistEntries(p.id)) }

        _snapshot.value = LibrarySnapshot(
            tracks = tracks, albums = albums, artists = artists, playlists = playlists,
            lastSyncMs = System.currentTimeMillis(), syncCursor = started, schema = LibrarySnapshot.CurrentSchema,
        )
        persistSnapshot()
    }

    private suspend fun flushPending() {
        val ops = _pending.value
        for ((id, fav) in ops.favorites) {
            try {
                client.setFavorite(id, fav)
                _pending.update { it.copy(favorites = it.favorites - id) }
            } catch (e: EmbyHttpException) {
                if (e.code in 400..499) _pending.update { it.copy(favorites = it.favorites - id) } else throw e
            }
        }
        for ((pid, edit) in ops.playlists) {
            _syncState.value = SyncState.Running("写回播放列表")
            try {
                val result = remote.reconcile(pid, edit.base, edit.desired) { _syncState.value = SyncState.Running("播放列表：$it") }
                applyServerEntries(pid, result, edit)
            } catch (e: EmbyHttpException) {
                if (e.code == 404) _pending.update { it.copy(playlists = it.playlists - pid) } else throw e
            } catch (e: ReconcileException) {
                // 写了一半：以当前服务器状态为新的 base，目标不变，下次继续
                _pending.update { p ->
                    val now = p.playlists[pid] ?: return@update p
                    val next = if (now == edit) PendingPlaylistEdit(e.server, e.target) else now.copy(base = e.server)
                    p.copy(playlists = p.playlists + (pid to next))
                }
                persistPending()
                throw e
            }
        }
        persistPending()
    }

    private val remote = object : PlaylistRemote {
        override suspend fun entries(playlistId: String) = client.fetchPlaylistEntries(playlistId)
        override suspend fun add(playlistId: String, trackIds: List<String>) = client.addToPlaylist(playlistId, trackIds)
        override suspend fun remove(playlistId: String, entryIds: List<String>) = client.removeFromPlaylist(playlistId, entryIds)
        override suspend fun move(playlistId: String, entryId: String, newIndex: Int) = client.movePlaylistEntry(playlistId, entryId, newIndex)
    }

    /** 写回完成：只有服务器结果等于当时的期望序列，且期间没有新的本地编辑时，才清掉待同步项。 */
    private fun applyServerEntries(pid: String, entries: List<PlaylistEntry>, edit: PendingPlaylistEdit) {
        _snapshot.update { s -> s.copy(playlists = s.playlists.map { if (it.id == pid) it.copy(entries = entries) else it }) }
        _pending.update { p ->
            val now = p.playlists[pid]
            when {
                now == null -> p
                now == edit -> p.copy(playlists = p.playlists - pid)
                // 写回期间又有本地编辑：以服务器新状态作为新的 base
                else -> p.copy(playlists = p.playlists + (pid to now.copy(base = entries.map { it.trackId })))
            }
        }
    }

    // ---------- 播放列表编辑 ----------

    private var pushJob: Job? = null

    /** 修改本地期望序列并安排写回。 */
    fun editPlaylist(playlistId: String, transform: (List<String>) -> List<String>) {
        val serverIds = _snapshot.value.playlists.firstOrNull { it.id == playlistId }?.entries?.map { it.trackId } ?: return
        _pending.update { p ->
            val cur = p.playlists[playlistId] ?: PendingPlaylistEdit(serverIds, serverIds)
            val next = transform(cur.desired)
            if (next == cur.base) p.copy(playlists = p.playlists - playlistId)
            else p.copy(playlists = p.playlists + (playlistId to cur.copy(desired = next)))
        }
        scope.launch { persistPending() }
        schedulePush()
    }

    private fun schedulePush() {
        pushJob?.cancel()
        pushJob = scope.launch {
            delay(1200)
            syncMutex.withLock {
                runCatching { flushPending() }
                    .onSuccess { persistSnapshot(); _syncState.value = SyncState.Idle }
                    .onFailure { _syncState.value = SyncState.Failed("写回失败，稍后重试：${it.message}") }
            }
        }
    }

    fun addToPlaylist(playlistId: String, trackIds: List<String>) = editPlaylist(playlistId) { it + trackIds }

    fun removeFromPlaylist(playlistId: String, positions: Set<Int>) =
        editPlaylist(playlistId) { list -> list.filterIndexed { i, _ -> i !in positions } }

    fun movePlaylistItem(playlistId: String, from: Int, to: Int) = editPlaylist(playlistId) { list ->
        list.toMutableList().apply { add(to, removeAt(from)) }
    }

    fun sortPlaylist(playlistId: String, key: TrackSortKey, descending: Boolean) = editPlaylist(playlistId) { ids ->
        val map = _snapshot.value.tracks
        val known = ids.mapNotNull { map[it] }
        val unknown = ids.filter { it !in map }
        known.sortedByKey(key, descending).map { it.id } + unknown
    }

    fun setPlaylistOrder(playlistId: String, ids: List<String>) = editPlaylist(playlistId) { ids }

    suspend fun createPlaylist(name: String, trackIds: List<String>): Result<String> = runCatching {
        val id = client.createPlaylist(name, trackIds)
        val entries = client.fetchPlaylistEntries(id)
        val p = client.fetchPlaylists().firstOrNull { it.id == id } ?: Playlist(id, name)
        _snapshot.update { s -> s.copy(playlists = s.playlists + p.copy(entries = entries)) }
        persistSnapshot()
        id
    }

    suspend fun renamePlaylist(playlistId: String, name: String): Result<Unit> = runCatching {
        val raw = client.fetchItemRaw(playlistId)
        client.updateItem(playlistId, JsonObject(raw + ("Name" to JsonPrimitive(name))))
        _snapshot.update { s -> s.copy(playlists = s.playlists.map { if (it.id == playlistId) it.copy(name = name) else it }) }
        persistSnapshot()
    }

    suspend fun deletePlaylist(playlistId: String): Result<Unit> = runCatching {
        client.deleteItem(playlistId)
        _snapshot.update { s -> s.copy(playlists = s.playlists.filterNot { it.id == playlistId }) }
        _pending.update { it.copy(playlists = it.playlists - playlistId) }
        persistSnapshot(); persistPending()
    }

    // ---------- 收藏 / 元数据 ----------

    fun setFavorite(trackId: String, favorite: Boolean) {
        _snapshot.update { s ->
            val t = s.tracks[trackId] ?: return@update s
            s.copy(tracks = s.tracks + (trackId to t.copy(favorite = favorite)))
        }
        _pending.update { it.copy(favorites = it.favorites + (trackId to favorite)) }
        scope.launch {
            runCatching { client.setFavorite(trackId, favorite) }.onSuccess {
                _pending.update { p -> if (p.favorites[trackId] == favorite) p.copy(favorites = p.favorites - trackId) else p }
            }
            persistPending(); persistSnapshot()
        }
    }

    suspend fun editMetadata(trackId: String, edit: MetadataEdit): Result<Unit> = runCatching {
        val raw = client.fetchItemRaw(trackId)
        val m = raw.toMutableMap()
        m["Name"] = JsonPrimitive(edit.title)
        m["Artists"] = JsonArray(edit.artists.map(::JsonPrimitive))
        m["ArtistItems"] = JsonArray(edit.artists.map { JsonObject(mapOf("Name" to JsonPrimitive(it))) })
        m["Album"] = JsonPrimitive(edit.album)
        m["AlbumArtist"] = JsonPrimitive(edit.albumArtist)
        m["AlbumArtists"] = JsonArray(listOf(JsonObject(mapOf("Name" to JsonPrimitive(edit.albumArtist)))).filter { edit.albumArtist.isNotBlank() })
        m["Genres"] = JsonArray(edit.genres.map(::JsonPrimitive))
        m["GenreItems"] = JsonArray(edit.genres.map { JsonObject(mapOf("Name" to JsonPrimitive(it))) })
        m["ProductionYear"] = edit.year?.let(::JsonPrimitive) ?: kotlinx.serialization.json.JsonNull
        m["IndexNumber"] = edit.trackNumber?.let(::JsonPrimitive) ?: kotlinx.serialization.json.JsonNull
        m["ParentIndexNumber"] = edit.discNumber?.let(::JsonPrimitive) ?: kotlinx.serialization.json.JsonNull
        client.updateItem(trackId, JsonObject(m))
        val fresh = client.fetchTrack(trackId)
        _snapshot.update { s -> s.copy(tracks = s.tracks + (trackId to fresh)) }
        persistSnapshot()
        requestSync(4000)
    }

    suspend fun refreshTrack(trackId: String) {
        runCatching { client.fetchTrack(trackId) }.onSuccess { t ->
            _snapshot.update { s -> s.copy(tracks = s.tracks + (t.id to t)) }
        }
    }

    suspend fun lyrics(track: Track): List<LyricLine>? {
        val streamIdx = track.lyricsStreamIndex ?: return null
        val key = "${track.id}:$streamIdx"
        synchronized(lyricsCache) { lyricsCache[key] }?.let { return it }
        val loaded = runCatching { client.fetchLyrics(track) }.getOrNull() ?: return null
        synchronized(lyricsCache) { lyricsCache[key] = loaded }
        return loaded
    }

    suspend fun instantMix(itemId: String): List<String> = client.instantMix(itemId)

    fun bumpPlayed(trackId: String) {
        _snapshot.update { s ->
            val t = s.tracks[trackId] ?: return@update s
            s.copy(tracks = s.tracks + (trackId to t.copy(playCount = t.playCount + 1, lastPlayed = System.currentTimeMillis())))
        }
    }

    companion object {
        private const val TAG = "LibraryRepository"
    }
}

fun Throwable.userMessage(): String = when (this) {
    is EmbyHttpException -> "服务器返回 $code"
    is IOException -> message ?: "网络错误"
    else -> message ?: javaClass.simpleName
}
