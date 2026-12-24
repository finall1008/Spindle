import AppKit
import Foundation
import MediaPlayer
import Observation

private struct PersistedPlaybackState: Codable {
    var queue: PlaybackQueue
    var positionMs: Int64
}

@MainActor
@Observable
public final class AudioPlayerEngine {
    public private(set) var queue: PlaybackQueue = PlaybackQueue()
    public private(set) var isPlaying: Bool = false
    public private(set) var isBuffering: Bool = false
    public private(set) var positionMs: Int64 = 0
    public private(set) var durationMs: Int64 = 0
    public private(set) var currentLyrics: [LyricLine] = []
    public private(set) var lyricsLoading: Bool = false
    public private(set) var sleepTimerEnd: Date?
    public private(set) var activeLyricLine: String?

    public var sleepRemainingMinutes: Int? {
        guard let end = sleepTimerEnd else { return nil }
        let remaining = end.timeIntervalSinceNow
        guard remaining > 0 else { return nil }
        return Int(ceil(remaining / 60.0))
    }

    public var volume: Float {
        didSet {
            let clamped = min(max(0, volume), 1)
            if clamped != volume { volume = clamped }
            backend?.setVolume(clamped)
            settings.volume = clamped
        }
    }

    public var playbackRate: Float {
        didSet {
            settings.playbackRate = playbackRate
            backend?.setSpeed(playbackRate)
            refreshActiveLyricLine(atMs: positionMs)
            updateNowPlayingInfo()
        }
    }

    public var currentTrack: Track? {
        guard let id = queue.currentTrackId else { return nil }
        return library.snapshot.tracks[id]
    }

    public var queueTracks: [Track] {
        let map = library.snapshot.tracks
        return queue.trackIds.compactMap { map[$0] }
    }

    private let client: EmbyClient
    private let library: LibraryRepository
    private let settings: SettingsStore
    private let cache: AudioCacheManager
    private let artwork: ArtworkLoader
    private let baseDirectory: URL
    private let stateFileURL: URL

    private let backend: MpvPlayerBackend?
    private let streamProxy = StreamCacheProxy()

    private var hasLoadedMedia = false
    private var mpvPaused = true
    private var mpvBuffering = false
    private var mpvIdleActive = true
    private var lastPositionPublishTime: TimeInterval = 0

    private var preloadedNextQueueIndex: Int?
    private var preloadedNextTrackId: String?
    private var preloadedNextIsTranscoded = false
    private var nextPlaybackToken: UInt64 = 0
    private var activePlaybackToken: UInt64 = 0
    private var preloadedNextToken: UInt64 = 0

    private var playSessionId = UUID().uuidString
    private var currentItemIsTranscoded = false
    private var lastReportedSec: Int = -1
    private var hasBumpedCurrentTrack = false
    private var currentLyricCues: [LyricCue] = []
    private var lyricsTask: Task<Void, Never>?
    private var sleepTask: Task<Void, Never>?
    private var nowPlayingArtData: Data?
    private var nowPlayingArtSize: NSSize = .zero
    private var nowPlayingArtTrackId: String?

    public init(
        directory: URL,
        client: EmbyClient,
        library: LibraryRepository,
        settings: SettingsStore,
        cache: AudioCacheManager,
        artwork: ArtworkLoader
    ) {
        self.baseDirectory = directory
        self.client = client
        self.library = library
        self.settings = settings
        self.cache = cache
        self.artwork = artwork
        self.stateFileURL = directory.appendingPathComponent("playback_state.json")
        self.volume = settings.volume
        self.playbackRate = settings.playbackRate
        self.backend = try? MpvPlayerBackend()

        if let backend {
            backend.setVolume(settings.volume)
            backend.setSpeed(settings.playbackRate)
            backend.onEvent = { [weak self] event in
                Task { @MainActor [weak self] in
                    self?.handleMpvEvent(event)
                }
            }
        }

        // 启动时同步均衡器与 ReplayGain 配置到 libmpv
        applyEqualizer(settings.equalizer)
        applyReplayGain()

        setupRemoteCommands()
        restoreState()
    }

    // MARK: - Equalizer & ReplayGain

    public func applyEqualizer(_ config: EqualizerConfig) {
        let normalized = config.normalized()
        if settings.equalizer != normalized {
            settings.equalizer = normalized
        }
        backend?.applyEqualizerAsync(normalized)
    }

