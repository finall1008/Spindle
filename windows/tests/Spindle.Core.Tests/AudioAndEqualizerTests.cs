using Spindle.Core.Audio;
using Spindle.Core.Cache;
using Spindle.Core.Library;
using Spindle.Core.Models;
using Spindle.Core.Network;
using Spindle.Core.Settings;
using Xunit;

namespace Spindle.Core.Tests;

public sealed class AudioAndEqualizerTests
{
    private static string MakeTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"spindle-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed class MockMpvPlayerBackend : IMpvPlayerBackend
    {
        public sealed record LoadCall(string Target, long StartPositionMs, bool AutoPlay, ulong Token);
        public sealed record NextTrackCall(string? Target, ulong Token);

        public Action<MpvEvent>? OnEvent { get; set; }
        public bool IsInitialized { get; set; } = true;

        public List<LoadCall> Loads { get; } = [];
        public List<NextTrackCall> NextTracks { get; } = [];
        public List<double> Seeks { get; } = [];
        public List<bool> PauseCalls { get; } = [];
        public List<EqualizerConfig> AppliedEqualizers { get; } = [];
        public int StopCalls { get; private set; }
        public int ClearNextTrackCalls { get; private set; }
        public float LastVolume { get; private set; }
        public float LastSpeed { get; private set; }
        public (ReplayGainMode Mode, double PreampDb, int FallbackDb, bool Clip)? LastReplayGain { get; private set; }

        public void Load(string target, long startPositionMs = 0, bool autoPlay = true, ulong token = 0)
            => Loads.Add(new LoadCall(target, startPositionMs, autoPlay, token));

        public void SetNextTrack(string? target, ulong token = 0)
        {
            NextTracks.Add(new NextTrackCall(target, token));
            if (target is null) ClearNextTrackCalls++;
        }

        public void ClearNextTrack()
        {
            ClearNextTrackCalls++;
            NextTracks.Add(new NextTrackCall(null, 0));
        }

        public void SetPaused(bool paused) => PauseCalls.Add(paused);
        public void Stop() => StopCalls++;
        public void Seek(double seconds) => Seeks.Add(seconds);
        public void SetVolume(float volume) => LastVolume = volume;
        public void SetSpeed(float rate) => LastSpeed = rate;

        public int ApplyEqualizer(EqualizerConfig config)
        {
            AppliedEqualizers.Add(config);
            return 0;
        }

        public void ApplyEqualizerAsync(EqualizerConfig config) => AppliedEqualizers.Add(config);

        public void ApplyReplayGain(ReplayGainMode mode, double preampDb = 4.0, int fallbackDb = 0, bool clip = false)
            => LastReplayGain = (mode, preampDb, fallbackDb, clip);

        public int SetPropertyStringSync(string name, string value) => 0;
        public string? GetPropertyString(string name) => null;
        public double? GetPropertyDouble(string name) => null;
        public bool? GetPropertyFlag(string name) => null;
        public void Shutdown() => IsInitialized = false;
        public void Dispose() => Shutdown();

        public void Emit(MpvEvent ev) => OnEvent?.Invoke(ev);
    }

    // MARK: - PlaybackQueue

    [Fact]
    public void PlaybackQueue_TrueShufflePlayNextAppendReshuffleAndRestore()
    {
        var q = new PlaybackQueue();
        q.SetQueue(["a", "b", "c", "d", "e"], startIndex: 2);
        Assert.Equal("c", q.CurrentTrackId);

        q.SetShuffle(true, new Random(42));
        Assert.Equal(0, q.CurrentIndex);
        Assert.Equal("c", q.CurrentTrackId);
        Assert.Equal(new HashSet<string>(["a", "b", "c", "d", "e"]), q.TrackIds.ToHashSet());
        Assert.Equal(["a", "b", "c", "d", "e"], q.OriginalOrder);

        // Insert PlayNext and Append while shuffled
        q.PlayNext(["x"]);
        q.Append(["y"]);
        Assert.Equal("x", q.TrackIds[1]);
        Assert.Equal("y", q.TrackIds[^1]);

        // Reshuffle keeps current track pinned at 0 and preserves OriginalOrder (including x and y)
        q.Reshuffle(new Random(99));
        Assert.Equal(0, q.CurrentIndex);
        Assert.Equal("c", q.CurrentTrackId);
        Assert.Equal(7, q.TrackIds.Count);

        // Disabling shuffle restores exact order with x right after c and y at the end
        q.SetShuffle(false);
        Assert.Equal(["a", "b", "c", "x", "d", "e", "y"], q.TrackIds);
        Assert.Equal("c", q.CurrentTrackId);
        Assert.Equal(2, q.CurrentIndex);
        Assert.Null(q.OriginalOrder);
    }

