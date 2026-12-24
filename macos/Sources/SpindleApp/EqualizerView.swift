import SpindleCore
import SwiftUI

// MARK: - Equalizer Main View (Embedded in Settings & Sheet)

struct EqualizerView: View {
    @Environment(AppModel.self) private var app
    @State private var activeBand: Int?

    private var config: EqualizerConfig {
        app.settings.equalizer
    }

    private func update(_ next: EqualizerConfig) {
        app.player.applyEqualizer(next)
    }

    var body: some View {
        ScrollView {
            VStack(spacing: 12) {
                headerCard
                presetsCard
                graphCard
                preampCard
            }
            .padding(18)
        }
        .scrollBounceBehavior(.basedOnSize)
    }

    private var headerCard: some View {
        HStack(spacing: 12) {
            Toggle(
                isOn: Binding(
                    get: { config.enabled },
                    set: { update(config.withEnabled($0)) }
                )
            ) {
                VStack(alignment: .leading, spacing: 2) {
                    Text("启用全局均衡器")
                        .font(.body.weight(.semibold))
                    Text(config.enabled ? "当前预设：\(config.preset.label)" : "已关闭，音频将直通输出")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            .toggleStyle(.switch)

            Spacer()

            Button("重置") {
                update(config.reset())
            }
            .buttonStyle(.glass)
            .controlSize(.small)
            .disabled(config.isFlat && config.preset == .flat)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(.quaternary.opacity(0.32), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.06), lineWidth: 1)
        )
    }

    private var presetsCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("预设")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)

            GlassEffectContainer(spacing: 8) {
                EqualizerFlowLayout(spacing: 8, lineSpacing: 8) {
                    ForEach(EqualizerPreset.allCases) { preset in
                        EqualizerPresetChip(
                            label: preset.label,
                            selected: config.preset == preset,
                            enabled: config.enabled
                        ) {
                            update(config.withPreset(preset))
                        }
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(.quaternary.opacity(0.32), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.06), lineWidth: 1)
        )
    }

    private var graphCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .center) {
                Text("频率响应")
                    .font(.subheadline.weight(.semibold))
                Spacer()
                if let band = activeBand, config.gains.indices.contains(band) {
                    Text("\(EqualizerBands.labels[band]) Hz · \(formatDb(config.gains[band]))")
                        .font(.caption.weight(.semibold).monospacedDigit())
                        .foregroundStyle(Color.accentColor)
                        .padding(.horizontal, 9)
                        .padding(.vertical, 3)
                        .background(Color.accentColor.opacity(0.14), in: Capsule())
                        .transition(.opacity)
                } else {
                    Text("拖拽频点调节增益（0.5 dB 步进）")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            .animation(.easeOut(duration: 0.14), value: activeBand)

            HStack(spacing: 8) {
                VStack(alignment: .trailing) {
                    ForEach(["+12", "+6", "0", "-6", "-12"], id: \.self) { label in
                        Text(label)
                            .font(.system(size: 10).monospacedDigit())
                            .foregroundStyle(.secondary)
                        if label != "-12" {
                            Spacer(minLength: 0)
                        }
                    }
                }
                .frame(width: 28)
                .padding(.vertical, 10)

                EqualizerGraphView(
                    gains: config.gains,
                    enabled: config.enabled,
                    activeBand: $activeBand,
                    onGainChange: { index, db in
                        let next = config.withGain(index: index, db: db)
                        if next != config {
                            update(next)
                        }
                    }
                )
            }
            .frame(height: 172)

            HStack(spacing: 0) {
                ForEach(Array(EqualizerBands.labels.enumerated()), id: \.offset) { idx, label in
                    Text(label)
                        .font(.system(size: 10, weight: activeBand == idx ? .semibold : .regular).monospacedDigit())
                        .foregroundStyle(activeBand == idx ? Color.accentColor : .secondary)
                        .frame(maxWidth: .infinity)
                }
            }
            .padding(.leading, 36)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(.quaternary.opacity(0.32), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.06), lineWidth: 1)
        )
    }

    private var preampCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .center) {
                Text("全局增益（前级）")
                    .font(.subheadline.weight(.semibold))
                Spacer()
                Text(formatDb(config.preampDb))
                    .font(.caption.weight(.semibold).monospacedDigit())
                    .foregroundStyle(abs(config.preampDb) >= 0.01 ? Color.accentColor : .secondary)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 4)
                    .background(
                        abs(config.preampDb) >= 0.01
                            ? Color.accentColor.opacity(0.14)
                            : Color.primary.opacity(0.08),
                        in: Capsule()
                    )
            }

            Slider(
                value: Binding(
                    get: { Double(config.preampDb) },
                    set: { newVal in
                        let stepped = (Float(newVal) / EqualizerBands.stepDb).rounded() * EqualizerBands.stepDb
                        let clean = stepped == 0 ? Float(0) : stepped
                        let next = config.withPreamp(clean)
                        if next != config {
                            update(next)
                        }
                    }
                ),
                in: Double(EqualizerBands.preampMinDb)...Double(EqualizerBands.preampMaxDb),
                step: Double(EqualizerBands.stepDb)
            )
            .tint(config.enabled ? Color.accentColor : .secondary)

            HStack {
                Text("-12 dB")
                Spacer()
                Text("0 dB")
                Spacer()
                Text("+12 dB")
            }
            .font(.system(size: 10).monospacedDigit())
            .foregroundStyle(.secondary)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(.quaternary.opacity(0.32), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.06), lineWidth: 1)
        )
    }
}

