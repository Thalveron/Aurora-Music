package aurora.features.plugins

import aurora.core.i18n.tr
import aurora.core.logging.DiagLogger
import java.net.InetAddress
import java.net.URI
import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.charset.CodingErrorAction
import java.nio.charset.StandardCharsets
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/**
 * Security boundary and sanitization helpers for untrusted third-party music plugins.
 *
 * Enforces:
 * - http/https only (blocks file://, ftp://, data:, jar:, etc.)
 * - blocks loopback, link-local, and unspecified host addresses in production
 * - strict response size and timeout bounds
 * - credential/token/cookie/header redaction for logs and error summaries
 * - safe UTF-8 decoding for lyrics
 */
internal object PluginSecurity {
    const val DEFAULT_TIMEOUT_MS = 12_000L
    const val MAX_TIMEOUT_MS = 20_000L
    const val MAX_RESPONSE_BYTES = 4 * 1024 * 1024 // 4 MiB
    const val MAX_SCRIPT_BYTES = 2 * 1024 * 1024 // 2 MiB

    /**
     * Test-only escape hatch so local unit tests can point mock plugins at an in-process
     * loopback mock HTTP server without touching the internet. Production code never sets this.
     */
    @Volatile
    internal var allowLoopbackForTests: Boolean = false

    private val extraSecretQueryRx = Regex(
        """(?i)([?&](?:cookie|sign|secret|session|sid|uin|qq|vkey|purview|credential|jwt)=)([^&\s"']+)""",
    )
    private val headerValueRx = Regex(
        """(?i)\b((?:authorization|proxy-authorization|cookie|set-cookie|x-api-key|x-auth-token|x-token|x-access-token|x-plex-token|x-emby-token)\s*[:=]\s*)([^\r\n]+)""",
    )
    private val bearerRx = Regex("""(?i)\b(Bearer\s+)[A-Za-z0-9._~+/=-]+""")

    fun redact(text: String?): String {
        if (text.isNullOrEmpty()) return ""
        var s = DiagLogger.redact(text)
        s = headerValueRx.replace(s, "$1***")
        s = extraSecretQueryRx.replace(s, "$1***")
        s = bearerRx.replace(s, "$1***")
        return s
    }

    fun redactHeaders(headers: Map<String, String>): Map<String, String> {
        val sensitive = setOf(
            "authorization", "proxy-authorization", "cookie", "set-cookie",
            "x-api-key", "x-auth-token", "x-token", "x-access-token",
            "x-plex-token", "x-emby-token",
        )
        return headers.mapValues { (k, v) ->
            if (k.lowercase() in sensitive) "***" else redact(v)
        }
    }

    /**
     * Validates that [rawUrl] is an allowed http/https URL and does not target local files,
     * loopback administration ports, or link-local metadata services.
     */
    fun validateUrl(rawUrl: String): URI {
        val trimmed = rawUrl.trim()
        require(trimmed.isNotEmpty()) { "URL must not be blank" }
        val uri = try {
            URI(trimmed)
        } catch (_: Exception) {
            try {
                URI(sanitizeLooseUrl(trimmed))
            } catch (_: Exception) {
                throw IllegalArgumentException("Invalid URL syntax: ${redact(trimmed)}")
            }
        }
        val scheme = uri.scheme?.lowercase().orEmpty()
        if (scheme != "http" && scheme != "https") {
            throw SecurityException("Blocked disallowed URL scheme '$scheme'")
        }
        if (uri.userInfo != null) {
            throw SecurityException("Blocked URL containing embedded credentials")
        }
        val host = uri.host?.trim()?.lowercase().orEmpty()
        if (host.isEmpty()) {
            throw IllegalArgumentException("URL host is missing")
        }
        if (!allowLoopbackForTests) {
            if (host == "localhost" || host.endsWith(".localhost") || host.endsWith(".local") ||
                host.endsWith(".internal") || host == "0.0.0.0" || host == "[::1]" || host == "::1"
            ) {
                throw SecurityException("Blocked restricted host '$host'")
            }
            val addresses = try {
                InetAddress.getAllByName(host)
            } catch (_: Exception) {
                throw SecurityException("Blocked unresolvable host '$host'")
            }
            for (addr in addresses) {
                if (isBlockedAddress(addr)) {
                    throw SecurityException("Blocked restricted address for host '$host'")
                }
            }
        }
        return uri
    }

