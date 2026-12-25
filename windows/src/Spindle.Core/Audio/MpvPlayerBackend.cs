using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace Spindle.Core.Audio;

public sealed class MpvBackendException : Exception
{
    public int? ErrorCode { get; }

    public MpvBackendException(string message, int? errorCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public static MpvBackendException CreateFailed() =>
        new("无法创建 libmpv 实例");

    public static MpvBackendException InitializeFailed(int code) =>
        new($"libmpv 初始化失败（错误码 {code}）", code);
}

public enum MpvEndReasonKind
{
    Eof,
    Stop,
    Quit,
    Error,
    Redirect,
    Unknown
}

public readonly record struct MpvEndReason(MpvEndReasonKind Kind, int Code = 0)
{
    public static MpvEndReason Eof => new(MpvEndReasonKind.Eof);
    public static MpvEndReason Stop => new(MpvEndReasonKind.Stop);
    public static MpvEndReason Quit => new(MpvEndReasonKind.Quit);
    public static MpvEndReason Error(int code) => new(MpvEndReasonKind.Error, code);
    public static MpvEndReason Redirect => new(MpvEndReasonKind.Redirect);
    public static MpvEndReason Unknown(int code) => new(MpvEndReasonKind.Unknown, code);
}

public abstract record MpvEvent
{
    private MpvEvent()
    {
    }

    public sealed record TimePosition(double Seconds) : MpvEvent;
    public sealed record Duration(double Seconds) : MpvEvent;
    public sealed record Paused(bool IsPaused) : MpvEvent;
    public sealed record Buffering(bool IsBuffering) : MpvEvent;
    public sealed record CoreIdle(bool IsCoreIdle) : MpvEvent;
    public sealed record IdleActive(bool IsIdleActive) : MpvEvent;
    public sealed record FileStarted(long EntryId) : MpvEvent;
    public sealed record FileLoaded : MpvEvent;
    public sealed record GaplessTransition(long FromEntryId, long ToEntryId, ulong FromToken, ulong ToToken) : MpvEvent;
    public sealed record TrackEnded(long EntryId, ulong Token, MpvEndReason Reason) : MpvEvent;
}

public interface IMpvPlayerBackend : IDisposable
{
    Action<MpvEvent>? OnEvent { get; set; }
    bool IsInitialized { get; }

    void Load(string target, long startPositionMs = 0, bool autoPlay = true, ulong token = 0);
    void SetNextTrack(string? target, ulong token = 0);
    void ClearNextTrack();
    void SetPaused(bool paused);
    void Stop();
    void Seek(double seconds);
    void SetVolume(float volume);
    void SetSpeed(float rate);
    int ApplyEqualizer(EqualizerConfig config);
    void ApplyEqualizerAsync(EqualizerConfig config);
    void ApplyReplayGain(ReplayGainMode mode, double preampDb = 4.0, int fallbackDb = 0, bool clip = false);

    int SetPropertyStringSync(string name, string value);
    string? GetPropertyString(string name);
    double? GetPropertyDouble(string name);
    bool? GetPropertyFlag(string name);

    void Shutdown();
}

/// <summary>
/// libmpv audio playback backend matching macOS SpindleCore <c>MpvPlayerBackend</c>:
/// - Single-consumer command channel executing all control and property writes off the UI thread;
/// - Dedicated wakeup-driven event loop draining <c>mpv_wait_event(h, 0)</c>;
/// - Tracks current and preloaded next <c>playlist_entry_id</c> + tokens for native gapless transitions.
/// </summary>
public sealed class MpvPlayerBackend : IMpvPlayerBackend
{
    private enum ObservedProperty : ulong
    {
        TimePos = 1,
        Duration = 2,
        Pause = 3,
        PausedForCache = 4,
        CoreIdle = 5,
        IdleActive = 6
    }

