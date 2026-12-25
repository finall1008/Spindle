using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Spindle.Core.Sorting;

namespace Spindle.App.Views;

public sealed partial class GenreDetailPage : Page
{
    public GenreDetailPage()
    {
        InitializeComponent();
    }

    public void LoadGenre(string genre)
    {
        CollectionView.Configure(new SongsCollectionArgs(
            Title: genre,
            TracksProvider: () => AppModel.Current?.Library.Snapshot.TracksForGenre(genre) ?? [],
            DefaultSort: TrackSortKey.Artist,
            DefaultDescending: false));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string genre)
        {
            LoadGenre(genre);
        }
    }
}
