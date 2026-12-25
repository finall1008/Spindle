using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Spindle.Core.Models;

namespace Spindle.Core.Network;

public sealed class EmbyHttpException : Exception
{
    public int Code { get; }
    public string Detail { get; }

    public EmbyHttpException(int code, string detail)
        : base($"服务器返回 {code}：{detail}")
    {
        Code = code;
        Detail = detail;
    }
}

public sealed class EmbyClient : IDisposable
{
    private const string TrackFields =
        "Path,MediaSources,Genres,DateCreated,SortName,ProductionYear,ParentId,UserDataPlayCount,UserDataLastPlayedDate";

    private readonly Lock _sessionLock = new();
    private ServerSession? _session;

    private readonly HttpClient _http;
    private readonly HttpClient _slowHttp;

    public ServerSession? Session
    {
        get
        {
            lock (_sessionLock)
            {
                return _session;
            }
        }
        set
        {
            lock (_sessionLock)
            {
                _session = value;
            }
        }
    }

    public string DeviceId { get; }
    public string DeviceName { get; }
    public string Version { get; }

    public EmbyClient(
        string deviceId,
        string? deviceName = null,
        string version = "1.0.0",
        HttpMessageHandler? messageHandler = null)
    {
        DeviceId = deviceId;
        DeviceName = string.IsNullOrWhiteSpace(deviceName)
            ? (string.IsNullOrWhiteSpace(Environment.MachineName) ? "Windows" : Environment.MachineName)
            : deviceName;
        Version = version;

        _http = messageHandler is not null
            ? new HttpClient(messageHandler, disposeHandler: false)
            : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(30);

        _slowHttp = messageHandler is not null
            ? new HttpClient(messageHandler, disposeHandler: false)
            : new HttpClient();
        _slowHttp.Timeout = TimeSpan.FromSeconds(180);
    }

    public void Dispose()
    {
        _http.Dispose();
        _slowHttp.Dispose();
    }

