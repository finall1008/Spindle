import Foundation

public enum TrackSortKey: String, CaseIterable, Codable, Identifiable, Sendable {
    case title = "Title"
    case artist = "Artist"
    case album = "Album"
    case albumArtist = "AlbumArtist"
    case year = "Year"
    case dateAdded = "DateAdded"
    case playCount = "PlayCount"
    case lastPlayed = "LastPlayed"
    case duration = "Duration"
    case genre = "Genre"
    case path = "Path"
    case random = "Random"

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .title: "标题"
        case .artist: "艺术家"
        case .album: "专辑"
        case .albumArtist: "专辑艺术家"
        case .year: "年份"
        case .dateAdded: "添加时间"
        case .playCount: "播放次数"
        case .lastPlayed: "最近播放"
        case .duration: "时长"
        case .genre: "流派"
        case .path: "文件路径"
        case .random: "随机"
        }
    }

    public func compare(_ lhs: Track, _ rhs: Track) -> ComparisonResult {
        let primary: ComparisonResult
        switch self {
        case .title:
            primary = TextOrder.compare(lhs.sortName, rhs.sortName)
        case .artist:
            primary = TextOrder.compare(lhs.artistText, rhs.artistText)
        case .album:
            primary = TextOrder.compare(lhs.album, rhs.album)
        case .albumArtist:
            let la = lhs.albumArtist.trimmingCharacters(in: .whitespaces).isEmpty ? lhs.artistText : lhs.albumArtist
            let ra = rhs.albumArtist.trimmingCharacters(in: .whitespaces).isEmpty ? rhs.artistText : rhs.albumArtist
            primary = TextOrder.compare(la, ra)
        case .year:
            let ly = lhs.year ?? Int.max
            let ry = rhs.year ?? Int.max
            primary = ly == ry ? .orderedSame : (ly < ry ? .orderedAscending : .orderedDescending)
        case .dateAdded:
            primary = lhs.dateCreated == rhs.dateCreated ? .orderedSame : (lhs.dateCreated < rhs.dateCreated ? .orderedAscending : .orderedDescending)
        case .playCount:
            primary = lhs.playCount == rhs.playCount ? .orderedSame : (lhs.playCount < rhs.playCount ? .orderedAscending : .orderedDescending)
        case .lastPlayed:
            primary = lhs.lastPlayed == rhs.lastPlayed ? .orderedSame : (lhs.lastPlayed < rhs.lastPlayed ? .orderedAscending : .orderedDescending)
        case .duration:
            primary = lhs.durationMs == rhs.durationMs ? .orderedSame : (lhs.durationMs < rhs.durationMs ? .orderedAscending : .orderedDescending)
        case .genre:
            let lg = lhs.genres.first ?? "\u{FFFF}"
            let rg = rhs.genres.first ?? "\u{FFFF}"
            primary = TextOrder.compare(lg, rg)
        case .path:
            primary = TextOrder.compare(lhs.path, rhs.path)
        case .random:
            primary = .orderedSame
        }

        if primary != .orderedSame { return primary }
        let albumTie = TextOrder.compare(lhs.album, rhs.album)
        if albumTie != .orderedSame { return albumTie }
        return AlbumTrackOrder.compare(lhs, rhs)
    }
}

public extension Sequence where Element == Track {
    func sorted(by key: TrackSortKey, descending: Bool = false) -> [Track] {
        if key == .random {
            return Array(self).shuffled()
        }
        return sorted { lhs, rhs in
            let res = key.compare(lhs, rhs)
            return descending ? (res == .orderedDescending) : (res == .orderedAscending)
        }
    }
}

public enum AlbumSortKey: String, CaseIterable, Codable, Identifiable, Sendable {
    case name = "Name"
    case artist = "Artist"
    case year = "Year"
    case dateAdded = "DateAdded"
    case playCount = "PlayCount"
    case random = "Random"

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .name: "名称"
        case .artist: "艺术家"
        case .year: "年份"
        case .dateAdded: "添加时间"
        case .playCount: "播放次数"
        case .random: "随机"
        }
    }

    public func compare(_ lhs: Album, _ rhs: Album) -> ComparisonResult {
        switch self {
        case .name:
            return TextOrder.compare(lhs.sortName, rhs.sortName)
        case .artist:
            let a = TextOrder.compare(lhs.albumArtist, rhs.albumArtist)
            if a != .orderedSame { return a }
            let ly = lhs.year ?? 0
            let ry = rhs.year ?? 0
            return ly == ry ? TextOrder.compare(lhs.sortName, rhs.sortName) : (ly < ry ? .orderedAscending : .orderedDescending)
        case .year:
            let ly = lhs.year ?? 0
            let ry = rhs.year ?? 0
            return ly == ry ? TextOrder.compare(lhs.sortName, rhs.sortName) : (ly < ry ? .orderedAscending : .orderedDescending)
        case .dateAdded:
            if lhs.dateCreated != rhs.dateCreated {
                return lhs.dateCreated < rhs.dateCreated ? .orderedAscending : .orderedDescending
            }
            return TextOrder.compare(lhs.sortName, rhs.sortName)
        case .playCount:
            if lhs.playCount != rhs.playCount {
                return lhs.playCount < rhs.playCount ? .orderedAscending : .orderedDescending
            }
            return TextOrder.compare(lhs.sortName, rhs.sortName)
        case .random:
            return .orderedSame
        }
    }
}

public extension Sequence where Element == Album {
    func sorted(by key: AlbumSortKey, descending: Bool = false) -> [Album] {
        if key == .random {
            return Array(self).shuffled()
        }
        return sorted { lhs, rhs in
            let res = key.compare(lhs, rhs)
            return descending ? (res == .orderedDescending) : (res == .orderedAscending)
        }
    }
}
