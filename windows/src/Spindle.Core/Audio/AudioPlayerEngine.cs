using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Spindle.Core.Cache;
using Spindle.Core.Library;
using Spindle.Core.Models;
using Spindle.Core.Network;
using Spindle.Core.Settings;

namespace Spindle.Core.Audio;

internal sealed record PersistedPlaybackState(PlaybackQueue Queue, long PositionMs);

public sealed class AudioPlayerEngine : ObservableObject, IDisposable
{
    private readonly string _baseDirectory;
    private readonly string _stateFilePath;
    private readonly EmbyClient _client;
    private readonly LibraryRepository _library;
    private readonly SettingsStore _settings;
    private readonly AudioCacheManager _cache;
    private readonly Action<Action>? _dispatchToUi;

    private readonly IMpvPlayerBackend? _backend;
    private readonly StreamCacheProxy _streamProxy = new();
    private readonly object _persistLock = new();

    private PlaybackQueue _queue = new();
    private bool _isPlaying;
    private bool _isBuffering;
    private long _positionMs;
    private long _durationMs;
    private List<LyricLine> _currentLyrics = [];
    private bool _lyricsLoading;
    private DateTimeOffset? _sleepTimerEnd;
    private string? _activeLyricLine;
    private float _volume;
    private float _playbackRate;

    private bool _hasLoadedMedia;
    private bool _mpvPaused = true;
    private bool _mpvBuffering;
    private bool _mpvIdleActive = true;
    private long _lastPositionPublishTicks;
    private long _lastDispatchedPosTicks;
    private double _lastDispatchedPosSec = -1;

    private int? _preloadedNextQueueIndex;
    private string? _preloadedNextTrackId;
    private bool _preloadedNextIsTranscoded;
    private ulong _nextPlaybackToken;
    private ulong _activePlaybackToken;
    private ulong _preloadedNextToken;

    private string _playSessionId = Guid.NewGuid().ToString();
    private bool _currentItemIsTranscoded;
    private int _lastReportedSec = -1;
    private bool _hasBumpedCurrentTrack;
    private List<LyricCue> _currentLyricCues = [];

    private CancellationTokenSource? _lyricsCts;
    private CancellationTokenSource? _sleepCts;
    private bool _disposed;

    public event Action? StateChanged;
    public event Action? TrackChanged;
    public event Action? QueueChanged;
    public event Action? PositionChanged;
    public event Action? LyricsChanged;
    public event Action? ActiveLyricChanged;

    public PlaybackQueue Queue => _queue;
    public bool IsPlaying => _isPlaying;
    public bool IsBuffering => _isBuffering;
    public long PositionMs => _positionMs;
    public long DurationMs => _durationMs;
    public IReadOnlyList<LyricLine> CurrentLyrics => _currentLyrics;
    public bool LyricsLoading => _lyricsLoading;
    public DateTimeOffset? SleepTimerEnd => _sleepTimerEnd;
    public string? ActiveLyricLine => _activeLyricLine;
    public bool HasBackend => _backend is not null && _backend.IsInitialized;

    public int? SleepRemainingMinutes
    {
        get
        {
            if (_sleepTimerEnd is not { } end) return null;
            var remaining = (end - DateTimeOffset.UtcNow).TotalSeconds;
            return remaining > 0 ? (int)Math.Ceiling(remaining / 60.0) : null;
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            var clamped = Math.Clamp(float.IsFinite(value) ? value : 0f, 0f, 1f);
            if (Math.Abs(_volume - clamped) < 1e-4f) return;
            _volume = clamped;
            _backend?.SetVolume(clamped);
            _settings.Volume = clamped;
            OnPropertyChanged();
            StateChanged?.Invoke();
        }
    }

    public float PlaybackRate
    {
        get => _playbackRate;
        set
        {
            var clamped = Math.Clamp(float.IsFinite(value) ? value : 1f, 0.25f, 4f);
            if (Math.Abs(_playbackRate - clamped) < 1e-4f) return;
            _playbackRate = clamped;
            _settings.PlaybackRate = clamped;
            _backend?.SetSpeed(clamped);
            RefreshActiveLyricLine(_positionMs);
            OnPropertyChanged();
            StateChanged?.Invoke();
        }
    }

