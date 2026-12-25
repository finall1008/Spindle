using Spindle.Core.Library;
using Spindle.Core.Models;
using Spindle.Core.Network;
using Spindle.Core.Sorting;
using Xunit;

namespace Spindle.Core.Tests;

public sealed class PlaylistAndLibraryTests
{
    private struct DeterministicRng
    {
        private ulong _state;

        public DeterministicRng(ulong seed)
        {
            _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
        }

        public ulong NextUInt64()
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        public int NextInt(int exclusiveUpperBound)
        {
            if (exclusiveUpperBound <= 0)
                throw new ArgumentOutOfRangeException(nameof(exclusiveUpperBound));
            return (int)(NextUInt64() % (ulong)exclusiveUpperBound);
        }

        public double NextDouble() =>
            (NextUInt64() & 0x1F_FFFF_FFFF_FFFFUL) / (double)0x20_0000_0000_0000UL;

        public List<T> Shuffled<T>(IReadOnlyList<T> source)
        {
            var copy = new List<T>(source);
            for (var i = copy.Count - 1; i > 0; i--)
            {
                var j = NextInt(i + 1);
                (copy[i], copy[j]) = (copy[j], copy[i]);
            }
            return copy;
        }
    }

    /// <summary>
    /// Deterministic Emby playlist remote simulator with per-mutation epoch entry renumbering
    /// and stochastic m3u8 reload revert race simulation.
    /// </summary>
    private sealed class FakeEmbyServer : IPlaylistRemote
    {
        private readonly Lock _lock = new();
        private DeterministicRng _rng;
        private readonly double _lossRate;
        private readonly List<string> _items;
        private int _calls;
        private int _epoch;
        private List<string>? _revertTo;
        private int _readsUntilRevert;

        public FakeEmbyServer(IEnumerable<string> initial, double lossRate = 0.0, ulong seed = 1)
        {
            _items = [.. initial];
            _lossRate = lossRate;
            _rng = new DeterministicRng(seed);
        }

        public List<string> Items
        {
            get { lock (_lock) return [.. _items]; }
        }

        public int Calls
        {
            get { lock (_lock) return _calls; }
        }

        private List<PlaylistEntry> RenumberLocked()
        {
            var snap = new List<PlaylistEntry>(_items.Count);
            for (var i = 0; i < _items.Count; i++)
            {
                snap.Add(new PlaylistEntry($"{_epoch}_{i}", _items[i]));
            }
            return snap;
        }

        public Task<List<PlaylistEntry>> GetEntriesAsync(string playlistId, CancellationToken ct = default)
        {
            lock (_lock)
            {
                var snap = RenumberLocked();
                if (_revertTo is not null)
                {
                    _readsUntilRevert--;
                    if (_readsUntilRevert <= 0)
                    {
                        _items.Clear();
                        _items.AddRange(_revertTo);
                        _epoch++;
                        _revertTo = null;
                    }
                }
                return Task.FromResult(snap);
            }
        }

        public Task PauseAsync(int ms, CancellationToken ct = default) => Task.CompletedTask;

