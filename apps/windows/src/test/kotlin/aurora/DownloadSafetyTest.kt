package aurora

import aurora.features.library.SessionFile
import aurora.features.library.Track
import aurora.features.library.computeLocalFolderSongCounts
import aurora.features.library.downloadMedia
import aurora.features.library.resolveConfiguredDownloadDir
import aurora.features.library.resolveDownloadQuality
import aurora.features.library.resolvePluginDownloadQuality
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

    @Test
    fun localFolderSongCountsTrackPerFolderAndZeroFoldersAccurately() {
        val root = Files.createTempDirectory("aurora-folder-count-test")
        try {
            val dirA = Files.createDirectory(root.resolve("A"))
            val dirB = Files.createDirectory(root.resolve("B"))
            val dirEmpty = Files.createDirectory(root.resolve("Empty"))
            val subA = Files.createDirectory(dirA.resolve("Sub"))
            val tracks = listOf(
                Track(id = dirA.resolve("one.flac").toString(), title = "One", artist = "A", source = ""),
                Track(id = subA.resolve("two.mp3").toString(), title = "Two", artist = "A", source = ""),
                Track(id = dirB.resolve("three.wav").toString(), title = "Three", artist = "B", source = ""),
                Track(id = "remote-1", title = "Remote", artist = "R", source = "srv1"),
            )
            val (total, perFolder) = computeLocalFolderSongCounts(
                listOf(dirA.toString(), dirB.toString(), dirEmpty.toString()),
                tracks,
            )
            assertEquals(3, total)
            assertEquals(2, perFolder[dirA.toString()])
            assertEquals(1, perFolder[dirB.toString()])
            assertEquals(0, perFolder[dirEmpty.toString()])
        } finally {
            root.toFile().deleteRecursively()
        }
    }

    @Test
    fun downloadQualityFallbackMapsTranscodeAndPluginTiers() {
        assertEquals(0 to "", resolveDownloadQuality("original", supportsTranscode = true))
        assertEquals(320 to "mp3", resolveDownloadQuality("320", supportsTranscode = true))
        assertEquals(192 to "mp3", resolveDownloadQuality("192", supportsTranscode = true))
        assertEquals(128 to "mp3", resolveDownloadQuality("128", supportsTranscode = true))
        // Non-transcoding servers cleanly fall back to original without faking quality
        assertEquals(0 to "", resolveDownloadQuality("320", supportsTranscode = false))
        assertEquals(0 to "", resolveDownloadQuality("unknown", supportsTranscode = true))

        // Plugin quality fallback
        assertEquals("flac", resolvePluginDownloadQuality("original", listOf("128k", "320k", "flac")))
        assertEquals("320k", resolvePluginDownloadQuality("320", listOf("128k", "320k", "flac")))
        assertEquals("128k", resolvePluginDownloadQuality("192", listOf("128k", "flac")))
        assertEquals("128k", resolvePluginDownloadQuality("128", listOf("128k", "320k")))
        assertEquals("standard", resolvePluginDownloadQuality("320", emptyList()))
    }

    @Test
    fun legacySessionWithoutDownloadQualityLoadsWithSafeDefaults() {
        val dir = Files.createTempDirectory("aurora-legacy-session-test")
        try {
            val sessionFile = dir.resolve("session.json")
            // Pre-v0.5.13 session JSON without downloadQuality / askDownloadQuality
            Files.writeString(sessionFile, """{"index":0,"volume":80,"downloadDir":"C:\\Music","unknownLegacyField":true}""")
            val loaded = SessionFile(sessionFile).read()
            assertEquals("original", loaded.downloadQuality)
            assertTrue(loaded.askDownloadQuality)
            assertEquals("C:\\Music", loaded.downloadDir)

            // Unknown downloadQuality string normalizes safely to "original" without crashing
            Files.writeString(sessionFile, """{"index":0,"downloadQuality":"unsupported-tier","askDownloadQuality":false}""")
            val coerced = SessionFile(sessionFile).read()
            assertEquals("original", coerced.downloadQuality)
            assertFalse(coerced.askDownloadQuality)
        } finally {
            dir.toFile().deleteRecursively()
        }
    }
}
