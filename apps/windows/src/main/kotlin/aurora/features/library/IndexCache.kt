package aurora.features.library

import java.nio.file.Files
import java.nio.file.Path
import kotlinx.serialization.builtins.ListSerializer
import kotlinx.serialization.json.Json
import aurora.core.logging.*

/**
 * Keeps the last scanned server catalogue on disk so "all music" has content the moment the
 * app starts, without waiting for every server to answer. The file is a cache: if it is
 * missing or broken the app simply scans again.
 */
internal object IndexCache {
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
    private val serializer = ListSerializer(Track.serializer())
    private val writeLock = Any()

    fun path(nextTo: Path): Path = nextTo.resolveSibling("remote-index.json")

    fun load(file: Path): List<Track> {
        if (!Files.isRegularFile(file)) return emptyList()
        return try {
            json.decodeFromString(serializer, Files.readString(file)).map { it.withDecodedMetadata() }
        } catch (e: Exception) {
            DiagLogger.warn("IndexCache", "Failed loading remote-index.json: ${e.javaClass.simpleName}: ${e.message}")
            emptyList()
        }
    }

    fun save(file: Path, tracks: Collection<Track>): Boolean = synchronized(writeLock) {
        val target = file.toAbsolutePath()
        var temp: Path? = null
        try {
            target.parent?.let { if (!Files.isDirectory(it)) Files.createDirectories(it) }
            temp = Files.createTempFile(target.parent, "index-", ".tmp")
            Files.writeString(temp, json.encodeToString(serializer, tracks.toList()))
            try {
                Files.move(temp, target, java.nio.file.StandardCopyOption.ATOMIC_MOVE, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
            } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                Files.move(temp, target, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
            }
            true
        } catch (e: Exception) {
            DiagLogger.warn("IndexCache", "Failed saving remote-index.json: ${e.javaClass.simpleName}: ${e.message}")
            false
        } finally {
            temp?.let {
                try {
                    Files.deleteIfExists(it)
                } catch (delEx: Exception) {
                    DiagLogger.warn("IndexCache", "Failed deleting temp index file", delEx)
                }
            }
        }
    }
}
