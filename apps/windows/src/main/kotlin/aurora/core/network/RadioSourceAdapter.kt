package aurora.core.network

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import java.security.MessageDigest
import java.util.HexFormat

@Serializable
enum class RadioSourceType {
    RADIO_BROWSER_API,
    JSON_LIST,
    M3U_PLAYLIST,
    PLS_PLAYLIST,
    CUSTOM_STATION,
}

@Serializable
data class RadioSource(
    val id: String,
    val name: String,
    val url: String,
    val type: RadioSourceType = RadioSourceType.RADIO_BROWSER_API,
    val enabled: Boolean = true,
    val priority: Int = 0,
    val stationCount: Int = 0,
    val lastSyncedAt: Long = 0L,
    val lastError: String = "",
)

/**
 * Multi-format adapter interface for user-imported internet radio directories and playlists
 * (Radio Browser JSON API, standard JSON lists, `.m3u`/`.m3u8`, `.pls`).
 *
 * Security invariants:
 * - Zero built-in third-party radio directory or station URLs.
 * - Every parsed external stream URL and logo URL must pass strict public HTTPS + anti-SSRF validation
 *   unless `allowPrivateLan = true` (explicitly reserved for a user's own LAN music server).
 */
interface RadioSourceAdapter {
    val formatId: String

    fun canParse(rawContent: String, hintName: String = ""): Boolean

    fun parseStations(
        rawContent: String,
        sourceId: String = "",
        allowPrivateLan: Boolean = false,
    ): List<RadioStation>
}

internal object RadioUrlSanitizer {
    fun sanitizeStreamUrl(rawUrl: String, allowPrivateLan: Boolean = false): String {
        val trimmed = rawUrl.trim()
        if (trimmed.isEmpty()) return ""
        return runCatching {
            HttpClients.validateRadioStreamUrl(trimmed, allowPrivateLan = allowPrivateLan).toString()
        }.getOrDefault("")
    }

    fun sanitizeArtworkUrl(rawUrl: String): String {
        val trimmed = rawUrl.trim()
        if (trimmed.isEmpty()) return ""
        return runCatching {
            HttpClients.validatePublicHttpsUrl(trimmed, resolveDns = false).toString()
        }.getOrDefault("")
    }

    fun inferCodecFromUrl(streamUrl: String): String {
        val path = streamUrl.substringBefore('?').substringBefore('#').lowercase()
        return when {
            path.endsWith(".m3u8") -> "HLS"
            path.endsWith(".flac") -> "FLAC"
            path.endsWith(".aac") || path.endsWith(".aacp") || path.endsWith(".m4a") -> "AAC"
            path.endsWith(".mp3") -> "MP3"
            path.endsWith(".opus") -> "OPUS"
            path.endsWith(".ogg") || path.endsWith(".oga") -> "OGG"
            else -> ""
        }
    }

    fun stableStationId(sourceId: String, streamUrl: String, name: String): String {
        val digest = MessageDigest.getInstance("SHA-256")
            .digest("${sourceId.trim()}|${streamUrl.trim().lowercase()}|${name.trim().lowercase()}".toByteArray(Charsets.UTF_8))
        return "st-" + HexFormat.of().formatHex(digest).take(16)
    }
}

/**
 * Compatible with Radio Browser JSON arrays and standard JSON radio station lists
 * (`[...]`, `{"stations":[...]}`, `{"channels":[...]}`, `{"data":[...]}`, `{"items":[...]}`).
 */
internal object RadioJsonAdapter : RadioSourceAdapter {
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    private val allowedCodecs = setOf("MP3", "AAC", "AAC+", "OGG", "OPUS", "FLAC", "M3U8", "HLS", "UNKNOWN")

    override val formatId: String = "json"

    override fun canParse(rawContent: String, hintName: String): Boolean {
        val trimmed = rawContent.trimStart('\uFEFF', ' ', '\t', '\r', '\n')
        return trimmed.startsWith("[") || trimmed.startsWith("{")
    }