    [Fact]
    public void PlaybackQueue_MoveAndRemoveAt_TrackCurrentIndexAccurately()
    {
        // Queue with duplicates: second "a" is current (index 3)
        var q = new PlaybackQueue(["a", "b", "c", "a", "d"], currentIndex: 3);
        Assert.Equal("a", q.CurrentTrackId);

        // Move index 3 to index 1 -> ["a", "a", "b", "c", "d"], 2nd occurrence of "a" is now index 1
        q.Move([3], 1);
        Assert.Equal(["a", "a", "b", "c", "d"], q.TrackIds);
        Assert.Equal(1, q.CurrentIndex);
        Assert.Equal("a", q.CurrentTrackId);

        // Remove before current -> currentIndex shifts down by 1
        Assert.False(q.RemoveAt(0));
        Assert.Equal(["a", "b", "c", "d"], q.TrackIds);
        Assert.Equal(0, q.CurrentIndex);

        // Remove after current -> currentIndex unchanged
        Assert.False(q.RemoveAt(2));
        Assert.Equal(["a", "b", "d"], q.TrackIds);
        Assert.Equal(0, q.CurrentIndex);

        // Remove current -> returns true, currentIndex clamps
        q.CurrentIndex = 2;
        Assert.True(q.RemoveAt(2));
        Assert.Equal(["a", "b"], q.TrackIds);
        Assert.Equal(1, q.CurrentIndex);

        // Out-of-bounds remove returns false
        Assert.False(q.RemoveAt(-1));
        Assert.False(q.RemoveAt(99));

        // Remove until empty clears OriginalOrder and resets CurrentIndex
        q.SetShuffle(true, new Random(1));
        Assert.NotNull(q.OriginalOrder);
        q.RemoveAt(0);
        q.RemoveAt(0);
        Assert.Empty(q.TrackIds);
        Assert.Equal(0, q.CurrentIndex);
        Assert.Null(q.OriginalOrder);
    }

    [Fact]
    public void PlaybackQueue_NextAndPreviousIndexAcrossAllRepeatModes()
    {
        // Empty queue
        var empty = new PlaybackQueue();
        Assert.Null(empty.NextIndex(manual: false));
        Assert.Null(empty.NextIndex(manual: true));
        Assert.Null(empty.PreviousIndex());

        // RepeatMode.Off
        var q = new PlaybackQueue(["t1", "t2", "t3"], currentIndex: 0, repeatMode: RepeatMode.Off);
        Assert.Equal(1, q.NextIndex(manual: false));
        Assert.Equal(1, q.NextIndex(manual: true));
        Assert.Null(q.PreviousIndex());

        q.CurrentIndex = 2;
        Assert.Null(q.NextIndex(manual: false));
        Assert.Null(q.NextIndex(manual: true));
        Assert.Equal(1, q.PreviousIndex());

        // RepeatMode.All
        q.RepeatMode = RepeatMode.All;
        q.CurrentIndex = 0;
        Assert.Equal(1, q.NextIndex(manual: false));
        Assert.Equal(2, q.PreviousIndex());
        q.CurrentIndex = 2;
        Assert.Equal(0, q.NextIndex(manual: false));
        Assert.Equal(0, q.NextIndex(manual: true));

        // RepeatMode.One
        q.RepeatMode = RepeatMode.One;
        q.CurrentIndex = 1;
        Assert.Equal(1, q.NextIndex(manual: false)); // natural advance repeats current
        Assert.Equal(2, q.NextIndex(manual: true));  // manual skip moves forward
        Assert.Equal(0, q.PreviousIndex());

        q.CurrentIndex = 2;
        Assert.Equal(2, q.NextIndex(manual: false));
        Assert.Equal(0, q.NextIndex(manual: true)); // manual skip wraps at end
        q.CurrentIndex = 0;
        Assert.Null(q.PreviousIndex());

        // Cycle order
        Assert.Equal(RepeatMode.All, RepeatMode.Off.Next());
        Assert.Equal(RepeatMode.One, RepeatMode.All.Next());
        Assert.Equal(RepeatMode.Off, RepeatMode.One.Next());
    }

