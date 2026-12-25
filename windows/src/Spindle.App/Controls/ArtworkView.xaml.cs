using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Spindle.App.Controls;

public sealed partial class ArtworkView : UserControl
{
    private CancellationTokenSource? _loadCts;
    private string? _currentKey;

    public static readonly DependencyProperty ItemIdProperty =
        DependencyProperty.Register(nameof(ItemId), typeof(string), typeof(ArtworkView),
            new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty ImageTagProperty =
        DependencyProperty.Register(nameof(ImageTag), typeof(string), typeof(ArtworkView),
            new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(double), typeof(ArtworkView),
            new PropertyMetadata(48.0, OnLayoutChanged));

    public static readonly DependencyProperty CornerRadiusValueProperty =
        DependencyProperty.Register(nameof(CornerRadiusValue), typeof(double), typeof(ArtworkView),
            new PropertyMetadata(8.0, OnLayoutChanged));

    public static readonly DependencyProperty RequestSizeProperty =
        DependencyProperty.Register(nameof(RequestSize), typeof(int), typeof(ArtworkView),
            new PropertyMetadata(384, OnSourceChanged));

    public static readonly DependencyProperty PlaceholderGlyphProperty =
        DependencyProperty.Register(nameof(PlaceholderGlyph), typeof(string), typeof(ArtworkView),
            new PropertyMetadata("\uE8D6", OnLayoutChanged));

    public string? ItemId
    {
        get => (string?)GetValue(ItemIdProperty);
        set => SetValue(ItemIdProperty, value);
    }

    public string? ImageTag
    {
        get => (string?)GetValue(ImageTagProperty);
        set => SetValue(ImageTagProperty, value);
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

    public int RequestSize
    {
        get => (int)GetValue(RequestSizeProperty);
        set => SetValue(RequestSizeProperty, value);
    }

    public string PlaceholderGlyph
    {
        get => (string)GetValue(PlaceholderGlyphProperty);
        set => SetValue(PlaceholderGlyphProperty, value);
    }

    public ArtworkView()
    {
        InitializeComponent();
        ApplyLayout();
        Unloaded += (_, _) => CancelPending();
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ArtworkView view) view.ApplyLayout();
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ArtworkView view) view.LoadArtwork();
    }

    private void ApplyLayout()
    {
        var size = Math.Max(16, Size);
        Width = size;
        Height = size;
        RootBorder.Width = size;
        RootBorder.Height = size;
        RootBorder.CornerRadius = new CornerRadius(Math.Max(0, CornerRadiusValue));
        PlaceholderIcon.FontSize = Math.Max(12, size * 0.36);
        PlaceholderIcon.Glyph = string.IsNullOrEmpty(PlaceholderGlyph) ? "\uE8D6" : PlaceholderGlyph;
    }

    private void CancelPending()
    {
        try { _loadCts?.Cancel(); _loadCts?.Dispose(); } catch { }
        _loadCts = null;
    }

    private async void LoadArtwork()
    {
        var app = AppModel.Current;
        if (app is null || string.IsNullOrEmpty(ItemId) || string.IsNullOrEmpty(ImageTag))
        {
            CancelPending();
            _currentKey = null;
            ArtImage.Source = null;
            ArtImage.Visibility = Visibility.Collapsed;
            PlaceholderIcon.Visibility = Visibility.Visible;
            return;
        }

        var url = app.Client.ImageUrl(ItemId, ImageTag, RequestSize);
        if (url is null)
        {
            CancelPending();
            _currentKey = null;
            ArtImage.Source = null;
            ArtImage.Visibility = Visibility.Collapsed;
            PlaceholderIcon.Visibility = Visibility.Visible;
            return;
        }

        var key = url.AbsoluteUri;
        if (_currentKey == key && ArtImage.Source is not null)
            return;

        CancelPending();
        _currentKey = key;

        if (app.Artwork.TryGetCachedImage(url) is { } cached)
        {
            ArtImage.Source = cached;
            ArtImage.Visibility = Visibility.Visible;
            PlaceholderIcon.Visibility = Visibility.Collapsed;
            return;
        }

        ArtImage.Source = null;
        ArtImage.Visibility = Visibility.Collapsed;
        PlaceholderIcon.Visibility = Visibility.Visible;

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var decodeWidth = (int)Math.Ceiling(Math.Max(Size * 2, 96));

        try
        {
            var img = await app.Artwork.GetImageAsync(url, decodeWidth, cts.Token);
            if (cts.IsCancellationRequested || _currentKey != key) return;

            if (img is not null)
            {
                ArtImage.Source = img;
                ArtImage.Visibility = Visibility.Visible;
                PlaceholderIcon.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when ArtworkView unloads or switches track mid-load
        }
        catch
        {
            // Ignore transient decode/network errors
        }
    }
}
