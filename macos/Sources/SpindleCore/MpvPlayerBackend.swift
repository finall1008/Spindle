import Darwin
import Foundation
import Libmpv

@_silgen_name("avfilter_get_by_name")
private func spindle_avfilter_get_by_name(_ name: UnsafePointer<CChar>) -> UnsafeRawPointer?

public enum MpvBackendError: LocalizedError, Sendable {
    case createFailed
    case initializeFailed(Int32)

    public var errorDescription: String? {
        switch self {
        case .createFailed:
            return "无法创建 libmpv 实例"
        case .initializeFailed(let code):
            return "libmpv 初始化失败（错误码 \(code)）"
        }
    }
}

public enum MpvEndReason: Equatable, Sendable {
    case eof
    case stop
    case quit
    case error(Int32)
    case redirect
    case unknown(Int32)
}

public enum MpvEvent: Sendable {
    case timePosition(Double)
    case duration(Double)
    case paused(Bool)
    case buffering(Bool)
    case coreIdle(Bool)
    case idleActive(Bool)
    case fileStarted(entryId: Int64)
    case fileLoaded
    case gaplessTransition(fromEntryId: Int64, toEntryId: Int64, fromToken: UInt64, toToken: UInt64)
    case trackEnded(entryId: Int64, token: UInt64, reason: MpvEndReason)
}

/// 封装 libmpv 音频播放后端：
/// - 串行 commandQueue 执行所有控制与属性下发，避免阻塞主线程；
/// - 独立 eventQueue 通过 `mpv_set_wakeup_callback` 异步排空事件；
/// - 维护当前条目与预挂下一首的 playlist_entry_id，实现原生 gapless 无缝切换。
public final class MpvPlayerBackend: @unchecked Sendable {
    private final class WakeupContext: @unchecked Sendable {
        let queue: DispatchQueue
        weak var backend: MpvPlayerBackend?
        private let lock = NSLock()
        private var scheduled = false

        init(queue: DispatchQueue, backend: MpvPlayerBackend) {
            self.queue = queue
            self.backend = backend
        }

        func trigger() {
            let shouldDispatch = lock.withLock { () -> Bool in
                if scheduled { return false }
                scheduled = true
                return true
            }
            guard shouldDispatch else { return }
            queue.async { [weak self] in
                guard let self else { return }
                self.lock.withLock { self.scheduled = false }
                self.backend?.drainEvents()
            }
        }
    }

    private enum ObservedProperty: UInt64 {
        case timePos = 1
        case duration = 2
        case pause = 3
        case pausedForCache = 4
        case coreIdle = 5
        case idleActive = 6
    }

    private let stateLock = NSLock()
    private var handle: OpaquePointer?
    private var wakeupContextPtr: UnsafeMutableRawPointer?
    private var isClosed = false

    // 播放列表条目追踪（用于识别自然无缝切换 vs 手动切歌 vs 队列结束）
    private var activeEntryId: Int64 = 0
    private var preloadedNextEntryId: Int64 = 0
    private var activeToken: UInt64 = 0
    private var preloadedNextToken: UInt64 = 0
    private var entryTokens: [Int64: UInt64] = [:]
    private var pendingSeekSeconds: Double?
    private var pendingAutoPlay: Bool = true
    private var lastEventHandler: (@Sendable (MpvEvent) -> Void)?

    private static let commandQueueKey = DispatchSpecificKey<UInt8>()
    private static let eventQueueKey = DispatchSpecificKey<UInt8>()

    private let commandQueue: DispatchQueue = {
        let q = DispatchQueue(label: "top.finall.spindle.mpv.command", qos: .userInitiated)
        q.setSpecific(key: commandQueueKey, value: 1)
        return q
    }()
    private let eventQueue: DispatchQueue = {
        let q = DispatchQueue(label: "top.finall.spindle.mpv.event", qos: .userInitiated)
        q.setSpecific(key: eventQueueKey, value: 1)
        return q
    }()

    public var onEvent: (@Sendable (MpvEvent) -> Void)? {
        get { stateLock.withLock { lastEventHandler } }
        set { stateLock.withLock { lastEventHandler = newValue } }
    }

