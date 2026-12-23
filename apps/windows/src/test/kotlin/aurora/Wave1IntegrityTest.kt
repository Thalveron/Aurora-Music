package aurora

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.net.InetSocketAddress
import java.net.URLDecoder
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertNull
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Targeted regression tests for Wave 1 backend fixes:
 * - P0-05: Desk.outputEvidence() and Desk.close() external lifecycle boundary safety.
 * - P0-06: Subsonic / Jellyfin / Plex scan failures throw instead of wiping cached remote index,
 *          and Jellyfin pagination is not truncated at 5,000 tracks.
 */
class Wave1IntegrityTest {
    @get:Rule val temp = TemporaryFolder()

    private fun respond(exchange: HttpExchange, body: String, code: Int = 200) {
        val bytes = body.toByteArray(Charsets.UTF_8)
        exchange.sendResponseHeaders(code, bytes.size.toLong())
        exchange.responseBody.use { it.write(bytes) }
    }

    @Test fun subsonicMidScanFailureThrowsAndPreservesCachedIndex() = runBlocking {
        val failSecondPage = AtomicBoolean(false)
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/rest/") { exchange ->
            val method = exchange.requestURI.path.substringAfterLast('/').removeSuffix(".view")
            val args = exchange.requestURI.rawQuery.orEmpty().split('&').filter(String::isNotEmpty)
                .associate { it.substringBefore('=') to URLDecoder.decode(it.substringAfter('='), Charsets.UTF_8) }
            when (method) {
                "ping" -> respond(exchange, """{"subsonic-response":{"status":"ok","version":"1.16.1","type":"navidrome"}}""")
                "getOpenSubsonicExtensions" -> respond(exchange, """{"subsonic-response":{"status":"ok","openSubsonicExtensions":[]}}""")
                "search3" -> {
                    val offset = args["songOffset"]?.toIntOrNull() ?: 0
                    if (offset == 0) {
                        val items = (1..500).joinToString(",") { i ->
                            """{"id":"s$i","title":"Song $i","artist":"Artist","album":"Album","duration":180,"suffix":"flac"}"""
                        }
                        respond(exchange, """{"subsonic-response":{"status":"ok","searchResult3":{"song":[$items]}}}""")
                    } else if (failSecondPage.get()) {
                        respond(exchange, "Bad Gateway", 502)
                    } else {
                        val items = (501..505).joinToString(",") { i ->
                            """{"id":"s$i","title":"Song $i","artist":"Artist","album":"Album","duration":180,"suffix":"flac"}"""
                        }
                        respond(exchange, """{"subsonic-response":{"status":"ok","searchResult3":{"song":[$items]}}}""")
                    }
                }
                else -> respond(exchange, """{"subsonic-response":{"status":"ok"}}""")
            }
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val sessionFile = SessionFile(temp.root.resolve("subsonic-wave1.json").toPath())
        val account = Account(address = url, user = "alice", label = "Sub", protocol = "subsonic")
        sessionFile.write(Session(accounts = listOf(account)))
        sessionFile.rememberLogin(account.address, account.user, "pw")
        val desk = Desk(sessionFile)
        try {
            desk.connectAccountsNow(force = true)
            val first = desk.scanAccountNow(account.key, silent = true)
            assertEquals(505, first.size)
            assertEquals(505, desk.remoteTracks().size)

            failSecondPage.set(true)
            val api = Subsonic(url, "alice", "pw", sourceKey = account.key)
            assertFailsWith<Exception> { api.allSongs() }

            val second = desk.scanAccountNow(account.key, silent = true)
            assertTrue(second.isEmpty())
            assertEquals(505, desk.remoteTracks().size, "mid-scan failure must not wipe cached Subsonic library")
        } finally {
            desk.close()
            server.stop(0)
        }
    }

