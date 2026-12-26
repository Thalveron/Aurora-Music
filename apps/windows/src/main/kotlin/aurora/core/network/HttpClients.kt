package aurora.core.network

import aurora.core.i18n.tr
import aurora.core.logging.DiagLogger
import okhttp3.ConnectionSpec
import okhttp3.CookieJar
import okhttp3.Dns
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.Interceptor
import okhttp3.OkHttpClient
import okhttp3.Response
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.net.InetAddress
import java.net.URI
import java.net.UnknownHostException
import java.util.concurrent.TimeUnit

/**
 * Central OkHttp factory and URL/SSRF security boundary for Aurora Music Windows.
 *
 * Security invariants:
 * - Always uses the platform default TrustManager and HostnameVerifier (no trustAllCerts, no permissive verifier).
 * - Every [OkHttpClient] enforces `followRedirects(false)` and `followSslRedirects(false)`.
 * - Every [OkHttpClient] disables cookies (`CookieJar.NO_COOKIES`).
 * - Public domains/IPs strictly require `https://`; plain `http://` is permitted ONLY for strictly
 *   validated private literal IPv4/loopback addresses (blocking octal/integer/hex IPs, IPv4-mapped IPv6,
 *   and userinfo spoofing).
 * - External third-party requests (plugins, radio, lyrics, cover art) MUST use [externalPublicClient],
 *   which binds [SafePublicDns] (anti-DNS-rebinding at connect time), enforces TLS-only [ConnectionSpec.MODERN_TLS],
 *   and NEVER carries any music-server credentials, tokens, or cookies.
 */
internal object HttpClients {

    private val templatePlaceholderRx = Regex("""(?i)\{(title|artist|album|duration)\}""")
    private val canonicalIpv4PartRx = Regex("""^(0|[1-9][0-9]{0,2})$""")
    private val suspiciousNonDecimalIpv4Rx = Regex("""^(?:0x[0-9a-f]+|0[0-7]+|\d+)$""", RegexOption.IGNORE_CASE)

    val SENSITIVE_HEADERS: Set<String> = setOf(
        "authorization",
        "proxy-authorization",
        "cookie",
        "set-cookie",
        "x-api-key",
        "x-auth-token",
        "x-token",
        "x-access-token",
        "x-plex-token",
        "x-emby-token",
        "x-nd-authorization",
    )

    val apiClient: OkHttpClient by lazy {
        baseBuilder()
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(25, TimeUnit.SECONDS)
            .writeTimeout(15, TimeUnit.SECONDS)
            .build()
    }

    val streamingClient: OkHttpClient by lazy {
        baseBuilder()
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(60, TimeUnit.SECONDS)
            .writeTimeout(15, TimeUnit.SECONDS)
            .build()
    }

    /**
     * Independent unauthenticated HTTP client for ALL user-configured external sources
     * (plugins, internet radio directories/playlists/streams, online lyrics, online cover art):
     * - Enforces TLS-only [ConnectionSpec.MODERN_TLS] and rejects any non-HTTPS or private/SSRF host.
     * - Enforces [SafePublicDns] at socket connect time to prevent DNS rebinding TOCTOU attacks.
     * - Disables redirects (`followRedirects(false)`, `followSslRedirects(false)`) and cookies.
     * - NEVER attaches any music-server token, password, or cookie.
     */
    val externalPublicClient: OkHttpClient by lazy {
        apiClient.newBuilder()
            .connectionSpecs(listOf(ConnectionSpec.MODERN_TLS))
            .dns(SafePublicDns())
            .cookieJar(CookieJar.NO_COOKIES)
            .followRedirects(false)
            .followSslRedirects(false)
            .addInterceptor(PublicHttpsOnlyInterceptor())
            .build()
    }

