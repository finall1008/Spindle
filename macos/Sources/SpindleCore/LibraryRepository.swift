import Foundation
import Observation

private struct EmbyPlaylistRemote: PlaylistRemote {
    let client: EmbyClient

    func entries(playlistId: String) async throws -> [PlaylistEntry] {
        try await client.fetchPlaylistEntries(playlistId: playlistId)
    }

    func add(playlistId: String, trackIds: [String]) async throws {
        try await client.addToPlaylist(playlistId: playlistId, trackIds: trackIds)
    }

    func remove(playlistId: String, entryIds: [String]) async throws {
        try await client.removeFromPlaylist(playlistId: playlistId, entryIds: entryIds)
    }

    func move(playlistId: String, entryId: String, newIndex: Int) async throws {
        try await client.movePlaylistEntry(playlistId: playlistId, entryId: entryId, newIndex: newIndex)
    }
}

@MainActor
@Observable
public final class LibraryRepository {
    public private(set) var snapshot: LibrarySnapshot = LibrarySnapshot()
    public private(set) var pending: PendingOps = PendingOps()
    public private(set) var syncState: SyncState = .idle
    public var toastMessage: String?

    private let client: EmbyClient
    private let dir: URL
    private let libraryFile: URL
    private let pendingFile: URL
    private var loaded = false
    private var isSyncing = false
    private var syncQueuedFull = false
    private var syncQueued = false
    private var debounceTask: Task<Void, Never>?
    private var pushTask: Task<Void, Never>?
    private var toastTask: Task<Void, Never>?

    public init(directory: URL, client: EmbyClient) {
        self.client = client
        self.dir = directory.appendingPathComponent("library", isDirectory: true)
        self.libraryFile = dir.appendingPathComponent("library.json")
        self.pendingFile = dir.appendingPathComponent("pending.json")
    }

