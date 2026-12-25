using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Spindle.Core.Audio;
using Spindle.Core.Network;
using Windows.Media;
using Windows.Storage.Streams;
using WinRT;
using WinRT.Interop;

namespace Spindle.App.Services;

/// <summary>
/// Bridges <see cref="AudioPlayerEngine"/> and <see cref="WinArtworkLoader"/> to Windows
/// System Media Transport Controls (SMTC) for a WinUI 3 desktop window.
/// </summary>
public sealed class SmtcService : IDisposable
{
    private const string SmtcRuntimeClassName = "Windows.Media.SystemMediaTransportControls";

    private static readonly Guid IidSystemMediaTransportControlsInterop =
        new("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a");

    private static readonly Guid IidSystemMediaTransportControls =
        new("99fa3ff4-1742-42a6-902e-087d41f965ec");

    private static readonly TimeSpan TimelineThrottleInterval = TimeSpan.FromSeconds(5);

    private readonly AudioPlayerEngine _player;
    private readonly WinArtworkLoader _artwork;
    private readonly EmbyClient _client;
    private readonly DispatcherQueue _dispatcher;
    private readonly SystemMediaTransportControls? _smtc;

    private CancellationTokenSource? _artworkCts;
    private InMemoryRandomAccessStream? _thumbnailStream;
    private long _artworkVersion;
    private long _lastTimelineUpdateTicks;
    private long _lastTimelinePositionMs = -1;
    private bool _disposed;

    public bool IsAvailable => _smtc is not null;

    public SmtcService(Window window, AppModel model)
        : this(WindowNative.GetWindowHandle(window), model)
    {
    }

    public SmtcService(nint hwnd, AppModel model)
        : this(hwnd, model.Player, model.Artwork, model.Client, model.Dispatcher)
    {
    }

    public SmtcService(
        nint hwnd,
        AudioPlayerEngine player,
        WinArtworkLoader artwork,
        EmbyClient client,
        DispatcherQueue dispatcher)
    {
        _player = player;
        _artwork = artwork;
        _client = client;
        _dispatcher = dispatcher;

        _smtc = TryGetForWindow(hwnd);
        if (_smtc is null)
            return;

        try
        {
            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.IsStopEnabled = true;

            _smtc.ButtonPressed += OnButtonPressed;
            _smtc.PlaybackPositionChangeRequested += OnPlaybackPositionChangeRequested;
        }
        catch
        {
            _smtc = null;
            return;
        }

        _player.TrackChanged += OnTrackChanged;
        _player.StateChanged += OnStateChanged;
        _player.PositionChanged += OnPositionChanged;

        SyncTrack();
        SyncPlaybackStatus();
        SyncTimeline(force: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _player.TrackChanged -= OnTrackChanged;
        _player.StateChanged -= OnStateChanged;
        _player.PositionChanged -= OnPositionChanged;

        CancelArtworkLoad();

        if (_smtc is not null)
        {
            try
            {
                _smtc.ButtonPressed -= OnButtonPressed;
                _smtc.PlaybackPositionChangeRequested -= OnPlaybackPositionChangeRequested;
                _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
                _smtc.IsEnabled = false;
            }
            catch
            {
                // Ignore shutdown COM errors if HWND was already destroyed
            }
        }

        ReplaceThumbnailStream(null);
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        if (_disposed) return;

        var button = args.Button;
        RunOnUi(() =>
        {
            if (_disposed) return;

            switch (button)
            {
                case SystemMediaTransportControlsButton.Play:
                    _player.Resume();
                    break;
                case SystemMediaTransportControlsButton.Pause:
                    _player.Pause();
                    break;
                case SystemMediaTransportControlsButton.Next:
                    _player.NextTrack();
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    _player.PreviousTrack();
                    break;
                case SystemMediaTransportControlsButton.Stop:
                    _player.Pause();
                    _player.Seek(0);
                    break;
            }
        });
    }

    private void OnPlaybackPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        if (_disposed) return;

        var requestedMs = Math.Max(0L, (long)args.RequestedPlaybackPosition.TotalMilliseconds);
        RunOnUi(() =>
        {
            if (_disposed) return;
            _player.Seek(requestedMs);
            SyncTimeline(force: true);
        });
    }

