package aurora.features.library

import aurora.core.logging.*
import aurora.core.network.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.util.HexFormat
import kotlin.io.path.isRegularFile

/**
 * Remote artwork loader for user-imported radio/plugin/RSS cover URLs.
 *
 * Security invariants:
 * - Zero built-in third-party domains or hardcoded referers.
 * - Strictly enforces public HTTPS + [HttpClients.SafePublicDns] anti-DNS-rebinding via
 *   [HttpClients.externalPublicClient].
 * - Never sends any personal music-server authentication headers or cookies.
 * - Verifies `Content-Type: image/` and raster magic bytes ([isValidRasterImage]).
 */
internal object RemoteArtwork {
    private const val MAX_BYTES = 4 * 1024 * 1024
    private const val DISK_BUDGET = 96L * 1024 * 1024
    private val memory = LinkedHashMap<String, ByteArray>(32, .75f, true)
    private var memoryBytes = 0L
    private val memoryLock = Any()
    private val diskLock = Any()

    private val root: Path by lazy {
        val base = System.getenv("LOCALAPPDATA")?.takeIf { it.isNotBlank() }
            ?: System.getProperty("java.io.tmpdir")
        Path.of(base, "AuroraMusicWindows", "artwork-cache")
    }

    private fun cacheFile(url: String): Path {
        val hash = MessageDigest.getInstance("SHA-256").digest(url.toByteArray(Charsets.UTF_8))
        return root.resolve(HexFormat.of().formatHex(hash) + ".img")
    }

    suspend fun loadBytes(
        url: String,
        client: OkHttpClient = HttpClients.externalPublicClient(12L),
    ): ByteArray? = withContext(Dispatchers.IO) {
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
                    "Cached artwork read failed (${file.fileName}): ${t.javaClass.simpleName}",
                )
                null
            }
        } else {
            val validated = try {
                HttpClients.validatePublicHttpsUrl(url, resolveDns = false)
            } catch (e: Exception) {
                DiagLogger.warnThrottled(
                    "RemoteArtwork",
                    "invalid|${e.javaClass.simpleName}",
                    "Rejected unsafe remote artwork URL: ${e.javaClass.simpleName}",
                )
                return@withContext null
            }
            val safeTarget = "${validated.scheme}://${validated.host}${validated.encodedPath}"
            val downloaded = try {
                val request = Request.Builder()
                    .url(validated)
                    .header("User-Agent", "AuroraMusic/1.0 (Windows)")
                    .header("Accept", "image/*")
                    .get()
                    .build()
                client.newCall(request).execute().use { response ->
                    if (response.code !in 200..299) {
                        DiagLogger.warnThrottled(
                            "RemoteArtwork",
                            "http|$safeTarget|${response.code}",
                            "Remote artwork HTTP ${response.code} for $safeTarget",
                        )
                        null
                    } else {
                        val ct = response.header("Content-Type").orEmpty()
                        val body = HttpClients.readBoundedBytes(response, MAX_BYTES)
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
                }
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (t: Throwable) {
                DiagLogger.warnThrottled(
                    "RemoteArtwork",
                    "fetch|$safeTarget|${t.javaClass.simpleName}",
                    "Remote artwork fetch failed ($safeTarget): ${t.javaClass.simpleName}",
                )
                null
            } ?: return@withContext null

            persisted = try {
                Files.createDirectories(root)
                val temp = Files.createTempFile(root, "art", ".tmp")
                try {
                    Files.write(temp, downloaded)
                    try {
                        Files.move(temp, file, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
                    } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                        Files.move(temp, file, StandardCopyOption.REPLACE_EXISTING)
                    }
                } finally {
                    Files.deleteIfExists(temp)
                }
                true
            } catch (e: Exception) {
                DiagLogger.warnThrottled("RemoteArtwork", "persist", "Artwork cache write failed: ${e.javaClass.simpleName}")
                false
            }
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
            try {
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
            } catch (e: Exception) {
                DiagLogger.warnThrottled("RemoteArtwork", "trim", "Artwork trim failed: ${e.javaClass.simpleName}")
            }
        }
    }
}
