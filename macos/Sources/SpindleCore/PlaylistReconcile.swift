import Foundation

public struct ReconcileException: LocalizedError, Sendable {
    public let server: [String]
    public let target: [String]

    public init(server: [String], target: [String]) {
        self.server = server
        self.target = target
    }

    public var errorDescription: String? {
        "服务器上的歌单与预期不一致（\(server.count) 首，应为 \(target.count) 首），已保留修改稍后重试"
    }
}

public protocol PlaylistRemote: Sendable {
    func entries(playlistId: String) async throws -> [PlaylistEntry]
    func add(playlistId: String, trackIds: [String]) async throws
    func remove(playlistId: String, entryIds: [String]) async throws
    func move(playlistId: String, entryId: String, newIndex: Int) async throws
    func pause(ms: UInt64) async throws
}

public extension PlaylistRemote {
    func pause(ms: UInt64) async throws {
        try await Task.sleep(nanoseconds: ms * 1_000_000)
    }
}

/// 播放列表的「目标序列对账」：
/// Emby 每次改动播放列表后会按位置重新编号条目 ID，且文件型 m3u8 歌单每次写入后可能二次载入。
/// 本地保存编辑起点 base 与期望序列 desired，写回时先三方合并，再用最少接口调用收敛并校验状态稳定。
public enum PlaylistReconcile {
    public static let maxIncrementalMoves = 3
    public static let addChunk = 1000
    public static let settleMs: UInt64 = 400
    public static let maxRounds = 10

    /// 三方合并：本地期望为主；服务器在 base 之后新增的曲目追加到末尾，服务器上删掉的曲目从期望中去掉。
    public static func merge(base: [String], server: [String], desired: [String]) -> [String] {
        if server == base { return desired }
        let baseCount = counts(base)
        let serverCount = counts(server)
        var result = desired

        for (id, n) in baseCount {
            var removed = n - (serverCount[id] ?? 0)
            while removed > 0 {
                guard let idx = result.lastIndex(of: id) else { break }
                result.remove(at: idx)
                removed -= 1
            }
        }

        // 按 server 出现顺序追加远端新增项，保证确定性
        var addedRemaining: [String: Int] = [:]
        for (id, n) in serverCount {
            let diff = n - (baseCount[id] ?? 0)
            if diff > 0 { addedRemaining[id] = diff }
        }
        for id in server {
            if let left = addedRemaining[id], left > 0 {
                result.append(id)
                addedRemaining[id] = left - 1
            }
        }
        return result
    }

    /// 多重集差：a 中去掉 b 的元素（按数量），返回 a 中多余元素的下标。
    public static func surplusIndices(a: [String], b: [String]) -> [Int] {
        var need = counts(b)
        var surplus: [Int] = []
        for (i, id) in a.enumerated() {
            if let left = need[id], left > 0 {
                need[id] = left - 1
            } else {
                surplus.append(i)
            }
        }
        return surplus
    }

    /// b 中有而 a 中没有的元素（按数量）。
    public static func missing(a: [String], b: [String]) -> [String] {
        var have = counts(a)
        var out: [String] = []
        for id in b {
            if let left = have[id], left > 0 {
                have[id] = left - 1
            } else {
                out.append(id)
            }
        }
        return out
    }

    /// 同一多重集的两个序列之间，按「移除后插入到 newIndex」语义求最少移动步骤。
    public static func planMoves(current: [String], target: [String]) -> [(Int, Int)] {
        precondition(current.count == target.count)
        if current.isEmpty { return [] }

        func tag(_ list: [String]) -> [String] {
            var seen: [String: Int] = [:]
            return list.map { id in
                let k = (seen[id] ?? 0) + 1
                seen[id] = k
                return "\(id)#\(k)"
            }
        }

        var cur = tag(current)
        let tgt = tag(target)
        var targetPos: [String: Int] = [:]
        targetPos.reserveCapacity(tgt.count)
        for (idx, item) in tgt.enumerated() {
            targetPos[item] = idx
        }

        let seq = cur.map { targetPos[$0]! }
        var keep = Set(lisMembers(seq).map { cur[$0] })
        var moves: [(Int, Int)] = []

        for i in tgt.indices {
            let item = tgt[i]
            if keep.contains(item) { continue }
            guard let from = cur.firstIndex(of: item) else { continue }
            cur.remove(at: from)
            let to: Int
            if i == 0 {
                to = 0
            } else {
                to = (cur.firstIndex(of: tgt[i - 1]) ?? -1) + 1
            }
            cur.insert(item, at: to)
            if from != to {
                moves.append((from, to))
            }
            keep.insert(item)
        }

        precondition(cur == tgt)
        return moves
    }

