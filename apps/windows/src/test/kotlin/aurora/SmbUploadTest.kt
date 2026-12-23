package aurora

import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.nio.file.Files
import java.nio.file.Path
import java.util.UUID
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.network.*
import aurora.features.library.*

/**
 * SMB transport against the local Windows redirector (`\\localhost\Users\<user>`), i.e. a real
 * SMB session rather than an in-memory stub. Requires the normal Windows file sharing service,
 * which is present on every supported machine.
 */
class SmbUploadTest {
    @get:Rule val temp = TemporaryFolder()
    private val userName = Path.of(System.getProperty("user.home")).fileName.toString()
    private val relativeBase = "/$userName/AppData/Local/Temp"
    private val folder = "AuroraSmbTest-${UUID.randomUUID().toString().take(8)}"
    private lateinit var localDir: Path

    @Before fun create() {
        // The test JVM's token can write under its own temp folder; expose that folder through
        // the standard "Users" SMB share to exercise the real redirector.
        localDir = Path.of(System.getProperty("java.io.tmpdir"), folder)
        Files.createDirectories(localDir)
    }

    @After fun clean() {
        runCatching { localDir.toFile().deleteRecursively() }
    }

    private fun config(basePath: String) = TransportConfig(
        kind = "smb", host = "localhost", share = "Users", basePath = basePath,
    )

    @Test fun probeUploadListAndDeleteOverSmb() {
        // The agent's Windows sandbox blocks SMB's named-pipe path, so this end-to-end test is
        // skipped there; it runs on a normal desktop where \\localhost\Users is reachable.
        org.junit.Assume.assumeTrue(
            "SMB loopback unavailable in this environment",
            Files.exists(Path.of("\\\\localhost\\Users")),
        )
        val client = SmbTransport(config("$relativeBase/$folder"), "")
        assertTrue(client.probeWrite("/").ok, "SMB probe failed: " + client.probeWrite("/").reason)
        assertEquals(emptyList(), client.list("/"))

        val source = temp.newFile("夜明け.flac").toPath()
        Files.writeString(source, "smb-audio-bytes")
        var last = 0L
        client.upload(source, "/夜明け.flac", { last = it }, { false })
        assertEquals(Files.size(source), last)
        assertEquals("smb-audio-bytes", Files.readString(localDir.resolve("夜明け.flac")))
        assertEquals(listOf("夜明け.flac"), client.list("/").map { it.name })
        client.delete("/夜明け.flac")
        assertEquals(emptyList(), client.list("/"))
    }

    @Test fun missingShareIsReported() {
        val probe = SmbTransport(config("$relativeBase/$folder").copy(share = "AuroraNoSuchShare"), "").probeWrite("/")
        assertTrue(!probe.ok)
        assertTrue(probe.reason.isNotBlank())
    }
}
