package aurora

import com.sun.net.httpserver.HttpServer
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.nio.file.Files
import java.nio.file.attribute.FileTime
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import kotlin.test.assertEquals
import kotlin.test.assertNotEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*

class AudioCacheTest {
    @get:Rule val temp = TemporaryFolder()

    private fun cache(): AudioCache = AudioCache(temp.newFolder("audio-cache").toPath())

    @Test fun cacheSettingsDefaultsMatchTheRequestedPolicy() {
        val s = Session()
        assertTrue(s.playbackCache)
        assertEquals(2048, s.cacheLimitMb)
        assertEquals(168, s.cacheRetentionHours)
        assertEquals("", s.cacheDirectory)
    }

    @Test fun cacheKeySeparatesServerAccountAndQuality() {
        val a = Track("song-1", "Title", "Artist", source = "https://server#account-a")
        val b = a.copy(source = "https://server#account-b")
        val cache = cache()
        assertNotEquals(cache.cacheKey(a, 0, "opus"), cache.cacheKey(b, 0, "opus"))
        assertNotEquals(cache.cacheKey(a, 0, "opus"), cache.cacheKey(a, 320, "mp3"))
        assertEquals(cache.cacheKey(a, 0, "opus"), cache.cacheKey(a, 0, "flac"), "raw quality cache key must ignore inactive transcode format")
    }

