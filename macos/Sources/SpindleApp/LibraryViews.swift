import SpindleCore
import SwiftUI

// MARK: - Native macOS Table Songs View

struct SongsCollectionView: View {
    @Environment(AppModel.self) private var app
    let title: String
    let tracks: [Track]
    var defaultSort: TrackSortKey = .title
    var defaultDescending: Bool = false

    @State private var sortOrder: [KeyPathComparator<Track>] = [KeyPathComparator(\.sortName)]
    @State private var sortKey: TrackSortKey = .title
    @State private var descending: Bool = false
    @State private var filterText: String = ""
    @State private var selection = Set<Track.ID>()
    @State private var initializedSort = false

    private var displayedTracks: [Track] {
        let q = filterText.trimmingCharacters(in: .whitespacesAndNewlines)
        let base: [Track]
        if q.isEmpty {
            base = tracks
        } else {
            base = tracks.filter {
                $0.name.localizedCaseInsensitiveContains(q)
                    || $0.artistText.localizedCaseInsensitiveContains(q)
                    || $0.album.localizedCaseInsensitiveContains(q)
                    || $0.path.localizedCaseInsensitiveContains(q)
            }
        }
        return base.sorted(by: sortKey, descending: descending)
    }

    var body: some View {
        let list = displayedTracks
        VStack(spacing: 0) {
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(title)
                        .font(.title2.weight(.bold))
                    Text("\(list.count) 首歌曲 · \(Formatters.totalDuration(list.reduce(0) { $0 + $1.durationMs }))")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Spacer()

                HStack(spacing: 6) {
                    Image(systemName: "line.3.horizontal.decrease")
                        .foregroundStyle(.secondary)
                        .font(.caption)
                    TextField("过滤当前列表…", text: $filterText)
                        .textFieldStyle(.plain)
                        .frame(width: 150)
                }
                .padding(.horizontal, 10)
                .padding(.vertical, 6)
                .glassEffect(.regular, in: .capsule)

                Menu {
                    ForEach(TrackSortKey.allCases) { key in
                        Button {
                            if sortKey == key {
                                descending.toggle()
                            } else {
                                sortKey = key
                                descending = (key == .dateAdded || key == .playCount || key == .lastPlayed || key == .year)
                            }
                        } label: {
                            HStack {
                                Text(key.label)
                                if sortKey == key {
                                    Image(systemName: descending ? "arrow.down" : "arrow.up")
                                }
                            }
                        }
                    }
                } label: {
                    Label("\(sortKey.label)\(sortKey == .random ? "" : (descending ? " ↓" : " ↑"))", systemImage: "arrow.up.arrow.down")
                }
                .buttonStyle(.glass)
                .fixedSize()

                GlassEffectContainer(spacing: 8) {
                    HStack(spacing: 8) {
                        Button {
                            app.player.play(tracks: list, startIndex: 0)
                        } label: {
                            Label("播放", systemImage: "play.fill")
                        }
                        .buttonStyle(.glassProminent)
                        .disabled(list.isEmpty)

                        Button {
                            app.player.playShuffled(tracks: list)
                        } label: {
                            Label("随机", systemImage: "shuffle")
                        }
                        .buttonStyle(.glass)
                        .disabled(list.isEmpty)
                    }
                }
            }
            .padding(.horizontal, 24)
            .padding(.vertical, 14)

            if list.isEmpty {
                ContentUnavailableView("暂无曲目", systemImage: "music.note", description: Text("尝试调整筛选条件或同步音乐库"))
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                Table(list, selection: $selection, sortOrder: $sortOrder) {
                    TableColumn("歌曲", value: \.sortName) { track in
                        let isCur = app.player.currentTrack?.id == track.id
                        HStack(spacing: 10) {
                            ArtworkView(
                                itemId: track.effectiveArtItemId,
                                tag: track.effectiveArtTag,
                                size: 34,
                                cornerRadius: 6,
                                requestSize: 96
                            )
                            VStack(alignment: .leading, spacing: 1) {
                                HStack(spacing: 5) {
                                    if isCur {
                                        Image(systemName: app.player.isPlaying ? "waveform" : "pause.fill")
                                            .font(.caption2.weight(.bold))
                                            .foregroundStyle(Color.accentColor)
                                            .symbolEffect(.variableColor.iterative, isActive: app.player.isPlaying)
                                    }
                                    Text(track.name)
                                        .fontWeight(isCur ? .semibold : .regular)
                                        .foregroundStyle(isCur ? Color.accentColor : .primary)
                                        .lineLimit(1)
                                    if app.cache.isDownloaded(track.id) {
                                        Image(systemName: "arrow.down.circle.fill")
                                            .font(.system(size: 10))
                                            .foregroundStyle(.secondary)
                                    }
                                }
                                if !track.codec.isEmpty {
                                    Text(track.audioSpecSummary)
                                        .font(.caption2)
                                        .foregroundStyle(.tertiary)
                                        .lineLimit(1)
                                }
                            }
                        }
                        .padding(.vertical, 2)
                    }
                    .width(min: 220, ideal: 310)

                    TableColumn("艺术家", value: \.artistText) { track in
                        Text(track.artistText.isEmpty ? "未知艺术家" : track.artistText)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                    .width(min: 110, ideal: 170)

                    TableColumn("专辑", value: \.album) { track in
                        Text(track.album)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                    .width(min: 110, ideal: 180)

                    TableColumn("播放", value: \.playCount) { track in
                        Text(track.playCount > 0 ? "\(track.playCount)" : "—")
                            .font(.caption.monospacedDigit())
                            .foregroundStyle(.secondary)
                    }
                    .width(min: 44, ideal: 52, max: 64)

                    TableColumn("喜欢") { track in
                        Button {
                            app.library.setFavorite(trackId: track.id, favorite: !track.favorite)
                        } label: {
                            Image(systemName: track.favorite ? "heart.fill" : "heart")
                                .font(.caption)
                                .foregroundStyle(track.favorite ? .pink : .secondary.opacity(0.45))
                        }
                        .buttonStyle(.plain)
                    }
                    .width(34)

                    TableColumn("时长", value: \.durationMs) { track in
                        Text(Formatters.duration(track.durationMs))
                            .font(.caption.monospacedDigit())
                            .foregroundStyle(.secondary)
                    }
                    .width(min: 48, ideal: 56, max: 66)
                }
                .tableStyle(.inset(alternatesRowBackgrounds: true))
                .onChange(of: sortOrder) { _, newOrder in
                    guard let first = newOrder.first else { return }
                    let isDesc = first.order == .reverse
                    switch first.keyPath {
                    case \Track.sortName: sortKey = .title; descending = isDesc
                    case \Track.artistText: sortKey = .artist; descending = isDesc
                    case \Track.album: sortKey = .album; descending = isDesc
                    case \Track.playCount: sortKey = .playCount; descending = isDesc
                    case \Track.durationMs: sortKey = .duration; descending = isDesc
                    default: break
                    }
                }
                .contextMenu(forSelectionType: Track.ID.self) { ids in
                    let selectedTracks = list.filter { ids.contains($0.id) }
                    if selectedTracks.count == 1, let track = selectedTracks.first {
                        Button("立即播放", systemImage: "play.fill") {
                            if let idx = list.firstIndex(where: { $0.id == track.id }) {
                                app.player.play(tracks: list, startIndex: idx)
                            }
                        }
                        Button("下一首播放", systemImage: "text.insert") {
                            app.player.enqueueNext([track])
                            app.library.toast("已添加到下一首播放")
                        }
                        Button("加入队列末尾", systemImage: "text.append") {
                            app.player.enqueueEnd([track])
                            app.library.toast("已加入播放队列")
                        }
                        Divider()
                        Button(track.favorite ? "取消我喜欢" : "我喜欢", systemImage: track.favorite ? "heart.slash" : "heart") {
                            app.library.setFavorite(trackId: track.id, favorite: !track.favorite)
                        }
                        Button("添加到歌单…", systemImage: "plus.rectangle.on.folder") {
                            app.addToPlaylistTracks = [track]
                        }
                        Button("即时混音", systemImage: "sparkles") {
                            app.startInstantMix(for: track)
                        }
                        Divider()
                        if let albumId = track.albumId {
                            Button("查看专辑", systemImage: "square.stack") { app.openAlbum(albumId) }
                        }
                        if let artistId = track.artistIds.first ?? track.albumArtistId {
                            Button("查看艺术家", systemImage: "music.mic") { app.openArtist(artistId) }
                        }
                        Button("编辑元数据…", systemImage: "pencil") { app.editingTrack = track }
                        Divider()
                        if app.cache.isDownloaded(track.id) {
                            Button("删除离线文件", systemImage: "trash") { app.cache.removeDownload(trackId: track.id) }
                        } else {
                            Button("离线下载", systemImage: "arrow.down.circle") { app.cache.download(track: track) }
                        }
                    } else if selectedTracks.count > 1 {
                        Button("播放选中的 \(selectedTracks.count) 首", systemImage: "play.fill") {
                            app.player.play(tracks: selectedTracks, startIndex: 0)
                        }
                        Button("下一首播放", systemImage: "text.insert") {
                            app.player.enqueueNext(selectedTracks)
                        }
                        Button("添加到歌单…", systemImage: "plus.rectangle.on.folder") {
                            app.addToPlaylistTracks = selectedTracks
                        }
                        Button("离线下载选中曲目", systemImage: "arrow.down.circle") {
                            app.cache.download(tracks: selectedTracks)
                            app.library.toast("已开始下载 \(selectedTracks.count) 首")
                        }
                    }
                } primaryAction: { ids in
                    guard let firstId = ids.first,
                          let idx = list.firstIndex(where: { $0.id == firstId }) else { return }
                    app.player.play(tracks: list, startIndex: idx)
                }
            }
        }
        .onAppear {
            if !initializedSort {
                sortKey = defaultSort
                descending = defaultDescending
                initializedSort = true
            }
        }
        .navigationTitle(title)
    }
}

// MARK: - Albums Grid

struct AlbumsGridView: View {
    @Environment(AppModel.self) private var app
    @State private var sortKey: AlbumSortKey = .name
    @State private var descending: Bool = false

