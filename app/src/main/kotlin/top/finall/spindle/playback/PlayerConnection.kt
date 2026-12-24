package top.finall.spindle.playback

import android.content.ComponentName
import android.content.Context
import android.os.Bundle
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.session.MediaController
import androidx.media3.session.SessionCommand
import androidx.media3.session.SessionToken
import com.google.common.util.concurrent.MoreExecutors
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import top.finall.spindle.AppGraph
import top.finall.spindle.data.Track

data class QueueEntry(val mediaId: String, val trackId: String)

data class PlayerState(
    val queue: List<QueueEntry> = emptyList(),
    val index: Int = -1,
    val isPlaying: Boolean = false,
    val buffering: Boolean = false,
    val durationMs: Long = 0,
    val shuffle: Boolean = false,
    val repeat: Int = Player.REPEAT_MODE_OFF,
    val speed: Float = 1f,
    /** 每次跳转 / 位置突变 +1，供界面在暂停时也刷新进度。 */
    val seekGeneration: Int = 0,
    val error: String? = null,
) {
    val current: QueueEntry? get() = queue.getOrNull(index)
}

/** App 侧的播放控制：包装 MediaController，并把状态转成 StateFlow 供 Compose 使用。 */
class PlayerConnection(private val context: Context) {
    private var controller: MediaController? = null
    private var connecting = false
    private val pending = ArrayList<(MediaController) -> Unit>()

    private val _state = MutableStateFlow(PlayerState())
    val state: StateFlow<PlayerState> = _state.asStateFlow()

    private val _sleepAt = MutableStateFlow<Long?>(null)
    /** 定时停止的触发时间（epoch ms）。 */
    val sleepAt: StateFlow<Long?> = _sleepAt.asStateFlow()
    private val timerScope = kotlinx.coroutines.CoroutineScope(kotlinx.coroutines.SupervisorJob() + kotlinx.coroutines.Dispatchers.Main)
    private var timerJob: kotlinx.coroutines.Job? = null

    fun setSleepTimer(durationMs: Long?) {
        timerJob?.cancel()
        if (durationMs == null) { _sleepAt.value = null; return }
        val at = System.currentTimeMillis() + durationMs
        _sleepAt.value = at
        timerJob = timerScope.launch {
            kotlinx.coroutines.delay(durationMs)
            withController { it.pause() }
            _sleepAt.value = null
        }
    }

    val position: Long get() = controller?.takeIf { it.isConnected }?.currentPosition ?: 0
    val bufferedPosition: Long get() = controller?.takeIf { it.isConnected }?.bufferedPosition ?: 0

    fun connect() {
        if (controller?.isConnected == true || connecting) return
        if (controller?.isConnected == false) controller = null
        connecting = true
        val token = SessionToken(context, ComponentName(context, PlaybackService::class.java))
        val future = MediaController.Builder(context, token)
            .setListener(object : MediaController.Listener {
                override fun onDisconnected(c: MediaController) {
                    if (controller === c) controller = null
                }
            })
            .buildAsync()
        future.addListener({
            connecting = false
            val c = runCatching { future.get() }.getOrNull() ?: return@addListener
            controller = c
            c.addListener(object : Player.Listener {
                override fun onEvents(player: Player, events: Player.Events) {
                    if (events.size() == 1 && events.contains(Player.EVENT_MEDIA_METADATA_CHANGED)) return
                    if (events.contains(Player.EVENT_POSITION_DISCONTINUITY)) seekGeneration++
                    refresh()
                }
            })
            refresh()
            pending.forEach { it(c) }
            pending.clear()
        }, MoreExecutors.directExecutor())
    }

    private fun withController(block: (MediaController) -> Unit) {
        val c = controller?.takeIf { it.isConnected }
        if (c != null) block(c) else { controller = null; pending += block; connect() }
    }

    private var seekGeneration = 0

    private fun refresh() {
        val c = controller ?: return
        val queue = (0 until c.mediaItemCount).map {
            val id = c.getMediaItemAt(it).mediaId
            QueueEntry(id, MediaItems.trackIdOf(id))
        }
        _state.value = PlayerState(
            queue = queue,
            index = if (queue.isEmpty()) -1 else c.currentMediaItemIndex,
            isPlaying = c.isPlaying,
            buffering = c.playbackState == Player.STATE_BUFFERING,
            durationMs = c.duration.takeIf { it > 0 } ?: 0,
            shuffle = c.shuffleModeEnabled,
            repeat = c.repeatMode,
            speed = c.playbackParameters.speed,
            seekGeneration = seekGeneration,
            error = c.playerError?.let { it.errorCodeName },
        )
    }

