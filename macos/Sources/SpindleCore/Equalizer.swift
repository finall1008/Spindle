import Foundation

/// 10 段图形均衡器的频点与增益范围（与 Android 端 Equalizer.kt 对齐）。
public enum EqualizerBands {
    public static let frequencies: [Int] = [31, 62, 125, 250, 500, 1_000, 2_000, 4_000, 8_000, 16_000]
    public static let labels: [String] = ["31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"]
    public static let count: Int = frequencies.count
    public static let minDb: Float = -12
    public static let maxDb: Float = 12
    public static let preampMinDb: Float = -12
    public static let preampMaxDb: Float = 12
    public static let stepDb: Float = 0.5
}

public enum EqualizerPreset: String, CaseIterable, Codable, Identifiable, Sendable {
    case custom
    case flat
    case pop
    case rock
    case jazz
    case classical
    case vocal
    case bass
    case treble

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .custom: "自定义"
        case .flat: "平坦"
        case .pop: "流行"
        case .rock: "摇滚"
        case .jazz: "爵士"
        case .classical: "古典"
        case .vocal: "人声"
        case .bass: "重低音"
        case .treble: "高音"
        }
    }

    public var gains: [Float] {
        switch self {
        case .custom: []
        case .flat: [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]
        case .pop: [-1, 2, 4, 3, 0, -1, -1, 1, 2, 2]
        case .rock: [5, 4, 2, -1, -2, -1, 2, 4, 5, 5]
        case .jazz: [3, 2, 1, 2, -1, -1, 1, 2, 3, 4]
        case .classical: [4, 3, 1, 0, -1, -1, 0, 2, 3, 4]
        case .vocal: [-2, -2, -1, 2, 4, 4, 3, 1, 0, 0]
        case .bass: [7, 6, 4, 2, 0, -1, -2, -2, -1, 0]
        case .treble: [0, 0, -1, -1, 0, 2, 4, 5, 6, 6]
        }
    }
}

/// 应用内全局均衡器设置：10 段增益 + 全局前级增益。
public struct EqualizerConfig: Codable, Equatable, Sendable {
    public var enabled: Bool
    public var gains: [Float]
    public var preampDb: Float
    public var preset: EqualizerPreset

    public init(
        enabled: Bool = false,
        gains: [Float] = EqualizerPreset.flat.gains,
        preampDb: Float = 0,
        preset: EqualizerPreset = .flat
    ) {
        self.enabled = enabled
        self.gains = gains
        self.preampDb = preampDb
        self.preset = preset
    }

    public func normalized() -> EqualizerConfig {
        let normalizedGains: [Float] = (0..<EqualizerBands.count).map { idx in
            let raw = idx < gains.count ? gains[idx] : 0
            let safe = raw.isFinite ? raw : 0
            let clamped = min(max(safe, EqualizerBands.minDb), EqualizerBands.maxDb)
            return Self.roundToStep(clamped)
        }
        let safePreamp = preampDb.isFinite ? preampDb : 0
        let clampedPreamp = min(max(safePreamp, EqualizerBands.preampMinDb), EqualizerBands.preampMaxDb)
        let normalizedPreamp = Self.roundToStep(clampedPreamp)
        let normalizedPreset: EqualizerPreset
        if preset == .custom {
            normalizedPreset = .custom
        } else if preset.gains == normalizedGains {
            normalizedPreset = preset
        } else {
            normalizedPreset = Self.detectPreset(normalizedGains)
        }
        return EqualizerConfig(
            enabled: enabled,
            gains: normalizedGains,
            preampDb: normalizedPreamp,
            preset: normalizedPreset
        )
    }

    public func withEnabled(_ value: Bool) -> EqualizerConfig {
        var copy = self
        copy.enabled = value
        return copy
    }

