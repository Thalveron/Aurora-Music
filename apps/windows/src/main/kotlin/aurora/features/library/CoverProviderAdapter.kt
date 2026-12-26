package aurora.features.library

import aurora.core.network.HttpClients
import aurora.features.playback.ExternalTemplateExpander
import aurora.features.playback.cleanLyricQuery
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.longOrNull
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import kotlin.math.abs

@Serializable
enum class CoverSourceType {
    MUSICBRAINZ_CAA,
    GENERIC_JSON,
    DIRECT_IMAGE,
}

@Serializable
data class CoverSource(
    val id: String,
    val name: String,
    val url: String,
    val type: CoverSourceType = CoverSourceType.GENERIC_JSON,
    val enabled: Boolean = true,
    /** Optional secondary base URL (e.g. Cover Art Archive base for MusicBrainz metadata queries). */
    val secondaryUrl: String = "",
    /** Optional HTTP header name for user-provided API key (secret itself stored encrypted via DPAPI). */
    val apiKeyHeader: String = "",
    val hasApiKey: Boolean = false,
)

data class CoverQuery(
    val title: String,
    val artist: String = "",
    val album: String = "",
    val durationMs: Long = 0L,
)

/**
 * Multi-format adapter interface for user-configured online cover art sources.
 * Contains ZERO built-in third-party URLs.
 * Every resolved image URL is strictly validated as public HTTPS + anti-SSRF.
 */
interface CoverProviderAdapter {
    val type: CoverSourceType

    fun buildRequestUrl(source: CoverSource, query: CoverQuery): String

    fun parseImageUrl(source: CoverSource, body: String, query: CoverQuery): String?
}

internal object CoverUrlValidator {
    private val sizeUpgradePattern = Regex("""/\d+x\d+bb\.(jpg|png|webp)""", RegexOption.IGNORE_CASE)

    /**
     * Strictly validates a candidate external artwork URL:
     * Requires public `https://` and blocks `http://`, embedded credentials, loopback, RFC1918,
     * link-local, CGNAT, IPv6 ULA, IPv4-mapped IPv6, octal/integer IP tricks, and `.local` / `.internal`.
     */
    fun validateArtworkUrl(rawUrl: String): String? {
        val trimmed = rawUrl.trim()
        if (trimmed.isEmpty()) return null
        return runCatching {
            HttpClients.validatePublicHttpsUrl(trimmed, resolveDns = false).toString()
        }.getOrNull()
    }

    internal fun upgradeThumbnailSize(url: String): String =
        url.replace(sizeUpgradePattern, "/600x600bb.$1")
}

/**
 * MusicBrainz / Cover Art Archive compatible adapter (ZERO hardcoded third-party URLs).
 * Queries `{source.url}/ws/2/release/?query=...&fmt=json&limit=5` (or user template) for an MBID,
 * then resolves `{source.secondaryUrl}/release/{mbid}/front-500` (or same-origin if `secondaryUrl` is blank).
 */
internal object MusicBrainzCoverAdapter : CoverProviderAdapter {
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    private val mbidRx = Regex("""^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$""")

    override val type: CoverSourceType = CoverSourceType.MUSICBRAINZ_CAA