    private static readonly Lazy<bool> SupportsLavfiLimiterLazy =
        new(() => MpvNative.HasLavfiFilter("alimiter"));

    /// <summary>
    /// Probes whether the linked FFmpeg <c>libavfilter</c> exports <c>avfilter_get_by_name</c> and supports <c>alimiter</c>.
    /// </summary>
    public static bool SupportsLavfiLimiter => SupportsLavfiLimiterLazy.Value;

    private readonly object _stateLock = new();
    private nint _handle;
    private bool _isClosed;
    private bool _stopEventLoop;

    // Playlist entry tracking (distinguishes natural gapless transition vs manual skip vs queue end)
    private long _activeEntryId;
    private long _preloadedNextEntryId;
    private ulong _activeToken;
    private ulong _preloadedNextToken;
    private readonly Dictionary<long, ulong> _entryTokens = new();
    private double? _pendingSeekSeconds;
    private bool _pendingAutoPlay = true;
    private Action<MpvEvent>? _onEvent;

    // Rooted native callback delegate so GC never collects it while registered with libmpv
    private readonly MpvWakeupCallback _wakeupCallback;
    private readonly AutoResetEvent _wakeupEvent = new(false);

    private readonly Channel<Action> _commandChannel = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
        AllowSynchronousContinuations = false
    });

    private readonly Thread _commandThread;
    private readonly Thread _eventThread;
    private volatile int _commandThreadId;
    private volatile int _eventThreadId;

    public Action<MpvEvent>? OnEvent
    {
        get { lock (_stateLock) return _onEvent; }
        set { lock (_stateLock) _onEvent = value; }
    }

    public bool IsInitialized
    {
        get { lock (_stateLock) return _handle != nint.Zero && !_isClosed; }
    }

    public MpvPlayerBackend()
    {
        nint ctx;
        try
        {
            ctx = MpvNative.mpv_create();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _wakeupEvent.Dispose();
            throw new MpvBackendException("无法加载 libmpv-2.dll", innerException: ex);
        }

        if (ctx == nint.Zero)
        {
            _wakeupEvent.Dispose();
            throw MpvBackendException.CreateFailed();
        }

        // Core audio-only Windows (WASAPI) configuration
        SetOption(ctx, "vo", "null");
        SetOption(ctx, "vid", "no");
        SetOption(ctx, "ao", "wasapi");
        SetOption(ctx, "gapless-audio", "yes");
        SetOption(ctx, "prefetch-playlist", "yes");
        SetOption(ctx, "cache", "yes");
        SetOption(ctx, "audio-client-name", "Spindle");
        SetOption(ctx, "audio-display", "no");
        SetOption(ctx, "keep-open", "no");
        SetOption(ctx, "terminal", "no");
        SetOption(ctx, "input-default-bindings", "no");
        SetOption(ctx, "input-vo-keyboard", "no");
        SetOption(ctx, "ytdl", "no");
        SetOption(ctx, "volume-max", "100");

        // ReplayGain defaults (4 dB preamp aligning with Android -14 LUFS)
        SetOption(ctx, "replaygain", "no");
        SetOption(ctx, "replaygain-preamp", "4");
        SetOption(ctx, "replaygain-fallback", "0");
        SetOption(ctx, "replaygain-clip", "no");

        var initErr = MpvNative.mpv_initialize(ctx);
        if (initErr < 0)
        {
            MpvNative.mpv_terminate_destroy(ctx);
            _wakeupEvent.Dispose();
            throw MpvBackendException.InitializeFailed(initErr);
        }

        _handle = ctx;

        MpvNative.mpv_observe_property(ctx, (ulong)ObservedProperty.TimePos, "time-pos", MpvFormat.Double);
        MpvNative.mpv_observe_property(ctx, (ulong)ObservedProperty.Duration, "duration", MpvFormat.Double);
        MpvNative.mpv_observe_property(ctx, (ulong)ObservedProperty.Pause, "pause", MpvFormat.Flag);
        MpvNative.mpv_observe_property(ctx, (ulong)ObservedProperty.PausedForCache, "paused-for-cache", MpvFormat.Flag);
        MpvNative.mpv_observe_property(ctx, (ulong)ObservedProperty.CoreIdle, "core-idle", MpvFormat.Flag);
        MpvNative.mpv_observe_property(ctx, (ulong)ObservedProperty.IdleActive, "idle-active", MpvFormat.Flag);

        _wakeupCallback = OnNativeWakeup;

        _commandThread = new Thread(CommandLoop)
        {
            IsBackground = true,
            Name = "Spindle.Mpv.Command"
        };
        _eventThread = new Thread(EventLoop)
        {
            IsBackground = true,
            Name = "Spindle.Mpv.Event"
        };

        _commandThread.Start();
        _eventThread.Start();

        MpvNative.mpv_set_wakeup_callback(ctx, _wakeupCallback, nint.Zero);
        _wakeupEvent.Set();
    }

    ~MpvPlayerBackend()
    {
        if (!Environment.HasShutdownStarted)
        {
            try
            {
                Shutdown();
            }
            catch
            {
                // Suppress finalizer exceptions
            }
        }
    }

    public void Dispose()
    {
        Shutdown();
        GC.SuppressFinalize(this);
    }

    public void Shutdown()
    {
        lock (_stateLock)
        {
            if (_isClosed) return;
            _isClosed = true;
            _onEvent = null;
        }

        // Complete the command channel and wait for in-flight commands to drain (skip join if already on command thread)
        _commandChannel.Writer.TryComplete();
        var curThreadId = Environment.CurrentManagedThreadId;
        if (_commandThread.IsAlive && curThreadId != _commandThreadId)
        {
            _commandThread.Join();
        }

        // Stop event loop before tearing down the libmpv handle
        Volatile.Write(ref _stopEventLoop, true);
        try
        {
            _wakeupEvent.Set();
        }
        catch (ObjectDisposedException)
        {
        }

        if (_eventThread.IsAlive && curThreadId != _eventThreadId)
        {
            _eventThread.Join();
        }

        nint h;
        lock (_stateLock)
        {
            h = _handle;
            _handle = nint.Zero;
        }

        if (h != nint.Zero)
        {
            MpvNative.mpv_set_wakeup_callback(h, null, nint.Zero);
            MpvNative.mpv_terminate_destroy(h);
        }

        // Keep delegate alive until after mpv_terminate_destroy completes
        GC.KeepAlive(_wakeupCallback);

        try
        {
            _wakeupEvent.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    // MARK: - Playback Commands

    public void Load(string target, long startPositionMs = 0, bool autoPlay = true, ulong token = 0)
    {
        double? seekSec = startPositionMs > 0 ? startPositionMs / 1000.0 : null;

        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            lock (_stateLock)
            {
                _preloadedNextEntryId = 0;
                _preloadedNextToken = 0;
                _activeToken = token;
                _pendingSeekSeconds = seekSec;
                _pendingAutoPlay = autoPlay;
            }

            // When starting at a non-zero offset, load paused and seek precisely on FILE_LOADED
            var startPaused = seekSec.HasValue || !autoPlay;
            SetFlag(h, "pause", startPaused);
            _ = MpvNative.RunCommand(h, "loadfile", target, "replace");

            if (GetInt64(h, "playlist/0/id") is long entryId && entryId > 0)
            {
                lock (_stateLock)
                {
                    _activeEntryId = entryId;
                    _entryTokens.Clear();
                    _entryTokens[entryId] = token;
                }
            }
        });
    }

    /// <summary>
    /// Preloads the next track onto mpv's internal playlist tail for native gapless playback;
    /// pass <see langword="null"/> to clear any preloaded upcoming entry.
    /// </summary>
    public void SetNextTrack(string? target, ulong token = 0)
    {
        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            RemoveUpcomingPlaylistEntries(h);

            if (target is null)
            {
                lock (_stateLock)
                {
                    _preloadedNextEntryId = 0;
                    _preloadedNextToken = 0;
                }
                return;
            }

            var err = MpvNative.RunCommand(h, "loadfile", target, "append");
            if (err >= 0
                && GetInt64(h, "playlist-count") is long count
                && count > 0
                && GetInt64(h, $"playlist/{count - 1}/id") is long entryId)
            {
                lock (_stateLock)
                {
                    _preloadedNextEntryId = entryId;
                    _preloadedNextToken = token;
                    _entryTokens[entryId] = token;
                }
            }
            else
            {
                lock (_stateLock)
                {
                    _preloadedNextEntryId = 0;
                    _preloadedNextToken = 0;
                }
            }
        });
    }

    public void ClearNextTrack() => SetNextTrack(null, 0);

    public void SetPaused(bool paused)
    {
        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            lock (_stateLock)
            {
                _pendingAutoPlay = !paused;
            }
            SetFlag(h, "pause", paused);
        });
    }

    public void Stop()
    {
        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            lock (_stateLock)
            {
                _activeEntryId = 0;
                _preloadedNextEntryId = 0;
                _activeToken = 0;
                _preloadedNextToken = 0;
                _entryTokens.Clear();
                _pendingSeekSeconds = null;
            }
            _ = MpvNative.RunCommand(h, "stop");
        });
    }

    public void Seek(double seconds)
    {
        var safeSec = Math.Max(0.0, double.IsFinite(seconds) ? seconds : 0.0);
        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            var secText = safeSec.ToString("0.000", CultureInfo.InvariantCulture);
            _ = MpvNative.RunCommand(h, "seek", secText, "absolute", "exact");
        });
    }

    public void SetVolume(float volume)
    {
        var clamped = Math.Clamp(float.IsFinite(volume) ? (double)volume : 0.0, 0.0, 1.0) * 100.0;
        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            SetDouble(h, "volume", clamped);
        });
    }

    public void SetSpeed(float rate)
    {
        var safe = float.IsFinite(rate) ? (double)rate : 1.0;
        var clamped = Math.Clamp(safe, 0.25, 4.0);
        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            SetDouble(h, "speed", clamped);
        });
    }

    public int ApplyEqualizer(EqualizerConfig config)
    {
        var filter = MpvAudioFilterBuilder.BuildFilterString(config, includeLimiter: SupportsLavfiLimiter);
        return SetPropertyStringSync("af", filter);
    }

    public void ApplyEqualizerAsync(EqualizerConfig config)
    {
        var filter = MpvAudioFilterBuilder.BuildFilterString(config, includeLimiter: SupportsLavfiLimiter);
        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            _ = SetString(h, "af", filter);
        });
    }

    public void ApplyReplayGain(ReplayGainMode mode, double preampDb = 4.0, int fallbackDb = 0, bool clip = false)
    {
        var preampStr = Math.Abs(preampDb % 1.0) < 1e-9
            ? preampDb.ToString("0", CultureInfo.InvariantCulture)
            : preampDb.ToString("0.0", CultureInfo.InvariantCulture);
        var fallbackStr = fallbackDb.ToString(CultureInfo.InvariantCulture);
        var clipStr = clip ? "yes" : "no";
        var modeStr = mode.MpvOptionValue();

        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            _ = SetString(h, "replaygain", modeStr);
            _ = SetString(h, "replaygain-preamp", preampStr);
            _ = SetString(h, "replaygain-fallback", fallbackStr);
            _ = SetString(h, "replaygain-clip", clipStr);
        });
    }

    // MARK: - Synchronous Property Accessors

    public int SetPropertyStringSync(string name, string value)
    {
        return ExecuteCommandSync(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return (int)MpvError.Uninitialized;
            return SetString(h, name, value);
        }, fallback: (int)MpvError.Uninitialized);
    }

    public string? GetPropertyString(string name)
    {
        return ExecuteCommandSync<string?>(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return null;

            var ptr = MpvNative.mpv_get_property_string(h, name);
            if (ptr == nint.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                MpvNative.mpv_free(ptr);
            }
        }, fallback: null);
    }

    public double? GetPropertyDouble(string name)
    {
        return ExecuteCommandSync<double?>(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return null;

            var err = MpvNative.mpv_get_property(h, name, MpvFormat.Double, out double val);
            return err >= 0 ? val : null;
        }, fallback: null);
    }

    public bool? GetPropertyFlag(string name)
    {
        return ExecuteCommandSync<bool?>(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return null;

            var err = MpvNative.mpv_get_property(h, name, MpvFormat.Flag, out int val);
            return err >= 0 ? val != 0 : null;
        }, fallback: null);
    }

    // MARK: - Command & Event Loops

    private void EnqueueCommand(Action action)
    {
        _commandChannel.Writer.TryWrite(action);
    }

    private T ExecuteCommandSync<T>(Func<T> func, T fallback)
    {
        if (Environment.CurrentManagedThreadId == _commandThreadId)
        {
            return func();
        }

        using var done = new ManualResetEventSlim(false);
        T result = fallback;
        Exception? captured = null;

        var enqueued = _commandChannel.Writer.TryWrite(() =>
        {
            try
            {
                result = func();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                done.Set();
            }
        });

        if (!enqueued)
        {
            return fallback;
        }

        done.Wait();
        if (captured is not null)
        {
            throw captured;
        }
        return result;
    }

    private void CommandLoop()
    {
        _commandThreadId = Environment.CurrentManagedThreadId;
        var reader = _commandChannel.Reader;

        while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (reader.TryRead(out var action))
            {
                try
                {
                    action();
                }
                catch
                {
                    // Isolate unexpected exceptions so the command consumer stays alive
                }
            }
        }
    }

    private void OnNativeWakeup(nint userdata)
    {
        // Native C callback: must return immediately and never throw or call libmpv APIs
        try
        {
            if (!Volatile.Read(ref _stopEventLoop))
            {
                _wakeupEvent.Set();
            }
        }
        catch
        {
        }
    }

    private void EventLoop()
    {
        _eventThreadId = Environment.CurrentManagedThreadId;

        while (!Volatile.Read(ref _stopEventLoop))
        {
            try
            {
                _wakeupEvent.WaitOne();
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (Volatile.Read(ref _stopEventLoop))
            {
                break;
            }

            DrainEvents();
        }
    }

    private unsafe void DrainEvents()
    {
        while (!Volatile.Read(ref _stopEventLoop))
        {
            var h = ActiveHandle();
            if (h == nint.Zero) break;

            var evPtr = MpvNative.mpv_wait_event(h, 0);
            if (evPtr == nint.Zero) break;

            var ev = *(MpvEventNative*)evPtr;
            if (ev.EventId == MpvEventId.None) break;
            if (ev.EventId == MpvEventId.Shutdown) break;

            HandleEvent(ev);
        }
    }

    private unsafe void HandleEvent(MpvEventNative ev)
    {
        switch (ev.EventId)
        {
            case MpvEventId.PropertyChange:
            {
                if (ev.Data == nint.Zero) return;
                var prop = *(MpvEventProperty*)ev.Data;
                var kind = (ObservedProperty)ev.ReplyUserData;

                switch (kind)
                {
                    case ObservedProperty.TimePos:
                        if (prop.Format == MpvFormat.Double && prop.Data != nint.Zero)
                        {
                            var sec = *(double*)prop.Data;
                            if (double.IsFinite(sec) && sec >= 0)
                            {
                                Emit(new MpvEvent.TimePosition(sec));
                            }
                        }
                        break;

                    case ObservedProperty.Duration:
                        if (prop.Format == MpvFormat.Double && prop.Data != nint.Zero)
                        {
                            var sec = *(double*)prop.Data;
                            if (double.IsFinite(sec) && sec > 0)
                            {
                                Emit(new MpvEvent.Duration(sec));
                            }
                        }
                        break;

                    case ObservedProperty.Pause:
                        if (prop.Format == MpvFormat.Flag && prop.Data != nint.Zero)
                        {
                            var flag = *(int*)prop.Data != 0;
                            Emit(new MpvEvent.Paused(flag));
                        }
                        break;

                    case ObservedProperty.PausedForCache:
                        if (prop.Format == MpvFormat.Flag && prop.Data != nint.Zero)
                        {
                            var flag = *(int*)prop.Data != 0;
                            Emit(new MpvEvent.Buffering(flag));
                        }
                        break;

                    case ObservedProperty.CoreIdle:
                        if (prop.Format == MpvFormat.Flag && prop.Data != nint.Zero)
                        {
                            var flag = *(int*)prop.Data != 0;
                            Emit(new MpvEvent.CoreIdle(flag));
                        }
                        break;

                    case ObservedProperty.IdleActive:
                        if (prop.Format == MpvFormat.Flag && prop.Data != nint.Zero)
                        {
                            var flag = *(int*)prop.Data != 0;
                            Emit(new MpvEvent.IdleActive(flag));
                        }
                        break;
                }
                break;
            }

            case MpvEventId.StartFile:
            {
                if (ev.Data == nint.Zero) return;
                var startInfo = *(MpvEventStartFile*)ev.Data;
                var entryId = startInfo.PlaylistEntryId;

                (long From, long To, ulong FromToken, ulong ToToken)? transition = null;
                lock (_stateLock)
                {
                    if (_preloadedNextEntryId > 0 && entryId == _preloadedNextEntryId)
                    {
                        var prev = _activeEntryId;
                        var fromTok = _activeToken;
                        var toTok = _preloadedNextToken;
                        _activeEntryId = entryId;
                        _activeToken = toTok;
                        _preloadedNextEntryId = 0;
                        _preloadedNextToken = 0;
                        _entryTokens[entryId] = toTok;
                        transition = (prev, entryId, fromTok, toTok);
                    }
                    else
                    {
                        if (_activeEntryId == 0)
                        {
                            _activeEntryId = entryId;
                        }
                        if (!_entryTokens.ContainsKey(entryId) && _activeToken != 0)
                        {
                            _entryTokens[entryId] = _activeToken;
                        }
                    }
                }

                if (transition is { } tr)
                {
                    PrunePlayedEntriesAsync();
                    Emit(new MpvEvent.GaplessTransition(tr.From, tr.To, tr.FromToken, tr.ToToken));
                }
                else
                {
                    Emit(new MpvEvent.FileStarted(entryId));
                }
                break;
            }

            case MpvEventId.FileLoaded:
            {
                (double SeekSec, bool AutoPlay)? pending = null;
                lock (_stateLock)
                {
                    if (_pendingSeekSeconds is double sec)
                    {
                        _pendingSeekSeconds = null;
                        pending = (sec, _pendingAutoPlay);
                    }
                }

                if (pending is { } p)
                {
                    EnqueueCommand(() =>
                    {
                        var h = ActiveHandle();
                        if (h == nint.Zero) return;

                        var secText = p.SeekSec.ToString("0.000", CultureInfo.InvariantCulture);
                        _ = MpvNative.RunCommand(h, "seek", secText, "absolute", "exact");
                        SetFlag(h, "pause", !p.AutoPlay);
                    });
                }

                Emit(new MpvEvent.FileLoaded());
                break;
            }

            case MpvEventId.EndFile:
            {
                if (ev.Data == nint.Zero) return;
                var endInfo = *(MpvEventEndFile*)ev.Data;
                var reason = MapEndReason(endInfo.Reason, endInfo.Error);
                var entryId = endInfo.PlaylistEntryId;

                bool shouldEmitEnd;
                ulong endedToken;
                lock (_stateLock)
                {
                    // If a next track is preloaded and this is a natural EOF, wait for START_FILE to emit GaplessTransition
                    if (reason == MpvEndReason.Eof && entryId == _activeEntryId && _preloadedNextEntryId > 0)
                    {
                        shouldEmitEnd = false;
                        endedToken = 0;
                    }
                    else
                    {
                        endedToken = _entryTokens.Remove(entryId, out var tok)
                            ? tok
                            : (entryId == _activeEntryId ? _activeToken : 0);

                        if (entryId == _preloadedNextEntryId && _preloadedNextEntryId > 0)
                        {
                            _preloadedNextEntryId = 0;
                            _preloadedNextToken = 0;
                        }
                        shouldEmitEnd = true;
                    }
                }

                if (shouldEmitEnd)
                {
                    Emit(new MpvEvent.TrackEnded(entryId, endedToken, reason));
                }
                break;
            }
        }
    }

    private void Emit(MpvEvent mpvEvent)
    {
        Action<MpvEvent>? handler;
        lock (_stateLock)
        {
            handler = _onEvent;
        }
        handler?.Invoke(mpvEvent);
    }

    private void PrunePlayedEntriesAsync()
    {
        EnqueueCommand(() =>
        {
            var h = ActiveHandle();
            if (h == nint.Zero) return;

            if (GetInt64(h, "playlist-pos") is not long pos || pos <= 0) return;
            for (long idx = pos - 1; idx >= 0; idx--)
            {
                _ = MpvNative.RunCommand(h, "playlist-remove", idx.ToString(CultureInfo.InvariantCulture));
            }
        });
    }

    private static void RemoveUpcomingPlaylistEntries(nint h)
    {
        if (GetInt64(h, "playlist-count") is not long count || count <= 0) return;
        var pos = GetInt64(h, "playlist-pos") ?? 0;
        var firstUpcoming = Math.Max(0, pos + 1);
        if (firstUpcoming < count)
        {
            for (long idx = count - 1; idx >= firstUpcoming; idx--)
            {
                _ = MpvNative.RunCommand(h, "playlist-remove", idx.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    private nint ActiveHandle()
    {
        lock (_stateLock)
        {
            return _isClosed ? nint.Zero : _handle;
        }
    }

    // MARK: - Low-level libmpv C Helpers

    private static int SetOption(nint h, string name, string value) =>
        MpvNative.mpv_set_option_string(h, name, value);

    private static int SetString(nint h, string name, string value) =>
        MpvNative.mpv_set_property_string(h, name, value);

    private static void SetDouble(nint h, string name, double value)
    {
        var v = value;
        _ = MpvNative.mpv_set_property(h, name, MpvFormat.Double, ref v);
    }

    private static void SetFlag(nint h, string name, bool value)
    {
        var v = value ? 1 : 0;
        _ = MpvNative.mpv_set_property(h, name, MpvFormat.Flag, ref v);
    }

    private static long? GetInt64(nint h, string name)
    {
        var err = MpvNative.mpv_get_property(h, name, MpvFormat.Int64, out long v);
        return err >= 0 ? v : null;
    }

    private static MpvEndReason MapEndReason(MpvEndFileReason reason, int error) => reason switch
    {
        MpvEndFileReason.Eof => MpvEndReason.Eof,
        MpvEndFileReason.Stop => MpvEndReason.Stop,
        MpvEndFileReason.Quit => MpvEndReason.Quit,
        MpvEndFileReason.Error => MpvEndReason.Error(error),
        MpvEndFileReason.Redirect => MpvEndReason.Redirect,
        _ => MpvEndReason.Unknown((int)reason)
    };
}
