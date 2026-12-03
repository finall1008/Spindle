package top.finall.spindle.data

import org.junit.Assert.assertEquals
import org.junit.Test

class SmartPlaylistTest {
    private val now = 100L * 86_400_000L
    private val tracks = listOf(
        Track("1", "A", artists = listOf("Ave Mujica"), genres = listOf("J-Pop"), year = 2024, playCount = 10, codec = "flac", dateCreated = now - 2 * 86_400_000L, favorite = true),
        Track("2", "B", artists = listOf("MyGO"), genres = listOf("Anime"), year = 2023, playCount = 0, codec = "mp3", dateCreated = now - 40 * 86_400_000L),
        Track("3", "C", artists = listOf("Ave Mujica"), genres = listOf("Anime"), year = 2025, playCount = 3, codec = "flac", dateCreated = now - 10 * 86_400_000L, lastPlayed = now - 86_400_000L),
    )

    private fun ids(p: SmartPlaylist) = p.evaluate(tracks, now).map { it.id }

    @Test
    fun matchAllAndAny() {
        val rules = listOf(SmartRule(SmartField.Artist, SmartOp.Contains, "mujica"), SmartRule(SmartField.Genre, SmartOp.Equals, "anime"))
        assertEquals(listOf("3"), ids(SmartPlaylist("x", "x", rules, matchAll = true, sort = TrackSortKey.Title)))
        assertEquals(listOf("1", "2", "3"), ids(SmartPlaylist("x", "x", rules, matchAll = false, sort = TrackSortKey.Title)))
    }

    @Test
    fun numbersDaysBoolAndLimit() {
        assertEquals(listOf("1", "3"), ids(SmartPlaylist("x", "x", listOf(SmartRule(SmartField.PlayCount, SmartOp.AtLeast, "1")), sort = TrackSortKey.Title)))
        assertEquals(listOf("1", "3"), ids(SmartPlaylist("x", "x", listOf(SmartRule(SmartField.Added, SmartOp.Within, "30")), sort = TrackSortKey.Title)))
        assertEquals(listOf("1", "2"), ids(SmartPlaylist("x", "x", listOf(SmartRule(SmartField.LastPlayed, SmartOp.NotWithin, "7")), sort = TrackSortKey.Title)))
        assertEquals(listOf("1"), ids(SmartPlaylist("x", "x", listOf(SmartRule(SmartField.Favorite, SmartOp.IsTrue)), sort = TrackSortKey.Title)))
        assertEquals(listOf("3"), ids(SmartPlaylist("x", "x", listOf(SmartRule(SmartField.Codec, SmartOp.Equals, "FLAC")), sort = TrackSortKey.Year, descending = true, limit = 1)))
    }
}
