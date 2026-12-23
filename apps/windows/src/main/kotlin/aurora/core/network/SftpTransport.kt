package aurora.core.network

import com.jcraft.jsch.ChannelSftp
import com.jcraft.jsch.JSch
import com.jcraft.jsch.SftpException
import com.jcraft.jsch.SftpProgressMonitor
import java.io.ByteArrayInputStream
import java.nio.file.Files
import java.nio.file.Path
import java.util.UUID
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.servers.*

/**
 * SFTP file transport (password auth). Uses a real SSH/SFTP session for probing, listing and
 * streamed uploads; progress comes from bytes acknowledged by the SFTP channel.
 */
internal class SftpTransport(
    private val config: TransportConfig,
    private val password: String,
    private val knownHosts: Path?,
    private val expectedFingerprint: String = "",
) : UploadTransport {
    private val host = config.host.trim()
    private val port = config.defaultPort.takeIf { it > 0 } ?: 22

    private fun remote(path: String): String = transportPath(config.basePath, path)

    private fun <T> withSftp(block: (ChannelSftp) -> T): T {
        val keys = TofuHostKeys(requireNotNull(knownHosts), expectedFingerprint.trim())
        val session = JSch().apply { hostKeyRepository = keys }.getSession(config.user.trim(), host, port).apply {
            setConfig("StrictHostKeyChecking", "yes")
            setPassword(password)
            timeout = 20_000
        }
        try {
            try {
                session.connect(20_000)
            } catch (failure: Exception) {
                keys.pending?.let { error("SFTP $host:$port • $it") }
                throw failure
            }
            val channel = session.openChannel("sftp") as ChannelSftp
            try {
                channel.connect(20_000)
                return block(channel)
            } finally { channel.disconnect() }
        } finally { session.disconnect() }
    }

    override fun probeWrite(path: String): WriteProbe {
        val dir = remote(path)
        val probe = davJoin(dir, ".aurora-probe-${UUID.randomUUID()}.tmp")
        return try {
            withSftp { sftp ->
                ByteArrayInputStream("aurora".toByteArray()).use { sftp.put(it, probe, ChannelSftp.OVERWRITE) }
                runCatching { sftp.rm(probe) }
            }
            WriteProbe(true, tr("可写入", "Writable"))
        } catch (e: SftpException) {
            WriteProbe(false, reason(e.id, e.message))
        } catch (e: Exception) {
            WriteProbe(false, e.localizedMessage ?: e.javaClass.simpleName)
        }
    }

    override fun list(path: String): List<DavEntry> {
        val dir = remote(path)
        return withSftp { sftp ->
            sftp.ls(dir).filterIsInstance<ChannelSftp.LsEntry>()
                .filter { it.filename != "." && it.filename != ".." }
                .map { DavEntry(it.filename, davJoin(dir, it.filename), it.attrs.isDir, it.attrs.size) }
                .sortedWith(compareBy({ !it.directory }, { it.name.lowercase() }))
        }
    }

    override fun upload(
        file: Path,
        remotePath: String,
        onProgress: (Long) -> Unit,
        cancelled: () -> Boolean,
        resumeFrom: Long,
        overwrite: Boolean,
        transferId: String,
    ) {
        val target = remote(remotePath)
        val part = "$target.aurora$transferId.part"
        withSftp { sftp ->
            var start = 0L
            if (resumeFrom > 0) {
                // The part file may be a few bytes ahead of the last progress callback; trust
                // the bytes actually on the server instead of the UI snapshot.
                start = runCatching { sftp.lstat(part).size }.getOrNull()
                    ?: throw IllegalStateException(tr("找不到临时文件，无法续传", "Temporary file is missing; cannot resume"))
            }
            val mode = if (start > 0) ChannelSftp.APPEND else ChannelSftp.OVERWRITE
            Files.newInputStream(file).use { input ->
                if (start > 0) {
                    var skipped = 0L
                    while (skipped < start) {
                        val n = input.skip(start - skipped)
                        if (n <= 0) throw IllegalStateException(tr("本地文件比断点短，无法续传", "The local file is shorter than the resume point; cannot resume"))
                        skipped += n
                    }
                }
                if (start > 0) onProgress(start)
                var sent = start
                val monitor = object : SftpProgressMonitor {
                    override fun init(op: Int, src: String?, dest: String?, max: Long) = Unit
                    override fun count(count: Long): Boolean {
                        if (cancelled()) throw java.util.concurrent.CancellationException(tr("上传已取消", "Upload cancelled"))
                        sent += count
                        onProgress(sent)
                        return true
                    }
                    override fun end() = Unit
                }
                sftp.put(input, part, monitor, mode)
            }
            if (overwrite) runCatching { sftp.rm(target) }
            else try {
                sftp.lstat(target)
                throw java.nio.file.FileAlreadyExistsException(target)
            } catch (e: com.jcraft.jsch.SftpException) {
                if (e.id != ChannelSftp.SSH_FX_NO_SUCH_FILE) throw e
            }
            sftp.rename(part, target)
        }
    }

    override fun delete(path: String) {
        val target = remote(path)
        withSftp { sftp -> sftp.rm(target) }
    }

    private fun reason(id: Int, message: String?): String = when (id) {
        ChannelSftp.SSH_FX_PERMISSION_DENIED -> tr("账号没有写入权限", "The account has no write permission")
        ChannelSftp.SSH_FX_NO_SUCH_FILE -> tr("目录不存在", "Folder does not exist")
        ChannelSftp.SSH_FX_NO_CONNECTION, ChannelSftp.SSH_FX_CONNECTION_LOST -> tr("连接失败", "Connection failed")
        else -> message ?: tf("SFTP 错误 %d", "SFTP error %d", id)
    }
}
