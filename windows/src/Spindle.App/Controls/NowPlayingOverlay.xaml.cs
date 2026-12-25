using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Spindle.App.Services;
using Spindle.Core.Audio;
using Spindle.Core.Models;
using Spindle.Core.Settings;
using Windows.UI;

namespace Spindle.App.Controls;

public sealed partial class NowPlayingOverlay : UserControl
{
    private static readonly SolidColorBrush WhiteBrush = new(Colors.White);
    private static readonly SolidColorBrush MutedWhiteBrush = new(Color.FromArgb(115, 255, 255, 255));
    private static readonly SolidColorBrush HeartPinkBrush = new(Color.FromArgb(255, 236, 72, 153));
    private static readonly SolidColorBrush HeartDefaultBrush = new(Color.FromArgb(191, 255, 255, 255));
    private static readonly Duration ScaleAnimationDuration = new(TimeSpan.FromMilliseconds(380));

    private bool _subscribed;
    private bool _isScrubbing;
    private double _scrubPositionMs;
    private InspectorTab _rightMode = InspectorTab.Lyrics;
    private string? _paletteTrackKey;
    private CancellationTokenSource? _paletteCts;
    private bool? _lastAnimatedPlayingState;
    private Storyboard? _scaleStoryboard;

    public NowPlayingOverlay()
    {
        InitializeComponent();
        RightModeSelectorBar.SelectedItem = LyricsModeItem;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Player.StateChanged += RefreshPlaybackState;
            app.Player.TrackChanged += OnTrackChanged;
            app.Player.PositionChanged += RefreshPosition;
            app.Player.QueueChanged += RefreshPlaybackState;
            app.Library.LibraryChanged += RefreshTrackInfo;
            app.PropertyChanged += OnAppPropertyChanged;
            app.Settings.PropertyChanged += OnSettingsPropertyChanged;
        }

