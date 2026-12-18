import Foundation

public struct ServerSession: Codable, Equatable, Sendable {
    public var baseUrl: String
    public var userId: String
    public var userName: String
    public var token: String
    public var serverName: String
    public var serverId: String

    public init(
        baseUrl: String,
        userId: String,
        userName: String,
        token: String,
        serverName: String = "",
        serverId: String = ""
    ) {
        self.baseUrl = baseUrl
        self.userId = userId
        self.userName = userName
        self.token = token
        self.serverName = serverName
        self.serverId = serverId
    }
}

public struct Track: Codable, Equatable, Identifiable, Hashable, Sendable {
    public var id: String
    public var name: String
    public var sortName: String
    public var album: String
    public var albumId: String?
    public var artists: [String]
    public var artistIds: [String]
    public var albumArtist: String
    public var albumArtistId: String?
    public var genres: [String]
    public var year: Int?
    public var trackNumber: Int?
    public var discNumber: Int?
    public var durationMs: Int64
    public var dateCreated: Int64
    public var container: String
    public var codec: String
    public var bitrate: Int
    public var sampleRate: Int
    public var bitDepth: Int
    public var channels: Int
    public var size: Int64
    public var path: String
    public var imageTag: String?
    public var albumImageTag: String?
    public var artItemId: String?
    public var artTag: String?
    public var mediaSourceId: String?
    public var lyricsStreamIndex: Int?
    public var playCount: Int
    public var favorite: Bool
    public var lastPlayed: Int64

    public init(
        id: String,
        name: String,
        sortName: String? = nil,
        album: String = "",
        albumId: String? = nil,
        artists: [String] = [],
        artistIds: [String] = [],
        albumArtist: String = "",
        albumArtistId: String? = nil,
        genres: [String] = [],
        year: Int? = nil,
        trackNumber: Int? = nil,
        discNumber: Int? = nil,
        durationMs: Int64 = 0,
        dateCreated: Int64 = 0,
        container: String = "",
        codec: String = "",
        bitrate: Int = 0,
        sampleRate: Int = 0,
        bitDepth: Int = 0,
        channels: Int = 0,
        size: Int64 = 0,
        path: String = "",
        imageTag: String? = nil,
        albumImageTag: String? = nil,
        artItemId: String? = nil,
        artTag: String? = nil,
        mediaSourceId: String? = nil,
        lyricsStreamIndex: Int? = nil,
        playCount: Int = 0,
        favorite: Bool = false,
        lastPlayed: Int64 = 0
    ) {
        self.id = id
        self.name = name
        self.sortName = sortName ?? name
        self.album = album
        self.albumId = albumId
        self.artists = artists
        self.artistIds = artistIds
        self.albumArtist = albumArtist
        self.albumArtistId = albumArtistId
        self.genres = genres
        self.year = year
        self.trackNumber = trackNumber
        self.discNumber = discNumber
        self.durationMs = durationMs
        self.dateCreated = dateCreated
        self.container = container
        self.codec = codec
        self.bitrate = bitrate
        self.sampleRate = sampleRate
        self.bitDepth = bitDepth
        self.channels = channels
        self.size = size
        self.path = path
        self.imageTag = imageTag
        self.albumImageTag = albumImageTag
        self.artItemId = artItemId
        self.artTag = artTag
        self.mediaSourceId = mediaSourceId
        self.lyricsStreamIndex = lyricsStreamIndex
        self.playCount = playCount
        self.favorite = favorite
        self.lastPlayed = lastPlayed
    }

    public var artistText: String {
        let joined = artists.joined(separator: " / ")
        return joined.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? albumArtist : joined
    }

    public var effectiveArtItemId: String {
        if imageTag != nil { return id }
        return artItemId ?? albumId ?? id
    }

    public var effectiveArtTag: String? {
        imageTag ?? artTag ?? albumImageTag
    }

    public var audioSpecSummary: String {
        var parts: [String] = []
        let fmt = (codec.isEmpty ? container : codec).uppercased()
        if !fmt.isEmpty { parts.append(fmt) }
        if bitDepth > 0 && sampleRate > 0 {
            let khz = Double(sampleRate) / 1000.0
            let khzStr = khz.truncatingRemainder(dividingBy: 1) == 0
                ? String(format: "%.0f kHz", khz)
                : String(format: "%.1f kHz", khz)
            parts.append("\(bitDepth)-bit / \(khzStr)")
        } else if sampleRate > 0 {
            let khz = Double(sampleRate) / 1000.0
            parts.append(String(format: "%.1f kHz", khz))
        }
        if bitrate > 0 {
            parts.append("\(bitrate / 1000) kbps")
        }
        return parts.joined(separator: " · ")
    }
}

