package aurora.features.library

import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.playback.*
import aurora.features.servers.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runInterruptible
import kotlinx.serialization.json.*
import okhttp3.OkHttpClient
import okhttp3.Request
import java.net.URI
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.util.HexFormat
import kotlin.math.abs

/**
 * Zero-builtin online cover art resolver.
 *
 * Security & neutrality invariants:
 * - Zero built-in third-party artwork API URLs (no MusicBrainz, Cover Art Archive, or iTunes URLs).
 * - Queries ONLY user-configured [CoverSource] entries in priority order via [CoverProviderAdapterRegistry].
 * - Every metadata fetch and image fetch runs through [HttpClients.externalPublicClient]
 *   (strict public HTTPS, [HttpClients.SafePublicDns] anti-DNS-rebinding, zero server credentials/cookies).
 * - Validates `Content-Type: image/` and raster magic bytes ([isValidRasterImage]) before accepting images.
 */
internal object OnlineArtwork {
    private const val DISK_BUDGET = 96L * 1024 * 1024
    private const val MAX_META_BYTES = 1 * 1024 * 1024
    private const val MAX_IMAGE_BYTES = 4 * 1024 * 1024
    private val userAgent: String by lazy {
        val version = runCatching { Updates.version }.getOrDefault("dev")
        "AuroraMusic/$version (+${Updates.PROJECT_URL})"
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

    /** Pure parser helper for MusicBrainz recording JSON (no network / no hardcoded URLs). */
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

    /** Pure parser helper extracting up to [maxCandidates] release MBIDs from MusicBrainz JSON. */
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

    /** Pure parser helper delegating to [GenericJsonCoverAdapter] for generic JSON artwork metadata. */
    internal fun parseMetadataArtworkUrl(json: String, lookup: LyricsLookup): String? =
        GenericJsonCoverAdapter.parseImageUrl(
            source = CoverSource("parse", "parse", "https://example.invalid", CoverSourceType.GENERIC_JSON),
            body = json,
            query = CoverQuery(lookup.title, lookup.artist, lookup.album, (lookup.seconds * 1000).toLong()),
        )

    internal fun lookupFor(song: Track, duration: Long): LyricsLookup? {
        LyricsLookup.from(song, duration)?.let { return it }
        if (duration <= 0) {
            return LyricsLookup.from(song, 1L)?.copy(seconds = 0.0)
        }
        return null
    }

    internal fun normalizeCoverSourceUrl(raw: String): String =
        HttpClients.validateExternalTemplateUrl(raw)

    /**
     * Fetches bytes from a validated public HTTPS URL using an unauthenticated [OkHttpClient]
     * with [HttpClients.SafePublicDns] and manual SSRF-checked redirects (max 4 hops).
     */
    private fun fetchExternalBytes(
        rawUrl: String,
        maxBytes: Int,
        expectImage: Boolean,
        apiKeyHeader: String = "",
        apiKeyValue: String? = null,
        client: OkHttpClient = HttpClients.externalPublicClient(8L),
        allowTestUrl: Boolean = false,
    ): ByteArray? {
        var currentUrl = if (allowTestUrl) rawUrl.trim() else HttpClients.validatePublicHttpsUrl(rawUrl, resolveDns = false).toString()
        repeat(4) { hop ->
            val reqBuilder = Request.Builder()
                .url(currentUrl)
                .header("User-Agent", userAgent)
                .get()
            if (expectImage) reqBuilder.header("Accept", "image/*")
            if (hop == 0) {
                val cleanHdr = apiKeyHeader.trim()
                val cleanVal = apiKeyValue?.trim().orEmpty()
                if (cleanHdr.isNotEmpty() && cleanVal.isNotEmpty() &&
                    cleanHdr.none { it == '\r' || it == '\n' } &&
                    cleanVal.none { it == '\r' || it == '\n' }
                ) {
                    reqBuilder.header(cleanHdr, cleanVal)
                }
            }
            client.newCall(reqBuilder.build()).execute().use { res ->
                when (res.code) {
                    200 -> {
                        val ct = res.header("Content-Type").orEmpty()
                        val data = HttpClients.readBoundedBytes(res, maxBytes)
                        if (expectImage) {
                            val cleanCt = ct.substringBefore(';').trim().lowercase()
                            if (cleanCt.isNotEmpty() && !cleanCt.startsWith("image/")) {
                                return null
                            }
                            if (!isValidRasterImage(data, ct)) return null
                        }
                        return data
                    }
                    404 -> return null
                    in 300..399 -> {
                        val loc = res.header("Location")?.trim().orEmpty()
                        if (loc.isEmpty()) return null
                        val resolved = URI(currentUrl).resolve(loc).toASCIIString()
                        currentUrl = if (allowTestUrl) resolved else HttpClients.validatePublicHttpsUrl(resolved, resolveDns = false).toString()
                    }
                    else -> error("HTTP ${res.code}")
                }
            }
        }
        error("Too many redirects")
    }

    /** Downloads a user-supplied wallpaper image (strict public HTTPS link, no credentials or private SSRF). */
    internal fun wallpaper(
        url: String,
        max: Int = 16 * 1024 * 1024,
        allowLoopbackForTests: Boolean = false,
        client: OkHttpClient? = null,
    ): ByteArray? {
        val raw = URI(url.trim())
        require(raw.scheme in setOf("http", "https") && raw.host != null && raw.userInfo == null) {
            tr("背景图链接必须是 http/https 图片直链", "The wallpaper URL must be a plain http(s) image link")
        }
        val uri = if (allowLoopbackForTests) {
            raw
        } else {
            require(raw.scheme.equals("https", ignoreCase = true)) {
                tr("公网背景图必须使用 HTTPS 链接", "Public wallpaper URLs must use HTTPS")
            }
            publicContent(raw)
        }
        val activeClient = client ?: if (allowLoopbackForTests) {
            HttpClients.externalClientForTests(okhttp3.Dns.SYSTEM, allowLoopbackHttp = true, timeoutSeconds = 20L)
        } else {
            HttpClients.externalPublicClient(20L)
        }
        val req = Request.Builder().url(uri.toASCIIString()).header("User-Agent", userAgent).get().build()
        activeClient.newCall(req).execute().use { response ->
            if (response.code != 200) error("HTTP ${response.code}")
            val ct = response.header("Content-Type").orEmpty()
            val data = HttpClients.readBoundedBytes(response, max)
            require(isValidRasterImage(data, ct)) { tr("背景图内容不是有效的图片格式", "Wallpaper response is not a valid raster image") }
            return data
        }
    }

    /**
     * Queries user-configured [sources] in priority order to find online cover art.
     * Returns null immediately if [sources] has no enabled entries (0 built-in URLs).
     */
    suspend fun find(
        song: Track,
        duration: Long,
        cache: Path,
        sources: List<CoverSource> = emptyList(),
        apiKeyProvider: (String) -> String? = { null },
        bypassMissCache: Boolean = false,
        client: OkHttpClient = HttpClients.externalPublicClient(8L),
        allowTestUrl: Boolean = false,
    ): ByteArray? = runInterruptible(Dispatchers.IO) {
        val enabled = sources.filter { it.enabled }
        if (enabled.isEmpty()) return@runInterruptible null
        val lookup = lookupFor(song, duration) ?: return@runInterruptible null
        val scopedIdentity = "${song.source}|${song.id}:${song.fileBytes}:${song.modified}"
        val key = HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(scopedIdentity.toByteArray(Charsets.UTF_8)))
        val stored = cache.resolve("$key.img")
        if (!bypassMissCache && Files.isRegularFile(stored)) return@runInterruptible Files.readAllBytes(stored)
        Files.createDirectories(cache)
        val last = cache.resolve("$key.attempt")
        if (bypassMissCache) {
            runCatching { Files.deleteIfExists(last) }
        } else if (Files.exists(last) && System.currentTimeMillis() - Files.getLastModifiedTime(last).toMillis() < 86400000) {
            return@runInterruptible null
        }

        val query = CoverQuery(
            title = lookup.title,
            artist = lookup.artist,
            album = lookup.album,
            durationMs = duration.coerceAtLeast(0L),
        )
        val safeId = key.take(12)
        var hadTransientError = false

        fun saveAndReturn(data: ByteArray): ByteArray {
            val temp = Files.createTempFile(cache, key, ".tmp")
            try {
                Files.write(temp, data)
                try {
                    Files.move(temp, stored, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
                } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                    Files.move(temp, stored, StandardCopyOption.REPLACE_EXISTING)
                }
            } finally {
                Files.deleteIfExists(temp)
            }
            runCatching { Files.deleteIfExists(last) }
            trimCache(cache)
            return data
        }

        for (source in enabled) {
            val bytes = try {
                val apiKey = if (source.apiKeyHeader.isNotBlank()) apiKeyProvider(source.id) else null
                fetchFromSource(source, query, apiKey, client, allowTestUrl)
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (t: Throwable) {
                hadTransientError = true
                DiagLogger.warnThrottled(
                    "Cover.onlineArtwork",
                    "${source.id}|$safeId|${t.javaClass.simpleName}",
                    "OnlineArtwork source=${source.name} failed key=$safeId: ${t.javaClass.simpleName}",
                )
                null
            }
            if (bytes != null && bytes.isNotEmpty()) {
                return@runInterruptible saveAndReturn(bytes)
            }
        }

        if (!hadTransientError && !bypassMissCache) {
            runCatching { Files.write(last, byteArrayOf()) }
        }
        null
    }

    internal fun fetchFromSource(
        source: CoverSource,
        query: CoverQuery,
        apiKey: String? = null,
        client: OkHttpClient = HttpClients.externalPublicClient(8L),
        allowTestUrl: Boolean = false,
    ): ByteArray? {
        val adapter = CoverProviderAdapterRegistry.adapterFor(source.type)
        val reqUrl = if (allowTestUrl) {
            val expanded = source.url
                .replace("{title}", ExternalTemplateExpander.encodeParam(query.title))
                .replace("{artist}", ExternalTemplateExpander.encodeParam(query.artist))
                .replace("{album}", ExternalTemplateExpander.encodeParam(query.album))
                .replace("{duration}", ExternalTemplateExpander.encodeParam((query.durationMs / 1000L).toString()))
            expanded
        } else {
            adapter.buildRequestUrl(source, query)
        }
        if (source.type == CoverSourceType.DIRECT_IMAGE) {
            return fetchExternalBytes(
                rawUrl = reqUrl,
                maxBytes = MAX_IMAGE_BYTES,
                expectImage = true,
                apiKeyHeader = source.apiKeyHeader,
                apiKeyValue = apiKey,
                client = client,
                allowTestUrl = allowTestUrl,
            )
        }
        val metaBytes = fetchExternalBytes(
            rawUrl = reqUrl,
            maxBytes = MAX_META_BYTES,
            expectImage = false,
            apiKeyHeader = source.apiKeyHeader,
            apiKeyValue = apiKey,
            client = client,
            allowTestUrl = allowTestUrl,
        ) ?: return null
        val imageUrl = adapter.parseImageUrl(source, metaBytes.decodeToString(), query) ?: return null
        // Image fetch NEVER carries the metadata source's API key header and ALWAYS uses public HTTPS + SafePublicDns
        return fetchExternalBytes(
            rawUrl = imageUrl,
            maxBytes = MAX_IMAGE_BYTES,
            expectImage = true,
            client = client,
            allowTestUrl = allowTestUrl,
        )
    }

    /** Connectivity test for one user-configured [CoverSource]. */
    suspend fun testCoverSource(
        source: CoverSource,
        apiKey: String? = null,
        client: OkHttpClient = HttpClients.externalPublicClient(8L),
        allowTestUrl: Boolean = false,
    ): String = runInterruptible(Dispatchers.IO) {
        try {
            if (!allowTestUrl) {
                normalizeCoverSourceUrl(source.url)
                if (source.secondaryUrl.isNotBlank()) {
                    HttpClients.validatePublicHttpsUrl(source.secondaryUrl, resolveDns = false)
                }
            }
            val sample = CoverQuery("Bohemian Rhapsody", "Queen", "A Night at the Opera", 355_000L)
            val data = fetchFromSource(source.copy(enabled = true), sample, apiKey, client, allowTestUrl)
            if (data != null && data.isNotEmpty()) {
                tf("连接成功，获取到 %d KB 封面图像", "Connected; fetched %d KB cover image", (data.size / 1024).coerceAtLeast(1))
            } else {
                tr("连接成功，但样本未返回有效封面图片", "Connected, but sample returned no valid cover image")
            }
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (e: Exception) {
            tr("连接失败：", "Connection failed: ") + DiagLogger.redact(e.localizedMessage ?: e.javaClass.simpleName)
        }
    }

    private fun trimCache(cache: Path) {
        try {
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
        } catch (e: Exception) {
            DiagLogger.warnThrottled("online-artwork-trim", "OnlineArtwork", "Trim cache failed: ${e.javaClass.simpleName}")
        }
    }
}
