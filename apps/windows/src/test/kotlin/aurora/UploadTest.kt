package aurora

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import java.net.InetSocketAddress
import java.net.URLDecoder
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.util.Base64
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.AfterTest
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * End-to-end upload tests against a real HTTP server that implements the WebDAV methods we
 * use. Nothing is mocked at the transport layer: files are really written and read back.
 */
class UploadTest {
    private val server = FakeDav().start()
    private val root = Files.createTempDirectory("aurora-upload")

    @AfterTest fun stop() {
        server.stop()
        root.toFile().deleteRecursively()
    }

    private fun file(name: String, text: String): java.nio.file.Path =
        root.resolve(name).also { Files.writeString(it, text) }

    private fun config(base: String = "/music") = TransportConfig(kind = "webdav", url = server.url(), user = "fam", basePath = base)
    private fun dav(base: String = "/music") = WebDavConfig(server.url(), "fam", base)

    private fun account(user: String) = Account("http://127.0.0.1:${server.port}", user, label = user)

    @Test fun probeListUploadAndDeleteWork() {
        val client = WebDavClient(dav(), "secret")
        assertTrue(client.probeWrite("/music").ok)
        assertEquals(emptyList(), client.list("/music"))
        val source = file("夜明け.flac", "fake-flac-bytes")
        var last = 0L
        client.upload(source, "/music/夜明け.flac", { last = it }, { false })
        assertEquals(Files.size(source), last)
        assertEquals(listOf("夜明け.flac"), client.list("/music").map { it.name })
        assertEquals("fake-flac-bytes", server.content("/music/夜明け.flac"))
        client.delete("/music/夜明け.flac")
        assertEquals(emptyList(), client.list("/music"))
    }

    @Test fun probeReportsDeniedDirectory() {
        server.denyPrefix = "/readonly"
        val client = WebDavClient(dav("/readonly"), "secret")
        val probe = client.probeWrite("/readonly")
        assertTrue(!probe.ok)
        assertTrue(probe.reason.contains("权限") || probe.reason.contains("401"), probe.reason)
    }

    @Test fun managerWritesFilesAndSkipsDuplicatesAcrossAccounts() = runBlocking {
        val source = file("Aurora.flac", "audio-bytes")
        val uploadFile = UploadFile(UploadKind.AUDIO, source, "Aurora.flac")
        val a = account("alice")
        val b = account("bob")
        val targetA = UploadTarget(a, a.address, "/music/inbox", config(), "secret")
        val targetB = UploadTarget(b, b.address, "/music/inbox", config(), "secret")
        val logs = mutableListOf<UploadLogEntry>()
        val refreshed = mutableListOf<String>()
        val manager = UploadManager(record = { logs += it }, refresh = { refreshed += it.key })
        manager.start(listOf(uploadFile), listOf(targetA, targetB), ConflictStrategy.SKIP)
        awaitDone(manager)

        val tasks = manager.tasks.value
        assertEquals(2, tasks.size)
        assertEquals(setOf(UploadStatus.DONE, UploadStatus.SKIPPED), tasks.map { it.status }.toSet())
        assertEquals("audio-bytes", server.content("/music/inbox/Aurora.flac"))
        assertEquals(1, server.fileCount("/music/inbox"))
        assertEquals(2, logs.size)
        assertTrue(refreshed.isNotEmpty())
    }

    @Test fun conflictStrategiesSkipOverwriteAndRename() = runBlocking {
        server.put("/music/existing.flac", "old")
        val source = file("existing.flac", "new-bytes")

        fun managerFor(strategy: ConflictStrategy): UploadManager {
            val a = account("strategy-$strategy")
            val manager = UploadManager()
            manager.start(
                listOf(UploadFile(UploadKind.AUDIO, source, "existing.flac")),
                listOf(UploadTarget(a, a.address, "/music", config(), "secret")),
                strategy,
            )
            return manager
        }

        val skip = managerFor(ConflictStrategy.SKIP); awaitDone(skip)
        assertEquals(UploadStatus.SKIPPED, skip.tasks.value.single().status)
        assertEquals("old", server.content("/music/existing.flac"))

        val overwrite = managerFor(ConflictStrategy.OVERWRITE); awaitDone(overwrite)
        assertEquals(UploadStatus.DONE, overwrite.tasks.value.single().status)
        assertEquals("new-bytes", server.content("/music/existing.flac"))

        server.put("/music/rename.flac", "old")
        val manager = UploadManager()
        manager.start(
            listOf(UploadFile(UploadKind.AUDIO, source, "rename.flac")),
            listOf(UploadTarget(account("rename"), "srv", "/music", config(), "secret")),
            ConflictStrategy.RENAME,
        )
        awaitDone(manager)
        assertEquals(UploadStatus.DONE, manager.tasks.value.single().status)
        assertEquals("old", server.content("/music/rename.flac"))
        assertTrue(server.list("/music").contains("/music/rename (2).flac"), server.list("/music").toString())
    }

