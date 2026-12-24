import AppKit
import SpindleCore
import SwiftUI

// MARK: - Bottom Liquid Glass Floating Player Bar

struct BottomPlayerBar: View {
    @Environment(AppModel.self) private var app
    @Namespace private var glassNS
    @State private var isScrubbing = false
    @State private var scrubPositionMs: Double = 0
    @State private var showingVolumePopover = false

    var body: some View {
        let track = app.player.currentTrack
        let duration = max(Double(app.player.durationMs), 1)
        let shownPos = isScrubbing ? scrubPositionMs : Double(app.player.positionMs)

        ViewThatFits(in: .horizontal) {
            playerBarLayout(track: track, duration: duration, shownPos: shownPos, compact: false)
            playerBarLayout(track: track, duration: duration, shownPos: shownPos, compact: true)
        }
        .frame(maxWidth: .infinity)
    }

    private func playerBarLayout(
        track: Track?,
        duration: Double,
        shownPos: Double,
        compact: Bool
    ) -> some View {
        GlassEffectContainer(spacing: compact ? 6 : 10) {
            HStack(spacing: compact ? 6 : 10) {
                // 左胶囊：封面 + 曲目 + 喜欢
                HStack(spacing: compact ? 6 : 8) {
                    ArtworkView(
                        itemId: track?.effectiveArtItemId,
                        tag: track?.effectiveArtTag,
                        size: compact ? 32 : 38,
                        cornerRadius: compact ? 7 : 8,
                        requestSize: 192
                    )

                    VStack(alignment: .leading, spacing: 2) {
                        if let track {
                            Text(track.name)
                                .font(.system(size: compact ? 12 : 13, weight: .semibold))
                                .lineLimit(1)
                            Text(track.artistText.isEmpty ? track.album : track.artistText)
                                .font(.system(size: compact ? 10.5 : 11))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        } else {
                            Text("留声 Spindle")
                                .font(.system(size: compact ? 12 : 13, weight: .semibold))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                            Text("未在播放")
                                .font(.caption2)
                                .foregroundStyle(.tertiary)
                                .lineLimit(1)
                        }
                    }
                    .frame(
                        minWidth: compact ? 52 : 96,
                        idealWidth: compact ? 92 : 144,
                        maxWidth: compact ? 124 : 180,
                        alignment: .leading
                    )

                    if let track {
                        Button {
                            app.library.setFavorite(trackId: track.id, favorite: !track.favorite)
                        } label: {
                            Image(systemName: track.favorite ? "heart.fill" : "heart")
                                .font(.system(size: compact ? 12 : 13, weight: .medium))
                                .foregroundStyle(track.favorite ? .pink : .secondary)
                                .frame(width: compact ? 20 : 24, height: compact ? 20 : 24)
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(.leading, compact ? 6 : 7)
                .padding(.trailing, compact ? 8 : 10)
                .padding(.vertical, compact ? 5 : 6)
                .contentShape(.capsule)
                .onTapGesture {
                    if track != nil {
                        withAnimation(.spring(duration: 0.36, bounce: 0.08)) {
                            app.nowPlayingExpanded = true
                        }
                    }
                }
                .glassEffect(.regular.interactive(), in: .capsule)
                .glassEffectID("nowPlayingCard", in: glassNS)

                // 中胶囊：主播控 + 进度条
                VStack(spacing: 3) {
                    HStack(spacing: compact ? 10 : 14) {
                        Button {
                            app.player.toggleShuffle()
                        } label: {
                            Image(systemName: "shuffle")
                                .font(.system(size: 12, weight: .semibold))
                                .foregroundStyle(app.player.queue.shuffleEnabled ? Color.accentColor : .secondary)
                        }
                        .buttonStyle(.plain)

                        Button {
                            app.player.previousTrack()
                        } label: {
                            Image(systemName: "backward.fill")
                                .font(.system(size: 13.5))
                        }
                        .buttonStyle(.plain)
                        .disabled(track == nil)

                        Button {
                            app.player.togglePlayPause()
                        } label: {
                            ZStack {
                                if app.player.isBuffering {
                                    ProgressView()
                                        .controlSize(.small)
                                } else {
                                    Image(systemName: app.player.isPlaying ? "pause.fill" : "play.fill")
                                        .font(.system(size: 16, weight: .semibold))
                                        .contentTransition(.symbolEffect(.replace))
                                }
                            }
                            .frame(width: 28, height: 24)
                        }
                        .buttonStyle(.plain)
                        .disabled(track == nil)

                        Button {
                            app.player.nextTrack()
                        } label: {
                            Image(systemName: "forward.fill")
                                .font(.system(size: 13.5))
                        }
                        .buttonStyle(.plain)
                        .disabled(track == nil)

                        Button {
                            app.player.cycleRepeatMode()
                        } label: {
                            Image(systemName: app.player.queue.repeatMode == .one ? "repeat.1" : "repeat")
                                .font(.system(size: 12, weight: .semibold))
                                .foregroundStyle(app.player.queue.repeatMode == .off ? .secondary : Color.accentColor)
                        }
                        .buttonStyle(.plain)
                    }

                    HStack(spacing: compact ? 5 : 6) {
                        Text(Formatters.duration(Int64(shownPos)))
                            .font(.system(size: 10).monospacedDigit())
                            .foregroundStyle(.secondary)
                            .frame(width: compact ? 30 : 34, alignment: .trailing)

                        ScrubProgressBar(
                            value: min(shownPos, duration),
                            total: duration,
                            disabled: track == nil,
                            onScrubChange: { newVal in
                                isScrubbing = true
                                scrubPositionMs = newVal
                            },
                            onScrubEnd: { finalVal in
                                isScrubbing = false
                                scrubPositionMs = finalVal
                                app.player.seek(toMs: Int64(finalVal))
                            }
                        )
                        .frame(minWidth: compact ? 64 : 110, maxWidth: .infinity)

                        Text(Formatters.duration(app.player.durationMs))
                            .font(.system(size: 10).monospacedDigit())
                            .foregroundStyle(.secondary)
                            .frame(width: compact ? 30 : 34, alignment: .leading)
                    }
                }
                .padding(.horizontal, compact ? 10 : 14)
                .padding(.vertical, compact ? 5 : 6)
                .frame(
                    minWidth: compact ? 160 : 220,
                    idealWidth: compact ? 230 : 320,
                    maxWidth: compact ? 300 : 420
                )
                .layoutPriority(1)
                .glassEffect(.regular, in: .capsule)
                .glassEffectID("transport", in: glassNS)

                // 右胶囊：倍速/定时、音量、歌词、队列
                HStack(spacing: compact ? 8 : 8) {
                    PlaybackSpeedAndTimerMenu(onDarkSurface: false)

                    if compact {
                        Button {
                            showingVolumePopover.toggle()
                        } label: {
                            Image(systemName: volumeIcon)
                                .font(.system(size: 12.5))
                                .foregroundStyle(.secondary)
                                .frame(width: 16, height: 16)
                        }
                        .buttonStyle(.plain)
                        .help("调节音量")
                        .popover(isPresented: $showingVolumePopover, arrowEdge: .top) {
                            HStack(spacing: 8) {
                                Image(systemName: volumeIcon)
                                    .font(.system(size: 12))
                                    .foregroundStyle(.secondary)
                                    .frame(width: 16)
                                Slider(
                                    value: Binding(
                                        get: { Double(app.player.volume) },
                                        set: { app.player.volume = Float($0) }
                                    ),
                                    in: 0...1
                                )
                                .frame(width: 120)
                                Text("\(Int((app.player.volume * 100).rounded()))%")
                                    .font(.caption.monospacedDigit())
                                    .foregroundStyle(.secondary)
                                    .frame(width: 34, alignment: .trailing)
                            }
                            .padding(.horizontal, 12)
                            .padding(.vertical, 10)
                        }
                    } else {
                        HStack(spacing: 4) {
                            Image(systemName: volumeIcon)
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                                .frame(width: 14)
                            Slider(
                                value: Binding(
                                    get: { Double(app.player.volume) },
                                    set: { app.player.volume = Float($0) }
                                ),
                                in: 0...1
                            )
                            .controlSize(.mini)
                            .frame(width: 52)
                        }
                    }

                    Button {
                        app.toggleInspector(.lyrics)
                    } label: {
                        Image(systemName: "quote.bubble")
                            .font(.system(size: 13, weight: .medium))
                            .foregroundStyle(app.inspectorVisible && app.inspectorTab == .lyrics ? Color.accentColor : .secondary)
                    }
                    .buttonStyle(.plain)

                    Button {
                        app.toggleInspector(.queue)
                    } label: {
                        Image(systemName: "list.bullet")
                            .font(.system(size: 13, weight: .medium))
                            .foregroundStyle(app.inspectorVisible && app.inspectorTab == .queue ? Color.accentColor : .secondary)
                    }
                    .buttonStyle(.plain)
                }
                .padding(.horizontal, compact ? 10 : 12)
                .padding(.vertical, compact ? 10 : 11)
                .glassEffect(.regular, in: .capsule)
                .glassEffectID("utilities", in: glassNS)
            }
            .padding(.horizontal, compact ? 10 : 14)
            .padding(.top, 4)
            .padding(.bottom, 10)
            .frame(maxWidth: .infinity)
        }
    }

    private var volumeIcon: String {
        if app.player.volume <= 0.001 { return "speaker.slash.fill" }
        if app.player.volume < 0.33 { return "speaker.wave.1.fill" }
        if app.player.volume < 0.66 { return "speaker.wave.2.fill" }
        return "speaker.wave.3.fill"
    }
}

private struct ScrubProgressBar: View {
    let value: Double
    let total: Double
    let disabled: Bool
    let onScrubChange: (Double) -> Void
    let onScrubEnd: (Double) -> Void

    @State private var hovered = false
    @State private var dragging = false

    private var fraction: CGFloat {
        guard total > 0 else { return 0 }
        return CGFloat(min(max(value / total, 0), 1))
    }

    var body: some View {
        GeometryReader { geo in
            let width = max(geo.size.width, 1)
            let active = (hovered || dragging) && !disabled
            let trackHeight: CGFloat = active ? 5 : 3.5
            let knobSize: CGFloat = active ? 10 : 0
            let fillWidth = width * fraction

            ZStack(alignment: .leading) {
                Capsule()
                    .fill(Color.primary.opacity(0.14))
                    .frame(height: trackHeight)

                Capsule()
                    .fill(disabled ? Color.secondary.opacity(0.3) : Color.accentColor)
                    .frame(width: max(0, fillWidth), height: trackHeight)

                if knobSize > 0 {
                    Circle()
                        .fill(Color.white)
                        .shadow(color: .black.opacity(0.25), radius: 2, y: 1)
                        .overlay(Circle().stroke(Color.accentColor.opacity(0.6), lineWidth: 0.75))
                        .frame(width: knobSize, height: knobSize)
                        .offset(x: min(max(0, fillWidth - knobSize / 2), max(0, width - knobSize)))
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .center)
            .contentShape(Rectangle())
            .onHover { hovered = $0 }
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { gesture in
                        guard !disabled else { return }
                        dragging = true
                        let ratio = min(max(gesture.location.x / width, 0), 1)
                        onScrubChange(Double(ratio) * total)
                    }
                    .onEnded { gesture in
                        guard !disabled else { return }
                        dragging = false
                        let ratio = min(max(gesture.location.x / width, 0), 1)
                        onScrubEnd(Double(ratio) * total)
                    }
            )
            .animation(.easeOut(duration: 0.14), value: active)
        }
        .frame(height: 14)
    }
}

private struct PlaybackSpeedAndTimerMenu: View {
    @Environment(AppModel.self) private var app
    let onDarkSurface: Bool

    private var sleepCancelTitle: String {
        guard let remainingMins = app.player.sleepRemainingMinutes else { return "关闭定时" }
        return "取消定时（剩 \(remainingMins) 分钟）"
    }

    private var isCustomActive: Bool {
        app.player.sleepRemainingMinutes != nil
            || abs(app.player.playbackRate - 1.0) > 0.01
            || app.settings.equalizer.enabled
    }

    var body: some View {
        Menu {
            Section("音效") {
                Button("均衡器（\(app.settings.equalizer.summary)）…", systemImage: "slider.vertical.3") {
                    app.showingEqualizerSheet = true
                }
            }
            Section("播放倍速") {
                ForEach([Float(0.75), 1.0, 1.25, 1.5, 2.0], id: \.self) { rate in
                    Button {
                        app.player.playbackRate = rate
                    } label: {
                        HStack {
                            Text(String(format: "%.2gx", rate))
                            if abs(app.player.playbackRate - rate) < 0.01 {
                                Image(systemName: "checkmark")
                            }
                        }
                    }
                }
            }
            Section("定时停止") {
                if app.player.sleepRemainingMinutes != nil {
                    Button(sleepCancelTitle, role: .destructive) {
                        app.player.setSleepTimer(minutes: nil)
                        app.library.toast("已取消定时停止")
                    }
                } else {
                    Button("关闭定时") {
                        app.player.setSleepTimer(minutes: nil)
                    }
                    .disabled(true)
                }
                ForEach([15, 30, 45, 60, 90], id: \.self) { mins in
                    Button("\(mins) 分钟后停止") {
                        app.player.setSleepTimer(minutes: mins)
                        app.library.toast("将在 \(mins) 分钟后停止播放")
                    }
                }
            }
        } label: {
            if onDarkSurface {
                Image(systemName: app.player.sleepRemainingMinutes != nil ? "moon.zzz.fill" : "gauge.with.needle")
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(isCustomActive ? Color.accentColor : .white)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 7)
            } else {
                Image(systemName: app.player.sleepRemainingMinutes != nil ? "moon.zzz.fill" : "gauge.with.needle")
                    .font(.system(size: 12.5))
                    .foregroundStyle(isCustomActive ? Color.accentColor : .secondary)
            }
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .help("均衡器、播放倍速与定时停止")
    }
}

// MARK: - Right Inspector (Lyrics & Queue)

struct InspectorPanelView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        @Bindable var bindApp = app
        VStack(spacing: 0) {
            Picker("", selection: $bindApp.inspectorTab) {
                ForEach(InspectorTab.allCases) { tab in
                    Text(tab.rawValue).tag(tab)
                }
            }
            .pickerStyle(.segmented)
            .padding(.horizontal, 14)
            .padding(.vertical, 10)

            Divider()

            switch app.inspectorTab {
            case .lyrics:
                LyricsPaneView(largeStyle: false)
            case .queue:
                QueuePaneView()
            }
        }
        .scrollEdgeEffectStyle(.soft, for: .all)
    }
}

struct LyricsPaneView: View {
    @Environment(AppModel.self) private var app
    var largeStyle: Bool = false