    // MARK: - EqualizerConfig & MpvAudioFilterBuilder

    [Fact]
    public void EqualizerConstantsAndPresets_MatchSpec()
    {
        Assert.Equal([31, 62, 125, 250, 500, 1_000, 2_000, 4_000, 8_000, 16_000], EqualizerBands.Frequencies);
        Assert.Equal(["31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"], EqualizerBands.Labels);
        Assert.Equal(10, EqualizerBands.Count);
        Assert.Equal(-12f, EqualizerBands.MinDb);
        Assert.Equal(12f, EqualizerBands.MaxDb);
        Assert.Equal(-12f, EqualizerBands.PreampMinDb);
        Assert.Equal(12f, EqualizerBands.PreampMaxDb);
        Assert.Equal(0.5f, EqualizerBands.StepDb);

        Assert.Equal(9, Enum.GetValues<EqualizerPreset>().Length);
        Assert.Empty(EqualizerPreset.Custom.Gains());
        Assert.Equal([0f, 0, 0, 0, 0, 0, 0, 0, 0, 0], EqualizerPreset.Flat.Gains());
        Assert.Equal([-1f, 2, 4, 3, 0, -1, -1, 1, 2, 2], EqualizerPreset.Pop.Gains());
        Assert.Equal([5f, 4, 2, -1, -2, -1, 2, 4, 5, 5], EqualizerPreset.Rock.Gains());
        Assert.Equal([3f, 2, 1, 2, -1, -1, 1, 2, 3, 4], EqualizerPreset.Jazz.Gains());
        Assert.Equal([4f, 3, 1, 0, -1, -1, 0, 2, 3, 4], EqualizerPreset.Classical.Gains());
        Assert.Equal([-2f, -2, -1, 2, 4, 4, 3, 1, 0, 0], EqualizerPreset.Vocal.Gains());
        Assert.Equal([7f, 6, 4, 2, 0, -1, -2, -2, -1, 0], EqualizerPreset.Bass.Gains());
        Assert.Equal([0f, 0, -1, -1, 0, 2, 4, 5, 6, 6], EqualizerPreset.Treble.Gains());
    }