    private void OnTrackChanged()
    {
        if (_disposed) return;
        SyncTrack();
        SyncPlaybackStatus();
        SyncTimeline(force: true);
    }

    private void OnStateChanged()
    {
        if (_disposed) return;
        SyncPlaybackStatus();
        SyncTimeline(force: true);
    }

    private void OnPositionChanged()
    {
        if (_disposed) return;
        SyncTimeline(force: false);
    }

    private void SyncTrack()
    {
        if (_smtc is null || _disposed) return;

        CancelArtworkLoad();
        var version = Interlocked.Increment(ref _artworkVersion);
        var track = _player.CurrentTrack;

        try
        {
            var updater = _smtc.DisplayUpdater;
            if (track is null)
            {
                updater.ClearAll();
                updater.Update();
                ReplaceThumbnailStream(null);
                return;
            }

            updater.Type = MediaPlaybackType.Music;
            var music = updater.MusicProperties;
            music.Title = track.Name ?? string.Empty;
            music.Artist = track.ArtistText ?? string.Empty;
            music.AlbumTitle = track.Album ?? string.Empty;
            music.AlbumArtist = track.AlbumArtist ?? string.Empty;
            if (track.TrackNumber is > 0)
            {
                music.TrackNumber = (uint)track.TrackNumber.Value;
            }

            // Clear stale artwork immediately so old cover doesn't linger while loading
            updater.Thumbnail = null;
            updater.Update();
            ReplaceThumbnailStream(null);

            var artUrl = _client.ImageUrl(track.EffectiveArtItemId, track.EffectiveArtTag, size: 512);
            if (artUrl is not null)
            {
                var cts = new CancellationTokenSource();
                _artworkCts = cts;
                _ = LoadArtworkThumbnailAsync(artUrl, version, cts.Token);
            }
        }
        catch
        {
            // Ignore transient SMTC COM failures
        }
    }

