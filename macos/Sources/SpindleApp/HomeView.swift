import SpindleCore
import SwiftUI

struct HomeView: View {
    @Environment(AppModel.self) private var app
    @State private var randomAlbumIds: [String] = []

    private var pinnedItems: [PinnedCardItem] {
        var out: [PinnedCardItem] = []
        for key in app.settings.pinnedPlaylists {
            if key.hasPrefix("smart:") {
                let id = String(key.dropFirst("smart:".count))
                if let sp = app.smartPlaylists.items.first(where: { $0.id == id }) {
                    let tracks = sp.evaluate(tracks: app.library.snapshot.tracks.values)
                    out.append(PinnedCardItem(key: key, title: sp.name, subtitle: "\(tracks.count) 首", tracks: tracks, target: .smartPlaylist(id)))
                }
            } else if let pl = app.library.snapshot.playlists.first(where: { $0.id == key }) {
                let tracks = app.library.tracks(for: app.library.playlistTrackIds(playlistId: pl.id))
                out.append(PinnedCardItem(key: key, title: pl.name, subtitle: "\(tracks.count) 首", tracks: tracks, target: .playlist(pl.id)))
            }
        }
        return out
    }

    private var recentAlbums: [Album] {
        Array(app.library.snapshot.albums.values.sorted(by: .dateAdded, descending: true).prefix(12))
    }

    private var mostPlayedTracks: [Track] {
        Array(app.library.snapshot.tracks.values.filter { $0.playCount > 0 }.sorted(by: .playCount, descending: true).prefix(8))
    }

    private var recentTracks: [Track] {
        Array(app.library.snapshot.tracks.values.filter { $0.lastPlayed > 0 }.sorted(by: .lastPlayed, descending: true).prefix(8))
    }

    private var randomAlbums: [Album] {
        randomAlbumIds.compactMap { app.library.snapshot.albums[$0] }
    }

    private func refreshRandomAlbums() {
        randomAlbumIds = Array(app.library.snapshot.albums.values.shuffled().prefix(12)).map(\.id)
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 28) {
                headerBanner

                if !pinnedItems.isEmpty {
                    VStack(alignment: .leading, spacing: 14) {
                        SectionHeader(title: "固定的歌单", subtitle: nil)
                        GlassEffectContainer(spacing: 14) {
                            LazyVGrid(columns: [GridItem(.adaptive(minimum: 230, maximum: 290), spacing: 14)], spacing: 14) {
                                ForEach(pinnedItems) { item in
                                    PinnedPlaylistCard(item: item)
                                }
                            }
                        }
                    }
                }

                if !recentAlbums.isEmpty {
                    VStack(alignment: .leading, spacing: 14) {
                        HStack {
                            SectionHeader(title: "最近添加", subtitle: nil)
                            Spacer()
                            Button("查看全部") { app.selection = .albums }
                                .buttonStyle(.glass)
                                .controlSize(.small)
                        }
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 16) {
                                ForEach(recentAlbums) { album in
                                    AlbumCardView(album: album, width: 158)
                                }
                            }
                            .padding(.vertical, 4)
                        }
                    }
                }

                if !mostPlayedTracks.isEmpty {
                    VStack(alignment: .leading, spacing: 10) {
                        HStack {
                            SectionHeader(title: "最常播放", subtitle: nil)
                            Spacer()
                            Button("播放全部") {
                                app.player.play(tracks: mostPlayedTracks, startIndex: 0)
                            }
                            .buttonStyle(.glass)
                            .controlSize(.small)
                        }
                        VStack(spacing: 2) {
                            ForEach(Array(mostPlayedTracks.enumerated()), id: \.element.id) { idx, track in
                                TrackRowView(track: track, indexLabel: "\(idx + 1)") {
                                    app.player.play(tracks: mostPlayedTracks, startIndex: idx)
                                }
                            }
                        }
                    }
                }

                if !recentTracks.isEmpty {
                    VStack(alignment: .leading, spacing: 10) {
                        HStack {
                            SectionHeader(title: "最近播放", subtitle: nil)
                            Spacer()
                            Button("查看全部") { app.selection = .recentlyPlayed }
                                .buttonStyle(.glass)
                                .controlSize(.small)
                        }
                        VStack(spacing: 2) {
                            ForEach(Array(recentTracks.enumerated()), id: \.element.id) { idx, track in
                                TrackRowView(track: track) {
                                    app.player.play(tracks: recentTracks, startIndex: idx)
                                }
                            }
                        }
                    }
                }

                if !randomAlbums.isEmpty {
                    VStack(alignment: .leading, spacing: 14) {
                        HStack {
                            SectionHeader(title: "随便听听", subtitle: nil)
                            Spacer()
                            Button {
                                refreshRandomAlbums()
                            } label: {
                                Label("换一批", systemImage: "arrow.clockwise")
                            }
                            .buttonStyle(.glass)
                            .controlSize(.small)
                        }
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 16) {
                                ForEach(randomAlbums) { album in
                                    AlbumCardView(album: album, width: 158)
                                }
                            }
                            .padding(.vertical, 4)
                        }
                    }
                }
            }
            .padding(.horizontal, 28)
            .padding(.vertical, 20)
        }
        .navigationTitle("首页")
        .onAppear {
            if randomAlbums.isEmpty && !app.library.snapshot.albums.isEmpty {
                refreshRandomAlbums()
            }
        }
        .onChange(of: app.library.snapshot.albums.count) { _, _ in
            refreshRandomAlbums()
        }
    }

    private var headerBanner: some View {
        HStack(alignment: .center, spacing: 16) {
            VStack(alignment: .leading, spacing: 4) {
                Text(app.settings.session?.serverName.isEmpty == false ? app.settings.session!.serverName : "留声 Spindle")
                    .font(.system(size: 30, weight: .bold))
                Text("\(app.library.snapshot.tracks.count) 首歌曲 · \(app.library.snapshot.albums.count) 张专辑 · \(app.library.snapshot.playlists.count) 个歌单")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            Button {
                let all = Array(app.library.snapshot.tracks.values)
                app.player.playShuffled(tracks: all)
            } label: {
                Label("全库随机播放", systemImage: "shuffle")
            }
            .buttonStyle(.glassProminent)
            .controlSize(.large)
            .disabled(app.library.snapshot.tracks.isEmpty)
        }
        .padding(20)
        .background(
            LinearGradient(
                colors: [Color.accentColor.opacity(0.16), Color.purple.opacity(0.08), .clear],
                startPoint: .topLeading,
                endPoint: .bottomTrailing
            )
            .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
            .backgroundExtensionEffect()
        )
    }
}

