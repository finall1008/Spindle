import AppKit
import CryptoKit
import Foundation
import Testing
@testable import SpindleCore

// MARK: - Test Helpers

private func makeTempDir(prefix: String = "spindle-test") throws -> URL {
    let url = FileManager.default.temporaryDirectory
        .appendingPathComponent("\(prefix)-\(UUID().uuidString)", isDirectory: true)
    try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
    return url
}

private func makeSamplePNGData(color: NSColor, size: Int = 16) -> Data {
    let rep = NSBitmapImageRep(
        bitmapDataPlanes: nil,
        pixelsWide: size,
        pixelsHigh: size,
        bitsPerSample: 8,
        samplesPerPixel: 4,
        hasAlpha: true,
        isPlanar: false,
        colorSpaceName: .calibratedRGB,
        bytesPerRow: 0,
        bitsPerPixel: 0
    )!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    color.setFill()
    NSRect(x: 0, y: 0, width: size, height: size).fill()
    NSGraphicsContext.restoreGraphicsState()
    return rep.representation(using: .png, properties: [:])!
}

@MainActor
private func waitUntil(
    timeoutSeconds: TimeInterval = 5.0,
    pollIntervalMs: UInt64 = 15,
    condition: @MainActor () -> Bool
) async -> Bool {
    let deadline = Date().addingTimeInterval(timeoutSeconds)
    while Date() < deadline {
        if condition() { return true }
        try? await Task.sleep(nanoseconds: pollIntervalMs * 1_000_000)
    }
    return condition()
}

// MARK: - Mock URLProtocol for Deterministic Download & Artwork Tests

private final class MockDownloadController: @unchecked Sendable {
    struct Behavior: Sendable {
        var statusCode: Int = 200
        var chunks: [Data] = [Data(repeating: 0xAB, count: 4096)]
        var chunkDelayMs: UInt64 = 0
        var holdBeforeFinish: Bool = false
    }

    private let lock = NSLock()
    private var behaviors: [String: Behavior] = [:]
    private var defaultBehavior = Behavior()
    private var activeCount: Int = 0
    private var peakActiveCount: Int = 0
    private var startedPaths: [String] = []
    private var cancelledPaths: [String] = []
    private var heldContinuations: [String: CheckedContinuation<Void, Never>] = [:]

    func setDefault(_ behavior: Behavior) {
        lock.withLock { defaultBehavior = behavior }
    }

    func setBehavior(forPathContaining needle: String, _ behavior: Behavior) {
        lock.withLock { behaviors[needle] = behavior }
    }

    func behavior(for url: URL) -> Behavior {
        let path = url.absoluteString
        return lock.withLock {
            for (needle, b) in behaviors where path.contains(needle) {
                return b
            }
            return defaultBehavior
        }
    }

    func recordStart(_ path: String) {
        lock.withLock {
            activeCount += 1
            peakActiveCount = max(peakActiveCount, activeCount)
            startedPaths.append(path)
        }
    }

    func recordEnd() {
        lock.withLock {
            activeCount = max(0, activeCount - 1)
        }
    }

    func recordCancel(_ path: String) {
        let cont: CheckedContinuation<Void, Never>? = lock.withLock {
            cancelledPaths.append(path)
            return heldContinuations.removeValue(forKey: path)
        }
        cont?.resume()
    }

    func waitHold(path: String) async {
        await withCheckedContinuation { cont in
            lock.withLock {
                heldContinuations[path] = cont
            }
        }
    }

    func releaseHold(pathContaining needle: String) {
        let toResume: [CheckedContinuation<Void, Never>] = lock.withLock {
            var out: [CheckedContinuation<Void, Never>] = []
            for key in Array(heldContinuations.keys) where key.contains(needle) {
                if let c = heldContinuations.removeValue(forKey: key) {
                    out.append(c)
                }
            }
            return out
        }
        for c in toResume { c.resume() }
    }

    var peakConcurrency: Int { lock.withLock { peakActiveCount } }
    var currentConcurrency: Int { lock.withLock { activeCount } }
    var started: [String] { lock.withLock { startedPaths } }
    var cancelled: [String] { lock.withLock { cancelledPaths } }
}