    private func allocatePlaybackToken() -> UInt64 {
        nextPlaybackToken &+= 1
        if nextPlaybackToken == 0 { nextPlaybackToken = 1 }
        return nextPlaybackToken
    }

    public func applyReplayGain() {
        backend?.applyReplayGain(
            mode: settings.replayGainMode,
            preampDb: 4.0,
            fallbackDb: settings.replayGainFallbackDb,
            clip: false
        )
    }

    // MARK: - libmpv Event Handling

    private func handleMpvEvent(_ event: MpvEvent) {
        switch event {
        case .timePosition(let sec):
            let newMs = Int64(sec * 1000)
            let now = ProcessInfo.processInfo.systemUptime
            if now - lastPositionPublishTime >= 0.1 || abs(newMs - positionMs) >= 500 {
                lastPositionPublishTime = now
                positionMs = newMs
            }
            refreshActiveLyricLine(atMs: newMs)
            handlePlaybackProgress(posMs: newMs)

        case .duration(let sec):
            let newDur = Int64(sec * 1000)
            if newDur > 0 && newDur != durationMs {
                durationMs = newDur
                updateNowPlayingInfo()
            }

        case .paused(let paused):
            mpvPaused = paused
            syncPlaybackFlags()

        case .buffering(let buffering):
            mpvBuffering = buffering
            syncPlaybackFlags()

        case .coreIdle:
            syncPlaybackFlags()

        case .idleActive(let idle):
            mpvIdleActive = idle
            if idle {
                hasLoadedMedia = false
            }
            syncPlaybackFlags()

        case .fileStarted:
            hasLoadedMedia = true

        case .fileLoaded:
            hasLoadedMedia = true
            syncPlaybackFlags()
            updateNowPlayingInfo()

        case .gaplessTransition(_, _, let fromToken, let toToken):
            handleGaplessAdvance(fromToken: fromToken, toToken: toToken)

        case .trackEnded(_, let token, let reason):
            if token != 0 && token != activePlaybackToken {
                return
            }
            switch reason {
            case .eof:
                onTrackEnded()
            case .error:
                isPlaying = false
                isBuffering = false
                updateNowPlayingInfo()
            case .stop, .quit, .redirect, .unknown:
                break
            }
        }
    }

    private func syncPlaybackFlags() {
        let playingNow = hasLoadedMedia && !mpvPaused && !mpvIdleActive
        let bufferingNow = hasLoadedMedia && mpvBuffering && !mpvPaused
        let changed = (isPlaying != playingNow)
        if isPlaying != playingNow { isPlaying = playingNow }
        if isBuffering != bufferingNow { isBuffering = bufferingNow }
        if changed {
            updateNowPlayingInfo()
        }
    }

    private func handlePlaybackProgress(posMs: Int64) {
        guard isPlaying, let track = currentTrack else { return }
        let curSec = Int(posMs / 1000)
        // 播超过 30 秒或一半时记一次本地播放计数
        if !hasBumpedCurrentTrack && (curSec >= 30 || (durationMs > 0 && posMs >= durationMs / 2)) {
            hasBumpedCurrentTrack = true
            library.bumpPlayed(trackId: track.id)
        }
        // 每 10 秒上报一次进度给 Emby
        if settings.reportPlayback && abs(curSec - lastReportedSec) >= 10 {
            lastReportedSec = curSec
            report("Progress", track: track, paused: false, positionOverrideMs: posMs)
        }
    }