    public func withGain(index: Int, db: Float) -> EqualizerConfig {
        guard (0..<EqualizerBands.count).contains(index) else { return self }
        let next: [Float] = (0..<EqualizerBands.count).map { idx in
            let raw = idx == index ? db : (idx < gains.count ? gains[idx] : 0)
            let safe = raw.isFinite ? raw : 0
            let clamped = min(max(safe, EqualizerBands.minDb), EqualizerBands.maxDb)
            return Self.roundToStep(clamped)
        }
        return EqualizerConfig(
            enabled: enabled,
            gains: next,
            preampDb: preampDb,
            preset: Self.detectPreset(next)
        )
    }

    public func withPreamp(_ db: Float) -> EqualizerConfig {
        var copy = normalized()
        copy.preampDb = db
        return copy.normalized()
    }

    /// 选择预设：自定义保留当前频段，其余预设套用对应曲线。
    public func withPreset(_ value: EqualizerPreset) -> EqualizerConfig {
        var copy = normalized()
        if value == .custom {
            copy.preset = .custom
        } else {
            copy.gains = value.gains
            copy.preset = value
        }
        return copy
    }

    public func reset() -> EqualizerConfig {
        var copy = normalized()
        copy.gains = EqualizerPreset.flat.gains
        copy.preampDb = 0
        copy.preset = .flat
        return copy
    }

    public var isFlat: Bool {
        gains.allSatisfy { abs($0) < 0.001 } && abs(preampDb) < 0.001
    }

    public var summary: String {
        enabled ? preset.label : "关闭"
    }

    public static func detectPreset(_ gains: [Float]) -> EqualizerPreset {
        EqualizerPreset.allCases.first { $0 != .custom && $0.gains == gains } ?? .custom
    }

    public static func formatDb(_ db: Float) -> String {
        SpindleCore.formatDb(db)
    }

    private static func roundToStep(_ value: Float) -> Float {
        let steps = (value / EqualizerBands.stepDb).rounded()
        let result = steps * EqualizerBands.stepDb
        return result == 0 ? 0 : result
    }
}

public func formatDb(_ db: Float) -> String {
    let safe = db.isFinite ? db : 0
    let raw = (safe * 10).rounded() / 10
    let rounded = raw == 0 ? Float(0) : raw
    let sign = rounded > 0 ? "+" : ""
    return String(format: "%@%.1f dB", locale: Locale(identifier: "en_US_POSIX"), sign, rounded)
}

public enum ReplayGainMode: Int, CaseIterable, Codable, Identifiable, Sendable {
    case off = 0
    case track = 1
    case album = 2

    public var id: Int { rawValue }

    public var label: String {
        switch self {
        case .off: "关闭"
        case .track: "按曲目"
        case .album: "按专辑"
        }
    }

    public var mpvOptionValue: String {
        switch self {
        case .off: "no"
        case .track: "track"
        case .album: "album"
        }
    }
}

/// 生成 mpv `af` 属性使用的 FFmpeg `lavfi` 滤镜链。
/// 均衡器关闭或所有频段/前级均为 0 时返回空字符串。
public func mpvAudioFilterString(for config: EqualizerConfig, includeLimiter: Bool = true) -> String {
    let normalized = config.normalized()
    guard normalized.enabled, !normalized.isFlat else {
        return ""
    }

    let posix = Locale(identifier: "en_US_POSIX")
    func formatVal(_ v: Float) -> String {
        let clean = v == 0 ? Float(0) : v
        if clean.truncatingRemainder(dividingBy: 1) == 0 {
            return String(format: "%.0f", locale: posix, clean)
        }
        return String(format: "%.1f", locale: posix, clean)
    }

    var stages: [String] = []
    if abs(normalized.preampDb) >= 0.001 {
        stages.append("volume=\(formatVal(normalized.preampDb))dB")
    }
    for (idx, freq) in EqualizerBands.frequencies.enumerated() {
        let gain = normalized.gains[idx]
        if abs(gain) >= 0.001 {
            stages.append("equalizer=f=\(freq):t=q:w=1.41:g=\(formatVal(gain))")
        }
    }
    guard !stages.isEmpty else { return "" }
    if includeLimiter {
        stages.append("alimiter=limit=0.98:attack=5:release=50:level=disabled")
    }
    return "lavfi=[\(stages.joined(separator: ","))]"
}