private final class MockRegistry: @unchecked Sendable {
    static let shared = MockRegistry()
    private let lock = NSLock()
    private var controllers: [String: MockDownloadController] = [:]

    func register(_ controller: MockDownloadController, host: String) {
        lock.withLock { controllers[host] = controller }
    }

    func unregister(host: String) {
        lock.withLock { _ = controllers.removeValue(forKey: host) }
    }

    func controller(for host: String) -> MockDownloadController? {
        lock.withLock { controllers[host] }
    }
}

private struct WeakProtocolBox: @unchecked Sendable {
    weak var value: MockURLProtocol?
}

private final class MockURLProtocol: URLProtocol, @unchecked Sendable {
    private let stateLock = NSLock()
    private var isStopped = false
    private var workTask: Task<Void, Never>?

    override class func canInit(with request: URLRequest) -> Bool {
        guard let host = request.url?.host else { return false }
        return MockRegistry.shared.controller(for: host) != nil
    }

    override class func canonicalRequest(for request: URLRequest) -> URLRequest {
        request
    }

    override func startLoading() {
        guard let url = request.url,
              let host = url.host,
              let controller = MockRegistry.shared.controller(for: host) else {
            client?.urlProtocol(self, didFailWithError: URLError(.badURL))
            return
        }

        let behavior = controller.behavior(for: url)
        let pathKey = url.absoluteString
        controller.recordStart(pathKey)

        let box = WeakProtocolBox(value: self)
        let task = Task {
            defer { controller.recordEnd() }
            guard let proto = box.value else { return }

            let totalBytes = behavior.chunks.reduce(0) { $0 + $1.count }
            let headers = ["Content-Length": "\(totalBytes)"]
            let response = HTTPURLResponse(
                url: url,
                statusCode: behavior.statusCode,
                httpVersion: "HTTP/1.1",
                headerFields: headers
            )!

            if proto.stopped { return }
            proto.client?.urlProtocol(proto, didReceive: response, cacheStoragePolicy: .notAllowed)

            for chunk in behavior.chunks {
                if proto.stopped { return }
                if behavior.chunkDelayMs > 0 {
                    try? await Task.sleep(nanoseconds: behavior.chunkDelayMs * 1_000_000)
                }
                if proto.stopped { return }
                proto.client?.urlProtocol(proto, didLoad: chunk)
            }

            if behavior.holdBeforeFinish && !proto.stopped {
                await controller.waitHold(path: pathKey)
            }

            if proto.stopped { return }
            proto.client?.urlProtocolDidFinishLoading(proto)
        }
        stateLock.withLock { workTask = task }
    }

    override func stopLoading() {
        let task: Task<Void, Never>? = stateLock.withLock {
            isStopped = true
            return workTask
        }
        task?.cancel()
        if let url = request.url, let host = url.host, let controller = MockRegistry.shared.controller(for: host) {
            controller.recordCancel(url.absoluteString)
        }
    }

    private var stopped: Bool {
        stateLock.withLock { isStopped }
    }
}

private func makeMockSessionConfig(host: String, controller: MockDownloadController) -> URLSessionConfiguration {
    MockRegistry.shared.register(controller, host: host)
    let cfg = URLSessionConfiguration.ephemeral
    cfg.protocolClasses = [MockURLProtocol.self]
    return cfg
}

// MARK: - Tests

@Suite("离线下载、磁盘缓存、歌词缓存与多词搜索测试")
struct DownloadAndCacheTests {