    @State private var userScrolling = false
    @State private var resumeFollowTask: Task<Void, Never>?

    private var activeIndex: Int? {
        let lines = app.player.currentLyrics
        let pos = app.player.positionMs
        var best: Int? = nil
        for (i, line) in lines.enumerated() {
            if let t = line.timeMs, t <= pos + 180 {
                best = i
            }
        }
        return best
    }

    private func pauseAutoScroll() {
        resumeFollowTask?.cancel()
        resumeFollowTask = nil
        if !userScrolling {
            userScrolling = true
        }
    }

    private func scheduleResumeAutoScroll() {
        resumeFollowTask?.cancel()
        resumeFollowTask = Task { @MainActor in
            try? await Task.sleep(for: .seconds(3))
            guard !Task.isCancelled else { return }
            userScrolling = false
        }
    }

    var body: some View {
        let lines = app.player.currentLyrics
        if app.player.lyricsLoading {
            ProgressView("正在加载歌词…")
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else if lines.isEmpty {
            ContentUnavailableView("暂无歌词", systemImage: "quote.bubble")
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else {
            ScrollViewReader { proxy in
                ScrollView(showsIndicators: false) {
                    LazyVStack(alignment: .leading, spacing: largeStyle ? 20 : 12) {
                        ForEach(Array(lines.enumerated()), id: \.offset) { idx, line in
                            let isActive = activeIndex == idx
                            let display = line.text.isEmpty ? "···" : line.text
                            Text(display)
                                .font(largeStyle
                                      ? .system(size: isActive ? 28 : 21, weight: isActive ? .bold : .semibold, design: .rounded)
                                      : .system(size: isActive ? 15.5 : 13.5, weight: isActive ? .bold : .regular))
                                .foregroundStyle(isActive ? (largeStyle ? .white : .primary) : (largeStyle ? .white.opacity(0.42) : .secondary))
                                .blur(radius: largeStyle && !isActive ? 0.6 : 0)
                                .scaleEffect(isActive ? 1.02 : 1.0, anchor: .leading)
                                .animation(.spring(duration: 0.32, bounce: 0.08), value: isActive)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .contentShape(Rectangle())
                                .id(idx)
                                .onTapGesture {
                                    if let ms = line.timeMs {
                                        resumeFollowTask?.cancel()
                                        resumeFollowTask = nil
                                        userScrolling = false
                                        app.player.seek(toMs: ms)
                                    }
                                }
                        }
                    }
                    .padding(.horizontal, largeStyle ? 28 : 16)
                    .padding(.vertical, largeStyle ? 56 : 24)
                }
                .scrollEdgeEffectStyle(.soft, for: .vertical)
                .onScrollPhaseChange { _, newPhase in
                    switch newPhase {
                    case .tracking, .interacting:
                        pauseAutoScroll()
                    case .decelerating:
                        if userScrolling {
                            resumeFollowTask?.cancel()
                            resumeFollowTask = nil
                        }
                    case .idle:
                        if userScrolling {
                            scheduleResumeAutoScroll()
                        }
                    case .animating:
                        break
                    }
                }
                .onChange(of: activeIndex) { _, newIdx in
                    guard !userScrolling, let newIdx else { return }
                    withAnimation(.spring(duration: 0.45, bounce: 0.05)) {
                        proxy.scrollTo(newIdx, anchor: .center)
                    }
                }
                .onChange(of: userScrolling) { _, isScrolling in
                    guard !isScrolling, let idx = activeIndex else { return }
                    withAnimation(.spring(duration: 0.45, bounce: 0.05)) {
                        proxy.scrollTo(idx, anchor: .center)
                    }
                }
                .onChange(of: app.player.currentTrack?.id) { _, _ in
                    resumeFollowTask?.cancel()
                    resumeFollowTask = nil
                    userScrolling = false
                }
                .onDisappear {
                    resumeFollowTask?.cancel()
                    resumeFollowTask = nil
                }
            }
        }
    }
}

struct QueuePaneView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        let tracks = app.player.queueTracks
        let currentIndex = app.player.queue.currentIndex
        let hasUpcoming = app.player.queue.trackIds.indices.contains(currentIndex)
            && (currentIndex + 1) < app.player.queue.trackIds.count
        let remainingSlice: ArraySlice<Track> = tracks.isEmpty
            ? []
            : tracks[min(max(currentIndex, 0), tracks.count)...]
        let remainingCount = remainingSlice.count
        let remainingMs = remainingSlice.reduce(Int64(0)) { $0 + $1.durationMs }

        VStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 8) {
                    Text("播放队列")
                        .font(.caption.weight(.semibold))
                    Spacer()
                    if app.player.queue.shuffleEnabled {
                        Button {
                            app.player.reshuffle()
                        } label: {
                            Label("重新打乱", systemImage: "shuffle")
                                .font(.caption)
                        }
                        .buttonStyle(.glass)
                        .controlSize(.mini)
                    }
                    Button("清空后续") {
                        app.player.clearUpcomingQueue()
                    }
                    .buttonStyle(.plain)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .disabled(!hasUpcoming)
                    .help("清空当前曲目之后的待播队列")
                }

