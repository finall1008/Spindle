import Darwin
import Foundation
import Testing
@testable import SpindleCore

@Suite("音频引擎、均衡器、代理与状态栏歌词测试")
struct AudioAndEqualizerTests {

    // MARK: - EqualizerConfig & mpv lavfi

    @Test("EqualizerBands 与 9 种预设与 Android 端完全对齐")
    func equalizerConstantsAndPresets() {
        #expect(EqualizerBands.frequencies == [31, 62, 125, 250, 500, 1_000, 2_000, 4_000, 8_000, 16_000])
        #expect(EqualizerBands.labels == ["31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"])
        #expect(EqualizerBands.count == 10)
        #expect(EqualizerBands.minDb == -12)
        #expect(EqualizerBands.maxDb == 12)
        #expect(EqualizerBands.preampMinDb == -12)
        #expect(EqualizerBands.preampMaxDb == 12)
        #expect(EqualizerBands.stepDb == 0.5)

        #expect(EqualizerPreset.allCases.count == 9)
        #expect(EqualizerPreset.custom.gains.isEmpty)
        #expect(EqualizerPreset.flat.gains == [0, 0, 0, 0, 0, 0, 0, 0, 0, 0])
        #expect(EqualizerPreset.pop.gains == [-1, 2, 4, 3, 0, -1, -1, 1, 2, 2])
        #expect(EqualizerPreset.rock.gains == [5, 4, 2, -1, -2, -1, 2, 4, 5, 5])
        #expect(EqualizerPreset.jazz.gains == [3, 2, 1, 2, -1, -1, 1, 2, 3, 4])
        #expect(EqualizerPreset.classical.gains == [4, 3, 1, 0, -1, -1, 0, 2, 3, 4])
        #expect(EqualizerPreset.vocal.gains == [-2, -2, -1, 2, 4, 4, 3, 1, 0, 0])
        #expect(EqualizerPreset.bass.gains == [7, 6, 4, 2, 0, -1, -2, -2, -1, 0])
        #expect(EqualizerPreset.treble.gains == [0, 0, -1, -1, 0, 2, 4, 5, 6, 6])
    }

    @Test("EqualizerConfig 规范化、操作链、平坦检测与 dB 格式化")
    func equalizerConfigNormalizationAndOperations() {
        let dirty = EqualizerConfig(
            enabled: true,
            gains: [15.4, -14.2, 1.26, -0.1],
            preampDb: 13.7,
            preset: .flat
        ).normalized()

        #expect(dirty.gains.count == 10)
        #expect(dirty.gains[0] == 12)
        #expect(dirty.gains[1] == -12)
        #expect(dirty.gains[2] == 1.5)
        #expect(dirty.gains[3] == 0)
        #expect(dirty.gains[4] == 0)
        #expect(dirty.preampDb == 12)
        #expect(dirty.preset == .custom)
        #expect(!dirty.isFlat)
        #expect(dirty.summary == "自定义")

        let rock = EqualizerConfig().withEnabled(true).withPreset(.rock)
        #expect(rock.gains == EqualizerPreset.rock.gains)
        #expect(rock.preset == .rock)
        #expect(rock.summary == "摇滚")

        let customFromRock = rock.withPreset(.custom)
        #expect(customFromRock.gains == EqualizerPreset.rock.gains)
        #expect(customFromRock.preset == .custom)

        let tweaked = EqualizerConfig().withEnabled(true).withGain(index: 0, db: 3.3).withPreamp(-2.26)
        #expect(tweaked.gains[0] == 3.5)
        #expect(tweaked.preampDb == -2.5)
        #expect(tweaked.preset == .custom)

        let outOfBounds = tweaked.withGain(index: 99, db: 5)
        #expect(outOfBounds == tweaked)

        let reset = tweaked.reset()
        #expect(reset.isFlat)
        #expect(reset.preset == .flat)
        #expect(reset.preampDb == 0)
        #expect(reset.enabled == true)
        #expect(reset.withEnabled(false).summary == "关闭")

        #expect(formatDb(0) == "0.0 dB")
        #expect(formatDb(-0.01) == "0.0 dB")
        #expect(formatDb(2.5) == "+2.5 dB")
        #expect(formatDb(-3.0) == "-3.0 dB")
    }

