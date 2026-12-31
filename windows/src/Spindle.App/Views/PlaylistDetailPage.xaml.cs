using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Spindle.App.Controls;
using Spindle.Core.Models;
using Spindle.Core.Sorting;

namespace Spindle.App.Views;

public sealed class PlaylistTrackRowItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isSelecting;

    public int Offset { get; }
    public int PlayIndex { get; }
    public string IndexLabel { get; }
    public Track Track { get; }
    public PlaylistItemContext PlaylistContext { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public bool IsSelecting
    {
        get => _isSelecting;
        set
        {
            if (_isSelecting == value) return;
            _isSelecting = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CheckboxVisibility));
        }
    }

    public Visibility CheckboxVisibility => _isSelecting ? Visibility.Visible : Visibility.Collapsed;

    public PlaylistTrackRowItem(int offset, int playIndex, Track track, string playlistId, bool isSelecting, bool isSelected)
    {
        Offset = offset;
        PlayIndex = playIndex;
        IndexLabel = (playIndex + 1).ToString();
        Track = track;
        PlaylistContext = new PlaylistItemContext(playlistId, offset);
        _isSelecting = isSelecting;
        _isSelected = isSelected;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed partial class PlaylistDetailPage : Page
{
    private ObservableCollection<PlaylistTrackRowItem> _visibleItems = new();
    private readonly HashSet<int> _selectedOffsets = new();
    private readonly Dictionary<TrackRowView, Action<Track>> _rowHandlers = new();

    private string _playlistId = "";
    private List<Track> _allTracks = [];
    private List<string> _lastTrackIds = [];
    private bool _isSelecting;
    private bool _canMove;
    private bool _subscribed;
    private bool _suppressCollectionReorder;
    private bool _syncingSelection;
    private int? _pendingDragRemoveIndex;

    public PlaylistDetailPage()
    {
        InitializeComponent();
        TracksListView.ItemsSource = _visibleItems;
        _visibleItems.CollectionChanged += OnVisibleItemsCollectionChanged;

        BuildSortFlyout();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string id && !string.IsNullOrEmpty(id))
        {
            if (!string.Equals(_playlistId, id, StringComparison.Ordinal))
            {
                _playlistId = id;
                _selectedOffsets.Clear();
                _isSelecting = false;
                FilterBox.Text = "";
            }
            RefreshView();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Library.LibraryChanged += RefreshView;
            app.Library.PendingChanged += RefreshView;
            app.Settings.PinnedPlaylistsChanged += RefreshPinState;
        }
        RefreshView();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Library.LibraryChanged -= RefreshView;
            app.Library.PendingChanged -= RefreshView;
            app.Settings.PinnedPlaylistsChanged -= RefreshPinState;
        }

        foreach (var (row, handler) in _rowHandlers)
        {
            row.PlayRequested -= handler;
        }
        _rowHandlers.Clear();
    }

    private Playlist? CurrentPlaylist =>
        AppModel.Current?.Library.Snapshot.Playlists.FirstOrDefault(p => p.Id == _playlistId);

    private void BuildSortFlyout()
    {
        SortFlyout.Items.Clear();
        foreach (var key in Enum.GetValues<TrackSortKey>())
        {
            var capturedKey = key;
            if (key == TrackSortKey.Random)
            {
                var item = new MenuFlyoutItem
                {
                    Text = "随机打乱",
                    Icon = new FontIcon { Glyph = "\uE8B1" }
                };
                item.Click += (_, _) => ConfirmSortAsync(TrackSortKey.Random, descending: false);
                SortFlyout.Items.Add(item);
            }
            else
            {
                var sub = new MenuFlyoutSubItem { Text = key.Label() };
                var asc = new MenuFlyoutItem { Text = "升序" };
                asc.Click += (_, _) => ConfirmSortAsync(capturedKey, descending: false);
                var desc = new MenuFlyoutItem { Text = "降序" };
                desc.Click += (_, _) => ConfirmSortAsync(capturedKey, descending: true);
                sub.Items.Add(asc);
                sub.Items.Add(desc);
                SortFlyout.Items.Add(sub);
            }
        }
    }

    private void RefreshView()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var playlist = CurrentPlaylist;
        if (playlist is null)
        {
            ContentHost.Visibility = Visibility.Collapsed;
            MissingStateHost.Visibility = Visibility.Visible;
            return;
        }

        ContentHost.Visibility = Visibility.Visible;
        MissingStateHost.Visibility = Visibility.Collapsed;

        var currentTrackIds = app.Library.PlaylistTrackIds(_playlistId);
        if (!currentTrackIds.SequenceEqual(_lastTrackIds))
        {
            _selectedOffsets.Clear();
            _lastTrackIds = currentTrackIds;
        }

        var trackMap = app.Library.Snapshot.Tracks;
        var indexed = new List<(int Offset, Track Track)>(currentTrackIds.Count);
        for (int i = 0; i < currentTrackIds.Count; i++)
        {
            if (trackMap.TryGetValue(currentTrackIds[i], out var t))
            {
                indexed.Add((i, t));
            }
        }

        _allTracks = indexed.Select(x => x.Track).ToList();

        // Header
        MosaicArt.Tracks = _allTracks;
        PlaylistTitleText.Text = playlist.Name;
        PendingSyncIcon.Visibility = app.Library.Pending.Playlists.ContainsKey(_playlistId)
            ? Visibility.Visible
            : Visibility.Collapsed;

        long totalMs = 0;
        foreach (var t in _allTracks) totalMs += t.DurationMs;
        StatsText.Text = $"{_allTracks.Count} 首 · {Formatters.TotalDuration(totalMs)}";

        // Toolbar buttons
        var hasTracks = _allTracks.Count > 0;
        PlayButton.IsEnabled = hasTracks;
        ShuffleButton.IsEnabled = hasTracks;
        SortButton.IsEnabled = _allTracks.Count >= 2;
        MultiSelectToggle.IsEnabled = hasTracks;
        if (!hasTracks && _isSelecting)
        {
            _isSelecting = false;
            _selectedOffsets.Clear();
        }
        UpdateMultiSelectButtonVisual();
        RefreshPinState();

        // Filtering
        var query = (FilterBox.Text ?? "").Trim();
        var isFiltered = query.Length > 0;
        _canMove = !isFiltered && indexed.Count == currentTrackIds.Count;

        TracksListView.CanReorderItems = _canMove;
        TracksListView.AllowDrop = _canMove;
        TracksListView.SelectionMode = _isSelecting
            ? ListViewSelectionMode.None
            : ListViewSelectionMode.Extended;

        var nextVisible = new List<PlaylistTrackRowItem>(indexed.Count);
        for (int playIdx = 0; playIdx < indexed.Count; playIdx++)
        {
            var (offset, track) = indexed[playIdx];
            if (isFiltered
                && !track.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !track.ArtistText.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !track.Album.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            nextVisible.Add(new PlaylistTrackRowItem(
                offset,
                playIdx,
                track,
                playlist.Id,
                _isSelecting,
                _selectedOffsets.Contains(offset)));
        }

        var visibleOffsets = new HashSet<int>(nextVisible.Select(x => x.Offset));
        _selectedOffsets.IntersectWith(visibleOffsets);

        _suppressCollectionReorder = true;
        _syncingSelection = true;
        try
        {
            _visibleItems.CollectionChanged -= OnVisibleItemsCollectionChanged;
            _visibleItems = new ObservableCollection<PlaylistTrackRowItem>(nextVisible);
            _visibleItems.CollectionChanged += OnVisibleItemsCollectionChanged;
            TracksListView.ItemsSource = _visibleItems;

            if (!_isSelecting && _selectedOffsets.Count > 0)
            {
                TracksListView.SelectedItems.Clear();
                foreach (var item in _visibleItems)
                {
                    if (_selectedOffsets.Contains(item.Offset))
                    {
                        TracksListView.SelectedItems.Add(item);
                    }
                }
            }
        }
        finally
        {
            _syncingSelection = false;
            _suppressCollectionReorder = false;
        }

        // Empty state
        var isEmpty = _visibleItems.Count == 0;
        TracksListView.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        EmptyStateHost.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        EmptySubtitleText.Text = isFiltered ? "没有匹配的曲目" : "右键任意歌曲即可添加到此歌单";

        UpdateBatchBar();
    }

    private void RefreshPinState()
    {
        var app = AppModel.Current;
        if (app is null) return;
        var pinned = app.Settings.IsPinned(_playlistId);
        PinIcon.Glyph = pinned ? "\uE840" : "\uE718";
        ToolTipService.SetToolTip(PinButton, pinned ? "取消固定" : "固定到首页");
    }

    private void UpdateMultiSelectButtonVisual()
    {
        MultiSelectToggle.IsChecked = _isSelecting;
        MultiSelectIcon.Glyph = _isSelecting ? "\uE73E" : "\uE762";
        ToolTipService.SetToolTip(MultiSelectToggle, _isSelecting ? "完成多选" : "批量选择");
    }

    private void UpdateBatchBar()
    {
        var count = _selectedOffsets.Count;
        var showBar = _visibleItems.Count > 0 && (_isSelecting || count > 1);
        BatchBar.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
        TracksListView.Padding = showBar
            ? new Thickness(12, 6, 12, 82)
            : new Thickness(12, 6, 12, 16);

        if (!showBar) return;

        var allSelected = _visibleItems.Count > 0 && count == _visibleItems.Count;
        SelectAllButton.Content = allSelected ? "取消全选" : "全选";
        SelectedCountText.Text = $"已选 {count} 首";
        RemoveSelectedText.Text = $"移除已选 {count} 首";
        RemoveSelectedButton.IsEnabled = count > 0;
    }

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshView();
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if (_allTracks.Count > 0)
        {
            AppModel.Current?.Player.Play(_allTracks, 0);
        }
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (_allTracks.Count > 0)
        {
            AppModel.Current?.Player.PlayShuffled(_allTracks);
        }
    }

    private void OnMultiSelectClick(object sender, RoutedEventArgs e)
    {
        if (_isSelecting)
        {
            _isSelecting = false;
            _selectedOffsets.Clear();
        }
        else
        {
            _isSelecting = true;
        }
        RefreshView();
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_playlistId))
        {
            AppModel.Current?.Settings.TogglePinned(_playlistId);
        }
    }

    private void OnMoreFlyoutOpening(object? sender, object e)
    {
        MoreFlyout.Items.Clear();
        var app = AppModel.Current;
        var playlist = CurrentPlaylist;
        if (app is null || playlist is null) return;

        var enqueueItem = new MenuFlyoutItem
        {
            Text = "全部加入播放队列",
            Icon = new FontIcon { Glyph = "\uE710" },
            IsEnabled = _allTracks.Count > 0
        };
        enqueueItem.Click += (_, _) =>
        {
            app.Player.EnqueueEnd(_allTracks);
            app.Library.Toast($"已将 {_allTracks.Count} 首曲目加入播放队列");
        };
        MoreFlyout.Items.Add(enqueueItem);

        var downloadItem = new MenuFlyoutItem
        {
            Text = "离线下载整张歌单",
            Icon = new FontIcon { Glyph = "\uE896" },
            IsEnabled = _allTracks.Count > 0
        };
        downloadItem.Click += (_, _) =>
        {
            app.Cache.Download(_allTracks);
            app.Library.Toast($"已开始离线下载「{playlist.Name}」");
        };
        MoreFlyout.Items.Add(downloadItem);

        var renameItem = new MenuFlyoutItem
        {
            Text = "重命名歌单…",
            Icon = new FontIcon { Glyph = "\uE70F" }
        };
        renameItem.Click += (_, _) => app.RequestRenamePlaylist(playlist);
        MoreFlyout.Items.Add(renameItem);

        if (playlist.CanDelete || !playlist.IsFileBacked)
        {
            MoreFlyout.Items.Add(new MenuFlyoutSeparator());
            var deleteItem = new MenuFlyoutItem
            {
                Text = "删除歌单…",
                Icon = new FontIcon { Glyph = "\uE74D" }
            };
            deleteItem.Click += (_, _) => ConfirmDeleteAsync(playlist);
            MoreFlyout.Items.Add(deleteItem);
        }
    }

    private async void ConfirmSortAsync(TrackSortKey key, bool descending)
    {
        var app = AppModel.Current;
        var playlist = CurrentPlaylist;
        if (app is null || playlist is null || XamlRoot is null) return;

        var title = key == TrackSortKey.Random
            ? "随机打乱歌单顺序？"
            : $"按「{key.Label()}」{(descending ? "降序" : "升序")}重排歌单？";

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = AppModel.Current?.RequestedTheme ?? ElementTheme.Default,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            Title = title,
            Content = "将按所选顺序直接改写 Emby 服务器 / .m3u8 文件中的歌单顺序。",
            PrimaryButtonText = "确认排序",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            _selectedOffsets.Clear();
            _isSelecting = false;
            app.Library.SortPlaylist(playlist.Id, key, descending);
        }
    }

    private async void ConfirmDeleteAsync(Playlist playlist)
    {
        var app = AppModel.Current;
        if (app is null || XamlRoot is null) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = AppModel.Current?.RequestedTheme ?? ElementTheme.Default,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            Title = $"删除歌单「{playlist.Name}」？",
            Content = "此操作会同步删除 Emby 服务器上的该歌单。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            try
            {
                await app.Library.DeletePlaylistAsync(playlist.Id);
                app.Selection = SidebarItem.Home;
            }
            catch (Exception ex)
            {
                app.Library.Toast($"删除失败：{ex.Message}");
            }
        }
    }

    private void OnTrackRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TrackRowView row || _rowHandlers.ContainsKey(row)) return;
        Action<Track> handler = _ => HandleTrackRowPlay(row);
        _rowHandlers[row] = handler;
        row.PlayRequested += handler;
    }

    private void OnTrackRowUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is TrackRowView row && _rowHandlers.Remove(row, out var handler))
        {
            row.PlayRequested -= handler;
        }
    }

    private void HandleTrackRowPlay(TrackRowView row)
    {
        if (row.Tag is not PlaylistTrackRowItem item) return;
        if (_isSelecting)
        {
            ToggleItemSelection(item);
        }
        else if (_allTracks.Count > 0)
        {
            AppModel.Current?.Player.Play(_allTracks, item.PlayIndex);
        }
    }

    private void OnTrackListItemClick(object sender, ItemClickEventArgs e)
    {
        if (_isSelecting && e.ClickedItem is PlaylistTrackRowItem item)
        {
            ToggleItemSelection(item);
        }
    }

    private void OnRowCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb && cb.Tag is PlaylistTrackRowItem item)
        {
            ToggleItemSelection(item);
        }
    }

    private void ToggleItemSelection(PlaylistTrackRowItem item)
    {
        if (!_selectedOffsets.Remove(item.Offset))
        {
            _selectedOffsets.Add(item.Offset);
        }
        item.IsSelected = _selectedOffsets.Contains(item.Offset);
        UpdateBatchBar();
    }

    private void OnTracksSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _isSelecting) return;

        _selectedOffsets.Clear();
        foreach (var obj in TracksListView.SelectedItems)
        {
            if (obj is PlaylistTrackRowItem item)
            {
                _selectedOffsets.Add(item.Offset);
            }
        }

        foreach (var item in _visibleItems)
        {
            item.IsSelected = _selectedOffsets.Contains(item.Offset);
        }
        UpdateBatchBar();
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        var allSelected = _visibleItems.Count > 0 && _selectedOffsets.Count == _visibleItems.Count;
        _selectedOffsets.Clear();
        if (!allSelected)
        {
            foreach (var item in _visibleItems)
            {
                _selectedOffsets.Add(item.Offset);
            }
        }

        _syncingSelection = true;
        try
        {
            if (!_isSelecting)
            {
                TracksListView.SelectedItems.Clear();
            }
            foreach (var item in _visibleItems)
            {
                var selected = _selectedOffsets.Contains(item.Offset);
                item.IsSelected = selected;
                if (!_isSelecting && selected)
                {
                    TracksListView.SelectedItems.Add(item);
                }
            }
        }
        finally
        {
            _syncingSelection = false;
        }
        UpdateBatchBar();
    }

    private void OnCancelSelectionClick(object sender, RoutedEventArgs e)
    {
        _selectedOffsets.Clear();
        _isSelecting = false;
        RefreshView();
    }

    private void OnRemoveSelectedClick(object sender, RoutedEventArgs e)
    {
        var app = AppModel.Current;
        if (app is null || _selectedOffsets.Count == 0) return;

        var positions = _selectedOffsets.ToList();
        var count = positions.Count;
        _selectedOffsets.Clear();
        _isSelecting = false;

        app.Library.RemoveFromPlaylist(_playlistId, positions);
        app.Library.Toast($"已从歌单移除 {count} 首曲目");
    }

    private void OnTracksDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (!_canMove)
        {
            e.Cancel = true;
            return;
        }
        _pendingDragRemoveIndex = null;
    }

    private void OnVisibleItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_suppressCollectionReorder || !_canMove) return;

        if (e.Action == NotifyCollectionChangedAction.Remove && e.OldStartingIndex >= 0)
        {
            _pendingDragRemoveIndex = e.OldStartingIndex;
        }
        else if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex >= 0 && _pendingDragRemoveIndex is int fromIdx)
        {
            var toIdx = e.NewStartingIndex;
            _pendingDragRemoveIndex = null;
            CommitReorder(fromIdx, toIdx);
        }
        else if (e.Action == NotifyCollectionChangedAction.Move && e.OldStartingIndex >= 0 && e.NewStartingIndex >= 0)
        {
            CommitReorder(e.OldStartingIndex, e.NewStartingIndex);
        }
    }

    private void CommitReorder(int fromIdx, int toIdx)
    {
        if (fromIdx == toIdx) return;
        var playlistId = _playlistId;
        var destination = toIdx > fromIdx ? toIdx + 1 : toIdx;

        DispatcherQueue.TryEnqueue(() =>
        {
            _selectedOffsets.Clear();
            AppModel.Current?.Library.MovePlaylistItems(playlistId, [fromIdx], destination);
        });
    }
}
