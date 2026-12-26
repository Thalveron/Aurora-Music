package aurora.features.servers

import aurora.core.logging.DiagLogger
import aurora.core.network.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import java.net.Inet4Address
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.URI

internal enum class ServerRoute {
    LAN_PRIMARY,
    PUBLIC_HTTPS,
}

internal data class ResolvedServerRoute<T>(
    val route: ServerRoute,
    val resolvedUrl: String,
    val value: T,
    val fellBackToPublic: Boolean,
)

/**
 * Dual-address route resolver with Android H1-grade cleartext LAN identity verification:
 *
 * - Public domains/IPs strictly require `https://`.
 * - Before sending ANY credentials to a cleartext `http://` LAN address:
 *   - **Jellyfin / Emby**: performs an unauthenticated `GET /System/Info/Public` (or `/emby/System/Info/Public`)
 *     and compares `Id` against [expectedRemoteServerId].
 *   - **Plex**: performs an unauthenticated `GET /identity` and compares `machineIdentifier`
 *     against [expectedRemoteServerId].
 *   - **Subsonic / Navidrome**: only probes cleartext LAN when [isTrustedLanEnvironment] confirms
 *     the host is in a matching private LAN network (otherwise skips cleartext LAN completely and
 *     routes directly to public HTTPS without ever transmitting credentials in cleartext).
 */