    override fun parseStations(
        rawContent: String,
        sourceId: String,
        allowPrivateLan: Boolean,
    ): List<RadioStation> {
        val root = runCatching { json.parseToJsonElement(rawContent) }.getOrNull() ?: return emptyList()
        val array = when (root) {
            is JsonArray -> root
            is JsonObject -> {
                (root["stations"] as? JsonArray)
                    ?: (root["channels"] as? JsonArray)
                    ?: (root["data"] as? JsonArray)
                    ?: (root["items"] as? JsonArray)
                    ?: (root["list"] as? JsonArray)
                    ?: return emptyList()
            }
            else -> return emptyList()
        }
        val seenUrls = HashSet<String>()
        val seenIds = HashSet<String>()
        val out = ArrayList<RadioStation>()
        for (elem in array) {
            val obj = elem as? JsonObject ?: continue
            if (obj.firstText("lastcheckok") == "0") continue
            val name = obj.firstText("name", "title", "stationName", "channel").trim()
            val rawStream = obj.firstText("url_resolved", "streamUrl", "stream_url", "stream", "url")
            val safeStream = RadioUrlSanitizer.sanitizeStreamUrl(rawStream, allowPrivateLan = allowPrivateLan)
            if (name.isEmpty() || safeStream.isEmpty()) continue

            val codec = obj.firstText("codec", "format", "mime").trim().uppercase()
                .ifBlank { RadioUrlSanitizer.inferCodecFromUrl(safeStream) }
            if (codec.isNotEmpty() && codec !in allowedCodecs) continue

            val rawId = obj.firstText("stationuuid", "changeuuid", "id", "uuid").trim()
            val id = rawId.ifBlank { RadioUrlSanitizer.stableStationId(sourceId, safeStream, name) }
            if (!seenUrls.add(safeStream.lowercase()) || !seenIds.add(id)) continue

            val rawLogo = obj.firstText("favicon", "logo", "artworkUrl", "artwork", "icon", "image", "cover")
            val safeArt = RadioUrlSanitizer.sanitizeArtworkUrl(rawLogo)
            val rawTags = obj.firstText("tags", "group", "groupTitle", "genre", "category")
            val cleanTags = rawTags.split(',').map { it.trim() }.filter { it.isNotEmpty() }.take(3).joinToString(" · ")
            val homepage = RadioUrlSanitizer.sanitizeArtworkUrl(obj.firstText("homepage", "homePageUrl"))
            val country = obj.firstText("country", "countrycode", "region").trim()
            val language = obj.firstText("language").trim()
            val bitrate = (obj["bitrate"] as? JsonPrimitive)?.intOrNull?.coerceAtLeast(0) ?: 0

            out += RadioStation(
                id = id,
                name = name,
                url = safeStream,
                artworkUrl = safeArt,
                tags = cleanTags,
                homepage = homepage,
                language = language,
                country = country,
                codec = codec,
                bitrate = bitrate,
                sourceId = sourceId,
            )
        }
        return out.sortedWith(
            compareByDescending<RadioStation> { it.url.startsWith("https://", ignoreCase = true) }
                .thenByDescending { it.artworkUrl.isNotEmpty() }
                .thenByDescending { it.bitrate },
        )
    }

    private fun JsonObject.firstText(vararg keys: String): String {
        for (key in keys) {
            val value = (this[key] as? JsonPrimitive)?.contentOrNull?.trim().orEmpty()
            if (value.isNotEmpty()) return value
        }
        return ""
    }
}

/**
 * Parses `.m3u` / `.m3u8` playlists including `#EXTINF` attributes (`tvg-logo`, `group-title`,
 * `tvg-country`, `tvg-name`) and `#EXTGRP`. Supports MP3/AAC/FLAC and HLS `.m3u8` live streams.
 */
