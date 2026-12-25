using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Spindle.Core.Models;

namespace Spindle.App.Controls;

public sealed partial class AlbumCardView : UserControl
{
    public static readonly DependencyProperty AlbumProperty =
        DependencyProperty.Register(nameof(Album), typeof(Album), typeof(AlbumCardView),
            new PropertyMetadata(null, OnDataChanged));

    public static readonly DependencyProperty CardWidthProperty =
        DependencyProperty.Register(nameof(CardWidth), typeof(double), typeof(AlbumCardView),
            new PropertyMetadata(160.0, OnDataChanged));

    public Album? Album
    {
        get => (Album?)GetValue(AlbumProperty);
        set => SetValue(AlbumProperty, value);
    }

    public double CardWidth
    {
        get => (double)GetValue(CardWidthProperty);
        set => SetValue(CardWidthProperty, value);
    }

    public AlbumCardView()
    {
        InitializeComponent();
        Refresh();
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AlbumCardView card) card.Refresh();
    }

    private void Refresh()
    {
        var w = Math.Max(100, CardWidth);
        Width = w;
        CardRoot.Width = w;
        ArtContainer.Width = w;
        ArtContainer.Height = w;
        Art.Size = w;

        var album = Album;
        if (album is null) return;

        Art.ItemId = album.EffectiveArtItemId;
        Art.ImageTag = album.ImageTag;
        NameText.Text = album.Name;

        var artist = string.IsNullOrEmpty(album.AlbumArtist) ? "未知艺术家" : album.AlbumArtist;
        SubtitleText.Text = album.Year is { } y ? $"{artist} · {y}" : artist;
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e) =>
        PlayOverlayBtn.Visibility = Visibility.Visible;

    private void OnPointerExited(object sender, PointerRoutedEventArgs e) =>
        PlayOverlayBtn.Visibility = Visibility.Collapsed;

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if (Album is not { } album || AppModel.Current is not { } app) return;
        var tracks = app.Library.Snapshot.TracksForAlbum(album.Id);
        app.Player.Play(tracks, 0);
    }

    private void OnCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && IsChildOf(src, PlayOverlayBtn)) return;
        if (Album is { } album) AppModel.Current?.OpenAlbum(album.Id);
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (Album is not { } album || AppModel.Current is not { } app) return;
        e.Handled = true;
        var tracks = app.Library.Snapshot.TracksForAlbum(album.Id);
        var flyout = new MenuFlyout();

        var play = new MenuFlyoutItem { Text = "播放专辑", Icon = new FontIcon { Glyph = "\uE768" } };
        play.Click += (_, _) => app.Player.Play(tracks, 0);
        flyout.Items.Add(play);

        var shuffle = new MenuFlyoutItem { Text = "随机播放", Icon = new FontIcon { Glyph = "\uE8B1" } };
        shuffle.Click += (_, _) => app.Player.PlayShuffled(tracks);
        flyout.Items.Add(shuffle);

        var next = new MenuFlyoutItem { Text = "下一首播放", Icon = new FontIcon { Glyph = "\uE8B4" } };
        next.Click += (_, _) => app.Player.EnqueueNext(tracks);
        flyout.Items.Add(next);

        var addPl = new MenuFlyoutItem { Text = "添加到歌单…", Icon = new FontIcon { Glyph = "\uE8F4" } };
        addPl.Click += (_, _) => app.RequestAddToPlaylist(tracks);
        flyout.Items.Add(addPl);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var dl = new MenuFlyoutItem { Text = "离线下载专辑", Icon = new FontIcon { Glyph = "\uE896" } };
        dl.Click += (_, _) =>
        {
            app.Cache.Download(tracks);
            app.Library.Toast($"已开始下载「{album.Name}」");
        };
        flyout.Items.Add(dl);

        flyout.ShowAt(CardRoot, e.GetPosition(CardRoot));
    }

    private static bool IsChildOf(DependencyObject child, DependencyObject target)
    {
        var cur = child;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, target)) return true;
            cur = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(cur);
        }
        return false;
    }
}
