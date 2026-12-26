package aurora.features.playback

import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.OkHttpClient
import okhttp3.Request
import java.net.SocketTimeoutException
import java.net.URI
import java.net.URLEncoder
import kotlin.math.abs

private val lyricsJson = Json { ignoreUnknownKeys = true }
private val separators = Regex("""[\p{P}\p{Z}\s]""")
private val location = Regex("""(?i)(://|^file:|^[a-z]:[/\\]|^[/\\]|^\.\.?[/\\]|^~[/\\])""")

@Serializable
enum class LyricSourceType {
    LRCLIB,
    GENERIC_JSON,
    PLAIN_LRC,
    /** Legacy alias mapped to [PlainTextLrcAdapter] for existing sessions. */
    LRCAPI,
    /** Legacy alias mapped to [GenericJsonLyricAdapter] for existing sessions. */
    NETEASE,
}

internal fun LyricSourceType.text() = when (this) {
    LyricSourceType.LRCLIB -> "LRCLIB"
    LyricSourceType.GENERIC_JSON -> tr("通用 JSON 歌词接口", "Generic JSON LRC")
    LyricSourceType.PLAIN_LRC -> tr("纯文本 LRC 模板接口", "Plain-text LRC template")
    LyricSourceType.LRCAPI -> tr("纯文本 LRC 接口", "Plain-text LRC")
    LyricSourceType.NETEASE -> tr("通用 JSON 歌词接口", "Generic JSON LRC")
}

@Serializable
data class LyricSource(
    val id: String,
    val name: String,
    val url: String,
    val type: LyricSourceType = LyricSourceType.LRCLIB,
    val enabled: Boolean = true,
    /** Always false in zero-builtin builds; kept for backward session deserialization. */
    val builtIn: Boolean = false,
    /** Optional HTTP header name carrying the user's DPAPI-encrypted API key (e.g. `X-API-Key`). */
    val apiKeyHeader: String = "",
    /** True when an encrypted API key is stored in Windows DPAPI for this source. */
    val hasApiKey: Boolean = false,
)

/** Zero built-in third-party lyric providers. Users add their own endpoints. */
internal val defaultLyricSources: List<LyricSource> = emptyList()

internal fun Session.effectiveLyricSources(): List<LyricSource> {
    val custom = lyricSources.filterNot { it.builtIn }
    if (custom.isNotEmpty()) return custom
    return lyricServices
        .mapNotNull { runCatching { normalizeLyricSourceUrl(it) }.getOrNull() }
        .distinct()
        .mapIndexed { index, url ->
            LyricSource(
                id = "legacy-$index",
                name = tf("自定义歌词源 %d", "Custom lyric source %d", index + 1),
                url = url,
                type = LyricSourceType.LRCLIB,
                enabled = true,
                builtIn = false,
            )
        }
}

internal fun List<LyricSource>.enabledLyricSources(): List<LyricSource> = filter { it.enabled }

internal fun List<LyricSource>.moveLyricSource(id: String, delta: Int): List<LyricSource> {
    val from = indexOfFirst { it.id == id }
    if (from < 0) return this
    val to = (from + delta).coerceIn(0, lastIndex)
    if (to == from) return this
    return toMutableList().apply { add(to, removeAt(from)) }
}

/**
 * Validates and normalizes a user-configured lyric source URL or template URL
 * (supporting `{title}`, `{artist}`, `{album}`, `{duration}` placeholders).
 * Public sources strictly require HTTPS; plain HTTP is only allowed for validated private LAN hosts.
 */