    private func handleGaplessAdvance(fromToken: UInt64, toToken: UInt64) {
        // 已发生更新的手动切歌/停播时，丢弃旧曲目的过时无缝切换事件
        if fromToken != 0 && fromToken != activePlaybackToken {
            return
        }

        let previousTrack = currentTrack
        if let previousTrack, settings.reportPlayback {
            report("Stopped", track: previousTrack, paused: true)
        }

        // 若预挂曲目在切换瞬间被清空后续/重排/修改，不能放任 mpv 播旧预挂条目
        if toToken != 0 && toToken != preloadedNextToken {
            preloadedNextQueueIndex = nil
            preloadedNextTrackId = nil
            preloadedNextIsTranscoded = false
            preloadedNextToken = 0
            if let nextIdx = queue.nextIndex(manual: false), queue.trackIds.indices.contains(nextIdx) {
                queue.currentIndex = nextIdx
                loadCurrentTrack(autoPlay: true, startPositionMs: 0)
            } else {
                activePlaybackToken = 0
                hasLoadedMedia = false
                mpvPaused = true
                isPlaying = false
                isBuffering = false
                backend?.stop()
                updateNowPlayingInfo()
            }
            persistState()
            return
        }

        let targetIndex: Int?
        if let preIdx = preloadedNextQueueIndex,
           let preId = preloadedNextTrackId,
           queue.trackIds.indices.contains(preIdx),
           queue.trackIds[preIdx] == preId {
            targetIndex = preIdx
        } else {
            targetIndex = queue.nextIndex(manual: false)
        }

        let nextWasTranscoded = preloadedNextIsTranscoded
        preloadedNextQueueIndex = nil
        preloadedNextTrackId = nil
        preloadedNextIsTranscoded = false
        preloadedNextToken = 0

        guard let nextIdx = targetIndex else {
            activePlaybackToken = 0
            hasLoadedMedia = false
            mpvPaused = true
            isPlaying = false
            isBuffering = false
            backend?.stop()
            updateNowPlayingInfo()
            persistState()
            return
        }

        if toToken != 0 {
            activePlaybackToken = toToken
        }
        queue.currentIndex = nextIdx
        currentItemIsTranscoded = nextWasTranscoded
        playSessionId = UUID().uuidString
        lastReportedSec = -1
        hasBumpedCurrentTrack = false
        positionMs = 0
        lastPositionPublishTime = ProcessInfo.processInfo.systemUptime
        hasLoadedMedia = true
        mpvPaused = false
        isPlaying = true

        if let nextTrack = currentTrack {
            durationMs = nextTrack.durationMs
            if settings.reportPlayback {
                report("Start", track: nextTrack, paused: false, positionOverrideMs: 0)
            }
            loadLyrics(for: nextTrack)
            loadNowPlayingArtwork(for: nextTrack)
        } else {
            durationMs = 0
            currentLyrics = []
            currentLyricCues = []
            activeLyricLine = nil
        }

        updateNowPlayingInfo()
        syncPreloadedNextTrack()
        persistState()
    }

    private func onTrackEnded() {
        if let track = currentTrack, settings.reportPlayback {
            report("Stopped", track: track, paused: true)
        }
        if let nextIdx = queue.nextIndex(manual: false) {
            queue.currentIndex = nextIdx
            loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        } else {
            hasLoadedMedia = false
            mpvPaused = true
            isPlaying = false
            isBuffering = false
            updateNowPlayingInfo()
        }
        persistState()
    }

    // MARK: - Controls

    public func play(tracks: [Track], startIndex: Int = 0, shuffle: Bool? = nil) {
        guard !tracks.isEmpty else { return }
        if let shuffle {
            queue.shuffleEnabled = shuffle
        }
        queue.setQueue(ids: tracks.map(\.id), startIndex: startIndex)
        loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        persistState()
    }

    public func playShuffled(tracks: [Track]) {
        guard !tracks.isEmpty else { return }
        let idx = Int.random(in: 0..<tracks.count)
        queue.shuffleEnabled = true
        queue.setQueue(ids: tracks.map(\.id), startIndex: idx)
        loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        persistState()
    }

    public func playAtQueueIndex(_ index: Int) {
        guard queue.trackIds.indices.contains(index) else { return }
        queue.currentIndex = index
        loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        persistState()
    }

    public func togglePlayPause() {
        if !hasLoadedMedia {
            if currentTrack != nil {
                loadCurrentTrack(autoPlay: true, startPositionMs: positionMs)
            }
            return
        }
        if isPlaying || !mpvPaused {
            pause()
        } else {
            resume()
        }
    }

    public func resume() {
        if !hasLoadedMedia {
            if currentTrack != nil {
                loadCurrentTrack(autoPlay: true, startPositionMs: positionMs)
            }
            return
        }
        mpvPaused = false
        backend?.setSpeed(playbackRate)
        backend?.setPaused(false)
        isPlaying = true
        updateNowPlayingInfo()
        if let track = currentTrack, settings.reportPlayback {
            report("Progress", track: track, paused: false)
        }
    }

    public func pause() {
        mpvPaused = true
        backend?.setPaused(true)
        isPlaying = false
        isBuffering = false
        updateNowPlayingInfo()
        persistState()
        if let track = currentTrack, settings.reportPlayback {
            report("Progress", track: track, paused: true)
        }
    }

