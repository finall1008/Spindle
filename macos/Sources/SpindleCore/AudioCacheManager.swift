import Foundation
import Observation

public enum DownloadStatus: Equatable, Sendable {
    case queued
    case running(Double)
    case done
    case failed(String)
}

private struct QueuedDownload: Codable, Equatable, Sendable {
    var trackId: String
    var ext: String

    init(trackId: String, ext: String) {
        self.trackId = trackId
        self.ext = ext
    }

    private enum CodingKeys: String, CodingKey {
        case trackId
        case ext
    }

    init(from decoder: Decoder) throws {
        if let single = try? decoder.singleValueContainer(),
           let id = try? single.decode(String.self) {
            self.trackId = id
            self.ext = "audio"
            return
        }
        let container = try decoder.container(keyedBy: CodingKeys.self)
        self.trackId = try container.decode(String.self, forKey: .trackId)
        let rawExt = (try? container.decode(String.self, forKey: .ext)) ?? ""
        self.ext = rawExt.isEmpty ? "audio" : rawExt
    }
}

private struct PersistedDownloadIndex: Codable, Equatable, Sendable {
    var done: [String] = []
    var queued: [QueuedDownload] = []
}

private enum DownloadFailure: Error, Sendable {
    case cancelled
    case failed(String)
}