    /**
     * Validates a remote plugin script or subscription manifest URL.
     * Enforces HTTPS on public networks so executable JavaScript cannot be MITM-tampered in transit.
     */
    fun validateDownloadUrl(rawUrl: String): URI {
        val uri = validateUrl(rawUrl)
        if (!allowLoopbackForTests && !uri.scheme.equals("https", ignoreCase = true)) {
            throw SecurityException(
                aurora.core.i18n.tr(
                    "出于安全考虑，远程插件和订阅必须使用 HTTPS 地址",
                    "For security, remote plugin scripts and subscriptions must use HTTPS",
                ),
            )
        }
        return uri
    }

    private fun isBlockedAddress(addr: InetAddress): Boolean {
        if (addr.isLoopbackAddress || addr.isAnyLocalAddress || addr.isLinkLocalAddress ||
            addr.isSiteLocalAddress || addr.isMulticastAddress
        ) {
            return true
        }
        val b = addr.address
        // IPv4 CGNAT 100.64.0.0/10
        if (b.size == 4 && (b[0].toInt() and 0xff) == 100 && (b[1].toInt() and 0xc0) == 64) {
            return true
        }
        // IPv6 ULA fc00::/7
        if (b.size == 16 && (b[0].toInt() and 0xfe) == 0xfc) {
            return true
        }
        return false
    }

    fun sanitizeTimeoutMs(requestedMs: Long?): Long =
        (requestedMs ?: DEFAULT_TIMEOUT_MS).coerceIn(1_000L, MAX_TIMEOUT_MS)

    /**
     * Percent-encodes illegal URI characters (such as spaces, parentheses, brackets, and
     * raw non-ASCII bytes in query strings) that third-party plugins occasionally emit unencoded.
     */
    private fun sanitizeLooseUrl(raw: String): String {
        val sb = StringBuilder(raw.length + 16)
        val bytes = raw.toByteArray(StandardCharsets.UTF_8)
        for (b in bytes) {
            val c = b.toInt() and 0xFF
            val allowed = (c in 'a'.code..'z'.code) ||
                (c in 'A'.code..'Z'.code) ||
                (c in '0'.code..'9'.code) ||
                c == '-'.code || c == '_'.code || c == '.'.code || c == '~'.code ||
                c == ':'.code || c == '/'.code || c == '?'.code || c == '#'.code ||
                c == '['.code || c == ']'.code || c == '@'.code || c == '!'.code ||
                c == '$'.code || c == '&'.code || c == '\''.code || c == '('.code ||
                c == ')'.code || c == '*'.code || c == '+'.code || c == ','.code ||
                c == ';'.code || c == '='.code || c == '%'.code
            if (allowed) {
                sb.append(c.toChar())
            } else {
                sb.append('%')
                sb.append("0123456789ABCDEF"[c ushr 4])
                sb.append("0123456789ABCDEF"[c and 0x0F])
            }
        }
        return sb.toString()
    }

    /**
     * Decodes [bytes] strictly as UTF-8 first, falling back to UTF-8 with replacement if
     * malformed sequences exist, and strips BOM + normalizes line endings.
     */
    fun decodeUtf8Safe(bytes: ByteArray): String {
        if (bytes.isEmpty()) return ""
        val decoded = try {
            val decoder = StandardCharsets.UTF_8.newDecoder()
                .onMalformedInput(CodingErrorAction.REPORT)
                .onUnmappableCharacter(CodingErrorAction.REPORT)
            decoder.decode(ByteBuffer.wrap(bytes)).toString()
        } catch (_: CharacterCodingException) {
            String(bytes, StandardCharsets.UTF_8)
        }
        return normalizeLyricText(decoded)
    }

    fun normalizeLyricText(raw: String): String {
        if (raw.isEmpty()) return ""
        return raw.removePrefix("\uFEFF")
            .replace("\r\n", "\n")
            .replace('\r', '\n')
            .trim()
    }
}
