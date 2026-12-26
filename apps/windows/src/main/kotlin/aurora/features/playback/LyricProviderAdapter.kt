package aurora.features.playback

import aurora.core.network.HttpClients
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import java.net.URLEncoder

data class LyricQuery(
    val title: String,
    val artist: String = "",
    val album: String = "",
    val durationMs: Long = 0L,
) {
    val durationSeconds: Double get() = durationMs.coerceAtLeast(0L) / 1000.0
    val durationWholeSeconds: Long get() = (durationMs.coerceAtLeast(0L) + 500L) / 1000L
}

/**
 * Multi-format adapter interface for user-configured online lyric providers.
 * Contains ZERO built-in third-party URLs.
 */
interface LyricProviderAdapter {
    val type: LyricSourceType

    fun buildRequestUrls(source: LyricSource, query: LyricQuery): List<String>

    fun parseResponse(body: String, query: LyricQuery): List<Cue>
}

internal object ExternalTemplateExpander {
    private val placeholderRx = Regex("""(?i)\{(title|artist|album|duration)\}""")

    fun hasPlaceholders(template: String): Boolean = placeholderRx.containsMatchIn(template)

    fun encodeParam(value: String): String =
        URLEncoder.encode(value, Charsets.UTF_8).replace("+", "%20")

    /**
     * Expands `{title}`, `{artist}`, `{album}`, `{duration}` placeholders with URL-encoded values
     * and validates the resulting URL with strict public HTTPS + anti-SSRF rules (or validated
     * private LAN when `allowPrivateLan = true`).
     */
    fun expandAndValidate(
        template: String,
        title: String,
        artist: String = "",
        album: String = "",
        durationMs: Long = 0L,
        allowPrivateLan: Boolean = false,
    ): String {
        val cleanTemplate = normalizeTemplate(template, allowPrivateLan = allowPrivateLan)
        val durationSec = if (durationMs > 0L) ((durationMs + 500L) / 1000L).toString() else ""
        val expanded = placeholderRx.replace(cleanTemplate) { match ->
            when (match.groupValues[1].lowercase()) {
                "title" -> encodeParam(title)
                "artist" -> encodeParam(artist)
                "album" -> encodeParam(album)
                "duration" -> encodeParam(durationSec)
                else -> ""
            }
        }
        return if (allowPrivateLan) {
            validateSourceEndpointUrl(expanded, allowPrivateLan = true)
        } else {
            HttpClients.validatePublicHttpsUrl(expanded, resolveDns = false).toString()
        }
    }

    internal fun normalizeTemplate(rawTemplate: String, allowPrivateLan: Boolean = false): String {
        val trimmed = rawTemplate.trim()
        require(trimmed.isNotEmpty() && trimmed.none { it.isISOControl() }) {
            "External source URL must not be blank"
        }
        if (!allowPrivateLan) {
            return HttpClients.validateExternalTemplateUrl(trimmed)
        }
        val probeA = placeholderRx.replace(trimmed, "sample")
        val probeB = placeholderRx.replace(trimmed, "other")
        val urlA = validateSourceEndpointUrl(probeA, allowPrivateLan = true).toHttpUrlOrNull()
            ?: throw IllegalArgumentException("Invalid source URL")
        val urlB = validateSourceEndpointUrl(probeB, allowPrivateLan = true).toHttpUrlOrNull()
            ?: throw IllegalArgumentException("Invalid source URL")
        require(
            urlA.scheme.equals(urlB.scheme, ignoreCase = true) &&
                urlA.host.equals(urlB.host, ignoreCase = true) &&
                urlA.port == urlB.port,
        ) {
            "Placeholders are not allowed in URL scheme, host, or port"
        }
        require(urlA.fragment == null) { "External source URL cannot contain fragments" }
        return trimmed.trimEnd('/')
    }