public struct Album: Codable, Equatable, Identifiable, Hashable, Sendable {
    public var id: String
    public var name: String
    public var sortName: String
    public var albumArtist: String
    public var albumArtistId: String?
    public var artists: [String]
    public var year: Int?
    public var genres: [String]
    public var dateCreated: Int64
    public var imageTag: String?
    public var imageItemId: String?
    public var trackCount: Int
    public var durationMs: Int64
    public var favorite: Bool
    public var playCount: Int
    public var lastPlayed: Int64

    public init(
        id: String,
        name: String,
        sortName: String? = nil,
        albumArtist: String = "",
        albumArtistId: String? = nil,
        artists: [String] = [],
        year: Int? = nil,
        genres: [String] = [],
        dateCreated: Int64 = 0,
        imageTag: String? = nil,
        imageItemId: String? = nil,
        trackCount: Int = 0,
        durationMs: Int64 = 0,
        favorite: Bool = false,
        playCount: Int = 0,
        lastPlayed: Int64 = 0
    ) {
        self.id = id
        self.name = name
        self.sortName = sortName ?? name
        self.albumArtist = albumArtist
        self.albumArtistId = albumArtistId
        self.artists = artists
        self.year = year
        self.genres = genres
        self.dateCreated = dateCreated
        self.imageTag = imageTag
        self.imageItemId = imageItemId
        self.trackCount = trackCount
        self.durationMs = durationMs
        self.favorite = favorite
        self.playCount = playCount
        self.lastPlayed = lastPlayed
    }

    public var effectiveArtItemId: String {
        imageItemId ?? id
    }
}

public struct Artist: Codable, Equatable, Identifiable, Hashable, Sendable {
    public var id: String
    public var name: String
    public var sortName: String
    public var imageTag: String?
    public var albumCount: Int
    public var trackCount: Int
    public var favorite: Bool

    public init(
        id: String,
        name: String,
        sortName: String? = nil,
        imageTag: String? = nil,
        albumCount: Int = 0,
        trackCount: Int = 0,
        favorite: Bool = false
    ) {
        self.id = id
        self.name = name
        self.sortName = sortName ?? name
        self.imageTag = imageTag
        self.albumCount = albumCount
        self.trackCount = trackCount
        self.favorite = favorite
    }
}

public struct PlaylistEntry: Codable, Equatable, Hashable, Sendable {
    public var entryId: String
    public var trackId: String

    public init(entryId: String, trackId: String) {
        self.entryId = entryId
        self.trackId = trackId
    }
}

public struct Playlist: Codable, Equatable, Identifiable, Hashable, Sendable {
    public var id: String
    public var name: String
    public var path: String
    public var canDelete: Bool
    public var imageTag: String?
    public var dateCreated: Int64
    public var entries: [PlaylistEntry]

    public init(
        id: String,
        name: String,
        path: String = "",
        canDelete: Bool = false,
        imageTag: String? = nil,
        dateCreated: Int64 = 0,
        entries: [PlaylistEntry] = []
    ) {
        self.id = id
        self.name = name
        self.path = path
        self.canDelete = canDelete
        self.imageTag = imageTag
        self.dateCreated = dateCreated
        self.entries = entries
    }

    public var isFileBacked: Bool {
        let lower = path.lowercased()
        return lower.hasSuffix(".m3u8") || lower.hasSuffix(".m3u")
    }
}

public struct LibrarySnapshot: Codable, Equatable, Sendable {
    public static let currentSchema = 2

    public var tracks: [String: Track]
    public var albums: [String: Album]
    public var artists: [String: Artist]
    public var playlists: [Playlist]
    public var lastSyncMs: Int64
    public var syncCursor: String?
    public var schema: Int

    public init(
        tracks: [String: Track] = [:],
        albums: [String: Album] = [:],
        artists: [String: Artist] = [:],
        playlists: [Playlist] = [],
        lastSyncMs: Int64 = 0,
        syncCursor: String? = nil,
        schema: Int = 0
    ) {
        self.tracks = tracks
        self.albums = albums
        self.artists = artists
        self.playlists = playlists
        self.lastSyncMs = lastSyncMs
        self.syncCursor = syncCursor
        self.schema = schema
    }

    public var genres: [String] {
        var set = Set<String>()
        for track in tracks.values {
            for genre in track.genres where !genre.isEmpty {
                set.insert(genre)
            }
        }
        return set.sorted(by: TextOrder.isOrderedBefore)
    }

    public func tracks(forAlbum albumId: String) -> [Track] {
        tracks.values
            .filter { $0.albumId == albumId }
            .sorted(by: AlbumTrackOrder.isOrderedBefore)
    }

    public func tracks(forArtist artistId: String, artistName: String) -> [Track] {
        tracks.values
            .filter { $0.artistIds.contains(artistId) || $0.albumArtistId == artistId || $0.artists.contains(artistName) }
            .sorted(by: AlbumTrackOrder.isOrderedBefore)
    }

