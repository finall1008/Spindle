using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Spindle.App.Controls;
using Spindle.Core.Cache;
using Spindle.Core.Models;
using Spindle.Core.Sorting;
using Windows.UI;
using Windows.UI.Text;

namespace Spindle.App.Views;

public sealed record SongsCollectionArgs(
    string Title,
    Func<IReadOnlyList<Track>> TracksProvider,
    TrackSortKey DefaultSort = TrackSortKey.Title,
    bool DefaultDescending = false);

public sealed class SongRowItem : INotifyPropertyChanged
{
    private static readonly SolidColorBrush HeartPinkBrush = new(Color.FromArgb(255, 236, 72, 153));
    private static readonly SolidColorBrush ErrorRedBrush = new(Color.FromArgb(255, 239, 68, 68));

    private Track _track;
    private bool _isCurrent;
    private bool _isPlaying;
    private DownloadStatus? _downloadStatus;
    private ElementTheme _theme;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Track Track => _track;
    public string TrackId => _track.Id;
    public string ArtItemId => _track.EffectiveArtItemId;
    public string? ArtTag => _track.EffectiveArtTag;
    public string Name => _track.Name;
    public string AudioSpec => _track.AudioSpecSummary;
    public Visibility AudioSpecVisibility =>
        !string.IsNullOrEmpty(_track.Codec) && !string.IsNullOrEmpty(_track.AudioSpecSummary)
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string ArtistDisplay => string.IsNullOrEmpty(_track.ArtistText) ? "未知艺术家" : _track.ArtistText;
    public string Album => _track.Album;
    public string PlayCountDisplay => _track.PlayCount > 0 ? _track.PlayCount.ToString() : "—";
    public string DurationDisplay => Formatters.Duration(_track.DurationMs);

    public Visibility PlayingIconVisibility => _isCurrent ? Visibility.Visible : Visibility.Collapsed;
    public string PlayingGlyph => _isPlaying ? "\uE767" : "\uE769";
    public FontWeight TitleFontWeight => _isCurrent
        ? Microsoft.UI.Text.FontWeights.SemiBold
        : Microsoft.UI.Text.FontWeights.Normal;
    public Brush TitleForeground => _isCurrent
        ? App.ResolveThemeBrush(_theme, "AccentTextFillColorPrimaryBrush")
        : App.ResolveThemeBrush(_theme, "TextFillColorPrimaryBrush");

    public string FavoriteGlyph => _track.Favorite ? "\uEB52" : "\uEB51";
    public Brush FavoriteForeground => _track.Favorite
        ? HeartPinkBrush
        : App.ResolveThemeBrush(_theme, "TextFillColorSecondaryBrush");
    public double FavoriteOpacity => _track.Favorite ? 1.0 : 0.45;

    public Visibility DownloadBadgeVisibility => _downloadStatus is not null ? Visibility.Visible : Visibility.Collapsed;
    public string DownloadGlyph => _downloadStatus?.Kind switch
    {
        DownloadStatusKind.Done => "\uE896",
        DownloadStatusKind.Running => "\uE896",
        DownloadStatusKind.Queued => "\uE823",
        DownloadStatusKind.Failed => "\uE783",
        _ => "\uE896"
    };
    public string DownloadText => _downloadStatus?.Kind == DownloadStatusKind.Running
        ? $"{(int)Math.Round(Math.Clamp(_downloadStatus.Progress, 0, 1) * 100)}%"
        : "";
    public Brush DownloadForeground => _downloadStatus?.Kind switch
    {
        DownloadStatusKind.Running => App.ResolveThemeBrush(_theme, "AccentTextFillColorPrimaryBrush"),
        DownloadStatusKind.Failed => ErrorRedBrush,
        _ => App.ResolveThemeBrush(_theme, "TextFillColorSecondaryBrush")
    };
    public string DownloadToolTip => _downloadStatus?.Kind switch
    {
        DownloadStatusKind.Done => "已离线下载",
        DownloadStatusKind.Running => $"正在离线下载（{(int)Math.Round(Math.Clamp(_downloadStatus.Progress, 0, 1) * 100)}%）",
        DownloadStatusKind.Queued => "排队下载中",
        DownloadStatusKind.Failed => $"下载失败：{_downloadStatus.ErrorMessage}",
        _ => ""
    };

