using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Spindle.App.Controls;
using Spindle.Core.Models;

namespace Spindle.App.Views;

public sealed partial class SearchResultsPage : Page
{
    private readonly Dictionary<TrackRowView, Action<Track>> _rowHandlers = [];

    private string _query = "";
    private List<Track> _matchedTracks = [];
    private bool _subscribed;

    public SearchResultsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void UpdateQuery(string query)
    {
        _query = query ?? "";
        RefreshResults();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string query)
        {
            UpdateQuery(query);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Library.LibraryChanged += RefreshResults;
        }
        RefreshResults();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Library.LibraryChanged -= RefreshResults;
        }
        DetachAllRowHandlers();
    }

    private void DetachAllRowHandlers()
    {
        foreach (var (row, handler) in _rowHandlers)
        {
            row.PlayRequested -= handler;
        }
        _rowHandlers.Clear();
    }

    private void RefreshResults()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var q = _query.Trim();
        HeaderText.Text = string.IsNullOrEmpty(q) ? "搜索" : $"搜索「{q}」";

        var snap = app.Library.Snapshot;
        var matchedAlbums = snap.SearchAlbums(q);
        var matchedArtists = snap.SearchArtists(q);
        var matchedPlaylists = snap.SearchPlaylists(q);
        var matchedTracks = snap.SearchTracks(q, limit: 200);
        _matchedTracks = matchedTracks;

        var isAllEmpty = matchedAlbums.Count == 0
            && matchedArtists.Count == 0
            && matchedPlaylists.Count == 0
            && matchedTracks.Count == 0;

        EmptyState.Visibility = isAllEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptyDetailText.Text = string.IsNullOrEmpty(q)
            ? "输入关键词以搜索曲目、专辑、艺术家或歌单"
            : $"没有找到与「{q}」相关的内容";

        // Albums (up to 12)
        AlbumsSection.Visibility = matchedAlbums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AlbumsHeaderText.Text = $"专辑（{matchedAlbums.Count}）";
        AlbumsPanel.Children.Clear();
        foreach (var album in matchedAlbums.Take(12))
        {
            AlbumsPanel.Children.Add(new AlbumCardView { Album = album, CardWidth = 148 });
        }

        // Artists (up to 12 capsule buttons)
        ArtistsSection.Visibility = matchedArtists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ArtistsHeaderText.Text = $"艺术家（{matchedArtists.Count}）";
        ArtistsPanel.Children.Clear();
        foreach (var artist in matchedArtists.Take(12))
        {
            var artistId = artist.Id;
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(new ArtworkView
            {
                ItemId = artist.Id,
                ImageTag = artist.ImageTag,
                Size = 32,
                CornerRadiusValue = 16,
                RequestSize = 128,
                PlaceholderGlyph = "\uE720"
            });
            content.Children.Add(new TextBlock
            {
                Text = artist.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var btn = new Button
            {
                Content = content,
                Padding = new Thickness(10, 6, 14, 6),
                CornerRadius = new CornerRadius(22)
            };
            btn.Click += (_, _) => AppModel.Current?.OpenArtist(artistId);
            ArtistsPanel.Children.Add(btn);
        }

        // Playlists
        PlaylistsSection.Visibility = matchedPlaylists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlaylistsHeaderText.Text = $"歌单（{matchedPlaylists.Count}）";
        PlaylistsPanel.Children.Clear();
        foreach (var pl in matchedPlaylists)
        {
            var playlistId = pl.Id;
            var rowGrid = new Grid { ColumnSpacing = 12 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new FontIcon
            {
                Glyph = pl.IsFileBacked ? "\uE8A5" : "\uE90B",
                FontSize = 15,
                Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(icon, 0);
            rowGrid.Children.Add(icon);

            var nameText = new TextBlock
            {
                Text = pl.Name,
                FontSize = 14,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 1);
            rowGrid.Children.Add(nameText);

            var countText = new TextBlock
            {
                Text = $"{pl.Entries.Count} 首",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(countText, 2);
            rowGrid.Children.Add(countText);

            var cardBtn = new Button
            {
                Content = rowGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(14, 11, 14, 11),
                CornerRadius = new CornerRadius(12)
            };
            cardBtn.Click += (_, _) =>
            {
                if (AppModel.Current is { } currentApp)
                {
                    currentApp.SearchText = "";
                    currentApp.Selection = SidebarItem.Playlist(playlistId);
                }
            };
            PlaylistsPanel.Children.Add(cardBtn);
        }

        // Tracks (up to 200)
        TracksSection.Visibility = matchedTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TracksHeaderText.Text = $"歌曲（{matchedTracks.Count}）";
        var indexed = new List<IndexedTrackItem>(matchedTracks.Count);
        for (var i = 0; i < matchedTracks.Count; i++)
        {
            indexed.Add(new IndexedTrackItem(matchedTracks[i], (i + 1).ToString(), i));
        }
        TracksRepeater.ItemsSource = indexed;
    }

    private void OnTrackRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not TrackRowView row) return;
        if (_rowHandlers.Remove(row, out var prev))
        {
            row.PlayRequested -= prev;
        }

        var idx = args.Index;
        var list = _matchedTracks;
        Action<Track> handler = _ =>
        {
            if (idx >= 0 && idx < list.Count)
            {
                AppModel.Current?.Player.Play(list, idx);
            }
        };
        _rowHandlers[row] = handler;
        row.PlayRequested += handler;
    }

    private void OnTrackRowClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is TrackRowView row && _rowHandlers.Remove(row, out var prev))
        {
            row.PlayRequested -= prev;
        }
    }
}
