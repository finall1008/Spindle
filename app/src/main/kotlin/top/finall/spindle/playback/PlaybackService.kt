package top.finall.spindle.playback

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import androidx.annotation.OptIn
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackParameters
import androidx.media3.common.Player
import androidx.media3.common.Timeline
import androidx.media3.common.util.UnstableApi
import androidx.media3.database.StandaloneDatabaseProvider
import androidx.media3.datasource.cache.CacheDataSource
import androidx.media3.datasource.cache.LeastRecentlyUsedCacheEvictor
import androidx.media3.datasource.cache.SimpleCache
import androidx.media3.datasource.okhttp.OkHttpDataSource
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.audio.AudioOffloadSupport
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.audio.DefaultAudioSink
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import androidx.media3.exoplayer.source.ShuffleOrder
import androidx.media3.session.DefaultMediaNotificationProvider
import androidx.media3.session.MediaSession
import androidx.media3.session.MediaLibraryService
import androidx.media3.session.MediaLibraryService.LibraryParams
import androidx.media3.session.MediaLibraryService.MediaLibrarySession
import androidx.media3.session.LibraryResult
import androidx.media3.session.SessionError
import androidx.media3.common.Tracks
import androidx.media3.extractor.metadata.vorbis.VorbisComment
import androidx.media3.extractor.metadata.id3.TextInformationFrame
import com.google.common.collect.ImmutableList
import androidx.media3.session.SessionCommand
import androidx.media3.session.SessionResult
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.guava.future
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import top.finall.spindle.AppGraph
import top.finall.spindle.MainActivity
import top.finall.spindle.R
import java.io.File
import java.util.UUID
import java.util.concurrent.atomic.AtomicLong

@Serializable
data class SavedQueue(
    val items: List<String> = emptyList(),
    val index: Int = 0,
    val positionMs: Long = 0,
    val shuffle: Boolean = false,
    val original: List<String>? = null,
    val repeat: Int = Player.REPEAT_MODE_OFF,
)

/**
 * 在过滤掉失效曲目后重新定位当前播放下标：
 * 优先按原先的 mediaId 精确匹配；若当前曲目本身已失效，则回退到合法范围内的下标并标记未命中（不再续播旧进度）。
 */
internal fun resolveSavedQueueIndex(
    savedIds: List<String>,
    savedIndex: Int,
    resolvedIds: List<String>,
): Pair<Int, Boolean> {
    if (resolvedIds.isEmpty()) return 0 to false
    val savedCurrent = savedIds.getOrNull(savedIndex)
    val matched = savedCurrent?.let { id -> resolvedIds.indexOfFirst { it == id }.takeIf { it >= 0 } }
    return if (matched != null) matched to true else savedIndex.coerceIn(0, resolvedIds.lastIndex) to false
}

@OptIn(UnstableApi::class)
private class EqualizerRenderersFactory(
    context: Context,
    private val processor: EqualizerAudioProcessor,
) : DefaultRenderersFactory(context) {
    override fun buildAudioSink(
        context: Context,
        enableFloatOutput: Boolean,
        enableAudioTrackPlaybackParams: Boolean,
    ): AudioSink {
        return DefaultAudioSink.Builder(context)
            .setAudioProcessors(arrayOf(processor))
            .setEnableFloatOutput(enableFloatOutput)
            .setEnableAudioOutputPlaybackParameters(enableAudioTrackPlaybackParams)
            .setAudioOffloadSupportProvider { _, _ -> AudioOffloadSupport.DEFAULT_UNSUPPORTED }
            .build()
    }
}

