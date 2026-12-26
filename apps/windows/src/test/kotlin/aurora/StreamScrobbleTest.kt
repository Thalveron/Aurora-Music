package aurora

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.net.URI
import java.net.URLDecoder
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicLong
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

class StreamScrobbleTest {
    private fun params(uri: URI): Map<String, String> =
        uri.rawQuery.orEmpty().split('&').filter(String::isNotBlank).associate {
            val at = it.indexOf('=')
            URLDecoder.decode(it.substring(0, at), Charsets.UTF_8) to
                URLDecoder.decode(it.substring(at + 1), Charsets.UTF_8)
        }

    @Test fun streamSettingsChangeTheActualStreamRequest() {
        val api = Subsonic("http://127.0.0.1:1", "aurora", "secret")
        val track = Track("song-1", "Track", source = api.source)

        val original = URI(api.stream(track, 0, "opus"))
        val originalParams = params(original)
        assertFalse(originalParams.containsKey("maxBitRate"), "original quality must not pass maxBitRate")
        assertFalse(originalParams.containsKey("estimateContentLength"), "original quality must not pass estimateContentLength")
        assertEquals("raw", originalParams["format"], "original quality must explicitly request format=raw")
        assertEquals(Subsonic.CLIENT_NAME, originalParams["c"])
        assertEquals("song-1", originalParams["id"])

        val streamUrlParams = params(URI(api.streamTarget(track).url))
        assertEquals("raw", streamUrlParams["format"])
        assertFalse(streamUrlParams.containsKey("maxBitRate"))
        assertEquals(Subsonic.CLIENT_NAME, streamUrlParams["c"])

        val downloadParams = params(URI(api.downloadUrl(track)))
        assertFalse(downloadParams.containsKey("format"), "download endpoint must not pass transcode format")
        assertFalse(downloadParams.containsKey("maxBitRate"), "download endpoint must not pass maxBitRate")
        assertFalse(downloadParams.containsKey("estimateContentLength"))
        assertEquals("song-1", downloadParams["id"])
        assertEquals(Subsonic.CLIENT_NAME, downloadParams["c"])

        val transcoded = URI(api.stream(track, 128, "mp3"))
        val transcodedParams = params(transcoded)
        assertEquals("128", transcodedParams["maxBitRate"])
        assertEquals("mp3", transcodedParams["format"])
        assertEquals("song-1", transcodedParams["id"])
    }