    @Test fun jellyfinSongsExceed5000AndMidScanFailurePreservesCache() = runBlocking {
        val failOnOffset = AtomicInteger(-1)
        val totalSongs = 5250
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val path = exchange.requestURI.path
            val args = exchange.requestURI.rawQuery.orEmpty().split('&').filter(String::isNotEmpty)
                .associate { it.substringBefore('=') to URLDecoder.decode(it.substringAfter('='), Charsets.UTF_8) }
            when {
                path.endsWith("/System/Info/Public") || path.endsWith("/System/Info") ->
                    respond(exchange, """{"Version":"10.9.0","ServerName":"TestJF"}""")
                path.endsWith("/Items") -> {
                    val start = args["StartIndex"]?.toIntOrNull() ?: 0
                    val limit = args["Limit"]?.toIntOrNull() ?: 500
                    if (failOnOffset.get() in 0..start) {
                        respond(exchange, "Upstream timeout", 504)
                        return@createContext
                    }
                    val end = minOf(start + limit, totalSongs)
                    val items = if (start < totalSongs) {
                        (start until end).joinToString(",") { idx ->
                            """{"Id":"jf-$idx","Name":"Track $idx","Artists":["Artist"],"Album":"Alb","RunTimeTicks":1800000000}"""
                        }
                    } else ""
                    respond(exchange, """{"Items":[$items],"TotalRecordCount":$totalSongs}""")
                }
                else -> respond(exchange, "Not found", 404)
            }
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val sessionFile = SessionFile(temp.root.resolve("jellyfin-wave1.json").toPath())
        val account = Account(address = url, user = "jf", label = "JF", protocol = "jellyfin")
        sessionFile.write(Session(accounts = listOf(account)))
        sessionFile.rememberLogin(account.address, account.user, "tok")
        val desk = Desk(sessionFile)
        try {
            desk.connectAccountsNow(force = true)
            val first = desk.scanAccountNow(account.key, silent = true)
            assertEquals(totalSongs, first.size, "Jellyfin scan must not truncate at 5,000 songs")
            assertEquals(totalSongs, desk.remoteTracks().size)

            failOnOffset.set(1000)
            val api = Jellyfin(url, "tok", sourceKey = account.key)
            assertFailsWith<Exception> { api.songs() }

            val second = desk.scanAccountNow(account.key, silent = true)
            assertTrue(second.isEmpty())
            assertEquals(totalSongs, desk.remoteTracks().size, "mid-scan failure must preserve cached Jellyfin library")
        } finally {
            desk.close()
            server.stop(0)
        }
    }

    @Test fun plexSectionsFailureThrowsAndPreservesCachedIndex() = runBlocking {
        val failSections = AtomicBoolean(false)
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val path = exchange.requestURI.path
            when {
                path == "/" -> respond(exchange, """{"MediaContainer":{"version":"1.40.0"}}""")
                path == "/library/sections" -> {
                    if (failSections.get()) {
                        respond(exchange, "Service Unavailable", 503)
                    } else {
                        respond(exchange, """{"MediaContainer":{"Directory":[{"key":"1","type":"artist","title":"Music"}]}}""")
                    }
                }
                path == "/library/sections/1/all" -> {
                    respond(
                        exchange,
                        """{"MediaContainer":{"Metadata":[
                            {"ratingKey":"10","title":"Track A","grandparentTitle":"Art","parentTitle":"Alb","duration":200000,"Media":[{"Part":[{"id":"p10"}]}]},
                            {"ratingKey":"11","title":"Track B","grandparentTitle":"Art","parentTitle":"Alb","duration":210000,"Media":[{"Part":[{"id":"p11"}]}]}
                        ]}}""",
                    )
                }
                else -> respond(exchange, "Not found", 404)
            }
        }
        server.start()
        val url = "http://127.0.0.1:${server.address.port}"
        val sessionFile = SessionFile(temp.root.resolve("plex-wave1.json").toPath())
        val account = Account(address = url, user = "px", label = "Plex", protocol = "plex")
        sessionFile.write(Session(accounts = listOf(account)))
        sessionFile.rememberLogin(account.address, account.user, "plex-token")
        val desk = Desk(sessionFile)
        try {
            desk.connectAccountsNow(force = true)
            val first = desk.scanAccountNow(account.key, silent = true)
            assertEquals(2, first.size)
            assertEquals(2, desk.remoteTracks().size)

            failSections.set(true)
            val api = Plex(url, "plex-token", sourceKey = account.key)
            assertFailsWith<Exception> { api.songs() }

            val second = desk.scanAccountNow(account.key, silent = true)
            assertTrue(second.isEmpty())
            assertEquals(2, desk.remoteTracks().size, "Plex sections failure must not wipe cached library")
        } finally {
            desk.close()
            server.stop(0)
        }
    }

    @Test fun deskOutputEvidenceAndCloseConcurrentSafety() {
        val sessionFile = SessionFile(temp.root.resolve("desk-close-wave1.json").toPath())
        val desk = Desk(sessionFile)
        val start = CountDownLatch(1)
        val failure = AtomicReference<Throwable?>(null)
        val readers = (1..4).map {
            thread(isDaemon = true) {
                try {
                    start.await(5, TimeUnit.SECONDS)
                    repeat(200) {
                        val ev = desk.outputEvidence()
                        assertTrue(ev.outputMode in setOf("unknown", "shared", "exclusive"))
                    }
                } catch (t: Throwable) {
                    failure.compareAndSet(null, t)
                }
            }
        }
        start.countDown()
        desk.close()
        // Calling close() a second time must remain idempotent.
        desk.close()
        readers.forEach { it.join(5000) }
        assertNull(failure.get(), "concurrent outputEvidence/close must not throw: ${failure.get()}")
        assertEquals("unknown", desk.outputEvidence().outputMode)
    }
}