    internal fun validateSourceEndpointUrl(rawUrl: String, allowPrivateLan: Boolean): String {
        val trimmed = rawUrl.trim()
        if (!allowPrivateLan) {
            return HttpClients.validatePublicHttpsUrl(trimmed, resolveDns = false).toString()
        }
        require(trimmed.isNotEmpty() && trimmed.none { it.isISOControl() }) { "Invalid URL" }
        if (HttpClients.hasRawUserInfoOrNonCanonicalHost(trimmed)) {
            throw SecurityException("Blocked URL with credentials or non-canonical host")
        }
        val parsed = trimmed.toHttpUrlOrNull() ?: throw IllegalArgumentException("Invalid URL")
        if (parsed.username.isNotEmpty() || parsed.password.isNotEmpty()) {
            throw SecurityException("URL cannot contain embedded credentials")
        }
        if (parsed.scheme.equals("http", ignoreCase = true) && !HttpClients.isPrivateHost(parsed.host)) {
            throw SecurityException("Public sources require HTTPS")
        }
        require(parsed.scheme.equals("https", ignoreCase = true) || parsed.scheme.equals("http", ignoreCase = true)) {
            "Only http/https schemes are allowed"
        }
        return parsed.toString()
    }
}

/**
 * LRCLIB-compatible REST adapter (`/api/get` exact match followed by `/api/search` ranked match).
 * Parses `syncedLyrics` and `plainLyrics`. Zero hardcoded third-party URLs.
 */
internal object LrclibLyricAdapter : LyricProviderAdapter {
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    @Serializable
    internal data class LrclibRecord(
        val id: Long? = null,
        val trackName: String? = null,
        val artistName: String? = null,
        val albumName: String? = null,
        val duration: Double? = null,
        val instrumental: Boolean = false,
        val syncedLyrics: String? = null,
        val plainLyrics: String? = null,
    )

    override val type: LyricSourceType = LyricSourceType.LRCLIB

    override fun buildRequestUrls(source: LyricSource, query: LyricQuery): List<String> {
        val allowLan = isSourcePrivateLan(source.url)
        val cleanTemplate = ExternalTemplateExpander.normalizeTemplate(source.url, allowPrivateLan = allowLan)
        if (ExternalTemplateExpander.hasPlaceholders(cleanTemplate)) {
            return listOf(
                ExternalTemplateExpander.expandAndValidate(
                    template = cleanTemplate,
                    title = query.title,
                    artist = query.artist,
                    album = query.album,
                    durationMs = query.durationMs,
                    allowPrivateLan = allowLan,
                ),
            )
        }
        val base = ExternalTemplateExpander.validateSourceEndpointUrl(cleanTemplate, allowPrivateLan = allowLan)
            .trimEnd('/')
            .removeSuffix("/api/get")
            .removeSuffix("/api/search")
        val baseUrl = base.toHttpUrlOrNull() ?: throw IllegalArgumentException("Invalid LRCLIB base URL")
        val urls = ArrayList<String>(2)
        if (query.artist.isNotBlank() && query.durationSeconds > 0.0) {
            val exactBuilder = baseUrl.newBuilder()
                .addPathSegment("api")
                .addPathSegment("get")
                .addQueryParameter("track_name", query.title)
                .addQueryParameter("artist_name", query.artist)
                .addQueryParameter("duration", query.durationSeconds.toString())
            if (query.album.isNotBlank()) {
                exactBuilder.addQueryParameter("album_name", query.album)
            }
            urls += exactBuilder.build().toString()
        }
        val searchBuilder = baseUrl.newBuilder()
            .addPathSegment("api")
            .addPathSegment("search")
            .addQueryParameter("track_name", query.title)
        if (query.artist.isNotBlank()) {
            searchBuilder.addQueryParameter("artist_name", query.artist)
        }
        urls += searchBuilder.build().toString()
        return urls
    }

    override fun parseResponse(body: String, query: LyricQuery): List<Cue> {
        val trimmed = body.trim()
        if (trimmed.isEmpty()) return emptyList()
        if (trimmed.startsWith("{")) {
            val rec = runCatching { json.decodeFromString<LrclibRecord>(trimmed) }.getOrNull()
            if (rec != null && !rec.instrumental) {
                return extractRecordCues(rec)
            }
            return emptyList()
        }
        if (trimmed.startsWith("[")) {
            val records = runCatching { json.decodeFromString<List<LrclibRecord>>(trimmed) }
                .getOrDefault(emptyList())
            val best = records
                .filter { !it.instrumental && (!it.syncedLyrics.isNullOrBlank() || !it.plainLyrics.isNullOrBlank()) }
                .map { rec ->
                    val score = scoreLyricCandidate(
                        candTitle = rec.trackName.orEmpty(),
                        candArtist = rec.artistName.orEmpty(),
                        candSeconds = rec.duration ?: 0.0,
                        targetTitle = query.title,
                        targetArtist = query.artist,
                        targetSeconds = query.durationSeconds,
                    ) + if (!rec.syncedLyrics.isNullOrBlank()) 8 else 0
                    rec to score
                }
                .filter { it.second >= 68 }
                .maxByOrNull { it.second }
                ?.first ?: return emptyList()
            return extractRecordCues(best)
        }
        return emptyList()
    }

