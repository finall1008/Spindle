import SpindleCore
import SwiftUI

struct PlaylistDetailView: View {
    @Environment(AppModel.self) private var app
    let playlistId: String

    @State private var confirmDelete = false
    @State private var filterText = ""

    private var playlist: Playlist? {
        app.library.snapshot.playlists.first { $0.id == playlistId }
    }

    private var trackIds: [String] {
        app.library.playlistTrackIds(playlistId: playlistId)
    }

    private var allTracks: [Track] {
        app.library.tracks(for: trackIds)
    }

    private var hasPendingWrite: Bool {
        app.library.pending.playlists[playlistId] != nil
    }

    var body: some View {
        if let playlist {
            let tracks = allTracks
            let q = filterText.trimmingCharacters(in: .whitespacesAndNewlines)
            let isFiltered = !q.isEmpty
            let visibleTracks: [(offset: Int, element: Track)] = tracks.enumerated().filter { _, t in
                guard isFiltered else { return true }
                return t.name.localizedCaseInsensitiveContains(q)
                    || t.artistText.localizedCaseInsensitiveContains(q)
                    || t.album.localizedCaseInsensitiveContains(q)
            }

            VStack(spacing: 0) {
                header(playlist: playlist, tracks: tracks)

                if visibleTracks.isEmpty {
                    ContentUnavailableView("歌单为空", systemImage: "music.note.list", description: Text(isFiltered ? "没有匹配的曲目" : "右键任意歌曲即可添加到此歌单"))
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    List {
                        ForEach(visibleTracks, id: \.offset) { item in
                            TrackRowView(
                                track: item.element,
                                indexLabel: "\(item.offset + 1)",
                                playlistContext: (playlist.id, item.offset)
                            ) {
                                app.player.play(tracks: tracks, startIndex: item.offset)
                            }
                            .listRowInsets(EdgeInsets(top: 1, leading: 12, bottom: 1, trailing: 12))
                            .listRowSeparator(.hidden)
                            .listRowBackground(Color.clear)
                        }
                        .onMove { source, destination in
                            guard !isFiltered else { return }
                            app.library.movePlaylistItems(playlistId: playlist.id, from: source, to: destination)
                        }
                    }
                    .listStyle(.plain)
                    .scrollContentBackground(.hidden)
                    .contentMargins(.top, 6, for: .scrollContent)
                }
            }
            .navigationTitle(playlist.name)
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
        HStack(alignment: .bottom, spacing: 18) {
            PlaylistMosaicArtwork(tracks: tracks, size: 132, cornerRadius: 14)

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
                            .frame(width: 96)
                    }
                    .padding(.horizontal, 9)
                    .padding(.vertical, 5)
                    .glassEffect(.regular, in: .capsule)
                }

                Text("\(tracks.count) 首 · \(Formatters.totalDuration(tracks.reduce(0) { $0 + $1.durationMs }))")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)

                GlassEffectContainer(spacing: 8) {
                    HStack(spacing: 8) {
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
                            Label("随机", systemImage: "shuffle")
                        }
                        .buttonStyle(.glass)
                        .fixedSize()
                        .disabled(tracks.isEmpty)

                        Menu {
                            ForEach(TrackSortKey.allCases) { key in
                                if key == .random {
                                    Button("随机打乱") {
                                        app.library.sortPlaylist(playlistId: playlist.id, key: .random, descending: false)
                                    }
                                } else {
                                    Menu(key.label) {
                                        Button("升序") {
                                            app.library.sortPlaylist(playlistId: playlist.id, key: key, descending: false)
                                        }
                                        Button("降序") {
                                            app.library.sortPlaylist(playlistId: playlist.id, key: key, descending: true)
                                        }
                                    }
                                }
                            }
                        } label: {
                            Label("排序", systemImage: "arrow.up.arrow.down")
                        }
                        .buttonStyle(.glass)
                        .fixedSize()
                        .disabled(tracks.count < 2)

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
                            Button("离线下载整张歌单", systemImage: "arrow.down.circle") {
                                app.cache.download(tracks: tracks)
                                app.library.toast("已开始离线下载「\(playlist.name)」")
                            }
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
                .padding(.top, 2)
            }
            .frame(minWidth: 0, maxWidth: .infinity, alignment: .leading)
        }
        .padding(.horizontal, 22)
        .padding(.vertical, 18)
        .background(
            LinearGradient(
                colors: [Color.accentColor.opacity(0.12), .clear],
                startPoint: .topLeading,
                endPoint: .bottomTrailing
            )
            .backgroundExtensionEffect()
        )
    }
}
