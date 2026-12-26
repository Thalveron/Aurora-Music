package aurora.features.servers

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import java.io.IOException
import java.io.InputStream
import java.net.InetSocketAddress
import java.net.SocketTimeoutException
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.security.SecureRandom
import java.time.Duration
import java.util.Base64
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*

/**
 * Authenticated upstream target for a music-server audio stream.
 * Credentials are carried in [headers] (e.g. `Authorization`, `X-Emby-Token`, `X-Plex-Token`)
 * whenever supported by the server protocol so long-lived tokens never appear in stream URLs.
 */
data class ServerStreamTarget(
    val url: String,
    val headers: Map<String, String> = emptyMap(),
)

/**
 * Loopback-only (`127.0.0.1`) HTTP streaming proxy for authenticated music-server playback.
 *
 * Keeps the frozen `libmpv` core untouched while ensuring every public HTTPS server stream:
 * - is fetched by the JVM `HttpClient` with strict TLS certificate + hostname verification;
 * - never exposes server URLs, usernames, passwords, or long-lived API tokens to `libmpv`;
 * - blocks SSRF redirects to loopback/link-local/LAN targets from public servers;
 * - strips credential headers on any cross-origin redirect;
 * - forwards HTTP `Range` / `If-Range` requests and `206 Partial Content` headers so seeking works seamlessly.
 */
