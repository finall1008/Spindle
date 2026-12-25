using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Spindle.Core.Models;
using Spindle.Core.Network;
using Spindle.Core.Settings;
using Spindle.Core.Sorting;

namespace Spindle.Core.Library;

internal sealed class EmbyPlaylistRemote(EmbyClient client) : IPlaylistRemote
{
    public Task<List<PlaylistEntry>> GetEntriesAsync(string playlistId, CancellationToken ct = default) =>
        client.FetchPlaylistEntriesAsync(playlistId, ct);

    public Task AddAsync(string playlistId, IReadOnlyList<string> trackIds, CancellationToken ct = default) =>
        client.AddToPlaylistAsync(playlistId, trackIds, ct);

    public Task RemoveAsync(string playlistId, IReadOnlyList<string> entryIds, CancellationToken ct = default) =>
        client.RemoveFromPlaylistAsync(playlistId, entryIds, ct);

    public Task MoveAsync(string playlistId, string entryId, int newIndex, CancellationToken ct = default) =>
        client.MovePlaylistEntryAsync(playlistId, entryId, newIndex, ct);
}

internal sealed class LyricsLruCache
{
    private readonly int _capacity;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<LyricLine>> _storage = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    public LyricsLruCache(int capacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _storage.Count;
            }
        }
    }

    public List<LyricLine>? Get(string key)
    {
        lock (_lock)
        {
            if (!_storage.TryGetValue(key, out var value)) return null;
            var idx = _order.IndexOf(key);
            if (idx >= 0)
            {
                _order.RemoveAt(idx);
                _order.Add(key);
            }
            return value;
        }
    }

    public void Set(string key, List<LyricLine> value)
    {
        lock (_lock)
        {
            _storage[key] = value;
            var idx = _order.IndexOf(key);
            if (idx >= 0)
            {
                _order.RemoveAt(idx);
            }
            _order.Add(key);
            while (_order.Count > _capacity)
            {
                var evicted = _order[0];
                _order.RemoveAt(0);
                _storage.Remove(evicted);
            }
        }
    }

    public void RemoveAll()
    {
        lock (_lock)
        {
            _storage.Clear();
            _order.Clear();
        }
    }
}

public sealed class LibraryRepository : ObservableObject
{
    private readonly EmbyClient _client;
    private readonly string _dir;
    private readonly string _libraryFile;
    private readonly string _pendingFile;
    private readonly Func<Track, Task<List<LyricLine>?>>? _lyricsFetcher;
    private readonly Action<Action>? _dispatchToUi;
    private readonly LyricsLruCache _lyricsCache;

    private readonly Lock _stateLock = new();
    private readonly Lock _snapshotPersistLock = new();
    private readonly Lock _pendingPersistLock = new();

    private LibrarySnapshot _snapshot = new();
    private PendingOps _pending = new();
    private SyncState _syncState = SyncState.Idle;
    private string? _toastMessage;

    private bool _loaded;
    private bool _isSyncing;
    private bool _syncQueued;
    private bool _syncQueuedFull;

    private long _snapshotVersion;
    private long _pendingVersion;

    private CancellationTokenSource? _debounceCts;
    private CancellationTokenSource? _pushCts;
    private CancellationTokenSource? _toastCts;

    public event Action? LibraryChanged;
    public event Action? PendingChanged;
    public event Action? SyncStateChanged;
    public event Action? ToastChanged;

    public LibrarySnapshot Snapshot
    {
        get
        {
            lock (_stateLock)
            {
                return _snapshot;
            }
        }
        private set
        {
            lock (_stateLock)
            {
                _snapshot = value;
            }
            NotifyOnUi(() =>
            {
                OnPropertyChanged(nameof(Snapshot));
                LibraryChanged?.Invoke();
            });
        }
    }

    public PendingOps Pending
    {
        get
        {
            lock (_stateLock)
            {
                return _pending;
            }
        }
        private set
        {
            lock (_stateLock)
            {
                _pending = value;
            }
            NotifyOnUi(() =>
            {
                OnPropertyChanged(nameof(Pending));
                PendingChanged?.Invoke();
            });
        }
    }

