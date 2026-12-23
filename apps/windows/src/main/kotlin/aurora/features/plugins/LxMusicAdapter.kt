package aurora.features.plugins

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonObject
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/**
 * Adapter for the LX Music (洛雪音乐) `.js` custom audio source script protocol.
 *
 * Implements the `globalThis.lx` host bridge (`on`, `send`, `request`, `utils`,
 * `EVENT_NAMES`, `currentScriptInfo`, `env`, `version`).
 *
 * Note: LX Music scripts only resolve playable media URLs from track metadata;
 * they do not provide catalog search (`supportsSearch = false`).
 */
internal class LxMusicAdapter : MusicPluginAdapter {
    override val protocol: PluginProtocol = PluginProtocol.LX_MUSIC
    override val supportsSearch: Boolean = false

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    private fun parseHeaderMeta(script: String): Map<String, String> {
        val meta = LinkedHashMap<String, String>()
        val rx = Regex("""^\s*\*?\s*@([A-Za-z0-9_]+)\s+(.+?)\s*$""", RegexOption.MULTILINE)
        rx.findAll(script.take(4096)).forEach { match ->
            val key = match.groupValues[1].lowercase()
            val value = match.groupValues[2].trim()
            if (key.isNotEmpty() && value.isNotEmpty() && !meta.containsKey(key)) {
                meta[key] = value
            }
        }
        return meta
    }

