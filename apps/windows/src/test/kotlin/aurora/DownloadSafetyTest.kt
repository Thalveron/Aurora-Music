package aurora

import aurora.features.library.downloadMedia
import aurora.features.library.resolveConfiguredDownloadDir
import aurora.features.plugins.PluginManager
import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.nio.file.Files
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

class DownloadSafetyTest {
    @Test
    fun resolveConfiguredDownloadDirRejectsBlankAndMissing() {
        assertNull(resolveConfiguredDownloadDir(""))
        assertNull(resolveConfiguredDownloadDir("   "))
        val temp = Files.createTempDirectory("aurora-dl-dir-test")
        try {
            val missing = temp.resolve("does-not-exist")
            assertNull(resolveConfiguredDownloadDir(missing.toString()))
            val file = Files.createFile(temp.resolve("not-a-dir.txt"))
            assertNull(resolveConfiguredDownloadDir(file.toString()))
            val valid = resolveConfiguredDownloadDir(temp.toString())
            assertNotNull(valid)
            assertEquals(temp.toAbsolutePath().normalize(), valid)
        } finally {
            temp.toFile().deleteRecursively()
        }
    }

    @Test
    fun downloadMediaSanitizesTraversalAndReportsProgressWithoutTempLeftovers() {
        val dir = Files.createTempDirectory("aurora-dl-media-test")
        val payload = ByteArray(16_384) { (it % 251).toByte() }
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/track") { ex ->
            ex.responseHeaders.add("Content-Type", "audio/mpeg")
            ex.sendResponseHeaders(200, payload.size.toLong())
            ex.responseBody.use { it.write(payload) }
        }
        server.start()
        try {
            val url = "http://127.0.0.1:${server.address.port}/track"
            val progressCalls = AtomicInteger(0)
            val saved = downloadMedia(
                url = url,
                dir = dir,
                title = "../../evil:name*?",
                ext = "mp3",
                onProgress = { dl, tot ->
                    if (dl > 0 && tot == payload.size.toLong()) progressCalls.incrementAndGet()
                },
            )
            assertEquals(dir.toAbsolutePath().normalize(), saved.parent.toAbsolutePath().normalize())
            assertFalse(saved.fileName.toString().contains(".."))
            assertTrue(Files.readAllBytes(saved).contentEquals(payload))
            assertTrue(progressCalls.get() > 0)
            val leftoverTmp = Files.list(dir).use { s -> s.anyMatch { it.fileName.toString().endsWith(".tmp") } }
            assertFalse(leftoverTmp, "No leftover .tmp files should remain after atomic rename")
        } finally {
            server.stop(0)
            dir.toFile().deleteRecursively()
        }
    }

    @Test
    fun pluginSanitizeFileNameGuardsTraversalAndReservedNames() {
        val dataDir = Files.createTempDirectory("aurora-plugin-sanitize-test")
        try {
            val pm = PluginManager(dataDir.toFile())
            val traversal = pm.sanitizeFileName("../../secret/song:name?*")
            assertFalse(traversal.contains(".."))
            assertFalse(traversal.contains("/"))
            assertFalse(traversal.contains(":"))
            assertTrue(pm.sanitizeFileName("CON").startsWith("_"))
            assertTrue(pm.sanitizeFileName("nul.txt").startsWith("_"))
            assertTrue(pm.sanitizeFileName("COM1").startsWith("_"))
        } finally {
            dataDir.toFile().deleteRecursively()
        }
    }
}