    private var albums: [Album] {
        app.library.snapshot.albums.values.sorted(by: sortKey, descending: descending)
    }

    var body: some View {
        let list = albums
        VStack(spacing: 0) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("专辑").font(.title2.weight(.bold))
                    Text("\(list.count) 张专辑").font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Menu {
                    ForEach(AlbumSortKey.allCases) { key in
                        Button {
                            if sortKey == key {
                                descending.toggle()
                            } else {
                                sortKey = key
                                descending = (key == .dateAdded || key == .playCount || key == .year)
                            }
                        } label: {
                            HStack {
                                Text(key.label)
                                if sortKey == key {
                                    Image(systemName: descending ? "arrow.down" : "arrow.up")
                                }
                            }
                        }
                    }
                } label: {
                    Label("\(sortKey.label)\(sortKey == .random ? "" : (descending ? " ↓" : " ↑"))", systemImage: "arrow.up.arrow.down")
                }
                .buttonStyle(.glass)
                .fixedSize()
            }
            .padding(.horizontal, 24)
            .padding(.vertical, 14)

            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 158, maximum: 196), spacing: 20)], spacing: 24) {
                    ForEach(list) { album in
                        AlbumCardView(album: album, width: 164)
                    }
                }
                .padding(.horizontal, 24)
                .padding(.vertical, 16)
            }
        }
        .navigationTitle("专辑")
    }
}