    @Test fun backgroundCacheStoresExactBytes() = runBlocking {
        val bytes = ByteArray(256 * 1024) { (it * 31).toByte() }
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
        }
        server.start()
        val cache = cache()
        val song = Track("song-1", "Title", "Artist", source = "http://server#acct")
        try {
            cache.cacheInBackground(
                CoroutineScope(Dispatchers.IO), song,
                "http://127.0.0.1:${server.address.port}/audio", 0, "opus",
            )
            val file = withTimeout(10_000) {
                var found = cache.cachedFile(song, 0, "opus")
                while (found == null) {
                    delay(25)
                    found = cache.cachedFile(song, 0, "opus")
                }
                found
            }
            assertTrue(file.isFile)
            assertTrue(file.readBytes().contentEquals(bytes), "cache must preserve the exact server bytes")
            assertTrue(file.name.endsWith(".audio"), "cache must not look like a local library audio file")
            assertEquals((256 * 1024).toLong(), cache.totalBytes())
        } finally {
            server.stop(0)
        }
    }

    @Test fun cleanupUsesRetentionAndLruButPreservesPlaying() {
        val root = temp.newFolder("audio-cache").toPath()
        val cache = AudioCache(root)
        fun write(name: String, size: Int, ageMs: Long): java.io.File {
            val f = root.resolve(name).toFile()
            f.writeBytes(ByteArray(size))
            Files.setLastModifiedTime(f.toPath(), FileTime.fromMillis(System.currentTimeMillis() - ageMs))
            return f
        }
        val old = write("cache-old.audio", 1000, 10L * 24 * 3_600_000)
        val recent = write("cache-recent.audio", 1000, 0)
        val playing = write("cache-playing.audio", 1000, 10L * 24 * 3_600_000)
        cache.cleanup(limitBytes = 0, retentionHours = 24, preserve = "playing")
        assertTrue(!old.exists(), "expired cache should be removed")
        assertTrue(recent.exists(), "recent cache should remain")
        assertTrue(playing.exists(), "the playing cache must never be removed")

        val lru = write("cache-lru.audio", 1000, 5_000)
        cache.cleanup(limitBytes = 2000, retentionHours = 0, preserve = "playing")
        assertTrue(playing.exists(), "preserved entry remains")
        assertTrue(!lru.exists(), "the least recently used non-playing entry is removed at the limit")
        assertTrue(recent.exists(), "the newest entry remains")
    }

    @Test fun clearKeepsOnlyThePlayingEntry() {
        val root = temp.newFolder("audio-cache").toPath()
        val cache = AudioCache(root)
        val a = root.resolve("cache-a.audio").toFile().apply { writeBytes(ByteArray(10)) }
        val b = root.resolve("cache-b.audio").toFile().apply { writeBytes(ByteArray(10)) }
        val complete = root.resolve("normal-file.audio").toFile().apply { writeBytes(ByteArray(10)) }
        cache.clear("a")
        assertTrue(a.exists())
        assertTrue(!b.exists())
        assertTrue(!complete.exists())
    }

    @Test fun truncatedContentLengthIsNeverPromoted() = runBlocking {
        val server = ServerSocket(0, 1, java.net.InetAddress.getByName("127.0.0.1"))
        val served = CountDownLatch(1)
        val worker = thread(isDaemon = true) {
            try {
                server.accept().use { sock ->
                    val input = sock.getInputStream().bufferedReader()
                    while (true) {
                        val line = input.readLine() ?: break
                        if (line.isEmpty()) break
                    }
                    val out = sock.getOutputStream()
                    val headers = "HTTP/1.1 200 OK\r\nContent-Length: 65536\r\nConnection: close\r\n\r\n"
                    out.write(headers.toByteArray(Charsets.US_ASCII))
                    out.write(ByteArray(4096) { 0x2A })
                    out.flush()
                }
            } finally {
                served.countDown()
            }
        }
        val cache = cache()
        val song = Track("song-trunc", "Truncated", "Artist", source = "http://server#acct")
        try {
            cache.cacheInBackground(
                CoroutineScope(Dispatchers.IO), song,
                "http://127.0.0.1:${server.localPort}/audio", 0, "flac",
            )
            assertTrue(served.await(5, TimeUnit.SECONDS))
            delay(300)
            assertNull(cache.cachedFile(song, 0, "flac"), "truncated response must never be promoted to .audio")
            val files = Files.list(cache.root).use { it.toList() }
            assertTrue(files.isEmpty(), "partial file must be cleaned up after truncation: $files")
        } finally {
            server.close()
            worker.join(2000)
        }
    }

    @Test fun chunkedCompleteResponseIsPromoted() = runBlocking {
        val bytes = ByteArray(96 * 1024) { (it * 17).toByte() }
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            // 0 signals chunked transfer encoding with no Content-Length header.
            exchange.sendResponseHeaders(200, 0)
            exchange.responseBody.use { it.write(bytes) }
        }
        server.start()
        val cache = cache()
        val song = Track("song-chunked-ok", "Chunked", "Artist", source = "http://server#acct")
        try {
            cache.cacheInBackground(
                CoroutineScope(Dispatchers.IO), song,
                "http://127.0.0.1:${server.address.port}/audio", 0, "flac",
            )
            val file = withTimeout(10_000) {
                var found = cache.cachedFile(song, 0, "flac")
                while (found == null) {
                    delay(25)
                    found = cache.cachedFile(song, 0, "flac")
                }
                found
            }
            assertTrue(file.readBytes().contentEquals(bytes))
        } finally {
            server.stop(0)
        }
    }

    @Test fun truncatedChunkedResponseIsNeverPromoted() = runBlocking {
        val server = ServerSocket(0, 1, java.net.InetAddress.getByName("127.0.0.1"))
        val served = CountDownLatch(1)
        val worker = thread(isDaemon = true) {
            try {
                server.accept().use { sock ->
                    val input = sock.getInputStream().bufferedReader()
                    while (true) {
                        val line = input.readLine() ?: break
                        if (line.isEmpty()) break
                    }
                    val out = sock.getOutputStream()
                    val headers = "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n1000\r\n"
                    out.write(headers.toByteArray(Charsets.US_ASCII))
                    out.write(ByteArray(512) { 0x11 })
                    out.flush()
                }
            } finally {
                served.countDown()
            }
        }
        val cache = cache()
        val song = Track("song-chunked-trunc", "ChunkedTrunc", "Artist", source = "http://server#acct")
        try {
            cache.cacheInBackground(
                CoroutineScope(Dispatchers.IO), song,
                "http://127.0.0.1:${server.localPort}/audio", 0, "flac",
            )
            assertTrue(served.await(5, TimeUnit.SECONDS))
            delay(300)
            assertNull(cache.cachedFile(song, 0, "flac"), "truncated chunked stream must never be promoted")
            val files = Files.list(cache.root).use { it.toList() }
            assertTrue(files.isEmpty(), "partial chunked file must be deleted: $files")
        } finally {
            server.close()
            worker.join(2000)
        }
    }

    @Test fun cancelInFlightAbortsStalledStreamAndCleansPart() = runBlocking {
        val server = ServerSocket(0, 1, java.net.InetAddress.getByName("127.0.0.1"))
        val started = CountDownLatch(1)
        val release = CountDownLatch(1)
        val worker = thread(isDaemon = true) {
            try {
                server.accept().use { sock ->
                    val input = sock.getInputStream().bufferedReader()
                    while (true) {
                        val line = input.readLine() ?: break
                        if (line.isEmpty()) break
                    }
                    val out = sock.getOutputStream()
                    val headers = "HTTP/1.1 200 OK\r\nContent-Length: 1048576\r\n\r\n"
                    out.write(headers.toByteArray(Charsets.US_ASCII))
                    out.write(ByteArray(4096) { 0x55 })
                    out.flush()
                    started.countDown()
                    release.await(5, TimeUnit.SECONDS)
                }
            } catch (_: Exception) {
                started.countDown()
            }
        }
        val cache = cache()
        val song = Track("song-stall", "Stall", "Artist", source = "http://server#acct")
        try {
            cache.cacheInBackground(
                CoroutineScope(Dispatchers.IO), song,
                "http://127.0.0.1:${server.localPort}/audio", 0, "flac",
            )
            assertTrue(started.await(5, TimeUnit.SECONDS))
            delay(100)
            cache.cancelInFlight()
            delay(250)
            assertNull(cache.cachedFile(song, 0, "flac"))
            val files = Files.list(cache.root).use { it.toList() }
            assertTrue(files.isEmpty(), "cancelled download must delete its .part file: $files")
        } finally {
            release.countDown()
            server.close()
            worker.join(2000)
        }
    }
}
