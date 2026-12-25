using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Spindle.App.Views;

public sealed record GenreCardItem(string Name, string CountText);

public sealed partial class GenresGridPage : Page
{
    private bool _subscribed;

    public GenresGridPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Library.LibraryChanged += Refresh;
        }
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Library.LibraryChanged -= Refresh;
        }
    }

    private void Refresh()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var snap = app.Library.Snapshot;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var track in snap.Tracks.Values)
        {
            foreach (var g in track.Genres)
            {
                if (!string.IsNullOrEmpty(g))
                {
                    counts[g] = counts.GetValueOrDefault(g) + 1;
                }
            }
        }

        var items = snap.Genres
            .Select(g => new GenreCardItem(g, $"{counts.GetValueOrDefault(g)} 首歌曲"))
            .ToList();

        HeaderCountText.Text = $"{items.Count} 种流派";

        var isEmpty = items.Count == 0;
        EmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        GenresGridView.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        GenresGridView.ItemsSource = items;
    }

    private void OnGenreItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GenreCardItem item)
        {
            AppModel.Current?.OpenGenre(item.Name);
        }
    }
}
