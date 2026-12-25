using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Spindle.App.Services;
using Spindle.Core.Audio;
using Spindle.Core.Cache;
using Spindle.Core.Library;
using Spindle.Core.Models;
using Spindle.Core.Network;
using Spindle.Core.Settings;

namespace Spindle.App;

public enum SidebarKind
{
    Home,
    Songs,
    Albums,
    Artists,
    Genres,
    Favorites,
    RecentlyAdded,
    MostPlayed,
    RecentlyPlayed,
    Downloaded,
    SmartPlaylist,
    Playlist,
    Settings
}

public sealed record SidebarItem(SidebarKind Kind, string? TargetId = null)
{
    public static SidebarItem Home { get; } = new(SidebarKind.Home);
    public static SidebarItem Songs { get; } = new(SidebarKind.Songs);
    public static SidebarItem Albums { get; } = new(SidebarKind.Albums);
    public static SidebarItem Artists { get; } = new(SidebarKind.Artists);
    public static SidebarItem Genres { get; } = new(SidebarKind.Genres);
    public static SidebarItem Favorites { get; } = new(SidebarKind.Favorites);
    public static SidebarItem RecentlyAdded { get; } = new(SidebarKind.RecentlyAdded);
    public static SidebarItem MostPlayed { get; } = new(SidebarKind.MostPlayed);
    public static SidebarItem RecentlyPlayed { get; } = new(SidebarKind.RecentlyPlayed);
    public static SidebarItem Downloaded { get; } = new(SidebarKind.Downloaded);
    public static SidebarItem Settings { get; } = new(SidebarKind.Settings);
    public static SidebarItem SmartPlaylist(string id) => new(SidebarKind.SmartPlaylist, id);
    public static SidebarItem Playlist(string id) => new(SidebarKind.Playlist, id);

    public string Key => TargetId is null ? Kind.ToString() : $"{Kind}:{TargetId}";
}

public enum DetailRouteKind
{
    Album,
    Artist,
    Genre
}

public sealed record DetailRoute(DetailRouteKind Kind, string Value)
{
    public static DetailRoute Album(string albumId) => new(DetailRouteKind.Album, albumId);
    public static DetailRoute Artist(string artistId) => new(DetailRouteKind.Artist, artistId);
    public static DetailRoute Genre(string genre) => new(DetailRouteKind.Genre, genre);
}

public enum InspectorTab
{
    Lyrics,
    Queue
}

/// <summary>
/// Central application state coordinator mirroring macOS Spindle <c>AppModel</c>.
/// </summary>
public sealed partial class AppModel : ObservableObject, IDisposable
{
    public static AppModel Current { get; private set; } = null!;

    public DispatcherQueue Dispatcher { get; }
    public SettingsStore Settings { get; }
    public EmbyClient Client { get; }
    public LibraryRepository Library { get; }
    public SmartPlaylistStore SmartPlaylists { get; }
    public SyncScheduler SyncScheduler { get; }
    public AudioCacheManager Cache { get; }
    public WinArtworkLoader Artwork { get; }
    public AudioPlayerEngine Player { get; }

    [ObservableProperty] public partial SidebarItem Selection { get; set; } = SidebarItem.Home;
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial bool InspectorVisible { get; set; }
    [ObservableProperty] public partial InspectorTab InspectorTab { get; set; } = InspectorTab.Queue;
    [ObservableProperty] public partial bool NowPlayingExpanded { get; set; }

    public bool IsLoggedIn => Settings.Session is not null;

    public ElementTheme RequestedTheme => Settings.AppearanceMode switch
    {
        AppearanceMode.Light => ElementTheme.Light,
        AppearanceMode.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default
    };

    // UI navigation & dialog request events
    public event Action? SessionChanged;
    public event Action? ThemeChanged;
    public event Action<DetailRoute>? DetailRequested;
    public event Action<IReadOnlyList<Track>>? AddToPlaylistRequested;
    public event Action<Track>? EditMetadataRequested;
    public event Action<SmartPlaylist?>? EditSmartPlaylistRequested;
    public event Action? CreatePlaylistRequested;
    public event Action<Playlist>? RenamePlaylistRequested;
    public event Action? EqualizerRequested;
    public event Action? SnapDesktopLyricsToTaskbarRequested;
    public event Action? ResetDesktopLyricsPositionRequested;

