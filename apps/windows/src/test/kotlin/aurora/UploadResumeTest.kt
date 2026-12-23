package aurora

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.ByteArrayOutputStream
import java.nio.file.Files
import java.nio.file.Path
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*
import aurora.features.servers.*

/** Pause/resume state machine: a paused transfer must continue from its byte offset. */
class UploadResumeTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun pauseThenResumeContinuesFromTheRecordedOffset() = runBlocking {
        val source = temp.newFile("big.flac").toPath()
        val bytes = ByteArray(2_000_000) { (it % 251).toByte() }
        Files.write(source, bytes)

        val transport = SlowTransport()
        val manager = UploadManager(transportFactory = { _, _ -> transport })
        val account = Account("http://127.0.0.1:1", "fam", label = "SFTP")
        val target = UploadTarget(
            account = account,
            serverLabel = "SFTP",
            remoteDir = "/music",
            transport = TransportConfig(kind = "sftp", host = "127.0.0.1", user = "fam"),
            password = "pw",
        )
        manager.start(
            listOf(UploadFile(UploadKind.AUDIO, source, "big.flac")),
            listOf(target),
            ConflictStrategy.SKIP,
        )

        withTimeout(10_000) {
            while (manager.tasks.value.single().bytesSent < 32_000) delay(10)
        }
        manager.pause(manager.tasks.value.single().id)
        withTimeout(10_000) {
            while (manager.tasks.value.single().status != UploadStatus.PAUSED) delay(10)
        }
        val pausedAt = manager.tasks.value.single().bytesSent
        assertTrue(pausedAt > 0, "pause should keep the partial byte count")

        manager.resume(manager.tasks.value.single().id)
        withTimeout(10_000) {
            while (manager.tasks.value.single().status != UploadStatus.DONE) delay(10)
        }
        assertEquals(bytes.size.toLong(), transport.lastBytes, "the resumed file must equal the source")
        assertTrue(transport.lastResumeFrom >= pausedAt, "resume offset must cover the paused bytes")
    }

    private class SlowTransport : UploadTransport {
        private val output = ByteArrayOutputStream()
        var lastResumeFrom = 0L
        var lastBytes = 0L

        override fun probeWrite(path: String): WriteProbe = WriteProbe(true, "ok")

        override fun list(path: String): List<DavEntry> = emptyList()

        override fun upload(
            file: Path,
            remotePath: String,
            onProgress: (Long) -> Unit,
            cancelled: () -> Boolean,
            resumeFrom: Long,
        overwrite: Boolean,
        transferId: String,
        ) {
            val start = if (resumeFrom > 0) output.size().toLong() else 0L
            lastResumeFrom = start
            val bytes = Files.readAllBytes(file)
            var index = start.toInt()
            var sent = start
            while (index < bytes.size) {
                if (cancelled()) throw CancellationException("paused")
                Thread.sleep(2)
                val n = minOf(4096, bytes.size - index)
                synchronized(output) { output.write(bytes, index, n) }
                index += n
                sent += n
                lastBytes = sent
                onProgress(sent)
            }
        }

        override fun delete(path: String) = Unit
    }
}