    fun externalPublicClient(timeoutSeconds: Long): OkHttpClient {
        val safeSec = timeoutSeconds.coerceIn(2L, 30L)
        return externalPublicClient.newBuilder()
            .connectTimeout(safeSec, TimeUnit.SECONDS)
            .readTimeout(safeSec, TimeUnit.SECONDS)
            .writeTimeout(safeSec, TimeUnit.SECONDS)
            .build()
    }

    /**
     * Unauthenticated radio stream client for LAN server-hosted radio stations ONLY when the
     * owning server itself is a validated LAN endpoint. Still carries zero credentials/cookies
     * and never follows redirects automatically.
     */
    val unauthenticatedLanRadioClient: OkHttpClient by lazy {
        apiClient.newBuilder()
            .cookieJar(CookieJar.NO_COOKIES)
            .followRedirects(false)
            .followSslRedirects(false)
            .addInterceptor(StripServerAuthInterceptor())
            .build()
    }

    /**
     * Short-timeout client derived from [apiClient] for fast LAN identity probing.
     */
    fun probeClient(timeoutMs: Long = 1_800L): OkHttpClient {
        val safeMs = timeoutMs.coerceIn(300L, 10_000L)
        return apiClient.newBuilder()
            .connectTimeout(safeMs, TimeUnit.MILLISECONDS)
            .readTimeout(safeMs, TimeUnit.MILLISECONDS)
            .writeTimeout(safeMs, TimeUnit.MILLISECONDS)
            .callTimeout(safeMs + 400L, TimeUnit.MILLISECONDS)
            .build()
    }

    /**
     * Shared base OkHttp client for untrusted plugin sandbox / plugin media stream requests.
     * Reuses [apiClient]'s connection pool and dispatcher thread pool while enforcing public HTTPS,
     * [SafePublicDns] anti-DNS-rebinding, zero cookies, no auto-redirects, and server auth stripping.
     */
    val basePluginClient: OkHttpClient by lazy {
        apiClient.newBuilder()
            .connectionSpecs(listOf(ConnectionSpec.MODERN_TLS))
            .dns(SafePublicDns())
            .cookieJar(CookieJar.NO_COOKIES)
            .followRedirects(false)
            .followSslRedirects(false)
            .addInterceptor(PublicHttpsOnlyInterceptor())
            .addInterceptor(StripServerAuthInterceptor())
            .build()
    }

    /**
     * Unauthenticated OkHttp client with [SafePublicDns] for plugin sandbox / plugin media stream
     * requests, derived via [OkHttpClient.newBuilder] from [basePluginClient] so connection and
     * thread pools are shared instead of leaked per request.
     */
    fun safePublicPluginClient(timeoutMs: Long = 12_000L): OkHttpClient {
        val safeMs = timeoutMs.coerceIn(1_000L, 30_000L)
        return basePluginClient.newBuilder()
            .connectTimeout(safeMs, TimeUnit.MILLISECONDS)
            .readTimeout(safeMs, TimeUnit.MILLISECONDS)
            .writeTimeout(safeMs, TimeUnit.MILLISECONDS)
            .build()
    }

    /**
     * Test-only builder allowing injection of a custom [Dns] or loopback HTTP mock server
     * while preserving `followRedirects(false)`, `followSslRedirects(false)`, and zero cookies.
     */
    internal fun externalClientForTests(
        dns: Dns = SafePublicDns(),
        allowLoopbackHttp: Boolean = false,
        timeoutSeconds: Long = 8L,
    ): OkHttpClient {
        val builder = OkHttpClient.Builder()
            .connectTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .readTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .writeTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .cookieJar(CookieJar.NO_COOKIES)
            .followRedirects(false)
            .followSslRedirects(false)
            .dns(dns)
            .addInterceptor(StripServerAuthInterceptor())
        if (allowLoopbackHttp) {
            builder.connectionSpecs(listOf(ConnectionSpec.MODERN_TLS, ConnectionSpec.CLEARTEXT))
            builder.addInterceptor(StrictHttpsPolicyInterceptor())
        } else {
            builder.connectionSpecs(listOf(ConnectionSpec.MODERN_TLS))
            builder.addInterceptor(PublicHttpsOnlyInterceptor())
        }
        return builder.build()
    }