    @Test("downloads.json 持久化、重启恢复与 resumeDownloads 续传")
    @MainActor
    func downloadsPersistenceAndResume() async throws {
        let dir = try makeTempDir(prefix: "dl-persist")
        defer { try? FileManager.default.removeItem(at: dir) }

        let host = "dl-persist-\(UUID().uuidString.lowercased()).test"
        let controller = MockDownloadController()
        let chunk = Data(repeating: 0x33, count: 8192)
        controller.setDefault(.init(statusCode: 200, chunks: [chunk, chunk], chunkDelayMs: 10))
        let cfg = makeMockSessionConfig(host: host, controller: controller)
        defer { MockRegistry.shared.unregister(host: host) }

        let settings = SettingsStore(appSupportDir: dir)
        let client = EmbyClient(deviceId: "test-device")
        // 初始未登录：入队后保持 queued 并落盘 downloads.json
        let manager1 = AudioCacheManager(directory: dir, client: client, settings: settings, sessionConfiguration: cfg)

        // 预先在 downloads 目录放一个已下载文件
        let preDownloaded = manager1.downloadsDirectory.appendingPathComponent("t0.flac")
        try Data(repeating: 0x11, count: 1024).write(to: preDownloaded)
        manager1.refreshIndex()
        #expect(manager1.isDownloaded("t0"))
        #expect(manager1.downloadStates["t0"] == .done)

        let t1 = Track(id: "t1", name: "Track 1", container: "flac")
        let t2 = Track(id: "t2", name: "Track 2", container: "mp3")
        manager1.download(tracks: [t1, t2])

        #expect(manager1.downloadStates["t1"] == .queued)
        #expect(manager1.downloadStates["t2"] == .queued)
        #expect(manager1.activeDownloads["t1"] == 0.0)
        #expect(manager1.activeDownloads["t2"] == 0.0)

        let indexURL = dir.appendingPathComponent("downloads.json")
        #expect(FileManager.default.fileExists(atPath: indexURL.path))

        // 模拟应用重启：新建 AudioCacheManager 实例，检查 done 与 queued 恢复
        let manager2 = AudioCacheManager(directory: dir, client: client, settings: settings, sessionConfiguration: cfg)
        #expect(manager2.downloadStates["t0"] == .done)
        #expect(manager2.isDownloaded("t0"))
        #expect(manager2.downloadStates["t1"] == .queued)
        #expect(manager2.downloadStates["t2"] == .queued)
        #expect(manager2.activeDownloads["t1"] == 0.0)
        #expect(manager2.activeDownloads["t2"] == 0.0)

        // 登录并调用 resumeDownloads() 续传
        client.session = ServerSession(baseUrl: "https://\(host)/emby", userId: "u1", userName: "u", token: "tok")
        manager2.resumeDownloads()

        let finished = await waitUntil(timeoutSeconds: 5.0) {
            manager2.downloadStates["t1"] == .done && manager2.downloadStates["t2"] == .done
        }
        #expect(finished)
        #expect(manager2.isDownloaded("t1"))
        #expect(manager2.isDownloaded("t2"))
        #expect(manager2.activeDownloads.isEmpty)
        #expect(manager2.localFileURL(for: t1)?.lastPathComponent == "t1.flac")
        #expect(manager2.localFileURL(for: t2)?.lastPathComponent == "t2.mp3")
        #expect(manager2.downloadBytes == Int64(1024 + chunk.count * 4))

        // 验证 downloads.json 已更新为 done 且 queued 清空
        let data = try Data(contentsOf: indexURL)
        let json = try JSONSerialization.jsonObject(with: data) as? [String: Any]
        let doneArr = Set((json?["done"] as? [String]) ?? [])
        let queuedArr = (json?["queued"] as? [[String: Any]]) ?? []
        #expect(doneArr == Set(["t0", "t1", "t2"]))
        #expect(queuedArr.isEmpty)

        // 验证纯字符串 queued 格式也能兼容恢复
        let legacyJSON = #"{"done":["t0"],"queued":["t_plain"]}"#
        try legacyJSON.data(using: .utf8)!.write(to: indexURL)
        client.session = nil
        let manager3 = AudioCacheManager(directory: dir, client: client, settings: settings, sessionConfiguration: cfg)
        #expect(manager3.downloadStates["t_plain"] == .queued)
        #expect(manager3.activeDownloads["t_plain"] == 0.0)
    }

