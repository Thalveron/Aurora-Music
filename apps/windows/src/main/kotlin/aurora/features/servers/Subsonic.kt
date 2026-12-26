package aurora.features.servers

import kotlinx.serialization.json.*
import org.jaudiotagger.audio.AudioFileIO
import org.jaudiotagger.tag.FieldKey
import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.nio.file.FileAlreadyExistsException
import java.nio.file.Files
import java.nio.file.Path
import java.security.MessageDigest
import java.security.SecureRandom
import java.time.Duration
import java.time.Instant
import java.time.OffsetDateTime
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

private fun JsonObject.text(key: String) = decodeLiteralUnicodeEscapes((get(key) as? JsonPrimitive)?.contentOrNull.orEmpty())
private fun JsonObject.items(key: String) = (get(key) as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }
private class ApiError(val code: Int, message: String) : IllegalStateException(message)

internal enum class ServerKind(val label: String) {
    ALBUM("专辑"), ARTIST("歌手"), PLAYLIST("歌单"), RADIO("电台")
}
internal enum class AlbumOrder(val parameter: String, val label: String) {
    NAME("alphabeticalByName", "按名称"), RECENT("recent", "最近播放"), NEWEST("newest", "最近添加"),
    FREQUENT("frequent", "最常播放"), RANDOM("random", "随机推荐")
}
internal data class ServerItem(
    val kind: ServerKind, val id: String, val name: String, val subtitle: String,
    val starred: Boolean, val streamUrl: String = "", val homepage: String = "", val coverId:String="",
    /** null means the server did not report visibility; false hides the control when unsupported. */
    val isPublic: Boolean? = null,
)
internal data class ServerSong(val track: Track, val starred: Boolean, val suffix: String = "")
internal data class ServerContents(
    val items: List<ServerItem> = emptyList(), val songs: List<ServerSong> = emptyList(),
    val detail: ServerItem? = null, val description: String = ""
)
internal fun httpRadioUrl(value: String): String {
    val uri = runCatching { URI(value.trim()) }.getOrNull()
    require(uri != null && uri.scheme?.lowercase() in setOf("https", "http") &&
        uri.host != null && uri.userInfo == null) { tr("请输入有效且不含账号的 HTTP(S) 地址", "Enter a valid HTTP(S) address without credentials") }
    return uri.scheme.lowercase() + ":" + uri.toASCIIString().substringAfter(':')
}

private val forbidden = Regex("""[<>:"/\\|?*\p{Cntrl}]""")
private val deviceName = Regex("""(?i)(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])""")
private fun safeName(raw: String): String {
    val noTraversal = raw.replace("..", "_")
    val cleaned = noTraversal.replace(forbidden, "_").trim().trim('.').ifBlank { tr("未命名", "Untitled") }
    val stem = cleaned.take(cleaned.offsetByCodePoints(0, cleaned.codePointCount(0, cleaned.length).coerceAtMost(50)))
        .trimEnd(' ', '.').ifEmpty { tr("未命名", "Untitled") }
    return if (deviceName.matches(stem.substringBefore('.').trimEnd())) "_$stem" else stem
}
internal fun uniqueDestination(dir: Path, title: String, extension: String, create: (Path) -> Unit): Path {
    val stem = safeName(title)
    var n = 1
    while (true) {
        val path = dir.resolve(if (n == 1) "$stem$extension" else "$stem ($n)$extension").normalize()
        require(path.parent == dir.normalize()) { tr("非法文件名", "Invalid file name") }
        try { create(path); return path } catch (_: FileAlreadyExistsException) { n++ }
    }
}
internal fun createDownloadFolder(root: Path, title: String): Path =
    uniqueDestination(root, title, "") { Files.createDirectory(it) }

private val audioExtensions = setOf("mp3", "flac", "ogg", "oga", "opus", "aac", "m4a", "alac", "wav", "aiff",
    "aif", "ape", "wma", "mp4", "m4b", "dsf", "dff", "wv", "mka", "webm", "mp2", "ac3", "tta")
private val mimeExtensions = mapOf("audio/mpeg" to "mp3", "audio/mp4" to "m4a", "audio/x-m4a" to "m4a",
    "audio/ogg" to "ogg", "application/ogg" to "ogg", "audio/flac" to "flac", "audio/x-flac" to "flac",
    "audio/wav" to "wav", "audio/x-wav" to "wav", "audio/aac" to "aac", "audio/opus" to "opus")

/** True for loopback and RFC1918 literal addresses, the only places plain http is accepted. */
internal fun isPrivateHost(host: String): Boolean = HttpClients.isPrivateHost(host)

/** True for loopback, RFC1918, and local mDNS/LAN hostnames that external friends cannot reach. */
internal fun isPrivateOrLocalHost(host: String): Boolean {
    val name = host.trim().lowercase().trim('[', ']')
    if (name.isEmpty()) return true
    if (isPrivateHost(name)) return true
    return name.endsWith(".local") || name.endsWith(".lan") || name.endsWith(".home") || !name.contains('.')
}

private val shareSensitiveQueryKeys = setOf(
    "u", "p", "t", "s", "password", "pass", "token", "salt",
    "api_key", "apikey", "access_token", "x-plex-token", "x-emby-token",
)

private fun stripSensitiveShareQuery(rawQuery: String?): String? {
    if (rawQuery.isNullOrEmpty()) return null
    val kept = rawQuery.split('&').filter { part ->
        val key = part.substringBefore('=').lowercase()
        key.isNotEmpty() && key !in shareSensitiveQueryKeys
    }
    return kept.joinToString("&").ifEmpty { null }
}

/** Validates that a share URL uses http(s), has no control characters or userInfo, and strips auth query params. */
internal fun validateShareUrl(rawUrl: String): String {
    val trimmed = rawUrl.trim()
    require(trimmed.isNotEmpty() && trimmed.none { it.isISOControl() }) {
        tr("服务器返回的分享链接格式无效", "Server returned an invalid share URL")
    }
    val uri = URI(trimmed)
    val scheme = uri.scheme?.lowercase().orEmpty()
    val host = uri.host?.trim().orEmpty()
    require(scheme in setOf("https", "http") && host.isNotEmpty() && uri.userInfo == null) {
        tr("分享链接必须为不含凭据的 http(s):// 地址", "Share URL must be a valid http(s):// address without credentials")
    }
    val cleanQuery = stripSensitiveShareQuery(uri.rawQuery)
    return buildString {
        append(scheme).append("://").append(uri.rawAuthority)
        append(uri.rawPath.orEmpty())
        if (!cleanQuery.isNullOrEmpty()) append('?').append(cleanQuery)
        if (!uri.rawFragment.isNullOrEmpty()) append('#').append(uri.rawFragment)
    }
}

/**
 * Rewrites a Subsonic/Navidrome share URL so its scheme, host, and port come from [publicBaseUrl],
 * preserving the `/share/...` path, sanitized query, and fragment without leaking internal LAN IPs.
 */