    private fun baseBuilder(): OkHttpClient.Builder = OkHttpClient.Builder()
        .connectionSpecs(listOf(ConnectionSpec.MODERN_TLS, ConnectionSpec.CLEARTEXT))
        .cookieJar(CookieJar.NO_COOKIES)
        .followRedirects(false)
        .followSslRedirects(false)
        .addInterceptor(StrictHttpsPolicyInterceptor())

    /**
     * Strict check for private literal host addresses where plain `http://` is allowed for a
     * local/home server.
     *
     * Rejects:
     * - Octal / leading-zero IPv4 (`0177.0.0.1`, `012.0.0.1`)
     * - Integer / hex IPv4 (`2130706433`, `0x7f000001`)
     * - IPv4-mapped IPv6 (`::ffff:127.0.0.1`, `::ffff:192.168.1.1`)
     * - Userinfo spoofing (`127.0.0.1@evil.com`)
     * - Arbitrary DNS hostnames (which could DNS-rebind)
     */
    fun isPrivateHost(host: String): Boolean {
        val raw = host.trim()
        if (raw.isEmpty() || raw.contains('@') || raw.any { it.isISOControl() || it.isWhitespace() }) {
            return false
        }
        val normalized = raw.lowercase().trim('[', ']')
        if (normalized == "localhost" || normalized == "::1") return true
        // Reject IPv4-mapped IPv6 or arbitrary IPv6 forms
        if (normalized.contains(':')) return false
        val parts = normalized.split('.')
        if (parts.size != 4) return false
        // Require canonical decimal octets with NO leading zeros (blocks octal 0177.0.0.1)
        if (parts.any { !canonicalIpv4PartRx.matches(it) }) return false
        val octets = parts.map { it.toIntOrNull() ?: return false }
        if (octets.any { it !in 0..255 }) return false
        val a = octets[0]
        val b = octets[1]
        return a == 127 ||
            a == 10 ||
            (a == 192 && b == 168) ||
            (a == 172 && b in 16..31)
    }

    /**
     * Stricter SSRF guard covering loopback, RFC1918, link-local, `0.0.0.0/8`, CGNAT `100.64.0.0/10`,
     * IPv6 unspecified/ULA/link-local/IPv4-mapped private addresses, octal/hex/integer IP forms,
     * and local DNS suffixes.
     */
    fun isRestrictedNonPublicHost(host: String): Boolean {
        val raw = host.trim()
        if (raw.isEmpty() || raw.contains('@') || raw.any { it.isISOControl() || it.isWhitespace() }) {
            return true
        }
        val normalized = raw.lowercase().trim('[', ']')
        if (normalized.isEmpty()) return true
        if (isPrivateHost(normalized)) return true
        if (normalized == "::" ||
            normalized == "0:0:0:0:0:0:0:0" ||
            normalized == "0:0:0:0:0:0:0:1" ||
            normalized.endsWith(".local") ||
            normalized.endsWith(".localhost") ||
            normalized.endsWith(".internal") ||
            normalized.endsWith(".lan") ||
            normalized.endsWith(".home")
        ) {
            return true
        }
        // Reject integer / hex / octal single-label IP encodings (e.g. 2130706433, 0x7f000001, 017700000001)
        if (!normalized.contains('.') && !normalized.contains(':') && suspiciousNonDecimalIpv4Rx.matches(normalized)) {
            return true
        }
        val parts = normalized.split('.')
        if (parts.size in 2..4 && parts.all { suspiciousNonDecimalIpv4Rx.matches(it) }) {
            // Any dotted numeric host with leading zeros / hex / non-4-part shorthand is treated as restricted
            if (parts.size != 4 || parts.any { !canonicalIpv4PartRx.matches(it) }) return true
            val octets = parts.map { it.toIntOrNull() }
            if (octets.any { it == null || it !in 0..255 }) return true
            val a = octets[0]!!
            val b = octets[1]!!
            if (a == 0 || a == 127 || a == 10 || (a == 192 && b == 168) ||
                (a == 172 && b in 16..31) || (a == 169 && b == 254) ||
                (a == 100 && b in 64..127) || a >= 224
            ) {
                return true
            }
        }
        if (normalized.contains(':')) {
            if (normalized.startsWith("::ffff:")) {
                val tail = normalized.removePrefix("::ffff:")
                if (isRestrictedNonPublicHost(tail)) return true
                // Also handle hex IPv4-mapped form like ::ffff:7f00:1 or ::ffff:c0a8:101
                val parsedAddr = runCatching { InetAddress.getByName(normalized) }.getOrNull()
                if (parsedAddr != null && isBlockedPublicAddress(parsedAddr)) return true
            }
            if (normalized.startsWith("fc") ||
                normalized.startsWith("fd") ||
                normalized.startsWith("fe8") ||
                normalized.startsWith("fe9") ||
                normalized.startsWith("fea") ||
                normalized.startsWith("feb") ||
                normalized.startsWith("ff")
            ) {
                return true
            }
            val parsedAddr = runCatching { InetAddress.getByName(normalized) }.getOrNull()
            if (parsedAddr != null && isBlockedPublicAddress(parsedAddr)) return true
        }
        return false
    }

