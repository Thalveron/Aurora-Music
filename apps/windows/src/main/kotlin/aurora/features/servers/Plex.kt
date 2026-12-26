package aurora.features.servers

import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.time.Duration
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/**
 * Plex client. Plex speaks a completely different API from Subsonic and Jellyfin:
 * the token comes from a Plex account (web login or the pin flow) and is passed as
 * `X-Plex-Token`, libraries are `sections`, and files stream from `/library/parts/{id}/file`.
 */
internal class Plex(rawBase: String, private val token: String, sourceKey: String? = null) : MusicServer {
    val base: String = Jellyfin.normalizedBase(rawBase)
    override val source: String = sourceKey ?: "plex#$base"
    private val client get() = sharedHttpNoRedirect

    private fun text(path: String): String {
        val request = HttpRequest.newBuilder(URI("$base$path"))
            .header("X-Plex-Token", token)
            .header("Accept", "application/json")
            .timeout(Duration.ofSeconds(25)).GET().build()
        val response = client.send(request, limitedBytes(16 * 1024 * 1024))
        check(response.statusCode() == 200) { "Plex HTTP ${response.statusCode()}" }
        return decodeText(response.body())
    }

    override fun ping() { text("/library/sections") }

    override fun capabilities(): Capabilities {
        val info = runCatching { text("/") }.getOrNull()
        val version = info?.let { Regex("\"version\"\\s*:\\s*\"([^\"]+)\"").find(it)?.groupValues?.get(1) }.orEmpty()
        return Capabilities(
            version = "", openSubsonic = false, playlistRead = true, playlistWrite = false,
            starWrite = false, note = tr("Plex 协议", "Plex protocol"), serverType = "plex", serverVersion = version,
            refreshLibrary = true,
            uploadNote = tr("媒体文件需通过文件通道写入，Plex 无公开上传接口", "Songs need the file channel; Plex has no public upload API"),
        )
    }

    /** Refreshes every library section; Plex accepts this for the token owner. */
    fun refreshLibrary() {
        val request = HttpRequest.newBuilder(URI("$base/library/sections/refresh"))
            .header("X-Plex-Token", token)
            .timeout(Duration.ofSeconds(20)).POST(HttpRequest.BodyPublishers.noBody()).build()
        val response = client.send(request, limitedText(4 * 1024 * 1024))
        check(response.statusCode() in 200..299) { "Plex HTTP ${response.statusCode()}" }
    }

    /** Music-only library sections. Throws on network/HTTP/parse failure so callers never wipe cached indices. */
    internal fun sections(): List<Pair<String, String>> {
        val container = JsonDoc.mediaContainer(text("/library/sections"))
            ?: error("Invalid Plex MediaContainer response")
        return container.objects("Directory")
            .filter { it.str("type").equals("artist", true) }
            .mapNotNull { dir ->
                val key = dir.str("key").ifBlank { dir.int("key").takeIf { it > 0 }?.toString() ?: return@mapNotNull null }
                key to dir.str("title")
            }
            .distinctBy { it.first }
    }

    override fun probeScanStatus(): ServerScanSnapshot? = runCatching {
        val container = JsonDoc.mediaContainer(text("/library/sections")) ?: return@runCatching null
        val dirs = container.objects("Directory").filter { it.str("type").equals("artist", true) }
        if (dirs.isEmpty()) return@runCatching null
        val scanning = dirs.any { it.str("refreshing").equals("1") || it.str("refreshing").equals("true", true) }
        val fp = dirs.joinToString(";") { d ->
            "${d.str("key")}:${d.str("updatedAt")}:${d.str("scannedAt")}"
        }
        ServerScanSnapshot(
            scanning = scanning,
            fingerprint = fp,
            supportsScanStatus = true,
        )
    }.getOrNull()

    /**
     * Resolves a distinct per-account Plex user identifier via `/myplex/account` (username/email/id),
     * falling back to a deterministic SHA-256 token fingerprint prefix (`plex-<12hex>`) so two tokens
     * on the same Plex server never collide on a hardcoded `"plex"` user string.
     */
    fun resolveUserIdentifier(): String {
        val fromMyPlex = runCatching {
            val body = text("/myplex/account")
            val root = JsonDoc.obj(body)
            val myPlex = (root?.get("MyPlex") as? kotlinx.serialization.json.JsonObject) ?: root
            val jsonUser = myPlex?.str("username")?.trim()?.takeIf { it.isNotEmpty() }
                ?: myPlex?.str("title")?.trim()?.takeIf { it.isNotEmpty() }
                ?: myPlex?.str("email")?.trim()?.takeIf { it.isNotEmpty() }
                ?: myPlex?.str("id")?.trim()?.takeIf { it.isNotEmpty() }
            jsonUser ?: xmlUsernameAttrRx.find(body)?.groupValues?.getOrNull(1)?.trim()?.takeIf { it.isNotEmpty() }
        }.getOrNull()
        val cleaned = fromMyPlex?.trim()?.replace('#', '_')?.filterNot { it.isISOControl() }?.take(120).orEmpty()
        if (cleaned.isNotEmpty() && !cleaned.equals("plex", ignoreCase = true)) {
            return cleaned
        }
        return tokenFingerprintUser(token)
    }

