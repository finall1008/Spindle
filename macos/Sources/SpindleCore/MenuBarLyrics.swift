import Foundation

public struct LyricCue: Equatable, Sendable {
    public let timeMs: Int64
    public let text: String?

    public init(timeMs: Int64, text: String?) {
        self.timeMs = timeMs
        self.text = text
    }
}

/// 状态栏实时歌词的时间轴解析与下一次切换延迟计算。
/// 与 Android 端 NotificationLyrics 保持一致：提前 150ms 触发，抵消系统栏刷新延迟。
public enum MenuBarLyrics {
    public static let leadMs: Int64 = 150
    public static let minDelayMs: Int64 = 30
    public static let maxDelayMs: Int64 = 2_000

    public struct Evaluation: Equatable, Sendable {
        public let text: String?
        public let nextDelayMs: Int64?

        public init(text: String?, nextDelayMs: Int64?) {
            self.text = text
            self.nextDelayMs = nextDelayMs
        }
    }

    /// 将带时间戳的歌词整理为按时间升序排列的切换点：
    /// - 无时间戳的纯文本歌词返回空列表；
    /// - 同一时间戳存在多行（例如双语歌词）时优先取首条非空文本；
    /// - 某时间戳下全部为空行时保留 `text = nil`，间奏段自动回退。
    public static func buildCues(_ lines: [LyricLine]) -> [LyricCue] {
        let timed: [(index: Int, timeMs: Int64, text: String)] = lines.enumerated().compactMap { idx, line in
            guard let timeMs = line.timeMs else { return nil }
            return (idx, timeMs, line.text.trimmingCharacters(in: .whitespacesAndNewlines))
        }
        guard !timed.isEmpty else { return [] }

        let sorted = timed.sorted { lhs, rhs in
            if lhs.timeMs != rhs.timeMs { return lhs.timeMs < rhs.timeMs }
            return lhs.index < rhs.index
        }

        var cues: [LyricCue] = []
        var i = 0
        while i < sorted.count {
            let t = sorted[i].timeMs
            var chosen: String?
            while i < sorted.count && sorted[i].timeMs == t {
                if chosen == nil && !sorted[i].text.isEmpty {
                    chosen = sorted[i].text
                }
                i += 1
            }
            cues.append(LyricCue(timeMs: t, text: chosen))
        }

        return cues.contains(where: { $0.text != nil }) ? cues : []
    }

    /// 根据当前播放进度和倍速，返回应显示的歌词文本以及距下一次切换的真实等待毫秒数。
    public static func evaluate(
        cues: [LyricCue],
        positionMs: Int64,
        speed: Float = 1.0,
        leadMs: Int64 = MenuBarLyrics.leadMs
    ) -> Evaluation {
        guard !cues.isEmpty else { return Evaluation(text: nil, nextDelayMs: nil) }
        let effectivePos = positionMs + leadMs
        let idx = cues.lastIndex { $0.timeMs <= effectivePos }
        let text: String? = idx.flatMap { cues[$0].text }
        let nextIndex = (idx ?? -1) + 1
        guard nextIndex < cues.count else {
            return Evaluation(text: text, nextDelayMs: nil)
        }
        let next = cues[nextIndex]
        let deltaMediaMs = max(Int64(16), next.timeMs - effectivePos)
        let safeSpeed = max(Double(0.1), Double(speed.isFinite ? speed : 1.0))
        let waitRealMs = min(max(Int64(Double(deltaMediaMs) / safeSpeed), minDelayMs), maxDelayMs)
        return Evaluation(text: text, nextDelayMs: waitRealMs)
    }
}
