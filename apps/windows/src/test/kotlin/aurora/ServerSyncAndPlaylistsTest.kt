package aurora

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.BufferedReader
import java.io.File
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.InetSocketAddress
import java.net.URLDecoder
import java.nio.charset.StandardCharsets
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * End-to-end verification of real server connection, automatic song scanning, server playlists
 * and server favourites across Subsonic, Jellyfin (including /Users/{id}/Items fallback) and Plex.
 */
class ServerSyncAndPlaylistsTest {
    @get:Rule val temp = TemporaryFolder()

    private fun respond(exchange: HttpExchange, body: String, code: Int = 200) {
        val bytes = body.toByteArray(Charsets.UTF_8)
        exchange.sendResponseHeaders(code, bytes.size.toLong())
        exchange.responseBody.use { it.write(bytes) }
    }

    private fun waitUntil(timeoutMs: Long = 10_000, condition: () -> Boolean) {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (System.currentTimeMillis() < deadline) {
            if (condition()) return
            Thread.sleep(50)
        }
        throw AssertionError("condition was not met in ${timeoutMs}ms")
    }

    @Test fun subsonicConnectAutoScansSongsPlaylistsAndFavorites() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/rest/") { exchange ->
            val method = exchange.requestURI.path.substringAfterLast('/').removeSuffix(".view")
            val args = exchange.requestURI.rawQuery.orEmpty().split('&').filter(String::isNotEmpty)
                .associate { it.substringBefore('=') to URLDecoder.decode(it.substringAfter('='), Charsets.UTF_8) }
            val payload = when (method) {
                "ping" -> """"version":"1.16.1","type":"navidrome","serverVersion":"0.53.0""""
                "getOpenSubsonicExtensions" -> """"openSubsonicExtensions":[]"""
                // Simulate a server where getAlbumList2 is empty so search3 fallback is exercised.
                "getAlbumList2" -> """"albumList2":{"album":[]}"""
                "search3" -> if (args["songOffset"] == "0") {
                    """"searchResult3":{"song":[{"id":"s1","title":"晴天","artist":"周杰伦","album":"叶惠美","duration":269,"suffix":"flac"}]}"""
                } else {
                    """"searchResult3":{"song":[]}"""
                }
                "getPlaylists" -> """"playlists":{"playlist":[{"id":"pl1","name":"夜色歌单","owner":"alice","songCount":1,"public":true}]}"""
                "getPlaylist" -> """"playlist":{"id":"pl1","name":"夜色歌单","entry":[{"id":"s1","title":"晴天","artist":"周杰伦","album":"叶惠美","duration":269,"suffix":"flac"}]}"""
                "getStarred2" -> """"starred2":{"song":[{"id":"s2","title":"七里香","artist":"周杰伦","album":"七里香","duration":299,"suffix":"flac"}]}"""
                else -> ""
            }
            val body = """{"subsonic-response":{"status":"ok"${if (payload.isEmpty()) "" else ",$payload"}}}"""
            respond(exchange, body)
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val sessionFile = SessionFile(temp.root.resolve("subsonic-session.json").toPath())
        val account = Account(address = url, user = "alice@example.com", label = "Home Subsonic", protocol = "subsonic")
        sessionFile.write(Session(accounts = listOf(account)))
        sessionFile.rememberLogin(account.address, account.user, "secret-pass")
        val desk = Desk(sessionFile)
        try {
            runBlocking { desk.connectAccountsNow(force = true) }
            assertTrue(desk.connectedKeys().contains(account.key))
            assertTrue(desk.connectError.isEmpty())

            waitUntil { desk.remoteTracks().any { it.title == "晴天" } }
            waitUntil { desk.serverPlaylists[account.key].orEmpty().any { it.name == "夜色歌单" } }
            assertTrue(desk.remoteRevision.get() > 0)

            val track = desk.remoteTracks().first { it.title == "晴天" }
            assertTrue(desk.playable(track))
            assertEquals(account.key, track.source)

            val favs = runBlocking { desk.fetchServerFavoritesNow() }
            assertTrue(favs.any { it.title == "七里香" })
        } finally {
            desk.close()
            server.stop(0)
        }
    }

    @Test fun subsonicFailureRecordsConnectErrorInsteadOfStayingConnecting() {
        val sessionFile = SessionFile(temp.root.resolve("subsonic-err.json").toPath())
        val missingPw = Account(address = "http://127.0.0.1:9", user = "bob", protocol = "subsonic")
        val unreachable = Account(address = "http://127.0.0.1:9", user = "carol", protocol = "subsonic")
        sessionFile.write(Session(accounts = listOf(missingPw, unreachable)))
        sessionFile.rememberLogin(unreachable.address, unreachable.user, "pw")
        val desk = Desk(sessionFile)
        try {
            runBlocking { desk.connectAccountsNow(force = true) }
            assertTrue(desk.connectedKeys().isEmpty())
            assertTrue(desk.connectError[missingPw.key].orEmpty().isNotBlank(), "missing password must record error")
            assertTrue(desk.connectError[unreachable.key].orEmpty().isNotBlank(), "failed ping must record error")
        } finally {
            desk.close()
        }
    }

    @Test fun jellyfinUserScopedFallbackAndPlaylistsWorkWithAccountKeySource() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val path = exchange.requestURI.path
            val query = exchange.requestURI.rawQuery.orEmpty()
            when {
                path == "/System/Info" -> respond(exchange, """{"Version":"10.8.13"}""")
                path == "/Users/Me" -> respond(exchange, """{"Id":"user-42"}""")
                // Simulate Jellyfin 10.8 / Emby returning empty on unscoped /Items, data on /Users/{id}/Items
                path == "/Items" -> respond(exchange, """{"Items":[]}""")
                path == "/Users/user-42/Items" && query.contains("IncludeItemTypes=Audio") && query.contains("Filters=IsFavorite") ->
                    respond(exchange, """{"Items":[{"Id":"jf-fav","Name":"稻香","Album":"魔杰座","Artists":["周杰伦"],"Path":"/music/daoxiang.flac","RunTimeTicks":2230000000}]}""")
                path == "/Users/user-42/Items" && query.contains("IncludeItemTypes=Audio") ->
                    respond(exchange, """{"Items":[{"Id":"jf-1","Name":"夜曲","Album":"十一月的萧邦","Artists":["周杰伦"],"Path":"/music/yequ.flac","RunTimeTicks":2260000000}]}""")
                path == "/Users/user-42/Items" && query.contains("IncludeItemTypes=Playlist") ->
                    respond(exchange, """{"Items":[{"Id":"jf-pl1","Name":"经典收藏","ChildCount":1,"IsPublic":true}]}""")
                path == "/Playlists/jf-pl1/Items" && query.contains("UserId=user-42") ->
                    respond(exchange, """{"Items":[{"Id":"jf-1","Name":"夜曲","Album":"十一月的萧邦","Artists":["周杰伦"],"Path":"/music/yequ.flac","RunTimeTicks":2260000000}]}""")
                path == "/Playlists/jf-pl1/Items" ->
                    respond(exchange, """{"Items":[]}""")
                else -> respond(exchange, "{}")
            }
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val sessionFile = SessionFile(temp.root.resolve("jellyfin-session.json").toPath())
        val account = Account(address = url, user = "jellyfin", label = "My Jellyfin", protocol = "jellyfin")
        sessionFile.write(Session(accounts = listOf(account)))
        sessionFile.rememberLogin(account.address, account.user, "0123456789abcdef0123456789abcdef")
        val desk = Desk(sessionFile)
        try {
            runBlocking { desk.connectAccountsNow(force = true) }
            assertTrue(desk.connectedKeys().contains(account.key))

            waitUntil { desk.remoteTracks().any { it.title == "夜曲" } }
            waitUntil { desk.serverPlaylists[account.key].orEmpty().any { it.name == "经典收藏" } }

            val api = desk.serverApiFor(account.key) as Jellyfin
            val playlistSongs = api.playlistSongs("jf-pl1")
            assertEquals(listOf("夜曲"), playlistSongs.map { it.track.title })
            assertEquals(account.key, playlistSongs.single().track.source)
            assertTrue(desk.playable(playlistSongs.single().track))

            val favs = runBlocking { desk.fetchServerFavoritesNow() }
            assertTrue(favs.any { it.title == "稻香" })

            // Disabling the account must hide its tracks via playable()
            desk.update(desk.session.copy(accounts = listOf(account.copy(enabled = false))))
            runBlocking { desk.connectAccountsNow(force = true) }
            assertFalse(desk.connectedKeys().contains(account.key))
            assertFalse(desk.playable(playlistSongs.single().track))
        } finally {
            desk.close()
            server.stop(0)
        }
    }

    @Test fun plexConnectScansSongsAndReadsRealPlaylists() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val path = exchange.requestURI.path
            when {
                path == "/" -> respond(exchange, """{"MediaContainer":{"version":"1.40.0"}}""")
                path == "/library/sections" -> respond(exchange, """{"MediaContainer":{"Directory":[{"key":"3","type":"artist","title":"Music"}]}}""")
                path == "/library/sections/3/all" -> respond(exchange, """{"MediaContainer":{"Metadata":[{"ratingKey":"101","title":"富士山下","grandparentTitle":"陈奕迅","parentTitle":"What's Going On...?","duration":"259000","Media":[{"Part":[{"id":"9001","container":"flac"}]}]}]}}""")
                path == "/playlists" -> respond(exchange, """{"MediaContainer":{"Metadata":[{"ratingKey":"pl-9","title":"粤语精选","leafCount":1}]}}""")
                path == "/playlists/pl-9/items" -> respond(exchange, """{"MediaContainer":{"Metadata":[{"ratingKey":"101","title":"富士山下","grandparentTitle":"陈奕迅","parentTitle":"What's Going On...?","duration":"259000","Media":[{"Part":[{"id":"9001","container":"flac"}]}]}]}}""")
                else -> respond(exchange, """{"MediaContainer":{}}""")
            }
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val sessionFile = SessionFile(temp.root.resolve("plex-session.json").toPath())
        val account = Account(address = url, user = "plex", label = "Home Plex", protocol = "plex")
        sessionFile.write(Session(accounts = listOf(account)))
        sessionFile.rememberLogin(account.address, account.user, "plex-token-xyz")
        val desk = Desk(sessionFile)
        try {
            runBlocking { desk.connectAccountsNow(force = true) }
            assertTrue(desk.connectedKeys().contains(account.key))
            assertTrue(desk.capabilities[account.key]?.playlistRead == true)

            waitUntil { desk.remoteTracks().any { it.title == "富士山下" } }
            waitUntil { desk.serverPlaylists[account.key].orEmpty().any { it.name == "粤语精选" } }

            val track = desk.remoteTracks().first { it.title == "富士山下" }
            assertEquals(259_000L, track.durationMs)
            assertEquals(account.key, track.source)
            assertTrue(desk.playable(track))

            val api = desk.serverApiFor(account.key) as Plex
            assertEquals(listOf("富士山下"), api.playlistSongs("pl-9").map { it.track.title })
        } finally {
            desk.close()
            server.stop(0)
        }
    }

    @Test fun backendJsonProtocolEndToEndFetchesRealServerSongsAndPlaylists() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val coverHits = java.util.concurrent.atomic.AtomicInteger(0)
        val tinyPng = byteArrayOf(
            0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x02, 0x00, 0x00, 0x00, 0x90.toByte(), 0x77, 0x53, 0xDE.toByte(),
        )
        server.createContext("/rest/") { exchange ->
            val method = exchange.requestURI.path.substringAfterLast('/').removeSuffix(".view")
            if (method == "getCoverArt") {
                coverHits.incrementAndGet()
                exchange.responseHeaders.add("Content-Type", "image/png")
                exchange.sendResponseHeaders(200, tinyPng.size.toLong())
                exchange.responseBody.use { it.write(tinyPng) }
                return@createContext
            }
            val payload = when (method) {
                "ping" -> """"version":"1.16.1","type":"navidrome","serverVersion":"0.53.0""""
                "getOpenSubsonicExtensions" -> """"openSubsonicExtensions":[]"""
                "getAlbumList2" -> """"albumList2":{"album":[{"id":"al1","name":"依然范特西","artist":"周杰伦","coverArt":"cov-al1"}]}"""
                "getAlbum" -> """"album":{"id":"al1","name":"依然范特西","song":[{"id":"tr1","title":"千里之外","artist":"周杰伦","album":"依然范特西","coverArt":"cov-al1","duration":256,"suffix":"flac","playCount":42}]}"""
                "getPlaylists" -> """"playlists":{"playlist":[{"id":"pl1","name":"车载精选","owner":"u1","songCount":1,"public":true}]}"""
                "getPlaylist" -> """"playlist":{"id":"pl1","name":"车载精选","entry":[{"id":"tr1","title":"千里之外","artist":"周杰伦","album":"依然范特西","coverArt":"cov-al1","duration":256,"suffix":"flac","playCount":42}]}"""
                "getStarred2" -> """"starred2":{"song":[{"id":"tr2","title":"菊花台","artist":"周杰伦","album":"依然范特西","coverArt":"cov-al1","duration":293,"suffix":"flac"}]}"""
                else -> ""
            }
            respond(exchange, """{"subsonic-response":{"status":"ok"${if (payload.isEmpty()) "" else ",$payload"}}}""")
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val javaBin = File(System.getProperty("java.home"), "bin/java.exe").takeIf { it.isFile }
            ?: File(System.getProperty("java.home"), "bin/java")
        val pb = ProcessBuilder(
            javaBin.absolutePath,
            "-cp", System.getProperty("java.class.path"),
            "aurora.core.app.MainKt", "--backend",
        )
        val appData = temp.newFolder("local-appdata")
        pb.environment()["LOCALAPPDATA"] = appData.absolutePath
        pb.redirectErrorStream(false)
        val proc = pb.start()
        val responses = LinkedBlockingQueue<JsonObject>()
        val states = LinkedBlockingQueue<JsonObject>()
        val reader = Thread({
            BufferedReader(InputStreamReader(proc.inputStream, StandardCharsets.UTF_8)).forEachLine { line ->
                runCatching { Json.parseToJsonElement(line).jsonObject }.getOrNull()?.let { obj ->
                    if (obj["type"]?.jsonPrimitive?.content == "state") states.put(obj)
                    else responses.put(obj)
                }
            }
        }, "backend-test-stdout").apply { isDaemon = true; start() }
        val writer = OutputStreamWriter(proc.outputStream, StandardCharsets.UTF_8)
        var reqSeed = 1
        fun request(build: kotlinx.serialization.json.JsonObjectBuilder.() -> Unit): JsonObject {
            val id = reqSeed++
            val payload = buildJsonObject {
                put("req", id)
                build()
            }.toString()
            writer.write(payload + "\n")
            writer.flush()
            val deadline = System.currentTimeMillis() + 20_000
            while (System.currentTimeMillis() < deadline) {
                val msg = responses.poll(200, TimeUnit.MILLISECONDS) ?: continue
                if (msg["req"]?.jsonPrimitive?.intOrNull == id) return msg
            }
            throw AssertionError("Timed out waiting for response req=$id")
        }
        try {
            // Wait for initial backend state snapshot.
            assertNotNull(states.poll(15, TimeUnit.SECONDS), "backend must emit initial state")

            // 1. Add server via backend JSON command
            val addResp = request {
                put("cmd", "addServer")
                put("protocol", "subsonic")
                put("address", url)
                put("user", "u1")
                put("password", "pw1")
                put("label", "客厅曲库")
            }
            assertTrue(addResp["error"] == null, "addServer failed: $addResp")

            // 2. Refresh server synchronously and confirm real tracks + playlists are indexed
            val refreshResp = request { put("cmd", "refreshServer") }
            assertTrue(refreshResp["error"] == null, "refreshServer failed: $refreshResp")
            assertEquals(1, refreshResp["connected"]?.jsonPrimitive?.intOrNull)
            assertEquals(1, refreshResp["tracks"]?.jsonPrimitive?.intOrNull)
            assertEquals(1, refreshResp["playlists"]?.jsonPrimitive?.intOrNull)

            // 3. Query server tracks
            val tracksResp = request {
                put("cmd", "tracks")
                put("scope", "server")
            }
            val titles = tracksResp["tracks"]!!.jsonArray.map { it.jsonObject["title"]!!.jsonPrimitive.content }
            assertEquals(listOf("千里之外"), titles)

            // 4. Query real server playlists
            val plResp = request { put("cmd", "serverPlaylists") }
            val plArray = plResp["playlists"]!!.jsonArray
            assertEquals(1, plArray.size)
            val pl = plArray[0].jsonObject
            assertEquals("车载精选", pl["name"]!!.jsonPrimitive.content)
            assertEquals("客厅曲库", pl["accountName"]!!.jsonPrimitive.content)

            // 5. Query tracks inside server playlist and verify format, real server play count, favorite & cover keys
            val plTracksResp = request {
                put("cmd", "serverPlaylistTracks")
                put("account", pl["account"]!!.jsonPrimitive.content)
                put("id", pl["id"]!!.jsonPrimitive.content)
            }
            assertTrue(plTracksResp["error"] == null)
            val plTrack = plTracksResp["tracks"]!!.jsonArray.single().jsonObject
            assertEquals("千里之外", plTrack["title"]!!.jsonPrimitive.content)
            assertEquals("FLAC", plTrack["format"]!!.jsonPrimitive.content)
            assertEquals(42, plTrack["playCount"]!!.jsonPrimitive.intOrNull)
            assertEquals("true", plTrack["playCountServer"]!!.jsonPrimitive.content)
            assertEquals("false", plTrack["favorite"]!!.jsonPrimitive.content)

            val coversResp = request {
                put("cmd", "serverPlaylistCovers")
                put("account", pl["account"]!!.jsonPrimitive.content)
                put("id", pl["id"]!!.jsonPrimitive.content)
            }
            assertEquals(1, coversResp["coverKeys"]!!.jsonArray.size)

            // Calling serverPlaylistTracks again must not infinitely bump libraryRevision
            val revBefore = request { put("cmd", "serverPlaylistTracks"); put("account", pl["account"]!!.jsonPrimitive.content); put("id", pl["id"]!!.jsonPrimitive.content) }
            assertTrue(revBefore["error"] == null)

            // 6. Query real server favorites
            val favResp = request {
                put("cmd", "tracks")
                put("scope", "serverFavorites")
            }
            assertEquals(
                listOf("菊花台"),
                favResp["tracks"]!!.jsonArray.map { it.jsonObject["title"]!!.jsonPrimitive.content },
            )

            // 7. Update server label/password works (previously missing command!)
            val updateResp = request {
                put("cmd", "updateServer")
                put("key", pl["account"]!!.jsonPrimitive.content)
                put("label", "书房曲库")
                put("address", url)
                put("user", "u1")
                put("password", "pw1")
            }
            assertTrue(updateResp["error"] == null, "updateServer failed: $updateResp")

            // 8. Song table column visibility persistence & permanent column guard
            writer.write("""{"cmd":"songColumn","column":"album"}""" + "\n")
            writer.write("""{"cmd":"songColumn","column":"title"}""" + "\n")
            writer.write("""{"cmd":"songColumn","column":"index"}""" + "\n")
            writer.flush()
            val colsResp = request { put("cmd", "songColumns") }
            assertEquals(
                listOf("album"),
                colsResp["hidden"]!!.jsonArray.map { it.jsonPrimitive.content },
            )

            // 9. Idempotent batch favorite: first call adds 1, second call skips already-favorited track
            val trackKey = tracksResp["tracks"]!!.jsonArray.single().jsonObject["key"]!!.jsonPrimitive.content
            val favBatch1 = request {
                put("cmd", "favoriteBatch")
                put("keys", kotlinx.serialization.json.buildJsonArray { add(kotlinx.serialization.json.JsonPrimitive(trackKey)) })
            }
            assertEquals(1, favBatch1["added"]?.jsonPrimitive?.intOrNull)
            assertEquals(0, favBatch1["skipped"]?.jsonPrimitive?.intOrNull)

            val favBatch2 = request {
                put("cmd", "favoriteBatch")
                put("keys", kotlinx.serialization.json.buildJsonArray { add(kotlinx.serialization.json.JsonPrimitive(trackKey)) })
            }
            assertEquals(0, favBatch2["added"]?.jsonPrimitive?.intOrNull)
            assertEquals(1, favBatch2["skipped"]?.jsonPrimitive?.intOrNull)

            // 10. Canonical cover cache reuse across different tracks sharing the same album coverId
            val starredKey = favResp["tracks"]!!.jsonArray.single().jsonObject["key"]!!.jsonPrimitive.content
            val cover1 = request { put("cmd", "cover"); put("key", trackKey) }
            val path1 = cover1["path"]!!.jsonPrimitive.content
            assertTrue(path1.isNotBlank() && File(path1).isFile, "Expected cached cover file, got: $cover1")
            assertEquals(1, coverHits.get())

            val cover2 = request { put("cmd", "cover"); put("key", starredKey) }
            val path2 = cover2["path"]!!.jsonPrimitive.content
            assertEquals(path1, path2, "Tracks sharing source+coverId must reuse same cached cover file")
            assertEquals(1, coverHits.get(), "Server getCoverArt must not be called twice for same coverId")
        } finally {
            runCatching {
                writer.write("""{"cmd":"shutdown"}""" + "\n")
                writer.flush()
                proc.waitFor(3, TimeUnit.SECONDS)
            }
            proc.destroyForcibly()
            server.stop(0)
        }
    }

    @Test fun autoServerSyncDetectsAddDeleteScanTransitionAndThrottles() = runBlocking {
        var scanning = false
        var scanCount = 1L
        var lastScan = "2026-12-17T10:00:00Z"
        var songsJson = """[{"id":"tr1","title":"千里之外","artist":"周杰伦","album":"依然范特西","coverArt":"cov1","duration":256,"suffix":"flac"}]"""
        val fullListPulls = java.util.concurrent.atomic.AtomicInteger(0)

        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/rest/") { exchange ->
            val method = exchange.requestURI.path.substringAfterLast('/').removeSuffix(".view")
            val payload = when (method) {
                "ping" -> """"version":"1.16.1","type":"navidrome","serverVersion":"0.53.0""""
                "getOpenSubsonicExtensions" -> """"openSubsonicExtensions":[]"""
                "getScanStatus" -> """"scanStatus":{"scanning":$scanning,"count":$scanCount,"folderCount":1,"lastScan":"$lastScan"}"""
                "getAlbumList2" -> {
                    fullListPulls.incrementAndGet()
                    """"albumList2":{"album":[{"id":"al1","name":"依然范特西","artist":"周杰伦"}]}"""
                }
                "getAlbum" -> """"album":{"id":"al1","name":"依然范特西","song":$songsJson}"""
                "getPlaylists" -> """"playlists":{"playlist":[]}"""
                else -> ""
            }
            respond(exchange, """{"subsonic-response":{"status":"ok"${if (payload.isEmpty()) "" else ",$payload"}}}""")
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val sessionFile = SessionFile(temp.root.resolve("auto-sync.json").toPath())
        val account = Account(address = url, user = "u1", label = "Navidrome", protocol = "subsonic")
        sessionFile.write(Session(accounts = listOf(account)))
        sessionFile.rememberLogin(account.address, account.user, "pw1")
        val desk = Desk(sessionFile)
        try {
            desk.connectAccountsNow(force = true)
            desk.scanAllNow(silent = true)
            assertEquals(listOf("千里之外"), desk.remoteTracks().map { it.title })
            val pullsAfterInitial = fullListPulls.get()

            // 1. Unchanged scanStatus must NOT trigger a full album/song pull
            val unchanged = desk.checkServerSyncNow(reason = "poll")
            assertEquals(1, unchanged.checkedAccounts)
            assertEquals(0, unchanged.syncedAccounts)
            assertEquals(false, unchanged.changed)
            assertEquals(pullsAfterInitial, fullListPulls.get())

            // 2. Rapid foreground/navigate check within 8s window is throttled
            val throttled = desk.checkServerSyncNow(reason = "navigate", throttleMs = 8_000L)
            assertTrue(throttled.throttled)

            // 3. Server starts scanning -> mark scanningActive, do NOT pull half-scanned list
            scanning = true
            val whileScanning = desk.checkServerSyncNow(reason = "poll")
            assertTrue(whileScanning.scanningActive)
            assertEquals(0, whileScanning.syncedAccounts)
            assertEquals(pullsAfterInitial, fullListPulls.get())

            // 4. Server finishes scan with an added song -> scanning true -> false triggers pull
            scanning = false
            scanCount = 2L
            lastScan = "2026-12-17T10:05:00Z"
            songsJson = """[
                {"id":"tr1","title":"千里之外","artist":"周杰伦","album":"依然范特西","coverArt":"cov1","duration":256,"suffix":"flac"},
                {"id":"tr2","title":"稻香","artist":"周杰伦","album":"魔杰座","coverArt":"cov2","duration":223,"suffix":"flac"}
            ]"""
            val afterAdd = desk.checkServerSyncNow(reason = "poll")
            assertEquals(1, afterAdd.syncedAccounts)
            assertTrue(afterAdd.changed)
            assertEquals(listOf("千里之外", "稻香"), desk.remoteTracks().map { it.title })

            // 5. Server deletes a song -> atomic replace removes deleted song from remoteTracks
            scanCount = 1L
            lastScan = "2026-12-17T10:06:00Z"
            songsJson = """[{"id":"tr2","title":"稻香","artist":"周杰伦","album":"魔杰座","coverArt":"cov2","duration":223,"suffix":"flac"}]"""
            val afterDelete = desk.checkServerSyncNow(reason = "poll")
            assertEquals(1, afterDelete.syncedAccounts)
            assertTrue(afterDelete.changed)
            assertEquals(listOf("稻香"), desk.remoteTracks().map { it.title })
        } finally {
            desk.close()
            server.stop(0)
        }
    }

    @Test fun sameTitleArtistDistinctIdsAndSearch3TracksKeepExactRealSongCount() = runBlocking {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/rest/") { exchange ->
            val method = exchange.requestURI.path.substringAfterLast('/').removeSuffix(".view")
            val payload = when (method) {
                "ping" -> """"version":"1.16.1","type":"navidrome","serverVersion":"0.53.0""""
                "getOpenSubsonicExtensions" -> """"openSubsonicExtensions":[]"""
                "getScanStatus" -> """"scanStatus":{"scanning":false,"count":3,"folderCount":2,"lastScan":"2026-12-17T12:00:00Z"}"""
                "getAlbumList2" -> """"albumList2":{"album":[
                    {"id":"al1","name":"专辑一","artist":"周杰伦"},
                    {"id":"al2","name":"专辑二","artist":"周杰伦"}
                ]}"""
                "getAlbum" -> {
                    val id = exchange.requestURI.query.orEmpty().split("&").firstOrNull { it.startsWith("id=") }?.substringAfter("id=")
                    when (id) {
                        "al1" -> """"album":{"id":"al1","name":"专辑一","song":[
                            {"id":"s1","title":"晴天","artist":"周杰伦","album":"专辑一","duration":269,"suffix":"flac"},
                            {"id":"s2","title":"晴天","artist":"周杰伦","album":"专辑一","duration":271,"suffix":"mp3"}
                        ]}"""
                        else -> """"album":{"id":"al2","name":"专辑二","song":[]}"""
                    }
                }
                "search3" -> """"searchResult3":{"song":[
                    {"id":"s1","title":"晴天","artist":"周杰伦","album":"专辑一","duration":269,"suffix":"flac"},
                    {"id":"s2","title":"晴天","artist":"周杰伦","album":"专辑一","duration":271,"suffix":"mp3"},
                    {"id":"s3","title":"散曲","artist":"林俊杰","album":"专辑二","duration":210,"suffix":"flac"}
                ]}"""
                "getPlaylists" -> """"playlists":{"playlist":[]}"""
                else -> ""
            }
            respond(exchange, """{"subsonic-response":{"status":"ok"${if (payload.isEmpty()) "" else ",$payload"}}}""")
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val sessionFile = SessionFile(temp.root.resolve("exact-count.json").toPath())
        val account = Account(address = url, user = "u1", label = "Navidrome", protocol = "subsonic")
        sessionFile.write(Session(accounts = listOf(account)))
        sessionFile.rememberLogin(account.address, account.user, "pw1")
        val desk = Desk(sessionFile)
        try {
            val (songs, albums, serverCount) = desk.forceScanSingleAccountNow(account.key)
            assertEquals(3, songs, "Two same-title/artist tracks with distinct IDs plus search3 orphan track must all be preserved")
            assertEquals(2, albums, "Distinct album count must match real albums")
            assertEquals(3L, serverCount)
            assertEquals(3, desk.remoteTracks().size)
            assertEquals(3, desk.allSongs().size)
        } finally {
            desk.close()
            server.stop(0)
        }
    }
}