internal fun normalizeLyricSourceUrl(raw: String): String {
    val trimmed = raw.trim().trimEnd('/')
    require(trimmed.isNotEmpty() && trimmed.none { it.isISOControl() }) {
        tr("歌词源地址不能为空", "Lyric source URL must not be blank")
    }
    val hasPlaceholders = ExternalTemplateExpander.hasPlaceholders(trimmed)
    val allowLan = isSourcePrivateLan(trimmed)
    if (hasPlaceholders) {
        return ExternalTemplateExpander.normalizeTemplate(trimmed, allowPrivateLan = allowLan)
    }
    if (HttpClients.hasRawUserInfoOrNonCanonicalHost(trimmed)) {
        throw IllegalArgumentException(
            tr("歌词源地址不能包含账号或非规范主机名", "Lyric source URL cannot contain credentials or non-canonical host"),
        )
    }
    val uri = URI(trimmed)
    require(uri.scheme == "http" || uri.scheme == "https") {
        tr("歌词源必须是 http/https 地址", "Lyric source must be an http/https address")
    }
    require(!uri.host.isNullOrBlank() && uri.userInfo == null && uri.fragment == null) {
        tr("歌词源地址不能包含账号或片段", "Lyric source address cannot contain credentials or fragments")
    }
    if (!hasPlaceholders) {
        require(uri.rawQuery == null) {
            tr("歌词源地址不能包含查询参数（如需自定义查询参数请使用 {title}/{artist} 模板）", "Lyric source base URL cannot contain query parameters (use {title}/{artist} template for custom queries)")
        }
    }
    require(uri.scheme.equals("https", true) || isPrivateHost(uri.host)) {
        tr("公网歌词源必须使用 HTTPS 地址", "Public lyric sources require HTTPS")
    }
    return uri.toASCIIString().trimEnd('/')
}

private fun encoded(value: String): String = URLEncoder.encode(value, Charsets.UTF_8)
private fun norm(value: String): String = value.lowercase().filter(Char::isLetterOrDigit)

private val bracketNoise = Regex("""(?i)\s*[\[(（【][^\]\)）】]*(?:unknown|album|live|remaster|remix|feat\.?|ft\.?|explicit|deluxe|version|ver\.?|edit|mix|acoustic|demo|ost|bonus|tv\s*size|inst\.?|instrumental)[^\]\)）】]*[\])）】]""")
private val dashNoise = Regex("""(?i)\s*[-–—]\s*(?:remaster(?:ed)?|live|remix|radio\s*edit|acoustic|demo|instrumental|ver\.?|version|deluxe).*$""")
private val fileExtNoise = Regex("""(?i)\.(?:flac|mp3|m4a|wav|ogg|opus|aac|alac|wma|ape)$""")

internal fun cleanLyricQuery(raw: String): String {
    var s = raw.trim()
    s = fileExtNoise.replace(s, "")
    s = bracketNoise.replace(s, "")
    s = dashNoise.replace(s, "")
    return s.replace(Regex("""\s+"""), " ").trim().ifEmpty { raw.trim() }
}

private fun tokenSet(raw: String): Set<String> =
    raw.lowercase().split(Regex("""[\p{P}\p{Z}\s/&,]+""")).filter { it.isNotBlank() }.toSet()

internal fun scoreLyricCandidate(
    candTitle: String,
    candArtist: String,
    candSeconds: Double,
    targetTitle: String,
    targetArtist: String,
    targetSeconds: Double,
): Int {
    val nCandTitle = norm(cleanLyricQuery(candTitle))
    val nTargetTitle = norm(cleanLyricQuery(targetTitle))
    if (nCandTitle.isEmpty() || nTargetTitle.isEmpty()) return -100

    val titleScore = when {
        nCandTitle == nTargetTitle -> 50
        nCandTitle.contains(nTargetTitle) || nTargetTitle.contains(nCandTitle) -> 34
        else -> {
            val ct = tokenSet(cleanLyricQuery(candTitle))
            val tt = tokenSet(cleanLyricQuery(targetTitle))
            val overlap = ct.intersect(tt).size
            if (tt.isNotEmpty() && overlap > 0) (30 * overlap / tt.size) else -25
        }
    }

    val nCandArtist = norm(cleanLyricQuery(candArtist))
    val nTargetArtist = norm(cleanLyricQuery(targetArtist))
    val artistScore = when {
        nTargetArtist.isEmpty() -> 15
        nCandArtist == nTargetArtist -> 35
        nCandArtist.contains(nTargetArtist) || nTargetArtist.contains(nCandArtist) -> 28
        else -> {
            val ca = tokenSet(cleanLyricQuery(candArtist))
            val ta = tokenSet(cleanLyricQuery(targetArtist))
            val overlap = ca.intersect(ta).size
            if (ta.isNotEmpty() && overlap > 0) 24 else -18
        }
    }

    val durationScore = if (candSeconds > 0 && targetSeconds > 0) {
        val diff = abs(candSeconds - targetSeconds)
        when {
            diff <= 3.0 -> 25
            diff <= 5.0 -> 20
            diff <= 10.0 -> 10
            diff <= 15.0 -> 0
            diff <= 25.0 -> -15
            else -> -35
        }
    } else 0

    return titleScore + artistScore + durationScore
}