    override fun streamTarget(track: Track): ServerStreamTarget = ServerStreamTarget(
        url = "$base/library/parts/${encode(track.id)}/file?download=1",
        headers = mapOf("X-Plex-Token" to token),
    )

    private fun requireSong(track: Track) {
        require(track.source == source && track.streamUrl.isEmpty()) {
            tr("请先连接这首歌所属的服务器和账号；电台不支持此操作", "Connect the server and account that own this track first; radio does not support this action")
        }
    }

    override fun reportNowPlaying(track: Track) {
        requireSong(track)
        val ratingKey = track.coverId.ifBlank { return }
        val duration = track.durationMs.coerceAtLeast(0L)
        val path = "/:/timeline?ratingKey=${encode(ratingKey)}&key=${encode("/library/metadata/$ratingKey")}&state=playing&time=0&duration=$duration"
        val request = HttpRequest.newBuilder(URI("$base$path"))
            .header("X-Plex-Token", token)
            .header("X-Plex-Client-Identifier", "aurora-music-windows")
            .header("X-Plex-Product", AURORA_CLIENT_NAME)
            .header("X-Plex-Device", "Windows")
            .timeout(Duration.ofSeconds(15))
            .GET()
            .build()
        val response = client.send(request, limitedText(1024 * 1024))
        check(response.statusCode() in 200..299) { "Plex timeline HTTP ${response.statusCode()}" }
    }

    override fun reportScrobble(track: Track, startedAtMs: Long, positionMs: Long) {
        requireSong(track)
        val ratingKey = track.coverId.ifBlank { return }
        val path = "/:/scrobble?identifier=com.plexapp.plugins.library&key=${encode(ratingKey)}"
        val request = HttpRequest.newBuilder(URI("$base$path"))
            .header("X-Plex-Token", token)
            .header("X-Plex-Client-Identifier", "aurora-music-windows")
            .header("X-Plex-Product", AURORA_CLIENT_NAME)
            .header("X-Plex-Device", "Windows")
            .timeout(Duration.ofSeconds(15))
            .GET()
            .build()
        val response = client.send(request, limitedText(1024 * 1024))
        check(response.statusCode() in 200..299) { "Plex scrobble HTTP ${response.statusCode()}" }
    }

    override fun cover(track: Track, size: Int): ByteArray? {
        val key = track.coverId.ifBlank { return null }
        val edge = size.coerceIn(32, 1024)
        val request = HttpRequest.newBuilder(
            URI("$base/library/metadata/${encode(key)}/thumb?width=$edge&height=$edge"),
        ).header("X-Plex-Token", token)
            .header("Accept", "image/*")
            .timeout(Duration.ofSeconds(20)).GET().build()
        val response = client.send(request, limitedBytes(16 * 1024 * 1024))
        val ct = response.headers().firstValue("Content-Type").orElse("")
        return response.body().takeIf { response.statusCode() == 200 && isValidRasterImage(it, ct) }
    }

    /** All tracks of all music sections. */
    internal fun songs(onProgress: (Int, Int) -> Unit = { _, _ -> }): List<ServerSong> {
        val out = mutableListOf<ServerSong>()
        val sections = sections()
        sections.forEachIndexed { index, (key, _) ->
            val body = text("/library/sections/$key/all?type=10")
            val container = JsonDoc.mediaContainer(body)
                ?: error("Invalid Plex MediaContainer response for section $key")
            out += container.objects("Metadata").mapNotNull { parse(it) }
            onProgress(index + 1, sections.size)
        }
        return out.distinctBy { it.track.id }
    }