    public func toast(_ msg: String) {
        toastMessage = msg
        toastTask?.cancel()
        toastTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 3_000_000_000)
            guard !Task.isCancelled else { return }
            self?.toastMessage = nil
        }
    }

    public func load() {
        guard !loaded else { return }
        loaded = true
        if let data = try? Data(contentsOf: libraryFile),
           let decoded = try? JSONDecoder().decode(LibrarySnapshot.self, from: data) {
            snapshot = decoded
        }
        if let data = try? Data(contentsOf: pendingFile),
           let decoded = try? JSONDecoder().decode(PendingOps.self, from: data) {
            pending = decoded
        }
    }

    public func clear() {
        snapshot = LibrarySnapshot()
        pending = PendingOps()
        try? FileManager.default.removeItem(at: libraryFile)
        try? FileManager.default.removeItem(at: pendingFile)
    }

    private func persistSnapshot() {
        let snap = snapshot
        let file = libraryFile
        let folder = dir
        Task.detached(priority: .utility) {
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            if let data = try? JSONEncoder().encode(snap) {
                try? data.write(to: file, options: .atomic)
            }
        }
    }

    private func persistPending() {
        let ops = pending
        let file = pendingFile
        let folder = dir
        Task.detached(priority: .utility) {
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            if let data = try? JSONEncoder().encode(ops) {
                try? data.write(to: file, options: .atomic)
            }
        }
    }

    // MARK: - Query

    public func playlistTrackIds(playlistId: String) -> [String] {
        if let edit = pending.playlists[playlistId] {
            return edit.desired
        }
        return snapshot.playlists.first(where: { $0.id == playlistId })?.entries.map(\.trackId) ?? []
    }

    public func tracks(for ids: [String]) -> [Track] {
        let map = snapshot.tracks
        return ids.compactMap { map[$0] }
    }

    // MARK: - Sync

    public func requestSync(delayMs: UInt64 = 1500, full: Bool = false) {
        debounceTask?.cancel()
        debounceTask = Task { [weak self] in
            if delayMs > 0 {
                try? await Task.sleep(nanoseconds: delayMs * 1_000_000)
            }
            guard !Task.isCancelled else { return }
            _ = await self?.sync(full: full)
        }
    }

    @discardableResult
    public func sync(full: Bool = false) async -> Bool {
        guard client.session != nil else { return false }
        load()
        if isSyncing {
            syncQueued = true
            syncQueuedFull = syncQueuedFull || full
            return false
        }
        isSyncing = true
        defer {
            isSyncing = false
            if syncQueued {
                let nextFull = syncQueuedFull
                syncQueued = false
                syncQueuedFull = false
                Task { [weak self] in
                    _ = await self?.sync(full: nextFull)
                }
            }
        }

        do {
            try await doSync(full: full)
            syncState = .idle
            return true
        } catch {
            syncState = .failed(error.localizedDescription)
            return false
        }
    }

    private func doSync(full: Bool) async throws {
        let iso = ISO8601DateFormatter()
        iso.formatOptions = [.withInternetDateTime]
        let started = iso.string(from: Date().addingTimeInterval(-600))

        try await flushPending()

        let prev = snapshot
        let cursor = (full || prev.schema != LibrarySnapshot.currentSchema) ? nil : prev.syncCursor
        var tracks: [String: Track]

        if cursor == nil || prev.tracks.isEmpty {
            tracks = [:]
            var start = 0
            while true {
                let (page, total) = try await client.fetchTracks(startIndex: start, limit: 500)
                for t in page { tracks[t.id] = t }
                start += page.count
                syncState = .running("同步歌曲 \(start)/\(total)")
                if page.isEmpty || start >= total { break }
            }
        } else {
            syncState = .running("增量同步")
            tracks = prev.tracks
            for byUser in [false, true] {
                var start = 0
                while true {
                    let (page, total) = try await client.fetchTracks(
                        startIndex: start,
                        limit: 500,
                        minDateLastSaved: byUser ? nil : cursor,
                        minDateLastSavedForUser: byUser ? cursor : nil
                    )
                    for t in page { tracks[t.id] = t }
                    start += page.count
                    if page.isEmpty || start >= total { break }
                }
            }
            let alive = try await client.fetchTrackIds()
            tracks = tracks.filter { alive.contains($0.key) }
            let missing = alive.subtracting(tracks.keys)
            for id in missing {
                if let t = try? await client.fetchTrack(itemId: id) {
                    tracks[t.id] = t
                }
            }
        }

        for (id, fav) in pending.favorites {
            if var t = tracks[id] {
                t.favorite = fav
                tracks[id] = t
            }
        }

        syncState = .running("同步专辑与艺术家")
        var albumPlays: [String: (Int, Int64)] = [:]
        var firstArtByAlbum: [String: Track] = [:]
        for t in tracks.values {
            if let aid = t.albumId {
                let cur = albumPlays[aid] ?? (0, 0)
                albumPlays[aid] = (cur.0 + t.playCount, max(cur.1, t.lastPlayed))
                if t.imageTag != nil && firstArtByAlbum[aid] == nil {
                    firstArtByAlbum[aid] = t
                }
            }
        }

        let fetchedAlbums = try await client.fetchAlbums()
        var albums: [String: Album] = [:]
        for var a in fetchedAlbums {
            let (pc, lp) = albumPlays[a.id] ?? (0, 0)
            let borrowed = a.imageTag == nil ? firstArtByAlbum[a.id] : nil
            a.playCount = pc
            a.lastPlayed = lp
            if a.imageTag == nil, let borrowed {
                a.imageTag = borrowed.imageTag
                a.imageItemId = borrowed.id
            }
            albums[a.id] = a
        }

        for (id, var t) in tracks {
            if t.imageTag == nil, let aid = t.albumId, let album = albums[aid], let tag = album.imageTag {
                t.artItemId = album.imageItemId ?? album.id
                t.artTag = tag
                tracks[id] = t
            }
        }

        var trackCountByArtist: [String: Int] = [:]
        for t in tracks.values {
            for aid in t.artistIds {
                trackCountByArtist[aid, default: 0] += 1
            }
        }
        var albumCountByArtist: [String: Int] = [:]
        for a in albums.values {
            if let aid = a.albumArtistId {
                albumCountByArtist[aid, default: 0] += 1
            }
        }
        let fetchedArtists = try await client.fetchArtists()
        var artists: [String: Artist] = [:]
        for var artist in fetchedArtists {
            artist.trackCount = trackCountByArtist[artist.id] ?? 0
            artist.albumCount = albumCountByArtist[artist.id] ?? 0
            artists[artist.id] = artist
        }

        syncState = .running("同步播放列表")
        let fetchedPlaylists = try await client.fetchPlaylists()
        var playlists: [Playlist] = []
        for var p in fetchedPlaylists {
            p.entries = try await client.fetchPlaylistEntries(playlistId: p.id)
            playlists.append(p)
        }

        snapshot = LibrarySnapshot(
            tracks: tracks,
            albums: albums,
            artists: artists,
            playlists: playlists,
            lastSyncMs: Int64(Date().timeIntervalSince1970 * 1000),
            syncCursor: started,
            schema: LibrarySnapshot.currentSchema
        )
        persistSnapshot()
    }

    private func flushPending() async throws {
        let favs = pending.favorites
        for (id, fav) in favs {
            do {
                try await client.setFavorite(itemId: id, favorite: fav)
                if pending.favorites[id] == fav {
                    pending.favorites.removeValue(forKey: id)
                }
            } catch let e as EmbyHttpException where (400..<500).contains(e.code) {
                pending.favorites.removeValue(forKey: id)
            }
        }

        let remote = EmbyPlaylistRemote(client: client)
        let edits = pending.playlists
        for (pid, edit) in edits {
            syncState = .running("写回播放列表")
            do {
                let result = try await PlaylistReconcile.reconcile(
                    remote: remote,
                    playlistId: pid,
                    base: edit.base,
                    desired: edit.desired
                ) { [weak self] step in
                    Task { @MainActor [weak self] in
                        self?.syncState = .running("播放列表：\(step)")
                    }
                }
                applyServerEntries(pid: pid, entries: result, edit: edit)
            } catch let e as EmbyHttpException where e.code == 404 {
                pending.playlists.removeValue(forKey: pid)
            } catch let e as ReconcileException {
                if let now = pending.playlists[pid] {
                    pending.playlists[pid] = (now == edit)
                        ? PendingPlaylistEdit(base: e.server, desired: e.target)
                        : PendingPlaylistEdit(base: e.server, desired: now.desired)
                }
                persistPending()
                throw e
            }
        }
        persistPending()
    }

    private func applyServerEntries(pid: String, entries: [PlaylistEntry], edit: PendingPlaylistEdit) {
        if let idx = snapshot.playlists.firstIndex(where: { $0.id == pid }) {
            snapshot.playlists[idx].entries = entries
        }
        if let now = pending.playlists[pid] {
            if now == edit {
                pending.playlists.removeValue(forKey: pid)
            } else {
                pending.playlists[pid] = PendingPlaylistEdit(base: entries.map(\.trackId), desired: now.desired)
            }
        }
    }

    // MARK: - Playlist Editing

    public func editPlaylist(playlistId: String, transform: ([String]) -> [String]) {
        guard let serverIds = snapshot.playlists.first(where: { $0.id == playlistId })?.entries.map(\.trackId) else { return }
        let cur = pending.playlists[playlistId] ?? PendingPlaylistEdit(base: serverIds, desired: serverIds)
        let next = transform(cur.desired)
        if next == cur.base {
            pending.playlists.removeValue(forKey: playlistId)
        } else {
            pending.playlists[playlistId] = PendingPlaylistEdit(base: cur.base, desired: next)
        }
        persistPending()
        schedulePush()
    }

    private func schedulePush() {
        pushTask?.cancel()
        pushTask = Task { [weak self] in
            try? await Task.sleep(nanoseconds: 1_200_000_000)
            guard !Task.isCancelled, let self else { return }
            guard !self.isSyncing else {
                self.syncQueued = true
                return
            }
            self.isSyncing = true
            defer { self.isSyncing = false }
            do {
                try await self.flushPending()
                self.persistSnapshot()
                self.syncState = .idle
            } catch {
                self.syncState = .failed("写回失败，稍后重试：\(error.localizedDescription)")
            }
        }
    }

    public func addToPlaylist(playlistId: String, trackIds: [String]) {
        editPlaylist(playlistId: playlistId) { $0 + trackIds }
    }

    public func removeFromPlaylist(playlistId: String, positions: IndexSet) {
        editPlaylist(playlistId: playlistId) { list in
            list.enumerated().compactMap { positions.contains($0.offset) ? nil : $0.element }
        }
    }

    public func movePlaylistItems(playlistId: String, from source: IndexSet, to destination: Int) {
        editPlaylist(playlistId: playlistId) { list in
            var copy = list
            copy.spindleMove(fromOffsets: source, toOffset: destination)
            return copy
        }
    }

    public func sortPlaylist(playlistId: String, key: TrackSortKey, descending: Bool) {
        editPlaylist(playlistId: playlistId) { ids in
            let map = snapshot.tracks
            let known = ids.compactMap { map[$0] }
            let unknown = ids.filter { map[$0] == nil }
            return known.sorted(by: key, descending: descending).map(\.id) + unknown
        }
    }

    public func createPlaylist(name: String, trackIds: [String]) async throws -> String {
        let id = try await client.createPlaylist(name: name, trackIds: trackIds)
        let entries = try await client.fetchPlaylistEntries(playlistId: id)
        let fetched = (try? await client.fetchPlaylists().first(where: { $0.id == id })) ?? Playlist(id: id, name: name)
        var playlist = fetched
        playlist.entries = entries
        snapshot.playlists.append(playlist)
        persistSnapshot()
        toast("已创建歌单「\(name)」")
        return id
    }

    public func renamePlaylist(playlistId: String, name: String) async throws {
        try await client.renameItem(itemId: playlistId, name: name)
        if let idx = snapshot.playlists.firstIndex(where: { $0.id == playlistId }) {
            snapshot.playlists[idx].name = name
        }
        persistSnapshot()
        toast("已重命名为「\(name)」")
    }

    public func deletePlaylist(playlistId: String) async throws {
        try await client.deleteItem(itemId: playlistId)
        snapshot.playlists.removeAll { $0.id == playlistId }
        pending.playlists.removeValue(forKey: playlistId)
        persistSnapshot()
        persistPending()
        toast("已删除歌单")
    }

    // MARK: - Favorite / Metadata / Lyrics / Mix

    public func setFavorite(trackId: String, favorite: Bool) {
        if var t = snapshot.tracks[trackId] {
            t.favorite = favorite
            snapshot.tracks[trackId] = t
        }
        pending.favorites[trackId] = favorite
        persistPending()
        persistSnapshot()
        Task { [weak self] in
            guard let self else { return }
            do {
                try await self.client.setFavorite(itemId: trackId, favorite: favorite)
                if self.pending.favorites[trackId] == favorite {
                    self.pending.favorites.removeValue(forKey: trackId)
                    self.persistPending()
                }
            } catch {
                // 留在 pending，下次同步重试
            }
        }
    }

    public func editMetadata(trackId: String, edit: MetadataEdit) async throws {
        let fresh = try await client.updateTrackMetadata(trackId: trackId, edit: edit)
        snapshot.tracks[trackId] = fresh
        persistSnapshot()
        requestSync(delayMs: 4000)
        toast("已保存")
    }

    public func lyrics(for track: Track) async -> [LyricLine]? {
        try? await client.fetchLyrics(track: track)
    }

    public func instantMix(itemId: String) async throws -> [String] {
        try await client.instantMix(itemId: itemId)
    }

    public func bumpPlayed(trackId: String) {
        guard var t = snapshot.tracks[trackId] else { return }
        t.playCount += 1
        t.lastPlayed = Int64(Date().timeIntervalSince1970 * 1000)
        snapshot.tracks[trackId] = t
        persistSnapshot()
    }
}