    public Track? CurrentTrack
    {
        get
        {
            var id = _queue.CurrentTrackId;
            if (id is null) return null;
            return _library.Snapshot.Tracks.TryGetValue(id, out var t) ? t : null;
        }
    }

    public List<Track> QueueTracks
    {
        get
        {
            var map = _library.Snapshot.Tracks;
            var list = new List<Track>(_queue.TrackIds.Count);
            foreach (var id in _queue.TrackIds)
            {
                if (map.TryGetValue(id, out var t)) list.Add(t);
            }
            return list;
        }
    }

    public AudioPlayerEngine(
        string directory,
        EmbyClient client,
        LibraryRepository library,
        SettingsStore settings,
        AudioCacheManager cache,
        IMpvPlayerBackend? backendOverride = null,
        Action<Action>? dispatchToUi = null)
    {
        _baseDirectory = directory;
        _stateFilePath = Path.Combine(directory, "playback_state.json");
        _client = client;
        _library = library;
        _settings = settings;
        _cache = cache;
        _dispatchToUi = dispatchToUi;

        _volume = settings.Volume;
        _playbackRate = settings.PlaybackRate;

        if (backendOverride is not null)
        {
            _backend = backendOverride;
        }
        else
        {
            try
            {
                _backend = new MpvPlayerBackend();
            }
            catch
            {
                _backend = null;
            }
        }

        if (_backend is not null)
        {
            _backend.SetVolume(_settings.Volume);
            _backend.SetSpeed(_settings.PlaybackRate);
            _backend.OnEvent = OnBackendEvent;
        }

        ApplyEqualizer(_settings.Equalizer);
        ApplyReplayGain();
        RestoreState();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        PersistStateSync();
        try { _lyricsCts?.Cancel(); _lyricsCts?.Dispose(); } catch { }
        try { _sleepCts?.Cancel(); _sleepCts?.Dispose(); } catch { }
        _backend?.Dispose();
        _streamProxy.Dispose();
    }

    // MARK: - Equalizer & ReplayGain

    public void ApplyEqualizer(EqualizerConfig config)
    {
        var normalized = config.Normalized();
        if (!_settings.Equalizer.Equals(normalized))
        {
            _settings.Equalizer = normalized;
        }
        _backend?.ApplyEqualizerAsync(normalized);
        StateChanged?.Invoke();
    }

    public void ApplyReplayGain()
    {
        _backend?.ApplyReplayGain(
            mode: _settings.ReplayGainMode,
            preampDb: 4.0,
            fallbackDb: _settings.ReplayGainFallbackDb,
            clip: false);
    }

    // MARK: - Controls

    public void Play(IReadOnlyList<Track> tracks, int startIndex = 0, bool? shuffle = null)
    {
        if (tracks.Count == 0) return;
        if (shuffle.HasValue)
        {
            _queue.ShuffleEnabled = shuffle.Value;
        }
        _queue.SetQueue(tracks.Select(t => t.Id), startIndex);
        LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
        QueueChanged?.Invoke();
        PersistState();
    }

    public void PlayShuffled(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        var idx = Random.Shared.Next(tracks.Count);
        _queue.ShuffleEnabled = true;
        _queue.SetQueue(tracks.Select(t => t.Id), idx);
        LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
        QueueChanged?.Invoke();
        PersistState();
    }

    public void PlayAtQueueIndex(int index)
    {
        if (index < 0 || index >= _queue.TrackIds.Count) return;
        _queue.CurrentIndex = index;
        LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
        QueueChanged?.Invoke();
        PersistState();
    }

    public void TogglePlayPause()
    {
        if (!_hasLoadedMedia)
        {
            if (CurrentTrack is not null)
            {
                LoadCurrentTrack(autoPlay: true, startPositionMs: _positionMs);
            }
            return;
        }
        if (_isPlaying || !_mpvPaused) Pause();
        else Resume();
    }

