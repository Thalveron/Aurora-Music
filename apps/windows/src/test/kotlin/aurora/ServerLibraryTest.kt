package aurora

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.net.URLDecoder
import java.net.URI
import java.nio.file.Files
import java.nio.file.Path
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.test.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

class ServerLibraryTest {
    private data class Request(val method: String, val args: Map<String, List<String>>)
    private fun server(responses: Map<String, String>, test: (Subsonic, List<Request>) -> Unit) {
        val fixture = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val calls = CopyOnWriteArrayList<Request>()
        fixture.createContext("/rest/") { ex ->
            val method = ex.requestURI.path.substringAfterLast('/').removeSuffix(".view")
            calls += Request(method, ex.requestURI.rawQuery.split('&').groupBy({ it.substringBefore('=') },
                { URLDecoder.decode(it.substringAfter('='), Charsets.UTF_8) }))
            val payload = responses[method]
            val body = """{"subsonic-response":{"status":"ok"${payload?.let { ",$it" }.orEmpty()}}}""".toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        fixture.start()
        try { test(Subsonic("http://127.0.0.1:${fixture.address.port}", "listener", "fixture"), calls) }
        finally { fixture.stop(0) }
    }

    @Test fun browsesId3ListsAndPreservesServerTrackOrder() {
        val song = """{"id":"s","title":"歌","coverArt":"c"}"""
        val album = """{"id":"al","name":"专辑","artist":"甲"}"""
        val artist = """{"id":"ar","name":"甲"}"""
        server(mapOf(
            "getAlbumList2" to """"albumList2":{"album":[$album]}""",
            "getArtist" to """"artist":{"id":"ar","name":"甲","album":[$album]}""",
            "getArtists" to """"artists":{"index":[{"artist":[$artist]},{"artist":[{"id":"b","name":"乙"}]}]}""",
            "getStarred2" to """"starred2":{"song":[$song],"album":[$album],"artist":[$artist]}""",
            "getPlaylist" to """"playlist":{"id":"p","name":"重复","entry":[$song,$song]}""",
            "getAlbum" to """"album":{"id":"al","name":"专辑","song":[$song]}"""
        )) { api, calls ->
            assertEquals("al", api.albums(AlbumOrder.FREQUENT, 50, 20).single().id)
            assertEquals(listOf("frequent"), calls.last().args["type"])
            assertEquals(listOf("50"), calls.last().args["offset"])
            assertEquals(listOf("20"), calls.last().args["size"])
            assertEquals(listOf("甲", "乙"), api.artists().map { it.name })
            assertEquals("专辑", api.detail(ServerKind.ARTIST, "ar").items.single().name)
            val track = api.detail(ServerKind.ALBUM, "al").songs.single().track
            assertEquals(Track("s", "歌", source = api.source, coverId = "c"), track)
            assertEquals(listOf(track, track), api.detail(ServerKind.PLAYLIST, "p").songs.map { it.track })
            val favorites = api.starred()
            assertEquals(listOf(ServerKind.ARTIST, ServerKind.ALBUM), favorites.items.map { it.kind })
            assertTrue(favorites.items.all { it.starred } && favorites.songs.single().starred)
        }
    }

    @Test fun mutationsEncodeIdsNamesAndPlaylistPositions() = server(emptyMap()) { api, calls ->
        val id = "p &#+"
        api.createPlaylist("中文 & +", listOf("s/1", "s&2"))
        assertEquals(listOf("中文 & +"), calls.last().args["name"])
        assertEquals(listOf("s/1", "s&2"), calls.last().args["songId"])
        api.addSong(id, "s&2")
        assertEquals(listOf(id), calls.last().args["playlistId"])
        assertEquals(listOf("s&2"), calls.last().args["songIdToAdd"])
        api.removeSong(id, 1)
        assertEquals(listOf("1"), calls.last().args["songIndexToRemove"])
        api.renamePlaylist(id, "新歌单")
        assertEquals(listOf("新歌单"), calls.last().args["name"])
        api.deletePlaylist(id)
        assertEquals(listOf(id), calls.last().args["id"])
        for ((kind, key) in listOf(null to "id", ServerKind.ARTIST to "artistId", ServerKind.ALBUM to "albumId")) {
            api.setStar(kind, id, true)
            api.setStar(kind, id, false)
            assertEquals(listOf("star", "unstar"), calls.takeLast(2).map { it.method })
            assertTrue(calls.takeLast(2).all { it.args[key] == listOf(id) })
        }
    }

    @Test fun emptyStructuredLyricsStillTryServerPlainText() = server(mapOf(
        "getLyricsBySongId" to """"lyricsList":{"structuredLyrics":[{"synced":true,"line":[]}]}""",
        "getLyrics" to """"lyrics":{"value":"服务器纯文本歌词"}"""
    )) { api, calls ->
        assertEquals(listOf(Cue(-1, "服务器纯文本歌词")), api.lyrics(Track("1", "歌", source = api.source)))
        assertEquals(listOf("getLyricsBySongId", "getLyrics", "getLyrics"), calls.map { it.method })
    }

    @Test fun originalAndTranscodedStreamsAndScrobblesStayAccountScoped() = server(emptyMap()) { api, calls ->
        val song = Track("带 空格", "歌", source = api.source)
        val rawArgs = URI(api.stream(song)).rawQuery.split('&')
        assertTrue("format=raw" in rawArgs, "default stream must explicitly request format=raw")
        assertFalse(rawArgs.any { it.startsWith("maxBitRate=") }, "default stream must not pass maxBitRate")
        val args = URI(api.stream(song, 192, "mp3")).rawQuery.split('&')
        assertTrue("format=mp3" in args && "maxBitRate=192" in args)
        assertContains(URI(api.stream(song, 96)).rawQuery, "format=opus")
        api.scrobble(song)
        assertEquals("scrobble", calls.single().method)
        assertEquals(listOf("带 空格"), calls.single().args["id"])
        assertEquals(listOf("true"), calls.single().args["submission"])
        assertTrue(calls.single().args["time"]?.singleOrNull()?.toLongOrNull()?.let { it > 0L } == true)
        assertFailsWith<IllegalArgumentException> { api.scrobble(song.copy(source = "")) }
        assertFailsWith<IllegalArgumentException> { api.scrobble(song.copy(streamUrl = "https://example.org")) }
        assertEquals(1, calls.size)
    }

    @Test fun downloadsUseOriginalBytesAndNeverClobberExistingFiles() {
        val root = Files.createDirectories(Path.of("build", "test-downloads"))
        val dir = Files.createDirectory(root.resolve(java.util.UUID.randomUUID().toString()))
        val bytes = ByteArray(32768) { (it % 127).toByte() }
        val fixture = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        fixture.createContext("/rest/download.view") { ex ->
            val body = if ("id=denied" in ex.requestURI.rawQuery) """{"subsonic-response":{"status":"failed"}}""".toByteArray() else bytes
            ex.responseHeaders.add("Content-Type", "application/octet-stream")
            ex.sendResponseHeaders(200, 0)
            ex.responseBody.use { it.write(body) }
        }
        fixture.start()
        try {
            val api = Subsonic("http://127.0.0.1:${fixture.address.port}", "test", "fixture")
            val first = createDownloadFolder(dir, "../CON")
            val second = createDownloadFolder(dir, "../CON")
            assertEquals(dir, first.parent)
            assertNotEquals(first, second)
            val song = ServerSong(Track("ok", "NUL", source = api.source), false, "flac")
            val existing = Files.writeString(first.resolve("_NUL.flac"), "用户文件")
            val saved = api.download(song, first)
            assertEquals("_NUL (2).flac", saved.fileName.toString())
            assertContentEquals(bytes, Files.readAllBytes(saved))
            assertEquals("用户文件", Files.readString(existing))
            assertFailsWith<IllegalStateException> { api.download(song.copy(track = song.track.copy(id = "denied")), first) }
            assertEquals(setOf(existing, saved), Files.list(first).use { it.toList().toSet() })
        } finally {
            fixture.stop(0)
            dir.toFile().deleteRecursively()
        }
    }

    @Test fun radioUrlsAreValidatedBeforePlaybackOrMutation() {
        val url = "https://example.org/live?format=a&lang=zh"
        server(mapOf("getInternetRadioStations" to
            """"internetRadioStations":{"internetRadioStation":[{"id":"1","name":"电台","streamUrl":"$url","homePageUrl":"https://example.org"}]}""")) { api, calls ->
            val station = api.radios().single()
            assertEquals("https://example.org", station.homepage)
            assertEquals(url, api.radioTrack(station).streamUrl)
            for (invalid in listOf("file:///etc/station", "vlc://example.org", "https://me:pw@example.org")) {
                assertFailsWith<IllegalArgumentException> { api.radioTrack(station.copy(streamUrl = invalid)) }
                assertFailsWith<IllegalArgumentException> { api.saveRadio(null, "x", invalid, "") }
            }
            assertEquals(1, calls.size)
            api.saveRadio(null, "新闻 & 音乐", url, "")
            assertEquals("createInternetRadioStation", calls.last().method)
            assertEquals(listOf(url), calls.last().args["streamUrl"])
            api.saveRadio("1", "改名", url, station.homepage)
            assertEquals("updateInternetRadioStation", calls.last().method)
            assertEquals(listOf("1"), calls.last().args["id"])
            api.deleteRadio("1")
            assertEquals("deleteInternetRadioStation", calls.last().method)
        }
    }
}