                Text(
                    tracks.isEmpty
                        ? "0 首曲目"
                        : "共 \(tracks.count) 首 · 剩余 \(remainingCount) 首 · \(Formatters.totalDuration(remainingMs))"
                )
                .font(.caption2)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 8)

            Divider()

            if tracks.isEmpty {
                ContentUnavailableView("播放队列为空", systemImage: "list.bullet")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List {
                    ForEach(Array(tracks.enumerated()), id: \.offset) { idx, track in
                        let isCur = idx == app.player.queue.currentIndex
                        HStack(spacing: 10) {
                            ArtworkView(
                                itemId: track.effectiveArtItemId,
                                tag: track.effectiveArtTag,
                                size: 34,
                                cornerRadius: 6,
                                requestSize: 96
                            )
                            VStack(alignment: .leading, spacing: 1) {
                                Text(track.name)
                                    .font(.system(size: 12.5, weight: isCur ? .semibold : .regular))
                                    .foregroundStyle(isCur ? Color.accentColor : .primary)
                                    .lineLimit(1)
                                Text(track.artistText)
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                            }
                            Spacer()
                            Button {
                                app.player.removeQueueItem(at: idx)
                            } label: {
                                Image(systemName: "xmark")
                                    .font(.system(size: 10, weight: .medium))
                                    .foregroundStyle(.secondary)
                            }
                            .buttonStyle(.plain)
                        }
                        .padding(.vertical, 3)
                        .contentShape(Rectangle())
                        .onTapGesture(count: 2) {
                            app.player.playAtQueueIndex(idx)
                        }
                        .listRowInsets(EdgeInsets(top: 2, leading: 10, bottom: 2, trailing: 10))
                    }
                    .onMove { source, destination in
                        app.player.moveQueueItems(from: source, to: destination)
                    }
                }
                .listStyle(.plain)
                .scrollContentBackground(.hidden)
            }
        }
    }
}

