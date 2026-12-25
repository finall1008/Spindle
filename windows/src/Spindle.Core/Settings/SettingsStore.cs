using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Spindle.Core.Audio;
using Spindle.Core.Models;

namespace Spindle.Core.Settings;

public enum StreamQuality
{
    Original = 0,
    High = 1,
    Medium = 2,
    Low = 3
}

public static class StreamQualityExtensions
{
    public static string Label(this StreamQuality quality) => quality switch
    {
        StreamQuality.Original => "原始音质",
        StreamQuality.High => "320 kbps",
        StreamQuality.Medium => "192 kbps",
        StreamQuality.Low => "128 kbps",
        _ => "原始音质"
    };

    public static int? Bitrate(this StreamQuality quality) => quality switch
    {
        StreamQuality.Original => null,
        StreamQuality.High => 320_000,
        StreamQuality.Medium => 192_000,
        StreamQuality.Low => 128_000,
        _ => null
    };
}

public enum SyncInterval
{
    Off = 0,
    M15 = 1,
    H1 = 2,
    H6 = 3,
    D1 = 4
}

public static class SyncIntervalExtensions
{
    public static string Label(this SyncInterval interval) => interval switch
    {
        SyncInterval.Off => "关闭",
        SyncInterval.M15 => "每 15 分钟",
        SyncInterval.H1 => "每小时",
        SyncInterval.H6 => "每 6 小时",
        SyncInterval.D1 => "每天",
        _ => "每小时"
    };

    public static TimeSpan Duration(this SyncInterval interval) => interval switch
    {
        SyncInterval.Off => TimeSpan.Zero,
        SyncInterval.M15 => TimeSpan.FromMinutes(15),
        SyncInterval.H1 => TimeSpan.FromHours(1),
        SyncInterval.H6 => TimeSpan.FromHours(6),
        SyncInterval.D1 => TimeSpan.FromDays(1),
        _ => TimeSpan.FromHours(1)
    };
}

public enum AppearanceMode
{
    System = 0,
    Light = 1,
    Dark = 2
}

public static class AppearanceModeExtensions
{
    public static string Label(this AppearanceMode mode) => mode switch
    {
        AppearanceMode.System => "跟随系统",
        AppearanceMode.Light => "浅色",
        AppearanceMode.Dark => "深色",
        _ => "跟随系统"
    };
}

public sealed class PersistedSettings
{
    public ServerSession? Session { get; set; }
    public string DeviceId { get; set; } = Guid.NewGuid().ToString();
    public StreamQuality StreamQuality { get; set; } = StreamQuality.Original;
    public SyncInterval SyncInterval { get; set; } = SyncInterval.H1;
    public int CacheSizeMb { get; set; } = 2048;
    public AppearanceMode AppearanceMode { get; set; } = AppearanceMode.System;
    public bool BlurEnabled { get; set; } = true;
    public bool ReportPlayback { get; set; } = true;
    public List<string> PinnedPlaylists { get; set; } = [];
    public float Volume { get; set; } = 0.85f;
    public float PlaybackRate { get; set; } = 1.0f;
    public EqualizerConfig Equalizer { get; set; } = new();
    public ReplayGainMode ReplayGainMode { get; set; } = ReplayGainMode.Off;
    public int ReplayGainFallbackDb { get; set; }
    public bool DesktopLyricsEnabled { get; set; }
    public bool DesktopLyricsLocked { get; set; }
    public bool DesktopLyricsShowBackground { get; set; }
    public double DesktopLyricsBackgroundOpacity { get; set; } = 0.72;
    public double DesktopLyricsFontSize { get; set; } = 24.0;
    public string DesktopLyricsTextColor { get; set; } = "#FFFFFF";
    public bool DesktopLyricsShowSubtitle { get; set; } = true;
    public int? DesktopLyricsPositionX { get; set; }
    public int? DesktopLyricsPositionY { get; set; }
    public bool CloseToTray { get; set; } = true;
}

public static class SpindleJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static void WriteAtomic<T>(string filePath, T value)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmpPath = filePath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Options);
        File.WriteAllBytes(tmpPath, bytes);
        File.Move(tmpPath, filePath, overwrite: true);
    }
}