    public func nextTrack() {
        if let track = currentTrack, settings.reportPlayback {
            report("Stopped", track: track, paused: true)
        }
        guard let nextIdx = queue.nextIndex(manual: true) else { return }
        queue.currentIndex = nextIdx
        loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        persistState()
    }

    public func previousTrack() {
        if positionMs > 3500 {
            seek(toMs: 0)
            return
        }
        if let track = currentTrack, settings.reportPlayback {
            report("Stopped", track: track, paused: true)
        }
        guard let prevIdx = queue.previousIndex() else {
            seek(toMs: 0)
            return
        }
        queue.currentIndex = prevIdx
        loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        persistState()
    }

    public func seek(toMs targetMs: Int64) {
        let clamped: Int64
        if durationMs > 0 {
            clamped = min(max(0, targetMs), durationMs)
        } else {
            clamped = max(0, targetMs)
        }

        // 转码流不支持中途 seek 时自动切回原始直连流（复刻 Android QueuePlayer.ensureSeekable）
        if clamped > 0 && currentItemIsTranscoded, let track = currentTrack,
           let directURL = resolveDirectStreamURL(for: track) {
            currentItemIsTranscoded = false
            let wasPlaying = isPlaying
            let token = allocatePlaybackToken()
            activePlaybackToken = token
            positionMs = clamped
            lastPositionPublishTime = ProcessInfo.processInfo.systemUptime
            refreshActiveLyricLine(atMs: clamped)
            backend?.load(url: directURL, startPositionMs: clamped, autoPlay: wasPlaying, token: token)
            preloadedNextQueueIndex = nil
            preloadedNextTrackId = nil
            preloadedNextIsTranscoded = false
            preloadedNextToken = 0
            syncPreloadedNextTrack()
            updateNowPlayingInfo()
            return
        }

        positionMs = clamped
        lastPositionPublishTime = ProcessInfo.processInfo.systemUptime
        refreshActiveLyricLine(atMs: clamped)
        if hasLoadedMedia {
            backend?.seek(toSeconds: Double(clamped) / 1000.0)
        }
        updateNowPlayingInfo()
    }

    // MARK: - Queue Operations

    public func toggleShuffle() {
        queue.setShuffle(!queue.shuffleEnabled)
        syncPreloadedNextTrack()
        persistState()
    }

    public func reshuffle() {
        queue.reshuffle()
        syncPreloadedNextTrack()
        persistState()
    }

    public func cycleRepeatMode() {
        queue.repeatMode = queue.repeatMode.next
        syncPreloadedNextTrack()
        persistState()
    }

    public func enqueueNext(_ tracks: [Track]) {
        guard !tracks.isEmpty else { return }
        let wasEmpty = queue.trackIds.isEmpty
        queue.playNext(tracks.map(\.id))
        if wasEmpty {
            loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        } else {
            syncPreloadedNextTrack()
        }
        persistState()
    }

    public func enqueueEnd(_ tracks: [Track]) {
        guard !tracks.isEmpty else { return }
        let wasEmpty = queue.trackIds.isEmpty
        queue.append(tracks.map(\.id))
        if wasEmpty {
            loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        } else {
            syncPreloadedNextTrack()
        }
        persistState()
    }

    public func moveQueueItems(from source: IndexSet, to destination: Int) {
        queue.move(from: source, to: destination)
        syncPreloadedNextTrack()
        persistState()
    }

    public func removeQueueItem(at index: Int) {
        let wasCurrent = queue.remove(at: index)
        if queue.trackIds.isEmpty {
            stopAndClear()
        } else if wasCurrent {
            loadCurrentTrack(autoPlay: isPlaying, startPositionMs: 0)
        } else {
            syncPreloadedNextTrack()
        }
        persistState()
    }

