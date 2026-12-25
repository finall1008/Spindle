using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spindle.Core.Models;

namespace Spindle.App.Controls;

public sealed partial class PlaylistMosaicArtwork : UserControl
{
    public static readonly DependencyProperty TracksProperty =
        DependencyProperty.Register(nameof(Tracks), typeof(IReadOnlyList<Track>), typeof(PlaylistMosaicArtwork),
            new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(double), typeof(PlaylistMosaicArtwork),
            new PropertyMetadata(140.0, OnChanged));

    public static readonly DependencyProperty CornerRadiusValueProperty =
        DependencyProperty.Register(nameof(CornerRadiusValue), typeof(double), typeof(PlaylistMosaicArtwork),
            new PropertyMetadata(12.0, OnChanged));

    public IReadOnlyList<Track>? Tracks
    {
        get => (IReadOnlyList<Track>?)GetValue(TracksProperty);
        set => SetValue(TracksProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public double CornerRadiusValue
    {
        get => (double)GetValue(CornerRadiusValueProperty);
        set => SetValue(CornerRadiusValueProperty, value);
    }

    public PlaylistMosaicArtwork()
    {
        InitializeComponent();
        UpdateVisual();
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PlaylistMosaicArtwork control) control.UpdateVisual();
    }

    private void UpdateVisual()
    {
        var size = Math.Max(32, Size);
        Width = size;
        Height = size;
        ClipBorder.Width = size;
        ClipBorder.Height = size;
        ClipBorder.CornerRadius = new CornerRadius(Math.Max(0, CornerRadiusValue));

        var uniqueArts = new List<Track>(4);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (Tracks is not null)
        {
            foreach (var t in Tracks)
            {
                if (string.IsNullOrEmpty(t.EffectiveArtTag)) continue;
                var key = $"{t.EffectiveArtItemId}#{t.EffectiveArtTag}";
                if (seen.Add(key))
                {
                    uniqueArts.Add(t);
                    if (uniqueArts.Count == 4) break;
                }
            }
        }

        if (uniqueArts.Count >= 4)
        {
            var cell = size / 2.0;
            SingleArt.Visibility = Visibility.Collapsed;
            MosaicGrid.Visibility = Visibility.Visible;

            SetTile(Art0, uniqueArts[0], cell);
            SetTile(Art1, uniqueArts[1], cell);
            SetTile(Art2, uniqueArts[2], cell);
            SetTile(Art3, uniqueArts[3], cell);
        }
        else if (uniqueArts.Count >= 1)
        {
            MosaicGrid.Visibility = Visibility.Collapsed;
            SingleArt.Visibility = Visibility.Visible;
            SingleArt.Size = size;
            SingleArt.RequestSize = 512;
            SingleArt.ItemId = uniqueArts[0].EffectiveArtItemId;
            SingleArt.ImageTag = uniqueArts[0].EffectiveArtTag;
        }
        else
        {
            MosaicGrid.Visibility = Visibility.Collapsed;
            SingleArt.Visibility = Visibility.Visible;
            SingleArt.Size = size;
            SingleArt.ItemId = null;
            SingleArt.ImageTag = null;
        }
    }

    private static void SetTile(ArtworkView view, Track track, double cell)
    {
        view.Size = cell;
        view.ItemId = track.EffectiveArtItemId;
        view.ImageTag = track.EffectiveArtTag;
    }
}
