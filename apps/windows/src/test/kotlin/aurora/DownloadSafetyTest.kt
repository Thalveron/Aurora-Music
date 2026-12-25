package aurora

import aurora.features.library.AudioSpecs
import aurora.features.library.SessionFile
import aurora.features.library.Track
import aurora.features.library.TrackVersions
import aurora.features.library.computeLocalFolderSongCounts
import aurora.features.library.downloadMedia
import aurora.features.library.normalizeDownloadQuality
import aurora.features.library.resolveConfiguredDownloadDir
import aurora.features.library.resolvePluginDownloadQuality
import aurora.features.library.selectVersionForDownloadTier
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
    fun downloadQualityNormalizationAndLegacyConfigMigration() {
        // Canonical 6 tiers pass through unchanged
        assertEquals("highest", normalizeDownloadQuality("highest"))
        assertEquals("spatial", normalizeDownloadQuality("spatial"))
        assertEquals("master", normalizeDownloadQuality("master"))
        assertEquals("hires", normalizeDownloadQuality("hires"))
        assertEquals("lossless", normalizeDownloadQuality("lossless"))
        assertEquals("standard", normalizeDownloadQuality("standard"))

        // Legacy bitrate & original values migrate cleanly without errors
        assertEquals("highest", normalizeDownloadQuality("original"))
        assertEquals("standard", normalizeDownloadQuality("320"))
        assertEquals("standard", normalizeDownloadQuality("192"))
        assertEquals("standard", normalizeDownloadQuality("128"))
        assertEquals("standard", normalizeDownloadQuality("lossy"))
        assertEquals("highest", normalizeDownloadQuality(""))
        assertEquals("highest", normalizeDownloadQuality("unknown-legacy"))
    }

    @Test
    fun batchDownloadTierMatchingAndClosestFallback() {
        fun entry(id: String, fmt: String, sr: Int, bd: Int, br: Int, ch: Int = 2, path: String = ""): TrackVersions.VersionEntry =
            TrackVersions.buildEntry(
                track = Track(id = id, title = "Song", artist = "Artist", source = "srv1", format = fmt),
                format = fmt,
                specs = AudioSpecs(samplingRate = sr, bitDepth = bd, bitRate = br, channelCount = ch),
                fileBytes = 10_000_000L,
                filePath = path,
            )

        val master = entry("m", "FLAC", 192_000, 24, 4800, path = "/Master/song.flac")
        val spatial = entry("sp", "EAC3", 48_000, 16, 768, ch = 6, path = "/Spatial/song.eac3")
        val hires = entry("hr", "FLAC", 96_000, 24, 2800, path = "/HiRes/song.flac")
        val lossless = entry("sq", "FLAC", 44_100, 16, 950, path = "/FLAC/song.flac")
        val standard = entry("st", "MP3", 44_100, 0, 192, path = "/MP3/song.mp3")

        val all = listOf(standard, lossless, hires, spatial, master)
        assertEquals("m", selectVersionForDownloadTier(all, "highest")?.track?.id)
        assertEquals("sp", selectVersionForDownloadTier(all, "spatial")?.track?.id)
        assertEquals("m", selectVersionForDownloadTier(all, "master")?.track?.id)
        assertEquals("hr", selectVersionForDownloadTier(all, "hires")?.track?.id)
        assertEquals("sq", selectVersionForDownloadTier(all, "lossless")?.track?.id)
        assertEquals("st", selectVersionForDownloadTier(all, "standard")?.track?.id)

        // Closest-tier fallback when exact tier is missing:
        // Requested Master, song only has SQ Lossless & Standard -> automatically downloads SQ Lossless
        assertEquals("sq", selectVersionForDownloadTier(listOf(standard, lossless), "master")?.track?.id)
        // Requested Master, song has Hi-Res & SQ Lossless -> automatically downloads Hi-Res
        assertEquals("hr", selectVersionForDownloadTier(listOf(lossless, hires), "master")?.track?.id)
        // Requested Hi-Res, song only has SQ Lossless & Standard -> automatically downloads SQ Lossless
        assertEquals("sq", selectVersionForDownloadTier(listOf(standard, lossless), "hires")?.track?.id)
        // Requested Standard, song only has SQ Lossless -> falls back to SQ Lossless without failing
        assertEquals("sq", selectVersionForDownloadTier(listOf(lossless), "standard")?.track?.id)

        // Plugin quality exact token & closest tier fallback
        assertEquals("flac24bit", resolvePluginDownloadQuality("flac24bit", listOf("128k", "320k", "flac", "flac24bit")))
        assertEquals("flac24bit", resolvePluginDownloadQuality("highest", listOf("128k", "320k", "flac", "flac24bit")))
        assertEquals("flac", resolvePluginDownloadQuality("lossless", listOf("128k", "320k", "flac", "flac24bit")))
        assertEquals("flac", resolvePluginDownloadQuality("master", listOf("128k", "320k", "flac")))
        assertEquals("128k", resolvePluginDownloadQuality("standard", listOf("128k", "320k", "flac")))
        assertEquals("standard", resolvePluginDownloadQuality("master", emptyList()))
    }

    @Test
    fun legacySessionWithoutDownloadQualityLoadsWithSafeDefaults() {
        val dir = Files.createTempDirectory("aurora-legacy-session-test")
        try {
            val sessionFile = dir.resolve("session.json")
            // Pre-v0.5.13 session JSON without downloadQuality / askDownloadQuality
            Files.writeString(sessionFile, """{"index":0,"volume":80,"downloadDir":"C:\\Music","unknownLegacyField":true}""")
            val loaded = SessionFile(sessionFile).read()
            assertEquals("highest", loaded.downloadQuality)
            assertTrue(loaded.askDownloadQuality)
            assertEquals("C:\\Music", loaded.downloadDir)

            // Legacy v0.5.13 bitrate values ("320", "192", "128", "original") migrate cleanly without crashing
            Files.writeString(sessionFile, """{"index":0,"downloadQuality":"320","askDownloadQuality":false}""")
            val migrated320 = SessionFile(sessionFile).read()
            assertEquals("standard", migrated320.downloadQuality)
            assertFalse(migrated320.askDownloadQuality)

            Files.writeString(sessionFile, """{"index":0,"downloadQuality":"original","askDownloadQuality":true}""")
            val migratedOriginal = SessionFile(sessionFile).read()
            assertEquals("highest", migratedOriginal.downloadQuality)

            // Unknown downloadQuality string normalizes safely to "highest" without crashing
            Files.writeString(sessionFile, """{"index":0,"downloadQuality":"unsupported-tier","askDownloadQuality":false}""")
            val coerced = SessionFile(sessionFile).read()
            assertEquals("highest", coerced.downloadQuality)
            assertFalse(coerced.askDownloadQuality)
        } finally {
            dir.toFile().deleteRecursively()
        }
    }
}