    private fun items(tracks: List<Track>): List<MediaItem> {
        val client = AppGraph.get(context).client
        return tracks.map { MediaItems.build(client, it) }
    }

    fun play(tracks: List<Track>, startIndex: Int = 0, shuffle: Boolean? = null) {
        if (tracks.isEmpty()) return
        withController { c ->
            if (shuffle == false && c.shuffleModeEnabled) c.shuffleModeEnabled = false
            val start = if (shuffle == true) tracks.indices.random() else startIndex.coerceIn(0, tracks.lastIndex)
            c.setMediaItems(items(tracks), start, 0)
            if (shuffle == true && !c.shuffleModeEnabled) c.shuffleModeEnabled = true
            c.prepare()
            c.play()
        }
    }

    fun playNext(tracks: List<Track>) = withController { c ->
        if (c.mediaItemCount == 0) { play(tracks); return@withController }
        c.addMediaItems(c.currentMediaItemIndex + 1, items(tracks))
    }

    fun enqueue(tracks: List<Track>) = withController { c ->
        if (c.mediaItemCount == 0) { play(tracks); return@withController }
        c.addMediaItems(items(tracks))
    }

    fun togglePlay() = withController { c ->
        if (c.isPlaying) c.pause() else {
            if (c.playbackState == Player.STATE_IDLE) c.prepare()
            if (c.playbackState == Player.STATE_ENDED) c.seekToDefaultPosition(0)
            c.play()
        }
    }

    fun next() = withController { it.seekToNextMediaItem() }
    fun previous() = withController { c -> if (c.currentPosition > 4000) c.seekTo(0) else c.seekToPreviousMediaItem() }
    fun seekTo(ms: Long) = withController {
        it.sendCustomCommand(SessionCommand(PlaybackService.CMD_SEEK, Bundle.EMPTY), Bundle().apply { putLong("position", ms) })
    }
    fun skipTo(index: Int) = withController { c -> c.seekToDefaultPosition(index); c.play() }
    fun toggleShuffle() = withController { it.shuffleModeEnabled = !it.shuffleModeEnabled }
    fun reshuffle() = withController { it.sendCustomCommand(SessionCommand(PlaybackService.CMD_RESHUFFLE, Bundle.EMPTY), Bundle.EMPTY) }
    fun cycleRepeat() = withController {
        it.repeatMode = when (it.repeatMode) {
            Player.REPEAT_MODE_OFF -> Player.REPEAT_MODE_ALL
            Player.REPEAT_MODE_ALL -> Player.REPEAT_MODE_ONE
            else -> Player.REPEAT_MODE_OFF
        }
    }

    fun setSpeed(speed: Float) = withController { it.setPlaybackSpeed(speed) }

    fun moveQueueItem(from: Int, to: Int) = withController { if (from != to) it.moveMediaItem(from, to) }
    fun removeQueueItem(index: Int) = withController { it.removeMediaItem(index) }
    fun clearUpcoming() = withController { c ->
        val i = c.currentMediaItemIndex
        if (i + 1 < c.mediaItemCount) c.removeMediaItems(i + 1, c.mediaItemCount)
    }

    /** 均衡器配置已更新到 settings 后，让播放服务同步一份快照。 */
    fun refreshEqualizer() = withController {
        it.sendCustomCommand(SessionCommand(PlaybackService.CMD_EQUALIZER, Bundle.EMPTY), Bundle.EMPTY)
    }

    /** 通知歌词开关变化后，让播放服务立即刷新通知标题。 */
    fun refreshNotificationLyrics() = withController {
        it.sendCustomCommand(SessionCommand(PlaybackService.CMD_NOTIFICATION_LYRICS, Bundle.EMPTY), Bundle.EMPTY)
    }

    fun stopAndClear() = withController { it.sendCustomCommand(SessionCommand(PlaybackService.CMD_CLEAR, Bundle.EMPTY), Bundle.EMPTY) }
}