    public SongRowItem(Track track, bool isCurrent, bool isPlaying, DownloadStatus? downloadStatus, ElementTheme theme)
    {
        _track = track;
        _isCurrent = isCurrent;
        _isPlaying = isPlaying;
        _downloadStatus = downloadStatus;
        _theme = theme;
    }

    public void RefreshThemeBrushes(ElementTheme theme)
    {
        _theme = theme;
        OnPropertyChanged(nameof(TitleForeground));
        OnPropertyChanged(nameof(FavoriteForeground));
        OnPropertyChanged(nameof(DownloadForeground));
    }

    public void UpdatePlaybackState(bool isCurrent, bool isPlaying)
    {
        if (_isCurrent == isCurrent && _isPlaying == isPlaying) return;
        _isCurrent = isCurrent;
        _isPlaying = isPlaying;
        OnPropertyChanged(nameof(PlayingIconVisibility));
        OnPropertyChanged(nameof(PlayingGlyph));
        OnPropertyChanged(nameof(TitleFontWeight));
        OnPropertyChanged(nameof(TitleForeground));
    }

    public void UpdateDownloadState(DownloadStatus? status)
    {
        if (Equals(_downloadStatus, status)) return;
        _downloadStatus = status;
        OnPropertyChanged(nameof(DownloadBadgeVisibility));
        OnPropertyChanged(nameof(DownloadGlyph));
        OnPropertyChanged(nameof(DownloadText));
        OnPropertyChanged(nameof(DownloadForeground));
        OnPropertyChanged(nameof(DownloadToolTip));
    }

    public void UpdateTrack(Track fresh)
    {
        if (Equals(_track, fresh)) return;
        _track = fresh;
        OnPropertyChanged(nameof(Track));
        OnPropertyChanged(nameof(ArtItemId));
        OnPropertyChanged(nameof(ArtTag));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(AudioSpec));
        OnPropertyChanged(nameof(AudioSpecVisibility));
        OnPropertyChanged(nameof(ArtistDisplay));
        OnPropertyChanged(nameof(Album));
        OnPropertyChanged(nameof(PlayCountDisplay));
        OnPropertyChanged(nameof(DurationDisplay));
        OnPropertyChanged(nameof(FavoriteGlyph));
        OnPropertyChanged(nameof(FavoriteForeground));
        OnPropertyChanged(nameof(FavoriteOpacity));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed partial class SongsCollectionPage : Page
{
    private SongsCollectionArgs? _args;
    private TrackSortKey _sortKey = TrackSortKey.Title;
    private bool _descending;
    private string _filterText = "";
    private bool _subscribed;

    private List<Track> _displayedTracks = [];
    private List<SongRowItem> _rows = [];
    private Dictionary<string, SongRowItem> _rowById = new(StringComparer.Ordinal);
    private string? _lastCurrentTrackId;
    private bool _hadDownloadStates;

    public SongsCollectionPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateColumnHeaders();
        var theme = App.GetEffectiveTheme(this);
        foreach (var row in _rows)
        {
            row.RefreshThemeBrushes(theme);
        }
    }

    public void Configure(SongsCollectionArgs args)
    {
        _args = args;
        _sortKey = args.DefaultSort;
        _descending = args.DefaultDescending;
        _filterText = "";
        if (FilterBox is not null)
        {
            FilterBox.Text = "";
        }
        RebuildSortMenu();
        RefreshList();
    }