struct AlbumCardView: View {
    @Environment(AppModel.self) private var app
    let album: Album
    var width: CGFloat = 160
    @State private var hovered = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            ZStack(alignment: .bottomTrailing) {
                ArtworkView(
                    itemId: album.effectiveArtItemId,
                    tag: album.imageTag,
                    size: width,
                    cornerRadius: 12,
                    requestSize: 384,
                    placeholderSymbol: "square.stack"
                )
                .shadow(color: .black.opacity(hovered ? 0.24 : 0.12), radius: hovered ? 14 : 6, y: 4)

                if hovered {
                    Button {
                        let tracks = app.library.snapshot.tracks(forAlbum: album.id)
                        app.player.play(tracks: tracks, startIndex: 0)
                    } label: {
                        Image(systemName: "play.fill")
                            .font(.system(size: 14, weight: .bold))
                            .foregroundStyle(.white)
                            .frame(width: 36, height: 36)
                    }
                    .buttonStyle(.plain)
                    .glassEffect(.regular.tint(Color.accentColor).interactive(), in: .circle)
                    .padding(10)
                    .transition(.scale(scale: 0.85).combined(with: .opacity))
                }
            }
            .animation(.spring(duration: 0.22, bounce: 0.15), value: hovered)

            VStack(alignment: .leading, spacing: 2) {
                Text(album.name)
                    .font(.system(size: 13.5, weight: .semibold))
                    .lineLimit(1)
                HStack(spacing: 4) {
                    Text(album.albumArtist.isEmpty ? "未知艺术家" : album.albumArtist)
                        .lineLimit(1)
                    if let year = album.year {
                        Text("· \(String(year))")
                    }
                }
                .font(.caption)
                .foregroundStyle(.secondary)
            }
        }
        .frame(width: width, alignment: .leading)
        .contentShape(Rectangle())
        .onHover { hovered = $0 }
        .onTapGesture {
            app.openAlbum(album.id)
        }
        .contextMenu {
            let tracks = app.library.snapshot.tracks(forAlbum: album.id)
            Button("播放专辑", systemImage: "play.fill") {
                app.player.play(tracks: tracks, startIndex: 0)
            }
            Button("随机播放", systemImage: "shuffle") {
                app.player.playShuffled(tracks: tracks)
            }
            Button("下一首播放", systemImage: "text.insert") {
                app.player.enqueueNext(tracks)
            }
            Button("添加到歌单…", systemImage: "plus.rectangle.on.folder") {
                app.addToPlaylistTracks = tracks
            }
            Divider()
            Button("离线下载专辑", systemImage: "arrow.down.circle") {
                app.cache.download(tracks: tracks)
                app.library.toast("已开始下载「\(album.name)」")
            }
        }
    }
}

