using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Spindle.App.Controls;
using Spindle.Core.Models;
using Spindle.Core.Sorting;

namespace Spindle.App.Views;

public sealed class PinnedCardItem
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required IReadOnlyList<Track> Tracks { get; init; }
    public required SidebarItem Target { get; init; }
    public bool HasTracks => Tracks.Count > 0;
}

public sealed partial class HomePage : Page
{
    private bool _subscribed;
    private List<string> _randomAlbumIds = [];
    private int _lastAlbumCount = -1;
    private List<Track> _mostPlayedTracks = [];
    private List<Track> _recentTracks = [];
    private Border? _hoveredPinnedCard;

    public HomePage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) =>
        {
            if (_hoveredPinnedCard is { IsLoaded: true } border)
            {
                border.Background = App.ResolveThemeBrush(border, "CardBackgroundFillColorSecondaryBrush");
            }
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Library.LibraryChanged += RefreshAll;
            app.SmartPlaylists.ItemsChanged += RefreshPinnedSection;
            app.Settings.PinnedPlaylistsChanged += RefreshPinnedSection;
        }
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _hoveredPinnedCard = null;
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Library.LibraryChanged -= RefreshAll;
            app.SmartPlaylists.ItemsChanged -= RefreshPinnedSection;
            app.Settings.PinnedPlaylistsChanged -= RefreshPinnedSection;
        }
    }

    private void RefreshAll()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var snap = app.Library.Snapshot;

        // Hero banner
        var serverName = app.Settings.Session?.ServerName;
        ServerTitleText.Text = !string.IsNullOrWhiteSpace(serverName) ? serverName : "留声 Spindle";
        LibraryStatsText.Text = $"{snap.Tracks.Count} 首歌曲 · {snap.Albums.Count} 张专辑 · {snap.Playlists.Count} 个歌单";
        ShuffleAllButton.IsEnabled = snap.Tracks.Count > 0;

        RefreshPinnedSection();
        RefreshRecentAlbums(snap);
        RefreshMostPlayed(snap);
        RefreshRecentTracks(snap);

        if (_lastAlbumCount != snap.Albums.Count || (_randomAlbumIds.Count == 0 && snap.Albums.Count > 0))
        {
            _lastAlbumCount = snap.Albums.Count;
            PickRandomAlbums(snap);
        }
        RefreshRandomAlbumsUI(snap);
    }

    private void RefreshPinnedSection()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var snap = app.Library.Snapshot;
        var items = new List<PinnedCardItem>();

        foreach (var key in app.Settings.PinnedPlaylists)
        {
            if (key.StartsWith("smart:", StringComparison.Ordinal))
            {
                var id = key["smart:".Length..];
                var sp = app.SmartPlaylists.Items.FirstOrDefault(p => p.Id == id);
                if (sp is not null)
                {
                    var tracks = sp.Evaluate(snap.Tracks.Values);
                    items.Add(new PinnedCardItem
                    {
                        Key = key,
                        Title = sp.Name,
                        Subtitle = $"{tracks.Count} 首",
                        Tracks = tracks,
                        Target = SidebarItem.SmartPlaylist(id)
                    });
                }
            }
            else
            {
                var pl = snap.Playlists.FirstOrDefault(p => p.Id == key);
                if (pl is not null)
                {
                    var tracks = app.Library.GetTracks(app.Library.PlaylistTrackIds(pl.Id));
                    items.Add(new PinnedCardItem
                    {
                        Key = key,
                        Title = pl.Name,
                        Subtitle = $"{tracks.Count} 首",
                        Tracks = tracks,
                        Target = SidebarItem.Playlist(pl.Id)
                    });
                }
            }
        }

        _hoveredPinnedCard = null;
        PinnedSection.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PinnedRepeater.ItemsSource = items;
    }

    private void RefreshRecentAlbums(LibrarySnapshot snap)
    {
        var albums = snap.Albums.Values
            .SortedBy(AlbumSortKey.DateAdded, descending: true)
            .Take(12)
            .ToList();

        RecentAlbumsSection.Visibility = albums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentAlbumsPanel.Children.Clear();
        foreach (var album in albums)
        {
            RecentAlbumsPanel.Children.Add(new AlbumCardView { Album = album, CardWidth = 158 });
        }
    }

    private void RefreshMostPlayed(LibrarySnapshot snap)
    {
        _mostPlayedTracks = snap.Tracks.Values
            .Where(t => t.PlayCount > 0)
            .SortedBy(TrackSortKey.PlayCount, descending: true)
            .Take(8)
            .ToList();

        MostPlayedSection.Visibility = _mostPlayedTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        MostPlayedPanel.Children.Clear();

        var captured = _mostPlayedTracks;
        for (var i = 0; i < captured.Count; i++)
        {
            var idx = i;
            var row = new TrackRowView
            {
                Track = captured[i],
                IndexLabel = (i + 1).ToString()
            };
            row.PlayRequested += _ => AppModel.Current?.Player.Play(captured, idx);
            MostPlayedPanel.Children.Add(row);
        }
    }

    private void RefreshRecentTracks(LibrarySnapshot snap)
    {
        _recentTracks = snap.Tracks.Values
            .Where(t => t.LastPlayed > 0)
            .SortedBy(TrackSortKey.LastPlayed, descending: true)
            .Take(8)
            .ToList();

        RecentTracksSection.Visibility = _recentTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentTracksPanel.Children.Clear();

        var captured = _recentTracks;
        for (var i = 0; i < captured.Count; i++)
        {
            var idx = i;
            var row = new TrackRowView
            {
                Track = captured[i]
            };
            row.PlayRequested += _ => AppModel.Current?.Player.Play(captured, idx);
            RecentTracksPanel.Children.Add(row);
        }
    }

    private void PickRandomAlbums(LibrarySnapshot snap)
    {
        _randomAlbumIds = snap.Albums.Values
            .SortedBy(AlbumSortKey.Random)
            .Take(12)
            .Select(a => a.Id)
            .ToList();
    }

    private void RefreshRandomAlbumsUI(LibrarySnapshot snap)
    {
        var albums = new List<Album>(_randomAlbumIds.Count);
        foreach (var id in _randomAlbumIds)
        {
            if (snap.Albums.TryGetValue(id, out var album))
            {
                albums.Add(album);
            }
        }

        RandomAlbumsSection.Visibility = albums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RandomAlbumsPanel.Children.Clear();
        foreach (var album in albums)
        {
            RandomAlbumsPanel.Children.Add(new AlbumCardView { Album = album, CardWidth = 158 });
        }
    }

    private void OnShuffleAllClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is not { } app) return;
        var all = app.Library.Snapshot.Tracks.Values.ToList();
        if (all.Count > 0)
        {
            app.Player.PlayShuffled(all);
        }
    }

    private void OnViewAllAlbumsClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { } app) app.Selection = SidebarItem.Albums;
    }

    private void OnPlayMostPlayedClick(object sender, RoutedEventArgs e)
    {
        if (_mostPlayedTracks.Count > 0)
        {
            AppModel.Current?.Player.Play(_mostPlayedTracks, 0);
        }
    }

    private void OnViewRecentlyPlayedClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { } app) app.Selection = SidebarItem.RecentlyPlayed;
    }

    private void OnRefreshRandomAlbumsClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is not { } app) return;
        var snap = app.Library.Snapshot;
        PickRandomAlbums(snap);
        RefreshRandomAlbumsUI(snap);
    }

    private void OnPinnedShuffleClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PinnedCardItem item } && item.Tracks.Count > 0)
        {
            AppModel.Current?.Player.PlayShuffled(item.Tracks);
        }
    }

    private void OnPinnedCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
        {
            _hoveredPinnedCard = border;
            border.Background = App.ResolveThemeBrush(border, "CardBackgroundFillColorSecondaryBrush");
        }
    }

    private void OnPinnedCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
        {
            if (ReferenceEquals(_hoveredPinnedCard, border))
            {
                _hoveredPinnedCard = null;
            }
            border.ClearValue(Border.BackgroundProperty);
        }
    }

    private void OnPinnedCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && IsInsideButton(src)) return;
        if (sender is FrameworkElement { Tag: PinnedCardItem item } && AppModel.Current is { } app)
        {
            app.Selection = item.Target;
        }
    }

    private void OnPinnedCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: PinnedCardItem item } fe || AppModel.Current is not { } app) return;
        e.Handled = true;

        var flyout = new MenuFlyout();

        var shuffleItem = new MenuFlyoutItem { Text = "随机播放", Icon = new FontIcon { Glyph = "\uE8B1" }, IsEnabled = item.HasTracks };
        shuffleItem.Click += (_, _) => app.Player.PlayShuffled(item.Tracks);
        flyout.Items.Add(shuffleItem);

        var playItem = new MenuFlyoutItem { Text = "顺序播放", Icon = new FontIcon { Glyph = "\uE768" }, IsEnabled = item.HasTracks };
        playItem.Click += (_, _) => app.Player.Play(item.Tracks, 0);
        flyout.Items.Add(playItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var unpinItem = new MenuFlyoutItem { Text = "取消固定", Icon = new FontIcon { Glyph = "\uE77A" } };
        unpinItem.Click += (_, _) => app.Settings.TogglePinned(item.Key);
        flyout.Items.Add(unpinItem);

        flyout.ShowAt(fe, e.GetPosition(fe));
    }

    private static bool IsInsideButton(DependencyObject source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is Button) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }
}
