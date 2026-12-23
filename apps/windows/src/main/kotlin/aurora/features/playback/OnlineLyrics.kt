package aurora.features.playback

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import java.io.IOException
import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.time.Duration
import kotlin.math.abs
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*

private val lyricsHttp get() = sharedHttpNoRedirect
private val lyricsJson = Json { ignoreUnknownKeys = true }
private val separators = Regex("""[\p{P}\p{Z}\s]""")
private val location = Regex("""(?i)(://|^file:|^[a-z]:[/\\]|^[/\\]|^\.\.?[/\\]|^~[/\\])""")

@Serializable
enum class LyricSourceType {
    NETEASE, LRCLIB, LRCAPI;
}

internal fun LyricSourceType.text() = when (this) {
    LyricSourceType.NETEASE -> tr("网易云音乐", "NetEase Cloud Music")
    LyricSourceType.LRCLIB -> "LRCLIB"
    LyricSourceType.LRCAPI -> "LrcAPI"
}

@Serializable
data class LyricSource(
    val id: String,
    val name: String,
    val url: String,
    val type: LyricSourceType,
    val enabled: Boolean = true,
    /** Built-in sources can be toggled, reordered and tested but never deleted or renamed. */
    val builtIn: Boolean = false,
)

internal val defaultLyricSources: List<LyricSource> = listOf(
    LyricSource("builtin-netease", "网易云音乐", "https://music.163.com", LyricSourceType.NETEASE, true, true),
    LyricSource("builtin-lrclib", "LRCLIB", "https://lrclib.net", LyricSourceType.LRCLIB, true, true),
    LyricSource("builtin-lrcapi", "LrcAPI", "https://api.lrc.cx", LyricSourceType.LRCAPI, true, true),
)

internal fun Session.effectiveLyricSources(): List<LyricSource> {
    if (lyricSources.isNotEmpty()) return lyricSources
    val migrated = lyricServices
        .mapNotNull { runCatching { normalizeLyricSourceUrl(it) }.getOrNull() }
        .filterNot { url -> defaultLyricSources.any { it.url.equals(url, ignoreCase = true) } }
        .distinct()
        .mapIndexed { index, url ->
            LyricSource("legacy-$index", tf("旧歌词源 %d", "Legacy lyric source %d", index + 1), url, LyricSourceType.LRCLIB, true, false)
        }
    return defaultLyricSources + migrated
}

internal fun List<LyricSource>.enabledLyricSources(): List<LyricSource> = filter { it.enabled }

internal fun List<LyricSource>.moveLyricSource(id: String, delta: Int): List<LyricSource> {
    val from = indexOfFirst { it.id == id }
    if (from < 0) return this
    val to = (from + delta).coerceIn(0, lastIndex)
    if (to == from) return this
    return toMutableList().apply { add(to, removeAt(from)) }
}

