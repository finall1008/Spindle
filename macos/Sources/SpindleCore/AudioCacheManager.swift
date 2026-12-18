import Foundation
import Observation

@MainActor
@Observable
public final class AudioCacheManager {
    public private(set) var downloadedIds: Set<String> = []
    public private(set) var activeDownloads: [String: Double] = [:]
    public private(set) var streamCacheBytes: Int64 = 0
    public private(set) var downloadBytes: Int64 = 0

    private let downloadsDir: URL
    private let cacheDir: URL
    private let client: EmbyClient
    private let settings: SettingsStore
    private var cachingIds: Set<String> = []

    public init(directory: URL, client: EmbyClient, settings: SettingsStore) {
        self.client = client
        self.settings = settings
        self.downloadsDir = directory.appendingPathComponent("downloads", isDirectory: true)
        self.cacheDir = directory.appendingPathComponent("stream-cache", isDirectory: true)
        try? FileManager.default.createDirectory(at: downloadsDir, withIntermediateDirectories: true)
        try? FileManager.default.createDirectory(at: cacheDir, withIntermediateDirectories: true)
        refreshIndex()
    }

    public func refreshIndex() {
        let fm = FileManager.default
        var dlIds = Set<String>()
        var dlSize: Int64 = 0
        if let files = try? fm.contentsOfDirectory(at: downloadsDir, includingPropertiesForKeys: [.fileSizeKey]) {
            for f in files where !f.lastPathComponent.hasSuffix(".part") {
                dlIds.insert(f.deletingPathExtension().lastPathComponent)
                dlSize += Int64((try? f.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
            }
        }
        downloadedIds = dlIds
        downloadBytes = dlSize

        var cSize: Int64 = 0
        if let files = try? fm.contentsOfDirectory(at: cacheDir, includingPropertiesForKeys: [.fileSizeKey]) {
            for f in files where !f.lastPathComponent.hasSuffix(".part") {
                cSize += Int64((try? f.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
            }
        }
        streamCacheBytes = cSize
    }

    public func isDownloaded(_ trackId: String) -> Bool {
        downloadedIds.contains(trackId)
    }

    /// 优先返回离线下载文件，其次返回流缓存文件。
    public func localFileURL(for track: Track) -> URL? {
        if let f = existingFile(in: downloadsDir, trackId: track.id) {
            return f
        }
        if let f = existingFile(in: cacheDir, trackId: track.id) {
            try? FileManager.default.setAttributes([.modificationDate: Date()], ofItemAtPath: f.path)
            return f
        }
        return nil
    }

    private func existingFile(in dir: URL, trackId: String) -> URL? {
        guard let files = try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil) else {
            return nil
        }
        return files.first {
            !$0.lastPathComponent.hasSuffix(".part") && $0.deletingPathExtension().lastPathComponent == trackId
        }
    }

    private func fileExtension(for track: Track) -> String {
        let ext = track.container.lowercased().trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        if !ext.isEmpty { return ext }
        let codec = track.codec.lowercased().trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        return codec.isEmpty ? "audio" : codec
    }

    /// 边听边存：后台缓存原始音频，不阻塞当前播放。
    public func cacheInBackgroundIfNeeded(track: Track) {
        guard settings.cacheSizeMb > 0,
              localFileURL(for: track) == nil,
              !cachingIds.contains(track.id),
              let url = client.streamURL(trackId: track.id, maxBitrate: nil) else { return }

        cachingIds.insert(track.id)
        let ext = fileExtension(for: track)
        let dest = cacheDir.appendingPathComponent("\(track.id).\(ext)")
        let part = cacheDir.appendingPathComponent("\(track.id).\(ext).part")
        let maxBytes = Int64(settings.cacheSizeMb) * 1024 * 1024
        let cacheFolder = cacheDir

        Task.detached(priority: .utility) { [weak self] in
            defer {
                Task { @MainActor [weak self] in
                    self?.cachingIds.remove(track.id)
                    self?.refreshIndex()
                }
            }
            do {
                let (tempURL, resp) = try await URLSession.shared.download(from: url)
                guard let http = resp as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
                    try? FileManager.default.removeItem(at: tempURL)
                    return
                }
                try? FileManager.default.removeItem(at: part)
                try? FileManager.default.removeItem(at: dest)
                try FileManager.default.moveItem(at: tempURL, to: dest)
                Self.trimCache(in: cacheFolder, maxBytes: maxBytes)
            } catch {
                try? FileManager.default.removeItem(at: part)
            }
        }
    }

    public func download(tracks: [Track]) {
        for track in tracks {
            download(track: track)
        }
    }

    public func download(track: Track) {
        guard !downloadedIds.contains(track.id),
              activeDownloads[track.id] == nil,
              let url = client.streamURL(trackId: track.id, maxBitrate: nil) else { return }

        activeDownloads[track.id] = 0.05
        let ext = fileExtension(for: track)
        let dest = downloadsDir.appendingPathComponent("\(track.id).\(ext)")

        Task.detached(priority: .userInitiated) { [weak self] in
            do {
                let (tempURL, resp) = try await URLSession.shared.download(from: url)
                guard let http = resp as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
                    try? FileManager.default.removeItem(at: tempURL)
                    await MainActor.run { _ = self?.activeDownloads.removeValue(forKey: track.id) }
                    return
                }
                try? FileManager.default.removeItem(at: dest)
                try FileManager.default.moveItem(at: tempURL, to: dest)
                await MainActor.run {
                    self?.activeDownloads.removeValue(forKey: track.id)
                    self?.refreshIndex()
                }
            } catch {
                await MainActor.run {
                    _ = self?.activeDownloads.removeValue(forKey: track.id)
                }
            }
        }
    }

    public func removeDownload(trackId: String) {
        if let file = existingFile(in: downloadsDir, trackId: trackId) {
            try? FileManager.default.removeItem(at: file)
        }
        refreshIndex()
    }

    public func clearStreamCache() {
        let fm = FileManager.default
        if let files = try? fm.contentsOfDirectory(at: cacheDir, includingPropertiesForKeys: nil) {
            for f in files { try? fm.removeItem(at: f) }
        }
        refreshIndex()
    }

    public func clearAllDownloads() {
        let fm = FileManager.default
        if let files = try? fm.contentsOfDirectory(at: downloadsDir, includingPropertiesForKeys: nil) {
            for f in files { try? fm.removeItem(at: f) }
        }
        refreshIndex()
    }

    private nonisolated static func trimCache(in dir: URL, maxBytes: Int64) {
        let fm = FileManager.default
        guard let files = try? fm.contentsOfDirectory(
            at: dir,
            includingPropertiesForKeys: [.fileSizeKey, .contentModificationDateKey]
        ) else { return }

        struct Entry {
            let url: URL
            let size: Int64
            let date: Date
        }

        var entries: [Entry] = []
        var total: Int64 = 0
        for f in files where !f.lastPathComponent.hasSuffix(".part") {
            let vals = try? f.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey])
            let sz = Int64(vals?.fileSize ?? 0)
            let dt = vals?.contentModificationDate ?? .distantPast
            entries.append(Entry(url: f, size: sz, date: dt))
            total += sz
        }
        guard total > maxBytes else { return }
        entries.sort { $0.date < $1.date }
        for e in entries {
            if total <= maxBytes { break }
            try? fm.removeItem(at: e.url)
            total -= e.size
        }
    }
}