    override fun buildRequestUrl(source: CoverSource, query: CoverQuery): String {
        val cleanTemplate = HttpClients.validateExternalTemplateUrl(source.url)
        if (ExternalTemplateExpander.hasPlaceholders(cleanTemplate)) {
            return ExternalTemplateExpander.expandAndValidate(
                template = cleanTemplate,
                title = query.title,
                artist = query.artist,
                album = query.album,
                durationMs = query.durationMs,
            )
        }
        val base = HttpClients.validatePublicHttpsUrl(cleanTemplate, resolveDns = false)
            .toString()
            .trimEnd('/')
            .removeSuffix("/ws/2/release")
            .removeSuffix("/ws/2/recording")
            .toHttpUrlOrNull()!!
        val luceneParts = buildList {
            val targetRelease = query.album.trim().ifBlank { query.title.trim() }
            if (targetRelease.isNotEmpty()) {
                add("release:\"${targetRelease.replace("\"", "")}\"")
            }
            if (query.artist.isNotBlank()) {
                add("artist:\"${query.artist.trim().replace("\"", "")}\"")
            }
        }
        val lucene = luceneParts.joinToString(" AND ").ifBlank { query.title.trim() }
        return base.newBuilder()
            .addPathSegment("ws")
            .addPathSegment("2")
            .addPathSegment("release")
            .addQueryParameter("query", lucene)
            .addQueryParameter("fmt", "json")
            .addQueryParameter("limit", "5")
            .build()
            .toString()
    }

    override fun parseImageUrl(source: CoverSource, body: String, query: CoverQuery): String? {
        val root = runCatching { json.parseToJsonElement(body) as? JsonObject }.getOrNull() ?: return null
        val direct = GenericJsonCoverAdapter.extractDirectUrlFromObject(root)
        if (direct != null) return direct

        val mbid = extractBestMbid(root) ?: return null
        val coverBaseRaw = source.secondaryUrl.trim().ifBlank {
            val base = HttpClients.validatePublicHttpsUrl(
                ExternalTemplateExpander.expandAndValidate(
                    template = source.url,
                    title = "sample",
                    artist = "sample",
                    album = "sample",
                    durationMs = 0L,
                ),
                resolveDns = false,
            )
            val portPart = if ((base.scheme == "https" && base.port == 443) || base.port <= 0) "" else ":${base.port}"
            "${base.scheme}://${base.host}$portPart"
        }
        val validatedBase = HttpClients.validatePublicHttpsUrl(coverBaseRaw, resolveDns = false)
            .toString()
            .trimEnd('/')
        return CoverUrlValidator.validateArtworkUrl("$validatedBase/release/$mbid/front-500")
    }

    internal fun extractBestMbid(root: JsonObject): String? {
        val releases = (root["releases"] as? JsonArray).orEmpty()
        val prioritized = releases.mapNotNull { it as? JsonObject }.sortedByDescending { rel ->
            val caa = rel["cover-art-archive"] as? JsonObject
            val hasFront = (caa?.get("front") as? JsonPrimitive)?.contentOrNull.equals("true", ignoreCase = true)
            if (hasFront) 1 else 0
        }
        for (rel in prioritized) {
            val id = (rel["id"] as? JsonPrimitive)?.contentOrNull?.trim().orEmpty()
            if (mbidRx.matches(id)) return id
        }
        val recordings = (root["recordings"] as? JsonArray).orEmpty()
        for (rec in recordings) {
            val recObj = rec as? JsonObject ?: continue
            for (rel in (recObj["releases"] as? JsonArray).orEmpty()) {
                val id = ((rel as? JsonObject)?.get("id") as? JsonPrimitive)?.contentOrNull?.trim().orEmpty()
                if (mbidRx.matches(id)) return id
            }
        }
        val releaseGroups = (root["release-groups"] as? JsonArray).orEmpty()
        for (rg in releaseGroups) {
            val id = ((rg as? JsonObject)?.get("id") as? JsonPrimitive)?.contentOrNull?.trim().orEmpty()
            if (mbidRx.matches(id)) return id
        }
        val topMbid = (root["mbid"] as? JsonPrimitive)?.contentOrNull?.trim().orEmpty()
        if (mbidRx.matches(topMbid)) return topMbid
        return null
    }
}

/**
 * Generic JSON metadata cover adapter automatically matching:
 * `artworkUrl`, `artworkUrl600`, `artworkUrl512`, `artworkUrl100`, `coverUrl`, `cover`,
 * `coverArt`, `image`, `imageUrl`, `images[0]`, `results[0].artworkUrl100`, `data.cover`, `album.cover`, `picUrl`.
 */
internal object GenericJsonCoverAdapter : CoverProviderAdapter {
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    private val artistSplitPattern = Regex("""\s*(?:[/,&、;]|feat\.?|ft\.?|featuring)\s*""", RegexOption.IGNORE_CASE)

    override val type: CoverSourceType = CoverSourceType.GENERIC_JSON

    override fun buildRequestUrl(source: CoverSource, query: CoverQuery): String {
        val cleanTemplate = HttpClients.validateExternalTemplateUrl(source.url)
        if (ExternalTemplateExpander.hasPlaceholders(cleanTemplate)) {
            return ExternalTemplateExpander.expandAndValidate(
                template = cleanTemplate,
                title = query.title,
                artist = query.artist,
                album = query.album,
                durationMs = query.durationMs,
            )
        }
        val base = HttpClients.validatePublicHttpsUrl(cleanTemplate, resolveDns = false)
        val builder = base.newBuilder()
        if (base.queryParameter("title") == null && base.queryParameter("term") == null && base.queryParameter("q") == null) {
            builder.addQueryParameter("title", query.title)
            if (query.artist.isNotBlank()) builder.addQueryParameter("artist", query.artist)
            if (query.album.isNotBlank()) builder.addQueryParameter("album", query.album)
        }
        return builder.build().toString()
    }

