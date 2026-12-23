package aurora

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.nio.file.Files
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.plugins.*
import aurora.features.servers.*

/** Security-relevant behaviour: transport policy, file name containment, credential storage. */
class SecurityTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun plainHttpIsOnlyAllowedOnPrivateNetworks() {
        assertFailsWith<IllegalArgumentException> { Subsonic("http://music.example.com", "u", "p") }
        assertFailsWith<IllegalArgumentException> { Subsonic("http://8.8.8.8", "u", "p") }
        Subsonic("http://127.0.0.1:4533", "u", "p")
        Subsonic("http://192.168.1.10:4533", "u", "p")
        Subsonic("http://10.0.0.5", "u", "p")
        Subsonic("https://music.example.com", "u", "p")
        assertTrue(isPrivateHost("172.16.0.4"))
        assertFalse(isPrivateHost("172.32.0.1"))
        assertFalse(isPrivateHost("example.com"))
    }

    @Test fun serverAddressRejectsEmbeddedCredentials() {
        assertFailsWith<IllegalArgumentException> { Subsonic("https://user:pass@music.example.com", "u", "p") }
        assertFailsWith<IllegalArgumentException> { Subsonic("https://music.example.com/?token=abc", "u", "p") }
        assertFailsWith<IllegalArgumentException> { Subsonic("file:///C:/windows", "u", "p") }
    }

    @Test fun downloadFolderNamesCannotEscapeTheTargetDirectory() {
        val root = temp.newFolder("music").toPath()
        val hostile = listOf("..\\..\\evil", "../../evil", "..", ".", "CON", "aux.mp3", "a/b\", \"c")
        for (title in hostile) {
            val created = createDownloadFolder(root, title)
            assertEquals(root.toAbsolutePath().normalize(), created.toAbsolutePath().normalize().parent,
                "title '$title' escaped the download folder: $created")
            Files.deleteIfExists(created)
        }
    }

    @Test fun passwordsAreNotStoredInTheSessionFile() {
        val file = SessionFile(temp.root.resolve("session.json").toPath())
        file.write(Session(server = "https://music.example.com", user = "fam"))
        file.rememberLogin("https://music.example.com", "fam", "s3cret-pass")

        val sessionText = Files.readString(temp.root.resolve("session.json").toPath())
        assertFalse(sessionText.contains("s3cret-pass"), "session.json must never contain the password")
        val credential = temp.root.toPath().resolve("login-bbe0e09a6b7097d4eed3830178acb857c55a6a8e576a604ae0b6cfe1d3be02fd")
        val stored = Files.list(temp.root.toPath()).use { stream -> stream.filter { it.fileName.toString().startsWith("login-") }.findFirst().orElse(null) }
        assertTrue(stored != null, "a credential blob should exist")
        assertFalse(String(Files.readAllBytes(stored!!), Charsets.ISO_8859_1).contains("s3cret-pass"), "credential blob must be encrypted")
    }

    @Test fun updateRepositoryIsFixed() {
        assertEquals("https://github.com/Thalveron/Aurora-Music", Updates.PROJECT_URL)
        assertEquals("https://github.com/Thalveron/Aurora-Music/releases", Updates.RELEASES_URL)
    }

    @Test fun playlistWriteNeedsSubsonic114OrOpenSubsonic() {
        assertFalse(playlistWriteSupported("1.13.0", false))
        assertFalse(playlistWriteSupported("", false))
        assertTrue(playlistWriteSupported("1.14.0", false))
        assertTrue(playlistWriteSupported("1.16.1", false))
        assertTrue(playlistWriteSupported("2.0.0", false))
        assertTrue(playlistWriteSupported("1.10.0", true))
        assertEquals("Subsonic 1.13.0 · 歌单只读 · 收藏可写入（版本低于 1.14，歌单只读）", Capabilities("1.13.0", false, true, false, true, "版本低于 1.14，歌单只读").describe())
    }
    
    @Test fun newFolderNameRules() {
        // Mirrors the validation used by the folder picker before touching the file system.
        fun invalid(name: String): Boolean = name.isEmpty() || name.any { it in "\\/:*?\"<>|" } || name == "." || name == ".."
        assertTrue(invalid(""))
        assertTrue(invalid("a/b"))
        assertTrue(invalid(".."))
        assertTrue(invalid("bad:name"))
        assertFalse(invalid("下载"))
        assertFalse(invalid("My Music 2026"))
    }

    @Test fun plexJsonArraySurvivesNestedObjects() {
        val json = """{"MediaContainer":{"size":2,"Metadata":[{"ratingKey":"5","title":"A","Media":[{"Part":[{"id":7,"Stream":[{"x":1}]}]}]},{"ratingKey":"6","title":"B","Media":[{"Part":[{"id":9}]}]}]}}"""
        val plex = Plex("127.0.0.1:32400", "token")
        val songs = plex.parseTracks(json)
        assertEquals(2, songs.size, "nested objects must not break parsing")
        assertEquals("A", songs[0].track.title)
        assertEquals("7", songs[0].track.id)
        assertEquals("9", songs[1].track.id)
    }

    @Test fun serverStreamProxyForwardsHeadersAndRangeWithoutExposingCredentials() {
        val payload = "0123456789abcdefghijklmnopqrstuvwxyz".toByteArray()
        var seenAuth = ""
        var seenRange = ""
        val upstream = com.sun.net.httpserver.HttpServer.create(java.net.InetSocketAddress("127.0.0.1", 0), 0)
        upstream.createContext("/audio") { ex ->
            seenAuth = ex.requestHeaders.getFirst("X-Plex-Token").orEmpty()
            seenRange = ex.requestHeaders.getFirst("Range").orEmpty()
            if (seenRange == "bytes=4-9") {
                val slice = payload.copyOfRange(4, 10)
                ex.responseHeaders.set("Content-Type", "audio/flac")
                ex.responseHeaders.set("Content-Range", "bytes 4-9/${payload.size}")
                ex.responseHeaders.set("Accept-Ranges", "bytes")
                ex.sendResponseHeaders(206, slice.size.toLong())
                ex.responseBody.use { it.write(slice) }
            } else {
                ex.responseHeaders.set("Content-Type", "audio/flac")
                ex.sendResponseHeaders(200, payload.size.toLong())
                ex.responseBody.use { it.write(payload) }
            }
        }
        upstream.start()
        val proxy = ServerStreamProxy()
        try {
            val plex = Plex("http://127.0.0.1:${upstream.address.port}", "plex-super-secret-token")
            val track = Track("42", "Song", "Artist", source = plex.source)
            val target = plex.streamTarget(track)
            assertFalse(target.url.contains("plex-super-secret-token"), "Plex streamTarget URL must not embed X-Plex-Token")
            assertEquals("plex-super-secret-token", target.headers["X-Plex-Token"])

            val jf = Jellyfin("http://127.0.0.1:${upstream.address.port}", "jf-super-secret-token")
            val jfTarget = jf.streamTarget(Track("99", "Song", "Artist", source = jf.source))
            assertFalse(jfTarget.url.contains("jf-super-secret-token"), "Jellyfin streamTarget URL must not embed api_key")
            assertEquals("jf-super-secret-token", jfTarget.headers["X-Emby-Token"])

            val localUrl = proxy.register(
                ServerStreamTarget(
                    url = "http://127.0.0.1:${upstream.address.port}/audio",
                    headers = mapOf("X-Plex-Token" to "plex-super-secret-token"),
                ),
            )
            assertTrue(localUrl.startsWith("http://127.0.0.1:"), "Proxy URL must bind strictly to 127.0.0.1")
            assertFalse(localUrl.contains("plex-super-secret-token"), "Loopback URL must never contain credentials")

            val req = java.net.http.HttpRequest.newBuilder(java.net.URI(localUrl))
                .header("Range", "bytes=4-9")
                .GET()
                .build()
            val resp = sharedHttpNoRedirect.send(req, java.net.http.HttpResponse.BodyHandlers.ofByteArray())
            assertEquals(206, resp.statusCode())
            assertEquals("456789", resp.body().decodeToString())
            assertEquals("plex-super-secret-token", seenAuth)
            assertEquals("bytes=4-9", seenRange)
            assertEquals("bytes 4-9/${payload.size}", resp.headers().firstValue("Content-Range").orElse(""))
        } finally {
            proxy.close()
            upstream.stop(0)
        }
    }

    @Test fun shareUrlValidationRejectsUnsafeSchemesAndPublicHttp() {
        assertFailsWith<IllegalArgumentException> { validateShareUrl("file:///C:/Windows/win.ini") }
        assertFailsWith<IllegalArgumentException> { validateShareUrl("ms-msdt:id") }
        assertFailsWith<IllegalArgumentException> { validateShareUrl("https://user:pass@music.example.com/share/1") }
        assertFailsWith<IllegalArgumentException> { validateShareUrl("https://music.example.com/share/1\r\nEvil: 1") }
        assertEquals(
            "https://music.example.com/share/1",
            validateShareUrl("https://music.example.com/share/1?u=admin&t=deadbeef&s=1234"),
        )
        assertFailsWith<IllegalArgumentException> {
            rewriteShareUrl("http://192.168.1.5:4533/share/abc", "http://music.example.com:4533")
        }
        assertEquals(
            "https://music.example.com:8443/share/abc",
            rewriteShareUrl("http://192.168.1.5:4533/share/abc?t=secret", "https://music.example.com:8443"),
        )
    }

    @Test fun pluginDownloadRequiresHttpsOnPublicNetworksAndSmbBlocksPublicHosts() {
        aurora.features.plugins.PluginSecurity.allowLoopbackForTests = false
        assertFailsWith<SecurityException> {
            aurora.features.plugins.PluginSecurity.validateDownloadUrl("http://example.com/plugin.js")
        }
        assertFailsWith<SecurityException> {
            aurora.features.plugins.PluginSecurity.validateUrl("https://user:pass@example.com/plugin.js")
        }
        assertTrue(SmbTransport.isAllowedLanSmbHost("localhost"))
        assertTrue(SmbTransport.isAllowedLanSmbHost("192.168.1.20"))
        assertFalse(SmbTransport.isAllowedLanSmbHost("8.8.8.8"))
        assertFailsWith<IllegalArgumentException> {
            SmbTransport(TransportConfig(kind = "smb", host = "8.8.8.8", share = "music"), "")
        }
    }

    @Test fun formatLocaleLocksDecimalPointWithoutBreakingDisplayLocale() {
        val prevFormat = java.util.Locale.getDefault(java.util.Locale.Category.FORMAT)
        val prevDisplay = java.util.Locale.getDefault(java.util.Locale.Category.DISPLAY)
        try {
            java.util.Locale.setDefault(java.util.Locale.Category.DISPLAY, java.util.Locale.GERMANY)
            java.util.Locale.setDefault(java.util.Locale.Category.FORMAT, java.util.Locale.US)
            assertEquals("12.345", "%.3f".format(12.345))
            assertEquals("100.000", "%.3f".format(100.0))
            assertEquals("de", java.util.Locale.getDefault(java.util.Locale.Category.DISPLAY).language)
        } finally {
            java.util.Locale.setDefault(java.util.Locale.Category.FORMAT, prevFormat)
            java.util.Locale.setDefault(java.util.Locale.Category.DISPLAY, prevDisplay)
        }
    }

    @Test fun togetherGuestTracksAreExcludedFromHistoryAndSessionPersistence() {
        val sessionPath = temp.root.resolve("together-session.json").toPath()
        val desk = Desk(SessionFile(sessionPath))
        try {
            val guest = Track(
                id = "together:guest:trk1:1",
                title = "Guest Song",
                artist = "Host",
                source = "together:guest",
                streamUrl = "http://192.168.1.25:9999/proxy/stream/secret-signed-token",
                durationMs = 180_000L,
            )
            desk.beginLocalRecord(guest, 180_000L, paused = false, preserveVersionSession = false, nowMs = 1000L)
            desk.tickLocalRecord(isPlaying = true, lengthMs = 180_000L, nowMs = 8000L)
            assertTrue(desk.session.history.isEmpty(), "Together guest track must not enter recent history")
            assertTrue(desk.session.playEvents.isEmpty(), "Together guest track must not enter playEvents")

            desk.update(desk.session.copy(queue = listOf(guest), index = 0, volume = 77))
            desk.saveOrThrow(force = true)
            val savedJson = Files.readString(sessionPath)
            assertTrue(savedJson.contains("77"), "Session file should be persisted for non-guest changes")
            assertFalse(savedJson.contains("secret-signed-token"), "Signed guest proxy URL must never persist to session.json")
        } finally {
            desk.close()
        }
    }

    @Test fun downloadMediaSendsAuthHeadersAndLyricSourcesRequirePublicHttps() {
        var seenHeader = ""
        val server = com.sun.net.httpserver.HttpServer.create(java.net.InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/dl") { ex ->
            seenHeader = ex.requestHeaders.getFirst("X-Plex-Token").orEmpty()
            val data = "AUDIO_BYTES".toByteArray()
            ex.responseHeaders.set("Content-Type", "audio/flac")
            ex.sendResponseHeaders(200, data.size.toLong())
            ex.responseBody.use { it.write(data) }
        }
        server.createContext("/empty") { ex ->
            ex.responseHeaders.set("Content-Type", "audio/flac")
            ex.sendResponseHeaders(204, -1L)
            ex.close()
        }
        server.start()
        val proxy = ServerStreamProxy()
        try {
            val dir = temp.newFolder("dl").toPath()
            val saved = downloadMedia(
                url = "http://127.0.0.1:${server.address.port}/dl",
                dir = dir,
                title = "HeaderTrack",
                ext = "flac",
                headers = mapOf("X-Plex-Token" to "hdr-secret-token"),
            )
            assertTrue(Files.isRegularFile(saved))
            assertEquals("hdr-secret-token", seenHeader)

            assertFailsWith<IllegalArgumentException> {
                normalizeLyricSourceUrl("http://lyrics.example.com")
            }
            assertEquals("https://lyrics.example.com", normalizeLyricSourceUrl("https://lyrics.example.com/"))
            assertEquals("http://192.168.1.9:28883", normalizeLyricSourceUrl("http://192.168.1.9:28883/"))

            assertTrue(ServerStreamProxy.UPSTREAM_REQUEST_TIMEOUT_SEC <= 11L, "Proxy upstream timeout must stay under libmpv 12s network-timeout")
            val emptyProxyUrl = proxy.register(ServerStreamTarget("http://127.0.0.1:${server.address.port}/empty"))
            val emptyResp = sharedHttpNoRedirect.send(
                java.net.http.HttpRequest.newBuilder(java.net.URI(emptyProxyUrl)).GET().build(),
                java.net.http.HttpResponse.BodyHandlers.ofByteArray(),
            )
            assertEquals(204, emptyResp.statusCode())
            assertEquals(0, emptyResp.body().size)
        } finally {
            proxy.close()
            server.stop(0)
        }
    }

    @Test fun serverStreamProxyUsesHttp11AndAbortsStalledUpstreamRead() {
        assertEquals(java.net.http.HttpClient.Version.HTTP_1_1, streamHttpNoRedirect.version())
        assertEquals(java.net.http.HttpClient.Redirect.NEVER, streamHttpNoRedirect.followRedirects())

        val releaseUpstream = java.util.concurrent.CountDownLatch(1)
        val server = com.sun.net.httpserver.HttpServer.create(java.net.InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/stall") { ex ->
            ex.responseHeaders.set("Content-Type", "audio/flac")
            // Claim 1 MiB, send only 16 bytes, then stall to simulate a half-open upstream connection.
            ex.sendResponseHeaders(200, 1024L * 1024L)
            try {
                ex.responseBody.write(ByteArray(16) { 0x42 })
                ex.responseBody.flush()
                releaseUpstream.await(10, java.util.concurrent.TimeUnit.SECONDS)
            } catch (_: Exception) {
                // Expected when watchdog closes the upstream connection.
            } finally {
                try { ex.close() } catch (_: Exception) {}
            }
        }
        server.executor = java.util.concurrent.Executors.newCachedThreadPool()
        server.start()
        val proxy = ServerStreamProxy(httpClient = streamHttpNoRedirect, readIdleTimeoutMs = 350L)
        try {
            val proxyUrl = proxy.register(ServerStreamTarget("http://127.0.0.1:${server.address.port}/stall"))
            val started = System.nanoTime()
            val conn = java.net.URI(proxyUrl).toURL().openConnection() as java.net.HttpURLConnection
            conn.connectTimeout = 2000
            conn.readTimeout = 4000
            assertEquals(200, conn.responseCode)
            val received = java.io.ByteArrayOutputStream()
            try {
                conn.inputStream.use { input ->
                    val buf = ByteArray(1024)
                    while (true) {
                        val n = input.read(buf)
                        if (n < 0) break
                        received.write(buf, 0, n)
                    }
                }
            } catch (_: java.io.IOException) {
                // Aborted prematurely by proxy watchdog (expected for partial fixed-length stream).
            } finally {
                conn.disconnect()
            }
            val elapsedMs = (System.nanoTime() - started) / 1_000_000L
            assertEquals(16, received.size(), "Initial chunk before stall should have been forwarded")
            assertTrue(elapsedMs < 2500L, "Watchdog must abort stalled upstream read promptly, took ${elapsedMs}ms")
        } finally {
            releaseUpstream.countDown()
            proxy.close()
            server.stop(0)
        }
    }

}
