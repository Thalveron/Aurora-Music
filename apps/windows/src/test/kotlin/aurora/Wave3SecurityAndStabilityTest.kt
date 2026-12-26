package aurora

import aurora.core.app.*
import aurora.core.logging.DiagLogger
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.plugins.*
import aurora.features.servers.*
import aurora.features.settings.*
import aurora.features.together.*
import com.sun.net.httpserver.HttpServer
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import okhttp3.Dns
import okhttp3.OkHttpClient
import okhttp3.Request
import org.junit.Rule
import org.junit.rules.TemporaryFolder
import java.io.ByteArrayOutputStream
import java.io.PrintStream
import java.net.HttpURLConnection
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.URI
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.security.MessageDigest
import java.util.HexFormat
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import kotlin.test.*

class Wave3SecurityAndStabilityTest {
    @get:Rule
    val temp = TemporaryFolder()

    @Test
    fun sec01_subsonicUnauthenticatedPingAndStrictTrustedSubnetPreventCleartextCredentialLeak() = runBlocking {
        val observedQueries = CopyOnWriteArrayList<String>()
        val observedAuthHeaders = CopyOnWriteArrayList<String>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/rest/ping.view") { ex ->
            observedQueries += ex.requestURI.rawQuery.orEmpty()
            ex.requestHeaders.forEach { (k, v) ->
                if (k.lowercase() in setOf("authorization", "cookie", "x-nd-authorization")) {
                    observedAuthHeaders += "$k:${v.joinToString()}"
                }
            }
            val body = """{"subsonic-response":{"status":"failed","version":"1.16.1","type":"navidrome","serverVersion":"0.53.3","error":{"code":10,"message":"Required param u is missing"}}}"""
                .toByteArray(StandardCharsets.UTF_8)
            ex.responseHeaders.set("Content-Type", "application/json")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.start()
        try {
            val baseUrl = "http://127.0.0.1:${server.address.port}"
            val identity = ServerEndpointResolver.fetchSubsonicUnauthenticatedPing(baseUrl)
            assertNotNull(identity, "Unauthenticated Subsonic ping should parse subsonic-response envelope")
            assertEquals("subsonic:navidrome", identity.identityId)
            assertEquals(1, observedQueries.size)
            val q = observedQueries.single()
            assertFalse(q.contains("u="), "Unauthenticated ping must never send username u=")
            assertFalse(q.contains("t="), "Unauthenticated ping must never send token t=")
            assertFalse(q.contains("s="), "Unauthenticated ping must never send salt s=")
            assertFalse(q.contains("p="), "Unauthenticated ping must never send password p=")
            assertTrue(observedAuthHeaders.isEmpty(), "Unauthenticated ping must strip all auth headers")

            // Subnet trust checks: wide /8, /16, /20 public Wi-Fi subnets must be rejected
            val ip10 = InetAddress.getByName("10.12.34.56") as Inet4Address
            val ip192 = InetAddress.getByName("192.168.10.25") as Inet4Address
            val ip172 = InetAddress.getByName("172.16.5.20") as Inet4Address

            assertFalse(
                ServerEndpointResolver.isTrustedLanSubnet("http://10.12.99.1:4533") {
                    listOf(ServerEndpointResolver.LocalLanSubnet(ip10, 8))
                },
                "Wide /8 public Wi-Fi must not be trusted for cleartext LAN probing",
            )
            assertFalse(
                ServerEndpointResolver.isTrustedLanSubnet("http://192.168.20.5:4533") {
                    listOf(ServerEndpointResolver.LocalLanSubnet(ip192, 16))
                },
                "Wide /16 subnet must not be trusted for cleartext LAN probing",
            )
            assertFalse(
                ServerEndpointResolver.isTrustedLanSubnet("http://172.16.8.10:4533") {
                    listOf(ServerEndpointResolver.LocalLanSubnet(ip172, 20))
                },
                "Wide /20 subnet must not be trusted for cleartext LAN probing",
            )
            assertTrue(
                ServerEndpointResolver.isTrustedLanSubnet("http://192.168.10.99:4533") {
                    listOf(ServerEndpointResolver.LocalLanSubnet(ip192, 24))
                },
                "Exact /24 home LAN subnet should be trusted",
            )
            assertFalse(
                ServerEndpointResolver.isTrustedLanSubnet("http://192.168.11.99:4533") {
                    listOf(ServerEndpointResolver.LocalLanSubnet(ip192, 24))
                },
                "Different /24 subnet must not match",
            )

            // When on untrusted public Wi-Fi and publicAddress is configured, route directly to PUBLIC_HTTPS
            val lanProbeAttempted = AtomicBoolean(false)
            val route = ServerEndpointResolver.resolveBestRoute(
                lanServerUrl = "http://192.168.10.99:4533",
                publicServerUrl = "https://music.example.com",
                verifyLanIdentity = { lanUrl, _ ->
                    ServerEndpointResolver.verifyLanIdentityForProtocol(
                        protocol = "subsonic",
                        lanUrl = lanUrl,
                        expectedRemoteServerId = "",
                        trustedLanChecker = { false },
                    )
                },
                probe = { endpointUrl, _ ->
                    if (endpointUrl.startsWith("http://")) lanProbeAttempted.set(true)
                    endpointUrl
                },
            )
            assertFalse(lanProbeAttempted.get(), "Credentialed probe must NEVER hit cleartext LAN on untrusted Wi-Fi")
            assertEquals(ServerRoute.PUBLIC_HTTPS, route.route)
            assertEquals("https://music.example.com", route.resolvedUrl)
        } finally {
            server.stop(0)
        }
    }