    /**
     * Returns true if [addr] belongs to loopback, wildcard, link-local, RFC1918 site-local,
     * multicast, IPv4 `0.0.0.0/8`, CGNAT `100.64.0.0/10`, reserved `>= 224.0.0.0`, IPv6 ULA `fc00::/7`,
     * or IPv4-mapped private IPv6 ranges (`::ffff:a.b.c.d`).
     */
    fun isBlockedPublicAddress(addr: InetAddress): Boolean {
        if (addr.isLoopbackAddress || addr.isAnyLocalAddress || addr.isLinkLocalAddress ||
            addr.isSiteLocalAddress || addr.isMulticastAddress
        ) {
            return true
        }
        val b = addr.address
        if (b.size == 4) {
            val first = b[0].toInt() and 0xFF
            val second = b[1].toInt() and 0xFF
            if (first == 0 || first >= 224) return true
            if (first == 100 && (second and 0xC0) == 64) return true
            if (first == 127 || first == 10) return true
            if (first == 192 && second == 168) return true
            if (first == 172 && second in 16..31) return true
            if (first == 169 && second == 254) return true
        }
        if (b.size == 16) {
            // IPv6 ULA fc00::/7
            if ((b[0].toInt() and 0xFE) == 0xFC) return true
            // IPv6 multicast ff00::/8
            if ((b[0].toInt() and 0xFF) == 0xFF) return true
            // IPv4-mapped IPv6 ::ffff:a.b.c.d
            val isMapped = (0 until 10).all { b[it].toInt() == 0 } &&
                (b[10].toInt() and 0xFF) == 0xFF &&
                (b[11].toInt() and 0xFF) == 0xFF
            if (isMapped) {
                val ipv4 = InetAddress.getByAddress(b.copyOfRange(12, 16))
                if (isBlockedPublicAddress(ipv4)) return true
            }
            // IPv4-compatible IPv6 ::a.b.c.d
            val isCompat = (0 until 12).all { b[it].toInt() == 0 } &&
                !(b[12].toInt() == 0 && b[13].toInt() == 0 && b[14].toInt() == 0 && b[15].toInt() <= 1)
            if (isCompat) {
                val ipv4 = InetAddress.getByAddress(b.copyOfRange(12, 16))
                if (isBlockedPublicAddress(ipv4)) return true
            }
        }
        return false
    }