internal fun rewriteShareUrl(rawUrl: String, publicBaseUrl: String): String {
    val safeRaw = validateShareUrl(rawUrl)
    val cleanBase = publicBaseUrl.trim().trimEnd('/')
    if (cleanBase.isEmpty()) return safeRaw
    require(cleanBase.none { it.isISOControl() }) {
        tr("公网分享地址格式无效，请输入完整的 https:// 域名或端口", "Invalid public share URL; enter a full https:// URL")
    }
    val baseUri = URI(cleanBase)
    val baseScheme = baseUri.scheme?.lowercase().orEmpty()
    val baseHost = baseUri.host?.trim().orEmpty()
    require(baseScheme in setOf("https", "http") && baseHost.isNotEmpty() && baseUri.userInfo == null &&
        baseUri.rawQuery == null && baseUri.rawFragment == null) {
        tr("公网分享地址格式无效，请输入完整的 https:// 域名或端口", "Invalid public share URL; enter a full https:// URL")
    }
    require(baseScheme == "https" || isPrivateHost(baseHost)) {
        tr("公网服务器必须使用 HTTPS", "Public servers require HTTPS")
    }
    val rawUri = URI(safeRaw)
    val basePath = baseUri.rawPath.orEmpty().trimEnd('/')
    val rawPath = rawUri.rawPath.orEmpty().let { if (it.startsWith("/")) it else "/$it" }
    val mergedPath = if (basePath.isNotEmpty() && !rawPath.startsWith("$basePath/")) {
        "$basePath$rawPath"
    } else {
        rawPath
    }
    val cleanQuery = stripSensitiveShareQuery(rawUri.rawQuery)
    return buildString {
        append(baseScheme).append("://").append(baseUri.rawAuthority)
        append(mergedPath)
        if (!cleanQuery.isNullOrEmpty()) append('?').append(cleanQuery)
        if (!rawUri.rawFragment.isNullOrEmpty()) append('#').append(rawUri.rawFragment)
    }
}

internal const val MAX_DOWNLOAD_BYTES = 2L * 1024 * 1024 * 1024
/** What a server says it can do; drives which playlist/star actions the UI offers. */
data class Capabilities(
    val version: String,
    val openSubsonic: Boolean,
    val playlistRead: Boolean,
    val playlistWrite: Boolean,
    val starWrite: Boolean,
    val note: String,
    val serverType: String = "",
    val serverVersion: String = "",
    /** Native lyric/cover endpoints, when the protocol has them. */
    val uploadLyrics: Boolean = false,
    /** Whether updatePlaylist exposes a meaningful public/private flag. */
    val playlistPublic: Boolean = false,
    /** Whether the server can be told to rescan after files were written through a transport. */
    val refreshLibrary: Boolean = false,
    val refreshNeedsAdmin: Boolean = false,
    /** Human readable hint shown next to an upload target. */
    val uploadNote: String = "",
) {
    fun describe(): String = buildString {
        append("Subsonic ").append(version.ifBlank { "?" })
        if (openSubsonic) append(" · OpenSubsonic")
        append(tr(" · 歌单", " · Playlists")).append(if (playlistRead) (if (playlistWrite) tr("读写", "Read/write") else tr("只读", "Read-only")) else tr("不支持", "Not supported"))
        append(tr(" · 收藏", " · Favourites")).append(if (starWrite) tr("可写", "Writable") else tr("只读", "Read-only"))
        if (note.isNotBlank()) append("（").append(note).append("）")
    }
}

/**
 * Playlist editing needs Subsonic 1.14 or an OpenSubsonic extension; older servers only
 * expose the read side, so the client must not offer write actions there.
 */
internal fun playlistWriteSupported(version: String, openSubsonic: Boolean): Boolean {
    if (openSubsonic) return true
    val parts = version.split('.').mapNotNull { it.trim().toIntOrNull() }
    if (parts.size < 2) return false
    return parts[0] > 1 || (parts[0] == 1 && parts[1] >= 14)
}
internal fun auroraClientName(
    osName: String = System.getProperty("os.name").orEmpty(),
    vmName: String = System.getProperty("java.vm.name").orEmpty(),
    vendorUrl: String = System.getProperty("java.vendor.url").orEmpty(),
): String {
    val os = osName.trim().lowercase()
    val vm = vmName.trim().lowercase()
    val vendor = vendorUrl.trim().lowercase()
    val platform = when {
        "android" in os || "dalvik" in vm || "android" in vendor -> "Android"
        "iphone" in os || "ios" in os -> "iPhone"
        "win" in os -> "Windows"
        "mac" in os || "darwin" in os -> "Mac"
        "linux" in os -> "Linux"
        else -> ""
    }
    return if (platform.isEmpty()) "Aurora Music" else "Aurora Music $platform"
}

internal val AURORA_CLIENT_NAME: String = auroraClientName()

class Subsonic(address: String, val user: String, private val password: String, sourceKey: String? = null) : MusicServer {
    val base = HttpClients.validateServerBaseUrl(address).also {
        require(user.isNotBlank() && password.isNotEmpty()) { tr("请输入用户名和密码", "Enter a username and password") }
    }
    override val source: String = sourceKey ?: "$base#${encode(user)}"
    private val client get() = sharedHttpNoRedirect
    private val random = SecureRandom()

    internal companion object {
        val CLIENT_NAME: String get() = AURORA_CLIENT_NAME
        const val MAX_API_BYTES = 32 * 1024 * 1024
        const val MAX_LYRICS_BYTES = 16 * 1024 * 1024
    }

    /** Negotiated at ping time: some servers reject a version higher than they implement. */
    private var protocolVersion = "1.16.1"

    internal data class SubsonicAuthPayload(
        val username: String,
        val token: String,
        val salt: String,
        val version: String,
        val client: String,
    )

    /** Produces a fresh random-salt Subsonic auth token pair without exposing plaintext password. */
    internal fun authPayload(): SubsonicAuthPayload {
        val salt = java.util.HexFormat.of().formatHex(ByteArray(16).also(random::nextBytes))
        val token = java.util.HexFormat.of().formatHex(MessageDigest.getInstance("MD5").digest((password + salt).toByteArray()))
        return SubsonicAuthPayload(
            username = user,
            token = token,
            salt = salt,
            version = protocolVersion,
            client = CLIENT_NAME,
        )
    }
    private fun encode(value: String) = URLEncoder.encode(value, Charsets.UTF_8).replace("+", "%20")
    private fun uri(method: String, vararg args: Pair<String,String>): URI {
        val salt = java.util.HexFormat.of().formatHex(ByteArray(16).also(random::nextBytes))
        val token = java.util.HexFormat.of().formatHex(MessageDigest.getInstance("MD5").digest((password + salt).toByteArray()))
        val params = listOf("u" to user,"t" to token,"s" to salt,"v" to protocolVersion,"c" to CLIENT_NAME,"f" to "json") + args
        return URI("$base/rest/$method.view?" + params.joinToString("&") { "${it.first}=${encode(it.second)}" })
    }
    private fun bytes(method: String, vararg args: Pair<String,String>): ByteArray {
        val req = HttpRequest.newBuilder(uri(method,*args)).timeout(Duration.ofSeconds(25)).GET().build()
        val res = client.send(req, HttpResponse.BodyHandlers.ofInputStream())
        if (res.statusCode() == 404) {
            res.body().close()
            throw HttpEndpointMissing()
        }
        if (res.statusCode() != 200) {
            res.body().close()
            error("$method：HTTP ${res.statusCode()}")
        }
        return res.body().use { input ->
            val body = input.readNBytes(MAX_API_BYTES + 1)
            check(body.size <= MAX_API_BYTES) { tf("%s：响应过大", "Response is too large: %s", method) }
            body
        }
    }
    private fun call(method: String, vararg args: Pair<String,String>): JsonObject {
        val root = JsonDoc.obj(decodeText(bytes(method, *args)))
            ?: throw ApiError(-1, tf("Subsonic %s 返回了无效响应", "Subsonic %s returned an invalid response", method))
        val obj = root["subsonic-response"] as? JsonObject
            ?: throw ApiError(-1, tf("Subsonic %s 返回了无效响应", "Subsonic %s returned an invalid response", method))
        if (obj.text("status") != "ok") {
            val code = (obj["error"] as? JsonObject)?.text("code")?.toIntOrNull() ?: -1
            throw ApiError(code, tf("Subsonic %s 失败（%s）", "Subsonic %s failed (%s)", method, code))
        }
        return obj
    }
    /** Probes the server once and caches the answer; failures degrade to read-only. */
    private var cachedCapabilities: Capabilities? = null
    override fun capabilities(): Capabilities = cachedCapabilities ?: run {
        val ping = runCatching { call("ping") }.getOrNull()
        val version = ping?.text("version").orEmpty()
        val serverType = ping?.text("type").orEmpty()
        val serverVersion = ping?.text("serverVersion").orEmpty()
        val open = runCatching { call("getOpenSubsonicExtensions").let { true } }.getOrDefault(false)
        val read = runCatching { call("getPlaylists").let { true } }.getOrDefault(false)
        val write = read && playlistWriteSupported(version, open)
        val note = when {
            version.isBlank() -> tr("未返回版本号", "No version returned")
            !read -> tr("无法读取歌单", "Cannot read playlists")
            !write -> tr("版本低于 1.14，歌单只读", "Version is below 1.14; playlists are read-only")
            else -> ""
        }
        Capabilities(
            version, open, read, write, read, note, serverType, serverVersion,
            playlistPublic = serverType.equals("navidrome", ignoreCase = true),
            refreshLibrary = true, refreshNeedsAdmin = true,
            uploadNote = tr("媒体文件需通过 WebDAV/SFTP/SMB 写入服务器音乐目录", "Media files must be written to the server music folder via WebDAV/SFTP/SMB"),
        ).also { cachedCapabilities = it }
    }

