package aurora.core.audio

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import java.io.File
import java.io.InputStream
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.nio.file.attribute.FileTime
import java.security.MessageDigest
import java.util.HexFormat
import kotlin.streams.toList
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

@Serializable
internal data class AudioCacheMeta(
    val hash: String,
    val title: String,
    val artist: String = "",
    val album: String = "",
    val format: String = "",
    val isRaw: Boolean = false,
    val sourceKind: String = "SERVER",
    val pluginName: String = "",
    val trackKey: String = "",
    val cachedAt: Long = 0L,
)

/**
 * Byte-for-byte cache for server audio. Files use a non-library extension and live outside
 * the scanner's extensions, so they never appear as local songs or downloads.
 */
internal class AudioCache(initialRoot: Path) {
    private val indexLock = Any()
    private val indexJson = Json { ignoreUnknownKeys = true; prettyPrint = false }
    private fun indexPath(): Path = root.resolve("cache-index.json")

    fun readMetadataIndex(): Map<String, AudioCacheMeta> = synchronized(indexLock) {
        val file = indexPath()
        if (!Files.isRegularFile(file)) return emptyMap()
        try {
            indexJson.decodeFromString<Map<String, AudioCacheMeta>>(Files.readString(file))
        } catch (e: Exception) {
            DiagLogger.warn("AudioCache", "Failed to read cache-index.json: ${e.message}")
            emptyMap()
        }
    }

    fun saveMetadata(meta: AudioCacheMeta) = synchronized(indexLock) {
        try {
            Files.createDirectories(root)
            val current = readMetadataIndex().toMutableMap()
            current[meta.hash] = meta
            writeMetadataIndexLocked(current)
        } catch (e: Exception) {
            DiagLogger.warn("AudioCache", "Failed to save cache metadata for ${meta.hash}: ${e.message}")
        }
    }

    fun removeMetadata(hash: String) = synchronized(indexLock) {
        try {
            val current = readMetadataIndex().toMutableMap()
            if (current.remove(hash) != null) {
                writeMetadataIndexLocked(current)
            }
        } catch (e: Exception) {
            DiagLogger.warn("AudioCache", "Failed to remove cache metadata for $hash: ${e.message}")
        }
    }

    private fun pruneMetadata(keepHashes: Set<String>) = synchronized(indexLock) {
        try {
            val current = readMetadataIndex()
            if (current.isEmpty()) return
            val filtered = current.filterKeys { it in keepHashes }
            if (filtered.size != current.size) {
                writeMetadataIndexLocked(filtered)
            }
        } catch (e: Exception) {
            DiagLogger.warn("AudioCache", "Failed to prune cache metadata: ${e.message}")
        }
    }

    private fun writeMetadataIndexLocked(map: Map<String, AudioCacheMeta>) {
        val file = indexPath()
        val temp = root.resolve("cache-index.tmp")
        Files.writeString(temp, indexJson.encodeToString(map))
        try {
            Files.move(temp, file, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
        } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
            Files.move(temp, file, StandardCopyOption.REPLACE_EXISTING)
        }
    }
    @Volatile
    var root: Path = initialRoot.toAbsolutePath().normalize()
        private set

    // One background cache download at a time; skipping tracks must not accumulate jobs.
    @Volatile private var activeJob: Job? = null
    @Volatile private var activeStream: InputStream? = null
    private val http: HttpClient get() = sharedHttpNoRedirect

    fun setRoot(path: Path) {
        root = path.toAbsolutePath().normalize()
    }

    fun cacheKey(song: Track, bitrate: Int, format: String): String {
        val effectiveBitrate = bitrate.coerceAtLeast(0)
        // Original quality (bitrate == 0) always caches raw untranscoded bytes regardless of the
        // inactive transcode-format preference, and stays distinct from legacy pre-raw entries.
        val effectiveFormat = if (effectiveBitrate == 0) "raw" else format.trim().lowercase()
        val raw = buildString {
            append(song.source).append('\u0000')
            append(song.id).append('\u0000')
            append(effectiveBitrate).append('\u0000')
            append(effectiveFormat)
        }
        val digest = MessageDigest.getInstance("SHA-256").digest(raw.toByteArray(Charsets.UTF_8))
        return HexFormat.of().formatHex(digest)
    }

    private fun target(key: String) = root.resolve("cache-$key.audio").toFile()
    private fun partial(key: String) = root.resolve("cache-$key.part").toFile()

    /** A complete cache file, or null if absent/incomplete. Touches LRU time on access. */
    fun cachedFile(song: Track, bitrate: Int, format: String): File? {
        val key = cacheKey(song, bitrate, format)
        val file = target(key)
        if (!file.isFile || file.length() <= 0) return null
        runCatching { Files.setLastModifiedTime(file.toPath(), FileTime.fromMillis(System.currentTimeMillis())) }
        return file
    }

