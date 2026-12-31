using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spindle.Core.Audio;
using Spindle.Core.Cache;
using Spindle.Core.Models;
using Spindle.Core.Settings;

namespace Spindle.App.Views;

public sealed partial class SettingsPage : Page
{
    private sealed record OptionItem<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly OptionItem<SyncInterval>[] SyncIntervalOptions =
        Enum.GetValues<SyncInterval>().Select(v => new OptionItem<SyncInterval>(v, v.Label())).ToArray();

    private static readonly OptionItem<StreamQuality>[] StreamQualityOptions =
        Enum.GetValues<StreamQuality>().Select(v => new OptionItem<StreamQuality>(v, v.Label())).ToArray();

    private static readonly OptionItem<ReplayGainMode>[] ReplayGainModeOptions =
        Enum.GetValues<ReplayGainMode>().Select(v => new OptionItem<ReplayGainMode>(v, v.Label())).ToArray();

    private static readonly OptionItem<int>[] ReplayGainFallbackOptions =
        new[] { -12, -9, -6, -3, 0 }.Select(db => new OptionItem<int>(db, $"{db} dB")).ToArray();

    private static readonly OptionItem<AppearanceMode>[] AppearanceModeOptions =
        Enum.GetValues<AppearanceMode>().Select(v => new OptionItem<AppearanceMode>(v, v.Label())).ToArray();

    private static readonly OptionItem<int>[] CacheSizeOptions =
    [
        new(0, "关闭"),
        new(512, "512 MB"),
        new(1024, "1 GB"),
        new(2048, "2 GB"),
        new(5120, "5 GB"),
        new(10240, "10 GB")
    ];

    private static readonly OptionItem<string>[] LyricsColorOptions =
    [
        new("#FFFFFF", "纯白"),
        new("#FDE68A", "暖金"),
        new("#7DD3FC", "冰蓝"),
        new("#C4B5FD", "淡紫"),
        new("#86EFAC", "薄荷绿")
    ];

    private bool _subscribed;
    private bool _suppressEvents;