        UpdateRightPaneVisibility();
        RefreshAll();
        LoadPaletteForCurrentTrack(force: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelPaletteLoad();
        _scaleStoryboard?.Stop();
        _scaleStoryboard = null;
        MeshBackground.IsAnimating = false;

        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Player.StateChanged -= RefreshPlaybackState;
            app.Player.TrackChanged -= OnTrackChanged;
            app.Player.PositionChanged -= RefreshPosition;
            app.Player.QueueChanged -= RefreshPlaybackState;
            app.Library.LibraryChanged -= RefreshTrackInfo;
            app.PropertyChanged -= OnAppPropertyChanged;
            app.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        }
    }

    private void OnAppPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.NowPlayingExpanded))
        {
            SyncBackgroundState();
            if (AppModel.Current?.NowPlayingExpanded == true)
            {
                RefreshAll();
                LoadPaletteForCurrentTrack(force: false);
                OverlayLyricsPane?.RefreshIfNeeded();
                OverlayQueuePane?.RefreshIfNeeded();
            }
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsStore.BlurEnabled))
        {
            SyncBackgroundState();
        }
        else if (e.PropertyName == nameof(SettingsStore.Equalizer))
        {
            RefreshSpeedTimerButton();
        }
    }

    private void OnTrackChanged()
    {
        if (AppModel.Current?.NowPlayingExpanded != true) return;
        RefreshTrackInfo();
        RefreshPlaybackState();
        LoadPaletteForCurrentTrack(force: false);
    }

    private void RefreshAll()
    {
        if (AppModel.Current?.NowPlayingExpanded != true)
        {
            SyncBackgroundState();
            return;
        }
        RefreshTrackInfo();
        RefreshPlaybackState();
        RefreshPosition();
        SyncBackgroundState();
    }

    private void RefreshTrackInfo()
    {
        var app = AppModel.Current;
        if (app is null || !app.NowPlayingExpanded) return;

        var track = app.Player.CurrentTrack;
        var hasTrack = track is not null;

        MoreActionsButton.Visibility = hasTrack ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.IsEnabled = hasTrack;
        PlayPauseButton.IsEnabled = hasTrack;
        NextButton.IsEnabled = hasTrack;
        OverlayScrubBar.IsDisabled = !hasTrack;

        if (track is not null)
        {
            OverlayArtwork.ItemId = track.EffectiveArtItemId;
            OverlayArtwork.ImageTag = track.EffectiveArtTag;

            TitleText.Text = track.Name;

            FavoriteButton.Visibility = Visibility.Visible;
            FavoriteIcon.Glyph = track.Favorite ? "\uEB52" : "\uEB51";
            FavoriteIcon.Foreground = track.Favorite ? HeartPinkBrush : HeartDefaultBrush;
            ToolTipService.SetToolTip(FavoriteButton, track.Favorite ? "取消我喜欢" : "添加到我喜欢");

            if (!string.IsNullOrEmpty(track.ArtistText))
            {
                ArtistButton.Visibility = Visibility.Visible;
                ArtistText.Text = track.ArtistText;
                var artistId = track.ArtistIds.FirstOrDefault() ?? track.AlbumArtistId;
                ArtistButton.IsHitTestVisible = !string.IsNullOrEmpty(artistId);
                ToolTipService.SetToolTip(ArtistButton, !string.IsNullOrEmpty(artistId) ? "查看艺术家" : null);
            }
            else
            {
                ArtistButton.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrEmpty(track.Album))
            {
                AlbumButton.Visibility = Visibility.Visible;
                AlbumText.Text = track.Album;
                AlbumButton.IsHitTestVisible = !string.IsNullOrEmpty(track.AlbumId);
                ToolTipService.SetToolTip(AlbumButton, !string.IsNullOrEmpty(track.AlbumId) ? "查看专辑" : null);
            }
            else
            {
                AlbumButton.Visibility = Visibility.Collapsed;
            }

            var spec = track.AudioSpecSummary;
            if (!string.IsNullOrWhiteSpace(spec))
            {
                SpecBadge.Visibility = Visibility.Visible;
                SpecBadgeText.Text = spec;
            }
            else
            {
                SpecBadge.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            OverlayArtwork.ItemId = null;
            OverlayArtwork.ImageTag = null;
            TitleText.Text = "未在播放";
            FavoriteButton.Visibility = Visibility.Collapsed;
            ArtistButton.Visibility = Visibility.Collapsed;
            AlbumButton.Visibility = Visibility.Collapsed;
            SpecBadge.Visibility = Visibility.Collapsed;
        }

        RefreshPosition();
    }

    private void RefreshPlaybackState()
    {
        var app = AppModel.Current;
        if (app is null || !app.NowPlayingExpanded) return;

        var player = app.Player;

        BufferingRing.IsActive = player.IsBuffering;
        BufferingRing.Visibility = player.IsBuffering ? Visibility.Visible : Visibility.Collapsed;
        PlayPauseIcon.Visibility = player.IsBuffering ? Visibility.Collapsed : Visibility.Visible;
        PlayPauseIcon.Glyph = player.IsPlaying ? "\uE769" : "\uE768";
        ToolTipService.SetToolTip(PlayPauseButton, player.IsPlaying ? "暂停" : "播放");

        ShuffleIcon.Foreground = player.Queue.ShuffleEnabled ? WhiteBrush : MutedWhiteBrush;
        ToolTipService.SetToolTip(ShuffleButton, player.Queue.ShuffleEnabled ? "随机播放：开" : "随机播放：关");

        var repeat = player.Queue.RepeatMode;
        RepeatIcon.Glyph = repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        RepeatIcon.Foreground = repeat == RepeatMode.Off ? MutedWhiteBrush : WhiteBrush;
        ToolTipService.SetToolTip(RepeatButton, repeat.Label());

        AnimateArtworkScale(player.IsPlaying);
        RefreshSpeedTimerButton();
        SyncBackgroundState();
        RefreshPosition();
    }

    private void RefreshSpeedTimerButton()
    {
        var app = AppModel.Current;
        if (app is null) return;

        SpeedTimerIcon.Glyph = PlaybackOptionsMenuHelper.IconGlyph(app);
        if (PlaybackOptionsMenuHelper.IsCustomActive(app)
            && Application.Current?.Resources.TryGetValue("AccentTextFillColorPrimaryBrush", out var val) == true
            && val is Brush accentBrush)
        {
            SpeedTimerIcon.Foreground = accentBrush;
        }
        else
        {
            SpeedTimerIcon.Foreground = WhiteBrush;
        }
    }

    private void RefreshPosition()
    {
        var app = AppModel.Current;
        if (app is null || !app.NowPlayingExpanded) return;

        var durationMs = app.Player.DurationMs;
        var safeDuration = Math.Max((double)durationMs, 1.0);
        var shownMs = _isScrubbing ? _scrubPositionMs : app.Player.PositionMs;

        ElapsedTimeText.Text = Formatters.Duration((long)Math.Max(0, shownMs));
        DurationTimeText.Text = Formatters.Duration(durationMs);

        OverlayScrubBar.Maximum = safeDuration;
        if (!_isScrubbing)
        {
            OverlayScrubBar.Value = Math.Clamp(shownMs, 0.0, safeDuration);
        }
    }

    private void SyncBackgroundState()
    {
        var app = AppModel.Current;
        if (app is null) return;

        MeshBackground.IsGlowEnabled = app.Settings.BlurEnabled;
        MeshBackground.IsAnimating = IsLoaded && app.NowPlayingExpanded && app.Player.IsPlaying;
    }

    private void AnimateArtworkScale(bool isPlaying)
    {
        var targetScale = isPlaying ? 1.0 : 0.94;
        if (_lastAnimatedPlayingState is null)
        {
            _lastAnimatedPlayingState = isPlaying;
            ArtworkScaleTransform.ScaleX = targetScale;
            ArtworkScaleTransform.ScaleY = targetScale;
            return;
        }

        if (_lastAnimatedPlayingState == isPlaying) return;
        _lastAnimatedPlayingState = isPlaying;

        _scaleStoryboard?.Stop();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        var animX = new DoubleAnimation
        {
            To = targetScale,
            Duration = ScaleAnimationDuration,
            EasingFunction = ease
        };
        Storyboard.SetTarget(animX, ArtworkScaleTransform);
        Storyboard.SetTargetProperty(animX, "ScaleX");
        sb.Children.Add(animX);

        var animY = new DoubleAnimation
        {
            To = targetScale,
            Duration = ScaleAnimationDuration,
            EasingFunction = ease
        };
        Storyboard.SetTarget(animY, ArtworkScaleTransform);
        Storyboard.SetTargetProperty(animY, "ScaleY");
        sb.Children.Add(animY);

        _scaleStoryboard = sb;
        sb.Begin();
    }

    private void CancelPaletteLoad()
    {
        try { _paletteCts?.Cancel(); _paletteCts?.Dispose(); } catch { }
        _paletteCts = null;
    }

    private async void LoadPaletteForCurrentTrack(bool force)
    {
        var app = AppModel.Current;
        if (app is null || !app.NowPlayingExpanded) return;

        var track = app.Player.CurrentTrack;
        var key = track is null
            ? "none"
            : $"{track.EffectiveArtItemId}:{track.EffectiveArtTag}";

        if (!force && _paletteTrackKey == key) return;
        _paletteTrackKey = key;

        CancelPaletteLoad();

        if (track is null)
        {
            ApplyPalette(WinArtworkLoader.DefaultPalette());
            return;
        }

        var url = app.Client.ImageUrl(track.EffectiveArtItemId, track.EffectiveArtTag, 256);
        if (url is null)
        {
            ApplyPalette(WinArtworkLoader.DefaultPalette());
            return;
        }

        var cts = new CancellationTokenSource();
        _paletteCts = cts;

        try
        {
            var palette = await app.Artwork.GetPaletteAsync(url, cts.Token);
            if (cts.IsCancellationRequested || _paletteTrackKey != key) return;
            ApplyPalette(palette);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!cts.IsCancellationRequested && _paletteTrackKey == key)
            {
                ApplyPalette(WinArtworkLoader.DefaultPalette());
            }
        }
    }

    private void ApplyPalette(Color[] palette)
    {
        if (palette.Length < 4) return;
        MeshBackground.Color0 = palette[0];
        MeshBackground.Color1 = palette[1];
        MeshBackground.Color2 = palette[2];
        MeshBackground.Color3 = palette[3];
    }

    private Storyboard? _rightPaneStoryboard;

    private void UpdateRightPaneVisibility()
    {
        if (OverlayLyricsPane is null || OverlayQueueContainer is null) return;
        var showLyrics = _rightMode == InspectorTab.Lyrics;
        OverlayLyricsPane.Visibility = showLyrics ? Visibility.Visible : Visibility.Collapsed;
        OverlayQueueContainer.Visibility = showLyrics ? Visibility.Collapsed : Visibility.Visible;

        if (showLyrics) OverlayLyricsPane.RefreshIfNeeded();
        else OverlayQueuePane.RefreshIfNeeded();

        if (!IsLoaded) return;

        _rightPaneStoryboard?.Stop();
        var target = showLyrics ? (UIElement)OverlayLyricsPane : OverlayQueueContainer;
        var transform = showLyrics ? OverlayLyricsTransform : OverlayQueueTransform;
        target.Opacity = 0;
        transform.Y = 12;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(200), EasingFunction = ease };
        Storyboard.SetTarget(fade, target);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation { From = 12, To = 0, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, "Y");
        sb.Children.Add(fade);
        sb.Children.Add(slide);
        _rightPaneStoryboard = sb;
        sb.Begin();
    }

    // MARK: - Event Handlers

    private void OnCollapseClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { NowPlayingExpanded: true } app)
        {
            app.NowPlayingExpanded = false;
        }
    }

    private void OnSpeedTimerFlyoutOpening(object? sender, object e)
    {
        if (AppModel.Current is { } app)
        {
            PlaybackOptionsMenuHelper.PopulateSpeedAndTimerFlyout(SpeedTimerFlyout, app);
        }
    }

    private void OnMoreActionsFlyoutOpening(object? sender, object e)
    {
        MoreActionsFlyout.Items.Clear();
        if (AppModel.Current is not { } app || app.Player.CurrentTrack is not { } track) return;

        var nextItem = new MenuFlyoutItem { Text = "下一首播放", Icon = new FontIcon { Glyph = "\uE8B4" } };
        nextItem.Click += (_, _) =>
        {
            app.Player.EnqueueNext([track]);
            app.Library.Toast("已添加到下一首播放");
        };
        MoreActionsFlyout.Items.Add(nextItem);

        var endItem = new MenuFlyoutItem { Text = "加入队列末尾", Icon = new FontIcon { Glyph = "\uE710" } };
        endItem.Click += (_, _) =>
        {
            app.Player.EnqueueEnd([track]);
            app.Library.Toast("已加入播放队列");
        };
        MoreActionsFlyout.Items.Add(endItem);

        MoreActionsFlyout.Items.Add(new MenuFlyoutSeparator());

        var addPlItem = new MenuFlyoutItem { Text = "添加到歌单…", Icon = new FontIcon { Glyph = "\uE8F4" } };
        addPlItem.Click += (_, _) => app.RequestAddToPlaylist([track]);
        MoreActionsFlyout.Items.Add(addPlItem);

        var mixItem = new MenuFlyoutItem { Text = "即时混音", Icon = new FontIcon { Glyph = "\uE8B1" } };
        mixItem.Click += (_, _) => app.StartInstantMix(track);
        MoreActionsFlyout.Items.Add(mixItem);

        MoreActionsFlyout.Items.Add(new MenuFlyoutSeparator());

        if (!string.IsNullOrEmpty(track.AlbumId))
        {
            var albumId = track.AlbumId;
            var albumItem = new MenuFlyoutItem { Text = "查看专辑", Icon = new FontIcon { Glyph = "\uE93C" } };
            albumItem.Click += (_, _) => app.OpenAlbum(albumId);
            MoreActionsFlyout.Items.Add(albumItem);
        }

        var artistId = track.ArtistIds.FirstOrDefault() ?? track.AlbumArtistId;
        if (!string.IsNullOrEmpty(artistId))
        {
            var targetArtistId = artistId;
            var artistItem = new MenuFlyoutItem { Text = "查看艺术家", Icon = new FontIcon { Glyph = "\uE720" } };
            artistItem.Click += (_, _) => app.OpenArtist(targetArtistId);
            MoreActionsFlyout.Items.Add(artistItem);
        }

        var editItem = new MenuFlyoutItem { Text = "编辑元数据…", Icon = new FontIcon { Glyph = "\uE70F" } };
        editItem.Click += (_, _) => app.RequestEditMetadata(track);
        MoreActionsFlyout.Items.Add(editItem);

        MoreActionsFlyout.Items.Add(new MenuFlyoutSeparator());
        MoreActionsFlyout.Items.Add(TrackContextMenuHelper.BuildDownloadMenuItem(track));
    }

    private void OnRightModeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        _rightMode = ReferenceEquals(sender.SelectedItem, QueueModeItem)
            ? InspectorTab.Queue
            : InspectorTab.Lyrics;
        UpdateRightPaneVisibility();
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { } app && app.Player.CurrentTrack is { } track)
        {
            app.Library.SetFavorite(track.Id, !track.Favorite);
        }
    }

    private void OnArtistClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is not { } app || app.Player.CurrentTrack is not { } track) return;
        var artistId = track.ArtistIds.FirstOrDefault() ?? track.AlbumArtistId;
        if (!string.IsNullOrEmpty(artistId))
        {
            app.OpenArtist(artistId);
        }
    }

    private void OnAlbumClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is not { } app || app.Player.CurrentTrack is not { } track) return;
        if (!string.IsNullOrEmpty(track.AlbumId))
        {
            app.OpenAlbum(track.AlbumId);
        }
    }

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

    private void OnShuffleClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.ToggleShuffle();

    private void OnPreviousClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.PreviousTrack();

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.TogglePlayPause();

    private void OnNextClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.NextTrack();

    private void OnRepeatClick(object sender, RoutedEventArgs e) => AppModel.Current?.Player.CycleRepeatMode();
}