    @Test fun scrobbleUsesTheSubsonicScrobbleEndpointForNowPlayingAndSubmission() {
        val requests = CopyOnWriteArrayList<String>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/rest/scrobble.view") { exchange ->
            requests += exchange.requestURI.toString()
            val body = """{"subsonic-response":{"status":"ok"}}""".toByteArray()
            exchange.sendResponseHeaders(200, body.size.toLong())
            exchange.responseBody.use { it.write(body) }
        }
        server.start()
        try {
            val api = Subsonic("http://127.0.0.1:${server.address.port}", "aurora", "secret")
            val track = Track("song-1", "Track", source = api.source)

            api.reportNowPlaying(track)
            api.reportScrobble(track, startedAtMs = 1_766_000_000_000L, positionMs = 120_000L)

            assertEquals(2, requests.size)

            val nowPlayingQuery = params(URI(requests[0]))
            assertEquals("song-1", nowPlayingQuery["id"])
            assertEquals("false", nowPlayingQuery["submission"])
            assertNull(nowPlayingQuery["time"])
            assertEquals(Subsonic.CLIENT_NAME, nowPlayingQuery["c"])

            val submitQuery = params(URI(requests[1]))
            assertEquals("song-1", submitQuery["id"])
            assertEquals("true", submitQuery["submission"])
            assertEquals("1766000000000", submitQuery["time"])
            assertEquals(Subsonic.CLIENT_NAME, submitQuery["c"])

            // Reject non-server tracks at protocol boundary too.
            assertFailsWith<IllegalArgumentException> { api.reportNowPlaying(track.copy(source = "")) }
            assertFailsWith<IllegalArgumentException> { api.reportNowPlaying(track.copy(source = "plugin:demo")) }
            assertFailsWith<IllegalArgumentException> { api.reportNowPlaying(track.copy(streamUrl = "https://radio.example/live")) }
        } finally {
            server.stop(0)
        }
    }

    @Test fun jellyfinAndPlexStreamRawAndReportPlayback() {
        val calls = CopyOnWriteArrayList<Triple<String, String, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val auth = exchange.requestHeaders.getFirst("Authorization")
                ?: exchange.requestHeaders.getFirst("X-Plex-Product")
                ?: ""
            calls += Triple(exchange.requestMethod, exchange.requestURI.toString(), auth)
            val body = if (exchange.requestURI.path == "/Users/Me") {
                """{"Id":"user-42"}""".toByteArray()
            } else {
                ByteArray(0)
            }
            exchange.sendResponseHeaders(200, body.size.toLong())
            exchange.responseBody.use { it.write(body) }
        }
        server.start()
        try {
            val base = "http://127.0.0.1:${server.address.port}"
            val jf = Jellyfin(base, "secret-token")
            val jfTrack = Track("jf-song-1", "JF Song", source = jf.source, durationMs = 200_000L)
            val jfTarget = jf.streamTarget(jfTrack)
            val jfStream = params(URI(jfTarget.url))
            assertEquals("true", jfStream["static"])
            assertFalse(jfStream.containsKey("maxBitRate"))
            assertFalse(jfStream.containsKey("audioBitRate"))
            assertFalse(jfStream.containsKey("api_key"), "Jellyfin streamTarget URL must not leak api_key in query string")
            assertEquals("secret-token", jfTarget.headers["X-Emby-Token"])

            jf.reportNowPlaying(jfTrack)
            jf.reportScrobble(jfTrack, startedAtMs = 1_766_000_000_000L, positionMs = 150_000L)
            assertTrue(calls.any { it.first == "POST" && it.second == "/Sessions/Playing" && it.third.contains("Client=\"$AURORA_CLIENT_NAME\"") })
            assertTrue(calls.any { it.first == "POST" && it.second == "/Users/user-42/PlayedItems/jf-song-1" })

            calls.clear()
            val plex = Plex(base, "plex-token")
            val plexTrack = Track("part-99", "Plex Song", source = plex.source, coverId = "rk-77", durationMs = 210_000L)
            val plexTarget = plex.streamTarget(plexTrack)
            val plexStreamUri = URI(plexTarget.url)
            assertEquals("/library/parts/part-99/file", plexStreamUri.path)
            assertEquals("1", params(plexStreamUri)["download"])
            assertFalse(params(plexStreamUri).containsKey("maxBitRate"))
            assertFalse(params(plexStreamUri).containsKey("X-Plex-Token"), "Plex streamTarget URL must not leak X-Plex-Token in query string")
            assertEquals("plex-token", plexTarget.headers["X-Plex-Token"])

            plex.reportNowPlaying(plexTrack)
            plex.reportScrobble(plexTrack, startedAtMs = 1_766_000_000_000L, positionMs = 180_000L)
            assertTrue(calls.any { it.first == "GET" && it.second.startsWith("/:/timeline?") && it.second.contains("ratingKey=rk-77") && it.third == AURORA_CLIENT_NAME })
            assertTrue(calls.any { it.first == "GET" && it.second == "/:/scrobble?identifier=com.plexapp.plugins.library&key=rk-77" && it.third == AURORA_CLIENT_NAME })
        } finally {
            server.stop(0)
        }
    }

    @Test fun playbackScrobblerHandlesNowPlayingDedupThresholdFourMinCapNaturalEndAndFiltering() {
        val clock = AtomicLong(1_766_000_000_000L)
        val events = mutableListOf<String>()
        val errors = mutableListOf<String>()
        val fakeApi = object : MusicServer {
            var failNext = false
            override val source = "https://navidrome.example#fam"
            override fun ping() = Unit
            override fun capabilities() = Capabilities("1.16.1", true, true, true, true, "")
            override fun streamTarget(track: Track) =
                ServerStreamTarget("https://navidrome.example/rest/stream.view?id=${track.id}&format=raw")
            override fun reportNowPlaying(track: Track) {
                if (failNext) {
                    failNext = false
                    throw IllegalStateException("simulated server error")
                }
                events += "np:${track.id}"
            }
            override fun reportScrobble(track: Track, startedAtMs: Long, positionMs: Long) {
                events += "sub:${track.id}:$startedAtMs"
            }
        }
        val scrobbler = PlaybackScrobbler(
            nowMs = { clock.get() },
            onDispatch = { it() },
            onError = { stage, track, err -> errors += "$stage:${track.id}:${err.message}" },
        )

        // 1. Non-server tracks (local, radio, plugin) must never emit any network calls.
        scrobbler.onTrackStarted(Track("C:/Music/local.flac", "Local"), fakeApi, 180_000L, paused = false)
        scrobbler.onTrackStarted(Track("radio-1", "Radio", source = "radio-browser", streamUrl = "https://radio.example/1"), fakeApi, 0L, paused = false)
        scrobbler.onTrackStarted(Track("plug-1", "Plugin", source = "plugin:demo"), fakeApi, 180_000L, paused = false)
        assertTrue(events.isEmpty(), "non-server tracks must never report nowPlaying or scrobble")

        // 2. Server track start (works identically for online stream and AudioCache hit):
        //    sends nowPlaying once; pause/resume/recovery must not send extra requests.
        val song = Track("srv-1", "Lossless Track", source = fakeApi.source, durationMs = 180_000L)
        val startAt = clock.get()
        scrobbler.onTrackStarted(song, fakeApi, 180_000L, paused = false)
        assertEquals(listOf("np:srv-1"), events)

        // Recovery mid-song must NOT duplicate nowPlaying.
        scrobbler.onTrackStarted(song, fakeApi, 180_000L, paused = false, preserveIfSameTrack = true)
        // Pause & resume must NOT send any request.
        scrobbler.onPlayStateChanged(false)
        clock.addAndGet(60_000L)
        scrobbler.onProgressTick(isPlaying = false, positionMs = 10_000L, lengthMs = 180_000L, scrobblePercent = 50)
        scrobbler.onPlayStateChanged(true)
        assertEquals(listOf("np:srv-1"), events)

        // Advance 90s (50% of 180s) in 1s ticks -> triggers scrobble submission once.
        repeat(90) { step ->
            clock.addAndGet(1_000L)
            scrobbler.onProgressTick(isPlaying = true, positionMs = (step + 1) * 1_000L, lengthMs = 180_000L, scrobblePercent = 50)
        }
        assertEquals(listOf("np:srv-1", "sub:srv-1:$startAt"), events)

        // Natural end after already scrobbling must NOT double-submit.
        scrobbler.onTrackEndedNaturally(positionMs = 180_000L, lengthMs = 180_000L, scrobblePercent = 50)
        assertEquals(2, events.size)

        // 3. Long track (10 min) with 100% setting still submits at 4-minute cap.
        events.clear()
        val longSong = Track("srv-long", "Symphony", source = fakeApi.source, durationMs = 600_000L)
        val longStart = clock.get()
        scrobbler.onTrackStarted(longSong, fakeApi, 600_000L, paused = false)
        repeat(240) { step ->
            clock.addAndGet(1_000L)
            scrobbler.onProgressTick(isPlaying = true, positionMs = (step + 1) * 1_000L, lengthMs = 600_000L, scrobblePercent = 100)
        }
        assertEquals(listOf("np:srv-long", "sub:srv-long:$longStart"), events)

        // 4. Short track with 100% setting submits on natural ENDED (even if last tick was at 99%).
        events.clear()
        val fullSong = Track("srv-full", "Full Play", source = fakeApi.source, durationMs = 120_000L)
        val fullStart = clock.get()
        scrobbler.onTrackStarted(fullSong, fakeApi, 120_000L, paused = false)
        repeat(119) { step ->
            clock.addAndGet(1_000L)
            scrobbler.onProgressTick(isPlaying = true, positionMs = (step + 1) * 1_000L, lengthMs = 120_000L, scrobblePercent = 100)
        }
        assertEquals(listOf("np:srv-full"), events)
        scrobbler.onTrackEndedNaturally(positionMs = 119_500L, lengthMs = 120_000L, scrobblePercent = 100)
        assertEquals(listOf("np:srv-full", "sub:srv-full:$fullStart"), events)

        // 5. Errors are reported to onError (never silently swallowed).
        fakeApi.failNext = true
        scrobbler.onTrackStarted(song, fakeApi, 180_000L, paused = false)
        assertEquals(listOf("nowPlaying:srv-1:simulated server error"), errors)
    }

    @Test fun dynamicPlatformClientNameCoversAllPlatforms() {
        assertEquals("Aurora Music Windows", auroraClientName(osName = "Windows 11", vmName = "OpenJDK 64-Bit Server VM", vendorUrl = "https://adoptium.net"))
        assertEquals("Aurora Music Mac", auroraClientName(osName = "Mac OS X", vmName = "OpenJDK", vendorUrl = ""))
        assertEquals("Aurora Music Android", auroraClientName(osName = "Linux", vmName = "Dalvik", vendorUrl = "http://www.android.com/"))
        assertEquals("Aurora Music iPhone", auroraClientName(osName = "iOS", vmName = "", vendorUrl = ""))
        assertEquals("Aurora Music Linux", auroraClientName(osName = "Linux", vmName = "OpenJDK 64-Bit Server VM", vendorUrl = "https://adoptium.net"))
        assertEquals("Aurora Music", auroraClientName(osName = "", vmName = "", vendorUrl = ""))
        assertEquals("Aurora Music Windows", AURORA_CLIENT_NAME)
        assertEquals(AURORA_CLIENT_NAME, Subsonic.CLIENT_NAME)
    }

    @Test fun diagLoggerRedactsSubsonicCredentialsInQueryStrings() {
        val raw = "https://music.example/rest/stream.view?u=FamMusic&t=abcdef1234&s=salt999&v=1.16.1&c=Aurora%20Music&f=json&id=song-1&format=raw"
        val redacted = DiagLogger.redact(raw)
        assertFalse(redacted.contains("FamMusic"))
        assertFalse(redacted.contains("abcdef1234"))
        assertFalse(redacted.contains("salt999"))
        assertTrue(redacted.contains("format=raw"))
        assertTrue(redacted.contains("id=song-1"))
    }
}