// MARK: - Artists & Genres

struct ArtistsGridView: View {
    @Environment(AppModel.self) private var app

    private var artists: [Artist] {
        app.library.snapshot.artists.values.sorted { TextOrder.isOrderedBefore($0.sortName, $1.sortName) }
    }

    var body: some View {
        let list = artists
        ScrollView {
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 144, maximum: 174), spacing: 20)], spacing: 22) {
                ForEach(list) { artist in
                    VStack(spacing: 8) {
                        ArtworkView(
                            itemId: artist.id,
                            tag: artist.imageTag,
                            size: 122,
                            cornerRadius: 61,
                            requestSize: 256,
                            placeholderSymbol: "music.mic"
                        )
                        .shadow(color: .black.opacity(0.12), radius: 8, y: 4)

                        Text(artist.name)
                            .font(.system(size: 13.5, weight: .semibold))
                            .lineLimit(1)
                        Text("\(artist.albumCount) 专辑 · \(artist.trackCount) 首")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity)
                    .padding(10)
                    .contentShape(Rectangle())
                    .onTapGesture {
                        app.openArtist(artist.id)
                    }
                }
            }
            .padding(.horizontal, 24)
            .padding(.vertical, 20)
        }
        .navigationTitle("艺术家")
    }
}

struct GenresGridView: View {
    @Environment(AppModel.self) private var app