    @Test
    fun sec02_pluginProxyAlwaysLoopsBackAndSandboxEnforcesSameOriginAndHttps() = runBlocking {
        PluginSecurity.allowLoopbackForTests = false
        assertFailsWith<SecurityException>("Public plugin URLs must default to HTTPS") {
            PluginSecurity.validateUrl("http://cdn.example.com/track.mp3")
        }
        assertEquals(
            "https://cdn.example.com/track.mp3",
            PluginSecurity.validateUrl("https://cdn.example.com/track.mp3").toString(),
        )

        // Same-origin check must compare scheme + host + effective port
        assertTrue(PluginSandbox.isSameOrigin(URI("https://api.example.com/v1"), URI("https://api.example.com:443/v2")))
        assertFalse(PluginSandbox.isSameOrigin(URI("https://api.example.com/v1"), URI("https://api.example.com:8443/v2")))
        assertFalse(PluginSandbox.isSameOrigin(URI("https://api.example.com/v1"), URI("http://api.example.com/v2")))
        assertFalse(PluginSandbox.isSameOrigin(URI("https://a.example.com/v1"), URI("https://b.example.com/v2")))

        // PluginStreamProxy.playableUrlFor MUST ALWAYS return a 127.0.0.1 loopback URL, even with empty headers
        val audioBytes = "FAKE_MP3_PAYLOAD_DATA".toByteArray(StandardCharsets.UTF_8)
        val upstream = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        upstream.createContext("/raw.mp3") { ex ->
            ex.responseHeaders.set("Content-Type", "audio/mpeg")
            ex.sendResponseHeaders(200, audioBytes.size.toLong())
            ex.responseBody.use { it.write(audioBytes) }
        }
        val redirectHopAuth = AtomicReference<String?>(null)
        val redirectHopCookie = AtomicReference<String?>(null)
        val targetSrv = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        targetSrv.createContext("/landed") { ex ->
            redirectHopAuth.set(ex.requestHeaders.getFirst("Authorization"))
            redirectHopCookie.set(ex.requestHeaders.getFirst("Cookie"))
            val ok = """{"ok":true}""".toByteArray(StandardCharsets.UTF_8)
            ex.responseHeaders.set("Content-Type", "application/json")
            ex.sendResponseHeaders(200, ok.size.toLong())
            ex.responseBody.use { it.write(ok) }
        }
        targetSrv.start()
        upstream.createContext("/cross-port-redirect") { ex ->
            ex.responseHeaders.set("Location", "http://127.0.0.1:${targetSrv.address.port}/landed")
            ex.sendResponseHeaders(302, -1)
            ex.close()
        }
        upstream.start()

        val proxy = PluginStreamProxy()
        PluginSecurity.allowLoopbackForTests = true
        try {
            val rawUrl = "http://127.0.0.1:${upstream.address.port}/raw.mp3"
            val playable = proxy.playableUrlFor(
                PluginMediaSource(
                    url = rawUrl,
                    headers = emptyMap(),
                    quality = "standard",
                    resolvedByPluginId = "test-plugin",
                ),
            )
            assertNotEquals(rawUrl, playable, "Raw third-party URL must never be returned directly to libmpv")
            assertTrue(playable.startsWith("http://127.0.0.1:"), "Playable URL must use 127.0.0.1 loopback proxy")
            assertTrue(playable.contains("/stream/"))

            // Cross-port redirect inside PluginSandbox must strip Authorization and Cookie
            val tempPluginDir = temp.newFolder("sandbox-redirect-test")
            val manager = PluginManager(tempPluginDir)
            try {
                val script = """
                    module.exports = {
                      platform: "RedirectAuthStripTest",
                      version: "1.0.0",
                      async search(query) {
                        const axios = require("axios");
                        await axios.get("http://127.0.0.1:${upstream.address.port}/cross-port-redirect", {
                          headers: {
                            "Authorization": "Bearer secret-plugin-jwt",
                            "Cookie": "sid=super-secret"
                          }
                        });
                        return { isEnd: true, data: [] };
                      }
                    };
                """.trimIndent()
                val meta = manager.installScript(script)
                manager.searchSingle(meta.id, "probe")
                assertNull(redirectHopAuth.get(), "Cross-origin (different port) redirect must strip Authorization")
                assertNull(redirectHopCookie.get(), "Cross-origin (different port) redirect must strip Cookie")
            } finally {
                manager.close()
            }
        } finally {
            PluginSecurity.allowLoopbackForTests = false
            proxy.close()
            upstream.stop(0)
            targetSrv.stop(0)
        }
    }

