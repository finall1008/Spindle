package top.finall.spindle.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.time.Instant

class EmbyHttpException(val code: Int, message: String) : IOException("HTTP $code: $message")

/**
 * Emby REST 客户端。只做协议映射，不持有库状态。
 */
class EmbyClient(
    private val http: OkHttpClient,
    private val deviceId: String,
    private val deviceName: String,
    private val version: String,
) {
    @Volatile var session: ServerSession? = null

    private val json = Json { ignoreUnknownKeys = true }

    private fun authHeader(token: String?): String = buildString {
        append("MediaBrowser Client=\"Spindle\", Device=\"").append(deviceName.replace("\"", ""))
        append("\", DeviceId=\"").append(deviceId).append("\", Version=\"").append(version).append('"')
        if (token != null) append(", Token=\"").append(token).append('"')
    }

    private fun base(s: ServerSession): HttpUrl = s.baseUrl.trimEnd('/').toHttpUrl()

    private fun url(s: ServerSession, path: String, params: Map<String, Any?> = emptyMap()): HttpUrl {
        val b = base(s).newBuilder()
        path.trim('/').split('/').forEach { b.addPathSegment(it) }
        params.forEach { (k, v) -> if (v != null) b.addQueryParameter(k, v.toString()) }
        return b.build()
    }

    private fun requireSession() = session ?: throw IOException("未登录")

    /** 歌单写入：Emby 要重写 m3u8 文件，大歌单可能很慢，单独放宽超时。 */
    private val slowHttp by lazy { http.newBuilder().readTimeout(180, java.util.concurrent.TimeUnit.SECONDS).writeTimeout(60, java.util.concurrent.TimeUnit.SECONDS).build() }

    private suspend fun call(request: Request, slow: Boolean = false): String? = withContext(Dispatchers.IO) {
        (if (slow) slowHttp else http).newCall(request).execute().use { resp ->
            val body = resp.body?.string()
            if (!resp.isSuccessful) throw EmbyHttpException(resp.code, body?.take(200) ?: resp.message)
            body
        }
    }

    private fun req(s: ServerSession, url: HttpUrl) = Request.Builder().url(url)
        .header("X-Emby-Authorization", authHeader(s.token))
        .header("X-Emby-Token", s.token)

    private suspend fun get(path: String, params: Map<String, Any?> = emptyMap()): JsonElement {
        val s = requireSession()
        val text = call(req(s, url(s, path, params)).get().build()) ?: "null"
        return json.parseToJsonElement(text)
    }

    private suspend fun post(path: String, params: Map<String, Any?> = emptyMap(), body: JsonElement? = null, slow: Boolean = false): JsonElement? {
        val s = requireSession()
        val rb = (body?.toString() ?: "").toRequestBody("application/json".toMediaType())
        val text = call(req(s, url(s, path, params)).post(rb).build(), slow)
        return text?.takeIf { it.isNotBlank() }?.let { runCatching { json.parseToJsonElement(it) }.getOrNull() }
    }

    private suspend fun delete(path: String, params: Map<String, Any?> = emptyMap(), slow: Boolean = false) {
        val s = requireSession()
        call(req(s, url(s, path, params)).delete().build(), slow)
    }

    // ---------- 认证 ----------

    suspend fun login(serverUrl: String, user: String, password: String): ServerSession {
        val normalized = normalizeServerUrl(serverUrl)
        val probe = ServerSession(normalized, "", user, "")
        val info = runCatching {
            json.parseToJsonElement(call(Request.Builder().url(url(probe, "System/Info/Public")).build()) ?: "{}").jsonObject
        }.getOrElse { throw IOException("无法连接服务器：${it.message}") }
        val body = buildJsonObject { put("Username", user); put("Pw", password) }
        val text = call(
            Request.Builder().url(url(probe, "Users/AuthenticateByName"))
                .header("X-Emby-Authorization", authHeader(null))
                .post(body.toString().toRequestBody("application/json".toMediaType())).build(),
        ) ?: throw IOException("登录失败")
        val o = json.parseToJsonElement(text).jsonObject
        val u = o["User"]!!.jsonObject
        return ServerSession(
            baseUrl = normalized,
            userId = u.str("Id")!!,
            userName = u.str("Name") ?: user,
            token = o.str("AccessToken")!!,
            serverName = info.str("ServerName") ?: "",
            serverId = info.str("Id") ?: "",
        )
    }

    suspend fun logout() = runCatching { post("Sessions/Logout") }

    // ---------- 库 ----------

    // Emby 4.8+ 的列表接口默认不带播放次数 / 最近播放，需要显式请求
    private val trackFields = "Path,MediaSources,Genres,DateCreated,SortName,ProductionYear,ParentId,UserDataPlayCount,UserDataLastPlayedDate"

    suspend fun fetchTracks(
        startIndex: Int,
        limit: Int,
        minDateLastSaved: String? = null,
        minDateLastSavedForUser: String? = null,
    ): Pair<List<Track>, Int> {
        val o = get(
            "Users/${requireSession().userId}/Items",
            mapOf(
                "IncludeItemTypes" to "Audio", "Recursive" to true, "Fields" to trackFields,
                "StartIndex" to startIndex, "Limit" to limit, "SortBy" to "SortName",
                "EnableImageTypes" to "Primary", "ImageTypeLimit" to 1,
                "MinDateLastSaved" to minDateLastSaved, "MinDateLastSavedForUser" to minDateLastSavedForUser,
            ),
        ).jsonObject
        return o.items().map(::parseTrack) to (o["TotalRecordCount"]?.jsonPrimitive?.intOrNull ?: 0)
    }

    suspend fun fetchTrackIds(): Set<String> {
        val o = get(
            "Users/${requireSession().userId}/Items",
            mapOf("IncludeItemTypes" to "Audio", "Recursive" to true, "EnableImages" to false, "EnableUserData" to false, "Fields" to "BasicSyncInfo"),
        ).jsonObject
        return o.items().mapNotNull { it.str("Id") }.toSet()
    }

    suspend fun fetchAlbums(): List<Album> {
        val o = get(
            "Users/${requireSession().userId}/Items",
            mapOf(
                "IncludeItemTypes" to "MusicAlbum", "Recursive" to true,
                "Fields" to "Genres,DateCreated,SortName,ProductionYear,ChildCount,CumulativeRunTimeTicks,UserDataPlayCount,UserDataLastPlayedDate",
                "EnableImageTypes" to "Primary", "ImageTypeLimit" to 1,
            ),
        ).jsonObject
        return o.items().map { a ->
            Album(
                id = a.str("Id")!!,
                name = a.str("Name") ?: "",
                sortName = a.str("SortName") ?: a.str("Name") ?: "",
                albumArtist = a.str("AlbumArtist") ?: "",
                albumArtistId = a.arr("AlbumArtists").firstOrNull()?.jsonObject?.str("Id"),
                artists = a.arr("Artists").mapNotNull { (it as? JsonPrimitive)?.contentOrNull },
                year = a.int("ProductionYear"),
                genres = a.arr("Genres").mapNotNull { (it as? JsonPrimitive)?.contentOrNull },
                dateCreated = a.date("DateCreated"),
                imageTag = a["ImageTags"]?.jsonObject?.str("Primary"),
                trackCount = a.int("ChildCount") ?: 0,
                durationMs = (a.long("CumulativeRunTimeTicks") ?: a.long("RunTimeTicks") ?: 0) / 10_000,
                favorite = a.userData()?.bool("IsFavorite") ?: false,
                playCount = a.userData()?.int("PlayCount") ?: 0,
                lastPlayed = a.userData()?.date("LastPlayedDate") ?: 0,
            )
        }
    }

    suspend fun fetchArtists(): List<Artist> {
        val o = get(
            "Artists",
            mapOf(
                "UserId" to requireSession().userId, "Recursive" to true, "Fields" to "SortName",
                "IncludeItemTypes" to "Audio,MusicAlbum", "EnableImageTypes" to "Primary", "ImageTypeLimit" to 1,
            ),
        ).jsonObject
        return o.items().map { a ->
            Artist(
                id = a.str("Id")!!,
                name = a.str("Name") ?: "",
                sortName = a.str("SortName") ?: a.str("Name") ?: "",
                imageTag = a["ImageTags"]?.jsonObject?.str("Primary"),
                favorite = a.userData()?.bool("IsFavorite") ?: false,
            )
        }
    }

    suspend fun fetchPlaylists(): List<Playlist> {
        val o = get(
            "Users/${requireSession().userId}/Items",
            mapOf("IncludeItemTypes" to "Playlist", "Recursive" to true, "Fields" to "Path,DateCreated,CanDelete"),
        ).jsonObject
        return o.items().filter { it.str("Type") == "Playlist" && (it.str("MediaType") ?: "Audio") == "Audio" }.map { p ->
            Playlist(
                id = p.str("Id")!!,
                name = p.str("Name") ?: "",
                path = p.str("Path") ?: "",
                canDelete = p.bool("CanDelete") ?: false,
                imageTag = p["ImageTags"]?.jsonObject?.str("Primary"),
                dateCreated = p.date("DateCreated"),
            )
        }
    }

    suspend fun fetchPlaylistEntries(playlistId: String): List<PlaylistEntry> {
        val o = get(
            "Playlists/$playlistId/Items",
            mapOf("UserId" to requireSession().userId, "EnableImages" to false, "EnableUserData" to false, "Fields" to "BasicSyncInfo"),
        ).jsonObject
        return o.items().mapNotNull { i ->
            val e = i.str("PlaylistItemId") ?: return@mapNotNull null
            PlaylistEntry(e, i.str("Id")!!)
        }
    }

    suspend fun serverTimeIso(): String = Instant.now().minusSeconds(120).toString()

    // ---------- 播放列表写操作 ----------

    suspend fun createPlaylist(name: String, trackIds: List<String>): String {
        val o = post("Playlists", mapOf("Name" to name, "Ids" to trackIds.joinToString(","), "UserId" to requireSession().userId, "MediaType" to "Audio"))
        return o!!.jsonObject.str("Id")!!
    }

    suspend fun addToPlaylist(playlistId: String, trackIds: List<String>) {
        // 分批与批间等待由 PlaylistReconcile 负责，这里只发一次请求
        post("Playlists/$playlistId/Items", mapOf("Ids" to trackIds.joinToString(","), "UserId" to requireSession().userId), slow = true)
    }

    suspend fun removeFromPlaylist(playlistId: String, entryIds: List<String>) {
        // 一次请求删完，避免连续写入在 Emby 重新载入文件时被覆盖
        delete("Playlists/$playlistId/Items", mapOf("EntryIds" to entryIds.joinToString(",")), slow = true)
    }

    suspend fun movePlaylistEntry(playlistId: String, entryId: String, newIndex: Int) {
        post("Playlists/$playlistId/Items/$entryId/Move/$newIndex", slow = true)
    }

    suspend fun deleteItem(itemId: String) = delete("Items/$itemId")

    // ---------- 用户数据 / 元数据 ----------

    suspend fun setFavorite(itemId: String, favorite: Boolean) {
        val path = "Users/${requireSession().userId}/FavoriteItems/$itemId"
        if (favorite) post(path) else delete(path)
    }

    suspend fun fetchItemRaw(itemId: String): JsonObject =
        get("Users/${requireSession().userId}/Items/$itemId").jsonObject

    suspend fun updateItem(itemId: String, body: JsonObject) {
        post("Items/$itemId", body = body)
    }

    suspend fun fetchTrack(itemId: String): Track = parseTrack(
        get("Users/${requireSession().userId}/Items/$itemId", mapOf("Fields" to trackFields)).jsonObject,
    )

    suspend fun fetchLyrics(track: Track): List<LyricLine>? {
        val idx = track.lyricsStreamIndex ?: return null
        val ms = track.mediaSourceId ?: "mediasource_${track.id}"
        val o = get("Items/${track.id}/$ms/Subtitles/$idx/Stream.js").jsonObject
        val events = o.arr("TrackEvents")
        if (events.isEmpty()) return null
        val timed = events.any { (it.jsonObject.long("StartPositionTicks") ?: 0) > 0 }
        return events.map { e ->
            val obj = e.jsonObject
            LyricLine(if (timed) (obj.long("StartPositionTicks") ?: 0) / 10_000 else null, obj.str("Text")?.trim() ?: "")
        }
    }

    suspend fun instantMix(itemId: String, limit: Int = 80): List<String> {
        val o = get("Items/$itemId/InstantMix", mapOf("UserId" to requireSession().userId, "Limit" to limit, "EnableImages" to false)).jsonObject
        return o.items().filter { it.str("Type") == "Audio" }.mapNotNull { it.str("Id") }
    }

    // ---------- 播放上报 ----------

    suspend fun reportPlayback(kind: String, trackId: String, positionMs: Long, paused: Boolean, playSessionId: String) {
        val body = buildJsonObject {
            put("ItemId", trackId)
            put("PositionTicks", positionMs * 10_000)
            put("IsPaused", paused)
            put("CanSeek", true)
            put("PlayMethod", "DirectStream")
            put("PlaySessionId", playSessionId)
            put("MediaSourceId", "mediasource_$trackId")
            if (kind == "Progress") put("EventName", "timeupdate")
        }
        val path = when (kind) {
            "Start" -> "Sessions/Playing"
            "Stopped" -> "Sessions/Playing/Stopped"
            else -> "Sessions/Playing/Progress"
        }
        post(path, body = body)
    }

    // ---------- URL ----------

    fun streamUrl(trackId: String, maxBitrate: Int?): String {
        val s = requireSession()
        return if (maxBitrate == null) {
            url(s, "Audio/$trackId/stream", mapOf("static" to true, "api_key" to s.token, "DeviceId" to deviceId)).toString()
        } else {
            url(
                s, "Audio/$trackId/universal",
                mapOf(
                    "UserId" to s.userId, "DeviceId" to deviceId, "api_key" to s.token,
                    "MaxStreamingBitrate" to maxBitrate, "Container" to "opus,mp3,aac,m4a,flac,ogg,wav",
                    "TranscodingContainer" to "ts", "TranscodingProtocol" to "http", "AudioCodec" to "aac",
                ),
            ).toString()
        }
    }

    fun imageUrl(itemId: String, tag: String?, size: Int): String? {
        val s = session ?: return null
        if (tag == null) return null
        return url(s, "Items/$itemId/Images/Primary", mapOf("maxHeight" to size, "maxWidth" to size, "quality" to 90, "tag" to tag)).toString()
    }

    fun webSocketUrl(): String? {
        val s = session ?: return null
        val http = base(s).newBuilder().addPathSegment("embywebsocket")
            .addQueryParameter("api_key", s.token).addQueryParameter("deviceId", deviceId).build().toString()
        return http.replaceFirst("http", "ws")
    }

    // ---------- 解析 ----------

    private fun parseTrack(i: JsonObject): Track {
        val source = i.arr("MediaSources").firstOrNull()?.jsonObject
        val streams = (source?.arr("MediaStreams") ?: i.arr("MediaStreams")).map { it.jsonObject }
        val audio = streams.firstOrNull { it.str("Type") == "Audio" }
        val lyric = streams.firstOrNull { it.str("Type") == "Subtitle" }
        val artistItems = i.arr("ArtistItems").map { it.jsonObject }
        return Track(
            id = i.str("Id")!!,
            name = i.str("Name") ?: "",
            sortName = i.str("SortName") ?: i.str("Name") ?: "",
            album = i.str("Album") ?: "",
            albumId = i.str("AlbumId"),
            artists = i.arr("Artists").mapNotNull { (it as? JsonPrimitive)?.contentOrNull },
            artistIds = artistItems.mapNotNull { it.str("Id") },
            albumArtist = i.str("AlbumArtist") ?: "",
            albumArtistId = i.arr("AlbumArtists").firstOrNull()?.jsonObject?.str("Id"),
            genres = i.arr("Genres").mapNotNull { (it as? JsonPrimitive)?.contentOrNull },
            year = i.int("ProductionYear"),
            trackNumber = i.int("IndexNumber"),
            discNumber = i.int("ParentIndexNumber"),
            durationMs = (i.long("RunTimeTicks") ?: 0) / 10_000,
            dateCreated = i.date("DateCreated"),
            container = i.str("Container") ?: source?.str("Container") ?: "",
            codec = audio?.str("Codec") ?: "",
            bitrate = audio?.int("BitRate") ?: source?.int("Bitrate") ?: 0,
            sampleRate = audio?.int("SampleRate") ?: 0,
            bitDepth = audio?.int("BitDepth") ?: 0,
            channels = audio?.int("Channels") ?: 0,
            size = source?.long("Size") ?: i.long("Size") ?: 0,
            path = i.str("Path") ?: "",
            imageTag = i["ImageTags"]?.jsonObject?.str("Primary"),
            albumImageTag = i.str("AlbumPrimaryImageTag"),
            mediaSourceId = source?.str("Id"),
            lyricsStreamIndex = lyric?.int("Index"),
            playCount = i.userData()?.int("PlayCount") ?: 0,
            favorite = i.userData()?.bool("IsFavorite") ?: false,
            lastPlayed = i.userData()?.date("LastPlayedDate") ?: 0,
        )
    }

    companion object {
        fun normalizeServerUrl(input: String): String {
            var s = input.trim().trimEnd('/')
            if (!s.startsWith("http://") && !s.startsWith("https://")) s = "https://$s"
            if (!s.endsWith("/emby")) s = "$s/emby"
            return s
        }
    }
}

private fun JsonObject.items(): List<JsonObject> = arr("Items").map { it.jsonObject }
internal fun JsonObject.str(k: String): String? = (this[k] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.contentOrNull
internal fun JsonObject.int(k: String): Int? = (this[k] as? JsonPrimitive)?.intOrNull
internal fun JsonObject.long(k: String): Long? = (this[k] as? JsonPrimitive)?.longOrNull
internal fun JsonObject.bool(k: String): Boolean? = (this[k] as? JsonPrimitive)?.booleanOrNull
internal fun JsonObject.arr(k: String): JsonArray = (this[k] as? JsonArray) ?: JsonArray(emptyList())
private fun JsonObject.userData(): JsonObject? = this["UserData"] as? JsonObject
private fun JsonObject.date(k: String): Long = str(k)?.let { runCatching { Instant.parse(it).toEpochMilli() }.getOrNull() } ?: 0