    var body: some View {
        let genres = app.library.snapshot.genres
        ScrollView {
            GlassEffectContainer(spacing: 14) {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 175, maximum: 240), spacing: 14)], spacing: 14) {
                    ForEach(genres, id: \.self) { genre in
                        let count = app.library.snapshot.tracks(forGenre: genre).count
                        HStack {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(genre)
                                    .font(.headline)
                                    .lineLimit(1)
                                Text("\(count) 首歌曲")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            Spacer()
                            Image(systemName: "guitars")
                                .font(.title3)
                                .foregroundStyle(Color.accentColor)
                        }
                        .padding(16)
                        .contentShape(.rect(cornerRadius: 16))
                        .glassEffect(.regular.interactive(), in: .rect(cornerRadius: 16))
                        .onTapGesture {
                            app.openGenre(genre)
                        }
                    }
                }
            }
            .padding(.horizontal, 24)
            .padding(.vertical, 20)
        }
        .navigationTitle("流派")
    }
}

// MARK: - Detail Screens with Background Extension Effect

struct AlbumDetailView: View {
    @Environment(AppModel.self) private var app
    let albumId: String

    @State private var confirmRemoveDownloads = false

    private var album: Album? { app.library.snapshot.albums[albumId] }
    private var tracks: [Track] { app.library.snapshot.tracks(forAlbum: albumId) }

    var body: some View {
        if let album {
            let list = tracks
            let allDownloaded = !list.isEmpty && list.allSatisfy { app.cache.isDownloaded($0.id) }
            let multiDisc = Set(list.map { $0.discNumber ?? 1 }).count > 1
            ScrollView {
                VStack(alignment: .leading, spacing: 20) {
                    HStack(alignment: .bottom, spacing: 24) {
                        ArtworkView(
                            itemId: album.effectiveArtItemId,
                            tag: album.imageTag,
                            size: 200,
                            cornerRadius: 16,
                            requestSize: 512,
                            placeholderSymbol: "square.stack"
                        )
                        .shadow(color: .black.opacity(0.24), radius: 18, y: 8)

                        VStack(alignment: .leading, spacing: 6) {
                            Text(album.name)
                                .font(.system(size: 30, weight: .bold))
                            HStack(spacing: 8) {
                                if let aid = album.albumArtistId {
                                    Button(album.albumArtist) { app.openArtist(aid) }
                                        .buttonStyle(.plain)
                                        .foregroundStyle(Color.accentColor)
                                        .font(.headline)
                                } else {
                                    Text(album.albumArtist)
                                        .font(.headline)
                                        .foregroundStyle(.secondary)
                                }
                                if let year = album.year {
                                    Text("· \(String(year))")
                                        .foregroundStyle(.secondary)
                                }
                                if !album.genres.isEmpty {
                                    Text("· \(album.genres.joined(separator: " / "))")
                                        .foregroundStyle(.secondary)
                                        .lineLimit(1)
                                }
                                Text("· \(list.count) 首 · \(Formatters.totalDuration(list.reduce(0) { $0 + $1.durationMs }))")
                                    .foregroundStyle(.secondary)
                            }
                            .font(.subheadline)

                            GlassEffectContainer(spacing: 8) {
                                HStack(spacing: 8) {
                                    Button {
                                        app.player.play(tracks: list, startIndex: 0)
                                    } label: {
                                        Label("播放", systemImage: "play.fill")
                                    }
                                    .buttonStyle(.glassProminent)
                                    .fixedSize()

                                    Button {
                                        app.player.playShuffled(tracks: list)
                                    } label: {
                                        Label("随机", systemImage: "shuffle")
                                    }
                                    .buttonStyle(.glass)
                                    .fixedSize()

                                    Button {
                                        app.addToPlaylistTracks = list
                                    } label: {
                                        Label("加入歌单", systemImage: "plus.rectangle.on.folder")
                                    }
                                    .buttonStyle(.glass)
                                    .fixedSize()

                                    Button {
                                        if allDownloaded {
                                            confirmRemoveDownloads = true
                                        } else {
                                            app.cache.download(tracks: list)
                                            app.library.toast("已开始离线下载专辑")
                                        }
                                    } label: {
                                        Image(systemName: allDownloaded ? "checkmark.circle.fill" : "arrow.down.circle")
                                            .foregroundStyle(allDownloaded ? Color.accentColor : .primary)
                                    }
                                    .buttonStyle(.glass)
                                    .fixedSize()
                                    .disabled(list.isEmpty)
                                    .help(allDownloaded ? "删除专辑离线下载" : "下载专辑")
                                }
                            }
                            .padding(.top, 6)
                        }
                        Spacer()
                    }
                    .padding(.horizontal, 28)
                    .padding(.vertical, 24)
                    .background(
                        LinearGradient(
                            colors: [Color.accentColor.opacity(0.14), .clear],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        )
                        .backgroundExtensionEffect()
                    )

                    LazyVStack(spacing: 2) {
                        ForEach(Array(list.enumerated()), id: \.element.id) { idx, track in
                            let discNo = track.discNumber ?? 1
                            if multiDisc && (idx == 0 || (list[idx - 1].discNumber ?? 1) != discNo) {
                                Text("碟 \(discNo)")
                                    .font(.subheadline.weight(.semibold))
                                    .foregroundStyle(.secondary)
                                    .frame(maxWidth: .infinity, alignment: .leading)
                                    .padding(.horizontal, 12)
                                    .padding(.top, idx == 0 ? 4 : 14)
                                    .padding(.bottom, 4)
                            }
                            TrackRowView(
                                track: track,
                                indexLabel: track.trackNumber.map(String.init) ?? "\(idx + 1)",
                                showArtwork: false,
                                showAlbum: false
                            ) {
                                app.player.play(tracks: list, startIndex: idx)
                            }
                        }
                    }
                    .padding(.horizontal, 18)
                    .padding(.bottom, 20)
                }
            }
            .navigationTitle(album.name)
            .alert("删除专辑离线下载？", isPresented: $confirmRemoveDownloads) {
                Button("取消", role: .cancel) {}
                Button("删除", role: .destructive) {
                    for track in list {
                        app.cache.removeDownload(trackId: track.id)
                    }
                    app.library.toast("已删除「\(album.name)」的离线下载")
                }
            } message: {
                Text("将移除「\(album.name)」已下载的 \(list.count) 首离线音频文件，不影响服务器上的原始曲目。")
            }
        } else {
            ContentUnavailableView("找不到该专辑", systemImage: "square.stack")
        }
    }
}

