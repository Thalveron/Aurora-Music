package aurora

import aurora.core.audio.AudioCache
import aurora.core.logging.DiagLogger
import aurora.core.network.DiscoverApi
import aurora.core.network.ExternalRadioStreamProxy
import aurora.core.network.HttpClients
import aurora.core.network.M3uRadioPlaylistAdapter
import aurora.core.network.PlsRadioPlaylistAdapter
import aurora.core.network.RadioCategory
import aurora.core.network.RadioJsonAdapter
import aurora.core.network.RadioSourceAdapterRegistry
import aurora.features.library.CoverProviderAdapterRegistry
import aurora.features.library.CoverQuery
import aurora.features.library.CoverSource
import aurora.features.library.CoverSourceType
import aurora.features.library.DirectImageCoverAdapter
import aurora.features.library.GenericJsonCoverAdapter
import aurora.features.library.MusicBrainzCoverAdapter
import aurora.features.library.OnlineArtwork
import aurora.features.library.Session
import aurora.features.library.SessionFile
import aurora.features.library.Track
import aurora.features.library.Account
import aurora.features.library.key
import aurora.features.playback.GenericJsonLyricAdapter
import aurora.features.playback.LrclibLyricAdapter
import aurora.features.playback.LyricQuery
import aurora.features.playback.LyricResult
import aurora.features.playback.LyricSource
import aurora.features.playback.LyricSourceType
import aurora.features.playback.PlainTextLrcAdapter
import aurora.features.playback.defaultLyricSources
import aurora.features.playback.effectiveLyricSources
import aurora.features.playback.onlineLyrics
import aurora.features.playback.resolveTrackLyrics
import aurora.features.plugins.LxMusicPluginSourceAdapter
import aurora.features.plugins.MusicFreePluginSourceAdapter
import aurora.features.plugins.PluginManager
import aurora.features.plugins.PluginProtocol
import aurora.features.plugins.PluginSecurity
import aurora.features.plugins.PluginSourceAdapterRegistry
import aurora.features.servers.Jellyfin
import aurora.features.servers.Plex
import aurora.features.servers.ServerEndpointResolver
import aurora.features.servers.ServerRoute
import aurora.features.servers.ServerScopedId
import aurora.features.servers.Subsonic
import aurora.features.servers.isPrivateHost
import aurora.features.settings.FactoryDefaults
import com.sun.net.httpserver.HttpServer
import kotlinx.coroutines.runBlocking
import okhttp3.CookieJar
import okhttp3.Dns
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.UnknownHostException
import java.nio.file.Files
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

class ZeroBuiltinAndSecurityHardeningTest {
    @get:Rule
    val temp = TemporaryFolder()

    // -------------------------------------------------------------------------
    // 1. Zero Built-in Third-Party URL Assertions
    // -------------------------------------------------------------------------

    @Test
    fun zeroBuiltInThirdPartyUrlsExistInWindowsProductionSources() {
        val forbiddenDomains = listOf(
            "somafm.com",
            "radio-browser.info",
            "itunes.apple.com",
            "musicbrainz.org",
            "coverartarchive.org",
            "lrclib.net",
            "api.lrc.cx",
            "music.163.com",
            "y.qq.com",
            "kugou.com",
            "kuwo.cn",
            "migu.cn",
            "bilibili.com",
        )
        val projectDir = File(System.getProperty("user.dir"))
        val scanRoots = listOf(
            File(projectDir, "src/main/kotlin"),
            File(projectDir, "winui/Core"),
            File(projectDir, "winui/Features"),
        ).filter { it.isDirectory }
        assertTrue(scanRoots.isNotEmpty(), "Expected apps/windows source directories under $projectDir")

        val violations = mutableListOf<String>()
        for (root in scanRoots) {
            root.walkTopDown()
                .filter { it.isFile && (it.extension == "kt" || it.extension == "cs") }
                .forEach { file ->
                    val lines = file.readLines(Charsets.UTF_8)
                    lines.forEachIndexed { idx, line ->
                        val lower = line.lowercase()
                        if ("http://" in lower || "https://" in lower) {
                            for (domain in forbiddenDomains) {
                                if (domain in lower) {
                                    violations += "${file.relativeTo(projectDir)}:${idx + 1}: $domain"
                                }
                            }
                        }
                    }
                }
        }
        assertTrue(violations.isEmpty(), "Found hardcoded built-in third-party URLs:\n${violations.joinToString("\n")}")
    }

    @Test
    fun freshDefaultsHaveZeroPluginsRadioLyricAndCoverSources() = runBlocking {
        val fresh = FactoryDefaults.fresh()
        assertTrue(defaultLyricSources.isEmpty())
        assertTrue(fresh.lyricSources.isEmpty())
        assertTrue(fresh.effectiveLyricSources().isEmpty())
        assertTrue(fresh.coverSources.isEmpty())
        assertTrue(fresh.radioSources.isEmpty())
        assertTrue(DiscoverApi.stations(RadioCategory.MUSIC).isEmpty())
        assertTrue(DiscoverApi.podcasts(RadioCategory.STORY).isEmpty())

        val pm = PluginManager(temp.newFolder("plugins"))
        try {
            assertTrue(pm.listPlugins().isEmpty(), "Default plugin store must have 0 plugins")
            assertTrue(pm.listSubscriptions().isEmpty(), "Default plugin store must have 0 subscriptions")
        } finally {
            pm.close()
        }
    }

