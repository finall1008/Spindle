import SpindleCore
import SwiftUI

struct MainShellView: View {
    @Environment(AppModel.self) private var app
    @State private var deletingPlaylist: Playlist?

    var body: some View {
        @Bindable var bindApp = app

        ZStack {
            NavigationSplitView {
                sidebar
                    .navigationSplitViewColumnWidth(min: 196, ideal: 224, max: 280)
            } detail: {
                HStack(spacing: 0) {
                    NavigationStack(path: $bindApp.navigationPath) {
                        Group {
                            if !app.searchText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                                SearchResultsView(query: app.searchText)
                            } else {
                                detailContent
                            }
                        }
                        .frame(minWidth: 440, maxWidth: .infinity, maxHeight: .infinity)
                        .navigationDestination(for: DetailRoute.self) { route in
                            switch route {
                            case .album(let id): AlbumDetailView(albumId: id)
                            case .artist(let id): ArtistDetailView(artistId: id)
                            case .genre(let name): GenreDetailView(genre: name)
                            }
                        }
                    }
                    .scrollEdgeEffectStyle(.soft, for: .all)
                    .safeAreaBar(edge: .bottom) {
                        BottomPlayerBar()
                    }
                    .frame(minWidth: 440, maxWidth: .infinity, maxHeight: .infinity)

                    if app.inspectorVisible {
                        Divider()
                        InspectorPanelView()
                            .frame(width: 280)
                            .frame(maxHeight: .infinity)
                            .background(.background)
                            .transition(.move(edge: .trailing).combined(with: .opacity))
                    }
                }
                .clipped()
            }
            .searchable(text: $bindApp.searchText, placement: .toolbar, prompt: "搜索歌曲、专辑、艺术家或歌单")
            .toolbar {
                ToolbarItemGroup(placement: .primaryAction) {
                    Button {
                        Task { _ = await app.library.sync(full: false) }
                    } label: {
                        if case .running = app.library.syncState {
                            ProgressView().controlSize(.small)
                        } else {
                            Label("同步", systemImage: "arrow.triangle.2.circlepath")
                        }
                    }
                    .help("立即与 Emby 增量同步（⌘R）")

                    Button {
                        app.toggleInspector(.lyrics)
                    } label: {
                        Label("歌词", systemImage: "quote.bubble")
                    }
                    .help("显示/隐藏歌词面板（⌘L）")

                    Button {
                        app.toggleInspector(.queue)
                    } label: {
                        Label("队列", systemImage: "list.bullet")
                    }
                    .help("显示/隐藏播放队列（⌘⇧U）")
                }
            }
            .toolbarVisibility(app.nowPlayingExpanded ? .hidden : .automatic, for: .windowToolbar)
            .opacity(app.nowPlayingExpanded ? 0 : 1)
            .allowsHitTesting(!app.nowPlayingExpanded)

            if app.nowPlayingExpanded {
                NowPlayingOverlayView()
                    .transition(.opacity)
                    .zIndex(20)
            }

            if let toast = app.library.toastMessage {
                VStack {
                    Text(toast)
                        .font(.subheadline.weight(.medium))
                        .padding(.horizontal, 18)
                        .padding(.vertical, 10)
                        .glassEffect(.regular, in: .capsule)
                        .padding(.top, 16)
                    Spacer()
                }
                .transition(.move(edge: .top).combined(with: .opacity))
                .allowsHitTesting(false)
                .zIndex(30)
            }
        }
        .toolbarVisibility(app.nowPlayingExpanded ? .hidden : .automatic, for: .windowToolbar)
        .animation(.spring(duration: 0.28, bounce: 0.12), value: app.library.toastMessage)
        .sheet(isPresented: Binding(
            get: { app.addToPlaylistTracks != nil },
            set: { if !$0 { app.addToPlaylistTracks = nil } }
        )) {
            if let tracks = app.addToPlaylistTracks {
                AddToPlaylistSheet(tracks: tracks)
            }
        }
        .sheet(item: $bindApp.editingTrack) { track in
            MetadataEditorSheet(track: track)
        }
        .sheet(isPresented: $bindApp.creatingSmartPlaylist) {
            SmartPlaylistEditorSheet(existing: nil)
        }
        .sheet(item: $bindApp.editingSmartPlaylist) { sp in
            SmartPlaylistEditorSheet(existing: sp)
        }
        .sheet(isPresented: $bindApp.creatingPlaylistSheet) {
            CreatePlaylistSheet()
        }
        .sheet(item: $bindApp.renamingPlaylist) { pl in
            RenamePlaylistSheet(playlist: pl)
        }
        .sheet(isPresented: $bindApp.showingEqualizerSheet) {
            EqualizerSheetView()
        }
        .alert(
            "删除歌单「\(deletingPlaylist?.name ?? "")」？",
            isPresented: Binding(
                get: { deletingPlaylist != nil },
                set: { if !$0 { deletingPlaylist = nil } }
            ),
            presenting: deletingPlaylist
        ) { pl in
            Button("取消", role: .cancel) { deletingPlaylist = nil }
            Button("删除", role: .destructive) {
                let targetId = pl.id
                deletingPlaylist = nil
                Task {
                    do {
                        try await app.library.deletePlaylist(playlistId: targetId)
                        if app.selection == .playlist(targetId) {
                            app.selection = .home
                        }
                    } catch {
                        app.library.toast("删除失败：\(error.localizedDescription)")
                    }
                }
            }
        } message: { _ in
            Text("此操作会同步删除 Emby 服务器上的该歌单。")
        }
    }

    private var sidebar: some View {
        @Bindable var bindApp = app

        return List(selection: $bindApp.selection) {
            Section {
                Label("首页", systemImage: "house")
                    .tag(SidebarItem.home)
            }

            Section("音乐库") {
                Label("全部歌曲", systemImage: "music.note")
                    .badge(app.library.snapshot.tracks.count)
                    .tag(SidebarItem.songs)
                Label("专辑", systemImage: "square.stack")
                    .badge(app.library.snapshot.albums.count)
                    .tag(SidebarItem.albums)
                Label("艺术家", systemImage: "music.mic")
                    .badge(app.library.snapshot.artists.count)
                    .tag(SidebarItem.artists)
                Label("流派", systemImage: "guitars")
                    .badge(app.library.snapshot.genres.count)
                    .tag(SidebarItem.genres)
            }

            Section("精选") {
                Label("我喜欢", systemImage: "heart")
                    .tag(SidebarItem.favorites)
                Label("最近添加", systemImage: "clock.badge.plus")
                    .tag(SidebarItem.recentlyAdded)
                Label("最常播放", systemImage: "flame")
                    .tag(SidebarItem.mostPlayed)
                Label("最近播放", systemImage: "clock.arrow.circlepath")
                    .tag(SidebarItem.recentlyPlayed)
                Label("已下载", systemImage: "arrow.down.circle")
                    .badge(app.cache.downloadedIds.count)
                    .tag(SidebarItem.downloaded)
            }

            Section {
                ForEach(app.smartPlaylists.items) { sp in
                    HStack {
                        Label(sp.name, systemImage: "wand.and.stars")
                            .lineLimit(1)
                        Spacer()
                        if app.settings.isPinned("smart:\(sp.id)") {
                            Image(systemName: "pin.fill")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        }
                    }
                    .tag(SidebarItem.smartPlaylist(sp.id))
                    .contextMenu {
                        Button("编辑规则…", systemImage: "slider.horizontal.3") {
                            app.editingSmartPlaylist = sp
                        }
                        Button(app.settings.isPinned("smart:\(sp.id)") ? "取消固定" : "固定到首页", systemImage: "pin") {
                            app.settings.togglePinned("smart:\(sp.id)")
                        }
                        Divider()
                        Button("删除", systemImage: "trash", role: .destructive) {
                            app.smartPlaylists.delete(id: sp.id)
                        }
                    }
                }
            } header: {
                HStack {
                    Text("智能歌单")
                    Spacer()
                    Button {
                        app.creatingSmartPlaylist = true
                    } label: {
                        Image(systemName: "plus")
                            .font(.caption.weight(.semibold))
                    }
                    .buttonStyle(.plain)
                    .help("新建智能歌单")
                }
            }

            Section {
                ForEach(app.library.snapshot.playlists) { pl in
                    HStack(spacing: 6) {
                        Label(pl.name, systemImage: pl.isFileBacked ? "doc.text" : "music.note.list")
                            .lineLimit(1)
                        Spacer()
                        if app.library.pending.playlists[pl.id] != nil {
                            Circle()
                                .fill(.orange)
                                .frame(width: 6, height: 6)
                                .help("有待写回 Emby 的修改")
                        }
                        if app.settings.isPinned(pl.id) {
                            Image(systemName: "pin.fill")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        }
                    }
                    .tag(SidebarItem.playlist(pl.id))
                    .contextMenu {
                        let tracks = app.library.tracks(for: app.library.playlistTrackIds(playlistId: pl.id))
                        Button("随机播放", systemImage: "shuffle") {
                            app.player.playShuffled(tracks: tracks)
                        }
                        Button(app.settings.isPinned(pl.id) ? "取消固定" : "固定到首页", systemImage: "pin") {
                            app.settings.togglePinned(pl.id)
                        }
                        Button("重命名…", systemImage: "pencil") {
                            app.renamingPlaylist = pl
                        }
                        Divider()
                        Button("离线下载整单", systemImage: "arrow.down.circle") {
                            app.cache.download(tracks: tracks)
                        }
                        if pl.canDelete || !pl.isFileBacked {
                            Divider()
                            Button("删除歌单…", systemImage: "trash", role: .destructive) {
                                deletingPlaylist = pl
                            }
                        }
                    }
                }
            } header: {
                HStack {
                    Text("歌单")
                    Spacer()
                    Button {
                        app.creatingPlaylistSheet = true
                    } label: {
                        Image(systemName: "plus")
                            .font(.caption.weight(.semibold))
                    }
                    .buttonStyle(.plain)
                    .help("新建歌单")
                }
            }
        }
        .listStyle(.sidebar)
        .safeAreaBar(edge: .bottom) {
            syncFooter
        }
    }

    private var syncFooter: some View {
        HStack(spacing: 8) {
            switch app.library.syncState {
            case .idle:
                Circle()
                    .fill(app.library.pending.isEmpty ? .green : .orange)
                    .frame(width: 7, height: 7)
                Text(app.library.pending.isEmpty ? "已同步" : "待同步")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            case .running(let msg):
                ProgressView()
                    .controlSize(.mini)
                Text(msg)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            case .failed(let msg):
                Image(systemName: "exclamationmark.triangle.fill")
                    .font(.caption)
                    .foregroundStyle(.orange)
                Text(msg)
                    .font(.caption)
                    .foregroundStyle(.orange)
                    .lineLimit(1)
                    .help(msg)
            }
            Spacer()
            Button {
                Task { _ = await app.library.sync(full: false) }
            } label: {
                Image(systemName: "arrow.clockwise")
                    .font(.caption)
            }
            .buttonStyle(.plain)
            .help("手动同步")
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .glassEffect(.regular, in: .capsule)
        .padding(.horizontal, 10)
        .padding(.bottom, 8)
    }

    @ViewBuilder
    private var detailContent: some View {
        switch app.selection {
        case .home:
            HomeView()
        case .songs:
            SongsCollectionView(
                title: "全部歌曲",
                tracks: Array(app.library.snapshot.tracks.values),
                defaultSort: .title
            )
        case .albums:
            AlbumsGridView()
        case .artists:
            ArtistsGridView()
        case .genres:
            GenresGridView()
        case .favorites:
            SongsCollectionView(
                title: "我喜欢",
                tracks: app.library.snapshot.tracks.values.filter(\.favorite),
                defaultSort: .dateAdded,
                defaultDescending: true
            )
        case .recentlyAdded:
            SongsCollectionView(
                title: "最近添加",
                tracks: Array(app.library.snapshot.tracks.values.sorted(by: .dateAdded, descending: true).prefix(200)),
                defaultSort: .dateAdded,
                defaultDescending: true
            )
        case .mostPlayed:
            SongsCollectionView(
                title: "最常播放",
                tracks: app.library.snapshot.tracks.values.filter { $0.playCount > 0 },
                defaultSort: .playCount,
                defaultDescending: true
            )
        case .recentlyPlayed:
            SongsCollectionView(
                title: "最近播放",
                tracks: app.library.snapshot.tracks.values.filter { $0.lastPlayed > 0 },
                defaultSort: .lastPlayed,
                defaultDescending: true
            )
        case .downloaded:
            SongsCollectionView(
                title: "已下载",
                tracks: app.library.snapshot.tracks.values.filter { app.cache.isDownloaded($0.id) },
                defaultSort: .title
            )
        case .smartPlaylist(let id):
            SmartPlaylistDetailView(smartPlaylistId: id)
        case .playlist(let id):
            PlaylistDetailView(playlistId: id)
        }
    }
}
