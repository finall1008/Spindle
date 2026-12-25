using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Spindle.Core.Models;
using Windows.UI;
using Windows.UI.Text;

namespace Spindle.App.Controls;

public sealed class QueueTrackItem : INotifyPropertyChanged
{
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    private static readonly SolidColorBrush DarkActiveRowBrush = new(Color.FromArgb(26, 255, 255, 255));
    private static readonly SolidColorBrush DarkPrimaryBrush = new(Colors.White);
    private static readonly SolidColorBrush DarkSecondaryBrush = new(Color.FromArgb(165, 255, 255, 255));

    private Track _track;
    private int _queueIndex;
    private bool _isCurrent;
    private bool _isDarkOverlay;

    public event PropertyChangedEventHandler? PropertyChanged;

    public QueueTrackItem(Track track, int queueIndex, bool isCurrent, bool isDarkOverlay)
    {
        _track = track;
        _queueIndex = queueIndex;
        _isCurrent = isCurrent;
        _isDarkOverlay = isDarkOverlay;
    }

    public Track Track => _track;
    public int QueueIndex => _queueIndex;
    public bool IsCurrent => _isCurrent;

    public string Name => _track.Name;
    public string ArtistText => string.IsNullOrEmpty(_track.ArtistText) ? _track.Album : _track.ArtistText;
    public string ArtItemId => _track.EffectiveArtItemId;
    public string? ArtTag => _track.EffectiveArtTag;

    public FontWeight TitleWeight => _isCurrent ? FontWeights.SemiBold : FontWeights.Normal;

    public Brush TitleForeground
    {
        get
        {
            if (_isCurrent)
            {
                return GetResourceBrush("AccentTextFillColorPrimaryBrush", DarkPrimaryBrush);
            }
            return _isDarkOverlay
                ? DarkPrimaryBrush
                : GetResourceBrush("TextFillColorPrimaryBrush", DarkPrimaryBrush);
        }
    }

    public Brush SubtitleForeground =>
        _isDarkOverlay
            ? DarkSecondaryBrush
            : GetResourceBrush("TextFillColorSecondaryBrush", DarkSecondaryBrush);

    public Brush RowBackground
    {
        get
        {
            if (!_isCurrent) return TransparentBrush;
            return _isDarkOverlay
                ? DarkActiveRowBrush
                : GetResourceBrush("SubtleFillColorSecondaryBrush", DarkActiveRowBrush);
        }
    }

    public void Update(Track track, int queueIndex, bool isCurrent, bool isDarkOverlay)
    {
        var trackChanged = !ReferenceEquals(_track, track);
        var currentChanged = _isCurrent != isCurrent;
        var darkChanged = _isDarkOverlay != isDarkOverlay;

        _track = track;
        _queueIndex = queueIndex;
        _isCurrent = isCurrent;
        _isDarkOverlay = isDarkOverlay;

        if (trackChanged)
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(ArtistText));
            OnPropertyChanged(nameof(ArtItemId));
            OnPropertyChanged(nameof(ArtTag));
        }
        if (currentChanged || darkChanged)
        {
            OnPropertyChanged(nameof(TitleWeight));
            OnPropertyChanged(nameof(TitleForeground));
            OnPropertyChanged(nameof(SubtitleForeground));
            OnPropertyChanged(nameof(RowBackground));
        }
    }

    public void RefreshBrushes(bool isDarkOverlay)
    {
        _isDarkOverlay = isDarkOverlay;
        OnPropertyChanged(nameof(TitleForeground));
        OnPropertyChanged(nameof(SubtitleForeground));
        OnPropertyChanged(nameof(RowBackground));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static Brush GetResourceBrush(string key, Brush fallback)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var val) == true && val is Brush brush)
        {
            return brush;
        }
        return fallback;
    }
}

public sealed partial class QueuePaneView : UserControl
{
    public static readonly DependencyProperty IsDarkOverlayProperty =
        DependencyProperty.Register(
            nameof(IsDarkOverlay),
            typeof(bool),
            typeof(QueuePaneView),
            new PropertyMetadata(false, OnIsDarkOverlayChanged));

    public bool IsDarkOverlay
    {
        get => (bool)GetValue(IsDarkOverlayProperty);
        set => SetValue(IsDarkOverlayProperty, value);
    }

    private ObservableCollection<QueueTrackItem> _items = [];
    private bool _subscribed;
    private bool _isSyncingCollection;
    private bool _needsRefresh = true;
    private int _lastCurrentIndex = -1;
    private int? _pendingReorderFromIndex;
    private QueueTrackItem? _pendingReorderItem;

    private bool IsEffectivelyVisible =>
        IsLoaded && Visibility == Visibility.Visible && ActualHeight > 0 && ActualWidth > 0;