    @Test("受控并发上限为 2 且产生真实进度回调")
    @MainActor
    func controlledConcurrencyAndProgress() async throws {
        let dir = try makeTempDir(prefix: "dl-conc")
        defer { try? FileManager.default.removeItem(at: dir) }

        let host = "dl-conc-\(UUID().uuidString.lowercased()).test"
        let controller = MockDownloadController()
        let chunk = Data(repeating: 0x55, count: 4096)
        controller.setDefault(.init(
            statusCode: 200,
            chunks: Array(repeating: chunk, count: 6),
            chunkDelayMs: 25
        ))
        let cfg = makeMockSessionConfig(host: host, controller: controller)
        defer { MockRegistry.shared.unregister(host: host) }

        let settings = SettingsStore(appSupportDir: dir)
        let client = EmbyClient(deviceId: "test-device")
        client.session = ServerSession(baseUrl: "https://\(host)/emby", userId: "u1", userName: "u", token: "tok")
        let manager = AudioCacheManager(directory: dir, client: client, settings: settings, sessionConfiguration: cfg)

        let tracks = (1...5).map { Track(id: "c\($0)", name: "Track \($0)", container: "flac") }
        manager.download(tracks: tracks)

        // 立即检查队列状态：最多 2 个 running，其余 queued
        let runningNow = tracks.filter {
            if case .running = manager.downloadStates[$0.id] { return true }
            return false
        }.count
        let queuedNow = tracks.filter { manager.downloadStates[$0.id] == .queued }.count
        #expect(runningNow == 2)
        #expect(queuedNow == 3)

        var sawIntermediateProgress = false
        let allDone = await waitUntil(timeoutSeconds: 8.0, pollIntervalMs: 10) {
            for t in tracks {
                if case .running(let p) = manager.downloadStates[t.id], p > 0.0, p < 1.0 {
                    sawIntermediateProgress = true
                }
            }
            return tracks.allSatisfy { manager.downloadStates[$0.id] == .done }
        }

        #expect(allDone)
        #expect(controller.peakConcurrency <= 2)
        #expect(sawIntermediateProgress)
    }

    @Test("取消下载、失败重试与批量删除")
    @MainActor
    func cancelRetryAndBatchRemove() async throws {
        let dir = try makeTempDir(prefix: "dl-cancel")
        defer { try? FileManager.default.removeItem(at: dir) }

        let host = "dl-cancel-\(UUID().uuidString.lowercased()).test"
        let controller = MockDownloadController()
        let chunk = Data(repeating: 0x77, count: 4096)
        controller.setBehavior(forPathContaining: "/Audio/run1/", .init(statusCode: 200, chunks: [chunk], chunkDelayMs: 5, holdBeforeFinish: true))
        controller.setBehavior(forPathContaining: "/Audio/run2/", .init(statusCode: 200, chunks: [chunk], chunkDelayMs: 5, holdBeforeFinish: true))
        controller.setBehavior(forPathContaining: "/Audio/fail1/", .init(statusCode: 500, chunks: [Data("err".utf8)]))
        controller.setBehavior(forPathContaining: "/Audio/ok1/", .init(statusCode: 200, chunks: [chunk]))
        let cfg = makeMockSessionConfig(host: host, controller: controller)
        defer { MockRegistry.shared.unregister(host: host) }

        let settings = SettingsStore(appSupportDir: dir)
        let client = EmbyClient(deviceId: "test-device")
        client.session = ServerSession(baseUrl: "https://\(host)/emby", userId: "u1", userName: "u", token: "tok")
        let manager = AudioCacheManager(directory: dir, client: client, settings: settings, sessionConfiguration: cfg)

        let run1 = Track(id: "run1", name: "Run 1", container: "flac")
        let run2 = Track(id: "run2", name: "Run 2", container: "flac")
        let queued1 = Track(id: "queued1", name: "Queued 1", container: "mp3")
        let ok1 = Track(id: "ok1", name: "OK 1", container: "flac")
        let fail1 = Track(id: "fail1", name: "Fail 1", container: "flac")

        // 先放一个残留 .part 文件验证取消会顺带清理
        let residualPart = manager.downloadsDirectory.appendingPathComponent("run1.flac.part")
        try Data([1, 2, 3]).write(to: residualPart)

        manager.download(tracks: [run1, run2, queued1, ok1, fail1])

        // 取消排队中的 queued1
        #expect(manager.downloadStates["queued1"] == .queued)
        manager.cancelDownload(trackId: "queued1")
        #expect(manager.downloadStates["queued1"] == nil)
        #expect(manager.activeDownloads["queued1"] == nil)

        // 取消正在下载中的 run1，应释放并发槽位让 ok1 自动开始并完成
        manager.cancelDownload(trackId: "run1")
        #expect(manager.downloadStates["run1"] == nil)
        #expect(manager.activeDownloads["run1"] == nil)
        #expect(!FileManager.default.fileExists(atPath: residualPart.path))

        let okAndFailSettled = await waitUntil(timeoutSeconds: 5.0) {
            if manager.downloadStates["ok1"] != .done { return false }
            if case .failed = manager.downloadStates["fail1"] { return true }
            return false
        }
        #expect(okAndFailSettled)
        #expect(manager.isDownloaded("ok1"))
        #expect(!manager.isDownloaded("fail1"))
        #expect(manager.activeDownloads["fail1"] == nil)

        // 重试 fail1：服务端恢复 200 后 retryDownload 应成功
        controller.setBehavior(forPathContaining: "/Audio/fail1/", .init(statusCode: 200, chunks: [chunk]))
        manager.retryDownload(track: fail1)

        let retriedDone = await waitUntil(timeoutSeconds: 5.0) {
            manager.downloadStates["fail1"] == .done
        }
        #expect(retriedDone)
        #expect(manager.isDownloaded("fail1"))

        // 批量删除：同时移除正在下载的 run2 与已下载的 ok1、fail1
        manager.removeDownloads(trackIds: ["run2", "ok1", "fail1"])
        #expect(manager.downloadStates.isEmpty)
        #expect(manager.downloadedIds.isEmpty)
        #expect(manager.activeDownloads.isEmpty)
        #expect(manager.downloadBytes == 0)
        #expect(manager.localFileURL(for: ok1) == nil)
        #expect(manager.localFileURL(for: fail1) == nil)
    }