@OptIn(UnstableApi::class)
class PlaybackService : MediaLibraryService() {
    private lateinit var graph: AppGraph
    private lateinit var exo: ExoPlayer
    private lateinit var player: QueuePlayer
    private val equalizerProcessor = EqualizerAudioProcessor()
    private lateinit var sessionGain: SessionGain
    private var session: MediaLibrarySession? = null
    private lateinit var browse: BrowseTree
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val json = Json { ignoreUnknownKeys = true }
    private val queueFile by lazy { File(filesDir, "queue.json") }
    private val queueFileLock = Any()
    private val saveSeq = AtomicLong(0)
    private var lastWrittenSeq = 0L
    private var queueReady = false
    private var restoreJob: Job? = null
    private var saveJob: Job? = null
    private var progressJob: Job? = null
    private var lyricLoadJob: Job? = null
    private var lyricTickJob: Job? = null
    private var lyricTrackId: String? = null
    private var lyricCues: List<LyricCue> = emptyList()
    private var reporting: Reporting? = null

    private data class Reporting(val trackId: String, val playSessionId: String)

    override fun onCreate() {
        super.onCreate()
        graph = AppGraph.get(this)
        browse = BrowseTree(graph)
        val streamFactory = CacheDataSource.Factory()
            .setCache(cache(this, graph.settings.cacheSizeMb))
            .setUpstreamDataSourceFactory(OkHttpDataSource.Factory(graph.http))
            .setFlags(CacheDataSource.FLAG_IGNORE_CACHE_ON_ERROR)
        // 先查离线下载（只读），没有再走边听边存缓存
        val cacheFactory = CacheDataSource.Factory()
            .setCache(graph.downloads.cache)
            .setUpstreamDataSourceFactory(streamFactory)
            .setCacheWriteDataSinkFactory(null)
            .setFlags(CacheDataSource.FLAG_IGNORE_CACHE_ON_ERROR)
        sessionGain = SessionGain(this, equalizerProcessor)
        sessionGain.update(graph.settings.equalizer)
        exo = ExoPlayer.Builder(this, EqualizerRenderersFactory(this, equalizerProcessor))
            .setMediaSourceFactory(DefaultMediaSourceFactory(cacheFactory))
            .setAudioAttributes(
                AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MUSIC).build(),
                true,
            )
            .setHandleAudioBecomingNoisy(true)
            .setWakeMode(C.WAKE_MODE_NETWORK)
            .setSkipSilenceEnabled(false)
            .build()
        exo.setShuffleOrder(ShuffleOrder.UnshuffledShuffleOrder(0))
        player = QueuePlayer(exo) { item ->
            val track = graph.library.snapshot.value.tracks[MediaItems.trackIdOf(item.mediaId)] ?: return@QueuePlayer null
            if (graph.client.session == null) null
            else MediaItems.build(graph.client, track, item.mediaId, graph.client.streamUrl(track.id, null))
        }

