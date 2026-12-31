using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Spindle.App.Controls;
using Spindle.Core.Models;

namespace Spindle.App.Views;

public sealed partial class AlbumDetailPage : Page
{
    private string? _albumId;
    private Album? _album;
    private List<Track> _tracks = [];
    private bool _subscribed;

    public AlbumDetailPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => RefreshDownloadButton();
    }

    public void LoadAlbum(string albumId)
    {
        _albumId = albumId;
        RefreshAll();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string albumId)
        {
            LoadAlbum(albumId);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Library.LibraryChanged += RefreshAll;
            app.Cache.StateChanged += RefreshDownloadButton;
        }
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Library.LibraryChanged -= RefreshAll;
            app.Cache.StateChanged -= RefreshDownloadButton;
        }
    }

    private void RefreshAll()
    {
        var app = AppModel.Current;
        if (app is null || string.IsNullOrEmpty(_albumId))
        {
            ShowNotFound();
            return;
        }

        if (!app.Library.Snapshot.Albums.TryGetValue(_albumId, out var album))
        {
            ShowNotFound();
            return;
        }

        _album = album;
        _tracks = app.Library.Snapshot.TracksForAlbum(_albumId);

        NotFoundState.Visibility = Visibility.Collapsed;
        ContentScroll.Visibility = Visibility.Visible;

        AlbumArt.ItemId = album.EffectiveArtItemId;
        AlbumArt.ImageTag = album.ImageTag;
        AlbumNameText.Text = album.Name;

        var artistName = string.IsNullOrEmpty(album.AlbumArtist) ? "未知艺术家" : album.AlbumArtist;
        if (!string.IsNullOrEmpty(album.AlbumArtistId))
        {
            ArtistLinkButton.Content = artistName;
            ArtistLinkButton.Visibility = Visibility.Visible;
            ArtistPlainText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ArtistPlainText.Text = artistName;
            ArtistPlainText.Visibility = Visibility.Visible;
            ArtistLinkButton.Visibility = Visibility.Collapsed;
        }

        long totalMs = 0;
        foreach (var t in _tracks) totalMs += t.DurationMs;

        var metaParts = new List<string>(4);
        if (album.Year is { } year) metaParts.Add(year.ToString());
        if (album.Genres.Count > 0) metaParts.Add(string.Join(" / ", album.Genres));
        metaParts.Add($"{_tracks.Count} 首");
        metaParts.Add(Formatters.TotalDuration(totalMs));
        MetaInfoText.Text = "· " + string.Join(" · ", metaParts);

        var hasTracks = _tracks.Count > 0;
        PlayButton.IsEnabled = hasTracks;
        ShuffleButton.IsEnabled = hasTracks;
        AddToPlaylistButton.IsEnabled = hasTracks;
        DownloadButton.IsEnabled = hasTracks;

        RefreshDownloadButton();
        RebuildTrackList();
    }

    private void ShowNotFound()
    {
        _album = null;
        _tracks = [];
        NotFoundState.Visibility = Visibility.Visible;
        ContentScroll.Visibility = Visibility.Collapsed;
    }

    private void RefreshDownloadButton()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var allDownloaded = _tracks.Count > 0 && _tracks.All(t => app.Cache.IsDownloaded(t.Id));
        if (allDownloaded)
        {
            DownloadButtonIcon.Glyph = "\uE930";
            DownloadButtonIcon.Foreground = App.ResolveThemeBrush(this, "AccentTextFillColorPrimaryBrush");
            DownloadButtonText.Text = "已下载";
            ToolTipService.SetToolTip(DownloadButton, "删除专辑离线下载");
        }
        else
        {
            DownloadButtonIcon.Glyph = "\uE896";
            DownloadButtonIcon.ClearValue(IconElement.ForegroundProperty);
            DownloadButtonText.Text = "下载";
            ToolTipService.SetToolTip(DownloadButton, "下载专辑");
        }
    }

    private void RebuildTrackList()
    {
        TracksPanel.Children.Clear();
        if (_tracks.Count == 0) return;

        var discSet = new HashSet<int>();
        foreach (var t in _tracks) discSet.Add(t.DiscNumber ?? 1);
        var multiDisc = discSet.Count > 1;

        var captured = _tracks;
        for (var i = 0; i < captured.Count; i++)
        {
            var track = captured[i];
            var discNo = track.DiscNumber ?? 1;
            if (multiDisc && (i == 0 || (captured[i - 1].DiscNumber ?? 1) != discNo))
            {
                var header = new TextBlock
                {
                    Text = $"碟 {discNo}",
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Style = (Style)Application.Current.Resources["SecondaryTextBlockStyle"],
                    Margin = new Thickness(12, i == 0 ? 4 : 16, 12, 6)
                };
                TracksPanel.Children.Add(header);
            }

            var idx = i;
            var row = new TrackRowView
            {
                Track = track,
                IndexLabel = track.TrackNumber?.ToString() ?? (i + 1).ToString(),
                ShowArtwork = false,
                ShowAlbum = false
            };
            row.PlayRequested += _ => AppModel.Current?.Player.Play(captured, idx);
            TracksPanel.Children.Add(row);
        }
    }

    private void OnArtistLinkClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_album?.AlbumArtistId))
        {
            AppModel.Current?.OpenArtist(_album.AlbumArtistId);
        }
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if (_tracks.Count > 0)
        {
            AppModel.Current?.Player.Play(_tracks, 0);
        }
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (_tracks.Count > 0)
        {
            AppModel.Current?.Player.PlayShuffled(_tracks);
        }
    }

    private void OnAddToPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (_tracks.Count > 0)
        {
            AppModel.Current?.RequestAddToPlaylist(_tracks);
        }
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        var app = AppModel.Current;
        if (app is null || _album is null || _tracks.Count == 0) return;

        var allDownloaded = _tracks.All(t => app.Cache.IsDownloaded(t.Id));
        if (!allDownloaded)
        {
            app.Cache.Download(_tracks);
            app.Library.Toast("已开始离线下载专辑");
            return;
        }

        if (XamlRoot is null) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = AppModel.Current?.RequestedTheme ?? ElementTheme.Default,
            Title = "删除专辑离线下载？",
            Content = $"将移除「{_album.Name}」已下载的 {_tracks.Count} 首离线音频文件，不影响服务器上的原始曲目。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            app.Cache.RemoveDownloads(_tracks.Select(t => t.Id));
            app.Library.Toast($"已删除「{_album.Name}」的离线下载");
        }
    }
}
