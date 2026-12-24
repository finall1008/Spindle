import SpindleCore
import SwiftUI

private struct PendingPlaylistSort {
    let key: TrackSortKey
    let descending: Bool

    var title: String {
        if key == .random {
            return "随机打乱歌单顺序？"
        }
        return "按「\(key.label)」\(descending ? "降序" : "升序")重排歌单？"
    }
}

struct PlaylistDetailView: View {
    @Environment(AppModel.self) private var app
    let playlistId: String

    @State private var confirmDelete = false
    @State private var filterText = ""
    @State private var selectedOffsets = Set<Int>()
    @State private var isSelecting = false
    @State private var pendingSort: PendingPlaylistSort?

    private var playlist: Playlist? {
        app.library.snapshot.playlists.first { $0.id == playlistId }
    }

    private var trackIds: [String] {
        app.library.playlistTrackIds(playlistId: playlistId)
    }

    private var indexedTracks: [(offset: Int, element: Track)] {
        let map = app.library.snapshot.tracks
        return trackIds.enumerated().compactMap { offset, id in
            map[id].map { (offset: offset, element: $0) }
        }
    }

    private var hasPendingWrite: Bool {
        app.library.pending.playlists[playlistId] != nil
    }

    var body: some View {
        if let playlist {
            let currentTrackIds = trackIds
            let indexed = indexedTracks
            let tracks = indexed.map(\.element)
            let q = filterText.trimmingCharacters(in: .whitespacesAndNewlines)
            let isFiltered = !q.isEmpty
            let visibleTracks: [(offset: Int, element: Track, playIndex: Int)] = indexed.enumerated().compactMap { playIdx, item in
                guard !isFiltered
                    || item.element.name.localizedCaseInsensitiveContains(q)
                    || item.element.artistText.localizedCaseInsensitiveContains(q)
                    || item.element.album.localizedCaseInsensitiveContains(q) else {
                    return nil
                }
                return (offset: item.offset, element: item.element, playIndex: playIdx)
            }

            let visibleOffsets = Set(visibleTracks.map(\.offset))
            let validSelection = selectedOffsets.intersection(visibleOffsets)
            let showBatchBar = isSelecting || validSelection.count > 1

            VStack(spacing: 0) {
                header(playlist: playlist, tracks: tracks)

                if visibleTracks.isEmpty {
                    ContentUnavailableView("歌单为空", systemImage: "music.note.list", description: Text(isFiltered ? "没有匹配的曲目" : "右键任意歌曲即可添加到此歌单"))
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    ZStack(alignment: .bottom) {
                        Group {
                            if isSelecting {
                                List {
                                    playlistRows(
                                        playlist: playlist,
                                        tracks: tracks,
                                        visibleTracks: visibleTracks,
                                        isFiltered: isFiltered,
                                        canMove: !isFiltered && indexed.count == currentTrackIds.count
                                    )
                                }
                            } else {
                                List(selection: $selectedOffsets) {
                                    playlistRows(
                                        playlist: playlist,
                                        tracks: tracks,
                                        visibleTracks: visibleTracks,
                                        isFiltered: isFiltered,
                                        canMove: !isFiltered && indexed.count == currentTrackIds.count
                                    )
                                }
                            }
                        }
                        .listStyle(.plain)
                        .scrollContentBackground(.hidden)
                        .contentMargins(.top, 6, for: .scrollContent)
                        .contentMargins(.bottom, showBatchBar ? 68 : 0, for: .scrollContent)

                        if showBatchBar {
                            batchSelectionBar(
                                playlistId: playlist.id,
                                selectedOffsets: validSelection,
                                allVisibleOffsets: visibleOffsets
                            )
                            .transition(.move(edge: .bottom).combined(with: .opacity))
                        }
                    }
                    .animation(.spring(duration: 0.25, bounce: 0.1), value: showBatchBar)
                }
            }
            .navigationTitle(playlist.name)
            .onChange(of: playlistId) { _, _ in
                selectedOffsets.removeAll()
                isSelecting = false
            }
            .onChange(of: currentTrackIds) { _, _ in
                selectedOffsets.removeAll()
            }
            .alert(
                pendingSort?.title ?? "排序歌单？",
                isPresented: Binding(
                    get: { pendingSort != nil },
                    set: { if !$0 { pendingSort = nil } }
                ),
                presenting: pendingSort
            ) { req in
                Button("取消", role: .cancel) { pendingSort = nil }
                Button("确认排序", role: .destructive) {
                    app.library.sortPlaylist(playlistId: playlist.id, key: req.key, descending: req.descending)
                    selectedOffsets.removeAll()
                    isSelecting = false
                    pendingSort = nil
                }
            } message: { _ in
                Text("将按所选顺序直接改写 Emby 服务器 / .m3u8 文件中的歌单顺序。")
            }
            .alert("删除歌单「\(playlist.name)」？", isPresented: $confirmDelete) {
                Button("取消", role: .cancel) {}
                Button("删除", role: .destructive) {
                    Task {
                        do {
                            try await app.library.deletePlaylist(playlistId: playlist.id)
                            app.selection = .home
                        } catch {
                            app.library.toast("删除失败：\(error.localizedDescription)")
                        }
                    }
                }
            } message: {
                Text("此操作会同步删除 Emby 服务器上的该歌单。")
            }
        } else {
            ContentUnavailableView("歌单不存在", systemImage: "music.note.list")
        }
    }

