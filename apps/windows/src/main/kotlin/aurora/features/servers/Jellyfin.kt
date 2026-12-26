package aurora.features.servers

import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.time.Duration
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/**
 * Jellyfin / Emby client. They share the same REST contract, so one adapter covers both.
 *
 * Auth: the API key travels strictly in HTTP request headers (`Authorization: MediaBrowser Token="<key>"`
 * and `X-Emby-Token`), never in URL query parameters.
 */
internal class Jellyfin(rawBase: String, tokenValue: String, sourceKey: String? = null) : MusicServer {

    /** The access token in use; stored so the account can reconnect without the password. */
    val token: String = tokenValue.trim()
    /** Accepts '192.168.1.5:8096' as well as a full URL. */
    val base: String = normalizedBase(rawBase)
    override val source: String = sourceKey ?: "jellyfin#$base"
    private val client get() = sharedHttpNoRedirect

    private fun text(path: String): String {
        val request = HttpRequest.newBuilder(URI("$base$path"))
            .header("Authorization", "MediaBrowser Token=\"$token\"")
            .timeout(Duration.ofSeconds(20)).GET().build()
        val response = client.send(request, limitedBytes(16 * 1024 * 1024))
        check(response.statusCode() == 200) { "Jellyfin HTTP ${response.statusCode()}" }
        return decodeText(response.body())
    }

    override fun ping() { text("/System/Info") }

    override fun capabilities(): Capabilities {
        val info = runCatching { text("/System/Info") }.getOrNull()
        val version = info?.let { JsonDoc.obj(it)?.str("Version") }.orEmpty()
        // No Subsonic playlist endpoints here: report read-only so the UI hides write actions.
        return Capabilities(
            version = version, openSubsonic = false, playlistRead = true,
            playlistWrite = true, starWrite = false, note = tr("Jellyfin/Emby 协议", "Jellyfin/Emby protocol"), serverType = if (version.startsWith("4.")) "emby" else "jellyfin",
            serverVersion = version,
            uploadLyrics = true, refreshLibrary = true, refreshNeedsAdmin = true,
            playlistPublic = true,
            uploadNote = tr("歌曲需文件通道；歌词可用 Jellyfin 原生接口", "Jellyfin native lyrics; songs need the file channel"),
        )
    }

    /** Jellyfin's library refresh; requires an administrator account. */
    fun refreshLibrary() {
        val request = HttpRequest.newBuilder(URI("$base/Library/Refresh"))
            .header("Authorization", "MediaBrowser Token=\"$token\"")
            .timeout(Duration.ofSeconds(20)).POST(HttpRequest.BodyPublishers.noBody()).build()
        val response = client.send(request, limitedText(4 * 1024 * 1024))
        check(response.statusCode() in 200..299) { "Jellyfin HTTP ${response.statusCode()}" }
    }

    override fun probeScanStatus(): ServerScanSnapshot? = runCatching {
        val obj = Json.parseToJsonElement(text("/Items/Counts")).jsonObject
        val songs = obj["SongCount"]?.jsonPrimitive?.contentOrNull?.toLongOrNull() ?: -1L
        val albums = obj["AlbumCount"]?.jsonPrimitive?.contentOrNull?.toLongOrNull() ?: -1L
        val artists = obj["ArtistCount"]?.jsonPrimitive?.contentOrNull?.toLongOrNull() ?: -1L
        if (songs < 0L && albums < 0L && artists < 0L) return@runCatching null
        ServerScanSnapshot(
            count = songs,
            folderCount = albums,
            fingerprint = "$songs|$albums|$artists",
            supportsScanStatus = true,
        )
    }.getOrNull()

