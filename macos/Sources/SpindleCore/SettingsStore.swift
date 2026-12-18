import Foundation
import Observation

public enum StreamQuality: Int, CaseIterable, Codable, Identifiable, Sendable {
    case original = 0
    case high = 1
    case medium = 2
    case low = 3

    public var id: Int { rawValue }

    public var label: String {
        switch self {
        case .original: "原始音质"
        case .high: "320 kbps"
        case .medium: "192 kbps"
        case .low: "128 kbps"
        }
    }

    public var bitrate: Int? {
        switch self {
        case .original: nil
        case .high: 320_000
        case .medium: 192_000
        case .low: 128_000
        }
    }
}

public enum SyncInterval: Int, CaseIterable, Codable, Identifiable, Sendable {
    case off = 0
    case m15 = 1
    case h1 = 2
    case h6 = 3
    case d1 = 4

    public var id: Int { rawValue }

    public var label: String {
        switch self {
        case .off: "关闭"
        case .m15: "每 15 分钟"
        case .h1: "每小时"
        case .h6: "每 6 小时"
        case .d1: "每天"
        }
    }

    public var seconds: TimeInterval {
        switch self {
        case .off: 0
        case .m15: 15 * 60
        case .h1: 60 * 60
        case .h6: 6 * 3600
        case .d1: 24 * 3600
        }
    }
}

public enum AppearanceMode: Int, CaseIterable, Codable, Identifiable, Sendable {
    case system = 0
    case light = 1
    case dark = 2

    public var id: Int { rawValue }

    public var label: String {
        switch self {
        case .system: "跟随系统"
        case .light: "浅色"
        case .dark: "深色"
        }
    }
}

public struct PersistedSettings: Codable, Sendable {
    public var session: ServerSession?
    public var deviceId: String
    public var streamQuality: StreamQuality
    public var syncInterval: SyncInterval
    public var cacheSizeMb: Int
    public var appearanceMode: AppearanceMode
    public var blurEnabled: Bool
    public var reportPlayback: Bool
    public var pinnedPlaylists: [String]
    public var volume: Float
    public var playbackRate: Float

    public init(
        session: ServerSession? = nil,
        deviceId: String = UUID().uuidString,
        streamQuality: StreamQuality = .original,
        syncInterval: SyncInterval = .h1,
        cacheSizeMb: Int = 2048,
        appearanceMode: AppearanceMode = .system,
        blurEnabled: Bool = true,
        reportPlayback: Bool = true,
        pinnedPlaylists: [String] = [],
        volume: Float = 0.85,
        playbackRate: Float = 1.0
    ) {
        self.session = session
        self.deviceId = deviceId
        self.streamQuality = streamQuality
        self.syncInterval = syncInterval
        self.cacheSizeMb = cacheSizeMb
        self.appearanceMode = appearanceMode
        self.blurEnabled = blurEnabled
        self.reportPlayback = reportPlayback
        self.pinnedPlaylists = pinnedPlaylists
        self.volume = volume
        self.playbackRate = playbackRate
    }
}

@MainActor
@Observable
public final class SettingsStore {
    public var session: ServerSession? {
        didSet { persist() }
    }
    public let deviceId: String
    public var streamQuality: StreamQuality {
        didSet { persist() }
    }
    public var syncInterval: SyncInterval {
        didSet { persist() }
    }
    public var cacheSizeMb: Int {
        didSet { persist() }
    }
    public var appearanceMode: AppearanceMode {
        didSet { persist() }
    }
    public var blurEnabled: Bool {
        didSet { persist() }
    }
    public var reportPlayback: Bool {
        didSet { persist() }
    }
    public var pinnedPlaylists: [String] {
        didSet { persist() }
    }
    public var volume: Float {
        didSet { persist() }
    }
    public var playbackRate: Float {
        didSet { persist() }
    }

    public let appSupportDir: URL
    private let fileURL: URL

    public init(appSupportDir: URL? = nil) {
        let baseDir: URL
        if let appSupportDir {
            baseDir = appSupportDir
        } else {
            let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
            baseDir = support.appendingPathComponent("Spindle", isDirectory: true)
        }
        self.appSupportDir = baseDir
        self.fileURL = baseDir.appendingPathComponent("settings.json")

        let loaded: PersistedSettings
        if let data = try? Data(contentsOf: fileURL),
           let decoded = try? JSONDecoder().decode(PersistedSettings.self, from: data) {
            loaded = decoded
        } else {
            loaded = PersistedSettings()
        }

        self.session = loaded.session
        self.deviceId = loaded.deviceId
        self.streamQuality = loaded.streamQuality
        self.syncInterval = loaded.syncInterval
        self.cacheSizeMb = loaded.cacheSizeMb
        self.appearanceMode = loaded.appearanceMode
        self.blurEnabled = loaded.blurEnabled
        self.reportPlayback = loaded.reportPlayback
        self.pinnedPlaylists = loaded.pinnedPlaylists
        self.volume = loaded.volume
        self.playbackRate = loaded.playbackRate

        persist()
    }

    public func isPinned(_ key: String) -> Bool {
        pinnedPlaylists.contains(key)
    }

    public func togglePinned(_ key: String) {
        if let idx = pinnedPlaylists.firstIndex(of: key) {
            pinnedPlaylists.remove(at: idx)
        } else {
            pinnedPlaylists.append(key)
        }
    }

    private func persist() {
        let snapshot = PersistedSettings(
            session: session,
            deviceId: deviceId,
            streamQuality: streamQuality,
            syncInterval: syncInterval,
            cacheSizeMb: cacheSizeMb,
            appearanceMode: appearanceMode,
            blurEnabled: blurEnabled,
            reportPlayback: reportPlayback,
            pinnedPlaylists: pinnedPlaylists,
            volume: volume,
            playbackRate: playbackRate
        )
        do {
            try FileManager.default.createDirectory(at: appSupportDir, withIntermediateDirectories: true)
            let data = try JSONEncoder().encode(snapshot)
            try data.write(to: fileURL, options: .atomic)
        } catch {
            // 忽略临时写入错误
        }
    }
}
