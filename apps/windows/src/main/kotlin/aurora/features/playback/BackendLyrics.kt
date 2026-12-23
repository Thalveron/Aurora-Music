package aurora.features.playback

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import java.io.BufferedReader
import java.io.File
import java.io.FileDescriptor
import java.io.FileOutputStream
import java.io.InputStreamReader
import java.io.PrintStream
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.util.HexFormat
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*

internal fun BackendContext.handleLyricsCommand(cmd: String?, command: JsonObject): Boolean {
    when (cmd) {
        "testLyricSource" -> {
            val req = number(command, "req") ?: 0
            val source = runCatching {
                LyricSource(
                    id = text(command, "id").orEmpty(),
                    name = text(command, "name").orEmpty(),
                    url = text(command, "url").orEmpty(),
                    type = LyricSourceType.valueOf(text(command, "type") ?: "LRCLIB"),
                    enabled = true,
                    builtIn = false,
                )
            }.getOrNull()
            Thread({
                val message = if (source == null) "歌词源参数无效"
                else kotlinx.coroutines.runBlocking { testLyricSource(source) }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("message", message)
                }.toString())
            }, "aurora-test-lyric-source").apply { isDaemon = true; start() }
        }
        "lyricSourcesSet" -> {
            val req = number(command, "req") ?: 0
            val array = try {
                command["sources"]?.jsonArray ?: buildJsonArray { }
            } catch (e: Exception) {
                DiagLogger.warn("BackendLyrics.lyricSourcesSet", "Invalid sources payload: ${e.message}")
                buildJsonArray { }
            }
            val sources = array.mapNotNull { element ->
                try {
                    val obj = element.jsonObject
                    val id = obj["id"]?.jsonPrimitive?.content.orEmpty().trim()
                    val rawUrl = obj["url"]?.jsonPrimitive?.content.orEmpty().trim()
                    if (id.isBlank() || rawUrl.isBlank()) return@mapNotNull null
                    val normalizedUrl = normalizeLyricSourceUrl(rawUrl)
                    LyricSource(
                        id = id,
                        name = obj["name"]?.jsonPrimitive?.content.orEmpty().trim(),
                        url = normalizedUrl,
                        type = LyricSourceType.valueOf(obj["type"]?.jsonPrimitive?.content ?: "LRCLIB"),
                        enabled = obj["enabled"]?.jsonPrimitive?.booleanOrNull ?: true,
                        builtIn = obj["builtIn"]?.jsonPrimitive?.booleanOrNull ?: false,
                    )
                } catch (e: Exception) {
                    DiagLogger.warn("BackendLyrics.lyricSourcesSet", "Rejected invalid lyric source: ${e.message}")
                    null
                }
            }
            desk.updateSession { it.copy(lyricSources = sources) }
            send(settingsStateJson(req, desk.session))
        }
        "trackOnlineLyrics" -> {
            val key = text(command, "key")
            val current = requireNotNull(desk.track?.takeIf { it.key == key })
            val enabled = requireNotNull(command["enabled"]?.jsonPrimitive?.booleanOrNull)
            desk.update(desk.session.withTrackLyrics(current, enabled))
            send(buildJsonObject {
                put("type", "trackOnlineLyrics")
                put("req", number(command, "req") ?: 0)
                put("enabled", enabled)
            }.toString())
        }
        "lyrics" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            val mode = text(command, "mode")?.lowercase().orEmpty()
            val track = desk.track?.takeIf { it.key == key } ?: findTrack(key)
            val preferred = when (mode) {
                "server" -> false
                "online" -> true
                else -> desk.session.prefersOnlineLyrics(key)
            }
            val sources = if (preferred) desk.session.effectiveLyricSources() else emptyList()
            val server = track?.let { desk.apiFor(it) as? Subsonic }
            val duration = track?.durationMs?.takeIf { it > 0 } ?: if (desk.track?.key == key) desk.length else 0L
            val jobKey = Triple("$key\u0000$mode", preferred, sources)
            val job = lyricJobs.computeIfAbsent(jobKey) {
                lyricsScope.async {
                    if (track == null) return@async LyricResult(emptyList(), false)
                    togetherRemote.fetchGuestLyricsIfMatching(track.key)?.let { guestCues ->
                        return@async LyricResult(guestCues, guestCues.isNotEmpty())
                    }
                    if (track.source.startsWith("plugin:")) {
                        val effectiveSources = desk.session.effectiveLyricSources()
                        if (mode == "online") {
                            val onlineCues = resolvePluginOnlineLyrics(track, duration, effectiveSources)
                            return@async LyricResult(onlineCues, onlineCues.isNotEmpty())
                        }
                        val cached = plugins.findCachedTrack(track.key)
                        val pluginCues = if (cached != null) {
                            val res = withTimeoutOrNull(12000L) { plugins.getLyric(cached) }
                            val raw = res?.rawLrc.orEmpty()
                            if (raw.isNotBlank()) parseLrc(raw) else emptyList()
                        } else {
                            emptyList()
                        }
                        if (pluginCues.isNotEmpty()) {
                            return@async LyricResult(pluginCues, true)
                        }
                        // Fallback to configured online lyric sources (both global online lyrics & per-track online lyrics)
                        if (mode != "server" || preferred) {
                            val onlineFallback = resolvePluginOnlineLyrics(track, duration, effectiveSources)
                            return@async LyricResult(onlineFallback, onlineFallback.isNotEmpty())
                        }
                        return@async LyricResult(emptyList(), false)
                    }
                    if (track.streamUrl.isNotEmpty()) return@async LyricResult(emptyList(), false)
                    if (mode == "online") {
                        val found = withTimeoutOrNull(20000L) { onlineLyrics(track, duration, sources) }.orEmpty()
                        return@async LyricResult(found, found.isNotEmpty())
                    }
                    resolveTrackLyrics(preferred, {
                        withTimeoutOrNull(20000L) { onlineLyrics(track, duration, sources) }.orEmpty()
                    }) {
                        when {
                            track.source.isEmpty() -> localExtras(track).first
                            server == null -> emptyList()
                            else -> runCatching { server.lyrics(track) }.getOrDefault(emptyList())
                                .ifEmpty { server.inlineLyrics(track, desk.file.artworkCache) }
                        }
                    }
                }
            }
            lyricsScope.launch {
                val result = try { job.await() } finally { lyricJobs.remove(jobKey, job) }
                send(buildJsonObject {
                    put("type", "lyrics")
                    put("req", req)
                    put("key", key)
                    put("online", result.online)
                    put("cues", buildJsonArray {
                        result.cues.take(2000).forEach { cue ->
                            add(buildJsonObject {
                                put("at", cue.at)
                                put("text", cue.text)
                                if (cue.words.isNotEmpty()) {
                                    put("words", buildJsonArray {
                                        cue.words.forEach { word ->
                                            add(buildJsonObject {
                                                put("at", word.at)
                                                put("text", word.text)
                                            })
                                        }
                                    })
                                }
                            })
                        }
                    })
                }.toString())
            }
        }
        else -> return false
    }
    return true
}