    private async Task LoadArtworkThumbnailAsync(Uri artUrl, long version, CancellationToken ct)
    {
        try
        {
            var bytes = await _artwork.GetBytesAsync(artUrl, ct).ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0 || ct.IsCancellationRequested || _disposed)
                return;

            var stream = new InMemoryRandomAccessStream();
            try
            {
                await stream.WriteAsync(bytes.AsBuffer()).AsTask(ct).ConfigureAwait(false);
                stream.Seek(0);
            }
            catch
            {
                stream.Dispose();
                return;
            }

            RunOnUi(() =>
            {
                if (_disposed || _smtc is null || ct.IsCancellationRequested ||
                    Volatile.Read(ref _artworkVersion) != version)
                {
                    stream.Dispose();
                    return;
                }

                try
                {
                    var updater = _smtc.DisplayUpdater;
                    updater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
                    updater.Update();
                    ReplaceThumbnailStream(stream);
                }
                catch
                {
                    stream.Dispose();
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Ignore artwork decoding/network errors
        }
    }

    private void SyncPlaybackStatus()
    {
        if (_smtc is null || _disposed) return;

        try
        {
            if (_player.CurrentTrack is null)
            {
                _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            }
            else
            {
                _smtc.PlaybackStatus = _player.IsPlaying
                    ? MediaPlaybackStatus.Playing
                    : MediaPlaybackStatus.Paused;
            }

            if (double.IsFinite(_player.PlaybackRate) && _player.PlaybackRate > 0)
            {
                _smtc.PlaybackRate = _player.PlaybackRate;
            }

            _smtc.ShuffleEnabled = _player.Queue.ShuffleEnabled;
        }
        catch
        {
            // Ignore transient SMTC COM failures
        }
    }

    private void SyncTimeline(bool force)
    {
        if (_smtc is null || _disposed) return;

        var nowTicks = Stopwatch.GetTimestamp();
        var currentPosMs = Math.Max(0L, _player.PositionMs);

        if (!force && _lastTimelineUpdateTicks != 0)
        {
            var elapsed = Stopwatch.GetElapsedTime(_lastTimelineUpdateTicks, nowTicks);
            var expectedDeltaMs = _player.IsPlaying
                ? elapsed.TotalMilliseconds * Math.Max(0.25, _player.PlaybackRate)
                : 0.0;
            var actualDeltaMs = Math.Abs(currentPosMs - (_lastTimelinePositionMs + expectedDeltaMs));

            if (elapsed < TimelineThrottleInterval && actualDeltaMs < 2000.0)
                return;
        }

        try
        {
            var durationMs = Math.Max(0L, _player.DurationMs);
            var clampedPosMs = durationMs > 0
                ? Math.Clamp(currentPosMs, 0L, durationMs)
                : 0L;

            var timeline = new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = TimeSpan.FromMilliseconds(clampedPosMs),
                MaxSeekTime = TimeSpan.FromMilliseconds(durationMs),
                EndTime = TimeSpan.FromMilliseconds(durationMs)
            };

            _smtc.UpdateTimelineProperties(timeline);
            _lastTimelineUpdateTicks = nowTicks;
            _lastTimelinePositionMs = clampedPosMs;
        }
        catch
        {
            // Ignore transient SMTC COM failures
        }
    }

    private void CancelArtworkLoad()
    {
        var cts = Interlocked.Exchange(ref _artworkCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
                cts.Dispose();
            }
            catch
            {
            }
        }
    }

    private void ReplaceThumbnailStream(InMemoryRandomAccessStream? next)
    {
        var previous = Interlocked.Exchange(ref _thumbnailStream, next);
        if (previous is not null && !ReferenceEquals(previous, next))
        {
            try { previous.Dispose(); } catch { }
        }
    }

    private void RunOnUi(Action action)
    {
        if (_dispatcher.HasThreadAccess)
        {
            action();
        }
        else
        {
            _dispatcher.TryEnqueue(() => action());
        }
    }

    private static unsafe SystemMediaTransportControls? TryGetForWindow(nint hwnd)
    {
        if (hwnd == 0)
            return null;

        nint hstring = 0;
        nint factoryPtr = 0;
        nint smtcPtr = 0;

        try
        {
            int hr = WindowsCreateString(SmtcRuntimeClassName, (uint)SmtcRuntimeClassName.Length, out hstring);
            if (hr < 0 || hstring == 0)
                return null;

            hr = RoGetActivationFactory(hstring, in IidSystemMediaTransportControlsInterop, out factoryPtr);
            if (hr < 0 || factoryPtr == 0)
                return null;

            // ISystemMediaTransportControlsInterop inherits from IInspectable (slots 0..5).
            // Slot 6: HRESULT GetForWindow(HWND appWindow, REFIID riid, void** mediaTransportControl)
            var vtable = *(nint**)factoryPtr;
            var getForWindow = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)vtable[6];
            var smtcIid = IidSystemMediaTransportControls;

            hr = getForWindow(factoryPtr, hwnd, &smtcIid, &smtcPtr);
            if (hr < 0 || smtcPtr == 0)
                return null;

            return MarshalInterface<SystemMediaTransportControls>.FromAbi(smtcPtr);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (smtcPtr != 0)
                Marshal.Release(smtcPtr);
            if (factoryPtr != 0)
                Marshal.Release(factoryPtr);
            if (hstring != 0)
                WindowsDeleteString(hstring);
        }
    }

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
        uint length,
        out nint hstring);

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("api-ms-win-core-winrt-l1-1-0.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int RoGetActivationFactory(
        nint activatableClassId,
        in Guid iid,
        out nint factory);
}