    /** Asks the server to rescan its library folders; Subsonic requires an admin account. */
    fun startScan() { call("startScan") }

    /** Reads supported OpenSubsonic extensions and their versions from `/rest/getOpenSubsonicExtensions`. */
    fun openSubsonicExtensions(): List<OpenSubsonicExtension> {
        return try {
            val response = call("getOpenSubsonicExtensions")
            val extElement = response["openSubsonicExtensions"]
            val raw = extElement as? JsonArray
            if (raw == null) {
                DiagLogger.warn(
                    "Subsonic.openSubsonicExtensions",
                    "Missing or non-array openSubsonicExtensions field (keys=${response.keys.joinToString(",")})",
                )
                return emptyList()
            }
            raw.mapNotNull { el ->
                val obj = el as? JsonObject ?: return@mapNotNull null
                val name = obj.text("name").trim()
                if (name.isEmpty()) return@mapNotNull null
                val versions = (obj["versions"] as? JsonArray).orEmpty()
                    .mapNotNull { (it as? JsonPrimitive)?.contentOrNull?.trim()?.toIntOrNull() }
                    .distinct()
                    .sorted()
                OpenSubsonicExtension(name, versions)
            }.sortedBy { it.name.lowercase() }
        } catch (ex: Exception) {
            DiagLogger.warn(
                "Subsonic.openSubsonicExtensions",
                "Failed fetching OpenSubsonic extensions (${ex.javaClass.simpleName}): ${ex.message}",
            )
            emptyList()
        }
    }

    /**
     * Lightweight library change probe: prefers Subsonic/OpenSubsonic `getScanStatus`
     * (`scanning`, `count`, `folderCount`, `lastScan`) and gracefully falls back to a tiny
     * 5-album `getAlbumList2?type=newest` fingerprint when `getScanStatus` is unavailable.
     */
    override fun probeScanStatus(): ServerScanSnapshot? {
        val primary = runCatching {
            val obj = call("getScanStatus").group("scanStatus")
            val scanning = obj["scanning"]?.jsonPrimitive?.content?.equals("true", ignoreCase = true) == true
            val count = obj.text("count").toLongOrNull() ?: -1L
            val folderCount = obj.text("folderCount").toLongOrNull() ?: -1L
            val lastScan = obj.text("lastScan")
            if (scanning || count >= 0L || folderCount >= 0L || lastScan.isNotBlank()) {
                ServerScanSnapshot(
                    scanning = scanning,
                    count = count,
                    folderCount = folderCount,
                    lastScan = lastScan,
                    supportsScanStatus = true,
                )
            } else {
                null
            }
        }.getOrNull()
        if (primary != null) return primary

        return runCatching {
            val newest = call("getAlbumList2", "type" to "newest", "offset" to "0", "size" to "5")
                .group("albumList2").items("album")
            val fp = newest.joinToString(";") { a ->
                "${a.text("id")}:${a.text("songCount")}:${a.text("created")}"
            }
            ServerScanSnapshot(fingerprint = fp, supportsScanStatus = false)
        }.getOrNull()
    }

    /** Library folder names shown in the upload target picker (paths are not exposed by Subsonic). */
    fun musicFolders(): List<String> = runCatching {
        call("getMusicFolders").group("musicFolders").items("musicFolder")
            .mapNotNull { it.text("name").ifBlank { null } }.distinct()
    }.getOrDefault(emptyList())
    /**
     * Pings and downgrades the declared protocol version until the server accepts it.
     * Airsonic-Advanced answers 1.16.1 with error 30 ("server must upgrade") even though
     * it speaks 1.15.0 fine, so a fixed version would make the whole account unusable.
     */
    override fun ping() {
        var last: ApiError? = null
        for (version in listOf("1.16.1", "1.15.0", "1.14.0", "1.13.0")) {
            protocolVersion = version
            try { call("ping"); return } catch (e: ApiError) {
                last = e
                if (e.code != 30) throw e
            }
        }
        protocolVersion = "1.16.1"
        throw last ?: IllegalStateException(tr("服务器协议版本不受支持", "Server protocol version is not supported"))
    }
    fun search(query: String, offset: Int): List<Track> {
        return searchLibrary(query, null, offset).songs.map { it.track }
    }
    private fun parseSubsonicTimeMillis(raw: String): Long {
        val text = raw.trim()
        if (text.isEmpty()) return 0L
        return runCatching { Instant.parse(text).toEpochMilli() }
            .recoverCatching { OffsetDateTime.parse(text).toInstant().toEpochMilli() }
            .getOrDefault(0L)
    }
    private fun JsonObject.song() = ServerSong(
        Track(getValue("id").jsonPrimitive.content, text("title"), text("artist"), text("album"), source, text("coverArt"),
            fileBytes = text("size").toLongOrNull()?.takeIf { it > 0 } ?: -1L,
            modified = parseSubsonicTimeMillis(text("created")).takeIf { it > 0 } ?: -1L,
            durationMs = text("duration").toLongOrNull()?.times(1000) ?: 0,
            format = text("suffix").uppercase(),
            playCount = text("playCount").toIntOrNull(),
            samplingRate = text("samplingRate").toIntOrNull()?.coerceAtLeast(0) ?: 0,
            bitDepth = text("bitDepth").toIntOrNull()?.coerceAtLeast(0) ?: 0,
            channelCount = text("channelCount").toIntOrNull()?.coerceAtLeast(0) ?: 0,
            bitRate = text("bitRate").toIntOrNull()?.coerceAtLeast(0) ?: 0,
            filePath = text("path"),
            artistId = text("artistId"),
            userRating = text("userRating").toIntOrNull()?.coerceIn(0, 5) ?: 0),
        text("starred").isNotEmpty(), text("suffix")
    )
    private fun JsonObject.item(kind: ServerKind) = ServerItem(kind, getValue("id").jsonPrimitive.content,
        text("name").ifBlank { text("title") }, when (kind) {
            ServerKind.ALBUM -> listOf(text("artist"), text("year")).filter { it.isNotBlank() }.joinToString(" · ")
            ServerKind.ARTIST -> text("albumCount").takeIf(String::isNotEmpty)?.let { tf("%s 张专辑", "%s albums", it) }.orEmpty()
            ServerKind.PLAYLIST -> listOf(text("owner"), text("songCount").takeIf(String::isNotEmpty)?.let { tf("%s 首", "%s songs", it) }.orEmpty())
                .filter { it.isNotBlank() }.joinToString(" · ")
            ServerKind.RADIO -> ""
        }, text("starred").isNotEmpty(), text("streamUrl"), text("homePageUrl").ifBlank { text("homepageUrl") },text("coverArt"),
        get("public")?.let { runCatching { it.jsonPrimitive.content.toBooleanStrict() }.getOrNull() })
    private fun JsonObject.group(key: String) = this[key] as? JsonObject ?: JsonObject(emptyMap())
    private fun JsonObject.list(key: String, kind: ServerKind) = items(key).map { it.item(kind) }