struct ArtistDetailView: View {
    @Environment(AppModel.self) private var app
    let artistId: String

    private var artist: Artist? { app.library.snapshot.artists[artistId] }

    var body: some View {
        if let artist {
            let albums = app.library.snapshot.albums(forArtist: artist.id, artistName: artist.name)
            let tracks = app.library.snapshot.tracks(forArtist: artist.id, artistName: artist.name)
            let topTracks = Array(tracks.filter { $0.playCount > 0 }.sorted(by: .playCount, descending: true).prefix(5))
            ScrollView {
                VStack(alignment: .leading, spacing: 24) {
                    HStack(spacing: 22) {
                        ArtworkView(
                            itemId: artist.id,
                            tag: artist.imageTag,
                            size: 136,
                            cornerRadius: 68,
                            requestSize: 384,
                            placeholderSymbol: "music.mic"
                        )
                        .shadow(color: .black.opacity(0.2), radius: 14, y: 6)

                        VStack(alignment: .leading, spacing: 6) {
                            Text(artist.name).font(.system(size: 30, weight: .bold))
                            Text("\(albums.count) 张专辑 · \(tracks.count) 首歌曲")
                                .font(.subheadline)
                                .foregroundStyle(.secondary)
                            GlassEffectContainer(spacing: 10) {
                                HStack(spacing: 10) {
                                    Button {
                                        app.player.play(tracks: tracks, startIndex: 0)
                                    } label: {
                                        Label("播放全部", systemImage: "play.fill")
                                    }
                                    .buttonStyle(.glassProminent)

                                    Button {
                                        app.player.playShuffled(tracks: tracks)
                                    } label: {
                                        Label("随机播放", systemImage: "shuffle")
                                    }
                                    .buttonStyle(.glass)
                                }
                            }
                            .padding(.top, 4)
                        }
                        Spacer()
                    }
                    .padding(.horizontal, 28)
                    .padding(.vertical, 24)
                    .background(
                        LinearGradient(
                            colors: [Color.accentColor.opacity(0.14), .clear],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        )
                        .backgroundExtensionEffect()
                    )

                    if !topTracks.isEmpty {
                        VStack(alignment: .leading, spacing: 8) {
                            HStack {
                                Text("热门歌曲").font(.title3.weight(.bold))
                                Spacer()
                                Button("播放全部") {
                                    app.player.play(tracks: topTracks, startIndex: 0)
                                }
                                .buttonStyle(.glass)
                                .controlSize(.small)
                            }
                            .padding(.horizontal, 28)

                            LazyVStack(spacing: 2) {
                                ForEach(Array(topTracks.enumerated()), id: \.element.id) { idx, track in
                                    TrackRowView(track: track, indexLabel: "\(idx + 1)") {
                                        app.player.play(tracks: topTracks, startIndex: idx)
                                    }
                                }
                            }
                            .padding(.horizontal, 18)
                        }
                    }

                    if !albums.isEmpty {
                        VStack(alignment: .leading, spacing: 12) {
                            Text("专辑").font(.title3.weight(.bold)).padding(.horizontal, 28)
                            ScrollView(.horizontal, showsIndicators: false) {
                                HStack(spacing: 16) {
                                    ForEach(albums) { album in
                                        AlbumCardView(album: album, width: 152)
                                    }
                                }
                                .padding(.horizontal, 28)
                            }
                        }
                    }

                    VStack(alignment: .leading, spacing: 8) {
                        Text("全部歌曲").font(.title3.weight(.bold)).padding(.horizontal, 28)
                        LazyVStack(spacing: 2) {
                            ForEach(Array(tracks.enumerated()), id: \.element.id) { idx, track in
                                TrackRowView(track: track, indexLabel: "\(idx + 1)") {
                                    app.player.play(tracks: tracks, startIndex: idx)
                                }
                            }
                        }
                        .padding(.horizontal, 18)
                    }
                }
                .padding(.bottom, 20)
            }
            .navigationTitle(artist.name)
        } else {
            ContentUnavailableView("找不到该艺术家", systemImage: "music.mic")
        }
    }
}