public sealed partial class SettingsStore : ObservableObject
{
    private readonly string _filePath;
    private readonly object _persistLock = new();
    private bool _suppressPersist;

    public string AppDataDir { get; }
    public string DeviceId { get; }

    [ObservableProperty] private ServerSession? _session;
    [ObservableProperty] private StreamQuality _streamQuality;
    [ObservableProperty] private SyncInterval _syncInterval;
    [ObservableProperty] private int _cacheSizeMb;
    [ObservableProperty] private AppearanceMode _appearanceMode;
    [ObservableProperty] private bool _blurEnabled;
    [ObservableProperty] private bool _reportPlayback;
    [ObservableProperty] private List<string> _pinnedPlaylists = [];
    [ObservableProperty] private float _volume;
    [ObservableProperty] private float _playbackRate;
    [ObservableProperty] private EqualizerConfig _equalizer = new();
    [ObservableProperty] private ReplayGainMode _replayGainMode;
    [ObservableProperty] private int _replayGainFallbackDb;
    [ObservableProperty] private bool _desktopLyricsEnabled;
    [ObservableProperty] private bool _desktopLyricsLocked;
    [ObservableProperty] private bool _desktopLyricsShowBackground;
    [ObservableProperty] private double _desktopLyricsBackgroundOpacity = 0.72;
    [ObservableProperty] private double _desktopLyricsFontSize = 24.0;
    [ObservableProperty] private string _desktopLyricsTextColor = "#FFFFFF";
    [ObservableProperty] private bool _desktopLyricsShowSubtitle = true;
    [ObservableProperty] private int? _desktopLyricsPositionX;
    [ObservableProperty] private int? _desktopLyricsPositionY;
    [ObservableProperty] private bool _closeToTray;

    public event Action? PinnedPlaylistsChanged;

    public SettingsStore(string? appDataDir = null)
    {
        AppDataDir = appDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Spindle");
        _filePath = Path.Combine(AppDataDir, "settings.json");

        PersistedSettings loaded;
        try
        {
            if (File.Exists(_filePath))
            {
                var bytes = File.ReadAllBytes(_filePath);
                loaded = JsonSerializer.Deserialize<PersistedSettings>(bytes, SpindleJson.Options) ?? new PersistedSettings();
            }
            else
            {
                loaded = new PersistedSettings();
            }
        }
        catch
        {
            loaded = new PersistedSettings();
        }

        _suppressPersist = true;
        DeviceId = string.IsNullOrWhiteSpace(loaded.DeviceId) ? Guid.NewGuid().ToString() : loaded.DeviceId;
        _session = loaded.Session;
        _streamQuality = loaded.StreamQuality;
        _syncInterval = loaded.SyncInterval;
        _cacheSizeMb = loaded.CacheSizeMb;
        _appearanceMode = loaded.AppearanceMode;
        _blurEnabled = loaded.BlurEnabled;
        _reportPlayback = loaded.ReportPlayback;
        _pinnedPlaylists = loaded.PinnedPlaylists ?? [];
        _volume = Math.Clamp(float.IsFinite(loaded.Volume) ? loaded.Volume : 0.85f, 0f, 1f);
        _playbackRate = Math.Clamp(float.IsFinite(loaded.PlaybackRate) ? loaded.PlaybackRate : 1.0f, 0.25f, 4.0f);
        _equalizer = (loaded.Equalizer ?? new EqualizerConfig()).Normalized();
        _replayGainMode = loaded.ReplayGainMode;
        _replayGainFallbackDb = loaded.ReplayGainFallbackDb;
        _desktopLyricsEnabled = loaded.DesktopLyricsEnabled;
        _desktopLyricsLocked = loaded.DesktopLyricsLocked;
        _desktopLyricsShowBackground = loaded.DesktopLyricsShowBackground;
        _desktopLyricsBackgroundOpacity = Math.Clamp(double.IsFinite(loaded.DesktopLyricsBackgroundOpacity) ? loaded.DesktopLyricsBackgroundOpacity : 0.72, 0.15, 0.95);
        _desktopLyricsFontSize = Math.Clamp(double.IsFinite(loaded.DesktopLyricsFontSize) ? loaded.DesktopLyricsFontSize : 24.0, 14.0, 48.0);
        _desktopLyricsTextColor = string.IsNullOrWhiteSpace(loaded.DesktopLyricsTextColor) ? "#FFFFFF" : loaded.DesktopLyricsTextColor;
        _desktopLyricsShowSubtitle = loaded.DesktopLyricsShowSubtitle;
        _desktopLyricsPositionX = loaded.DesktopLyricsPositionX;
        _desktopLyricsPositionY = loaded.DesktopLyricsPositionY;
        _closeToTray = loaded.CloseToTray;
        _suppressPersist = false;

        Persist();
    }

