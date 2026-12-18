import Foundation
import Observation

public enum FieldKind: String, Codable, Sendable {
    case text
    case number
    case days
    case bool
}

public enum SmartField: String, CaseIterable, Codable, Identifiable, Sendable {
    case title = "Title"
    case artist = "Artist"
    case album = "Album"
    case albumArtist = "AlbumArtist"
    case genre = "Genre"
    case path = "Path"
    case codec = "Codec"
    case year = "Year"
    case playCount = "PlayCount"
    case durationMin = "DurationMin"
    case added = "Added"
    case lastPlayed = "LastPlayed"
    case favorite = "Favorite"

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .title: "标题"
        case .artist: "艺术家"
        case .album: "专辑"
        case .albumArtist: "专辑艺术家"
        case .genre: "流派"
        case .path: "文件路径"
        case .codec: "格式"
        case .year: "年份"
        case .playCount: "播放次数"
        case .durationMin: "时长（分钟）"
        case .added: "添加时间"
        case .lastPlayed: "最近播放"
        case .favorite: "我喜欢"
        }
    }

    public var kind: FieldKind {
        switch self {
        case .title, .artist, .album, .albumArtist, .genre, .path, .codec: .text
        case .year, .playCount, .durationMin: .number
        case .added, .lastPlayed: .days
        case .favorite: .bool
        }
    }
}

public enum SmartOp: String, CaseIterable, Codable, Identifiable, Sendable {
    case contains = "Contains"
    case notContains = "NotContains"
    case equals = "Equals"
    case atLeast = "AtLeast"
    case atMost = "AtMost"
    case `is` = "Is"
    case within = "Within"
    case notWithin = "NotWithin"
    case isTrue = "IsTrue"
    case isFalse = "IsFalse"

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .contains: "包含"
        case .notContains: "不包含"
        case .equals: "等于"
        case .atLeast: "≥"
        case .atMost: "≤"
        case .is: "="
        case .within: "最近 N 天内"
        case .notWithin: "超过 N 天"
        case .isTrue: "是"
        case .isFalse: "否"
        }
    }

    public var kind: FieldKind {
        switch self {
        case .contains, .notContains, .equals: .text
        case .atLeast, .atMost, .is: .number
        case .within, .notWithin: .days
        case .isTrue, .isFalse: .bool
        }
    }

    public static func forKind(_ kind: FieldKind) -> [SmartOp] {
        allCases.filter { $0.kind == kind }
    }
}

public struct SmartRule: Codable, Equatable, Identifiable, Hashable, Sendable {
    public var id: String
    public var field: SmartField
    public var op: SmartOp
    public var value: String

    public init(id: String = UUID().uuidString, field: SmartField, op: SmartOp, value: String = "") {
        self.id = id
        self.field = field
        self.op = op
        self.value = value
    }

    enum CodingKeys: String, CodingKey {
        case id, field, op, value
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.id = try c.decodeIfPresent(String.self, forKey: .id) ?? UUID().uuidString
        self.field = try c.decode(SmartField.self, forKey: .field)
        self.op = try c.decode(SmartOp.self, forKey: .op)
        self.value = try c.decodeIfPresent(String.self, forKey: .value) ?? ""
    }

    public func matches(_ track: Track, nowMs: Int64) -> Bool {
        let dayMs: Int64 = 86_400_000

        func texts() -> [String] {
            switch field {
            case .title: [track.name]
            case .artist: track.artists.isEmpty ? [track.albumArtist] : track.artists
            case .album: [track.album]
            case .albumArtist: [track.albumArtist]
            case .genre: track.genres
            case .path: [track.path]
            case .codec: [track.codec, track.container]
            default: []
            }
        }

        func number() -> Double? {
            switch field {
            case .year: track.year.map(Double.init)
            case .playCount: Double(track.playCount)
            case .durationMin: Double(track.durationMs) / 60_000.0
            default: nil
            }
        }

        func timeMs() -> Int64 {
            switch field {
            case .added: track.dateCreated
            case .lastPlayed: track.lastPlayed
            default: 0
            }
        }

        let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
        switch op {
        case .contains:
            if trimmed.isEmpty { return true }
            return texts().contains { $0.localizedCaseInsensitiveContains(trimmed) }
        case .notContains:
            if trimmed.isEmpty { return true }
            return !texts().contains { $0.localizedCaseInsensitiveContains(trimmed) }
        case .equals:
            return texts().contains { $0.compare(trimmed, options: .caseInsensitive) == .orderedSame }
        case .atLeast:
            guard let target = Double(trimmed), let n = number() else { return false }
            return n >= target
        case .atMost:
            guard let target = Double(trimmed), let n = number() else { return false }
            return n <= target
        case .is:
            guard let target = Double(trimmed), let n = number() else { return false }
            return abs(n - target) < 1e-6
        case .within:
            guard let days = Int64(trimmed) else { return false }
            let t = timeMs()
            return t > 0 && nowMs - t <= days * dayMs
        case .notWithin:
            guard let days = Int64(trimmed) else { return false }
            let t = timeMs()
            return t == 0 || nowMs - t > days * dayMs
        case .isTrue:
            return field == .favorite && track.favorite
        case .isFalse:
            return field == .favorite && !track.favorite
        }
    }
}

public struct SmartPlaylist: Codable, Equatable, Identifiable, Hashable, Sendable {
    public var id: String
    public var name: String
    public var rules: [SmartRule]
    public var matchAll: Bool
    public var sort: TrackSortKey
    public var descending: Bool
    public var limit: Int?

    public init(
        id: String = UUID().uuidString,
        name: String,
        rules: [SmartRule] = [],
        matchAll: Bool = true,
        sort: TrackSortKey = .artist,
        descending: Bool = false,
        limit: Int? = nil
    ) {
        self.id = id
        self.name = name
        self.rules = rules
        self.matchAll = matchAll
        self.sort = sort
        self.descending = descending
        self.limit = limit
    }

    public func evaluate(tracks: any Collection<Track>, nowMs: Int64 = Int64(Date().timeIntervalSince1970 * 1000)) -> [Track] {
        let matched = tracks.filter { track in
            if rules.isEmpty { return true }
            if matchAll {
                return rules.allSatisfy { $0.matches(track, nowMs: nowMs) }
            } else {
                return rules.contains { $0.matches(track, nowMs: nowMs) }
            }
        }
        let sorted = matched.sorted(by: sort, descending: descending)
        if let limit, limit > 0 {
            return Array(sorted.prefix(limit))
        }
        return sorted
    }
}

@MainActor
@Observable
public final class SmartPlaylistStore {
    public private(set) var items: [SmartPlaylist] = []
    private let fileURL: URL

    public init(directory: URL) {
        self.fileURL = directory.appendingPathComponent("smart_playlists.json")
        load()
    }

    private func load() {
        guard let data = try? Data(contentsOf: fileURL),
              let decoded = try? JSONDecoder().decode([SmartPlaylist].self, from: data) else {
            return
        }
        items = decoded
    }

    public func save(_ playlist: SmartPlaylist) {
        if let idx = items.firstIndex(where: { $0.id == playlist.id }) {
            items[idx] = playlist
        } else {
            items.append(playlist)
        }
        persist()
    }

    public func delete(id: String) {
        items.removeAll { $0.id == id }
        persist()
    }

    private func persist() {
        do {
            try FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            let data = try JSONEncoder().encode(items)
            try data.write(to: fileURL, options: .atomic)
        } catch {
            // 忽略临时写入错误，下次保存重试
        }
    }
}