    private func header(playlist: Playlist, tracks: [Track]) -> some View {
        HStack(alignment: .bottom, spacing: 16) {
            PlaylistMosaicArtwork(tracks: tracks, size: 120, cornerRadius: 14)

            VStack(alignment: .leading, spacing: 8) {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text(playlist.name)
                        .font(.system(size: 26, weight: .bold))
                        .lineLimit(1)

                    if hasPendingWrite {
                        Image(systemName: "arrow.triangle.2.circlepath")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }

                    Spacer(minLength: 8)

                    HStack(spacing: 5) {
                        Image(systemName: "line.3.horizontal.decrease")
                            .foregroundStyle(.secondary)
                            .font(.caption)
                        TextField("过滤…", text: $filterText)
                            .textFieldStyle(.plain)
                            .frame(minWidth: 60, idealWidth: 88, maxWidth: 96)
                    }
                    .padding(.horizontal, 9)
                    .padding(.vertical, 5)
                    .glassEffect(.regular, in: .capsule)
                }

                Text("\(tracks.count) 首 · \(Formatters.totalDuration(tracks.reduce(0) { $0 + $1.durationMs }))")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)

                ViewThatFits(in: .horizontal) {
                    playlistActions(playlist: playlist, tracks: tracks, compact: false)
                    playlistActions(playlist: playlist, tracks: tracks, compact: true)
                }
                .padding(.top, 2)
            }
            .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 16)
        .background(
            LinearGradient(
                colors: [Color.accentColor.opacity(0.12), .clear],
                startPoint: .topLeading,
                endPoint: .bottomTrailing
            )
            .backgroundExtensionEffect()
        )
    }

    private func playlistActions(playlist: Playlist, tracks: [Track], compact: Bool) -> some View {
        GlassEffectContainer(spacing: compact ? 6 : 8) {
            HStack(spacing: compact ? 6 : 8) {
                Button {
                    app.player.play(tracks: tracks, startIndex: 0)
                } label: {
                    Label("播放", systemImage: "play.fill")
                }
                .buttonStyle(.glassProminent)
                .fixedSize()
                .disabled(tracks.isEmpty)

                Button {
                    app.player.playShuffled(tracks: tracks)
                } label: {
                    if compact {
                        Image(systemName: "shuffle")
                    } else {
                        Label("随机", systemImage: "shuffle")
                    }
                }
                .buttonStyle(.glass)
                .fixedSize()
                .help("随机播放")
                .disabled(tracks.isEmpty)

                Menu {
                    ForEach(TrackSortKey.allCases) { key in
                        if key == .random {
                            Button("随机打乱") {
                                pendingSort = PendingPlaylistSort(key: .random, descending: false)
                            }
                        } else {
                            Menu(key.label) {
                                Button("升序") {
                                    pendingSort = PendingPlaylistSort(key: key, descending: false)
                                }
                                Button("降序") {
                                    pendingSort = PendingPlaylistSort(key: key, descending: true)
                                }
                            }
                        }
                    }
                } label: {
                    if compact {
                        Image(systemName: "arrow.up.arrow.down")
                    } else {
                        Label("排序", systemImage: "arrow.up.arrow.down")
                    }
                }
                .buttonStyle(.glass)
                .fixedSize()
                .help("永久排序歌单")
                .disabled(tracks.count < 2)

                Button {
                    if isSelecting {
                        isSelecting = false
                        selectedOffsets.removeAll()
                    } else {
                        isSelecting = true
                    }
                } label: {
                    Image(systemName: isSelecting ? "checkmark.circle.fill" : "checklist")
                        .foregroundStyle(isSelecting ? Color.accentColor : .primary)
                }
                .buttonStyle(.glass)
                .fixedSize()
                .disabled(tracks.isEmpty)
                .help(isSelecting ? "完成多选" : "批量选择")

                let pinned = app.settings.isPinned(playlist.id)
                Button {
                    app.settings.togglePinned(playlist.id)
                } label: {
                    Image(systemName: pinned ? "pin.fill" : "pin")
                }
                .buttonStyle(.glass)
                .fixedSize()
                .help(pinned ? "取消固定" : "固定到首页")

                Menu {
                    Button("全部加入播放队列", systemImage: "text.append") {
                        app.player.enqueueEnd(tracks)
                        app.library.toast("已将 \(tracks.count) 首曲目加入播放队列")
                    }
                    .disabled(tracks.isEmpty)

                    Button("离线下载整张歌单", systemImage: "arrow.down.circle") {
                        app.cache.download(tracks: tracks)
                        app.library.toast("已开始离线下载「\(playlist.name)」")
                    }
                    .disabled(tracks.isEmpty)

                    Button("重命名歌单…", systemImage: "pencil") {
                        app.renamingPlaylist = playlist
                    }
                    if playlist.canDelete || !playlist.isFileBacked {
                        Divider()
                        Button("删除歌单…", systemImage: "trash", role: .destructive) {
                            confirmDelete = true
                        }
                    }
                } label: {
                    Image(systemName: "ellipsis")
                }
                .buttonStyle(.glass)
                .fixedSize()
            }
        }
    }

    @ViewBuilder
    private func playlistRows(
        playlist: Playlist,
        tracks: [Track],
        visibleTracks: [(offset: Int, element: Track, playIndex: Int)],
        isFiltered: Bool,
        canMove: Bool
    ) -> some View {
        ForEach(visibleTracks, id: \.offset) { item in
            let isRowSelected = selectedOffsets.contains(item.offset)
            HStack(spacing: 8) {
                if isSelecting {
                    Button {
                        toggleSelection(offset: item.offset)
                    } label: {
                        Image(systemName: isRowSelected ? "checkmark.circle.fill" : "circle")
                            .font(.system(size: 16))
                            .foregroundStyle(isRowSelected ? Color.accentColor : .secondary)
                    }
                    .buttonStyle(.plain)
                }
                TrackRowView(
                    track: item.element,
                    indexLabel: "\(item.playIndex + 1)",
                    playlistContext: (playlist.id, item.offset)
                ) {
                    if isSelecting {
                        toggleSelection(offset: item.offset)
                    } else {
                        app.player.play(tracks: tracks, startIndex: item.playIndex)
                    }
                }
            }
            .contentShape(Rectangle())
            .onTapGesture {
                if isSelecting {
                    toggleSelection(offset: item.offset)
                }
            }
            .tag(item.offset)
            .listRowInsets(EdgeInsets(top: 1, leading: 12, bottom: 1, trailing: 12))
            .listRowSeparator(.hidden)
            .listRowBackground(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(isRowSelected ? Color.accentColor.opacity(0.16) : .clear)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 1)
            )
        }
        .onMove { source, destination in
            guard canMove && !isFiltered else { return }
            selectedOffsets.removeAll()
            app.library.movePlaylistItems(playlistId: playlist.id, from: source, to: destination)
        }
    }

    private func toggleSelection(offset: Int) {
        if selectedOffsets.contains(offset) {
            selectedOffsets.remove(offset)
        } else {
            selectedOffsets.insert(offset)
        }
    }

    private func batchSelectionBar(
        playlistId: String,
        selectedOffsets: Set<Int>,
        allVisibleOffsets: Set<Int>
    ) -> some View {
        let allSelected = !allVisibleOffsets.isEmpty && selectedOffsets.count == allVisibleOffsets.count
        return HStack(spacing: 12) {
            Button(allSelected ? "取消全选" : "全选") {
                if allSelected {
                    self.selectedOffsets.removeAll()
                } else {
                    self.selectedOffsets = allVisibleOffsets
                }
            }
            .buttonStyle(.glass)
            .controlSize(.small)

            Text("已选 \(selectedOffsets.count) 首")
                .font(.subheadline.weight(.medium))
                .foregroundStyle(.secondary)

            Spacer()

            Button("取消选择") {
                self.selectedOffsets.removeAll()
                self.isSelecting = false
            }
            .buttonStyle(.glass)
            .controlSize(.small)

            Button(role: .destructive) {
                guard !selectedOffsets.isEmpty else { return }
                let count = selectedOffsets.count
                app.library.removeFromPlaylist(playlistId: playlistId, positions: IndexSet(selectedOffsets))
                app.library.toast("已从歌单移除 \(count) 首曲目")
                self.selectedOffsets.removeAll()
                self.isSelecting = false
            } label: {
                Label("移除已选 \(selectedOffsets.count) 首", systemImage: "minus.circle")
            }
            .buttonStyle(.glassProminent)
            .tint(.red)
            .controlSize(.small)
            .disabled(selectedOffsets.isEmpty)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
        .glassEffect(.regular, in: .capsule)
        .padding(.horizontal, 20)
        .padding(.bottom, 12)
    }
}
