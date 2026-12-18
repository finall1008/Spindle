import Foundation

public enum RepeatMode: Int, Codable, CaseIterable, Sendable {
    case off = 0
    case all = 1
    case one = 2

    public var next: RepeatMode {
        RepeatMode(rawValue: (rawValue + 1) % 3) ?? .off
    }

    public var label: String {
        switch self {
        case .off: "不循环"
        case .all: "列表循环"
        case .one: "单曲循环"
        }
    }
}

/// 真随机队列状态机：
/// 开随机时真实打乱队列（当前曲目移到队首），关随机时按 originalOrder 精准还原；
/// 随机期间新增的曲目会同步记入 originalOrder，还原后不会丢失。
public struct PlaybackQueue: Codable, Equatable, Sendable {
    public var trackIds: [String]
    public var currentIndex: Int
    public var shuffleEnabled: Bool
    public var originalOrder: [String]?
    public var repeatMode: RepeatMode

    public init(
        trackIds: [String] = [],
        currentIndex: Int = 0,
        shuffleEnabled: Bool = false,
        originalOrder: [String]? = nil,
        repeatMode: RepeatMode = .off
    ) {
        self.trackIds = trackIds
        self.currentIndex = currentIndex
        self.shuffleEnabled = shuffleEnabled
        self.originalOrder = originalOrder
        self.repeatMode = repeatMode
    }

    public var currentTrackId: String? {
        guard trackIds.indices.contains(currentIndex) else { return nil }
        return trackIds[currentIndex]
    }

    public mutating func setQueue(ids: [String], startIndex: Int = 0) {
        trackIds = ids
        currentIndex = ids.isEmpty ? 0 : min(max(0, startIndex), ids.count - 1)
        originalOrder = nil
        if shuffleEnabled {
            shuffleQueue(keepOriginal: false)
        }
    }

    public mutating func setShuffle(_ enabled: Bool) {
        guard enabled != shuffleEnabled else { return }
        shuffleEnabled = enabled
        if enabled {
            shuffleQueue(keepOriginal: false)
        } else {
            restoreQueue()
        }
    }

    public mutating func reshuffle() {
        guard shuffleEnabled else { return }
        shuffleQueue(keepOriginal: true)
    }

    private mutating func shuffleQueue(keepOriginal: Bool) {
        if !keepOriginal || originalOrder == nil {
            originalOrder = trackIds
        }
        guard trackIds.count >= 2 else { return }
        let idx = min(max(0, currentIndex), trackIds.count - 1)
        let cur = trackIds[idx]
        var rest = trackIds
        rest.remove(at: idx)
        rest.shuffle()
        trackIds = [cur] + rest
        currentIndex = 0
    }

    private mutating func restoreQueue() {
        guard let original = originalOrder else { return }
        originalOrder = nil
        guard !trackIds.isEmpty else { return }
        let curId = currentTrackId
        var counts: [String: Int] = [:]
        for id in trackIds { counts[id, default: 0] += 1 }

        var restored: [String] = []
        restored.reserveCapacity(trackIds.count)
        for id in original {
            if let left = counts[id], left > 0 {
                restored.append(id)
                counts[id] = left - 1
            }
        }
        // 随机期间新增且不在 original 的元素（兜底）
        for id in trackIds {
            if let left = counts[id], left > 0 {
                restored.append(id)
                counts[id] = left - 1
            }
        }
        trackIds = restored
        if let curId, let newIdx = trackIds.firstIndex(of: curId) {
            currentIndex = newIdx
        } else {
            currentIndex = 0
        }
    }

    public mutating func append(_ ids: [String]) {
        guard !ids.isEmpty else { return }
        if var orig = originalOrder {
            orig.append(contentsOf: ids)
            originalOrder = orig
        }
        trackIds.append(contentsOf: ids)
    }

    public mutating func playNext(_ ids: [String]) {
        guard !ids.isEmpty else { return }
        if trackIds.isEmpty {
            setQueue(ids: ids, startIndex: 0)
            return
        }
        let insertAt = min(currentIndex + 1, trackIds.count)
        let curId = currentTrackId
        trackIds.insert(contentsOf: ids, at: insertAt)
        if var orig = originalOrder {
            if let curId, let i = orig.firstIndex(of: curId) {
                orig.insert(contentsOf: ids, at: i + 1)
            } else {
                orig.append(contentsOf: ids)
            }
            originalOrder = orig
        }
    }

    public mutating func move(from source: IndexSet, to destination: Int) {
        guard !trackIds.isEmpty else { return }
        let curId = currentTrackId
        let oldCurrentOccurrence = trackIds.prefix(currentIndex + 1).filter { $0 == curId }.count
        trackIds.spindleMove(fromOffsets: source, toOffset: destination)
        if let curId {
            var seen = 0
            for (idx, id) in trackIds.enumerated() where id == curId {
                seen += 1
                if seen == oldCurrentOccurrence {
                    currentIndex = idx
                    break
                }
            }
        }
    }

    @discardableResult
    public mutating func remove(at index: Int) -> Bool {
        guard trackIds.indices.contains(index) else { return false }
        let wasCurrent = (index == currentIndex)
        trackIds.remove(at: index)
        if trackIds.isEmpty {
            currentIndex = 0
            originalOrder = nil
            return wasCurrent
        }
        if index < currentIndex {
            currentIndex -= 1
        } else if currentIndex >= trackIds.count {
            currentIndex = trackIds.count - 1
        }
        return wasCurrent
    }

    public mutating func clear() {
        trackIds = []
        currentIndex = 0
        originalOrder = nil
    }

    public func nextIndex(manual: Bool) -> Int? {
        guard !trackIds.isEmpty else { return nil }
        if !manual && repeatMode == .one {
            return currentIndex
        }
        if currentIndex + 1 < trackIds.count {
            return currentIndex + 1
        }
        if repeatMode == .all || (manual && repeatMode == .one) {
            return 0
        }
        return nil
    }

    public func previousIndex() -> Int? {
        guard !trackIds.isEmpty else { return nil }
        if currentIndex > 0 {
            return currentIndex - 1
        }
        if repeatMode == .all {
            return trackIds.count - 1
        }
        return nil
    }
}