    /** Audio playlists stored on the Plex server. */
    internal fun playlists(): List<ServerItem> {
        val container = JsonDoc.mediaContainer(text("/playlists?playlistType=audio")) ?: return emptyList()
        return container.objects("Metadata").mapNotNull { obj ->
            val id = obj.str("ratingKey").ifBlank { return@mapNotNull null }
            val name = obj.str("title").ifBlank { "Playlist" }
            val count = obj.int("leafCount")
            val subtitle = if (count > 0) tf("%d 首", "%d songs", count) else ""
            ServerItem(ServerKind.PLAYLIST, id, name, subtitle, false)
        }
    }

    /** Songs belonging to one Plex playlist. */
    internal fun playlistSongs(id: String): List<ServerSong> =
        parseTracks(text("/playlists/${encode(id)}/items"))

    /** Highly-rated tracks treated as server favourites on Plex. */
    internal fun favoriteSongs(): List<ServerSong> {
        val out = mutableListOf<ServerSong>()
        for ((key, _) in sections()) {
            out += runCatching { parseTracks(text("/library/sections/$key/all?type=10&userRating>=8")) }
                .getOrDefault(emptyList())
                .map { it.copy(starred = true) }
        }
        return out.distinctBy { it.track.id }
    }

    /** Parses a `/all?type=10` response; kept free of I/O so it can be unit tested. */
    internal fun parseTracks(body: String): List<ServerSong> =
        JsonDoc.mediaContainer(body)?.objects("Metadata").orEmpty().mapNotNull { parse(it) }

    private fun parse(obj: kotlinx.serialization.json.JsonObject): ServerSong? {
        val ratingKey = obj.str("ratingKey").ifBlank { obj.str("key") }
        if (ratingKey.isBlank()) return null
        // The stream endpoint needs the part id, which lives in Media[0]/Part[0].
        val media = obj.objects("Media").firstOrNull()
        val part = media?.objects("Part")?.firstOrNull()
        val partId = part?.str("id")?.ifBlank { null } ?: ratingKey
        val audioStream = part?.objects("Stream")?.firstOrNull { it.int("streamType") == 2 }
        val title = obj.str("title")
        if (title.isBlank()) return null
        val rawContainer = obj.str("container").ifBlank { media?.str("container").orEmpty() }
        val samplingRate = (audioStream?.int("samplingRate") ?: 0).coerceAtLeast(0)
        val bitDepth = (audioStream?.int("bitDepth") ?: 0).coerceAtLeast(0)
        val channelCount = (audioStream?.int("channels") ?: 0).takeIf { it > 0 }
            ?: (media?.int("audioChannels") ?: 0).coerceAtLeast(0)
        val bitRate = (audioStream?.int("bitrate") ?: 0).takeIf { it > 0 }
            ?: (media?.int("bitrate") ?: 0).coerceAtLeast(0)
        val fileBytes = part?.str("size")?.toLongOrNull()?.takeIf { it > 0 } ?: -1L
        val filePath = part?.str("file").orEmpty()
        val track = Track(
            id = partId,
            title = title,
            artist = obj.str("grandparentTitle").ifBlank { obj.str("originalTitle") },
            album = obj.str("parentTitle"),
            source = source,
            coverId = ratingKey,
            albumArtist = obj.str("grandparentTitle"),
            number = obj.int("index"),
            disc = obj.int("parentIndex"),
            fileBytes = fileBytes,
            durationMs = obj.str("duration").toLongOrNull() ?: 0L,
            format = rawContainer.uppercase(),
            playCount = obj.str("viewCount").toIntOrNull(),
            samplingRate = samplingRate,
            bitDepth = bitDepth,
            channelCount = channelCount,
            bitRate = bitRate,
            filePath = filePath,
        )
        val suffix = rawContainer.lowercase().ifBlank { "flac" }
        return ServerSong(track, starred = false, suffix = suffix)
    }

    private fun unescape(value: String) = value.replace("\\\"", "\"").replace("\\/", "/").replace("\\\\", "\\")

    private fun encode(value: String) = URLEncoder.encode(value, Charsets.UTF_8)

    companion object {
        private val xmlUsernameAttrRx = Regex("""\busername\s*=\s*"([^"]+)"""", RegexOption.IGNORE_CASE)

        internal fun tokenFingerprintUser(token: String): String {
            val digest = java.security.MessageDigest.getInstance("SHA-256")
                .digest(token.trim().toByteArray(Charsets.UTF_8))
            return "plex-" + java.util.HexFormat.of().formatHex(digest).take(12)
        }

        /** Unauthenticated `/identity` machineIdentifier lookup (Android H1-grade LAN verification). */
        internal fun fetchMachineIdentifier(base: String): String? =
            ServerEndpointResolver.fetchPlexMachineIdentifier(base)
    }
}