struct GenreDetailView: View {
    @Environment(AppModel.self) private var app
    let genre: String

    var body: some View {
        let tracks = app.library.snapshot.tracks(forGenre: genre)
        SongsCollectionView(title: genre, tracks: tracks, defaultSort: .artist)
    }
}

// MARK: - Search Results View

struct SearchResultsView: View {
    @Environment(AppModel.self) private var app
    let query: String

    private func tokenizedTerms(_ raw: String) -> [String] {
        raw.split(whereSeparator: \.isWhitespace).map(String.init).filter { !$0.isEmpty }
    }

    private func matchesAllTerms(_ haystack: String, terms: [String]) -> Bool {
        !terms.isEmpty && terms.allSatisfy { haystack.localizedCaseInsensitiveContains($0) }
    }

    private func hasCaseInsensitivePrefix(_ text: String, prefix: String) -> Bool {
        guard !prefix.isEmpty else { return false }
        return text.range(of: prefix, options: [.anchored, .caseInsensitive]) != nil
    }

    private func titlePrefixRank(_ name: String, fullQuery: String, firstTerm: String) -> Int {
        if hasCaseInsensitivePrefix(name, prefix: fullQuery) { return 2 }
        if hasCaseInsensitivePrefix(name, prefix: firstTerm) { return 1 }
        return 0
    }