    fun currentKey(song: Track?, bitrate: Int, format: String): String? =
        song?.takeIf { it.source.isNotEmpty() && it.streamUrl.isEmpty() }?.let { cacheKey(it, bitrate, format) }

    /**
     * Downloads the entire remote file in the background. Playback continues from the server
     * URL; the cache is used for the next start or as an offline fallback once complete.
     */
    fun cancelInFlight() {
        val stream = activeStream
        activeStream = null
        if (stream != null) {
            try { stream.close() } catch (e: Exception) {
                DiagLogger.warnThrottled("audio-cache-cancel", "AudioCache", "Close active stream failed", e)
            }
        }
        activeJob?.cancel()
        activeJob = null
    }

    fun cacheInBackground(
        scope: CoroutineScope,
        song: Track,
        url: String,
        bitrate: Int,
        format: String,
        headers: Map<String, String> = emptyMap(),
        onComplete: (() -> Unit)? = null,
    ) {
        if (song.source.isEmpty() || song.streamUrl.isNotEmpty()) return
        val key = cacheKey(song, bitrate, format)
        val cacheDir = root
        val targetPath = cacheDir.resolve("cache-$key.audio")
        val partPath = cacheDir.resolve("cache-$key.part")
        if (Files.isRegularFile(targetPath) && runCatching { Files.size(targetPath) }.getOrDefault(0L) > 0L) return
        if (activeJob?.isActive == true) return
        val job = scope.launch(Dispatchers.IO) {
            var localStream: InputStream? = null
            try {
                Files.createDirectories(cacheDir)
                val reqBuilder = HttpRequest.newBuilder(URI.create(url)).GET()
                    .header("User-Agent", "Aurora-Music/audio-cache")
                    .timeout(java.time.Duration.ofMinutes(30))
                headers.forEach { (k, v) ->
                    if (k.isNotBlank() && !k.equals("user-agent", ignoreCase = true)) {
                        reqBuilder.header(k, v)
                    }
                }
                val request = reqBuilder.build()
                val response = http.send(request, HttpResponse.BodyHandlers.ofInputStream())
                val statusCode = response.statusCode()
                val contentType = response.headers().firstValue("Content-Type").orElse("")
                    .substringBefore(';').trim().lowercase()
                val maxBytes = 512L * 1024 * 1024
                val contentLengthHeader = response.headers().firstValue("Content-Length").orElse(null)?.trim()
                val expectedLength: Long? = if (contentLengthHeader != null) {
                    contentLengthHeader.toLongOrNull()?.takeIf { it > 0L }
                        ?: error("invalid Content-Length: $contentLengthHeader")
                } else {
                    null
                }
                if (expectedLength != null && expectedLength > maxBytes) {
                    error("audio cache file exceeds limit: $expectedLength")
                }

                var total = 0L
                var reachedEof = false
                response.body().use { input ->
                    localStream = input
                    activeStream = input
                    if (statusCode != 200) {
                        error("HTTP $statusCode")
                    }
                    if (contentType in setOf("application/json", "text/xml", "application/xml", "text/html", "text/plain")) {
                        error("non-audio error response: $contentType")
                    }
                    val buf = ByteArray(64 * 1024)
                    Files.newOutputStream(partPath).use { output ->
                        while (true) {
                            coroutineContext.ensureActive()
                            val n = input.read(buf)
                            if (n < 0) {
                                reachedEof = true
                                break
                            }
                            if (n == 0) continue
                            total += n
                            if (total > maxBytes) error("audio cache file exceeds limit")
                            if (expectedLength != null && total > expectedLength) {
                                error("audio cache response exceeded Content-Length ($total > $expectedLength)")
                            }
                            output.write(buf, 0, n)
                        }
                        output.flush()
                    }
                }
                coroutineContext.ensureActive()
                if (!reachedEof) error("audio cache stream did not reach EOF")
                if (total <= 0L) error("empty response")
                if (expectedLength != null && total != expectedLength) {
                    error("truncated audio cache response: got $total of $expectedLength bytes")
                }
                val partSize = Files.size(partPath)
                if (partSize <= 0L || partSize != total) {
                    error("audio cache part size mismatch: disk=$partSize written=$total")
                }
                try {
                    Files.move(partPath, targetPath, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
                } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                    Files.move(partPath, targetPath, StandardCopyOption.REPLACE_EXISTING)
                }
                Files.setLastModifiedTime(targetPath, FileTime.fromMillis(System.currentTimeMillis()))
                val isRaw = bitrate <= 0
                val fmtLabel = if (isRaw) song.format.ifBlank { "RAW" }.uppercase() else format.trim().uppercase()
                saveMetadata(
                    AudioCacheMeta(
                        hash = key,
                        title = song.title,
                        artist = song.artist,
                        album = song.album,
                        format = fmtLabel,
                        isRaw = isRaw,
                        sourceKind = song.sourceKind.name,
                        pluginName = song.pluginName,
                        trackKey = song.key,
                        cachedAt = System.currentTimeMillis(),
                    ),
                )
                onComplete?.invoke()
            } catch (e: CancellationException) {
                try { Files.deleteIfExists(partPath) } catch (delEx: Exception) {
                    DiagLogger.warnThrottled("audio-cache-del", "AudioCache", "Delete part on cancel failed", delEx)
                }
                throw e
            } catch (e: Exception) {
                DiagLogger.warnThrottled("audio-cache", "AudioCache", "Background cache failed for ${song.id}", e)
                try { Files.deleteIfExists(partPath) } catch (delEx: Exception) {
                    DiagLogger.warnThrottled("audio-cache-del", "AudioCache", "Delete part after failure failed", delEx)
                }
            } finally {
                if (localStream != null && activeStream === localStream) {
                    activeStream = null
                }
            }
        }
        activeJob = job
        job.invokeOnCompletion {
            val stream = activeStream
            if (activeJob === job) {
                activeJob = null
                activeStream = null
                if (stream != null) {
                    try { stream.close() } catch (e: Exception) {
                        DiagLogger.warnThrottled("audio-cache-close", "AudioCache", "Close stream on completion failed", e)
                    }
                }
            }
        }
    }

