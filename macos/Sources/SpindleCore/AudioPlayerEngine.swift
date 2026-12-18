import AppKit
import AVFoundation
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

    public var volume: Float {
        didSet {
            let clamped = min(max(0, volume), 1)
            if clamped != volume { volume = clamped }
            player.volume = clamped
            settings.volume = clamped
        }
    }

    public var playbackRate: Float {
        didSet {
            settings.playbackRate = playbackRate
            if isPlaying {
                player.rate = playbackRate
            }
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
    private let stateFileURL: URL

    private let player = AVPlayer()
    private var timeObserver: Any?
    private var endObserver: NSObjectProtocol?
    private var playSessionId = UUID().uuidString
    private var currentItemIsTranscoded = false
    private var lastReportedSec: Int = -1
    private var hasBumpedCurrentTrack = false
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
        self.client = client
        self.library = library
        self.settings = settings
        self.cache = cache
        self.artwork = artwork
        self.stateFileURL = directory.appendingPathComponent("playback_state.json")
        self.volume = settings.volume
        self.playbackRate = settings.playbackRate

        player.volume = settings.volume
        player.automaticallyWaitsToMinimizeStalling = true

        setupObservers()
        setupRemoteCommands()
        restoreState()
    }

    private func setupObservers() {
        let interval = CMTime(seconds: 0.15, preferredTimescale: 600)
        timeObserver = player.addPeriodicTimeObserver(forInterval: interval, queue: .main) { [weak self] time in
            Task { @MainActor [weak self] in
                self?.onTimeTick(time)
            }
        }

        endObserver = NotificationCenter.default.addObserver(
            forName: .AVPlayerItemDidPlayToEndTime,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            let endedItem = notification.object as? AVPlayerItem
            MainActor.assumeIsolated {
                guard let self, let endedItem, endedItem === self.player.currentItem else { return }
                self.onTrackEnded()
            }
        }
    }

    private func onTimeTick(_ time: CMTime) {
        let sec = time.seconds
        if sec.isFinite && sec >= 0 {
            positionMs = Int64(sec * 1000)
        }
        if let itemDur = player.currentItem?.duration.seconds, itemDur.isFinite && itemDur > 0 {
            durationMs = Int64(itemDur * 1000)
        } else if let t = currentTrack, t.durationMs > 0 {
            durationMs = t.durationMs
        }

        let playingNow = player.timeControlStatus == .playing
        let waitingNow = player.timeControlStatus == .waitingToPlayAtSpecifiedRate
        if isPlaying != playingNow { isPlaying = playingNow }
        if isBuffering != waitingNow { isBuffering = waitingNow }

        if playingNow, let track = currentTrack {
            let curSec = Int(positionMs / 1000)
            // 播超过 30 秒或一半时记一次本地播放计数
            if !hasBumpedCurrentTrack && (curSec >= 30 || (durationMs > 0 && positionMs >= durationMs / 2)) {
                hasBumpedCurrentTrack = true
                library.bumpPlayed(trackId: track.id)
            }
            // 每 10 秒上报一次进度给 Emby
            if settings.reportPlayback && abs(curSec - lastReportedSec) >= 10 {
                lastReportedSec = curSec
                report("Progress", track: track, paused: false)
            }
        }
    }

    private func onTrackEnded() {
        if let track = currentTrack, settings.reportPlayback {
            report("Stopped", track: track, paused: true)
        }
        if let nextIdx = queue.nextIndex(manual: false) {
            queue.currentIndex = nextIdx
            loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        } else {
            isPlaying = false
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
        if player.currentItem == nil {
            if currentTrack != nil {
                loadCurrentTrack(autoPlay: true, startPositionMs: positionMs)
            }
            return
        }
        if isPlaying || player.rate > 0 {
            pause()
        } else {
            resume()
        }
    }

    public func resume() {
        if player.currentItem == nil {
            if currentTrack != nil {
                loadCurrentTrack(autoPlay: true, startPositionMs: positionMs)
            }
            return
        }
        player.playImmediately(atRate: playbackRate)
        isPlaying = true
        updateNowPlayingInfo()
        if let track = currentTrack, settings.reportPlayback {
            report("Progress", track: track, paused: false)
        }
    }

    public func pause() {
        player.pause()
        isPlaying = false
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
        let clamped = max(0, min(targetMs, max(durationMs, targetMs)))
        // 转码流不支持中途 seek 时自动切回原始直连流（复刻 QueuePlayer.ensureSeekable）
        if clamped > 0 && currentItemIsTranscoded, let track = currentTrack,
           let directURL = cache.localFileURL(for: track) ?? client.streamURL(trackId: track.id, maxBitrate: nil) {
            currentItemIsTranscoded = false
            let wasPlaying = isPlaying
            let item = AVPlayerItem(url: directURL)
            player.replaceCurrentItem(with: item)
            let cm = CMTime(value: clamped, timescale: 1000)
            Self.seekPlayer(player, to: cm) { [weak self] in
                Task { @MainActor [weak self] in
                    guard let self else { return }
                    if wasPlaying { self.player.playImmediately(atRate: self.playbackRate) }
                    self.updateNowPlayingInfo()
                }
            }
            positionMs = clamped
            return
        }

        let cm = CMTime(value: clamped, timescale: 1000)
        positionMs = clamped
        Self.seekPlayer(player, to: cm) { [weak self] in
            Task { @MainActor [weak self] in
                self?.updateNowPlayingInfo()
            }
        }
    }

    // MARK: - Queue Operations

    public func toggleShuffle() {
        queue.setShuffle(!queue.shuffleEnabled)
        persistState()
    }

    public func reshuffle() {
        queue.reshuffle()
        persistState()
    }

    public func cycleRepeatMode() {
        queue.repeatMode = queue.repeatMode.next
        persistState()
    }

    public func enqueueNext(_ tracks: [Track]) {
        guard !tracks.isEmpty else { return }
        let wasEmpty = queue.trackIds.isEmpty
        queue.playNext(tracks.map(\.id))
        if wasEmpty {
            loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        }
        persistState()
    }

    public func enqueueEnd(_ tracks: [Track]) {
        guard !tracks.isEmpty else { return }
        let wasEmpty = queue.trackIds.isEmpty
        queue.append(tracks.map(\.id))
        if wasEmpty {
            loadCurrentTrack(autoPlay: true, startPositionMs: 0)
        }
        persistState()
    }

    public func moveQueueItems(from source: IndexSet, to destination: Int) {
        queue.move(from: source, to: destination)
        persistState()
    }

    public func removeQueueItem(at index: Int) {
        let wasCurrent = queue.remove(at: index)
        if queue.trackIds.isEmpty {
            stopAndClear()
        } else if wasCurrent {
            loadCurrentTrack(autoPlay: isPlaying, startPositionMs: 0)
        }
        persistState()
    }

    public func stopAndClear() {
        if let track = currentTrack, settings.reportPlayback {
            report("Stopped", track: track, paused: true)
        }
        player.pause()
        player.replaceCurrentItem(with: nil)
        queue.clear()
        isPlaying = false
        isBuffering = false
        positionMs = 0
        durationMs = 0
        currentLyrics = []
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

    // MARK: - Internal Track Loading

    private func loadCurrentTrack(autoPlay: Bool, startPositionMs: Int64) {
        guard let track = currentTrack else {
            player.pause()
            player.replaceCurrentItem(with: nil)
            isPlaying = false
            return
        }

        let localURL = cache.localFileURL(for: track)
        let targetURL: URL?
        if let localURL {
            targetURL = localURL
            currentItemIsTranscoded = false
        } else {
            let maxBitrate = settings.streamQuality.bitrate
            targetURL = client.streamURL(trackId: track.id, maxBitrate: maxBitrate)
            currentItemIsTranscoded = (maxBitrate != nil)
            // 边听边存
            cache.cacheInBackgroundIfNeeded(track: track)
        }

        guard let url = targetURL else { return }

        playSessionId = UUID().uuidString
        lastReportedSec = -1
        hasBumpedCurrentTrack = false
        durationMs = track.durationMs
        positionMs = startPositionMs

        let item = AVPlayerItem(url: url)
        player.replaceCurrentItem(with: item)
        if startPositionMs > 0 {
            let cm = CMTime(value: startPositionMs, timescale: 1000)
            player.seek(to: cm, toleranceBefore: .zero, toleranceAfter: .zero)
        }
        if autoPlay {
            player.playImmediately(atRate: playbackRate)
            isPlaying = true
            if settings.reportPlayback {
                report("Start", track: track, paused: false)
            }
        } else {
            player.pause()
            isPlaying = false
        }

        loadLyrics(for: track)
        loadNowPlayingArtwork(for: track)
        updateNowPlayingInfo()
    }

    private func loadLyrics(for track: Track) {
        lyricsTask?.cancel()
        currentLyrics = []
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
            self.lyricsLoading = false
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

    private func report(_ kind: String, track: Track, paused: Bool) {
        let pos = positionMs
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

    private nonisolated static func seekPlayer(_ player: AVPlayer, to time: CMTime, completion: @escaping @Sendable () -> Void) {
        player.seek(to: time, toleranceBefore: .zero, toleranceAfter: .zero) { _ in
            completion()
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