private final class DownloadSessionDelegate: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    private struct TaskMeta {
        let token: UUID
        let trackId: String
        let destURL: URL
        var cancelled: Bool = false
        var movedToDest: Bool = false
        var errorMessage: String?
        var lastReportedProgress: Double = -1
        var lastReportTime: TimeInterval = 0
    }

    private let lock = NSLock()
    private var tasks: [Int: TaskMeta] = [:]
    private var onProgress: (@Sendable (UUID, String, Double) -> Void)?
    private var onComplete: (@Sendable (UUID, String, Result<URL, DownloadFailure>) -> Void)?

    func setHandlers(
        onProgress: @escaping @Sendable (UUID, String, Double) -> Void,
        onComplete: @escaping @Sendable (UUID, String, Result<URL, DownloadFailure>) -> Void
    ) {
        lock.withLock {
            self.onProgress = onProgress
            self.onComplete = onComplete
        }
    }

    func register(taskIdentifier: Int, token: UUID, trackId: String, destURL: URL) {
        lock.withLock {
            tasks[taskIdentifier] = TaskMeta(token: token, trackId: trackId, destURL: destURL)
        }
    }

    func markCancelled(taskIdentifier: Int) {
        lock.withLock {
            if var meta = tasks[taskIdentifier] {
                meta.cancelled = true
                tasks[taskIdentifier] = meta
            }
        }
    }

    func urlSession(
        _ session: URLSession,
        downloadTask: URLSessionDownloadTask,
        didWriteData bytesWritten: Int64,
        totalBytesWritten: Int64,
        totalBytesExpectedToWrite: Int64
    ) {
        guard totalBytesExpectedToWrite > 0 else { return }
        let progress = min(max(Double(totalBytesWritten) / Double(totalBytesExpectedToWrite), 0.0), 1.0)
        let now = ProcessInfo.processInfo.systemUptime

        let payload: (UUID, String, @Sendable (UUID, String, Double) -> Void)? = lock.withLock {
            guard var meta = tasks[downloadTask.taskIdentifier], !meta.cancelled else { return nil }
            let delta = abs(progress - meta.lastReportedProgress)
            let elapsed = now - meta.lastReportTime
            let shouldEmit = meta.lastReportedProgress < 0
                || delta >= 0.01
                || elapsed >= 0.1
                || progress >= 1.0
            guard shouldEmit else { return nil }
            meta.lastReportedProgress = progress
            meta.lastReportTime = now
            tasks[downloadTask.taskIdentifier] = meta
            guard let handler = onProgress else { return nil }
            return (meta.token, meta.trackId, handler)
        }

        if let (token, trackId, handler) = payload {
            handler(token, trackId, progress)
        }
    }

    func urlSession(
        _ session: URLSession,
        downloadTask: URLSessionDownloadTask,
        didFinishDownloadingTo location: URL
    ) {
        let destURL: URL? = lock.withLock {
            guard var meta = tasks[downloadTask.taskIdentifier] else { return nil }
            if meta.cancelled { return nil }
            if let http = downloadTask.response as? HTTPURLResponse, !(200..<300).contains(http.statusCode) {
                meta.errorMessage = "服务器返回 \(http.statusCode)"
                tasks[downloadTask.taskIdentifier] = meta
                return nil
            }
            return meta.destURL
        }

        guard let destURL else {
            try? FileManager.default.removeItem(at: location)
            return
        }

        let fm = FileManager.default
        var moveError: String?
        do {
            try fm.createDirectory(at: destURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            if fm.fileExists(atPath: destURL.path) {
                try fm.removeItem(at: destURL)
            }
            do {
                try fm.moveItem(at: location, to: destURL)
            } catch {
                try fm.copyItem(at: location, to: destURL)
                try? fm.removeItem(at: location)
            }
        } catch {
            moveError = error.localizedDescription
            try? fm.removeItem(at: location)
        }

        let cancelledAfterMove: Bool = lock.withLock {
            guard var meta = tasks[downloadTask.taskIdentifier] else { return true }
            if meta.cancelled {
                return true
            }
            if let moveError {
                meta.errorMessage = moveError
            } else {
                meta.movedToDest = true
            }
            tasks[downloadTask.taskIdentifier] = meta
            return false
        }

        if cancelledAfterMove {
            try? fm.removeItem(at: destURL)
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: (any Error)?) {
        let state: (TaskMeta, (@Sendable (UUID, String, Result<URL, DownloadFailure>) -> Void)?)? = lock.withLock {
            guard let meta = tasks.removeValue(forKey: task.taskIdentifier) else { return nil }
            return (meta, onComplete)
        }

        guard let (meta, handler) = state else { return }

        if meta.cancelled {
            if meta.movedToDest {
                try? FileManager.default.removeItem(at: meta.destURL)
            }
            handler?(meta.token, meta.trackId, .failure(.cancelled))
            return
        }

        if let error {
            if let urlErr = error as? URLError, urlErr.code == .cancelled {
                handler?(meta.token, meta.trackId, .failure(.cancelled))
            } else {
                handler?(meta.token, meta.trackId, .failure(.failed(error.localizedDescription)))
            }
            return
        }

        if let errorMessage = meta.errorMessage {
            handler?(meta.token, meta.trackId, .failure(.failed(errorMessage)))
            return
        }

        if meta.movedToDest {
            handler?(meta.token, meta.trackId, .success(meta.destURL))
        } else {
            handler?(meta.token, meta.trackId, .failure(.failed("下载未生成目标文件")))
        }
    }
}

@MainActor
@Observable
public final class AudioCacheManager {
    public private(set) var downloadStates: [String: DownloadStatus] = [:]
    public private(set) var downloadedIds: Set<String> = []
    public private(set) var activeDownloads: [String: Double] = [:]
    public private(set) var streamCacheBytes: Int64 = 0
    public private(set) var downloadBytes: Int64 = 0

    public var streamCacheDirectory: URL { cacheDir }
    public var downloadsDirectory: URL { downloadsDir }

    private struct RunningDownload {
        let token: UUID
        let task: URLSessionDownloadTask
        let ext: String
        let destURL: URL
    }

    private let baseDir: URL
    private let downloadsDir: URL
    private let cacheDir: URL
    private let indexFile: URL
    private let client: EmbyClient
    private let settings: SettingsStore
    private let maxConcurrentDownloads: Int
    private let sessionDelegate: DownloadSessionDelegate
    private let downloadSession: URLSession
    private let streamSession: URLSession

    private var pendingQueue: [QueuedDownload] = []
    private var runningTasks: [String: RunningDownload] = [:]
    private var runningOrder: [String] = []
    private var cachingIds: Set<String> = []

    public init(
        directory: URL,
        client: EmbyClient,
        settings: SettingsStore,
        maxConcurrentDownloads: Int = 2,
        sessionConfiguration: URLSessionConfiguration? = nil
    ) {
        self.baseDir = directory
        self.client = client
        self.settings = settings
        self.maxConcurrentDownloads = max(1, maxConcurrentDownloads)
        self.downloadsDir = directory.appendingPathComponent("downloads", isDirectory: true)
        self.cacheDir = directory.appendingPathComponent("stream-cache", isDirectory: true)
        self.indexFile = directory.appendingPathComponent("downloads.json")

        let delegate = DownloadSessionDelegate()
        self.sessionDelegate = delegate

        let dlConfig: URLSessionConfiguration
        if let sessionConfiguration {
            dlConfig = sessionConfiguration
            self.streamSession = URLSession(configuration: sessionConfiguration)
        } else {
            let cfg = URLSessionConfiguration.default
            cfg.timeoutIntervalForRequest = 60
            cfg.timeoutIntervalForResource = 3600
            dlConfig = cfg
            self.streamSession = URLSession.shared
        }
        self.downloadSession = URLSession(configuration: dlConfig, delegate: delegate, delegateQueue: nil)

        try? FileManager.default.createDirectory(at: downloadsDir, withIntermediateDirectories: true)
        try? FileManager.default.createDirectory(at: cacheDir, withIntermediateDirectories: true)

        delegate.setHandlers(
            onProgress: { [weak self] token, trackId, progress in
                Task { @MainActor [weak self] in
                    self?.handleDownloadProgress(token: token, trackId: trackId, progress: progress)
                }
            },
            onComplete: { [weak self] token, trackId, result in
                Task { @MainActor [weak self] in
                    self?.handleDownloadCompletion(token: token, trackId: trackId, result: result)
                }
            }
        )

        cleanupPartFiles(in: downloadsDir)
        cleanupPartFiles(in: cacheDir)
        restorePersistedIndex()
    }

    deinit {
        downloadSession.invalidateAndCancel()
    }

    public func refreshIndex() {
        let fm = FileManager.default
        var diskIds = Set<String>()
        var dlSize: Int64 = 0
        if let files = try? fm.contentsOfDirectory(at: downloadsDir, includingPropertiesForKeys: [.fileSizeKey]) {
            for f in files where !Self.isPartFileName(f.lastPathComponent) {
                diskIds.insert(f.deletingPathExtension().lastPathComponent)
                dlSize += Int64((try? f.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
            }
        }

        for id in diskIds where runningTasks[id] == nil {
            downloadStates[id] = .done
            pendingQueue.removeAll { $0.trackId == id }
        }
        for (id, status) in downloadStates where status == .done && !diskIds.contains(id) {
            downloadStates.removeValue(forKey: id)
        }

        downloadBytes = dlSize
        syncDerivedStates()

        var cSize: Int64 = 0
        if let files = try? fm.contentsOfDirectory(at: cacheDir, includingPropertiesForKeys: [.fileSizeKey]) {
            for f in files where !Self.isPartFileName(f.lastPathComponent) {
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
        let session = streamSession

        Task.detached(priority: .utility) { [weak self] in
            defer {
                Task { @MainActor [weak self] in
                    self?.cachingIds.remove(track.id)
                    self?.refreshIndex()
                }
            }
            do {
                let (tempURL, resp) = try await session.download(from: url)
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

    /// 登录且有会话时自动续传未完成队列。
    public func resumeDownloads() {
        guard client.session != nil else { return }
        pumpQueue()
    }

    public func download(tracks: [Track]) {
        var changed = false
        for track in tracks {
            if downloadStates[track.id] == .done { continue }
            if runningTasks[track.id] != nil { continue }
            if pendingQueue.contains(where: { $0.trackId == track.id }) { continue }

            let ext = fileExtension(for: track)
            pendingQueue.append(QueuedDownload(trackId: track.id, ext: ext))
            downloadStates[track.id] = .queued
            changed = true
        }
        guard changed else { return }
        syncDerivedStates()
        persistIndex()
        pumpQueue()
    }

    public func download(track: Track) {
        download(tracks: [track])
    }

    public func retryDownload(track: Track) {
        if case .failed = downloadStates[track.id] {
            downloadStates.removeValue(forKey: track.id)
        }
        download(track: track)
    }

    public func cancelDownload(trackId: String) {
        pendingQueue.removeAll { $0.trackId == trackId }
        if let running = runningTasks.removeValue(forKey: trackId) {
            runningOrder.removeAll { $0 == trackId }
            sessionDelegate.markCancelled(taskIdentifier: running.task.taskIdentifier)
            running.task.cancel()
            try? FileManager.default.removeItem(at: running.destURL)
        }
        removeMatchingFiles(in: downloadsDir, trackId: trackId, includeCompleted: false)
        if downloadStates[trackId] != .done {
            downloadStates.removeValue(forKey: trackId)
        }
        syncDerivedStates()
        persistIndex()
        pumpQueue()
    }

    public func removeDownload(trackId: String) {
        removeDownloads(trackIds: [trackId])
    }

    public func removeDownloads(trackIds: [String]) {
        let idSet = Set(trackIds)
        guard !idSet.isEmpty else { return }

        pendingQueue.removeAll { idSet.contains($0.trackId) }
        for id in idSet {
            if let running = runningTasks.removeValue(forKey: id) {
                runningOrder.removeAll { $0 == id }
                sessionDelegate.markCancelled(taskIdentifier: running.task.taskIdentifier)
                running.task.cancel()
            }
            removeMatchingFiles(in: downloadsDir, trackId: id, includeCompleted: true)
            downloadStates.removeValue(forKey: id)
        }
        refreshIndex()
        persistIndex()
        pumpQueue()
    }

    public func clearStreamCache() {
        let fm = FileManager.default
        if let files = try? fm.contentsOfDirectory(at: cacheDir, includingPropertiesForKeys: nil) {
            for f in files { try? fm.removeItem(at: f) }
        }
        refreshIndex()
    }

    public func trimStreamCacheNow() {
        let mb = settings.cacheSizeMb
        if mb <= 0 {
            clearStreamCache()
            return
        }
        let maxBytes = Int64(mb) * 1024 * 1024
        Self.trimCache(in: cacheDir, maxBytes: maxBytes)
        refreshIndex()
    }

    public func clearAllDownloads() {
        pendingQueue.removeAll()
        for (_, running) in runningTasks {
            sessionDelegate.markCancelled(taskIdentifier: running.task.taskIdentifier)
            running.task.cancel()
        }
        runningTasks.removeAll()
        runningOrder.removeAll()
        downloadStates.removeAll()

        let fm = FileManager.default
        if let files = try? fm.contentsOfDirectory(at: downloadsDir, includingPropertiesForKeys: nil) {
            for f in files { try? fm.removeItem(at: f) }
        }
        refreshIndex()
        persistIndex()
    }

    // MARK: - Queue & Delegate Handling

    private func pumpQueue() {
        guard client.session != nil else { return }
        while runningTasks.count < maxConcurrentDownloads, !pendingQueue.isEmpty {
            let item = pendingQueue.removeFirst()
            if downloadStates[item.trackId] == .done || runningTasks[item.trackId] != nil {
                continue
            }
            startDownload(item: item)
        }
    }

    private func startDownload(item: QueuedDownload) {
        guard let url = client.streamURL(trackId: item.trackId, maxBitrate: nil) else {
            downloadStates[item.trackId] = .failed("无法生成下载地址")
            syncDerivedStates()
            persistIndex()
            return
        }

        let ext = item.ext.isEmpty ? "audio" : item.ext
        let destURL = downloadsDir.appendingPathComponent("\(item.trackId).\(ext)")
        removeMatchingFiles(in: downloadsDir, trackId: item.trackId, includeCompleted: false)

        let task = downloadSession.downloadTask(with: url)
        let token = UUID()
        sessionDelegate.register(
            taskIdentifier: task.taskIdentifier,
            token: token,
            trackId: item.trackId,
            destURL: destURL
        )

        runningTasks[item.trackId] = RunningDownload(token: token, task: task, ext: ext, destURL: destURL)
        runningOrder.append(item.trackId)
        downloadStates[item.trackId] = .running(0.0)
        syncDerivedStates()
        persistIndex()
        task.resume()
    }

    private func handleDownloadProgress(token: UUID, trackId: String, progress: Double) {
        guard let running = runningTasks[trackId], running.token == token else { return }
        downloadStates[trackId] = .running(progress)
        activeDownloads[trackId] = progress
    }

    private func handleDownloadCompletion(token: UUID, trackId: String, result: Result<URL, DownloadFailure>) {
        guard let running = runningTasks[trackId], running.token == token else {
            if case .success(let url) = result, downloadStates[trackId] != .done {
                try? FileManager.default.removeItem(at: url)
            }
            return
        }

        runningTasks.removeValue(forKey: trackId)
        runningOrder.removeAll { $0 == trackId }

        switch result {
        case .success:
            downloadStates[trackId] = .done
            refreshIndex()
            persistIndex()
        case .failure(.cancelled):
            removeMatchingFiles(in: downloadsDir, trackId: trackId, includeCompleted: false)
            if downloadStates[trackId] != .done {
                downloadStates.removeValue(forKey: trackId)
            }
            syncDerivedStates()
            persistIndex()
        case .failure(.failed(let message)):
            removeMatchingFiles(in: downloadsDir, trackId: trackId, includeCompleted: false)
            downloadStates[trackId] = .failed(message)
            syncDerivedStates()
            persistIndex()
        }

        pumpQueue()
    }

    private func syncDerivedStates() {
        var done = Set<String>()
        var active: [String: Double] = [:]
        for (id, status) in downloadStates {
            switch status {
            case .done:
                done.insert(id)
            case .queued:
                active[id] = 0.0
            case .running(let progress):
                active[id] = progress
            case .failed:
                break
            }
        }
        downloadedIds = done
        activeDownloads = active
    }

    // MARK: - Persistence

    private func restorePersistedIndex() {
        refreshIndex()
        guard let data = try? Data(contentsOf: indexFile),
              let persisted = try? JSONDecoder().decode(PersistedDownloadIndex.self, from: data) else {
            return
        }

        var seen = Set<String>()
        for item in persisted.queued {
            guard !seen.contains(item.trackId) else { continue }
            seen.insert(item.trackId)
            if downloadStates[item.trackId] == .done { continue }
            let ext = item.ext.isEmpty ? "audio" : item.ext
            pendingQueue.append(QueuedDownload(trackId: item.trackId, ext: ext))
            downloadStates[item.trackId] = .queued
        }
        syncDerivedStates()
    }

    private func persistIndex() {
        var queuedEntries: [QueuedDownload] = []
        var seen = Set<String>()

        for id in runningOrder {
            if let running = runningTasks[id], !seen.contains(id) {
                queuedEntries.append(QueuedDownload(trackId: id, ext: running.ext))
                seen.insert(id)
            }
        }
        for item in pendingQueue where !seen.contains(item.trackId) {
            queuedEntries.append(item)
            seen.insert(item.trackId)
        }

        let doneIds = downloadStates.compactMap { $0.value == .done ? $0.key : nil }.sorted()
        let index = PersistedDownloadIndex(done: doneIds, queued: queuedEntries)
        do {
            try FileManager.default.createDirectory(at: baseDir, withIntermediateDirectories: true)
            let data = try JSONEncoder().encode(index)
            try data.write(to: indexFile, options: .atomic)
        } catch {
            // 忽略临时写入失败
        }
    }

    // MARK: - File Helpers

    private func existingFile(in dir: URL, trackId: String) -> URL? {
        guard let files = try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil) else {
            return nil
        }
        return files.first {
            !Self.isPartFileName($0.lastPathComponent) && $0.deletingPathExtension().lastPathComponent == trackId
        }
    }

    private func removeMatchingFiles(in dir: URL, trackId: String, includeCompleted: Bool) {
        let fm = FileManager.default
        guard let files = try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil) else { return }
        for f in files {
            let name = f.lastPathComponent
            let isPart = Self.isPartFileName(name)
            if !includeCompleted && !isPart { continue }
            let stem: String
            if let range = name.range(of: ".part.") {
                stem = String(name[..<range.lowerBound])
            } else if name.hasSuffix(".part") {
                stem = String(name.dropLast(5))
            } else {
                stem = name
            }
            let baseId = (stem as NSString).deletingPathExtension
            if baseId == trackId {
                try? fm.removeItem(at: f)
            }
        }
    }

    private func cleanupPartFiles(in dir: URL) {
        let fm = FileManager.default
        guard let files = try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil) else { return }
        for f in files where Self.isPartFileName(f.lastPathComponent) {
            try? fm.removeItem(at: f)
        }
    }

    public nonisolated static func isPartFileName(_ name: String) -> Bool {
        name.hasSuffix(".part") || name.contains(".part.")
    }

    private func fileExtension(for track: Track) -> String {
        let ext = track.container.lowercased().trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        if !ext.isEmpty { return ext }
        let codec = track.codec.lowercased().trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        return codec.isEmpty ? "audio" : codec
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
        for f in files where !Self.isPartFileName(f.lastPathComponent) {
            let vals = try? f.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey])
            let sz = Int64(vals?.fileSize ?? 0)
            let dt = vals?.contentModificationDate ?? .distantPast
            entries.append(Entry(url: f, size: sz, date: dt))
            total += sz
        }
        guard total > maxBytes else { return }
        entries.sort {
            if $0.date != $1.date { return $0.date < $1.date }
            return $0.url.lastPathComponent < $1.url.lastPathComponent
        }
        for e in entries {
            if total <= maxBytes { break }
            try? fm.removeItem(at: e.url)
            total -= e.size
        }
    }
}