    public var isInitialized: Bool {
        stateLock.withLock { handle != nil && !isClosed }
    }

    public init() throws {
        // libmpv 硬性要求 LC_NUMERIC 为 "C"
        setlocale(LC_NUMERIC, "C")

        guard let ctx = mpv_create() else {
            throw MpvBackendError.createFailed
        }

        // 基础纯音频配置
        Self.setOption(ctx, "vo", "null")
        Self.setOption(ctx, "vid", "no")
        Self.setOption(ctx, "ao", "coreaudio")
        Self.setOption(ctx, "gapless-audio", "yes")
        Self.setOption(ctx, "prefetch-playlist", "yes")
        Self.setOption(ctx, "cache", "yes")
        Self.setOption(ctx, "audio-client-name", "Spindle")
        Self.setOption(ctx, "audio-display", "no")
        Self.setOption(ctx, "keep-open", "no")
        Self.setOption(ctx, "terminal", "no")
        Self.setOption(ctx, "input-default-bindings", "no")
        Self.setOption(ctx, "input-vo-keyboard", "no")
        Self.setOption(ctx, "ytdl", "no")
        Self.setOption(ctx, "volume-max", "100")

        // ReplayGain 默认配置（4 dB preamp 对齐 Android -14 LUFS）
        Self.setOption(ctx, "replaygain", "no")
        Self.setOption(ctx, "replaygain-preamp", "4")
        Self.setOption(ctx, "replaygain-fallback", "0")
        Self.setOption(ctx, "replaygain-clip", "no")

        let initErr = mpv_initialize(ctx)
        if initErr < 0 {
            mpv_terminate_destroy(ctx)
            throw MpvBackendError.initializeFailed(initErr)
        }

        self.handle = ctx

        mpv_observe_property(ctx, ObservedProperty.timePos.rawValue, "time-pos", MPV_FORMAT_DOUBLE)
        mpv_observe_property(ctx, ObservedProperty.duration.rawValue, "duration", MPV_FORMAT_DOUBLE)
        mpv_observe_property(ctx, ObservedProperty.pause.rawValue, "pause", MPV_FORMAT_FLAG)
        mpv_observe_property(ctx, ObservedProperty.pausedForCache.rawValue, "paused-for-cache", MPV_FORMAT_FLAG)
        mpv_observe_property(ctx, ObservedProperty.coreIdle.rawValue, "core-idle", MPV_FORMAT_FLAG)
        mpv_observe_property(ctx, ObservedProperty.idleActive.rawValue, "idle-active", MPV_FORMAT_FLAG)

        let box = WakeupContext(queue: eventQueue, backend: self)
        let rawPtr = Unmanaged.passRetained(box).toOpaque()
        self.wakeupContextPtr = rawPtr

        mpv_set_wakeup_callback(ctx, { userdata in
            guard let userdata else { return }
            let wakeup = Unmanaged<WakeupContext>.fromOpaque(userdata).takeUnretainedValue()
            wakeup.trigger()
        }, rawPtr)

        box.trigger()
    }

    deinit {
        shutdown()
    }

    public func shutdown() {
        let shouldShutdown = stateLock.withLock { () -> Bool in
            if isClosed { return false }
            isClosed = true
            lastEventHandler = nil
            return true
        }
        guard shouldShutdown else { return }

        // 先排空在途命令（若当前已在 commandQueue 上则跳过，避免重入 sync 死锁），
        // 再在 eventQueue 上销毁 mpv 句柄，确保无并发 mpv_wait_event / 回调悬垂。
        if DispatchQueue.getSpecific(key: Self.commandQueueKey) != 1 {
            commandQueue.sync {}
        }
        let destroy: () -> Void = {
            let (h, ptr) = self.stateLock.withLock { () -> (OpaquePointer?, UnsafeMutableRawPointer?) in
                let h = self.handle
                let ptr = self.wakeupContextPtr
                self.handle = nil
                self.wakeupContextPtr = nil
                return (h, ptr)
            }
            if let h {
                mpv_set_wakeup_callback(h, nil, nil)
                mpv_terminate_destroy(h)
            }
            if let ptr {
                Unmanaged<WakeupContext>.fromOpaque(ptr).release()
            }
        }
        if DispatchQueue.getSpecific(key: Self.eventQueueKey) == 1 {
            destroy()
        } else {
            eventQueue.sync(execute: destroy)
        }
    }