    internal fun albums(order: AlbumOrder, offset: Int = 0, size: Int = 50): List<ServerItem> =
        call("getAlbumList2", "type" to order.parameter, "offset" to "$offset", "size" to "$size")
            .group("albumList2").list("album", ServerKind.ALBUM)
    internal fun artists() = call("getArtists").group("artists").items("index").flatMap { it.list("artist", ServerKind.ARTIST) }
    /** Navidrome's Subsonic responses omit `public`; its native API is the authoritative read. */
    private var nativeToken: String? = null
    private fun navidromeToken(): String {
        nativeToken?.let { return it }
        val payload = kotlinx.serialization.json.buildJsonObject {
            put("username", kotlinx.serialization.json.JsonPrimitive(user))
            put("password", kotlinx.serialization.json.JsonPrimitive(password))
        }
        val request = HttpRequest.newBuilder(URI("$base/auth/login"))
            .header("Content-Type", "application/json")
            .timeout(Duration.ofSeconds(15))
            .POST(HttpRequest.BodyPublishers.ofString(payload.toString(), Charsets.UTF_8)).build()
        val response = client.send(request, limitedText(4 * 1024 * 1024))
        check(response.statusCode() in 200..299) { "Navidrome login HTTP ${response.statusCode()}" }
        return Json.parseToJsonElement(response.body()).jsonObject.getValue("token").jsonPrimitive.content.also { nativeToken = it }
    }

    private fun navidromeVisibility(): Map<String, Boolean> {
        val token = navidromeToken()
        val request = HttpRequest.newBuilder(URI("$base/api/playlist?_start=0&_end=1000&_sort=name"))
            .header("X-ND-Authorization", "Bearer $token")
            .timeout(Duration.ofSeconds(20)).GET().build()
        val response = client.send(request, limitedText(4 * 1024 * 1024))
        check(response.statusCode() in 200..299) { "Navidrome playlist HTTP ${response.statusCode()}" }
        return Json.parseToJsonElement(response.body()).jsonArray.mapNotNull { node ->
            val obj = node as? kotlinx.serialization.json.JsonObject ?: return@mapNotNull null
            val id = obj["id"]?.jsonPrimitive?.contentOrNull ?: return@mapNotNull null
            val public = obj["public"]?.jsonPrimitive?.contentOrNull?.toBooleanStrictOrNull() ?: return@mapNotNull null
            id to public
        }.toMap()
    }

    internal fun playlists(): List<ServerItem> {
        val items = call("getPlaylists").group("playlists").list("playlist", ServerKind.PLAYLIST)
        val visibility = if (runCatching { capabilities().serverType }.getOrNull().equals("navidrome", true)) {
            runCatching { navidromeVisibility() }.getOrDefault(emptyMap())
        } else emptyMap()
        return items.map { item -> visibility[item.id]?.let { item.copy(isPublic = it) } ?: item }
    }
    internal fun radios() = call("getInternetRadioStations").group("internetRadioStations").list("internetRadioStation", ServerKind.RADIO)
    override fun nowPlaying(accountKey: String, serverName: String): List<NowPlayingEntry> {
        val rawEntries = call("getNowPlaying").group("nowPlaying").items("entry")
        if (rawEntries.isEmpty()) return emptyList()
        val selfClient = CLIENT_NAME.trim()
        return rawEntries.mapNotNull { obj ->
            val entryUser = obj.text("username").trim()
            // Strict privacy: only keep playback from the currently logged-in account.
            if (!entryUser.equals(user, ignoreCase = true)) return@mapNotNull null

            val playerName = obj.text("playerName").trim()
            // Exclude reports from this local Windows client.
            if (playerName.isBlank()
                || playerName.equals(selfClient, ignoreCase = true)
                || playerName.equals("Aurora Music Windows", ignoreCase = true)
            ) {
                return@mapNotNull null
            }

            val minutesAgo = (obj.text("minutesAgo").toIntOrNull() ?: 0).coerceAtLeast(0)
            if (minutesAgo > 10) return@mapNotNull null

            val id = obj.text("id").trim()
            if (id.isEmpty()) return@mapNotNull null

            val song = obj.song()
            val durationSec = song.track.durationMs / 1000L
            if (durationSec > 0L) {
                val maxActiveMinutes = ((durationSec + 120L) / 60L).coerceAtLeast(2L)
                if (minutesAgo > maxActiveMinutes) return@mapNotNull null
            }

            NowPlayingEntry(
                accountKey = accountKey,
                serverName = serverName,
                track = song.track,
                starred = song.starred,
                suffix = song.suffix,
                username = entryUser,
                playerName = playerName,
                minutesAgo = minutesAgo,
            )
        }.sortedWith(compareBy<NowPlayingEntry> { it.minutesAgo }.thenBy { it.playerName }.thenBy { it.track.id })
    }

