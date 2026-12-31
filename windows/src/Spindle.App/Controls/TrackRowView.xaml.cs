using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Spindle.Core.Cache;
using Spindle.Core.Models;
using Windows.UI;

namespace Spindle.App.Controls;

public sealed record PlaylistItemContext(string PlaylistId, int Position);

public static class TrackContextMenuHelper
{
    public static MenuFlyout BuildForTracks(
        IReadOnlyList<Track> tracks,
        Action? onPlaySingle = null,
        PlaylistItemContext? playlistContext = null)
    {
        var app = AppModel.Current;
        var flyout = new MenuFlyout();
        if (tracks.Count == 0) return flyout;

        if (tracks.Count == 1)
        {
            var track = tracks[0];
            var playItem = new MenuFlyoutItem { Text = "立即播放", Icon = new FontIcon { Glyph = "\uE768" } };
            playItem.Click += (_, _) =>
            {
                if (onPlaySingle is not null) onPlaySingle();
                else app.Player.Play([track], 0);
            };
            flyout.Items.Add(playItem);

            var nextItem = new MenuFlyoutItem { Text = "下一首播放", Icon = new FontIcon { Glyph = "\uE8B4" } };
            nextItem.Click += (_, _) =>
            {
                app.Player.EnqueueNext([track]);
                app.Library.Toast("已添加到下一首播放");
            };
            flyout.Items.Add(nextItem);

            var endItem = new MenuFlyoutItem { Text = "添加到播放队列末尾", Icon = new FontIcon { Glyph = "\uE710" } };
            endItem.Click += (_, _) =>
            {
                app.Player.EnqueueEnd([track]);
                app.Library.Toast("已加入播放队列");
            };
            flyout.Items.Add(endItem);

            flyout.Items.Add(new MenuFlyoutSeparator());

            var favItem = new MenuFlyoutItem
            {
                Text = track.Favorite ? "取消我喜欢" : "添加到我喜欢",
                Icon = new FontIcon { Glyph = track.Favorite ? "\uEA92" : "\uEB51" }
            };
            favItem.Click += (_, _) => app.Library.SetFavorite(track.Id, !track.Favorite);
            flyout.Items.Add(favItem);

            var addPlItem = new MenuFlyoutItem { Text = "添加到歌单…", Icon = new FontIcon { Glyph = "\uE8F4" } };
            addPlItem.Click += (_, _) => app.RequestAddToPlaylist([track]);
            flyout.Items.Add(addPlItem);

            var mixItem = new MenuFlyoutItem { Text = "即时混音", Icon = new FontIcon { Glyph = "\uE8B1" } };
            mixItem.Click += (_, _) => app.StartInstantMix(track);
            flyout.Items.Add(mixItem);

            flyout.Items.Add(new MenuFlyoutSeparator());

            if (!string.IsNullOrEmpty(track.AlbumId))
            {
                var albumItem = new MenuFlyoutItem { Text = "查看专辑", Icon = new FontIcon { Glyph = "\uE93C" } };
                albumItem.Click += (_, _) => app.OpenAlbum(track.AlbumId);
                flyout.Items.Add(albumItem);
            }

            var artistId = track.ArtistIds.FirstOrDefault() ?? track.AlbumArtistId;
            if (!string.IsNullOrEmpty(artistId))
            {
                var artistItem = new MenuFlyoutItem { Text = "查看艺术家", Icon = new FontIcon { Glyph = "\uE720" } };
                artistItem.Click += (_, _) => app.OpenArtist(artistId);
                flyout.Items.Add(artistItem);
            }

            var editItem = new MenuFlyoutItem { Text = "编辑元数据…", Icon = new FontIcon { Glyph = "\uE70F" } };
            editItem.Click += (_, _) => app.RequestEditMetadata(track);
            flyout.Items.Add(editItem);

            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(BuildDownloadMenuItem(track));

            if (playlistContext is not null)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                var removeItem = new MenuFlyoutItem { Text = "从此歌单移除", Icon = new FontIcon { Glyph = "\uE738" } };
                removeItem.Click += (_, _) => app.Library.RemoveFromPlaylist(playlistContext.PlaylistId, [playlistContext.Position]);
                flyout.Items.Add(removeItem);
            }
        }
        else
        {
            var playSel = new MenuFlyoutItem { Text = $"播放选中的 {tracks.Count} 首", Icon = new FontIcon { Glyph = "\uE768" } };
            playSel.Click += (_, _) => app.Player.Play(tracks, 0);
            flyout.Items.Add(playSel);

            var nextSel = new MenuFlyoutItem { Text = "下一首播放", Icon = new FontIcon { Glyph = "\uE8B4" } };
            nextSel.Click += (_, _) =>
            {
                app.Player.EnqueueNext(tracks);
                app.Library.Toast($"已添加 {tracks.Count} 首到下一首播放");
            };
            flyout.Items.Add(nextSel);

            var addPlSel = new MenuFlyoutItem { Text = "添加到歌单…", Icon = new FontIcon { Glyph = "\uE8F4" } };
            addPlSel.Click += (_, _) => app.RequestAddToPlaylist(tracks);
            flyout.Items.Add(addPlSel);

            var dlSel = new MenuFlyoutItem { Text = "离线下载选中曲目", Icon = new FontIcon { Glyph = "\uE896" } };
            dlSel.Click += (_, _) =>
            {
                app.Cache.Download(tracks);
                app.Library.Toast($"已开始下载 {tracks.Count} 首");
            };
            flyout.Items.Add(dlSel);
        }

