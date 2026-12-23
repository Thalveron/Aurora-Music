package aurora.features.library

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.nio.file.Files
import java.nio.file.Path
import java.security.MessageDigest
import java.time.Duration
import java.util.HexFormat
import kotlin.io.path.isRegularFile
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*

/**
 * Remote podcast/radio artwork. Metadata comes from third-party feeds, so this keeps a
 * bounded on-disk cache and never lets a single response grow without limit.
 */
internal object RemoteArtwork {
    private const val MAX_BYTES = 4 * 1024 * 1024
    private const val DISK_BUDGET = 96L * 1024 * 1024
    private val http get() = sharedHttpNoRedirect
    private val memory = LinkedHashMap<String, ByteArray>(32, .75f, true)
    private var memoryBytes = 0L
    private val memoryLock = Any()
    private val diskLock = Any()

    private val root: Path by lazy {
        val base = System.getenv("LOCALAPPDATA")?.takeIf { it.isNotBlank() }
            ?: System.getProperty("java.io.tmpdir")
        Path.of(base, "AuroraMusicWindows", "artwork-cache")
    }

    private fun safeUrl(value: String): URI? = runCatching {
        val uri = URI(value.trim())
        require(uri.scheme == "http" || uri.scheme == "https")
        require(!uri.host.isNullOrBlank() && uri.userInfo == null)
        uri
    }.getOrNull()

    private fun cacheFile(url: String): Path {
        val hash = MessageDigest.getInstance("SHA-256").digest(url.toByteArray())
        return root.resolve(HexFormat.of().formatHex(hash) + ".img")
    }

    private fun refererFor(uri: URI): String? {
        val host = uri.host?.lowercase().orEmpty()
        return when {
            host.endsWith("gtimg.cn") || host.endsWith("qpic.cn") || host.endsWith("qq.com") -> "https://y.qq.com/"
            host.endsWith("126.net") || host.endsWith("163.com") -> "https://music.163.com/"
            host.endsWith("hdslb.com") || host.endsWith("bilibili.com") -> "https://www.bilibili.com/"
            host.endsWith("kugou.com") || host.endsWith("kgimg.com") -> "https://www.kugou.com/"
            host.endsWith("kuwo.cn") -> "https://www.kuwo.cn/"
            host.endsWith("migu.cn") -> "https://music.migu.cn/"
            else -> null
        }
    }

    suspend fun loadBytes(url: String): ByteArray? = withContext(Dispatchers.IO) {
        if (url.isBlank()) return@withContext null
        synchronized(memoryLock) { memory[url] }?.let { return@withContext it }
        val file = cacheFile(url)
        var persisted = false
        val bytes = if (file.isRegularFile()) {
            try {
                Files.readAllBytes(file)
            } catch (t: Throwable) {
                DiagLogger.warnThrottled(
                    "RemoteArtwork",
                    "disk|${file.fileName}|${t.javaClass.simpleName}",
                    "Cached artwork read failed (${file.fileName}): ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
                )
                null
            }
        } else {
            val uri = safeUrl(url) ?: return@withContext null
            val safeTarget = "${uri.scheme}://${uri.host}${if (uri.port > 0) ":${uri.port}" else ""}${uri.rawPath.orEmpty()}"
            val downloaded = try {
                val builder = HttpRequest.newBuilder(publicContent(uri)).timeout(Duration.ofSeconds(12))
                    .header("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AuroraMusic/1.0")
                refererFor(uri)?.let { builder.header("Referer", it) }
                val response = http.send(builder.GET().build(), limitedBytes(MAX_BYTES))
                if (response.statusCode() !in 200..299) {
                    DiagLogger.warnThrottled(
                        "RemoteArtwork",
                        "http|$safeTarget|${response.statusCode()}",
                        "Remote artwork HTTP ${response.statusCode()} for $safeTarget",
                    )
                    null
                } else {
                    val ct = response.headers().firstValue("Content-Type").orElse("")
                    val body = response.body()
                    if (isValidRasterImage(body, ct)) {
                        body
                    } else {
                        DiagLogger.warnThrottled(
                            "RemoteArtwork",
                            "mime|$safeTarget",
                            "Remote artwork rejected non-image payload for $safeTarget",
                        )
                        null
                    }
                }
            } catch (t: Throwable) {
                DiagLogger.warnThrottled(
                    "RemoteArtwork",
                    "fetch|$safeTarget|${t.javaClass.simpleName}",
                    "Remote artwork fetch failed ($safeTarget): ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
                )
                null
            } ?: return@withContext null
            persisted = runCatching {
                Files.createDirectories(root)
                val temp = Files.createTempFile(root, "art", ".part")
                try {
                    Files.write(temp, downloaded)
                    Files.move(temp, file, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
                } finally {
                    Files.deleteIfExists(temp)
                }
                true
            }.getOrDefault(false)
            downloaded
        } ?: return@withContext null
        synchronized(memoryLock) {
            memory[url] = bytes
            memoryBytes += bytes.size
            val iterator = memory.entries.iterator()
            while (memoryBytes > 32L * 1024 * 1024 && iterator.hasNext()) {
                val e = iterator.next()
                memoryBytes -= e.value.size
                iterator.remove()
            }
        }
        if (persisted) trimDisk()
        bytes
    }

    private fun trimDisk() {
        synchronized(diskLock) {
            runCatching {
                if (!Files.isDirectory(root)) return
                val files = Files.list(root).use { stream ->
                    stream.filter { it.fileName.toString().endsWith(".img") }.toList()
                }
                var total = files.sumOf { Files.size(it) }
                if (total <= DISK_BUDGET) return
                files.sortedBy { Files.getLastModifiedTime(it) }.forEach { file ->
                    if (total <= DISK_BUDGET) return@forEach
                    total -= Files.size(file)
                    Files.deleteIfExists(file)
                }
            }
        }
    }
}