    override fun createShare(songId: String, description: String, expiresMs: Long?): ShareLinkResult {
        val args = ArrayList<Pair<String, String>>(3)
        args += "id" to songId
        if (description.isNotBlank()) args += "description" to description.take(200)
        if (expiresMs != null && expiresMs > 0L) args += "expires" to expiresMs.toString()
        val shares = call("createShare", *args.toTypedArray()).group("shares").items("share")
        val first = shares.firstOrNull()
            ?: error(tr("服务器未返回分享链接，请确认当前账号拥有分享权限", "Server did not return a share link; check share permission"))
        val url = validateShareUrl(first.text("url"))
        val id = first.text("id").trim()
        val desc = first.text("description").trim()
        val exp = parseSubsonicTimeMillis(first.text("expires")).takeIf { it > 0L }
        return ShareLinkResult(id = id, url = url, description = desc, expires = exp)
    }
    internal fun starred(): ServerContents {
        val data = call("getStarred2").group("starred2")
        return ServerContents((data.list("artist", ServerKind.ARTIST) + data.list("album", ServerKind.ALBUM)).map { it.copy(starred = true) },
            data.items("song").map { it.song().copy(starred = true) })
    }
    internal fun detail(kind: ServerKind, id: String): ServerContents {
        val (method, key) = when (kind) {
            ServerKind.ALBUM -> "getAlbum" to "album"
            ServerKind.ARTIST -> "getArtist" to "artist"
            ServerKind.PLAYLIST -> "getPlaylist" to "playlist"
            ServerKind.RADIO -> return ServerContents(detail = radios().firstOrNull { it.id == id } ?: error(tr("找不到电台", "Radio station not found")))
        }
        val obj = call(method, "id" to id).getValue(key).jsonObject
        return ServerContents(obj.list("album", ServerKind.ALBUM), obj.items(if (kind == ServerKind.PLAYLIST) "entry" else "song").map { it.song() },
            obj.item(kind), obj.text("comment"))
    }
    private fun sanitizeArtistBiography(raw: String): String {
        val trimmed = raw.trim()
        if (trimmed.isEmpty()) return ""
        // Navidrome / Last.fm biographies sometimes append an HTML link like `<a href="...">Read more on Last.fm</a>`.
        val withoutLinks = trimmed.replace(Regex("""<a\b[^>]*>.*?</a>""", setOf(RegexOption.IGNORE_CASE, RegexOption.DOT_MATCHES_ALL)), "")
        val plain = withoutLinks
            .replace(Regex("""<br\s*/?>""", RegexOption.IGNORE_CASE), "\n")
            .replace(Regex("""<[^>]+>"""), "")
            .replace("&amp;", "&")
            .replace("&quot;", "\"")
            .replace("&#39;", "'")
            .replace("&lt;", "<")
            .replace("&gt;", ">")
            .replace(Regex("""\n{3,}"""), "\n\n")
            .trim()
        return plain
    }

    private fun usableArtistImageUrl(raw: String): String {
        val url = raw.trim()
        if (url.isEmpty()) return ""
        // Filter Last.fm's well-known generic star placeholder so UI falls back to the artist's album cover.
        if (url.contains("2a96cbd8b46e442fc41c2b86b821562f", ignoreCase = true)) return ""
        val parsed = try { URI(url) } catch (_: Exception) { return "" }
        return if (parsed.scheme?.lowercase() in setOf("http", "https")) url else ""
    }

    /**
     * Reads artist biography, artwork URLs, and similar artist names from the user's own
     * Subsonic/Navidrome `/rest/getArtistInfo2` endpoint. Never calls any third-party external API.
     */
    override fun getArtistInfo(artistId: String): ArtistInfo {
        val cleanId = artistId.trim()
        if (cleanId.isEmpty()) return ArtistInfo()
        return try {
            val info = call(
                "getArtistInfo2",
                "id" to cleanId,
                "count" to "8",
                "includeNotPresent" to "false",
            ).group("artistInfo2")
            val bio = sanitizeArtistBiography(info.text("biography"))
            val large = usableArtistImageUrl(info.text("largeImageUrl"))
            val medium = usableArtistImageUrl(info.text("mediumImageUrl"))
            val small = usableArtistImageUrl(info.text("smallImageUrl"))
            val best = large.ifBlank { medium }.ifBlank { small }
            val similar = info.items("similarArtist")
                .mapNotNull { it.text("name").trim().takeIf(String::isNotEmpty) }
                .distinct()
            ArtistInfo(
                biography = bio,
                imageUrl = best,
                mediumImageUrl = medium,
                largeImageUrl = large,
                similarArtists = similar,
            )
        } catch (ex: Exception) {
            DiagLogger.warn(
                "Subsonic.getArtistInfo",
                "getArtistInfo2 failed (${ex.javaClass.simpleName}): ${ex.message}",
            )
            ArtistInfo()
        }
    }

    /** Looks up an artist ID on this Subsonic/Navidrome server by exact or primary artist name. */
    internal fun findArtistIdByName(artistName: String): String? {
        val clean = artistName.trim()
        if (clean.isEmpty()) return null
        val candidates = buildList {
            add(clean)
            val tokens = splitArtistNames(clean)
            if (tokens.isNotEmpty() && !tokens[0].equals(clean, ignoreCase = true)) {
                add(tokens[0])
            }
        }
        for (query in candidates) {
            try {
                val artists = call(
                    "search3",
                    "query" to query,
                    "artistCount" to "10",
                    "albumCount" to "0",
                    "songCount" to "0",
                ).group("searchResult3").items("artist")
                val exact = artists.firstOrNull { it.text("name").trim().equals(query, ignoreCase = true) }
                if (exact != null) {
                    val id = exact.text("id").trim()
                    if (id.isNotEmpty()) return id
                }
            } catch (ex: Exception) {
                DiagLogger.warn(
                    "Subsonic.findArtistIdByName",
                    "search3 artist lookup failed (${ex.javaClass.simpleName}): ${ex.message}",
                )
            }
        }
        return null
    }

    internal fun artistBiography(id: String) = getArtistInfo(id).biography
    /** A sample of the whole server catalogue, used by the unified "all music" list. */
    internal fun randomSongs(size: Int = 500): List<ServerSong> =
        runCatching { call("getRandomSongs", "size" to size.coerceIn(1, 500).toString()).group("randomSongs").items("song").map { it.song() } }
            .getOrDefault(emptyList())