    /** Finds a scanned audio item by title/artist after an upload; null until the scan sees it. */
    fun findAudioItem(title: String, artist: String): String? {
        if (title.isBlank()) return null
        val search = URLEncoder.encode(listOf(title, artist).filter { it.isNotBlank() }.joinToString(" "), "UTF-8")
        val body = runCatching {
            text("/Items?IncludeItemTypes=Audio&Recursive=true&SearchTerm=$search&Limit=25&Fields=Artists,AlbumArtist")
        }.getOrNull() ?: return null
        val items = JsonDoc.obj(body)?.get("Items") as? kotlinx.serialization.json.JsonArray ?: return null
        return items.mapNotNull { it as? kotlinx.serialization.json.JsonObject }.firstOrNull { item ->
            val name = (item["Name"] as? kotlinx.serialization.json.JsonPrimitive)?.contentOrNull.orEmpty()
            val artists = buildList {
                (item["Artists"] as? kotlinx.serialization.json.JsonArray)?.forEach { value ->
                    (value as? kotlinx.serialization.json.JsonPrimitive)?.contentOrNull?.let(::add)
                }
                (item["AlbumArtist"] as? kotlinx.serialization.json.JsonPrimitive)?.contentOrNull?.let(::add)
            }
            name.equals(title, true) && (artist.isBlank() || artists.any { it.equals(artist, true) || it.contains(artist, true) })
        }?.let { (it["Id"] as? kotlinx.serialization.json.JsonPrimitive)?.contentOrNull }
    }

    /** Attaches an LRC/enhanced LRC through Jellyfin's native lyrics endpoint. */
    fun uploadLyrics(itemId: String, file: java.nio.file.Path, fileName: String) {
        require(java.nio.file.Files.size(file) <= 4L * 1024L * 1024L) {
            tr("歌词文件超过 4 MiB 上限", "Lyrics file exceeds 4 MiB limit")
        }
        val body = java.nio.file.Files.readAllBytes(file)
        val query = URLEncoder.encode(fileName, "UTF-8")
        post("/Audio/${encode(itemId)}/Lyrics?fileName=$query", body, "text/plain; charset=utf-8")
    }

    /** Replaces the primary image through Jellyfin's image endpoint. */
    fun uploadCover(itemId: String, file: java.nio.file.Path) {
        require(java.nio.file.Files.size(file) <= 16L * 1024L * 1024L) {
            tr("封面文件超过 16 MiB 上限", "Cover image exceeds 16 MiB limit")
        }
        val body = java.nio.file.Files.readAllBytes(file)
        val type = when (file.fileName.toString().substringAfterLast('.', "").lowercase()) {
            "png" -> "image/png"; "webp" -> "image/webp"; else -> "image/jpeg"
        }
        post("/Items/${encode(itemId)}/Images/Primary", body, type)
    }

    private fun post(path: String, body: ByteArray, contentType: String) {
        val request = HttpRequest.newBuilder(URI("$base$path"))
            .header("Authorization", "MediaBrowser Token=\"$token\"")
            .header("Content-Type", contentType)
            .timeout(Duration.ofSeconds(30))
            .POST(HttpRequest.BodyPublishers.ofByteArray(body)).build()
        val response = client.send(request, limitedText(4 * 1024 * 1024))
        check(response.statusCode() in 200..299) { "Jellyfin HTTP ${response.statusCode()}" }
    }

    /** Music library names; empty for non-admin accounts (the endpoint requires elevation). */
    fun libraries(): List<String> = runCatching {
        val body = text("/Library/VirtualFolders")
        kotlinx.serialization.json.Json.parseToJsonElement(body).jsonArray.mapNotNull {
            it.jsonObject["Name"]?.jsonPrimitive?.contentOrNull?.takeIf { name -> name.isNotBlank() }
        }
    }.getOrDefault(emptyList())

    @Volatile private var cachedUserId: String? = null

