package aurora.features.plugins

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import aurora.core.network.*
import aurora.features.library.*

/**
 * Adapter for the MusicFree `.js` CommonJS plugin protocol.
 *
 * Supports:
 * - Metadata fields: `platform`, `version`, `author`, `srcUrl`, `supportedSearchType`, `hint`
 * - Core methods: `search(query, page, type)`, `getMediaSource(musicItem, quality)`, `getLyric(musicItem)`
 * - Extension hooks: `getTopLists()`, `getAlbumInfo(albumItem, page)`, `getArtistWorks(artistItem, page, type)`,
 *   `getMusicSheetInfo(sheetItem, page)`
 */
internal class MusicFreeAdapter : MusicPluginAdapter {
    override val protocol: PluginProtocol = PluginProtocol.MUSICFREE
    override val supportsSearch: Boolean = true

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    private fun wrapPlugin(script: String, invokeBody: String): String = """
        (async () => {
          const module = { exports: {} };
          const exports = module.exports;
          (function(module, exports, require) {
            $script
          })(module, exports, globalThis.require);
          const plugin = module.exports && module.exports.default ? module.exports.default : module.exports;
          if (!plugin || typeof plugin !== "object") {
            throw new Error("MusicFree plugin did not export an object");
          }
          $invokeBody
        })();
    """.trimIndent()

    override suspend fun inspect(script: String, sourceHint: String): PluginInspectionResult {
        val code = wrapPlugin(
            script,
            """
            const types = Array.isArray(plugin.supportedSearchType)
              ? plugin.supportedSearchType.map(String)
              : (typeof plugin.search === "function" ? ["music"] : []);
            return JSON.stringify({
              name: String(plugin.platform || ""),
              version: String(plugin.version || "0.0.0"),
              author: String(plugin.author || ""),
              description: String(plugin.description || plugin.hint || ""),
              srcUrl: String(plugin.srcUrl || ""),
              homepage: String(plugin.homepage || ""),
              supportedSearchTypes: types,
              hasSearch: typeof plugin.search === "function",
              hasGetMediaSource: typeof plugin.getMediaSource === "function"
            });
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, timeoutMs = 6_000L)
        val obj = json.parseToJsonElement(raw).jsonObject
        val name = obj.str("name").ifBlank { sourceHint.substringAfterLast('/').substringBeforeLast('.').ifBlank { "MusicFree Plugin" } }
        val types = obj["supportedSearchTypes"]?.takeIf { it is JsonArray }?.jsonArray
            ?.mapNotNull { it.jsonPrimitive.content.takeIf(String::isNotBlank) }
            .orEmpty()
        return PluginInspectionResult(
            protocol = PluginProtocol.MUSICFREE,
            name = name,
            version = obj.str("version").ifBlank { "0.0.0" },
            author = obj.str("author"),
            description = obj.str("description"),
            srcUrl = obj.str("srcUrl"),
            homepage = obj.str("homepage"),
            supportedSearchTypes = types,
            supportedQualities = listOf("low", "standard", "high", "super"),
            supportedSources = emptyList(),
        )
    }

    override suspend fun search(
        plugin: PluginMetadata,
        script: String,
        query: String,
        page: Int,
        type: String,
        timeoutMs: Long,
    ): PluginSearchResult {
        val qJson = JsonPrimitive(query).toString()
        val typeJson = JsonPrimitive(type).toString()
        val code = wrapPlugin(
            script,
            """
            if (typeof plugin.search !== "function") {
              return JSON.stringify({ isEnd: true, data: [] });
            }
            const res = await plugin.search($qJson, $page, $typeJson);
            return JSON.stringify(res || { isEnd: true, data: [] });
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, timeoutMs = timeoutMs, pluginId = plugin.id)
        val root = json.parseToJsonElement(raw).jsonObject
        val isEnd = root["isEnd"]?.jsonPrimitive?.booleanOrNull ?: true
        val arr = root["data"]?.takeIf { it is JsonArray }?.jsonArray ?: JsonArray(emptyList())
        val tracks = arr.mapIndexedNotNull { idx, el ->
            val obj = el as? JsonObject ?: return@mapIndexedNotNull null
            parseTrack(plugin, obj, idx)
        }
        return PluginSearchResult(
            pluginId = plugin.id,
            pluginName = plugin.name,
            items = tracks,
            isEnd = isEnd,
        )
    }