// MARK: - Immersive Now Playing Overlay (MeshGradient + Liquid Glass)

struct NowPlayingOverlayView: View {
    @Environment(AppModel.self) private var app
    @State private var palette: [Color] = [
        Color(red: 0.24, green: 0.18, blue: 0.42),
        Color(red: 0.46, green: 0.16, blue: 0.34),
        Color(red: 0.12, green: 0.26, blue: 0.42),
        Color(red: 0.08, green: 0.09, blue: 0.15),
    ]
    @State private var isScrubbing = false
    @State private var scrubPositionMs: Double = 0
    @State private var rightMode: InspectorTab = .lyrics

    var body: some View {
        let track = app.player.currentTrack
        let duration = max(Double(app.player.durationMs), 1)
        let shownPos = isScrubbing ? scrubPositionMs : Double(app.player.positionMs)

        ZStack {
            // 100% 不透明深色实底，彻底隔绝底层窗口内容
            Color(red: 0.06, green: 0.06, blue: 0.09)
                .ignoresSafeArea()

            if app.settings.blurEnabled {
                TimelineView(.animation(minimumInterval: 1.0 / 24.0, paused: !app.player.isPlaying)) { timeline in
                    let t = timeline.date.timeIntervalSinceReferenceDate * 0.20
                    let dx = Float(sin(t) * 0.14)
                    let dy = Float(cos(t * 0.85) * 0.14)
                    MeshGradient(
                        width: 3,
                        height: 3,
                        points: [
                            SIMD2(0.0, 0.0), SIMD2(0.5 + dx * 0.5, 0.0), SIMD2(1.0, 0.0),
                            SIMD2(0.0, 0.5 + dy * 0.5), SIMD2(0.5 + dx, 0.5 + dy), SIMD2(1.0, 0.5 - dy * 0.5),
                            SIMD2(0.0, 1.0), SIMD2(0.5 - dx * 0.5, 1.0), SIMD2(1.0, 1.0),
                        ],
                        colors: [
                            palette[0], palette[1], palette[2],
                            palette[2], palette[0], palette[3],
                            palette[3], palette[1], Color(red: 0.05, green: 0.05, blue: 0.08),
                        ]
                    )
                    .opacity(0.72)
                    .ignoresSafeArea()
                }

                // 统一暗角压暗，确保任何高亮封面下前景文字都清晰可读
                LinearGradient(
                    colors: [Color.black.opacity(0.28), Color.black.opacity(0.42), Color.black.opacity(0.62)],
                    startPoint: .top,
                    endPoint: .bottom
                )
                .ignoresSafeArea()
            }

            VStack(spacing: 0) {
                HStack(spacing: 10) {
                    Button {
                        withAnimation(.spring(duration: 0.32, bounce: 0.08)) {
                            app.nowPlayingExpanded = false
                        }
                    } label: {
                        Label("收起", systemImage: "chevron.down")
                            .font(.subheadline.weight(.semibold))
                            .padding(.horizontal, 14)
                            .padding(.vertical, 7)
                    }
                    .buttonStyle(.plain)
                    .foregroundStyle(.white)
                    .glassEffect(.regular.interactive(), in: .capsule)
                    .keyboardShortcut(.escape, modifiers: [])

                    Spacer()

                    GlassEffectContainer(spacing: 8) {
                        HStack(spacing: 8) {
                            PlaybackSpeedAndTimerMenu(onDarkSurface: true)
                                .glassEffect(.regular.interactive(), in: .capsule)

                            if let track {
                                Menu {
                                    Button("下一首播放", systemImage: "text.insert") {
                                        app.player.enqueueNext([track])
                                        app.library.toast("已添加到下一首播放")
                                    }
                                    Button("加入队列末尾", systemImage: "text.append") {
                                        app.player.enqueueEnd([track])
                                        app.library.toast("已加入播放队列")
                                    }
                                    Divider()
                                    Button("添加到歌单…", systemImage: "plus.rectangle.on.folder") {
                                        app.addToPlaylistTracks = [track]
                                    }
                                    Button("即时混音", systemImage: "sparkles") {
                                        app.startInstantMix(for: track)
                                    }
                                    Divider()
                                    if let albumId = track.albumId {
                                        Button("查看专辑", systemImage: "square.stack") {
                                            app.openAlbum(albumId)
                                        }
                                    }
                                    if let artistId = track.artistIds.first ?? track.albumArtistId {
                                        Button("查看艺术家", systemImage: "music.mic") {
                                            app.openArtist(artistId)
                                        }
                                    }
                                    Button("编辑元数据…", systemImage: "pencil") {
                                        app.editingTrack = track
                                    }
                                    Divider()
                                    TrackDownloadMenuButton(track: track)
                                } label: {
                                    Image(systemName: "ellipsis")
                                        .font(.subheadline.weight(.semibold))
                                        .foregroundStyle(.white)
                                        .padding(.horizontal, 10)
                                        .padding(.vertical, 7)
                                }
                                .menuStyle(.borderlessButton)
                                .menuIndicator(.hidden)
                                .fixedSize()
                                .glassEffect(.regular.interactive(), in: .capsule)
                                .help("更多操作")
                            }
                        }
                    }

                    Picker("", selection: $rightMode) {
                        ForEach(InspectorTab.allCases) { tab in
                            Text(tab.rawValue).tag(tab)
                        }
                    }
                    .pickerStyle(.segmented)
                    .frame(width: 150)
                }
                .padding(.horizontal, 28)
                .padding(.top, 22)

                HStack(spacing: 56) {
                    VStack(spacing: 20) {
                        ArtworkView(
                            itemId: track?.effectiveArtItemId,
                            tag: track?.effectiveArtTag,
                            size: 320,
                            cornerRadius: 18,
                            requestSize: 640
                        )
                        .shadow(color: .black.opacity(0.5), radius: 28, y: 14)
                        .scaleEffect(app.player.isPlaying ? 1.0 : 0.94)
                        .animation(.spring(duration: 0.42, bounce: 0.14), value: app.player.isPlaying)

                        VStack(spacing: 6) {
                            HStack(spacing: 8) {
                                Text(track?.name ?? "未在播放")
                                    .font(.system(size: 21, weight: .bold))
                                    .foregroundStyle(.white)
                                    .lineLimit(1)

                                if let track {
                                    Button {
                                        app.library.setFavorite(trackId: track.id, favorite: !track.favorite)
                                    } label: {
                                        Image(systemName: track.favorite ? "heart.fill" : "heart")
                                            .font(.title3)
                                            .foregroundStyle(track.favorite ? .pink : .white.opacity(0.75))
                                    }
                                    .buttonStyle(.plain)
                                }
                            }

                            if let track {
                                if !track.artistText.isEmpty {
                                    if let artistId = track.artistIds.first ?? track.albumArtistId {
                                        Button {
                                            app.openArtist(artistId)
                                        } label: {
                                            Text(track.artistText)
                                                .font(.title3)
                                                .foregroundStyle(.white.opacity(0.78))
                                                .lineLimit(1)
                                        }
                                        .buttonStyle(.plain)
                                        .help("查看艺术家")
                                    } else {
                                        Text(track.artistText)
                                            .font(.title3)
                                            .foregroundStyle(.white.opacity(0.72))
                                            .lineLimit(1)
                                    }
                                }

                                if !track.album.isEmpty {
                                    if let albumId = track.albumId {
                                        Button {
                                            app.openAlbum(albumId)
                                        } label: {
                                            Text(track.album)
                                                .font(.subheadline)
                                                .foregroundStyle(.white.opacity(0.56))
                                                .lineLimit(1)
                                        }
                                        .buttonStyle(.plain)
                                        .help("查看专辑")
                                    } else {
                                        Text(track.album)
                                            .font(.subheadline)
                                            .foregroundStyle(.white.opacity(0.56))
                                            .lineLimit(1)
                                    }
                                }
                            }

                            if let spec = track?.audioSpecSummary, !spec.isEmpty {
                                Text(spec)
                                    .font(.caption2.weight(.semibold).monospacedDigit())
                                    .foregroundStyle(.white.opacity(0.78))
                                    .padding(.horizontal, 10)
                                    .padding(.vertical, 3)
                                    .background(.white.opacity(0.12), in: Capsule())
                                    .padding(.top, 2)
                            }
                        }
                        .frame(width: 320)

                        VStack(spacing: 4) {
                            Slider(
                                value: Binding(
                                    get: { min(shownPos, duration) },
                                    set: { scrubPositionMs = $0 }
                                ),
                                in: 0...duration,
                                onEditingChanged: { editing in
                                    isScrubbing = editing
                                    if !editing {
                                        app.player.seek(toMs: Int64(scrubPositionMs))
                                    }
                                }
                            )
                            .tint(.white)

                            HStack {
                                Text(Formatters.duration(Int64(shownPos)))
                                Spacer()
                                Text(Formatters.duration(app.player.durationMs))
                            }
                            .font(.caption.monospacedDigit())
                            .foregroundStyle(.white.opacity(0.68))
                        }
                        .frame(width: 320)

                        HStack(spacing: 28) {
                            Button { app.player.toggleShuffle() } label: {
                                Image(systemName: "shuffle")
                                    .font(.system(size: 16, weight: .semibold))
                                    .foregroundStyle(app.player.queue.shuffleEnabled ? .white : .white.opacity(0.45))
                            }
                            .buttonStyle(.plain)

                            Button { app.player.previousTrack() } label: {
                                Image(systemName: "backward.fill")
                                    .font(.system(size: 22))
                                    .foregroundStyle(.white)
                            }
                            .buttonStyle(.plain)

                            Button { app.player.togglePlayPause() } label: {
                                Image(systemName: app.player.isPlaying ? "pause.fill" : "play.fill")
                                    .font(.system(size: 24, weight: .bold))
                                    .contentTransition(.symbolEffect(.replace))
                                    .foregroundStyle(.white)
                                    .frame(width: 56, height: 56)
                            }
                            .buttonStyle(.plain)
                            .glassEffect(.regular.interactive(), in: .circle)

                            Button { app.player.nextTrack() } label: {
                                Image(systemName: "forward.fill")
                                    .font(.system(size: 22))
                                    .foregroundStyle(.white)
                            }
                            .buttonStyle(.plain)

                            Button { app.player.cycleRepeatMode() } label: {
                                Image(systemName: app.player.queue.repeatMode == .one ? "repeat.1" : "repeat")
                                    .font(.system(size: 16, weight: .semibold))
                                    .foregroundStyle(app.player.queue.repeatMode == .off ? .white.opacity(0.45) : .white)
                            }
                            .buttonStyle(.plain)
                        }
                        .padding(.top, 2)
                    }
                    .frame(width: 340)

                    Group {
                        if rightMode == .lyrics {
                            LyricsPaneView(largeStyle: true)
                        } else {
                            QueuePaneView()
                                .background(.white.opacity(0.06), in: RoundedRectangle(cornerRadius: 16, style: .continuous))
                                .padding(.vertical, 20)
                        }
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                }
                .padding(.horizontal, 48)
                .padding(.bottom, 32)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .environment(\.colorScheme, .dark)
        .task(id: track?.id ?? "none") {
            guard let track,
                  let url = app.client.imageURL(itemId: track.effectiveArtItemId, tag: track.effectiveArtTag, size: 256),
                  let img = await app.artwork.image(for: url) else {
                return
            }
            let nsColors = app.artwork.paletteColors(for: url, image: img)
            withAnimation(.easeInOut(duration: 0.7)) {
                palette = nsColors.map { Color(nsColor: $0) }
            }
        }
    }
}
