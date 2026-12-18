import AppKit
import SpindleCore
import SwiftUI

// MARK: - Bottom Liquid Glass Floating Player Bar

struct BottomPlayerBar: View {
    @Environment(AppModel.self) private var app
    @Namespace private var glassNS
    @State private var isScrubbing = false
    @State private var scrubPositionMs: Double = 0

    var body: some View {
        let track = app.player.currentTrack
        let duration = max(Double(app.player.durationMs), 1)
        let shownPos = isScrubbing ? scrubPositionMs : Double(app.player.positionMs)

        GlassEffectContainer(spacing: 10) {
            HStack(spacing: 10) {
                // 左胶囊：封面 + 曲目 + 喜欢
                HStack(spacing: 8) {
                    ArtworkView(
                        itemId: track?.effectiveArtItemId,
                        tag: track?.effectiveArtTag,
                        size: 38,
                        cornerRadius: 8,
                        requestSize: 192
                    )

                    VStack(alignment: .leading, spacing: 2) {
                        if let track {
                            Text(track.name)
                                .font(.system(size: 13, weight: .semibold))
                                .lineLimit(1)
                            Text(track.artistText.isEmpty ? track.album : track.artistText)
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        } else {
                            Text("留声 Spindle")
                                .font(.system(size: 13, weight: .semibold))
                                .foregroundStyle(.secondary)
                            Text("未在播放")
                                .font(.caption2)
                                .foregroundStyle(.tertiary)
                        }
                    }
                    .frame(minWidth: 64, idealWidth: 136, maxWidth: 176, alignment: .leading)

                    if let track {
                        Button {
                            app.library.setFavorite(trackId: track.id, favorite: !track.favorite)
                        } label: {
                            Image(systemName: track.favorite ? "heart.fill" : "heart")
                                .font(.system(size: 13, weight: .medium))
                                .foregroundStyle(track.favorite ? .pink : .secondary)
                                .frame(width: 24, height: 24)
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(.leading, 7)
                .padding(.trailing, 10)
                .padding(.vertical, 6)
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
                    HStack(spacing: 14) {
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

                    HStack(spacing: 6) {
                        Text(Formatters.duration(Int64(shownPos)))
                            .font(.system(size: 10).monospacedDigit())
                            .foregroundStyle(.secondary)
                            .frame(width: 34, alignment: .trailing)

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
                        .controlSize(.mini)
                        .disabled(track == nil)

                        Text(Formatters.duration(app.player.durationMs))
                            .font(.system(size: 10).monospacedDigit())
                            .foregroundStyle(.secondary)
                            .frame(width: 34, alignment: .leading)
                    }
                }
                .padding(.horizontal, 14)
                .padding(.vertical, 6)
                .frame(minWidth: 180, idealWidth: 320, maxWidth: 420)
                .glassEffect(.regular, in: .capsule)
                .glassEffectID("transport", in: glassNS)

                // 右胶囊：倍速/定时、音量、歌词、队列
                HStack(spacing: 8) {
                    Menu {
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
                            Button("关闭定时") { app.player.setSleepTimer(minutes: nil) }
                            ForEach([15, 30, 45, 60, 90], id: \.self) { mins in
                                Button("\(mins) 分钟后停止") {
                                    app.player.setSleepTimer(minutes: mins)
                                    app.library.toast("将在 \(mins) 分钟后停止播放")
                                }
                            }
                        }
                    } label: {
                        Image(systemName: app.player.sleepTimerEnd != nil ? "moon.zzz.fill" : "gauge.with.needle")
                            .font(.system(size: 12.5))
                            .foregroundStyle(app.player.sleepTimerEnd != nil || abs(app.player.playbackRate - 1.0) > 0.01 ? Color.accentColor : .secondary)
                    }
                    .menuStyle(.borderlessButton)
                    .fixedSize()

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
                .padding(.horizontal, 12)
                .padding(.vertical, 11)
                .glassEffect(.regular, in: .capsule)
                .glassEffectID("utilities", in: glassNS)
            }
            .padding(.horizontal, 14)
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
                                        app.player.seek(toMs: ms)
                                    }
                                }
                        }
                    }
                    .padding(.horizontal, largeStyle ? 28 : 16)
                    .padding(.vertical, largeStyle ? 56 : 24)
                }
                .scrollEdgeEffectStyle(.soft, for: .vertical)
                .onChange(of: activeIndex) { _, newIdx in
                    guard let newIdx else { return }
                    withAnimation(.spring(duration: 0.45, bounce: 0.05)) {
                        proxy.scrollTo(newIdx, anchor: .center)
                    }
                }
            }
        }
    }
}

struct QueuePaneView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        let tracks = app.player.queueTracks
        VStack(spacing: 0) {
            HStack {
                Text("\(tracks.count) 首曲目")
                    .font(.caption)
                    .foregroundStyle(.secondary)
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
                Button("清空") {
                    app.player.stopAndClear()
                }
                .buttonStyle(.plain)
                .font(.caption)
                .foregroundStyle(.secondary)
                .disabled(tracks.isEmpty)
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
                HStack {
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

                    Spacer()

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

                            Text(track?.artistText ?? "")
                                .font(.title3)
                                .foregroundStyle(.white.opacity(0.72))
                                .lineLimit(1)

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