    // -------------------------------------------------------------------------
    // 2. Multi-Format PluginSourceAdapter (MusicFree + LX Music)
    // -------------------------------------------------------------------------

    @Test
    fun pluginSourceAdapterSupportsMusicFreeAndLxMusicAndAvailabilityCheck() = runBlocking {
        val mfScript = """
            module.exports = {
              platform: "DemoMF",
              version: "1.2.0",
              author: "Tester",
              search: async () => ({ isEnd: true, data: [] }),
              getMediaSource: async () => ({ url: "https://cdn.example.com/a.mp3" })
            };
        """.trimIndent()
        val lxScript = """
            /**
             * @name DemoLX
             * @version 2.0.1
             * @author Tester
             * @description Test LX source
             */
            const { EVENT_NAMES, on } = globalThis.lx;
            on(EVENT_NAMES.request, async () => "https://cdn.example.com/b.flac");
        """.trimIndent()
        val subscriptionJson = """
            {"name":"My Sub","plugins":[{"name":"DemoMF","url":"https://plugins.example.com/demo.js","version":"1.2.0"}]}
        """.trimIndent()

        val mfInfo = PluginSourceAdapterRegistry.inspectScript(mfScript)
        assertEquals(PluginProtocol.MUSICFREE, mfInfo.protocol)
        assertEquals("DemoMF", mfInfo.name)
        assertEquals("1.2.0", mfInfo.version)

        val lxInfo = PluginSourceAdapterRegistry.inspectScript(lxScript)
        assertEquals(PluginProtocol.LX_MUSIC, lxInfo.protocol)
        assertEquals("DemoLX", lxInfo.name)
        assertEquals("2.0.1", lxInfo.version)

        val parsedSub = assertNotNull(PluginSourceAdapterRegistry.parseSubscription(subscriptionJson))
        assertEquals("My Sub", parsedSub.name)
        assertEquals(1, parsedSub.entries.size)
        assertEquals("https://plugins.example.com/demo.js", parsedSub.entries.single().url)

        assertTrue(MusicFreePluginSourceAdapter.canHandleScript(mfScript))
        assertTrue(LxMusicPluginSourceAdapter.canHandleScript(lxScript))

        val pm = PluginManager(temp.newFolder("plugins-avail"))
        try {
            val installed = pm.installScript(mfScript)
            val avail = pm.testPluginAvailability(installed.id)
            assertTrue(avail.available)
            assertEquals(PluginProtocol.MUSICFREE, avail.protocol)
        } finally {
            pm.close()
        }
    }

    // -------------------------------------------------------------------------
    // 3. Multi-Format Radio Parsing (.m3u/.m3u8/.pls/JSON) & Unauthenticated Isolation
    // -------------------------------------------------------------------------

    @Test
    fun radioParsersSupportM3uM3u8PlsAndJsonAndEnforcePublicHttps() = runBlocking {
        val m3u = """
            #EXTM3U
            #EXTINF:-1 tvg-logo="https://img.example.com/jazz.png" group-title="Jazz" tvg-country="JP",Tokyo Jazz HLS
            https://stream.example.com/jazz/live.m3u8
            #EXTINF:-1 group-title="LocalLeak",Unsafe Private Stream
            http://192.168.1.5:8000/live.mp3
            #EXTINF:-1 group-title="PublicHttp",Unsafe Public HTTP
            http://radio.example.com/live.mp3
        """.trimIndent()
        val m3uStations = M3uRadioPlaylistAdapter.parseStations(m3u, sourceId = "src-m3u")
        assertEquals(1, m3uStations.size, "External M3U must filter out private IP and public cleartext HTTP")
        assertEquals("Tokyo Jazz HLS", m3uStations[0].name)
        assertEquals("Jazz", m3uStations[0].tags)
        assertEquals("JP", m3uStations[0].country)
        assertEquals("https://img.example.com/jazz.png", m3uStations[0].artworkUrl)
        assertEquals("HLS", m3uStations[0].codec)

        val pls = """
            [playlist]
            NumberOfEntries=2
            File1=https://stream.example.com/classical.flac
            Title1=Classical Hi-Res
            File2=http://127.0.0.1:9000/admin
            Title2=Loopback SSRF
        """.trimIndent()
        val plsStations = PlsRadioPlaylistAdapter.parseStations(pls, sourceId = "src-pls")
        assertEquals(1, plsStations.size)
        assertEquals("Classical Hi-Res", plsStations[0].name)
        assertEquals("FLAC", plsStations[0].codec)

        val jsonList = """
            {"stations":[
              {"id":"j1","name":"Lo-Fi Radio","streamUrl":"https://stream.example.com/lofi.aac","logo":"https://img.example.com/lofi.jpg","group":"Chill","country":"US","bitrate":192},
              {"id":"j2","name":"Broken","url":"https://stream.example.com/dead.mp3","lastcheckok":"0"},
              {"id":"j3","name":"SSRF","url":"https://[::ffff:127.0.0.1]/live.mp3"}
            ]}
        """.trimIndent()
        val jsonStations = RadioJsonAdapter.parseStations(jsonList, sourceId = "src-json")
        assertEquals(1, jsonStations.size)
        assertEquals("Lo-Fi Radio", jsonStations[0].name)
        assertEquals("Chill", jsonStations[0].tags)
        assertEquals("US", jsonStations[0].country)
        assertEquals("AAC", jsonStations[0].codec)

        // Local file import (.m3u8)
        val localFile = temp.newFile("stations.m3u8")
        localFile.writeText(m3u, Charsets.UTF_8)
        val imported = DiscoverApi.importLocalFile(localFile)
        assertEquals(1, imported.size)
        assertEquals("Tokyo Jazz HLS", imported[0].name)

        // RadioSourceAdapterRegistry auto-detection
        assertEquals(1, RadioSourceAdapterRegistry.parseAuto(pls, hintName = "list.pls").size)
    }