    public SyncState SyncState
    {
        get
        {
            lock (_stateLock)
            {
                return _syncState;
            }
        }
        private set
        {
            bool changed;
            lock (_stateLock)
            {
                changed = _syncState != value;
                _syncState = value;
            }
            if (changed)
            {
                NotifyOnUi(() =>
                {
                    OnPropertyChanged(nameof(SyncState));
                    SyncStateChanged?.Invoke();
                });
            }
        }
    }

    public string? ToastMessage
    {
        get
        {
            lock (_stateLock)
            {
                return _toastMessage;
            }
        }
        set
        {
            lock (_stateLock)
            {
                _toastMessage = value;
            }
            NotifyOnUi(() =>
            {
                OnPropertyChanged(nameof(ToastMessage));
                ToastChanged?.Invoke();
            });
        }
    }

    public int CachedLyricsCount => _lyricsCache.Count;

    public LibraryRepository(
        string directory,
        EmbyClient client,
        int lyricsCacheCapacity = 32,
        Func<Track, Task<List<LyricLine>?>>? lyricsFetcher = null,
        Action<Action>? dispatchToUi = null)
    {
        _client = client;
        _dir = Path.Combine(directory, "library");
        _libraryFile = Path.Combine(_dir, "library.json");
        _pendingFile = Path.Combine(_dir, "pending.json");
        _lyricsCache = new LyricsLruCache(lyricsCacheCapacity);
        _lyricsFetcher = lyricsFetcher;
        _dispatchToUi = dispatchToUi;
    }

    private void NotifyOnUi(Action action)
    {
        if (_dispatchToUi is not null)
        {
            _dispatchToUi(action);
        }
        else
        {
            action();
        }
    }