    public static string NormalizeServerUrl(string input)
    {
        var s = input.Trim();
        while (s.EndsWith('/'))
        {
            s = s[..^1];
        }
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            s = $"https://{s}";
        }
        if (!s.EndsWith("/emby", StringComparison.OrdinalIgnoreCase))
        {
            s = $"{s}/emby";
        }
        return s;
    }

    private string AuthHeader(string? token)
    {
        var cleanName = DeviceName.Replace("\"", "", StringComparison.Ordinal);
        var s = $"MediaBrowser Client=\"Spindle\", Device=\"{cleanName}\", DeviceId=\"{DeviceId}\", Version=\"{Version}\"";
        if (token is not null)
        {
            s += $", Token=\"{token}\"";
        }
        return s;
    }

    private ServerSession RequireSession()
    {
        return Session ?? throw new InvalidOperationException("未登录");
    }

    private static Uri MakeUrl(
        ServerSession session,
        string path,
        IEnumerable<KeyValuePair<string, string?>>? query = null)
    {
        var baseUrl = session.BaseUrl.TrimEnd('/');
        var cleanPath = path.Trim('/');
        var sb = new StringBuilder();
        sb.Append(baseUrl);
        if (cleanPath.Length > 0)
        {
            sb.Append('/');
            sb.Append(cleanPath);
        }

        if (query is not null)
        {
            var first = true;
            foreach (var (k, v) in query)
            {
                if (v is null) continue;
                sb.Append(first ? '?' : '&');
                first = false;
                sb.Append(Uri.EscapeDataString(k));
                sb.Append('=');
                sb.Append(Uri.EscapeDataString(v));
            }
        }

        if (!Uri.TryCreate(sb.ToString(), UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("无效服务器地址");
        }
        return uri;
    }

    private async Task<byte[]> SendAsync(HttpRequestMessage request, bool slow = false, CancellationToken ct = default)
    {
        var client = slow ? _slowHttp : _http;
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        var data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var code = (int)response.StatusCode;
        if (code is < 200 or >= 300)
        {
            var text = data.Length > 0
                ? Encoding.UTF8.GetString(data)
                : (response.ReasonPhrase ?? response.StatusCode.ToString());
            var detail = text.Length > 200 ? text[..200] : text;
            throw new EmbyHttpException(code, detail);
        }
        return data;
    }

    private async Task<JsonObject> GetJsonAsync(
        string path,
        Dictionary<string, string?>? query = null,
        CancellationToken ct = default)
    {
        var s = RequireSession();
        var url = MakeUrl(s, path, query);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("X-Emby-Authorization", AuthHeader(s.Token));
        req.Headers.TryAddWithoutValidation("X-Emby-Token", s.Token);
        var data = await SendAsync(req, slow: false, ct).ConfigureAwait(false);
        return ParseJsonObject(data) ?? new JsonObject();
    }

    private static JsonObject? ParseJsonObject(byte[] data)
    {
        if (data.Length == 0) return null;
        ReadOnlySpan<byte> span = data;
        // Strip UTF-8 BOM (0xEF 0xBB 0xBF) — Emby's Subtitles/.../Stream.js responses include a BOM
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }
        if (span.Length == 0) return null;
        return JsonNode.Parse(span) as JsonObject;
    }

    private async Task<JsonObject?> PostJsonAsync(
        string path,
        Dictionary<string, string?>? query = null,
        JsonNode? body = null,
        bool slow = false,
        CancellationToken ct = default)
    {
        var s = RequireSession();
        var url = MakeUrl(s, path, query);
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.TryAddWithoutValidation("X-Emby-Authorization", AuthHeader(s.Token));
        req.Headers.TryAddWithoutValidation("X-Emby-Token", s.Token);
        if (body is not null)
        {
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }
        else
        {
            var empty = new ByteArrayContent([]);
            empty.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            req.Content = empty;
        }
        var data = await SendAsync(req, slow, ct).ConfigureAwait(false);
        if (data.Length == 0) return null;
        try
        {
            return ParseJsonObject(data);
        }
        catch
        {
            return null;
        }
    }

    private async Task DeleteAsync(
        string path,
        Dictionary<string, string?>? query = null,
        bool slow = false,
        CancellationToken ct = default)
    {
        var s = RequireSession();
        var url = MakeUrl(s, path, query);
        using var req = new HttpRequestMessage(HttpMethod.Delete, url);
        req.Headers.TryAddWithoutValidation("X-Emby-Authorization", AuthHeader(s.Token));
        req.Headers.TryAddWithoutValidation("X-Emby-Token", s.Token);
        _ = await SendAsync(req, slow, ct).ConfigureAwait(false);
    }

    // MARK: - Auth

    public async Task<ServerSession> LoginAsync(
        string serverUrl,
        string user,
        string password,
        CancellationToken ct = default)
    {
        var normalized = NormalizeServerUrl(serverUrl);
        var probe = new ServerSession(normalized, "", user, "");

        var infoUrl = MakeUrl(probe, "System/Info/Public");
        byte[] infoData;
        try
        {
            using var infoReq = new HttpRequestMessage(HttpMethod.Get, infoUrl);
            infoData = await SendAsync(infoReq, slow: false, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"无法连接服务器：{ex.Message}", ex);
        }

        JsonObject info;
        try
        {
            info = (infoData.Length > 0 ? JsonNode.Parse(infoData) as JsonObject : null) ?? new JsonObject();
        }
        catch
        {
            info = new JsonObject();
        }

        var authUrl = MakeUrl(probe, "Users/AuthenticateByName");
        var authBody = new JsonObject
        {
            ["Username"] = user,
            ["Pw"] = password
        };
        using var authReq = new HttpRequestMessage(HttpMethod.Post, authUrl);
        authReq.Headers.TryAddWithoutValidation("X-Emby-Authorization", AuthHeader(token: null));
        authReq.Content = new StringContent(authBody.ToJsonString(), Encoding.UTF8, "application/json");

        var authData = await SendAsync(authReq, slow: false, ct).ConfigureAwait(false);
        if (JsonNode.Parse(authData) is not JsonObject obj ||
            obj["User"] is not JsonObject userObj ||
            GetString(userObj, "Id") is not string userId ||
            GetString(obj, "AccessToken") is not string token)
        {
            throw new InvalidOperationException("登录响应格式异常");
        }

        return new ServerSession(
            BaseUrl: normalized,
            UserId: userId,
            UserName: GetString(userObj, "Name") ?? user,
            Token: token,
            ServerName: GetString(info, "ServerName") ?? "",
            ServerId: GetString(info, "Id") ?? ""
        );
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try
        {
            await PostJsonAsync("Sessions/Logout", ct: ct).ConfigureAwait(false);
        }
        catch
        {
            // Ignore logout errors
        }
    }

    // MARK: - Library

    public async Task<(List<Track> Tracks, int Total)> FetchTracksAsync(
        int startIndex,
        int limit,
        string? minDateLastSaved = null,
        string? minDateLastSavedForUser = null,
        CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await GetJsonAsync($"Users/{s.UserId}/Items", new Dictionary<string, string?>
        {
            ["IncludeItemTypes"] = "Audio",
            ["Recursive"] = "true",
            ["Fields"] = TrackFields,
            ["StartIndex"] = startIndex.ToString(CultureInfo.InvariantCulture),
            ["Limit"] = limit.ToString(CultureInfo.InvariantCulture),
            ["SortBy"] = "SortName",
            ["EnableImageTypes"] = "Primary",
            ["ImageTypeLimit"] = "1",
            ["MinDateLastSaved"] = minDateLastSaved,
            ["MinDateLastSavedForUser"] = minDateLastSavedForUser
        }, ct).ConfigureAwait(false);

        var items = GetObjectArray(o, "Items");
        var total = GetInt32(o, "TotalRecordCount") ?? items.Count;
        var tracks = new List<Track>(items.Count);
        foreach (var item in items)
        {
            var parsed = ParseTrack(item);
            if (parsed is not null)
            {
                tracks.Add(parsed);
            }
        }
        return (tracks, total);
    }

    public async Task<HashSet<string>> FetchTrackIdsAsync(CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await GetJsonAsync($"Users/{s.UserId}/Items", new Dictionary<string, string?>
        {
            ["IncludeItemTypes"] = "Audio",
            ["Recursive"] = "true",
            ["EnableImages"] = "false",
            ["EnableUserData"] = "false",
            ["Fields"] = "BasicSyncInfo"
        }, ct).ConfigureAwait(false);

        var items = GetObjectArray(o, "Items");
        var set = new HashSet<string>(items.Count, StringComparer.Ordinal);
        foreach (var item in items)
        {
            var id = GetString(item, "Id");
            if (id is not null)
            {
                set.Add(id);
            }
        }
        return set;
    }

    public async Task<Track> FetchTrackAsync(string itemId, CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await GetJsonAsync($"Users/{s.UserId}/Items/{itemId}", new Dictionary<string, string?>
        {
            ["Fields"] = TrackFields
        }, ct).ConfigureAwait(false);

        return ParseTrack(o) ?? throw new InvalidOperationException("曲目解析失败");
    }

    public async Task<List<Album>> FetchAlbumsAsync(CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await GetJsonAsync($"Users/{s.UserId}/Items", new Dictionary<string, string?>
        {
            ["IncludeItemTypes"] = "MusicAlbum",
            ["Recursive"] = "true",
            ["Fields"] = "Genres,DateCreated,SortName,ProductionYear,ChildCount,CumulativeRunTimeTicks,UserDataPlayCount,UserDataLastPlayedDate",
            ["EnableImageTypes"] = "Primary",
            ["ImageTypeLimit"] = "1"
        }, ct).ConfigureAwait(false);

        var items = GetObjectArray(o, "Items");
        var albums = new List<Album>(items.Count);
        foreach (var a in items)
        {
            var id = GetString(a, "Id");
            if (id is null) continue;
            var userData = a["UserData"] as JsonObject;
            var albumArtists = GetObjectArray(a, "AlbumArtists");
            var imageTags = a["ImageTags"] as JsonObject;
            var ticks = GetInt64(a, "CumulativeRunTimeTicks") ?? GetInt64(a, "RunTimeTicks") ?? 0L;
            var name = GetString(a, "Name") ?? "";
            albums.Add(new Album
            {
                Id = id,
                Name = name,
                SortName = GetString(a, "SortName") ?? name,
                AlbumArtist = GetString(a, "AlbumArtist") ?? "",
                AlbumArtistId = albumArtists.Count > 0 ? GetString(albumArtists[0], "Id") : null,
                Artists = GetStringList(a, "Artists"),
                Year = GetInt32(a, "ProductionYear"),
                Genres = GetStringList(a, "Genres"),
                DateCreated = ParseDateMs(GetString(a, "DateCreated")),
                ImageTag = imageTags is not null ? GetString(imageTags, "Primary") : null,
                ImageItemId = null,
                TrackCount = GetInt32(a, "ChildCount") ?? 0,
                DurationMs = ticks / 10_000L,
                Favorite = userData is not null && (GetBool(userData, "IsFavorite") ?? false),
                PlayCount = userData is not null ? (GetInt32(userData, "PlayCount") ?? 0) : 0,
                LastPlayed = userData is not null ? ParseDateMs(GetString(userData, "LastPlayedDate")) : 0L
            });
        }
        return albums;
    }

    public async Task<List<Artist>> FetchArtistsAsync(CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await GetJsonAsync("Artists", new Dictionary<string, string?>
        {
            ["UserId"] = s.UserId,
            ["Recursive"] = "true",
            ["Fields"] = "SortName",
            ["IncludeItemTypes"] = "Audio,MusicAlbum",
            ["EnableImageTypes"] = "Primary",
            ["ImageTypeLimit"] = "1"
        }, ct).ConfigureAwait(false);

        var items = GetObjectArray(o, "Items");
        var artists = new List<Artist>(items.Count);
        foreach (var a in items)
        {
            var id = GetString(a, "Id");
            if (id is null) continue;
            var imageTags = a["ImageTags"] as JsonObject;
            var userData = a["UserData"] as JsonObject;
            var name = GetString(a, "Name") ?? "";
            artists.Add(new Artist
            {
                Id = id,
                Name = name,
                SortName = GetString(a, "SortName") ?? name,
                ImageTag = imageTags is not null ? GetString(imageTags, "Primary") : null,
                Favorite = userData is not null && (GetBool(userData, "IsFavorite") ?? false)
            });
        }
        return artists;
    }

    public async Task<List<Playlist>> FetchPlaylistsAsync(CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await GetJsonAsync($"Users/{s.UserId}/Items", new Dictionary<string, string?>
        {
            ["IncludeItemTypes"] = "Playlist",
            ["Recursive"] = "true",
            ["Fields"] = "Path,DateCreated,CanDelete"
        }, ct).ConfigureAwait(false);

        var items = GetObjectArray(o, "Items");
        var playlists = new List<Playlist>(items.Count);
        foreach (var p in items)
        {
            if (GetString(p, "Type") != "Playlist") continue;
            if ((GetString(p, "MediaType") ?? "Audio") != "Audio") continue;
            var id = GetString(p, "Id");
            if (id is null) continue;
            var imageTags = p["ImageTags"] as JsonObject;
            playlists.Add(new Playlist
            {
                Id = id,
                Name = GetString(p, "Name") ?? "",
                Path = GetString(p, "Path") ?? "",
                CanDelete = GetBool(p, "CanDelete") ?? false,
                ImageTag = imageTags is not null ? GetString(imageTags, "Primary") : null,
                DateCreated = ParseDateMs(GetString(p, "DateCreated")),
                Entries = []
            });
        }
        return playlists;
    }

    public async Task<List<PlaylistEntry>> FetchPlaylistEntriesAsync(string playlistId, CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await GetJsonAsync($"Playlists/{playlistId}/Items", new Dictionary<string, string?>
        {
            ["UserId"] = s.UserId,
            ["EnableImages"] = "false",
            ["EnableUserData"] = "false",
            ["Fields"] = "BasicSyncInfo"
        }, ct).ConfigureAwait(false);

        var items = GetObjectArray(o, "Items");
        var entries = new List<PlaylistEntry>(items.Count);
        foreach (var item in items)
        {
            var entryId = GetString(item, "PlaylistItemId");
            var trackId = GetString(item, "Id");
            if (entryId is not null && trackId is not null)
            {
                entries.Add(new PlaylistEntry(entryId, trackId));
            }
        }
        return entries;
    }

    // MARK: - Playlist Writes

    public async Task<string> CreatePlaylistAsync(
        string name,
        IEnumerable<string> trackIds,
        CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await PostJsonAsync("Playlists", new Dictionary<string, string?>
        {
            ["Name"] = name,
            ["Ids"] = string.Join(',', trackIds),
            ["UserId"] = s.UserId,
            ["MediaType"] = "Audio"
        }, slow: true, ct: ct).ConfigureAwait(false);

        var id = o is not null ? GetString(o, "Id") : null;
        return id ?? throw new InvalidOperationException("创建歌单失败");
    }

    public async Task AddToPlaylistAsync(
        string playlistId,
        IEnumerable<string> trackIds,
        CancellationToken ct = default)
    {
        var s = RequireSession();
        _ = await PostJsonAsync($"Playlists/{playlistId}/Items", new Dictionary<string, string?>
        {
            ["Ids"] = string.Join(',', trackIds),
            ["UserId"] = s.UserId
        }, slow: true, ct: ct).ConfigureAwait(false);
    }

    public async Task RemoveFromPlaylistAsync(
        string playlistId,
        IEnumerable<string> entryIds,
        CancellationToken ct = default)
    {
        await DeleteAsync($"Playlists/{playlistId}/Items", new Dictionary<string, string?>
        {
            ["EntryIds"] = string.Join(',', entryIds)
        }, slow: true, ct: ct).ConfigureAwait(false);
    }

    public async Task MovePlaylistEntryAsync(
        string playlistId,
        string entryId,
        int newIndex,
        CancellationToken ct = default)
    {
        _ = await PostJsonAsync(
            $"Playlists/{playlistId}/Items/{entryId}/Move/{newIndex.ToString(CultureInfo.InvariantCulture)}",
            slow: true,
            ct: ct).ConfigureAwait(false);
    }

    public async Task DeleteItemAsync(string itemId, CancellationToken ct = default)
    {
        await DeleteAsync($"Items/{itemId}", ct: ct).ConfigureAwait(false);
    }

    // MARK: - Favorites / Metadata / Lyrics / Mix

    public async Task SetFavoriteAsync(string itemId, bool favorite, CancellationToken ct = default)
    {
        var s = RequireSession();
        var path = $"Users/{s.UserId}/FavoriteItems/{itemId}";
        if (favorite)
        {
            _ = await PostJsonAsync(path, ct: ct).ConfigureAwait(false);
        }
        else
        {
            await DeleteAsync(path, ct: ct).ConfigureAwait(false);
        }
    }

    public async Task RenameItemAsync(string itemId, string name, CancellationToken ct = default)
    {
        var raw = await FetchItemRawAsync(itemId, ct).ConfigureAwait(false);
        raw["Name"] = name;
        await UpdateItemAsync(itemId, raw, ct).ConfigureAwait(false);
    }

    public async Task<Track> UpdateTrackMetadataAsync(
        string trackId,
        MetadataEdit edit,
        CancellationToken ct = default)
    {
        var raw = await FetchItemRawAsync(trackId, ct).ConfigureAwait(false);
        raw["Name"] = edit.Title;
        raw["Artists"] = ToStringArray(edit.Artists);
        raw["ArtistItems"] = ToNamedObjectArray(edit.Artists);
        raw["Album"] = edit.Album;
        raw["AlbumArtist"] = edit.AlbumArtist;
        raw["AlbumArtists"] = string.IsNullOrWhiteSpace(edit.AlbumArtist)
            ? new JsonArray()
            : new JsonArray(new JsonObject { ["Name"] = edit.AlbumArtist });
        raw["Genres"] = ToStringArray(edit.Genres);
        raw["GenreItems"] = ToNamedObjectArray(edit.Genres);
        raw["ProductionYear"] = edit.Year.HasValue ? JsonValue.Create(edit.Year.Value) : null;
        raw["IndexNumber"] = edit.TrackNumber.HasValue ? JsonValue.Create(edit.TrackNumber.Value) : null;
        raw["ParentIndexNumber"] = edit.DiscNumber.HasValue ? JsonValue.Create(edit.DiscNumber.Value) : null;

        await UpdateItemAsync(trackId, raw, ct).ConfigureAwait(false);
        return await FetchTrackAsync(trackId, ct).ConfigureAwait(false);
    }

    private async Task<JsonObject> FetchItemRawAsync(string itemId, CancellationToken ct)
    {
        var s = RequireSession();
        return await GetJsonAsync($"Users/{s.UserId}/Items/{itemId}", ct: ct).ConfigureAwait(false);
    }

    private async Task UpdateItemAsync(string itemId, JsonObject body, CancellationToken ct)
    {
        _ = await PostJsonAsync($"Items/{itemId}", body: body, ct: ct).ConfigureAwait(false);
    }

    public async Task<List<LyricLine>?> FetchLyricsAsync(Track track, CancellationToken ct = default)
    {
        if (track.LyricsStreamIndex is not int idx) return null;
        var ms = track.MediaSourceId ?? $"mediasource_{track.Id}";
        var o = await GetJsonAsync($"Items/{track.Id}/{ms}/Subtitles/{idx.ToString(CultureInfo.InvariantCulture)}/Stream.js", ct: ct).ConfigureAwait(false);
        var events = GetObjectArray(o, "TrackEvents");
        if (events.Count == 0) return null;

        var timed = events.Any(e => (GetInt64(e, "StartPositionTicks") ?? 0L) > 0L);
        var lines = new List<LyricLine>(events.Count);
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            var ticks = GetInt64(e, "StartPositionTicks") ?? 0L;
            var text = (GetString(e, "Text") ?? "").Trim();
            lines.Add(new LyricLine(i, timed ? ticks / 10_000L : null, text));
        }
        return lines;
    }

    public async Task<List<string>> InstantMixAsync(string itemId, int limit = 80, CancellationToken ct = default)
    {
        var s = RequireSession();
        var o = await GetJsonAsync($"Items/{itemId}/InstantMix", new Dictionary<string, string?>
        {
            ["UserId"] = s.UserId,
            ["Limit"] = limit.ToString(CultureInfo.InvariantCulture),
            ["EnableImages"] = "false"
        }, ct).ConfigureAwait(false);

        var items = GetObjectArray(o, "Items");
        var ids = new List<string>(items.Count);
        foreach (var item in items)
        {
            if (GetString(item, "Type") != "Audio") continue;
            var id = GetString(item, "Id");
            if (id is not null) ids.Add(id);
        }
        return ids;
    }

    // MARK: - Playback Reporting

    public async Task ReportPlaybackAsync(
        string kind,
        string trackId,
        long positionMs,
        bool paused,
        string playSessionId,
        CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["ItemId"] = trackId,
            ["PositionTicks"] = positionMs * 10_000L,
            ["IsPaused"] = paused,
            ["CanSeek"] = true,
            ["PlayMethod"] = "DirectStream",
            ["PlaySessionId"] = playSessionId,
            ["MediaSourceId"] = $"mediasource_{trackId}"
        };
        if (kind == "Progress")
        {
            body["EventName"] = "timeupdate";
        }

        var path = kind switch
        {
            "Start" => "Sessions/Playing",
            "Stopped" => "Sessions/Playing/Stopped",
            _ => "Sessions/Playing/Progress"
        };

        _ = await PostJsonAsync(path, body: body, ct: ct).ConfigureAwait(false);
    }

    // MARK: - URLs

    public Uri? StreamUrl(string trackId, int? maxBitrate)
    {
        var s = Session;
        if (s is null) return null;
        try
        {
            if (maxBitrate.HasValue)
            {
                return MakeUrl(s, $"Audio/{trackId}/universal", new Dictionary<string, string?>
                {
                    ["UserId"] = s.UserId,
                    ["DeviceId"] = DeviceId,
                    ["api_key"] = s.Token,
                    ["MaxStreamingBitrate"] = maxBitrate.Value.ToString(CultureInfo.InvariantCulture),
                    ["Container"] = "mp3,aac,m4a,flac,wav,alac",
                    ["TranscodingContainer"] = "aac",
                    ["TranscodingProtocol"] = "http",
                    ["AudioCodec"] = "aac"
                });
            }
            return MakeUrl(s, $"Audio/{trackId}/stream", new Dictionary<string, string?>
            {
                ["static"] = "true",
                ["api_key"] = s.Token,
                ["DeviceId"] = DeviceId
            });
        }
        catch
        {
            return null;
        }
    }

    public Uri? ImageUrl(string itemId, string? tag, int size = 512)
    {
        var s = Session;
        if (s is null || string.IsNullOrEmpty(tag)) return null;
        try
        {
            return MakeUrl(s, $"Items/{itemId}/Images/Primary", new Dictionary<string, string?>
            {
                ["maxHeight"] = size.ToString(CultureInfo.InvariantCulture),
                ["maxWidth"] = size.ToString(CultureInfo.InvariantCulture),
                ["quality"] = "90",
                ["tag"] = tag
            });
        }
        catch
        {
            return null;
        }
    }

    public Uri? WebSocketUrl()
    {
        var s = Session;
        if (s is null) return null;
        try
        {
            var httpUrl = MakeUrl(s, "embywebsocket", new Dictionary<string, string?>
            {
                ["api_key"] = s.Token,
                ["deviceId"] = DeviceId
            });
            var str = httpUrl.AbsoluteUri;
            if (str.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                str = "wss://" + str["https://".Length..];
            }
            else if (str.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                str = "ws://" + str["http://".Length..];
            }
            return Uri.TryCreate(str, UriKind.Absolute, out var wsUri) ? wsUri : null;
        }
        catch
        {
            return null;
        }
    }

    // MARK: - Parsing

    internal static Track? ParseTrack(JsonObject i)
    {
        var id = GetString(i, "Id");
        if (id is null) return null;

        var sources = GetObjectArray(i, "MediaSources");
        var source = sources.Count > 0 ? sources[0] : null;
        var streams = source is not null && source["MediaStreams"] is JsonArray
            ? GetObjectArray(source, "MediaStreams")
            : GetObjectArray(i, "MediaStreams");
        var audio = streams.FirstOrDefault(st => GetString(st, "Type") == "Audio");
        var lyric = streams.FirstOrDefault(st => GetString(st, "Type") == "Subtitle");
        var artistItems = GetObjectArray(i, "ArtistItems");
        var albumArtists = GetObjectArray(i, "AlbumArtists");
        var imageTags = i["ImageTags"] as JsonObject;
        var userData = i["UserData"] as JsonObject;

        var artistIds = new List<string>(artistItems.Count);
        foreach (var item in artistItems)
        {
            var aid = GetString(item, "Id");
            if (aid is not null) artistIds.Add(aid);
        }

        var name = GetString(i, "Name") ?? "";
        return new Track
        {
            Id = id,
            Name = name,
            SortName = GetString(i, "SortName") ?? name,
            Album = GetString(i, "Album") ?? "",
            AlbumId = GetString(i, "AlbumId"),
            Artists = GetStringList(i, "Artists"),
            ArtistIds = artistIds,
            AlbumArtist = GetString(i, "AlbumArtist") ?? "",
            AlbumArtistId = albumArtists.Count > 0 ? GetString(albumArtists[0], "Id") : null,
            Genres = GetStringList(i, "Genres"),
            Year = GetInt32(i, "ProductionYear"),
            TrackNumber = GetInt32(i, "IndexNumber"),
            DiscNumber = GetInt32(i, "ParentIndexNumber"),
            DurationMs = (GetInt64(i, "RunTimeTicks") ?? 0L) / 10_000L,
            DateCreated = ParseDateMs(GetString(i, "DateCreated")),
            Container = GetString(i, "Container") ?? (source is not null ? GetString(source, "Container") : null) ?? "",
            Codec = (audio is not null ? GetString(audio, "Codec") : null) ?? "",
            Bitrate = (audio is not null ? GetInt32(audio, "BitRate") : null)
                ?? (source is not null ? GetInt32(source, "Bitrate") : null)
                ?? 0,
            SampleRate = (audio is not null ? GetInt32(audio, "SampleRate") : null) ?? 0,
            BitDepth = (audio is not null ? GetInt32(audio, "BitDepth") : null) ?? 0,
            Channels = (audio is not null ? GetInt32(audio, "Channels") : null) ?? 0,
            Size = (source is not null ? GetInt64(source, "Size") : null) ?? GetInt64(i, "Size") ?? 0L,
            Path = GetString(i, "Path") ?? "",
            ImageTag = imageTags is not null ? GetString(imageTags, "Primary") : null,
            AlbumImageTag = GetString(i, "AlbumPrimaryImageTag"),
            ArtItemId = null,
            ArtTag = null,
            MediaSourceId = source is not null ? GetString(source, "Id") : null,
            LyricsStreamIndex = lyric is not null ? GetInt32(lyric, "Index") : null,
            PlayCount = userData is not null ? (GetInt32(userData, "PlayCount") ?? 0) : 0,
            Favorite = userData is not null && (GetBool(userData, "IsFavorite") ?? false),
            LastPlayed = userData is not null ? ParseDateMs(GetString(userData, "LastPlayedDate")) : 0L
        };
    }

    public static long ParseDateMs(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return 0L;
        if (DateTimeOffset.TryParse(
                iso,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var dto))
        {
            return dto.ToUnixTimeMilliseconds();
        }
        return 0L;
    }

    private static JsonArray ToStringArray(IEnumerable<string> items)
    {
        var arr = new JsonArray();
        foreach (var item in items)
        {
            arr.Add(JsonValue.Create(item));
        }
        return arr;
    }

    private static JsonArray ToNamedObjectArray(IEnumerable<string> items)
    {
        var arr = new JsonArray();
        foreach (var item in items)
        {
            arr.Add(new JsonObject { ["Name"] = item });
        }
        return arr;
    }

    private static string? GetString(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonValue val && val.TryGetValue<string>(out var str))
        {
            return str;
        }
        return null;
    }

    private static int? GetInt32(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue val) return null;
        if (val.TryGetValue<int>(out var i)) return i;
        if (val.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue) return (int)l;
        if (val.TryGetValue<double>(out var d) && double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue) return (int)d;
        return null;
    }

    private static long? GetInt64(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is not JsonValue val) return null;
        if (val.TryGetValue<long>(out var l)) return l;
        if (val.TryGetValue<int>(out var i)) return i;
        if (val.TryGetValue<double>(out var d) && double.IsFinite(d)) return (long)d;
        return null;
    }

    private static bool? GetBool(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonValue val && val.TryGetValue<bool>(out var b))
        {
            return b;
        }
        return null;
    }

    private static List<string> GetStringList(JsonObject obj, string key)
    {
        var list = new List<string>();
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonArray arr)
        {
            foreach (var elem in arr)
            {
                if (elem is JsonValue val && val.TryGetValue<string>(out var str))
                {
                    list.Add(str);
                }
            }
        }
        return list;
    }

    private static List<JsonObject> GetObjectArray(JsonObject obj, string key)
    {
        var list = new List<JsonObject>();
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonArray arr)
        {
            foreach (var elem in arr)
            {
                if (elem is JsonObject child)
                {
                    list.Add(child);
                }
            }
        }
        return list;
    }
}