    private fun buildLxPrelude(meta: Map<String, String>, rawScript: String): String {
        val nameJson = JsonPrimitive(meta["name"].orEmpty()).toString()
        val descJson = JsonPrimitive(meta["description"].orEmpty()).toString()
        val verJson = JsonPrimitive(meta["version"].orEmpty().ifBlank { "1.0.0" }).toString()
        val authorJson = JsonPrimitive(meta["author"].orEmpty()).toString()
        val homeJson = JsonPrimitive(meta["homepage"].orEmpty()).toString()
        val rawLen = rawScript.length
        return """
        (function() {
          const g = globalThis;
          const handlers = {};
          let initedData = null;
          let initedResolver = null;

          const EVENT_NAMES = {
            request: "request",
            inited: "inited",
            updateAlert: "updateAlert"
          };

          const lxUtils = {
            buffer: {
              from: (data, enc) => g.Buffer.from(data, enc),
              bufToString: (buf, format) => g.Buffer.from(buf).toString(format || "utf8")
            },
            crypto: {
              md5: (str) => __aurora_crypto("md5", String(str || ""), "utf8", "", ""),
              randomBytes: (size) => g.Buffer.from(__aurora_crypto("random_bytes", String(size || 16), "", "", ""), "base64"),
              aesEncrypt: (buffer, mode, key, iv) => {
                const dB64 = g.Buffer.from(buffer).toString("base64");
                const kB64 = g.Buffer.from(key).toString("base64");
                const ivB64 = iv ? g.Buffer.from(iv).toString("base64") : "";
                const m = String(mode || "aes-128-cbc").toLowerCase().includes("ecb") ? "ecb" : "cbc";
                return g.Buffer.from(__aurora_crypto("aes_encrypt", dB64, kB64, ivB64, m), "base64");
              },
              rsaEncrypt: (buffer, key) => {
                const dB64 = g.Buffer.from(buffer).toString("base64");
                return g.Buffer.from(__aurora_crypto("rsa_encrypt", dB64, String(key || ""), "nopadding", ""), "base64");
              }
            },
            zlib: {
              inflate: async (buf) => {
                const b64 = g.Buffer.from(buf).toString("base64");
                return g.Buffer.from(__aurora_crypto("zlib_inflate", b64, "", "", ""), "base64");
              },
              deflate: async (buf) => {
                const b64 = g.Buffer.from(buf).toString("base64");
                return g.Buffer.from(__aurora_crypto("zlib_deflate", b64, "", "", ""), "base64");
              }
            }
          };

          g.lx = {
            EVENT_NAMES,
            env: "desktop",
            version: "2.0.0",
            currentScriptInfo: {
              name: $nameJson,
              description: $descJson,
              version: $verJson,
              author: $authorJson,
              homepage: $homeJson,
              rawScriptLength: $rawLen
            },
            utils: lxUtils,
            on: function(eventName, handler) {
              if (typeof handler === "function") {
                handlers[String(eventName)] = handler;
              }
            },
            send: function(eventName, data) {
              if (String(eventName) === EVENT_NAMES.inited) {
                initedData = data || {};
                if (initedResolver) {
                  const r = initedResolver;
                  initedResolver = null;
                  r(initedData);
                }
              }
              return Promise.resolve();
            },
            request: function(url, options, callback) {
              let opts = options;
              let cb = callback;
              if (typeof options === "function") {
                cb = options;
                opts = {};
              }
              opts = opts || {};
              const method = String(opts.method || "GET").toUpperCase();
              const headers = Object.assign({}, opts.headers || {});
              let body = null;
              if (opts.body !== undefined && opts.body !== null) {
                body = typeof opts.body === "string" ? opts.body : JSON.stringify(opts.body);
              } else if (opts.form !== undefined && opts.form !== null) {
                body = new g.URLSearchParams(opts.form).toString();
                if (!headers["Content-Type"] && !headers["content-type"]) {
                  headers["Content-Type"] = "application/x-www-form-urlencoded";
                }
              }
              const payload = JSON.stringify({
                url: String(url || ""),
                method,
                headers,
                body,
                timeout: opts.timeout || 12000
              });
              __aurora_http(payload).then((rawResp) => {
                const resp = JSON.parse(rawResp);
                let parsedBody = resp.text;
                try { parsedBody = JSON.parse(resp.text); } catch (_) {}
                if (typeof cb === "function") {
                  cb(null, { statusCode: resp.status, headers: resp.headers, body: parsedBody }, parsedBody);
                }
              }).catch((err) => {
                if (typeof cb === "function") {
                  cb(err || new Error("LX request failed"), null, null);
                }
              });
              return () => {};
            }
          };

          g.__aurora_lx_get_inited = () => initedData;
          g.__aurora_lx_get_handler = (name) => handlers[name] || null;
          g.__aurora_lx_wait_inited = (timeoutMs) => {
            if (initedData) return Promise.resolve(initedData);
            return new Promise((resolve) => {
              const prev = initedResolver;
              let done = false;
              const finish = (val) => {
                if (done) return;
                done = true;
                resolve(val || initedData || {});
              };
              initedResolver = (val) => {
                if (prev) prev(val);
                finish(val);
              };
              setTimeout(() => finish(initedData || {}), Math.max(50, Math.min(4000, Number(timeoutMs || 2500))));
            });
          };
        })();
        """.trimIndent()
    }

