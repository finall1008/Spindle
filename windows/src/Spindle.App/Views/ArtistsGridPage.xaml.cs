using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spindle.Core.Models;

namespace Spindle.App.Views;

public sealed record ArtistCardItem(string Id, string Name, string? ImageTag, string StatsText);

public sealed partial class ArtistsGridPage : Page
{
    private bool _subscribed;

    public ArtistsGridPage()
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

        var artists = app.Library.Snapshot.Artists.Values.ToList();
        artists.Sort((a, b) => TextOrder.Compare(a.EffectiveSortName, b.EffectiveSortName));

        var items = artists
            .Select(a => new ArtistCardItem(a.Id, a.Name, a.ImageTag, $"{a.AlbumCount} 专辑 · {a.TrackCount} 首"))
            .ToList();

        CountText.Text = $"{items.Count} 位艺术家";

        var isEmpty = items.Count == 0;
        EmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        ArtistsGridView.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        ArtistsGridView.ItemsSource = items;
    }

    private void OnArtistItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ArtistCardItem item)
        {
            AppModel.Current?.OpenArtist(item.Id);
        }
    }
}