    // MARK: - Playback Commands

    public func load(url: URL, startPositionMs: Int64 = 0, autoPlay: Bool = true, token: UInt64 = 0) {
        let target = url.isFileURL ? url.path : url.absoluteString
        let seekSec: Double? = startPositionMs > 0 ? Double(startPositionMs) / 1000.0 : nil

        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            self.stateLock.withLock {
                self.preloadedNextEntryId = 0
                self.preloadedNextToken = 0
                self.activeToken = token
                self.pendingSeekSeconds = seekSec
                self.pendingAutoPlay = autoPlay
            }

            // 有起始偏移时先暂停加载，待 FILE_LOADED 后精准 seek 再恢复播放
            let startPaused = (seekSec != nil) || !autoPlay
            Self.setFlag(h, "pause", startPaused)
            _ = Self.runCommand(h, ["loadfile", target, "replace"])

            if let entryId = Self.getInt64(h, "playlist/0/id"), entryId > 0 {
                self.stateLock.withLock {
                    self.activeEntryId = entryId
                    self.entryTokens = [entryId: token]
                }
            }
        }
    }

    /// 预挂下一首曲目到 mpv 内部播放列表尾部以支持无缝播放；传 nil 表示清空预挂。
    public func setNextTrack(url: URL?, token: UInt64 = 0) {
        let target = url.map { $0.isFileURL ? $0.path : $0.absoluteString }
        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            self.removeUpcomingPlaylistEntries(on: h)

            guard let target else {
                self.stateLock.withLock {
                    self.preloadedNextEntryId = 0
                    self.preloadedNextToken = 0
                }
                return
            }

            let err = Self.runCommand(h, ["loadfile", target, "append"])
            if err >= 0,
               let count = Self.getInt64(h, "playlist-count"),
               count > 0,
               let entryId = Self.getInt64(h, "playlist/\(count - 1)/id") {
                self.stateLock.withLock {
                    self.preloadedNextEntryId = entryId
                    self.preloadedNextToken = token
                    self.entryTokens[entryId] = token
                }
            } else {
                self.stateLock.withLock {
                    self.preloadedNextEntryId = 0
                    self.preloadedNextToken = 0
                }
            }
        }
    }

    public func clearNextTrack() {
        setNextTrack(url: nil)
    }

    public func setPaused(_ paused: Bool) {
        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            self.stateLock.withLock {
                self.pendingAutoPlay = !paused
            }
            Self.setFlag(h, "pause", paused)
        }
    }

    public func stop() {
        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            self.stateLock.withLock {
                self.activeEntryId = 0
                self.preloadedNextEntryId = 0
                self.activeToken = 0
                self.preloadedNextToken = 0
                self.entryTokens.removeAll()
                self.pendingSeekSeconds = nil
            }
            _ = Self.runCommand(h, ["stop"])
        }
    }

    public func seek(toSeconds seconds: Double) {
        let safeSec = max(0, seconds.isFinite ? seconds : 0)
        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            let secText = String(format: "%.3f", locale: Locale(identifier: "en_US_POSIX"), safeSec)
            _ = Self.runCommand(h, ["seek", secText, "absolute", "exact"])
        }
    }

    public func setVolume(_ volume: Float) {
        let clamped = Double(min(max(0, volume.isFinite ? volume : 0), 1)) * 100.0
        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            Self.setDouble(h, "volume", clamped)
        }
    }

    public func setSpeed(_ rate: Float) {
        let safe = rate.isFinite ? Double(rate) : 1.0
        let clamped = min(max(0.25, safe), 4.0)
        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            Self.setDouble(h, "speed", clamped)
        }
    }

    /// 探测当前链接的 FFmpeg `libavfilter` 是否包含 `alimiter` 滤镜（MPVKit 1.1.1 预编译包未启用该滤镜）。
    public static let supportsLavfiLimiter: Bool = {
        "alimiter".withCString { spindle_avfilter_get_by_name($0) != nil }
    }()

    @discardableResult
    public func applyEqualizer(_ config: EqualizerConfig) -> Int32 {
        let filter = mpvAudioFilterString(for: config, includeLimiter: Self.supportsLavfiLimiter)
        return setPropertyStringSync("af", filter)
    }

    /// 异步在 commandQueue 下发均衡器滤镜链，避免拖拽调节时在主线程阻塞等待 libmpv。
    public func applyEqualizerAsync(_ config: EqualizerConfig) {
        let filter = mpvAudioFilterString(for: config, includeLimiter: Self.supportsLavfiLimiter)
        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            _ = Self.setString(h, "af", filter)
        }
    }

    public func applyReplayGain(mode: ReplayGainMode, preampDb: Double = 4.0, fallbackDb: Int = 0, clip: Bool = false) {
        let posix = Locale(identifier: "en_US_POSIX")
        let preampStr = preampDb.truncatingRemainder(dividingBy: 1) == 0
            ? String(format: "%.0f", locale: posix, preampDb)
            : String(format: "%.1f", locale: posix, preampDb)
        let fallbackStr = "\(fallbackDb)"
        let clipStr = clip ? "yes" : "no"
        let modeStr = mode.mpvOptionValue

        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            Self.setString(h, "replaygain", modeStr)
            Self.setString(h, "replaygain-preamp", preampStr)
            Self.setString(h, "replaygain-fallback", fallbackStr)
            Self.setString(h, "replaygain-clip", clipStr)
        }
    }

    // MARK: - Synchronous Property Accessors (用于实时下发与单测核验)

    @discardableResult
    public func setPropertyStringSync(_ name: String, _ value: String) -> Int32 {
        commandQueue.sync {
            guard let h = activeHandle() else { return MPV_ERROR_UNINITIALIZED.rawValue }
            return Self.setString(h, name, value)
        }
    }

    public func getPropertyString(_ name: String) -> String? {
        commandQueue.sync {
            guard let h = activeHandle() else { return nil }
            guard let cStr = mpv_get_property_string(h, name) else { return nil }
            defer { mpv_free(cStr) }
            return String(cString: cStr)
        }
    }

    public func getPropertyDouble(_ name: String) -> Double? {
        commandQueue.sync {
            guard let h = activeHandle() else { return nil }
            var val: Double = 0
            let err = mpv_get_property(h, name, MPV_FORMAT_DOUBLE, &val)
            return err >= 0 ? val : nil
        }
    }

    public func getPropertyFlag(_ name: String) -> Bool? {
        commandQueue.sync {
            guard let h = activeHandle() else { return nil }
            var val: Int32 = 0
            let err = mpv_get_property(h, name, MPV_FORMAT_FLAG, &val)
            return err >= 0 ? (val != 0) : nil
        }
    }

    // MARK: - Event Processing

    private func drainEvents() {
        guard let h = activeHandle() else { return }

        while true {
            guard let evPtr = mpv_wait_event(h, 0) else { break }
            let ev = evPtr.pointee
            if ev.event_id == MPV_EVENT_NONE { break }
            if ev.event_id == MPV_EVENT_SHUTDOWN { break }
            handleEvent(ev)
        }
    }

    private func handleEvent(_ ev: mpv_event) {
        switch ev.event_id {
        case MPV_EVENT_PROPERTY_CHANGE:
            guard let dataPtr = ev.data else { return }
            let prop = dataPtr.assumingMemoryBound(to: mpv_event_property.self).pointee
            guard let kind = ObservedProperty(rawValue: ev.reply_userdata) else { return }
            switch kind {
            case .timePos:
                if prop.format == MPV_FORMAT_DOUBLE, let valPtr = prop.data {
                    let sec = valPtr.assumingMemoryBound(to: Double.self).pointee
                    if sec.isFinite && sec >= 0 {
                        emit(.timePosition(sec))
                    }
                }
            case .duration:
                if prop.format == MPV_FORMAT_DOUBLE, let valPtr = prop.data {
                    let sec = valPtr.assumingMemoryBound(to: Double.self).pointee
                    if sec.isFinite && sec > 0 {
                        emit(.duration(sec))
                    }
                }
            case .pause:
                if prop.format == MPV_FORMAT_FLAG, let valPtr = prop.data {
                    let flag = valPtr.assumingMemoryBound(to: Int32.self).pointee != 0
                    emit(.paused(flag))
                }
            case .pausedForCache:
                if prop.format == MPV_FORMAT_FLAG, let valPtr = prop.data {
                    let flag = valPtr.assumingMemoryBound(to: Int32.self).pointee != 0
                    emit(.buffering(flag))
                }
            case .coreIdle:
                if prop.format == MPV_FORMAT_FLAG, let valPtr = prop.data {
                    let flag = valPtr.assumingMemoryBound(to: Int32.self).pointee != 0
                    emit(.coreIdle(flag))
                }
            case .idleActive:
                if prop.format == MPV_FORMAT_FLAG, let valPtr = prop.data {
                    let flag = valPtr.assumingMemoryBound(to: Int32.self).pointee != 0
                    emit(.idleActive(flag))
                }
            }

        case MPV_EVENT_START_FILE:
            guard let dataPtr = ev.data else { return }
            let startInfo = dataPtr.assumingMemoryBound(to: mpv_event_start_file.self).pointee
            let entryId = startInfo.playlist_entry_id

            let transition: (from: Int64, to: Int64, fromToken: UInt64, toToken: UInt64)? = stateLock.withLock {
                if preloadedNextEntryId > 0 && entryId == preloadedNextEntryId {
                    let prev = activeEntryId
                    let fromTok = activeToken
                    let toTok = preloadedNextToken
                    activeEntryId = entryId
                    activeToken = toTok
                    preloadedNextEntryId = 0
                    preloadedNextToken = 0
                    entryTokens[entryId] = toTok
                    return (prev, entryId, fromTok, toTok)
                }
                if activeEntryId == 0 {
                    activeEntryId = entryId
                }
                if entryTokens[entryId] == nil && activeToken != 0 {
                    entryTokens[entryId] = activeToken
                }
                return nil
            }

            if let transition {
                // 清理已播完的旧条目，防止 mpv 内部播放列表不断增长
                prunePlayedEntriesAsync()
                emit(.gaplessTransition(
                    fromEntryId: transition.from,
                    toEntryId: transition.to,
                    fromToken: transition.fromToken,
                    toToken: transition.toToken
                ))
            } else {
                emit(.fileStarted(entryId: entryId))
            }

        case MPV_EVENT_FILE_LOADED:
            let pending: (seek: Double, autoPlay: Bool)? = stateLock.withLock {
                guard let sec = pendingSeekSeconds else { return nil }
                pendingSeekSeconds = nil
                return (sec, pendingAutoPlay)
            }
            if let pending {
                commandQueue.async { [weak self] in
                    guard let self, let h = self.activeHandle() else { return }
                    let secText = String(format: "%.3f", locale: Locale(identifier: "en_US_POSIX"), pending.seek)
                    _ = Self.runCommand(h, ["seek", secText, "absolute", "exact"])
                    Self.setFlag(h, "pause", !pending.autoPlay)
                }
            }
            emit(.fileLoaded)

        case MPV_EVENT_END_FILE:
            guard let dataPtr = ev.data else { return }
            let endInfo = dataPtr.assumingMemoryBound(to: mpv_event_end_file.self).pointee
            let reason = Self.mapEndReason(endInfo.reason, error: endInfo.error)
            let entryId = endInfo.playlist_entry_id

            let (shouldEmitEnd, endedToken): (Bool, UInt64) = stateLock.withLock {
                // 若存在预挂的下一首且本次是自然 EOF，则等待紧随其后的 START_FILE 触发 gaplessTransition
                if reason == .eof && entryId == activeEntryId && preloadedNextEntryId > 0 {
                    return (false, 0)
                }
                let tok = entryTokens.removeValue(forKey: entryId) ?? (entryId == activeEntryId ? activeToken : 0)
                if entryId == preloadedNextEntryId && preloadedNextEntryId > 0 {
                    preloadedNextEntryId = 0
                    preloadedNextToken = 0
                }
                return (true, tok)
            }
            if shouldEmitEnd {
                emit(.trackEnded(entryId: entryId, token: endedToken, reason: reason))
            }

        default:
            break
        }
    }

    private func emit(_ event: MpvEvent) {
        let handler = stateLock.withLock { lastEventHandler }
        handler?(event)
    }

    private func prunePlayedEntriesAsync() {
        commandQueue.async { [weak self] in
            guard let self, let h = self.activeHandle() else { return }
            guard let pos = Self.getInt64(h, "playlist-pos"), pos > 0 else { return }
            for idx in stride(from: pos - 1, through: 0, by: -1) {
                _ = Self.runCommand(h, ["playlist-remove", "\(idx)"])
            }
        }
    }

    private func removeUpcomingPlaylistEntries(on h: OpaquePointer) {
        guard let count = Self.getInt64(h, "playlist-count"), count > 0 else { return }
        let pos = Self.getInt64(h, "playlist-pos") ?? 0
        let firstUpcoming = max(0, pos + 1)
        if firstUpcoming < count {
            for idx in stride(from: count - 1, through: firstUpcoming, by: -1) {
                _ = Self.runCommand(h, ["playlist-remove", "\(idx)"])
            }
        }
    }

    private func activeHandle() -> OpaquePointer? {
        stateLock.withLock { isClosed ? nil : handle }
    }

    // MARK: - Low-level libmpv C Helpers

    @discardableResult
    private static func setOption(_ h: OpaquePointer, _ name: String, _ value: String) -> Int32 {
        mpv_set_option_string(h, name, value)
    }

    @discardableResult
    private static func setString(_ h: OpaquePointer, _ name: String, _ value: String) -> Int32 {
        mpv_set_property_string(h, name, value)
    }

    private static func setDouble(_ h: OpaquePointer, _ name: String, _ value: Double) {
        var v = value
        mpv_set_property(h, name, MPV_FORMAT_DOUBLE, &v)
    }

    private static func setFlag(_ h: OpaquePointer, _ name: String, _ value: Bool) {
        var v: Int32 = value ? 1 : 0
        mpv_set_property(h, name, MPV_FORMAT_FLAG, &v)
    }

    private static func getInt64(_ h: OpaquePointer, _ name: String) -> Int64? {
        var v: Int64 = 0
        let err = mpv_get_property(h, name, MPV_FORMAT_INT64, &v)
        return err >= 0 ? v : nil
    }

    @discardableResult
    private static func runCommand(_ h: OpaquePointer, _ args: [String]) -> Int32 {
        var cStrings: [UnsafeMutablePointer<CChar>?] = args.map { strdup($0) }
        cStrings.append(nil)
        defer {
            for ptr in cStrings where ptr != nil {
                free(ptr)
            }
        }
        return cStrings.withUnsafeMutableBufferPointer { buf in
            var constPtrs: [UnsafePointer<CChar>?] = buf.map { $0.map { UnsafePointer($0) } }
            return constPtrs.withUnsafeMutableBufferPointer { ptrBuf in
                mpv_command(h, ptrBuf.baseAddress)
            }
        }
    }

    private static func mapEndReason(_ reason: mpv_end_file_reason, error: Int32) -> MpvEndReason {
        switch reason {
        case MPV_END_FILE_REASON_EOF:
            return .eof
        case MPV_END_FILE_REASON_STOP:
            return .stop
        case MPV_END_FILE_REASON_QUIT:
            return .quit
        case MPV_END_FILE_REASON_ERROR:
            return .error(error)
        case MPV_END_FILE_REASON_REDIRECT:
            return .redirect
        default:
            return .unknown(Int32(reason.rawValue))
        }
    }
}
