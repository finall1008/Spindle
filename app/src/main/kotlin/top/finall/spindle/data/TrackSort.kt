package top.finall.spindle.data

/** 按元数据排序：播放列表、歌曲列表共用。 */
enum class TrackSortKey(val label: String) {
    Title("标题"),
    Artist("艺术家"),
    Album("专辑"),
    AlbumArtist("专辑艺术家"),
    Year("年份"),
    DateAdded("添加时间"),
    PlayCount("播放次数"),
    LastPlayed("最近播放"),
    Duration("时长"),
    Genre("流派"),
    Path("文件路径"),
    Random("随机"),
}

fun TrackSortKey.comparator(): Comparator<Track> {
    // 次级排序：专辑内按碟号/曲号，保证同一专辑的曲目顺序合理
    val tie: Comparator<Track> = compareBy(TextOrder) { t: Track -> t.album }.then(AlbumTrackOrder)
    val primary: Comparator<Track> = when (this) {
        TrackSortKey.Title -> compareBy(TextOrder) { it.sortName }
        TrackSortKey.Artist -> compareBy(TextOrder) { it.artistText }
        TrackSortKey.Album -> compareBy(TextOrder) { it.album }
        TrackSortKey.AlbumArtist -> compareBy(TextOrder) { it.albumArtist.ifBlank { it.artistText } }
        TrackSortKey.Year -> compareBy { it.year ?: Int.MAX_VALUE }
        TrackSortKey.DateAdded -> compareBy { it.dateCreated }
        TrackSortKey.PlayCount -> compareBy { it.playCount }
        TrackSortKey.LastPlayed -> compareBy { it.lastPlayed }
        TrackSortKey.Duration -> compareBy { it.durationMs }
        TrackSortKey.Genre -> compareBy(TextOrder) { it.genres.firstOrNull() ?: "￿" }
        TrackSortKey.Path -> compareBy(TextOrder) { it.path }
        TrackSortKey.Random -> compareBy { 0 }
    }
    return primary.then(tie)
}

fun List<Track>.sortedByKey(key: TrackSortKey, descending: Boolean): List<Track> {
    if (key == TrackSortKey.Random) return shuffled()
    val c = key.comparator()
    return sortedWith(if (descending) c.reversed() else c)
}

enum class AlbumSortKey(val label: String) {
    Name("名称"), Artist("艺术家"), Year("年份"), DateAdded("添加时间"), PlayCount("播放次数"), Random("随机");
}

fun List<Album>.sortedByKey(key: AlbumSortKey, descending: Boolean): List<Album> {
    if (key == AlbumSortKey.Random) return shuffled()
    val c: Comparator<Album> = when (key) {
        AlbumSortKey.Name -> compareBy(TextOrder) { it.sortName }
        AlbumSortKey.Artist -> compareBy<Album, String>(TextOrder) { it.albumArtist }.thenBy { it.year ?: 0 }
        AlbumSortKey.Year -> compareBy<Album> { it.year ?: 0 }.thenBy(TextOrder) { it.sortName }
        AlbumSortKey.DateAdded -> compareBy { it.dateCreated }
        AlbumSortKey.PlayCount -> compareBy { it.playCount }
        AlbumSortKey.Random -> compareBy { 0 }
    }
    return sortedWith(if (descending) c.reversed() else c)
}
