package aurora

import org.apache.sshd.common.file.virtualfs.VirtualFileSystemFactory
import org.apache.sshd.server.SshServer
import org.apache.sshd.server.keyprovider.SimpleGeneratorHostKeyProvider
import org.apache.sshd.sftp.server.SftpSubsystemFactory
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.nio.file.Files
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.network.*
import aurora.features.library.*

/** Real SFTP transport against an embedded SSH/SFTP server (no mocked file system). */
class SftpUploadTest {
    @get:Rule val temp = TemporaryFolder()
    private lateinit var sshd: SshServer
    private lateinit var root: java.nio.file.Path

    @Before fun start() {
        root = temp.newFolder("root").toPath()
        Files.createDirectories(root.resolve("music"))
        sshd = SshServer.setUpDefaultServer().apply {
            host = "127.0.0.1"
            port = 0
            keyPairProvider = SimpleGeneratorHostKeyProvider(temp.root.toPath().resolve("hostkey.ser"))
            passwordAuthenticator = org.apache.sshd.server.auth.password.PasswordAuthenticator { user, pass, _ ->
                user == "fam" && pass == "secret"
            }
            subsystemFactories = listOf(SftpSubsystemFactory())
            fileSystemFactory = VirtualFileSystemFactory(root)
        }
        sshd.start()
    }

    @After fun stop() { sshd.stop(true) }

    private fun transport(base: String = "/") = TransportConfig(
        kind = "sftp", host = "127.0.0.1", port = sshd.port, user = "fam", basePath = base,
    )

    private fun trusted(password: String = "secret", known: java.nio.file.Path = temp.root.toPath().resolve("known_hosts")): SftpTransport {
        val first = SftpTransport(transport(), password, known).probeWrite("/music")
        val pin = first.reason.substringAfter("SHA256:", "")
        if (pin.isNotEmpty()) return SftpTransport(transport(), password, known, "SHA256:$pin")
        return SftpTransport(transport(), password, known)
    }

    @Test fun probeUploadListAndDelete() {
        val client = trusted()
        assertTrue(client.probeWrite("/music").ok)
        assertEquals(emptyList(), client.list("/music"))

        val source = Files.createTempFile(temp.root.toPath(), "夜明け", ".flac")
        Files.writeString(source, "sftp-audio-bytes")
        var last = 0L
        client.upload(source, "/music/夜明け.flac", { last = it }, { false })
        assertEquals(Files.size(source), last)
        assertEquals("sftp-audio-bytes", Files.readString(root.resolve("music/夜明け.flac")))
        assertEquals(listOf("夜明け.flac"), client.list("/music").map { it.name })
        client.delete("/music/夜明け.flac")
        assertEquals(emptyList(), client.list("/music"))
    }

    @Test fun resumeFromPartFileContinuesTheSameBytes() {
        val client = trusted()
        val source = temp.newFile("big.flac").toPath()
        val bytes = ByteArray(600_000) { (it % 239).toByte() }
        Files.write(source, bytes)

        // Simulate a paused transfer: the first half already sits in the .part file.
        val half = bytes.copyOf(bytes.size / 2)
        seedPart("/music/big.flac.aurora.part", half)
        client.upload(source, "/music/big.flac", { }, { false }, half.size.toLong())
        assertTrue(bytes.contentEquals(Files.readAllBytes(root.resolve("music/big.flac"))))
        assertTrue(client.list("/music").none { it.name.endsWith(".aurora.part") })
    }

    private fun seedPart(remote: String, bytes: ByteArray) {
        val jsch = com.jcraft.jsch.JSch()
        val session = jsch.getSession("fam", "127.0.0.1", sshd.port).apply {
            setPassword("secret")
            setConfig("StrictHostKeyChecking", "no")
        }
        session.connect(10_000)
        val channel = session.openChannel("sftp") as com.jcraft.jsch.ChannelSftp
        channel.connect(10_000)
        java.io.ByteArrayInputStream(bytes).use { channel.put(it, remote) }
        channel.disconnect()
        session.disconnect()
    }

    @Test fun hostKeyIsPinnedAfterFirstUse() {
        val known = temp.root.toPath().resolve("known_hosts")
        val first = SftpTransport(transport(), "secret", known).probeWrite("/music")
        assertTrue(!first.ok && first.reason.contains("SHA256:"))
        assertTrue(!Files.exists(known))
        assertTrue(!SftpTransport(transport(), "secret", known, "SHA256:wrong").probeWrite("/music").ok)
        assertTrue(trusted(known = known).probeWrite("/music").ok)
        assertTrue(Files.isRegularFile(known))
        assertTrue(SftpTransport(transport(), "secret", known).probeWrite("/music").ok)

        val lines = Files.readAllLines(known).map { line ->
            val host = line.substringBefore(' ')
            "$host " + "0".repeat(64)
        }
        Files.write(known, lines)
        val changed = SftpTransport(transport(), "secret", known).probeWrite("/music")
        assertTrue(!changed.ok, "a changed host key must be rejected")
        assertTrue(
            changed.reason.contains("HostKey") || changed.reason.contains("changed") || changed.reason.contains("密钥"),
            changed.reason,
        )
    }

    @Test fun wrongPasswordAndMissingDirectoryAreReported() {        val denied = trusted("wrong").probeWrite("/music")
        assertTrue(!denied.ok)
        val missing = trusted().probeWrite("/does-not-exist")
        assertTrue(!missing.ok)
        assertTrue(missing.reason.contains("不存在") || missing.reason.contains("No such"), missing.reason)
    }
}