    override fun parseImageUrl(source: CoverSource, body: String, query: CoverQuery): String? {
        val trimmed = body.trim()
        if (trimmed.isEmpty()) return null
        val element = runCatching { json.parseToJsonElement(trimmed) }.getOrNull() ?: return null
        return extractFromElement(element, query)
    }

    internal fun extractFromElement(element: JsonElement, query: CoverQuery): String? {
        return when (element) {
            is JsonPrimitive -> {
                val raw = element.contentOrNull?.trim().orEmpty()
                CoverUrlValidator.validateArtworkUrl(CoverUrlValidator.upgradeThumbnailSize(raw))
            }
            is JsonObject -> {
                extractDirectUrlFromObject(element)?.let { return it }
                val listKeys = listOf("results", "items", "albums", "tracks", "songs", "list")
                for (key in listKeys) {
                    val arr = element[key] as? JsonArray ?: continue
                    pickBestFromArray(arr, query)?.let { return it }
                }
                val nestedKeys = listOf("data", "result", "album", "track", "song")
                for (key in nestedKeys) {
                    val child = element[key] ?: continue
                    extractFromElement(child, query)?.let { return it }
                }
                null
            }
            is JsonArray -> pickBestFromArray(element, query)
        }
    }

    internal fun extractDirectUrlFromObject(obj: JsonObject): String? {
        val directKeys = listOf(
            "artworkUrl600",
            "artworkUrl512",
            "artworkUrl",
            "coverUrl",
            "cover_url",
            "coverArt",
            "cover_art",
            "cover",
            "imageUrl",
            "image_url",
            "image",
            "artworkUrl100",
            "picUrl",
            "thumb",
            "thumbnail",
        )
        for (key in directKeys) {
            val raw = (obj[key] as? JsonPrimitive)?.contentOrNull?.trim().orEmpty()
            if (raw.isNotEmpty()) {
                val upgraded = CoverUrlValidator.upgradeThumbnailSize(raw)
                val valid = CoverUrlValidator.validateArtworkUrl(upgraded)
                if (valid != null) return valid
            }
        }
        val images = obj["images"] as? JsonArray
        if (images != null) {
            for (img in images) {
                when (img) {
                    is JsonPrimitive -> {
                        val valid = CoverUrlValidator.validateArtworkUrl(
                            CoverUrlValidator.upgradeThumbnailSize(img.contentOrNull.orEmpty()),
                        )
                        if (valid != null) return valid
                    }
                    is JsonObject -> {
                        val thumbs = img["thumbnails"] as? JsonObject
                        val thumbUrl = listOf("large", "500", "small").firstNotNullOfOrNull { k ->
                            (thumbs?.get(k) as? JsonPrimitive)?.contentOrNull?.trim()?.takeIf(String::isNotEmpty)
                        }
                        val candidate = thumbUrl
                            ?: (img["image"] as? JsonPrimitive)?.contentOrNull
                            ?: (img["url"] as? JsonPrimitive)?.contentOrNull
                            ?: ""
                        val valid = CoverUrlValidator.validateArtworkUrl(
                            CoverUrlValidator.upgradeThumbnailSize(candidate),
                        )
                        if (valid != null) return valid
                    }
                    else -> Unit
                }
            }
        }
        return null
    }