internal object ServerEndpointResolver {
    const val DEFAULT_LAN_PROBE_TIMEOUT_MS: Long = 1_800L
    private const val MAX_IDENTITY_BYTES = 256 * 1024
    private val plexMachineIdAttrRx = Regex("""machineIdentifier\s*=\s*"([^"]+)"""", RegexOption.IGNORE_CASE)
    private val subsonicXmlTypeRx = Regex("""<subsonic-response\b[^>]*\btype\s*=\s*"([^"]*)"""", RegexOption.IGNORE_CASE)
    private val subsonicXmlVerRx = Regex("""<subsonic-response\b[^>]*\bversion\s*=\s*"([^"]+)"""", RegexOption.IGNORE_CASE)
    private val virtualAdapterHintRx = Regex("""(?i)\b(virtual|vmware|vbox|hyper-v|vethernet|wsl|docker|tap|tun|wireguard|tailscale|zerotier|hamachi|loopback|vpn)\b""")

    data class LocalLanSubnet(
        val address: Inet4Address,
        val prefixLength: Int,
    )

    data class SubsonicPingIdentity(
        val type: String,
        val version: String,
        val serverVersion: String,
    ) {
        val identityId: String
            get() = "subsonic:" + type.trim().lowercase().ifEmpty { "generic" }
    }

    fun isCleartextHttpUrl(url: String): Boolean =
        url.trim().startsWith("http://", ignoreCase = true)

    /**
     * Unauthenticated Subsonic / Navidrome probe (`GET /rest/ping.view?f=json&v=1.16.1&c=AuroraMusic`).
     * Never transmits `u`, `t`, `s`, `p`, `Authorization`, or `Cookie`.
     * Accepts any valid `subsonic-response` envelope (including unauthenticated error code 10/40)
     * to confirm a real Subsonic-compatible server is listening before any credentialed call.
     */
    fun fetchSubsonicUnauthenticatedPing(
        baseUrl: String,
        client: OkHttpClient = HttpClients.probeClient(DEFAULT_LAN_PROBE_TIMEOUT_MS),
    ): SubsonicPingIdentity? {
        val base = runCatching { HttpClients.validateServerBaseUrl(baseUrl) }.getOrNull() ?: return null
        val probeHttp = client.newBuilder()
            .addInterceptor(HttpClients.StripServerAuthInterceptor())
            .build()
        val request = Request.Builder()
            .url("$base/rest/ping.view?f=json&v=1.16.1&c=AuroraMusic")
            .header("Accept", "application/json, application/xml")
            .get()
            .build()
        return try {
            probeHttp.newCall(request).execute().use { response ->
                if (response.code !in setOf(200, 400, 401)) return null
                val body = HttpClients.readBoundedBytes(response, MAX_IDENTITY_BYTES).toString(Charsets.UTF_8)
                val root = JsonDoc.obj(body)
                val subObj = root?.get("subsonic-response") as? kotlinx.serialization.json.JsonObject
                if (subObj != null) {
                    val status = subObj.str("status").trim()
                    val version = subObj.str("version").trim()
                    if (status.isEmpty() && version.isEmpty()) return null
                    val type = subObj.str("type").trim()
                    val serverVersion = subObj.str("serverVersion").trim()
                    return SubsonicPingIdentity(type = type, version = version, serverVersion = serverVersion)
                }
                val xmlVer = subsonicXmlVerRx.find(body)?.groupValues?.getOrNull(1)?.trim().orEmpty()
                if (xmlVer.isNotEmpty()) {
                    val xmlType = subsonicXmlTypeRx.find(body)?.groupValues?.getOrNull(1)?.trim().orEmpty()
                    return SubsonicPingIdentity(type = xmlType, version = xmlVer, serverVersion = "")
                }
                null
            }
        } catch (e: Exception) {
            DiagLogger.warnThrottled(
                "lan-id-subsonic",
                "ServerEndpointResolver",
                "Subsonic unauthenticated ping probe failed: ${e.javaClass.simpleName}",
            )
            null
        }
    }

    fun fetchSubsonicServerIdentityId(
        baseUrl: String,
        client: OkHttpClient = HttpClients.probeClient(DEFAULT_LAN_PROBE_TIMEOUT_MS),
    ): String? = fetchSubsonicUnauthenticatedPing(baseUrl, client)?.identityId

    /**
     * Unauthenticated identity probe for Jellyfin / Emby (`/System/Info/Public` or `/emby/System/Info/Public`).
     * Never sends any Authorization, X-Emby-Token, or Cookie header.
     */
    fun fetchJellyfinPublicServerId(
        baseUrl: String,
        client: OkHttpClient = HttpClients.probeClient(DEFAULT_LAN_PROBE_TIMEOUT_MS),
    ): String? {
        val base = runCatching { HttpClients.validateServerBaseUrl(baseUrl) }.getOrNull() ?: return null
        val paths = listOf("/System/Info/Public", "/emby/System/Info/Public")
        for (path in paths) {
            val request = Request.Builder()
                .url("$base$path")
                .header("Accept", "application/json")
                .get()
                .build()
            try {
                client.newCall(request).execute().use { response ->
                    if (response.code !in 200..299) return@use
                    val body = HttpClients.readBoundedBytes(response, MAX_IDENTITY_BYTES).toString(Charsets.UTF_8)
                    val id = JsonDoc.obj(body)?.str("Id")?.trim().orEmpty()
                    if (id.isNotEmpty()) return id
                }
            } catch (e: Exception) {
                DiagLogger.warnThrottled(
                    "lan-id-jf",
                    "ServerEndpointResolver",
                    "Jellyfin/Emby public identity probe failed: ${e.javaClass.simpleName}",
                )
            }
        }
        return null
    }

    /**
     * Unauthenticated identity probe for Plex (`/identity`).
     * Never sends `X-Plex-Token` or any credentials.
     */
    fun fetchPlexMachineIdentifier(
        baseUrl: String,
        client: OkHttpClient = HttpClients.probeClient(DEFAULT_LAN_PROBE_TIMEOUT_MS),
    ): String? {
        val base = runCatching { HttpClients.validateServerBaseUrl(baseUrl) }.getOrNull() ?: return null
        val request = Request.Builder()
            .url("$base/identity")
            .header("Accept", "application/json, application/xml")
            .get()
            .build()
        return try {
            client.newCall(request).execute().use { response ->
                if (response.code !in 200..299) return null
                val body = HttpClients.readBoundedBytes(response, MAX_IDENTITY_BYTES).toString(Charsets.UTF_8)
                val fromJson = JsonDoc.mediaContainer(body)?.str("machineIdentifier")?.trim().orEmpty()
                if (fromJson.isNotEmpty()) return fromJson
                val fromRootJson = JsonDoc.obj(body)?.str("machineIdentifier")?.trim().orEmpty()
                if (fromRootJson.isNotEmpty()) return fromRootJson
                plexMachineIdAttrRx.find(body)?.groupValues?.getOrNull(1)?.trim()?.takeIf { it.isNotEmpty() }
            }
        } catch (e: Exception) {
            DiagLogger.warnThrottled(
                "lan-id-plex",
                "ServerEndpointResolver",
                "Plex identity probe failed: ${e.javaClass.simpleName}",
            )
            null
        }
    }

    /**
     * Verifies whether the current host is on a trusted home/small-office LAN matching [lanUrl].
     * - Loopback targets (`127.0.0.1`, `localhost`, `::1`): trusted on the local machine.
     * - Rejects wide enterprise/public Wi-Fi subnets (`prefixLength < 24`, such as `/8` or `/16`
     *   guest/campus networks) and requires exact CIDR subnet membership within `/24..30`.
     */
    fun isTrustedLanEnvironment(
        lanUrl: String,
        localAddressesProvider: () -> List<InetAddress>,
    ): Boolean {
        val subnetsProvider = {
            localAddressesProvider().mapNotNull { addr ->
                (addr as? Inet4Address)?.let { LocalLanSubnet(it, 24) }
            }
        }
        return isTrustedLanSubnet(lanUrl, subnetsProvider)
    }

    fun isTrustedLanEnvironment(lanUrl: String): Boolean =
        isTrustedLanSubnet(lanUrl, ::activeLocalSubnets)

    fun isTrustedLanSubnet(
        lanUrl: String,
        localSubnetsProvider: () -> List<LocalLanSubnet> = ::activeLocalSubnets,
    ): Boolean {
        val uri = runCatching { URI(HttpClients.validateServerBaseUrl(lanUrl)) }.getOrNull() ?: return false
        val host = uri.host?.trim()?.lowercase()?.trim('[', ']').orEmpty()
        if (!HttpClients.isPrivateHost(host)) return false
        if (host == "localhost" || host == "::1" || host.startsWith("127.")) return true

        val targetOctets = host.split('.').mapNotNull { it.toIntOrNull() }
        if (targetOctets.size != 4) return false
        val targetInt = ipv4ToInt(
            byteArrayOf(
                targetOctets[0].toByte(),
                targetOctets[1].toByte(),
                targetOctets[2].toByte(),
                targetOctets[3].toByte(),
            ),
        )

        val subnets = try {
            localSubnetsProvider()
        } catch (e: Exception) {
            DiagLogger.warnThrottled("lan-ifaces", "ServerEndpointResolver", "Could not enumerate local subnets", e)
            return false
        }
        return subnets.any { subnet ->
            // Reject wide /8, /12, /16, /20 public/hotel/campus Wi-Fi prefixes; require at least /24..30
            if (subnet.prefixLength !in 24..30) return@any false
            val localBytes = subnet.address.address
            if (!HttpClients.isPrivateHost(subnet.address.hostAddress.orEmpty())) return@any false
            val localInt = ipv4ToInt(localBytes)
            val mask = if (subnet.prefixLength == 32) -1 else (-1 shl (32 - subnet.prefixLength))
            (localInt and mask) == (targetInt and mask)
        }
    }

    private fun ipv4ToInt(bytes: ByteArray): Int =
        ((bytes[0].toInt() and 0xFF) shl 24) or
            ((bytes[1].toInt() and 0xFF) shl 16) or
            ((bytes[2].toInt() and 0xFF) shl 8) or
            (bytes[3].toInt() and 0xFF)

    private fun activeLocalSubnets(): List<LocalLanSubnet> {
        val out = ArrayList<LocalLanSubnet>()
        val ifaces = NetworkInterface.getNetworkInterfaces() ?: return out
        while (ifaces.hasMoreElements()) {
            val iface = ifaces.nextElement()
            if (!iface.isUp || iface.isLoopback || iface.isVirtual || iface.isPointToPoint) continue
            val descriptor = "${iface.name.orEmpty()} ${iface.displayName.orEmpty()}"
            if (virtualAdapterHintRx.containsMatchIn(descriptor)) continue
            for (ia in iface.interfaceAddresses) {
                val ipv4 = ia.address as? Inet4Address ?: continue
                if (!ipv4.isLoopbackAddress && !ipv4.isAnyLocalAddress && !ipv4.isLinkLocalAddress) {
                    val prefix = ia.networkPrefixLength.toInt()
                    if (prefix in 1..32) {
                        out += LocalLanSubnet(ipv4, prefix)
                    }
                }
            }
        }
        return out
    }

    /**
     * Protocol-aware H1 LAN identity verifier:
     * - `jellyfin` / `emby`: requires unauthenticated `/System/Info/Public` `Id` == [expectedRemoteServerId]
     *   (or unauthenticated probe success on a trusted `/24` LAN when [hasPublicFallback] is false and no ID was pinned yet).
     * - `plex`: requires unauthenticated `/identity` `machineIdentifier` == [expectedRemoteServerId]
     *   (or unauthenticated probe success on a trusted `/24` LAN when [hasPublicFallback] is false and no ID was pinned yet).
     * - `subsonic` / `navidrome`: requires [trustedLanChecker] (`/24..30` private subnet) AND an
     *   unauthenticated `/rest/ping.view?f=json&v=1.16.1&c=AuroraMusic` probe confirming a real
     *   Subsonic endpoint (plus matching [expectedRemoteServerId] if pinned) BEFORE any `u/t/s` is sent.
     */
    private fun isLoopbackServerUrl(rawUrl: String): Boolean {
        val uri = runCatching { URI(HttpClients.validateServerBaseUrl(rawUrl)) }.getOrNull() ?: return false
        val host = uri.host?.trim()?.lowercase()?.trim('[', ']').orEmpty()
        return host == "localhost" || host == "::1" || host.startsWith("127.")
    }

    private fun isJellyfinPublicEndpointAlive(baseUrl: String, client: OkHttpClient): Boolean {
        val base = runCatching { HttpClients.validateServerBaseUrl(baseUrl) }.getOrNull() ?: return false
        for (path in listOf("/System/Info/Public", "/emby/System/Info/Public")) {
            val req = Request.Builder().url("$base$path").header("Accept", "application/json").get().build()
            val ok = try {
                client.newCall(req).execute().use { resp ->
                    if (resp.code !in 200..299) false
                    else {
                        val obj = JsonDoc.obj(HttpClients.readBoundedBytes(resp, MAX_IDENTITY_BYTES).toString(Charsets.UTF_8))
                        obj != null && (
                            obj.str("Id").isNotBlank() ||
                                obj.str("Version").isNotBlank() ||
                                obj.str("ServerName").isNotBlank()
                            )
                    }
                }
            } catch (_: Exception) {
                false
            }
            if (ok) return true
        }
        return false
    }

    private fun isPlexPublicEndpointAlive(baseUrl: String, client: OkHttpClient): Boolean {
        if (!fetchPlexMachineIdentifier(baseUrl, client).isNullOrBlank()) return true
        val base = runCatching { HttpClients.validateServerBaseUrl(baseUrl) }.getOrNull() ?: return false
        val req = Request.Builder().url("$base/identity").header("Accept", "application/json, application/xml").get().build()
        return try {
            client.newCall(req).execute().use { resp ->
                if (resp.code !in 200..299) false
                else {
                    val body = HttpClients.readBoundedBytes(resp, MAX_IDENTITY_BYTES).toString(Charsets.UTF_8)
                    JsonDoc.mediaContainer(body) != null || body.contains("MediaContainer", ignoreCase = true)
                }
            }
        } catch (_: Exception) {
            false
        }
    }

    fun verifyLanIdentityForProtocol(
        protocol: String,
        lanUrl: String,
        expectedRemoteServerId: String,
        probeClient: OkHttpClient = HttpClients.probeClient(DEFAULT_LAN_PROBE_TIMEOUT_MS),
        trustedLanChecker: (String) -> Boolean = ::isTrustedLanEnvironment,
        hasPublicFallback: Boolean = true,
    ): Boolean {
        val proto = protocol.trim().lowercase()
        val expected = expectedRemoteServerId.trim()
        return when (proto) {
            "jellyfin", "emby" -> {
                if (expected.isEmpty()) {
                    if (hasPublicFallback || !trustedLanChecker(lanUrl)) return false
                    if (isLoopbackServerUrl(lanUrl)) return true
                    return isJellyfinPublicEndpointAlive(lanUrl, probeClient)
                }
                val observed = fetchJellyfinPublicServerId(lanUrl, probeClient) ?: return false
                observed.equals(expected, ignoreCase = true)
            }
            "plex" -> {
                if (expected.isEmpty()) {
                    if (hasPublicFallback || !trustedLanChecker(lanUrl)) return false
                    if (isLoopbackServerUrl(lanUrl)) return true
                    return isPlexPublicEndpointAlive(lanUrl, probeClient)
                }
                val observed = fetchPlexMachineIdentifier(lanUrl, probeClient) ?: return false
                observed.equals(expected, ignoreCase = true)
            }
            else -> {
                if (!trustedLanChecker(lanUrl)) return false
                val ping = fetchSubsonicUnauthenticatedPing(lanUrl, probeClient) ?: return false
                if (expected.isEmpty()) return true
                if (expected.startsWith("subsonic:", ignoreCase = true)) {
                    ping.identityId.equals(expected, ignoreCase = true)
                } else {
                    ping.type.equals(expected, ignoreCase = true) || ping.identityId.equals("subsonic:$expected", ignoreCase = true)
                }
            }
        }
    }

    /**
     * Resolves the best endpoint for a server with H1 cleartext-credential protection:
     * - Public URL is strictly validated as `https://` only.
     * - If `lanServerUrl` is cleartext `http://`, [verifyLanIdentity] MUST succeed before ANY
     *   credentialed [probe] is called against the LAN endpoint.
     * - When `publicServerUrl` is configured and cleartext LAN fails identity verification (or
     *   is unreachable), zero credentials are sent to LAN and routing falls back directly to
     *   [ServerRoute.PUBLIC_HTTPS].
     */
    suspend fun <T> resolveBestRoute(
        lanServerUrl: String,
        publicServerUrl: String?,
        lanProbeTimeoutMs: Long = DEFAULT_LAN_PROBE_TIMEOUT_MS,
        verifyLanIdentity: (suspend (lanUrl: String, timeoutMs: Long) -> Boolean)? = null,
        probe: suspend (endpointUrl: String, timeoutMs: Long?) -> T,
    ): ResolvedServerRoute<T> {
        val normalizedLan = HttpClients.validateServerBaseUrl(lanServerUrl)
        val normalizedPublic = publicServerUrl?.trim()?.takeIf { it.isNotEmpty() }?.let { raw ->
            val validated = HttpClients.validateServerBaseUrl(raw)
            require(URI(validated).scheme.equals("https", ignoreCase = true)) {
                "Public server must use HTTPS"
            }
            validated
        }
        val lanIsCleartext = isCleartextHttpUrl(normalizedLan)

        if (normalizedPublic == null) {
            if (lanIsCleartext && verifyLanIdentity != null) {
                val verified = try {
                    verifyLanIdentity(normalizedLan, lanProbeTimeoutMs)
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    DiagLogger.warn("ServerEndpointResolver", "LAN identity verification failed: ${e.javaClass.simpleName}")
                    false
                }
                if (!verified) {
                    throw SecurityException("LAN server identity verification failed; refused to send credentials over cleartext HTTP")
                }
            }
            val res = probe(normalizedLan, null)
            return ResolvedServerRoute(
                route = ServerRoute.LAN_PRIMARY,
                resolvedUrl = normalizedLan,
                value = res,
                fellBackToPublic = false,
            )
        }

        // Security H1: Never transmit credentials to an unverified cleartext http:// LAN endpoint
        // when a secure public HTTPS fallback is configured.
        val lanAllowed = if (lanIsCleartext) {
            if (verifyLanIdentity == null) {
                false
            } else {
                try {
                    verifyLanIdentity(normalizedLan, lanProbeTimeoutMs)
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    DiagLogger.warn("ServerEndpointResolver", "LAN identity check error: ${e.javaClass.simpleName}")
                    false
                }
            }
        } else {
            true
        }

        if (lanAllowed) {
            val lanResult = try {
                probe(normalizedLan, lanProbeTimeoutMs)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                DiagLogger.diag("ServerEndpointResolver", "LAN probe failed, falling back to public HTTPS: ${e.javaClass.simpleName}")
                null
            }
            if (lanResult != null) {
                return ResolvedServerRoute(
                    route = ServerRoute.LAN_PRIMARY,
                    resolvedUrl = normalizedLan,
                    value = lanResult,
                    fellBackToPublic = false,
                )
            }
        }

        val publicRes = probe(normalizedPublic, null)
        return ResolvedServerRoute(
            route = ServerRoute.PUBLIC_HTTPS,
            resolvedUrl = normalizedPublic,
            value = publicRes,
            fellBackToPublic = true,
        )
    }

    /** Convenience IO wrapper for synchronous callers like [Desk.runConnectPass]. */
    suspend fun verifyLanIdentityAsync(
        protocol: String,
        lanUrl: String,
        expectedRemoteServerId: String,
        timeoutMs: Long = DEFAULT_LAN_PROBE_TIMEOUT_MS,
        trustedLanChecker: (String) -> Boolean = ::isTrustedLanEnvironment,
    ): Boolean = withContext(Dispatchers.IO) {
        verifyLanIdentityForProtocol(
            protocol = protocol,
            lanUrl = lanUrl,
            expectedRemoteServerId = expectedRemoteServerId,
            probeClient = HttpClients.probeClient(timeoutMs),
            trustedLanChecker = trustedLanChecker,
        )
    }
}
