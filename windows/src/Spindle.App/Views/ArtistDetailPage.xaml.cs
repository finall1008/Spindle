using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Spindle.App.Controls;
using Spindle.Core.Models;
using Spindle.Core.Sorting;

namespace Spindle.App.Views;

public sealed record IndexedTrackItem(Track Track, string IndexLabel, int Index);

public sealed partial class ArtistDetailPage : Page
{
    private readonly Dictionary<TrackRowView, Action<Track>> _rowHandlers = [];

    private string? _artistId;
    private List<Track> _topTracks = [];
    private List<Track> _allTracks = [];
    private bool _subscribed;

    public ArtistDetailPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void LoadArtist(string artistId)
    {
        _artistId = artistId;
        RefreshAll();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string artistId)
        {
            LoadArtist(artistId);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Library.LibraryChanged += RefreshAll;
        }
        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Library.LibraryChanged -= RefreshAll;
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

    private void RefreshAll()
    {
        var app = AppModel.Current;
        if (app is null || string.IsNullOrEmpty(_artistId))
        {
            ShowNotFound();
            return;
        }

        var snap = app.Library.Snapshot;
        if (!snap.Artists.TryGetValue(_artistId, out var artist))
        {
            ShowNotFound();
            return;
        }

        var albums = snap.AlbumsForArtist(artist.Id, artist.Name);
        var tracks = snap.TracksForArtist(artist.Id, artist.Name);
        var topTracks = tracks
            .Where(t => t.PlayCount > 0)
            .SortedBy(TrackSortKey.PlayCount, descending: true)
            .Take(5)
            .ToList();

        _allTracks = tracks;
        _topTracks = topTracks;

        NotFoundState.Visibility = Visibility.Collapsed;
        ContentScroll.Visibility = Visibility.Visible;

        ArtistArt.ItemId = artist.Id;
        ArtistArt.ImageTag = artist.ImageTag;
        ArtistNameText.Text = artist.Name;
        ArtistStatsText.Text = $"{albums.Count} 张专辑 · {tracks.Count} 首歌曲";

        var hasTracks = tracks.Count > 0;
        PlayAllButton.IsEnabled = hasTracks;
        ShuffleAllButton.IsEnabled = hasTracks;

        // Top tracks
        TopTracksSection.Visibility = topTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TopTracksPanel.Children.Clear();
        for (var i = 0; i < topTracks.Count; i++)
        {
            var idx = i;
            var row = new TrackRowView
            {
                Track = topTracks[i],
                IndexLabel = (i + 1).ToString()
            };
            row.PlayRequested += _ => AppModel.Current?.Player.Play(topTracks, idx);
            TopTracksPanel.Children.Add(row);
        }

        // Albums
        AlbumsSection.Visibility = albums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AlbumsPanel.Children.Clear();
        foreach (var album in albums)
        {
            AlbumsPanel.Children.Add(new AlbumCardView { Album = album, CardWidth = 152 });
        }

        // All tracks
        AllTracksSection.Visibility = tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var indexed = new List<IndexedTrackItem>(tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
        {
            indexed.Add(new IndexedTrackItem(tracks[i], (i + 1).ToString(), i));
        }
        AllTracksRepeater.ItemsSource = indexed;
    }

    private void ShowNotFound()
    {
        _topTracks = [];
        _allTracks = [];
        NotFoundState.Visibility = Visibility.Visible;
        ContentScroll.Visibility = Visibility.Collapsed;
    }

    private void OnAllTrackRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not TrackRowView row) return;
        if (_rowHandlers.Remove(row, out var prev))
        {
            row.PlayRequested -= prev;
        }

        var idx = args.Index;
        var list = _allTracks;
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

    private void OnAllTrackRowClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is TrackRowView row && _rowHandlers.Remove(row, out var prev))
        {
            row.PlayRequested -= prev;
        }
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        if (_allTracks.Count > 0)
        {
            AppModel.Current?.Player.Play(_allTracks, 0);
        }
    }

    private void OnShuffleAllClick(object sender, RoutedEventArgs e)
    {
        if (_allTracks.Count > 0)
        {
            AppModel.Current?.Player.PlayShuffled(_allTracks);
        }
    }

    private void OnPlayTopTracksClick(object sender, RoutedEventArgs e)
    {
        if (_topTracks.Count > 0)
        {
            AppModel.Current?.Player.Play(_topTracks, 0);
        }
    }
}