    public SettingsPage()
    {
        _suppressEvents = true;
        InitializeComponent();

        SyncIntervalCombo.ItemsSource = SyncIntervalOptions;
        StreamQualityCombo.ItemsSource = StreamQualityOptions;
        ReplayGainModeCombo.ItemsSource = ReplayGainModeOptions;
        ReplayGainFallbackCombo.ItemsSource = ReplayGainFallbackOptions;
        AppearanceModeCombo.ItemsSource = AppearanceModeOptions;
        CacheSizeCombo.ItemsSource = CacheSizeOptions;
        DesktopLyricsColorCombo.ItemsSource = LyricsColorOptions;
        _suppressEvents = false;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Settings.PropertyChanged += OnSettingsPropertyChanged;
            app.Cache.StateChanged += RefreshStorageSection;
            app.Library.SyncStateChanged += RefreshAccountSection;
            app.Library.LibraryChanged += RefreshAccountSection;
            app.SessionChanged += RefreshAccountSection;
        }
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Settings.PropertyChanged -= OnSettingsPropertyChanged;
            app.Cache.StateChanged -= RefreshStorageSection;
            app.Library.SyncStateChanged -= RefreshAccountSection;
            app.Library.LibraryChanged -= RefreshAccountSection;
            app.SessionChanged -= RefreshAccountSection;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshAll();
    }

    private void RefreshAll()
    {
        RefreshAccountSection();
        RefreshPlaybackAndAppearanceSection();
        RefreshEqualizerSummary();
        RefreshStorageSection();
    }

    private void RefreshAccountSection()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var session = app.Settings.Session;
        if (session is not null)
        {
            var serverDisplay = string.IsNullOrWhiteSpace(session.ServerName) ? session.BaseUrl : session.ServerName;
            ServerExpander.Header = serverDisplay;
            ServerExpander.Description = $"{session.UserName} · {session.BaseUrl}";
            LogoutButton.Visibility = Visibility.Visible;

            ServerNameCard.Visibility = Visibility.Visible;
            ServerUrlCard.Visibility = Visibility.Visible;
            ServerUserCard.Visibility = Visibility.Visible;
            LibrarySyncCard.Visibility = Visibility.Visible;

            ServerNameValue.Text = serverDisplay;
            ServerUrlValue.Text = session.BaseUrl;
            ServerUserValue.Text = session.UserName;

            var sync = app.Library.SyncState;
            var isRunning = sync.Kind == SyncStatusKind.Running;
            IncrementalSyncButton.IsEnabled = !isRunning;
            FullSyncButton.IsEnabled = !isRunning;

            LibrarySyncCard.Description = sync.Kind switch
            {
                SyncStatusKind.Running => string.IsNullOrEmpty(sync.Message) ? "正在同步…" : sync.Message,
                SyncStatusKind.Failed => $"上次同步失败：{sync.Message}",
                _ => $"已索引 {app.Library.Snapshot.Tracks.Count} 首歌曲 · {app.Library.Snapshot.Albums.Count} 张专辑"
            };
        }
        else
        {
            ServerExpander.Header = "尚未登录 Emby 服务器";
            ServerExpander.Description = "请先连接到你的 Emby 服务器";
            LogoutButton.Visibility = Visibility.Collapsed;

            ServerNameCard.Visibility = Visibility.Collapsed;
            ServerUrlCard.Visibility = Visibility.Collapsed;
            ServerUserCard.Visibility = Visibility.Collapsed;
            LibrarySyncCard.Visibility = Visibility.Collapsed;
        }

        _suppressEvents = true;
        try
        {
            SelectOption(SyncIntervalCombo, SyncIntervalOptions, app.Settings.SyncInterval);
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void RefreshPlaybackAndAppearanceSection()
    {
        var app = AppModel.Current;
        if (app is null) return;

        _suppressEvents = true;
        try
        {
            SelectOption(StreamQualityCombo, StreamQualityOptions, app.Settings.StreamQuality);
            SelectOption(ReplayGainModeCombo, ReplayGainModeOptions, app.Settings.ReplayGainMode);
            SelectOption(ReplayGainFallbackCombo, ReplayGainFallbackOptions, app.Settings.ReplayGainFallbackDb);
            ReplayGainFallbackCard.Visibility = app.Settings.ReplayGainMode != ReplayGainMode.Off
                ? Visibility.Visible
                : Visibility.Collapsed;

            ReportPlaybackToggle.IsOn = app.Settings.ReportPlayback;
            SelectOption(AppearanceModeCombo, AppearanceModeOptions, app.Settings.AppearanceMode);
            BlurEnabledToggle.IsOn = app.Settings.BlurEnabled;
            DesktopLyricsToggle.IsOn = app.Settings.DesktopLyricsEnabled;
            DesktopLyricsShowBgToggle.IsOn = app.Settings.DesktopLyricsShowBackground;
            var pct = Math.Round(app.Settings.DesktopLyricsBackgroundOpacity * 100);
            DesktopLyricsBgOpacitySlider.Value = pct;
            DesktopLyricsBgOpacityText.Text = $"{(int)pct}%";
            DesktopLyricsBgOpacityCard.Visibility = app.Settings.DesktopLyricsShowBackground
                ? Visibility.Visible
                : Visibility.Collapsed;
            var fsize = Math.Round(app.Settings.DesktopLyricsFontSize);
            DesktopLyricsFontSizeSlider.Value = fsize;
            DesktopLyricsFontSizeText.Text = $"{(int)fsize} px";
            SelectOption(DesktopLyricsColorCombo, LyricsColorOptions, app.Settings.DesktopLyricsTextColor);
            DesktopLyricsSubtitleToggle.IsOn = app.Settings.DesktopLyricsShowSubtitle;
            DesktopLyricsLockedToggle.IsOn = app.Settings.DesktopLyricsLocked;
            CloseToTrayToggle.IsOn = app.Settings.CloseToTray;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void RefreshEqualizerSummary()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var eq = app.Settings.Equalizer;
        EqualizerSummaryText.Text = eq.Summary;
    }

    private void RefreshStorageSection()
    {
        var app = AppModel.Current;
        if (app is null) return;

        _suppressEvents = true;
        try
        {
            SelectOption(CacheSizeCombo, CacheSizeOptions, app.Settings.CacheSizeMb);
        }
        finally
        {
            _suppressEvents = false;
        }

        StreamCacheCard.Description = $"当前流缓存占用：{Formatters.Bytes(app.Cache.StreamCacheBytes)}";

        int running = 0, queued = 0, failed = 0;
        foreach (var status in app.Cache.DownloadStates.Values)
        {
            switch (status.Kind)
            {
                case DownloadStatusKind.Running: running++; break;
                case DownloadStatusKind.Queued: queued++; break;
                case DownloadStatusKind.Failed: failed++; break;
            }
        }

        DownloadsCard.Description =
            $"已下载 {app.Cache.DownloadedIds.Count} 首（{Formatters.Bytes(app.Cache.DownloadBytes)}） · 进行中 {running} · 排队中 {queued} · 失败 {failed}";

        ClearDownloadsButton.IsEnabled =
            app.Cache.DownloadedIds.Count > 0 || app.Cache.DownloadStates.Count > 0;
    }

    private static void SelectOption<T>(ComboBox combo, OptionItem<T>[] options, T value)
    {
        var match = Array.Find(options, o => EqualityComparer<T>.Default.Equals(o.Value, value)) ?? options[0];
        if (!ReferenceEquals(combo.SelectedItem, match))
        {
            combo.SelectedItem = match;
        }
    }

    // MARK: - Account & Sync Handlers

    private async void OnIncrementalSyncClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { } app)
        {
            _ = await app.Library.SyncAsync(full: false);
        }
    }

    private async void OnFullSyncClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { } app)
        {
            _ = await app.Library.SyncAsync(full: true);
        }
    }

    private async void OnLogoutClick(object sender, RoutedEventArgs e)
    {
        var app = AppModel.Current;
        if (app is null || XamlRoot is null) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = AppModel.Current?.RequestedTheme ?? ElementTheme.Default,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            Title = "确认退出登录？",
            Content = "退出后将清除本地音乐库索引、播放队列与离线下载。",
            PrimaryButtonText = "退出登录",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            app.Logout();
        }
    }

    private void OnSyncIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        if (SyncIntervalCombo.SelectedItem is OptionItem<SyncInterval> opt)
        {
            app.Settings.SyncInterval = opt.Value;
            app.SyncScheduler.SchedulePeriodic();
        }
    }

    // MARK: - Playback & Appearance Handlers

    private void OnStreamQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        if (StreamQualityCombo.SelectedItem is OptionItem<StreamQuality> opt)
        {
            app.Settings.StreamQuality = opt.Value;
        }
    }

    private void OnReplayGainModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        if (ReplayGainModeCombo.SelectedItem is OptionItem<ReplayGainMode> opt)
        {
            app.Settings.ReplayGainMode = opt.Value;
            app.Player.ApplyReplayGain();
            ReplayGainFallbackCard.Visibility = opt.Value != ReplayGainMode.Off
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void OnReplayGainFallbackChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        if (ReplayGainFallbackCombo.SelectedItem is OptionItem<int> opt)
        {
            app.Settings.ReplayGainFallbackDb = opt.Value;
            app.Player.ApplyReplayGain();
        }
    }

    private void OnReportPlaybackToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        app.Settings.ReportPlayback = ReportPlaybackToggle.IsOn;
    }

    private void OnAppearanceModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        if (AppearanceModeCombo.SelectedItem is OptionItem<AppearanceMode> opt)
        {
            app.Settings.AppearanceMode = opt.Value;
        }
    }

    private void OnBlurEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        app.Settings.BlurEnabled = BlurEnabledToggle.IsOn;
    }

    private void OnDesktopLyricsToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        app.Settings.DesktopLyricsEnabled = DesktopLyricsToggle.IsOn;
    }

    private void OnDesktopLyricsShowBgToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        app.Settings.DesktopLyricsShowBackground = DesktopLyricsShowBgToggle.IsOn;
        DesktopLyricsBgOpacityCard.Visibility = DesktopLyricsShowBgToggle.IsOn
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnDesktopLyricsBgOpacityChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || !IsLoaded || DesktopLyricsBgOpacityText is null || AppModel.Current is not { } app) return;
        DesktopLyricsBgOpacityText.Text = $"{(int)Math.Round(e.NewValue)}%";
        app.Settings.DesktopLyricsBackgroundOpacity = Math.Clamp(e.NewValue / 100.0, 0.15, 0.95);
    }

    private void OnDesktopLyricsFontSizeChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents || !IsLoaded || DesktopLyricsFontSizeText is null || AppModel.Current is not { } app) return;
        DesktopLyricsFontSizeText.Text = $"{(int)Math.Round(e.NewValue)} px";
        app.Settings.DesktopLyricsFontSize = Math.Clamp(e.NewValue, 16.0, 44.0);
    }

    private void OnDesktopLyricsColorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        if (DesktopLyricsColorCombo.SelectedItem is OptionItem<string> opt)
        {
            app.Settings.DesktopLyricsTextColor = opt.Value;
        }
    }

    private void OnDesktopLyricsSubtitleToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        app.Settings.DesktopLyricsShowSubtitle = DesktopLyricsSubtitleToggle.IsOn;
    }

    private void OnDesktopLyricsLockedToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        app.Settings.DesktopLyricsLocked = DesktopLyricsLockedToggle.IsOn;
    }

    private void OnSnapLyricsToTaskbarClick(object sender, RoutedEventArgs e) =>
        AppModel.Current?.RequestSnapDesktopLyricsToTaskbar();

    private void OnResetLyricsPositionClick(object sender, RoutedEventArgs e) =>
        AppModel.Current?.RequestResetDesktopLyricsPosition();

    private void OnCloseToTrayToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        app.Settings.CloseToTray = CloseToTrayToggle.IsOn;
    }

    // MARK: - Storage & Cache Handlers

    private void OnCacheSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || AppModel.Current is not { } app) return;
        if (CacheSizeCombo.SelectedItem is OptionItem<int> opt)
        {
            app.Settings.CacheSizeMb = opt.Value;
            app.Cache.TrimStreamCacheNow();
        }
    }

    private void OnClearStreamCacheClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is not { } app) return;
        app.Cache.ClearStreamCache();
        app.Library.Toast("已清理音频流缓存");
    }

    private void OnClearArtworkCacheClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is not { } app) return;
        app.Artwork.ClearCache();
        app.Library.Toast("已清理封面缓存");
    }

    private void OnClearDownloadsClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is not { } app) return;
        app.Cache.ClearAllDownloads();
        app.Library.Toast("已清空全部离线下载");
    }
}
