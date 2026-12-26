package aurora.core.network

import aurora.core.logging.DiagLogger
import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import java.io.IOException
import java.net.InetSocketAddress
import java.security.SecureRandom
import java.util.Base64
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

/**
 * Unauthenticated, loopback-only (`127.0.0.1`) HTTP streaming proxy dedicated to external
 * internet radio streams.
 *
 * Security invariants:
 * - Uses [HttpClients.externalPublicClient] (strict TLS, `SafePublicDns` anti-DNS-rebinding,
 *   `followRedirects(false)`, `followSslRedirects(false)`, `CookieJar.NO_COOKIES`).
 * - NEVER attaches any music-server `Authorization`, `X-Emby-Token`, `X-Plex-Token`,
 *   `X-ND-Authorization`, `Cookie`, or Subsonic auth query parameters.
 * - Private IP / plain `http://` radio URLs are rejected unless `allowPrivateLan == true`
 *   (strictly when the radio station originates from a user's own connected LAN music server).
 * - Manually follows up to [MAX_REDIRECTS] hops while re-validating every hop against SSRF.
 */
internal class ExternalRadioStreamProxy(
    private val publicClient: OkHttpClient = HttpClients.externalPublicClient(20L),
    private val lanClient: OkHttpClient = HttpClients.unauthenticatedLanRadioClient,
) : AutoCloseable {
    private data class RegisteredRadio(
        val url: String,
        val allowPrivateLan: Boolean,
        val createdAtMs: Long = System.currentTimeMillis(),
    )

    private val streams = ConcurrentHashMap<String, RegisteredRadio>()
    private val random = SecureRandom()

    @Volatile private var server: HttpServer? = null
    @Volatile private var executor: ThreadPoolExecutor? = null
    @Volatile private var port: Int = 0

    companion object {
        private const val MAX_REDIRECTS = 4
        private const val MAX_REGISTERED = 64
        private const val TOKEN_TTL_MS = 6L * 60L * 60L * 1000L
        private const val RADIO_UA = "AuroraMusic/1.0 (Radio)"
    }

    @Synchronized
    private fun ensureStarted(): Int {
        if (server != null && port > 0) return port
        val srv = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 16)
        val pool = ThreadPoolExecutor(
            1,
            8,
            30L,
            TimeUnit.SECONDS,
            ArrayBlockingQueue(24),
            { runnable -> Thread(runnable, "aurora-external-radio-proxy").apply { isDaemon = true } },
            ThreadPoolExecutor.AbortPolicy(),
        )
        pool.allowCoreThreadTimeOut(true)
        srv.executor = pool
        srv.createContext("/r/") { exchange -> handleRadio(exchange) }
        srv.start()
        executor = pool
        server = srv
        port = srv.address.port
        return port
    }

    /**
     * Validates [rawUrl] and returns an opaque loopback URL `http://127.0.0.1:<port>/r/<token>`
     * so `libmpv` plays external radio strictly through our unauthenticated SafePublicDns client.
     */
    fun register(rawUrl: String, allowPrivateLan: Boolean = false): String {
        val validated = HttpClients.validateRadioStreamUrl(rawUrl, allowPrivateLan = allowPrivateLan).toString()
        pruneExpired()
        val p = ensureStarted()
        val tokenBytes = ByteArray(24)
        random.nextBytes(tokenBytes)
        val token = Base64.getUrlEncoder().withoutPadding().encodeToString(tokenBytes)
        streams[token] = RegisteredRadio(validated, allowPrivateLan)
        return "http://127.0.0.1:$p/r/$token"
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
        rawUrl: String,
        allowPrivateLan: Boolean = false,
        method: String = "GET",
    ): Response {
        var currentUrl = HttpClients.validateRadioStreamUrl(rawUrl, allowPrivateLan = allowPrivateLan)
        val client = if (allowPrivateLan && HttpClients.isPrivateHost(currentUrl.host)) lanClient else publicClient
        val upperMethod = if (method.equals("HEAD", ignoreCase = true)) "HEAD" else "GET"

        for (hop in 0..MAX_REDIRECTS) {
            val reqBuilder = Request.Builder()
                .url(currentUrl)
                .header("User-Agent", RADIO_UA)
                .header("Accept", "*/*")
            if (upperMethod == "HEAD") reqBuilder.head() else reqBuilder.get()

            val activeClient = if (allowPrivateLan && HttpClients.isPrivateHost(currentUrl.host)) lanClient else publicClient
            val response = activeClient.newCall(reqBuilder.build()).execute()
            val code = response.code
            if (code in setOf(301, 302, 303, 307, 308) && hop < MAX_REDIRECTS) {
                val loc = response.header("Location")?.trim().orEmpty()
                response.close()
                if (loc.isEmpty()) {
                    throw IOException("Empty redirect location from external radio stream")
                }
                val resolved = currentUrl.resolve(loc)?.toString()
                    ?: throw SecurityException("Invalid redirect target from external radio stream")
                // Never allow a public radio stream to redirect to private/HTTP targets
                val nextAllowLan = allowPrivateLan && HttpClients.isPrivateHost(currentUrl.host)
                currentUrl = HttpClients.validateRadioStreamUrl(resolved, allowPrivateLan = nextAllowLan)
                continue
            }
            return response
        }
        throw IllegalStateException("Too many redirects while opening external radio stream")
    }

    private fun handleRadio(exchange: HttpExchange) {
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
            val token = exchange.requestURI.rawPath.substringAfter("/r/", "")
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
            openUpstream(reg.url, reg.allowPrivateLan, method).use { upstream ->
                val status = upstream.code
                val outHeaders = exchange.responseHeaders
                listOf("content-type", "icy-name", "icy-genre", "icy-br", "accept-ranges").forEach { name ->
                    upstream.header(name)?.let { value -> outHeaders.set(name, value) }
                }
                outHeaders.set("Cache-Control", "no-store")
                if (method == "HEAD") {
                    exchange.sendResponseHeaders(status, -1L)
                    headersSent = true
                    exchange.close()
                    return
                }
                val body = upstream.body
                if (body == null || status == 204 || status == 304) {
                    exchange.sendResponseHeaders(status, -1L)
                    headersSent = true
                    exchange.close()
                    return
                }
                val len = body.contentLength()
                exchange.sendResponseHeaders(status, if (len > 0L) len else 0L)
                headersSent = true
                body.byteStream().use { input ->
                    val output = exchange.responseBody
                    val buf = ByteArray(16 * 1024)
                    while (true) {
                        val n = input.read(buf)
                        if (n < 0) break
                        try {
                            output.write(buf, 0, n)
                        } catch (_: IOException) {
                            break
                        }
                    }
                    try {
                        output.close()
                    } catch (closeEx: IOException) {
                        DiagLogger.warnThrottled("ext-radio-close", "ExternalRadioStreamProxy", "Downstream close failed", closeEx)
                    }
                }
            }
        } catch (e: Exception) {
            DiagLogger.warnThrottled(
                "ext-radio-err",
                "ExternalRadioStreamProxy",
                "External radio proxy failed: ${e.javaClass.simpleName}",
            )
            if (!headersSent) {
                try {
                    exchange.sendResponseHeaders(502, -1)
                } catch (sendEx: Exception) {
                    DiagLogger.warnThrottled("ext-radio-502", "ExternalRadioStreamProxy", "Send 502 failed", sendEx)
                }
            }
            try {
                exchange.close()
            } catch (closeEx: Exception) {
                DiagLogger.warnThrottled("ext-radio-ex-close", "ExternalRadioStreamProxy", "Close exchange failed", closeEx)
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
                DiagLogger.warn("ExternalRadioStreamProxy", "Stop HTTP server failed", e)
            }
        }
        val pool = executor
        executor = null
        if (pool != null) {
            try {
                pool.shutdownNow()
            } catch (e: Exception) {
                DiagLogger.warn("ExternalRadioStreamProxy", "Shutdown executor failed", e)
            }
        }
    }
}
