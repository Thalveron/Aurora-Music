package aurora.core.network

import com.sun.jna.platform.win32.Mpr
import com.sun.jna.platform.win32.Winnetwk
import java.io.IOException
import java.nio.file.AccessDeniedException
import java.nio.file.FileSystemException
import java.nio.file.Files
import java.nio.file.NoSuchFileException
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.util.UUID
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * SMB transport over the Windows redirector (UNC path). It uses the OS SMB client, so domain,
 * DFS and signing policy behave exactly like Explorer; credentials are supplied to
 * WNetAddConnection3 and never appear on a command line.
 */
internal class SmbTransport(private val config: TransportConfig, private val password: String) : UploadTransport {
    private val host = config.host.trim().removePrefix("\\\\").trimEnd('\\')
    private val share = config.share.trim().trim('\\')
    private val connected = lazy { connect() }

    init {
        require(host.isNotEmpty() && host.none { it == '\\' || it == '/' || it < ' ' } && !host.contains("..")) {
            "Invalid SMB host"
        }
        require(isAllowedLanSmbHost(host)) {
            tr("出于安全考虑，SMB 仅允许连接本机或局域网内网地址", "For security, SMB is only allowed on localhost or private LAN hosts")
        }
        require(share.isNotEmpty() && share.none { it == '\\' || it == '/' || it < ' ' } && share != "." && share != "..") {
            "Invalid SMB share"
        }
    }

    companion object {
        internal fun isAllowedLanSmbHost(rawHost: String): Boolean {
            val clean = rawHost.trim().trim('[', ']').lowercase()
            if (clean.isEmpty()) return false
            if (isPrivateHost(clean) || clean.endsWith(".local") || clean.endsWith(".lan")) return true
            return try {
                val addrs = java.net.InetAddress.getAllByName(clean)
                addrs.isNotEmpty() && addrs.all { addr ->
                    val b = addr.address
                    val isIpv6Ula = b.size == 16 && (b[0].toInt() and 0xFE) == 0xFC
                    addr.isLoopbackAddress || addr.isSiteLocalAddress || addr.isLinkLocalAddress || isIpv6Ula
                }
            } catch (_: Exception) {
                false
            }
        }
    }

    private val root: Path get() = Path.of("\\\\$host\\$share")
    private fun pathOf(remote: String): Path =
        Path.of("\\\\$host\\$share" + transportPath(config.basePath, remote).replace('/', '\\'))

    private fun connect() {
        val user = config.user.trim()
        if (user.isBlank() && password.isBlank()) return
        val resource = Winnetwk.NETRESOURCE().apply {
            dwType = 1 // RESOURCETYPE_DISK
            lpRemoteName = "\\\\$host\\$share"
        }
        val account = when {
            user.isBlank() -> null
            config.domain.isNotBlank() -> "${config.domain.trim()}\\$user"
            else -> user
        }
        val code = Mpr.INSTANCE.WNetAddConnection3(null, resource, password.ifBlank { null }, account, 0)
        // 1219: a connection with another user already exists; let the file operation report access.
        if (code != 0 && code != 1219) throw IOException(windowsReason(code))
    }

    override fun probeWrite(path: String): WriteProbe {
        val dir = pathOf(path)
        val probe = dir.resolve(".aurora-probe-${UUID.randomUUID()}.tmp")
        return try {
            connected.value
            Files.createDirectories(dir)
            Files.writeString(probe, "aurora")
            Files.deleteIfExists(probe)
            WriteProbe(true, tr("可写入", "Writable"))
        } catch (e: AccessDeniedException) {
            WriteProbe(false, tr("账号没有写入权限", "The account has no write permission"))
        } catch (e: NoSuchFileException) {
            WriteProbe(false, tr("目录不存在", "Folder does not exist"))
        } catch (e: FileSystemException) {
            WriteProbe(false, e.reason ?: e.localizedMessage ?: tr("SMB 错误", "SMB error"))
        } catch (e: Exception) {
            WriteProbe(false, e.localizedMessage ?: e.javaClass.simpleName)
        }
    }

    override fun list(path: String): List<DavEntry> {
        connected.value
        val dir = pathOf(path)
        Files.list(dir).use { stream ->
            return stream.filter { Files.isDirectory(it) || Files.isRegularFile(it) }
                .map { entry ->
                    val name = entry.fileName.toString()
                    DavEntry(
                        name = name,
                        path = davJoin(path, name),
                        directory = Files.isDirectory(entry),
                        size = runCatching { Files.size(entry) }.getOrDefault(0L),
                    )
                }
                .sorted(compareBy({ !it.directory }, { it.name.lowercase() }))
                .toList()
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
        connected.value
        val target = pathOf(remotePath)
        val part = target.resolveSibling(target.fileName.toString() + ".aurora$transferId.part")
        try {
            var start = 0L
            if (resumeFrom > 0) {
                if (!Files.isRegularFile(part)) throw IllegalStateException(tr("找不到临时文件，无法续传", "Temporary file is missing; cannot resume"))
                // Use the real part size: it can be slightly ahead of the last UI progress update.
                start = Files.size(part)
            }
            val options = if (start > 0) arrayOf(java.nio.file.StandardOpenOption.APPEND)
            else arrayOf(java.nio.file.StandardOpenOption.CREATE, java.nio.file.StandardOpenOption.TRUNCATE_EXISTING, java.nio.file.StandardOpenOption.WRITE)
            Files.newInputStream(file).use { input ->
                if (start > 0) {
                    var skipped = 0L
                    while (skipped < start) {
                        val n = input.skip(start - skipped)
                        if (n <= 0) throw IllegalStateException(tr("本地文件比断点短，无法续传", "The local file is shorter than the resume point; cannot resume"))
                        skipped += n
                    }
                    onProgress(start)
                }
                Files.newOutputStream(part, *options).use { output ->
                    val buffer = ByteArray(128 * 1024)
                    var sent = start
                    while (true) {
                        if (cancelled()) throw java.util.concurrent.CancellationException(tr("上传已取消", "Upload cancelled"))
                        val read = input.read(buffer)
                        if (read < 0) break
                        output.write(buffer, 0, read)
                        sent += read
                        onProgress(sent)
                    }
                }
            }
            if (overwrite) Files.move(part, target, StandardCopyOption.REPLACE_EXISTING) else Files.move(part, target)
        } catch (e: Exception) {
            // Keep the .part file on failure/cancel so a paused task can resume from it.
            throw e
        }
    }

    override fun delete(path: String) {
        connected.value
        Files.deleteIfExists(pathOf(path))
    }

    private fun windowsReason(code: Int): String = when (code) {
        5 -> tr("账号没有访问权限", "The account has no access permission")
        53 -> tr("找不到网络路径", "Network path not found")
        67 -> tr("找不到网络名（共享不存在）", "Network name not found (share does not exist)")
        86 -> tr("账号或密码错误", "Incorrect username or password")
        1219 -> tr("该共享已用其他账号连接", "This share is already connected with another account")
        1326 -> tr("账号或密码错误", "Incorrect username or password")
        1909 -> tr("账号已被锁定", "The account is locked")
        else -> tf("SMB 连接失败（错误 %d）", "SMB connection failed (error %d)", code)
    }
}