private struct SectionHeader: View {
    let title: String
    let subtitle: String?

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text(title)
                .font(.title3.weight(.bold))
            if let subtitle {
                Text(subtitle)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
    }
}

private struct PinnedCardItem: Identifiable {
    let key: String
    let title: String
    let subtitle: String
    let tracks: [Track]
    let target: SidebarItem
    var id: String { key }
}

private struct PinnedPlaylistCard: View {
    @Environment(AppModel.self) private var app
    let item: PinnedCardItem

    var body: some View {
        HStack(spacing: 12) {
            PlaylistMosaicArtwork(tracks: item.tracks, size: 58, cornerRadius: 10)
            VStack(alignment: .leading, spacing: 3) {
                Text(item.title)
                    .font(.system(size: 14, weight: .semibold))
                    .lineLimit(1)
                Text(item.subtitle)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            Spacer(minLength: 4)
            Button {
                app.player.playShuffled(tracks: item.tracks)
            } label: {
                Image(systemName: "shuffle")
                    .font(.system(size: 13, weight: .semibold))
                    .frame(width: 28, height: 28)
            }
            .buttonStyle(.glassProminent)
            .clipShape(.circle)
            .help("随机播放此歌单")
            .disabled(item.tracks.isEmpty)
        }
        .padding(10)
        .contentShape(.rect(cornerRadius: 16))
        .glassEffect(.regular.interactive(), in: .rect(cornerRadius: 16))
        .onTapGesture {
            app.selection = item.target
        }
        .contextMenu {
            Button("随机播放", systemImage: "shuffle") {
                app.player.playShuffled(tracks: item.tracks)
            }
            Button("顺序播放", systemImage: "play.fill") {
                app.player.play(tracks: item.tracks, startIndex: 0)
            }
            Divider()
            Button("取消固定", systemImage: "pin.slash") {
                app.settings.togglePinned(item.key)
            }
        }
    }
}
