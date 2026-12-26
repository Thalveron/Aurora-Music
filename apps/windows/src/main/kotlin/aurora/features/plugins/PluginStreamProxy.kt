package aurora.features.plugins

import aurora.core.logging.DiagLogger
import aurora.core.network.HttpClients
import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import java.net.InetSocketAddress
import java.security.SecureRandom
import java.util.Base64
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

/**
 * Lightweight loopback-only HTTP proxy for plugin audio streams that require custom
 * HTTP headers (such as Referer or User-Agent).
 *
 * Allows libmpv to play header-authenticated plugin URLs through its standard public
 * `play(mrl)` API without modifying the frozen libmpv core.
 */
internal class PluginStreamProxy : AutoCloseable {
    private data class RegisteredStream(
        val source: PluginMediaSource,
        val createdAt: Long = System.currentTimeMillis(),
    )

    private val streams = ConcurrentHashMap<String, RegisteredStream>()
    private val random = SecureRandom()
    private val httpClient: OkHttpClient
        get() = if (PluginSecurity.allowLoopbackForTests) {
            HttpClients.externalClientForTests(dns = okhttp3.Dns.SYSTEM, allowLoopbackHttp = true, timeoutSeconds = 20L)
        } else {
            HttpClients.safePublicPluginClient(20_000L)
        }

    companion object {
        private const val MAX_REDIRECTS = 5
        private val SENSITIVE_HEADERS = HttpClients.SENSITIVE_HEADERS
        private val SKIP_HEADERS = setOf(
            "host",
            "range",
            "connection",
            "keep-alive",
            "accept-encoding",
            "transfer-encoding",
            "content-length",
            "proxy-connection",
            "te",
            "trailer",
            "upgrade",
        )
        private const val DEFAULT_UA =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/121.0.0.0 Safari/537.36"
    }

    @Volatile
    private var server: HttpServer? = null
    @Volatile
    private var executor: java.util.concurrent.ExecutorService? = null
    @Volatile
    private var port: Int = 0