    /**
     * Jellyfin 10.8 and Emby 4.x require a user-scoped path (`/Users/{id}/Items`) for reliable
     * audio and playlist queries. Resolved lazily on demand and cached for the client lifetime.
     */
    private fun resolveUserId(): String? {
        cachedUserId?.takeIf(String::isNotBlank)?.let { return it }
        val resolved = runCatching {
            JsonDoc.obj(text("/Users/Me"))?.str("Id")?.takeIf(String::isNotBlank)
        }.getOrNull() ?: runCatching {
            Json.parseToJsonElement(text("/Users")).jsonArray
                .mapNotNull { it as? kotlinx.serialization.json.JsonObject }
                .firstOrNull()?.get("Id")?.jsonPrimitive?.contentOrNull?.takeIf(String::isNotBlank)
        }.getOrNull()
        if (!resolved.isNullOrBlank()) {
            cachedUserId = resolved
            return resolved
        }
        return null
    }

    private fun itemsPage(query: String): List<kotlinx.serialization.json.JsonObject> {
        var directError: Exception? = null
        val direct = try {
            parseItemsStrict(text("/Items?$query"))
        } catch (e: Exception) {
            directError = e
            null
        }
        if (!direct.isNullOrEmpty()) return direct
        val userId = resolveUserId()
        if (userId != null) {
            var scopedError: Exception? = null
            val scoped = try {
                parseItemsStrict(text("/Users/${encode(userId)}/Items?$query"))
            } catch (e: Exception) {
                scopedError = e
                null
            }
            if (scoped != null) return scoped
            if (direct != null) return direct
            if (directError != null && scopedError != null) scopedError.addSuppressed(directError)
            throw (scopedError ?: directError ?: IllegalStateException("Jellyfin items query failed"))
        }
        if (direct != null) return direct
        throw (directError ?: IllegalStateException("Jellyfin items query failed"))
    }

    /** Every audio item in the library, mapped onto the common [ServerSong] shape. */
    fun songs(limit: Int = Int.MAX_VALUE): List<ServerSong> {
        val fields = "Fields=Path,MediaSources,Album,AlbumArtist,Artists,IndexNumber,ParentIndexNumber,ProductionYear&EnableUserData=true"
        var start = 0
        val page = 500
        val cap = limit.coerceIn(1, 200_000)
        val byId = LinkedHashMap<String, ServerSong>()
        while (byId.size < cap) {
            val objects = itemsPage("IncludeItemTypes=Audio&Recursive=true&Limit=$page&StartIndex=$start&$fields")
            if (objects.isEmpty()) break
            val before = byId.size
            for (item in objects) {
                val parsed = parse(item)
                byId.putIfAbsent(parsed.track.id, parsed)
                if (byId.size >= cap) break
            }
            if (objects.size < page || byId.size == before) break
            start += page
        }
        return byId.values.toList()
    }

    /** Starred/favourite audio items reported by Jellyfin/Emby. */
    fun favoriteSongs(limit: Int = Int.MAX_VALUE): List<ServerSong> {
        val fields = "Fields=Path,MediaSources,Album,AlbumArtist,Artists,IndexNumber,ParentIndexNumber,ProductionYear&EnableUserData=true"
        var start = 0
        val page = 500
        val cap = limit.coerceIn(1, 200_000)
        val byId = LinkedHashMap<String, ServerSong>()
        while (byId.size < cap) {
            val objects = itemsPage("IncludeItemTypes=Audio&Recursive=true&Filters=IsFavorite&Limit=$page&StartIndex=$start&$fields")
            if (objects.isEmpty()) break
            val before = byId.size
            for (item in objects) {
                val parsed = parse(item).copy(starred = true)
                byId.putIfAbsent(parsed.track.id, parsed)
                if (byId.size >= cap) break
            }
            if (objects.size < page || byId.size == before) break
            start += page
        }
        return byId.values.toList()
    }

    private fun parseItemsStrict(body: String): List<kotlinx.serialization.json.JsonObject> {
        val root = JsonDoc.obj(body) ?: error("Invalid Jellyfin JSON response")
        val items = root["Items"] as? kotlinx.serialization.json.JsonArray
            ?: error("Jellyfin response missing Items array")
        return items.mapNotNull { it as? kotlinx.serialization.json.JsonObject }
    }