    @Test fun managerNotifiesNativeAttachmentForFinishedSidecars() = runBlocking {
        val audio = file("Song.flac", "audio")
        val lyrics = file("Song.lrc", "[00:01.00]word")
        val attached = mutableListOf<Pair<String, String>>()
        val manager = UploadManager(nativeAttach = { _, a, e -> attached += a.remoteName to e.remoteName })
        val a = account("native")
        manager.start(
            listOf(
                UploadFile(UploadKind.AUDIO, audio, "Song.flac", title = "Song", artist = "Singer"),
                UploadFile(UploadKind.LYRICS, lyrics, "Song.lrc", title = "Song", artist = "Singer"),
            ),
            listOf(UploadTarget(a, a.address, "/music/native", config(), "secret")),
            ConflictStrategy.SKIP,
        )
        awaitDone(manager)
        assertEquals(listOf("Song.flac" to "Song.lrc"), attached)
    }

    private suspend fun awaitDone(manager: UploadManager) = withTimeout(15_000) {
        while (manager.tasks.value.any { !it.finished }) delay(20)
    }

    /** Small in-memory WebDAV server: PROPFIND, PUT, DELETE, MKCOL and optional Basic auth. */
    private class FakeDav {
        private val files = ConcurrentHashMap<String, ByteArray>()
        private val dirs = ConcurrentHashMap.newKeySet<String>()
        private val http = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        var denyPrefix: String? = null
        val port get() = http.address.port
        fun url() = "http://127.0.0.1:$port"
        fun start(): FakeDav {
            http.createContext("/") { exchange -> handle(exchange) }
            http.start()
            return this
        }
        fun stop() = http.stop(0)
        fun content(path: String) = files[path]?.toString(StandardCharsets.UTF_8)
        fun fileCount(prefix: String) = files.keys.count { it.startsWith(prefix.trimEnd('/') + "/") }
        fun list(prefix: String) = files.keys.filter { it.startsWith(prefix.trimEnd('/') + "/") }.sorted()
        fun put(path: String, text: String) { files[path] = text.toByteArray() }

        private fun handle(exchange: HttpExchange) {
            try {
                val path = URLDecoder.decode(exchange.requestURI.path, StandardCharsets.UTF_8)
                val denied = denyPrefix?.let { path.startsWith(it) } == true
                if (denied) { respond(exchange, 403, "denied"); return }
                when (exchange.requestMethod.uppercase()) {
                    "PROPFIND" -> propfind(exchange, path)
                    "PUT" -> {
                        val bytes = exchange.requestBody.readBytes()
                        files[path] = bytes
                        respond(exchange, 201, "")
                    }
                    "DELETE" -> { files.remove(path); respond(exchange, 204, "") }
                    "MKCOL" -> { dirs += path; respond(exchange, 201, "") }
                    else -> respond(exchange, 405, "")
                }
            } finally {
                exchange.close()
            }
        }

        private fun propfind(exchange: HttpExchange, dir: String) {
            val base = dir.trimEnd('/')
            val children = files.keys.filter { it.startsWith("$base/") && !it.removePrefix("$base/").contains('/') }
            val xml = buildString {
                append("""<?xml version="1.0" encoding="utf-8"?><D:multistatus xmlns:D="DAV:">""")
                append("""<D:response><D:href>${escape(base)}/</D:href><D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>""")
                for (path in children) {
                    val name = path.substringAfterLast('/')
                    append("""<D:response><D:href>${escape(path)}</D:href><D:propstat><D:prop><D:resourcetype/>""")
                    append("""<D:getcontentlength>${files[path]?.size ?: 0}</D:getcontentlength></D:prop>""")
                    append("""<D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>""")
                }
                append("</D:multistatus>")
            }
            val bytes = xml.toByteArray(StandardCharsets.UTF_8)
            exchange.responseHeaders.add("Content-Type", "application/xml; charset=utf-8")
            exchange.sendResponseHeaders(207, bytes.size.toLong())
            exchange.responseBody.write(bytes)
        }

        private fun escape(value: String) = value.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")

        private fun respond(exchange: HttpExchange, status: Int, text: String) {
            val bytes = text.toByteArray()
            exchange.sendResponseHeaders(status, bytes.size.toLong())
            exchange.responseBody.write(bytes)
        }
    }
}