internal data class LyricsLookup(
    val title: String,
    val artist: String,
    val seconds: Double,
    val local: Boolean,
    val album: String = "",
) {
    private fun normalized(value: String) = if (local) value.lowercase().replace(separators, "")
    else value.lowercase().filter(Char::isLetterOrDigit)

    fun toQuery(): LyricQuery = LyricQuery(
        title = title,
        artist = artist,
        album = album,
        durationMs = (seconds.coerceAtLeast(0.0) * 1000.0).toLong(),
    )

    fun uri(base: String): URI =
        URI("${base.trimEnd('/')}/api/get?track_name=${encoded(title)}&artist_name=${encoded(artist)}&duration=$seconds")

    fun select(json: String): List<Cue> {
        val result = lyricsJson.decodeFromString<LyricsRecord>(json)
        val duration = result.duration ?: return emptyList()
        if (result.instrumental || !duration.isFinite() || duration <= 0 || abs(duration - seconds) > 3 ||
            normalized(result.trackName.orEmpty()) != normalized(title) ||
            normalized(result.artistName.orEmpty()) != normalized(artist)
        ) return emptyList()

        fun String?.lyric() = this?.trim()?.takeUnless { it.isEmpty() || it == "null" }
        val synced = result.syncedLyrics.lyric()?.let(::parseLrc).orEmpty()
        return if (synced.any { it.at >= 0 && it.text.isNotBlank() }) synced
        else result.plainLyrics.lyric()?.let(::splitPlainLyricsCues).orEmpty()
    }

    companion object {
        fun from(track: Track, durationMs: Long, allowBlankArtist: Boolean = track.isPluginTrack): LyricsLookup? {
            if (!track.supportsLyricsMatching) return null
            if (durationMs <= 0 && !track.isPluginTrack) return null
            val cleanTitle = cleanLyricQuery(track.title)
            val cleanArtist = cleanLyricQuery(track.artist)
            val cleanAlbum = cleanLyricQuery(track.album)
            val lookup = LyricsLookup(
                title = cleanTitle,
                artist = cleanArtist,
                seconds = durationMs.coerceAtLeast(0L) / 1000.0,
                local = track.source.isEmpty(),
                album = cleanAlbum,
            )
            if (!allowBlankArtist && (lookup.artist.equals("unknown artist", ignoreCase = true) || lookup.artist == "未知歌手")) return null
            val requiredTags = if (allowBlankArtist && lookup.artist.isBlank()) listOf(lookup.title) else listOf(lookup.title, lookup.artist)
            return lookup.takeIf {
                requiredTags.all { tag ->
                    tag.length in 1..512 && !location.containsMatchIn(tag) && tag.none(Char::isISOControl) &&
                        it.normalized(tag).isNotBlank()
                }
            }
        }
    }
}

@Serializable
private data class LyricsRecord(
    val trackName: String? = null, val artistName: String? = null,
    val duration: Double? = null, val instrumental: Boolean = false,
    val syncedLyrics: String? = null, val plainLyrics: String? = null,
)

internal data class NeteaseSong(val id: Long, val name: String, val artist: String, val seconds: Double)

