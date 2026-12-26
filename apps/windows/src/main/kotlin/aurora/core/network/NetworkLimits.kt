package aurora.core.network

import java.net.ProxySelector
import java.net.URI
import java.net.InetAddress
import java.net.http.HttpClient
import java.net.http.HttpResponse
import java.nio.ByteBuffer
import java.time.Duration
import java.util.concurrent.Flow
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/** Shared HTTP client with redirects disabled (prevents per-call SelectorManager thread leaks and token leakage). */
internal val sharedHttpNoRedirect: HttpClient by lazy {
    HttpClient.newBuilder()
        .connectTimeout(Duration.ofSeconds(10))
        .followRedirects(HttpClient.Redirect.NEVER)
        .build()
}

/**
 * Dedicated HTTP/1.1 streaming client for [ServerStreamProxy].
 * Avoids Java HttpClient HTTP/2 flow-control stalls when libmpv pauses reading
 * from the loopback socket while playing from its read-ahead buffer.
 */
internal val streamHttpNoRedirect: HttpClient by lazy {
    HttpClient.newBuilder()
        .version(HttpClient.Version.HTTP_1_1)
        .connectTimeout(Duration.ofSeconds(10))
        .followRedirects(HttpClient.Redirect.NEVER)
        .build()
}

/** Shared HTTP client that follows normal redirects (only for non-authenticated public endpoints like update checks). */
internal val sharedHttpFollowRedirect: HttpClient by lazy {
    HttpClient.newBuilder()
        .connectTimeout(Duration.ofSeconds(10))
        .followRedirects(HttpClient.Redirect.NORMAL)
        .build()
}

/**
 * Dedicated HTTP/1.1 client for update checks/downloads that respects the OS system proxy
 * (via `-Djava.net.useSystemProxies=true`) and avoids stale long-lived HTTP/2 socket reuse
 * after sleep/wake or VPN/TUN transitions.
 */
internal val updateHttpClient: HttpClient by lazy {
    HttpClient.newBuilder()
        .version(HttpClient.Version.HTTP_1_1)
        .connectTimeout(Duration.ofSeconds(8))
        .followRedirects(HttpClient.Redirect.NORMAL)
        .proxy(ProxySelector.getDefault())
        .build()
}

/** Direct (NO_PROXY) HTTP/1.1 fallback client used if a configured system proxy is unreachable. */
internal val updateHttpDirectClient: HttpClient by lazy {
    HttpClient.newBuilder()
        .version(HttpClient.Version.HTTP_1_1)
        .connectTimeout(Duration.ofSeconds(8))
        .followRedirects(HttpClient.Redirect.NORMAL)
        .proxy(HttpClient.Builder.NO_PROXY)
        .build()
}

// Reject oversized chunks before the accumulating subscriber takes ownership.
internal fun limitedBytes(limit: Int): HttpResponse.BodyHandler<ByteArray> = HttpResponse.BodyHandler {
    val sink = HttpResponse.BodySubscribers.ofByteArray()
    object : HttpResponse.BodySubscriber<ByteArray> by sink {
        private lateinit var subscription: Flow.Subscription
        private var remaining = limit.toLong()
        private var rejected = false
        override fun onSubscribe(value: Flow.Subscription) {
            subscription = value
            sink.onSubscribe(value)
        }
        override fun onNext(item: List<ByteBuffer>) {
            if (rejected) return
            remaining -= item.sumOf { it.remaining().toLong() }
            if (remaining < 0) {
                rejected = true
                subscription.cancel()
                sink.onError(java.io.IOException("HTTP response too large"))
            } else sink.onNext(item)
        }
    }
}

internal fun limitedText(limit: Int): HttpResponse.BodyHandler<String> = HttpResponse.BodyHandler { info ->
    HttpResponse.BodySubscribers.mapping(limitedBytes(limit).apply(info)) { it.toString(Charsets.UTF_8) }
}

// Only for third-party directory data. User-configured music servers may be on a LAN.
internal fun publicContent(uri: URI): URI {
    val raw = uri.toASCIIString()
    require(uri.scheme in setOf("http", "https") && !uri.host.isNullOrBlank() && uri.userInfo == null)
    require(!HttpClients.hasRawUserInfoOrNonCanonicalHost(raw)) {
        tr("地址包含非法凭据或非规范主机名", "URL contains embedded credentials or non-canonical host")
    }
    require(!HttpClients.isRestrictedNonPublicHost(uri.host.orEmpty())) {
        tr("禁止访问内网或受限主机地址", "Blocked restricted non-public host")
    }
    val addresses = InetAddress.getAllByName(uri.host)
    require(addresses.isNotEmpty() && addresses.none(HttpClients::isBlockedPublicAddress)) {
        tr("外部主机解析到了受限内网 IP", "Blocked restricted IP for external host")
    }
    return uri
}