    var body: some View {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        let terms = tokenizedTerms(q)
        let firstTerm = terms.first ?? ""

        let matchedTracks: [Track] = terms.isEmpty ? [] : app.library.snapshot.tracks.values.filter {
            matchesAllTerms("\($0.name) \($0.artistText) \($0.album) \($0.albumArtist) \($0.path)", terms: terms)
        }.sorted { lhs, rhs in
            let lr = titlePrefixRank(lhs.name, fullQuery: q, firstTerm: firstTerm)
            let rr = titlePrefixRank(rhs.name, fullQuery: q, firstTerm: firstTerm)
            if lr != rr { return lr > rr }
            return TextOrder.isOrderedBefore(lhs.sortName, rhs.sortName)
        }

        let matchedAlbums: [Album] = terms.isEmpty ? [] : app.library.snapshot.albums.values.filter {
            matchesAllTerms("\($0.name) \($0.albumArtist)", terms: terms)
        }.sorted(by: .name)

        let matchedArtists: [Artist] = terms.isEmpty ? [] : app.library.snapshot.artists.values.filter {
            matchesAllTerms($0.name, terms: terms)
        }.sorted { TextOrder.isOrderedBefore($0.sortName, $1.sortName) }

        let matchedPlaylists: [Playlist] = terms.isEmpty ? [] : app.library.snapshot.playlists.filter {
            matchesAllTerms($0.name, terms: terms)
        }

        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                Text("搜索「\(q)」")
                    .font(.title2.weight(.bold))

                if matchedTracks.isEmpty && matchedAlbums.isEmpty && matchedArtists.isEmpty && matchedPlaylists.isEmpty {
                    ContentUnavailableView.search(text: q)
                        .padding(.top, 40)
                }

                if !matchedAlbums.isEmpty {
                    VStack(alignment: .leading, spacing: 10) {
                        Text("专辑（\(matchedAlbums.count)）").font(.headline)
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 16) {
                                ForEach(matchedAlbums.prefix(12)) { album in
                                    AlbumCardView(album: album, width: 148)
                                }
                            }
                        }
                    }
                }

                if !matchedArtists.isEmpty {
                    VStack(alignment: .leading, spacing: 10) {
                        Text("艺术家（\(matchedArtists.count)）").font(.headline)
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 12) {
                                ForEach(matchedArtists.prefix(12)) { artist in
                                    Button {
                                        app.openArtist(artist.id)
                                    } label: {
                                        HStack(spacing: 8) {
                                            ArtworkView(itemId: artist.id, tag: artist.imageTag, size: 32, cornerRadius: 16, requestSize: 128, placeholderSymbol: "music.mic")
                                            Text(artist.name).font(.subheadline.weight(.medium))
                                        }
                                        .padding(.horizontal, 10)
                                        .padding(.vertical, 6)
                                    }
                                    .buttonStyle(.plain)
                                    .glassEffect(.regular.interactive(), in: .capsule)
                                }
                            }
                        }
                    }
                }

                if !matchedPlaylists.isEmpty {
                    VStack(alignment: .leading, spacing: 10) {
                        Text("歌单（\(matchedPlaylists.count)）").font(.headline)
                        ForEach(matchedPlaylists) { pl in
                            Button {
                                app.searchText = ""
                                app.selection = .playlist(pl.id)
                            } label: {
                                HStack {
                                    Image(systemName: pl.isFileBacked ? "doc.text" : "music.note.list")
                                        .foregroundStyle(Color.accentColor)
                                    Text(pl.name).font(.body.weight(.medium))
                                    Spacer()
                                    Text("\(pl.entries.count) 首").foregroundStyle(.secondary).font(.caption)
                                }
                                .padding(12)
                            }
                            .buttonStyle(.plain)
                            .glassEffect(.regular.interactive(), in: .rect(cornerRadius: 12))
                        }
                    }
                }

                if !matchedTracks.isEmpty {
                    VStack(alignment: .leading, spacing: 8) {
                        Text("歌曲（\(matchedTracks.count)）").font(.headline)
                        LazyVStack(spacing: 2) {
                            ForEach(Array(matchedTracks.prefix(200).enumerated()), id: \.element.id) { idx, track in
                                TrackRowView(track: track, indexLabel: "\(idx + 1)") {
                                    app.player.play(tracks: matchedTracks, startIndex: idx)
                                }
                            }
                        }
                    }
                }
            }
            .padding(.horizontal, 24)
            .padding(.vertical, 16)
        }
    }
}