    [Fact]
    public void EqualizerConfig_NormalizationRoundingPresetDetectionAndReset()
    {
        var dirty = new EqualizerConfig
        {
            Enabled = true,
            Gains = [15.4f, -14.2f, 1.26f, -0.1f, float.NaN],
            PreampDb = 13.7f,
            Preset = EqualizerPreset.Flat
        }.Normalized();

        Assert.Equal(10, dirty.Gains.Length);
        Assert.Equal(12f, dirty.Gains[0]);
        Assert.Equal(-12f, dirty.Gains[1]);
        Assert.Equal(1.5f, dirty.Gains[2]);
        Assert.Equal(0f, dirty.Gains[3]);
        Assert.Equal(0f, dirty.Gains[4]);
        Assert.Equal(0f, dirty.Gains[9]);
        Assert.Equal(12f, dirty.PreampDb);
        Assert.Equal(EqualizerPreset.Custom, dirty.Preset);
        Assert.False(dirty.IsFlat);
        Assert.Equal("自定义", dirty.Summary);

        var rock = new EqualizerConfig().WithEnabled(true).WithPreset(EqualizerPreset.Rock);
        Assert.Equal(EqualizerPreset.Rock.Gains(), rock.Gains);
        Assert.Equal(EqualizerPreset.Rock, rock.Preset);
        Assert.Equal("摇滚", rock.Summary);

        // Switching to Custom preserves current gains
        var customFromRock = rock.WithPreset(EqualizerPreset.Custom);
        Assert.Equal(EqualizerPreset.Rock.Gains(), customFromRock.Gains);
        Assert.Equal(EqualizerPreset.Custom, customFromRock.Preset);

        // Tweaking a single band rounds to 0.5 step and detects Custom
        var tweaked = new EqualizerConfig().WithEnabled(true).WithGain(0, 3.3f).WithPreamp(-2.26f);
        Assert.Equal(3.5f, tweaked.Gains[0]);
        Assert.Equal(-2.5f, tweaked.PreampDb);
        Assert.Equal(EqualizerPreset.Custom, tweaked.Preset);

        // Out-of-bounds index is a no-op
        Assert.Equal(tweaked, tweaked.WithGain(99, 5f));
        Assert.Equal(tweaked, tweaked.WithGain(-1, 5f));

        // DetectPreset recognizes exact preset gains
        Assert.Equal(EqualizerPreset.Vocal, EqualizerConfig.DetectPreset(EqualizerPreset.Vocal.Gains()));
        Assert.Equal(EqualizerPreset.Flat, EqualizerConfig.DetectPreset(EqualizerPreset.Flat.Gains()));

        // Reset zeroes gains & preamp, keeps Enabled state
        var reset = tweaked.Reset();
        Assert.True(reset.IsFlat);
        Assert.Equal(EqualizerPreset.Flat, reset.Preset);
        Assert.Equal(0f, reset.PreampDb);
        Assert.True(reset.Enabled);
        Assert.Equal("关闭", reset.WithEnabled(false).Summary);

        // FormatDb
        Assert.Equal("0.0 dB", EqualizerConfig.FormatDb(0f));
        Assert.Equal("0.0 dB", EqualizerConfig.FormatDb(-0.01f));
        Assert.Equal("+2.5 dB", EqualizerConfig.FormatDb(2.5f));
        Assert.Equal("-3.0 dB", EqualizerConfig.FormatDb(-3.0f));
        Assert.Equal("0.0 dB", EqualizerConfig.FormatDb(float.NaN));
    }

    [Fact]
    public void MpvAudioFilterBuilder_BuildsCorrectFilterStringWithAndWithoutLimiter()
    {
        // Disabled or flat -> empty string
        Assert.Equal("", MpvAudioFilterBuilder.BuildFilterString(new EqualizerConfig()));
        Assert.Equal("", MpvAudioFilterBuilder.BuildFilterString(new EqualizerConfig { Enabled = true }));
        Assert.Equal(
            "",
            MpvAudioFilterBuilder.BuildFilterString(new EqualizerConfig
            {
                Enabled = false,
                Gains = EqualizerPreset.Rock.Gains(),
                PreampDb = 3f,
                Preset = EqualizerPreset.Rock
            }));

        // Preamp only (with and without limiter)
        var preampOnly = new EqualizerConfig { Enabled = true, PreampDb = -2.5f };
        Assert.Equal(
            "lavfi=[volume=-2.5dB,alimiter=limit=0.98:attack=5:release=50:level=disabled]",
            MpvAudioFilterBuilder.BuildFilterString(preampOnly, includeLimiter: true));
        Assert.Equal(
            "lavfi=[volume=-2.5dB]",
            MpvAudioFilterBuilder.BuildFilterString(preampOnly, includeLimiter: false));

        // Preamp + selected bands (zero bands skipped)
        var custom = new EqualizerConfig { Enabled = true }
            .WithPreamp(1.5f)
            .WithGain(0, 4.0f)
            .WithGain(5, -1.5f);

        Assert.Equal(
            "lavfi=[volume=1.5dB,equalizer=f=31:t=q:w=1.41:g=4,equalizer=f=1000:t=q:w=1.41:g=-1.5,alimiter=limit=0.98:attack=5:release=50:level=disabled]",
            MpvAudioFilterBuilder.BuildFilterString(custom, includeLimiter: true));
        Assert.Equal(
            "lavfi=[volume=1.5dB,equalizer=f=31:t=q:w=1.41:g=4,equalizer=f=1000:t=q:w=1.41:g=-1.5]",
            MpvAudioFilterBuilder.BuildFilterString(custom, includeLimiter: false));
    }