    override suspend fun getMediaSource(
        plugin: PluginMetadata,
        script: String,
        item: PluginTrack,
        quality: String,
        timeoutMs: Long,
    ): PluginMediaSource? {
        val itemJson = item.rawJson.ifBlank { "{}" }
        val candidates = buildQualityCandidates(item, quality)
        val deadlineAt = System.currentTimeMillis() + PluginSecurity.sanitizeTimeoutMs(timeoutMs)
        var lastError: Throwable? = null
        for (candidateQuality in candidates) {
            val remaining = deadlineAt - System.currentTimeMillis()
            if (remaining <= 400L) {
                lastError = lastError ?: IllegalStateException("Media source resolution timed out")
                break
            }
            val qualityJson = JsonPrimitive(candidateQuality).toString()
            val code = wrapPlugin(
                script,
                """
                if (typeof plugin.getMediaSource !== "function") {
                  return JSON.stringify(null);
                }
                const item = $itemJson;
                const res = await plugin.getMediaSource(item, $qualityJson);
                return JSON.stringify(res || null);
                """.trimIndent(),
            )
            val raw = try {
                PluginSandbox.evaluateJson(code, timeoutMs = remaining, pluginId = plugin.id)
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                lastError = e
                if (isNonQualityFailure(e)) break
                continue
            }
            val el = runCatching { json.parseToJsonElement(raw) }.getOrNull() ?: continue
            if (el is JsonNull) continue
            val extracted = extractMediaObject(el) ?: continue
            val (url, headers, formatHint, uaHint) = extracted
            if (url.isBlank()) continue
            PluginSecurity.validateUrl(url)
            val ua = uaHint.ifBlank { headers["User-Agent"] ?: headers["user-agent"].orEmpty() }
            return PluginMediaSource(
                url = url,
                headers = headers,
                userAgent = ua,
                quality = candidateQuality,
                format = formatHint,
                resolvedByPluginId = plugin.id,
            )
        }
        if (lastError != null) throw lastError
        return null
    }

    internal fun buildQualityCandidates(item: PluginTrack, requested: String): List<String> {
        val req = requested.trim().ifBlank { "standard" }
        val rawObj = runCatching {
            if (item.rawJson.isNotBlank()) json.parseToJsonElement(item.rawJson) as? JsonObject else null
        }.getOrNull()
        val rawQualityKeys = (rawObj?.get("qualities") as? JsonObject)?.keys?.filter { it.isNotBlank() }.orEmpty()
        val trackQualities = rawQualityKeys.ifEmpty { item.qualities.filter { it.isNotBlank() } }

        val preference = when (req.lowercase()) {
            "low", "128k" -> listOf("low", "128k", "standard", "320k", "high", "flac", "super")
            "high", "320k" -> listOf("high", "320k", "standard", "flac", "128k", "low", "super", "flac24bit")
            "super", "flac" -> listOf("super", "flac", "flac24bit", "hires", "high", "320k", "standard", "128k", "low")
            "flac24bit", "hires" -> listOf("flac24bit", "hires", "flac", "super", "high", "320k", "standard", "128k", "low")
            else -> listOf(req, "standard", "320k", "128k", "high", "low", "flac", "super", "flac24bit")
        }

        val ordered = LinkedHashSet<String>()
        if (trackQualities.isNotEmpty()) {
            // Only try qualities the track actually advertises, ordered by closeness to requested quality
            for (p in preference) {
                val matched = trackQualities.firstOrNull { it.equals(p, ignoreCase = true) }
                if (matched != null) ordered += matched
            }
            for (k in trackQualities) ordered += k
        } else {
            ordered += req
            for (p in preference) {
                if (ordered.size >= 4) break
                ordered += p
            }
        }
        return ordered.take(5).ifEmpty { listOf(req) }
    }

    private fun isNonQualityFailure(err: Throwable?): Boolean {
        val msg = err?.message?.lowercase().orEmpty()
        if (msg.isEmpty()) return false
        return msg.contains("handshake") ||
            msg.contains("timed out") ||
            msg.contains("timeout") ||
            msg.contains("connect") ||
            msg.contains("unknownhost") ||
            msg.contains("ssl") ||
            msg.contains("socket") ||
            msg.contains("reset") ||
            msg.contains("refused") ||
            msg.contains("eof") ||
            msg.contains("暂无音源")
    }

    private data class ExtractedMedia(
        val url: String,
        val headers: Map<String, String>,
        val format: String,
        val userAgent: String,
    )

