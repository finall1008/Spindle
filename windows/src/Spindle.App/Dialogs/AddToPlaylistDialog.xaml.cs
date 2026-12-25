using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Spindle.Core.Models;
using Windows.System;

namespace Spindle.App.Dialogs;

public sealed class PlaylistPickerItem
{
    public Playlist Playlist { get; }
    public string Name => Playlist.Name;
    public IReadOnlyList<Track> Tracks { get; }
    public string CountText { get; }
    public Visibility AlreadyContainsVisibility { get; }

    public PlaylistPickerItem(Playlist playlist, IReadOnlyList<Track> tracks, int trackCount, bool alreadyContains)
    {
        Playlist = playlist;
        Tracks = tracks;
        CountText = $"{trackCount} 首";
        AlreadyContainsVisibility = alreadyContains ? Visibility.Visible : Visibility.Collapsed;
    }
}

public sealed partial class AddToPlaylistDialog : ContentDialog
{
    private readonly IReadOnlyList<Track> _tracks;
    private bool _busy;

    public AddToPlaylistDialog(IReadOnlyList<Track> tracks)
    {
        _tracks = tracks ?? [];
        InitializeComponent();
        Title = $"添加到歌单（{_tracks.Count} 首）";
        PopulatePlaylists();
    }

    private void PopulatePlaylists()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var items = new List<PlaylistPickerItem>();
        foreach (var pl in app.Library.Snapshot.Playlists)
        {
            var ids = app.Library.PlaylistTrackIds(pl.Id);
            var plTracks = app.Library.GetTracks(ids);
            var alreadyContains = _tracks.Count == 1 && ids.Contains(_tracks[0].Id);
            items.Add(new PlaylistPickerItem(pl, plTracks, ids.Count, alreadyContains));
        }

        PlaylistsListView.ItemsSource = items;
        var empty = items.Count == 0;
        PlaylistsListView.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyHintText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNewNameTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateCreateButton();
    }

    private void UpdateCreateButton()
    {
        CreateAndAddButton.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(NewNameBox.Text);
    }

    private void OnNewNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && CreateAndAddButton.IsEnabled)
        {
            e.Handled = true;
            CreateAndAddAsync();
        }
    }

    private void OnCreateAndAddClick(object sender, RoutedEventArgs e)
    {
        CreateAndAddAsync();
    }

    private async void CreateAndAddAsync()
    {
        var app = AppModel.Current;
        var name = (NewNameBox.Text ?? "").Trim();
        if (app is null || string.IsNullOrEmpty(name) || _busy) return;

        _busy = true;
        NewNameBox.IsEnabled = false;
        UpdateCreateButton();
        try
        {
            _ = await app.Library.CreatePlaylistAsync(name, _tracks.Select(t => t.Id));
            Hide();
        }
        catch (Exception ex)
        {
            app.Library.Toast($"创建失败：{ex.Message}");
        }
        finally
        {
            _busy = false;
            NewNameBox.IsEnabled = true;
            UpdateCreateButton();
        }
    }

    private void OnPlaylistItemClick(object sender, ItemClickEventArgs e)
    {
        if (_busy || e.ClickedItem is not PlaylistPickerItem item) return;
        var app = AppModel.Current;
        if (app is null) return;

        app.Library.AddToPlaylist(item.Playlist.Id, _tracks.Select(t => t.Id));
        app.Library.Toast($"已添加到「{item.Playlist.Name}」");
        Hide();
    }
}