    /**
     * Validates a raw URL string for embedded userinfo spoofing before OkHttp/URI parsing.
     * Note: checks authority section before first `/`, `?`, or `#` after `://`.
     */
    fun hasRawUserInfoOrNonCanonicalHost(rawUrl: String): Boolean {
        val afterScheme = rawUrl.substringAfter("://", "")
        if (afterScheme.isEmpty()) return true
        val authority = afterScheme.substringBefore('/').substringBefore('?').substringBefore('#')
        if (authority.contains('@')) return true
        val rawHost = if (authority.startsWith('[')) {
            authority.substringAfter('[').substringBefore(']')
        } else {
            authority.substringBefore(':')
        }
        if (rawHost.isBlank()) return true
        // Reject raw IPv4-mapped IPv6 or non-canonical numeric host encodings (octal/hex/integer)
        val lower = rawHost.lowercase()
        if (lower.contains("::ffff:")) return true
        if (!lower.contains(':') && !lower.contains('.') && suspiciousNonDecimalIpv4Rx.matches(lower)) return true
        val parts = lower.split('.')
        if (parts.size in 2..4 && parts.all { suspiciousNonDecimalIpv4Rx.matches(it) }) {
            if (parts.size != 4 || parts.any { !canonicalIpv4PartRx.matches(it) }) return true
        }
        return false
    }

    /**
     * Validates a user-supplied external public HTTPS URL:
     * - Rejects blank, control characters, malformed URLs, embedded credentials (`user:pass@`),
     *   octal/integer/hex/IPv4-mapped host tricks.
     * - Strictly requires `https://` scheme.
     * - Rejects loopback, RFC1918, link-local, `0.0.0.0/8`, CGNAT, IPv6 ULA, and local DNS suffixes.
     * - Optionally verifies DNS resolution does not map to any blocked non-public IP.
     */
    fun validatePublicHttpsUrl(rawUrl: String, resolveDns: Boolean = false): HttpUrl {
        val trimmed = rawUrl.trim()
        require(trimmed.isNotEmpty() && trimmed.none { it.isISOControl() }) {
            tr("外部地址不能为空或包含控制字符", "External URL must not be blank or contain control characters")
        }
        if (hasRawUserInfoOrNonCanonicalHost(trimmed)) {
            throw SecurityException(tr("外部地址包含非法凭据或非规范主机名", "External URL contains embedded credentials or non-canonical host"))
        }
        val parsed = trimmed.toHttpUrlOrNull()
            ?: throw IllegalArgumentException(tr("外部地址格式无效", "Invalid external URL"))
        if (!parsed.scheme.equals("https", ignoreCase = true)) {
            throw SecurityException(tr("公网外部地址必须使用 HTTPS", "Public external URLs must use HTTPS"))
        }
        if (parsed.username.isNotEmpty() || parsed.password.isNotEmpty()) {
            throw SecurityException(tr("外部地址不能包含内嵌账号密码", "External URL cannot contain embedded credentials"))
        }
        if (isRestrictedNonPublicHost(parsed.host)) {
            throw SecurityException(tr("禁止访问内网或受限主机地址", "Blocked restricted non-public host"))
        }
        if (resolveDns) {
            val addresses = try {
                InetAddress.getAllByName(parsed.host)
            } catch (_: Exception) {
                throw SecurityException(tr("无法解析外部主机名", "Unresolvable external host"))
            }
            if (addresses.isEmpty() || addresses.any(::isBlockedPublicAddress)) {
                throw SecurityException(tr("外部主机解析到了受限内网 IP", "Blocked restricted IP for external host"))
            }
        }
        return parsed
    }

