import Foundation
import Testing
@testable import SpindleCore

private struct DeterministicRNG: RandomNumberGenerator {
    private var state: UInt64

    init(seed: UInt64) {
        self.state = seed == 0 ? 0x9E3779B97F4A7C15 : seed
    }

    mutating func next() -> UInt64 {
        state &+= 0x9E3779B97F4A7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58476D1CE4E5B9
        z = (z ^ (z >> 27)) &* 0x94D049BB133111EB
        return z ^ (z >> 31)
    }

    mutating func nextDouble() -> Double {
        Double(next() & 0x1F_FFFF_FFFF_FFFF) / Double(0x20_0000_0000_0000)
    }
}

/// 模拟 Emby 服务端（含条目重新编号和 m3u8 二次载入覆盖竞态）
private actor FakeEmbyServer: PlaylistRemote {
    private var rng: DeterministicRNG
    private let lossRate: Double
    var items: [String]
    var calls: Int = 0
    private var epoch: Int = 0
    private var revertTo: [String]?
    private var readsUntilRevert: Int = 0

    init(initial: [String], lossRate: Double = 0.0, seed: UInt64 = 1) {
        self.items = initial
        self.lossRate = lossRate
        self.rng = DeterministicRNG(seed: seed)
    }

    private func renumber() -> [PlaylistEntry] {
        items.enumerated().map { PlaylistEntry(entryId: "\(epoch)_\($0.offset)", trackId: $0.element) }
    }

    func entries(playlistId: String) async throws -> [PlaylistEntry] {
        let snap = renumber()
        if let target = revertTo {
            readsUntilRevert -= 1
            if readsUntilRevert <= 0 {
                items = target
                epoch += 1
                revertTo = nil
            }
        }
        return snap
    }

    func pause(ms: UInt64) async throws {}

    private func indexOf(_ entryId: String) -> Int {
        let parts = entryId.split(separator: "_")
        precondition(Int(parts[0]) == epoch, "stale entry id \(entryId)")
        return Int(parts[1])!
    }

    private func mutate(_ block: () -> Void) {
        calls += 1
        let before = items
        block()
        epoch += 1
        if rng.nextDouble() < lossRate {
            revertTo = before
            readsUntilRevert = 1
        }
    }

    func add(playlistId: String, trackIds: [String]) async throws {
        mutate { items.append(contentsOf: trackIds) }
    }

    func remove(playlistId: String, entryIds: [String]) async throws {
        mutate {
            let indices = entryIds.map(indexOf).sorted(by: >)
            for idx in indices { items.remove(at: idx) }
        }
    }

    func move(playlistId: String, entryId: String, newIndex: Int) async throws {
        mutate {
            let item = items.remove(at: indexOf(entryId))
            items.insert(item, at: newIndex)
        }
    }
}

@Suite("SpindleCore 核心逻辑测试")
struct SpindleCoreTests {

    @Test("planMoves 对随机排列（含重复曲目）总能精确收敛")
    func planMovesRandomPermutations() {
        var rng = DeterministicRNG(seed: 42)
        for _ in 0..<400 {
            let n = Int.random(in: 0..<40, using: &rng)
            let cur = (0..<n).map { _ in "t\(Int.random(in: 0..<15, using: &rng))" }
            let tgt = cur.shuffled(using: &rng)
            let moves = PlaylistReconcile.planMoves(current: cur, target: tgt)
            var sim = cur
            for (f, t) in moves {
                let x = sim.remove(at: f)
                sim.insert(x, at: t)
            }
            #expect(sim == tgt)
        }
    }

    @Test("单首拖动仅需 1 次移动")
    func singleDragIsOneMove() {
        let cur = ["a", "b", "c", "d", "e"]
        #expect(PlaylistReconcile.planMoves(current: cur, target: ["b", "c", "d", "e", "a"]).count == 1)
        #expect(PlaylistReconcile.planMoves(current: cur, target: ["a", "d", "b", "c", "e"]).count == 1)
    }

    @Test("三方合并保留远端新增与远端删除")
    func mergeKeepsRemoteChanges() {
        let base = ["a", "b", "c"]
        let server = ["a", "c", "x"]
        let desired = ["c", "b", "a", "y"]
        #expect(PlaylistReconcile.merge(base: base, server: server, desired: desired) == ["c", "a", "y", "x"])
    }

    @Test("大歌单整体重排仅需 2 次写入")
    func fullResortIsTwoWrites() async throws {
        var rng = DeterministicRNG(seed: 9)
        let start = (0..<225).map { "t\($0)" }
        let desired = start.shuffled(using: &rng)
        let fake = FakeEmbyServer(initial: start)
        let result = try await PlaylistReconcile.reconcile(remote: fake, playlistId: "p", base: start, desired: desired)
        #expect(await fake.items == desired)
        #expect(result.map(\.trackId) == desired)
        #expect(await fake.calls == 2)
    }

