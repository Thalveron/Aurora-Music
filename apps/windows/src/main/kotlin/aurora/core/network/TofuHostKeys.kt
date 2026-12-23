package aurora.core.network

import com.jcraft.jsch.HostKey
import com.jcraft.jsch.HostKeyRepository
import com.jcraft.jsch.UserInfo
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import aurora.core.i18n.*
import aurora.features.library.*

/**
 * New SFTP keys require an explicitly verified SHA-256 pin. Existing pins cannot be replaced by a probe.
 */
internal class TofuHostKeys(private val file: Path, private val expected: String = "") : HostKeyRepository {
    var pending: String? = null
        private set
    private val fingerprints = LinkedHashMap<String, String>()

    init { load() }

    private fun load() {
        if (!Files.isRegularFile(file)) return
        runCatching {
            Files.readAllLines(file).forEach { line ->
                val trimmed = line.trim()
                if (trimmed.isEmpty() || trimmed.startsWith("#")) return@forEach
                val parts = trimmed.split(Regex("\\s+"), limit = 2)
                if (parts.size == 2) fingerprints[parts[0]] = parts[1]
            }
        }
    }

    private fun save() {
        runCatching {
            Files.createDirectories(file.parent)
            val temp = Files.createTempFile(file.parent, "known_hosts-", ".tmp")
            Files.write(temp, fingerprints.map { (host, fp) -> "$host $fp" })
            Files.move(temp, file, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
        }.getOrThrow()
    }

    fun pin(host: String, port: Int, displayed: String) {
        val cleanHost = host.trim()
        val cleanPin = displayed.trim()
        if (cleanHost.isEmpty() || cleanPin.isEmpty()) return
        require(cleanHost.none { it.isWhitespace() || it.code < 0x20 || it == '\u007f' }) {
            tr("主机名包含非法空白或控制字符", "Host contains invalid whitespace or control characters")
        }
        require(cleanPin.startsWith("SHA256:")) { tr("无效的 SHA256 指纹格式", "Invalid SHA256 fingerprint format") }
        val raw = runCatching { java.util.Base64.getDecoder().decode(cleanPin.removePrefix("SHA256:")) }.getOrNull()
        require(raw != null && raw.size == 32) { tr("无效的 SHA256 指纹格式", "Invalid SHA256 fingerprint format") }
        val hex = raw.joinToString("") { "%02x".format(it) }
        val key = if (port > 0 && port != 22) "[$cleanHost]:$port" else cleanHost
        val existing = fingerprints[key]
        require(existing == null || existing == hex) {
            tr("该主机已绑定不同的 SSH 指纹，请先移除旧指纹后再重新信任", "Host already pinned to a different SSH fingerprint; remove it explicitly first")
        }
        fingerprints[key] = hex
        save()
    }

    override fun check(host: String?, key: ByteArray?): Int {
        if (host == null || key == null) return HostKeyRepository.NOT_INCLUDED
        val fingerprint = sha256(key)
        val displayed = "SHA256:" + java.util.Base64.getEncoder().withoutPadding()
            .encodeToString(MessageDigest.getInstance("SHA-256").digest(key))
        val existing = fingerprints[host]
        return when {
            existing == null -> {
                if (expected != displayed) {
                    pending = displayed
                    return HostKeyRepository.NOT_INCLUDED
                }
                fingerprints[host] = fingerprint
                save()
                HostKeyRepository.OK
            }
            existing == fingerprint -> HostKeyRepository.OK
            else -> HostKeyRepository.CHANGED
        }
    }

    override fun add(hostkey: HostKey?, userinfo: UserInfo?) = Unit

    override fun remove(host: String?, type: String?) {
        if (host == null) return
        fingerprints.keys.removeIf { it == host || it.startsWith("$host:") }
        save()
    }

    override fun remove(host: String?, type: String?, key: ByteArray?) {
        if (host == null || key == null) return
        if (fingerprints[host] == sha256(key)) {
            fingerprints.remove(host)
            save()
        }
    }

    override fun getKnownHostsRepositoryID(): String = file.toString()

    override fun getHostKey(): Array<HostKey> = emptyArray()

    override fun getHostKey(host: String?, type: String?): Array<HostKey> = emptyArray()

    private fun sha256(bytes: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
}