    /** Parses one `/Items` page; pure so tests can feed recorded payloads. */
    internal fun parseItems(body: String): List<kotlinx.serialization.json.JsonObject> =
        JsonDoc.obj(body)?.objects("Items").orEmpty()

    private fun postJson(path: String, json: String): String {
        val request = HttpRequest.newBuilder(URI("$base$path"))
            .header("Authorization", "MediaBrowser Token=\"$token\"")
            .header("Content-Type", "application/json")
            .timeout(Duration.ofSeconds(30))
            .POST(HttpRequest.BodyPublishers.ofString(json, Charsets.UTF_8)).build()
        val response = client.send(request, limitedText(4 * 1024 * 1024))
        check(response.statusCode() in 200..299) { "Jellyfin HTTP ${response.statusCode()}" }
        return response.body()
    }

    private fun playlistName(id: String): String =
        runCatching { JsonDoc.obj(text("/Items/${encode(id)}"))?.str("Name").orEmpty() }.getOrDefault("")

    /** Playlists shown in My Playlists. Visibility comes from the server's IsPublic field. */
    fun playlists(): List<ServerItem> {
        return itemsPage("IncludeItemTypes=Playlist&Recursive=true&Limit=500&Fields=ChildCount,IsPublic").mapNotNull { item ->
            val id = item["Id"]?.jsonPrimitive?.contentOrNull ?: return@mapNotNull null
            val name = item["Name"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank { "Playlist" }
            val count = item["ChildCount"]?.jsonPrimitive?.contentOrNull.orEmpty()
            ServerItem(ServerKind.PLAYLIST, id, name,
                if (count.isBlank()) "" else tf("%d 首", "%d songs", count.toIntOrNull() ?: 0), false, isPublic = item.boolean("IsPublic"))
        }
    }

    fun playlistSongs(id: String): List<ServerSong> {
        val fields = "Fields=Path,MediaSources,Album,AlbumArtist,Artists,IndexNumber,ParentIndexNumber,ProductionYear&EnableUserData=true"
        val direct = runCatching { parseItems(text("/Playlists/${encode(id)}/Items?$fields")) }.getOrNull()
        if (!direct.isNullOrEmpty()) return direct.map { parse(it) }
        val userId = resolveUserId()
        if (userId != null) {
            val scoped = runCatching {
                parseItems(text("/Playlists/${encode(id)}/Items?UserId=${encode(userId)}&$fields"))
            }.getOrNull()
            if (!scoped.isNullOrEmpty()) return scoped.map { parse(it) }
        }
        return (direct ?: emptyList()).map { parse(it) }
    }

    /** Replaces the playlist order and visibility; Jellyfin/Emby both use IsPublic here. */
    fun updatePlaylist(id: String, name: String, songIds: List<String>, isPublic: Boolean) {
        val payload = kotlinx.serialization.json.buildJsonObject {
            put("Name", kotlinx.serialization.json.JsonPrimitive(name.ifBlank { playlistName(id) }))
            put("Ids", kotlinx.serialization.json.JsonArray(songIds.map { kotlinx.serialization.json.JsonPrimitive(it) }))
            put("IsPublic", kotlinx.serialization.json.JsonPrimitive(isPublic))
            put("MediaType", kotlinx.serialization.json.JsonPrimitive("Audio"))
        }
        postJson("/Playlists/${encode(id)}", payload.toString())
    }

    fun setPlaylistPublic(id: String, public: Boolean) {
        val songs = playlistSongs(id).map { it.track.id }
        updatePlaylist(id, playlistName(id), songs, public)
    }

    fun addSong(playlistId: String, songId: String) {
        val request = HttpRequest.newBuilder(URI("$base/Playlists/${encode(playlistId)}/Items?Ids=${encode(songId)}"))
            .header("Authorization", "MediaBrowser Token=\"$token\"")
            .timeout(Duration.ofSeconds(20)).POST(HttpRequest.BodyPublishers.noBody()).build()
        val response = client.send(request, limitedText(4 * 1024 * 1024))
        check(response.statusCode() in 200..299) { "Jellyfin HTTP ${response.statusCode()}" }
    }

    /** Deletes a playlist item on Jellyfin/Emby; the audio files themselves stay. */
    fun deletePlaylist(id: String) {
        val request = HttpRequest.newBuilder(URI("$base/Items/${encode(id)}"))
            .header("Authorization", "MediaBrowser Token=\"$token\"")
            .timeout(Duration.ofSeconds(20)).DELETE().build()
        val response = client.send(request, limitedText(4 * 1024 * 1024))
        check(response.statusCode() in 200..299) { "Jellyfin HTTP ${response.statusCode()}" }
    }

    /** Removes one song by rewriting the playlist with its current order and visibility. */
    fun removeSong(playlistId: String, songId: String, isPublic: Boolean = true) {
        val remaining = playlistSongs(playlistId).map { it.track.id }.filterNot { it == songId }
        updatePlaylist(playlistId, playlistName(playlistId), remaining, isPublic)
    }

    fun createPlaylist(name: String, songIds: List<String>, isPublic: Boolean = true) {
        val payload = kotlinx.serialization.json.buildJsonObject {
            put("Name", kotlinx.serialization.json.JsonPrimitive(name.trim()))
            put("Ids", kotlinx.serialization.json.JsonArray(songIds.map { kotlinx.serialization.json.JsonPrimitive(it) }))
            put("MediaType", kotlinx.serialization.json.JsonPrimitive("Audio"))
            put("IsPublic", kotlinx.serialization.json.JsonPrimitive(isPublic))
        }
        postJson("/Playlists", payload.toString())
    }

    fun reorderPlaylist(id: String, name: String, songIds: List<String>, isPublic: Boolean = true) =
        updatePlaylist(id, name, songIds, isPublic)

    /** Convenience for tests: the songs in one `/Items` page. */
    internal fun songsFrom(body: String): List<ServerSong> = parseItems(body).map { parse(it) }

    private fun kotlinx.serialization.json.JsonObject.boolean(name: String): Boolean? =
        get(name)?.let { runCatching { it.jsonPrimitive.content.toBooleanStrict() }.getOrNull() }

    private fun parse(item: kotlinx.serialization.json.JsonObject): ServerSong {
        fun field(name: String): String = decodeLiteralUnicodeEscapes(when (val node = item[name]) {
            is kotlinx.serialization.json.JsonPrimitive -> node.contentOrNull.orEmpty()
            is kotlinx.serialization.json.JsonArray -> (node.firstOrNull() as? kotlinx.serialization.json.JsonPrimitive)?.contentOrNull.orEmpty()
            else -> ""
        })
        fun number(name: String): Int = item.int(name)
        val id = field("Id")
        val path = field("Path")
        val mediaSource = (item["MediaSources"] as? kotlinx.serialization.json.JsonArray)
            ?.firstOrNull() as? kotlinx.serialization.json.JsonObject
        val audioStream = (mediaSource?.get("MediaStreams") as? kotlinx.serialization.json.JsonArray)
            ?.mapNotNull { it as? kotlinx.serialization.json.JsonObject }
            ?.firstOrNull { it.str("Type").equals("Audio", ignoreCase = true) }
        val suffix = path.substringAfterLast('.', "").lowercase()
            .ifBlank { mediaSource?.str("Container")?.lowercase().orEmpty() }
            .ifBlank { audioStream?.str("Codec")?.lowercase().orEmpty() }
        val samplingRate = (audioStream?.int("SampleRate") ?: 0).coerceAtLeast(0)
        val bitDepth = (audioStream?.int("BitDepth") ?: 0).coerceAtLeast(0)
        val channelCount = (audioStream?.int("Channels") ?: 0).coerceAtLeast(0)
        val rawBitrateBps = (audioStream?.int("BitRate") ?: 0).takeIf { it > 0 }
            ?: (mediaSource?.int("Bitrate") ?: 0)
        val bitRate = if (rawBitrateBps >= 1000) rawBitrateBps / 1000 else rawBitrateBps.coerceAtLeast(0)
        val fileBytes = mediaSource?.get("Size")?.jsonPrimitive?.contentOrNull?.toLongOrNull()?.takeIf { it > 0 } ?: -1L
        val track = Track(
            id = id,
            title = field("Name"),
            artist = field("AlbumArtist").ifBlank { field("Artists") },
            album = field("Album"),
            source = source,
            coverId = field("AlbumId"),
            number = number("IndexNumber"),
            albumArtist = field("AlbumArtist"),
            disc = number("ParentIndexNumber"),
            fileBytes = fileBytes,
            durationMs = (item["RunTimeTicks"]?.jsonPrimitive?.contentOrNull?.toLongOrNull() ?: 0L) / 10_000,
            format = suffix.uppercase(),
            playCount = (item["UserData"] as? kotlinx.serialization.json.JsonObject)
                ?.get("PlayCount")?.jsonPrimitive?.contentOrNull?.toIntOrNull(),
            samplingRate = samplingRate,
            bitDepth = bitDepth,
            channelCount = channelCount,
            bitRate = bitRate,
            filePath = path,
        )
        return ServerSong(track, starred = false, suffix = suffix)
    }

    private fun unescape(value: String) = value
        .replace("\\\"", "\"").replace("\\n", "\n").replace("\\t", "\t").replace("\\\\", "\\")

    private fun sessionAuthHeader(): String =
        "MediaBrowser Client=\"$AURORA_CLIENT_NAME\", Device=\"Windows\", DeviceId=\"aurora-windows\", Version=\"1.0.0\", Token=\"$token\""

    private fun requireSong(track: Track) {
        require(track.source == source && track.streamUrl.isEmpty()) {
            tr("请先连接这首歌所属的服务器和账号；电台不支持此操作", "Connect the server and account that own this track first; radio does not support this action")
        }
    }

    /**
     * Resolves the real authenticated Jellyfin/Emby account `Name` or `Id` via `/Users/Me`
     * (essential for Quick Connect and API Key logins so same-domain accounts never share `"jellyfin"`).
     */
    fun resolveAuthenticatedUser(fallbackHint: String = ""): String {
        val meObj = runCatching { JsonDoc.obj(text("/Users/Me")) }.getOrNull()
        val fromMe = meObj?.str("Name")?.trim()?.takeIf { it.isNotEmpty() }
            ?: meObj?.str("Id")?.trim()?.takeIf { it.isNotEmpty() }
        if (!fromMe.isNullOrEmpty()) {
            meObj?.str("Id")?.trim()?.takeIf { it.isNotEmpty() }?.let { cachedUserId = it }
            return sanitizeUserIdentifier(fromMe)
        }
        val hint = fallbackHint.trim()
        if (hint.isNotEmpty() && !hint.equals("jellyfin", ignoreCase = true) && !hint.equals("emby", ignoreCase = true)) {
            return sanitizeUserIdentifier(hint)
        }
        return tokenFingerprintUser(token)
    }

    /** Direct file stream target (`static=true` disables transcoding; credentials stay in headers). */
    override fun streamTarget(track: Track): ServerStreamTarget = ServerStreamTarget(
        url = "$base/Audio/${encode(track.id)}/stream?static=true",
        headers = mapOf(
            "Authorization" to "MediaBrowser Token=\"$token\"",
            "X-Emby-Token" to token,
        ),
    )

    override fun reportNowPlaying(track: Track) {
        requireSong(track)
        val payload = kotlinx.serialization.json.buildJsonObject {
            put("ItemId", kotlinx.serialization.json.JsonPrimitive(track.id))
            put("PlayMethod", kotlinx.serialization.json.JsonPrimitive("DirectStream"))
            put("CanSeek", kotlinx.serialization.json.JsonPrimitive(true))
            put("IsPaused", kotlinx.serialization.json.JsonPrimitive(false))
            put("PositionTicks", kotlinx.serialization.json.JsonPrimitive(0L))
        }
        val request = HttpRequest.newBuilder(URI("$base/Sessions/Playing"))
            .header("Authorization", sessionAuthHeader())
            .header("Content-Type", "application/json")
            .timeout(Duration.ofSeconds(15))
            .POST(HttpRequest.BodyPublishers.ofString(payload.toString(), Charsets.UTF_8))
            .build()
        val response = client.send(request, limitedText(1024 * 1024))
        check(response.statusCode() in 200..299) { "Jellyfin Sessions/Playing HTTP ${response.statusCode()}" }
    }

    override fun reportScrobble(track: Track, startedAtMs: Long, positionMs: Long) {
        requireSong(track)
        val userId = resolveUserId() ?: return
        val request = HttpRequest.newBuilder(URI("$base/Users/${encode(userId)}/PlayedItems/${encode(track.id)}"))
            .header("Authorization", sessionAuthHeader())
            .timeout(Duration.ofSeconds(15))
            .POST(HttpRequest.BodyPublishers.noBody())
            .build()
        val response = client.send(request, limitedText(1024 * 1024))
        check(response.statusCode() in 200..299) { "Jellyfin PlayedItems HTTP ${response.statusCode()}" }
    }

    override fun cover(track: Track, size: Int): ByteArray? {
        val album = track.coverId.ifBlank { return null }
        val edge = size.coerceIn(32, 1024)
        val request = HttpRequest.newBuilder(
            URI("$base/Items/${encode(album)}/Images/Primary?maxWidth=$edge&maxHeight=$edge&quality=90"),
        ).header("Authorization", "MediaBrowser Token=\"$token\"")
            .timeout(Duration.ofSeconds(20)).GET().build()
        val response = client.send(request, limitedBytes(16 * 1024 * 1024))
        val ct = response.headers().firstValue("Content-Type").orElse("")
        return response.body().takeIf { response.statusCode() == 200 && isValidRasterImage(it, ct) }
    }

    private fun encode(value: String) = URLEncoder.encode(value, Charsets.UTF_8)
    companion object {
        internal fun sanitizeUserIdentifier(raw: String): String =
            raw.trim().replace('#', '_').filterNot { it.isISOControl() }.take(120)

        internal fun tokenFingerprintUser(token: String): String {
            val digest = java.security.MessageDigest.getInstance("SHA-256")
                .digest(token.trim().toByteArray(Charsets.UTF_8))
            return "jf-" + java.util.HexFormat.of().formatHex(digest).take(12)
        }

        /** True for a value that is already an API key (Jellyfin keys are 32 hex chars). */
        fun looksLikeApiKey(value: String): Boolean {
            val v = value.trim()
            return (v.length == 32 && v.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }) ||
                (v.length >= 20 && v.none { it.isWhitespace() } && v.any { it.isDigit() } && v.all { it.isLetterOrDigit() || it == '-' })
        }

        /** Username + password login; returns a client holding the issued access token. */
        fun login(base: String, user: String, password: String): Jellyfin {
            val normalized = normalizedBase(base)
            val body = kotlinx.serialization.json.buildJsonObject {
                put("Username", kotlinx.serialization.json.JsonPrimitive(user))
                put("Pw", kotlinx.serialization.json.JsonPrimitive(password))
            }.toString()
            val request = HttpRequest.newBuilder(URI("$normalized/Users/AuthenticateByName"))
                .header("Content-Type", "application/json")
                .header("X-Emby-Authorization", authHeader())
                .timeout(Duration.ofSeconds(20))
                .POST(HttpRequest.BodyPublishers.ofString(body, Charsets.UTF_8))
                .build()
            val response = sharedHttpNoRedirect.send(request, limitedBytes(1024 * 1024))
            val text = decodeText(response.body())
            check(response.statusCode() == 200) {
                if (response.statusCode() == 401) tr("账号或密码错误", "Incorrect username or password") else tf("登录失败：HTTP %d", "Login failed: HTTP %d", response.statusCode())
            }
            val token = Regex("\"AccessToken\"\\s*:\\s*\"([^\"]+)\"").find(text)?.groupValues?.get(1)
                ?: error(tr("登录响应里没有 AccessToken", "Login response has no AccessToken"))
            return Jellyfin(normalized, token)
        }

        /** Result of starting a Quick Connect handshake: paste this code into the server's web UI. */
        data class QuickConnect(val secret: String, val code: String)

        private fun authHeader() =
            "MediaBrowser Client=\"$AURORA_CLIENT_NAME\", Device=\"Windows\", DeviceId=\"aurora-windows\", Version=\"1.0.0\""

        internal fun normalizedBase(base: String): String =
            HttpClients.validateServerBaseUrl(base)

        /** Unauthenticated `/System/Info/Public` identity lookup (Android H1-grade LAN verification). */
        internal fun fetchPublicServerId(base: String): String? =
            ServerEndpointResolver.fetchJellyfinPublicServerId(base)

        /** Starts Quick Connect; no password is involved, the user approves the code on the server. */
        fun quickConnectInitiate(base: String): QuickConnect {
            val request = HttpRequest.newBuilder(URI("${normalizedBase(base)}/QuickConnect/Initiate"))
                .header("Authorization", authHeader())
                .header("Content-Type", "application/json")
                .timeout(Duration.ofSeconds(15))
                .POST(HttpRequest.BodyPublishers.noBody())
                .build()
            val response = sharedHttpNoRedirect
                .send(request, limitedBytes(1024 * 1024))
            val text = decodeText(response.body())
            check(response.statusCode() == 200) { tf("Quick Connect 不可用：HTTP %d", "Quick Connect is unavailable: HTTP %d", response.statusCode()) }
            val secret = Regex("\"Secret\"\\s*:\\s*\"([^\"]+)\"").find(text)?.groupValues?.get(1)
                ?: error(tr("Quick Connect 响应里没有 Secret", "Quick Connect response has no Secret"))
            val code = Regex("\"Code\"\\s*:\\s*\"([^\"]+)\"").find(text)?.groupValues?.get(1).orEmpty()
            return QuickConnect(secret, code)
        }

        /**
         * Polls Quick Connect. Returns the issued access token once the user approved the code on
         * the server, or null while it is still pending.
         */
        fun quickConnectToken(base: String, secret: String): String? {
            val encoded = java.net.URLEncoder.encode(secret, "UTF-8")
            val check = HttpRequest.newBuilder(URI("${normalizedBase(base)}/QuickConnect/Connect?Secret=$encoded"))
                .header("Authorization", authHeader())
                .timeout(Duration.ofSeconds(15))
                .GET()
                .build()
            val status = sharedHttpNoRedirect.send(check, limitedBytes(1024 * 1024))
            if (status.statusCode() != 200) return null
            val info = decodeText(status.body())
            if (!Regex("\"Authenticated\"\\s*:\\s*true").containsMatchIn(info)) return null

            val body = kotlinx.serialization.json.buildJsonObject {
                put("Secret", kotlinx.serialization.json.JsonPrimitive(secret))
            }.toString()
            val request = HttpRequest.newBuilder(URI("${normalizedBase(base)}/Users/AuthenticateWithQuickConnect"))
                .header("Authorization", authHeader())
                .header("Content-Type", "application/json")
                .timeout(Duration.ofSeconds(20))
                .POST(HttpRequest.BodyPublishers.ofString(body, Charsets.UTF_8))
                .build()
            val response = sharedHttpNoRedirect.send(request, limitedBytes(1024 * 1024))
            val text = decodeText(response.body())
            check(response.statusCode() == 200) { tf("Quick Connect 登录失败：HTTP %d", "Quick Connect login failed: HTTP %d", response.statusCode()) }
            return Regex("\"AccessToken\"\\s*:\\s*\"([^\"]+)\"").find(text)?.groupValues?.get(1)
        }
    }
}