internal fun publicServer(raw: String): String {
    if (raw.isBlank()) return ""
    val base = Jellyfin.normalizedBase(raw)
    require(URI(base).scheme.equals("https", true)) {
        tr("公网服务器必须使用 HTTPS", "Public servers require HTTPS")
    }
    return base
}

/** Verifies magic bytes for JPEG, PNG, GIF, WebP, or BMP raster images; rejects SVG/HTML/XML/JSON payloads. */
internal fun isValidRasterImage(bytes: ByteArray, contentType: String = ""): Boolean {
    if (bytes.size < 12) return false
    val ct = contentType.substringBefore(';').trim().lowercase()
    if (ct.isNotEmpty() && (ct.contains("svg") || ct.startsWith("text/") || ct.contains("html") || ct.contains("xml") || ct.contains("json"))) {
        return false
    }
    val b0 = bytes[0].toInt() and 0xFF
    val b1 = bytes[1].toInt() and 0xFF
    val b2 = bytes[2].toInt() and 0xFF
    val b3 = bytes[3].toInt() and 0xFF
    // JPEG: FF D8 FF
    if (b0 == 0xFF && b1 == 0xD8 && b2 == 0xFF) return true
    // PNG: 89 50 4E 47 0D 0A 1A 0A
    if (b0 == 0x89 && b1 == 0x50 && b2 == 0x4E && b3 == 0x47 &&
        (bytes[4].toInt() and 0xFF) == 0x0D && (bytes[5].toInt() and 0xFF) == 0x0A &&
        (bytes[6].toInt() and 0xFF) == 0x1A && (bytes[7].toInt() and 0xFF) == 0x0A
    ) return true
    // GIF: GIF87a / GIF89a
    if (b0 == 0x47 && b1 == 0x49 && b2 == 0x46 && b3 == 0x38 &&
        ((bytes[4].toInt() and 0xFF) == 0x37 || (bytes[4].toInt() and 0xFF) == 0x39) &&
        (bytes[5].toInt() and 0xFF) == 0x61
    ) return true
    // WebP: RIFF....WEBP
    if (b0 == 0x52 && b1 == 0x49 && b2 == 0x46 && b3 == 0x46 &&
        (bytes[8].toInt() and 0xFF) == 0x57 && (bytes[9].toInt() and 0xFF) == 0x45 &&
        (bytes[10].toInt() and 0xFF) == 0x42 && (bytes[11].toInt() and 0xFF) == 0x50
    ) return true
    // BMP: BM
    if (b0 == 0x42 && b1 == 0x4D) return true
    return false
}

internal fun TransportConfig.sameDestination(other: TransportConfig): Boolean {
    if (kind != other.kind || user != other.user) return false
    return when (kind) {
        "sftp" -> host == other.host && lanHost == other.lanHost && defaultPort == other.defaultPort
        "smb" -> host == other.host && share == other.share && domain == other.domain
        else -> effectiveLanUrl == other.effectiveLanUrl && effectiveWanUrl == other.effectiveWanUrl
    }
}

internal fun checkedUploadEndpoint(cfg: TransportConfig) {
    when (cfg.kind) {
        "webdav" -> {
            if (cfg.effectiveLanUrl.isNotBlank()) Jellyfin.normalizedBase(cfg.effectiveLanUrl)
            if (cfg.wanUrl.isNotBlank() && cfg.wanUrl != cfg.lanUrl) publicServer(cfg.wanUrl)
        }
        "smb" -> {
            val targetHost = cfg.host.trim().removePrefix("\\\\").trimEnd('\\')
            require(SmbTransport.isAllowedLanSmbHost(targetHost)) {
                tr("出于安全考虑，SMB 仅允许连接本机或局域网内网地址", "For security, SMB is only allowed on localhost or private LAN hosts")
            }
        }
    }
}

/** Per-IP sliding-window connection rate limiter for LAN TCP listeners (pairing / listen-together). */
internal class PeerRateLimiter(private val maxPerWindow: Int, private val windowMs: Long) {
    private val buckets = HashMap<String, ArrayDeque<Long>>()

    @Synchronized
    fun allow(ip: String): Boolean {
        val now = System.currentTimeMillis()
        val cutoff = now - windowMs
        if (buckets.size > 256) {
            buckets.entries.removeIf { (_, q) ->
                while (q.isNotEmpty() && q.first() < cutoff) q.removeFirst()
                q.isEmpty()
            }
        }
        val key = ip.ifBlank { "unknown" }
        val q = buckets.getOrPut(key) { ArrayDeque() }
        while (q.isNotEmpty() && q.first() < cutoff) q.removeFirst()
        if (q.size >= maxPerWindow) return false
        q.addLast(now)
        return true
    }
}