        val activityIntent = PendingIntent.getActivity(
            this, 0, Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        session = MediaLibrarySession.Builder(this, player, SessionCallback())
            .setSessionActivity(activityIntent)
            .build()
        setMediaNotificationProvider(DefaultMediaNotificationProvider.Builder(this).build().apply {
            setSmallIcon(R.drawable.ic_notification)
        })

        exo.addListener(object : Player.Listener {
            override fun onTimelineChanged(timeline: Timeline, reason: Int) {
                scheduleSave()
                if (exo.currentMediaItem == null) syncNotificationLyrics()
            }
            override fun onTracksChanged(tracks: Tracks) = applyReplayGain(tracks)
            override fun onAudioSessionIdChanged(audioSessionId: Int) = openEffectSession(audioSessionId)
            override fun onShuffleModeEnabledChanged(shuffleModeEnabled: Boolean) = scheduleSave()
            override fun onRepeatModeChanged(repeatMode: Int) = scheduleSave()
            override fun onPositionDiscontinuity(
                oldPosition: Player.PositionInfo,
                newPosition: Player.PositionInfo,
                reason: Int,
            ) = scheduleLyricTick()
            override fun onPlaybackParametersChanged(playbackParameters: PlaybackParameters) = scheduleLyricTick()
            override fun onMediaItemTransition(mediaItem: MediaItem?, reason: Int) {
                scheduleSave()
                syncNotificationLyrics()
                val prev = reporting
                if (prev != null) {
                    val completed = reason == Player.MEDIA_ITEM_TRANSITION_REASON_AUTO || reason == Player.MEDIA_ITEM_TRANSITION_REASON_REPEAT
                    if (completed) graph.library.bumpPlayed(prev.trackId)
                    report("Stopped", prev, if (completed) Long.MAX_VALUE else lastPosition)
                }
                reporting = null
                if (mediaItem != null && exo.isPlaying) startReporting(mediaItem)
            }

            override fun onIsPlayingChanged(isPlaying: Boolean) {
                if (isPlaying) {
                    sessionGain.refresh()
                    syncNotificationLyrics()
                } else {
                    lyricTickJob?.cancel()
                    lyricTickJob = null
                }
                scheduleSave()
                val item = exo.currentMediaItem ?: return
                if (isPlaying && reporting?.trackId != MediaItems.trackIdOf(item.mediaId)) startReporting(item)
                else reporting?.let { report("Progress", it, exo.currentPosition, paused = !isPlaying) }
            }
        })
        progressJob = scope.launch {
            while (isActive) {
                delay(10_000)
                lastPosition = exo.currentPosition
                if (exo.isPlaying) reporting?.let { report("Progress", it, exo.currentPosition) }
                scheduleSave()
            }
        }
        restoreJob = scope.launch { restoreQueue() }
    }

    private var lastPosition = 0L

    private fun clearNotificationLyrics() {
        lyricLoadJob?.cancel()
        lyricLoadJob = null
        lyricTickJob?.cancel()
        lyricTickJob = null
        lyricTrackId = null
        lyricCues = emptyList()
        player.setLyricTitle(null)
    }

    /** 同步当前曲目的通知歌词状态：关闭或无歌词时回退原曲目标题，开启时按时间戳精准调度。 */
    private fun syncNotificationLyrics(forceReload: Boolean = false) {
        if (!graph.settings.notificationLyrics) {
            clearNotificationLyrics()
            return
        }
        val mediaItem = exo.currentMediaItem
        if (mediaItem == null) {
            clearNotificationLyrics()
            return
        }
        val trackId = MediaItems.trackIdOf(mediaItem.mediaId)
        if (trackId != lyricTrackId || forceReload) {
            lyricLoadJob?.cancel()
            lyricLoadJob = null
            lyricTickJob?.cancel()
            lyricTickJob = null
            lyricTrackId = trackId
            lyricCues = emptyList()
            player.setLyricTitle(null)
            val track = graph.library.snapshot.value.tracks[trackId]
            if (track == null || track.lyricsStreamIndex == null) return
            lyricLoadJob = scope.launch {
                val lines = graph.library.lyrics(track)
                if (!graph.settings.notificationLyrics) return@launch
                val cur = exo.currentMediaItem ?: return@launch
                if (MediaItems.trackIdOf(cur.mediaId) != trackId) return@launch
                lyricCues = lines?.let(NotificationLyrics::buildCues).orEmpty()
                if (lyricCues.isNotEmpty()) scheduleLyricTick()
            }
        } else if (lyricCues.isNotEmpty()) {
            scheduleLyricTick()
        }
    }

    private fun scheduleLyricTick() {
        lyricTickJob?.cancel()
        lyricTickJob = null
        if (!graph.settings.notificationLyrics || lyricCues.isEmpty()) {
            player.setLyricTitle(null)
            return
        }
        val initial = NotificationLyrics.evaluate(lyricCues, exo.currentPosition, exo.playbackParameters.speed)
        player.setLyricTitle(initial.text)
        if (!exo.isPlaying || initial.nextDelayMs == null) return
        lyricTickJob = scope.launch {
            var nextDelay: Long? = initial.nextDelayMs
            while (isActive && nextDelay != null) {
                delay(nextDelay)
                if (!graph.settings.notificationLyrics || !exo.isPlaying || lyricCues.isEmpty()) break
                val step = NotificationLyrics.evaluate(lyricCues, exo.currentPosition, exo.playbackParameters.speed)
                player.setLyricTitle(step.text)
                nextDelay = step.nextDelayMs
            }
        }
    }