        return flyout;
    }

    public static MenuFlyoutItem BuildDownloadMenuItem(Track track)
    {
        var app = AppModel.Current;
        app.Cache.DownloadStates.TryGetValue(track.Id, out var status);

        if (status?.Kind == DownloadStatusKind.Done)
        {
            var item = new MenuFlyoutItem { Text = "删除离线文件", Icon = new FontIcon { Glyph = "\uE74D" } };
            item.Click += (_, _) =>
            {
                app.Cache.RemoveDownload(track.Id);
                app.Library.Toast("已删除离线文件");
            };
            return item;
        }
        if (status?.Kind is DownloadStatusKind.Queued or DownloadStatusKind.Running)
        {
            var item = new MenuFlyoutItem { Text = "取消下载", Icon = new FontIcon { Glyph = "\uE711" } };
            item.Click += (_, _) =>
            {
                app.Cache.CancelDownload(track.Id);
                app.Library.Toast("已取消下载");
            };
            return item;
        }
        if (status?.Kind == DownloadStatusKind.Failed)
        {
            var item = new MenuFlyoutItem { Text = "重新下载", Icon = new FontIcon { Glyph = "\uE72C" } };
            item.Click += (_, _) =>
            {
                app.Cache.RetryDownload(track);
                app.Library.Toast("已重新加入下载队列");
            };
            return item;
        }

        var dlItem = new MenuFlyoutItem { Text = "离线下载", Icon = new FontIcon { Glyph = "\uE896" } };
        dlItem.Click += (_, _) =>
        {
            app.Cache.Download(track);
            app.Library.Toast("已加入离线下载队列");
        };
        return dlItem;
    }
}