    @Test("模拟 m3u8 二次载入丢写竞态时仍能收敛或安全保留重试状态")
    func lostWritesStillConverge() async throws {
        for round in 0..<120 {
            var rng = DeterministicRNG(seed: UInt64(round + 1))
            let n = Int.random(in: 0..<180, using: &rng)
            let start = (0..<n).map { _ in "t\(Int.random(in: 0..<300, using: &rng))" }
            let dropCount = min(start.count, Int.random(in: 0..<3, using: &rng))
            let addCount = Int.random(in: 0..<3, using: &rng)
            let desired = Array(start.shuffled(using: &rng).dropFirst(dropCount)) + (0..<addCount).map { "n\($0)" }

            let fake = FakeEmbyServer(initial: start, lossRate: 0.3, seed: UInt64(round + 1000))
            do {
                let res = try await PlaylistReconcile.reconcile(remote: fake, playlistId: "p", base: start, desired: desired)
                #expect(await fake.items == desired)
                #expect(res.map(\.trackId) == desired)
            } catch let e as ReconcileException {
                #expect(await fake.items == e.server)
                let retryServer = FakeEmbyServer(initial: await fake.items)
                let retried = try await PlaylistReconcile.reconcile(remote: retryServer, playlistId: "p", base: e.server, desired: e.target)
                #expect(retried.map(\.trackId) == desired)
            }
        }
    }

    @Test("智能歌单 AND / OR、数值、天数、收藏与数量上限")
    func smartPlaylistRules() {
        let now: Int64 = 100 * 86_400_000
        let tracks = [
            Track(id: "1", name: "A", artists: ["Ave Mujica"], genres: ["J-Pop"], year: 2024, dateCreated: now - 2 * 86_400_000, codec: "flac", playCount: 10, favorite: true),
            Track(id: "2", name: "B", artists: ["MyGO"], genres: ["Anime"], year: 2023, dateCreated: now - 40 * 86_400_000, codec: "mp3", playCount: 0, favorite: false),
            Track(id: "3", name: "C", artists: ["Ave Mujica"], genres: ["Anime"], year: 2025, dateCreated: now - 10 * 86_400_000, codec: "flac", playCount: 3, favorite: false, lastPlayed: now - 86_400_000),
        ]

        let rules = [
            SmartRule(field: .artist, op: .contains, value: "mujica"),
            SmartRule(field: .genre, op: .equals, value: "anime"),
        ]
        #expect(SmartPlaylist(name: "x", rules: rules, matchAll: true, sort: .title).evaluate(tracks: tracks, nowMs: now).map(\.id) == ["3"])
        #expect(SmartPlaylist(name: "x", rules: rules, matchAll: false, sort: .title).evaluate(tracks: tracks, nowMs: now).map(\.id) == ["1", "2", "3"])

        #expect(SmartPlaylist(name: "x", rules: [SmartRule(field: .playCount, op: .atLeast, value: "1")], sort: .title).evaluate(tracks: tracks, nowMs: now).map(\.id) == ["1", "3"])
        #expect(SmartPlaylist(name: "x", rules: [SmartRule(field: .added, op: .within, value: "30")], sort: .title).evaluate(tracks: tracks, nowMs: now).map(\.id) == ["1", "3"])
        #expect(SmartPlaylist(name: "x", rules: [SmartRule(field: .lastPlayed, op: .notWithin, value: "7")], sort: .title).evaluate(tracks: tracks, nowMs: now).map(\.id) == ["1", "2"])
        #expect(SmartPlaylist(name: "x", rules: [SmartRule(field: .favorite, op: .isTrue)], sort: .title).evaluate(tracks: tracks, nowMs: now).map(\.id) == ["1"])
        #expect(SmartPlaylist(name: "x", rules: [SmartRule(field: .codec, op: .equals, value: "FLAC")], sort: .year, descending: true, limit: 1).evaluate(tracks: tracks, nowMs: now).map(\.id) == ["3"])
    }

    @Test("真随机队列：打乱当前置顶、随机期间加歌不丢、关闭随机精确还原")
    func playbackQueueShuffleAndRestore() {
        var q = PlaybackQueue()
        q.setQueue(ids: ["a", "b", "c", "d", "e"], startIndex: 2)
        #expect(q.currentTrackId == "c")

        q.setShuffle(true)
        #expect(q.currentIndex == 0)
        #expect(q.currentTrackId == "c")
        #expect(Set(q.trackIds) == Set(["a", "b", "c", "d", "e"]))

        // 随机期间「下一首播放」与「末尾追加」
        q.playNext(["x"])
        q.append(["y"])
        #expect(q.trackIds[1] == "x")
        #expect(q.trackIds.last == "y")

        q.setShuffle(false)
        #expect(q.trackIds == ["a", "b", "c", "x", "d", "e", "y"])
        #expect(q.currentTrackId == "c")
        #expect(q.currentIndex == 2)
    }

    @Test("Emby URL 规范化与 ISO 日期解析")
    func embyHelpers() {
        #expect(EmbyClient.normalizeServerUrl("emby.example.com/") == "https://emby.example.com/emby")
        #expect(EmbyClient.normalizeServerUrl("http://192.168.1.10:8096") == "http://192.168.1.10:8096/emby")
        #expect(EmbyClient.normalizeServerUrl("https://emby.example.com/emby/") == "https://emby.example.com/emby")
        #expect(EmbyClient.parseDateMs("2025-03-01T12:00:00.1234567Z") > 0)
        #expect(EmbyClient.parseDateMs("2025-03-01T12:00:00Z") > 0)
    }
}