    @Test
    fun sec03_togetherRemoteClientAttachesSubsonicAuthOnlyWhenSameOriginAndTrusted() {
        // 1. Same-origin HTTPS -> allowed
        assertTrue(
            TogetherRemoteClient.canAttachSubsonicAuth(
                targetTogetherUrl = "https://music.example.com/together",
                configuredTogetherUrl = "https://music.example.com/together",
                subBaseUrl = "https://music.example.com",
            ),
        )

        // 2. Unrelated domain without explicit account binding -> blocked
        assertFalse(
            TogetherRemoteClient.canAttachSubsonicAuth(
                targetTogetherUrl = "https://evil-room.example.com/together",
                configuredTogetherUrl = "https://evil-room.example.com/together",
                subBaseUrl = "https://music.example.com",
            ),
        )

        // 3. Explicit account binding over HTTPS -> allowed
        assertTrue(
            TogetherRemoteClient.canAttachSubsonicAuth(
                targetTogetherUrl = "https://together.example.com",
                configuredTogetherUrl = "https://together.example.com",
                subBaseUrl = "https://music.example.com",
                explicitAccountBound = true,
            ),
        )

        // 4. Join target URL differs from configured togetherServerUrl -> blocked
        assertFalse(
            TogetherRemoteClient.canAttachSubsonicAuth(
                targetTogetherUrl = "https://attacker.example.com/together",
                configuredTogetherUrl = "https://music.example.com/together",
                subBaseUrl = "https://music.example.com",
                explicitAccountBound = true,
            ),
        )

        // 5. Cleartext http://*.local -> STRICTLY BLOCKED even if same origin or bound
        assertFalse(
            TogetherRemoteClient.canAttachSubsonicAuth(
                targetTogetherUrl = "http://navidrome.local:4533/together",
                configuredTogetherUrl = "http://navidrome.local:4533/together",
                subBaseUrl = "http://navidrome.local:4533",
                explicitAccountBound = true,
                lanIdentityVerifier = { _, _ -> true },
            ),
        )

        // 6. Cleartext literal private IP: blocked when H1 LAN verifier fails, allowed only when H1 passes
        assertFalse(
            TogetherRemoteClient.canAttachSubsonicAuth(
                targetTogetherUrl = "http://192.168.1.20:4533/together",
                configuredTogetherUrl = "http://192.168.1.20:4533/together",
                subBaseUrl = "http://192.168.1.20:4533",
                lanIdentityVerifier = { _, _ -> false },
            ),
        )
        assertTrue(
            TogetherRemoteClient.canAttachSubsonicAuth(
                targetTogetherUrl = "http://192.168.1.20:4533/together",
                configuredTogetherUrl = "http://192.168.1.20:4533/together",
                subBaseUrl = "http://192.168.1.20:4533",
                lanIdentityVerifier = { _, _ -> true },
            ),
        )
    }

