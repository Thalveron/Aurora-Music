package aurora.features.library

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runInterruptible
import kotlinx.serialization.json.*
import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.time.Duration
import java.util.HexFormat
import kotlin.math.abs
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.playback.*
import aurora.features.servers.*

internal object OnlineArtwork {
    private const val DISK_BUDGET = 96L * 1024 * 1024
    private val http get() = sharedHttpNoRedirect
    // MusicBrainz asks clients for a descriptive application/version and contact URL.
    private val userAgent: String by lazy {
        val version = runCatching { Updates.version }.getOrDefault("dev")
        "AuroraMusic/$version (+${Updates.PROJECT_URL})"
    }

    private fun isAllowedArtworkHost(host: String): Boolean {
        val h = host.lowercase()
        return h in setOf("musicbrainz.org", "coverartarchive.org", "archive.org", "itunes.apple.com") ||
            h.endsWith(".archive.org") ||
            h.endsWith(".mzstatic.com")
    }

    private fun bytes(address: URI, max: Int): ByteArray? {
        var uri = address
        repeat(4) {
            require(uri.scheme == "https" && uri.userInfo == null && uri.host?.let(::isAllowedArtworkHost) == true) {
                "不受支持的封面服务地址"
            }
            val req = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(8)).header("User-Agent", userAgent).build()
            val res = http.send(req, HttpResponse.BodyHandlers.ofInputStream())
            res.body().use { input ->
                when (res.statusCode()) {
                    200 -> return input.readNBytes(max + 1).also { require(it.size <= max) { "封面响应过大" } }
                    404 -> return null
                    in 300..399 -> uri = uri.resolve(res.headers().firstValue("location").orElseThrow())
                    else -> error("在线封面：HTTP ${res.statusCode()}")
                }
            }
        }
        error("封面服务重定向次数过多")
    }

    private val releaseUuidPattern = Regex("[a-fA-F0-9]{8}(-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}")
    private val artistSplitPattern = Regex("\\s*(?:[/,&、;]|feat\\.?|ft\\.?|featuring)\\s*", RegexOption.IGNORE_CASE)

    private fun norm(text: String) = text.lowercase().filter(Char::isLetterOrDigit)

    private fun artistParts(text: String): Set<String> =
        artistSplitPattern.split(text).map(::norm).filter { it.isNotEmpty() }.toSet()

    private fun artistMatchesLoose(candidateArtist: String, lookupArtist: String): Boolean {
        val cNorm = norm(candidateArtist)
        val lNorm = norm(lookupArtist)
        if (cNorm.isEmpty() || lNorm.isEmpty()) return false
        if (cNorm == lNorm) return true
        val cParts = artistParts(candidateArtist)
        val lParts = artistParts(lookupArtist)
        return cParts.any { it in lParts }
    }

    fun release(json: String, lookup: LyricsLookup): String? {
        val recordings = Json.parseToJsonElement(json).jsonObject["recordings"]?.jsonArray.orEmpty()
        for (item in recordings) {
            val r = item.jsonObject
            if (norm(r["title"]?.jsonPrimitive?.content.orEmpty()) != norm(lookup.title)) continue
            val ms = r["length"]?.jsonPrimitive?.longOrNull ?: continue
            if (abs(ms - lookup.seconds * 1000) > 3000) continue
            if (r["artist-credit"]?.jsonArray.orEmpty().none {
                norm(it.jsonObject["artist"]?.jsonObject?.get("name")?.jsonPrimitive?.content.orEmpty()) == norm(lookup.artist)
            }) continue
            val id = r["releases"]?.jsonArray?.firstOrNull()?.jsonObject?.get("id")?.jsonPrimitive?.content
            if (id != null && id.matches(releaseUuidPattern)) return id
        }
        return null
    }

    internal fun releases(json: String, lookup: LyricsLookup, maxCandidates: Int = 3): List<String> {
        val recordings = runCatching {
            Json.parseToJsonElement(json).jsonObject["recordings"]?.jsonArray.orEmpty()
        }.getOrDefault(emptyList())
        val found = LinkedHashSet<String>()
        val targetTitle = norm(lookup.title)
        for (item in recordings) {
            val r = runCatching { item.jsonObject }.getOrNull() ?: continue
            if (norm(r["title"]?.jsonPrimitive?.content.orEmpty()) != targetTitle) continue
            val ms = r["length"]?.jsonPrimitive?.longOrNull
            if (lookup.seconds > 0 && ms != null && abs(ms - lookup.seconds * 1000) > 8000) continue
            val artists = r["artist-credit"]?.jsonArray.orEmpty().mapNotNull {
                runCatching { it.jsonObject["artist"]?.jsonObject?.get("name")?.jsonPrimitive?.content }.getOrNull()
            }
            if (artists.none { artistMatchesLoose(it, lookup.artist) }) continue
            for (rel in r["releases"]?.jsonArray.orEmpty()) {
                val id = runCatching { rel.jsonObject["id"]?.jsonPrimitive?.content }.getOrNull()
                if (id != null && id.matches(releaseUuidPattern)) {
                    found.add(id)
                    if (found.size >= maxCandidates) return found.toList()
                }
            }
        }
        return found.toList()
    }

    internal fun itunesArtworkUrl(json: String, lookup: LyricsLookup): String? {
        val results = runCatching {
            Json.parseToJsonElement(json).jsonObject["results"]?.jsonArray.orEmpty()
        }.getOrDefault(emptyList())
        val targetTitle = norm(lookup.title)
        var bestUrl: String? = null
        var bestScore = Int.MIN_VALUE
        for (item in results) {
            val obj = runCatching { item.jsonObject }.getOrNull() ?: continue
            val title = obj["trackName"]?.jsonPrimitive?.content.orEmpty()
            val artist = obj["artistName"]?.jsonPrimitive?.content.orEmpty()
            val art100 = obj["artworkUrl100"]?.jsonPrimitive?.content.orEmpty()
            if (art100.isBlank()) continue
            val tNorm = norm(title)
            if (tNorm != targetTitle) continue
            if (!artistMatchesLoose(artist, lookup.artist)) continue
            val ms = obj["trackTimeMillis"]?.jsonPrimitive?.longOrNull
            if (lookup.seconds > 0 && ms != null && abs(ms - lookup.seconds * 1000) > 10_000) continue
            var score = 100
            if (norm(artist) == norm(lookup.artist)) score += 30
            if (lookup.seconds > 0 && ms != null) {
                score -= (abs(ms - lookup.seconds * 1000) / 1000.0).toInt()
            }
            val upgraded = art100
                .replace("http://", "https://")
                .replace(Regex("/\\d+x\\d+bb\\.(jpg|png|webp)", RegexOption.IGNORE_CASE), "/600x600bb.$1")
            val parsed = runCatching { URI(upgraded) }.getOrNull() ?: continue
            if (parsed.scheme != "https" || parsed.host?.let(::isAllowedArtworkHost) != true) continue
            if (score > bestScore) {
                bestScore = score
                bestUrl = upgraded
            }
        }
        return bestUrl
    }

    internal fun lookupFor(song: Track, duration: Long): LyricsLookup? {
        LyricsLookup.from(song, duration)?.let { return it }
        if (duration <= 0) {
            return LyricsLookup.from(song, 1L)?.copy(seconds = 0.0)
        }
        return null
    }

    /** Downloads a user supplied wallpaper image (plain http/https link, no credentials). */
    internal fun wallpaper(url: String, max: Int = 16 * 1024 * 1024, allowLoopbackForTests: Boolean = false): ByteArray? {
        val raw = URI(url.trim())
        require(raw.scheme in setOf("http", "https") && raw.host != null && raw.userInfo == null) {
            tr("背景图链接必须是 http/https 图片直链", "The wallpaper URL must be a plain http(s) image link")
        }
        if (!allowLoopbackForTests && raw.scheme.equals("http", ignoreCase = true) && !isPrivateHost(raw.host)) {
            throw IllegalArgumentException(tr("公网背景图必须使用 HTTPS 链接", "Public wallpaper URLs must use HTTPS"))
        }
        val uri = if (allowLoopbackForTests) raw else publicContent(raw)
        val request = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(20)).GET().build()
        val response = http.send(request, HttpResponse.BodyHandlers.ofInputStream())
        if (response.statusCode() != 200) error("HTTP ${response.statusCode()}")
        val ct = response.headers().firstValue("Content-Type").orElse("")
        return response.body().use { input ->
            val data = input.readNBytes(max + 1)
            require(data.size <= max) { tr("背景图过大（超过 16 MiB）", "Wallpaper is larger than 16 MiB") }
            require(isValidRasterImage(data, ct)) { tr("背景图内容不是有效的图片格式", "Wallpaper response is not a valid raster image") }
            data
        }
    }

    suspend fun find(
        song: Track,
        duration: Long,
        cache: Path,
        bypassMissCache: Boolean = false,
    ): ByteArray? = runInterruptible(Dispatchers.IO) {
        val lookup = lookupFor(song, duration) ?: return@runInterruptible null
        val key = HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(
            "${song.id}:${song.fileBytes}:${song.modified}".toByteArray()))
        val stored = cache.resolve("$key.img")
        if (!bypassMissCache && Files.isRegularFile(stored)) return@runInterruptible Files.readAllBytes(stored)
        Files.createDirectories(cache)
        val last = cache.resolve("$key.attempt")
        if (bypassMissCache) {
            runCatching { Files.deleteIfExists(last) }
        } else if (Files.exists(last) && System.currentTimeMillis() - Files.getLastModifiedTime(last).toMillis() < 86400000) {
            return@runInterruptible null
        }

        val safeId = key.take(12)
        var hadTransientError = false

        fun saveAndReturn(data: ByteArray): ByteArray {
            val temp = Files.createTempFile(cache, key, ".part")
            try {
                Files.write(temp, data)
                Files.move(temp, stored, StandardCopyOption.REPLACE_EXISTING)
            } finally {
                Files.deleteIfExists(temp)
            }
            runCatching { Files.deleteIfExists(last) }
            trimCache(cache)
            return data
        }

        // 1. Primary: iTunes Search API (fast, reliable globally & CJK, 600x600 HTTPS artwork)
        val itunesTerm = URLEncoder.encode("${lookup.title} ${lookup.artist}", Charsets.UTF_8)
        val itunesBytes = try {
            val response = bytes(URI("https://itunes.apple.com/search?term=$itunesTerm&entity=song&limit=8"), 1048576)
            val artUrl = response?.let { itunesArtworkUrl(it.decodeToString(), lookup) }
            if (artUrl != null) bytes(URI(artUrl), 4 * 1024 * 1024) else null
        } catch (t: Throwable) {
            hadTransientError = true
            DiagLogger.warnThrottled(
                "Cover.onlineArtwork",
                "itunes|$safeId|${t.javaClass.simpleName}",
                "OnlineArtwork iTunes lookup failed key=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
            )
            null
        }
        if (itunesBytes != null && itunesBytes.isNotEmpty()) return@runInterruptible saveAndReturn(itunesBytes)

        // 2. Fallback: MusicBrainz + Cover Art Archive (tries up to 3 candidate releases)
        fun quoted(s: String) = s.replace("\\", "\\\\").replace("\"", "\\\"")
        val q = URLEncoder.encode("recording:\"${quoted(lookup.title)}\" AND artist:\"${quoted(lookup.artist)}\"", Charsets.UTF_8)
        val mbBytes = try {
            val response = bytes(URI("https://musicbrainz.org/ws/2/recording/?fmt=json&limit=5&query=$q"), 1048576)
            val releaseIds = response?.let { releases(it.decodeToString(), lookup, maxCandidates = 3) }.orEmpty()
            var matched: ByteArray? = null
            for (id in releaseIds) {
                val candidate = bytes(URI("https://coverartarchive.org/release/$id/front-500"), 4 * 1024 * 1024)
                if (candidate != null && candidate.isNotEmpty()) {
                    matched = candidate
                    break
                }
            }
            matched
        } catch (t: Throwable) {
            hadTransientError = true
            DiagLogger.warnThrottled(
                "Cover.onlineArtwork",
                "mb|$safeId|${t.javaClass.simpleName}",
                "OnlineArtwork MusicBrainz lookup failed key=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
            )
            null
        }
        if (mbBytes != null && mbBytes.isNotEmpty()) return@runInterruptible saveAndReturn(mbBytes)

        // Only definitive misses (all sources returned clean 200/404 with no transient errors)
        // are remembered for 24h so network outages never lock out future retries.
        if (!hadTransientError && !bypassMissCache) {
            runCatching { Files.write(last, byteArrayOf()) }
        }
        null
    }

    private fun trimCache(cache: Path) {
        runCatching {
            val files = Files.list(cache).use { stream ->
                stream.filter { it.fileName.toString().endsWith(".img") }.toList()
            }
            var total = files.sumOf { runCatching { Files.size(it) }.getOrDefault(0L) }
            if (total <= DISK_BUDGET) return
            files.sortedBy { runCatching { Files.getLastModifiedTime(it).toMillis() }.getOrDefault(0L) }
                .forEach { file ->
                    if (total <= DISK_BUDGET) return@forEach
                    total -= runCatching { Files.size(file) }.getOrDefault(0L)
                    runCatching { Files.deleteIfExists(file) }
                }
        }
    }
}