    internal fun extractRecordCues(rec: LrclibRecord): List<Cue> {
        val synced = rec.syncedLyrics?.trim()?.takeUnless { it.isEmpty() || it == "null" }
            ?.let(::parseLrc)
            ?.filter { it.text.isNotBlank() }
            .orEmpty()
        if (synced.any { it.at >= 0L }) return synced
        return rec.plainLyrics?.trim()?.takeUnless { it.isEmpty() || it == "null" }
            ?.lineSequence()
            ?.map { it.trim() }
            ?.filter { it.isNotEmpty() }
            ?.map { Cue(-1L, it) }
            ?.toList()
            .orEmpty()
    }
}

/**
 * Generic JSON LRC adapter automatically compatible with:
 * `syncedLyrics`, `lrc`, `lyric`, `lyrics`, `lrc.lyric`, `klyric.lyric`, `data.lyric`,
 * `data.lrc`, `data.lyrics`, `data.syncedLyrics`, `result.lyric`, `plainLyrics`, and array roots.
 */
internal object GenericJsonLyricAdapter : LyricProviderAdapter {
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    override val type: LyricSourceType = LyricSourceType.GENERIC_JSON

    override fun buildRequestUrls(source: LyricSource, query: LyricQuery): List<String> {
        val allowLan = isSourcePrivateLan(source.url)
        val cleanTemplate = ExternalTemplateExpander.normalizeTemplate(source.url, allowPrivateLan = allowLan)
        if (ExternalTemplateExpander.hasPlaceholders(cleanTemplate)) {
            return listOf(
                ExternalTemplateExpander.expandAndValidate(
                    template = cleanTemplate,
                    title = query.title,
                    artist = query.artist,
                    album = query.album,
                    durationMs = query.durationMs,
                    allowPrivateLan = allowLan,
                ),
            )
        }
        val base = ExternalTemplateExpander.validateSourceEndpointUrl(cleanTemplate, allowPrivateLan = allowLan)
            .toHttpUrlOrNull() ?: throw IllegalArgumentException("Invalid JSON lyric URL")
        val builder = base.newBuilder()
        if (base.queryParameter("title") == null && base.queryParameter("q") == null) {
            builder.addQueryParameter("title", query.title)
            if (query.artist.isNotBlank()) builder.addQueryParameter("artist", query.artist)
            if (query.album.isNotBlank()) builder.addQueryParameter("album", query.album)
            if (query.durationWholeSeconds > 0L) {
                builder.addQueryParameter("duration", query.durationWholeSeconds.toString())
            }
        }
        return listOf(builder.build().toString())
    }

    override fun parseResponse(body: String, query: LyricQuery): List<Cue> {
        val trimmed = body.trim()
        if (trimmed.isEmpty()) return emptyList()
        val element = runCatching { json.parseToJsonElement(trimmed) }.getOrNull() ?: return emptyList()
        val rawLyric = extractLyricTextFromElement(element) ?: return emptyList()
        return parseLrcOrPlain(rawLyric)
    }

    internal fun extractLyricTextFromElement(element: JsonElement): String? {
        return when (element) {
            is JsonPrimitive -> element.contentOrNull?.trim()?.takeIf { it.isNotEmpty() && it != "null" }
            is JsonObject -> extractFromObject(element)
            is JsonArray -> {
                val candidates = element.mapNotNull { extractLyricTextFromElement(it) }
                candidates.firstOrNull { parseLrc(it).any { cue -> cue.at >= 0L } }
                    ?: candidates.firstOrNull()
            }
        }
    }