    private fun startReporting(item: MediaItem) {
        val r = Reporting(MediaItems.trackIdOf(item.mediaId), UUID.randomUUID().toString().replace("-", ""))
        reporting = r
        report("Start", r, exo.currentPosition)
    }

    private fun report(kind: String, r: Reporting, positionMs: Long, paused: Boolean = false) {
        if (!graph.settings.reportPlayback) return
        val pos = if (positionMs == Long.MAX_VALUE) graph.library.snapshot.value.tracks[r.trackId]?.durationMs ?: 0 else positionMs
        scope.launch(Dispatchers.IO) {
            runCatching { graph.client.reportPlayback(kind, r.trackId, pos, paused, r.playSessionId) }
        }
    }

    override fun onGetSession(controllerInfo: MediaSession.ControllerInfo): MediaLibrarySession? = session

    override fun onTaskRemoved(rootIntent: Intent?) {
        val p = session?.player
        if (p == null || !p.playWhenReady || p.mediaItemCount == 0) {
            saveNow(sync = true)
            stopSelf()
        }
    }

    /** 让系统 / 第三方均衡器挂到我们的音频会话上。 */
    private fun openEffectSession(id: Int) {
        sessionGain.attach(id)
        audioSessionId = id
        sendBroadcast(Intent(android.media.audiofx.AudioEffect.ACTION_OPEN_AUDIO_EFFECT_CONTROL_SESSION).apply {
            putExtra(android.media.audiofx.AudioEffect.EXTRA_AUDIO_SESSION, id)
            putExtra(android.media.audiofx.AudioEffect.EXTRA_PACKAGE_NAME, packageName)
            putExtra(android.media.audiofx.AudioEffect.EXTRA_CONTENT_TYPE, android.media.audiofx.AudioEffect.CONTENT_TYPE_MUSIC)
        })
    }

    override fun onDestroy() {
        sendBroadcast(Intent(android.media.audiofx.AudioEffect.ACTION_CLOSE_AUDIO_EFFECT_CONTROL_SESSION).apply {
            putExtra(android.media.audiofx.AudioEffect.EXTRA_AUDIO_SESSION, exo.audioSessionId)
            putExtra(android.media.audiofx.AudioEffect.EXTRA_PACKAGE_NAME, packageName)
        })
        restoreJob?.cancel()
        lyricLoadJob?.cancel()
        lyricTickJob?.cancel()
        saveNow(sync = true)
        reporting?.let { report("Stopped", it, exo.currentPosition) }
        progressJob?.cancel()
        session?.run { release(); session = null }
        sessionGain.release()
        exo.release()
        scope.cancel()
        super.onDestroy()
    }

    // ---------- 队列持久化 ----------

    private fun currentQueue() = SavedQueue(
        items = (0 until exo.mediaItemCount).map { exo.getMediaItemAt(it).mediaId },
        index = exo.currentMediaItemIndex,
        positionMs = exo.currentPosition,
        shuffle = exo.shuffleModeEnabled,
        original = player.originalOrder,
        repeat = exo.repeatMode,
    )

    private fun scheduleSave() {
        saveJob?.cancel()
        saveJob = scope.launch { delay(800); saveNow() }
    }

    private fun writeQueueFile(text: String, seq: Long) {
        synchronized(queueFileLock) {
            if (seq < lastWrittenSeq) return
            runCatching {
                val tmp = File(filesDir, "queue.json.tmp")
                tmp.writeText(text)
                if (!tmp.renameTo(queueFile)) {
                    queueFile.writeText(text)
                    tmp.delete()
                }
                lastWrittenSeq = seq
            }
        }
    }