    /// 保留当前正在播放的曲目，仅清除队列中当前曲目之后的待播项并持久化。
    public func clearUpcomingQueue() {
        guard !queue.trackIds.isEmpty, queue.trackIds.indices.contains(queue.currentIndex) else { return }
        let keepCount = queue.currentIndex + 1
        if keepCount < queue.trackIds.count {
            let removedIds = Array(queue.trackIds[keepCount...])
            queue.trackIds.removeSubrange(keepCount...)
            if var orig = queue.originalOrder {
                var toDrop: [String: Int] = [:]
                for id in removedIds { toDrop[id, default: 0] += 1 }
                orig.removeAll { id in
                    if let left = toDrop[id], left > 0 {
                        toDrop[id] = left - 1
                        return true
                    }
                    return false
                }
                queue.originalOrder = orig
            }
        }
        preloadedNextQueueIndex = nil
        preloadedNextTrackId = nil
        preloadedNextIsTranscoded = false
        preloadedNextToken = 0
        backend?.clearNextTrack()
        syncPreloadedNextTrack()
        persistState()
    }

    public func stopAndClear() {
        if let track = currentTrack, settings.reportPlayback {
            report("Stopped", track: track, paused: true)
        }
        activePlaybackToken = 0
        preloadedNextToken = 0
        backend?.stop()
        queue.clear()
        hasLoadedMedia = false
        mpvPaused = true
        mpvBuffering = false
        preloadedNextQueueIndex = nil
        preloadedNextTrackId = nil
        preloadedNextIsTranscoded = false
        isPlaying = false
        isBuffering = false
        positionMs = 0
        durationMs = 0
        currentLyrics = []
        currentLyricCues = []
        activeLyricLine = nil
        MPNowPlayingInfoCenter.default().nowPlayingInfo = nil
        persistState()
    }

    // MARK: - Sleep Timer