// MARK: - Equalizer Sheet Modal

struct EqualizerSheetView: View {
    @Environment(AppModel.self) private var app
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(spacing: 0) {
            HStack(alignment: .center) {
                VStack(alignment: .leading, spacing: 2) {
                    Text("均衡器")
                        .font(.title3.weight(.bold))
                    Text("10 段图形均衡 · \(app.settings.equalizer.summary)")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Button("完成") {
                    dismiss()
                }
                .buttonStyle(.glassProminent)
                .keyboardShortcut(.cancelAction)
            }
            .padding(.horizontal, 20)
            .padding(.top, 18)
            .padding(.bottom, 10)

            Divider()

            EqualizerView()
        }
        .frame(width: 560, height: 540)
    }
}

// MARK: - Interactive 10-Band Frequency Response Canvas

private struct EqualizerGraphView: View {
    let gains: [Float]
    let enabled: Bool
    @Binding var activeBand: Int?
    let onGainChange: (Int, Float) -> Void

    @State private var dragBand: Int?

    var body: some View {
        GeometryReader { geo in
            Canvas { context, size in
                let pad: CGFloat = 10
                let top = pad
                let bottom = size.height - pad
                let usable = max(bottom - top, 1)
                let colWidth = size.width / CGFloat(EqualizerBands.count)
                let dbSpan = CGFloat(EqualizerBands.maxDb - EqualizerBands.minDb)
                let zeroY = top + (CGFloat(EqualizerBands.maxDb) / dbSpan) * usable
                let accent = enabled ? Color.accentColor : Color.secondary.opacity(0.65)

                // 水平网格线（+12 / +6 / 0 / -6 / -12）
                for i in 0...4 {
                    let y = top + usable * CGFloat(i) / 4
                    var line = Path()
                    line.move(to: CGPoint(x: 0, y: y))
                    line.addLine(to: CGPoint(x: size.width, y: y))
                    context.stroke(
                        line,
                        with: .color(Color.primary.opacity(i == 2 ? 0.24 : 0.10)),
                        lineWidth: i == 2 ? 1.4 : 1.0
                    )
                }

                // 各频段垂直滑轨 + 增益柱
                var points: [CGPoint] = []
                points.reserveCapacity(EqualizerBands.count)
                let railColor = Color.primary.opacity(enabled ? 0.09 : 0.05)

                for band in 0..<EqualizerBands.count {
                    let x = colWidth * (CGFloat(band) + 0.5)
                    let rawGain = band < gains.count ? gains[band] : 0
                    let gain = min(max(rawGain, EqualizerBands.minDb), EqualizerBands.maxDb)
                    let fraction = CGFloat(EqualizerBands.maxDb - gain) / dbSpan
                    let y = top + usable * fraction
                    points.append(CGPoint(x: x, y: y))

                    var rail = Path()
                    rail.move(to: CGPoint(x: x, y: top))
                    rail.addLine(to: CGPoint(x: x, y: bottom))
                    context.stroke(
                        rail,
                        with: .color(railColor),
                        style: StrokeStyle(lineWidth: 3, lineCap: .round)
                    )

                    if abs(gain) > 0.01 {
                        var bar = Path()
                        bar.move(to: CGPoint(x: x, y: zeroY))
                        bar.addLine(to: CGPoint(x: x, y: y))
                        context.stroke(
                            bar,
                            with: .color(accent.opacity(enabled ? 0.42 : 0.22)),
                            style: StrokeStyle(lineWidth: 4.5, lineCap: .round)
                        )
                    }
                }

                // 三次贝塞尔平滑曲线 + 渐变面积填充
                if let first = points.first, let last = points.last {
                    var curve = Path()
                    curve.move(to: first)
                    for i in 1..<points.count {
                        let prev = points[i - 1]
                        let cur = points[i]
                        let midX = (prev.x + cur.x) / 2
                        curve.addCurve(
                            to: cur,
                            control1: CGPoint(x: midX, y: prev.y),
                            control2: CGPoint(x: midX, y: cur.y)
                        )
                    }

                    var area = curve
                    area.addLine(to: CGPoint(x: last.x, y: bottom))
                    area.addLine(to: CGPoint(x: first.x, y: bottom))
                    area.closeSubpath()

                    context.fill(
                        area,
                        with: .linearGradient(
                            Gradient(colors: [
                                accent.opacity(enabled ? 0.28 : 0.12),
                                accent.opacity(0.01),
                            ]),
                            startPoint: CGPoint(x: 0, y: top),
                            endPoint: CGPoint(x: 0, y: bottom)
                        )
                    )

                    context.stroke(
                        curve,
                        with: .color(accent),
                        style: StrokeStyle(lineWidth: 2.2, lineCap: .round, lineJoin: .round)
                    )
                }

                // 拖拽手柄圆点
                for (band, point) in points.enumerated() {
                    let isActive = dragBand == band
                    if isActive {
                        let haloRect = CGRect(x: point.x - 12, y: point.y - 12, width: 24, height: 24)
                        context.fill(Path(ellipseIn: haloRect), with: .color(accent.opacity(0.20)))
                    }
                    let outerRect = CGRect(x: point.x - 6.5, y: point.y - 6.5, width: 13, height: 13)
                    context.fill(Path(ellipseIn: outerRect), with: .color(.white))
                    context.stroke(Path(ellipseIn: outerRect), with: .color(accent), lineWidth: 2.2)

                    let innerRect = CGRect(x: point.x - 2.0, y: point.y - 2.0, width: 4, height: 4)
                    context.fill(Path(ellipseIn: innerRect), with: .color(accent))
                }
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        let width = max(geo.size.width, 1)
                        let band: Int
                        if let locked = dragBand {
                            band = locked
                        } else {
                            let computed = Int((value.startLocation.x / width) * CGFloat(EqualizerBands.count))
                            band = min(max(computed, 0), EqualizerBands.count - 1)
                            dragBand = band
                        }
                        if activeBand != band {
                            activeBand = band
                        }
                        let db = gainForY(value.location.y, height: geo.size.height)
                        onGainChange(band, db)
                    }
                    .onEnded { _ in
                        dragBand = nil
                        activeBand = nil
                    }
            )
        }
    }

    private func gainForY(_ y: CGFloat, height: CGFloat) -> Float {
        let pad: CGFloat = 10
        let usable = max(height - pad * 2, 1)
        let fraction = min(max(1 - (y - pad) / usable, 0), 1)
        let raw = EqualizerBands.minDb + Float(fraction) * (EqualizerBands.maxDb - EqualizerBands.minDb)
        let stepped = (raw / EqualizerBands.stepDb).rounded() * EqualizerBands.stepDb
        return stepped == 0 ? 0 : stepped
    }
}