    private fun extractMediaObject(el: JsonElement): ExtractedMedia? {
        if (el is JsonPrimitive && el.isString) {
            val direct = el.content.trim()
            return if (direct.isNotBlank()) ExtractedMedia(direct, emptyMap(), "", "") else null
        }
        val obj = el as? JsonObject ?: return null
        val directUrl = obj.str("url")
            .ifBlank { obj.str("src") }
            .ifBlank { obj.str("playUrl") }
            .ifBlank { obj.str("play_url") }
            .trim()
        if (directUrl.isNotBlank()) {
            return ExtractedMedia(
                url = directUrl,
                headers = parseHeaders(obj["headers"]),
                format = obj.str("format").ifBlank { obj.str("type") },
                userAgent = obj.str("userAgent"),
            )
        }
        // Handle nested structures such as { data: { url, headers } } or { url: { url } }
        for (nestedKey in listOf("data", "url", "result", "media")) {
            val nested = obj[nestedKey] ?: continue
            val inner = extractMediaObject(nested)
            if (inner != null && inner.url.isNotBlank()) {
                val mergedHeaders = if (inner.headers.isNotEmpty()) inner.headers else parseHeaders(obj["headers"])
                return inner.copy(
                    headers = mergedHeaders,
                    format = inner.format.ifBlank { obj.str("format").ifBlank { obj.str("type") } },
                    userAgent = inner.userAgent.ifBlank { obj.str("userAgent") },
                )
            }
        }
        return null
    }

    override suspend fun getLyric(
        plugin: PluginMetadata,
        script: String,
        item: PluginTrack,
    ): PluginLyricResult? {
        val itemJson = item.rawJson.ifBlank { "{}" }
        val code = wrapPlugin(
            script,
            """
            if (typeof plugin.getLyric !== "function") {
              return JSON.stringify(null);
            }
            const item = $itemJson;
            const res = await plugin.getLyric(item);
            return JSON.stringify(res || null);
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, pluginId = plugin.id)
        val el = json.parseToJsonElement(raw)
        if (el is JsonNull) return null
        val obj = el as? JsonObject ?: return null
        val rawLrc = PluginSecurity.normalizeLyricText(obj.str("rawLrc").ifBlank { obj.str("lrc") })
        val translation = PluginSecurity.normalizeLyricText(obj.str("translation"))
        if (rawLrc.isBlank() && translation.isBlank()) return null
        return PluginLyricResult(rawLrc = rawLrc, translation = translation)
    }

    override suspend fun getTopLists(
        plugin: PluginMetadata,
        script: String,
        timeoutMs: Long,
    ): List<PluginTopListGroup> {
        val code = wrapPlugin(
            script,
            """
            if (typeof plugin.getTopLists !== "function") {
              return JSON.stringify([]);
            }
            const res = await plugin.getTopLists();
            return JSON.stringify(res || []);
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, timeoutMs = timeoutMs, pluginId = plugin.id)
        val arr = json.parseToJsonElement(raw) as? JsonArray ?: return emptyList()
        return arr.mapNotNull { el ->
            val obj = el as? JsonObject ?: return@mapNotNull null
            val title = obj.str("title")
            val items = (obj["data"] as? JsonArray).orEmpty().mapNotNull { itemEl ->
                val itemObj = itemEl as? JsonObject ?: return@mapNotNull null
                PluginTopListItem(
                    id = itemObj.str("id"),
                    title = itemObj.str("title"),
                    description = itemObj.str("description"),
                    coverImg = itemObj.str("coverImg"),
                    rawJson = itemObj.toString(),
                )
            }
            PluginTopListGroup(title = title, data = items)
        }
    }

