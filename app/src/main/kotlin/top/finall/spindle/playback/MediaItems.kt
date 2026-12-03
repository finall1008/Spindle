package top.finall.spindle.playback

import android.net.Uri
import android.os.Bundle
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import top.finall.spindle.data.EmbyClient
import top.finall.spindle.data.Track
import java.util.UUID

object MediaItems {
    /** 队列项 ID：曲目 ID + 唯一后缀，允许同一首歌在队列中出现多次。 */
    fun newMediaId(trackId: String) = "$trackId|${UUID.randomUUID().toString().take(8)}"
    fun trackIdOf(mediaId: String) = mediaId.substringBefore('|')

    fun artworkUrl(client: EmbyClient, t: Track, size: Int = 600): String? =
        client.imageUrl(t.id, t.imageTag, size)
            ?: t.artItemId?.let { client.imageUrl(it, t.artTag, size) }
            ?: t.albumId?.let { client.imageUrl(it, t.albumImageTag, size) }

    fun build(client: EmbyClient, track: Track, mediaId: String = newMediaId(track.id), streamUrl: String? = null): MediaItem {
        val meta = MediaMetadata.Builder()
            .setTitle(track.name)
            .setArtist(track.artistText)
            .setAlbumTitle(track.album)
            .setAlbumArtist(track.albumArtist)
            .setTrackNumber(track.trackNumber)
            .setDiscNumber(track.discNumber)
            .setReleaseYear(track.year)
            .setDurationMs(track.durationMs.takeIf { it > 0 })
            .setGenre(track.genres.firstOrNull())
            .setIsPlayable(true)
            .setIsBrowsable(false)
            .setMediaType(MediaMetadata.MEDIA_TYPE_MUSIC)
            .setExtras(Bundle().apply { putString("trackId", track.id) })
        artworkUrl(client, track)?.let { meta.setArtworkUri(Uri.parse(it)) }
        val b = MediaItem.Builder().setMediaId(mediaId).setMediaMetadata(meta.build())
        if (streamUrl != null) b.setUri(streamUrl).setCustomCacheKey("track:${track.id}:${streamUrl.contains("universal")}")
        return b.build()
    }
}