    @Test("mpvAudioFilterString 生成正确的 lavfi 滤镜链")
    func mpvAudioFilterGeneration() {
        // 关闭或平坦时返回空字符串
        #expect(mpvAudioFilterString(for: EqualizerConfig()) == "")
        #expect(mpvAudioFilterString(for: EqualizerConfig(enabled: true)) == "")
        #expect(mpvAudioFilterString(for: EqualizerConfig(enabled: false, gains: EqualizerPreset.rock.gains, preampDb: 3, preset: .rock)) == "")

        // 仅前级增益
        let preampOnly = EqualizerConfig(enabled: true, preampDb: -2.5)
        #expect(mpvAudioFilterString(for: preampOnly) == "lavfi=[volume=-2.5dB,alimiter=limit=0.98:attack=5:release=50:level=disabled]")

        // 前级 + 指定频段（零增益频段应跳过）
        let custom = EqualizerConfig(enabled: true)
            .withPreamp(1.5)
            .withGain(index: 0, db: 4.0)
            .withGain(index: 5, db: -1.5)
        #expect(
            mpvAudioFilterString(for: custom) ==
            "lavfi=[volume=1.5dB,equalizer=f=31:t=q:w=1.41:g=4,equalizer=f=1000:t=q:w=1.41:g=-1.5,alimiter=limit=0.98:attack=5:release=50:level=disabled]"
        )
    }

    // MARK: - SettingsStore Legacy Compatibility

    @Test("SettingsStore 兼容旧版 settings.json 并持久化新字段")
    @MainActor
    func settingsStoreLegacyMigrationAndRoundTrip() throws {
        let tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("spindle-settings-test-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: tempDir) }

        // 构造不含新增 4 个字段的旧版 settings.json
        let legacyJSON = """
        {
          "deviceId": "legacy-mac-001",
          "streamQuality": 1,
          "syncInterval": 3,
          "cacheSizeMb": 1024,
          "appearanceMode": 2,
          "blurEnabled": false,
          "reportPlayback": false,
          "pinnedPlaylists": ["p1", "p2"],
          "volume": 0.6,
          "playbackRate": 1.25
        }
        """
        let settingsURL = tempDir.appendingPathComponent("settings.json")
        try Data(legacyJSON.utf8).write(to: settingsURL)

        let store = SettingsStore(appSupportDir: tempDir)
        #expect(store.deviceId == "legacy-mac-001")
        #expect(store.streamQuality == .high)
        #expect(store.syncInterval == .h6)
        #expect(store.cacheSizeMb == 1024)
        #expect(store.appearanceMode == .dark)
        #expect(store.blurEnabled == false)
        #expect(store.reportPlayback == false)
        #expect(store.pinnedPlaylists == ["p1", "p2"])
        #expect(abs(store.volume - 0.6) < 0.001)
        #expect(abs(store.playbackRate - 1.25) < 0.001)

        // 新字段安全回退默认值
        #expect(store.equalizer == EqualizerConfig())
        #expect(store.replayGainMode == .off)
        #expect(store.replayGainFallbackDb == 0)
        #expect(store.menuBarLyricsEnabled == false)

        // 修改新字段并二次加载校验持久化
        store.equalizer = EqualizerConfig().withEnabled(true).withPreset(.vocal).withPreamp(-1.5)
        store.replayGainMode = .album
        store.replayGainFallbackDb = -3
        store.menuBarLyricsEnabled = true

        let reloaded = SettingsStore(appSupportDir: tempDir)
        #expect(reloaded.equalizer.enabled == true)
        #expect(reloaded.equalizer.preset == .vocal)
        #expect(reloaded.equalizer.gains == EqualizerPreset.vocal.gains)
        #expect(reloaded.equalizer.preampDb == -1.5)
        #expect(reloaded.replayGainMode == .album)
        #expect(reloaded.replayGainFallbackDb == -3)
        #expect(reloaded.menuBarLyricsEnabled == true)
    }

    // MARK: - MenuBarLyrics

    @Test("MenuBarLyrics 正确构建切换点（排序、双语去重、空行间奏、无时间戳过滤）")
    func menuBarLyricsBuildCues() {
        // 无时间戳纯文本歌词返回空
        let untimed = [LyricLine(id: 0, timeMs: nil, text: "纯文本")]
        #expect(MenuBarLyrics.buildCues(untimed).isEmpty)

        // 全部为空行时返回空
        let allEmpty = [LyricLine(id: 0, timeMs: 1000, text: "   ")]
        #expect(MenuBarLyrics.buildCues(allEmpty).isEmpty)

        // 乱序 + 双语同时间戳 + 间奏空行
        let lines = [
            LyricLine(id: 0, timeMs: 5_000, text: "   "),
            LyricLine(id: 1, timeMs: 2_000, text: "  第一句原词 "),
            LyricLine(id: 2, timeMs: 2_000, text: "第一句译文"),
            LyricLine(id: 3, timeMs: 1_000, text: ""),
            LyricLine(id: 4, timeMs: 1_000, text: "前奏后首句"),
            LyricLine(id: 5, timeMs: 8_000, text: "尾声"),
            LyricLine(id: 6, timeMs: nil, text: "忽略无时间戳行"),
        ]
        let cues = MenuBarLyrics.buildCues(lines)
        #expect(cues == [
            LyricCue(timeMs: 1_000, text: "前奏后首句"),
            LyricCue(timeMs: 2_000, text: "第一句原词"),
            LyricCue(timeMs: 5_000, text: nil),
            LyricCue(timeMs: 8_000, text: "尾声"),
        ])
    }

    @Test("MenuBarLyrics 按 150ms 提前量、倍速和延迟上下限精确求值")
    func menuBarLyricsEvaluate() {
        let cues = [
            LyricCue(timeMs: 1_000, text: "A"),
            LyricCue(timeMs: 1_200, text: "B"),
            LyricCue(timeMs: 5_000, text: nil),
            LyricCue(timeMs: 9_000, text: "C"),
        ]

        // 尚未到第一句（effectivePos = 150，距 1000 差 850ms）
        let before = MenuBarLyrics.evaluate(cues: cues, positionMs: 0, speed: 1.0)
        #expect(before == MenuBarLyrics.Evaluation(text: nil, nextDelayMs: 850))

        // 提前 150ms 触发第一句（pos=850 -> effective=1000，距 1200 差 200ms）
        let onLead = MenuBarLyrics.evaluate(cues: cues, positionMs: 850, speed: 1.0)
        #expect(onLead == MenuBarLyrics.Evaluation(text: "A", nextDelayMs: 200))

        // 2 倍速下等待减半（200 / 2 = 100ms）
        let fast = MenuBarLyrics.evaluate(cues: cues, positionMs: 850, speed: 2.0)
        #expect(fast == MenuBarLyrics.Evaluation(text: "A", nextDelayMs: 100))

        // 极短间隔钳制到 minDelayMs = 30
        let tiny = MenuBarLyrics.evaluate(cues: cues, positionMs: 1_045, speed: 2.0)
        #expect(tiny == MenuBarLyrics.Evaluation(text: "A", nextDelayMs: 30))

        // 间奏段 text == nil，超长等待钳制到 maxDelayMs = 2000
        let interlude = MenuBarLyrics.evaluate(cues: cues, positionMs: 5_000, speed: 1.0)
        #expect(interlude == MenuBarLyrics.Evaluation(text: nil, nextDelayMs: 2_000))

        // 最后一句之后 nextDelayMs == nil
        let last = MenuBarLyrics.evaluate(cues: cues, positionMs: 9_000, speed: 1.0)
        #expect(last == MenuBarLyrics.Evaluation(text: "C", nextDelayMs: nil))
    }

    // MARK: - StreamCacheProxy

    @Test("StreamCacheProxy 解析 Range/Content-Range 并完成单流边听边存与 LRU 裁剪")
    func streamCacheProxySingleStreamAndRange() async throws {
        #expect(StreamCacheProxy.parseByteRange("bytes=0-9", totalLength: 100)?.start == 0)
        #expect(StreamCacheProxy.parseByteRange("bytes=0-9", totalLength: 100)?.end == 9)
        #expect(StreamCacheProxy.parseByteRange("bytes=50-", totalLength: 100)?.start == 50)
        #expect(StreamCacheProxy.parseByteRange("bytes=50-", totalLength: 100)?.end == 99)
        #expect(StreamCacheProxy.parseByteRange("bytes=-10", totalLength: 100)?.start == 90)
        #expect(StreamCacheProxy.parseByteRange("bytes=200-300", totalLength: 100) == nil)

        let cr = StreamCacheProxy.parseContentRange("bytes 0-99/100")
        #expect(cr?.start == 0)
        #expect(cr?.end == 99)
        #expect(cr?.total == 100)

        // 起一个最小本地测试上游服务器
        let payload = Data((0..<8192).map { UInt8($0 % 251) })
        let upstream = try LocalTestHTTPServer(payload: payload)
        defer { upstream.stop() }

        let cacheDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("spindle-proxy-test-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: cacheDir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: cacheDir) }

        let proxy = StreamCacheProxy()
        defer { proxy.stop() }
        #expect(proxy.isRunning)

        let cachedFlag = LockedFlag()
        let maybeProxyURL = proxy.proxyURL(
            trackId: "track_proxy_1",
            fileExtension: "flac",
            upstreamURL: upstream.url,
            cacheDir: cacheDir,
            maxCacheBytes: 1024 * 1024,
            onCached: { cachedFlag.setTrue() }
        )
        let proxyURL = try #require(maybeProxyURL)

        // 模拟 libmpv 首次带 Range: bytes=0- 拉取全曲（返回 206 bytes 0-(N-1)/N）
        var req = URLRequest(url: proxyURL)
        req.setValue("bytes=0-", forHTTPHeaderField: "Range")
        let (data, resp) = try await URLSession.shared.data(for: req)
        let httpResp = try #require(resp as? HTTPURLResponse)
        #expect(httpResp.statusCode == 206)
        #expect(data == payload)

        // 等待异步落盘回调完成
        for _ in 0..<40 where !cachedFlag.value {
            try await Task.sleep(nanoseconds: 25_000_000)
        }
        #expect(cachedFlag.value)

        let cachedFile = cacheDir.appendingPathComponent("track_proxy_1.flac")
        #expect(FileManager.default.fileExists(atPath: cachedFile.path))
        #expect(try Data(contentsOf: cachedFile) == payload)
        #expect(upstream.requestCount == 1)

        // 再次请求子 Range，应直接命中本地缓存文件而不增加上游请求次数
        var rangeReq = URLRequest(url: proxyURL)
        rangeReq.setValue("bytes=100-199", forHTTPHeaderField: "Range")
        let (slice, sliceResp) = try await URLSession.shared.data(for: rangeReq)
        let sliceHTTP = try #require(sliceResp as? HTTPURLResponse)
        #expect(sliceHTTP.statusCode == 206)
        #expect(slice == payload.subdata(in: 100..<200))
        #expect(upstream.requestCount == 1)
    }

    // MARK: - MpvPlayerBackend Smoke Test

    @Test("MpvPlayerBackend 实例初始化、EQ lavfi 滤镜图与 ReplayGain 属性下发冒烟测试")
    func mpvBackendSmokeTest() throws {
        let backend = try MpvPlayerBackend()
        defer { backend.shutdown() }

        #expect(backend.isInitialized)
        #expect(backend.getPropertyString("vo") == "null")
        #expect(backend.getPropertyString("ao") == "coreaudio")
        #expect(backend.getPropertyString("gapless-audio") == "yes")
        #expect(backend.getPropertyString("audio-client-name") == "Spindle")

        // 下发 EQ（开启 + 流行预设 + 前级 -1.5 dB）
        let eq = EqualizerConfig().withEnabled(true).withPreset(.pop).withPreamp(-1.5)
        let afErr = backend.applyEqualizer(eq)
        #expect(afErr >= 0)
        let appliedAf = backend.getPropertyString("af") ?? ""
        #expect(appliedAf.contains("volume=-1.5dB"))
        #expect(appliedAf.contains("equalizer=f=31:t=q:w=1.41:g=-1"))
        if MpvPlayerBackend.supportsLavfiLimiter {
            #expect(appliedAf.contains("alimiter=limit=0.98:attack=5:release=50:level=disabled"))
        } else {
            #expect(!appliedAf.contains("alimiter="))
        }

        // 下发 ReplayGain（对齐 Android -14 LUFS 的 4 dB preamp）
        backend.applyReplayGain(mode: .album, preampDb: 4.0, fallbackDb: -3, clip: false)
        #expect(backend.getPropertyString("replaygain") == "album")
        #expect(backend.getPropertyDouble("replaygain-preamp") == 4.0)
        #expect(backend.getPropertyDouble("replaygain-fallback") == -3.0)
        #expect(backend.getPropertyFlag("replaygain-clip") == false)

        // 关闭 EQ 后 af 应清空
        #expect(backend.applyEqualizer(eq.withEnabled(false)) >= 0)
        #expect((backend.getPropertyString("af") ?? "").isEmpty)
    }

    @Test("MpvPlayerBackend 实播静音 WAV 验证 FFmpeg lavfi/equalizer/alimiter 可运行")
    func mpvBackendLavfiPlaybackVerification() async throws {
        let wavURL = FileManager.default.temporaryDirectory
            .appendingPathComponent("spindle-silence-\(UUID().uuidString).wav")
        try Self.writeSilentWav(to: wavURL, durationSec: 0.25)
        defer { try? FileManager.default.removeItem(at: wavURL) }

        let backend = try MpvPlayerBackend()
        defer { backend.shutdown() }

        // 使用 ao=null 避免测试环境音频设备干扰，同时完整激活 libavfilter 图
        #expect(backend.setPropertyStringSync("ao", "null") >= 0)
        let eq = EqualizerConfig().withEnabled(true).withPreset(.rock).withPreamp(-1.0)
        #expect(backend.applyEqualizer(eq) >= 0)

        let loaded = LockedFlag()
        let eofReached = LockedFlag()
        let hadError = LockedFlag()
        backend.onEvent = { event in
            switch event {
            case .fileLoaded:
                loaded.setTrue()
            case .trackEnded(_, _, .eof):
                eofReached.setTrue()
            case .trackEnded(_, _, .error):
                hadError.setTrue()
            default:
                break
            }
        }

        backend.load(url: wavURL, startPositionMs: 0, autoPlay: true)
        for _ in 0..<80 where !eofReached.value && !hadError.value {
            try await Task.sleep(nanoseconds: 25_000_000)
        }
        #expect(loaded.value)
        #expect(!hadError.value)
        #expect(eofReached.value)
    }

    @Test("MpvPlayerBackend 预挂下一首后自然触发 gaplessTransition 并连续播完")
    func mpvBackendGaplessTransitionVerification() async throws {
        let wavA = FileManager.default.temporaryDirectory
            .appendingPathComponent("spindle-gapless-a-\(UUID().uuidString).wav")
        let wavB = FileManager.default.temporaryDirectory
            .appendingPathComponent("spindle-gapless-b-\(UUID().uuidString).wav")
        try Self.writeSilentWav(to: wavA, durationSec: 0.2)
        try Self.writeSilentWav(to: wavB, durationSec: 0.2)
        defer {
            try? FileManager.default.removeItem(at: wavA)
            try? FileManager.default.removeItem(at: wavB)
        }

        let backend = try MpvPlayerBackend()
        defer { backend.shutdown() }
        #expect(backend.setPropertyStringSync("ao", "null") >= 0)

        let transitioned = LockedFlag()
        let finalEof = LockedFlag()
        let hadError = LockedFlag()
        backend.onEvent = { event in
            switch event {
            case .gaplessTransition(_, _, let fromTok, let toTok):
                if fromTok == 101 && toTok == 102 {
                    transitioned.setTrue()
                }
            case .trackEnded(_, let tok, .eof):
                if tok == 102 {
                    finalEof.setTrue()
                }
            case .trackEnded(_, _, .error):
                hadError.setTrue()
            default:
                break
            }
        }

        backend.load(url: wavA, startPositionMs: 0, autoPlay: true, token: 101)
        backend.setNextTrack(url: wavB, token: 102)

        for _ in 0..<120 where !finalEof.value && !hadError.value {
            try await Task.sleep(nanoseconds: 25_000_000)
        }
        #expect(!hadError.value)
        #expect(transitioned.value)
        #expect(finalEof.value)
    }

    // MARK: - AudioPlayerEngine Queue / Seek / Sleep Timer

    @Test("AudioPlayerEngine 支持 clearUpcomingQueue、seek 上限钳制与 sleepRemainingMinutes")
    @MainActor
    func audioPlayerEngineDetails() throws {
        let tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("spindle-engine-test-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: tempDir) }

        let settings = SettingsStore(appSupportDir: tempDir)
        let client = EmbyClient(deviceId: settings.deviceId)
        let library = LibraryRepository(directory: tempDir, client: client)
        let cache = AudioCacheManager(directory: tempDir, client: client, settings: settings)
        let artwork = ArtworkLoader(directory: tempDir)

        let engine = AudioPlayerEngine(
            directory: tempDir,
            client: client,
            library: library,
            settings: settings,
            cache: cache,
            artwork: artwork
        )
        defer { engine.stopAndClear() }

        // sleepRemainingMinutes 向上取整
        #expect(engine.sleepRemainingMinutes == nil)
        engine.setSleepTimer(minutes: 15)
        #expect(engine.sleepRemainingMinutes == 15)
        engine.setSleepTimer(minutes: nil)
        #expect(engine.sleepRemainingMinutes == nil)

        // seek 负值钳制到 0
        engine.seek(toMs: -5000)
        #expect(engine.positionMs == 0)

        // 构造含 3 首本地 WAV 的曲库并测试 clearUpcomingQueue 与 seek 上限钳制
        let wavA = tempDir.appendingPathComponent("t1.wav")
        try Self.writeSilentWav(to: wavA, durationSec: 1.0)
        let tracks = [
            Track(id: "t1", name: "Song 1", durationMs: 60_000, container: "wav"),
            Track(id: "t2", name: "Song 2", durationMs: 90_000, container: "wav"),
            Track(id: "t3", name: "Song 3", durationMs: 120_000, container: "wav"),
        ]
        // 把 t1 放进 stream-cache 目录模拟本地命中，避免发网络请求
        let cacheDir = tempDir.appendingPathComponent("stream-cache", isDirectory: true)
        try FileManager.default.createDirectory(at: cacheDir, withIntermediateDirectories: true)
        try FileManager.default.copyItem(at: wavA, to: cacheDir.appendingPathComponent("t1.wav"))

        // 写入 library/library.json 让 library 认识这 3 首歌
        let libraryDir = tempDir.appendingPathComponent("library", isDirectory: true)
        try FileManager.default.createDirectory(at: libraryDir, withIntermediateDirectories: true)
        let snap = LibrarySnapshot(
            tracks: Dictionary(uniqueKeysWithValues: tracks.map { ($0.id, $0) }),
            schema: LibrarySnapshot.currentSchema
        )
        let snapData = try JSONEncoder().encode(snap)
        try snapData.write(to: libraryDir.appendingPathComponent("library.json"))
        library.load()

        engine.play(tracks: tracks, startIndex: 0, shuffle: false)
        #expect(engine.queue.trackIds == ["t1", "t2", "t3"])
        #expect(engine.queue.currentIndex == 0)

        // seek 上限钳制（durationMs == 60_000）
        engine.seek(toMs: 999_999)
        #expect(engine.positionMs == engine.durationMs)
        #expect(engine.durationMs > 0)

        // clearUpcomingQueue 仅保留当前曲目，清除后续待播项
        engine.clearUpcomingQueue()
        #expect(engine.queue.trackIds == ["t1"])
        #expect(engine.queue.currentIndex == 0)
    }

    // MARK: - Helpers

    private static func writeSilentWav(to url: URL, durationSec: Double, sampleRate: Int = 44100) throws {
        let numSamples = Int(durationSec * Double(sampleRate))
        let channels: UInt16 = 2
        let bitsPerSample: UInt16 = 16
        let dataSize = UInt32(numSamples * Int(channels) * Int(bitsPerSample / 8))
        var data = Data()
        func appendLE<T: FixedWidthInteger>(_ value: T) {
            var le = value.littleEndian
            withUnsafeBytes(of: &le) { data.append(contentsOf: $0) }
        }
        data.append(contentsOf: "RIFF".utf8)
        appendLE(UInt32(36 + dataSize))
        data.append(contentsOf: "WAVE".utf8)
        data.append(contentsOf: "fmt ".utf8)
        appendLE(UInt32(16))
        appendLE(UInt16(1)) // PCM
        appendLE(channels)
        appendLE(UInt32(sampleRate))
        appendLE(UInt32(sampleRate * Int(channels) * Int(bitsPerSample / 8)))
        appendLE(UInt16(channels * (bitsPerSample / 8)))
        appendLE(bitsPerSample)
        data.append(contentsOf: "data".utf8)
        appendLE(dataSize)
        data.append(Data(count: Int(dataSize)))
        try data.write(to: url)
    }
}

private final class LockedFlag: @unchecked Sendable {
    private let lock = NSLock()
    private var flag = false

    var value: Bool { lock.withLock { flag } }
    func setTrue() { lock.withLock { flag = true } }
}

/// 最小本地 HTTP 测试服务器，支持 200 与 206 Range 响应，用于验证 StreamCacheProxy。
private final class LocalTestHTTPServer: @unchecked Sendable {
    private let payload: Data
    private let lock = NSLock()
    private var listenFD: Int32 = -1
    private var _requestCount = 0
    let port: UInt16

    var requestCount: Int { lock.withLock { _requestCount } }
    var url: URL { URL(string: "http://127.0.0.1:\(port)/audio.flac")! }

    init(payload: Data) throws {
        self.payload = payload
        let fd = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { throw NSError(domain: "TestHTTP", code: 1) }
        var yes: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))

        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = 0
        addr.sin_addr = in_addr(s_addr: inet_addr("127.0.0.1"))
        let bindRes = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bindRes == 0, Darwin.listen(fd, 8) == 0 else {
            Darwin.close(fd)
            throw NSError(domain: "TestHTTP", code: 2)
        }
        var bound = sockaddr_in()
        var len = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &bound) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.getsockname(fd, $0, &len)
            }
        }
        self.listenFD = fd
        self.port = UInt16(bigEndian: bound.sin_port)

        DispatchQueue.global(qos: .utility).async { [weak self] in
            self?.serveLoop(fd: fd)
        }
    }

    func stop() {
        let fd = lock.withLock { () -> Int32 in
            let f = listenFD
            listenFD = -1
            return f
        }
        if fd >= 0 {
            Darwin.shutdown(fd, SHUT_RDWR)
            Darwin.close(fd)
        }
    }

    private func serveLoop(fd: Int32) {
        while true {
            var clientAddr = sockaddr_in()
            var len = socklen_t(MemoryLayout<sockaddr_in>.size)
            let cfd = withUnsafeMutablePointer(to: &clientAddr) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    Darwin.accept(fd, $0, &len)
                }
            }
            if cfd < 0 { break }
            lock.withLock { _requestCount += 1 }
            handle(clientFD: cfd)
            Darwin.shutdown(cfd, SHUT_RDWR)
            Darwin.close(cfd)
        }
    }

    private func handle(clientFD: Int32) {
        var buf = [UInt8](repeating: 0, count: 4096)
        let n = Darwin.recv(clientFD, &buf, buf.count, 0)
        guard n > 0, let text = String(bytes: buf[0..<n], encoding: .utf8) else { return }
        let lines = text.components(separatedBy: "\r\n")
        var rangeVal: String?
        for line in lines.dropFirst() {
            if line.lowercased().hasPrefix("range:") {
                rangeVal = String(line.dropFirst("range:".count)).trimmingCharacters(in: .whitespaces)
            }
        }

        let total = Int64(payload.count)
        let response: Data
        if let rangeVal, let parsed = StreamCacheProxy.parseByteRange(rangeVal, totalLength: total) {
            let slice = payload.subdata(in: Int(parsed.start)..<Int(parsed.end + 1))
            let head = "HTTP/1.1 206 Partial Content\r\nContent-Type: audio/flac\r\nAccept-Ranges: bytes\r\nContent-Range: bytes \(parsed.start)-\(parsed.end)/\(total)\r\nContent-Length: \(slice.count)\r\nConnection: close\r\n\r\n"
            response = Data(head.utf8) + slice
        } else {
            let head = "HTTP/1.1 200 OK\r\nContent-Type: audio/flac\r\nAccept-Ranges: bytes\r\nContent-Length: \(total)\r\nConnection: close\r\n\r\n"
            response = Data(head.utf8) + payload
        }

        response.withUnsafeBytes { raw in
            guard let base = raw.baseAddress else { return }
            var offset = 0
            while offset < raw.count {
                let sent = Darwin.send(clientFD, base.advanced(by: offset), raw.count - offset, 0)
                if sent <= 0 { break }
                offset += sent
            }
        }
    }
}
