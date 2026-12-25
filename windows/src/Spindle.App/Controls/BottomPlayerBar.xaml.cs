using System.ComponentModel;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Spindle.Core.Audio;
using Spindle.Core.Models;
using Spindle.Core.Settings;
using Windows.UI;

namespace Spindle.App.Controls;

internal static class PlaybackOptionsMenuHelper
{
    private static readonly float[] PlaybackRates = [0.75f, 1.0f, 1.25f, 1.5f, 2.0f];
    private static readonly int[] SleepMinutes = [15, 30, 45, 60, 90];

    public static bool IsCustomActive(AppModel app) =>
        app.Player.SleepRemainingMinutes is not null
        || Math.Abs(app.Player.PlaybackRate - 1.0f) > 0.01f
        || app.Settings.Equalizer.Enabled;

    public static string IconGlyph(AppModel app) =>
        app.Player.SleepRemainingMinutes is not null ? "\uE708" : "\uEC4A";

    public static void PopulateSpeedAndTimerFlyout(MenuFlyout flyout, AppModel app)
    {
        flyout.Items.Clear();

        // 音效 / Equalizer
        var eqItem = new MenuFlyoutItem
        {
            Text = $"均衡器（{app.Settings.Equalizer.Summary}）…",
            Icon = new FontIcon { Glyph = "\uE9E9" }
        };
        eqItem.Click += (_, _) => app.RequestEqualizer();
        flyout.Items.Add(eqItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 播放倍速
        flyout.Items.Add(new MenuFlyoutItem { Text = "播放倍速", IsEnabled = false });
        var currentRate = app.Player.PlaybackRate;
        foreach (var rate in PlaybackRates)
        {
            var r = rate;
            var label = string.Create(CultureInfo.InvariantCulture, $"{r:0.##}x");
            var rateItem = new ToggleMenuFlyoutItem
            {
                Text = label,
                IsChecked = Math.Abs(currentRate - r) < 0.01f
            };
            rateItem.Click += (_, _) => app.Player.PlaybackRate = r;
            flyout.Items.Add(rateItem);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 定时停止
        flyout.Items.Add(new MenuFlyoutItem { Text = "定时停止", IsEnabled = false });
        var remaining = app.Player.SleepRemainingMinutes;
        if (remaining is { } minsLeft)
        {
            var cancelItem = new MenuFlyoutItem
            {
                Text = $"取消定时（剩 {minsLeft} 分钟）",
                Icon = new FontIcon { Glyph = "\uE711" }
            };
            cancelItem.Click += (_, _) =>
            {
                app.Player.SetSleepTimer(null);
                app.Library.Toast("已取消定时停止");
            };
            flyout.Items.Add(cancelItem);
        }
        else
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "关闭定时",
                IsEnabled = false
            });
        }

        foreach (var mins in SleepMinutes)
        {
            var m = mins;
            var sleepItem = new MenuFlyoutItem
            {
                Text = $"{m} 分钟后停止",
                Icon = new FontIcon { Glyph = "\uE823" }
            };
            sleepItem.Click += (_, _) =>
            {
                app.Player.SetSleepTimer(m);
                app.Library.Toast($"将在 {m} 分钟后停止播放");
            };
            flyout.Items.Add(sleepItem);
        }
    }
}