    private fun pickBestFromArray(array: JsonArray, query: CoverQuery): String? {
        val normTargetTitle = norm(cleanLyricQuery(query.title))
        val normTargetArtist = norm(cleanLyricQuery(query.artist))
        var bestUrl: String? = null
        var bestScore = Int.MIN_VALUE

        for (item in array) {
            if (item is JsonPrimitive) {
                val valid = CoverUrlValidator.validateArtworkUrl(
                    CoverUrlValidator.upgradeThumbnailSize(item.contentOrNull.orEmpty()),
                )
                if (valid != null) return valid
                continue
            }
            val obj = item as? JsonObject ?: continue
            val candidateUrl = extractDirectUrlFromObject(obj)
                ?: (obj["album"] as? JsonObject)?.let(::extractDirectUrlFromObject)
                ?: continue

            val candTitle = firstText(obj, "trackName", "title", "name", "albumName", "collectionName")
            val candArtist = firstText(obj, "artistName", "artist", "singer")
            val candMs = (obj["trackTimeMillis"] as? JsonPrimitive)?.longOrNull
                ?: ((obj["duration"] as? JsonPrimitive)?.longOrNull?.let { if (it < 10_000L) it * 1_000L else it })

            var score = 0
            if (candTitle.isNotBlank() && normTargetTitle.isNotEmpty()) {
                val nTitle = norm(cleanLyricQuery(candTitle))
                score += when {
                    nTitle == normTargetTitle -> 100
                    nTitle.contains(normTargetTitle) || normTargetTitle.contains(nTitle) -> 60
                    else -> -40
                }
            }
            if (candArtist.isNotBlank() && normTargetArtist.isNotEmpty()) {
                score += when {
                    norm(candArtist) == normTargetArtist -> 50
                    artistMatchesLoose(candArtist, query.artist) -> 30
                    else -> -30
                }
            }
            if (query.durationMs > 0L && candMs != null && candMs > 0L) {
                val diffMs = abs(candMs - query.durationMs)
                if (diffMs > 15_000L) score -= 40 else score += (15 - (diffMs / 1_000L).toInt()).coerceAtLeast(0)
            }

            if (score > bestScore) {
                bestScore = score
                bestUrl = candidateUrl
            }
        }
        return if (bestScore >= -10) bestUrl else null
    }

    private fun firstText(obj: JsonObject, vararg keys: String): String {
        for (key in keys) {
            val v = (obj[key] as? JsonPrimitive)?.contentOrNull?.trim().orEmpty()
            if (v.isNotEmpty()) return v
        }
        return ""
    }

    private fun norm(text: String): String = text.lowercase().filter(Char::isLetterOrDigit)

    private fun artistParts(text: String): Set<String> =
        artistSplitPattern.split(text).map(::norm).filter { it.isNotEmpty() }.toSet()

    private fun artistMatchesLoose(candidateArtist: String, targetArtist: String): Boolean {
        val cNorm = norm(candidateArtist)
        val tNorm = norm(targetArtist)
        if (cNorm.isEmpty() || tNorm.isEmpty()) return false
        if (cNorm == tNorm) return true
        val cParts = artistParts(candidateArtist)
        val tParts = artistParts(targetArtist)
        return cParts.any { it in tParts }
    }
}

/**
 * Direct image URL template adapter:
 * Expands `{title}`, `{artist}`, `{album}`, `{duration}` placeholders into a strict public HTTPS URL.
 * Caller verifies `Content-Type: image/` and valid raster magic bytes via [HttpClients.externalPublicClient].
 */
internal object DirectImageCoverAdapter : CoverProviderAdapter {
    override val type: CoverSourceType = CoverSourceType.DIRECT_IMAGE

    override fun buildRequestUrl(source: CoverSource, query: CoverQuery): String {
        val cleanTemplate = HttpClients.validateExternalTemplateUrl(source.url)
        if (ExternalTemplateExpander.hasPlaceholders(cleanTemplate)) {
            return ExternalTemplateExpander.expandAndValidate(
                template = cleanTemplate,
                title = query.title,
                artist = query.artist,
                album = query.album,
                durationMs = query.durationMs,
            )
        }
        val base = HttpClients.validatePublicHttpsUrl(cleanTemplate, resolveDns = false)
        val builder = base.newBuilder()
        if (base.queryParameter("title") == null) {
            builder.addQueryParameter("title", query.title)
            if (query.artist.isNotBlank()) builder.addQueryParameter("artist", query.artist)
            if (query.album.isNotBlank()) builder.addQueryParameter("album", query.album)
        }
        return builder.build().toString()
    }

    override fun parseImageUrl(source: CoverSource, body: String, query: CoverQuery): String? =
        CoverUrlValidator.validateArtworkUrl(buildRequestUrl(source, query))
}

internal object CoverProviderAdapterRegistry {
    private val adapters: Map<CoverSourceType, CoverProviderAdapter> = mapOf(
        CoverSourceType.MUSICBRAINZ_CAA to MusicBrainzCoverAdapter,
        CoverSourceType.GENERIC_JSON to GenericJsonCoverAdapter,
        CoverSourceType.DIRECT_IMAGE to DirectImageCoverAdapter,
    )

    fun adapterFor(type: CoverSourceType): CoverProviderAdapter =
        adapters[type] ?: GenericJsonCoverAdapter
}