public sealed partial class TrackRowView : UserControl
{
    private static readonly SolidColorBrush HeartPinkBrush = new(Color.FromArgb(255, 236, 72, 153));
    private static readonly SolidColorBrush ErrorRedBrush = new(Color.FromArgb(255, 239, 68, 68));
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);

    private bool _hovered;
    private bool _subscribed;

    public static readonly DependencyProperty TrackProperty =
        DependencyProperty.Register(nameof(Track), typeof(Track), typeof(TrackRowView),
            new PropertyMetadata(null, OnDataChanged));

    public static readonly DependencyProperty IndexLabelProperty =
        DependencyProperty.Register(nameof(IndexLabel), typeof(string), typeof(TrackRowView),
            new PropertyMetadata(null, OnDataChanged));

    public static readonly DependencyProperty ShowArtworkProperty =
        DependencyProperty.Register(nameof(ShowArtwork), typeof(bool), typeof(TrackRowView),
            new PropertyMetadata(true, OnDataChanged));

    public static readonly DependencyProperty ShowAlbumProperty =
        DependencyProperty.Register(nameof(ShowAlbum), typeof(bool), typeof(TrackRowView),
            new PropertyMetadata(true, OnDataChanged));

    public static readonly DependencyProperty PlaylistContextProperty =
        DependencyProperty.Register(nameof(PlaylistContext), typeof(PlaylistItemContext), typeof(TrackRowView),
            new PropertyMetadata(null));

    public Track? Track
    {
        get => (Track?)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public string? IndexLabel
    {
        get => (string?)GetValue(IndexLabelProperty);
        set => SetValue(IndexLabelProperty, value);
    }

    public bool ShowArtwork
    {
        get => (bool)GetValue(ShowArtworkProperty);
        set => SetValue(ShowArtworkProperty, value);
    }

    public bool ShowAlbum
    {
        get => (bool)GetValue(ShowAlbumProperty);
        set => SetValue(ShowAlbumProperty, value);
    }

    public PlaylistItemContext? PlaylistContext
    {
        get => (PlaylistItemContext?)GetValue(PlaylistContextProperty);
        set => SetValue(PlaylistContextProperty, value);
    }

    public event Action<Track>? PlayRequested;

    public TrackRowView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => RefreshDynamicState();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Player.TrackChanged += RefreshDynamicState;
            app.Player.StateChanged += RefreshDynamicState;
            app.Cache.StateChanged += RefreshDynamicState;
            app.Library.LibraryChanged += RefreshTrackFromLibrary;
        }
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Player.TrackChanged -= RefreshDynamicState;
            app.Player.StateChanged -= RefreshDynamicState;
            app.Cache.StateChanged -= RefreshDynamicState;
            app.Library.LibraryChanged -= RefreshTrackFromLibrary;
        }
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TrackRowView row) row.RefreshAll();
    }

    private void RefreshTrackFromLibrary()
    {
        if (Track is not null && AppModel.Current?.Library.Snapshot.Tracks.TryGetValue(Track.Id, out var fresh) == true)
        {
            if (fresh != Track) Track = fresh;
            else RefreshDynamicState();
        }
    }

    private void RefreshAll()
    {
        var track = Track;
        if (track is null) return;

        IndexHost.Visibility = string.IsNullOrEmpty(IndexLabel) ? Visibility.Collapsed : Visibility.Visible;
        IndexText.Text = IndexLabel ?? "";

        ArtHost.Visibility = ShowArtwork ? Visibility.Visible : Visibility.Collapsed;
        if (ShowArtwork)
        {
            Art.ItemId = track.EffectiveArtItemId;
            Art.ImageTag = track.EffectiveArtTag;
        }

        TitleText.Text = track.Name;
        ArtistText.Text = string.IsNullOrEmpty(track.ArtistText) ? "未知艺术家" : track.ArtistText;

        AlbumText.Visibility = ShowAlbum ? Visibility.Visible : Visibility.Collapsed;
        AlbumText.Text = track.Album;

        var codec = (string.IsNullOrEmpty(track.Codec) ? track.Container : track.Codec).ToUpperInvariant();
        if (!string.IsNullOrEmpty(codec))
        {
            CodecBadge.Visibility = Visibility.Visible;
            CodecText.Text = codec;
        }
        else
        {
            CodecBadge.Visibility = Visibility.Collapsed;
        }

        DurationText.Text = Formatters.Duration(track.DurationMs);
        RefreshDynamicState();
    }

    private void RefreshDynamicState()
    {
        var track = Track;
        var app = AppModel.Current;
        if (track is null || app is null) return;

        var isCurrent = app.Player.CurrentTrack?.Id == track.Id;
        var isPlaying = isCurrent && app.Player.IsPlaying;

        // Background highlight
        if (isCurrent)
        {
            RowRoot.Background = App.ResolveThemeBrush(this, "SubtleFillColorSecondaryBrush");
            TitleText.Foreground = App.ResolveThemeBrush(this, "AccentTextFillColorPrimaryBrush");
            TitleText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        }
        else if (_hovered)
        {
            RowRoot.Background = App.ResolveThemeBrush(this, "SubtleFillColorTertiaryBrush");
            TitleText.Foreground = App.ResolveThemeBrush(this, "TextFillColorPrimaryBrush");
            TitleText.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
        }
        else
        {
            RowRoot.Background = TransparentBrush;
            TitleText.Foreground = App.ResolveThemeBrush(this, "TextFillColorPrimaryBrush");
            TitleText.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
        }

        // Index column state
        if (!string.IsNullOrEmpty(IndexLabel))
        {
            HoverPlayBtn.Visibility = _hovered ? Visibility.Visible : Visibility.Collapsed;
            HoverPlayIcon.Glyph = isPlaying ? "\uE769" : "\uE768";
            PlayingIcon.Visibility = !_hovered && isCurrent ? Visibility.Visible : Visibility.Collapsed;
            PlayingIcon.Glyph = isPlaying ? "\uE767" : "\uE769";
            IndexText.Visibility = !_hovered && !isCurrent ? Visibility.Visible : Visibility.Collapsed;
        }

        // Artwork hover/current overlay
        if (ShowArtwork)
        {
            ArtOverlay.Visibility = _hovered || isCurrent ? Visibility.Visible : Visibility.Collapsed;
            ArtOverlayIcon.Glyph = isPlaying ? "\uE767" : "\uE768";
        }

        // Favorite heart
        FavoriteIcon.Glyph = track.Favorite ? "\uEB52" : "\uEB51";
        FavoriteIcon.Foreground = track.Favorite
            ? HeartPinkBrush
            : App.ResolveThemeBrush(this, "TextFillColorSecondaryBrush");
        FavoriteBtn.Opacity = track.Favorite ? 1.0 : (_hovered ? 0.85 : 0.0);

        // Download status badge
        if (app.Cache.DownloadStates.TryGetValue(track.Id, out var status))
        {
            DownloadBadgeHost.Visibility = Visibility.Visible;
            switch (status.Kind)
            {
                case DownloadStatusKind.Done:
                    DownloadBadgeIcon.Glyph = "\uE896";
                    DownloadBadgeIcon.Foreground = App.ResolveThemeBrush(this, "TextFillColorSecondaryBrush");
                    DownloadBadgeText.Text = "";
                    ToolTipService.SetToolTip(DownloadBadgeHost, "已离线下载");
                    break;
                case DownloadStatusKind.Running:
                    var pct = (int)Math.Round(Math.Clamp(status.Progress, 0, 1) * 100);
                    DownloadBadgeIcon.Glyph = "\uE896";
                    DownloadBadgeIcon.Foreground = App.ResolveThemeBrush(this, "AccentTextFillColorPrimaryBrush");
                    DownloadBadgeText.Text = $"{pct}%";
                    ToolTipService.SetToolTip(DownloadBadgeHost, $"正在离线下载（{pct}%）");
                    break;
                case DownloadStatusKind.Queued:
                    DownloadBadgeIcon.Glyph = "\uE823";
                    DownloadBadgeIcon.Foreground = App.ResolveThemeBrush(this, "TextFillColorSecondaryBrush");
                    DownloadBadgeText.Text = "";
                    ToolTipService.SetToolTip(DownloadBadgeHost, "排队下载中");
                    break;
                case DownloadStatusKind.Failed:
                    DownloadBadgeIcon.Glyph = "\uE783";
                    DownloadBadgeIcon.Foreground = ErrorRedBrush;
                    DownloadBadgeText.Text = "";
                    ToolTipService.SetToolTip(DownloadBadgeHost, $"下载失败：{status.ErrorMessage}");
                    break;
            }
        }
        else
        {
            DownloadBadgeHost.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _hovered = true;
        RefreshDynamicState();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _hovered = false;
        RefreshDynamicState();
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if (Track is not null) PlayRequested?.Invoke(Track);
    }

    private void OnArtTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (Track is not null) PlayRequested?.Invoke(Track);
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Track is not null) PlayRequested?.Invoke(Track);
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (Track is { } t)
        {
            AppModel.Current?.Library.SetFavorite(t.Id, !t.Favorite);
        }
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (Track is not { } t) return;
        e.Handled = true;
        var flyout = TrackContextMenuHelper.BuildForTracks([t], () => PlayRequested?.Invoke(t), PlaylistContext);
        flyout.ShowAt(RowRoot, e.GetPosition(RowRoot));
    }
}
