package aurora

import java.nio.file.Files
import java.nio.file.Path
import java.io.DataOutputStream
import java.net.ServerSocket
import java.net.Socket
import java.net.InetAddress
import aurora.features.together.*
import kotlinx.coroutines.*
import kotlinx.serialization.encodeToString
import kotlin.test.*
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*
import aurora.features.settings.*

class Release444Test {
    @Test fun publicAndPrivateRoutes() {
        assertEquals("https://music.example", publicServer("music.example"))
        assertFails { publicServer("http://192.168.0.1") }
        assertFails { Jellyfin.normalizedBase("http://music.local") }
        assertFails { Plex("https://alice@music.example", "dummy") }
        val config = TransportConfig(user="alice", lanUrl="http://192.168.1.2/dav", wanUrl="https://music.example/dav")
        assertEquals(config.wanUrl, resolveUploadRoute(config, "").effectiveConfig.url)
        assertFails { checkedUploadEndpoint(config.copy(wanUrl="http://music.example")) }
        assertFalse(config.sameDestination(config.copy(user="bob")))
        assertFalse(config.sameDestination(config.copy(lanUrl="http://192.168.1.3/dav")))
        assertFalse(config.sameDestination(config.copy(wanUrl="https://other.example")))
        assertTrue(config.sameDestination(config.copy(basePath="/new")))
    }

    @Test fun malformedAndOversizedFramesRecover() {
        val valid = mutableListOf<String>()
        readCommands(("garbage\n" + "x".repeat(9000) + "\n[]\n{\"cmd\":\"ok\"}\r\n{}").reader(), 32) {
            valid += it.toString()
        }
        assertEquals(listOf("{\"cmd\":\"ok\"}", "{}"), valid)
    }

    @Test fun logsHideSecrets() {
        for (value in listOf("Authorization: Bearer PRIVATE", "Cookie: id=PRIVATE", "https://example/?s=PRIVATE&t=PRIVATE&p=PRIVATE", "https://example/?access_token=PRIVATE", "{\"pw\":\"PRIVATE\"}"))
            assertFalse("PRIVATE" in DiagLogger.redact(value))
    }

    @Test fun repeatedAuthenticatedMessageIsRejected() {
        ServerSocket(0, 1, InetAddress.getLoopbackAddress()).use { server ->
            Socket(server.inetAddress, server.localPort).use { client ->
                server.accept().use { peer ->
                    peer.soTimeout = 1500
                    val link = TogetherLink(peer, "room")
                    val key = ByteArray(32)
                    val body = TogetherProtocol.json.encodeToString(TogetherWire(type="test", sequence=1))
                    val bytes = TogetherCrypto.encrypt(key, "room", body.toByteArray())
                    val output = DataOutputStream(client.getOutputStream())
                    repeat(2) { output.writeInt(bytes.size); output.write(bytes) }
                    output.flush()
                    assertEquals("test", link.receive(key)?.type)
                    assertNull(link.receive(key))
                }
            }
        }
    }

    @Test fun lyricsCleanedAfterSuccessAndFailure() = runBlocking {
        val original = Files.createTempFile("user-", ".lrc")
        val raw = "\uFEFF[00:01]音乐".toByteArray(Charsets.UTF_16LE)
        Files.write(original, raw)
        try {
            for (fail in listOf(false, true)) {
                var temp: Path? = null
                val transport = object : UploadTransport {
                    override fun probeWrite(path: String) = WriteProbe(true, "")
                    override fun list(path: String) = emptyList<DavEntry>()
                    override fun delete(path: String) = Unit
                    override fun upload(file: Path, remotePath: String, onProgress: (Long) -> Unit,
                        cancelled: () -> Boolean, resumeFrom: Long, overwrite: Boolean, transferId: String) {
                        temp = file
                        check(file != original && Files.readString(file) == "[00:01]音乐")
                        if (fail) error("simulated failure")
                    }
                }
                val manager = UploadManager(transportFactory = { _, _ -> transport })
                val target = UploadTarget(Account("https://example.com", "u"), "server", "/",
                    TransportConfig(user="u", url="https://example.com"), "")
                manager.start(listOf(UploadFile(UploadKind.LYRICS, original, "song.lrc", lyricCodePage=1200)),
                    listOf(target), ConflictStrategy.RENAME)
                withTimeout(5000) {
                    while (!manager.tasks.value.single().finished || temp?.let { Files.exists(it) } == true) delay(10)
                }
                assertNotNull(temp)
                assertEquals(if (fail) UploadStatus.FAILED else UploadStatus.DONE, manager.tasks.value.single().status)
                assertContentEquals(raw, Files.readAllBytes(original))
            }
        } finally { Files.deleteIfExists(original) }
    }
}