    public func albums(forArtist artistId: String, artistName: String) -> [Album] {
        albums.values
            .filter { $0.albumArtistId == artistId || $0.albumArtist == artistName || $0.artists.contains(artistName) }
            .sorted { ($0.year ?? 0, $0.sortName) > ($1.year ?? 0, $1.sortName) }
    }

    public func tracks(forGenre genre: String) -> [Track] {
        tracks.values
            .filter { $0.genres.contains(genre) }
            .sorted(by: AlbumTrackOrder.isOrderedBefore)
    }
}

public struct LyricLine: Identifiable, Equatable, Sendable {
    public let id: Int
    public let timeMs: Int64?
    public let text: String

    public init(id: Int = 0, timeMs: Int64?, text: String) {
        self.id = id
        self.timeMs = timeMs
        self.text = text
    }
}

public struct PendingPlaylistEdit: Codable, Equatable, Sendable {
    public var base: [String]
    public var desired: [String]

    public init(base: [String], desired: [String]) {
        self.base = base
        self.desired = desired
    }
}

public struct PendingOps: Codable, Equatable, Sendable {
    public var playlists: [String: PendingPlaylistEdit]
    public var favorites: [String: Bool]

    public init(playlists: [String: PendingPlaylistEdit] = [:], favorites: [String: Bool] = [:]) {
        self.playlists = playlists
        self.favorites = favorites
    }

    public var isEmpty: Bool {
        playlists.isEmpty && favorites.isEmpty
    }
}

public struct MetadataEdit: Equatable, Sendable {
    public var title: String
    public var artists: [String]
    public var album: String
    public var albumArtist: String
    public var genres: [String]
    public var year: Int?
    public var trackNumber: Int?
    public var discNumber: Int?

    public init(
        title: String,
        artists: [String],
        album: String,
        albumArtist: String,
        genres: [String],
        year: Int?,
        trackNumber: Int?,
        discNumber: Int?
    ) {
        self.title = title
        self.artists = artists
        self.album = album
        self.albumArtist = albumArtist
        self.genres = genres
        self.year = year
        self.trackNumber = trackNumber
        self.discNumber = discNumber
    }
}

public enum SyncState: Equatable, Sendable {
    case idle
    case running(String)
    case failed(String)
}

public enum TextOrder {
    public static func compare(_ lhs: String, _ rhs: String) -> ComparisonResult {
        let primary = lhs.compare(rhs, options: [.caseInsensitive, .diacriticInsensitive, .numeric], locale: Locale(identifier: "zh_Hans_CN"))
        if primary != .orderedSame { return primary }
        return lhs.compare(rhs, options: .literal)
    }

    public static func isOrderedBefore(_ lhs: String, _ rhs: String) -> Bool {
        compare(lhs, rhs) == .orderedAscending
    }
}

public enum AlbumTrackOrder {
    public static func compare(_ lhs: Track, _ rhs: Track) -> ComparisonResult {
        let ld = lhs.discNumber ?? 1
        let rd = rhs.discNumber ?? 1
        if ld != rd { return ld < rd ? .orderedAscending : .orderedDescending }

        let lt = lhs.trackNumber ?? Int.max
        let rt = rhs.trackNumber ?? Int.max
        if lt != rt { return lt < rt ? .orderedAscending : .orderedDescending }

        return TextOrder.compare(lhs.sortName, rhs.sortName)
    }

    public static func isOrderedBefore(_ lhs: Track, _ rhs: Track) -> Bool {
        compare(lhs, rhs) == .orderedAscending
    }
}

public extension Array {
    mutating func spindleMove(fromOffsets source: IndexSet, toOffset destination: Int) {
        let moving = source.sorted().map { self[$0] }
        let removedBeforeDest = source.filter { $0 < destination }.count
        for index in source.sorted(by: >) {
            remove(at: index)
        }
        let target = Swift.max(0, Swift.min(destination - removedBeforeDest, count))
        insert(contentsOf: moving, at: target)
    }
}

public enum Formatters {
    public static func duration(_ ms: Int64) -> String {
        let totalSec = max(0, Int(ms / 1000))
        let h = totalSec / 3600
        let m = (totalSec % 3600) / 60
        let s = totalSec % 60
        if h > 0 {
            return String(format: "%d:%02d:%02d", h, m, s)
        }
        return String(format: "%d:%02d", m, s)
    }

    public static func totalDuration(_ ms: Int64) -> String {
        let totalMin = max(0, Int(ms / 60_000))
        let h = totalMin / 60
        let m = totalMin % 60
        if h > 0 {
            return "\(h) 小时 \(m) 分钟"
        }
        return "\(m) 分钟"
    }

    public static func bytes(_ count: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: count, countStyle: .file)
    }
}