    /**
     * Validates an external URL or placeholder URL template (`{title}`, `{artist}`, `{album}`, `{duration}`).
     * Ensures placeholders cannot alter scheme, host, or port (preventing host-injection SSRF).
     */
    fun validateExternalTemplateUrl(rawTemplate: String): String {
        val trimmed = rawTemplate.trim()
        require(trimmed.isNotEmpty() && trimmed.none { it.isISOControl() }) {
            tr("外部源地址不能为空", "External source URL must not be blank")
        }
        val probeA = templatePlaceholderRx.replace(trimmed, "sample")
        val probeB = templatePlaceholderRx.replace(trimmed, "other")
        val parsedA = validatePublicHttpsUrl(probeA, resolveDns = false)
        val parsedB = validatePublicHttpsUrl(probeB, resolveDns = false)
        require(
            parsedA.scheme.equals(parsedB.scheme, ignoreCase = true) &&
                parsedA.host.equals(parsedB.host, ignoreCase = true) &&
                parsedA.port == parsedB.port,
        ) {
            tr("占位符不允许出现在协议、域名或端口中", "Placeholders are not allowed in URL scheme, host, or port")
        }
        require(parsedA.fragment == null) {
            tr("外部源地址不能包含 # 片段", "External source URL cannot contain fragments")
        }
        return trimmed.trimEnd('/')
    }

    /**
     * Validates a radio stream URL:
     * - By default (`allowPrivateLan = false`), strictly enforces public HTTPS + non-private host.
     * - When `allowPrivateLan = true` (ONLY for stations originating from a connected LAN music server),
     *   allows validated private literal IPv4 / loopback `http://` or `https://` streams, while still
     *   forbidding public `http://`, embedded credentials, and non-canonical IP tricks.
     */
    fun validateRadioStreamUrl(rawUrl: String, allowPrivateLan: Boolean = false): HttpUrl {
        val trimmed = rawUrl.trim()
        require(trimmed.isNotEmpty() && trimmed.none { it.isISOControl() }) {
            tr("电台流地址无效", "Invalid radio stream URL")
        }
        if (hasRawUserInfoOrNonCanonicalHost(trimmed)) {
            throw SecurityException(tr("电台地址包含非法凭据或非规范主机名", "Radio URL contains credentials or non-canonical host"))
        }
        val parsed = trimmed.toHttpUrlOrNull()
            ?: throw IllegalArgumentException(tr("电台流地址格式无效", "Invalid radio stream URL"))
        if (parsed.username.isNotEmpty() || parsed.password.isNotEmpty()) {
            throw SecurityException(tr("电台地址不能包含内嵌账号密码", "Radio URL cannot contain embedded credentials"))
        }
        if (!allowPrivateLan) {
            return validatePublicHttpsUrl(trimmed, resolveDns = false)
        }
        val isHttps = parsed.scheme.equals("https", ignoreCase = true)
        val isHttp = parsed.scheme.equals("http", ignoreCase = true)
        require(isHttps || isHttp) { tr("电台地址仅支持 HTTP(S)", "Radio URL must use HTTP(S)") }
        if (isHttp && !isPrivateHost(parsed.host)) {
            throw SecurityException(tr("公网电台流必须使用 HTTPS", "Public radio streams must use HTTPS"))
        }
        return parsed
    }

    /**
     * Validates a music server base URL (4 server types: Navidrome/Subsonic, Jellyfin, Emby, Plex).
     * Public domains/IPs MUST use `https://`; plain `http://` is allowed ONLY for strictly validated
     * private literal IPv4 / loopback addresses.
     */
    fun validateServerBaseUrl(rawUrl: String): String {
        val trimmed = rawUrl.trim().trimEnd('/')
        require(trimmed.isNotEmpty() && trimmed.none { it.isISOControl() }) {
            tr("服务器地址不能为空", "Server address is required")
        }
        val withScheme = if ("://" in trimmed) trimmed else "https://$trimmed"
        if (hasRawUserInfoOrNonCanonicalHost(withScheme)) {
            throw IllegalArgumentException(
                tr("服务器地址不能包含账号凭据或非规范 IP 格式", "Server address cannot contain credentials or non-canonical IP format"),
            )
        }
        val uri = URI(withScheme)
        val scheme = uri.scheme?.lowercase().orEmpty()
        val host = uri.host?.trim().orEmpty()
        require(scheme in setOf("https", "http") && host.isNotEmpty() &&
            uri.userInfo == null && uri.rawQuery == null && uri.fragment == null) {
            tr("请输入不含账号、查询参数的 HTTP(S) 服务器地址", "Enter an HTTP(S) server address without credentials or query parameters")
        }
        require(scheme == "https" || isPrivateHost(host)) {
            tr("出于安全考虑，公网服务器必须使用 https；仅本机或局域网地址允许 http", "For security, public servers must use https; http is only allowed for local or LAN addresses")
        }
        return uri.toASCIIString().trimEnd('/')
    }

