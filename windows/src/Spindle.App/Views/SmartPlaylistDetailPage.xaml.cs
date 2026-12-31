using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Spindle.App.Controls;
using Spindle.Core.Library;
using Spindle.Core.Models;

namespace Spindle.App.Views;

public sealed class SmartTrackRowItem
{
    public int Index { get; }
    public string IndexLabel { get; }
    public Track Track { get; }

    public SmartTrackRowItem(int index, Track track)
    {
        Index = index;
        IndexLabel = (index + 1).ToString();
        Track = track;
    }
}

public sealed partial class SmartPlaylistDetailPage : Page
{
    private readonly ObservableCollection<SmartTrackRowItem> _rows = new();
    private readonly Dictionary<TrackRowView, Action<Track>> _rowHandlers = new();

    private string _smartPlaylistId = "";
    private List<Track> _evaluatedTracks = [];
    private bool _savingToEmby;
    private bool _subscribed;

    public SmartPlaylistDetailPage()
    {
        InitializeComponent();
        TracksListView.ItemsSource = _rows;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string id && !string.IsNullOrEmpty(id))
        {
            _smartPlaylistId = id;
            RefreshView();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Library.LibraryChanged += RefreshView;
            app.SmartPlaylists.ItemsChanged += RefreshView;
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
            app.SmartPlaylists.ItemsChanged -= RefreshView;
            app.Settings.PinnedPlaylistsChanged -= RefreshPinState;
        }

        foreach (var (row, handler) in _rowHandlers)
        {
            row.PlayRequested -= handler;
        }
        _rowHandlers.Clear();
    }

    private SmartPlaylist? CurrentSmartPlaylist =>
        AppModel.Current?.SmartPlaylists.Items.FirstOrDefault(p => p.Id == _smartPlaylistId);

    private string PinKey => $"smart:{_smartPlaylistId}";

    private void RefreshView()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var sp = CurrentSmartPlaylist;
        if (sp is null)
        {
            ContentHost.Visibility = Visibility.Collapsed;
            MissingStateHost.Visibility = Visibility.Visible;
            return;
        }

        ContentHost.Visibility = Visibility.Visible;
        MissingStateHost.Visibility = Visibility.Collapsed;

        _evaluatedTracks = sp.Evaluate(app.Library.Snapshot.Tracks.Values);

        MosaicArt.Tracks = _evaluatedTracks;
        TitleText.Text = sp.Name;

        long totalMs = 0;
        foreach (var t in _evaluatedTracks) totalMs += t.DurationMs;
        StatsText.Text = $"{_evaluatedTracks.Count} 首 · {Formatters.TotalDuration(totalMs)}";

        var hasTracks = _evaluatedTracks.Count > 0;
        PlayButton.IsEnabled = hasTracks;
        ShuffleButton.IsEnabled = hasTracks;
        DownloadAllButton.IsEnabled = hasTracks;
        SaveAsPlaylistButton.IsEnabled = hasTracks && !_savingToEmby;
        RefreshPinState();

        _rows.Clear();
        for (int i = 0; i < _evaluatedTracks.Count; i++)
        {
            _rows.Add(new SmartTrackRowItem(i, _evaluatedTracks[i]));
        }

        TracksListView.Visibility = hasTracks ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateHost.Visibility = hasTracks ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshPinState()
    {
        var app = AppModel.Current;
        if (app is null) return;
        var pinned = app.Settings.IsPinned(PinKey);
        PinIcon.Glyph = pinned ? "\uE840" : "\uE718";
        ToolTipService.SetToolTip(PinButton, pinned ? "取消固定" : "固定到首页");
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if (_evaluatedTracks.Count > 0)
        {
            AppModel.Current?.Player.Play(_evaluatedTracks, 0);
        }
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (_evaluatedTracks.Count > 0)
        {
            AppModel.Current?.Player.PlayShuffled(_evaluatedTracks);
        }
    }

    private void OnEditRulesClick(object sender, RoutedEventArgs e)
    {
        if (CurrentSmartPlaylist is { } sp)
        {
            AppModel.Current?.RequestEditSmartPlaylist(sp);
        }
    }

    private void OnDownloadAllClick(object sender, RoutedEventArgs e)
    {
        var app = AppModel.Current;
        var sp = CurrentSmartPlaylist;
        if (app is null || sp is null || _evaluatedTracks.Count == 0) return;

        app.Cache.Download(_evaluatedTracks);
        app.Library.Toast($"已开始离线下载「{sp.Name}」（{_evaluatedTracks.Count} 首）");
    }

    private async void OnSaveAsPlaylistClick(object sender, RoutedEventArgs e)
    {
        var app = AppModel.Current;
        var sp = CurrentSmartPlaylist;
        if (app is null || sp is null || _savingToEmby || _evaluatedTracks.Count == 0) return;

        _savingToEmby = true;
        SaveAsPlaylistButton.IsEnabled = false;
        try
        {
            var newId = await app.Library.CreatePlaylistAsync(sp.Name, _evaluatedTracks.Select(t => t.Id));
            app.Selection = SidebarItem.Playlist(newId);
        }
        catch (Exception ex)
        {
            app.Library.Toast($"保存失败：{ex.Message}");
        }
        finally
        {
            _savingToEmby = false;
            SaveAsPlaylistButton.IsEnabled = _evaluatedTracks.Count > 0;
        }
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_smartPlaylistId))
        {
            AppModel.Current?.Settings.TogglePinned(PinKey);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var app = AppModel.Current;
        var sp = CurrentSmartPlaylist;
        if (app is null || sp is null || XamlRoot is null) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = AppModel.Current?.RequestedTheme ?? ElementTheme.Default,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            Title = $"删除智能歌单「{sp.Name}」？",
            Content = "删除后将无法恢复该智能歌单的筛选规则。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            if (app.Settings.IsPinned(PinKey))
            {
                app.Settings.TogglePinned(PinKey);
            }
            app.SmartPlaylists.Delete(sp.Id);
            app.Selection = SidebarItem.Home;
        }
    }

    private void OnTrackRowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TrackRowView row || _rowHandlers.ContainsKey(row)) return;
        Action<Track> handler = _ =>
        {
            if (row.Tag is SmartTrackRowItem item && _evaluatedTracks.Count > 0)
            {
                AppModel.Current?.Player.Play(_evaluatedTracks, item.Index);
            }
        };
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
}