    private fun readSavedQueue(): SavedQueue? = synchronized(queueFileLock) {
        runCatching {
            if (!queueFile.exists()) return@runCatching null
            json.decodeFromString<SavedQueue>(queueFile.readText())
        }.getOrNull()
    }

    private fun saveNow(sync: Boolean = false, allowEmpty: Boolean = false) {
        if (!::exo.isInitialized) return
        if (!queueReady && exo.mediaItemCount == 0 && !allowEmpty) return
        saveJob?.cancel()
        val q = currentQueue()
        val text = json.encodeToString(q)
        val seq = saveSeq.incrementAndGet()
        if (sync) writeQueueFile(text, seq)
        else scope.launch(Dispatchers.IO) { writeQueueFile(text, seq) }
    }

    private fun resolveSaved(q: SavedQueue, seekableAtStart: Boolean = false): Triple<List<MediaItem>, Int, Long> {
        val items = q.items.mapNotNull { resolve(it) }.toMutableList()
        if (items.isEmpty()) return Triple(emptyList(), 0, 0L)
        val (idx, matched) = resolveSavedQueueIndex(q.items, q.index, items.map { it.mediaId })
        val posMs = if (matched && q.positionMs > 0) q.positionMs else 0L
        if (seekableAtStart && posMs > 0) {
            val cur = items[idx]
            if (cur.localConfiguration?.uri?.toString()?.contains("/universal") == true) {
                resolve(cur.mediaId, forceDirect = true)?.let { items[idx] = it }
            }
        }
        return Triple(items, idx, posMs)
    }

    private suspend fun restoreQueue() {
        graph.library.load()
        if (exo.mediaItemCount > 0) {
            queueReady = true
            return
        }
        val q = withContext(Dispatchers.IO) { readSavedQueue() }
        if (q == null) {
            queueReady = true
            return
        }
        val (items, idx, posMs) = resolveSaved(q)
        if (items.isEmpty()) {
            if (q.items.isEmpty()) queueReady = true
            return
        }
        if (exo.mediaItemCount > 0) {
            queueReady = true
            return
        }
        player.restore(items, idx, 0, q.shuffle, q.original)
        if (posMs > 0) player.seekTo(idx, posMs)
        exo.repeatMode = q.repeat
        exo.prepare()
        queueReady = true
    }

    private fun resolve(mediaId: String, forceDirect: Boolean = false): MediaItem? {
        val track = graph.library.snapshot.value.tracks[MediaItems.trackIdOf(mediaId)] ?: return null
        if (graph.client.session == null) return null
        // 已下载的曲目固定用原始文件地址，缓存键与下载一致
        val bitrate = if (forceDirect || graph.downloads.isDownloaded(track.id)) null
            else (if (isMetered()) graph.settings.mobileQuality else graph.settings.wifiQuality).bitrate
        return MediaItems.build(graph.client, track, mediaId, graph.client.streamUrl(track.id, bitrate))
    }

    /** 从音频文件标签读取 ReplayGain（FLAC/OGG 的 Vorbis 注释、MP3 的 ID3 TXXX），并入均衡器/会话增益链路。 */
    private fun applyReplayGain(tracks: Tracks) {
        exo.volume = 1f
        val mode = graph.settings.replayGainMode
        if (mode == 0) {
            sessionGain.updateReplayGain(0f)
            return
        }
        val tags = HashMap<String, String>()
        for (group in tracks.groups) {
            if (group.type != C.TRACK_TYPE_AUDIO) continue
            for (i in 0 until group.length) {
                val meta = group.getTrackFormat(i).metadata ?: continue
                for (j in 0 until meta.length()) {
                    when (val e = meta.get(j)) {
                        is VorbisComment -> tags[e.key.uppercase()] = e.value
                        is TextInformationFrame -> if (e.id == "TXXX" && e.description != null) tags[e.description!!.uppercase()] = e.values.firstOrNull() ?: ""
                    }
                }
            }
        }
        val key = if (mode == 2) "REPLAYGAIN_ALBUM_GAIN" else "REPLAYGAIN_TRACK_GAIN"
        val gain = (tags[key] ?: tags["REPLAYGAIN_TRACK_GAIN"])
            ?.replace("dB", "", ignoreCase = true)?.trim()?.toFloatOrNull()
        // 标准 ReplayGain 标签基于 -18 LUFS，偏移 +4 dB 对齐主流流媒体的 -14 LUFS
        val baseDb = if (gain != null) gain + REPLAYGAIN_TARGET_OFFSET_DB else graph.settings.replayGainFallbackDb.toFloat()
        val db = baseDb + graph.settings.replayGainPreampDb
        sessionGain.updateReplayGain(db)
    }

