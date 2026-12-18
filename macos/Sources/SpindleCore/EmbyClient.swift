import Foundation

public struct EmbyHttpException: LocalizedError, Sendable {
    public let code: Int
    public let detail: String

    public init(code: Int, detail: String) {
        self.code = code
        self.detail = detail
    }

    public var errorDescription: String? {
        "服务器返回 \(code)：\(detail)"
    }
}

public final class EmbyClient: @unchecked Sendable {
    private let sessionLock = NSLock()
    private var _session: ServerSession?

    public var session: ServerSession? {
        get { sessionLock.withLock { _session } }
        set { sessionLock.withLock { _session = newValue } }
    }

    public let deviceId: String
    public let deviceName: String
    public let version: String

    private let http: URLSession
    private let slowHttp: URLSession

    public init(deviceId: String, deviceName: String = Host.current().localizedName ?? "Mac", version: String = "1.0.0") {
        self.deviceId = deviceId
        self.deviceName = deviceName
        self.version = version

        let cfg = URLSessionConfiguration.default
        cfg.timeoutIntervalForRequest = 30
        cfg.timeoutIntervalForResource = 120
        self.http = URLSession(configuration: cfg)

        let slowCfg = URLSessionConfiguration.default
        slowCfg.timeoutIntervalForRequest = 180
        slowCfg.timeoutIntervalForResource = 240
        self.slowHttp = URLSession(configuration: slowCfg)
    }

    public static func normalizeServerUrl(_ input: String) -> String {
        var s = input.trimmingCharacters(in: .whitespacesAndNewlines)
        while s.hasSuffix("/") { s.removeLast() }
        if !s.hasPrefix("http://") && !s.hasPrefix("https://") {
            s = "https://\(s)"
        }
        if !s.lowercased().hasSuffix("/emby") {
            s = "\(s)/emby"
        }
        return s
    }

    private func authHeader(token: String?) -> String {
        let cleanName = deviceName.replacingOccurrences(of: "\"", with: "")
        var s = "MediaBrowser Client=\"Spindle\", Device=\"\(cleanName)\", DeviceId=\"\(deviceId)\", Version=\"\(version)\""
        if let token {
            s += ", Token=\"\(token)\""
        }
        return s
    }

    private func requireSession() throws -> ServerSession {
        guard let s = session else {
            throw NSError(domain: "Spindle.Emby", code: -1, userInfo: [NSLocalizedDescriptionKey: "未登录"])
        }
        return s
    }

    private func makeURL(session: ServerSession, path: String, params: [String: String?] = [:]) throws -> URL {
        var base = session.baseUrl
        while base.hasSuffix("/") { base.removeLast() }
        let cleanPath = path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        guard var components = URLComponents(string: "\(base)/\(cleanPath)") else {
            throw NSError(domain: "Spindle.Emby", code: -2, userInfo: [NSLocalizedDescriptionKey: "无效服务器地址"])
        }
        let queryItems = params.compactMap { k, v -> URLQueryItem? in
            guard let v else { return nil }
            return URLQueryItem(name: k, value: v)
        }
        if !queryItems.isEmpty {
            components.queryItems = queryItems
        }
        guard let url = components.url else {
            throw NSError(domain: "Spindle.Emby", code: -2, userInfo: [NSLocalizedDescriptionKey: "无效请求地址"])
        }
        return url
    }

    private func send(_ request: URLRequest, slow: Bool = false) async throws -> Data {
        let client = slow ? slowHttp : http
        let (data, response) = try await client.data(for: request)
        guard let httpResp = response as? HTTPURLResponse else {
            throw NSError(domain: "Spindle.Emby", code: -3, userInfo: [NSLocalizedDescriptionKey: "无效网络响应"])
        }
        guard (200..<300).contains(httpResp.statusCode) else {
            let text = String(data: data, encoding: .utf8) ?? HTTPURLResponse.localizedString(forStatusCode: httpResp.statusCode)
            throw EmbyHttpException(code: httpResp.statusCode, detail: String(text.prefix(200)))
        }
        return data
    }