internal fun normalizeLyricSourceUrl(raw: String): String {
    val uri = URI(raw.trim().trimEnd('/'))
    require(uri.scheme == "http" || uri.scheme == "https") { tr("歌词源必须是 http/https 地址", "Lyric source must be an http/https address") }
    require(!uri.host.isNullOrBlank() && uri.userInfo == null && uri.query == null && uri.fragment == null) {
        tr("歌词源地址不能包含账号、查询参数或片段", "Lyric source address cannot contain credentials, query parameters or fragments")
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

internal data class LyricsLookup(val title: String, val artist: String, val seconds: Double, val local: Boolean) {
    private fun normalized(value: String) = if (local) value.lowercase().replace(separators, "")
    else value.lowercase().filter(Char::isLetterOrDigit)

    fun uri(base: String = "https://lrclib.net"): URI =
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
            val lookup = LyricsLookup(cleanTitle, cleanArtist, durationMs.coerceAtLeast(0L) / 1000.0, track.source.isEmpty())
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
/** Pure parser used by the NetEase adapter and tests. */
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

internal fun parseLrcApiBody(body: String): List<Cue> {
    val text = body.trim()
    if (text.isEmpty() || text.startsWith("<") || text.startsWith("{") || text.startsWith("[{")) return emptyList()
    val cues = parseLrc(text)
    return cues.filter { it.text.isNotBlank() }.ifEmpty {
        text.lines().map { it.trim() }.filter { it.isNotEmpty() && !it.startsWith("[") }
            .map { Cue(-1, it) }
    }
}

private data class HttpFetchResult(val body: String? = null, val statusCode: Int = 0, val error: String? = null)

private fun httpGetDetailed(url: String, headers: Map<String, String> = emptyMap()): HttpFetchResult {
    return try {
        val uri = publicContent(URI(url))
        require(uri.scheme.equals("https", ignoreCase = true) || isPrivateHost(uri.host.orEmpty())) {
            tr("公网歌词源必须使用 HTTPS 地址", "Public lyric sources require HTTPS")
        }
        val request = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(6))
            .header("User-Agent", "AuroraMusic-Windows")
            .apply { headers.forEach { (k, v) -> header(k, v) } }
            .GET().build()
        val response = lyricsHttp.send(request, limitedBytes(2 * 1024 * 1024))
        val bytes = response.body()
        val code = response.statusCode()
        if (code !in 200..299) {
            HttpFetchResult(statusCode = code, error = "HTTP $code")
        } else {
            HttpFetchResult(body = bytes.toString(Charsets.UTF_8), statusCode = code)
        }
    } catch (e: java.net.http.HttpTimeoutException) {
        HttpFetchResult(error = "请求超时")
    } catch (e: Exception) {
        HttpFetchResult(error = e.localizedMessage ?: e.javaClass.simpleName)
    }
}

private fun httpGet(url: String, headers: Map<String, String> = emptyMap()): String? {
    val res = httpGetDetailed(url, headers)
    if (res.error != null) {
        if (res.statusCode == 404) {
            DiagLogger.diag("OnlineLyrics.httpGet", "GET not found HTTP 404")
        } else {
            DiagLogger.warn("OnlineLyrics.httpGet", "GET failed HTTP ${res.statusCode}")
        }
    }
    return res.body
}

private fun fetchLrclib(source: LyricSource, lookup: LyricsLookup): List<Cue> {
    val exact = httpGet(lookup.uri(source.url).toASCIIString())?.let(lookup::select).orEmpty()
    if (exact.isNotEmpty()) return exact

    val base = source.url.trimEnd('/')
    val searchBody = httpGet(
        "$base/api/search?track_name=${encoded(lookup.title)}&artist_name=${encoded(lookup.artist)}"
    ) ?: return emptyList()
    val records = runCatching { lyricsJson.decodeFromString<List<LyricsRecord>>(searchBody) }.getOrDefault(emptyList())
    val best = records
        .filter { !it.instrumental && (!it.syncedLyrics.isNullOrBlank() || !it.plainLyrics.isNullOrBlank()) }
        .map { rec ->
            val score = scoreLyricCandidate(
                rec.trackName.orEmpty(), rec.artistName.orEmpty(), rec.duration ?: 0.0,
                lookup.title, lookup.artist, lookup.seconds,
            ) + if (!rec.syncedLyrics.isNullOrBlank()) 8 else 0
            rec to score
        }
        .filter { it.second >= 68 }
        .maxByOrNull { it.second }
        ?.first ?: return emptyList()

    val synced = best.syncedLyrics?.trim()?.takeUnless { it.isEmpty() || it == "null" }?.let(::parseLrc).orEmpty()
    if (synced.any { it.at >= 0 && it.text.isNotBlank() }) return synced
    return best.plainLyrics?.trim()?.takeUnless { it.isEmpty() || it == "null" }?.let(::splitPlainLyricsCues).orEmpty()
}

private fun fetchNetease(source: LyricSource, lookup: LyricsLookup): List<Cue> {
    val base = source.url.trimEnd('/')
    val headers = mapOf("Referer" to "https://music.163.com/")
    val combinedQuery = "${lookup.title} ${lookup.artist}".trim()
    val search = httpGet(
        "$base/api/search/get/web?csrf_token=&s=${encoded(combinedQuery)}&type=1&offset=0&total=true&limit=12",
        headers,
    ) ?: return emptyList()
    var songs = parseNeteaseSearch(search)
    if (songs.isEmpty() && combinedQuery != lookup.title) {
        val fallbackSearch = httpGet(
            "$base/api/search/get/web?csrf_token=&s=${encoded(lookup.title)}&type=1&offset=0&total=true&limit=12",
            headers,
        )
        if (fallbackSearch != null) songs = parseNeteaseSearch(fallbackSearch)
    }
    val ranked = songs.map { song ->
        song to scoreLyricCandidate(song.name, song.artist, song.seconds, lookup.title, lookup.artist, lookup.seconds)
    }.filter { it.second >= 65 }.sortedByDescending { it.second }

    for ((candidate, _) in ranked.take(3)) {
        val body = httpGet("$base/api/song/lyric?id=${candidate.id}&lv=1&kv=1&tv=-1", headers) ?: continue
        val lrc = parseNeteaseLyric(body) ?: continue
        val cues = parseLrc(lrc).filter { it.text.isNotBlank() }
        if (cues.isNotEmpty()) return cues
    }
    return emptyList()
}

private fun fetchLrcApi(source: LyricSource, lookup: LyricsLookup): List<Cue> {
    val base = source.url.trimEnd('/')
    val endpoint = if (base.endsWith("/lyrics")) base else "$base/lyrics"
    val body = httpGet("$endpoint?title=${encoded(lookup.title)}&artist=${encoded(lookup.artist)}") ?: return emptyList()
    return parseLrcApiBody(body)
}

private fun fetch(source: LyricSource, lookup: LyricsLookup): List<Cue> = when (source.type) {
    LyricSourceType.LRCLIB -> fetchLrclib(source, lookup)
    LyricSourceType.NETEASE -> fetchNetease(source, lookup)
    LyricSourceType.LRCAPI -> fetchLrcApi(source, lookup)
}

internal suspend fun onlineLyrics(track: Track, durationMs: Long, sources: List<LyricSource>): List<Cue> {
    val lookup = LyricsLookup.from(track, durationMs) ?: return emptyList()
    val enabled = sources.filter { it.enabled }
    for (source in enabled) {
        val lines = try {
            val result = withTimeoutOrNull(6500) {
                runInterruptible(Dispatchers.IO) { fetch(source, lookup) }
            }
            if (result == null) {
                DiagLogger.warn("OnlineLyrics", "Source timeout: ${source.name} (${source.url}) track=${track.title}")
                emptyList()
            } else {
                result
            }
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (e: Exception) {
            DiagLogger.warn("OnlineLyrics", "Source failed: ${source.name} (${source.url}) err=${e.message}")
            emptyList()
        }
        if (lines.isNotEmpty()) return lines
    }
    return emptyList()
}

/** A real request against the configured source; used by the per-source test button. */
internal suspend fun testLyricSource(source: LyricSource): String {
    val cleanUrl = runCatching { normalizeLyricSourceUrl(source.url) }.getOrElse { e ->
        DiagLogger.warn("OnlineLyrics.test", "Invalid source URL")
        return tr("连接失败：", "Connection failed: ") + (e.message ?: "URL 格式无效")
    }
    val safeSource = source.copy(url = cleanUrl)
    val sample = when (safeSource.type) {
        LyricSourceType.LRCLIB -> LyricsLookup("Bohemian Rhapsody", "Queen", 355.0, false)
        LyricSourceType.NETEASE -> LyricsLookup("海阔天空", "Beyond", 326.0, true)
        LyricSourceType.LRCAPI -> LyricsLookup("海阔天空", "Beyond", 326.0, true)
    }
    return try {
        val probeUrl = when (safeSource.type) {
            LyricSourceType.LRCLIB -> sample.uri(safeSource.url).toASCIIString()
            LyricSourceType.NETEASE -> "${safeSource.url}/api/search/get/web?csrf_token=&s=${encoded("${sample.title} ${sample.artist}")}&type=1&offset=0&total=true&limit=3"
            LyricSourceType.LRCAPI -> {
                val ep = if (safeSource.url.endsWith("/lyrics")) safeSource.url else "${safeSource.url}/lyrics"
                "$ep?title=${encoded(sample.title)}&artist=${encoded(sample.artist)}"
            }
        }
        val probeHeaders = if (safeSource.type == LyricSourceType.NETEASE) mapOf("Referer" to "https://music.163.com/") else emptyMap()
        val probe = withTimeoutOrNull(8000) {
            runInterruptible(Dispatchers.IO) { httpGetDetailed(probeUrl, probeHeaders) }
        }
        if (probe == null) {
            DiagLogger.warn("OnlineLyrics.test", "Timeout testing ${safeSource.name} ($cleanUrl)")
            return tr("连接失败：请求超时", "Connection failed: request timed out")
        }
        if (probe.error != null) {
            DiagLogger.warn("OnlineLyrics.test", "HTTP/network error testing ${safeSource.name} ($cleanUrl): ${probe.error}")
            return tr("连接失败：", "Connection failed: ") + probe.error
        }
        val lines = withTimeoutOrNull(8000) {
            runInterruptible(Dispatchers.IO) { fetch(safeSource, sample) }
        }.orEmpty()
        if (lines.isEmpty()) tr("连接成功，但返回格式无法解析或样本无歌词", "Connected, but response could not be parsed or returned no lyrics")
        else tf("连接成功，样本返回 %d 行歌词", "Connected; sample returned %d lines", lines.size)
    } catch (cancel: CancellationException) {
        throw cancel
    } catch (e: Exception) {
        DiagLogger.error("OnlineLyrics.test", "Unexpected error testing ${safeSource.name} ($cleanUrl)", e)
        tr("连接失败：", "Connection failed: ") + (e.localizedMessage ?: e.javaClass.simpleName)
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

internal suspend fun resolveTrackLyrics(
    preferOnline: Boolean, online: suspend () -> List<Cue>, original: () -> List<Cue>
): LyricResult {
    if (preferOnline) {
        val found = try { online() } catch (e: CancellationException) { throw e } catch (_: Exception) { emptyList() }
        if (found.isNotEmpty()) return LyricResult(found, true)
    }
    return LyricResult(runCatching { original() }.getOrDefault(emptyList()), false)
}