    /** Reads response body up to [maxBytes], throwing [SecurityException] if exceeded. */
    fun readBoundedBytes(response: Response, maxBytes: Int): ByteArray {
        val body = response.body ?: return ByteArray(0)
        val declared = body.contentLength()
        if (declared > maxBytes.toLong()) {
            throw SecurityException("HTTP response exceeds $maxBytes bytes limit")
        }
        body.byteStream().use { input ->
            val out = ByteArrayOutputStream()
            val buf = ByteArray(8192)
            var total = 0
            while (true) {
                val n = input.read(buf)
                if (n < 0) break
                total += n
                if (total > maxBytes) {
                    throw SecurityException("HTTP response exceeds $maxBytes bytes limit")
                }
                out.write(buf, 0, n)
            }
            return out.toByteArray()
        }
    }

    fun redactUrl(rawUrl: String): String = DiagLogger.redact(rawUrl)

    /**
     * Custom OkHttp [Dns] that filters out loopback, private/RFC1918, link-local, CGNAT,
     * multicast, IPv6 ULA, and IPv4-mapped private IPv6 addresses at actual socket-connect
     * resolution time, closing the TOCTOU window against DNS rebinding attacks.
     */
    open class SafePublicDns(
        private val delegate: Dns = Dns.SYSTEM,
    ) : Dns {
        override fun lookup(hostname: String): List<InetAddress> {
            if (isRestrictedNonPublicHost(hostname)) {
                throw UnknownHostException("Blocked restricted external host")
            }
            val resolved = delegate.lookup(hostname)
            if (resolved.isEmpty()) {
                throw UnknownHostException("No addresses resolved for external host")
            }
            val safe = resolved.filterNot(::isBlockedPublicAddress)
            if (safe.isEmpty()) {
                throw UnknownHostException("Blocked restricted IP for external host")
            }
            return safe
        }
    }

    internal class StrictHttpsPolicyInterceptor : Interceptor {
        override fun intercept(chain: Interceptor.Chain): Response {
            val request = chain.request()
            val url = request.url
            if (url.scheme.equals("http", ignoreCase = true) && !isPrivateHost(url.host)) {
                throw IOException("Cleartext HTTP is not allowed for public host")
            }
            return chain.proceed(request)
        }
    }

    internal class PublicHttpsOnlyInterceptor : Interceptor {
        override fun intercept(chain: Interceptor.Chain): Response {
            val request = chain.request()
            val url = request.url
            if (!url.scheme.equals("https", ignoreCase = true)) {
                throw IOException("External requests strictly require HTTPS")
            }
            if (url.username.isNotEmpty() || url.password.isNotEmpty() || isRestrictedNonPublicHost(url.host)) {
                throw IOException("Blocked restricted non-public host")
            }
            return chain.proceed(request)
        }
    }

    internal class StripServerAuthInterceptor : Interceptor {
        override fun intercept(chain: Interceptor.Chain): Response {
            val original = chain.request()
            val builder = original.newBuilder()
            for (name in original.headers.names()) {
                if (name.lowercase() in setOf(
                        "authorization", "cookie", "x-plex-token", "x-emby-token", "x-nd-authorization", "proxy-authorization",
                    )
                ) {
                    builder.removeHeader(name)
                }
            }
            return chain.proceed(builder.build())
        }
    }
}