public sealed partial class BottomPlayerBar : UserControl
{
    private const double CompactWidthThreshold = 780.0;
    private static readonly SolidColorBrush HeartPinkBrush = new(Color.FromArgb(255, 236, 72, 153));
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);

    private bool _subscribed;
    private bool _isScrubbing;
    private double _scrubPositionMs;
    private bool _syncingVolume;
    private float _volumeBeforeMute = 0.85f;
    private bool _trackCardHovered;

    public BottomPlayerBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => RefreshAll();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Player.StateChanged += RefreshPlaybackState;
            app.Player.TrackChanged += RefreshTrackInfo;
            app.Player.PositionChanged += RefreshPosition;
            app.Player.QueueChanged += RefreshPlaybackState;
            app.Library.LibraryChanged += RefreshTrackInfo;
            app.PropertyChanged += OnAppPropertyChanged;
            app.Settings.PropertyChanged += OnSettingsPropertyChanged;
        }

        ApplyResponsiveLayout(ActualWidth > 0 ? ActualWidth : 1000);
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Player.StateChanged -= RefreshPlaybackState;
            app.Player.TrackChanged -= RefreshTrackInfo;
            app.Player.PositionChanged -= RefreshPosition;
            app.Player.QueueChanged -= RefreshPlaybackState;
            app.Library.LibraryChanged -= RefreshTrackInfo;
            app.PropertyChanged -= OnAppPropertyChanged;
            app.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        }
    }

    private void OnAppPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.InspectorVisible) or nameof(AppModel.InspectorTab))
        {
            RefreshInspectorButtons();
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsStore.Equalizer))
        {
            RefreshSpeedTimerButton();
        }
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(e.NewSize.Width);
    }

    private void ApplyResponsiveLayout(double width)
    {
        var compact = width > 0 && width < CompactWidthThreshold;

        OuterContainer.Padding = compact ? new Thickness(8, 4, 8, 8) : new Thickness(12, 4, 12, 10);
        FloatingBarBorder.Padding = compact ? new Thickness(8, 6, 8, 6) : new Thickness(10, 7, 12, 7);
        BarGrid.ColumnSpacing = compact ? 8 : 12;

        LeftClusterPanel.ColumnSpacing = compact ? 6 : 9;
        TrackArtwork.Size = compact ? 32 : 38;
        TrackArtwork.CornerRadiusValue = compact ? 7 : 8;
        TrackInfoStack.MaxWidth = compact ? 124 : 184;
        TrackTitleText.FontSize = compact ? 12 : 13;
        TrackSubtitleText.FontSize = compact ? 10.5 : 11;

        TransportButtonsPanel.Spacing = compact ? 6 : 10;
        ElapsedTimeText.MinWidth = compact ? 30 : 34;
        DurationTimeText.MinWidth = compact ? 30 : 34;

        WideVolumePanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactVolumeButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshAll()
    {
        RefreshTrackInfo();
        RefreshPlaybackState();
        RefreshPosition();
        RefreshInspectorButtons();
        if (_trackCardHovered && AppModel.Current?.Player.CurrentTrack is not null)
        {
            TrackCard.Background = GetResourceBrush("SubtleFillColorSecondaryBrush");
        }
    }

    private void RefreshTrackInfo()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var track = app.Player.CurrentTrack;
        if (track is not null)
        {
            TrackArtwork.ItemId = track.EffectiveArtItemId;
            TrackArtwork.ImageTag = track.EffectiveArtTag;

            TrackTitleText.Text = track.Name;
            TrackTitleText.Foreground = GetResourceBrush("TextFillColorPrimaryBrush");

            TrackSubtitleText.Text = string.IsNullOrEmpty(track.ArtistText) ? track.Album : track.ArtistText;
            TrackSubtitleText.Foreground = GetResourceBrush("TextFillColorSecondaryBrush");

            FavoriteButton.Visibility = Visibility.Visible;
            FavoriteIcon.Glyph = track.Favorite ? "\uEB52" : "\uEB51";
            FavoriteIcon.Foreground = track.Favorite
                ? HeartPinkBrush
                : GetResourceBrush("TextFillColorSecondaryBrush");
            ToolTipService.SetToolTip(FavoriteButton, track.Favorite ? "取消我喜欢" : "添加到我喜欢");
        }
        else
        {
            TrackArtwork.ItemId = null;
            TrackArtwork.ImageTag = null;

            TrackTitleText.Text = "留声 Spindle";
            TrackTitleText.Foreground = GetResourceBrush("TextFillColorSecondaryBrush");

            TrackSubtitleText.Text = "未在播放";
            TrackSubtitleText.Foreground = GetResourceBrush("TextFillColorTertiaryBrush");

            FavoriteButton.Visibility = Visibility.Collapsed;
            _trackCardHovered = false;
            TrackCard.Background = TransparentBrush;
        }

        var hasTrack = track is not null;
        PreviousButton.IsEnabled = hasTrack;
        PlayPauseButton.IsEnabled = hasTrack;
        NextButton.IsEnabled = hasTrack;
        ScrubBar.IsDisabled = !hasTrack;

        RefreshPosition();
    }

    private void RefreshPlaybackState()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var player = app.Player;
        var accentBrush = GetResourceBrush("AccentTextFillColorPrimaryBrush");
        var secondaryBrush = GetResourceBrush("TextFillColorSecondaryBrush");

        // Buffering vs Play/Pause
        BufferingRing.IsActive = player.IsBuffering;
        BufferingRing.Visibility = player.IsBuffering ? Visibility.Visible : Visibility.Collapsed;
        PlayPauseIcon.Visibility = player.IsBuffering ? Visibility.Collapsed : Visibility.Visible;
        PlayPauseIcon.Glyph = player.IsPlaying ? "\uE769" : "\uE768";
        ToolTipService.SetToolTip(PlayPauseButton, player.IsPlaying ? "暂停" : "播放");

        // Shuffle
        ShuffleIcon.Foreground = player.Queue.ShuffleEnabled ? accentBrush : secondaryBrush;
        ToolTipService.SetToolTip(ShuffleButton, player.Queue.ShuffleEnabled ? "随机播放：开" : "随机播放：关");

        // Repeat
        var repeat = player.Queue.RepeatMode;
        RepeatIcon.Glyph = repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        RepeatIcon.Foreground = repeat == RepeatMode.Off ? secondaryBrush : accentBrush;
        ToolTipService.SetToolTip(RepeatButton, repeat.Label());

        // Speed/EQ/SleepTimer
        RefreshSpeedTimerButton();

        // Volume
        RefreshVolume(player.Volume);

        // Position/duration
        RefreshPosition();
    }

    private void RefreshSpeedTimerButton()
    {
        var app = AppModel.Current;
        if (app is null) return;

        SpeedTimerIcon.Glyph = PlaybackOptionsMenuHelper.IconGlyph(app);
        SpeedTimerIcon.Foreground = PlaybackOptionsMenuHelper.IsCustomActive(app)
            ? GetResourceBrush("AccentTextFillColorPrimaryBrush")
            : GetResourceBrush("TextFillColorSecondaryBrush");
    }

    private void RefreshVolume(float volume)
    {
        var pct = Math.Clamp(Math.Round(volume * 100.0), 0.0, 100.0);
        if (volume > 0.01f)
        {
            _volumeBeforeMute = volume;
        }

        _syncingVolume = true;
        WideVolumeSlider.Value = pct;
        FlyoutVolumeSlider.Value = pct;
        _syncingVolume = false;

        FlyoutVolumePercentText.Text = $"{(int)pct}%";

        var glyph = volume <= 0.001f
            ? "\uE74F"
            : volume < 0.33f
                ? "\uE993"
                : volume < 0.66f
                    ? "\uE994"
                    : "\uE995";

        WideVolumeIcon.Glyph = glyph;
        CompactVolumeIcon.Glyph = glyph;
        FlyoutVolumeIcon.Glyph = glyph;
    }

    private void RefreshPosition()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var durationMs = app.Player.DurationMs;
        var safeDuration = Math.Max((double)durationMs, 1.0);
        var shownMs = _isScrubbing ? _scrubPositionMs : app.Player.PositionMs;

        ElapsedTimeText.Text = Formatters.Duration((long)Math.Max(0, shownMs));
        DurationTimeText.Text = Formatters.Duration(durationMs);

        ScrubBar.Maximum = safeDuration;
        if (!_isScrubbing)
        {
            ScrubBar.Value = Math.Clamp(shownMs, 0.0, safeDuration);
        }
    }

    private void RefreshInspectorButtons()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var accentBrush = GetResourceBrush("AccentTextFillColorPrimaryBrush");
        var secondaryBrush = GetResourceBrush("TextFillColorSecondaryBrush");
        var activeBg = GetResourceBrush("SubtleFillColorSecondaryBrush");

        var lyricsActive = app.InspectorVisible && app.InspectorTab == InspectorTab.Lyrics;
        var queueActive = app.InspectorVisible && app.InspectorTab == InspectorTab.Queue;

        LyricsInspectorIcon.Foreground = lyricsActive ? accentBrush : secondaryBrush;
        LyricsInspectorButton.Background = lyricsActive ? activeBg : TransparentBrush;

        QueueInspectorIcon.Foreground = queueActive ? accentBrush : secondaryBrush;
        QueueInspectorButton.Background = queueActive ? activeBg : TransparentBrush;
    }

    private static Brush GetResourceBrush(string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var val) == true && val is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(Colors.Gray);
    }

    // MARK: - Event Handlers

    private void OnTrackCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (AppModel.Current?.Player.CurrentTrack is null) return;
        _trackCardHovered = true;
        TrackCard.Background = GetResourceBrush("SubtleFillColorSecondaryBrush");
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
    }

    private void OnTrackCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _trackCardHovered = false;
        TrackCard.Background = TransparentBrush;
        ProtectedCursor = null;
    }

    private void OnTrackCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (AppModel.Current is { } app && app.Player.CurrentTrack is not null)
        {
            app.NowPlayingExpanded = true;
        }
    }

    private void OnFavoriteButtonTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { } app && app.Player.CurrentTrack is { } track)
        {
            app.Library.SetFavorite(track.Id, !track.Favorite);
        }
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.ToggleShuffle();

    private void OnPreviousClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.PreviousTrack();

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.TogglePlayPause();

    private void OnNextClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.NextTrack();

    private void OnRepeatClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.CycleRepeatMode();

    private void OnScrubChanged(double value)
    {
        _isScrubbing = true;
        _scrubPositionMs = value;
        ElapsedTimeText.Text = Formatters.Duration((long)Math.Max(0, value));
    }

    private void OnScrubCompleted(double value)
    {
        _isScrubbing = false;
        _scrubPositionMs = value;
        AppModel.Current?.Player.Seek((long)Math.Max(0, value));
    }

    private void OnSpeedTimerFlyoutOpening(object? sender, object e)
    {
        if (AppModel.Current is { } app)
        {
            PlaybackOptionsMenuHelper.PopulateSpeedAndTimerFlyout(SpeedTimerFlyout, app);
        }
    }

    private void OnVolumeSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingVolume || AppModel.Current is null) return;
        AppModel.Current.Player.Volume = (float)(e.NewValue / 100.0);
    }

    private void OnMuteToggleClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is not { } app) return;
        if (app.Player.Volume > 0.001f)
        {
            _volumeBeforeMute = app.Player.Volume;
            app.Player.Volume = 0f;
        }
        else
        {
            app.Player.Volume = _volumeBeforeMute > 0.01f ? _volumeBeforeMute : 0.85f;
        }
    }

    private void OnLyricsInspectorClick(object sender, RoutedEventArgs e) =>
        AppModel.Current?.ToggleInspector(InspectorTab.Lyrics);

    private void OnQueueInspectorClick(object sender, RoutedEventArgs e) =>
        AppModel.Current?.ToggleInspector(InspectorTab.Queue);
}