// MARK: - Preset Chip & Adaptive Flow Layout

private struct EqualizerPresetChip: View {
    let label: String
    let selected: Bool
    let enabled: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(label)
                .font(.caption.weight(selected ? .semibold : .regular))
                .foregroundStyle(selected ? .white : .primary)
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .background(
                    Capsule()
                        .fill(
                            selected
                                ? (enabled ? Color.accentColor : Color.accentColor.opacity(0.55))
                                : Color.primary.opacity(0.06)
                        )
                )
        }
        .buttonStyle(.plain)
        .glassEffect(
            selected ? .regular.tint(Color.accentColor).interactive() : .regular.interactive(),
            in: .capsule
        )
    }
}

private struct EqualizerFlowLayout: Layout {
    var spacing: CGFloat = 8
    var lineSpacing: CGFloat = 8

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let maxWidth = proposal.width ?? .infinity
        var curX: CGFloat = 0
        var curY: CGFloat = 0
        var lineHeight: CGFloat = 0
        var usedWidth: CGFloat = 0

        for subview in subviews {
            let size = subview.sizeThatFits(.unspecified)
            if curX > 0 && curX + size.width > maxWidth {
                curX = 0
                curY += lineHeight + lineSpacing
                lineHeight = 0
            }
            curX += size.width + spacing
            usedWidth = max(usedWidth, curX - spacing)
            lineHeight = max(lineHeight, size.height)
        }

        return CGSize(
            width: proposal.width ?? usedWidth,
            height: curY + lineHeight
        )
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var curX = bounds.minX
        var curY = bounds.minY
        var lineHeight: CGFloat = 0

        for subview in subviews {
            let size = subview.sizeThatFits(.unspecified)
            if curX > bounds.minX && curX + size.width > bounds.maxX {
                curX = bounds.minX
                curY += lineHeight + lineSpacing
                lineHeight = 0
            }
            subview.place(
                at: CGPoint(x: curX, y: curY),
                proposal: ProposedViewSize(width: size.width, height: size.height)
            )
            curX += size.width + spacing
            lineHeight = max(lineHeight, size.height)
        }
    }
}