    @Test
    fun sec04_plexAndJellyfinResolveDistinctUsersAndBackendIsolatesCrossSourceCoverFallbacks() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/myplex/account") { ex ->
            val token = ex.requestHeaders.getFirst("X-Plex-Token").orEmpty()
            if (token == "token-alice") {
                val body = """{"MyPlex":{"username":"alice_plex"}}""".toByteArray(StandardCharsets.UTF_8)
                ex.responseHeaders.set("Content-Type", "application/json")
                ex.sendResponseHeaders(200, body.size.toLong())
                ex.responseBody.use { it.write(body) }
            } else {
                ex.sendResponseHeaders(404, -1)
                ex.close()
            }
        }
        server.createContext("/Users/Me") { ex ->
            val authHdr = ex.requestHeaders.getFirst("Authorization").orEmpty()
            val embyHdr = ex.requestHeaders.getFirst("X-Emby-Token").orEmpty()
            if (authHdr.contains("jf-bob-key") || embyHdr == "jf-bob-key") {
                val body = """{"Id":"uid-bob-99","Name":"Bob"}""".toByteArray(StandardCharsets.UTF_8)
                ex.responseHeaders.set("Content-Type", "application/json")
                ex.sendResponseHeaders(200, body.size.toLong())
                ex.responseBody.use { it.write(body) }
            } else {
                ex.sendResponseHeaders(401, -1)
                ex.close()
            }
        }
        server.start()
        try {
            val base = "http://127.0.0.1:${server.address.port}"
            val plexAlice = Plex(base, "token-alice")
            val plexOfflineA = Plex(base, "token-guest-1")
            val plexOfflineB = Plex(base, "token-guest-2")

            assertEquals("alice_plex", plexAlice.resolveUserIdentifier())
            val fallbackA = plexOfflineA.resolveUserIdentifier()
            val fallbackB = plexOfflineB.resolveUserIdentifier()
            assertNotEquals("plex", fallbackA, "Plex user must never be hardcoded to 'plex'")
            assertTrue(fallbackA.startsWith("plex-"))
            assertNotEquals(fallbackA, fallbackB, "Distinct Plex tokens must derive distinct user identifiers")

            val jfBob = Jellyfin(base, "jf-bob-key")
            val jfApiOnly = Jellyfin(base, "jf-unresolvable-key")
            assertEquals("Bob", jfBob.resolveAuthenticatedUser())
            val jfFallback = jfApiOnly.resolveAuthenticatedUser()
            assertTrue(jfFallback.startsWith("jf-"))
        } finally {
            server.stop(0)
        }

        // Verify BackendContext cover fallback & live enrichment isolate different server sources
        val dataDir = temp.newFolder("sec04-backend")
        val desk = Desk(SessionFile(dataDir.toPath().resolve("session.json")))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val plugins = PluginManager(dataDir.resolve("plugins"))
        val ctx = BackendContext(
            dataDir = dataDir,
            desk = desk,
            lyricsScope = scope,
            lyricJobs = ConcurrentHashMap(),
            togetherScope = scope,
            together = TogetherController(desk, scope),
            togetherRemote = TogetherRemoteClient(desk, scope),
            pluginScope = scope,
            plugins = plugins,
            out = PrintStream(ByteArrayOutputStream()),
            coverDir = dataDir.resolve("covers").apply { mkdirs() },
        )
        try {
            val srcA = "https://nav-a.example.com#alice"
            val srcB = "https://nav-b.example.com#bob"
            val serverBSong = Track(
                id = "shared-id-1",
                title = "Same Song",
                artist = "Same Artist",
                album = "Same Album",
                source = srcB,
                coverId = "secret-cover-from-B",
            )
            val serverASongNoCover = Track(
                id = "shared-id-1",
                title = "Same Song",
                artist = "Same Artist",
                album = "Same Album",
                source = srcA,
                coverId = "",
            )
            val serverASiblingWithCover = Track(
                id = "other-id-a",
                title = "Another Track",
                artist = "Same Artist",
                album = "Same Album",
                source = srcA,
                coverId = "valid-cover-from-A",
            )
            desk.serverSupplementalTracks[serverBSong.key] = serverBSong
            desk.serverSupplementalTracks[serverASiblingWithCover.key] = serverASiblingWithCover

            val enriched = ctx.enrichTracksFromLiveLibrary(listOf(serverASongNoCover)).single()
            assertNotEquals(
                "secret-cover-from-B",
                enriched.coverId,
                "Enrichment must never pull coverId from a different server source with colliding track id",
            )
            assertEquals("valid-cover-from-A", enriched.coverId)

            val candidates = ctx.collectCoverFallbackCandidates(serverASongNoCover)
            assertTrue(candidates.none { it.source == srcB }, "Cover fallback candidates must exclude other server sources")
            assertTrue(candidates.any { it.source == srcA }, "Cover fallback candidates should include same-source peers")
        } finally {
            ctx.shutdownAll()
        }
    }

    @Test
    fun sec07_isPrivateHostExcludesLinkLocalAndStripInterceptorRemovesAuthorization() {
        assertFalse(HttpClients.isPrivateHost("169.254.169.254"), "Cloud IMDS link-local must not be treated as trusted LAN")
        assertFalse(HttpClients.isPrivateHost("169.254.1.10"))
        assertTrue(HttpClients.isRestrictedNonPublicHost("169.254.169.254"), "Link-local must remain blocked for external SSRF")

        val seenHeaders = ConcurrentHashMap<String, String>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/check") { ex ->
            ex.requestHeaders.forEach { (k, v) -> seenHeaders[k.lowercase()] = v.joinToString() }
            ex.sendResponseHeaders(200, 2)
            ex.responseBody.use { it.write("ok".toByteArray()) }
        }
        server.start()
        try {
            val client = OkHttpClient.Builder()
                .addInterceptor(HttpClients.StripServerAuthInterceptor())
                .build()
            val req = Request.Builder()
                .url("http://127.0.0.1:${server.address.port}/check")
                .header("Authorization", "Bearer top-secret")
                .header("Cookie", "sid=123")
                .header("X-Plex-Token", "plex-sec")
                .header("X-Emby-Token", "emby-sec")
                .header("X-ND-Authorization", "Bearer nd-sec")
                .header("Proxy-Authorization", "Basic abc")
                .header("X-Custom-Safe", "keep-me")
                .build()
            client.newCall(req).execute().close()

            assertNull(seenHeaders["authorization"], "StripServerAuthInterceptor must strip Authorization")
            assertNull(seenHeaders["cookie"])
            assertNull(seenHeaders["x-plex-token"])
            assertNull(seenHeaders["x-emby-token"])
            assertNull(seenHeaders["x-nd-authorization"])
            assertNull(seenHeaders["proxy-authorization"])
            assertEquals("keep-me", seenHeaders["x-custom-safe"])
        } finally {
            server.stop(0)
        }
    }

    @Test
    fun sec08_diagLoggerRedactsShortProxyPathsAndLoopbackProxiesValidateHostHeader() {
        val sampleLog =
            "Playing http://127.0.0.1:51234/s/AbCdEf123456_token and http://127.0.0.1:51235/r/RaDiO_98765?foo=1 and http://127.0.0.1:51236/stream/PlUgIn_Tok"
        val redacted = DiagLogger.redact(sampleLog)
        assertFalse(redacted.contains("AbCdEf123456_token"), "/s/<token> must be redacted: $redacted")
        assertFalse(redacted.contains("RaDiO_98765"), "/r/<token> must be redacted: $redacted")
        assertFalse(redacted.contains("PlUgIn_Tok"), "/stream/<token> must be redacted: $redacted")
        assertTrue(redacted.contains("/s/***"))
        assertTrue(redacted.contains("/r/***"))
        assertTrue(redacted.contains("/stream/***"))

        val payload = "AUDIO_STREAM_BYTES".toByteArray(StandardCharsets.UTF_8)
        val upstream = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        upstream.createContext("/audio.mp3") { ex ->
            ex.responseHeaders.set("Content-Type", "audio/mpeg")
            ex.sendResponseHeaders(200, payload.size.toLong())
            ex.responseBody.use { it.write(payload) }
        }
        upstream.start()

        val prevProp = System.getProperty("sun.net.http.allowRestrictedHeaders")
        System.setProperty("sun.net.http.allowRestrictedHeaders", "true")
        val pluginProxy = PluginStreamProxy()
        val serverProxy = ServerStreamProxy()
        val radioProxy = ExternalRadioStreamProxy()
        PluginSecurity.allowLoopbackForTests = true
        try {
            val upstreamUrl = "http://127.0.0.1:${upstream.address.port}/audio.mp3"
            val proxyUrls = listOf(
                pluginProxy.playableUrlFor(PluginMediaSource(upstreamUrl, emptyMap(), "standard", "p1")),
                serverProxy.register(ServerStreamTarget(upstreamUrl)),
                radioProxy.register(upstreamUrl, allowPrivateLan = true),
            )
            for (proxyUrl in proxyUrls) {
                // Valid loopback Host header -> 200 OK
                val okConn = (URI(proxyUrl).toURL().openConnection() as HttpURLConnection).apply {
                    requestMethod = "GET"
                }
                assertEquals(200, okConn.responseCode, "Valid loopback Host should succeed for $proxyUrl")
                okConn.inputStream.use { it.readBytes() }
                okConn.disconnect()

                // Spoofed DNS-rebinding Host header -> 403 Forbidden
                val badConn = (URI(proxyUrl).toURL().openConnection() as HttpURLConnection).apply {
                    requestMethod = "GET"
                    setRequestProperty("Host", "rebind.evil.example.com")
                }
                assertEquals(403, badConn.responseCode, "Spoofed Host header must be rejected with 403 for $proxyUrl")
                badConn.disconnect()
            }
        } finally {
            PluginSecurity.allowLoopbackForTests = false
            pluginProxy.close()
            serverProxy.close()
            radioProxy.close()
            upstream.stop(0)
            if (prevProp == null) System.clearProperty("sun.net.http.allowRestrictedHeaders")
            else System.setProperty("sun.net.http.allowRestrictedHeaders", prevProp)
        }
    }

    @Test
    fun bug01_directImageCoverAdapterSendsApiKeyOnInitialHopAndStripsOnRedirect() {
        val validPng = byteArrayOf(
            0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        )
        val hop0Key = AtomicReference<String?>(null)
        val hop1Key = AtomicReference<String?>(null)

        val cdnServer = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        cdnServer.createContext("/cdn.png") { ex ->
            hop1Key.set(ex.requestHeaders.getFirst("X-Cover-Key"))
            ex.responseHeaders.set("Content-Type", "image/png")
            ex.sendResponseHeaders(200, validPng.size.toLong())
            ex.responseBody.use { it.write(validPng) }
        }
        cdnServer.start()

        val apiServer = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        apiServer.createContext("/cover") { ex ->
            hop0Key.set(ex.requestHeaders.getFirst("X-Cover-Key"))
            ex.responseHeaders.set("Location", "http://127.0.0.1:${cdnServer.address.port}/cdn.png")
            ex.sendResponseHeaders(302, -1)
            ex.close()
        }
        apiServer.start()

        try {
            val testClient = HttpClients.externalClientForTests(Dns.SYSTEM, allowLoopbackHttp = true)
            val src = CoverSource(
                id = "direct-key-test",
                name = "Direct Key Source",
                url = "http://127.0.0.1:${apiServer.address.port}/cover?t={title}",
                type = CoverSourceType.DIRECT_IMAGE,
                apiKeyHeader = "X-Cover-Key",
                hasApiKey = true,
            )
            val bytes = OnlineArtwork.fetchFromSource(
                source = src,
                query = CoverQuery(title = "Hello", artist = "World"),
                apiKey = "my-secret-cover-key",
                client = testClient,
                allowTestUrl = true,
            )
            assertNotNull(bytes, "DIRECT_IMAGE should follow redirect and return valid raster image")
            assertEquals("my-secret-cover-key", hop0Key.get(), "DIRECT_IMAGE must send apiKeyHeader on hop == 0")
            assertNull(hop1Key.get(), "DIRECT_IMAGE must strip apiKeyHeader on redirect hop >= 1")
        } finally {
            apiServer.stop(0)
            cdnServer.stop(0)
        }
    }

    @Test
    fun bug03_sessionCoercesUnknownEnumsAndFiltersUnknownHiddenHomeWithoutWipingData() {
        val path = temp.root.resolve("forward-compat-session.json").toPath()
        val rawJson = """
            {
              "volume": 65,
              "appearance": "QUANTUM_GLASS_V9",
              "accounts": [
                {"address": "https://nav.example.com", "user": "alice", "protocol": "subsonic"}
              ],
              "hiddenHome": ["随机推荐", "FUTURE_AI_SECTION", "经常播放"],
              "lyricSources": [
                {"id": "l1", "name": "Custom LRC", "url": "https://lyrics.example.com", "type": "LRCLIB"}
              ]
            }
        """.trimIndent()
        Files.writeString(path, rawJson, StandardCharsets.UTF_8)

        val loaded = SessionFile(path).read()
        assertEquals(65, loaded.volume)
        assertEquals(1, loaded.accounts.size)
        assertEquals("https://nav.example.com", loaded.accounts.single().address)
        assertEquals(setOf(HomeSection.RANDOM, HomeSection.FREQUENT), loaded.hiddenHome)
        assertEquals(1, loaded.lyricSources.size)
        assertTrue(Files.exists(path), "session.json must not be moved to .corrupt backup on unknown enum values")
    }

    @Test
    fun crash01_and_crash02_pluginClientsSharePoolsDownloadEnforcesCapAndCoverAsyncFastHits() = runBlocking {
        val c1 = HttpClients.safePublicPluginClient(5_000L)
        val c2 = HttpClients.safePublicPluginClient(18_000L)
        assertSame(HttpClients.basePluginClient.connectionPool, c1.connectionPool)
        assertSame(c1.connectionPool, c2.connectionPool)
        assertSame(HttpClients.basePluginClient.dispatcher, c1.dispatcher)
        assertSame(c1.dispatcher, c2.dispatcher)
        assertEquals(5_000, c1.readTimeoutMillis)
        assertEquals(18_000, c2.readTimeoutMillis)

        // Verify PluginManager.downloadTrack enforces maxDownloadBytes and cleans up .tmp files
        val oversized = ByteArray(8192) { 0x55 }
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/huge.mp3") { ex ->
            ex.responseHeaders.set("Content-Type", "audio/mpeg")
            ex.sendResponseHeaders(200, oversized.size.toLong())
            ex.responseBody.use { it.write(oversized) }
        }
        server.start()
        PluginSecurity.allowLoopbackForTests = true
        val pluginDir = temp.newFolder("dl-cap-plugins")
        val outDir = temp.newFolder("dl-cap-out")
        val manager = PluginManager(pluginDir)
        try {
            val script = """
                module.exports = {
                  platform: "CapTest",
                  version: "1.0.0",
                  async getMediaSource() {
                    return { url: "http://127.0.0.1:${server.address.port}/huge.mp3" };
                  }
                };
            """.trimIndent()
            val meta = manager.installScript(script)
            val track = PluginTrack(id = "t1", pluginId = meta.id, pluginName = meta.name, title = "Oversized", artist = "Test")
            assertFailsWith<SecurityException>("Download exceeding maxDownloadBytes must abort") {
                manager.downloadTrack(track, outDir.toPath(), maxDownloadBytes = 2048L)
            }
            val leftovers = outDir.listFiles().orEmpty()
            assertTrue(leftovers.isEmpty(), "Oversized download must clean up .tmp files: ${leftovers.map { it.name }}")
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
        }

        // Verify BackendContext.resolveCoverAsync fast-hits existingCoverPath synchronously
        val dataDir = temp.newFolder("crash02-backend")
        val coverDir = dataDir.resolve("covers").apply { mkdirs() }
        val desk = Desk(SessionFile(dataDir.toPath().resolve("session.json")))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val pm = PluginManager(dataDir.resolve("plugins"))
        val ctx = BackendContext(
            dataDir = dataDir,
            desk = desk,
            lyricsScope = scope,
            lyricJobs = ConcurrentHashMap(),
            togetherScope = scope,
            together = TogetherController(desk, scope),
            togetherRemote = TogetherRemoteClient(desk, scope),
            pluginScope = scope,
            plugins = pm,
            out = PrintStream(ByteArrayOutputStream()),
            coverDir = coverDir,
        )
        try {
            val track = Track(id = "cached-1", title = "Fast Cover", source = "https://nav.example.com#u", coverId = "cov-fast")
            val canonical = ctx.coverCacheKey(track)
            val hash = HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(canonical.toByteArray()))
            val cachedFile = coverDir.resolve("$hash.img").apply { writeBytes(byteArrayOf(1, 2, 3, 4)) }

            val latch = CountDownLatch(1)
            var callbackThreadName = ""
            var resolvedPath = ""
            val callerThread = Thread.currentThread().name
            ctx.resolveCoverAsync(track) { path ->
                callbackThreadName = Thread.currentThread().name
                resolvedPath = path
                latch.countDown()
            }
            assertTrue(latch.await(2, TimeUnit.SECONDS))
            assertEquals(cachedFile.absolutePath, resolvedPath)
            assertEquals(callerThread, callbackThreadName, "Cached cover should fast-hit synchronously on caller thread")
        } finally {
            ctx.shutdownAll()
            scope.cancel()
        }
    }
}