internal fun parseNeteaseSearch(json: String): List<NeteaseSong> {
    val root = runCatching { lyricsJson.parseToJsonElement(json).jsonObject }.getOrNull() ?: return emptyList()
    val songs = root["result"]?.jsonObject?.get("songs")?.jsonArray ?: return emptyList()
    return songs.mapNotNull { element ->
        val song = runCatching { element.jsonObject }.getOrNull() ?: return@mapNotNull null
        val id = song["id"]?.jsonPrimitive?.content?.toLongOrNull() ?: return@mapNotNull null
        val name = song["name"]?.jsonPrimitive?.content.orEmpty()
        val artists = song["artists"]?.jsonArray?.mapNotNull {
            runCatching { it.jsonObject["name"]?.jsonPrimitive?.content }.getOrNull()
        }.orEmpty()
        val durationMs = song["duration"]?.jsonPrimitive?.content?.toDoubleOrNull() ?: 0.0
        NeteaseSong(id, name, artists.joinToString(" / "), durationMs / 1000.0)
    }
}

internal fun parseNeteaseLyric(json: String): String? {
    val root = runCatching { lyricsJson.parseToJsonElement(json).jsonObject }.getOrNull() ?: return null
    return listOf("lrc", "klyric").firstNotNullOfOrNull { key ->
        root[key]?.jsonObject?.get("lyric")?.jsonPrimitive?.content?.takeIf { it.isNotBlank() }
    }
}

private fun splitPlainLyricsCues(text: String): List<Cue> =
    text.lineSequence()
        .map { it.trim() }
        .filter { it.isNotEmpty() }
        .map { Cue(-1, it) }
        .toList()

internal fun parseLrcApiBody(body: String): List<Cue> =
    PlainTextLrcAdapter.parseResponse(body, LyricQuery(""))

private data class HttpFetchResult(val body: String? = null, val statusCode: Int = 0, val error: String? = null)

private fun resolveLyricClient(url: String, customClient: OkHttpClient?): OkHttpClient {
    if (customClient != null) return customClient
    val isPrivate = runCatching { HttpClients.isPrivateHost(URI(url).host.orEmpty()) }.getOrDefault(false)
    return if (isPrivate) HttpClients.unauthenticatedLanRadioClient else HttpClients.externalPublicClient(6L)
}

private fun httpGetDetailed(
    url: String,
    apiKeyHeader: String = "",
    apiKeyValue: String? = null,
    client: OkHttpClient? = null,
): HttpFetchResult {
    return try {
        val allowLan = runCatching { HttpClients.isPrivateHost(URI(url).host.orEmpty()) }.getOrDefault(false)
        val safeUrl = ExternalTemplateExpander.validateSourceEndpointUrl(url, allowPrivateLan = allowLan)
        val reqBuilder = Request.Builder()
            .url(safeUrl)
            .header("User-Agent", "AuroraMusic-Windows")
            .get()
        val cleanHeader = apiKeyHeader.trim()
        val cleanKey = apiKeyValue?.trim().orEmpty()
        if (cleanHeader.isNotEmpty() && cleanKey.isNotEmpty() &&
            cleanHeader.none { it == '\r' || it == '\n' } &&
            cleanKey.none { it == '\r' || it == '\n' }
        ) {
            reqBuilder.header(cleanHeader, cleanKey)
        }
        val activeClient = resolveLyricClient(safeUrl, client)
        activeClient.newCall(reqBuilder.build()).execute().use { response ->
            val code = response.code
            if (code !in 200..299) {
                HttpFetchResult(statusCode = code, error = "HTTP $code")
            } else {
                val bytes = HttpClients.readBoundedBytes(response, 2 * 1024 * 1024)
                HttpFetchResult(body = bytes.toString(Charsets.UTF_8), statusCode = code)
            }
        }
    } catch (_: SocketTimeoutException) {
        HttpFetchResult(error = tr("请求超时", "Request timed out"))
    } catch (e: Exception) {
        HttpFetchResult(error = DiagLogger.redact(e.localizedMessage ?: e.javaClass.simpleName))
    }
}

