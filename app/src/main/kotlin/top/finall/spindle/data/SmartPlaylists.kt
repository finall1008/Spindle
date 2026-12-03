package top.finall.spindle.data

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.File

enum class FieldKind { Text, Number, Days, Bool }

enum class SmartField(val label: String, val kind: FieldKind) {
    Title("标题", FieldKind.Text),
    Artist("艺术家", FieldKind.Text),
    Album("专辑", FieldKind.Text),
    AlbumArtist("专辑艺术家", FieldKind.Text),
    Genre("流派", FieldKind.Text),
    Path("文件路径", FieldKind.Text),
    Codec("格式", FieldKind.Text),
    Year("年份", FieldKind.Number),
    PlayCount("播放次数", FieldKind.Number),
    DurationMin("时长（分钟）", FieldKind.Number),
    Added("添加时间", FieldKind.Days),
    LastPlayed("最近播放", FieldKind.Days),
    Favorite("我喜欢", FieldKind.Bool),
}

enum class SmartOp(val label: String, val kind: FieldKind) {
    Contains("包含", FieldKind.Text),
    NotContains("不包含", FieldKind.Text),
    Equals("等于", FieldKind.Text),
    AtLeast("≥", FieldKind.Number),
    AtMost("≤", FieldKind.Number),
    Is("=", FieldKind.Number),
    Within("最近 N 天内", FieldKind.Days),
    NotWithin("超过 N 天", FieldKind.Days),
    IsTrue("是", FieldKind.Bool),
    IsFalse("否", FieldKind.Bool),
    ;

    companion object {
        fun forKind(kind: FieldKind) = entries.filter { it.kind == kind }
    }
}

@Serializable
data class SmartRule(val field: SmartField, val op: SmartOp, val value: String = "")

@Serializable
data class SmartPlaylist(
    val id: String,
    val name: String,
    val rules: List<SmartRule> = emptyList(),
    val matchAll: Boolean = true,
    val sort: TrackSortKey = TrackSortKey.Artist,
    val descending: Boolean = false,
    val limit: Int? = null,
)

private const val DayMs = 86_400_000L

fun SmartRule.matches(t: Track, now: Long): Boolean {
    fun text(): List<String> = when (field) {
        SmartField.Title -> listOf(t.name)
        SmartField.Artist -> t.artists.ifEmpty { listOf(t.albumArtist) }
        SmartField.Album -> listOf(t.album)
        SmartField.AlbumArtist -> listOf(t.albumArtist)
        SmartField.Genre -> t.genres
        SmartField.Path -> listOf(t.path)
        SmartField.Codec -> listOf(t.codec, t.container)
        else -> emptyList()
    }
    fun number(): Double? = when (field) {
        SmartField.Year -> t.year?.toDouble()
        SmartField.PlayCount -> t.playCount.toDouble()
        SmartField.DurationMin -> t.durationMs / 60_000.0
        else -> null
    }
    fun time(): Long = when (field) {
        SmartField.Added -> t.dateCreated
        SmartField.LastPlayed -> t.lastPlayed
        else -> 0
    }
    val v = value.trim()
    return when (op) {
        SmartOp.Contains -> text().any { it.contains(v, ignoreCase = true) }
        SmartOp.NotContains -> text().none { it.contains(v, ignoreCase = true) }
        SmartOp.Equals -> text().any { it.equals(v, ignoreCase = true) }
        SmartOp.AtLeast -> v.toDoubleOrNull()?.let { n -> number()?.let { it >= n } } ?: false
        SmartOp.AtMost -> v.toDoubleOrNull()?.let { n -> number()?.let { it <= n } } ?: false
        SmartOp.Is -> v.toDoubleOrNull()?.let { n -> number()?.let { it == n } } ?: false
        SmartOp.Within -> v.toLongOrNull()?.let { d -> time() > 0 && now - time() <= d * DayMs } ?: false
        SmartOp.NotWithin -> v.toLongOrNull()?.let { d -> time() == 0L || now - time() > d * DayMs } ?: false
        SmartOp.IsTrue -> field == SmartField.Favorite && t.favorite
        SmartOp.IsFalse -> field == SmartField.Favorite && !t.favorite
    }
}

fun SmartPlaylist.evaluate(tracks: Collection<Track>, now: Long = System.currentTimeMillis()): List<Track> {
    val matched = tracks.filter { t ->
        when {
            rules.isEmpty() -> true
            matchAll -> rules.all { it.matches(t, now) }
            else -> rules.any { it.matches(t, now) }
        }
    }
    val sorted = matched.sortedByKey(sort, descending)
    return limit?.takeIf { it > 0 }?.let { sorted.take(it) } ?: sorted
}

/** 本地保存的智能歌单（只存规则，曲目随库实时计算）。 */
class SmartPlaylistStore(context: Context) {
    private val file = File(context.filesDir, "smart_playlists.json")
    private val json = Json { ignoreUnknownKeys = true }
    private val _items = MutableStateFlow(
        runCatching { json.decodeFromString<List<SmartPlaylist>>(file.readText()) }.getOrDefault(emptyList()),
    )
    val items: StateFlow<List<SmartPlaylist>> = _items.asStateFlow()

    fun save(p: SmartPlaylist) {
        _items.update { list -> if (list.any { it.id == p.id }) list.map { if (it.id == p.id) p else it } else list + p }
        persist()
    }

    fun delete(id: String) {
        _items.update { list -> list.filterNot { it.id == id } }
        persist()
    }

    private fun persist() = runCatching { file.writeText(json.encodeToString(_items.value)) }
}
