import Foundation
import Observation
import SpindleCore
import SwiftUI

public enum SidebarItem: Hashable, Identifiable {
    case home
    case songs
    case albums
    case artists
    case genres
    case favorites
    case recentlyAdded
    case mostPlayed
    case recentlyPlayed
    case downloaded
    case smartPlaylist(String)
    case playlist(String)

    public var id: String {
        switch self {
        case .home: "home"
        case .songs: "songs"
        case .albums: "albums"
        case .artists: "artists"
        case .genres: "genres"
        case .favorites: "favorites"
        case .recentlyAdded: "recentlyAdded"
        case .mostPlayed: "mostPlayed"
        case .recentlyPlayed: "recentlyPlayed"
        case .downloaded: "downloaded"
        case .smartPlaylist(let id): "smart:\(id)"
        case .playlist(let id): "playlist:\(id)"
        }
    }
}

public enum DetailRoute: Hashable {
    case album(String)
    case artist(String)
    case genre(String)
}

public enum InspectorTab: String, CaseIterable, Identifiable {
    case lyrics = "歌词"
    case queue = "队列"
    public var id: String { rawValue }
}

@MainActor
@Observable
public final class AppModel {
    public let settings: SettingsStore
    public let client: EmbyClient
    public let library: LibraryRepository
    public let smartPlaylists: SmartPlaylistStore
    public let syncScheduler: SyncScheduler
    public let cache: AudioCacheManager
    public let artwork: ArtworkLoader
    public let player: AudioPlayerEngine

    public var selection: SidebarItem = .home {
        didSet { navigationPath = NavigationPath() }
    }
    public var navigationPath = NavigationPath()
    public var searchText: String = ""

    public var inspectorVisible: Bool = false
    public var inspectorTab: InspectorTab = .queue
    public var nowPlayingExpanded: Bool = false

    // Sheets
    public var addToPlaylistTracks: [Track]?
    public var editingTrack: Track?
    public var editingSmartPlaylist: SmartPlaylist?
    public var creatingSmartPlaylist: Bool = false
    public var creatingPlaylistSheet: Bool = false
    public var renamingPlaylist: Playlist?
    public var showingEqualizerSheet: Bool = false

    public var isLoggedIn: Bool {
        settings.session != nil
    }

    public init() {
        let settings = SettingsStore()
        let client = EmbyClient(deviceId: settings.deviceId)
        client.session = settings.session

        let library = LibraryRepository(directory: settings.appSupportDir, client: client)
        library.load()

        let smart = SmartPlaylistStore(directory: settings.appSupportDir)
        let sync = SyncScheduler(client: client, library: library, settings: settings)
        let cache = AudioCacheManager(directory: settings.appSupportDir, client: client, settings: settings)
        let artwork = ArtworkLoader(directory: settings.appSupportDir)
        let player = AudioPlayerEngine(
            directory: settings.appSupportDir,
            client: client,
            library: library,
            settings: settings,
            cache: cache,
            artwork: artwork
        )

        self.settings = settings
        self.client = client
        self.library = library
        self.smartPlaylists = smart
        self.syncScheduler = sync
        self.cache = cache
        self.artwork = artwork
        self.player = player

        if settings.session != nil {
            sync.start()
            cache.resumeDownloads()
        }
    }

    public func login(serverUrl: String, username: String, password: String) async throws {
        let session = try await client.login(serverUrl: serverUrl, user: username, password: password)
        client.session = session
        settings.session = session
        syncScheduler.start()
        cache.resumeDownloads()
        _ = await library.sync(full: true)
    }

    public func logout() {
        player.stopAndClear()
        syncScheduler.stop()
        Task { await client.logout() }
        client.session = nil
        settings.session = nil
        library.clear()
        cache.clearAllDownloads()
        selection = .home
    }

    public func openAlbum(_ albumId: String) {
        nowPlayingExpanded = false
        navigationPath.append(DetailRoute.album(albumId))
    }

    public func openArtist(_ artistId: String) {
        nowPlayingExpanded = false
        navigationPath.append(DetailRoute.artist(artistId))
    }

    public func openGenre(_ genre: String) {
        nowPlayingExpanded = false
        navigationPath.append(DetailRoute.genre(genre))
    }

    public func startInstantMix(for track: Track) {
        Task {
            do {
                let ids = try await library.instantMix(itemId: track.id)
                var seen = Set<String>([track.id])
                var rest: [Track] = []
                for candidate in library.tracks(for: ids) {
                    if seen.insert(candidate.id).inserted {
                        rest.append(candidate)
                    }
                }
                if rest.isEmpty {
                    library.toast("没有生成即时混音")
                } else {
                    let mixTracks = [track] + rest
                    player.play(tracks: mixTracks, startIndex: 0, shuffle: false)
                    library.toast("已开始即时混音（\(mixTracks.count) 首）")
                }
            } catch {
                library.toast("即时混音失败：\(error.localizedDescription)")
            }
        }
    }

    public func toggleInspector(_ tab: InspectorTab) {
        withAnimation(.snappy(duration: 0.22)) {
            if inspectorVisible && inspectorTab == tab {
                inspectorVisible = false
            } else {
                inspectorTab = tab
                inspectorVisible = true
            }
        }
    }

    public var preferredColorScheme: ColorScheme? {
        switch settings.appearanceMode {
        case .system: nil
        case .light: .light
        case .dark: .dark
        }
    }
}