private fun fetchWithAdapter(
    source: LyricSource,
    lookup: LyricsLookup,
    apiKey: String?,
    client: OkHttpClient?,
): List<Cue> {
    val adapter = LyricProviderAdapterRegistry.adapterFor(source.type)
    val query = lookup.toQuery()
    val urls = adapter.buildRequestUrls(source, query)
    for (url in urls) {
        val res = httpGetDetailed(
            url = url,
            apiKeyHeader = source.apiKeyHeader,
            apiKeyValue = apiKey,
            client = client,
        )
        if (res.error != null) {
            if (res.statusCode == 404) {
                DiagLogger.diag("OnlineLyrics.httpGet", "GET not found HTTP 404")
            } else {
                DiagLogger.warn("OnlineLyrics.httpGet", "GET failed HTTP ${res.statusCode}")
            }
            continue
        }
        val body = res.body.orEmpty()
        if (body.isBlank()) continue
        val cues = adapter.parseResponse(body, query)
        if (cues.isNotEmpty()) return cues
    }
    return emptyList()
}

internal suspend fun onlineLyrics(
    track: Track,
    durationMs: Long,
    sources: List<LyricSource>,
    apiKeyProvider: (String) -> String? = { null },
    client: OkHttpClient? = null,
): List<Cue> {
    val enabled = sources.filter { it.enabled }
    if (enabled.isEmpty()) return emptyList()
    val lookup = LyricsLookup.from(track, durationMs) ?: return emptyList()
    for (source in enabled) {
        val lines = try {
            val apiKey = if (source.apiKeyHeader.isNotBlank()) apiKeyProvider(source.id) else null
            val result = withTimeoutOrNull(6500) {
                runInterruptible(Dispatchers.IO) { fetchWithAdapter(source, lookup, apiKey, client) }
            }
            if (result == null) {
                DiagLogger.warn("OnlineLyrics", "Source timeout: ${source.name} track=${track.title}")
                emptyList()
            } else {
                result
            }
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (e: Exception) {
            DiagLogger.warn("OnlineLyrics", "Source failed: ${source.name} err=${DiagLogger.redact(e.message.orEmpty())}")
            emptyList()
        }
        if (lines.isNotEmpty()) return lines
    }
    return emptyList()
}

/** Connectivity test for one user-configured [LyricSource] using its [LyricProviderAdapter]. */
internal suspend fun testLyricSource(
    source: LyricSource,
    apiKey: String? = null,
    client: OkHttpClient? = null,
): String {
    val cleanUrl = runCatching { normalizeLyricSourceUrl(source.url) }.getOrElse { e ->
        DiagLogger.warn("OnlineLyrics.test", "Invalid source URL")
        return tr("连接失败：", "Connection failed: ") + DiagLogger.redact(e.message ?: "URL 格式无效")
    }
    val safeSource = source.copy(url = cleanUrl)
    val sample = LyricsLookup("Bohemian Rhapsody", "Queen", 355.0, false, album = "A Night at the Opera")
    val adapter = LyricProviderAdapterRegistry.adapterFor(safeSource.type)
    return try {
        val probeUrls = adapter.buildRequestUrls(safeSource, sample.toQuery())
        val firstUrl = probeUrls.firstOrNull()
            ?: return tr("连接失败：无法构建请求地址", "Connection failed: could not build request URL")
        val probe = withTimeoutOrNull(8000) {
            runInterruptible(Dispatchers.IO) {
                httpGetDetailed(
                    url = firstUrl,
                    apiKeyHeader = safeSource.apiKeyHeader,
                    apiKeyValue = apiKey,
                    client = client,
                )
            }
        }
        if (probe == null) {
            DiagLogger.warn("OnlineLyrics.test", "Timeout testing ${safeSource.name}")
            return tr("连接失败：请求超时", "Connection failed: request timed out")
        }
        if (probe.error != null) {
            DiagLogger.warn("OnlineLyrics.test", "HTTP/network error testing ${safeSource.name}: ${probe.error}")
            return tr("连接失败：", "Connection failed: ") + probe.error
        }
        val lines = withTimeoutOrNull(8000) {
            runInterruptible(Dispatchers.IO) { fetchWithAdapter(safeSource, sample, apiKey, client) }
        }.orEmpty()
        if (lines.isEmpty()) tr("连接成功，但返回格式无法解析或样本无歌词", "Connected, but response could not be parsed or returned no lyrics")
        else tf("连接成功，样本返回 %d 行歌词", "Connected; sample returned %d lines", lines.size)
    } catch (cancel: CancellationException) {
        throw cancel
    } catch (e: Exception) {
        DiagLogger.error("OnlineLyrics.test", "Unexpected error testing ${safeSource.name}", e)
        tr("连接失败：", "Connection failed: ") + DiagLogger.redact(e.localizedMessage ?: e.javaClass.simpleName)
    }
}

/**
 * Effective online-lyrics preference with strict precedence:
 * per-track manual binding (songOnlineLyrics) > legacy onlineLyricTrackKeys > global onlineLyrics toggle.
 */
internal fun Session.prefersOnlineLyrics(trackKey: String): Boolean {
    if (trackKey.isBlank()) return false
    songOnlineLyrics[trackKey]?.let { return it }
    if (trackKey in onlineLyricTrackKeys) return true
    return onlineLyrics
}

internal val Track.supportsLyricsMatching: Boolean
    get() = id.isNotBlank() && (streamUrl.isEmpty() || isPluginTrack)

internal fun Session.withTrackLyrics(track: Track, enabled: Boolean): Session {
    require(track.supportsLyricsMatching)
    val updatedMap = songOnlineLyrics + (track.key to enabled)
    val updatedSet = if (enabled) onlineLyricTrackKeys + track.key else onlineLyricTrackKeys - track.key
    return copy(songOnlineLyrics = updatedMap, onlineLyricTrackKeys = updatedSet)
}

internal data class LyricResult(val cues: List<Cue>, val online: Boolean)

/**
 * Resolves track lyrics with server/local lyrics taking priority by default:
 * - When [preferOnline] is true (user explicitly requested online-first): tries [online] first,
 *   then falls back to [original].
 * - When [preferOnline] is false: tries [original] (server/local) FIRST; only if missing AND
 *   [fallbackToOnlineWhenMissing] is true (user configured external sources) falls back to [online].
 */
internal suspend fun resolveTrackLyrics(
    preferOnline: Boolean,
    online: suspend () -> List<Cue>,
    fallbackToOnlineWhenMissing: Boolean = false,
    original: () -> List<Cue>,
): LyricResult {
    if (preferOnline) {
        val found = try {
            online()
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            DiagLogger.warn("OnlineLyrics.resolve", "Online lyrics lookup failed: ${e.javaClass.simpleName}")
            emptyList()
        }
        if (found.isNotEmpty()) return LyricResult(found, true)
        val local = try {
            original()
        } catch (e: Exception) {
            DiagLogger.warn("OnlineLyrics.resolve", "Original lyrics fallback failed: ${e.javaClass.simpleName}")
            emptyList()
        }
        return LyricResult(local, false)
    }

    val nativeCues = try {
        original()
    } catch (e: Exception) {
        DiagLogger.warn("OnlineLyrics.resolve", "Original lyrics read failed: ${e.javaClass.simpleName}")
        emptyList()
    }
    if (nativeCues.isNotEmpty() || !fallbackToOnlineWhenMissing) {
        return LyricResult(nativeCues, false)
    }
    val fallbackCues = try {
        online()
    } catch (e: CancellationException) {
        throw e
    } catch (e: Exception) {
        DiagLogger.warn("OnlineLyrics.resolve", "External lyric fallback failed: ${e.javaClass.simpleName}")
        emptyList()
    }
    return if (fallbackCues.isNotEmpty()) LyricResult(fallbackCues, true) else LyricResult(emptyList(), false)
}
