package top.finall.spindle.playback

import android.net.Uri
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import top.finall.spindle.AppGraph
import top.finall.spindle.data.Track

/**
 * 给 Android Auto 等浏览端用的目录树：
 * 根 → 歌单 / 最近添加 / 最常播放 / 已下载；歌单、专辑可展开为曲目。
 * 可播放项的 ID 为「ctx:<列表 ID>:<下标>」，点了以后按整个列表入队。
 */
class BrowseTree(private val graph: AppGraph) {
    private val snap get() = graph.library.snapshot.value

    fun root(): MediaItem = folder(ROOT, "留声")

    private fun folder(id: String, title: String, subtitle: String? = null, art: String? = null): MediaItem =
        MediaItem.Builder().setMediaId(id).setMediaMetadata(
            MediaMetadata.Builder().setTitle(title).setSubtitle(subtitle).setIsBrowsable(true).setIsPlayable(false)
                .setMediaType(MediaMetadata.MEDIA_TYPE_FOLDER_MIXED)
                .apply { art?.let { setArtworkUri(Uri.parse(it)) } }.build(),
        ).build()

    private fun playable(listId: String, index: Int, t: Track): MediaItem {
        val base = MediaItems.build(graph.client, t, mediaId = "ctx:$listId:$index")
        return base.buildUpon().setMediaMetadata(base.mediaMetadata.buildUpon().setIsPlayable(true).setIsBrowsable(false).build()).build()
    }

    /** 列表 ID → 曲目 ID。 */
    private fun listTracks(listId: String): List<String> = when {
        listId.startsWith("pl:") -> graph.library.playlistTrackIds(listId.removePrefix("pl:"))
        listId.startsWith("al:") -> snap.tracksByAlbum[listId.removePrefix("al:")]?.map { it.id } ?: emptyList()
        listId == RECENT -> snap.tracks.values.sortedByDescending { it.dateCreated }.take(100).map { it.id }
        listId == TOP -> snap.tracks.values.filter { it.playCount > 0 }.sortedByDescending { it.playCount }.take(100).map { it.id }
        listId == DOWNLOADED -> snap.tracks.values.filter { graph.downloads.isDownloaded(it.id) }.sortedBy { it.sortName }.map { it.id }
        listId == FAVORITES -> snap.tracks.values.filter { it.favorite }.sortedByDescending { it.dateCreated }.map { it.id }
        else -> emptyList()
    }

    fun children(parentId: String): List<MediaItem> = when (parentId) {
        ROOT -> listOf(
            folder(PLAYLISTS, "歌单"),
            folder(ALBUMS, "最近添加的专辑"),
            folder(TOP, "最常播放"),
            folder(FAVORITES, "我喜欢"),
            folder(DOWNLOADED, "已下载"),
        )
        PLAYLISTS -> snap.playlists.map { p ->
            folder("pl:${p.id}", p.name, "${graph.library.playlistTrackIds(p.id).size} 首", graph.client.imageUrl(p.id, p.imageTag, 300))
        }
        ALBUMS -> snap.albums.values.sortedByDescending { it.dateCreated }.take(60).map { a ->
            folder("al:${a.id}", a.name, a.albumArtist, graph.client.imageUrl(a.imageItemId ?: a.id, a.imageTag, 300))
        }
        else -> {
            val map = snap.tracks
            listTracks(parentId).mapIndexedNotNull { i, id -> map[id]?.let { playable(parentId, i, it) } }
        }
    }

    fun item(mediaId: String): MediaItem? = when {
        mediaId == ROOT -> root()
        mediaId.startsWith("ctx:") -> expand(mediaId)?.let { (ids, i) -> snap.tracks[ids.getOrNull(i)]?.let { playable(mediaId.substringBeforeLast(':').removePrefix("ctx:"), i, it) } }
        else -> children(ROOT).firstOrNull { it.mediaId == mediaId }
    }

    /** 「ctx:<列表>:<下标>」→ (整个列表的曲目, 起始下标)。 */
    fun expand(mediaId: String): Pair<List<String>, Int>? {
        if (!mediaId.startsWith("ctx:")) return null
        val body = mediaId.removePrefix("ctx:")
        val index = body.substringAfterLast(':').toIntOrNull() ?: return null
        val list = listTracks(body.substringBeforeLast(':'))
        return if (list.isEmpty()) null else list to index
    }

    companion object {
        const val ROOT = "root"
        const val PLAYLISTS = "playlists"
        const val ALBUMS = "albums"
        const val RECENT = "recent"
        const val TOP = "top"
        const val FAVORITES = "favorites"
        const val DOWNLOADED = "downloaded"
    }
}