    override suspend fun inspect(script: String, sourceHint: String): PluginInspectionResult {
        val meta = parseHeaderMeta(script)
        val prelude = buildLxPrelude(meta, script)
        val code = """
            (async () => {
              $script
              // Wait for async lx.send(EVENT_NAMES.inited, ...) (e.g. scripts fetching /init.conf)
              await globalThis.__aurora_lx_wait_inited(3000);
              const inited = globalThis.__aurora_lx_get_inited() || {};
              const sourcesObj = inited.sources || {};
              const sources = Object.keys(sourcesObj);
              const qualities = new Set();
              for (const k of sources) {
                const s = sourcesObj[k];
                if (s && Array.isArray(s.qualitys)) {
                  for (const q of s.qualitys) qualities.add(String(q));
                }
              }
              return JSON.stringify({
                sources,
                qualities: Array.from(qualities),
                hasRequestHandler: typeof globalThis.__aurora_lx_get_handler("request") === "function"
              });
            })();
        """.trimIndent()
        val raw = PluginSandbox.evaluateJson(code, timeoutMs = 6_000L, extraPrelude = prelude)
        val obj = json.parseToJsonElement(raw).jsonObject
        val sources = (obj["sources"] as? JsonArray).orEmpty()
            .mapNotNull { (it as? JsonPrimitive)?.content?.takeIf(String::isNotBlank) }
        val qualities = (obj["qualities"] as? JsonArray).orEmpty()
            .mapNotNull { (it as? JsonPrimitive)?.content?.takeIf(String::isNotBlank) }
            .ifEmpty { listOf("128k", "320k", "flac") }
        val name = meta["name"]?.ifBlank { null }
            ?: sourceHint.substringAfterLast('/').substringBeforeLast('.').ifBlank { "LX Audio Source" }
        return PluginInspectionResult(
            protocol = PluginProtocol.LX_MUSIC,
            name = name,
            version = meta["version"].orEmpty().ifBlank { "1.0.0" },
            author = meta["author"].orEmpty(),
            description = meta["description"].orEmpty(),
            srcUrl = "",
            homepage = meta["homepage"].orEmpty(),
            supportedSearchTypes = emptyList(),
            supportedQualities = qualities,
            supportedSources = sources,
        )
    }

    override suspend fun search(
        plugin: PluginMetadata,
        script: String,
        query: String,
        page: Int,
        type: String,
        timeoutMs: Long,
    ): PluginSearchResult = PluginSearchResult(
        pluginId = plugin.id,
        pluginName = plugin.name,
        items = emptyList(),
        isEnd = true,
        error = "LX Music source scripts do not support search",
    )

    override suspend fun getMediaSource(
        plugin: PluginMetadata,
        script: String,
        item: PluginTrack,
        quality: String,
        timeoutMs: Long,
    ): PluginMediaSource? = getMediaSourceWithSource(plugin, script, item, quality, sourceOverride = "", timeoutMs = timeoutMs)