    public func setSleepTimer(minutes: Int?) {
        sleepTask?.cancel()
        sleepTask = nil
        guard let minutes, minutes > 0 else {
            sleepTimerEnd = nil
            return
        }
        let end = Date().addingTimeInterval(TimeInterval(minutes * 60))
        sleepTimerEnd = end
        sleepTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(minutes) * 60 * 1_000_000_000)
            guard !Task.isCancelled, let self else { return }
            self.sleepTimerEnd = nil
            self.pause()
            self.library.toast("定时停止已触发")
        }
    }

    // MARK: - Internal Track Loading & Gapless Preload

    private func resolveDirectStreamURL(for track: Track) -> URL? {
        if let localURL = cache.localFileURL(for: track) {
            return localURL
        }
        guard let upstream = client.streamURL(trackId: track.id, maxBitrate: nil) else {
            return nil
        }
        if settings.cacheSizeMb > 0 {
            let cacheDir = baseDirectory.appendingPathComponent("stream-cache", isDirectory: true)
            let maxBytes = Int64(settings.cacheSizeMb) * 1024 * 1024
            let ext = StreamCacheProxy.fileExtension(for: track)
            if let proxied = streamProxy.proxyURL(
                trackId: track.id,
                fileExtension: ext,
                upstreamURL: upstream,
                cacheDir: cacheDir,
                maxCacheBytes: maxBytes,
                onCached: { [weak cache] in
                    Task { @MainActor [weak cache] in
                        cache?.refreshIndex()
                    }
                }
            ) {
                return proxied
            }
        }
        return upstream
    }

    private func resolvePlaybackSource(for track: Track, preferSeekable: Bool = false) -> (url: URL, isTranscoded: Bool)? {
        if let localURL = cache.localFileURL(for: track) {
            return (localURL, false)
        }
        // 非零起点续播（如重启恢复进度）需要可精确 Seek 的原始直连流，避免转码流 seek 失败
        if !preferSeekable, let maxBitrate = settings.streamQuality.bitrate {
            // 开启转码档位时不走后台偷拉原始流，避免双倍流量
            guard let url = client.streamURL(trackId: track.id, maxBitrate: maxBitrate) else { return nil }
            return (url, true)
        }
        guard let direct = resolveDirectStreamURL(for: track) else { return nil }
        return (direct, false)
    }

    private func loadCurrentTrack(autoPlay: Bool, startPositionMs: Int64) {
        guard let track = currentTrack else {
            activePlaybackToken = 0
            preloadedNextToken = 0
            backend?.stop()
            hasLoadedMedia = false
            mpvPaused = true
            isPlaying = false
            return
        }

        guard let source = resolvePlaybackSource(for: track, preferSeekable: startPositionMs > 0) else { return }

        let token = allocatePlaybackToken()
        activePlaybackToken = token
        currentItemIsTranscoded = source.isTranscoded
        playSessionId = UUID().uuidString
        lastReportedSec = -1
        hasBumpedCurrentTrack = false
        durationMs = track.durationMs
        positionMs = startPositionMs
        lastPositionPublishTime = ProcessInfo.processInfo.systemUptime
        hasLoadedMedia = true
        mpvPaused = !autoPlay
        mpvIdleActive = false
        isPlaying = autoPlay

        backend?.setVolume(volume)
        backend?.setSpeed(playbackRate)
        backend?.load(url: source.url, startPositionMs: startPositionMs, autoPlay: autoPlay, token: token)

        preloadedNextQueueIndex = nil
        preloadedNextTrackId = nil
        preloadedNextIsTranscoded = false
        preloadedNextToken = 0

        if autoPlay && settings.reportPlayback {
            report("Start", track: track, paused: false, positionOverrideMs: startPositionMs)
        }

        syncPreloadedNextTrack()
        loadLyrics(for: track)
        loadNowPlayingArtwork(for: track)
        updateNowPlayingInfo()
    }

    private func syncPreloadedNextTrack() {
        guard hasLoadedMedia else {
            preloadedNextQueueIndex = nil
            preloadedNextTrackId = nil
            preloadedNextIsTranscoded = false
            preloadedNextToken = 0
            backend?.clearNextTrack()
            return
        }
        guard let nextIdx = queue.nextIndex(manual: false),
              queue.trackIds.indices.contains(nextIdx) else {
            preloadedNextQueueIndex = nil
            preloadedNextTrackId = nil
            preloadedNextIsTranscoded = false
            preloadedNextToken = 0
            backend?.clearNextTrack()
            return
        }
        let nextId = queue.trackIds[nextIdx]
        // 避免在曲目与目标未变化时重复移除再追加
        if preloadedNextQueueIndex == nextIdx && preloadedNextTrackId == nextId && preloadedNextToken != 0 {
            return
        }
        guard let nextTrack = library.snapshot.tracks[nextId],
              let source = resolvePlaybackSource(for: nextTrack) else {
            preloadedNextQueueIndex = nil
            preloadedNextTrackId = nil
            preloadedNextIsTranscoded = false
            preloadedNextToken = 0
            backend?.clearNextTrack()
            return
        }

        let token = allocatePlaybackToken()
        preloadedNextQueueIndex = nextIdx
        preloadedNextTrackId = nextId
        preloadedNextIsTranscoded = source.isTranscoded
        preloadedNextToken = token
        backend?.setNextTrack(url: source.url, token: token)
    }

    private func loadLyrics(for track: Track) {
        lyricsTask?.cancel()
        currentLyrics = []
        currentLyricCues = []
        activeLyricLine = nil
        guard track.lyricsStreamIndex != nil else {
            lyricsLoading = false
            return
        }
        lyricsLoading = true
        lyricsTask = Task { [weak self] in
            guard let self else { return }
            let lines = await self.library.lyrics(for: track) ?? []
            guard !Task.isCancelled, self.currentTrack?.id == track.id else { return }
            self.currentLyrics = lines
            self.currentLyricCues = MenuBarLyrics.buildCues(lines)
            self.lyricsLoading = false
            self.refreshActiveLyricLine(atMs: self.positionMs)
        }
    }

    private func refreshActiveLyricLine(atMs posMs: Int64) {
        guard !currentLyricCues.isEmpty else {
            if activeLyricLine != nil { activeLyricLine = nil }
            return
        }
        let eval = MenuBarLyrics.evaluate(cues: currentLyricCues, positionMs: posMs, speed: playbackRate)
        if activeLyricLine != eval.text {
            activeLyricLine = eval.text
        }
    }

    private func loadNowPlayingArtwork(for track: Track) {
        guard nowPlayingArtTrackId != track.id else { return }
        nowPlayingArtTrackId = track.id
        nowPlayingArtData = nil
        nowPlayingArtSize = .zero
        guard let url = client.imageURL(itemId: track.effectiveArtItemId, tag: track.effectiveArtTag, size: 512) else { return }
        Task { [weak self] in
            guard let self else { return }
            let img = await self.artwork.image(for: url)
            guard self.nowPlayingArtTrackId == track.id else { return }
            self.nowPlayingArtData = img?.tiffRepresentation
            self.nowPlayingArtSize = img?.size ?? .zero
            self.updateNowPlayingInfo()
        }
    }

    private func report(_ kind: String, track: Track, paused: Bool, positionOverrideMs: Int64? = nil) {
        let pos = positionOverrideMs ?? positionMs
        let sid = playSessionId
        let emby = client
        Task.detached(priority: .utility) {
            try? await emby.reportPlayback(kind: kind, trackId: track.id, positionMs: pos, paused: paused, playSessionId: sid)
        }
    }

    // MARK: - macOS System Media Center

    private func setupRemoteCommands() {
        Self.installRemoteCommands(engine: self)
    }

    /// 在 nonisolated 上下文中构造传给 ObjC 媒体框架的回调，避免 Swift 6 自动插入 @MainActor 运行时队列断言导致后台队列回调 SIGTRAP。
    private nonisolated static func installRemoteCommands(engine: AudioPlayerEngine) {
        let center = MPRemoteCommandCenter.shared()
        center.playCommand.isEnabled = true
        center.pauseCommand.isEnabled = true
        center.togglePlayPauseCommand.isEnabled = true
        center.nextTrackCommand.isEnabled = true
        center.previousTrackCommand.isEnabled = true
        center.changePlaybackPositionCommand.isEnabled = true

        center.playCommand.addTarget { [weak engine] _ in
            Task { @MainActor [weak engine] in engine?.resume() }
            return .success
        }
        center.pauseCommand.addTarget { [weak engine] _ in
            Task { @MainActor [weak engine] in engine?.pause() }
            return .success
        }
        center.togglePlayPauseCommand.addTarget { [weak engine] _ in
            Task { @MainActor [weak engine] in engine?.togglePlayPause() }
            return .success
        }
        center.nextTrackCommand.addTarget { [weak engine] _ in
            Task { @MainActor [weak engine] in engine?.nextTrack() }
            return .success
        }
        center.previousTrackCommand.addTarget { [weak engine] _ in
            Task { @MainActor [weak engine] in engine?.previousTrack() }
            return .success
        }
        center.changePlaybackPositionCommand.addTarget { [weak engine] event in
            guard let e = event as? MPChangePlaybackPositionCommandEvent else { return .commandFailed }
            let ms = Int64(e.positionTime * 1000)
            Task { @MainActor [weak engine] in engine?.seek(toMs: ms) }
            return .success
        }
    }

    private nonisolated static func makeMediaArtwork(data: Data, size: NSSize) -> MPMediaItemArtwork {
        MPMediaItemArtwork(boundsSize: size) { _ in
            NSImage(data: data) ?? NSImage(size: size)
        }
    }

    private func updateNowPlayingInfo() {
        guard let track = currentTrack else {
            MPNowPlayingInfoCenter.default().nowPlayingInfo = nil
            return
        }
        var info: [String: Any] = [
            MPMediaItemPropertyTitle: track.name,
            MPMediaItemPropertyArtist: track.artistText,
            MPMediaItemPropertyAlbumTitle: track.album,
            MPMediaItemPropertyPlaybackDuration: Double(max(durationMs, track.durationMs)) / 1000.0,
            MPNowPlayingInfoPropertyElapsedPlaybackTime: Double(positionMs) / 1000.0,
            MPNowPlayingInfoPropertyPlaybackRate: isPlaying ? Double(playbackRate) : 0.0,
        ]
        if let data = nowPlayingArtData, nowPlayingArtSize.width > 0 {
            info[MPMediaItemPropertyArtwork] = Self.makeMediaArtwork(data: data, size: nowPlayingArtSize)
        }
        MPNowPlayingInfoCenter.default().nowPlayingInfo = info
        MPNowPlayingInfoCenter.default().playbackState = isPlaying ? .playing : .paused
    }

    // MARK: - Persistence

    public func persistState() {
        let state = PersistedPlaybackState(queue: queue, positionMs: positionMs)
        let url = stateFileURL
        Task.detached(priority: .utility) {
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            if let data = try? JSONEncoder().encode(state) {
                try? data.write(to: url, options: .atomic)
            }
        }
    }

    public func restoreState() {
        guard let data = try? Data(contentsOf: stateFileURL),
              let saved = try? JSONDecoder().decode(PersistedPlaybackState.self, from: data) else {
            return
        }
        queue = saved.queue
        positionMs = saved.positionMs
        if let t = currentTrack {
            durationMs = t.durationMs
            loadLyrics(for: t)
            loadNowPlayingArtwork(for: t)
            updateNowPlayingInfo()
        }
    }
}