    private static func lisMembers(_ seq: [Int]) -> [Int] {
        if seq.isEmpty { return [] }
        var tailsIdx = Array(repeating: 0, count: seq.count)
        var prev = Array(repeating: -1, count: seq.count)
        var len = 0
        for i in seq.indices {
            var lo = 0
            var hi = len
            while lo < hi {
                let mid = (lo + hi) >> 1
                if seq[tailsIdx[mid]] < seq[i] {
                    lo = mid + 1
                } else {
                    hi = mid
                }
            }
            if lo > 0 { prev[i] = tailsIdx[lo - 1] }
            tailsIdx[lo] = i
            if lo == len { len += 1 }
        }
        var out: [Int] = []
        out.reserveCapacity(len)
        var k = tailsIdx[len - 1]
        while k >= 0 {
            out.append(k)
            k = prev[k]
        }
        return out.reversed()
    }

    private static func counts(_ list: [String]) -> [String: Int] {
        var map: [String: Int] = [:]
        for item in list {
            map[item, default: 0] += 1
        }
        return map
    }

    private static func sameMultiset(_ a: [String], _ b: [String]) -> Bool {
        a.count == b.count && counts(a) == counts(b)
    }

    private static func settled(remote: any PlaylistRemote, playlistId: String) async throws -> [PlaylistEntry] {
        var prev = try await remote.entries(playlistId: playlistId)
        for _ in 0..<12 {
            try await remote.pause(ms: settleMs)
            let cur = try await remote.entries(playlistId: playlistId)
            if cur.map(\.trackId) == prev.map(\.trackId) {
                return cur
            }
            prev = cur
        }
        return prev
    }

    public static func reconcile(
        remote: any PlaylistRemote,
        playlistId: String,
        base: [String],
        desired: [String],
        onProgress: @Sendable (String) -> Void = { _ in }
    ) async throws -> [PlaylistEntry] {
        var entries = try await remote.entries(playlistId: playlistId)
        let target = merge(base: base, server: entries.map(\.trackId), desired: desired)
        let n = target.count

        for _ in 0..<maxRounds {
            let cur = entries.map(\.trackId)
            if cur == target { return entries }

            if cur.count == 2 * n,
               Array(cur.dropFirst(n)) == target,
               sameMultiset(Array(cur.prefix(n)), target) {
                onProgress("整理中")
                try await remote.remove(playlistId: playlistId, entryIds: entries.prefix(n).map(\.entryId))
            } else if sameMultiset(cur, target) {
                let moves = planMoves(current: cur, target: target)
                if moves.count <= maxIncrementalMoves, let first = moves.first {
                    onProgress("调整顺序")
                    try await remote.move(playlistId: playlistId, entryId: entries[first.0].entryId, newIndex: first.1)
                } else {
                    onProgress("重排 \(n) 首")
                    var start = 0
                    var chunkIdx = 0
                    while start < target.count {
                        let end = min(start + addChunk, target.count)
                        if chunkIdx > 0 {
                            _ = try await settled(remote: remote, playlistId: playlistId)
                        }
                        try await remote.add(playlistId: playlistId, trackIds: Array(target[start..<end]))
                        start = end
                        chunkIdx += 1
                    }
                }
            } else {
                let surplus = surplusIndices(a: cur, b: target)
                if !surplus.isEmpty {
                    onProgress("移除 \(surplus.count) 首")
                    try await remote.remove(playlistId: playlistId, entryIds: surplus.map { entries[$0].entryId })
                } else {
                    let miss = missing(a: cur, b: target)
                    onProgress("添加 \(miss.count) 首")
                    var start = 0
                    var chunkIdx = 0
                    while start < miss.count {
                        let end = min(start + addChunk, miss.count)
                        if chunkIdx > 0 {
                            _ = try await settled(remote: remote, playlistId: playlistId)
                        }
                        try await remote.add(playlistId: playlistId, trackIds: Array(miss[start..<end]))
                        start = end
                        chunkIdx += 1
                    }
                }
            }

            entries = try await settled(remote: remote, playlistId: playlistId)
        }

        if entries.map(\.trackId) == target {
            return entries
        }
        throw ReconcileException(server: entries.map(\.trackId), target: target)
    }
}