    @Test
    fun externalRadioProxyEnforcesUnauthenticatedHeadersAndLanSourcePolicy() {
        val seenAuth = AtomicReference("")
        val seenPlex = AtomicReference("")
        val seenEmby = AtomicReference("")
        val seenCookie = AtomicReference("")
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/radio.mp3") { ex ->
            seenAuth.set(ex.requestHeaders.getFirst("Authorization").orEmpty())
            seenPlex.set(ex.requestHeaders.getFirst("X-Plex-Token").orEmpty())
            seenEmby.set(ex.requestHeaders.getFirst("X-Emby-Token").orEmpty())
            seenCookie.set(ex.requestHeaders.getFirst("Cookie").orEmpty())
            val data = "LIVE_STREAM_BYTES".toByteArray()
            ex.responseHeaders.set("Content-Type", "audio/mpeg")
            ex.sendResponseHeaders(200, data.size.toLong())
            ex.responseBody.use { it.write(data) }
        }
        server.start()
        val proxy = ExternalRadioStreamProxy()
        try {
            val lanRadioUrl = "http://127.0.0.1:${server.address.port}/radio.mp3"
            // External radio (allowPrivateLan = false) MUST reject private IP / HTTP!
            assertFailsWith<SecurityException> {
                proxy.register(lanRadioUrl, allowPrivateLan = false)
            }
            // Only when owning server is itself a LAN server (allowPrivateLan = true) is LAN radio allowed:
            val localProxyUrl = proxy.register(lanRadioUrl, allowPrivateLan = true)
            assertTrue(localProxyUrl.startsWith("http://127.0.0.1:"))

            val conn = java.net.URI(localProxyUrl).toURL().openConnection() as java.net.HttpURLConnection
            assertEquals(200, conn.responseCode)
            val body = conn.inputStream.use { it.readBytes().decodeToString() }
            assertEquals("LIVE_STREAM_BYTES", body)
            assertEquals("", seenAuth.get(), "External radio must never send Authorization header")
            assertEquals("", seenPlex.get(), "External radio must never send X-Plex-Token")
            assertEquals("", seenEmby.get(), "External radio must never send X-Emby-Token")
            assertEquals("", seenCookie.get(), "External radio must never send Cookie")
        } finally {
            proxy.close()
            server.stop(0)
        }
    }

    // -------------------------------------------------------------------------
    // 4. Multi-Format LyricProviderAdapter + DPAPI API Key + Server-First Priority
    // -------------------------------------------------------------------------

    @Test
    fun lyricProviderAdaptersSupportLrclibGenericJsonPlainTemplateAndApiKeyIsolation() = runBlocking {
        val query = LyricQuery(title = "Play & Sing", artist = "A/B", album = "My Album", durationMs = 200_000L)

        // 1. LRCLIB adapter
        val lrclibSrc = LyricSource("l1", "My LRCLIB", "https://lrc.example.com", LyricSourceType.LRCLIB)
        val lrclibUrls = LrclibLyricAdapter.buildRequestUrls(lrclibSrc, query)
        assertTrue(lrclibUrls[0].startsWith("https://lrc.example.com/api/get?"))
        assertTrue(lrclibUrls[1].startsWith("https://lrc.example.com/api/search?"))
        val lrclibCues = LrclibLyricAdapter.parseResponse(
            """{"trackName":"Play & Sing","artistName":"A/B","duration":200,"syncedLyrics":"[00:05.00]Hello\n[00:10.00]World"}""",
            query,
        )
        assertEquals(listOf("Hello", "World"), lrclibCues.map { it.text })

        // 2. Generic JSON adapter across all required field variants
        val jsonVariants = listOf(
            """{"lrc":"[00:01.00]FromLrc"}""",
            """{"lyric":"[00:01.00]FromLyric"}""",
            """{"lyrics":"[00:01.00]FromLyrics"}""",
            """{"lrc":{"lyric":"[00:01.00]FromNestedLrc"}}""",
            """{"data":{"lyric":"[00:01.00]FromDataLyric"}}""",
            """{"syncedLyrics":"[00:01.00]FromSynced"}""",
        )
        val expectedTexts = listOf("FromLrc", "FromLyric", "FromLyrics", "FromNestedLrc", "FromDataLyric", "FromSynced")
        jsonVariants.zip(expectedTexts).forEach { (payload, expected) ->
            val cues = GenericJsonLyricAdapter.parseResponse(payload, query)
            assertEquals(listOf(expected), cues.map { it.text }, "Failed parsing variant: $payload")
        }

        // 3. Plain-text LRC template with URL-encoded placeholders + host-injection prevention
        val plainSrc = LyricSource(
            "p1",
            "My Template",
            "https://lrc.example.com/fetch?t={title}&a={artist}&al={album}&d={duration}",
            LyricSourceType.PLAIN_LRC,
        )
        val expanded = PlainTextLrcAdapter.buildRequestUrls(plainSrc, query).single()
        assertTrue(expanded.contains("t=Play%20%26%20Sing"))
        assertTrue(expanded.contains("a=A%2FB"))
        assertTrue(expanded.contains("al=My%20Album"))
        assertTrue(expanded.contains("d=200"))
        assertEquals(listOf("Line One"), PlainTextLrcAdapter.parseResponse("[00:02.00]Line One", query).map { it.text })

        val hostInjectionSrc = LyricSource("bad", "Bad", "https://{title}.example.com/lrc", LyricSourceType.PLAIN_LRC)
        assertFailsWith<IllegalArgumentException> { PlainTextLrcAdapter.buildRequestUrls(hostInjectionSrc, query) }

        // 4. DPAPI encrypted API Key delivery & unauthenticated isolation against in-process mock server
        val seenApiKey = AtomicReference("")
        val seenServerToken = AtomicReference("")
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/lrc") { ex ->
            seenApiKey.set(ex.requestHeaders.getFirst("X-Custom-Key").orEmpty())
            seenServerToken.set(
                ex.requestHeaders.getFirst("X-Plex-Token").orEmpty() +
                    ex.requestHeaders.getFirst("X-Emby-Token").orEmpty() +
                    ex.requestHeaders.getFirst("Cookie").orEmpty(),
            )
            val body = """{"data":{"lyric":"[00:01.00]EncryptedKeyWorks"}}""".toByteArray()
            ex.responseHeaders.set("Content-Type", "application/json")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.start()
        try {
            val sessionFile = SessionFile(temp.root.resolve("lyric-key-session.json").toPath())
            sessionFile.rememberExternalApiKey("lyric", "src-api", "dpapi-secret-lyric-key")
            assertEquals("dpapi-secret-lyric-key", sessionFile.restoredExternalApiKey("lyric", "src-api"))

            val mockSrc = LyricSource(
                id = "src-api",
                name = "LAN Lyric",
                url = "http://127.0.0.1:${server.address.port}/lrc",
                type = LyricSourceType.GENERIC_JSON,
                apiKeyHeader = "X-Custom-Key",
                hasApiKey = true,
            )
            val cues = onlineLyrics(
                track = Track("t1", "Song", "Artist"),
                durationMs = 180_000L,
                sources = listOf(mockSrc),
                apiKeyProvider = { id -> sessionFile.restoredExternalApiKey("lyric", id) },
                client = HttpClients.externalClientForTests(Dns.SYSTEM, allowLoopbackHttp = true),
            )
            assertEquals(listOf("EncryptedKeyWorks"), cues.map { it.text })
            assertEquals("dpapi-secret-lyric-key", seenApiKey.get())
            assertEquals("", seenServerToken.get(), "External lyric request must carry zero server tokens/cookies")
        } finally {
            server.stop(0)
        }

        // 5. Server lyrics take priority; missing server lyrics fall back to configured external source
        val extCalls = AtomicInteger(0)
        val serverHit = resolveTrackLyrics(
            preferOnline = false,
            online = { extCalls.incrementAndGet(); listOf(aurora.features.playback.Cue(100, "Ext")) },
            fallbackToOnlineWhenMissing = true,
            original = { listOf(aurora.features.playback.Cue(50, "ServerNative")) },
        )
        assertEquals(LyricResult(listOf(aurora.features.playback.Cue(50, "ServerNative")), false), serverHit)
        assertEquals(0, extCalls.get(), "When server provides lyrics, external source must not be called")

        val serverMiss = resolveTrackLyrics(
            preferOnline = false,
            online = { extCalls.incrementAndGet(); listOf(aurora.features.playback.Cue(100, "ExtFallback")) },
            fallbackToOnlineWhenMissing = true,
            original = { emptyList() },
        )
        assertEquals(LyricResult(listOf(aurora.features.playback.Cue(100, "ExtFallback")), true), serverMiss)
        assertEquals(1, extCalls.get())
    }

    // -------------------------------------------------------------------------
    // 5. Multi-Format CoverProviderAdapter + Content-Type / SSRF Validation
    // -------------------------------------------------------------------------

    @Test
    fun coverProviderAdaptersSupportMusicBrainzGenericJsonDirectImageAndBlockSsrf() = runBlocking {
        val query = CoverQuery("Creep", "Radiohead", "Pablo Honey", 238_000L)

        // 1. MusicBrainz / CAA adapter (user-supplied endpoints, 0 hardcoded URLs)
        val mbSrc = CoverSource(
            id = "mb1",
            name = "My MB Mirror",
            url = "https://mb.example.com",
            type = CoverSourceType.MUSICBRAINZ_CAA,
            secondaryUrl = "https://caa.example.com",
        )
        val mbReq = MusicBrainzCoverAdapter.buildRequestUrl(mbSrc, query)
        assertTrue(mbReq.startsWith("https://mb.example.com/ws/2/release?"))
        val mbImg = MusicBrainzCoverAdapter.parseImageUrl(
            mbSrc,
            """{"releases":[{"id":"b1392450-e666-3926-a536-22c65f834433","cover-art-archive":{"front":true}}]}""",
            query,
        )
        assertEquals("https://caa.example.com/release/b1392450-e666-3926-a536-22c65f834433/front-500", mbImg)

        // 2. Generic JSON metadata adapter across all required fields
        val genSrc = CoverSource("g1", "Generic", "https://art.example.com/search", CoverSourceType.GENERIC_JSON)
        val payloads = listOf(
            """{"artworkUrl":"https://cdn.example.com/1.jpg"}""" to "https://cdn.example.com/1.jpg",
            """{"coverUrl":"https://cdn.example.com/2.png"}""" to "https://cdn.example.com/2.png",
            """{"cover":"https://cdn.example.com/3.webp"}""" to "https://cdn.example.com/3.webp",
            """{"image":"https://cdn.example.com/4.jpg"}""" to "https://cdn.example.com/4.jpg",
            """{"images":["https://cdn.example.com/5.jpg"]}""" to "https://cdn.example.com/5.jpg",
            """{"results":[{"trackName":"Creep","artistName":"Radiohead","artworkUrl100":"https://cdn.example.com/100x100bb.jpg"}]}""" to "https://cdn.example.com/600x600bb.jpg",
        )
        for ((json, expected) in payloads) {
            assertEquals(expected, GenericJsonCoverAdapter.parseImageUrl(genSrc, json, query), "Failed for $json")
        }

        // SSRF / cleartext HTTP returned in JSON MUST be rejected
        assertNull(GenericJsonCoverAdapter.parseImageUrl(genSrc, """{"coverUrl":"http://cdn.example.com/a.jpg"}""", query))
        assertNull(GenericJsonCoverAdapter.parseImageUrl(genSrc, """{"coverUrl":"https://192.168.1.10/a.jpg"}""", query))
        assertNull(GenericJsonCoverAdapter.parseImageUrl(genSrc, """{"coverUrl":"https://127.0.0.1/a.jpg"}""", query))
        assertNull(GenericJsonCoverAdapter.parseImageUrl(genSrc, """{"coverUrl":"https://[::ffff:127.0.0.1]/a.jpg"}""", query))

        // 3. Direct image template adapter + Content-Type: image/* & magic-bytes check
        val directSrc = CoverSource(
            "d1",
            "Direct",
            "https://img.example.com/cover?t={title}&a={artist}",
            CoverSourceType.DIRECT_IMAGE,
        )
        val directUrl = DirectImageCoverAdapter.buildRequestUrl(directSrc, query)
        assertEquals("https://img.example.com/cover?t=Creep&a=Radiohead", directUrl)
        assertEquals(DirectImageCoverAdapter, CoverProviderAdapterRegistry.adapterFor(CoverSourceType.DIRECT_IMAGE))

        // Verify live Content-Type: image/png acceptance vs text/html rejection
        val validPng = byteArrayOf(
            0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        )
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/ok.png") { ex ->
            ex.responseHeaders.set("Content-Type", "image/png")
            ex.sendResponseHeaders(200, validPng.size.toLong())
            ex.responseBody.use { it.write(validPng) }
        }
        server.createContext("/bad.html") { ex ->
            val html = "<html>not an image</html>".toByteArray()
            ex.responseHeaders.set("Content-Type", "text/html")
            ex.sendResponseHeaders(200, html.size.toLong())
            ex.responseBody.use { it.write(html) }
        }
        server.start()
        try {
            val testClient = HttpClients.externalClientForTests(Dns.SYSTEM, allowLoopbackHttp = true)
            val okBytes = OnlineArtwork.fetchFromSource(
                source = CoverSource("d-ok", "OK", "http://127.0.0.1:${server.address.port}/ok.png", CoverSourceType.DIRECT_IMAGE),
                query = query,
                client = testClient,
                allowTestUrl = true,
            )
            assertNotNull(okBytes)
            assertEquals(validPng.size, okBytes.size)

            val badBytes = OnlineArtwork.fetchFromSource(
                source = CoverSource("d-bad", "Bad", "http://127.0.0.1:${server.address.port}/bad.html", CoverSourceType.DIRECT_IMAGE),
                query = query,
                client = testClient,
                allowTestUrl = true,
            )
            assertNull(badBytes, "Direct image adapter must reject non-image Content-Type")
        } finally {
            server.stop(0)
        }
    }

    // -------------------------------------------------------------------------
    // 6. Same-Domain Multi-Account Isolation (DPAPI, serverId, Caches, Streams)
    // -------------------------------------------------------------------------

    @Test
    fun sameDomainMultiAccountIsolationSeparatesCredentialsCachesAndServerIds() {
        val domain = "https://music.example.com"
        val alice = Account(address = domain, user = "alice", protocol = "subsonic")
        val bob = Account(address = domain, user = "bob", protocol = "subsonic")
        val jfAlice = Account(address = domain, user = "alice", protocol = "jellyfin")

        assertNotEquals(alice.effectiveServerId, bob.effectiveServerId)
        assertNotEquals(alice.effectiveServerId, jfAlice.effectiveServerId)

        val sessionFile = SessionFile(temp.root.resolve("multi-account.json").toPath())
        sessionFile.rememberLoginForAccount(alice, "alice-secret-pw")
        sessionFile.rememberLoginForAccount(bob, "bob-secret-pw")
        sessionFile.rememberLoginForAccount(jfAlice, "jf-alice-token")

        assertEquals("alice-secret-pw", sessionFile.restoredSecretForAccount(alice))
        assertEquals("bob-secret-pw", sessionFile.restoredSecretForAccount(bob))
        assertEquals("jf-alice-token", sessionFile.restoredSecretForAccount(jfAlice))

        // Removing alice's credential must not affect bob or jfAlice on the same domain
        sessionFile.rememberLoginForAccount(alice, null)
        assertNull(sessionFile.restoredSecretForAccount(alice))
        assertEquals("bob-secret-pw", sessionFile.restoredSecretForAccount(bob))
        assertEquals("jf-alice-token", sessionFile.restoredSecretForAccount(jfAlice))

        // Track, cover, lyric, and audio cache keys must all isolate same-domain accounts
        val aliceTrack = Track(id = "42", title = "Shared Song", source = alice.key, coverId = "cov-1")
        val bobTrack = Track(id = "42", title = "Shared Song", source = bob.key, coverId = "cov-1")
        assertNotEquals(aliceTrack.key, bobTrack.key)
        assertNotEquals(
            ServerScopedId.wrap(alice.effectiveServerId, "42"),
            ServerScopedId.wrap(bob.effectiveServerId, "42"),
        )
        assertNotEquals(
            ServerScopedId.scopedCoverCacheKey(alice.effectiveServerId, aliceTrack),
            ServerScopedId.scopedCoverCacheKey(bob.effectiveServerId, bobTrack),
        )
        assertNotEquals(
            ServerScopedId.scopedLyricCacheKey(alice.effectiveServerId, aliceTrack),
            ServerScopedId.scopedLyricCacheKey(bob.effectiveServerId, bobTrack),
        )
        val cache = AudioCache(temp.newFolder("audio-cache").toPath())
        assertNotEquals(cache.cacheKey(aliceTrack, 0, "raw"), cache.cacheKey(bobTrack, 0, "raw"))
    }

    // -------------------------------------------------------------------------
    // 7. OkHttp No-Redirect, Strict Private IP, & SafePublicDns Anti-Rebinding
    // -------------------------------------------------------------------------

    @Test
    fun allOkHttpClientsDisableRedirectsAndCookiesAndStrictPrivateIpBlocksTricks() {
        val clients = listOf(
            HttpClients.apiClient,
            HttpClients.streamingClient,
            HttpClients.externalPublicClient,
            HttpClients.externalPublicClient(8L),
            HttpClients.unauthenticatedLanRadioClient,
            HttpClients.probeClient(),
            HttpClients.safePublicPluginClient(),
        )
        for (c in clients) {
            assertFalse(c.followRedirects, "Every OkHttpClient must enforce followRedirects(false)")
            assertFalse(c.followSslRedirects, "Every OkHttpClient must enforce followSslRedirects(false)")
            assertEquals(CookieJar.NO_COOKIES, c.cookieJar, "Every OkHttpClient must disable cookies")
        }

        // Strict private literal IP checks: reject octal, integer, hex, IPv4-mapped IPv6, userinfo
        assertTrue(isPrivateHost("127.0.0.1"))
        assertTrue(isPrivateHost("192.168.1.5"))
        assertTrue(isPrivateHost("10.0.0.8"))
        assertTrue(isPrivateHost("172.16.0.1"))
        assertTrue(isPrivateHost("localhost"))
        assertTrue(isPrivateHost("::1"))

        assertFalse(isPrivateHost("0177.0.0.1"), "Octal loopback must be rejected")
        assertFalse(isPrivateHost("2130706433"), "Integer loopback must be rejected")
        assertFalse(isPrivateHost("0x7f000001"), "Hex loopback must be rejected")
        assertFalse(isPrivateHost("::ffff:127.0.0.1"), "IPv4-mapped IPv6 loopback must be rejected")
        assertFalse(isPrivateHost("::ffff:192.168.1.5"), "IPv4-mapped IPv6 private must be rejected")
        assertFalse(isPrivateHost("127.0.0.1@evil.com"), "Userinfo spoofing must be rejected")

        // Server base URL validation blocks all tricks on all 4 server types
        val badUrls = listOf(
            "http://music.example.com",
            "http://0177.0.0.1:4533",
            "http://2130706433:4533",
            "http://[::ffff:127.0.0.1]:4533",
            "https://user:pass@music.example.com",
        )
        for (bad in badUrls) {
            assertFailsWith<IllegalArgumentException>("Subsonic must reject $bad") { Subsonic(bad, "u", "p") }
            assertFailsWith<IllegalArgumentException>("Jellyfin must reject $bad") { Jellyfin(bad, "tok") }
            assertFailsWith<IllegalArgumentException>("Plex must reject $bad") { Plex(bad, "tok") }
        }
    }

    @Test
    fun safePublicDnsFiltersReboundPrivateLoopbackCgnatUlaAndMappedIpv6() {
        val publicIp = InetAddress.getByAddress("rebind.example.com", byteArrayOf(93, 184.toByte(), 216.toByte(), 34))
        val loopback = InetAddress.getByAddress("rebind.example.com", byteArrayOf(127, 0, 0, 1))
        val rfc1918 = InetAddress.getByAddress("rebind.example.com", byteArrayOf(192.toByte(), 168.toByte(), 1, 10))
        val linkLocal = InetAddress.getByAddress("rebind.example.com", byteArrayOf(169.toByte(), 254.toByte(), 169.toByte(), 254.toByte()))
        val cgnat = InetAddress.getByAddress("rebind.example.com", byteArrayOf(100, 64, 0, 1))
        val ipv6Ula = InetAddress.getByName("fd12:3456:789a::1")
        val ipv4MappedLoopback = InetAddress.getByAddress(
            byteArrayOf(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF.toByte(), 0xFF.toByte(), 127, 0, 0, 1),
        )

        // All-private DNS rebinding response must fail with UnknownHostException
        val allPrivateDns = HttpClients.SafePublicDns(delegate = object : Dns {
            override fun lookup(hostname: String): List<InetAddress> =
                listOf(loopback, rfc1918, linkLocal, cgnat, ipv6Ula, ipv4MappedLoopback)
        })
        assertFailsWith<UnknownHostException> { allPrivateDns.lookup("rebind.example.com") }

        // Mixed DNS response keeps ONLY the verified public IP
        val mixedDns = HttpClients.SafePublicDns(delegate = object : Dns {
            override fun lookup(hostname: String): List<InetAddress> =
                listOf(loopback, rfc1918, publicIp, ipv4MappedLoopback, ipv6Ula)
        })
        val resolved = mixedDns.lookup("rebind.example.com")
        assertEquals(listOf(publicIp), resolved)

        // Restricted hostnames are rejected before hitting delegate DNS
        var delegateCalled = false
        val guardDns = HttpClients.SafePublicDns(delegate = object : Dns {
            override fun lookup(hostname: String): List<InetAddress> {
                delegateCalled = true
                return listOf(publicIp)
            }
        })
        assertFailsWith<UnknownHostException> { guardDns.lookup("localhost") }
        assertFailsWith<UnknownHostException> { guardDns.lookup("nas.local") }
        assertFailsWith<UnknownHostException> { guardDns.lookup("192.168.1.1") }
        assertFalse(delegateCalled, "SafePublicDns must reject restricted hostnames before delegate lookup")
    }

    // -------------------------------------------------------------------------
    // 8. Android H1-Grade LAN Identity Verification (Jellyfin/Emby, Plex, Subsonic)
    // -------------------------------------------------------------------------

    @Test
    fun lanIdentityVerificationPreventsCleartextCredentialLeakageAcrossAllFourServerTypes() = runBlocking {
        val jfAuthSeenOnPublicProbe = AtomicReference("")
        val plexTokenSeenOnIdentityProbe = AtomicReference("")
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/System/Info/Public") { ex ->
            jfAuthSeenOnPublicProbe.set(
                ex.requestHeaders.getFirst("Authorization").orEmpty() +
                    ex.requestHeaders.getFirst("X-Emby-Token").orEmpty(),
            )
            val body = """{"Id":"real-jf-id-123","ProductName":"Jellyfin"}""".toByteArray()
            ex.responseHeaders.set("Content-Type", "application/json")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.createContext("/identity") { ex ->
            plexTokenSeenOnIdentityProbe.set(ex.requestHeaders.getFirst("X-Plex-Token").orEmpty())
            val body = """<MediaContainer size="0" machineIdentifier="real-plex-machine-999" version="1.40.0"/>""".toByteArray()
            ex.responseHeaders.set("Content-Type", "application/xml")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.start()
        try {
            val lanBase = "http://127.0.0.1:${server.address.port}"
            val publicBase = "https://music.example.com"

            // --- Jellyfin / Emby ---
            assertTrue(ServerEndpointResolver.verifyLanIdentityForProtocol("jellyfin", lanBase, "real-jf-id-123"))
            assertTrue(ServerEndpointResolver.verifyLanIdentityForProtocol("emby", lanBase, "real-jf-id-123"))
            assertEquals("", jfAuthSeenOnPublicProbe.get(), "/System/Info/Public probe must be strictly unauthenticated")
            assertFalse(ServerEndpointResolver.verifyLanIdentityForProtocol("jellyfin", lanBase, "other-id"))

            val jfCredentialedProbes = mutableListOf<String>()
            val jfFallback = ServerEndpointResolver.resolveBestRoute(
                lanServerUrl = lanBase,
                publicServerUrl = publicBase,
                verifyLanIdentity = { url, _ ->
                    ServerEndpointResolver.verifyLanIdentityForProtocol("jellyfin", url, "wrong-expected-id")
                },
                probe = { endpoint, _ -> jfCredentialedProbes += endpoint; "ok:$endpoint" },
            )
            assertEquals(ServerRoute.PUBLIC_HTTPS, jfFallback.route)
            assertTrue(jfFallback.fellBackToPublic)
            assertEquals(listOf(publicBase), jfCredentialedProbes, "Mismatched LAN Jellyfin must NEVER receive credentials")

            // --- Plex ---
            assertTrue(ServerEndpointResolver.verifyLanIdentityForProtocol("plex", lanBase, "real-plex-machine-999"))
            assertEquals("", plexTokenSeenOnIdentityProbe.get(), "/identity probe must be strictly unauthenticated")
            assertFalse(ServerEndpointResolver.verifyLanIdentityForProtocol("plex", lanBase, "wrong-machine-id"))

            val plexCredentialedProbes = mutableListOf<String>()
            val plexFallback = ServerEndpointResolver.resolveBestRoute(
                lanServerUrl = lanBase,
                publicServerUrl = publicBase,
                verifyLanIdentity = { url, _ ->
                    ServerEndpointResolver.verifyLanIdentityForProtocol("plex", url, "wrong-machine-id")
                },
                probe = { endpoint, _ -> plexCredentialedProbes += endpoint; "ok:$endpoint" },
            )
            assertEquals(ServerRoute.PUBLIC_HTTPS, plexFallback.route)
            assertEquals(listOf(publicBase), plexCredentialedProbes, "Mismatched LAN Plex must NEVER receive X-Plex-Token")

            // --- Subsonic / Navidrome ---
            val subsonicProbesUntrusted = mutableListOf<String>()
            val subFallback = ServerEndpointResolver.resolveBestRoute(
                lanServerUrl = "http://192.168.1.50:4533",
                publicServerUrl = publicBase,
                verifyLanIdentity = { url, _ ->
                    ServerEndpointResolver.verifyLanIdentityForProtocol(
                        protocol = "subsonic",
                        lanUrl = url,
                        expectedRemoteServerId = "",
                        trustedLanChecker = { false },
                    )
                },
                probe = { endpoint, _ -> subsonicProbesUntrusted += endpoint; "ok:$endpoint" },
            )
            assertEquals(ServerRoute.PUBLIC_HTTPS, subFallback.route)
            assertEquals(
                listOf(publicBase),
                subsonicProbesUntrusted,
                "Subsonic/Navidrome on untrusted network must skip cleartext LAN and go straight to public HTTPS",
            )
        } finally {
            server.stop(0)
        }
    }

    @Test
    fun logAndPluginRedactionStripsTokensPasswordsAndSignedUrls() {
        val raw = "GET https://music.example.com/rest/stream.view?u=alice&t=deadbeef&s=salt123 Authorization: MediaBrowser Token=\"secret-jf\" X-Plex-Token: plex-secret"
        val redacted = DiagLogger.redact(raw)
        assertFalse(redacted.contains("deadbeef"))
        assertFalse(redacted.contains("salt123"))
        assertFalse(redacted.contains("secret-jf"))
        assertFalse(redacted.contains("plex-secret"))
        val redactedPlugin = PluginSecurity.redact("https://api.example.com/song?cookie=abc&jwt=xyz")
        assertFalse(redactedPlugin.contains("abc"))
        assertFalse(redactedPlugin.contains("xyz"))
    }
}