    public QueuePaneView()
    {
        InitializeComponent();
        QueueListView.ItemsSource = _items;
        _items.CollectionChanged += OnItemsCollectionChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
        ActualThemeChanged += (_, _) => ApplySurfaceStyle();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => RefreshIfNeeded());
    }

    public void RefreshIfNeeded()
    {
        if (_needsRefresh && IsEffectivelyVisible)
        {
            RefreshQueue();
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0 && e.NewSize.Width > 0 && _needsRefresh)
        {
            RefreshQueue();
        }
    }

    private static void OnIsDarkOverlayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is QueuePaneView view)
        {
            view.ApplySurfaceStyle();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Player.QueueChanged += RefreshQueue;
            app.Player.TrackChanged += RefreshQueue;
            app.Player.StateChanged += RefreshHeaderAndCurrent;
            app.Library.LibraryChanged += RefreshQueue;
        }

        ApplySurfaceStyle();
        RefreshQueue();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Player.QueueChanged -= RefreshQueue;
            app.Player.TrackChanged -= RefreshQueue;
            app.Player.StateChanged -= RefreshHeaderAndCurrent;
            app.Library.LibraryChanged -= RefreshQueue;
        }
    }

    private void ApplySurfaceStyle()
    {
        if (IsDarkOverlay)
        {
            HeaderTitleText.Foreground = new SolidColorBrush(Colors.White);
            SummaryText.Foreground = new SolidColorBrush(Color.FromArgb(165, 255, 255, 255));
            ClearUpcomingButton.Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255));
            HeaderDivider.Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
            EmptyIcon.Foreground = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255));
            EmptyText.Foreground = new SolidColorBrush(Color.FromArgb(165, 255, 255, 255));
        }
        else
        {
            HeaderTitleText.Foreground = GetResourceBrush("TextFillColorPrimaryBrush");
            SummaryText.Foreground = GetResourceBrush("TextFillColorSecondaryBrush");
            ClearUpcomingButton.Foreground = GetResourceBrush("TextFillColorSecondaryBrush");
            HeaderDivider.Background = GetResourceBrush("DividerStrokeColorDefaultBrush");
            EmptyIcon.Foreground = GetResourceBrush("TextFillColorTertiaryBrush");
            EmptyText.Foreground = GetResourceBrush("TextFillColorSecondaryBrush");
        }

        foreach (var item in _items)
        {
            item.RefreshBrushes(IsDarkOverlay);
        }
    }

    private void RefreshHeaderAndCurrent()
    {
        if (!IsEffectivelyVisible)
        {
            _needsRefresh = true;
            return;
        }

        if (_needsRefresh)
        {
            RefreshQueue();
            return;
        }

        var app = AppModel.Current;
        if (app is null) return;

        var player = app.Player;
        var tracks = player.QueueTracks;
        var currentIndex = player.Queue.CurrentIndex;

        UpdateHeader(tracks, currentIndex, player.Queue.ShuffleEnabled, player.Queue.TrackIds.Count);

        if (_items.Count != tracks.Count)
        {
            RefreshQueue();
            return;
        }

        if (_lastCurrentIndex >= 0 && _lastCurrentIndex < _items.Count && _lastCurrentIndex != currentIndex)
        {
            _items[_lastCurrentIndex].Update(tracks[_lastCurrentIndex], _lastCurrentIndex, false, IsDarkOverlay);
        }
        if (currentIndex >= 0 && currentIndex < _items.Count)
        {
            _items[currentIndex].Update(tracks[currentIndex], currentIndex, true, IsDarkOverlay);
        }
        _lastCurrentIndex = currentIndex;
    }

    private void RefreshQueue()
    {
        if (!IsEffectivelyVisible)
        {
            _needsRefresh = true;
            return;
        }

        var app = AppModel.Current;
        if (app is null) return;

        _needsRefresh = false;
        var player = app.Player;
        var tracks = player.QueueTracks;
        var currentIndex = player.Queue.CurrentIndex;

        UpdateHeader(tracks, currentIndex, player.Queue.ShuffleEnabled, player.Queue.TrackIds.Count);

        var isEmpty = tracks.Count == 0;
        EmptyPanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        QueueListView.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;

        _pendingReorderFromIndex = null;
        _pendingReorderItem = null;
        _isSyncingCollection = true;
        try
        {
            var canUpdateInPlace = _items.Count == tracks.Count;
            if (canUpdateInPlace)
            {
                for (int i = 0; i < tracks.Count; i++)
                {
                    if (_items[i].Track.Id != tracks[i].Id)
                    {
                        canUpdateInPlace = false;
                        break;
                    }
                }
            }

            if (canUpdateInPlace)
            {
                if (_lastCurrentIndex >= 0 && _lastCurrentIndex < _items.Count && _lastCurrentIndex != currentIndex)
                {
                    _items[_lastCurrentIndex].Update(tracks[_lastCurrentIndex], _lastCurrentIndex, false, IsDarkOverlay);
                }
                if (currentIndex >= 0 && currentIndex < _items.Count)
                {
                    _items[currentIndex].Update(tracks[currentIndex], currentIndex, true, IsDarkOverlay);
                }
            }
            else
            {
                var next = new List<QueueTrackItem>(tracks.Count);
                for (int i = 0; i < tracks.Count; i++)
                {
                    next.Add(new QueueTrackItem(tracks[i], i, i == currentIndex, IsDarkOverlay));
                }

                _items.CollectionChanged -= OnItemsCollectionChanged;
                _items = new ObservableCollection<QueueTrackItem>(next);
                _items.CollectionChanged += OnItemsCollectionChanged;
                QueueListView.ItemsSource = _items;
            }
            _lastCurrentIndex = currentIndex;
        }
        finally
        {
            _isSyncingCollection = false;
        }
    }

    private void UpdateHeader(List<Track> tracks, int currentIndex, bool shuffleEnabled, int rawQueueCount)
    {
        var hasUpcoming = currentIndex >= 0 && currentIndex < rawQueueCount && (currentIndex + 1) < rawQueueCount;
        ReshuffleButton.Visibility = shuffleEnabled ? Visibility.Visible : Visibility.Collapsed;
        ClearUpcomingButton.IsEnabled = hasUpcoming;

        if (tracks.Count == 0)
        {
            SummaryText.Text = "0 首曲目";
            return;
        }

        var start = Math.Clamp(currentIndex, 0, tracks.Count);
        var remainingCount = tracks.Count - start;
        long remainingMs = 0;
        for (int i = start; i < tracks.Count; i++)
        {
            remainingMs += tracks[i].DurationMs;
        }

        SummaryText.Text = $"共 {tracks.Count} 首 · 剩余 {remainingCount} 首 · {Formatters.TotalDuration(remainingMs)}";
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncingCollection) return;

        // WinUI 3 ListView drag-reorder executes Remove followed immediately by Add
        if (e.Action == NotifyCollectionChangedAction.Remove &&
            e.OldItems is { Count: 1 } &&
            e.OldItems[0] is QueueTrackItem removed)
        {
            _pendingReorderFromIndex = e.OldStartingIndex;
            _pendingReorderItem = removed;
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Add &&
            _pendingReorderFromIndex is int fromIndex &&
            e.NewItems is { Count: 1 } &&
            ReferenceEquals(e.NewItems[0], _pendingReorderItem))
        {
            var toIndex = e.NewStartingIndex;
            _pendingReorderFromIndex = null;
            _pendingReorderItem = null;

            if (fromIndex != toIndex)
            {
                // SpindleMove removes sourceIndices first and adjusts destination by removedBeforeDest
                var destination = toIndex > fromIndex ? toIndex + 1 : toIndex;
                DispatcherQueue.TryEnqueue(() =>
                {
                    AppModel.Current?.Player.MoveQueueItems([fromIndex], destination);
                });
            }
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Move && e.OldStartingIndex != e.NewStartingIndex)
        {
            var moveFrom = e.OldStartingIndex;
            var moveTo = e.NewStartingIndex;
            var destination = moveTo > moveFrom ? moveTo + 1 : moveTo;
            DispatcherQueue.TryEnqueue(() =>
            {
                AppModel.Current?.Player.MoveQueueItems([moveFrom], destination);
            });
            return;
        }

        _pendingReorderFromIndex = null;
        _pendingReorderItem = null;
    }

    private void OnReshuffleClick(object sender, RoutedEventArgs e) =>
        AppModel.Current?.Player.Reshuffle();

    private void OnClearUpcomingClick(object sender, RoutedEventArgs e) =>
        AppModel.Current?.Player.ClearUpcomingQueue();

    private void OnQueueItemDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QueueTrackItem item })
        {
            AppModel.Current?.Player.PlayAtQueueIndex(item.QueueIndex);
        }
    }

    private void OnQueueItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QueueTrackItem item } fe)
        {
            e.Handled = true;
            var flyout = TrackContextMenuHelper.BuildForTracks(
                [item.Track],
                onPlaySingle: () => AppModel.Current?.Player.PlayAtQueueIndex(item.QueueIndex));
            flyout.ShowAt(fe, e.GetPosition(fe));
        }
    }

    private void OnRemoveItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QueueTrackItem item })
        {
            AppModel.Current?.Player.RemoveQueueItem(item.QueueIndex);
        }
    }

    private static Brush GetResourceBrush(string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var val) == true && val is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(Colors.Gray);
    }
}