    /**
     * Walks the whole server library. Prefers a single paginated `search3("")` pass (fast on
     * Navidrome / OpenSubsonic / modern Subsonic servers), falling back to album-by-album
     * traversal only when `search3("")` is unsupported or returns empty.
     */
    internal fun allSongs(onProgress: (done: Int, total: Int) -> Unit = { _, _ -> }): List<ServerSong> {
        val byId = LinkedHashMap<String, ServerSong>()
        var songOffset = 0
        var search3FirstPageError: Throwable? = null
        while (byId.size < 200_000) {
            val page = if (songOffset == 0) {
                try {
                    call("search3", "query" to "", "artistCount" to "0", "albumCount" to "0",
                        "songCount" to "500", "songOffset" to "$songOffset")
                        .group("searchResult3").items("song").map { it.song() }
                } catch (e: Exception) {
                    // Some minimal Subsonic forks reject empty-query search3(""); record and try album traversal.
                    search3FirstPageError = e
                    DiagLogger.warn("Subsonic.allSongs", "search3 empty query failed on page 0; falling back to album scan", e)
                    emptyList()
                }
            } else {
                // Once search3("") succeeded on page 0, any subsequent page failure is a real scan error
                // and MUST throw instead of silently returning a truncated library.
                call("search3", "query" to "", "artistCount" to "0", "albumCount" to "0",
                    "songCount" to "500", "songOffset" to "$songOffset")
                    .group("searchResult3").items("song").map { it.song() }
            }
            if (page.isEmpty()) break
            val before = byId.size
            page.forEach { byId.putIfAbsent(it.track.id, it) }
            onProgress(byId.size, byId.size)
            if (page.size < 500 || byId.size == before) break
            songOffset += 500
        }
        if (byId.isNotEmpty()) {
            return byId.values.toList()
        }

        // Fallback for minimal Subsonic forks that do not support empty-query search3("").
        // Errors here must propagate so a mid-scan network drop never replaces the cached library.
        val albums = mutableListOf<ServerItem>()
        val seenAlbumIds = HashSet<String>()
        var offset = 0
        while (albums.size < 50_000) {
            val page = try {
                albums(AlbumOrder.NAME, offset, 500)
            } catch (e: Exception) {
                if (search3FirstPageError != null) e.addSuppressed(search3FirstPageError)
                throw e
            }
            if (page.isEmpty()) break
            var added = 0
            for (item in page) {
                if (seenAlbumIds.add(item.id)) {
                    albums += item
                    added++
                }
            }
            if (page.size < 500 || added == 0) break
            offset += 500
        }
        onProgress(0, albums.size)
        if (albums.isEmpty()) {
            return call("getRandomSongs", "size" to "500")
                .group("randomSongs").items("song").map { it.song() }
                .distinctBy { it.track.id }
        }
        val songs = java.util.Collections.synchronizedList(mutableListOf<ServerSong>())
        val done = java.util.concurrent.atomic.AtomicInteger()
        val failedAlbums = java.util.concurrent.atomic.AtomicInteger()
        val firstFailure = java.util.concurrent.atomic.AtomicReference<Throwable?>(null)
        val pool = java.util.concurrent.Executors.newFixedThreadPool(6) { runnable ->
            Thread(runnable, "aurora-index").apply { isDaemon = true }
        }
        var terminated = false
        try {
            for (album in albums) {
                pool.execute {
                    try {
                        val fetched = try {
                            detail(ServerKind.ALBUM, album.id).songs
                        } catch (firstErr: Exception) {
                            DiagLogger.warnThrottled("subsonic-album-retry", "Subsonic.allSongs", "Retrying album ${album.id}", firstErr)
                            detail(ServerKind.ALBUM, album.id).songs
                        }
                        if (fetched.isNotEmpty()) songs.addAll(fetched)
                    } catch (e: Exception) {
                        failedAlbums.incrementAndGet()
                        firstFailure.compareAndSet(null, e)
                        DiagLogger.warnThrottled("subsonic-album-scan", "Subsonic.allSongs", "Failed scanning album ${album.id}", e)
                    } finally {
                        onProgress(done.incrementAndGet(), albums.size)
                    }
                }
            }
        } finally {
            pool.shutdown()
            terminated = try {
                pool.awaitTermination(5, java.util.concurrent.TimeUnit.MINUTES)
            } catch (e: InterruptedException) {
                Thread.currentThread().interrupt()
                pool.shutdownNow()
                throw e
            }
            if (!terminated) {
                pool.shutdownNow()
            }
        }
        if (!terminated) {
            throw IllegalStateException("Subsonic album scan timed out (${done.get()}/${albums.size})")
        }
        if (failedAlbums.get() > 0) {
            throw IllegalStateException(
                "Subsonic album scan incomplete (${failedAlbums.get()}/${albums.size} albums failed)",
                firstFailure.get(),
            )
        }
        songs.forEach { byId.putIfAbsent(it.track.id, it) }
        val distinct = byId.values.toList()
        return if (distinct.isNotEmpty()) distinct
        else call("getRandomSongs", "size" to "500")
            .group("randomSongs").items("song").map { it.song() }
            .distinctBy { it.track.id }
    }

    internal fun searchLibrary(query: String, kind: ServerKind?, offset: Int): ServerContents {
        require(kind == null || kind == ServerKind.ALBUM || kind == ServerKind.ARTIST)
        val target = when (kind) { ServerKind.ALBUM -> "album"; ServerKind.ARTIST -> "artist"; else -> "song" }
        val result = call("search3", "query" to query, "${target}Offset" to "$offset",
            "artistCount" to if (target == "artist") "50" else "0",
            "albumCount" to if (target == "album") "50" else "0",
            "songCount" to if (target == "song") "50" else "0").group("searchResult3")
        return if (kind == null) ServerContents(songs = result.items("song").map { it.song() })
        else ServerContents(items = result.list(target, kind))
    }
    internal fun setStar(kind: ServerKind?, id: String, star: Boolean) {
        val key = when (kind) { null -> "id"; ServerKind.ALBUM -> "albumId"; ServerKind.ARTIST -> "artistId"; else -> error(tr("不支持此收藏类型", "Unsupported favourite type")) }
        call(if (star) "star" else "unstar", key to id)
    }

    override fun setRating(songId: String, rating: Int) {
        val cleanId = songId.trim()
        require(cleanId.isNotEmpty()) { tr("歌曲 ID 无效", "Invalid song ID") }
        require(rating in 0..5) { tr("评分范围必须为 0 到 5", "Rating must be between 0 and 5") }
        call("setRating", "id" to cleanId, "rating" to "$rating")
    }
    internal fun createPlaylist(name: String, songIds: List<String> = emptyList()) {
        require(name.isNotBlank()) { tr("请输入歌单名称", "Enter a playlist name") }
        call("createPlaylist", "name" to name.trim(), *songIds.map { "songId" to it }.toTypedArray())
    }
    internal fun renamePlaylist(id: String, name: String) {
        require(name.isNotBlank()) { tr("请输入歌单名称", "Enter a playlist name") }
        call("updatePlaylist", "playlistId" to id, "name" to name.trim())
    }
    /** Navidrome/OpenSubsonic extension: public = visible to other authorised accounts. */
    internal fun setPlaylistPublic(id: String, public: Boolean) {
        call("updatePlaylist", "playlistId" to id, "public" to public.toString())
    }
    internal fun addSong(id: String, songId: String) { call("updatePlaylist", "playlistId" to id, "songIdToAdd" to songId) }
    /** Rebuilds the server order with the only ordering primitives Subsonic exposes. */
    internal fun reorderPlaylist(id: String, currentCount: Int, songIds: List<String>) {
        repeat(currentCount.coerceAtLeast(0)) {
            call("updatePlaylist", "playlistId" to id, "songIndexToRemove" to "0")
        }
        songIds.forEach { addSong(id, it) }
    }
    internal fun removeSong(id: String, index: Int) {
        require(index >= 0)
        call("updatePlaylist", "playlistId" to id, "songIndexToRemove" to "$index")
    }
    internal fun deletePlaylist(id: String) { call("deletePlaylist", "id" to id) }
    internal fun saveRadio(id: String?, name: String, streamUrl: String, homepage: String) {
        require(name.isNotBlank()) { tr("请输入电台名称", "Enter a radio station name") }
        val args = mutableListOf("name" to name.trim(), "streamUrl" to httpRadioUrl(streamUrl),
            "homepageUrl" to if (homepage.isBlank()) "" else httpRadioUrl(homepage))
        if (id != null) args += "id" to id
        call(if (id == null) "createInternetRadioStation" else "updateInternetRadioStation", *args.toTypedArray())
    }
    internal fun deleteRadio(id: String) { call("deleteInternetRadioStation", "id" to id) }
    internal fun radioTrack(item: ServerItem): Track {
        require(item.kind == ServerKind.RADIO)
        val basic = httpRadioUrl(item.streamUrl)
        val allowPrivateLan = isPrivateHost(runCatching { URI(base).host.orEmpty() }.getOrDefault(""))
        val validated = HttpClients.validateRadioStreamUrl(basic, allowPrivateLan = allowPrivateLan).toString()
        return Track("radio:${item.id}", item.name, tr("网络电台", "Online radio"), source = source, streamUrl = validated)
    }
    private fun requireSong(track: Track) {
        require(track.source == source && track.streamUrl.isEmpty()) { tr("请先连接这首歌所属的服务器和账号；电台不支持此操作", "Connect the server and account that own this track first; radio does not support this action") }
    }
    fun stream(track: Track, bitrate: Int = 0, format: String = "opus"): String {
        requireSong(track)
        require(bitrate >= 0) { tr("码率不能为负数", "Bitrate cannot be negative") }
        // Default original quality MUST explicitly pass format=raw and omit maxBitRate so servers
        // like Navidrome never apply a default player transcoding profile behind the user's back.
        if (bitrate == 0) return uri("stream", "id" to track.id, "format" to "raw").toASCIIString()
        val normalized = format.trim().lowercase()
        require(normalized.matches(Regex("[a-z0-9]{1,12}"))) { tr("无效的转码格式", "Invalid transcode format") }
        return uri("stream", "id" to track.id, "maxBitRate" to "$bitrate", "format" to normalized).toASCIIString()
    }
    override fun streamTarget(track: Track): ServerStreamTarget =
        ServerStreamTarget(stream(track, 0, "raw"))