internal object M3uRadioPlaylistAdapter : RadioSourceAdapter {
    private val attrRegex = Regex("""([A-Za-z0-9_-]+)\s*=\s*"([^"]*)"""")

    override val formatId: String = "m3u"

    override fun canParse(rawContent: String, hintName: String): Boolean {
        val trimmed = rawContent.trimStart('\uFEFF', ' ', '\t', '\r', '\n')
        return trimmed.startsWith("#EXTM3U", ignoreCase = true) ||
            trimmed.contains("#EXTINF:", ignoreCase = true) ||
            hintName.endsWith(".m3u", ignoreCase = true) ||
            hintName.endsWith(".m3u8", ignoreCase = true)
    }

    override fun parseStations(
        rawContent: String,
        sourceId: String,
        allowPrivateLan: Boolean,
    ): List<RadioStation> {
        val out = ArrayList<RadioStation>()
        val seen = HashSet<String>()
        var pendingName = ""
        var pendingGroup = ""
        var pendingCountry = ""
        var pendingLogo = ""

        for (rawLine in rawContent.lineSequence()) {
            val line = rawLine.trim().removePrefix("\uFEFF")
            if (line.isEmpty()) continue
            when {
                line.startsWith("#EXTINF:", ignoreCase = true) -> {
                    val body = line.substringAfter(':')
                    val commaIdx = body.lastIndexOf(',')
                    val metaPart = if (commaIdx >= 0) body.substring(0, commaIdx) else body
                    val displayName = if (commaIdx >= 0) body.substring(commaIdx + 1).trim() else ""
                    val attrs = HashMap<String, String>()
                    for (m in attrRegex.findAll(metaPart)) {
                        attrs[m.groupValues[1].lowercase()] = m.groupValues[2].trim()
                    }
                    pendingName = displayName.ifBlank { attrs["tvg-name"].orEmpty() }
                    pendingGroup = attrs["group-title"].orEmpty().ifBlank { pendingGroup }
                    pendingCountry = attrs["tvg-country"].orEmpty().ifBlank { attrs["country"].orEmpty() }
                    pendingLogo = attrs["tvg-logo"].orEmpty().ifBlank { attrs["logo"].orEmpty() }
                }
                line.startsWith("#EXTGRP:", ignoreCase = true) -> {
                    pendingGroup = line.substringAfter(':').trim()
                }
                line.startsWith("#") -> Unit
                else -> {
                    val safeStream = RadioUrlSanitizer.sanitizeStreamUrl(line, allowPrivateLan = allowPrivateLan)
                    if (safeStream.isNotEmpty() && seen.add(safeStream.lowercase())) {
                        val name = pendingName.ifBlank {
                            safeStream.substringAfterLast('/').substringBefore('?').ifBlank { "Radio Station" }
                        }
                        val safeArt = RadioUrlSanitizer.sanitizeArtworkUrl(pendingLogo)
                        out += RadioStation(
                            id = RadioUrlSanitizer.stableStationId(sourceId, safeStream, name),
                            name = name,
                            url = safeStream,
                            artworkUrl = safeArt,
                            tags = pendingGroup,
                            country = pendingCountry,
                            codec = RadioUrlSanitizer.inferCodecFromUrl(safeStream),
                            bitrate = 0,
                            sourceId = sourceId,
                        )
                    }
                    pendingName = ""
                    pendingGroup = ""
                    pendingCountry = ""
                    pendingLogo = ""
                }
            }
        }
        return out
    }
}

/**
 * Parses `.pls` playlists (`[playlist]`, `File1=...`, `Title1=...`).
 */
internal object PlsRadioPlaylistAdapter : RadioSourceAdapter {
    private val entryRx = Regex("""^(file|title|length)(\d+)\s*=\s*(.*)$""", RegexOption.IGNORE_CASE)

    override val formatId: String = "pls"

    override fun canParse(rawContent: String, hintName: String): Boolean {
        val trimmed = rawContent.trimStart('\uFEFF', ' ', '\t', '\r', '\n')
        return trimmed.startsWith("[playlist]", ignoreCase = true) ||
            hintName.endsWith(".pls", ignoreCase = true)
    }

    override fun parseStations(
        rawContent: String,
        sourceId: String,
        allowPrivateLan: Boolean,
    ): List<RadioStation> {
        val files = LinkedHashMap<Int, String>()
        val titles = HashMap<Int, String>()

        for (rawLine in rawContent.lineSequence()) {
            val line = rawLine.trim().removePrefix("\uFEFF")
            if (line.isEmpty() || line.startsWith("#") || line.startsWith(";")) continue
            val m = entryRx.matchEntire(line) ?: continue
            val key = m.groupValues[1].lowercase()
            val idx = m.groupValues[2].toIntOrNull() ?: continue
            val value = m.groupValues[3].trim()
            when (key) {
                "file" -> files[idx] = value
                "title" -> titles[idx] = value
            }
        }

        val out = ArrayList<RadioStation>()
        val seen = HashSet<String>()
        for ((idx, rawUrl) in files.entries.sortedBy { it.key }) {
            val safeStream = RadioUrlSanitizer.sanitizeStreamUrl(rawUrl, allowPrivateLan = allowPrivateLan)
            if (safeStream.isEmpty() || !seen.add(safeStream.lowercase())) continue
            val name = titles[idx]?.trim().orEmpty().ifBlank { "Radio Station $idx" }
            out += RadioStation(
                id = RadioUrlSanitizer.stableStationId(sourceId, safeStream, name),
                name = name,
                url = safeStream,
                artworkUrl = "",
                tags = "",
                country = "",
                codec = RadioUrlSanitizer.inferCodecFromUrl(safeStream),
                bitrate = 0,
                sourceId = sourceId,
            )
        }
        return out
    }
}

internal object RadioSourceAdapterRegistry {
    val adapters: List<RadioSourceAdapter> = listOf(
        RadioJsonAdapter,
        PlsRadioPlaylistAdapter,
        M3uRadioPlaylistAdapter,
    )

    fun parseAuto(
        rawContent: String,
        sourceId: String = "",
        hintName: String = "",
        allowPrivateLan: Boolean = false,
    ): List<RadioStation> {
        if (rawContent.isBlank()) return emptyList()
        for (adapter in adapters) {
            if (adapter.canParse(rawContent, hintName)) {
                val parsed = adapter.parseStations(rawContent, sourceId, allowPrivateLan)
                if (parsed.isNotEmpty()) return parsed
            }
        }
        return M3uRadioPlaylistAdapter.parseStations(rawContent, sourceId, allowPrivateLan)
    }
}
