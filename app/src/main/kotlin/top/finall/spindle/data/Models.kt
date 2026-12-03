package top.finall.spindle.data

import kotlinx.serialization.Serializable

@Serializable
data class ServerSession(
    val baseUrl: String,
    val userId: String,
    val userName: String,
    val token: String,
    val serverName: String = "",
    val serverId: String = "",
)

@Serializable
data class Track(
    val id: String,
    val name: String,
    val sortName: String = name,
    val album: String = "",
    val albumId: String? = null,
    val artists: List<String> = emptyList(),
    val artistIds: List<String> = emptyList(),
    val albumArtist: String = "",
    val albumArtistId: String? = null,
    val genres: List<String> = emptyList(),
    val year: Int? = null,
    val trackNumber: Int? = null,
    val discNumber: Int? = null,
    val durationMs: Long = 0,
    val dateCreated: Long = 0,
    val container: String = "",
    val codec: String = "",
    val bitrate: Int = 0,
    val sampleRate: Int = 0,
    val bitDepth: Int = 0,
    val channels: Int = 0,
    val size: Long = 0,
    val path: String = "",
    val imageTag: String? = null,
    val albumImageTag: String? = null,
    /** 封面来源：自身内嵌封面，否则专辑封面（同步时解析）。 */
    val artItemId: String? = null,
    val artTag: String? = null,
    val mediaSourceId: String? = null,
    val lyricsStreamIndex: Int? = null,
    val playCount: Int = 0,
    val favorite: Boolean = false,
    val lastPlayed: Long = 0,
) {
    val artistText: String get() = artists.joinToString(" / ").ifBlank { albumArtist }
}

@Serializable
data class Album(
    val id: String,
    val name: String,
    val sortName: String = name,
    val albumArtist: String = "",
    val albumArtistId: String? = null,
    val artists: List<String> = emptyList(),
    val year: Int? = null,
    val genres: List<String> = emptyList(),
    val dateCreated: Long = 0,
    val imageTag: String? = null,
    /** 专辑没有封面时借用其中一首歌的内嵌封面。 */
    val imageItemId: String? = null,
    val trackCount: Int = 0,
    val durationMs: Long = 0,
    val favorite: Boolean = false,
    val playCount: Int = 0,
    val lastPlayed: Long = 0,
)

@Serializable
data class Artist(
    val id: String,
    val name: String,
    val sortName: String = name,
    val imageTag: String? = null,
    val albumCount: Int = 0,
    val trackCount: Int = 0,
    val favorite: Boolean = false,
)

@Serializable
data class Playlist(
    val id: String,
    val name: String,
    val path: String = "",
    val canDelete: Boolean = false,
    val imageTag: String? = null,
    val dateCreated: Long = 0,
    /** 服务器上的条目，按顺序。 */
    val entries: List<PlaylistEntry> = emptyList(),
) {
    val isFileBacked: Boolean get() = path.endsWith(".m3u8", true) || path.endsWith(".m3u", true)
}

@Serializable
data class PlaylistEntry(val entryId: String, val trackId: String)

@Serializable
data class LibrarySnapshot(
    val tracks: Map<String, Track> = emptyMap(),
    val albums: Map<String, Album> = emptyMap(),
    val artists: Map<String, Artist> = emptyMap(),
    val playlists: List<Playlist> = emptyList(),
    val lastSyncMs: Long = 0,
    /** 服务器时间（ISO）用于下一次增量同步。 */
    val syncCursor: String? = null,
    /** 快照格式版本；与 [CurrentSchema] 不一致时做一次完整同步。 */
    val schema: Int = 0,
) {
    companion object {
        const val CurrentSchema = 2
    }

    val genres: List<String> by lazy {
        tracks.values.flatMap { it.genres }.distinct().sortedWith(TextOrder)
    }
    val tracksByAlbum: Map<String, List<Track>> by lazy {
        tracks.values.filter { it.albumId != null }.groupBy { it.albumId!! }
            .mapValues { (_, v) -> v.sortedWith(AlbumTrackOrder) }
    }
}

/**
 * 中日英混合标题的排序：Unicode 根排序规则（拉丁字母 → 假名 → 汉字），结果稳定可预期；
 * 同序时按原文兜底。
 */
val TextOrder: Comparator<String> = run {
    val collator = java.text.Collator.getInstance(java.util.Locale.ROOT).apply { strength = java.text.Collator.SECONDARY }
    Comparator { a, b -> collator.compare(a, b).takeIf { it != 0 } ?: a.compareTo(b) }
}

val AlbumTrackOrder: Comparator<Track> =
    compareBy<Track>({ it.discNumber ?: 1 }, { it.trackNumber ?: Int.MAX_VALUE }).thenBy(TextOrder) { it.sortName }

data class LyricLine(val timeMs: Long?, val text: String)