    fun totalBytes(): Long = runCatching {
        if (!Files.isDirectory(root)) return 0
        Files.walk(root).use { stream ->
            stream.filter { Files.isRegularFile(it) && it.fileName.toString().let { n -> n.endsWith(".audio") || n.endsWith(".part") } }
                .mapToLong { runCatching { Files.size(it) }.getOrDefault(0) }.sum()
        }
    }.getOrDefault(0)

    /**
     * Retention first, then LRU capacity. [preserve] is the currently playing cache key and
     * is never removed.
     */
    fun cleanup(limitBytes: Long, retentionHours: Int, preserve: String?) {
        if (!Files.isDirectory(root)) return
        val now = System.currentTimeMillis()
        val files = runCatching {
            Files.walk(root).use { stream ->
                stream.filter { Files.isRegularFile(it) && it.fileName.toString().endsWith(".audio") }
                    .map { it to runCatching { Files.getLastModifiedTime(it).toMillis() }.getOrDefault(0L) }
                    .toList()
            }
        }.getOrDefault(emptyList())
        for ((path, modified) in files) {
            if (path.fileName.toString() == "cache-$preserve.audio") continue
            if (retentionHours > 0 && now - modified > retentionHours * 3_600_000L) {
                runCatching { Files.deleteIfExists(path) }
            }
        }
        if (limitBytes > 0) {
            val remaining = files.filter { Files.isRegularFile(it.first) }.sortedBy { it.second }
            var total = remaining.sumOf { runCatching { Files.size(it.first) }.getOrDefault(0L) }
            for ((path, _) in remaining) {
                if (total <= limitBytes) break
                if (path.fileName.toString() == "cache-$preserve.audio") continue
                val size = runCatching { Files.size(path) }.getOrDefault(0L)
                if (runCatching { Files.deleteIfExists(path) }.getOrDefault(false)) total -= size
            }
        }
        val keptHashes = files
            .filter { Files.isRegularFile(it.first) }
            .map { it.first.fileName.toString().removePrefix("cache-").removeSuffix(".audio") }
            .toSet()
        pruneMetadata(keptHashes)
    }

    fun clear(preserve: String?) {
        if (!Files.isDirectory(root)) return
        try {
            Files.walk(root).use { stream ->
                stream.filter { Files.isRegularFile(it) }.forEach { path ->
                    val name = path.fileName.toString()
                    if (name == "cache-$preserve.audio") return@forEach
                    if (name.endsWith(".audio") || name.endsWith(".part")) {
                        try { Files.deleteIfExists(path) } catch (e: Exception) {
                            DiagLogger.warnThrottled("audio-cache-clear", "AudioCache", "Delete $name failed: ${e.message}")
                        }
                    }
                }
            }
            pruneMetadata(if (preserve != null) setOf(preserve) else emptySet())
        } catch (e: Exception) {
            DiagLogger.warn("AudioCache", "Clear cache failed: ${e.message}")
        }
    }

    fun directory(): File = root.toFile()
}
