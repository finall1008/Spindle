package top.finall.spindle.playback

import androidx.annotation.OptIn
import androidx.media3.common.ForwardingPlayer
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import top.finall.spindle.data.PlaylistReconcile

/**
 * 「真随机」队列：开随机时把队列本身打乱（当前曲目移到最前），关随机时恢复原顺序。
 * 这样播放队列里看到的就是实际播放顺序，并且打乱后仍可手动拖动排序。
 *
 * ExoPlayer 自己的 shuffle order 固定为不打乱，只借用它的 shuffleModeEnabled 标记来通知控制端。
 */
@OptIn(UnstableApi::class)
class QueuePlayer(
    private val exo: Player,
    /** 把转码中的队列项换成原始文件流（同一 mediaId）；没有可用的返回 null。 */
    private val toDirect: (MediaItem) -> MediaItem? = { null },
) : ForwardingPlayer(exo) {

    /**
     * 转码流（Emby universal / TS）不能跳转：Emby 从中间起转时 ffmpeg 会产出空分段。
     * 所以在转码项上跳到非 0 位置时，先把这一首换成原始文件流（支持 Range），再跳。
     */
    fun ensureSeekable(index: Int, positionMs: Long) {
        if (positionMs <= 0 || index !in 0 until exo.mediaItemCount) return
        val item = exo.getMediaItemAt(index)
        val uri = item.localConfiguration?.uri?.toString() ?: return
        if (!uri.contains("/universal")) return
        toDirect(item)?.let { exo.replaceMediaItem(index, it) }
    }

    override fun seekTo(positionMs: Long) {
        val i = exo.currentMediaItemIndex
        ensureSeekable(i, positionMs)
        exo.seekTo(i, positionMs)
    }

    override fun seekTo(mediaItemIndex: Int, positionMs: Long) {
        ensureSeekable(mediaItemIndex, positionMs)
        super.seekTo(mediaItemIndex, positionMs)
    }


    /** 开启随机前的顺序（mediaId）。关闭随机时据此还原；随机期间新增的曲目追加在末尾。 */
    var originalOrder: List<String>? = null
        private set

    private data class PendingRestore(val shuffle: Boolean, val original: List<String>?, val repeat: Int)
    private var pendingRestore: PendingRestore? = null

    /** 供 onPlaybackResumption 预先登记状态，待 Media3 紧接着调用 setMediaItems 时无损恢复，不重新打乱。 */
    fun prepareResumption(shuffle: Boolean, original: List<String>?, repeat: Int) {
        pendingRestore = PendingRestore(shuffle, original, repeat)
    }

    override fun setShuffleModeEnabled(shuffleModeEnabled: Boolean) {
        if (shuffleModeEnabled == exo.shuffleModeEnabled) return
        if (shuffleModeEnabled) shuffleQueue() else restoreQueue()
        exo.setShuffleModeEnabled(shuffleModeEnabled)
    }

    /** 随机模式下手动重新打乱一次。 */
    fun reshuffle() {
        if (exo.shuffleModeEnabled) shuffleQueue(keepOriginal = true)
    }

    private fun ids(): List<String> = (0 until exo.mediaItemCount).map { exo.getMediaItemAt(it).mediaId }

    private fun shuffleQueue(keepOriginal: Boolean = false) {
        val current = ids()
        if (!keepOriginal || originalOrder == null) originalOrder = current
        if (current.size < 2) return
        val curIdx = exo.currentMediaItemIndex.coerceIn(0, current.lastIndex)
        val target = listOf(current[curIdx]) + current.filterIndexed { i, _ -> i != curIdx }.shuffled()
        applyOrder(target)
    }

    private fun restoreQueue() {
        val original = originalOrder ?: return
        originalOrder = null
        val current = ids()
        val present = current.toHashSet()
        val target = original.filter { it in present } + current.filter { it !in original.toHashSet() }
        if (target.size == current.size) applyOrder(target)
    }

    private fun applyOrder(target: List<String>) {
        val current = ids()
        PlaylistReconcile.planMoves(current, target).forEach { (from, to) -> exo.moveMediaItem(from, to) }
    }

    /** 新增曲目在随机期间也要记进原顺序，关随机后才不会丢。 */
    fun noteAdded(items: List<MediaItem>, atOriginalIndexAfter: String?) {
        val o = originalOrder ?: return
        val ids = items.map { it.mediaId }
        originalOrder = if (atOriginalIndexAfter == null) o + ids else {
            val i = o.indexOf(atOriginalIndexAfter)
            if (i < 0) o + ids else o.take(i + 1) + ids + o.drop(i + 1)
        }
    }

    override fun addMediaItems(mediaItems: MutableList<MediaItem>) {
        noteAdded(mediaItems, null)
        super.addMediaItems(mediaItems)
    }

    override fun addMediaItems(index: Int, mediaItems: MutableList<MediaItem>) {
        // 「下一首播放」：在原顺序里插在当前曲目之后
        noteAdded(mediaItems, exo.currentMediaItem?.mediaId)
        super.addMediaItems(index, mediaItems)
    }

    override fun setMediaItems(mediaItems: MutableList<MediaItem>, startIndex: Int, startPositionMs: Long) {
        val r = pendingRestore
        pendingRestore = null
        if (r != null) {
            exo.setMediaItems(mediaItems, startIndex, startPositionMs)
            originalOrder = if (r.shuffle) r.original else null
            exo.setShuffleModeEnabled(r.shuffle)
            exo.repeatMode = r.repeat
            return
        }
        originalOrder = null
        super.setMediaItems(mediaItems, startIndex, startPositionMs)
        if (exo.shuffleModeEnabled) shuffleQueue()
    }

    override fun setMediaItems(mediaItems: MutableList<MediaItem>, resetPosition: Boolean) {
        pendingRestore = null
        originalOrder = null
        super.setMediaItems(mediaItems, resetPosition)
        if (exo.shuffleModeEnabled) shuffleQueue()
    }

    override fun setMediaItems(mediaItems: MutableList<MediaItem>) {
        pendingRestore = null
        originalOrder = null
        super.setMediaItems(mediaItems)
        if (exo.shuffleModeEnabled) shuffleQueue()
    }

    override fun setMediaItem(mediaItem: MediaItem) {
        pendingRestore = null
        originalOrder = null
        super.setMediaItem(mediaItem)
        if (exo.shuffleModeEnabled) originalOrder = listOf(mediaItem.mediaId)
    }

    override fun setMediaItem(mediaItem: MediaItem, startPositionMs: Long) {
        pendingRestore = null
        originalOrder = null
        super.setMediaItem(mediaItem, startPositionMs)
        if (exo.shuffleModeEnabled) originalOrder = listOf(mediaItem.mediaId)
    }

    override fun setMediaItem(mediaItem: MediaItem, resetPosition: Boolean) {
        pendingRestore = null
        originalOrder = null
        super.setMediaItem(mediaItem, resetPosition)
        if (exo.shuffleModeEnabled) originalOrder = listOf(mediaItem.mediaId)
    }

    /** 恢复上次退出时的队列，不触发自动打乱。 */
    fun restore(items: List<MediaItem>, index: Int, positionMs: Long, shuffle: Boolean, original: List<String>?) {
        pendingRestore = null
        exo.setMediaItems(items, index, positionMs)
        originalOrder = if (shuffle) original else null
        exo.setShuffleModeEnabled(shuffle)
    }

    override fun isCommandAvailable(command: Int): Boolean =
        if (command == Player.COMMAND_SET_SHUFFLE_MODE) true else super.isCommandAvailable(command)
}