/**
 * Matches online lyrics for a plugin track. Tries exact track metadata first; if that yields no
 * result (common on video platforms where artist is the uploader and title contains tags like
 * " - 官方MV版" or "【Hi-Res】"), cleans the title and retries without uploader/bvid noise.
 */
private suspend fun resolvePluginOnlineLyrics(
    track: Track,
    durationMs: Long,
    sources: List<LyricSource>,
): List<Cue> {
    if (sources.isEmpty()) return emptyList()
    val direct = withTimeoutOrNull(14000L) {
        onlineLyrics(track, durationMs, sources)
    }.orEmpty()
    if (direct.isNotEmpty()) return direct

    val cleanedTitle = cleanPluginTrackTitleForLyrics(track.title)
    if (cleanedTitle.isBlank()) return emptyList()
    val cleanedTrack = track.copy(
        title = cleanedTitle,
        artist = "",
        album = "",
    )
    return withTimeoutOrNull(14000L) {
        onlineLyrics(cleanedTrack, durationMs, sources)
    }.orEmpty()
}

private fun cleanPluginTrackTitleForLyrics(raw: String): String {
    val trimmed = raw.trim()
    if (trimmed.isEmpty()) return ""
    val bookMatch = Regex("""《([^》]{1,60})》""").find(trimmed)
    if (bookMatch != null) {
        return bookMatch.groupValues[1].trim()
    }
    var s = trimmed
        .replace(Regex("""【[^】]*】"""), " ")
        .replace(Regex("""\[[^\]]*]"""), " ")
        .replace(Regex("""\([^)]*(?:mv|live|ver|version|official|hq|sq|hi-res|官方|现场|无损|纯享|完整|歌词|音质)[^)]*\)""", RegexOption.IGNORE_CASE), " ")
        .replace(Regex("""（[^）]*(?:mv|live|ver|version|official|hq|sq|hi-res|官方|现场|无损|纯享|完整|歌词|音质)[^）]*）""", RegexOption.IGNORE_CASE), " ")
        .replace(Regex("""\s*[-–—|｜/]\s*(?:官方\s*mv.*|mv.*|live.*|现场.*|无损.*|纯享.*|完整版.*|高音质.*|歌词版.*)$""", RegexOption.IGNORE_CASE), "")
        .replace(Regex("""\s{2,}"""), " ")
        .trim()
    if (s.length > 60) s = s.take(60).trim()
    return s
}