    public void Resume()
    {
        if (!_hasLoadedMedia)
        {
            if (CurrentTrack is not null)
            {
                LoadCurrentTrack(autoPlay: true, startPositionMs: _positionMs);
            }
            return;
        }
        _mpvPaused = false;
        _backend?.SetSpeed(_playbackRate);
        _backend?.SetPaused(false);
        SetPlayingFlags(true, _isBuffering);
        if (CurrentTrack is { } track && _settings.ReportPlayback)
        {
            Report("Progress", track, paused: false);
        }
    }

    public void Pause()
    {
        _mpvPaused = true;
        _backend?.SetPaused(true);
        SetPlayingFlags(false, false);
        PersistState();
        if (CurrentTrack is { } track && _settings.ReportPlayback)
        {
            Report("Progress", track, paused: true);
        }
    }

    public void NextTrack()
    {
        if (CurrentTrack is { } track && _settings.ReportPlayback)
        {
            Report("Stopped", track, paused: true);
        }
        var nextIdx = _queue.NextIndex(manual: true);
        if (nextIdx is null) return;
        _queue.CurrentIndex = nextIdx.Value;
        LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
        QueueChanged?.Invoke();
        PersistState();
    }

    public void PreviousTrack()
    {
        if (_positionMs > 3500)
        {
            Seek(0);
            return;
        }
        if (CurrentTrack is { } track && _settings.ReportPlayback)
        {
            Report("Stopped", track, paused: true);
        }
        var prevIdx = _queue.PreviousIndex();
        if (prevIdx is null)
        {
            Seek(0);
            return;
        }
        _queue.CurrentIndex = prevIdx.Value;
        LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
        QueueChanged?.Invoke();
        PersistState();
    }

    public void Seek(long targetMs)
    {
        var clamped = _durationMs > 0
            ? Math.Clamp(targetMs, 0, _durationMs)
            : Math.Max(0, targetMs);

        // Transcoded stream fallback to seekable direct stream
        if (clamped > 0 && _currentItemIsTranscoded && CurrentTrack is { } track &&
            ResolveDirectStreamTarget(track) is { } directTarget)
        {
            _currentItemIsTranscoded = false;
            var wasPlaying = _isPlaying;
            var token = AllocatePlaybackToken();
            _activePlaybackToken = token;
            SetPosition(clamped);
            RefreshActiveLyricLine(clamped);
            _backend?.Load(directTarget, clamped, wasPlaying, token);
            ClearPreloadTracking();
            SyncPreloadedNextTrack();
            StateChanged?.Invoke();
            return;
        }

        SetPosition(clamped);
        RefreshActiveLyricLine(clamped);
        if (_hasLoadedMedia)
        {
            _backend?.Seek(clamped / 1000.0);
        }
        StateChanged?.Invoke();
    }

    // MARK: - Queue Operations

    public void ToggleShuffle()
    {
        _queue.SetShuffle(!_queue.ShuffleEnabled);
        SyncPreloadedNextTrack();
        QueueChanged?.Invoke();
        StateChanged?.Invoke();
        PersistState();
    }

    public void Reshuffle()
    {
        _queue.Reshuffle();
        SyncPreloadedNextTrack();
        QueueChanged?.Invoke();
        StateChanged?.Invoke();
        PersistState();
    }

    public void CycleRepeatMode()
    {
        _queue.RepeatMode = _queue.RepeatMode.Next();
        SyncPreloadedNextTrack();
        StateChanged?.Invoke();
        PersistState();
    }

    public void EnqueueNext(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        var wasEmpty = _queue.TrackIds.Count == 0;
        _queue.PlayNext(tracks.Select(t => t.Id));
        if (wasEmpty)
            LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
        else
            SyncPreloadedNextTrack();
        QueueChanged?.Invoke();
        PersistState();
    }