    suspend fun getMediaSourceWithSource(
        plugin: PluginMetadata,
        script: String,
        item: PluginTrack,
        quality: String,
        sourceOverride: String = "",
        timeoutMs: Long = PluginSecurity.DEFAULT_TIMEOUT_MS,
    ): PluginMediaSource? {
        val meta = parseHeaderMeta(script)
        val prelude = buildLxPrelude(meta, script)
        val lxQuality = mapToLxQuality(quality, plugin.supportedQualities)
        val qualityCandidates = buildLxQualityCandidates(lxQuality, plugin.supportedQualities)
        val rawObj = runCatching {
            if (item.rawJson.isNotBlank()) json.parseToJsonElement(item.rawJson) as? JsonObject else null
        }.getOrNull()
        val targetSource = sourceOverride.trim().lowercase()
            .ifBlank { resolveLxSourceCode(item, rawObj, plugin.supportedSources) }

        fun rawStr(vararg keys: String): String {
            if (rawObj == null) return ""
            for (k in keys) {
                val el = rawObj[k]
                if (el is JsonPrimitive && el !is JsonNull && el.content.isNotBlank()) {
                    return el.content.trim()
                }
            }
            return ""
        }

        fun nestedQualityHash(): String {
            val qObj = rawObj?.get("qualities") as? JsonObject ?: return ""
            for (qKey in listOf("320k", "128k", "flac", "standard", "high", "low")) {
                val entry = qObj[qKey] as? JsonObject ?: continue
                val h = (entry["hash"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content?.trim().orEmpty()
                if (h.isNotBlank()) return h
            }
            for ((_, v) in qObj) {
                val entry = v as? JsonObject ?: continue
                val h = (entry["hash"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content?.trim().orEmpty()
                if (h.isNotBlank()) return h
            }
            return ""
        }

        val songmid = rawStr("songmid", "songMid", "mid", "strMediaMid").ifBlank { item.id }
        val hash = rawStr("hash", "fileHash", "sqHash", "hqHash", "Hash")
            .ifBlank { nestedQualityHash() }
            .ifBlank { item.id }
        val copyrightId = rawStr("copyrightId", "copyright_id").ifBlank { item.id }
        val strMediaMid = rawStr("strMediaMid", "mediaMid").ifBlank { songmid }
        val albumMid = rawStr("albummid", "albumMid", "album_mid")
        val musicInfoJson = """
            {
              "id": ${JsonPrimitive(item.id)},
              "songmid": ${JsonPrimitive(songmid)},
              "strMediaMid": ${JsonPrimitive(strMediaMid)},
              "hash": ${JsonPrimitive(hash)},
              "copyrightId": ${JsonPrimitive(copyrightId)},
              "albumMid": ${JsonPrimitive(albumMid)},
              "name": ${JsonPrimitive(item.title)},
              "singer": ${JsonPrimitive(item.artist)},
              "albumName": ${JsonPrimitive(item.album)},
              "source": ${JsonPrimitive(targetSource)},
              "interval": ${JsonPrimitive(item.durationMs / 1000L)}
            }
        """.trimIndent()
        val deadlineAt = System.currentTimeMillis() + PluginSecurity.sanitizeTimeoutMs(timeoutMs)
        var lastError: Throwable? = null
        for (candidateQuality in qualityCandidates) {
            val remaining = deadlineAt - System.currentTimeMillis()
            if (remaining <= 400L) {
                lastError = lastError ?: IllegalStateException("LX media source resolution timed out")
                break
            }
            val initWaitMs = (remaining / 3L).coerceIn(500L, 1_500L)
            val code = """
                (async () => {
                  $script
                  await globalThis.__aurora_lx_wait_inited($initWaitMs);
                  const handler = globalThis.__aurora_lx_get_handler("request");
                  if (typeof handler !== "function") {
                    return JSON.stringify(null);
                  }
                  const res = await handler({
                    source: ${JsonPrimitive(targetSource)},
                    action: "musicUrl",
                    info: {
                      type: ${JsonPrimitive(candidateQuality)},
                      musicInfo: $musicInfoJson
                    }
                  });
                  if (typeof res === "string") {
                    return JSON.stringify({ url: res });
                  }
                  return JSON.stringify(res || null);
                })();
            """.trimIndent()
            val raw = try {
                PluginSandbox.evaluateJson(code, timeoutMs = remaining, extraPrelude = prelude, pluginId = plugin.id)
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                lastError = e
                if (isNonQualityFailure(e)) break
                continue
            }
            val el = runCatching { json.parseToJsonElement(raw) }.getOrNull() ?: continue
            if (el is JsonNull) continue
            val (url, headers, fmt) = extractLxMedia(el) ?: continue
            if (url.isBlank()) continue
            PluginSecurity.validateUrl(url)
            return PluginMediaSource(
                url = url,
                headers = headers,
                userAgent = headers["User-Agent"] ?: headers["user-agent"].orEmpty(),
                quality = candidateQuality,
                format = fmt,
                resolvedByPluginId = plugin.id,
            )
        }
        if (lastError != null) throw lastError
        return null
    }

    private fun extractLxMedia(el: kotlinx.serialization.json.JsonElement): Triple<String, Map<String, String>, String>? {
        if (el is JsonPrimitive && el.isString) {
            val u = el.content.trim()
            return if (u.isNotBlank()) Triple(u, emptyMap(), "") else null
        }
        val obj = el as? JsonObject ?: return null
        val direct = (obj["url"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content?.trim().orEmpty()
            .ifBlank { (obj["src"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content?.trim().orEmpty() }
            .ifBlank { (obj["playUrl"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content?.trim().orEmpty() }
        val headers = LinkedHashMap<String, String>()
        (obj["headers"] as? JsonObject)?.forEach { (k, v) ->
            if (v is JsonPrimitive && k.isNotBlank()) headers[k] = v.content
        }
        val fmt = (obj["type"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content.orEmpty()
            .ifBlank { (obj["format"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content.orEmpty() }
        if (direct.isNotBlank()) return Triple(direct, headers, fmt)
        for (nestedKey in listOf("data", "url", "result")) {
            val inner = obj[nestedKey]?.let { extractLxMedia(it) }
            if (inner != null && inner.first.isNotBlank()) {
                return Triple(
                    inner.first,
                    if (inner.second.isNotEmpty()) inner.second else headers,
                    inner.third.ifBlank { fmt },
                )
            }
        }
        return null
    }

    override suspend fun getLyric(
        plugin: PluginMetadata,
        script: String,
        item: PluginTrack,
    ): PluginLyricResult? = null

    private fun mapToLxQuality(quality: String, supported: List<String>): String {
        val normalized = when (quality.lowercase()) {
            "low", "128k" -> "128k"
            "standard", "high", "320k" -> "320k"
            "super", "flac" -> "flac"
            "flac24bit", "hires" -> "flac24bit"
            else -> quality.ifBlank { "320k" }
        }
        if (supported.isEmpty() || normalized in supported) return normalized
        return supported.firstOrNull { it == "320k" }
            ?: supported.firstOrNull { it == "128k" }
            ?: supported.first()
    }

    private fun buildLxQualityCandidates(primary: String, supported: List<String>): List<String> {
        val fallbackOrder = listOf(primary, "320k", "128k", "flac")
        val out = LinkedHashSet<String>()
        for (q in fallbackOrder) {
            if (q.isNotBlank() && (supported.isEmpty() || q in supported)) {
                out += q
            }
        }
        return out.take(3).ifEmpty { listOf(primary.ifBlank { "320k" }) }
    }

    private fun isNonQualityFailure(err: Throwable?): Boolean {
        val msg = err?.message?.lowercase().orEmpty()
        if (msg.isEmpty()) return false
        return msg.contains("invalid search response") ||
            msg.contains("no search results") ||
            msg.contains("no matching song") ||
            msg.contains("unsupported source") ||
            msg.contains("source not match") ||
            msg.contains("handshake") ||
            msg.contains("timed out") ||
            msg.contains("timeout") ||
            msg.contains("connect") ||
            msg.contains("unknownhost") ||
            msg.contains("ssl") ||
            msg.contains("socket")
    }

    internal fun resolveLxSourceCode(
        item: PluginTrack,
        rawObj: JsonObject? = null,
        supportedSources: List<String> = emptyList(),
    ): String {
        val rawPlatform = (rawObj?.get("platform") as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content.orEmpty()
        val rawSource = (rawObj?.get("source") as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content.orEmpty()
        val candidates = listOf(item.sourceHint, rawPlatform, rawSource, item.pluginName)
            .map { it.trim().lowercase() }
            .filter { it.isNotEmpty() }

        for (c in candidates) {
            val mapped = mapPlatformNameToLxCode(c)
            if (mapped != null && (supportedSources.isEmpty() || mapped in supportedSources)) {
                return mapped
            }
        }
        for (c in candidates) {
            val mapped = mapPlatformNameToLxCode(c)
            if (mapped != null) return mapped
        }
        if (supportedSources.isNotEmpty()) return supportedSources.first()
        return "tx"
    }

    private fun mapPlatformNameToLxCode(raw: String): String? {
        val s = raw.trim().lowercase()
        if (s.isEmpty()) return null
        return when {
            s == "tx" || s == "qq" || s.contains("qq音乐") || s.contains("qqmusic") || s.contains("qq music") || s.contains("tencent") || s.contains("腾讯") -> "tx"
            s == "wy" || s == "163" || s.contains("网易") || s.contains("netease") || s.contains("cloudmusic") -> "wy"
            s == "kg" || s.contains("酷狗") || s.contains("kugou") -> "kg"
            s == "kw" || s.contains("酷我") || s.contains("kuwo") -> "kw"
            s == "mg" || s.contains("咪咕") || s.contains("migu") -> "mg"
            else -> null
        }
    }
}