    @Synchronized
    private fun ensureStarted(): Int {
        if (server != null && port > 0) return port
        val srv = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 16)
        val pool = ThreadPoolExecutor(
            2,
            12,
            30L,
            TimeUnit.SECONDS,
            ArrayBlockingQueue(32),
            { r -> Thread(r, "aurora-plugin-stream-proxy").apply { isDaemon = true } },
            ThreadPoolExecutor.AbortPolicy(),
        )
        pool.allowCoreThreadTimeOut(true)
        executor = pool
        srv.executor = pool
        srv.createContext("/stream/") { exchange -> handleStream(exchange) }
        srv.start()
        server = srv
        port = srv.address.port
        return port
    }

    /**
     * Always registers [source] through the `127.0.0.1` loopback proxy so third-party raw URLs
     * are never handed directly to `libmpv` (preventing unverified TLS / FFmpeg redirect SSRF).
     */
    fun playableUrlFor(source: PluginMediaSource): String {
        PluginSecurity.validateUrl(source.url)
        pruneExpired()
        val p = ensureStarted()
        val tokenBytes = ByteArray(18)
        random.nextBytes(tokenBytes)
        val token = Base64.getUrlEncoder().withoutPadding().encodeToString(tokenBytes)
        streams[token] = RegisteredStream(source)
        return "http://127.0.0.1:$p/stream/$token"
    }

    fun clear() {
        streams.clear()
    }

    private fun pruneExpired() {
        val cutoff = System.currentTimeMillis() - 60L * 60L * 1000L
        streams.entries.removeIf { it.value.createdAt < cutoff }
        if (streams.size > 128) {
            val oldest = streams.entries.sortedBy { it.value.createdAt }.take(streams.size - 64)
            oldest.forEach { streams.remove(it.key) }
        }
    }

    /**
     * Opens an upstream audio stream following redirects manually while preserving the plugin's
     * authentication headers (such as Referer / User-Agent) across cross-origin CDN redirects.
     */
    fun openUpstream(
        source: PluginMediaSource,
        method: String = "GET",
        rangeHeader: String? = null,
    ): Response {
        val initialUri = PluginSecurity.validateUrl(source.url)
        var currentUri = initialUri
        val upperMethod = if (method.equals("HEAD", ignoreCase = true)) "HEAD" else "GET"
        val client = httpClient

        fun effectivePort(uri: java.net.URI): Int = when {
            uri.port > 0 -> uri.port
            uri.scheme.equals("https", ignoreCase = true) -> 443
            uri.scheme.equals("http", ignoreCase = true) -> 80
            else -> -1
        }

        for (hop in 0..MAX_REDIRECTS) {
            val sameOrigin = hop == 0 || (
                currentUri.scheme.equals(initialUri.scheme, ignoreCase = true) &&
                    currentUri.host.equals(initialUri.host, ignoreCase = true) &&
                    effectivePort(currentUri) == effectivePort(initialUri)
                )
            val reqBuilder = Request.Builder().url(currentUri.toASCIIString())
            if (upperMethod == "HEAD") reqBuilder.head() else reqBuilder.get()

            var hasUa = false
            source.headers.forEach { (k, v) ->
                val cleanKey = k.trim()
                val lower = cleanKey.lowercase()
                if (cleanKey.isNotEmpty() && lower !in SKIP_HEADERS) {
                    if (!sameOrigin && lower in SENSITIVE_HEADERS) return@forEach
                    if (lower == "user-agent") hasUa = true
                    try {
                        reqBuilder.header(cleanKey, v)
                    } catch (headerEx: IllegalArgumentException) {
                        DiagLogger.warnThrottled("plugin-proxy-hdr", "PluginStreamProxy", "Skipped invalid header '$cleanKey'", headerEx)
                    }
                }
            }
            if (!hasUa) {
                val ua = source.userAgent.ifBlank { DEFAULT_UA }
                try {
                    reqBuilder.header("User-Agent", ua)
                } catch (uaEx: IllegalArgumentException) {
                    DiagLogger.warnThrottled("plugin-proxy-ua", "PluginStreamProxy", "Skipped invalid User-Agent", uaEx)
                }
            }
            if (!rangeHeader.isNullOrBlank()) {
                try {
                    reqBuilder.header("Range", rangeHeader)
                } catch (rangeEx: IllegalArgumentException) {
                    DiagLogger.warnThrottled("plugin-proxy-range", "PluginStreamProxy", "Skipped invalid Range header", rangeEx)
                }
            }

            val resp = client.newCall(reqBuilder.build()).execute()
            val code = resp.code
            if (code in setOf(301, 302, 303, 307, 308) && hop < MAX_REDIRECTS) {
                val loc = resp.header("Location").orEmpty().trim()
                resp.close()
                if (loc.isEmpty()) throw IllegalStateException("Empty redirect location")
                val nextUri = currentUri.resolve(loc)
                if (currentUri.scheme.equals("https", ignoreCase = true) &&
                    !nextUri.scheme.equals("https", ignoreCase = true)
                ) {
                    throw SecurityException("Blocked HTTPS-to-HTTP downgrade redirect on plugin stream")
                }
                currentUri = PluginSecurity.validateUrl(nextUri.toString())
                continue
            }
            return resp
        }
        throw IllegalStateException("Too many redirects while opening plugin stream")
    }

    private fun handleStream(exchange: HttpExchange) {
        var headersSent = false
        try {
            val remote = exchange.remoteAddress?.address
            val activePort = server?.address?.port ?: port
            val hostHeader = exchange.requestHeaders.getFirst("Host")?.trim().orEmpty()
            if ((remote != null && !remote.isLoopbackAddress) ||
                !hostHeader.equals("127.0.0.1:$activePort", ignoreCase = true)
            ) {
                exchange.sendResponseHeaders(403, -1)
                headersSent = true
                exchange.close()
                return
            }
            val token = exchange.requestURI.path.substringAfter("/stream/", "")
            val reg = streams[token]
            if (reg == null) {
                exchange.sendResponseHeaders(404, -1)
                headersSent = true
                exchange.close()
                return
            }
            val method = exchange.requestMethod.uppercase()
            if (method != "GET" && method != "HEAD") {
                exchange.sendResponseHeaders(405, -1)
                headersSent = true
                exchange.close()
                return
            }
            val range = exchange.requestHeaders.getFirst("Range")?.takeIf { it.isNotBlank() }
            openUpstream(reg.source, method = method, rangeHeader = range).use { upstream ->
                val status = upstream.code
                if (status >= 400) {
                    DiagLogger.warn(
                        "PluginStreamProxy",
                        "Upstream HTTP $status for host=${upstream.request.url.host}",
                    )
                }
                val outHeaders = exchange.responseHeaders
                listOf("content-type", "content-length", "content-range", "accept-ranges").forEach { name ->
                    upstream.header(name)?.let { value -> outHeaders.set(name, value) }
                }
                val contentLength = upstream.body?.contentLength() ?: -1L
                if (method == "HEAD") {
                    exchange.sendResponseHeaders(status, -1L)
                    headersSent = true
                    exchange.close()
                    return
                }
                exchange.sendResponseHeaders(status, if (contentLength >= 0) contentLength else 0L)
                headersSent = true
                val bodyStream = upstream.body?.byteStream()
                if (bodyStream != null) {
                    bodyStream.use { input ->
                        exchange.responseBody.use { output ->
                            val buf = ByteArray(16 * 1024)
                            while (true) {
                                val n = input.read(buf)
                                if (n < 0) break
                                output.write(buf, 0, n)
                            }
                        }
                    }
                } else {
                    exchange.close()
                }
            }
        } catch (e: java.io.IOException) {
            if (!headersSent) {
                DiagLogger.warn("PluginStreamProxy", "Stream proxy I/O error: ${PluginSecurity.redact(e.message)}")
                runCatching { exchange.sendResponseHeaders(502, -1) }
            }
            runCatching { exchange.close() }
        } catch (e: Exception) {
            DiagLogger.warn("PluginStreamProxy", "Stream proxy error: ${PluginSecurity.redact(e.message)}")
            if (!headersSent) {
                runCatching { exchange.sendResponseHeaders(502, -1) }
            }
            runCatching { exchange.close() }
        }
    }

    override fun close() {
        streams.clear()
        runCatching { server?.stop(0) }
        server = null
        runCatching { executor?.shutdownNow() }
        executor = null
        port = 0
    }
}