    override suspend fun getTopListDetail(
        plugin: PluginMetadata,
        script: String,
        topListItem: PluginTopListItem,
        page: Int,
        timeoutMs: Long,
    ): List<PluginTrack> {
        val payload = topListItem.rawJson.ifBlank { """{"id":${JsonPrimitive(topListItem.id)},"title":${JsonPrimitive(topListItem.title)}}""" }
        val code = wrapPlugin(
            script,
            """
            if (typeof plugin.getTopListDetail !== "function") {
              return JSON.stringify({ musicList: [] });
            }
            const res = await plugin.getTopListDetail($payload, $page);
            return JSON.stringify(res || { musicList: [] });
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, timeoutMs = timeoutMs, pluginId = plugin.id)
        val root = json.parseToJsonElement(raw) as? JsonObject ?: return emptyList()
        val arr = (root["musicList"] as? JsonArray)
            ?: (root["data"] as? JsonArray)
            ?: return emptyList()
        return arr.mapIndexedNotNull { idx, el ->
            (el as? JsonObject)?.let { parseTrack(plugin, it, idx) }
        }
    }

    override suspend fun fetchHotTracks(
        plugin: PluginMetadata,
        script: String,
        limit: Int,
        timeoutMs: Long,
    ): List<PluginTrack> {
        val safeLimit = limit.coerceIn(1, 40)
        val code = wrapPlugin(
            script,
            """
            if (typeof plugin.getTopLists !== "function" || typeof plugin.getTopListDetail !== "function") {
              return JSON.stringify({ musicList: [] });
            }
            const groups = await plugin.getTopLists();
            if (!Array.isArray(groups) || groups.length === 0) {
              return JSON.stringify({ musicList: [] });
            }
            const allItems = [];
            for (const g of groups) {
              if (g && Array.isArray(g.data)) {
                for (const it of g.data) {
                  if (it && typeof it === "object") allItems.push(it);
                }
              }
            }
            if (allItems.length === 0) {
              return JSON.stringify({ musicList: [] });
            }
            const keywords = ["音乐", "热歌", "飙升", "新歌", "热门", "流行", "music", "hot", "top", "chart"];
            const ordered = [];
            const seen = new Set();
            for (const kw of keywords) {
              for (const it of allItems) {
                const idKey = String(it.id || it.title || "");
                if (!seen.has(idKey) && (
                  String(it.title || "").toLowerCase().includes(kw) ||
                  String(it.description || "").toLowerCase().includes(kw)
                )) {
                  seen.add(idKey);
                  ordered.push(it);
                }
              }
            }
            for (const it of allItems) {
              const idKey = String(it.id || it.title || "");
              if (!seen.has(idKey)) {
                seen.add(idKey);
                ordered.push(it);
              }
            }
            let rawList = [];
            for (let i = 0; i < Math.min(3, ordered.length); i++) {
              try {
                const detail = await plugin.getTopListDetail(ordered[i], 1);
                const list = (detail && Array.isArray(detail.musicList))
                  ? detail.musicList
                  : (detail && Array.isArray(detail.data) ? detail.data : []);
                if (list.length > 0) {
                  rawList = list;
                  break;
                }
              } catch (_) {}
            }
            return JSON.stringify({ musicList: rawList.slice(0, $safeLimit) });
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, timeoutMs = timeoutMs, pluginId = plugin.id)
        val root = json.parseToJsonElement(raw) as? JsonObject ?: return emptyList()
        val arr = (root["musicList"] as? JsonArray)
            ?: (root["data"] as? JsonArray)
            ?: return emptyList()
        return arr.mapIndexedNotNull { idx, el ->
            (el as? JsonObject)?.let { parseTrack(plugin, it, idx) }
        }
    }

    override suspend fun getAlbumInfo(
        plugin: PluginMetadata,
        script: String,
        albumId: String,
        rawJson: String,
    ): PluginAlbumInfo? {
        val payload = rawJson.ifBlank { """{"id":${JsonPrimitive(albumId)}}""" }
        val code = wrapPlugin(
            script,
            """
            if (typeof plugin.getAlbumInfo !== "function") return JSON.stringify(null);
            const res = await plugin.getAlbumInfo($payload, 1);
            return JSON.stringify(res || null);
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, pluginId = plugin.id)
        val obj = json.parseToJsonElement(raw) as? JsonObject ?: return null
        val musicList = (obj["musicList"] as? JsonArray).orEmpty().mapIndexedNotNull { idx, el ->
            (el as? JsonObject)?.let { parseTrack(plugin, it, idx) }
        }
        val albumItem = obj["albumItem"] as? JsonObject
        return PluginAlbumInfo(
            id = albumItem?.str("id").orEmpty().ifBlank { albumId },
            title = albumItem?.str("title").orEmpty(),
            artist = albumItem?.str("artist").orEmpty(),
            artworkUrl = albumItem?.str("artwork").orEmpty(),
            description = albumItem?.str("description").orEmpty(),
            tracks = musicList,
            isEnd = obj["isEnd"]?.jsonPrimitive?.booleanOrNull ?: true,
        )
    }

    override suspend fun getArtistWorks(
        plugin: PluginMetadata,
        script: String,
        artistId: String,
        page: Int,
        type: String,
        rawJson: String,
    ): PluginSearchResult {
        val payload = rawJson.ifBlank { """{"id":${JsonPrimitive(artistId)}}""" }
        val typeJson = JsonPrimitive(type).toString()
        val code = wrapPlugin(
            script,
            """
            if (typeof plugin.getArtistWorks !== "function") return JSON.stringify({ isEnd: true, data: [] });
            const res = await plugin.getArtistWorks($payload, $page, $typeJson);
            return JSON.stringify(res || { isEnd: true, data: [] });
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, pluginId = plugin.id)
        val obj = json.parseToJsonElement(raw) as? JsonObject ?: return PluginSearchResult(plugin.id, plugin.name)
        val tracks = (obj["data"] as? JsonArray).orEmpty().mapIndexedNotNull { idx, el ->
            (el as? JsonObject)?.let { parseTrack(plugin, it, idx) }
        }
        return PluginSearchResult(
            pluginId = plugin.id,
            pluginName = plugin.name,
            items = tracks,
            isEnd = obj["isEnd"]?.jsonPrimitive?.booleanOrNull ?: true,
        )
    }