    public bool IsPinned(string key) => PinnedPlaylists.Contains(key);

    public void TogglePinned(string key)
    {
        var copy = new List<string>(PinnedPlaylists);
        if (!copy.Remove(key))
        {
            copy.Add(key);
        }
        PinnedPlaylists = copy;
        PinnedPlaylistsChanged?.Invoke();
    }

    partial void OnSessionChanged(ServerSession? value) => Persist();
    partial void OnStreamQualityChanged(StreamQuality value) => Persist();
    partial void OnSyncIntervalChanged(SyncInterval value) => Persist();
    partial void OnCacheSizeMbChanged(int value) => Persist();
    partial void OnAppearanceModeChanged(AppearanceMode value) => Persist();
    partial void OnBlurEnabledChanged(bool value) => Persist();
    partial void OnReportPlaybackChanged(bool value) => Persist();
    partial void OnPinnedPlaylistsChanged(List<string> value) => Persist();
    partial void OnVolumeChanged(float value) => Persist();
    partial void OnPlaybackRateChanged(float value) => Persist();
    partial void OnEqualizerChanged(EqualizerConfig value) => Persist();
    partial void OnReplayGainModeChanged(ReplayGainMode value) => Persist();
    partial void OnReplayGainFallbackDbChanged(int value) => Persist();
    partial void OnDesktopLyricsEnabledChanged(bool value) => Persist();
    partial void OnDesktopLyricsLockedChanged(bool value) => Persist();
    partial void OnDesktopLyricsShowBackgroundChanged(bool value) => Persist();
    partial void OnDesktopLyricsBackgroundOpacityChanged(double value) => Persist();
    partial void OnDesktopLyricsFontSizeChanged(double value) => Persist();
    partial void OnDesktopLyricsTextColorChanged(string value) => Persist();
    partial void OnDesktopLyricsShowSubtitleChanged(bool value) => Persist();
    partial void OnDesktopLyricsPositionXChanged(int? value) => Persist();
    partial void OnDesktopLyricsPositionYChanged(int? value) => Persist();
    partial void OnCloseToTrayChanged(bool value) => Persist();

    private void Persist()
    {
        if (_suppressPersist) return;
        var snap = new PersistedSettings
        {
            Session = Session,
            DeviceId = DeviceId,
            StreamQuality = StreamQuality,
            SyncInterval = SyncInterval,
            CacheSizeMb = CacheSizeMb,
            AppearanceMode = AppearanceMode,
            BlurEnabled = BlurEnabled,
            ReportPlayback = ReportPlayback,
            PinnedPlaylists = [.. PinnedPlaylists],
            Volume = Volume,
            PlaybackRate = PlaybackRate,
            Equalizer = Equalizer.Normalized(),
            ReplayGainMode = ReplayGainMode,
            ReplayGainFallbackDb = ReplayGainFallbackDb,
            DesktopLyricsEnabled = DesktopLyricsEnabled,
            DesktopLyricsLocked = DesktopLyricsLocked,
            DesktopLyricsShowBackground = DesktopLyricsShowBackground,
            DesktopLyricsBackgroundOpacity = DesktopLyricsBackgroundOpacity,
            DesktopLyricsFontSize = DesktopLyricsFontSize,
            DesktopLyricsTextColor = DesktopLyricsTextColor,
            DesktopLyricsShowSubtitle = DesktopLyricsShowSubtitle,
            DesktopLyricsPositionX = DesktopLyricsPositionX,
            DesktopLyricsPositionY = DesktopLyricsPositionY,
            CloseToTray = CloseToTray
        };
        lock (_persistLock)
        {
            try
            {
                SpindleJson.WriteAtomic(_filePath, snap);
            }
            catch
            {
                // Ignore transient IO failures
            }
        }
    }
}