    // MARK: - SettingsStore Legacy Compatibility

    [Fact]
    public void SettingsStore_LegacyMigrationAndPersistenceRoundTrip()
    {
        var dir = MakeTempDir("settings-test");
        try
        {
            var legacyJson = """
            {
              "deviceId": "legacy-win-001",
              "streamQuality": "high",
              "syncInterval": "h6",
              "cacheSizeMb": 1024,
              "appearanceMode": "dark",
              "blurEnabled": false,
              "reportPlayback": false,
              "pinnedPlaylists": ["p1", "p2"],
              "volume": 0.6,
              "playbackRate": 1.25
            }
            """;
            File.WriteAllText(Path.Combine(dir, "settings.json"), legacyJson);

            var store = new SettingsStore(dir);
            Assert.Equal("legacy-win-001", store.DeviceId);
            Assert.Equal(StreamQuality.High, store.StreamQuality);
            Assert.Equal(SyncInterval.H6, store.SyncInterval);
            Assert.Equal(1024, store.CacheSizeMb);
            Assert.Equal(AppearanceMode.Dark, store.AppearanceMode);
            Assert.False(store.BlurEnabled);
            Assert.False(store.ReportPlayback);
            Assert.Equal(["p1", "p2"], store.PinnedPlaylists);
            Assert.InRange(Math.Abs(store.Volume - 0.6f), 0f, 0.001f);
            Assert.InRange(Math.Abs(store.PlaybackRate - 1.25f), 0f, 0.001f);

            // Default fallback for omitted fields
            Assert.Equal(new EqualizerConfig(), store.Equalizer);
            Assert.Equal(ReplayGainMode.Off, store.ReplayGainMode);
            Assert.Equal(0, store.ReplayGainFallbackDb);
            Assert.False(store.DesktopLyricsEnabled);

            // Update and reload
            store.Equalizer = new EqualizerConfig().WithEnabled(true).WithPreset(EqualizerPreset.Vocal).WithPreamp(-1.5f);
            store.ReplayGainMode = ReplayGainMode.Album;
            store.ReplayGainFallbackDb = -3;
            store.DesktopLyricsEnabled = true;

            var reloaded = new SettingsStore(dir);
            Assert.True(reloaded.Equalizer.Enabled);
            Assert.Equal(EqualizerPreset.Vocal, reloaded.Equalizer.Preset);
            Assert.Equal(EqualizerPreset.Vocal.Gains(), reloaded.Equalizer.Gains);
            Assert.Equal(-1.5f, reloaded.Equalizer.PreampDb);
            Assert.Equal(ReplayGainMode.Album, reloaded.ReplayGainMode);
            Assert.Equal(-3, reloaded.ReplayGainFallbackDb);
            Assert.True(reloaded.DesktopLyricsEnabled);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // MARK: - MenuBarLyrics

    [Fact]
    public void MenuBarLyrics_BuildCues_DedupBilingualPreservesInterludeAndFiltersUntimed()
    {
        // Untimed plain lyrics return empty
        var untimed = new List<LyricLine> { new(0, null, "Plain text") };
        Assert.Empty(MenuBarLyrics.BuildCues(untimed));

        // All-blank timed lines return empty
        var allEmpty = new List<LyricLine> { new(0, 1_000, "   ") };
        Assert.Empty(MenuBarLyrics.BuildCues(allEmpty));

        // Out-of-order + bilingual same timestamp + interlude blank line + untimed line
        var lines = new List<LyricLine>
        {
            new(0, 5_000, "   "),
            new(1, 2_000, "  第一句原词 "),
            new(2, 2_000, "第一句译文"),
            new(3, 1_000, ""),
            new(4, 1_000, "前奏后首句"),
            new(5, 8_000, "尾声"),
            new(6, null, "忽略无时间戳行")
        };

        var cues = MenuBarLyrics.BuildCues(lines);
        Assert.Equal(
            [
                new LyricCue(1_000, "前奏后首句"),
                new LyricCue(2_000, "第一句原词"),
                new LyricCue(5_000, null),
                new LyricCue(8_000, "尾声")
            ],
            cues);
    }

    [Fact]
    public void MenuBarLyrics_Evaluate_Applies150msLeadSpeedScalingAndClamping()
    {
        var cues = new List<LyricCue>
        {
            new(1_000, "A"),
            new(1_200, "B"),
            new(5_000, null),
            new(9_000, "C")
        };

        // Empty cues
        Assert.Equal(new LyricEvaluation(null, null), MenuBarLyrics.Evaluate([], 0));

        // Before first cue: effectivePos = 150, 850ms until 1000
        Assert.Equal(new LyricEvaluation(null, 850), MenuBarLyrics.Evaluate(cues, 0, speed: 1.0f));

        // 150ms lead triggers "A" at pos=850 (effective=1000), 200ms until 1200
        Assert.Equal(new LyricEvaluation("A", 200), MenuBarLyrics.Evaluate(cues, 850, speed: 1.0f));

        // 2x speed halves delay (200 / 2 = 100ms)
        Assert.Equal(new LyricEvaluation("A", 100), MenuBarLyrics.Evaluate(cues, 850, speed: 2.0f));

        // Very short interval clamps to MinDelayMs = 30
        Assert.Equal(new LyricEvaluation("A", 30), MenuBarLyrics.Evaluate(cues, 1_045, speed: 2.0f));

        // Interlude returns null text, long gap clamps to MaxDelayMs = 2000
        Assert.Equal(new LyricEvaluation(null, 2_000), MenuBarLyrics.Evaluate(cues, 5_000, speed: 1.0f));

        // After last cue -> NextDelayMs is null
        Assert.Equal(new LyricEvaluation("C", null), MenuBarLyrics.Evaluate(cues, 9_000, speed: 1.0f));
    }

    // MARK: - AudioPlayerEngine with Mock IMpvPlayerBackend

    private static (string Dir, SettingsStore Settings, EmbyClient Client, LibraryRepository Library, AudioCacheManager Cache, MockMpvPlayerBackend Backend, AudioPlayerEngine Engine)
        CreateTestEngine(IReadOnlyList<Track> tracks, bool withSession = true, bool createLocalFiles = true)
    {
        var dir = MakeTempDir("engine");
        var settings = new SettingsStore(dir) { ReportPlayback = false };
        var client = new EmbyClient(settings.DeviceId);
        if (withSession)
        {
            client.Session = new ServerSession("https://emby.test/emby", "u1", "tester", "tok123");
        }

        // Persist library snapshot so LibraryRepository.Load() sees our tracks
        var snap = new LibrarySnapshot
        {
            Tracks = tracks.ToDictionary(t => t.Id),
            Schema = LibrarySnapshot.CurrentSchema
        };
        SpindleJson.WriteAtomic(Path.Combine(dir, "library", "library.json"), snap);
        var library = new LibraryRepository(dir, client);
        library.Load();

        var cache = new AudioCacheManager(
            dir,
            (id, br) => client.StreamUrl(id, br),
            () => client.Session is not null,
            settings);

        if (createLocalFiles)
        {
            foreach (var t in tracks)
            {
                var ext = StreamCacheProxy.FileExtension(t);
                File.WriteAllBytes(Path.Combine(cache.StreamCacheDirectory, $"{t.Id}.{ext}"), [1, 2, 3, 4]);
            }
            cache.RefreshIndex();
        }

        var backend = new MockMpvPlayerBackend();
        var engine = new AudioPlayerEngine(dir, client, library, settings, cache, backendOverride: backend);
        return (dir, settings, client, library, cache, backend, engine);
    }

    [Fact]
    public void AudioPlayerEngine_GaplessAdvanceAndStaleTokenRejection()
    {
        var tracks = new List<Track>
        {
            new() { Id = "t1", Name = "Song 1", DurationMs = 60_000, Container = "flac" },
            new() { Id = "t2", Name = "Song 2", DurationMs = 90_000, Container = "flac" },
            new() { Id = "t3", Name = "Song 3", DurationMs = 120_000, Container = "flac" }
        };

        var (dir, _, client, _, cache, backend, engine) = CreateTestEngine(tracks);
        try
        {
            engine.Play(tracks, startIndex: 0, shuffle: false);

            Assert.Single(backend.Loads);
            var tok1 = backend.Loads[0].Token;
            Assert.NotEqual(0UL, tok1);

            // Next track (t2) should have been preloaded onto backend
            var preload1 = backend.NextTracks.Last(c => c.Target is not null);
            Assert.Contains("t2.flac", preload1.Target);
            var tok2 = preload1.Token;
            Assert.NotEqual(0UL, tok2);
            Assert.NotEqual(tok1, tok2);

            // Stale TrackEnded event (wrong token) must be ignored
            backend.Emit(new MpvEvent.TrackEnded(EntryId: 99, Token: tok1 + 999, Reason: MpvEndReason.Eof));
            Assert.Equal(0, engine.Queue.CurrentIndex);
            Assert.Equal("t1", engine.CurrentTrack?.Id);
            Assert.Single(backend.Loads);

            // Stale GaplessTransition (wrong FromToken) must be ignored
            backend.Emit(new MpvEvent.GaplessTransition(FromEntryId: 1, ToEntryId: 2, FromToken: tok1 + 888, ToToken: tok2));
            Assert.Equal(0, engine.Queue.CurrentIndex);
            Assert.Equal("t1", engine.CurrentTrack?.Id);

            // Valid GaplessTransition advances to t2 without calling backend.Load again, and preloads t3
            backend.Emit(new MpvEvent.GaplessTransition(FromEntryId: 1, ToEntryId: 2, FromToken: tok1, ToToken: tok2));
            Assert.Equal(1, engine.Queue.CurrentIndex);
            Assert.Equal("t2", engine.CurrentTrack?.Id);
            Assert.Equal(90_000, engine.DurationMs);
            Assert.Equal(0, engine.PositionMs);
            Assert.True(engine.IsPlaying);
            Assert.Single(backend.Loads); // gapless: did not reload

            var preload2 = backend.NextTracks.Last(c => c.Target is not null);
            Assert.Contains("t3.flac", preload2.Target);
            var tok3 = preload2.Token;

            // Stale TrackEnded for old tok1 after advancing to tok2 must be ignored
            backend.Emit(new MpvEvent.TrackEnded(EntryId: 1, Token: tok1, Reason: MpvEndReason.Eof));
            Assert.Equal(1, engine.Queue.CurrentIndex);
            Assert.Equal("t2", engine.CurrentTrack?.Id);

            // Mismatched ToToken on GaplessTransition safely falls back to loading next track
            backend.Emit(new MpvEvent.GaplessTransition(FromEntryId: 2, ToEntryId: 3, FromToken: tok2, ToToken: tok3 + 777));
            Assert.Equal(2, engine.Queue.CurrentIndex);
            Assert.Equal("t3", engine.CurrentTrack?.Id);
            Assert.Equal(2, backend.Loads.Count);
        }
        finally
        {
            engine.Dispose();
            cache.Dispose();
            client.Dispose();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AudioPlayerEngine_TranscodedSeekFallbackSwitchesToDirectStream()
    {
        var tracks = new List<Track>
        {
            new() { Id = "tr1", Name = "Transcoded Song", DurationMs = 180_000, Container = "flac" }
        };

        // No local files, CacheSizeMb = 0 so direct stream resolves directly to Emby /stream URL
        var (dir, settings, client, _, cache, backend, engine) = CreateTestEngine(tracks, withSession: true, createLocalFiles: false);
        try
        {
            settings.StreamQuality = StreamQuality.High; // 320 kbps transcoded
            settings.CacheSizeMb = 0;

            engine.Play(tracks, startIndex: 0, shuffle: false);
            Assert.Single(backend.Loads);
            Assert.Contains("/Audio/tr1/universal", backend.Loads[0].Target);
            Assert.Contains("MaxStreamingBitrate=320000", backend.Loads[0].Target);

            // Seeking to >0 on a transcoded stream should fall back to seekable direct stream via backend.Load
            engine.Seek(45_000);
            Assert.Equal(2, backend.Loads.Count);
            Assert.Contains("/Audio/tr1/stream", backend.Loads[1].Target);
            Assert.Contains("static=true", backend.Loads[1].Target);
            Assert.Equal(45_000, backend.Loads[1].StartPositionMs);
            Assert.True(backend.Loads[1].AutoPlay);
            Assert.Equal(45_000, engine.PositionMs);
            Assert.Empty(backend.Seeks);

            // Subsequent seek is now on direct stream -> calls backend.Seek directly
            engine.Seek(90_000);
            Assert.Equal(2, backend.Loads.Count);
            Assert.Single(backend.Seeks);
            Assert.Equal(90.0, backend.Seeks[0], precision: 3);
        }
        finally
        {
            engine.Dispose();
            cache.Dispose();
            client.Dispose();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AudioPlayerEngine_SleepTimerSeekClampingClearUpcomingAndStatePersistence()
    {
        var tracks = new List<Track>
        {
            new() { Id = "t1", Name = "Song 1", DurationMs = 60_000, Container = "wav" },
            new() { Id = "t2", Name = "Song 2", DurationMs = 90_000, Container = "wav" },
            new() { Id = "t3", Name = "Song 3", DurationMs = 120_000, Container = "wav" }
        };

        var (dir, settings, client, library, cache, backend, engine) = CreateTestEngine(tracks);
        try
        {
            // Sleep timer set/clear
            Assert.Null(engine.SleepRemainingMinutes);
            Assert.Null(engine.SleepTimerEnd);
            engine.SetSleepTimer(15);
            Assert.NotNull(engine.SleepTimerEnd);
            Assert.Equal(15, engine.SleepRemainingMinutes);
            engine.SetSleepTimer(null);
            Assert.Null(engine.SleepTimerEnd);
            Assert.Null(engine.SleepRemainingMinutes);

            // Negative seek clamps to 0
            engine.Seek(-5_000);
            Assert.Equal(0, engine.PositionMs);

            // Play queue & seek upper-bound clamp
            engine.Play(tracks, startIndex: 0, shuffle: false);
            Assert.Equal(["t1", "t2", "t3"], engine.Queue.TrackIds);
            Assert.Equal(60_000, engine.DurationMs);

            engine.Seek(999_999);
            Assert.Equal(60_000, engine.PositionMs);

            engine.Seek(25_000);
            Assert.Equal(25_000, engine.PositionMs);

            // Clear upcoming queue retains current track only and clears preloaded next track
            var clearCountBefore = backend.ClearNextTrackCalls;
            engine.ClearUpcomingQueue();
            Assert.Equal(["t1"], engine.Queue.TrackIds);
            Assert.Equal(0, engine.Queue.CurrentIndex);
            Assert.True(backend.ClearNextTrackCalls > clearCountBefore);

            // Persist state synchronously and restore in a fresh engine instance
            engine.EnqueueEnd([tracks[1], tracks[2]]);
            engine.Seek(12_345);
            engine.PersistStateSync();

            var restoredBackend = new MockMpvPlayerBackend();
            using var restored = new AudioPlayerEngine(dir, client, library, settings, cache, backendOverride: restoredBackend);
            Assert.Equal(["t1", "t2", "t3"], restored.Queue.TrackIds);
            Assert.Equal(0, restored.Queue.CurrentIndex);
            Assert.Equal("t1", restored.CurrentTrack?.Id);
            Assert.Equal(12_345, restored.PositionMs);
            Assert.Equal(60_000, restored.DurationMs);
        }
        finally
        {
            engine.Dispose();
            cache.Dispose();
            client.Dispose();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