    internal fun downloadUrl(track: Track): String {
        requireSong(track)
        return uri("download", "id" to track.id).toASCIIString()
    }

    fun scrobble(
        track: Track,
        submission: Boolean = true,
        timeMs: Long? = if (submission) System.currentTimeMillis() else null,
    ) {
        requireSong(track)
        val args = mutableListOf(
            "id" to track.id,
            "submission" to submission.toString(),
        )
        if (timeMs != null && timeMs > 0L) {
            args += "time" to timeMs.toString()
        }
        call("scrobble", *args.toTypedArray())
    }

    override fun reportNowPlaying(track: Track) {
        scrobble(track, submission = false, timeMs = null)
    }

    override fun reportScrobble(track: Track, startedAtMs: Long, positionMs: Long) {
        scrobble(track, submission = true, timeMs = startedAtMs.takeIf { it > 0L } ?: System.currentTimeMillis())
    }

    internal fun download(
        song: ServerSong,
        directory: Path,
        maxBitRate: Int = 0,
        transcodeFormat: String = "",
        onProgress: (downloaded: Long, total: Long) -> Unit = { _, _ -> },
    ): Path {
        requireSong(song.track)
        require(Files.isDirectory(directory)) { tr("请选择下载目录", "Choose a download folder") }
        val normalizedFmt = transcodeFormat.trim().lowercase().takeIf { it in audioExtensions } ?: "mp3"
        val requestUrl = if (maxBitRate > 0) {
            stream(song.track, maxBitRate, normalizedFmt)
        } else {
            downloadUrl(song.track)
        }
        val req = HttpRequest.newBuilder(URI(requestUrl)).timeout(Duration.ofSeconds(30)).GET().build()
        val res = client.send(req, HttpResponse.BodyHandlers.ofInputStream())
        return res.body().buffered().use { input ->
            check(res.statusCode() == 200) { tf("下载失败：HTTP %d", "Download failed: HTTP %d", res.statusCode()) }
            val type = res.headers().firstValue("Content-Type").orElse("").substringBefore(';').trim().lowercase()
            check(type.isEmpty() || type.startsWith("audio/") || type in setOf("application/octet-stream", "application/ogg", "binary/octet-stream", "video/mp4", "video/webm")) {
                tr("服务器未返回音频文件", "Server returned no audio file")
            }
            input.mark(256)
            val prefix = input.readNBytes(256).decodeToString().trimStart('\uFEFF', ' ', '\n', '\r', '\t')
            input.reset()
            check(!prefix.startsWith("{") && !prefix.startsWith("<")) { tr("服务器返回了错误文档", "Server returned an error document") }
            val suffix = if (maxBitRate > 0) {
                normalizedFmt
            } else {
                song.suffix.lowercase().takeIf { it in audioExtensions } ?: mimeExtensions[type] ?: "bin"
            }
            val stem = listOf(song.track.title, song.track.artist).filter(String::isNotBlank).joinToString(" - ")
            val expected = res.headers().firstValueAsLong("Content-Length").orElse(-1)
            val part = Files.createTempFile(directory, ".aurora-", ".tmp")
            try {
                val size = Files.newOutputStream(part).use { out ->
                    var total = 0L
                    var lastEmitMs = 0L
                    val buffer = ByteArray(65536)
                    while (true) {
                        val n = input.read(buffer)
                        if (n < 0) break
                        total += n
                        require(total <= MAX_DOWNLOAD_BYTES) { tr("文件超过 2 GiB，已中止下载", "File exceeds 2 GiB; download stopped") }
                        out.write(buffer, 0, n)
                        val now = System.currentTimeMillis()
                        if (now - lastEmitMs >= 150L) {
                            lastEmitMs = now
                            onProgress(total, expected)
                        }
                    }
                    onProgress(total, expected)
                    total
                }
                check(size > 0 && (expected < 0 || size == expected)) { tr("下载文件不完整", "Downloaded file is incomplete") }
                uniqueDestination(directory, stem, ".$suffix") { target ->
                    if (Files.exists(target)) throw FileAlreadyExistsException(target.toString())
                    try { Files.move(part, target, java.nio.file.StandardCopyOption.ATOMIC_MOVE) }
                    catch (e: FileAlreadyExistsException) { throw e }
                    catch (_: java.nio.file.AtomicMoveNotSupportedException) { Files.move(part, target) }
                }
            } finally { Files.deleteIfExists(part) }
        }
    }
    override fun cover(track: Track, size: Int): ByteArray? {
        val clamped = "${size.coerceIn(32, 1024)}"
        val candidates = linkedSetOf<String>()
        if (track.coverId.isNotBlank()) candidates += track.coverId.trim()
        if (track.id.isNotBlank()) candidates += track.id.trim()
        val safeSource = DiagLogger.redactSource(track.source.ifBlank { base })
        var lastReason: String? = null
        for (artId in candidates) {
            val data = try {
                bytes("getCoverArt", "id" to artId, "size" to clamped)
            } catch (t: Throwable) {
                lastReason = "${t.javaClass.simpleName}: ${t.message.orEmpty()}"
                continue
            }
            if (isValidRasterImage(data)) {
                return data
            } else {
                lastReason = "non-image payload (${data.size}B)"
            }
        }
        if (lastReason != null) {
            val artSummary = candidates.firstOrNull().orEmpty()
            DiagLogger.warnThrottled(
                "Subsonic.cover",
                "subsonic|$safeSource|$artSummary|$lastReason",
                "getCoverArt failed source=$safeSource id=$artSummary: $lastReason",
            )
        }
        return null
    }
    fun lyrics(track: Track): List<Cue> {
        // Servers may keep a damaged copy under one endpoint and a good one under another
        // (structured lyrics vs. legacy getLyrics), so collect every candidate and keep the
        // healthiest instead of trusting the first non-empty answer.
        val candidates = ArrayList<List<Cue>>(4)
        val structured = try {
            call("getLyricsBySongId","id" to track.id)["lyricsList"]?.jsonObject?.items("structuredLyrics").orEmpty()
        } catch (e: ApiError) {
            if (e.code !in setOf(0, 70)) throw e
            emptyList()
        } catch (e: HttpEndpointMissing) { emptyList() }
        for (entry in structured.sortedByDescending { it.text("synced") == "true" }) {
            val lines = entry.items("line")
            if (entry.text("synced") == "true") {
                val offset = entry.text("offset").toLongOrNull() ?: 0
                candidates += lines.mapNotNull { l -> l.text("start").toLongOrNull()?.let { Cue((it + offset).coerceAtLeast(0), repairMojibake(l.text("value"))) } }
                    .sortedBy { it.at }.filter { it.text.isNotBlank() }
            } else {
                candidates += parseLrc(repairMojibake(lines.joinToString("\n") { it.text("value") }))
            }
        }
        candidates.firstOrNull { lines -> lines.isNotEmpty() && lines.any { it.text.isNotBlank() } && lines.none { looksGarbled(it.text) } }?.let { return it }
        val legacy = try {
            call("getLyrics", "artist" to track.artist, "title" to track.title)["lyrics"]?.jsonObject?.text("value").orEmpty()
        } catch (_: HttpEndpointMissing) { "" } catch (e: ApiError) { "" }
        if (legacy.isNotBlank()) candidates += parseLrc(repairMojibake(legacy))
        // Some servers mangle non-ASCII text in JSON but serve the same lyric correctly as XML.
        val xml = runCatching { xmlLyrics(track) }.getOrDefault("")
        if (xml.isNotBlank()) candidates += parseLrc(repairMojibake(xml))
        candidates.removeAll { it.isEmpty() || it.none { cue -> cue.text.isNotBlank() } }
        return candidates.firstOrNull { cues -> cues.count { looksGarbled(it.text) } * 4 <= cues.size }
            ?: candidates.firstOrNull { cues -> cues.none { looksGarbled(it.text) } }
            ?: emptyList()
    }
    private class HttpEndpointMissing : IllegalStateException(tr("服务器不支持此接口", "The server does not support this endpoint"))