internal class ServerStreamProxy(
    private val httpClient: HttpClient = streamHttpNoRedirect,
    private val readIdleTimeoutMs: Long = UPSTREAM_READ_IDLE_TIMEOUT_MS,
) : AutoCloseable {
    private class DownstreamAbortException(cause: IOException) : IOException(cause)

    private data class RegisteredStream(
        val target: ServerStreamTarget,
        val createdAtMs: Long = System.currentTimeMillis(),
    )

    private val streams = ConcurrentHashMap<String, RegisteredStream>()
    private val random = SecureRandom()

    @Volatile private var server: HttpServer? = null
    @Volatile private var executor: ThreadPoolExecutor? = null
    @Volatile private var watchdog: ScheduledExecutorService? = null
    @Volatile private var port: Int = 0

    companion object {
        private const val MAX_REDIRECTS = 3
        private const val MAX_REGISTERED = 64
        private const val TOKEN_TTL_MS = 6L * 60L * 60L * 1000L
        internal const val UPSTREAM_REQUEST_TIMEOUT_SEC = 11L
        internal const val UPSTREAM_READ_IDLE_TIMEOUT_MS = 14_000L

        private val SENSITIVE_HEADERS = setOf(
            "authorization",
            "proxy-authorization",
            "cookie",
            "x-emby-token",
            "x-plex-token",
            "x-nd-authorization",
            "x-api-key",
            "x-auth-token",
            "x-token",
        )

        private val SENSITIVE_QUERY_KEYS = setOf(
            "u", "p", "t", "s", "password", "pass", "token", "salt",
            "api_key", "apikey", "access_token", "x-plex-token", "x-emby-token",
        )

        private val HOP_BY_HOP_HEADERS = setOf(
            "host", "connection", "keep-alive", "proxy-authenticate", "proxy-authorization",
            "te", "trailer", "transfer-encoding", "upgrade", "content-length", "range", "if-range",
        )

        private fun effectivePort(uri: URI): Int = when {
            uri.port > 0 -> uri.port
            uri.scheme.equals("https", ignoreCase = true) -> 443
            uri.scheme.equals("http", ignoreCase = true) -> 80
            else -> -1
        }

        internal fun validateTargetUri(rawUrl: String): URI {
            val trimmed = rawUrl.trim()
            require(trimmed.isNotEmpty()) { tr("流媒体地址为空", "Stream URL is empty") }
            require(!HttpClients.hasRawUserInfoOrNonCanonicalHost(trimmed)) {
                tr("无效的服务器流地址", "Invalid server stream URL")
            }
            val uri = URI(trimmed)
            val scheme = uri.scheme?.lowercase().orEmpty()
            val host = uri.host?.trim().orEmpty()
            require(scheme in setOf("https", "http") && host.isNotEmpty() && uri.userInfo == null) {
                tr("无效的服务器流地址", "Invalid server stream URL")
            }
            require(scheme == "https" || isPrivateHost(host)) {
                tr("出于安全考虑，公网服务器必须使用 https；仅本机或局域网地址允许 http", "For security, public servers must use https; http is only allowed for local or LAN addresses")
            }
            return uri
        }

        private fun hasSensitiveQueryParams(uri: URI): Boolean {
            val query = uri.rawQuery ?: return false
            return query.split('&').any { part ->
                val key = part.substringBefore('=').lowercase()
                key in SENSITIVE_QUERY_KEYS
            }
        }

        private fun isSameOrigin(a: URI, b: URI): Boolean =
            a.scheme.equals(b.scheme, ignoreCase = true) &&
                a.host.equals(b.host, ignoreCase = true) &&
                effectivePort(a) == effectivePort(b)

        private fun isSafeHeaderValue(value: String): Boolean =
            value.none { it == '\r' || it == '\n' || it == '\u0000' }
    }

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
            { runnable -> Thread(runnable, "aurora-server-stream-proxy").apply { isDaemon = true } },
            ThreadPoolExecutor.AbortPolicy(),
        )
        pool.allowCoreThreadTimeOut(true)
        val wd = Executors.newSingleThreadScheduledExecutor { runnable ->
            Thread(runnable, "aurora-server-stream-watchdog").apply { isDaemon = true }
        }
        srv.executor = pool
        srv.createContext("/s/") { exchange -> handleStream(exchange) }
        srv.start()
        executor = pool
        watchdog = wd
        server = srv
        port = srv.address.port
        return port
    }

    private fun readUpstreamWithIdleTimeout(input: InputStream, buf: ByteArray): Int {
        val wd = watchdog
        if (wd == null || readIdleTimeoutMs <= 0L) {
            return input.read(buf)
        }
        val readerThread = Thread.currentThread()
        val timedOut = AtomicBoolean(false)
        val timer = wd.schedule({
            if (timedOut.compareAndSet(false, true)) {
                // Interrupt FIRST: HttpResponseInputStream.read() holds its monitor while blocked
                // on buffers.take(), so calling input.close() first deadlocks the watchdog thread.
                // Once interrupted, upstream.body().use closes the stream immediately.
                readerThread.interrupt()
            }
        }, readIdleTimeoutMs, TimeUnit.MILLISECONDS)
        try {
            val n = input.read(buf)
            if (timedOut.get()) {
                Thread.interrupted()
                throw SocketTimeoutException("Upstream read idle timeout (>${readIdleTimeoutMs}ms)")
            }
            return n
        } catch (ioEx: IOException) {
            if (timedOut.get()) {
                Thread.interrupted()
                throw SocketTimeoutException("Upstream read idle timeout (>${readIdleTimeoutMs}ms)")
            }
            throw ioEx
        } finally {
            timer.cancel(false)
            if (timedOut.get()) {
                Thread.interrupted()
            }
        }
    }

    /** Registers [target] and returns an opaque loopback URL `http://127.0.0.1:<port>/s/<token>`. */
    fun register(target: ServerStreamTarget): String {
        validateTargetUri(target.url)
        pruneExpired()
        val p = ensureStarted()
        val tokenBytes = ByteArray(24)
        random.nextBytes(tokenBytes)
        val token = Base64.getUrlEncoder().withoutPadding().encodeToString(tokenBytes)
        streams[token] = RegisteredStream(target)
        return "http://127.0.0.1:$p/s/$token"
    }

    private fun pruneExpired() {
        val cutoff = System.currentTimeMillis() - TOKEN_TTL_MS
        streams.entries.removeIf { it.value.createdAtMs < cutoff }
        if (streams.size > MAX_REGISTERED) {
            val oldest = streams.entries.sortedBy { it.value.createdAtMs }.take(streams.size - (MAX_REGISTERED / 2))
            oldest.forEach { streams.remove(it.key) }
        }
    }

    internal fun openUpstream(
        target: ServerStreamTarget,
        method: String = "GET",
        rangeHeader: String? = null,
        ifRangeHeader: String? = null,
    ): HttpResponse<InputStream> {
        val initialUri = validateTargetUri(target.url)
        val initialIsPublic = !isPrivateHost(initialUri.host.orEmpty())
        var currentUri = initialUri
        val upperMethod = if (method.equals("HEAD", ignoreCase = true)) "HEAD" else "GET"

        for (hop in 0..MAX_REDIRECTS) {
            val sameOrigin = hop == 0 || isSameOrigin(initialUri, currentUri)
            val reqBuilder = HttpRequest.newBuilder(currentUri)
                .timeout(Duration.ofSeconds(UPSTREAM_REQUEST_TIMEOUT_SEC))
            if (upperMethod == "HEAD") {
                reqBuilder.method("HEAD", HttpRequest.BodyPublishers.noBody())
            } else {
                reqBuilder.GET()
            }

            var hasUserAgent = false
            for ((k, v) in target.headers) {
                val cleanKey = k.trim()
                val lower = cleanKey.lowercase()
                if (cleanKey.isEmpty() || lower in HOP_BY_HOP_HEADERS) continue
                if (!sameOrigin && lower in SENSITIVE_HEADERS) continue
                if (!isSafeHeaderValue(cleanKey) || !isSafeHeaderValue(v)) continue
                if (lower == "user-agent") hasUserAgent = true
                reqBuilder.header(cleanKey, v)
            }
            if (!hasUserAgent) {
                reqBuilder.header("User-Agent", AURORA_CLIENT_NAME)
            }
            if (!rangeHeader.isNullOrBlank() && isSafeHeaderValue(rangeHeader)) {
                reqBuilder.header("Range", rangeHeader)
            }
            if (!ifRangeHeader.isNullOrBlank() && isSafeHeaderValue(ifRangeHeader)) {
                reqBuilder.header("If-Range", ifRangeHeader)
            }

            val resp = httpClient.send(reqBuilder.build(), HttpResponse.BodyHandlers.ofInputStream())
            val code = resp.statusCode()
            if (code in setOf(301, 302, 303, 307, 308) && hop < MAX_REDIRECTS) {
                val loc = resp.headers().firstValue("location").orElse("").trim()
                try {
                    resp.body().close()
                } catch (closeEx: Exception) {
                    DiagLogger.warnThrottled("server-proxy-close", "ServerStreamProxy", "Close redirect body failed", closeEx)
                }
                if (loc.isEmpty()) return resp
                val nextUri = validateTargetUri(currentUri.resolve(loc).toASCIIString())
                if (initialIsPublic) {
                    require(nextUri.scheme.equals("https", ignoreCase = true)) {
                        "Blocked HTTPS-to-HTTP downgrade redirect on public server stream"
                    }
                    publicContent(nextUri)
                }
                if (!isSameOrigin(initialUri, nextUri) && hasSensitiveQueryParams(nextUri)) {
                    throw SecurityException("Blocked cross-origin redirect containing query credentials")
                }
                currentUri = nextUri
                continue
            }
            return resp
        }
        throw IllegalStateException("Too many redirects while opening server audio stream")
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
            val token = exchange.requestURI.rawPath.substringAfter("/s/", "")
            val reg = if (token.isNotEmpty() && !token.contains('/')) streams[token] else null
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
            val ifRange = exchange.requestHeaders.getFirst("If-Range")?.takeIf { it.isNotBlank() }
            val upstream = openUpstream(reg.target, method = method, rangeHeader = range, ifRangeHeader = ifRange)
            val status = upstream.statusCode()
            if (status >= 400) {
                DiagLogger.warnThrottled(
                    "server-proxy-http-$status",
                    "ServerStreamProxy",
                    "Upstream HTTP $status for host=${upstream.uri().host.orEmpty()}",
                )
            }
            val outHeaders = exchange.responseHeaders
            listOf("content-type", "content-range", "accept-ranges", "etag", "last-modified").forEach { name ->
                upstream.headers().firstValue(name).ifPresent { value -> outHeaders.set(name, value) }
            }
            outHeaders.set("Cache-Control", "no-store")
            val contentLength = upstream.headers().firstValueAsLong("content-length").orElse(-1L)
            if (method == "HEAD") {
                if (contentLength >= 0L) {
                    outHeaders.set("Content-Length", contentLength.toString())
                }
                try {
                    upstream.body().close()
                } catch (closeEx: Exception) {
                    DiagLogger.warnThrottled("server-proxy-head-close", "ServerStreamProxy", "Close HEAD body failed", closeEx)
                }
                exchange.sendResponseHeaders(status, -1L)
                headersSent = true
                exchange.close()
                return
            }
            if (contentLength == 0L || status == 204 || status == 304) {
                try {
                    upstream.body().close()
                } catch (closeEx: Exception) {
                    DiagLogger.warnThrottled("server-proxy-empty-close", "ServerStreamProxy", "Close empty body failed", closeEx)
                }
                exchange.sendResponseHeaders(status, -1L)
                headersSent = true
                exchange.close()
                return
            }
            val upstreamHost = upstream.uri().host.orEmpty()
            var bytesForwarded = 0L
            var completedNormally = false
            exchange.sendResponseHeaders(status, if (contentLength > 0L) contentLength else 0L)
            headersSent = true
            val output = exchange.responseBody
            upstream.body().use { input ->
                val buf = ByteArray(16 * 1024)
                while (true) {
                    val n = try {
                        readUpstreamWithIdleTimeout(input, buf)
                    } catch (upstreamEx: IOException) {
                        DiagLogger.warnThrottled(
                            "server-proxy-upstream-io",
                            "ServerStreamProxy",
                            "Upstream stream interrupted host=$upstreamHost after ${bytesForwarded}B: ${upstreamEx.javaClass.simpleName}: ${upstreamEx.message.orEmpty()}",
                        )
                        throw upstreamEx
                    }
                    if (n < 0) break
                    bytesForwarded += n
                    try {
                        output.write(buf, 0, n)
                    } catch (downstreamEx: IOException) {
                        // Expected when libmpv aborts an in-flight Range request on seek/skip/stop.
                        throw DownstreamAbortException(downstreamEx)
                    }
                }
                completedNormally = true
            }
            if (completedNormally) {
                output.close()
            }
        } catch (_: DownstreamAbortException) {
            // Do NOT close responseBody before exchange.close(): JDK ExchangeImpl only tears
            // down the underlying TCP socket when responseBody has not yet been marked closed.
            try {
                exchange.close()
            } catch (closeEx: Exception) {
                DiagLogger.warnThrottled("server-proxy-ex-close", "ServerStreamProxy", "Close exchange failed", closeEx)
            }
        } catch (e: IOException) {
            if (!headersSent) {
                DiagLogger.warnThrottled(
                    "server-proxy-io",
                    "ServerStreamProxy",
                    "Server stream proxy I/O error: ${e.javaClass.simpleName}: ${e.message.orEmpty()}",
                )
                try {
                    exchange.sendResponseHeaders(502, -1)
                } catch (sendEx: Exception) {
                    DiagLogger.warnThrottled("server-proxy-502", "ServerStreamProxy", "Send 502 failed", sendEx)
                }
            }
            // Close exchange without closing responseBody first so JDK tears down the loopback
            // TCP socket immediately and libmpv triggers Range reconnect instead of hanging.
            try {
                exchange.close()
            } catch (closeEx: Exception) {
                DiagLogger.warnThrottled("server-proxy-ex-close", "ServerStreamProxy", "Close exchange failed", closeEx)
            }
        } catch (e: Exception) {
            DiagLogger.warnThrottled(
                "server-proxy-err",
                "ServerStreamProxy",
                "Server stream proxy error: ${e.javaClass.simpleName}: ${e.message.orEmpty()}",
            )
            if (!headersSent) {
                try {
                    exchange.sendResponseHeaders(502, -1)
                } catch (sendEx: Exception) {
                    DiagLogger.warnThrottled("server-proxy-502", "ServerStreamProxy", "Send 502 failed", sendEx)
                }
            }
            try {
                exchange.close()
            } catch (closeEx: Exception) {
                DiagLogger.warnThrottled("server-proxy-ex-close", "ServerStreamProxy", "Close exchange failed", closeEx)
            }
        }
    }

    override fun close() {
        streams.clear()
        val srv = server
        server = null
        port = 0
        if (srv != null) {
            try {
                srv.stop(0)
            } catch (e: Exception) {
                DiagLogger.warn("ServerStreamProxy", "Stop HTTP server failed", e)
            }
        }
        val wd = watchdog
        watchdog = null
        if (wd != null) {
            try {
                wd.shutdownNow()
            } catch (e: Exception) {
                DiagLogger.warn("ServerStreamProxy", "Shutdown watchdog failed", e)
            }
        }
        val pool = executor
        executor = null
        if (pool != null) {
            try {
                pool.shutdownNow()
            } catch (e: Exception) {
                DiagLogger.warn("ServerStreamProxy", "Shutdown executor failed", e)
            }
        }
    }
}