    public void Configure(
        string title,
        Func<IReadOnlyList<Track>> tracksProvider,
        TrackSortKey defaultSort = TrackSortKey.Title,
        bool defaultDescending = false) =>
        Configure(new SongsCollectionArgs(title, tracksProvider, defaultSort, defaultDescending));

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is SongsCollectionArgs args)
        {
            Configure(args);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Library.LibraryChanged += RefreshList;
            app.Player.TrackChanged += RefreshPlaybackIndicators;
            app.Player.StateChanged += RefreshPlaybackIndicators;
            app.Cache.StateChanged += RefreshDownloadIndicators;
        }
        RebuildSortMenu();
        RefreshList();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Library.LibraryChanged -= RefreshList;
            app.Player.TrackChanged -= RefreshPlaybackIndicators;
            app.Player.StateChanged -= RefreshPlaybackIndicators;
            app.Cache.StateChanged -= RefreshDownloadIndicators;
        }
    }

    private void RebuildSortMenu()
    {
        SortMenuFlyout.Items.Clear();
        foreach (var key in Enum.GetValues<TrackSortKey>())
        {
            var capturedKey = key;
            var isSelected = _sortKey == capturedKey;
            var item = new MenuFlyoutItem
            {
                Text = capturedKey.Label()
            };
            if (isSelected)
            {
                item.Icon = new FontIcon
                {
                    Glyph = capturedKey == TrackSortKey.Random
                        ? "\uE73E"
                        : (_descending ? "\uE74B" : "\uE74A")
                };
            }
            item.Click += (_, _) => SelectSortKey(capturedKey);
            SortMenuFlyout.Items.Add(item);
        }

        SortButtonText.Text = _sortKey == TrackSortKey.Random
            ? _sortKey.Label()
            : $"{_sortKey.Label()}{(_descending ? " ↓" : " ↑")}";

        UpdateColumnHeaders();
    }

    private void UpdateColumnHeaders()
    {
        var accent = App.ResolveThemeBrush(this, "AccentTextFillColorPrimaryBrush");
        var secondary = App.ResolveThemeBrush(this, "TextFillColorSecondaryBrush");

        void StyleCol(TextBlock tb, string label, TrackSortKey key)
        {
            if (_sortKey == key)
            {
                tb.Text = $"{label} {(_descending ? "↓" : "↑")}";
                tb.Foreground = accent;
            }
            else
            {
                tb.Text = label;
                tb.Foreground = secondary;
            }
        }

        StyleCol(ColTitleText, "歌曲", TrackSortKey.Title);
        StyleCol(ColArtistText, "艺术家", TrackSortKey.Artist);
        StyleCol(ColAlbumText, "专辑", TrackSortKey.Album);
        StyleCol(ColPlayCountText, "播放", TrackSortKey.PlayCount);
        StyleCol(ColDurationText, "时长", TrackSortKey.Duration);
    }

    private void SelectSortKey(TrackSortKey key)
    {
        if (_sortKey == key)
        {
            if (key != TrackSortKey.Random)
            {
                _descending = !_descending;
            }
        }
        else
        {
            _sortKey = key;
            _descending = key is TrackSortKey.DateAdded
                or TrackSortKey.PlayCount
                or TrackSortKey.LastPlayed
                or TrackSortKey.Year;
        }
        RebuildSortMenu();
        RefreshList();
    }

    private void RefreshList()
    {
        var app = AppModel.Current;
        if (app is null) return;

        TitleText.Text = _args?.Title ?? "歌曲";

        IReadOnlyList<Track> source = _args?.TracksProvider() ?? [];
        var q = _filterText.Trim();
        IEnumerable<Track> filtered = string.IsNullOrEmpty(q)
            ? source
            : source.Where(t =>
                t.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || t.ArtistText.Contains(q, StringComparison.OrdinalIgnoreCase)
                || t.Album.Contains(q, StringComparison.OrdinalIgnoreCase)
                || t.Path.Contains(q, StringComparison.OrdinalIgnoreCase));

        _displayedTracks = filtered.SortedBy(_sortKey, _descending);

        long totalMs = 0;
        foreach (var t in _displayedTracks) totalMs += t.DurationMs;

        SubtitleText.Text = $"{_displayedTracks.Count} 首歌曲 · {Formatters.TotalDuration(totalMs)}";
        PlayAllButton.IsEnabled = _displayedTracks.Count > 0;
        ShuffleButton.IsEnabled = _displayedTracks.Count > 0;

        var isEmpty = _displayedTracks.Count == 0;
        EmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        ColumnHeaderBar.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        TracksListView.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;

        var curId = app.Player.CurrentTrack?.Id;
        var isPlaying = app.Player.IsPlaying;
        var dlStates = app.Cache.DownloadStates;
        _lastCurrentTrackId = curId;

        var theme = App.GetEffectiveTheme(this);
        var rows = new List<SongRowItem>(_displayedTracks.Count);
        var map = new Dictionary<string, SongRowItem>(_displayedTracks.Count, StringComparer.Ordinal);
        foreach (var track in _displayedTracks)
        {
            dlStates.TryGetValue(track.Id, out var status);
            var isCur = curId is not null && string.Equals(curId, track.Id, StringComparison.Ordinal);
            var row = new SongRowItem(track, isCur, isCur && isPlaying, status, theme);
            rows.Add(row);
            map[track.Id] = row;
        }

        _rows = rows;
        _rowById = map;
        TracksListView.ItemsSource = _rows;
    }

    private void RefreshPlaybackIndicators()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var newId = app.Player.CurrentTrack?.Id;
        var isPlaying = app.Player.IsPlaying;

        if (_lastCurrentTrackId is not null &&
            _lastCurrentTrackId != newId &&
            _rowById.TryGetValue(_lastCurrentTrackId, out var prevRow))
        {
            prevRow.UpdatePlaybackState(false, false);
        }

        if (newId is not null && _rowById.TryGetValue(newId, out var curRow))
        {
            curRow.UpdatePlaybackState(true, isPlaying);
        }

        _lastCurrentTrackId = newId;
    }

    private void RefreshDownloadIndicators()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var dlStates = app.Cache.DownloadStates;
        if (dlStates.Count == 0 && !_hadDownloadStates) return;
        _hadDownloadStates = dlStates.Count > 0;

        foreach (var row in _rows)
        {
            dlStates.TryGetValue(row.TrackId, out var status);
            row.UpdateDownloadState(status);
        }
    }

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        _filterText = FilterBox.Text ?? "";
        RefreshList();
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        if (_displayedTracks.Count > 0)
        {
            AppModel.Current?.Player.Play(_displayedTracks, 0);
        }
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (_displayedTracks.Count > 0)
        {
            AppModel.Current?.Player.PlayShuffled(_displayedTracks);
        }
    }

    private void OnHeaderTitleClick(object sender, RoutedEventArgs e) => SelectSortKey(TrackSortKey.Title);
    private void OnHeaderArtistClick(object sender, RoutedEventArgs e) => SelectSortKey(TrackSortKey.Artist);
    private void OnHeaderAlbumClick(object sender, RoutedEventArgs e) => SelectSortKey(TrackSortKey.Album);
    private void OnHeaderPlayCountClick(object sender, RoutedEventArgs e) => SelectSortKey(TrackSortKey.PlayCount);
    private void OnHeaderDurationClick(object sender, RoutedEventArgs e) => SelectSortKey(TrackSortKey.Duration);

    private void OnRowFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string trackId } &&
            AppModel.Current is { } app &&
            app.Library.Snapshot.Tracks.TryGetValue(trackId, out var track))
        {
            app.Library.SetFavorite(trackId, !track.Favorite);
        }
    }

    private void OnListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && IsInsideButton(src)) return;
        var row = FindRowItem(e.OriginalSource as DependencyObject);
        if (row is null) return;

        var idx = _rows.IndexOf(row);
        if (idx >= 0)
        {
            AppModel.Current?.Player.Play(_displayedTracks, idx);
        }
    }

    private void OnListRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var clickedRow = FindRowItem(e.OriginalSource as DependencyObject);
        if (clickedRow is null) return;
        e.Handled = true;

        if (!TracksListView.SelectedItems.Contains(clickedRow))
        {
            TracksListView.SelectedItems.Clear();
            TracksListView.SelectedItems.Add(clickedRow);
        }

        var selectedSet = new HashSet<SongRowItem>(TracksListView.SelectedItems.OfType<SongRowItem>());
        var orderedSelected = _rows.Where(r => selectedSet.Contains(r)).Select(r => r.Track).ToList();
        if (orderedSelected.Count == 0) return;

        var clickedIndex = _rows.IndexOf(clickedRow);
        Action? onPlaySingle = orderedSelected.Count == 1 && clickedIndex >= 0
            ? () => AppModel.Current?.Player.Play(_displayedTracks, clickedIndex)
            : null;

        var flyout = TrackContextMenuHelper.BuildForTracks(orderedSelected, onPlaySingle);
        flyout.ShowAt(TracksListView, e.GetPosition(TracksListView));
    }

    private static SongRowItem? FindRowItem(DependencyObject? source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is FrameworkElement { DataContext: SongRowItem row })
            {
                return row;
            }
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private static bool IsInsideButton(DependencyObject source)
    {
        var cur = source;
        while (cur is not null)
        {
            if (cur is Button) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }
}
