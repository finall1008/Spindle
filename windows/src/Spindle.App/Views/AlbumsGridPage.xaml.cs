using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spindle.Core.Sorting;

namespace Spindle.App.Views;

public sealed partial class AlbumsGridPage : Page
{
    private AlbumSortKey _sortKey = AlbumSortKey.Name;
    private bool _descending;
    private bool _subscribed;

    public AlbumsGridPage()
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
        RebuildSortMenu();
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

    private void RebuildSortMenu()
    {
        SortMenuFlyout.Items.Clear();
        foreach (var key in Enum.GetValues<AlbumSortKey>())
        {
            var capturedKey = key;
            var isSelected = _sortKey == capturedKey;
            var item = new MenuFlyoutItem { Text = capturedKey.Label() };
            if (isSelected)
            {
                item.Icon = new FontIcon
                {
                    Glyph = capturedKey == AlbumSortKey.Random
                        ? "\uE73E"
                        : (_descending ? "\uE74B" : "\uE74A")
                };
            }
            item.Click += (_, _) => SelectSortKey(capturedKey);
            SortMenuFlyout.Items.Add(item);
        }

        SortButtonText.Text = _sortKey == AlbumSortKey.Random
            ? _sortKey.Label()
            : $"{_sortKey.Label()}{(_descending ? " ↓" : " ↑")}";
    }

    private void SelectSortKey(AlbumSortKey key)
    {
        if (_sortKey == key)
        {
            if (key != AlbumSortKey.Random)
            {
                _descending = !_descending;
            }
        }
        else
        {
            _sortKey = key;
            _descending = key is AlbumSortKey.DateAdded or AlbumSortKey.PlayCount or AlbumSortKey.Year;
        }

        RebuildSortMenu();
        Refresh();
    }

    private void Refresh()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var list = app.Library.Snapshot.Albums.Values.SortedBy(_sortKey, _descending);
        CountText.Text = $"{list.Count} 张专辑";

        var isEmpty = list.Count == 0;
        EmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        AlbumsGridView.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        AlbumsGridView.ItemsSource = list;
    }
}