    private fun extractFromObject(obj: JsonObject): String? {
        val directStringKeys = listOf("syncedLyrics", "lrc", "lyric", "lyrics", "plainLyrics", "text")
        for (key in directStringKeys) {
            val prim = obj[key] as? JsonPrimitive
            val text = prim?.contentOrNull?.trim()?.takeIf { it.isNotEmpty() && it != "null" }
            if (text != null) return text
        }
        val nestedKeys = listOf("lrc", "data", "result", "klyric", "tlyric", "song", "lyrics")
        for (key in nestedKeys) {
            val child = obj[key] ?: continue
            if (child is JsonObject || child is JsonArray) {
                val found = extractLyricTextFromElement(child)
                if (!found.isNullOrBlank()) return found
            }
        }
        return null
    }

    internal fun parseLrcOrPlain(raw: String): List<Cue> {
        val text = raw.trim()
        if (text.isEmpty() || text.startsWith("<")) return emptyList()
        val parsed = parseLrc(text).filter { it.text.isNotBlank() }
        if (parsed.isNotEmpty()) return parsed
        return text.lines()
            .map { it.trim() }
            .filter { it.isNotEmpty() && !it.startsWith("[") }
            .map { Cue(-1L, it) }
    }
}

/**
 * Plain-text LRC adapter supporting `{title}`, `{artist}`, `{album}`, `{duration}` placeholders
 * and directly parsing `[mm:ss.xx]` LRC (or plain lyrics fallback).
 */
internal object PlainTextLrcAdapter : LyricProviderAdapter {
    override val type: LyricSourceType = LyricSourceType.PLAIN_LRC

    override fun buildRequestUrls(source: LyricSource, query: LyricQuery): List<String> {
        val allowLan = isSourcePrivateLan(source.url)
        val cleanTemplate = ExternalTemplateExpander.normalizeTemplate(source.url, allowPrivateLan = allowLan)
        if (ExternalTemplateExpander.hasPlaceholders(cleanTemplate)) {
            return listOf(
                ExternalTemplateExpander.expandAndValidate(
                    template = cleanTemplate,
                    title = query.title,
                    artist = query.artist,
                    album = query.album,
                    durationMs = query.durationMs,
                    allowPrivateLan = allowLan,
                ),
            )
        }
        val base = ExternalTemplateExpander.validateSourceEndpointUrl(cleanTemplate, allowPrivateLan = allowLan)
            .toHttpUrlOrNull() ?: throw IllegalArgumentException("Invalid plain LRC URL")
        val builder = base.newBuilder()
        if (base.queryParameter("title") == null) {
            builder.addQueryParameter("title", query.title)
            if (query.artist.isNotBlank()) builder.addQueryParameter("artist", query.artist)
            if (query.album.isNotBlank()) builder.addQueryParameter("album", query.album)
            if (query.durationWholeSeconds > 0L) {
                builder.addQueryParameter("duration", query.durationWholeSeconds.toString())
            }
        }
        return listOf(builder.build().toString())
    }

    override fun parseResponse(body: String, query: LyricQuery): List<Cue> {
        val text = body.trim()
        if (text.isEmpty() || text.startsWith("<") || text.startsWith("{") || text.startsWith("[{")) {
            return emptyList()
        }
        return GenericJsonLyricAdapter.parseLrcOrPlain(text)
    }
}

internal object LyricProviderAdapterRegistry {
    private val adapters: Map<LyricSourceType, LyricProviderAdapter> = mapOf(
        LyricSourceType.LRCLIB to LrclibLyricAdapter,
        LyricSourceType.GENERIC_JSON to GenericJsonLyricAdapter,
        LyricSourceType.PLAIN_LRC to PlainTextLrcAdapter,
        LyricSourceType.LRCAPI to PlainTextLrcAdapter,
        LyricSourceType.NETEASE to GenericJsonLyricAdapter,
    )

    fun adapterFor(type: LyricSourceType): LyricProviderAdapter =
        adapters[type] ?: GenericJsonLyricAdapter
}

internal fun isSourcePrivateLan(rawUrl: String): Boolean {
    val probe = rawUrl.trim().replace(Regex("""(?i)\{(title|artist|album|duration)\}"""), "sample")
    val parsed = probe.toHttpUrlOrNull() ?: return false
    return HttpClients.isPrivateHost(parsed.host)
}
