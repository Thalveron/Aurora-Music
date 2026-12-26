package aurora.features.plugins

import aurora.core.logging.DiagLogger
import com.dokar.quickjs.QuickJs
import com.dokar.quickjs.binding.asyncFunction
import com.dokar.quickjs.binding.function
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.coroutines.coroutineContext
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import org.jsoup.Jsoup
import org.jsoup.nodes.Element
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.URI
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.security.SecureRandom
import java.time.Duration
import java.util.Base64
import java.util.zip.Deflater
import java.util.zip.GZIPInputStream
import java.util.zip.Inflater
import java.util.zip.InflaterInputStream
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Isolated QuickJS execution sandbox for untrusted third-party music plugins.
 *
 * Security guarantees:
 * - Fresh QuickJS runtime per invocation with strict heap (32 MiB) and stack (1 MiB) limits.
 * - Zero JVM/Java reflection, zero filesystem, zero child-process, zero OS environment access.
 * - Only controlled HTTP (no file://, no loopback/link-local, bounded timeout & 4 MiB body cap)
 *   and pure cryptographic/encoding helpers are exposed.
 * - Never receives Navidrome/Subsonic credentials or together-server tokens.
 */
internal object PluginSandbox {
    private const val MAX_ACTIVE_TIMERS = 128
    private const val MAX_TIMER_DELAY_MS = 60_000L
    private const val MAX_HTML_NODES = 10_000

    internal fun effectivePort(uri: URI): Int = when {
        uri.port > 0 -> uri.port
        uri.scheme.equals("https", ignoreCase = true) -> 443
        uri.scheme.equals("http", ignoreCase = true) -> 80
        else -> -1
    }

    internal fun isSameOrigin(a: URI, b: URI): Boolean =
        a.scheme.equals(b.scheme, ignoreCase = true) &&
            a.host.equals(b.host, ignoreCase = true) &&
            effectivePort(a) == effectivePort(b)

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    private val secureRandom = SecureRandom()

    private class SandboxSession(
        val pluginId: String,
        val closed: AtomicBoolean = AtomicBoolean(false),
        val activeTimers: ConcurrentHashMap<Int, Job> = ConcurrentHashMap(),
        val resultDeferred: CompletableDeferred<String> = CompletableDeferred(),
    ) {
        fun cancel(reason: String? = null) {
            if (closed.compareAndSet(false, true)) {
                activeTimers.values.forEach { it.cancel() }
                activeTimers.clear()
                if (reason != null && !resultDeferred.isCompleted) {
                    resultDeferred.completeExceptionally(CancellationException(reason))
                }
            } else {
                activeTimers.values.forEach { it.cancel() }
                activeTimers.clear()
            }
        }
    }

    private val activeSessions = ConcurrentHashMap.newKeySet<SandboxSession>()
    // quickjs-kt caches a process-global JNI env slot cleared on QuickJs.close(), so runtimes
    // must be serialized. Placing the lock outside withTimeout ensures queued plugins get their
    // full execution budget instead of timing out while waiting for an earlier plugin.
    private val sandboxMutex = Mutex()

    fun cancelPlugin(pluginId: String) {
        if (pluginId.isBlank()) return
        for (session in activeSessions) {
            if (session.pluginId == pluginId) {
                session.cancel("Plugin '$pluginId' was disabled or removed")
            }
        }
    }

    fun cancelAll() {
        for (session in activeSessions) {
            session.cancel("Plugin sandbox shutdown")
        }
    }

    internal fun activeTimerCountForTests(): Int = activeSessions.sumOf { it.activeTimers.size }

    private fun buildOkHttpClient(timeoutMs: Long): OkHttpClient =
        if (PluginSecurity.allowLoopbackForTests) {
            HttpClients.externalClientForTests(
                dns = okhttp3.Dns.SYSTEM,
                allowLoopbackHttp = true,
                timeoutSeconds = (timeoutMs / 1000L).coerceIn(2L, 30L),
            )
        } else {
            HttpClients.safePublicPluginClient(timeoutMs)
        }

    suspend fun evaluateJson(
        script: String,
        timeoutMs: Long = PluginSecurity.DEFAULT_TIMEOUT_MS,
        extraPrelude: String = "",
        pluginId: String = "",
    ): String {
        val safeTimeout = PluginSecurity.sanitizeTimeoutMs(timeoutMs)
        val deadlineAt = System.currentTimeMillis() + safeTimeout
        val session = SandboxSession(pluginId = pluginId)
        activeSessions.add(session)
        return try {
            withTimeout(safeTimeout) {
                sandboxMutex.withLock {
                    val remaining = (deadlineAt - System.currentTimeMillis()).coerceAtLeast(100L)
                    val executor = Executors.newSingleThreadExecutor { r ->
                        Thread(r, "aurora-plugin-qjs").apply { isDaemon = true }
                    }
                    val dispatcher = executor.asCoroutineDispatcher()
                    try {
                        withTimeout(remaining) {
                            withContext(dispatcher) {
                                val qjs = QuickJs.create(dispatcher)
                                qjs.memoryLimit = 32L * 1024L * 1024L
                                qjs.maxStackSize = 1024L * 1024L
                                try {
                                    installHostBridge(qjs, remaining, session)
                                    qjs.function("__aurora_resolve") { args ->
                                        session.resultDeferred.complete(args.getOrNull(0)?.toString().orEmpty())
                                        Unit
                                    }
                                    qjs.function("__aurora_reject") { args ->
                                        session.resultDeferred.completeExceptionally(
                                            IllegalStateException(PluginSecurity.redact(args.getOrNull(0)?.toString().orEmpty())),
                                        )
                                        Unit
                                    }
                                    qjs.evaluate<Any?>(SANDBOX_PRELUDE)
                                    if (extraPrelude.isNotBlank()) {
                                        qjs.evaluate<Any?>(extraPrelude)
                                    }
                                    val driver = """
                                        const __aurora_escape_ascii = (s) => String(s).replace(/[\u0080-\uffff]/g, (c) => "\\u" + c.charCodeAt(0).toString(16).padStart(4, "0"));
                                        const __aurora_task = $script
                                        Promise.resolve(__aurora_task).then(
                                          (val) => {
                                            const raw = typeof val === "string" ? val : JSON.stringify(val === undefined ? null : val);
                                            __aurora_resolve(__aurora_escape_ascii(raw));
                                          },
                                          (err) => __aurora_reject(err && err.message ? String(err.message) : String(err))
                                        );
                                    """.trimIndent()
                                    qjs.evaluate<Any?>(driver)
                                    session.resultDeferred.await()
                                } finally {
                                    session.cancel()
                                    try { qjs.close() } catch (e: Exception) {
                                        DiagLogger.warn("PluginSandbox", "QuickJs close failed", e)
                                    }
                                }
                            }
                        }
                    } finally {
                        session.cancel()
                        try { dispatcher.close() } catch (e: Exception) {
                            DiagLogger.warn("PluginSandbox", "Dispatcher close failed", e)
                        }
                        try { executor.shutdownNow() } catch (e: Exception) {
                            DiagLogger.warn("PluginSandbox", "Executor shutdown failed", e)
                        }
                    }
                }
            }
        } finally {
            session.cancel()
            activeSessions.remove(session)
        }
    }

    private fun installHostBridge(qjs: QuickJs, parentTimeoutMs: Long, session: SandboxSession) {
        qjs.function("__aurora_log") { args ->
            val level = args.getOrNull(0)?.toString().orEmpty().uppercase()
            val message = PluginSecurity.redact(args.getOrNull(1)?.toString().orEmpty().take(512))
            when (level) {
                "ERROR" -> DiagLogger.warn("PluginJS", message)
                "WARN" -> DiagLogger.warn("PluginJS", message)
                else -> DiagLogger.diag("PluginJS", message)
            }
            Unit
        }

        qjs.asyncFunction("__aurora_wait_timer") { args ->
            val timerId = args.getOrNull(0)?.toString()?.toIntOrNull() ?: return@asyncFunction "0"
            val rawDelay = args.getOrNull(1)?.toString()?.toDoubleOrNull()
            val safeDelay = if (rawDelay == null || rawDelay.isNaN() || rawDelay.isInfinite() || rawDelay < 0.0) {
                0L
            } else {
                rawDelay.toLong().coerceIn(0L, MAX_TIMER_DELAY_MS)
            }
            if (session.closed.get() || session.activeTimers.size >= MAX_ACTIVE_TIMERS) {
                return@asyncFunction "0"
            }
            val job = coroutineContext[Job]
            if (job != null) {
                session.activeTimers[timerId] = job
            }
            try {
                if (safeDelay > 0L) {
                    delay(safeDelay)
                }
                if (session.closed.get()) "0" else "1"
            } catch (_: CancellationException) {
                "0"
            } finally {
                if (job != null) {
                    session.activeTimers.remove(timerId, job)
                }
            }
        }

        qjs.function("__aurora_cancel_timer") { args ->
            val timerId = args.getOrNull(0)?.toString()?.toIntOrNull() ?: return@function Unit
            session.activeTimers.remove(timerId)?.cancel()
            Unit
        }

        qjs.function("__aurora_crypto") { args ->
            val op = args.getOrNull(0)?.toString().orEmpty()
            val p1 = args.getOrNull(1)?.toString().orEmpty()
            val p2 = args.getOrNull(2)?.toString().orEmpty()
            val p3 = args.getOrNull(3)?.toString().orEmpty()
            val p4 = args.getOrNull(4)?.toString().orEmpty()
            executeCrypto(op, p1, p2, p3, p4)
        }

        qjs.asyncFunction("__aurora_http") { args ->
            val reqJson = args.getOrNull(0)?.toString().orEmpty()
            withContext(Dispatchers.IO) {
                executeHttp(reqJson, parentTimeoutMs)
            }
        }

        val htmlNodes = HashMap<Int, Element>()
        var nextNodeId = 1
        fun registerNode(el: Element): Int {
            if (htmlNodes.size >= MAX_HTML_NODES) {
                throw SecurityException("Plugin HTML DOM node limit exceeded ($MAX_HTML_NODES)")
            }
            val id = nextNodeId++
            htmlNodes[id] = el
            return id
        }

        qjs.function("__aurora_html") { args ->
            val op = args.getOrNull(0)?.toString().orEmpty()
            val id = args.getOrNull(1)?.toString()?.toIntOrNull() ?: 0
            val a1 = args.getOrNull(2)?.toString().orEmpty()
            when (op) {
                "load" -> {
                    val doc = Jsoup.parse(a1)
                    registerNode(doc).toString()
                }
                "select" -> {
                    val base = htmlNodes[id] ?: return@function "[]"
                    val matched = runCatching { base.select(a1) }.getOrNull() ?: return@function "[]"
                    matched.joinToString(",", "[", "]") { registerNode(it).toString() }
                }
                "text" -> htmlNodes[id]?.text().orEmpty()
                "html" -> htmlNodes[id]?.html().orEmpty()
                "outerHtml" -> htmlNodes[id]?.outerHtml().orEmpty()
                "hasAttr" -> if (htmlNodes[id]?.hasAttr(a1) == true) "1" else "0"
                "attr" -> htmlNodes[id]?.attr(a1).orEmpty()
                "tag" -> htmlNodes[id]?.tagName().orEmpty()
                "parent" -> htmlNodes[id]?.parent()?.let { registerNode(it).toString() }.orEmpty()
                "children" -> {
                    val el = htmlNodes[id] ?: return@function "[]"
                    val kids = if (a1.isBlank()) el.children() else el.children().select(a1)
                    kids.joinToString(",", "[", "]") { registerNode(it).toString() }
                }
                "next" -> htmlNodes[id]?.nextElementSibling()?.let { registerNode(it).toString() }.orEmpty()
                "prev" -> htmlNodes[id]?.previousElementSibling()?.let { registerNode(it).toString() }.orEmpty()
                else -> ""
            }
        }
    }

    private suspend fun executeHttp(reqJson: String, parentTimeoutMs: Long): String {
        val obj = runCatching { json.parseToJsonElement(reqJson).jsonObject }.getOrNull()
            ?: throw IllegalArgumentException("Invalid HTTP request payload")
        val rawUrl = obj["url"]?.jsonPrimitive?.content.orEmpty()
        var currentUri: URI = PluginSecurity.validateUrl(rawUrl)
        val initialUri: URI = currentUri
        val method = obj["method"]?.jsonPrimitive?.content?.uppercase()?.ifBlank { "GET" } ?: "GET"
        if (method !in setOf("GET", "POST", "PUT", "DELETE", "HEAD", "PATCH", "OPTIONS")) {
            throw IllegalArgumentException("Unsupported HTTP method: $method")
        }
        val reqTimeout = PluginSecurity.sanitizeTimeoutMs(
            obj["timeout"]?.jsonPrimitive?.longOrNull?.coerceAtMost(parentTimeoutMs) ?: parentTimeoutMs,
        )
        val bodyStr = obj["body"]?.takeIf { it !is JsonNull }?.jsonPrimitive?.content
        val bodyBase64 = obj["bodyBase64"]?.takeIf { it !is JsonNull }?.jsonPrimitive?.content
        val bodyBytes = when {
            bodyBase64 != null -> Base64.getDecoder().decode(bodyBase64)
            bodyStr != null -> bodyStr.toByteArray(StandardCharsets.UTF_8)
            else -> null
        }
        val headersObj = obj["headers"]?.takeIf { it is JsonObject }?.jsonObject
        val customHeaders = ArrayList<Pair<String, String>>()
        var hasUserAgent = false
        headersObj?.forEach { (k, v) ->
            val key = k.trim()
            val value = v.jsonPrimitive.content
            if (key.isNotEmpty() &&
                !key.equals("host", ignoreCase = true) &&
                !key.equals("content-length", ignoreCase = true) &&
                !key.equals("accept-encoding", ignoreCase = true)
            ) {
                if (key.equals("user-agent", ignoreCase = true)) hasUserAgent = true
                customHeaders += key to value
            }
        }

        return withTimeout(reqTimeout) {
            val client = buildOkHttpClient(reqTimeout)
            var activeMethod = method
            var activeBody = bodyBytes
            var finalResp: Response? = null
            try {
                for (hop in 0..5) {
                    val crossOrigin = hop > 0 && !isSameOrigin(initialUri, currentUri)
                    val builder = Request.Builder().url(currentUri.toASCIIString())
                    var contentTypeHeader: String? = null
                    for ((key, value) in customHeaders) {
                        if (crossOrigin && key.lowercase() in HttpClients.SENSITIVE_HEADERS) {
                            continue
                        }
                        if (key.equals("content-type", ignoreCase = true)) contentTypeHeader = value
                        runCatching { builder.header(key, value) }
                    }
                    builder.header("Accept-Encoding", "gzip, deflate")
                    if (!hasUserAgent) {
                        builder.header("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AuroraMusic/1.0")
                    }
                    val reqBody = activeBody?.toRequestBody(contentTypeHeader?.toMediaTypeOrNull())
                        ?: if (activeMethod in setOf("POST", "PUT", "PATCH")) ByteArray(0).toRequestBody(null) else null
                    when (activeMethod) {
                        "GET" -> builder.get()
                        "HEAD" -> builder.head()
                        "DELETE" -> if (reqBody != null) builder.delete(reqBody) else builder.delete()
                        else -> builder.method(activeMethod, reqBody)
                    }
                    val call = client.newCall(builder.build())
                    val candidate = kotlinx.coroutines.suspendCancellableCoroutine<Response> { cont ->
                        cont.invokeOnCancellation { call.cancel() }
                        call.enqueue(object : okhttp3.Callback {
                            override fun onFailure(call: okhttp3.Call, e: java.io.IOException) {
                                if (cont.isActive) cont.resumeWith(Result.failure(e))
                            }

                            override fun onResponse(call: okhttp3.Call, response: Response) {
                                if (cont.isActive) {
                                    cont.resumeWith(Result.success(response))
                                } else {
                                    response.close()
                                }
                            }
                        })
                    }
                    val status = candidate.code
                    if (status in setOf(301, 302, 303, 307, 308)) {
                        val location = candidate.header("Location").orEmpty()
                        candidate.close()
                        if (location.isBlank() || hop == 5) {
                            throw IllegalStateException("Redirect failed or exceeded max hops (HTTP $status)")
                        }
                        val nextUri = currentUri.resolve(location)
                        if (currentUri.scheme.equals("https", ignoreCase = true) &&
                            !nextUri.scheme.equals("https", ignoreCase = true)
                        ) {
                            throw SecurityException("Blocked HTTPS-to-HTTP downgrade redirect in plugin sandbox")
                        }
                        currentUri = PluginSecurity.validateUrl(nextUri.toString())
                        if (status == 303 || ((status == 301 || status == 302) && activeMethod == "POST")) {
                            activeMethod = "GET"
                            activeBody = null
                        }
                        continue
                    }
                    finalResp = candidate
                    break
                }
                val resp = finalResp ?: throw IllegalStateException("No HTTP response received")
                resp.use { r ->
                    val rawStream = r.body?.byteStream() ?: java.io.ByteArrayInputStream(ByteArray(0))
                    val contentEncoding = r.header("Content-Encoding").orEmpty().lowercase()
                    val readJob = kotlin.coroutines.coroutineContext[Job]
                    val rawCloseHandle = readJob?.invokeOnCompletion { cause ->
                        if (cause != null) {
                            try {
                                rawStream.close()
                            } catch (e: Exception) {
                                DiagLogger.warnThrottled("plugin-stream-close", "PluginSandbox", "Close raw stream on cancel failed", e)
                            }
                        }
                    }
                    val bytes = try {
                        val decodedStream: InputStream = when {
                            contentEncoding.contains("gzip") -> GZIPInputStream(rawStream)
                            contentEncoding.contains("deflate") -> InflaterInputStream(rawStream)
                            else -> rawStream
                        }
                        readBoundedCancellable(decodedStream, rawStream, PluginSecurity.MAX_RESPONSE_BYTES)
                    } finally {
                        rawCloseHandle?.dispose()
                    }
                    val respHeaders = buildJsonObject {
                        r.headers.toMultimap().forEach { (k, vals) ->
                            val lk = k.lowercase()
                            if (lk == "set-cookie") {
                                put(lk, kotlinx.serialization.json.JsonArray(vals.map { kotlinx.serialization.json.JsonPrimitive(it) }))
                            } else {
                                put(lk, vals.joinToString(", "))
                            }
                        }
                    }
                    val wantBinary = obj["responseType"]?.jsonPrimitive?.content.equals("arraybuffer", ignoreCase = true)
                    val text = if (wantBinary) "" else PluginSecurity.decodeUtf8Safe(bytes)
                    val b64 = if (wantBinary) Base64.getEncoder().encodeToString(bytes) else ""
                    buildJsonObject {
                        put("status", r.code)
                        put("statusText", r.message)
                        put("headers", respHeaders)
                        put("text", text)
                        put("bodyBase64", b64)
                    }.toString()
                }
            } catch (cancel: CancellationException) {
                finalResp?.close()
                throw cancel
            }
        }
    }

    private suspend fun readBoundedCancellable(
        stream: InputStream,
        rawStream: InputStream,
        maxBytes: Int,
    ): ByteArray {
        val job = kotlin.coroutines.coroutineContext[Job]
        val handle = job?.invokeOnCompletion {
            if (it != null) {
                runCatching { rawStream.close() }
                runCatching { stream.close() }
            }
        }
        return try {
            stream.use { input ->
                val out = ByteArrayOutputStream()
                val buf = ByteArray(8192)
                var total = 0
                while (true) {
                    kotlin.coroutines.coroutineContext.ensureActive()
                    val read = input.read(buf)
                    if (read < 0) break
                    total += read
                    if (total > maxBytes) {
                        throw SecurityException("Plugin HTTP response exceeded ${maxBytes / (1024 * 1024)} MiB limit")
                    }
                    out.write(buf, 0, read)
                }
                out.toByteArray()
            }
        } finally {
            handle?.dispose()
        }
    }

    private fun executeCrypto(op: String, p1: String, p2: String, p3: String, p4: String): String {
        return when (op) {
            "b64_encode" -> Base64.getEncoder().encodeToString(p1.toByteArray(StandardCharsets.UTF_8))
            "b64_decode" -> String(Base64.getDecoder().decode(p1.replace(Regex("\\s+"), "")), StandardCharsets.UTF_8)
            "hex_encode" -> p1.toByteArray(StandardCharsets.UTF_8).toHex()
            "hex_decode" -> String(p1.fromHex(), StandardCharsets.UTF_8)
            "latin1_encode" -> p1.toByteArray(StandardCharsets.ISO_8859_1).toHex()
            "latin1_decode" -> String(p1.fromHex(), StandardCharsets.ISO_8859_1)
            "b64_to_hex" -> Base64.getDecoder().decode(p1.replace(Regex("\\s+"), "")).toHex()
            "hex_to_b64" -> Base64.getEncoder().encodeToString(p1.fromHex())
            "md5" -> hashHex("MD5", decodeInput(p1, p2))
            "sha1" -> hashHex("SHA-1", decodeInput(p1, p2))
            "sha256" -> hashHex("SHA-256", decodeInput(p1, p2))
            "sha512" -> hashHex("SHA-512", decodeInput(p1, p2))
            "hmac_md5" -> hmacHex("HmacMD5", p1, p2)
            "hmac_sha1" -> hmacHex("HmacSHA1", p1, p2)
            "hmac_sha256" -> hmacHex("HmacSHA256", p1, p2)
            "random_bytes" -> {
                val len = p1.toIntOrNull()?.coerceIn(1, 1024) ?: 16
                val bytes = ByteArray(len)
                secureRandom.nextBytes(bytes)
                Base64.getEncoder().encodeToString(bytes)
            }
            "aes_encrypt" -> {
                // p1 = dataBase64, p2 = keyBase64, p3 = ivBase64 (empty for ECB), p4 = mode or "mode|padding"
                val data = Base64.getDecoder().decode(p1)
                val key = Base64.getDecoder().decode(p2)
                val parts = p4.lowercase().split("|")
                val mode = if (parts.getOrNull(0) == "ecb" || p3.isEmpty()) "ECB" else "CBC"
                val pad = if (parts.getOrNull(1) == "nopadding") "NoPadding" else "PKCS5Padding"
                val cipher = Cipher.getInstance("AES/$mode/$pad")
                val secretKey = SecretKeySpec(key, "AES")
                if (mode == "CBC") {
                    cipher.init(Cipher.ENCRYPT_MODE, secretKey, IvParameterSpec(Base64.getDecoder().decode(p3)))
                } else {
                    cipher.init(Cipher.ENCRYPT_MODE, secretKey)
                }
                Base64.getEncoder().encodeToString(cipher.doFinal(data))
            }
            "aes_decrypt" -> {
                val data = Base64.getDecoder().decode(p1)
                val key = Base64.getDecoder().decode(p2)
                val parts = p4.lowercase().split("|")
                val mode = if (parts.getOrNull(0) == "ecb" || p3.isEmpty()) "ECB" else "CBC"
                val pad = if (parts.getOrNull(1) == "nopadding") "NoPadding" else "PKCS5Padding"
                val cipher = Cipher.getInstance("AES/$mode/$pad")
                val secretKey = SecretKeySpec(key, "AES")
                if (mode == "CBC") {
                    cipher.init(Cipher.DECRYPT_MODE, secretKey, IvParameterSpec(Base64.getDecoder().decode(p3)))
                } else {
                    cipher.init(Cipher.DECRYPT_MODE, secretKey)
                }
                Base64.getEncoder().encodeToString(cipher.doFinal(data))
            }
            "rsa_encrypt" -> {
                // p1 = dataBase64, p2 = PEM public key, p3 = padding ("nopadding" | "pkcs1")
                val data = Base64.getDecoder().decode(p1)
                val pem = p2
                    .replace("-----BEGIN PUBLIC KEY-----", "")
                    .replace("-----END PUBLIC KEY-----", "")
                    .replace(Regex("\\s+"), "")
                val keyBytes = Base64.getDecoder().decode(pem)
                val pubKey = java.security.KeyFactory.getInstance("RSA")
                    .generatePublic(java.security.spec.X509EncodedKeySpec(keyBytes))
                val transform = if (p3.equals("nopadding", ignoreCase = true)) "RSA/ECB/NoPadding" else "RSA/ECB/PKCS1Padding"
                val cipher = Cipher.getInstance(transform)
                cipher.init(Cipher.ENCRYPT_MODE, pubKey)
                Base64.getEncoder().encodeToString(cipher.doFinal(data))
            }
            "zlib_inflate" -> {
                val input = Base64.getDecoder().decode(p1)
                val inflater = Inflater()
                try {
                    inflater.setInput(input)
                    val out = ByteArrayOutputStream()
                    val buf = ByteArray(4096)
                    var total = 0
                    while (!inflater.finished()) {
                        val n = inflater.inflate(buf)
                        if (n == 0) {
                            if (inflater.needsInput() || inflater.needsDictionary()) break
                        }
                        total += n
                        if (total > PluginSecurity.MAX_RESPONSE_BYTES) {
                            throw SecurityException("zlib inflate limit exceeded")
                        }
                        out.write(buf, 0, n)
                    }
                    Base64.getEncoder().encodeToString(out.toByteArray())
                } finally {
                    inflater.end()
                }
            }
            "zlib_deflate" -> {
                val input = Base64.getDecoder().decode(p1)
                val deflater = Deflater()
                try {
                    deflater.setInput(input)
                    deflater.finish()
                    val out = ByteArrayOutputStream()
                    val buf = ByteArray(4096)
                    while (!deflater.finished()) {
                        val n = deflater.deflate(buf)
                        if (n == 0) break
                        out.write(buf, 0, n)
                    }
                    Base64.getEncoder().encodeToString(out.toByteArray())
                } finally {
                    deflater.end()
                }
            }
            else -> throw IllegalArgumentException("Unsupported crypto op: $op")
        }
    }

    private fun decodeInput(value: String, encoding: String): ByteArray = when (encoding.lowercase()) {
        "base64" -> Base64.getDecoder().decode(value)
        "hex" -> value.fromHex()
        else -> value.toByteArray(StandardCharsets.UTF_8)
    }

    private fun hashHex(algo: String, bytes: ByteArray): String =
        MessageDigest.getInstance(algo).digest(bytes).toHex()

    private fun hmacHex(algo: String, data: String, key: String): String {
        val mac = Mac.getInstance(algo)
        mac.init(SecretKeySpec(key.toByteArray(StandardCharsets.UTF_8), algo))
        return mac.doFinal(data.toByteArray(StandardCharsets.UTF_8)).toHex()
    }

    private fun ByteArray.toHex(): String {
        val chars = CharArray(size * 2)
        val digits = "0123456789abcdef"
        for (i in indices) {
            val v = this[i].toInt() and 0xFF
            chars[i * 2] = digits[v ushr 4]
            chars[i * 2 + 1] = digits[v and 0x0F]
        }
        return String(chars)
    }

    private fun String.fromHex(): ByteArray {
        val clean = trim()
        require(clean.length % 2 == 0) { "Invalid hex length" }
        return ByteArray(clean.length / 2) { i ->
            clean.substring(i * 2, i * 2 + 2).toInt(16).toByte()
        }
    }

    /**
     * Pure JS polyfill prelude injected into every QuickJS sandbox.
     * Provides Buffer, console, URLSearchParams, atob/btoa, and a safe virtual require()
     * covering axios, crypto-js, qs, he, and dayjs while blocking all OS/FS/process modules.
     */
    private val SANDBOX_PRELUDE = """
        (function() {
          const g = globalThis;
          g.window = g;
          g.self = g;
          g.global = g;

          function __safeFormatArg(x) {
            if (typeof x === "string") return x;
            try { return JSON.stringify(x); } catch (_) { return String(x); }
          }
          g.console = {
            log: (...a) => __aurora_log("DIAG", a.map(__safeFormatArg).join(" ")),
            info: (...a) => __aurora_log("DIAG", a.map(__safeFormatArg).join(" ")),
            debug: (...a) => __aurora_log("DIAG", a.map(__safeFormatArg).join(" ")),
            warn: (...a) => __aurora_log("WARN", a.map(__safeFormatArg).join(" ")),
            error: (...a) => __aurora_log("ERROR", a.map(__safeFormatArg).join(" ")),
            group: (...a) => { if (a.length) __aurora_log("DIAG", a.map(__safeFormatArg).join(" ")); },
            groupCollapsed: (...a) => { if (a.length) __aurora_log("DIAG", a.map(__safeFormatArg).join(" ")); },
            groupEnd: () => {},
            time: () => {},
            timeEnd: () => {},
            timeLog: () => {},
            dir: (...a) => __aurora_log("DIAG", a.map(__safeFormatArg).join(" ")),
            table: (...a) => __aurora_log("DIAG", a.map(__safeFormatArg).join(" ")),
            trace: (...a) => __aurora_log("DIAG", a.map(__safeFormatArg).join(" ")),
            assert: (cond, ...a) => { if (!cond) __aurora_log("WARN", a.map(__safeFormatArg).join(" ")); },
            count: () => {},
            countReset: () => {},
            clear: () => {},
          };

          if (typeof g.queueMicrotask !== "function") {
            g.queueMicrotask = function(fn) {
              if (typeof fn !== "function") {
                throw new TypeError("queueMicrotask callback must be a function");
              }
              Promise.resolve().then(() => fn());
            };
          }

          const __auroraTimers = new Map();
          let __auroraNextTimerId = 1;
          const __AURORA_MAX_TIMERS = 128;

          function __normalizeTimerDelay(delay) {
            const n = Number(delay);
            if (!Number.isFinite(n) || n < 0) return 0;
            return Math.min(Math.floor(n), 60000);
          }

          function __scheduleTimer(isInterval, fn, delay, args) {
            if (typeof fn !== "function") {
              throw new TypeError("Timer callback must be a function");
            }
            if (__auroraTimers.size >= __AURORA_MAX_TIMERS) {
              throw new Error("Active timer limit exceeded in Aurora plugin sandbox");
            }
            const id = __auroraNextTimerId++;
            const ms = __normalizeTimerDelay(delay);
            const entry = { active: true, isInterval };
            __auroraTimers.set(id, entry);

            const tick = () => {
              __aurora_wait_timer(id, ms).then((fired) => {
                if (fired !== "1" || !entry.active) {
                  __auroraTimers.delete(id);
                  return;
                }
                if (!isInterval) {
                  entry.active = false;
                  __auroraTimers.delete(id);
                }
                try {
                  fn(...args);
                } catch (err) {
                  __aurora_log("WARN", "Timer callback error: " + (err && err.message ? err.message : String(err)));
                }
                if (isInterval && entry.active) {
                  tick();
                }
              }, () => {
                entry.active = false;
                __auroraTimers.delete(id);
              });
            };
            tick();
            return id;
          }

          g.setTimeout = function(fn, delay, ...args) {
            return __scheduleTimer(false, fn, delay, args);
          };
          g.clearTimeout = function(id) {
            const numId = Number(id);
            const entry = __auroraTimers.get(numId);
            if (entry) {
              entry.active = false;
              __auroraTimers.delete(numId);
            }
            if (Number.isFinite(numId)) {
              __aurora_cancel_timer(numId);
            }
          };
          g.setInterval = function(fn, delay, ...args) {
            return __scheduleTimer(true, fn, delay, args);
          };
          g.clearInterval = function(id) {
            g.clearTimeout(id);
          };

          g.atob = (s) => __aurora_crypto("b64_decode", String(s || ""), "", "", "");
          g.btoa = (s) => __aurora_crypto("b64_encode", String(s || ""), "", "", "");

          class AuroraBuffer {
            constructor(b64) {
              this._b64 = String(b64 || "");
              this._isAuroraBuffer = true;
            }
            get length() {
              if (!this._b64) return 0;
              return __aurora_crypto("b64_to_hex", this._b64, "", "", "").length / 2;
            }
            static isBuffer(x) { return !!(x && x._isAuroraBuffer); }
            static byteLength(input, encoding) {
              return AuroraBuffer.from(input, encoding).length;
            }
            static from(input, encoding) {
              if (AuroraBuffer.isBuffer(input)) return new AuroraBuffer(input._b64);
              const enc = String(encoding || "utf8").toLowerCase();
              if (typeof input === "string") {
                if (enc === "base64") return new AuroraBuffer(input);
                if (enc === "hex") return new AuroraBuffer(__aurora_crypto("hex_to_b64", input, "", "", ""));
                return new AuroraBuffer(__aurora_crypto("b64_encode", input, "", "", ""));
              }
              if (Array.isArray(input) || input instanceof Uint8Array) {
                let hex = "";
                for (let i = 0; i < input.length; i++) {
                  hex += (input[i] & 0xff).toString(16).padStart(2, "0");
                }
                return new AuroraBuffer(__aurora_crypto("hex_to_b64", hex, "", "", ""));
              }
              return new AuroraBuffer("");
            }
            static alloc(size) {
              const hex = "00".repeat(Math.max(0, Number(size) || 0));
              return new AuroraBuffer(__aurora_crypto("hex_to_b64", hex, "", "", ""));
            }
            static concat(list) {
              const hex = (list || []).map(b => AuroraBuffer.from(b).toString("hex")).join("");
              return new AuroraBuffer(__aurora_crypto("hex_to_b64", hex, "", "", ""));
            }
            toString(encoding) {
              const enc = String(encoding || "utf8").toLowerCase();
              if (enc === "base64") return this._b64;
              if (enc === "hex") return __aurora_crypto("b64_to_hex", this._b64, "", "", "");
              return __aurora_crypto("b64_decode", this._b64, "", "", "");
            }
          }
          g.Buffer = AuroraBuffer;

          class AuroraTextEncoder {
            constructor() { this.encoding = "utf-8"; }
            encode(input) {
              const str = String(input === undefined ? "" : input);
              const bytes = [];
              for (let i = 0; i < str.length; i++) {
                let code = str.charCodeAt(i);
                if (code >= 0xd800 && code <= 0xdbff && i + 1 < str.length) {
                  const next = str.charCodeAt(i + 1);
                  if (next >= 0xdc00 && next <= 0xdfff) {
                    code = ((code - 0xd800) << 10) + (next - 0xdc00) + 0x10000;
                    i++;
                  }
                }
                if (code <= 0x7f) {
                  bytes.push(code);
                } else if (code <= 0x7ff) {
                  bytes.push(0xc0 | (code >> 6), 0x80 | (code & 0x3f));
                } else if (code <= 0xffff) {
                  bytes.push(0xe0 | (code >> 12), 0x80 | ((code >> 6) & 0x3f), 0x80 | (code & 0x3f));
                } else {
                  bytes.push(
                    0xf0 | (code >> 18),
                    0x80 | ((code >> 12) & 0x3f),
                    0x80 | ((code >> 6) & 0x3f),
                    0x80 | (code & 0x3f)
                  );
                }
              }
              return new Uint8Array(bytes);
            }
          }
          class AuroraTextDecoder {
            constructor(label) {
              this.encoding = String(label || "utf-8").toLowerCase();
            }
            decode(input) {
              if (input === undefined || input === null) return "";
              let bytes;
              if (input instanceof Uint8Array) bytes = input;
              else if (ArrayBuffer.isView(input)) bytes = new Uint8Array(input.buffer, input.byteOffset, input.byteLength);
              else if (input instanceof ArrayBuffer) bytes = new Uint8Array(input);
              else if (AuroraBuffer.isBuffer(input)) return input.toString("utf8");
              else if (Array.isArray(input)) bytes = new Uint8Array(input);
              else return "";
              let out = "";
              let i = 0;
              while (i < bytes.length) {
                const b0 = bytes[i++];
                if (b0 < 0x80) {
                  out += String.fromCharCode(b0);
                } else if ((b0 & 0xe0) === 0xc0 && i < bytes.length) {
                  const b1 = bytes[i++];
                  out += String.fromCharCode(((b0 & 0x1f) << 6) | (b1 & 0x3f));
                } else if ((b0 & 0xf0) === 0xe0 && i + 1 < bytes.length) {
                  const b1 = bytes[i++];
                  const b2 = bytes[i++];
                  out += String.fromCharCode(((b0 & 0x0f) << 12) | ((b1 & 0x3f) << 6) | (b2 & 0x3f));
                } else if ((b0 & 0xf8) === 0xf0 && i + 2 < bytes.length) {
                  const b1 = bytes[i++];
                  const b2 = bytes[i++];
                  const b3 = bytes[i++];
                  let cp = ((b0 & 0x07) << 18) | ((b1 & 0x3f) << 12) | ((b2 & 0x3f) << 6) | (b3 & 0x3f);
                  cp -= 0x10000;
                  out += String.fromCharCode(0xd800 + (cp >> 10), 0xdc00 + (cp & 0x3ff));
                } else {
                  out += "\ufffd";
                }
              }
              return out;
            }
          }
          if (typeof g.TextEncoder !== "function") g.TextEncoder = AuroraTextEncoder;
          if (typeof g.TextDecoder !== "function") g.TextDecoder = AuroraTextDecoder;

          class SimpleURLSearchParams {
            constructor(init) {
              this._pairs = [];
              if (typeof init === "string") {
                const s = init.startsWith("?") ? init.slice(1) : init;
                if (s) {
                  for (const part of s.split("&")) {
                    const idx = part.indexOf("=");
                    if (idx >= 0) this._pairs.push([decodeURIComponent(part.slice(0, idx).replace(/\+/g, " ")), decodeURIComponent(part.slice(idx + 1).replace(/\+/g, " "))]);
                    else this._pairs.push([decodeURIComponent(part.replace(/\+/g, " ")), ""]);
                  }
                }
              } else if (init instanceof SimpleURLSearchParams) {
                this._pairs = init._pairs.map(([k, v]) => [k, v]);
              } else if (Array.isArray(init)) {
                for (const pair of init) {
                  if (Array.isArray(pair) && pair.length >= 2) this._pairs.push([String(pair[0]), String(pair[1])]);
                }
              } else if (init && typeof init === "object") {
                for (const k of Object.keys(init)) {
                  if (init[k] !== undefined && init[k] !== null) this._pairs.push([k, String(init[k])]);
                }
              }
            }
            append(k, v) { this._pairs.push([String(k), String(v)]); }
            delete(k) { const key = String(k); this._pairs = this._pairs.filter(p => p[0] !== key); }
            set(k, v) { const key = String(k); this._pairs = this._pairs.filter(p => p[0] !== key); this._pairs.push([key, String(v)]); }
            has(k) { const key = String(k); return this._pairs.some(p => p[0] === key); }
            get(k) { const key = String(k); const f = this._pairs.find(p => p[0] === key); return f ? f[1] : null; }
            getAll(k) { const key = String(k); return this._pairs.filter(p => p[0] === key).map(p => p[1]); }
            entries() { return this._pairs[Symbol.iterator](); }
            keys() { return this._pairs.map(p => p[0])[Symbol.iterator](); }
            values() { return this._pairs.map(p => p[1])[Symbol.iterator](); }
            forEach(fn, thisArg) { for (const [k, v] of this._pairs) fn.call(thisArg, v, k, this); }
            [Symbol.iterator]() { return this.entries(); }
            toString() { return this._pairs.map(([k, v]) => encodeURIComponent(k) + "=" + encodeURIComponent(v)).join("&"); }
          }
          g.URLSearchParams = SimpleURLSearchParams;

          class AuroraURL {
            constructor(input, base) {
              let raw = String(input || "").trim();
              if (base !== undefined && base !== null && !/^[a-zA-Z][a-zA-Z0-9+.-]*:/.test(raw)) {
                const b = base instanceof AuroraURL ? base : new AuroraURL(String(base));
                if (raw.startsWith("//")) {
                  raw = b.protocol + raw;
                } else if (raw.startsWith("/")) {
                  raw = b.origin + raw;
                } else if (raw.startsWith("?")) {
                  raw = b.origin + b.pathname + raw;
                } else if (raw.startsWith("#")) {
                  raw = b.origin + b.pathname + b.search + raw;
                } else {
                  const dir = b.pathname.replace(/[^\/]*$/, "");
                  raw = b.origin + dir + raw;
                }
              }
              const m = raw.match(/^([a-zA-Z][a-zA-Z0-9+.-]*:)\/\/([^\/?#]+)([^?#]*)(\?[^#]*)?(#.*)?$/);
              if (!m) {
                throw new TypeError("Invalid URL: " + raw);
              }
              this.protocol = m[1].toLowerCase();
              this.host = m[2];
              const hostMatch = this.host.match(/^(\[[^\]]+\]|[^:]+)(?::(\d+))?$/);
              this.hostname = hostMatch ? hostMatch[1] : this.host;
              this.port = hostMatch && hostMatch[2] ? hostMatch[2] : "";
              this.origin = this.protocol + "//" + this.host;
              this.pathname = m[3] || "/";
              this.searchParams = new SimpleURLSearchParams(m[4] || "");
              this.hash = m[5] || "";
            }
            get search() {
              const qs = this.searchParams.toString();
              return qs ? "?" + qs : "";
            }
            set search(val) {
              this.searchParams = new SimpleURLSearchParams(String(val || ""));
            }
            get href() {
              return this.origin + this.pathname + this.search + this.hash;
            }
            toString() { return this.href; }
            toJSON() { return this.href; }
          }
          if (typeof g.URL !== "function") g.URL = AuroraURL;

          function appendQuery(url, params) {
            if (!params || typeof params !== "object") return url;
            const qs = new SimpleURLSearchParams(params).toString();
            if (!qs) return url;
            return url + (url.includes("?") ? "&" : "?") + qs;
          }

          async function auroraAxiosRequest(config) {
            const cfg = typeof config === "string" ? { url: config } : (config || {});
            const method = String(cfg.method || "GET").toUpperCase();
            let url = String(cfg.url || "");
            if (cfg.baseURL && !/^https?:\/\//i.test(url)) {
              url = String(cfg.baseURL).replace(/\/+$/, "") + "/" + url.replace(/^\/+/, "");
            }
            url = appendQuery(url, cfg.params);
            const headers = Object.assign({}, cfg.headers || {});
            let body = undefined;
            if (cfg.data !== undefined && cfg.data !== null) {
              if (typeof cfg.data === "string") {
                body = cfg.data;
              } else if (cfg.data instanceof SimpleURLSearchParams) {
                body = cfg.data.toString();
                if (!headers["Content-Type"] && !headers["content-type"]) {
                  headers["Content-Type"] = "application/x-www-form-urlencoded";
                }
              } else {
                body = JSON.stringify(cfg.data);
                if (!headers["Content-Type"] && !headers["content-type"]) {
                  headers["Content-Type"] = "application/json";
                }
              }
            }
            const rawResp = await __aurora_http(JSON.stringify({
              url,
              method,
              headers,
              body: body === undefined ? null : body,
              timeout: cfg.timeout || 12000,
              responseType: cfg.responseType || ""
            }));
            const resp = JSON.parse(rawResp);
            let data = resp.text;
            if (cfg.responseType === "arraybuffer") {
              data = AuroraBuffer.from(resp.bodyBase64 || "", "base64");
            } else if (cfg.responseType !== "text") {
              try { data = JSON.parse(resp.text); } catch (_) { data = resp.text; }
            }
            const response = {
              data,
              status: resp.status,
              statusText: resp.statusText || "",
              headers: resp.headers || {},
              config: cfg
            };
            const validateStatus = typeof cfg.validateStatus === "function"
              ? cfg.validateStatus
              : (s) => s >= 200 && s < 300;
            if (!validateStatus(resp.status)) {
              const err = new Error("Request failed with status code " + resp.status);
              err.response = response;
              err.status = resp.status;
              err.config = cfg;
              throw err;
            }
            return response;
          }

          const axiosFn = function(config) { return auroraAxiosRequest(config); };
          axiosFn.request = auroraAxiosRequest;
          axiosFn.get = (url, cfg) => auroraAxiosRequest(Object.assign({}, cfg, { url, method: "GET" }));
          axiosFn.delete = (url, cfg) => auroraAxiosRequest(Object.assign({}, cfg, { url, method: "DELETE" }));
          axiosFn.head = (url, cfg) => auroraAxiosRequest(Object.assign({}, cfg, { url, method: "HEAD" }));
          axiosFn.post = (url, data, cfg) => auroraAxiosRequest(Object.assign({}, cfg, { url, data, method: "POST" }));
          axiosFn.put = (url, data, cfg) => auroraAxiosRequest(Object.assign({}, cfg, { url, data, method: "PUT" }));
          axiosFn.create = (defaults) => {
            const defs = defaults || {};
            const mergeCfg = (cfg, extra) => {
              const c = cfg || {};
              return Object.assign({}, defs, c, extra, {
                headers: Object.assign({}, defs.headers || {}, c.headers || {}, (extra && extra.headers) || {})
              });
            };
            const inst = (cfg) => auroraAxiosRequest(mergeCfg(cfg));
            inst.get = (url, cfg) => auroraAxiosRequest(mergeCfg(cfg, { url, method: "GET" }));
            inst.delete = (url, cfg) => auroraAxiosRequest(mergeCfg(cfg, { url, method: "DELETE" }));
            inst.head = (url, cfg) => auroraAxiosRequest(mergeCfg(cfg, { url, method: "HEAD" }));
            inst.post = (url, data, cfg) => auroraAxiosRequest(mergeCfg(cfg, { url, data, method: "POST" }));
            inst.put = (url, data, cfg) => auroraAxiosRequest(mergeCfg(cfg, { url, data, method: "PUT" }));
            inst.request = inst;
            return inst;
          };
          axiosFn.default = axiosFn;

          function wordObj(hex) {
            return {
              _hex: String(hex || ""),
              toString(enc) {
                if (enc === cryptoJs.enc.Base64) return __aurora_crypto("hex_to_b64", this._hex, "", "", "");
                if (enc === cryptoJs.enc.Utf8) return __aurora_crypto("hex_decode", this._hex, "", "", "");
                return this._hex;
              }
            };
          }
          const cryptoJs = {
            enc: {
              Utf8: {
                parse: (s) => wordObj(__aurora_crypto("hex_encode", String(s || ""), "", "", "")),
                stringify: (w) => w ? w.toString(cryptoJs.enc.Utf8) : ""
              },
              Base64: {
                parse: (s) => wordObj(__aurora_crypto("b64_to_hex", String(s || ""), "", "", "")),
                stringify: (w) => w ? w.toString(cryptoJs.enc.Base64) : ""
              },
              Hex: {
                parse: (s) => wordObj(String(s || "")),
                stringify: (w) => w ? w._hex : ""
              },
              Latin1: {
                parse: (s) => wordObj(__aurora_crypto("latin1_encode", String(s || ""), "", "", "")),
                stringify: (w) => w ? __aurora_crypto("latin1_decode", w._hex, "", "", "") : ""
              }
            },
            mode: { CBC: "cbc", ECB: "ecb" },
            pad: { Pkcs7: "pkcs7", NoPadding: "nopadding" },
            MD5: (s) => wordObj(__aurora_crypto("md5", typeof s === "string" ? s : (s && s._hex ? s._hex : String(s)), typeof s === "string" ? "utf8" : "hex", "", "")),
            SHA1: (s) => wordObj(__aurora_crypto("sha1", typeof s === "string" ? s : (s && s._hex ? s._hex : String(s)), typeof s === "string" ? "utf8" : "hex", "", "")),
            SHA256: (s) => wordObj(__aurora_crypto("sha256", typeof s === "string" ? s : (s && s._hex ? s._hex : String(s)), typeof s === "string" ? "utf8" : "hex", "", "")),
            SHA512: (s) => wordObj(__aurora_crypto("sha512", typeof s === "string" ? s : (s && s._hex ? s._hex : String(s)), typeof s === "string" ? "utf8" : "hex", "", "")),
            HmacMD5: (d, k) => wordObj(__aurora_crypto("hmac_md5", String(d), String(k), "", "")),
            HmacSHA1: (d, k) => wordObj(__aurora_crypto("hmac_sha1", String(d), String(k), "", "")),
            HmacSHA256: (d, k) => wordObj(__aurora_crypto("hmac_sha256", String(d), String(k), "", "")),
            AES: {
              encrypt: (data, key, opts) => {
                const dB64 = typeof data === "string" ? __aurora_crypto("b64_encode", data, "", "", "") : __aurora_crypto("hex_to_b64", data._hex, "", "", "");
                const kB64 = typeof key === "string" ? __aurora_crypto("b64_encode", key, "", "", "") : __aurora_crypto("hex_to_b64", key._hex, "", "", "");
                const ivB64 = opts && opts.iv ? (typeof opts.iv === "string" ? __aurora_crypto("b64_encode", opts.iv, "", "", "") : __aurora_crypto("hex_to_b64", opts.iv._hex, "", "", "")) : "";
                const mode = ((opts && opts.mode) || (ivB64 ? "cbc" : "ecb")) + "|" + ((opts && opts.padding) || "pkcs7");
                const outB64 = __aurora_crypto("aes_encrypt", dB64, kB64, ivB64, mode);
                const ct = wordObj(__aurora_crypto("b64_to_hex", outB64, "", "", ""));
                return { ciphertext: ct, toString: (enc) => enc ? ct.toString(enc) : outB64 };
              },
              decrypt: (data, key, opts) => {
                const dB64 = typeof data === "string" ? data : (data.ciphertext ? __aurora_crypto("hex_to_b64", data.ciphertext._hex, "", "", "") : "");
                const kB64 = typeof key === "string" ? __aurora_crypto("b64_encode", key, "", "", "") : __aurora_crypto("hex_to_b64", key._hex, "", "", "");
                const ivB64 = opts && opts.iv ? (typeof opts.iv === "string" ? __aurora_crypto("b64_encode", opts.iv, "", "", "") : __aurora_crypto("hex_to_b64", opts.iv._hex, "", "", "")) : "";
                const mode = ((opts && opts.mode) || (ivB64 ? "cbc" : "ecb")) + "|" + ((opts && opts.padding) || "pkcs7");
                const outB64 = __aurora_crypto("aes_decrypt", dB64, kB64, ivB64, mode);
                return wordObj(__aurora_crypto("b64_to_hex", outB64, "", "", ""));
              }
            }
          };

          const qsMod = {
            stringify: (obj) => new SimpleURLSearchParams(obj).toString(),
            parse: (str) => {
              const out = {};
              const sp = new SimpleURLSearchParams(str);
              for (const [k, v] of sp._pairs) out[k] = v;
              return out;
            }
          };

          const heMod = {
            decode: (s) => String(s || "")
              .replace(/&#x([0-9a-fA-F]+);/g, (_, h) => String.fromCodePoint(parseInt(h, 16)))
              .replace(/&#(\d+);/g, (_, d) => String.fromCodePoint(parseInt(d, 10)))
              .replace(/&amp;/g, "&").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&#39;|&apos;/g, "'").replace(/&nbsp;/g, " "),
            encode: (s) => String(s || "").replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;")
          };

          const dayjsMod = (input) => {
            const d = input ? new Date(input) : new Date();
            const pad = (n) => String(n).padStart(2, "0");
            return {
              valueOf: () => d.getTime(),
              unix: () => Math.floor(d.getTime() / 1000),
              year: () => d.getFullYear(),
              month: () => d.getMonth(),
              date: () => d.getDate(),
              format: (fmt) => String(fmt || "YYYY-MM-DD HH:mm:ss")
                .replace("YYYY", String(d.getFullYear()))
                .replace("MM", pad(d.getMonth() + 1))
                .replace("DD", pad(d.getDate()))
                .replace("HH", pad(d.getHours()))
                .replace("mm", pad(d.getMinutes()))
                .replace("ss", pad(d.getSeconds()))
            };
          };
          dayjsMod.unix = (sec) => dayjsMod(Number(sec || 0) * 1000);
          dayjsMod.extend = () => dayjsMod;
          dayjsMod.default = dayjsMod;

          function makeCheerioNode(id) {
            return { _auroraNodeId: Number(id), type: "tag", name: __aurora_html("tag", id, "") };
          }
          function makeCheerioCollection(ids) {
            const list = (ids || []).map(Number).filter(n => n > 0);
            const obj = {
              _ids: list,
              length: list.length,
              get: (idx) => idx === undefined ? list.map(makeCheerioNode) : (list[idx] ? makeCheerioNode(list[idx]) : undefined),
              toArray: () => list.map(makeCheerioNode),
              eq: (i) => {
                const idx = i < 0 ? list.length + i : i;
                return makeCheerioCollection(list[idx] ? [list[idx]] : []);
              },
              first: () => makeCheerioCollection(list.length ? [list[0]] : []),
              last: () => makeCheerioCollection(list.length ? [list[list.length - 1]] : []),
              find: (sel) => {
                const out = [];
                for (const id of list) {
                  const found = JSON.parse(__aurora_html("select", id, String(sel || "")));
                  for (const f of found) out.push(f);
                }
                return makeCheerioCollection(out);
              },
              children: (sel) => {
                const out = [];
                for (const id of list) {
                  const found = JSON.parse(__aurora_html("children", id, String(sel || "")));
                  for (const f of found) out.push(f);
                }
                return makeCheerioCollection(out);
              },
              parent: () => {
                const out = [];
                for (const id of list) {
                  const p = __aurora_html("parent", id, "");
                  if (p) out.push(Number(p));
                }
                return makeCheerioCollection(out);
              },
              next: () => {
                const out = [];
                for (const id of list) {
                  const p = __aurora_html("next", id, "");
                  if (p) out.push(Number(p));
                }
                return makeCheerioCollection(out);
              },
              prev: () => {
                const out = [];
                for (const id of list) {
                  const p = __aurora_html("prev", id, "");
                  if (p) out.push(Number(p));
                }
                return makeCheerioCollection(out);
              },
              text: () => list.map(id => __aurora_html("text", id, "")).join(""),
              html: () => list.length ? __aurora_html("html", list[0], "") : null,
              attr: (name) => {
                if (!list.length) return undefined;
                if (__aurora_html("hasAttr", list[0], String(name)) !== "1") return undefined;
                return __aurora_html("attr", list[0], String(name));
              },
              each: (fn) => {
                for (let i = 0; i < list.length; i++) {
                  const node = makeCheerioNode(list[i]);
                  if (fn.call(node, i, node) === false) break;
                }
                return obj;
              },
              map: (fn) => {
                const res = [];
                for (let i = 0; i < list.length; i++) {
                  const node = makeCheerioNode(list[i]);
                  const v = fn.call(node, i, node);
                  if (v !== null && v !== undefined) res.push(v);
                }
                return { get: () => res, toArray: () => res, length: res.length };
              }
            };
            for (let i = 0; i < list.length; i++) obj[i] = makeCheerioNode(list[i]);
            return obj;
          }
          const cheerioMod = {
            load: (html) => {
              const docId = Number(__aurora_html("load", 0, String(html || "")));
              const $ = function(sel, ctx) {
                if (!sel) return makeCheerioCollection([]);
                if (typeof sel === "object") {
                  if (sel._auroraNodeId) return makeCheerioCollection([sel._auroraNodeId]);
                  if (sel._ids) return sel;
                  return makeCheerioCollection([]);
                }
                const baseId = ctx && ctx._auroraNodeId ? ctx._auroraNodeId : (ctx && ctx._ids && ctx._ids[0] ? ctx._ids[0] : docId);
                const ids = JSON.parse(__aurora_html("select", baseId, String(sel)));
                return makeCheerioCollection(ids);
              };
              $.html = (sel) => sel ? $(sel).html() : __aurora_html("html", docId, "");
              $.text = (sel) => sel ? $(sel).text() : __aurora_html("text", docId, "");
              $.root = () => makeCheerioCollection([docId]);
              return $;
            }
          };

          function bigIntModPow(base, exp, mod) {
            if (mod === 0n) throw new RangeError("Division by zero in modPow");
            if (mod === 1n) return 0n;
            let result = 1n;
            let b = ((base % mod) + mod) % mod;
            let e = exp;
            while (e > 0n) {
              if ((e & 1n) === 1n) result = (result * b) % mod;
              e >>= 1n;
              b = (b * b) % mod;
            }
            return result;
          }
          function makeBigIntWrapper(val, radix) {
            let bi;
            if (typeof val === "bigint") bi = val;
            else if (val && typeof val._bi === "bigint") bi = val._bi;
            else if (typeof val === "string") {
              const r = Number(radix || 10);
              const trimmed = val.trim();
              if (r === 16) bi = BigInt("0x" + (trimmed.replace(/^0x/i, "") || "0"));
              else bi = BigInt(trimmed || "0");
            } else bi = BigInt(Number(val || 0));
            return {
              _bi: bi,
              add: (o) => makeBigIntWrapper(bi + makeBigIntWrapper(o)._bi),
              subtract: (o) => makeBigIntWrapper(bi - makeBigIntWrapper(o)._bi),
              multiply: (o) => makeBigIntWrapper(bi * makeBigIntWrapper(o)._bi),
              divide: (o) => makeBigIntWrapper(bi / makeBigIntWrapper(o)._bi),
              mod: (o) => makeBigIntWrapper(bi % makeBigIntWrapper(o)._bi),
              modPow: (e, m) => makeBigIntWrapper(bigIntModPow(bi, makeBigIntWrapper(e)._bi, makeBigIntWrapper(m)._bi)),
              pow: (e) => makeBigIntWrapper(bi ** makeBigIntWrapper(e)._bi),
              xor: (o) => makeBigIntWrapper(bi ^ makeBigIntWrapper(o)._bi),
              and: (o) => makeBigIntWrapper(bi & makeBigIntWrapper(o)._bi),
              or: (o) => makeBigIntWrapper(bi | makeBigIntWrapper(o)._bi),
              shiftLeft: (n) => makeBigIntWrapper(bi << BigInt(n)),
              shiftRight: (n) => makeBigIntWrapper(bi >> BigInt(n)),
              eq: (o) => bi === makeBigIntWrapper(o)._bi,
              equals: (o) => bi === makeBigIntWrapper(o)._bi,
              isZero: () => bi === 0n,
              toJSNumber: () => Number(bi),
              toString: (r) => bi.toString(r || 10),
              valueOf: () => Number(bi)
            };
          }
          const bigIntMod = (v, r) => makeBigIntWrapper(v, r);
          bigIntMod.zero = makeBigIntWrapper(0n);
          bigIntMod.one = makeBigIntWrapper(1n);

          const nodeCryptoMod = {
            createHash: (alg) => {
              let data = "";
              const op = String(alg || "md5").toLowerCase().replace("-", "");
              return {
                update(chunk) { data += AuroraBuffer.isBuffer(chunk) ? chunk.toString("utf8") : String(chunk || ""); return this; },
                digest(enc) {
                  const hex = __aurora_crypto(op, data, "utf8", "", "");
                  if (enc === "base64") return __aurora_crypto("hex_to_b64", hex, "", "", "");
                  return hex;
                }
              };
            },
            createHmac: (alg, key) => {
              let data = "";
              const op = "hmac_" + String(alg || "sha256").toLowerCase().replace("-", "");
              const k = AuroraBuffer.isBuffer(key) ? key.toString("utf8") : String(key || "");
              return {
                update(chunk) { data += AuroraBuffer.isBuffer(chunk) ? chunk.toString("utf8") : String(chunk || ""); return this; },
                digest(enc) {
                  const hex = __aurora_crypto(op, data, k, "", "");
                  if (enc === "base64") return __aurora_crypto("hex_to_b64", hex, "", "", "");
                  return hex;
                }
              };
            },
            randomBytes: (size) => AuroraBuffer.from(__aurora_crypto("random_bytes", String(size || 16), "", "", ""), "base64")
          };

          const urlMod = {
            URL: AuroraURL,
            URLSearchParams: SimpleURLSearchParams,
            parse: (u) => {
              const m = String(u || "").match(/^(https?:)\/\/([^\/?#]+)([^?#]*)(\?[^#]*)?(#.*)?$/i);
              return m ? { protocol: m[1], host: m[2], pathname: m[3] || "/", search: m[4] || "", hash: m[5] || "" } : { pathname: String(u || "") };
            }
          };

          const BLOCKED_MODULES = new Set([
            "fs", "node:fs", "child_process", "node:child_process", "os", "node:os",
            "path", "node:path", "net", "node:net", "http", "node:http", "https", "node:https",
            "process", "node:process", "vm", "node:vm", "worker_threads", "cluster", "dgram", "tls", "dns"
          ]);

          g.require = function(name) {
            const id = String(name || "").trim();
            if (BLOCKED_MODULES.has(id)) {
              throw new Error("Module '" + id + "' is blocked by Aurora plugin sandbox");
            }
            if (id === "axios") return axiosFn;
            if (id === "cheerio") return cheerioMod;
            if (id === "crypto-js") return cryptoJs;
            if (id === "crypto-js/md5") return cryptoJs.MD5;
            if (id === "crypto-js/sha1") return cryptoJs.SHA1;
            if (id === "crypto-js/sha256") return cryptoJs.SHA256;
            if (id === "crypto-js/sha512") return cryptoJs.SHA512;
            if (id === "crypto-js/hmac-md5") return cryptoJs.HmacMD5;
            if (id === "crypto-js/hmac-sha1") return cryptoJs.HmacSHA1;
            if (id === "crypto-js/hmac-sha256") return cryptoJs.HmacSHA256;
            if (id === "crypto-js/aes") return cryptoJs.AES;
            if (id === "crypto-js/enc-base64") return cryptoJs.enc.Base64;
            if (id === "crypto-js/enc-utf8") return cryptoJs.enc.Utf8;
            if (id === "crypto-js/enc-hex") return cryptoJs.enc.Hex;
            if (id === "crypto-js/enc-latin1") return cryptoJs.enc.Latin1;
            if (id === "crypto" || id === "node:crypto") return nodeCryptoMod;
            if (id === "big-integer") return bigIntMod;
            if (id === "qs" || id === "querystring") return qsMod;
            if (id === "he") return heMod;
            if (id === "dayjs") return dayjsMod;
            if (id === "url" || id === "node:url") return urlMod;
            if (id === "buffer" || id === "node:buffer") return { Buffer: AuroraBuffer };
            throw new Error("Module '" + id + "' is not available in Aurora plugin sandbox");
          };
        })();
    """.trimIndent()
}