    private fun isMetered(): Boolean {
        val cm = getSystemService(ConnectivityManager::class.java)
        val caps = cm.getNetworkCapabilities(cm.activeNetwork) ?: return false
        return !caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED)
    }

    private inner class SessionCallback : MediaLibrarySession.Callback {
        override fun onGetLibraryRoot(
            session: MediaLibrarySession, browser: MediaSession.ControllerInfo, params: LibraryParams?,
        ): ListenableFuture<LibraryResult<MediaItem>> = Futures.immediateFuture(LibraryResult.ofItem(browse.root(), params))

        override fun onGetChildren(
            session: MediaLibrarySession, browser: MediaSession.ControllerInfo, parentId: String, page: Int, pageSize: Int, params: LibraryParams?,
        ): ListenableFuture<LibraryResult<ImmutableList<MediaItem>>> = scope.future {
            graph.library.load()
            val all = browse.children(parentId)
            val from = (page * pageSize).coerceAtMost(all.size)
            LibraryResult.ofItemList(all.subList(from, (from + pageSize).coerceAtMost(all.size)), params)
        }

        override fun onGetItem(
            session: MediaLibrarySession, browser: MediaSession.ControllerInfo, mediaId: String,
        ): ListenableFuture<LibraryResult<MediaItem>> = scope.future {
            graph.library.load()
            browse.item(mediaId)?.let { LibraryResult.ofItem(it, null) } ?: LibraryResult.ofError(SessionError.ERROR_BAD_VALUE)
        }

        /** 车机等浏览端点了列表里的一首：展开成整个列表，从这首开始播。 */
        override fun onSetMediaItems(
            mediaSession: MediaSession, controller: MediaSession.ControllerInfo, mediaItems: MutableList<MediaItem>, startIndex: Int, startPositionMs: Long,
        ): ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            restoreJob?.cancel()
            queueReady = true
            return scope.future {
                graph.library.load()
                val single = mediaItems.singleOrNull()?.mediaId
                val expanded = single?.let { browse.expand(it) }
                if (expanded != null) {
                    val (trackIds, start) = expanded
                    val items = trackIds.mapNotNull { resolve(MediaItems.newMediaId(it)) }
                    MediaSession.MediaItemsWithStartPosition(items, start.coerceIn(0, (items.size - 1).coerceAtLeast(0)), 0)
                } else {
                    val items = mediaItems.mapNotNull { resolve(it.mediaId) }
                    MediaSession.MediaItemsWithStartPosition(items, if (startIndex == C.INDEX_UNSET) 0 else startIndex.coerceIn(0, (items.size - 1).coerceAtLeast(0)), startPositionMs)
                }
            }
        }

        override fun onConnect(session: MediaSession, controller: MediaSession.ControllerInfo): MediaSession.ConnectionResult {
            val base = super.onConnect(session, controller)
            val cmds = base.availableSessionCommands.buildUpon()
                .add(SessionCommand(CMD_RESHUFFLE, android.os.Bundle.EMPTY))
                .add(SessionCommand(CMD_CLEAR, android.os.Bundle.EMPTY))
                .add(SessionCommand(CMD_SEEK, android.os.Bundle.EMPTY))
                .add(SessionCommand(CMD_EQUALIZER, android.os.Bundle.EMPTY))
                .add(SessionCommand(CMD_NOTIFICATION_LYRICS, android.os.Bundle.EMPTY))
                .build()
            return MediaSession.ConnectionResult.AcceptedResultBuilder(session)
                .setAvailableSessionCommands(cmds)
                .setAvailablePlayerCommands(base.availablePlayerCommands)
                .build()
        }

        override fun onCustomCommand(
            session: MediaSession, controller: MediaSession.ControllerInfo, customCommand: SessionCommand, args: android.os.Bundle,
        ): ListenableFuture<SessionResult> {
            when (customCommand.customAction) {
                CMD_RESHUFFLE -> player.reshuffle()
                CMD_CLEAR -> {
                    restoreJob?.cancel()
                    queueReady = true
                    player.stop()
                    player.clearMediaItems()
                    clearNotificationLyrics()
                    saveNow(sync = true, allowEmpty = true)
                }
                // 转码流被 Media3 标成「不可跳转」，控制端的 seekTo 会在本地被丢弃，所以走自定义命令
                CMD_SEEK -> player.seekTo(args.getLong("position"))
                CMD_EQUALIZER -> {
                    sessionGain.update(graph.settings.equalizer)
                    applyReplayGain(exo.currentTracks)
                }
                CMD_NOTIFICATION_LYRICS -> syncNotificationLyrics(forceReload = true)
            }
            return Futures.immediateFuture(SessionResult(SessionResult.RESULT_SUCCESS))
        }

        override fun onAddMediaItems(
            mediaSession: MediaSession, controller: MediaSession.ControllerInfo, mediaItems: MutableList<MediaItem>,
        ): ListenableFuture<MutableList<MediaItem>> {
            restoreJob?.cancel()
            queueReady = true
            return scope.future {
                graph.library.load()
                mediaItems.mapNotNull { resolve(it.mediaId) }.toMutableList()
            }
        }

        override fun onPlaybackResumption(
            mediaSession: MediaSession, controller: MediaSession.ControllerInfo, isForPlayback: Boolean,
        ): ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            if (isForPlayback) restoreJob?.cancel()
            return scope.future {
                graph.library.load()
                val q = withContext(Dispatchers.IO) { readSavedQueue() } ?: SavedQueue()
                val (items, idx, posMs) = resolveSaved(q, seekableAtStart = isForPlayback)
                if (isForPlayback) {
                    if (items.isNotEmpty()) {
                        player.prepareResumption(q.shuffle, q.original, q.repeat)
                        queueReady = true
                    } else if (q.items.isEmpty()) {
                        queueReady = true
                    }
                }
                MediaSession.MediaItemsWithStartPosition(items, idx, posMs)
            }
        }
    }

    companion object {
        const val CMD_RESHUFFLE = "spindle.reshuffle"
        const val CMD_CLEAR = "spindle.clear"
        const val CMD_SEEK = "spindle.seek"
        const val CMD_EQUALIZER = "spindle.equalizer"
        const val CMD_NOTIFICATION_LYRICS = "spindle.notification_lyrics"
        private const val REPLAYGAIN_TARGET_OFFSET_DB = 4f

        /** 当前音频会话（同进程内给均衡器入口用）。 */
        @Volatile var audioSessionId: Int = 0

        @Volatile private var simpleCache: SimpleCache? = null
        fun cache(context: android.content.Context, sizeMb: Int): SimpleCache = simpleCache ?: synchronized(this) {
            simpleCache ?: SimpleCache(
                File(context.cacheDir, "audio"),
                LeastRecentlyUsedCacheEvictor(sizeMb.toLong() * 1024 * 1024),
                StandaloneDatabaseProvider(context),
            ).also { simpleCache = it }
        }
    }
}