    private func getJSON(_ path: String, params: [String: String?] = [:]) async throws -> [String: Any] {
        let s = try requireSession()
        let url = try makeURL(session: s, path: path, params: params)
        var req = URLRequest(url: url)
        req.httpMethod = "GET"
        req.setValue(authHeader(token: s.token), forHTTPHeaderField: "X-Emby-Authorization")
        req.setValue(s.token, forHTTPHeaderField: "X-Emby-Token")
        let data = try await send(req)
        return (try JSONSerialization.jsonObject(with: data) as? [String: Any]) ?? [:]
    }

    @discardableResult
    private func postJSON(_ path: String, params: [String: String?] = [:], body: Any? = nil, slow: Bool = false) async throws -> [String: Any]? {
        let s = try requireSession()
        let url = try makeURL(session: s, path: path, params: params)
        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue(authHeader(token: s.token), forHTTPHeaderField: "X-Emby-Authorization")
        req.setValue(s.token, forHTTPHeaderField: "X-Emby-Token")
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let body {
            req.httpBody = try JSONSerialization.data(withJSONObject: body)
        } else {
            req.httpBody = Data()
        }
        let data = try await send(req, slow: slow)
        if data.isEmpty { return nil }
        return (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
    }

    private func deleteReq(_ path: String, params: [String: String?] = [:], slow: Bool = false) async throws {
        let s = try requireSession()
        let url = try makeURL(session: s, path: path, params: params)
        var req = URLRequest(url: url)
        req.httpMethod = "DELETE"
        req.setValue(authHeader(token: s.token), forHTTPHeaderField: "X-Emby-Authorization")
        req.setValue(s.token, forHTTPHeaderField: "X-Emby-Token")
        _ = try await send(req, slow: slow)
    }

    // MARK: - Auth

    public func login(serverUrl: String, user: String, password: String) async throws -> ServerSession {
        let normalized = Self.normalizeServerUrl(serverUrl)
        let probe = ServerSession(baseUrl: normalized, userId: "", userName: user, token: "")

        let infoUrl = try makeURL(session: probe, path: "System/Info/Public")
        let infoData: Data
        do {
            infoData = try await send(URLRequest(url: infoUrl))
        } catch {
            throw NSError(domain: "Spindle.Emby", code: -4, userInfo: [NSLocalizedDescriptionKey: "无法连接服务器：\(error.localizedDescription)"])
        }
        let info = (try? JSONSerialization.jsonObject(with: infoData) as? [String: Any]) ?? [:]

        let authUrl = try makeURL(session: probe, path: "Users/AuthenticateByName")
        var req = URLRequest(url: authUrl)
        req.httpMethod = "POST"
        req.setValue(authHeader(token: nil), forHTTPHeaderField: "X-Emby-Authorization")
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.httpBody = try JSONSerialization.data(withJSONObject: ["Username": user, "Pw": password])

        let authData = try await send(req)
        guard let o = try JSONSerialization.jsonObject(with: authData) as? [String: Any],
              let u = o["User"] as? [String: Any],
              let userId = u["Id"] as? String,
              let token = o["AccessToken"] as? String else {
            throw NSError(domain: "Spindle.Emby", code: -5, userInfo: [NSLocalizedDescriptionKey: "登录响应格式异常"])
        }

        return ServerSession(
            baseUrl: normalized,
            userId: userId,
            userName: (u["Name"] as? String) ?? user,
            token: token,
            serverName: (info["ServerName"] as? String) ?? "",
            serverId: (info["Id"] as? String) ?? ""
        )
    }

    public func logout() async {
        _ = try? await postJSON("Sessions/Logout")
    }

    // MARK: - Library

    private let trackFields = "Path,MediaSources,Genres,DateCreated,SortName,ProductionYear,ParentId,UserDataPlayCount,UserDataLastPlayedDate"

    public func fetchTracks(
        startIndex: Int,
        limit: Int,
        minDateLastSaved: String? = nil,
        minDateLastSavedForUser: String? = nil
    ) async throws -> (tracks: [Track], total: Int) {
        let s = try requireSession()
        let o = try await getJSON("Users/\(s.userId)/Items", params: [
            "IncludeItemTypes": "Audio",
            "Recursive": "true",
            "Fields": trackFields,
            "StartIndex": "\(startIndex)",
            "Limit": "\(limit)",
            "SortBy": "SortName",
            "EnableImageTypes": "Primary",
            "ImageTypeLimit": "1",
            "MinDateLastSaved": minDateLastSaved,
            "MinDateLastSavedForUser": minDateLastSavedForUser,
        ])
        let items = (o["Items"] as? [[String: Any]]) ?? []
        let total = (o["TotalRecordCount"] as? Int) ?? items.count
        return (items.compactMap(Self.parseTrack), total)
    }

    public func fetchTrackIds() async throws -> Set<String> {
        let s = try requireSession()
        let o = try await getJSON("Users/\(s.userId)/Items", params: [
            "IncludeItemTypes": "Audio",
            "Recursive": "true",
            "EnableImages": "false",
            "EnableUserData": "false",
            "Fields": "BasicSyncInfo",
        ])
        let items = (o["Items"] as? [[String: Any]]) ?? []
        return Set(items.compactMap { $0["Id"] as? String })
    }

    public func fetchTrack(itemId: String) async throws -> Track {
        let s = try requireSession()
        let o = try await getJSON("Users/\(s.userId)/Items/\(itemId)", params: ["Fields": trackFields])
        guard let t = Self.parseTrack(o) else {
            throw NSError(domain: "Spindle.Emby", code: -6, userInfo: [NSLocalizedDescriptionKey: "曲目解析失败"])
        }
        return t
    }

    public func fetchAlbums() async throws -> [Album] {
        let s = try requireSession()
        let o = try await getJSON("Users/\(s.userId)/Items", params: [
            "IncludeItemTypes": "MusicAlbum",
            "Recursive": "true",
            "Fields": "Genres,DateCreated,SortName,ProductionYear,ChildCount,CumulativeRunTimeTicks,UserDataPlayCount,UserDataLastPlayedDate",
            "EnableImageTypes": "Primary",
            "ImageTypeLimit": "1",
        ])
        let items = (o["Items"] as? [[String: Any]]) ?? []
        return items.compactMap { a in
            guard let id = a["Id"] as? String else { return nil }
            let userData = a["UserData"] as? [String: Any]
            let albumArtists = (a["AlbumArtists"] as? [[String: Any]]) ?? []
            let imageTags = a["ImageTags"] as? [String: Any]
            let ticks = Self.int64(a["CumulativeRunTimeTicks"]) ?? Self.int64(a["RunTimeTicks"]) ?? 0
            return Album(
                id: id,
                name: (a["Name"] as? String) ?? "",
                sortName: (a["SortName"] as? String) ?? (a["Name"] as? String) ?? "",
                albumArtist: (a["AlbumArtist"] as? String) ?? "",
                albumArtistId: albumArtists.first?["Id"] as? String,
                artists: (a["Artists"] as? [String]) ?? [],
                year: a["ProductionYear"] as? Int,
                genres: (a["Genres"] as? [String]) ?? [],
                dateCreated: Self.parseDateMs(a["DateCreated"] as? String),
                imageTag: imageTags?["Primary"] as? String,
                imageItemId: nil,
                trackCount: (a["ChildCount"] as? Int) ?? 0,
                durationMs: ticks / 10_000,
                favorite: (userData?["IsFavorite"] as? Bool) ?? false,
                playCount: (userData?["PlayCount"] as? Int) ?? 0,
                lastPlayed: Self.parseDateMs(userData?["LastPlayedDate"] as? String)
            )
        }
    }

    public func fetchArtists() async throws -> [Artist] {
        let s = try requireSession()
        let o = try await getJSON("Artists", params: [
            "UserId": s.userId,
            "Recursive": "true",
            "Fields": "SortName",
            "IncludeItemTypes": "Audio,MusicAlbum",
            "EnableImageTypes": "Primary",
            "ImageTypeLimit": "1",
        ])
        let items = (o["Items"] as? [[String: Any]]) ?? []
        return items.compactMap { a in
            guard let id = a["Id"] as? String else { return nil }
            let imageTags = a["ImageTags"] as? [String: Any]
            let userData = a["UserData"] as? [String: Any]
            return Artist(
                id: id,
                name: (a["Name"] as? String) ?? "",
                sortName: (a["SortName"] as? String) ?? (a["Name"] as? String) ?? "",
                imageTag: imageTags?["Primary"] as? String,
                favorite: (userData?["IsFavorite"] as? Bool) ?? false
            )
        }
    }

    public func fetchPlaylists() async throws -> [Playlist] {
        let s = try requireSession()
        let o = try await getJSON("Users/\(s.userId)/Items", params: [
            "IncludeItemTypes": "Playlist",
            "Recursive": "true",
            "Fields": "Path,DateCreated,CanDelete",
        ])
        let items = (o["Items"] as? [[String: Any]]) ?? []
        return items.compactMap { p in
            guard (p["Type"] as? String) == "Playlist",
                  ((p["MediaType"] as? String) ?? "Audio") == "Audio",
                  let id = p["Id"] as? String else { return nil }
            let imageTags = p["ImageTags"] as? [String: Any]
            return Playlist(
                id: id,
                name: (p["Name"] as? String) ?? "",
                path: (p["Path"] as? String) ?? "",
                canDelete: (p["CanDelete"] as? Bool) ?? false,
                imageTag: imageTags?["Primary"] as? String,
                dateCreated: Self.parseDateMs(p["DateCreated"] as? String),
                entries: []
            )
        }
    }

    public func fetchPlaylistEntries(playlistId: String) async throws -> [PlaylistEntry] {
        let s = try requireSession()
        let o = try await getJSON("Playlists/\(playlistId)/Items", params: [
            "UserId": s.userId,
            "EnableImages": "false",
            "EnableUserData": "false",
            "Fields": "BasicSyncInfo",
        ])
        let items = (o["Items"] as? [[String: Any]]) ?? []
        return items.compactMap { i in
            guard let entryId = i["PlaylistItemId"] as? String,
                  let trackId = i["Id"] as? String else { return nil }
            return PlaylistEntry(entryId: entryId, trackId: trackId)
        }
    }

    // MARK: - Playlist Writes

    public func createPlaylist(name: String, trackIds: [String]) async throws -> String {
        let s = try requireSession()
        let o = try await postJSON("Playlists", params: [
            "Name": name,
            "Ids": trackIds.joined(separator: ","),
            "UserId": s.userId,
            "MediaType": "Audio",
        ], slow: true)
        guard let id = o?["Id"] as? String else {
            throw NSError(domain: "Spindle.Emby", code: -7, userInfo: [NSLocalizedDescriptionKey: "创建歌单失败"])
        }
        return id
    }

    public func addToPlaylist(playlistId: String, trackIds: [String]) async throws {
        let s = try requireSession()
        _ = try await postJSON("Playlists/\(playlistId)/Items", params: [
            "Ids": trackIds.joined(separator: ","),
            "UserId": s.userId,
        ], slow: true)
    }

    public func removeFromPlaylist(playlistId: String, entryIds: [String]) async throws {
        try await deleteReq("Playlists/\(playlistId)/Items", params: [
            "EntryIds": entryIds.joined(separator: ","),
        ], slow: true)
    }

    public func movePlaylistEntry(playlistId: String, entryId: String, newIndex: Int) async throws {
        _ = try await postJSON("Playlists/\(playlistId)/Items/\(entryId)/Move/\(newIndex)", slow: true)
    }

    public func deleteItem(itemId: String) async throws {
        try await deleteReq("Items/\(itemId)")
    }

    // MARK: - Favorites / Metadata / Lyrics / Mix

    public func setFavorite(itemId: String, favorite: Bool) async throws {
        let s = try requireSession()
        let path = "Users/\(s.userId)/FavoriteItems/\(itemId)"
        if favorite {
            _ = try await postJSON(path)
        } else {
            try await deleteReq(path)
        }
    }

    public func renameItem(itemId: String, name: String) async throws {
        var raw = try await fetchItemRaw(itemId: itemId)
        raw["Name"] = name
        try await updateItem(itemId: itemId, body: raw)
    }

    public func updateTrackMetadata(trackId: String, edit: MetadataEdit) async throws -> Track {
        var raw = try await fetchItemRaw(itemId: trackId)
        raw["Name"] = edit.title
        raw["Artists"] = edit.artists
        raw["ArtistItems"] = edit.artists.map { ["Name": $0] }
        raw["Album"] = edit.album
        raw["AlbumArtist"] = edit.albumArtist
        raw["AlbumArtists"] = edit.albumArtist.trimmingCharacters(in: .whitespaces).isEmpty ? [] : [["Name": edit.albumArtist]]
        raw["Genres"] = edit.genres
        raw["GenreItems"] = edit.genres.map { ["Name": $0] }
        raw["ProductionYear"] = edit.year ?? NSNull()
        raw["IndexNumber"] = edit.trackNumber ?? NSNull()
        raw["ParentIndexNumber"] = edit.discNumber ?? NSNull()

        try await updateItem(itemId: trackId, body: raw)
        return try await fetchTrack(itemId: trackId)
    }

    private func fetchItemRaw(itemId: String) async throws -> [String: Any] {
        let s = try requireSession()
        return try await getJSON("Users/\(s.userId)/Items/\(itemId)")
    }

    private func updateItem(itemId: String, body: [String: Any]) async throws {
        _ = try await postJSON("Items/\(itemId)", body: body)
    }

    public func fetchLyrics(track: Track) async throws -> [LyricLine]? {
        guard let idx = track.lyricsStreamIndex else { return nil }
        let ms = track.mediaSourceId ?? "mediasource_\(track.id)"
        let o = try await getJSON("Items/\(track.id)/\(ms)/Subtitles/\(idx)/Stream.js")
        guard let events = o["TrackEvents"] as? [[String: Any]], !events.isEmpty else { return nil }
        let timed = events.contains { (Self.int64($0["StartPositionTicks"]) ?? 0) > 0 }
        return events.enumerated().map { i, e in
            let ticks = Self.int64(e["StartPositionTicks"]) ?? 0
            let text = (e["Text"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            return LyricLine(id: i, timeMs: timed ? (ticks / 10_000) : nil, text: text)
        }
    }

    public func instantMix(itemId: String, limit: Int = 80) async throws -> [String] {
        let s = try requireSession()
        let o = try await getJSON("Items/\(itemId)/InstantMix", params: [
            "UserId": s.userId,
            "Limit": "\(limit)",
            "EnableImages": "false",
        ])
        let items = (o["Items"] as? [[String: Any]]) ?? []
        return items.compactMap { i in
            guard (i["Type"] as? String) == "Audio" else { return nil }
            return i["Id"] as? String
        }
    }

    // MARK: - Playback Reporting

    public func reportPlayback(kind: String, trackId: String, positionMs: Int64, paused: Bool, playSessionId: String) async throws {
        var body: [String: Any] = [
            "ItemId": trackId,
            "PositionTicks": positionMs * 10_000,
            "IsPaused": paused,
            "CanSeek": true,
            "PlayMethod": "DirectStream",
            "PlaySessionId": playSessionId,
            "MediaSourceId": "mediasource_\(trackId)",
        ]
        if kind == "Progress" {
            body["EventName"] = "timeupdate"
        }
        let path: String
        switch kind {
        case "Start": path = "Sessions/Playing"
        case "Stopped": path = "Sessions/Playing/Stopped"
        default: path = "Sessions/Playing/Progress"
        }
        _ = try await postJSON(path, body: body)
    }

    // MARK: - URLs

    public func streamURL(trackId: String, maxBitrate: Int?) -> URL? {
        guard let s = session else { return nil }
        if let maxBitrate {
            return try? makeURL(session: s, path: "Audio/\(trackId)/universal", params: [
                "UserId": s.userId,
                "DeviceId": deviceId,
                "api_key": s.token,
                "MaxStreamingBitrate": "\(maxBitrate)",
                "Container": "mp3,aac,m4a,flac,wav,alac",
                "TranscodingContainer": "aac",
                "TranscodingProtocol": "http",
                "AudioCodec": "aac",
            ])
        } else {
            return try? makeURL(session: s, path: "Audio/\(trackId)/stream", params: [
                "static": "true",
                "api_key": s.token,
                "DeviceId": deviceId,
            ])
        }
    }

    public func imageURL(itemId: String, tag: String?, size: Int = 512) -> URL? {
        guard let s = session, let tag, !tag.isEmpty else { return nil }
        return try? makeURL(session: s, path: "Items/\(itemId)/Images/Primary", params: [
            "maxHeight": "\(size)",
            "maxWidth": "\(size)",
            "quality": "90",
            "tag": tag,
        ])
    }

    public func webSocketURL() -> URL? {
        guard let s = session,
              let httpURL = try? makeURL(session: s, path: "embywebsocket", params: [
                  "api_key": s.token,
                  "deviceId": deviceId,
              ]) else { return nil }
        var str = httpURL.absoluteString
        if str.hasPrefix("https://") {
            str = "wss://" + str.dropFirst("https://".count)
        } else if str.hasPrefix("http://") {
            str = "ws://" + str.dropFirst("http://".count)
        }
        return URL(string: str)
    }

    // MARK: - Parsing

    private static func parseTrack(_ i: [String: Any]) -> Track? {
        guard let id = i["Id"] as? String else { return nil }
        let sources = (i["MediaSources"] as? [[String: Any]]) ?? []
        let source = sources.first
        let streams = (source?["MediaStreams"] as? [[String: Any]]) ?? (i["MediaStreams"] as? [[String: Any]]) ?? []
        let audio = streams.first { ($0["Type"] as? String) == "Audio" }
        let lyric = streams.first { ($0["Type"] as? String) == "Subtitle" }
        let artistItems = (i["ArtistItems"] as? [[String: Any]]) ?? []
        let albumArtists = (i["AlbumArtists"] as? [[String: Any]]) ?? []
        let imageTags = i["ImageTags"] as? [String: Any]
        let userData = i["UserData"] as? [String: Any]

        let name = (i["Name"] as? String) ?? ""
        return Track(
            id: id,
            name: name,
            sortName: (i["SortName"] as? String) ?? name,
            album: (i["Album"] as? String) ?? "",
            albumId: i["AlbumId"] as? String,
            artists: (i["Artists"] as? [String]) ?? [],
            artistIds: artistItems.compactMap { $0["Id"] as? String },
            albumArtist: (i["AlbumArtist"] as? String) ?? "",
            albumArtistId: albumArtists.first?["Id"] as? String,
            genres: (i["Genres"] as? [String]) ?? [],
            year: i["ProductionYear"] as? Int,
            trackNumber: i["IndexNumber"] as? Int,
            discNumber: i["ParentIndexNumber"] as? Int,
            durationMs: (int64(i["RunTimeTicks"]) ?? 0) / 10_000,
            dateCreated: parseDateMs(i["DateCreated"] as? String),
            container: (i["Container"] as? String) ?? (source?["Container"] as? String) ?? "",
            codec: (audio?["Codec"] as? String) ?? "",
            bitrate: (audio?["BitRate"] as? Int) ?? (source?["Bitrate"] as? Int) ?? 0,
            sampleRate: (audio?["SampleRate"] as? Int) ?? 0,
            bitDepth: (audio?["BitDepth"] as? Int) ?? 0,
            channels: (audio?["Channels"] as? Int) ?? 0,
            size: int64(source?["Size"]) ?? int64(i["Size"]) ?? 0,
            path: (i["Path"] as? String) ?? "",
            imageTag: imageTags?["Primary"] as? String,
            albumImageTag: i["AlbumPrimaryImageTag"] as? String,
            artItemId: nil,
            artTag: nil,
            mediaSourceId: source?["Id"] as? String,
            lyricsStreamIndex: lyric?["Index"] as? Int,
            playCount: (userData?["PlayCount"] as? Int) ?? 0,
            favorite: (userData?["IsFavorite"] as? Bool) ?? false,
            lastPlayed: parseDateMs(userData?["LastPlayedDate"] as? String)
        )
    }

    private static func int64(_ value: Any?) -> Int64? {
        if let v = value as? Int64 { return v }
        if let v = value as? Int { return Int64(v) }
        if let v = value as? NSNumber { return v.int64Value }
        return nil
    }

    public static func parseDateMs(_ iso: String?) -> Int64 {
        guard let iso, !iso.isEmpty else { return 0 }
        let f1 = ISO8601DateFormatter()
        f1.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let date = f1.date(from: iso) {
            return Int64(date.timeIntervalSince1970 * 1000)
        }
        let f2 = ISO8601DateFormatter()
        f2.formatOptions = [.withInternetDateTime]
        if let date = f2.date(from: iso) {
            return Int64(date.timeIntervalSince1970 * 1000)
        }
        return 0
    }
}