    /** Legacy lyrics endpoint asked for XML, which some servers encode correctly. */
    private fun xmlLyrics(track: Track): String {
        val salt = java.util.HexFormat.of().formatHex(ByteArray(16).also(random::nextBytes))
        val token = java.util.HexFormat.of().formatHex(MessageDigest.getInstance("MD5").digest((password + salt).toByteArray()))
        val params = listOf("u" to user, "t" to token, "s" to salt, "v" to protocolVersion, "c" to CLIENT_NAME, "f" to "xml",
            "artist" to track.artist, "title" to track.title)
        val address = URI("$base/rest/getLyrics.view?" + params.joinToString("&") { "${it.first}=${encode(it.second)}" })
        val request = HttpRequest.newBuilder(address).timeout(Duration.ofSeconds(20)).GET().build()
        val response = client.send(request, limitedBytes(16 * 1024 * 1024))
        if (response.statusCode() != 200) return ""
        val xml = decodeText(response.body())
        val match = Regex("<value>([\\s\\S]*?)</value>").find(xml) ?: return ""
        return match.groupValues[1]
            .replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", "\"").replace("&apos;", "'")
            .replace("&#10;", "\n").replace("&#13;", "\r").replace("&amp;", "&")
    }

    /**
     * Last resort for damaged server lyrics: fetch the original audio once and read the
     * embedded lyric tag ourselves, which is what other Subsonic clients do. The parsed
     * text is cached next to the artwork so the download only happens once per song.
     */
    internal fun inlineLyrics(track: Track, cache: Path): List<Cue> {
        requireSong(track)
        val scopedKey = ServerScopedId.scopedLyricCacheKey(source, track)
        val key = java.util.HexFormat.of().formatHex(
            MessageDigest.getInstance("SHA-256").digest("v3:$scopedKey".toByteArray(Charsets.UTF_8)))
        val stored = cache.resolve("lyrics-$key.lrc")
        if (Files.isRegularFile(stored)) {
            val cached = parseLrc(decodeText(Files.readAllBytes(stored)))
            if (cached.any { it.text.isNotBlank() && !looksGarbled(it.text) }) return cached
        }
        val request = HttpRequest.newBuilder(uri("stream", "id" to track.id, "format" to "raw")).timeout(Duration.ofSeconds(40)).GET().build()
        val response = client.send(request, HttpResponse.BodyHandlers.ofInputStream())
        return response.body().buffered().use { input ->
            if (response.statusCode() != 200) return emptyList()
            input.mark(4)
            val signature = input.readNBytes(4)
            input.reset()
            val text = if (signature.contentEquals("fLaC".toByteArray())) {
                flacLyrics(input, MAX_LYRICS_BYTES.toLong())
            } else {
                Files.createDirectories(cache)
                val temp = Files.createTempFile(cache, "lyrics-", ".audio")
                try {
                    var total = 0L
                    Files.newOutputStream(temp).use { out ->
                        val buffer = ByteArray(64 * 1024)
                        while (true) {
                            val n = input.read(buffer)
                            if (n < 0) break
                            total += n
                            check(total <= MAX_LYRICS_BYTES.toLong()) { tr("歌词响应过大", "Lyrics response is too large") }
                            out.write(buffer, 0, n)
                        }
                    }
                    AudioFileIO.readMagic(temp.toFile()).tag?.getFirst(FieldKey.LYRICS)
                } finally { Files.deleteIfExists(temp) }
            }.orEmpty().trim()
            if (text.isEmpty()) return emptyList()
            val cues = parseLrc(text)
            if (cues.any { it.text.isNotBlank() && !looksGarbled(it.text) }) {
                try {
                    Files.createDirectories(cache)
                    val tmpLrc = Files.createTempFile(cache, "lyrics-", ".tmp")
                    try {
                        Files.writeString(tmpLrc, text)
                        try {
                            Files.move(tmpLrc, stored, java.nio.file.StandardCopyOption.ATOMIC_MOVE, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
                        } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                            Files.move(tmpLrc, stored, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
                        }
                    } finally {
                        Files.deleteIfExists(tmpLrc)
                    }
                } catch (e: Exception) {
                    DiagLogger.warn("Subsonic.inlineLyrics", "Failed persisting inline lyrics cache: ${e.javaClass.simpleName}")
                }
            }
            cues
        }
    }
}

private fun flacLyrics(stream: java.io.InputStream, maxBytes: Long = 4L * 1024L * 1024L): String? =
    java.io.DataInputStream(stream).use { input ->
        if (input.readInt() != 0x664c6143) return null
        var consumed = 4L
        var blocks = 0
        do {
            check(++blocks <= 256) { "Too many FLAC metadata blocks" }
            val header = input.readUnsignedByte()
            val length = (input.readUnsignedByte() shl 16) or input.readUnsignedShort()
            consumed += 4L + length.toLong()
            check(consumed <= maxBytes) { tr("歌词响应过大", "Lyrics response is too large") }
            if (header and 127 == 4) {
                val data = java.nio.ByteBuffer.wrap(input.readNBytes(length)).order(java.nio.ByteOrder.LITTLE_ENDIAN)
                fun field(): ByteArray {
                    val size = data.int
                    require(size in 0..data.remaining())
                    return ByteArray(size).also { data.get(it) }
                }
                field()
                val count = data.int
                require(count in 0..data.remaining() / 4)
                repeat(count) {
                    val entry = field()
                    val split = entry.indexOf(61.toByte())
                    if (split > 0 && String(entry, 0, split, Charsets.US_ASCII).uppercase() in setOf("LYRICS", "UNSYNCEDLYRICS", "SYNCEDLYRICS")) {
                        val text = decodeText(entry.copyOfRange(split + 1, entry.size)).trim()
                        if (text.isNotEmpty()) return text
                    }
                }
            } else input.skipNBytes(length.toLong())
        } while (header and 128 == 0)
        null
    }