    @Test("trimStreamCacheNow 按 LRU 裁剪并在 cacheSizeMb == 0 时清空")
    @MainActor
    func trimStreamCacheNowLRUAndZero() throws {
        let dir = try makeTempDir(prefix: "stream-trim")
        defer { try? FileManager.default.removeItem(at: dir) }

        let settings = SettingsStore(appSupportDir: dir)
        let client = EmbyClient(deviceId: "test-device")
        let manager = AudioCacheManager(directory: dir, client: client, settings: settings)

        let streamDir = manager.streamCacheDirectory
        #expect(streamDir.lastPathComponent == "stream-cache")
        #expect(manager.downloadsDirectory.lastPathComponent == "downloads")

        let fOld = streamDir.appendingPathComponent("old.flac")
        let fMid = streamDir.appendingPathComponent("mid.flac")
        let fNew = streamDir.appendingPathComponent("new.flac")

        // 每个文件 600 KiB，总计 ~1.76 MiB
        let payload = Data(repeating: 0x22, count: 600 * 1024)
        try payload.write(to: fOld)
        try payload.write(to: fMid)
        try payload.write(to: fNew)

        let now = Date()
        try FileManager.default.setAttributes([.modificationDate: now.addingTimeInterval(-300)], ofItemAtPath: fOld.path)
        try FileManager.default.setAttributes([.modificationDate: now.addingTimeInterval(-200)], ofItemAtPath: fMid.path)
        try FileManager.default.setAttributes([.modificationDate: now.addingTimeInterval(-100)], ofItemAtPath: fNew.path)

        manager.refreshIndex()
        #expect(manager.streamCacheBytes == Int64(3 * 600 * 1024))

        // 上限设为 1 MB（1024 KiB）：只能保留最新的 1 个文件（600 KiB）
        settings.cacheSizeMb = 1
        manager.trimStreamCacheNow()
        #expect(!FileManager.default.fileExists(atPath: fOld.path))
        #expect(!FileManager.default.fileExists(atPath: fMid.path))
        #expect(FileManager.default.fileExists(atPath: fNew.path))
        #expect(manager.streamCacheBytes == Int64(600 * 1024))

        // 上限设为 0：清空 stream-cache
        settings.cacheSizeMb = 0
        manager.trimStreamCacheNow()
        #expect(!FileManager.default.fileExists(atPath: fNew.path))
        #expect(manager.streamCacheBytes == 0)
    }