    public void Toast(string msg)
    {
        ToastMessage = msg;
        CancellationTokenSource cts;
        lock (_stateLock)
        {
            _toastCts?.Cancel();
            _toastCts?.Dispose();
            cts = new CancellationTokenSource();
            _toastCts = cts;
        }
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    ToastMessage = null;
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelled by a newer toast or clear
            }
        }, CancellationToken.None);
    }

    public void Load()
    {
        lock (_stateLock)
        {
            if (_loaded) return;
            _loaded = true;
        }

        LibrarySnapshot? decodedSnap = null;
        try
        {
            if (File.Exists(_libraryFile))
            {
                var bytes = File.ReadAllBytes(_libraryFile);
                decodedSnap = JsonSerializer.Deserialize<LibrarySnapshot>(bytes, SpindleJson.Options);
            }
        }
        catch
        {
            // Ignore corrupt cache
        }

        PendingOps? decodedPending = null;
        try
        {
            if (File.Exists(_pendingFile))
            {
                var bytes = File.ReadAllBytes(_pendingFile);
                decodedPending = JsonSerializer.Deserialize<PendingOps>(bytes, SpindleJson.Options);
            }
        }
        catch
        {
            // Ignore corrupt pending ops
        }

        if (decodedSnap is not null)
        {
            Snapshot = decodedSnap;
        }
        if (decodedPending is not null)
        {
            decodedPending.Playlists ??= new Dictionary<string, PendingPlaylistEdit>(StringComparer.Ordinal);
            decodedPending.Favorites ??= new Dictionary<string, bool>(StringComparer.Ordinal);
            Pending = decodedPending;
        }
    }

    public void Clear()
    {
        lock (_stateLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;

            _pushCts?.Cancel();
            _pushCts?.Dispose();
            _pushCts = null;

            _snapshotVersion++;
            _pendingVersion++;
        }

        _lyricsCache.RemoveAll();
        Snapshot = new LibrarySnapshot();
        Pending = new PendingOps();

        lock (_snapshotPersistLock)
        {
            try
            {
                if (File.Exists(_libraryFile)) File.Delete(_libraryFile);
            }
            catch
            {
                // Ignore transient IO failures
            }
        }
        lock (_pendingPersistLock)
        {
            try
            {
                if (File.Exists(_pendingFile)) File.Delete(_pendingFile);
            }
            catch
            {
                // Ignore transient IO failures
            }
        }
    }

    private void PersistSnapshot()
    {
        LibrarySnapshot snap;
        long version;
        lock (_stateLock)
        {
            snap = _snapshot;
            version = ++_snapshotVersion;
        }

        _ = Task.Run(() =>
        {
            lock (_snapshotPersistLock)
            {
                if (Volatile.Read(ref _snapshotVersion) != version) return;
                try
                {
                    SpindleJson.WriteAtomic(_libraryFile, snap);
                }
                catch
                {
                    // Ignore transient IO failures
                }
            }
        });
    }

    private void PersistPending()
    {
        PendingOps clone;
        long version;
        lock (_stateLock)
        {
            clone = ClonePending(_pending);
            version = ++_pendingVersion;
        }

        _ = Task.Run(() =>
        {
            lock (_pendingPersistLock)
            {
                if (Volatile.Read(ref _pendingVersion) != version) return;
                try
                {
                    SpindleJson.WriteAtomic(_pendingFile, clone);
                }
                catch
                {
                    // Ignore transient IO failures
                }
            }
        });
    }

    private static PendingOps ClonePending(PendingOps ops)
    {
        var copy = new PendingOps
        {
            Favorites = new Dictionary<string, bool>(ops.Favorites, StringComparer.Ordinal),
            Playlists = new Dictionary<string, PendingPlaylistEdit>(ops.Playlists.Count, StringComparer.Ordinal)
        };
        foreach (var (k, v) in ops.Playlists)
        {
            copy.Playlists[k] = new PendingPlaylistEdit([.. v.Base], [.. v.Desired]);
        }
        return copy;
    }

    private static bool PendingEditEquals(PendingPlaylistEdit a, PendingPlaylistEdit b) =>
        a.Base.SequenceEqual(b.Base) && a.Desired.SequenceEqual(b.Desired);

    // MARK: - Query & Search

    public List<string> PlaylistTrackIds(string playlistId)
    {
        lock (_stateLock)
        {
            if (_pending.Playlists.TryGetValue(playlistId, out var edit))
            {
                return [.. edit.Desired];
            }
            var playlist = _snapshot.Playlists.FirstOrDefault(p => p.Id == playlistId);
            return playlist is not null ? playlist.Entries.Select(e => e.TrackId).ToList() : [];
        }
    }

    public List<Track> GetTracks(IEnumerable<string> ids)
    {
        var map = Snapshot.Tracks;
        var result = new List<Track>();
        foreach (var id in ids)
        {
            if (map.TryGetValue(id, out var track))
            {
                result.Add(track);
            }
        }
        return result;
    }

    public List<Track> SearchTracks(string query, int limit = 200) => Snapshot.SearchTracks(query, limit);
    public List<Album> SearchAlbums(string query, int limit = 30) => Snapshot.SearchAlbums(query, limit);
    public List<Artist> SearchArtists(string query, int limit = 20) => Snapshot.SearchArtists(query, limit);
    public List<Playlist> SearchPlaylists(string query) => Snapshot.SearchPlaylists(query);

    // MARK: - Sync

    public void RequestSync(int delayMs = 1500, bool full = false)
    {
        CancellationTokenSource cts;
        lock (_stateLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            cts = new CancellationTokenSource();
            _debounceCts = cts;
        }

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, token).ConfigureAwait(false);
                }
                if (!token.IsCancellationRequested)
                {
                    await SyncAsync(full).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Debounced
            }
        }, CancellationToken.None);
    }

    public async Task<bool> SyncAsync(bool full = false, CancellationToken ct = default)
    {
        if (_client.Session is null) return false;
        Load();

        lock (_stateLock)
        {
            if (_isSyncing)
            {
                _syncQueued = true;
                _syncQueuedFull = _syncQueuedFull || full;
                return false;
            }
            _isSyncing = true;
        }

        try
        {
            await DoSyncAsync(full, ct).ConfigureAwait(false);
            SyncState = SyncState.Idle;
            return true;
        }
        catch (Exception ex)
        {
            SyncState = SyncState.Failed(ex.Message);
            return false;
        }
        finally
        {
            bool runNext = false;
            bool nextFull = false;
            lock (_stateLock)
            {
                _isSyncing = false;
                if (_syncQueued)
                {
                    runNext = true;
                    nextFull = _syncQueuedFull;
                    _syncQueued = false;
                    _syncQueuedFull = false;
                }
            }
            if (runNext)
            {
                _ = Task.Run(() => SyncAsync(nextFull));
            }
        }
    }

    private async Task DoSyncAsync(bool full, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow.AddSeconds(-600)
            .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        await FlushPendingAsync(ct).ConfigureAwait(false);

        var prev = Snapshot;
        var cursor = (full || prev.Schema != LibrarySnapshot.CurrentSchema) ? null : prev.SyncCursor;
        Dictionary<string, Track> tracks;

        if (cursor is null || prev.Tracks.Count == 0)
        {
            tracks = new Dictionary<string, Track>(StringComparer.Ordinal);
            var start = 0;
            while (true)
            {
                var (page, total) = await _client.FetchTracksAsync(start, 500, ct: ct).ConfigureAwait(false);
                foreach (var t in page)
                {
                    tracks[t.Id] = t;
                }
                start += page.Count;
                SyncState = SyncState.Running($"同步歌曲 {start}/{total}");
                if (page.Count == 0 || start >= total) break;
            }
        }
        else
        {
            SyncState = SyncState.Running("增量同步");
            tracks = new Dictionary<string, Track>(prev.Tracks, StringComparer.Ordinal);
            foreach (var byUser in new[] { false, true })
            {
                var start = 0;
                while (true)
                {
                    var (page, total) = await _client.FetchTracksAsync(
                        start,
                        500,
                        minDateLastSaved: byUser ? null : cursor,
                        minDateLastSavedForUser: byUser ? cursor : null,
                        ct: ct).ConfigureAwait(false);
                    foreach (var t in page)
                    {
                        tracks[t.Id] = t;
                    }
                    start += page.Count;
                    if (page.Count == 0 || start >= total) break;
                }
            }

            var alive = await _client.FetchTrackIdsAsync(ct).ConfigureAwait(false);
            foreach (var key in tracks.Keys.ToList())
            {
                if (!alive.Contains(key))
                {
                    tracks.Remove(key);
                }
            }
            foreach (var id in alive)
            {
                if (!tracks.ContainsKey(id))
                {
                    try
                    {
                        var t = await _client.FetchTrackAsync(id, ct).ConfigureAwait(false);
                        tracks[t.Id] = t;
                    }
                    catch
                    {
                        // Skip tracks that cannot be fetched
                    }
                }
            }
        }

        Dictionary<string, bool> pendingFavs;
        lock (_stateLock)
        {
            pendingFavs = new Dictionary<string, bool>(_pending.Favorites, StringComparer.Ordinal);
        }
        foreach (var (id, fav) in pendingFavs)
        {
            if (tracks.TryGetValue(id, out var t))
            {
                tracks[id] = t with { Favorite = fav };
            }
        }

        SyncState = SyncState.Running("同步专辑与艺术家");
        var albumPlays = new Dictionary<string, (int PlayCount, long LastPlayed)>(StringComparer.Ordinal);
        var firstArtByAlbum = new Dictionary<string, Track>(StringComparer.Ordinal);
        foreach (var t in tracks.Values)
        {
            if (t.AlbumId is not null)
            {
                var cur = albumPlays.GetValueOrDefault(t.AlbumId);
                albumPlays[t.AlbumId] = (cur.PlayCount + t.PlayCount, Math.Max(cur.LastPlayed, t.LastPlayed));
                if (!string.IsNullOrEmpty(t.ImageTag) && !firstArtByAlbum.ContainsKey(t.AlbumId))
                {
                    firstArtByAlbum[t.AlbumId] = t;
                }
            }
        }

        var fetchedAlbums = await _client.FetchAlbumsAsync(ct).ConfigureAwait(false);
        var albums = new Dictionary<string, Album>(fetchedAlbums.Count, StringComparer.Ordinal);
        foreach (var a in fetchedAlbums)
        {
            var (pc, lp) = albumPlays.GetValueOrDefault(a.Id);
            var borrowed = string.IsNullOrEmpty(a.ImageTag) && firstArtByAlbum.TryGetValue(a.Id, out var firstArt)
                ? firstArt
                : null;
            albums[a.Id] = borrowed is not null
                ? a with { PlayCount = pc, LastPlayed = lp, ImageTag = borrowed.ImageTag, ImageItemId = borrowed.Id }
                : a with { PlayCount = pc, LastPlayed = lp };
        }

        foreach (var id in tracks.Keys.ToList())
        {
            var t = tracks[id];
            if (string.IsNullOrEmpty(t.ImageTag) &&
                t.AlbumId is not null &&
                albums.TryGetValue(t.AlbumId, out var album) &&
                !string.IsNullOrEmpty(album.ImageTag))
            {
                tracks[id] = t with
                {
                    ArtItemId = album.ImageItemId ?? album.Id,
                    ArtTag = album.ImageTag
                };
            }
        }

        var trackCountByArtist = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in tracks.Values)
        {
            foreach (var aid in t.ArtistIds)
            {
                trackCountByArtist[aid] = trackCountByArtist.GetValueOrDefault(aid) + 1;
            }
        }

        var albumCountByArtist = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var a in albums.Values)
        {
            if (a.AlbumArtistId is not null)
            {
                albumCountByArtist[a.AlbumArtistId] = albumCountByArtist.GetValueOrDefault(a.AlbumArtistId) + 1;
            }
        }

        var fetchedArtists = await _client.FetchArtistsAsync(ct).ConfigureAwait(false);
        var artists = new Dictionary<string, Artist>(fetchedArtists.Count, StringComparer.Ordinal);
        foreach (var artist in fetchedArtists)
        {
            artists[artist.Id] = artist with
            {
                TrackCount = trackCountByArtist.GetValueOrDefault(artist.Id),
                AlbumCount = albumCountByArtist.GetValueOrDefault(artist.Id)
            };
        }

        SyncState = SyncState.Running("同步播放列表");
        var fetchedPlaylists = await _client.FetchPlaylistsAsync(ct).ConfigureAwait(false);
        var playlists = new List<Playlist>(fetchedPlaylists.Count);
        foreach (var p in fetchedPlaylists)
        {
            var entries = await _client.FetchPlaylistEntriesAsync(p.Id, ct).ConfigureAwait(false);
            playlists.Add(p with { Entries = entries });
        }

        Snapshot = new LibrarySnapshot
        {
            Tracks = tracks,
            Albums = albums,
            Artists = artists,
            Playlists = playlists,
            LastSyncMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SyncCursor = started,
            Schema = LibrarySnapshot.CurrentSchema
        };
        PersistSnapshot();
    }

    public async Task FlushPendingAsync(CancellationToken ct = default)
    {
        Dictionary<string, bool> favs;
        Dictionary<string, PendingPlaylistEdit> edits;
        lock (_stateLock)
        {
            favs = new Dictionary<string, bool>(_pending.Favorites, StringComparer.Ordinal);
            edits = new Dictionary<string, PendingPlaylistEdit>(_pending.Playlists.Count, StringComparer.Ordinal);
            foreach (var (k, v) in _pending.Playlists)
            {
                edits[k] = new PendingPlaylistEdit([.. v.Base], [.. v.Desired]);
            }
        }

        var pendingChanged = false;

        foreach (var (id, fav) in favs)
        {
            try
            {
                await _client.SetFavoriteAsync(id, fav, ct).ConfigureAwait(false);
                lock (_stateLock)
                {
                    if (_pending.Favorites.TryGetValue(id, out var cur) && cur == fav)
                    {
                        _pending.Favorites.Remove(id);
                        pendingChanged = true;
                    }
                }
            }
            catch (EmbyHttpException ex) when (ex.Code is >= 400 and < 500)
            {
                lock (_stateLock)
                {
                    if (_pending.Favorites.Remove(id))
                    {
                        pendingChanged = true;
                    }
                }
            }
        }

        var remote = new EmbyPlaylistRemote(_client);
        foreach (var (pid, edit) in edits)
        {
            SyncState = SyncState.Running("写回播放列表");
            try
            {
                var result = await PlaylistReconcile.ReconcileAsync(
                    remote,
                    pid,
                    edit.Base,
                    edit.Desired,
                    step => SyncState = SyncState.Running($"播放列表：{step}"),
                    ct).ConfigureAwait(false);
                ApplyServerEntries(pid, result, edit);
                pendingChanged = true;
            }
            catch (EmbyHttpException ex) when (ex.Code == 404)
            {
                lock (_stateLock)
                {
                    if (_pending.Playlists.Remove(pid))
                    {
                        pendingChanged = true;
                    }
                }
            }
            catch (ReconcileException ex)
            {
                lock (_stateLock)
                {
                    if (_pending.Playlists.TryGetValue(pid, out var now))
                    {
                        _pending.Playlists[pid] = PendingEditEquals(now, edit)
                            ? new PendingPlaylistEdit([.. ex.Server], [.. ex.Target])
                            : new PendingPlaylistEdit([.. ex.Server], [.. now.Desired]);
                        pendingChanged = true;
                    }
                }
                if (pendingChanged)
                {
                    NotifyPendingChanged();
                }
                PersistPending();
                throw;
            }
        }

        if (pendingChanged)
        {
            NotifyPendingChanged();
        }
        PersistPending();
    }

    private void ApplyServerEntries(string pid, List<PlaylistEntry> entries, PendingPlaylistEdit edit)
    {
        LibrarySnapshot? updatedSnap = null;
        lock (_stateLock)
        {
            var idx = _snapshot.Playlists.FindIndex(p => p.Id == pid);
            if (idx >= 0)
            {
                var updatedPlaylists = new List<Playlist>(_snapshot.Playlists);
                updatedPlaylists[idx] = updatedPlaylists[idx] with { Entries = entries };
                updatedSnap = _snapshot with { Playlists = updatedPlaylists };
                _snapshot = updatedSnap;
            }

            if (_pending.Playlists.TryGetValue(pid, out var now))
            {
                if (PendingEditEquals(now, edit))
                {
                    _pending.Playlists.Remove(pid);
                }
                else
                {
                    _pending.Playlists[pid] = new PendingPlaylistEdit(
                        entries.Select(e => e.TrackId).ToList(),
                        [.. now.Desired]);
                }
            }
        }

        if (updatedSnap is not null)
        {
            NotifyOnUi(() =>
            {
                OnPropertyChanged(nameof(Snapshot));
                LibraryChanged?.Invoke();
            });
        }
    }

    private void NotifyPendingChanged()
    {
        NotifyOnUi(() =>
        {
            OnPropertyChanged(nameof(Pending));
            PendingChanged?.Invoke();
        });
    }

    // MARK: - Playlist Editing

    public void EditPlaylist(string playlistId, Func<List<string>, List<string>> transform)
    {
        lock (_stateLock)
        {
            var playlist = _snapshot.Playlists.FirstOrDefault(p => p.Id == playlistId);
            if (playlist is null) return;

            var serverIds = playlist.Entries.Select(e => e.TrackId).ToList();
            var cur = _pending.Playlists.TryGetValue(playlistId, out var existing)
                ? existing
                : new PendingPlaylistEdit(serverIds, [.. serverIds]);

            var next = transform([.. cur.Desired]);
            if (next.SequenceEqual(cur.Base))
            {
                _pending.Playlists.Remove(playlistId);
            }
            else
            {
                _pending.Playlists[playlistId] = new PendingPlaylistEdit([.. cur.Base], next);
            }
        }

        NotifyPendingChanged();
        PersistPending();
        SchedulePush();
    }

    private void SchedulePush()
    {
        CancellationTokenSource cts;
        lock (_stateLock)
        {
            _pushCts?.Cancel();
            _pushCts?.Dispose();
            cts = new CancellationTokenSource();
            _pushCts = cts;
        }

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1200, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;

                lock (_stateLock)
                {
                    if (_isSyncing)
                    {
                        _syncQueued = true;
                        return;
                    }
                    _isSyncing = true;
                }

                try
                {
                    await FlushPendingAsync(CancellationToken.None).ConfigureAwait(false);
                    PersistSnapshot();
                    SyncState = SyncState.Idle;
                }
                catch (Exception ex)
                {
                    SyncState = SyncState.Failed($"写回失败，稍后重试：{ex.Message}");
                }
                finally
                {
                    bool runNext = false;
                    bool nextFull = false;
                    lock (_stateLock)
                    {
                        _isSyncing = false;
                        if (_syncQueued)
                        {
                            runNext = true;
                            nextFull = _syncQueuedFull;
                            _syncQueued = false;
                            _syncQueuedFull = false;
                        }
                    }
                    if (runNext)
                    {
                        _ = Task.Run(() => SyncAsync(nextFull));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Debounced
            }
        }, CancellationToken.None);
    }

    public void AddToPlaylist(string playlistId, IEnumerable<string> trackIds)
    {
        var additions = trackIds.ToList();
        EditPlaylist(playlistId, list =>
        {
            list.AddRange(additions);
            return list;
        });
    }

    public void RemoveFromPlaylist(string playlistId, IEnumerable<int> positions)
    {
        var posSet = positions.ToHashSet();
        EditPlaylist(playlistId, list =>
        {
            var output = new List<string>(list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                if (!posSet.Contains(i)) output.Add(list[i]);
            }
            return output;
        });
    }

    public void MovePlaylistItems(string playlistId, IEnumerable<int> sourceIndices, int destination)
    {
        var src = sourceIndices.ToList();
        EditPlaylist(playlistId, list =>
        {
            list.SpindleMove(src, destination);
            return list;
        });
    }

    public void SortPlaylist(string playlistId, TrackSortKey key, bool descending)
    {
        EditPlaylist(playlistId, ids =>
        {
            var map = Snapshot.Tracks;
            var known = new List<Track>();
            var unknown = new List<string>();
            foreach (var id in ids)
            {
                if (map.TryGetValue(id, out var t))
                {
                    known.Add(t);
                }
                else
                {
                    unknown.Add(id);
                }
            }
            var sortedIds = known.SortedBy(key, descending).Select(t => t.Id).ToList();
            sortedIds.AddRange(unknown);
            return sortedIds;
        });
    }

    public async Task<string> CreatePlaylistAsync(
        string name,
        IEnumerable<string> trackIds,
        CancellationToken ct = default)
    {
        var id = await _client.CreatePlaylistAsync(name, trackIds, ct).ConfigureAwait(false);
        var entries = await _client.FetchPlaylistEntriesAsync(id, ct).ConfigureAwait(false);
        Playlist? fetched = null;
        try
        {
            var all = await _client.FetchPlaylistsAsync(ct).ConfigureAwait(false);
            fetched = all.FirstOrDefault(p => p.Id == id);
        }
        catch
        {
            // Fallback to minimal playlist
        }

        var playlist = (fetched ?? new Playlist { Id = id, Name = name }) with { Entries = entries };
        LibrarySnapshot updated;
        lock (_stateLock)
        {
            var list = new List<Playlist>(_snapshot.Playlists) { playlist };
            updated = _snapshot with { Playlists = list };
        }
        Snapshot = updated;
        PersistSnapshot();
        Toast($"已创建歌单「{name}」");
        return id;
    }

    public async Task RenamePlaylistAsync(string playlistId, string name, CancellationToken ct = default)
    {
        await _client.RenameItemAsync(playlistId, name, ct).ConfigureAwait(false);
        LibrarySnapshot? updated = null;
        lock (_stateLock)
        {
            var idx = _snapshot.Playlists.FindIndex(p => p.Id == playlistId);
            if (idx >= 0)
            {
                var list = new List<Playlist>(_snapshot.Playlists);
                list[idx] = list[idx] with { Name = name };
                updated = _snapshot with { Playlists = list };
            }
        }
        if (updated is not null)
        {
            Snapshot = updated;
        }
        PersistSnapshot();
        Toast($"已重命名为「{name}」");
    }

    public async Task DeletePlaylistAsync(string playlistId, CancellationToken ct = default)
    {
        await _client.DeleteItemAsync(playlistId, ct).ConfigureAwait(false);
        LibrarySnapshot updated;
        bool pendingRemoved;
        lock (_stateLock)
        {
            var list = _snapshot.Playlists.Where(p => p.Id != playlistId).ToList();
            updated = _snapshot with { Playlists = list };
            pendingRemoved = _pending.Playlists.Remove(playlistId);
        }
        Snapshot = updated;
        if (pendingRemoved)
        {
            NotifyPendingChanged();
        }
        PersistSnapshot();
        PersistPending();
        Toast("已删除歌单");
    }

    // MARK: - Favorite / Metadata / Lyrics / Mix

    public void SetFavorite(string trackId, bool favorite)
    {
        LibrarySnapshot? updatedSnap = null;
        lock (_stateLock)
        {
            if (_snapshot.Tracks.TryGetValue(trackId, out var t))
            {
                var tracks = new Dictionary<string, Track>(_snapshot.Tracks, StringComparer.Ordinal)
                {
                    [trackId] = t with { Favorite = favorite }
                };
                updatedSnap = _snapshot with { Tracks = tracks };
            }
            _pending.Favorites[trackId] = favorite;
        }

        if (updatedSnap is not null)
        {
            Snapshot = updatedSnap;
        }
        NotifyPendingChanged();
        PersistPending();
        PersistSnapshot();

        _ = Task.Run(async () =>
        {
            try
            {
                await _client.SetFavoriteAsync(trackId, favorite).ConfigureAwait(false);
                bool removed = false;
                lock (_stateLock)
                {
                    if (_pending.Favorites.TryGetValue(trackId, out var cur) && cur == favorite)
                    {
                        _pending.Favorites.Remove(trackId);
                        removed = true;
                    }
                }
                if (removed)
                {
                    NotifyPendingChanged();
                    PersistPending();
                }
            }
            catch
            {
                // 留在 pending，下次同步重试
            }
        });
    }

    public async Task EditMetadataAsync(string trackId, MetadataEdit edit, CancellationToken ct = default)
    {
        var fresh = await _client.UpdateTrackMetadataAsync(trackId, edit, ct).ConfigureAwait(false);
        LibrarySnapshot updated;
        lock (_stateLock)
        {
            var tracks = new Dictionary<string, Track>(_snapshot.Tracks, StringComparer.Ordinal)
            {
                [trackId] = fresh
            };
            updated = _snapshot with { Tracks = tracks };
        }
        Snapshot = updated;
        PersistSnapshot();
        RequestSync(delayMs: 4000);
        Toast("已保存");
    }

    public async Task<List<LyricLine>?> GetLyricsAsync(Track track, CancellationToken ct = default)
    {
        if (track.LyricsStreamIndex is not int streamIdx) return null;
        var key = $"{track.Id}:{streamIdx}";
        var cached = _lyricsCache.Get(key);
        if (cached is not null)
        {
            return cached;
        }

        List<LyricLine>? loaded = null;
        try
        {
            loaded = _lyricsFetcher is not null
                ? await _lyricsFetcher(track).ConfigureAwait(false)
                : await _client.FetchLyricsAsync(track, ct).ConfigureAwait(false);
        }
        catch
        {
            loaded = null;
        }

        if (loaded is null) return null;
        _lyricsCache.Set(key, loaded);
        return loaded;
    }

    public Task<List<string>> InstantMixAsync(string itemId, CancellationToken ct = default) =>
        _client.InstantMixAsync(itemId, ct: ct);

    public void BumpPlayed(string trackId)
    {
        LibrarySnapshot? updated = null;
        lock (_stateLock)
        {
            if (_snapshot.Tracks.TryGetValue(trackId, out var t))
            {
                var tracks = new Dictionary<string, Track>(_snapshot.Tracks, StringComparer.Ordinal)
                {
                    [trackId] = t with
                    {
                        PlayCount = t.PlayCount + 1,
                        LastPlayed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    }
                };
                updated = _snapshot with { Tracks = tracks };
            }
        }
        if (updated is not null)
        {
            Snapshot = updated;
            PersistSnapshot();
        }
    }
}