    public AppModel(DispatcherQueue dispatcher)
    {
        Current = this;
        Dispatcher = dispatcher;

        Action<Action> dispatchToUi = action =>
        {
            if (dispatcher.HasThreadAccess) action();
            else dispatcher.TryEnqueue(() => action());
        };

        Settings = new SettingsStore();
        Client = new EmbyClient(Settings.DeviceId);
        Client.Session = Settings.Session;

        Library = new LibraryRepository(Settings.AppDataDir, Client, dispatchToUi: dispatchToUi);
        Library.Load();

        SmartPlaylists = new SmartPlaylistStore(Settings.AppDataDir);
        SyncScheduler = new SyncScheduler(Client, Library, Settings);
        Cache = new AudioCacheManager(
            Settings.AppDataDir,
            streamUrlProvider: (id, bitrate) => Client.StreamUrl(id, bitrate),
            hasSessionProvider: () => Client.Session is not null,
            settings: Settings,
            dispatchToUi: dispatchToUi);
        Artwork = new WinArtworkLoader(Settings.AppDataDir);
        Player = new AudioPlayerEngine(
            Settings.AppDataDir,
            Client,
            Library,
            Settings,
            Cache,
            dispatchToUi: dispatchToUi);

        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsStore.AppearanceMode))
            {
                OnPropertyChanged(nameof(RequestedTheme));
                ThemeChanged?.Invoke();
            }
            else if (e.PropertyName == nameof(SettingsStore.Session))
            {
                OnPropertyChanged(nameof(IsLoggedIn));
                SessionChanged?.Invoke();
            }
        };

        if (Settings.Session is not null)
        {
            SyncScheduler.Start();
            Cache.ResumeDownloads();
        }
    }

    public async Task LoginAsync(string serverUrl, string username, string password)
    {
        var session = await Client.LoginAsync(serverUrl, username, password);
        Client.Session = session;
        Settings.Session = session;
        SyncScheduler.Start();
        Cache.ResumeDownloads();
        _ = await Library.SyncAsync(full: true);
    }

    public void Logout()
    {
        Player.StopAndClear();
        SyncScheduler.Stop();
        _ = Task.Run(async () =>
        {
            try { await Client.LogoutAsync(); } catch { }
        });
        Client.Session = null;
        Settings.Session = null;
        Library.Clear();
        Cache.ClearAllDownloads();
        NowPlayingExpanded = false;
        Selection = SidebarItem.Home;
    }

    public void OpenAlbum(string albumId)
    {
        NowPlayingExpanded = false;
        DetailRequested?.Invoke(DetailRoute.Album(albumId));
    }

    public void OpenArtist(string artistId)
    {
        NowPlayingExpanded = false;
        DetailRequested?.Invoke(DetailRoute.Artist(artistId));
    }

    public void OpenGenre(string genre)
    {
        NowPlayingExpanded = false;
        DetailRequested?.Invoke(DetailRoute.Genre(genre));
    }

    public void RequestAddToPlaylist(IReadOnlyList<Track> tracks) => AddToPlaylistRequested?.Invoke(tracks);
    public void RequestEditMetadata(Track track) => EditMetadataRequested?.Invoke(track);
    public void RequestEditSmartPlaylist(SmartPlaylist? existing) => EditSmartPlaylistRequested?.Invoke(existing);
    public void RequestCreatePlaylist() => CreatePlaylistRequested?.Invoke();
    public void RequestRenamePlaylist(Playlist playlist) => RenamePlaylistRequested?.Invoke(playlist);
    public void RequestEqualizer() => EqualizerRequested?.Invoke();
    public void RequestSnapDesktopLyricsToTaskbar() => SnapDesktopLyricsToTaskbarRequested?.Invoke();
    public void RequestResetDesktopLyricsPosition() => ResetDesktopLyricsPositionRequested?.Invoke();

    public async void StartInstantMix(Track track)
    {
        try
        {
            var ids = await Library.InstantMixAsync(track.Id);
            var seen = new HashSet<string>(StringComparer.Ordinal) { track.Id };
            var rest = new List<Track>();
            foreach (var candidate in Library.GetTracks(ids))
            {
                if (seen.Add(candidate.Id)) rest.Add(candidate);
            }
            if (rest.Count == 0)
            {
                Library.Toast("没有生成即时混音");
            }
            else
            {
                var mixTracks = new List<Track>(rest.Count + 1) { track };
                mixTracks.AddRange(rest);
                Player.Play(mixTracks, startIndex: 0, shuffle: false);
                Library.Toast($"已开始即时混音（{mixTracks.Count} 首）");
            }
        }
        catch (Exception ex)
        {
            Library.Toast($"即时混音失败：{ex.Message}");
        }
    }

    public void ToggleInspector(InspectorTab tab)
    {
        if (InspectorVisible && InspectorTab == tab)
        {
            InspectorVisible = false;
        }
        else
        {
            InspectorTab = tab;
            InspectorVisible = true;
        }
    }

    public void Dispose()
    {
        Player.Dispose();
        SyncScheduler.Dispose();
        Cache.Dispose();
        Artwork.Dispose();
        Client.Dispose();
    }
}