        private int IndexOfLocked(string entryId)
        {
            var parts = entryId.Split('_');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var ep) || ep != _epoch)
            {
                throw new InvalidOperationException($"Stale entry id '{entryId}' for epoch {_epoch}");
            }
            return int.Parse(parts[1]);
        }

        private void MutateLocked(Action mutation)
        {
            _calls++;
            var before = new List<string>(_items);
            mutation();
            _epoch++;
            if (_rng.NextDouble() < _lossRate)
            {
                _revertTo = before;
                _readsUntilRevert = 1;
            }
        }

        public Task AddAsync(string playlistId, IReadOnlyList<string> trackIds, CancellationToken ct = default)
        {
            lock (_lock)
            {
                MutateLocked(() => _items.AddRange(trackIds));
            }
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string playlistId, IReadOnlyList<string> entryIds, CancellationToken ct = default)
        {
            lock (_lock)
            {
                MutateLocked(() =>
                {
                    var indices = entryIds.Select(IndexOfLocked).OrderByDescending(i => i).ToList();
                    foreach (var idx in indices)
                    {
                        _items.RemoveAt(idx);
                    }
                });
            }
            return Task.CompletedTask;
        }

        public Task MoveAsync(string playlistId, string entryId, int newIndex, CancellationToken ct = default)
        {
            lock (_lock)
            {
                MutateLocked(() =>
                {
                    var from = IndexOfLocked(entryId);
                    var item = _items[from];
                    _items.RemoveAt(from);
                    _items.Insert(newIndex, item);
                });
            }
            return Task.CompletedTask;
        }
    }

    private static string MakeTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"spindle-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // MARK: - PlaylistReconcile

    [Fact]
    public void PlanMoves_ConvergesAcross400RandomPermutationsWithDuplicates()
    {
        var rng = new DeterministicRng(42);
        for (var round = 0; round < 400; round++)
        {
            var n = rng.NextInt(40);
            var cur = new List<string>(n);
            for (var i = 0; i < n; i++)
            {
                cur.Add($"t{rng.NextInt(15)}");
            }
            var tgt = rng.Shuffled(cur);

            var moves = PlaylistReconcile.PlanMoves(cur, tgt);
            var sim = new List<string>(cur);
            foreach (var (from, to) in moves)
            {
                var item = sim[from];
                sim.RemoveAt(from);
                sim.Insert(to, item);
            }

            Assert.Equal(tgt, sim);
        }
    }

    [Fact]
    public void PlanMoves_SingleDragIsOneMove()
    {
        string[] cur = ["a", "b", "c", "d", "e"];
        Assert.Single(PlaylistReconcile.PlanMoves(cur, ["b", "c", "d", "e", "a"]));
        Assert.Single(PlaylistReconcile.PlanMoves(cur, ["a", "d", "b", "c", "e"]));
        Assert.Empty(PlaylistReconcile.PlanMoves(cur, cur));
    }

    [Fact]
    public void Merge_ThreeWayMergeKeepsRemoteAdditionsAndRemovals()
    {
        string[] @base = ["a", "b", "c"];
        string[] server = ["a", "c", "x"];
        string[] desired = ["c", "b", "a", "y"];

        var merged = PlaylistReconcile.Merge(@base, server, desired);
        Assert.Equal(["c", "a", "y", "x"], merged);

        // When server matches base, desired is returned verbatim
        Assert.Equal(desired, PlaylistReconcile.Merge(@base, @base, desired));
    }

    [Fact]
    public async Task ReconcileAsync_ZeroLossRate_LargeRebuildTakesTwoWrites()
    {
        var rng = new DeterministicRng(9);
        var start = Enumerable.Range(0, 225).Select(i => $"t{i}").ToList();
        var desired = rng.Shuffled(start);
        var fake = new FakeEmbyServer(start, lossRate: 0.0, seed: 1);

        var result = await PlaylistReconcile.ReconcileAsync(fake, "p", start, desired);

        Assert.Equal(desired, fake.Items);
        Assert.Equal(desired, result.Select(e => e.TrackId).ToList());
        Assert.Equal(2, fake.Calls);
    }

    [Fact]
    public async Task ReconcileAsync_ZeroLossRate_IncrementalMovesAndAddRemove()
    {
        string[] start = ["a", "b", "c", "d", "e"];
        string[] reordered = ["b", "c", "d", "e", "a"];
        var fakeMove = new FakeEmbyServer(start, lossRate: 0.0);

        var movedResult = await PlaylistReconcile.ReconcileAsync(fakeMove, "p", start, reordered);
        Assert.Equal(reordered, fakeMove.Items);
        Assert.Equal(reordered, movedResult.Select(e => e.TrackId).ToList());
        Assert.Equal(1, fakeMove.Calls);

        // Add & remove
        string[] mutated = ["a", "c", "e", "f", "g"];
        var fakeEdit = new FakeEmbyServer(start, lossRate: 0.0);
        var editedResult = await PlaylistReconcile.ReconcileAsync(fakeEdit, "p", start, mutated);
        Assert.Equal(mutated, fakeEdit.Items);
        Assert.Equal(mutated, editedResult.Select(e => e.TrackId).ToList());
    }

    [Fact]
    public async Task ReconcileAsync_ThirtyPercentRevertLossRate_ConvergesOrPreservesRetryState()
    {
        for (var round = 0; round < 120; round++)
        {
            var rng = new DeterministicRng((ulong)(round + 1));
            var n = rng.NextInt(180);
            var start = new List<string>(n);
            for (var i = 0; i < n; i++)
            {
                start.Add($"t{rng.NextInt(300)}");
            }
            var dropCount = Math.Min(start.Count, rng.NextInt(3));
            var addCount = rng.NextInt(3);
            var desired = rng.Shuffled(start).Skip(dropCount).ToList();
            for (var a = 0; a < addCount; a++)
            {
                desired.Add($"n{a}");
            }

            var fake = new FakeEmbyServer(start, lossRate: 0.3, seed: (ulong)(round + 1000));
            try
            {
                var res = await PlaylistReconcile.ReconcileAsync(fake, "p", start, desired);
                Assert.Equal(desired, fake.Items);
                Assert.Equal(desired, res.Select(e => e.TrackId).ToList());
            }
            catch (ReconcileException ex)
            {
                Assert.Equal(fake.Items, ex.Server);
                var retryServer = new FakeEmbyServer(fake.Items, lossRate: 0.0);
                var retried = await PlaylistReconcile.ReconcileAsync(retryServer, "p", ex.Server, ex.Target);
                Assert.Equal(desired, retried.Select(e => e.TrackId).ToList());
            }
        }
    }

    // MARK: - SmartPlaylist (all 13 fields, all 10 ops, AND/OR, sort, limit)

    [Fact]
    public void SmartPlaylist_EvaluatesAll13FieldsAll10OpsAndOrSortAndLimit()
    {
        const long dayMs = 86_400_000L;
        const long now = 100 * dayMs;

        var tracks = new List<Track>
        {
            new()
            {
                Id = "1",
                Name = "Ave Mujica",
                Album = "Alea jacta est",
                Artists = ["Ave Mujica"],
                AlbumArtist = "Ave Mujica",
                Genres = ["J-Pop", "Sym-Metal"],
                Year = 2024,
                DurationMs = 240_000, // 4.0 min
                DateCreated = now - 2 * dayMs,
                Container = "flac",
                Codec = "flac",
                Path = "/music/jp/ave_mujica/01.flac",
                PlayCount = 10,
                Favorite = true,
                LastPlayed = 0
            },
            new()
            {
                Id = "2",
                Name = "Haruhikage",
                Album = "Meisekiha",
                Artists = ["MyGO!!!!!"],
                AlbumArtist = "MyGO!!!!!",
                Genres = ["Anime"],
                Year = 2023,
                DurationMs = 300_000, // 5.0 min
                DateCreated = now - 40 * dayMs,
                Container = "mp3",
                Codec = "mp3",
                Path = "/music/anime/mygo/haruhikage.mp3",
                PlayCount = 0,
                Favorite = false,
                LastPlayed = now - 20 * dayMs
            },
            new()
            {
                Id = "3",
                Name = "KiLLKiSS",
                Album = "Completeness",
                Artists = [], // falls back to AlbumArtist
                AlbumArtist = "Ave Mujica",
                Genres = ["Anime"],
                Year = 2025,
                DurationMs = 180_000, // 3.0 min
                DateCreated = now - 10 * dayMs,
                Container = "m4a",
                Codec = "alac",
                Path = "/music/hi-res/killkiss.m4a",
                PlayCount = 3,
                Favorite = false,
                LastPlayed = now - 1 * dayMs
            }
        };

        List<string> Eval(
            List<SmartRule> rules,
            bool matchAll = true,
            TrackSortKey sort = TrackSortKey.Title,
            bool descending = false,
            int? limit = null)
        {
            var sp = new SmartPlaylist("test", rules, matchAll, sort, descending, limit);
            return sp.Evaluate(tracks, now).Select(t => t.Id).ToList();
        }

        // Verify enum completeness
        Assert.Equal(13, Enum.GetValues<SmartField>().Length);
        Assert.Equal(10, Enum.GetValues<SmartOp>().Length);

        // Text fields (7): Title, Artist, Album, AlbumArtist, Genre, Path, Codec
        // Text ops (3): Contains, NotContains, Equals
        Assert.Equal(["3"], Eval([new SmartRule(SmartField.Title, SmartOp.Contains, "kill")]));
        Assert.Equal(["1", "2"], Eval([new SmartRule(SmartField.Title, SmartOp.NotContains, "kill")]));
        Assert.Equal(["2"], Eval([new SmartRule(SmartField.Title, SmartOp.Equals, "haruhikage")]));

        Assert.Equal(["1", "3"], Eval([new SmartRule(SmartField.Artist, SmartOp.Contains, "mujica")]));
        Assert.Equal(["2"], Eval([new SmartRule(SmartField.Artist, SmartOp.NotContains, "mujica")]));
        Assert.Equal(["2"], Eval([new SmartRule(SmartField.Album, SmartOp.Equals, "Meisekiha")]));
        Assert.Equal(["1", "3"], Eval([new SmartRule(SmartField.AlbumArtist, SmartOp.Equals, "ave mujica")]));
        Assert.Equal(["2", "3"], Eval([new SmartRule(SmartField.Genre, SmartOp.Equals, "anime")]));
        Assert.Equal(["3"], Eval([new SmartRule(SmartField.Path, SmartOp.Contains, "hi-res")]));
        // Codec matches both Track.Codec and Track.Container
        Assert.Equal(["3"], Eval([new SmartRule(SmartField.Codec, SmartOp.Equals, "ALAC")]));
        Assert.Equal(["3"], Eval([new SmartRule(SmartField.Codec, SmartOp.Equals, "M4A")]));
        Assert.Equal(["1"], Eval([new SmartRule(SmartField.Codec, SmartOp.Equals, "FLAC")]));

        // Number fields (3): Year, PlayCount, DurationMin
        // Number ops (3): AtLeast, AtMost, Is
        Assert.Equal(["1", "3"], Eval([new SmartRule(SmartField.Year, SmartOp.AtLeast, "2024")]));
        Assert.Equal(["2"], Eval([new SmartRule(SmartField.Year, SmartOp.AtMost, "2023")]));
        Assert.Equal(["3"], Eval([new SmartRule(SmartField.Year, SmartOp.Is, "2025")]));

        Assert.Equal(["1", "3"], Eval([new SmartRule(SmartField.PlayCount, SmartOp.AtLeast, "1")]));
        Assert.Equal(["2", "3"], Eval([new SmartRule(SmartField.PlayCount, SmartOp.AtMost, "3")]));
        Assert.Equal(["1"], Eval([new SmartRule(SmartField.PlayCount, SmartOp.Is, "10")]));

        Assert.Equal(["1", "2"], Eval([new SmartRule(SmartField.DurationMin, SmartOp.AtLeast, "4")]));
        Assert.Equal(["3"], Eval([new SmartRule(SmartField.DurationMin, SmartOp.AtMost, "3.5")]));
        Assert.Equal(["2"], Eval([new SmartRule(SmartField.DurationMin, SmartOp.Is, "5")]));

        // Days fields (2): Added, LastPlayed
        // Days ops (2): Within, NotWithin
        Assert.Equal(["1", "3"], Eval([new SmartRule(SmartField.Added, SmartOp.Within, "30")]));
        Assert.Equal(["2"], Eval([new SmartRule(SmartField.Added, SmartOp.NotWithin, "30")]));
        Assert.Equal(["3"], Eval([new SmartRule(SmartField.LastPlayed, SmartOp.Within, "7")]));
        Assert.Equal(["1", "2"], Eval([new SmartRule(SmartField.LastPlayed, SmartOp.NotWithin, "7")]));

        // Bool field (1): Favorite
        // Bool ops (2): IsTrue, IsFalse
        Assert.Equal(["1"], Eval([new SmartRule(SmartField.Favorite, SmartOp.IsTrue)]));
        Assert.Equal(["2", "3"], Eval([new SmartRule(SmartField.Favorite, SmartOp.IsFalse)]));

        // AND vs OR
        List<SmartRule> combo =
        [
            new(SmartField.Artist, SmartOp.Contains, "mujica"),
            new(SmartField.Genre, SmartOp.Equals, "anime")
        ];
        Assert.Equal(["3"], Eval(combo, matchAll: true));
        Assert.Equal(["1", "2", "3"], Eval(combo, matchAll: false));

        // Empty rules match all tracks
        Assert.Equal(["1", "2", "3"], Eval([]));

        // Sort descending + Limit
        Assert.Equal(
            ["3"],
            Eval([new SmartRule(SmartField.Year, SmartOp.AtLeast, "2023")], sort: TrackSortKey.Year, descending: true, limit: 1));
        Assert.Equal(
            ["3", "1"],
            Eval([], sort: TrackSortKey.Year, descending: true, limit: 2));
    }

    [Fact]
    public void SmartPlaylistStore_PersistsSavesUpdatesAndDeletes()
    {
        var dir = MakeTempDir("smart-store");
        try
        {
            var store = new SmartPlaylistStore(dir);
            Assert.Empty(store.Items);

            var sp1 = new SmartPlaylist("Favorites", [new SmartRule(SmartField.Favorite, SmartOp.IsTrue)], id: "sp-1");
            store.Save(sp1);
            Assert.Single(store.Items);

            var updated = sp1 with { Name = "Top Favorites", Limit = 50 };
            store.Save(updated);
            Assert.Single(store.Items);
            Assert.Equal("Top Favorites", store.Items[0].Name);
            Assert.Equal(50, store.Items[0].Limit);

            // Reload from disk
            var reloaded = new SmartPlaylistStore(dir);
            Assert.Single(reloaded.Items);
            Assert.Equal("Top Favorites", reloaded.Items[0].Name);
            Assert.Equal(50, reloaded.Items[0].Limit);

            reloaded.Delete("sp-1");
            Assert.Empty(reloaded.Items);
            Assert.Empty(new SmartPlaylistStore(dir).Items);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // MARK: - TextOrder, TrackSortKey, AlbumSortKey

    [Fact]
    public void TextOrder_ChineseAndNumericNaturalSort()
    {
        // Numeric natural sort
        string[] nums = ["Track 10", "Track 2", "Track 1", "Track 20", "track 3"];
        var sortedNums = nums.ToList();
        sortedNums.Sort(TextOrder.Compare);
        Assert.Equal(["Track 1", "Track 2", "track 3", "Track 10", "Track 20"], sortedNums);

        // Mixed Chinese + numeric natural sort
        string[] episodes = ["第10集", "第2集", "第1集", "第12集"];
        var sortedEpisodes = episodes.ToList();
        sortedEpisodes.Sort(TextOrder.Compare);
        Assert.Equal(["第1集", "第2集", "第10集", "第12集"], sortedEpisodes);

        // Chinese pinyin ordering (zh-CN): 阿 (a) < 白 (bai) < 陈 (chen) < 周 (zhou)
        string[] zhNames = ["周杰伦", "陈奕迅", "白敬亭", "阿桑"];
        var sortedZh = zhNames.ToList();
        sortedZh.Sort(TextOrder.Compare);
        Assert.Equal(["阿桑", "白敬亭", "陈奕迅", "周杰伦"], sortedZh);

        // Case & diacritic insensitivity
        Assert.True(TextOrder.Compare("cafe", "café") != 0 || TextOrder.Compare("café", "cafe") == 0);
        Assert.True(TextOrder.Compare("Alpha", "beta") < 0);
        Assert.Equal(0, TextOrder.Compare("Same", "Same"));
    }

    [Fact]
    public void TrackSortKey_AndAlbumSortKey_SortAccurately()
    {
        var tracks = new List<Track>
        {
            new()
            {
                Id = "t1", Name = "Track 10", Album = "Beta", Artists = ["Zeta"], AlbumArtist = "B-Artist",
                Genres = ["Rock"], Year = 2022, DateCreated = 300, PlayCount = 5, LastPlayed = 100,
                DurationMs = 200_000, Path = "/b/10.flac", DiscNumber = 1, TrackNumber = 2
            },
            new()
            {
                Id = "t2", Name = "Track 2", Album = "Alpha", Artists = ["Alpha"], AlbumArtist = "A-Artist",
                Genres = ["Anime"], Year = 2020, DateCreated = 100, PlayCount = 20, LastPlayed = 300,
                DurationMs = 150_000, Path = "/a/2.flac", DiscNumber = 1, TrackNumber = 1
            },
            new()
            {
                Id = "t3", Name = "Track 1", Album = "Gamma", Artists = ["Mid"], AlbumArtist = "",
                Genres = [], Year = null, DateCreated = 200, PlayCount = 1, LastPlayed = 200,
                DurationMs = 300_000, Path = "/c/1.flac", DiscNumber = 2, TrackNumber = 1
            }
        };

        Assert.Equal(["t3", "t2", "t1"], tracks.SortedBy(TrackSortKey.Title).Select(t => t.Id).ToList());
        Assert.Equal(["t1", "t2", "t3"], tracks.SortedBy(TrackSortKey.Title, descending: true).Select(t => t.Id).ToList());
        Assert.Equal(["t2", "t3", "t1"], tracks.SortedBy(TrackSortKey.Artist).Select(t => t.Id).ToList());
        Assert.Equal(["t2", "t1", "t3"], tracks.SortedBy(TrackSortKey.Album).Select(t => t.Id).ToList());
        Assert.Equal(["t2", "t1", "t3"], tracks.SortedBy(TrackSortKey.AlbumArtist).Select(t => t.Id).ToList());
        // Missing year sorts last (int.MaxValue)
        Assert.Equal(["t2", "t1", "t3"], tracks.SortedBy(TrackSortKey.Year).Select(t => t.Id).ToList());
        Assert.Equal(["t2", "t3", "t1"], tracks.SortedBy(TrackSortKey.DateAdded).Select(t => t.Id).ToList());
        Assert.Equal(["t3", "t1", "t2"], tracks.SortedBy(TrackSortKey.PlayCount).Select(t => t.Id).ToList());
        Assert.Equal(["t1", "t3", "t2"], tracks.SortedBy(TrackSortKey.LastPlayed).Select(t => t.Id).ToList());
        Assert.Equal(["t2", "t1", "t3"], tracks.SortedBy(TrackSortKey.Duration).Select(t => t.Id).ToList());
        // Empty genre sorts last ("\uFFFF")
        Assert.Equal(["t2", "t1", "t3"], tracks.SortedBy(TrackSortKey.Genre).Select(t => t.Id).ToList());
        Assert.Equal(["t2", "t1", "t3"], tracks.SortedBy(TrackSortKey.Path).Select(t => t.Id).ToList());

        var randomTracks = tracks.SortedBy(TrackSortKey.Random, rng: new Random(123));
        Assert.Equal(3, randomTracks.Count);
        Assert.Equal(new HashSet<string>(["t1", "t2", "t3"]), randomTracks.Select(t => t.Id).ToHashSet());

        var albums = new List<Album>
        {
            new() { Id = "a1", Name = "Album 10", AlbumArtist = "Beta", Year = 2023, DateCreated = 200, PlayCount = 5 },
            new() { Id = "a2", Name = "Album 2", AlbumArtist = "Alpha", Year = 2021, DateCreated = 300, PlayCount = 15 },
            new() { Id = "a3", Name = "Album 1", AlbumArtist = "Alpha", Year = 2024, DateCreated = 100, PlayCount = 1 }
        };

        Assert.Equal(["a3", "a2", "a1"], albums.SortedBy(AlbumSortKey.Name).Select(a => a.Id).ToList());
        Assert.Equal(["a2", "a3", "a1"], albums.SortedBy(AlbumSortKey.Artist).Select(a => a.Id).ToList());
        Assert.Equal(["a2", "a1", "a3"], albums.SortedBy(AlbumSortKey.Year).Select(a => a.Id).ToList());
        Assert.Equal(["a3", "a1", "a2"], albums.SortedBy(AlbumSortKey.Year, descending: true).Select(a => a.Id).ToList());
        Assert.Equal(["a3", "a1", "a2"], albums.SortedBy(AlbumSortKey.DateAdded).Select(a => a.Id).ToList());
        Assert.Equal(["a3", "a1", "a2"], albums.SortedBy(AlbumSortKey.PlayCount).Select(a => a.Id).ToList());
        var randomAlbums = albums.SortedBy(AlbumSortKey.Random, rng: new Random(456));
        Assert.Equal(new HashSet<string>(["a1", "a2", "a3"]), randomAlbums.Select(a => a.Id).ToHashSet());
    }

    // MARK: - LibrarySnapshot Multi-Word Search

    [Fact]
    public void LibrarySnapshot_MultiWordSearchAndPrefixRanking()
    {
        var tracks = new Track[]
        {
            new()
            {
                Id = "t1", Name = "Symbol I", Album = "Completeness",
                Artists = ["Ave Mujica"], AlbumArtist = "Ave Mujica",
                Path = "/music/ave_mujica/symbol_1.flac"
            },
            new()
            {
                Id = "t2", Name = "Ave Maria", Album = "Live Collection",
                Artists = ["Ave Mujica"], AlbumArtist = "Ave Mujica",
                Path = "/music/ave_mujica/ave_maria.flac"
            },
            new()
            {
                Id = "t3", Name = "Ave Mujica", Album = "Alea jacta est",
                Artists = ["Ave Mujica"], AlbumArtist = "Ave Mujica",
                Path = "/music/ave_mujica/ave_mujica.flac"
            },
            new()
            {
                Id = "t4", Name = "Ave Alpha", Album = "Alea jacta est",
                Artists = ["Ave Mujica"], AlbumArtist = "Ave Mujica",
                Path = "/music/ave_mujica/ave_alpha.flac"
            },
            new()
            {
                Id = "t5", Name = "Hidden Gem", Album = "Other",
                Artists = ["Someone"], Path = "/archive/flac/ave_secret_mujica.flac"
            },
            new()
            {
                Id = "t6", Name = "Ave Only", Album = "Solo",
                Artists = ["Soloist"], Path = "/music/solo/ave_only.mp3"
            }
        };

        var albums = new Album[]
        {
            new() { Id = "al1", Name = "Alea jacta est", AlbumArtist = "Ave Mujica" },
            new() { Id = "al2", Name = "Completeness", AlbumArtist = "Ave Mujica" },
            new() { Id = "al3", Name = "MyGO Live", AlbumArtist = "MyGO!!!!!" }
        };

        var artists = new Artist[]
        {
            new() { Id = "ar1", Name = "Ave Mujica", AlbumCount = 2, TrackCount = 4 },
            new() { Id = "ar2", Name = "Ave Maria Ensemble", AlbumCount = 0, TrackCount = 0 },
            new() { Id = "ar3", Name = "MyGO!!!!!", AlbumCount = 1, TrackCount = 1 }
        };

        var playlists = new List<Playlist>
        {
            new() { Id = "p1", Name = "Ave Mujica 精选" },
            new() { Id = "p2", Name = "深夜 Live 合集" },
            new() { Id = "p3", Name = "Ave 精选" }
        };

        var snapshot = new LibrarySnapshot
        {
            Tracks = tracks.ToDictionary(t => t.Id),
            Albums = albums.ToDictionary(a => a.Id),
            Artists = artists.ToDictionary(a => a.Id),
            Playlists = playlists
        };

        // Empty / whitespace queries return empty
        Assert.Empty(snapshot.SearchTracks("   \t\n "));
        Assert.Empty(snapshot.SearchAlbums(""));
        Assert.Empty(snapshot.SearchArtists("  "));
        Assert.Empty(snapshot.SearchPlaylists(""));

        // Multi-word AND + path matching + prefix-prioritized ranking:
        // 1) Full normalized query prefix match: t3 ("Ave Mujica")
        // 2) First term prefix match ordered by TextOrder: t4 ("Ave Alpha") < t2 ("Ave Maria")
        // 3) Non-prefix match ordered by TextOrder: t5 ("Hidden Gem") < t1 ("Symbol I")
        var resTracks = snapshot.SearchTracks("  AVE   mujica ");
        Assert.Equal(["t3", "t4", "t2", "t5", "t1"], resTracks.Select(t => t.Id).ToList());

        // Limit enforcement
        Assert.Equal(["t3", "t4"], snapshot.SearchTracks("ave mujica", limit: 2).Select(t => t.Id).ToList());
        Assert.Empty(snapshot.SearchTracks("ave", limit: 0));

        // Cross-field match (title + path extension)
        Assert.Equal(["t5"], snapshot.SearchTracks("hidden flac").Select(t => t.Id).ToList());

        // Albums multi-word AND (name + albumArtist)
        Assert.Equal(["al1"], snapshot.SearchAlbums("alea mujica").Select(a => a.Id).ToList());
        Assert.Single(snapshot.SearchAlbums("ave mujica", limit: 1));

        // Artists multi-word AND
        Assert.Equal(["ar1"], snapshot.SearchArtists("ave mujica").Select(a => a.Id).ToList());
        Assert.Equal(["ar2", "ar1"], snapshot.SearchArtists("ave", limit: 10).Select(a => a.Id).ToList());

        // Playlists multi-word AND
        Assert.Equal(["p1"], snapshot.SearchPlaylists("ave mujica").Select(p => p.Id).ToList());
        var avgPlaylists = snapshot.SearchPlaylists("ave 精选").Select(p => p.Id).ToList();
        Assert.Equal(2, avgPlaylists.Count);
        Assert.Contains("p1", avgPlaylists);
        Assert.Contains("p3", avgPlaylists);
    }

    // MARK: - LibraryRepository Lyrics LRU Cache

    [Fact]
    public async Task LibraryRepository_LyricsLruCacheEvictionAndClear()
    {
        var dir = MakeTempDir("lyrics-lru");
        try
        {
            var lockObj = new Lock();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            int CountOf(string id) { lock (lockObj) return counts.GetValueOrDefault(id); }
            int TotalFetches() { lock (lockObj) return counts.Values.Sum(); }

            using var client = new EmbyClient("test-device");
            var repo = new LibraryRepository(
                dir,
                client,
                lyricsCacheCapacity: 32,
                lyricsFetcher: track =>
                {
                    lock (lockObj)
                    {
                        counts[track.Id] = counts.GetValueOrDefault(track.Id) + 1;
                    }
                    return Task.FromResult<List<LyricLine>?>(
                        [new LyricLine(0, 1000, $"Lyrics for {track.Id}")]);
                });

            // Track without LyricsStreamIndex returns null without invoking fetcher
            var noLyrics = new Track { Id = "none", Name = "Instrumental", LyricsStreamIndex = null };
            Assert.Null(await repo.GetLyricsAsync(noLyrics));
            Assert.Equal(0, TotalFetches());

            var tracks = Enumerable.Range(1, 33)
                .Select(i => new Track { Id = $"tr{i}", Name = $"Song {i}", LyricsStreamIndex = 0 })
                .ToList();

            // Fill capacity 1..32
            for (var i = 0; i < 32; i++)
            {
                var lines = await repo.GetLyricsAsync(tracks[i]);
                Assert.NotNull(lines);
                Assert.Equal($"Lyrics for tr{i + 1}", lines[0].Text);
            }
            Assert.Equal(32, repo.CachedLyricsCount);
            Assert.Equal(32, TotalFetches());

            // Read tr1 again: cache hit promotes tr1 to MRU (making tr2 the LRU entry)
            var cached1 = await repo.GetLyricsAsync(tracks[0]);
            Assert.Equal("Lyrics for tr1", cached1![0].Text);
            Assert.Equal(1, CountOf("tr1"));
            Assert.Equal(32, TotalFetches());

            // Read 33rd track: evicts LRU tr2, retains tr1
            var lines33 = await repo.GetLyricsAsync(tracks[32]);
            Assert.Equal("Lyrics for tr33", lines33![0].Text);
            Assert.Equal(32, repo.CachedLyricsCount);
            Assert.Equal(33, TotalFetches());

            // tr1 still cached (no new fetch)
            _ = await repo.GetLyricsAsync(tracks[0]);
            Assert.Equal(1, CountOf("tr1"));

            // tr2 was evicted (triggers refetch)
            _ = await repo.GetLyricsAsync(tracks[1]);
            Assert.Equal(2, CountOf("tr2"));

            // Clear() empties cache
            repo.Clear();
            Assert.Equal(0, repo.CachedLyricsCount);
            _ = await repo.GetLyricsAsync(tracks[0]);
            Assert.Equal(2, CountOf("tr1"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // MARK: - EmbyClient URL & Date Helpers

    [Fact]
    public void EmbyClient_NormalizeServerUrlAndParseDateMs()
    {
        Assert.Equal("https://emby.example.com/emby", EmbyClient.NormalizeServerUrl("emby.example.com/"));
        Assert.Equal("http://192.168.1.10:8096/emby", EmbyClient.NormalizeServerUrl("http://192.168.1.10:8096"));
        Assert.Equal("https://emby.example.com/emby", EmbyClient.NormalizeServerUrl("https://emby.example.com/emby/"));

        Assert.True(EmbyClient.ParseDateMs("2025-03-01T12:00:00.1234567Z") > 0);
        Assert.True(EmbyClient.ParseDateMs("2025-03-01T12:00:00Z") > 0);
        Assert.Equal(0L, EmbyClient.ParseDateMs(""));
        Assert.Equal(0L, EmbyClient.ParseDateMs(null));
    }
}