    public void EnqueueEnd(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0) return;
        var wasEmpty = _queue.TrackIds.Count == 0;
        _queue.Append(tracks.Select(t => t.Id));
        if (wasEmpty)
            LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
        else
            SyncPreloadedNextTrack();
        QueueChanged?.Invoke();
        PersistState();
    }

    public void MoveQueueItems(IEnumerable<int> sourceIndices, int destination)
    {
        _queue.Move(sourceIndices, destination);
        SyncPreloadedNextTrack();
        QueueChanged?.Invoke();
        PersistState();
    }

    public void RemoveQueueItem(int index)
    {
        var wasCurrent = _queue.RemoveAt(index);
        if (_queue.TrackIds.Count == 0)
        {
            StopAndClear();
        }
        else if (wasCurrent)
        {
            LoadCurrentTrack(autoPlay: _isPlaying, startPositionMs: 0);
            QueueChanged?.Invoke();
        }
        else
        {
            SyncPreloadedNextTrack();
            QueueChanged?.Invoke();
        }
        PersistState();
    }

    public void ClearUpcomingQueue()
    {
        if (_queue.TrackIds.Count == 0 || _queue.CurrentIndex < 0 || _queue.CurrentIndex >= _queue.TrackIds.Count)
            return;

        var keepCount = _queue.CurrentIndex + 1;
        if (keepCount < _queue.TrackIds.Count)
        {
            var removedIds = _queue.TrackIds.GetRange(keepCount, _queue.TrackIds.Count - keepCount);
            _queue.TrackIds.RemoveRange(keepCount, _queue.TrackIds.Count - keepCount);

            if (_queue.OriginalOrder is { } orig)
            {
                var toDrop = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var id in removedIds)
                {
                    toDrop[id] = toDrop.GetValueOrDefault(id) + 1;
                }
                orig.RemoveAll(id =>
                {
                    if (toDrop.TryGetValue(id, out var left) && left > 0)
                    {
                        toDrop[id] = left - 1;
                        return true;
                    }
                    return false;
                });
            }
        }

        ClearPreloadTracking();
        _backend?.ClearNextTrack();
        SyncPreloadedNextTrack();
        QueueChanged?.Invoke();
        PersistState();
    }

    public void StopAndClear()
    {
        if (CurrentTrack is { } track && _settings.ReportPlayback)
        {
            Report("Stopped", track, paused: true);
        }
        _activePlaybackToken = 0;
        _preloadedNextToken = 0;
        _backend?.Stop();
        _queue.Clear();
        _hasLoadedMedia = false;
        _mpvPaused = true;
        _mpvBuffering = false;
        ClearPreloadTracking();
        SetPlayingFlags(false, false);
        SetPosition(0);
        SetDuration(0);
        _currentLyrics = [];
        _currentLyricCues = [];
        SetActiveLyricLine(null);
        TrackChanged?.Invoke();
        QueueChanged?.Invoke();
        LyricsChanged?.Invoke();
        StateChanged?.Invoke();
        PersistState();
    }

    // MARK: - Sleep Timer

    public void SetSleepTimer(int? minutes)
    {
        try { _sleepCts?.Cancel(); _sleepCts?.Dispose(); } catch { }
        _sleepCts = null;

        if (minutes is null || minutes <= 0)
        {
            _sleepTimerEnd = null;
            OnPropertyChanged(nameof(SleepTimerEnd));
            OnPropertyChanged(nameof(SleepRemainingMinutes));
            StateChanged?.Invoke();
            return;
        }

        var end = DateTimeOffset.UtcNow.AddMinutes(minutes.Value);
        _sleepTimerEnd = end;
        OnPropertyChanged(nameof(SleepTimerEnd));
        OnPropertyChanged(nameof(SleepRemainingMinutes));
        StateChanged?.Invoke();

        var cts = new CancellationTokenSource();
        _sleepCts = cts;
        var delay = TimeSpan.FromMinutes(minutes.Value);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    _sleepTimerEnd = null;
                    OnPropertyChanged(nameof(SleepTimerEnd));
                    OnPropertyChanged(nameof(SleepRemainingMinutes));
                    Pause();
                    _library.Toast("定时停止已触发");
                    StateChanged?.Invoke();
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    // MARK: - libmpv Event Handling

    private void OnBackendEvent(MpvEvent ev)
    {
        if (ev is MpvEvent.TimePosition tp)
        {
            var now = Stopwatch.GetTimestamp();
            var last = Volatile.Read(ref _lastDispatchedPosTicks);
            var elapsedMs = (now - last) * 1000.0 / Stopwatch.Frequency;
            var prevSec = Volatile.Read(ref _lastDispatchedPosSec);
            if (elapsedMs < 80.0 && Math.Abs(tp.Seconds - prevSec) < 0.4)
            {
                return;
            }
            Volatile.Write(ref _lastDispatchedPosTicks, now);
            Volatile.Write(ref _lastDispatchedPosSec, tp.Seconds);
        }

        RunOnUi(() => HandleMpvEvent(ev));
    }

    private void HandleMpvEvent(MpvEvent ev)
    {
        switch (ev)
        {
            case MpvEvent.TimePosition tp:
                var newMs = (long)(tp.Seconds * 1000.0);
                var nowTicks = Stopwatch.GetTimestamp();
                var elapsedMs = (nowTicks - _lastPositionPublishTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= 100 || Math.Abs(newMs - _positionMs) >= 500)
                {
                    SetPosition(newMs);
                }
                RefreshActiveLyricLine(newMs);
                HandlePlaybackProgress(newMs);
                break;

            case MpvEvent.Duration dur:
                var newDur = (long)(dur.Seconds * 1000.0);
                if (newDur > 0 && newDur != _durationMs)
                {
                    SetDuration(newDur);
                    StateChanged?.Invoke();
                }
                break;

            case MpvEvent.Paused p:
                _mpvPaused = p.IsPaused;
                SyncPlaybackFlags();
                break;

            case MpvEvent.Buffering b:
                _mpvBuffering = b.IsBuffering;
                SyncPlaybackFlags();
                break;

            case MpvEvent.CoreIdle:
                SyncPlaybackFlags();
                break;

            case MpvEvent.IdleActive ia:
                _mpvIdleActive = ia.IsIdleActive;
                if (ia.IsIdleActive) _hasLoadedMedia = false;
                SyncPlaybackFlags();
                break;

            case MpvEvent.FileStarted:
                _hasLoadedMedia = true;
                break;

            case MpvEvent.FileLoaded:
                _hasLoadedMedia = true;
                SyncPlaybackFlags();
                StateChanged?.Invoke();
                break;

            case MpvEvent.GaplessTransition gt:
                HandleGaplessAdvance(gt.FromToken, gt.ToToken);
                break;

            case MpvEvent.TrackEnded te:
                if (te.Token != 0 && te.Token != _activePlaybackToken) return;
                switch (te.Reason.Kind)
                {
                    case MpvEndReasonKind.Eof:
                        OnTrackEnded();
                        break;
                    case MpvEndReasonKind.Error:
                        SetPlayingFlags(false, false);
                        break;
                }
                break;
        }
    }

    private void SyncPlaybackFlags()
    {
        var playingNow = _hasLoadedMedia && !_mpvPaused && !_mpvIdleActive;
        var bufferingNow = _hasLoadedMedia && _mpvBuffering && !_mpvPaused;
        SetPlayingFlags(playingNow, bufferingNow);
    }

    private void HandlePlaybackProgress(long posMs)
    {
        if (!_isPlaying || CurrentTrack is not { } track) return;
        var curSec = (int)(posMs / 1000);
        if (!_hasBumpedCurrentTrack && (curSec >= 30 || (_durationMs > 0 && posMs >= _durationMs / 2)))
        {
            _hasBumpedCurrentTrack = true;
            _library.BumpPlayed(track.Id);
        }
        if (_settings.ReportPlayback && Math.Abs(curSec - _lastReportedSec) >= 10)
        {
            _lastReportedSec = curSec;
            Report("Progress", track, paused: false, positionOverrideMs: posMs);
        }
    }

    private void HandleGaplessAdvance(ulong fromToken, ulong toToken)
    {
        if (fromToken != 0 && fromToken != _activePlaybackToken) return;

        if (CurrentTrack is { } prevTrack && _settings.ReportPlayback)
        {
            Report("Stopped", prevTrack, paused: true);
        }

        if (toToken != 0 && toToken != _preloadedNextToken)
        {
            ClearPreloadTracking();
            var fallbackNext = _queue.NextIndex(manual: false);
            if (fallbackNext is { } ni && ni >= 0 && ni < _queue.TrackIds.Count)
            {
                _queue.CurrentIndex = ni;
                LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
            }
            else
            {
                _activePlaybackToken = 0;
                _hasLoadedMedia = false;
                _mpvPaused = true;
                SetPlayingFlags(false, false);
                _backend?.Stop();
            }
            QueueChanged?.Invoke();
            PersistState();
            return;
        }

        int? targetIndex = null;
        if (_preloadedNextQueueIndex is { } preIdx &&
            _preloadedNextTrackId is { } preId &&
            preIdx >= 0 && preIdx < _queue.TrackIds.Count &&
            _queue.TrackIds[preIdx] == preId)
        {
            targetIndex = preIdx;
        }
        else
        {
            targetIndex = _queue.NextIndex(manual: false);
        }

        var nextWasTranscoded = _preloadedNextIsTranscoded;
        ClearPreloadTracking();

        if (targetIndex is not { } nextIdx)
        {
            _activePlaybackToken = 0;
            _hasLoadedMedia = false;
            _mpvPaused = true;
            SetPlayingFlags(false, false);
            _backend?.Stop();
            PersistState();
            return;
        }

        if (toToken != 0) _activePlaybackToken = toToken;
        _queue.CurrentIndex = nextIdx;
        _currentItemIsTranscoded = nextWasTranscoded;
        _playSessionId = Guid.NewGuid().ToString();
        _lastReportedSec = -1;
        _hasBumpedCurrentTrack = false;
        SetPosition(0);
        _hasLoadedMedia = true;
        _mpvPaused = false;
        SetPlayingFlags(true, false);

        if (CurrentTrack is { } nextTrack)
        {
            SetDuration(nextTrack.DurationMs);
            if (_settings.ReportPlayback)
            {
                Report("Start", nextTrack, paused: false, positionOverrideMs: 0);
            }
            LoadLyrics(nextTrack);
        }
        else
        {
            SetDuration(0);
            _currentLyrics = [];
            _currentLyricCues = [];
            SetActiveLyricLine(null);
            LyricsChanged?.Invoke();
        }

        TrackChanged?.Invoke();
        QueueChanged?.Invoke();
        StateChanged?.Invoke();
        SyncPreloadedNextTrack();
        PersistState();
    }

    private void OnTrackEnded()
    {
        if (CurrentTrack is { } track && _settings.ReportPlayback)
        {
            Report("Stopped", track, paused: true);
        }
        if (_queue.NextIndex(manual: false) is { } nextIdx)
        {
            _queue.CurrentIndex = nextIdx;
            LoadCurrentTrack(autoPlay: true, startPositionMs: 0);
            QueueChanged?.Invoke();
        }
        else
        {
            _hasLoadedMedia = false;
            _mpvPaused = true;
            SetPlayingFlags(false, false);
        }
        PersistState();
    }

    // MARK: - Internal Track Loading & Gapless Preload

    private string? ResolveDirectStreamTarget(Track track)
    {
        if (_cache.LocalFilePath(track) is { } localPath)
            return localPath;

        var upstream = _client.StreamUrl(track.Id, null);
        if (upstream is null) return null;

        if (_settings.CacheSizeMb > 0)
        {
            var cacheDir = _cache.StreamCacheDirectory;
            var maxBytes = (long)_settings.CacheSizeMb * 1024L * 1024L;
            var ext = StreamCacheProxy.FileExtension(track);
            var proxied = _streamProxy.ProxyUrl(
                track.Id,
                ext,
                upstream,
                cacheDir,
                maxBytes,
                onCached: () => RunOnUi(() => _cache.RefreshIndex()));
            if (proxied is not null)
                return proxied.AbsoluteUri;
        }

        return upstream.AbsoluteUri;
    }

    private (string Target, bool IsTranscoded)? ResolvePlaybackSource(Track track, bool preferSeekable = false)
    {
        if (_cache.LocalFilePath(track) is { } localPath)
            return (localPath, false);

        if (!preferSeekable && _settings.StreamQuality.Bitrate() is { } maxBitrate)
        {
            var url = _client.StreamUrl(track.Id, maxBitrate);
            return url is null ? null : (url.AbsoluteUri, true);
        }

        var direct = ResolveDirectStreamTarget(track);
        return direct is null ? null : (direct, false);
    }

    private void LoadCurrentTrack(bool autoPlay, long startPositionMs)
    {
        var track = CurrentTrack;
        if (track is null)
        {
            _activePlaybackToken = 0;
            _preloadedNextToken = 0;
            _backend?.Stop();
            _hasLoadedMedia = false;
            _mpvPaused = true;
            SetPlayingFlags(false, false);
            TrackChanged?.Invoke();
            return;
        }

        var source = ResolvePlaybackSource(track, preferSeekable: startPositionMs > 0);
        if (source is null) return;

        var token = AllocatePlaybackToken();
        _activePlaybackToken = token;
        _currentItemIsTranscoded = source.Value.IsTranscoded;
        _playSessionId = Guid.NewGuid().ToString();
        _lastReportedSec = -1;
        _hasBumpedCurrentTrack = false;
        SetDuration(track.DurationMs);
        SetPosition(startPositionMs);
        _hasLoadedMedia = true;
        _mpvPaused = !autoPlay;
        _mpvIdleActive = false;
        SetPlayingFlags(autoPlay, false);

        _backend?.SetVolume(_volume);
        _backend?.SetSpeed(_playbackRate);
        _backend?.Load(source.Value.Target, startPositionMs, autoPlay, token);

        ClearPreloadTracking();

        if (autoPlay && _settings.ReportPlayback)
        {
            Report("Start", track, paused: false, positionOverrideMs: startPositionMs);
        }

        SyncPreloadedNextTrack();
        LoadLyrics(track);
        TrackChanged?.Invoke();
        StateChanged?.Invoke();
    }

    private void SyncPreloadedNextTrack()
    {
        if (!_hasLoadedMedia)
        {
            ClearPreloadTracking();
            _backend?.ClearNextTrack();
            return;
        }

        var nextIdx = _queue.NextIndex(manual: false);
        if (nextIdx is null || nextIdx.Value < 0 || nextIdx.Value >= _queue.TrackIds.Count)
        {
            ClearPreloadTracking();
            _backend?.ClearNextTrack();
            return;
        }

        var nextId = _queue.TrackIds[nextIdx.Value];
        if (_preloadedNextQueueIndex == nextIdx && _preloadedNextTrackId == nextId && _preloadedNextToken != 0)
            return;

        if (!_library.Snapshot.Tracks.TryGetValue(nextId, out var nextTrack) ||
            ResolvePlaybackSource(nextTrack) is not { } source)
        {
            ClearPreloadTracking();
            _backend?.ClearNextTrack();
            return;
        }

        var token = AllocatePlaybackToken();
        _preloadedNextQueueIndex = nextIdx;
        _preloadedNextTrackId = nextId;
        _preloadedNextIsTranscoded = source.IsTranscoded;
        _preloadedNextToken = token;
        _backend?.SetNextTrack(source.Target, token);
    }

    private void LoadLyrics(Track track)
    {
        try { _lyricsCts?.Cancel(); _lyricsCts?.Dispose(); } catch { }
        _lyricsCts = null;

        _currentLyrics = [];
        _currentLyricCues = [];
        SetActiveLyricLine(null);

        if (track.LyricsStreamIndex is null)
        {
            _lyricsLoading = false;
            OnPropertyChanged(nameof(CurrentLyrics));
            OnPropertyChanged(nameof(LyricsLoading));
            LyricsChanged?.Invoke();
            return;
        }

        _lyricsLoading = true;
        OnPropertyChanged(nameof(CurrentLyrics));
        OnPropertyChanged(nameof(LyricsLoading));
        LyricsChanged?.Invoke();

        var cts = new CancellationTokenSource();
        _lyricsCts = cts;
        var trackId = track.Id;

        _ = Task.Run(async () =>
        {
            List<LyricLine>? lines = null;
            try
            {
                lines = await _library.GetLyricsAsync(track, cts.Token).ConfigureAwait(false);
            }
            catch { }

            RunOnUi(() =>
            {
                if (cts.IsCancellationRequested || CurrentTrack?.Id != trackId) return;
                _currentLyrics = lines ?? [];
                _currentLyricCues = MenuBarLyrics.BuildCues(_currentLyrics);
                _lyricsLoading = false;
                OnPropertyChanged(nameof(CurrentLyrics));
                OnPropertyChanged(nameof(LyricsLoading));
                LyricsChanged?.Invoke();
                RefreshActiveLyricLine(_positionMs);
            });
        });
    }

    private void RefreshActiveLyricLine(long posMs)
    {
        if (_currentLyricCues.Count == 0)
        {
            SetActiveLyricLine(null);
            return;
        }
        var eval = MenuBarLyrics.Evaluate(_currentLyricCues, posMs, _playbackRate);
        SetActiveLyricLine(eval.Text);
    }

    private void Report(string kind, Track track, bool paused, long? positionOverrideMs = null)
    {
        var pos = positionOverrideMs ?? _positionMs;
        var sid = _playSessionId;
        _ = Task.Run(async () =>
        {
            try
            {
                await _client.ReportPlaybackAsync(kind, track.Id, pos, paused, sid).ConfigureAwait(false);
            }
            catch { }
        });
    }

    // MARK: - Persistence

    public void PersistState()
    {
        var state = new PersistedPlaybackState(_queue.Clone(), _positionMs);
        var path = _stateFilePath;
        _ = Task.Run(() =>
        {
            lock (_persistLock)
            {
                try { SpindleJson.WriteAtomic(path, state); } catch { }
            }
        });
    }

    public void PersistStateSync()
    {
        var state = new PersistedPlaybackState(_queue.Clone(), _positionMs);
        lock (_persistLock)
        {
            try { SpindleJson.WriteAtomic(_stateFilePath, state); } catch { }
        }
    }

    public void RestoreState()
    {
        try
        {
            if (!File.Exists(_stateFilePath)) return;
            var bytes = File.ReadAllBytes(_stateFilePath);
            var saved = JsonSerializer.Deserialize<PersistedPlaybackState>(bytes, SpindleJson.Options);
            if (saved?.Queue is null) return;

            _queue = saved.Queue;
            _positionMs = Math.Max(0, saved.PositionMs);
            if (CurrentTrack is { } t)
            {
                _durationMs = t.DurationMs;
                LoadLyrics(t);
            }
            TrackChanged?.Invoke();
            QueueChanged?.Invoke();
            StateChanged?.Invoke();
        }
        catch
        {
            // Ignore corrupt state file
        }
    }

    // MARK: - Helpers

    private ulong AllocatePlaybackToken()
    {
        unchecked
        {
            _nextPlaybackToken++;
            if (_nextPlaybackToken == 0) _nextPlaybackToken = 1;
            return _nextPlaybackToken;
        }
    }

    private void ClearPreloadTracking()
    {
        _preloadedNextQueueIndex = null;
        _preloadedNextTrackId = null;
        _preloadedNextIsTranscoded = false;
        _preloadedNextToken = 0;
    }

    private void SetPlayingFlags(bool playing, bool buffering)
    {
        var changed = _isPlaying != playing || _isBuffering != buffering;
        _isPlaying = playing;
        _isBuffering = buffering;
        if (changed)
        {
            OnPropertyChanged(nameof(IsPlaying));
            OnPropertyChanged(nameof(IsBuffering));
            StateChanged?.Invoke();
        }
    }

    private void SetPosition(long ms)
    {
        _lastPositionPublishTicks = Stopwatch.GetTimestamp();
        if (_positionMs == ms) return;
        _positionMs = ms;
        OnPropertyChanged(nameof(PositionMs));
        PositionChanged?.Invoke();
    }

    private void SetDuration(long ms)
    {
        if (_durationMs == ms) return;
        _durationMs = ms;
        OnPropertyChanged(nameof(DurationMs));
    }

    private void SetActiveLyricLine(string? text)
    {
        if (_activeLyricLine == text) return;
        _activeLyricLine = text;
        OnPropertyChanged(nameof(ActiveLyricLine));
        ActiveLyricChanged?.Invoke();
    }

    private void RunOnUi(Action action)
    {
        if (_dispatchToUi is not null) _dispatchToUi(action);
        else action();
    }
}