    override suspend fun getMusicSheetInfo(
        plugin: PluginMetadata,
        script: String,
        sheetId: String,
        page: Int,
        rawJson: String,
    ): PluginSheetInfo? {
        val payload = rawJson.ifBlank { """{"id":${JsonPrimitive(sheetId)}}""" }
        val code = wrapPlugin(
            script,
            """
            if (typeof plugin.getMusicSheetInfo !== "function") return JSON.stringify(null);
            const res = await plugin.getMusicSheetInfo($payload, $page);
            return JSON.stringify(res || null);
            """.trimIndent(),
        )
        val raw = PluginSandbox.evaluateJson(code, pluginId = plugin.id)
        val obj = json.parseToJsonElement(raw) as? JsonObject ?: return null
        val tracks = (obj["musicList"] as? JsonArray).orEmpty().mapIndexedNotNull { idx, el ->
            (el as? JsonObject)?.let { parseTrack(plugin, it, idx) }
        }
        val sheetItem = obj["sheetItem"] as? JsonObject
        return PluginSheetInfo(
            id = sheetItem?.str("id").orEmpty().ifBlank { sheetId },
            title = sheetItem?.str("title").orEmpty(),
            description = sheetItem?.str("description").orEmpty(),
            artworkUrl = sheetItem?.str("artwork").orEmpty().ifBlank { sheetItem?.str("coverImg").orEmpty() },
            tracks = tracks,
            isEnd = obj["isEnd"]?.jsonPrimitive?.booleanOrNull ?: true,
        )
    }

    private fun parseTrack(plugin: PluginMetadata, obj: JsonObject, fallbackIndex: Int): PluginTrack {
        val id = obj.str("id").ifBlank { "mf_${fallbackIndex}_${obj.str("title").hashCode()}" }
        val title = obj.str("title").ifBlank { obj.str("name") }
        val artist = obj.str("artist").ifBlank { obj.str("singer") }
        val album = obj.str("album").ifBlank { obj.str("albumName") }
        val artwork = obj.str("artwork").ifBlank { obj.str("coverImg").ifBlank { obj.str("pic") } }
        val rawDur = obj["duration"]?.jsonPrimitive?.longOrNull ?: 0L
        // MusicFree duration is typically in seconds; normalize to ms.
        val durationMs = if (rawDur in 1..10_000) rawDur * 1000L else rawDur.coerceAtLeast(0L)
        val qualities = (obj["qualities"] as? JsonObject)?.keys?.toList().orEmpty()
        return PluginTrack(
            id = id,
            pluginId = plugin.id,
            pluginName = plugin.name,
            title = title,
            artist = artist,
            album = album,
            artworkUrl = artwork,
            durationMs = durationMs,
            qualities = qualities,
            sourceHint = obj.str("platform").ifBlank { plugin.name },
            rawJson = obj.toString(),
        )
    }

    private fun parseHeaders(el: JsonElement?): Map<String, String> {
        val obj = el as? JsonObject ?: return emptyMap()
        val result = LinkedHashMap<String, String>()
        obj.forEach { (k, v) ->
            if (v is JsonPrimitive && k.isNotBlank()) {
                result[k] = v.content
            }
        }
        return result
    }

    private fun JsonObject.str(key: String): String {
        val el = this[key] ?: return ""
        return if (el is JsonPrimitive && el !is JsonNull) el.content else ""
    }
}