    @Test("ArtworkLoader 默认 300MB 上限、磁盘命中刷新 LRU 与 trimDiskCache 淘汰")
    @MainActor
    func artworkDiskCacheLRUTrim() async throws {
        let dir = try makeTempDir(prefix: "art-lru")
        defer { try? FileManager.default.removeItem(at: dir) }

        let defaultLoader = ArtworkLoader(directory: dir)
        #expect(ArtworkLoader.defaultMaxDiskCacheBytes == 300 * 1024 * 1024)
        #expect(defaultLoader.maxDiskCacheBytes == 300 * 1024 * 1024)

        let urlA = URL(string: "https://artwork.test/a.png")!
        let urlB = URL(string: "https://artwork.test/b.png")!
        let urlC = URL(string: "https://artwork.test/c.png")!

        func diskPath(for url: URL) -> URL {
            let digest = SHA256.hash(data: Data(url.absoluteString.utf8))
            let hex = digest.map { String(format: "%02x", $0) }.joined()
            return defaultLoader.diskCacheDirectory.appendingPathComponent("\(hex).img")
        }

        let pngA = makeSamplePNGData(color: .systemRed, size: 32)
        let pngB = makeSamplePNGData(color: .systemGreen, size: 32)
        let pngC = makeSamplePNGData(color: .systemBlue, size: 32)

        let fileA = diskPath(for: urlA)
        let fileB = diskPath(for: urlB)
        let fileC = diskPath(for: urlC)

        try pngA.write(to: fileA)
        try pngB.write(to: fileB)
        try pngC.write(to: fileC)

        let now = Date()
        // A 最旧，B 次旧，C 最新
        try FileManager.default.setAttributes([.modificationDate: now.addingTimeInterval(-600)], ofItemAtPath: fileA.path)
        try FileManager.default.setAttributes([.modificationDate: now.addingTimeInterval(-300)], ofItemAtPath: fileB.path)
        try FileManager.default.setAttributes([.modificationDate: now.addingTimeInterval(-60)], ofItemAtPath: fileC.path)

        // 磁盘命中读取 A，应刷新 A 的 modificationDate，使 B 成为最旧
        let hitA = await defaultLoader.image(for: urlA)
        #expect(hitA != nil)

        let modA = (try fileA.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast
        let modB = (try fileB.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast
        #expect(modA > modB)

        // 将上限设置为恰好容下 A 和 C（放不下 A + B + C）
        let keepTwoLimit = Int64(pngA.count + pngC.count)
        defaultLoader.trimDiskCache(maxBytes: keepTwoLimit)

        #expect(FileManager.default.fileExists(atPath: fileA.path))
        #expect(!FileManager.default.fileExists(atPath: fileB.path))
        #expect(FileManager.default.fileExists(atPath: fileC.path))

        // 上限 0 清空磁盘缓存
        defaultLoader.trimDiskCache(maxBytes: 0)
        #expect(!FileManager.default.fileExists(atPath: fileA.path))
        #expect(!FileManager.default.fileExists(atPath: fileC.path))

        // 验证写入新封面超限时自动触发后台 LRU 裁剪
        let host = "art-autotrim-\(UUID().uuidString.lowercased()).test"
        let controller = MockDownloadController()
        let imgData = makeSamplePNGData(color: .systemOrange, size: 64)
        controller.setDefault(.init(statusCode: 200, chunks: [imgData]))
        let cfg = makeMockSessionConfig(host: host, controller: controller)
        defer { MockRegistry.shared.unregister(host: host) }

        let smallDir = try makeTempDir(prefix: "art-small")
        defer { try? FileManager.default.removeItem(at: smallDir) }
        let smallLimit = Int64(imgData.count * 2)
        let smallLoader = ArtworkLoader(
            directory: smallDir,
            maxDiskCacheBytes: smallLimit,
            session: URLSession(configuration: cfg)
        )
        for i in 1...4 {
            let u = URL(string: "https://\(host)/cover-\(i).png")!
            let loaded = await smallLoader.image(for: u)
            #expect(loaded != nil)
            try? await Task.sleep(nanoseconds: 20_000_000)
        }
        let trimmedOnDisk = await waitUntil(timeoutSeconds: 3.0) {
            let files = (try? FileManager.default.contentsOfDirectory(
                at: smallLoader.diskCacheDirectory,
                includingPropertiesForKeys: [.fileSizeKey]
            )) ?? []
            let total = files.reduce(Int64(0)) { acc, f in
                acc + Int64((try? f.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
            }
            return total <= smallLimit && !files.isEmpty
        }
        #expect(trimmedOnDisk)
    }

    @Test("LibraryRepository 歌词 LRU 缓存命中、32 首容量淘汰与 clear 清空")
    @MainActor
    func lyricsLRUCacheEvictionAndClear() async throws {
        let dir = try makeTempDir(prefix: "lyrics-lru")
        defer { try? FileManager.default.removeItem(at: dir) }

        final class FetchCounter: @unchecked Sendable {
            private let lock = NSLock()
            private var counts: [String: Int] = [:]
            func increment(_ id: String) { lock.withLock { counts[id, default: 0] += 1 } }
            func count(_ id: String) -> Int { lock.withLock { counts[id, default: 0] } }
            var total: Int { lock.withLock { counts.values.reduce(0, +) } }
        }

        let counter = FetchCounter()
        let client = EmbyClient(deviceId: "test-device")
        let repo = LibraryRepository(directory: dir, client: client) { track in
            counter.increment(track.id)
            return [LyricLine(id: 0, timeMs: 1000, text: "Lyrics for \(track.id)")]
        }

        // 无 lyricsStreamIndex 时直接返回 nil 且不请求
        let noLyrics = Track(id: "none", name: "Instrumental", lyricsStreamIndex: nil)
        #expect(await repo.lyrics(for: noLyrics) == nil)
        #expect(counter.total == 0)

        let tracks = (1...33).map { i in
            Track(id: "tr\(i)", name: "Song \(i)", lyricsStreamIndex: 0)
        }

        // 填充 1...32
        for i in 0..<32 {
            let lines = await repo.lyrics(for: tracks[i])
            #expect(lines?.first?.text == "Lyrics for tr\(i + 1)")
        }
        #expect(repo.cachedLyricsCount == 32)
        #expect(counter.total == 32)

        // 再次读取 tr1：命中缓存并刷新为 MRU（此时 tr2 成为最旧 LRU）
        let cached1 = await repo.lyrics(for: tracks[0])
        #expect(cached1?.first?.text == "Lyrics for tr1")
        #expect(counter.count("tr1") == 1)
        #expect(counter.total == 32)

        // 读取第 33 首：触发淘汰最旧的 tr2，保留 tr1
        let lines33 = await repo.lyrics(for: tracks[32])
        #expect(lines33?.first?.text == "Lyrics for tr33")
        #expect(repo.cachedLyricsCount == 32)
        #expect(counter.total == 33)

        // tr1 仍在缓存中（无新增请求）
        _ = await repo.lyrics(for: tracks[0])
        #expect(counter.count("tr1") == 1)

        // tr2 已被淘汰（再次读取需要重新拉取）
        _ = await repo.lyrics(for: tracks[1])
        #expect(counter.count("tr2") == 2)

        // clear() 清空歌词缓存
        repo.clear()
        #expect(repo.cachedLyricsCount == 0)
        _ = await repo.lyrics(for: tracks[0])
        #expect(counter.count("tr1") == 2)
    }

    @Test("多词分词搜索 AND 匹配与前缀优先排序")
    func multiWordSearchAndPrefixRanking() {
        let tracks = [
            Track(
                id: "t1",
                name: "Symbol I",
                album: "Completeness",
                artists: ["Ave Mujica"],
                albumArtist: "Ave Mujica",
                path: "/music/ave_mujica/symbol_1.flac"
            ),
            Track(
                id: "t2",
                name: "Ave Maria",
                album: "Live Collection",
                artists: ["Ave Mujica"],
                albumArtist: "Ave Mujica",
                path: "/music/ave_mujica/ave_maria.flac"
            ),
            Track(
                id: "t3",
                name: "Ave Mujica",
                album: "Alea jacta est",
                artists: ["Ave Mujica"],
                albumArtist: "Ave Mujica",
                path: "/music/ave_mujica/ave_mujica.flac"
            ),
            Track(
                id: "t4",
                name: "Ave Alpha",
                album: "Alea jacta est",
                artists: ["Ave Mujica"],
                albumArtist: "Ave Mujica",
                path: "/music/ave_mujica/ave_alpha.flac"
            ),
            Track(
                id: "t5",
                name: "Hidden Gem",
                album: "Other",
                artists: ["Someone"],
                path: "/archive/flac/ave_secret_mujica.flac"
            ),
            Track(
                id: "t6",
                name: "Ave Only",
                album: "Solo",
                artists: ["Soloist"],
                path: "/music/solo/ave_only.mp3"
            ),
        ]

        let albums = [
            Album(id: "al1", name: "Alea jacta est", albumArtist: "Ave Mujica"),
            Album(id: "al2", name: "Completeness", albumArtist: "Ave Mujica"),
            Album(id: "al3", name: "MyGO Live", albumArtist: "MyGO!!!!!"),
        ]

        let artists = [
            Artist(id: "ar1", name: "Ave Mujica", albumCount: 2, trackCount: 4),
            Artist(id: "ar2", name: "Ave Maria Ensemble", albumCount: 0, trackCount: 0),
            Artist(id: "ar3", name: "MyGO!!!!!", albumCount: 1, trackCount: 1),
        ]

        let playlists = [
            Playlist(id: "p1", name: "Ave Mujica 精选"),
            Playlist(id: "p2", name: "深夜 Live 合集"),
            Playlist(id: "p3", name: "Ave 精选"),
        ]

        let snapshot = LibrarySnapshot(
            tracks: Dictionary(uniqueKeysWithValues: tracks.map { ($0.id, $0) }),
            albums: Dictionary(uniqueKeysWithValues: albums.map { ($0.id, $0) }),
            artists: Dictionary(uniqueKeysWithValues: artists.map { ($0.id, $0) }),
            playlists: playlists
        )

        // 空查询返回空数组
        #expect(snapshot.searchTracks(query: "   \t\n ").isEmpty)
        #expect(snapshot.searchAlbums(query: "").isEmpty)
        #expect(snapshot.searchArtists(query: "  ").isEmpty)
        #expect(snapshot.searchPlaylists(query: "").isEmpty)

        // 多词 AND + 路径匹配 + 前缀优先排序：
        // "ave mujica" 命中 t1, t2, t3, t4, t5（t6 缺 mujica 被过滤）
        // 排序：
        // 1) 完整 query 前缀命中：t3 ("Ave Mujica")
        // 2) 首个关键词前缀命中且按 TextOrder：t4 ("Ave Alpha") < t2 ("Ave Maria")
        // 3) 非前缀命中且按 TextOrder：t5 ("Hidden Gem") < t1 ("Symbol I")
        let resTracks = snapshot.searchTracks(query: "  AVE   mujica ")
        #expect(resTracks.map(\.id) == ["t3", "t4", "t2", "t5", "t1"])

        // limit 生效
        #expect(snapshot.searchTracks(query: "ave mujica", limit: 2).map(\.id) == ["t3", "t4"])

        // 跨字段多词匹配（曲名 + 路径扩展名）
        #expect(snapshot.searchTracks(query: "hidden flac").map(\.id) == ["t5"])

        // 专辑多词 AND（匹配 name + albumArtist）
        #expect(snapshot.searchAlbums(query: "alea mujica").map(\.id) == ["al1"])
        #expect(snapshot.searchAlbums(query: "ave mujica", limit: 1).count == 1)

        // 艺术家多词 AND
        #expect(snapshot.searchArtists(query: "ave mujica").map(\.id) == ["ar1"])
        #expect(snapshot.searchArtists(query: "ave", limit: 10).map(\.id) == ["ar2", "ar1"])

        // 歌单多词 AND（按 TextOrder 排序，zh_Hans_CN 下「Ave 精选」在「Ave Mujica 精选」前）
        #expect(snapshot.searchPlaylists(query: "ave 精选").map(\.id) == ["p3", "p1"])
        #expect(snapshot.searchPlaylists(query: "ave mujica").map(\.id) == ["p1"])
    }
}
