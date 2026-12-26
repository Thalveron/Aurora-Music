package aurora.features.library

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import java.io.BufferedReader
import java.io.File
import java.io.FileDescriptor
import java.io.FileOutputStream
import java.io.InputStreamReader
import java.io.PrintStream
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.util.HexFormat
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import aurora.core.app.*
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.playback.*
import aurora.features.servers.*

internal fun BackendContext.handleLibraryCommand(cmd: String?, command: JsonObject): Boolean {
    when (cmd) {
        "home" -> {
            val req = number(command, "req") ?: 0
            val forceRefresh = text(command, "refresh").equals("true", ignoreCase = true)
            val deferred = synchronized(homeInFlightLock) {
                val existing = homeInFlight
                if (existing != null && !existing.isCompleted && (!forceRefresh || homeInFlightForce)) {
                    existing
                } else {
                    val created = kotlinx.coroutines.CompletableDeferred<Pair<List<Track>, Map<String, List<Track>>>>()
                    homeInFlight = created
                    homeInFlightForce = forceRefresh
                    ioScope.launch {
                        try {
                            val all = desk.allSongs()
                            val sections = desk.homeSections(forceServerQuery = forceRefresh, precomputedAll = all)
                            created.complete(all to sections)
                        } catch (t: Throwable) {
                            created.completeExceptionally(t)
                        } finally {
                            synchronized(homeInFlightLock) {
                                if (homeInFlight === created) {
                                    homeInFlight = null
                                    homeInFlightForce = false
                                }
                            }
                        }
                    }
                    created
                }
            }
            ioScope.launch {
                val (all, sections) = try {
                    deferred.await()
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (ex: Throwable) {
                    DiagLogger.warn("BackendLibrary.home", "Home load failed: ${ex.javaClass.simpleName}: ${ex.message}")
                    send(buildJsonObject {
                        put("type", "commandError")
                        put("req", req)
                        put("error", ex.message ?: ex.javaClass.simpleName)
                    }.toString())
                    return@launch
                }
                val allCollapsed = scopeTracks("all", "", "")
                val albumTrackCounts = LinkedHashMap<String, Int>()
                for (t in allCollapsed) {
                    val alb = t.album.trim()
                    if (alb.isEmpty()) continue
                    val art = t.albumArtist.ifBlank { t.artist }.trim()
                    val key = "${alb.lowercase()}|${art.lowercase()}"
                    albumTrackCounts[key] = (albumTrackCounts[key] ?: 0) + 1
                }
                val enrichedSections = LinkedHashMap<String, List<Track>>(sections.size)
                sections.forEach { (sectionKey, list) ->
                    val enriched = enrichTracksFromLiveLibrary(list)
                    enrichedSections[sectionKey] = if (desk.session.mergeVersions && enriched.size > 1) {
                        TrackVersions.collapseTracks(
                            tracks = enriched,
                            preference = desk.session.versionPreference,
                            formatProvider = { desk.formatOf(it) },
                            specsProvider = { desk.audioSpecsOf(it) },
                            bytesProvider = { desk.fileBytesOf(it) },
                            pathProvider = { desk.filePathOf(it) },
                            manualVersions = desk.session.manualTrackVersions,
                        )
                    } else {
                        enriched
                    }
                }
                send(buildJsonObject {
                    put("type", "home")
                    put("req", req)
                    put("connected", desk.connectedServerCount())
                    put("songs", allCollapsed.size)
                    put("albums", albumTrackCounts.size.takeIf { it > 0 } ?: allCollapsed.distinctBy { it.albumGroup }.size)
                    put("playlists", desk.session.playlists.size + desk.serverPlaylists.values.sumOf { it.size })
                    put("hidden", buildJsonArray {
                        desk.session.hiddenHome.forEach { add(kotlinx.serialization.json.JsonPrimitive(it.name)) }
                    })
                    put("albumTrackCounts", buildJsonObject {
                        albumTrackCounts.forEach { (k, v) -> put(k, v) }
                    })
                    put("sections", buildJsonObject {
                        enrichedSections.forEach { (key, list) ->
                            put(key, buildJsonArray { list.forEach { add(trackJson(it)) } })
                        }
                    })
                }.toString())
            }
        }
        "history" -> {
            val req = number(command, "req") ?: 0
            val playedMap = desk.session.historyPlayedAt
            val enrichedHistory = enrichTracksFromLiveLibrary(desk.session.history)
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("tracks", buildJsonArray {
                    enrichedHistory.forEach { track ->
                        val base = trackJson(track).jsonObject
                        add(buildJsonObject {
                            base.forEach { (k, v) -> put(k, v) }
                            put("playedAt", playedMap[track.key] ?: 0L)
                        })
                    }
                })
            }.toString())
        }
        "clearHistory" -> {
            val req = number(command, "req") ?: 0
            desk.clearHistory()
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
            }.toString())
        }
        "offlineSummary" -> {
            val req = number(command, "req") ?: 0
            val cacheRoot = desk.audioCache.root
            val activeKey = desk.audioCache.currentKey(desk.track, desk.session.bitrate, desk.session.format)
            val activeFileName = activeKey?.let { "cache-$it.audio" }
            val currentLocalPath = desk.track?.takeIf { it.isLocalTrack }?.id?.let {
                try { java.nio.file.Path.of(it).toAbsolutePath().normalize() } catch (_: Exception) { null }
            }

            // Build lookup from cache hash -> (Track, isRaw, formatLabel)
            data class CacheMeta(val track: Track, val isRaw: Boolean, val formatLabel: String)
            val cacheLookup = HashMap<String, CacheMeta>()
            val knownServerTracks = (
                desk.remoteTracks() +
                    desk.session.history +
                    desk.session.favorites +
                    desk.session.playlists.values.flatten()
                ).filter { it.source.isNotEmpty() && it.streamUrl.isEmpty() }.distinctBy { it.key }
            val curBitrate = desk.session.bitrate
            val curFmt = desk.session.format.ifBlank { "opus" }
            val candidateFormats = listOf(curFmt, "flac", "opus", "mp3", "aac").distinct()
            for (t in knownServerTracks) {
                val rawKey = desk.audioCache.cacheKey(t, 0, "raw")
                cacheLookup.putIfAbsent(rawKey, CacheMeta(t, true, t.format.ifBlank { "RAW" }.uppercase()))
                if (curBitrate > 0) {
                    for (fmt in candidateFormats) {
                        val k = desk.audioCache.cacheKey(t, curBitrate, fmt)
                        cacheLookup.putIfAbsent(k, CacheMeta(t, false, fmt.uppercase()))
                    }
                }
            }

            data class OfflineEntry(
                val id: String,
                val title: String,
                val artist: String,
                val album: String,
                val kind: String,
                val sourceKind: String,
                val pluginName: String,
                val format: String,
                val samplingRate: Int,
                val bitDepth: Int,
                val channelCount: Int,
                val bitRate: Int,
                val isRaw: Boolean,
                val isOrphan: Boolean,
                val sizeBytes: Long,
                val modifiedAt: Long,
                val filePath: String,
                val trackKey: String,
                val playing: Boolean,
            )

            val savedIndex = desk.audioCache.readMetadataIndex()
            val entries = ArrayList<OfflineEntry>()
            var audioCacheBytes = 0L
            var orphanCount = 0
            var orphanBytes = 0L
            if (Files.isDirectory(cacheRoot)) {
                try {
                    Files.list(cacheRoot).use { stream ->
                        stream.filter { Files.isRegularFile(it) }.forEach { path ->
                            val name = path.fileName.toString()
                            val size = try { Files.size(path) } catch (_: Exception) { 0L }
                            if (name.endsWith(".part")) {
                                audioCacheBytes += size
                                return@forEach
                            }
                            if (!name.startsWith("cache-") || !name.endsWith(".audio")) return@forEach
                            audioCacheBytes += size
                            val hash = name.removePrefix("cache-").removeSuffix(".audio")
                            val idxMeta = savedIndex[hash]
                            val liveMeta = cacheLookup[hash]
                            val modified = try { Files.getLastModifiedTime(path).toMillis() } catch (_: Exception) { 0L }
                            val isPlaying = activeFileName != null && name == activeFileName

                            if (idxMeta == null && liveMeta != null) {
                                desk.audioCache.saveMetadata(
                                    AudioCacheMeta(
                                        hash = hash,
                                        title = liveMeta.track.title,
                                        artist = liveMeta.track.artist,
                                        album = liveMeta.track.album,
                                        format = liveMeta.formatLabel,
                                        isRaw = liveMeta.isRaw,
                                        sourceKind = liveMeta.track.sourceKind.name,
                                        pluginName = resolvePluginName(liveMeta.track),
                                        trackKey = liveMeta.track.key,
                                        cachedAt = modified,
                                    ),
                                )
                            }

                            val hasValidMeta = (idxMeta != null && idxMeta.title.isNotBlank()) || liveMeta != null
                            val isOrphan = !hasValidMeta
                            if (isOrphan) {
                                orphanCount++
                                orphanBytes += size
                            }
                            val resolvedTitle = when {
                                idxMeta != null && idxMeta.title.isNotBlank() -> idxMeta.title
                                liveMeta != null && liveMeta.track.title.isNotBlank() -> liveMeta.track.title
                                else -> hash.take(12)
                            }
                            val resolvedArtist = idxMeta?.artist?.ifBlank { liveMeta?.track?.artist.orEmpty() }
                                ?: liveMeta?.track?.artist.orEmpty()
                            val resolvedAlbum = idxMeta?.album?.ifBlank { liveMeta?.track?.album.orEmpty() }
                                ?: liveMeta?.track?.album.orEmpty()
                            val resolvedFormat = idxMeta?.format?.ifBlank { liveMeta?.formatLabel ?: "AUDIO" }
                                ?: liveMeta?.formatLabel ?: "AUDIO"
                            val resolvedIsRaw = idxMeta?.isRaw ?: liveMeta?.isRaw ?: false
                            val resolvedSourceKind = if (isOrphan) "ORPHAN" else (idxMeta?.sourceKind ?: liveMeta?.track?.sourceKind?.name ?: "SERVER")
                            val resolvedPluginName = idxMeta?.pluginName?.ifBlank { liveMeta?.track?.let { resolvePluginName(it) }.orEmpty() }
                                ?: liveMeta?.track?.let { resolvePluginName(it) }.orEmpty()
                            val resolvedTrackKey = idxMeta?.trackKey?.ifBlank { liveMeta?.track?.key.orEmpty() }
                                ?: liveMeta?.track?.key.orEmpty()
                            val resolvedTrack = liveMeta?.track ?: resolvedTrackKey.takeIf { it.isNotEmpty() }?.let(::findTrack)
                            val specs = resolvedTrack?.let { desk.audioSpecsOf(it) }

                            entries += OfflineEntry(
                                id = "cache:$hash",
                                title = resolvedTitle,
                                artist = resolvedArtist,
                                album = resolvedAlbum,
                                kind = "cache",
                                sourceKind = resolvedSourceKind,
                                pluginName = resolvedPluginName,
                                format = resolvedFormat,
                                samplingRate = specs?.samplingRate ?: (resolvedTrack?.samplingRate ?: 0),
                                bitDepth = specs?.bitDepth ?: (resolvedTrack?.bitDepth ?: 0),
                                channelCount = specs?.channelCount ?: (resolvedTrack?.channelCount ?: 0),
                                bitRate = specs?.bitRate ?: (resolvedTrack?.bitRate ?: 0),
                                isRaw = resolvedIsRaw,
                                isOrphan = isOrphan,
                                sizeBytes = size,
                                modifiedAt = modified,
                                filePath = path.toAbsolutePath().normalize().toString(),
                                trackKey = resolvedTrackKey,
                                playing = isPlaying,
                            )
                        }
                    }
                } catch (e: Exception) {
                    DiagLogger.warn("OfflineSummary", "Failed to scan audio cache dir: ${e.message}")
                }
            }

            // Scan explicit download directory (or app downloads dir); never treat user's local library folders as downloads.
            val explicitDownloadDir = desk.session.downloadDir.trim()
                .takeIf { it.isNotEmpty() }
                ?.let { try { java.nio.file.Path.of(it).toAbsolutePath().normalize() } catch (_: Exception) { null } }
                ?.takeIf { Files.isDirectory(it) }
            val defaultDownloadDir = File(dataDir, "downloads").toPath().toAbsolutePath().normalize()
            val scanDownloadDirs = listOfNotNull(explicitDownloadDir, defaultDownloadDir.takeIf { Files.isDirectory(it) }).distinct()
            val audioExts = setOf("flac", "mp3", "m4a", "aac", "opus", "ogg", "wav", "wma", "alac", "aiff", "dsf", "dff", "ape", "wv")
            var downloadBytes = 0L
            for (dlDir in scanDownloadDirs) {
                try {
                    Files.walk(dlDir, 3).use { stream ->
                        stream.filter { Files.isRegularFile(it) }.forEach { path ->
                            val ext = path.fileName.toString().substringAfterLast('.', "").lowercase()
                            if (ext !in audioExts) return@forEach
                            val norm = path.toAbsolutePath().normalize()
                            val size = try { Files.size(norm) } catch (_: Exception) { 0L }
                            val modified = try { Files.getLastModifiedTime(norm).toMillis() } catch (_: Exception) { 0L }
                            downloadBytes += size
                            val stem = path.fileName.toString().substringBeforeLast('.')
                            val isPlaying = currentLocalPath != null && norm == currentLocalPath
                            entries += OfflineEntry(
                                id = "download:${norm}",
                                title = stem,
                                artist = "",
                                album = dlDir.fileName?.toString().orEmpty(),
                                kind = "download",
                                sourceKind = "LOCAL",
                                pluginName = "",
                                format = ext.uppercase(),
                                samplingRate = 0,
                                bitDepth = 0,
                                channelCount = 0,
                                bitRate = 0,
                                isRaw = ext in setOf("flac", "wav", "alac", "aiff", "dsf", "dff", "ape", "wv"),
                                isOrphan = false,
                                sizeBytes = size,
                                modifiedAt = modified,
                                filePath = norm.toString(),
                                trackKey = "",
                                playing = isPlaying,
                            )
                        }
                    }
                } catch (e: Exception) {
                    DiagLogger.warn("OfflineSummary", "Failed to scan download dir $dlDir: ${e.message}")
                }
            }

            // Calculate artwork cache size across artworkCache and coverDir (deduplicated)
            val artDirs = listOf(desk.file.artworkCache.toAbsolutePath().normalize(), coverDir.toPath().toAbsolutePath().normalize()).distinct()
            var artworkCacheBytes = 0L
            for (artDir in artDirs) {
                if (!Files.isDirectory(artDir)) continue
                try {
                    Files.walk(artDir).use { stream ->
                        stream.filter { Files.isRegularFile(it) }.forEach { p ->
                            artworkCacheBytes += try { Files.size(p) } catch (_: Exception) { 0L }
                        }
                    }
                } catch (e: Exception) {
                    DiagLogger.warn("OfflineSummary", "Failed to measure artwork cache $artDir: ${e.message}")
                }
            }

            val sorted = entries.sortedByDescending { it.modifiedAt }
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("totalBytes", audioCacheBytes + artworkCacheBytes + downloadBytes)
                put("audioCacheBytes", audioCacheBytes)
                put("artworkCacheBytes", artworkCacheBytes)
                put("downloadBytes", downloadBytes)
                put("itemCount", sorted.size)
                put("orphanCount", orphanCount)
                put("orphanBytes", orphanBytes)
                put("audioCacheDir", cacheRoot.toString())
                put("downloadDir", (explicitDownloadDir ?: defaultDownloadDir).toString())
                put("items", buildJsonArray {
                    sorted.forEach { item ->
                        add(buildJsonObject {
                            put("id", item.id)
                            put("title", item.title)
                            put("artist", item.artist)
                            put("album", item.album)
                            put("kind", item.kind)
                            put("sourceKind", item.sourceKind)
                            if (item.pluginName.isNotEmpty()) put("pluginName", item.pluginName)
                            put("format", item.format)
                            if (item.samplingRate > 0) put("samplingRate", item.samplingRate)
                            if (item.bitDepth > 0) put("bitDepth", item.bitDepth)
                            if (item.channelCount > 0) put("channelCount", item.channelCount)
                            if (item.bitRate > 0) put("bitRate", item.bitRate)
                            put("isRaw", item.isRaw)
                            put("isOrphan", item.isOrphan)
                            put("sizeBytes", item.sizeBytes)
                            put("modifiedAt", item.modifiedAt)
                            put("filePath", item.filePath)
                            put("trackKey", item.trackKey)
                            put("playing", item.playing)
                        })
                    }
                })
            }.toString())
        }
        "clearOrphanCache" -> {
            val req = number(command, "req") ?: 0
            val cacheRoot = desk.audioCache.root
            val activeKey = desk.audioCache.currentKey(desk.track, desk.session.bitrate, desk.session.format)
            val activeFileName = activeKey?.let { "cache-$it.audio" }
            val savedIndex = desk.audioCache.readMetadataIndex()
            val knownHashes = HashSet<String>()
            savedIndex.forEach { (h, meta) -> if (meta.title.isNotBlank()) knownHashes += h }
            val knownServerTracks = (
                desk.remoteTracks() +
                    desk.session.history +
                    desk.session.favorites +
                    desk.session.playlists.values.flatten()
                ).filter { it.source.isNotEmpty() && it.streamUrl.isEmpty() }.distinctBy { it.key }
            val curBitrate = desk.session.bitrate
            val curFmt = desk.session.format.ifBlank { "opus" }
            val candidateFormats = listOf(curFmt, "flac", "opus", "mp3", "aac").distinct()
            for (t in knownServerTracks) {
                knownHashes += desk.audioCache.cacheKey(t, 0, "raw")
                if (curBitrate > 0) {
                    for (fmt in candidateFormats) {
                        knownHashes += desk.audioCache.cacheKey(t, curBitrate, fmt)
                    }
                }
            }
            var deleted = 0
            if (Files.isDirectory(cacheRoot)) {
                try {
                    Files.list(cacheRoot).use { stream ->
                        stream.filter { Files.isRegularFile(it) }.forEach { path ->
                            val name = path.fileName.toString()
                            if (!name.startsWith("cache-") || !name.endsWith(".audio")) return@forEach
                            if (activeFileName != null && name == activeFileName) return@forEach
                            val hash = name.removePrefix("cache-").removeSuffix(".audio")
                            if (hash !in knownHashes) {
                                try {
                                    if (Files.deleteIfExists(path)) {
                                        desk.audioCache.removeMetadata(hash)
                                        deleted++
                                    }
                                } catch (e: Exception) {
                                    DiagLogger.warn("OfflineCache", "Delete orphan $name failed: ${e.message}")
                                }
                            }
                        }
                    }
                } catch (e: Exception) {
                    DiagLogger.warn("OfflineCache", "Clear orphan cache failed: ${e.message}")
                }
            }
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("deleted", deleted)
            }.toString())
        }
        "clearArtworkCache" -> {
            val req = number(command, "req") ?: 0
            val activeCover = coverPath.get().takeIf { it.isNotBlank() }?.let {
                try { java.nio.file.Path.of(it).toAbsolutePath().normalize() } catch (_: Exception) { null }
            }
            val artDirs = listOf(desk.file.artworkCache.toAbsolutePath().normalize(), coverDir.toPath().toAbsolutePath().normalize()).distinct()
            var deleted = 0
            for (artDir in artDirs) {
                if (!Files.isDirectory(artDir)) continue
                try {
                    Files.walk(artDir).use { stream ->
                        stream.filter { Files.isRegularFile(it) }.forEach { p ->
                            val norm = p.toAbsolutePath().normalize()
                            if (activeCover != null && norm == activeCover) return@forEach
                            try {
                                if (Files.deleteIfExists(norm)) deleted++
                            } catch (e: Exception) {
                                DiagLogger.warnThrottled("clear-artwork", "OfflineCache", "Skip deleting artwork file $norm: ${e.message}")
                            }
                        }
                    }
                } catch (e: Exception) {
                    DiagLogger.warn("OfflineCache", "Clear artwork cache failed for $artDir: ${e.message}")
                }
            }
            scopeCoverCache.clear()
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("deleted", deleted)
            }.toString())
        }
        "deleteOfflineItem" -> {
            val req = number(command, "req") ?: 0
            val kind = text(command, "kind").orEmpty()
            val filePathStr = text(command, "filePath").orEmpty()
            var deleted = false
            var errorMsg = ""
            if (filePathStr.isNotBlank()) {
                try {
                    val target = java.nio.file.Path.of(filePathStr).toAbsolutePath().normalize()
                    val cacheRoot = desk.audioCache.root.toAbsolutePath().normalize()
                    val explicitDownloadDir = desk.session.downloadDir.trim()
                        .takeIf { it.isNotEmpty() }
                        ?.let { try { java.nio.file.Path.of(it).toAbsolutePath().normalize() } catch (_: Exception) { null } }
                    val defaultDownloadDir = File(dataDir, "downloads").toPath().toAbsolutePath().normalize()

                    val allowed = when (kind) {
                        "cache" -> target.startsWith(cacheRoot) && target.fileName.toString().endsWith(".audio")
                        "download" -> (explicitDownloadDir != null && target.startsWith(explicitDownloadDir)) ||
                            target.startsWith(defaultDownloadDir)
                        else -> false
                    }
                    val activeKey = desk.audioCache.currentKey(desk.track, desk.session.bitrate, desk.session.format)
                    val isPlayingCache = kind == "cache" && activeKey != null && target.fileName.toString() == "cache-$activeKey.audio"
                    val isPlayingLocal = desk.track?.takeIf { it.isLocalTrack }?.id?.let {
                        try { java.nio.file.Path.of(it).toAbsolutePath().normalize() == target } catch (_: Exception) { false }
                    } == true

                    when {
                        !allowed -> errorMsg = "File outside managed cache/download directory"
                        isPlayingCache || isPlayingLocal -> errorMsg = "Currently playing file cannot be deleted"
                        else -> {
                            deleted = Files.deleteIfExists(target)
                            if (deleted && kind == "cache") {
                                val hash = target.fileName.toString().removePrefix("cache-").removeSuffix(".audio")
                                desk.audioCache.removeMetadata(hash)
                            }
                        }
                    }
                } catch (e: Exception) {
                    DiagLogger.warn("OfflineCache", "Delete offline item failed: ${e.message}")
                    errorMsg = e.message ?: "Delete failed"
                }
            }
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("deleted", deleted)
                put("error", errorMsg)
            }.toString())
        }
        "playOfflineItem" -> {
            val req = number(command, "req") ?: 0
            val trackKey = text(command, "trackKey").orEmpty()
            val filePathStr = text(command, "filePath").orEmpty()
            val title = text(command, "title").orEmpty()
            val artist = text(command, "artist").orEmpty()
            val album = text(command, "album").orEmpty()
            val format = text(command, "format").orEmpty()
            val found = trackKey.takeIf { it.isNotBlank() }?.let { findTrack(it) }
            if (found != null) {
                cancelPendingPluginPlay()
                desk.playTracks(listOf(found), 0, requestedKey = found.key)
            } else if (filePathStr.isNotBlank()) {
                val targetPath = try { java.nio.file.Path.of(filePathStr).toAbsolutePath().normalize() } catch (_: Exception) { null }
                val allowedRoots = buildList {
                    add(desk.audioCache.root.toAbsolutePath().normalize())
                    add(dataDir.toPath().toAbsolutePath().normalize())
                    desk.session.folders.forEach { folder ->
                        try { add(java.nio.file.Path.of(folder).toAbsolutePath().normalize()) } catch (_: Exception) { /* ignore invalid saved folder */ }
                    }
                    val customDownloadDir = desk.session.downloadDir.trim()
                    if (customDownloadDir.isNotEmpty()) {
                        try { add(java.nio.file.Path.of(customDownloadDir).toAbsolutePath().normalize()) } catch (_: Exception) { /* ignore invalid saved folder */ }
                    }
                    try { add(File(System.getProperty("user.home"), "Music").toPath().toAbsolutePath().normalize()) } catch (_: Exception) { /* ignore */ }
                }
                if (targetPath != null && java.nio.file.Files.isRegularFile(targetPath) && allowedRoots.any { targetPath.startsWith(it) }) {
                    val localTrack = Track(
                        id = targetPath.toString(),
                        title = title.ifBlank { targetPath.toFile().nameWithoutExtension },
                        artist = artist,
                        album = album,
                        format = format,
                    )
                    cancelPendingPluginPlay()
                    desk.playTracks(listOf(localTrack), 0, requestedKey = localTrack.key)
                } else {
                    DiagLogger.warn("BackendLibrary.playOfflineItem", "Rejected unmanaged or missing offline file path")
                }
            }
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
            }.toString())
        }
        "listeningStats" -> {
            val req = number(command, "req") ?: 0
            val period = text(command, "period")?.lowercase()?.trim().orEmpty().ifEmpty { "all" }
            val statsSource = text(command, "source")?.lowercase()?.trim()
                ?.takeIf { it == "merged" || it == "local" || it == "server" }
                ?: desk.session.statsSource.lowercase().takeIf { it == "merged" || it == "local" || it == "server" }
                ?: "merged"
            val now = System.currentTimeMillis()
            val cutoff = when (period) {
                "week" -> now - 7L * 24L * 3600L * 1000L
                "month" -> now - 30L * 24L * 3600L * 1000L
                else -> 0L
            }
            val knownTracks = LinkedHashMap<String, Track>()
            fun hasCoverHint(t: Track): Boolean =
                t.coverId.isNotBlank() || t.artworkUrl.isNotBlank() || (t.source.isEmpty() && File(t.id).isFile)

            fun register(list: Iterable<Track>) {
                for (t in list) {
                    val existing = knownTracks[t.key]
                    if (existing == null) {
                        knownTracks[t.key] = t
                    } else {
                        val exCover = hasCoverHint(existing)
                        val candCover = hasCoverHint(t)
                        if ((!exCover && candCover) || (exCover == candCover && existing.durationMs <= 0L && t.durationMs > 0L)) {
                            knownTracks[t.key] = t
                        }
                    }
                }
            }
            // Register live library & server tracks first so fresh coverId/artworkUrl always wins over stale history snapshots.
            register(desk.library)
            register(desk.remoteTracks())
            register(desk.serverSupplementalTracks.values)
            register(desk.session.favorites)
            desk.session.playlists.values.forEach { register(it) }
            register(enrichTracksFromLiveLibrary(desk.session.history))

            data class SongAgg(var track: Track, var plays: Int, var durationMs: Long)
            data class ArtistAgg(val name: String, var plays: Int, var durationMs: Long, val trackKeys: MutableSet<String>, var coverTrack: Track?)

            val songMap = LinkedHashMap<String, SongAgg>()
            if (cutoff > 0L) {
                for (ev in desk.session.playEvents) {
                    if (ev.playedAt < cutoff) continue
                    val track = knownTracks[ev.key] ?: continue
                    if (statsSource == "server" && !track.isServerTrack) continue
                    val normKey = normalizedTrackKey(track)
                    val dur = ev.durationMs.takeIf { it > 0L } ?: track.durationMs.coerceAtLeast(0L)
                    val agg = songMap.getOrPut(normKey) { SongAgg(track, 0, 0L) }
                    if (!hasCoverHint(agg.track) && hasCoverHint(track)) {
                        agg.track = track
                    }
                    agg.plays += 1
                    agg.durationMs += dur
                }
            } else {
                val eventCounts = HashMap<String, Int>()
                val eventDurations = HashMap<String, Long>()
                for (ev in desk.session.playEvents) {
                    eventCounts[ev.key] = (eventCounts[ev.key] ?: 0) + 1
                    if (ev.durationMs > 0L) {
                        eventDurations[ev.key] = (eventDurations[ev.key] ?: 0L) + ev.durationMs
                    }
                }
                for ((key, track) in knownTracks) {
                    if (statsSource == "server" && !track.isServerTrack) continue
                    val evCount = eventCounts[key] ?: 0
                    val plays = when (statsSource) {
                        "local" -> maxOf(desk.session.counts[key] ?: 0, evCount)
                        "server" -> (track.playCount ?: 0).coerceAtLeast(0)
                        else -> maxOf(desk.playStat(track).count, evCount)
                    }
                    if (plays <= 0) continue
                    val evDur = eventDurations[key] ?: 0L
                    val estDur = if (track.durationMs > 0L) track.durationMs * plays else 0L
                    val dur = if (statsSource == "server") estDur else maxOf(evDur, estDur)
                    val normKey = normalizedTrackKey(track)
                    val existing = songMap[normKey]
                    if (existing == null) {
                        songMap[normKey] = SongAgg(track, plays, dur)
                    } else {
                        if (!hasCoverHint(existing.track) && hasCoverHint(track)) {
                            existing.track = track
                        }
                        existing.plays += plays
                        existing.durationMs += dur
                    }
                }
            }

            // Build live artist -> best cover track fallback map for artists whose played songs lack direct cover metadata.
            val liveArtistCoverTrack = HashMap<String, Track>()
            for (t in knownTracks.values) {
                if (!hasCoverHint(t)) continue
                val aName = t.artist.ifBlank { t.albumArtist }.trim().lowercase()
                if (aName.isNotEmpty() && !liveArtistCoverTrack.containsKey(aName)) {
                    liveArtistCoverTrack[aName] = t
                }
                val aaName = t.albumArtist.trim().lowercase()
                if (aaName.isNotEmpty() && !liveArtistCoverTrack.containsKey(aaName)) {
                    liveArtistCoverTrack[aaName] = t
                }
            }

            var totalPlays = 0
            var totalDurationMs = 0L
            val artistMap = LinkedHashMap<String, ArtistAgg>()
            for (agg in songMap.values) {
                totalPlays += agg.plays
                totalDurationMs += agg.durationMs
                val rawArtist = agg.track.artist.ifBlank { agg.track.albumArtist }.trim()
                if (rawArtist.isNotEmpty()) {
                    val normKey = rawArtist.lowercase()
                    val artistAgg = artistMap.getOrPut(normKey) {
                        ArtistAgg(rawArtist, 0, 0L, LinkedHashSet(), null)
                    }
                    artistAgg.plays += agg.plays
                    artistAgg.durationMs += agg.durationMs
                    artistAgg.trackKeys += agg.track.key
                    val prevCover = artistAgg.coverTrack
                    if (prevCover == null || (!hasCoverHint(prevCover) && hasCoverHint(agg.track))) {
                        artistAgg.coverTrack = agg.track
                    }
                }
            }
            for ((normArtistKey, artistAgg) in artistMap) {
                val cur = artistAgg.coverTrack
                if (cur == null || !hasCoverHint(cur)) {
                    liveArtistCoverTrack[normArtistKey]?.let { artistAgg.coverTrack = it }
                }
            }

            val topSongs = songMap.values
                .sortedWith(compareByDescending<SongAgg> { it.plays }.thenByDescending { it.durationMs })
                .take(30)
            val topArtists = artistMap.values
                .sortedWith(compareByDescending<ArtistAgg> { it.plays }.thenByDescending { it.durationMs })
                .take(20)

            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("period", period)
                put("statsSource", statsSource)
                put("totalPlays", totalPlays)
                put("totalDurationMs", totalDurationMs)
                put("uniqueTracks", songMap.size)
                put("uniqueArtists", artistMap.size)
                put("topSongs", buildJsonArray {
                    topSongs.forEach { agg ->
                        val base = trackJson(agg.track).jsonObject
                        add(buildJsonObject {
                            base.forEach { (k, v) -> put(k, v) }
                            put("periodPlays", agg.plays)
                            put("periodDurationMs", agg.durationMs)
                        })
                    }
                })
                put("topArtists", buildJsonArray {
                    topArtists.forEach { a ->
                        add(buildJsonObject {
                            put("name", a.name)
                            put("plays", a.plays)
                            put("durationMs", a.durationMs)
                            put("trackCount", a.trackKeys.size)
                            put("coverKey", a.coverTrack?.key.orEmpty())
                        })
                    }
                })
            }.toString())
        }
        "tracks" -> {
            val req = number(command, "req") ?: 0
            val scope = text(command, "scope").orEmpty()
            val playlist = text(command, "playlist").orEmpty()
            val query = text(command, "query").orEmpty()
            val album = text(command, "album").orEmpty()
            val artist = text(command, "artist").orEmpty()
            val offset = (number(command, "offset") ?: 0).coerceAtLeast(0)
            val limit = (number(command, "limit") ?: 300).coerceIn(1, 2000)
            if (scope == "serverFavorites" || scope == "favorites") {
                ioScope.launch(Dispatchers.IO) {
                    val base = try {
                        if (scope == "serverFavorites") {
                            if (desk.connectedKeys().isEmpty() && desk.session.accounts.any { it.enabled }) {
                                desk.connectAccountsNow(force = true)
                            }
                            desk.fetchServerFavoritesNow()
                        } else {
                            desk.allFavoritesSyncedNow()
                        }
                    } catch (ce: kotlinx.coroutines.CancellationException) {
                        throw ce
                    } catch (_: Throwable) {
                        if (scope == "serverFavorites") desk.favoritesIn(null).filter { it.isServerTrack }
                        else desk.favoritesIn(null).distinctBy { it.fingerprint }
                    }
                    var filtered = base
                    val albumFilter = album.trim()
                    if (albumFilter.isNotEmpty()) {
                        filtered = filtered.filter { it.album.equals(albumFilter, ignoreCase = true) }
                    }
                    val artistFilter = artist.trim()
                    if (artistFilter.isNotEmpty()) {
                        filtered = filtered.filter {
                            it.artist.equals(artistFilter, ignoreCase = true) ||
                                it.albumArtist.equals(artistFilter, ignoreCase = true)
                        }
                    }
                    val q = query.trim()
                    if (q.isNotEmpty()) {
                        filtered = filtered.filter {
                            it.title.contains(q, ignoreCase = true) ||
                                it.artist.contains(q, ignoreCase = true) ||
                                it.album.contains(q, ignoreCase = true)
                        }
                    }
                    if (desk.session.mergeVersions && albumFilter.isEmpty() && filtered.size > 1) {
                        filtered = TrackVersions.collapseTracks(
                            tracks = filtered,
                            preference = desk.session.versionPreference,
                            formatProvider = { desk.formatOf(it) },
                            specsProvider = { desk.audioSpecsOf(it) },
                            bytesProvider = { desk.fileBytesOf(it) },
                            pathProvider = { desk.filePathOf(it) },
                            manualVersions = desk.session.manualTrackVersions,
                        )
                    }
                    val page = filtered.drop(offset).take(limit)
                    send(buildJsonObject {
                        put("type", "tracks")
                        put("req", req)
                        put("scope", scope)
                        put("playlist", playlist)
                        put("query", query)
                        put("album", album)
                        put("artist", artist)
                        put("offset", offset)
                        put("total", filtered.size)
                        put("tracks", buildJsonArray { page.forEach { add(trackJson(it)) } })
                    }.toString())
                }
                return true
            }
            if ((scope == "server" || scope == "search") && desk.remoteTracks().isEmpty() && desk.session.accounts.any { it.enabled }) {
                if (desk.connectedKeys().isEmpty()) desk.connectAccounts()
                else if (desk.scanProgress.isEmpty()) desk.scanAll()
            }
            val all = scopeTracks(scope, playlist, query, album, artist)
            val isArtistDetail = artist.isNotBlank() && album.isBlank()
            if (isArtistDetail) {
                val artistFilter = artist.trim()
                val historyMatches = if (scope == "all") {
                    desk.session.history.filter { matchesArtist(it, artistFilter) }
                } else emptyList()
                val merged = if (desk.session.mergeVersions) {
                    deduplicateArtistTracks(all + historyMatches)
                } else {
                    preserveArtistTracks(all + historyMatches)
                }
                val page = merged.drop(offset).take(limit)
                send(buildJsonObject {
                    put("type", "tracks")
                    put("req", req)
                    put("scope", scope)
                    put("playlist", playlist)
                    put("query", query)
                    put("album", album)
                    put("artist", artist)
                    put("offset", offset)
                    put("total", merged.size)
                    put("tracks", buildJsonArray {
                        page.forEach { m ->
                            add(trackJson(m.track, playCountOverride = m.mergedPlayCount, mergedSources = m.mergedSources))
                        }
                    })
                }.toString())
            } else {
                val page = all.drop(offset).take(limit)
                val checkAvail = scope == "playlist" || scope == "favorites"
                send(buildJsonObject {
                    put("type", "tracks")
                    put("req", req)
                    put("scope", scope)
                    put("playlist", playlist)
                    put("query", query)
                    put("album", album)
                    put("artist", artist)
                    put("offset", offset)
                    put("total", all.size)
                    put("tracks", buildJsonArray { page.forEach { add(trackJson(it, checkAvailability = checkAvail)) } })
                }.toString())
            }
        }
        "playScope" -> {
            val scope = text(command, "scope").orEmpty()
            val playlist = text(command, "playlist").orEmpty()
            val query = text(command, "query").orEmpty()
            val album = text(command, "album").orEmpty()
            val artist = text(command, "artist").orEmpty()
            val reqKey = text(command, "trackKey")?.takeIf { it.isNotBlank() }
            val all = scopeTracks(scope, playlist, query, album, artist)
            if (all.isNotEmpty()) {
                cancelPendingPluginPlay()
                desk.playTracks(all, (number(command, "index") ?: 0).coerceIn(0, all.lastIndex), requestedKey = reqKey)
            }
        }
        "playList" -> {
            val keys = runCatching { command["keys"]!!.jsonArray.map { it.jsonPrimitive.content } }
                .getOrDefault(emptyList())
            val reqIndex = number(command, "index") ?: 0
            val reqKey = text(command, "trackKey")?.takeIf { it.isNotBlank() }
                ?: keys.getOrNull(reqIndex)?.takeIf { it.isNotBlank() }
            val tracks = keys.mapNotNull { key -> findTrack(key) }.toMutableList()
            if (reqKey != null && tracks.none { it.key == reqKey }) {
                findTrack(reqKey)?.let { tracks.add(0, it) }
            }
            if (tracks.isNotEmpty()) {
                cancelPendingPluginPlay()
                desk.playTracks(tracks, reqIndex.coerceIn(0, tracks.lastIndex), requestedKey = reqKey)
            }
        }
        "nowPlaying" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch {
                val entries = try {
                    desk.fetchNowPlayingAcrossServers()
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (ex: Exception) {
                    DiagLogger.warn(
                        "BackendLibrary.nowPlaying",
                        "Failed fetching nowPlaying: ${ex.javaClass.simpleName}: ${ex.message}",
                    )
                    emptyList()
                }
                send(buildJsonObject {
                    put("type", "nowPlaying")
                    put("req", req)
                    put("entries", buildJsonArray {
                        entries.forEach { entry ->
                            add(buildJsonObject {
                                put("account", entry.accountKey)
                                put("serverName", entry.serverName)
                                put("playerName", entry.playerName)
                                put("username", entry.username)
                                put("minutesAgo", entry.minutesAgo)
                                put("track", trackJson(entry.track))
                            })
                        }
                    })
                }.toString())
            }
        }
        "playHandoff" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            val target = findTrack(key)
            if (target == null) {
                DiagLogger.warn("BackendLibrary.playHandoff", "Track not found for handoff")
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("error", tr("找不到该歌曲，请刷新曲库后重试", "Track not found; refresh library and retry"))
                }.toString())
            } else {
                val resolved = desk.resolveHandoffTrack(target)
                cancelPendingPluginPlay()
                desk.playTracks(listOf(resolved), 0, requestedKey = resolved.key)
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("playedKey", resolved.key)
                }.toString())
            }
        }
        "createShare" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            val expiresMs = command["expiresMs"]?.jsonPrimitive?.content?.toLongOrNull()?.takeIf { it > 0L }
            val explicitBase = text(command, "shareBaseUrl").orEmpty().trim()
            val savePublic = text(command, "savePublicAddress").equals("true", ignoreCase = true)
            ioScope.launch(Dispatchers.IO) {
                var shareUrl = ""
                var shareId = ""
                var errorMsg: String? = null
                try {
                    val track = findTrack(key)
                        ?: error(tr("找不到要分享的歌曲", "Track to share was not found"))
                    require(track.source.isNotBlank() && !track.isPluginTrack) {
                        tr("仅支持分享音乐服务器上的歌曲", "Only music server tracks can be shared")
                    }
                    val account = desk.session.accounts.firstOrNull { it.key == track.source }
                        ?: error(tr("未找到该歌曲所属的音乐服务器账号", "Music server account not found"))
                    var api = desk.serverApiFor(account.key)
                    if (api == null) {
                        desk.connectAccountsNow(force = true)
                        api = desk.serverApiFor(account.key)
                    }
                    requireNotNull(api) { tr("音乐服务器未连接，请先检查连接状态", "Music server is offline") }

                    val normalizedExplicit = if (explicitBase.isNotEmpty()) {
                        require(explicitBase.none { it.isISOControl() }) {
                            tr("备用公网地址必须为有效的公网 HTTPS 地址", "Backup public address must be a valid public HTTPS URL")
                        }
                        val verified = publicServer(explicitBase)
                        val parsed = java.net.URI(verified)
                        require(!isPrivateOrLocalHost(parsed.host.orEmpty())) {
                            tr("备用公网地址必须为有效的公网 HTTPS 地址", "Backup public address must be a valid public HTTPS URL")
                        }
                        verified.trimEnd('/')
                    } else {
                        ""
                    }

                    val description = listOf(track.title.trim(), track.artist.trim())
                        .filter { it.isNotEmpty() }
                        .joinToString(" - ")
                    val created = api.createShare(track.id, description, expiresMs)
                    shareId = created.id

                    val preferredBase = when {
                        normalizedExplicit.isNotEmpty() -> normalizedExplicit
                        account.publicAddress.isNotBlank() -> account.publicAddress.trim().trimEnd('/')
                        else -> ""
                    }
                    shareUrl = validateShareUrl(
                        if (preferredBase.isNotEmpty()) {
                            rewriteShareUrl(created.url, preferredBase)
                        } else {
                            val acctHost = try { java.net.URI(account.address).host.orEmpty() } catch (_: Exception) { "" }
                            val rawHost = try { java.net.URI(created.url).host.orEmpty() } catch (_: Exception) { "" }
                            if (!isPrivateOrLocalHost(acctHost) && isPrivateOrLocalHost(rawHost)) {
                                rewriteShareUrl(created.url, account.address)
                            } else {
                                created.url
                            }
                        },
                    )

                    // Only persist a verified public HTTPS URL when the account had no saved publicAddress yet,
                    // preventing silent overwrites of an existing auth endpoint without password verification.
                    if (savePublic && normalizedExplicit.isNotEmpty() && account.publicAddress.isBlank()) {
                        desk.updateSession { s ->
                            s.copy(accounts = s.accounts.map {
                                if (it.key == account.key) it.copy(publicAddress = normalizedExplicit) else it
                            })
                        }
                        desk.save(force = true)
                        send(stateJson())
                    }
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (ex: Exception) {
                    DiagLogger.warn(
                        "BackendLibrary.createShare",
                        "Share failed: ${ex.javaClass.simpleName}: ${ex.message}",
                    )
                    errorMsg = ex.localizedMessage ?: ex.message ?: ex.javaClass.simpleName
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    if (shareId.isNotEmpty()) put("id", shareId)
                    if (shareUrl.isNotEmpty()) put("url", shareUrl)
                    if (errorMsg != null) put("error", errorMsg)
                }.toString())
            }
        }
        "setRating" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            val rating = number(command, "rating")
            ioScope.launch(Dispatchers.IO) {
                var appliedRating = -1
                var errorMsg: String? = null
                var logSource = "unknown"
                try {
                    require(rating != null && rating in 0..5) {
                        tr("评分范围必须为 0 到 5", "Rating must be between 0 and 5")
                    }
                    val track = findTrack(key)
                        ?: error(tr("找不到要评分的歌曲", "Track to rate was not found"))
                    logSource = DiagLogger.redactSource(track.source)
                    require(track.isServerTrack && track.source.isNotBlank() && !track.isPluginTrack) {
                        tr("当前音源不支持评分", "Rating is not supported for this audio source")
                    }
                    val account = desk.session.accounts.firstOrNull { it.key == track.source }
                        ?: error(tr("未找到该歌曲所属的音乐服务器账号", "Music server account not found"))
                    var api = desk.serverApiFor(account.key)
                    if (api == null) {
                        desk.connectAccountsNow(force = true)
                        api = desk.serverApiFor(account.key)
                    }
                    requireNotNull(api) { tr("音乐服务器未连接，请先检查连接状态", "Music server is offline") }
                    api.setRating(track.id, rating)
                    desk.updateTrackRating(track.key, rating)
                    appliedRating = rating
                    send(stateJson())
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (ex: Exception) {
                    DiagLogger.warn(
                        "BackendLibrary.setRating",
                        "Set rating failed (source=$logSource, rating=$rating): ${ex.javaClass.simpleName}: ${ex.message}",
                    )
                    errorMsg = ex.localizedMessage ?: ex.message ?: ex.javaClass.simpleName
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("key", key)
                    if (appliedRating >= 0) put("rating", appliedRating)
                    if (errorMsg != null) put("error", errorMsg)
                }.toString())
            }
        }
        "serverAccounts" -> {
            val req = number(command, "req") ?: 0
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("accounts", buildJsonArray {
                    desk.session.accounts.forEach { account ->
                        add(accountJson(account))
                    }
                })
            }.toString())
        }
        "serverPlaylists" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val playlists = try {
                    if (desk.connectedKeys().isEmpty() && desk.session.accounts.any { it.enabled }) {
                        desk.connectAccountsNow(force = true)
                    }
                    desk.refreshServerPlaylistsNow()
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (_: Throwable) {
                    desk.serverPlaylists
                }
                send(buildJsonObject {
                    put("type", "serverPlaylists")
                    put("req", req)
                    put("connectedCount", desk.connectedKeys().size)
                    put("playlists", buildJsonArray {
                        playlists.forEach { (accountKey, items) ->
                            val acct = desk.session.accounts.firstOrNull { it.key == accountKey }
                            val caps = desk.capabilities[accountKey]
                            val acctName = acct?.displayName(caps?.serverType) ?: accountKey
                            items.forEach { item ->
                                val cachedKeys = serverPlaylistCoverKeys["$accountKey|${item.id}"].orEmpty()
                                add(buildJsonObject {
                                    put("account", accountKey)
                                    put("accountName", acctName)
                                    put("id", item.id)
                                    put("name", item.name)
                                    put("subtitle", item.subtitle)
                                    put("public", item.isPublic == true)
                                    put("coverKeys", buildJsonArray {
                                        cachedKeys.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
                                    })
                                })
                            }
                        }
                    })
                }.toString())
            }
        }
        "serverRadios" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val radios = try {
                    desk.session.accounts.filter { it.enabled }.flatMap { account ->
                        (desk.serverApiFor(account.key) as? Subsonic)?.let { api ->
                            api.radios().map { item -> account.key to item }
                        }.orEmpty()
                    }
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (_: Throwable) {
                    emptyList()
                }
                send(buildJsonObject {
                    put("type", "serverRadios")
                    put("req", req)
                    put("radios", buildJsonArray {
                        radios.forEach { (account, item) ->
                            add(buildJsonObject {
                                put("account", account)
                                put("id", item.id)
                                put("name", item.name)
                                put("url", item.streamUrl)
                                put("homepage", item.homepage)
                            })
                        }
                    })
                }.toString())
            }
        }
        "songColumns" -> {
            val req = number(command, "req") ?: 0
            val toggleable = setOf("artist", "album", "format", "plays", "duration", "favorite")
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("hidden", buildJsonArray {
                    desk.session.hiddenSongColumns
                        .filter { it in toggleable }
                        .forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
                })
            }.toString())
        }
        "songColumn" -> {
            val column = text(command, "column").orEmpty()
            val toggleable = setOf("artist", "album", "format", "plays", "duration", "favorite")
            if (column in toggleable) {
                desk.updateSession { s ->
                    val hidden = s.hiddenSongColumns.toMutableSet()
                    if (!hidden.remove(column)) hidden.add(column)
                    s.copy(hiddenSongColumns = hidden)
                }
            }
        }
        "scanLostSongs" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                var lost: Desk.LostSongs? = null
                var error: String? = null
                try {
                    lost = desk.scanLostSongs()
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (t: Throwable) {
                    error = t.localizedMessage ?: "扫描失败"
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    if (lost != null) {
                        fun tracks(items: List<Track>) = buildJsonArray {
                            items.forEach { track ->
                                add(buildJsonObject {
                                    put("key", track.key)
                                    put("title", track.title)
                                    put("artist", track.artist)
                                })
                            }
                        }
                        put("missing", tracks(lost.missing))
                        put("inaccessible", tracks(lost.inaccessible))
                    } else {
                        put("error", error ?: "扫描失败")
                    }
                }.toString())
            }
        }
        "serverPlaylistCreate" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val account = text(command, "account").orEmpty()
                val name = text(command, "name").orEmpty().trim()
                val error = try {
                    require(name.isNotEmpty()) { "请输入歌单名称" }
                    when (val api = desk.serverApiFor(account)) {
                        is Subsonic -> api.createPlaylist(name)
                        is Jellyfin -> api.createPlaylist(name, emptyList())
                        else -> error("仅支持 Subsonic / Jellyfin 系服务器")
                    }
                    desk.refreshServerPlaylistsNow()
                    null
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (t: Throwable) {
                    t.localizedMessage ?: t.javaClass.simpleName
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "serverPlaylistAdd" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val account = text(command, "account").orEmpty()
                val playlistId = text(command, "playlist").orEmpty()
                val trackKey = text(command, "track").orEmpty()
                val error = try {
                    val track = findTrack(trackKey) ?: error("歌曲不在当前曲库")
                    when (val api = desk.serverApiFor(account)) {
                        is Subsonic -> api.addSong(playlistId, track.id)
                        is Jellyfin -> api.addSong(playlistId, track.id)
                        else -> error("仅支持 Subsonic / Jellyfin 系服务器")
                    }
                    desk.refreshServerPlaylistsNow()
                    null
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (t: Throwable) {
                    t.localizedMessage ?: t.javaClass.simpleName
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "serverPlaylistEdit" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val account = text(command, "account").orEmpty()
                val id = text(command, "id").orEmpty()
                val action = text(command, "action").orEmpty()
                val error = try {
                    when (val api = desk.serverApiFor(account)) {
                        is Subsonic -> when (action) {
                            "rename" -> api.renamePlaylist(id, text(command, "name").orEmpty())
                            "delete" -> api.deletePlaylist(id)
                            "public" -> api.setPlaylistPublic(id, text(command, "public")?.toBooleanStrictOrNull() ?: false)
                            "removeSong" -> api.removeSong(id, number(command, "index") ?: -1)
                            "reorder" -> {
                                val songIds = runCatching {
                                    command["songIds"]?.jsonArray?.mapNotNull { it.jsonPrimitive.content.takeIf(String::isNotBlank) }
                                }.getOrNull().orEmpty()
                                val currentCount = number(command, "currentCount") ?: songIds.size
                                require(songIds.isNotEmpty()) { "歌单歌曲顺序为空" }
                                api.reorderPlaylist(id, currentCount, songIds)
                            }
                            else -> error("未知歌单操作")
                        }
                        is Jellyfin -> when (action) {
                            "rename" -> {
                                val songs = api.playlistSongs(id).map { it.track.id }
                                val isPublic = desk.serverPlaylists[account].orEmpty()
                                    .firstOrNull { it.id == id }?.isPublic ?: true
                                api.updatePlaylist(id, text(command, "name").orEmpty(), songs, isPublic)
                            }
                            "delete" -> api.deletePlaylist(id)
                            "public" -> api.setPlaylistPublic(id, text(command, "public")?.toBooleanStrictOrNull() ?: false)
                            "removeSong" -> {
                                val idx = number(command, "index") ?: -1
                                val songs = api.playlistSongs(id).map { it.track.id }
                                require(idx in songs.indices) { "歌曲索引无效" }
                                val isPublic = desk.serverPlaylists[account].orEmpty()
                                    .firstOrNull { it.id == id }?.isPublic ?: true
                                api.removeSong(id, songs[idx], isPublic)
                            }
                            "reorder" -> {
                                val songIds = runCatching {
                                    command["songIds"]?.jsonArray?.mapNotNull { it.jsonPrimitive.content.takeIf(String::isNotBlank) }
                                }.getOrNull().orEmpty()
                                require(songIds.isNotEmpty()) { "歌单歌曲顺序为空" }
                                val pl = desk.serverPlaylists[account].orEmpty().firstOrNull { it.id == id }
                                val plName = text(command, "name").orEmpty().ifBlank { pl?.name.orEmpty() }
                                val isPublic = pl?.isPublic ?: true
                                api.reorderPlaylist(id, plName, songIds, isPublic)
                            }
                            else -> error("未知歌单操作")
                        }
                        else -> error("仅支持 Subsonic / Jellyfin 系服务器")
                    }
                    desk.refreshServerPlaylistsNow()
                    null
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (t: Throwable) {
                    t.localizedMessage ?: t.javaClass.simpleName
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "serverPlaylistCovers" -> {
            val req = number(command, "req") ?: 0
            val account = text(command, "account").orEmpty()
            val id = text(command, "id").orEmpty()
            val cacheId = "$account|$id"
            val existing = serverPlaylistCoverKeys[cacheId]
            if (existing != null) {
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("coverKeys", buildJsonArray {
                        existing.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
                    })
                }.toString())
                return true
            }
            ioScope.launch(Dispatchers.IO) {
                val keys = try {
                    val api = desk.serverApiFor(account)
                    val songs = when (api) {
                        is Subsonic -> api.detail(ServerKind.PLAYLIST, id).songs
                        is Jellyfin -> api.playlistSongs(id)
                        is Plex -> api.playlistSongs(id)
                        else -> emptyList()
                    }
                    if (songs.isNotEmpty()) desk.rememberRemote(songs)
                    pickCoverKeys(songs.map { it.track })
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (_: Throwable) {
                    emptyList()
                }
                serverPlaylistCoverKeys[cacheId] = keys
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("coverKeys", buildJsonArray {
                        keys.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
                    })
                }.toString())
            }
        }
        "serverPlaylistTracks" -> {
            val req = number(command, "req") ?: 0
            val account = text(command, "account").orEmpty()
            val id = text(command, "id").orEmpty()
            val forceRefresh = text(command, "refresh").equals("true", ignoreCase = true)
            ioScope.launch(Dispatchers.IO) {
                var tracks: List<Track> = emptyList()
                var error: String? = null
                try {
                    var api = desk.serverApiFor(account)
                    if (api == null) {
                        desk.connectAccountsNow(force = true)
                        api = desk.serverApiFor(account)
                    }
                    var updatedItem: ServerItem? = null
                    val songs = when (api) {
                        is Subsonic -> {
                            val detail = api.detail(ServerKind.PLAYLIST, id)
                            updatedItem = detail.detail
                            detail.songs
                        }
                        is Jellyfin -> api.playlistSongs(id)
                        is Plex -> api.playlistSongs(id)
                        else -> error(tr("服务器账号未连接", "Server account is offline"))
                    }
                    if (songs.isNotEmpty()) desk.rememberRemote(songs)
                    val list = songs.map { it.track }
                    serverPlaylistCoverKeys["$account|$id"] = pickCoverKeys(list)
                    desk.updateServerPlaylistMetadata(account, id, updatedItem, list.size)
                    if (forceRefresh) {
                        try {
                            desk.refreshServerPlaylistsNow()
                        } catch (ce: kotlinx.coroutines.CancellationException) {
                            throw ce
                        } catch (ex: Throwable) {
                            DiagLogger.warn(
                                "BackendLibrary.serverPlaylistTracks",
                                "Refreshing server playlists metadata failed for account=$account: ${ex.javaClass.simpleName}: ${ex.message}",
                            )
                        }
                    }
                    tracks = list
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (ex: Throwable) {
                    DiagLogger.warn(
                        "BackendLibrary.serverPlaylistTracks",
                        "Failed fetching server playlist tracks account=$account id=$id: ${ex.javaClass.simpleName}: ${ex.message}",
                    )
                    error = ex.localizedMessage ?: ex.javaClass.simpleName
                }
                send(buildJsonObject {
                    put("type", "tracks")
                    put("req", req)
                    put("tracks", buildJsonArray { tracks.forEach { add(trackJson(it)) } })
                    put("total", tracks.size)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "trackDownloadVersions" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            val target = findTrack(key)
            val versionsJson = if (target != null && target.source.isNotEmpty() && !target.isPluginTrack && !target.isRadioTrack && target.streamUrl.isEmpty()) {
                val serverPool = (desk.remoteTracks() + desk.serverSupplementalTracks.values + desk.session.queue)
                    .filter { it.source.isNotEmpty() && !it.isPluginTrack && !it.isRadioTrack && it.streamUrl.isEmpty() }
                val versions = TrackVersions.findVersions(
                    target = target,
                    pool = serverPool,
                    preference = "highest",
                    formatProvider = { t -> desk.formatOf(t) },
                    specsProvider = { t -> desk.audioSpecsOf(t) },
                    bytesProvider = { t -> desk.fileBytesOf(t) },
                    pathProvider = { t -> desk.filePathOf(t) },
                )
                val sigCounts = versions.groupingBy { v -> v.specSignature }.eachCount()
                buildJsonArray {
                    versions.forEach { v ->
                        val disambigNeeded = (sigCounts[v.specSignature] ?: 0) > 1
                        add(buildJsonObject {
                            put("key", v.track.key)
                            put("tier", v.tier.id)
                            put("format", v.format)
                            put("samplingRate", v.specs.samplingRate)
                            put("bitDepth", v.specs.bitDepth)
                            put("channelCount", v.specs.channelCount)
                            put("bitRate", v.specs.bitRate)
                            if (v.fileBytes > 0L) put("fileBytes", v.fileBytes)
                            if (v.filePath.isNotEmpty()) put("filePath", v.filePath)
                            if (v.disambiguator.isNotEmpty()) put("disambiguator", v.disambiguator)
                            put("needsDisambiguator", disambigNeeded)
                            put("source", v.track.source)
                            put("current", v.track.key == target.key)
                        })
                    }
                }
            } else {
                buildJsonArray {}
            }
            send(buildJsonObject {
                put("type", "trackDownloadVersions")
                put("req", req)
                put("versions", versionsJson)
            }.toString())
        }
        "downloadBatch" -> {
            val req = number(command, "req") ?: 0
            val keys = stringList(command, "keys").orEmpty().distinct()
            val rawQuality = text(command, "quality").orEmpty().trim()
            val exactVersionMode = rawQuality.equals("exact", ignoreCase = true)
            val targetTier = if (exactVersionMode) "exact" else normalizeDownloadQuality(rawQuality.ifBlank { desk.session.downloadQuality })
            ioScope.launch(Dispatchers.IO) {
                fun formatLrcTime(ms: Long): String {
                    val safe = ms.coerceAtLeast(0L)
                    val minutes = safe / 60000L
                    val seconds = (safe % 60000L) / 1000L
                    val centis = (safe % 1000L) / 10L
                    return String.format("%02d:%02d.%02d", minutes, seconds, centis)
                }
                fun formatCuesAsLrc(track: Track, cues: List<Cue>): String {
                    val sb = StringBuilder()
                    if (track.title.isNotBlank()) sb.appendLine("[ti:${track.title.trim()}]")
                    if (track.artist.isNotBlank()) sb.appendLine("[ar:${track.artist.trim()}]")
                    if (track.album.isNotBlank()) sb.appendLine("[al:${track.album.trim()}]")
                    for (cue in cues) {
                        if (cue.at >= 0L) {
                            sb.append('[').append(formatLrcTime(cue.at)).append(']')
                            if (cue.words.isNotEmpty()) {
                                for (w in cue.words) {
                                    if (w.at >= 0L) sb.append('<').append(formatLrcTime(w.at)).append('>')
                                    sb.append(w.text)
                                }
                                sb.appendLine()
                            } else {
                                sb.appendLine(cue.text)
                            }
                        } else if (cue.text.isNotBlank()) {
                            sb.appendLine(cue.text)
                        }
                    }
                    return sb.toString()
                }
                suspend fun saveSidecarLrc(audioPath: java.nio.file.Path, track: Track, server: Subsonic?): Boolean {
                    val cues = try {
                        val fromServer = if (track.source.isEmpty()) {
                            localExtras(track).first
                        } else if (server != null) {
                            runCatching { server.lyrics(track) }.getOrDefault(emptyList())
                                .ifEmpty { server.inlineLyrics(track, desk.file.artworkCache) }
                        } else {
                            emptyList()
                        }
                        if (fromServer.isNotEmpty()) {
                            fromServer
                        } else {
                            val sources = desk.session.effectiveLyricSources()
                            if (sources.isNotEmpty()) {
                                withTimeoutOrNull(10_000L) {
                                    onlineLyrics(
                                        track = track,
                                        durationMs = track.durationMs,
                                        sources = sources,
                                        apiKeyProvider = { id -> desk.file.restoredExternalApiKey("lyric", id) },
                                    )
                                }.orEmpty()
                            } else {
                                emptyList()
                            }
                        }
                    } catch (ce: kotlinx.coroutines.CancellationException) {
                        throw ce
                    } catch (_: Throwable) {
                        emptyList()
                    }
                    if (cues.isEmpty()) return false
                    val fileName = audioPath.fileName.toString()
                    val stem = fileName.substringBeforeLast('.', fileName)
                    val lrcPath = audioPath.resolveSibling("$stem.lrc")
                    val lrcText = formatCuesAsLrc(track, cues)
                    if (lrcText.isBlank()) return false
                    val lrcTmp = java.nio.file.Files.createTempFile(audioPath.parent, ".aurora-lrc-", ".tmp")
                    try {
                        java.nio.file.Files.writeString(lrcTmp, lrcText, Charsets.UTF_8)
                        try {
                            java.nio.file.Files.move(
                                lrcTmp,
                                lrcPath,
                                java.nio.file.StandardCopyOption.REPLACE_EXISTING,
                                java.nio.file.StandardCopyOption.ATOMIC_MOVE,
                            )
                        } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                            java.nio.file.Files.move(lrcTmp, lrcPath, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
                        }
                    } finally {
                        runCatching { java.nio.file.Files.deleteIfExists(lrcTmp) }
                    }
                    return true
                }

                val targetDir = resolveConfiguredDownloadDir(desk.session.downloadDir)
                if (targetDir == null) {
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("downloaded", 0)
                        put("lyricsSaved", 0)
                        put("skipped", 0)
                        put("failed", keys.size)
                        put("directory", desk.session.downloadDir)
                        put("errorCode", "DOWNLOAD_DIR_NOT_SET")
                        put("error", tr("尚未设置下载目录，请先选择保存位置", "No download folder is set yet. Please choose a save location first."))
                    }.toString())
                    return@launch
                }
                var downloaded = 0
                var lyricsSaved = 0
                var skipped = 0
                var failed = 0
                var firstError: String? = null
                var lastSavedPath: String? = null

                fun emitProgress(index: Int, track: Track, downloadedBytes: Long, totalBytes: Long) {
                    val trackFraction = if (totalBytes > 0L) {
                        (downloadedBytes.toDouble() / totalBytes.toDouble()).coerceIn(0.0, 1.0)
                    } else {
                        0.0
                    }
                    val overallPercent = if (keys.isEmpty()) 100 else {
                        (((index + trackFraction) / keys.size.toDouble()) * 100.0).toInt().coerceIn(0, 99)
                    }
                    send(buildJsonObject {
                        put("type", "downloadProgress")
                        put("req", req)
                        put("index", index)
                        put("total", keys.size)
                        put("title", track.title)
                        put("artist", track.artist)
                        put("downloadedBytes", downloadedBytes)
                        put("totalBytes", totalBytes)
                        put("percent", overallPercent)
                    }.toString())
                }

                val serverVersionPool: List<Track> = if (exactVersionMode) {
                    emptyList()
                } else {
                    (desk.remoteTracks() + desk.serverSupplementalTracks.values + desk.session.queue)
                        .filter { it.source.isNotEmpty() && !it.isPluginTrack && !it.isRadioTrack && it.streamUrl.isEmpty() }
                }

                for ((index, key) in keys.withIndex()) {
                    val baseTrack = findTrack(key)
                    if (baseTrack == null || baseTrack.streamUrl.isNotEmpty() || baseTrack.isPluginTrack || baseTrack.isRadioTrack) {
                        skipped++
                        continue
                    }
                    if (baseTrack.source.isEmpty()) {
                        // Local track: already on disk; export sidecar .lrc next to it if missing
                        val localFile = File(baseTrack.id)
                        if (localFile.isFile) {
                            val stem = localFile.nameWithoutExtension
                            val existingLrc = File(localFile.parentFile, "$stem.lrc")
                            if (!existingLrc.isFile && saveSidecarLrc(localFile.toPath(), baseTrack, null)) {
                                lyricsSaved++
                            }
                        }
                        skipped++
                        continue
                    }
                    val track = if (exactVersionMode) {
                        baseTrack
                    } else {
                        val candidates = TrackVersions.findVersions(
                            target = baseTrack,
                            pool = serverVersionPool,
                            preference = "highest",
                            formatProvider = { t -> desk.formatOf(t) },
                            specsProvider = { t -> desk.audioSpecsOf(t) },
                            bytesProvider = { t -> desk.fileBytesOf(t) },
                            pathProvider = { t -> desk.filePathOf(t) },
                        ).filter { desk.apiFor(it.track) != null }
                        selectVersionForDownloadTier(candidates, targetTier)?.track ?: baseTrack
                    }
                    val api = desk.apiFor(track)
                    if (api == null) {
                        failed++
                        if (firstError == null) firstError = tr("服务器未连接", "Server not connected")
                        continue
                    }
                    emitProgress(index, track, 0L, -1L)
                    try {
                        val savedPath: java.nio.file.Path = when (api) {
                            is Subsonic -> {
                                api.download(
                                    ServerSong(track, starred = false, suffix = track.format),
                                    targetDir,
                                    maxBitRate = 0,
                                    transcodeFormat = "",
                                    onProgress = { dl, tot -> emitProgress(index, track, dl, tot) },
                                )
                            }
                            else -> {
                                val target = api.streamTarget(track)
                                val ext = track.format.lowercase().filter { it in 'a'..'z' || it.isDigit() }.take(12).ifBlank { "mp3" }
                                val title = listOf(track.title, track.artist).filter(String::isNotBlank)
                                    .joinToString(" - ").ifBlank { track.id }
                                val candidate = downloadMedia(
                                    target.url,
                                    targetDir,
                                    title,
                                    ext,
                                    target.headers,
                                    onProgress = { dl, tot -> emitProgress(index, track, dl, tot) },
                                )
                                candidate
                            }
                        }
                        downloaded++
                        lastSavedPath = savedPath.toAbsolutePath().toString()
                        if (saveSidecarLrc(savedPath, track, api as? Subsonic)) {
                            lyricsSaved++
                        }
                    } catch (ce: kotlinx.coroutines.CancellationException) {
                        throw ce
                    } catch (ex: Throwable) {
                        failed++
                        if (firstError == null) firstError = ex.localizedMessage ?: ex.javaClass.simpleName
                    }
                }

                if (downloaded > 0) {
                    val normTarget = targetDir.toAbsolutePath().normalize()
                    val inLibrary = desk.session.folders.any { folder ->
                        runCatching { normTarget.startsWith(java.nio.file.Path.of(folder).toAbsolutePath().normalize()) }
                            .getOrDefault(false)
                    }
                    if (inLibrary) desk.refreshLocal()
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("downloaded", downloaded)
                    put("lyricsSaved", lyricsSaved)
                    put("skipped", skipped)
                    put("failed", failed)
                    put("directory", targetDir.toAbsolutePath().toString())
                    if (lastSavedPath != null) put("savedPath", lastSavedPath)
                    if (firstError != null && downloaded == 0) put("error", firstError)
                }.toString())
            }
        }
        "downloadRadio" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                try {
                    val url = text(command, "url").orEmpty().trim()
                    require(url.isNotBlank()) { tr("下载地址为空", "Download URL is empty") }
                    val rawName = text(command, "name").orEmpty().ifBlank { "radio-episode" }
                    val dot = rawName.lastIndexOf('.')
                    val baseName = if (dot > 0) rawName.substring(0, dot) else rawName
                    val ext = if (dot > 0) {
                        rawName.substring(dot + 1).lowercase().filter { it in 'a'..'z' || it.isDigit() }.take(12).ifBlank { "mp3" }
                    } else "mp3"
                    val directory = resolveConfiguredDownloadDir(desk.session.downloadDir)
                        ?: throw IllegalStateException(tr("尚未设置下载目录，请先选择保存位置", "No download folder is set yet. Please choose a save location first."))
                    val saved = downloadExternalPublicMedia(url, directory, baseName, ext)
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("path", saved.toAbsolutePath().toString())
                    }.toString())
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (t: Throwable) {
                    val error = if (t is SecurityException) localizedRadioUrlError(t) else (t.localizedMessage ?: t.javaClass.simpleName)
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("error", error)
                    }.toString())
                }
            }
        }
        "playlistVisibility" -> {
            val name = text(command, "name").orEmpty()
            val visible = text(command, "value")?.toBooleanStrictOrNull() ?: false
            if (name.isNotEmpty()) {
                desk.updateSession { s ->
                    s.copy(playlistVisibility = s.playlistVisibility + (name to visible))
                }
            }
        }
        "playlistEdit" -> {
            val action = text(command, "action").orEmpty()
            val name = text(command, "name").orEmpty().trim()
            val newName = text(command, "newName").orEmpty().trim()
            if (name.isNotEmpty()) {
                desk.updateSession { s ->
                    val playlists = s.playlists.toMutableMap()
                    when (action) {
                        "create" -> if (newName.isNotEmpty()) playlists[newName] = emptyList()
                        "rename" -> if (newName.isNotEmpty() && name in playlists) {
                            val songs = playlists.remove(name).orEmpty()
                            playlists[newName] = songs
                        }
                        "delete" -> playlists.remove(name)
                    }
                    s.copy(playlists = playlists)
                }
            }
        }
        "playlists" -> {
            val req = number(command, "req") ?: 0
            send(buildJsonObject {
                put("type", "playlists")
                put("req", req)
                put("playlists", buildJsonArray {
                    desk.session.playlists.forEach { (name, songs) ->
                        add(buildJsonObject {
                            put("name", name)
                            put("count", songs.size)
                        })
                    }
                })
            }.toString())
        }
        "playlistAdd" -> {
            val name = text(command, "playlist").orEmpty()
            val keys = runCatching {
                command["keys"]!!.jsonArray.map { it.jsonPrimitive.content }
            }.getOrDefault(emptyList())
            if (name.isNotEmpty() && keys.isNotEmpty()) {
                val songs = keys.mapNotNull(::findTrack)
                desk.updateSession { s ->
                    val existing = s.playlists[name].orEmpty()
                    s.copy(playlists = s.playlists + (name to (existing + songs).distinctBy { it.key }))
                }
            }
        }
        "playlistMove" -> {
            val name = text(command, "playlist")?.ifBlank { null } ?: text(command, "name").orEmpty().trim()
            val key = text(command, "key").orEmpty()
            val fromArg = number(command, "from") ?: -1
            val to = number(command, "to") ?: (number(command, "index") ?: -1)
            if (name.isNotEmpty() && name in desk.session.playlists) {
                if (fromArg >= 0 && to >= 0) {
                    desk.movePlaylistSong(name, fromArg, to)
                } else if (key.isNotEmpty()) {
                    desk.updateSession { s ->
                        val songs = s.playlists[name].orEmpty().toMutableList()
                        val from = songs.indexOfFirst { it.key == key }
                        if (from >= 0 && to in songs.indices && from != to) {
                            val moved = songs.removeAt(from)
                            songs.add(to, moved)
                            s.copy(playlists = s.playlists + (name to songs))
                        } else s
                    }
                }
            }
        }
        "playlistRemove" -> {
            val name = text(command, "playlist").orEmpty()
            val keys = runCatching {
                command["keys"]!!.jsonArray.map { it.jsonPrimitive.content }
            }.getOrDefault(emptyList())
            if (name.isNotEmpty() && keys.isNotEmpty() && name in desk.session.playlists) {
                desk.updateSession { s ->
                    val current = s.playlists[name] ?: return@updateSession s
                    s.copy(playlists = s.playlists + (name to current.filterNot { it.key in keys }))
                }
            }
        }
        "favorite" -> {
            val key = text(command, "key").orEmpty()
            findTrack(key)?.let { track ->
                desk.favorite(track)
                val nowFav = desk.isFavorite(track)
                val api = desk.apiFor(track) as? Subsonic
                if (api != null && track.streamUrl.isEmpty()) {
                    ioScope.launch(Dispatchers.IO) {
                        try {
                            api.setStar(null, track.id, nowFav)
                        } catch (ce: kotlinx.coroutines.CancellationException) {
                            throw ce
                        } catch (ex: Throwable) {
                            DiagLogger.warn("Favorites", "Server star sync failed for ${track.id}", ex)
                            desk.notify(tr("收藏状态同步到服务器失败", "Failed to sync favorite status to server"))
                            send(stateJson())
                        }
                    }
                }
            }
        }
        "favoriteBatch" -> {
            val req = number(command, "req") ?: 0
            val keys = runCatching {
                command["keys"]!!.jsonArray.map { it.jsonPrimitive.content }
            }.getOrDefault(emptyList()).distinct()
            val toAdd = keys.mapNotNull(::findTrack)
                .distinctBy { it.fingerprint }
                .filter { !desk.isFavorite(it) }
            if (toAdd.isNotEmpty()) {
                desk.updateSession { s ->
                    s.copy(favorites = (s.favorites + toAdd).distinctBy { it.fingerprint })
                }
                val serverSync = toAdd.mapNotNull { track ->
                    val api = (desk.apiFor(track) as? Subsonic) ?: return@mapNotNull null
                    if (track.streamUrl.isNotEmpty()) return@mapNotNull null
                    api to track.id
                }
                if (serverSync.isNotEmpty()) {
                    ioScope.launch(Dispatchers.IO) {
                        var failedCount = 0
                        for ((api, id) in serverSync) {
                            try {
                                api.setStar(null, id, true)
                            } catch (ce: kotlinx.coroutines.CancellationException) {
                                throw ce
                            } catch (ex: Throwable) {
                                failedCount++
                                DiagLogger.warn("Favorites", "Server batch star sync failed for $id", ex)
                            }
                        }
                        if (failedCount > 0) {
                            desk.notify(tr("收藏状态同步到服务器失败", "Failed to sync favorite status to server"))
                            send(stateJson())
                        }
                    }
                }
            }
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("added", toAdd.size)
                put("skipped", (keys.size - toAdd.size).coerceAtLeast(0))
            }.toString())
        }
        "unfavoriteBatch" -> {
            val req = number(command, "req") ?: 0
            val keys = runCatching {
                command["keys"]!!.jsonArray.map { it.jsonPrimitive.content }
            }.getOrDefault(emptyList()).distinct()
            val keySet = keys.toHashSet()
            val resolved = keys.mapNotNull(::findTrack)
            val fpSet = resolved.mapTo(HashSet()) { it.fingerprint }
            var removedTracks = emptyList<Track>()
            desk.updateSession { s ->
                removedTracks = s.favorites.filter { it.key in keySet || it.fingerprint in fpSet }
                if (removedTracks.isEmpty()) s
                else s.copy(favorites = s.favorites.filterNot { it.key in keySet || it.fingerprint in fpSet })
            }
            val serverTargets = (removedTracks + resolved)
                .distinctBy { it.key }
                .mapNotNull { track ->
                    val api = (desk.apiFor(track) as? Subsonic) ?: return@mapNotNull null
                    if (track.streamUrl.isNotEmpty()) return@mapNotNull null
                    api to track.id
                }
            if (serverTargets.isNotEmpty()) {
                ioScope.launch(Dispatchers.IO) {
                    var failedCount = 0
                    for ((api, id) in serverTargets) {
                        try {
                            api.setStar(null, id, false)
                        } catch (ce: kotlinx.coroutines.CancellationException) {
                            throw ce
                        } catch (ex: Throwable) {
                            failedCount++
                            DiagLogger.warn("Favorites", "Server batch unstar sync failed for $id", ex)
                        }
                    }
                    if (failedCount > 0) {
                        desk.notify(tr("收藏状态同步到服务器失败", "Failed to sync favorite status to server"))
                        send(stateJson())
                    }
                }
            }
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("removed", removedTracks.size)
            }.toString())
        }
        "cover" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            val track = findTrack(key)
            if (track == null) {
                if (key.isNotBlank()) {
                    val safeKey = DiagLogger.redactSource(key.substringBefore('\u0000'))
                    DiagLogger.warnThrottled(
                        "Cover.ipc",
                        "missing-track|$safeKey",
                        "Cover IPC track not found source=$safeKey",
                    )
                }
                send(buildJsonObject {
                    put("type", "cover")
                    put("req", req)
                    put("key", key)
                    put("path", "")
                }.toString())
            } else {
                resolveCoverAsync(track) { path ->
                    send(buildJsonObject {
                        put("type", "cover")
                        put("req", req)
                        put("key", key)
                        put("path", path)
                    }.toString())
                }
            }
        }
        "matchCover" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            val track = if (key.isNotBlank()) findTrack(key) else desk.track
            coverExecutor.submit {
                val (path, reason) = if (track == null) {
                    "" to "not_found"
                } else {
                    matchOnlineCoverFor(track)
                }
                send(buildJsonObject {
                    put("type", "matchCover")
                    put("req", req)
                    put("key", track?.key ?: key)
                    put("matched", path.isNotEmpty())
                    put("path", path)
                    put("reason", reason)
                }.toString())
            }
        }
        "scanFolders" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                var scannedFolders = 0
                var warningsCount = 0
                val activeFolders = desk.session.folders.toList()
                for (folder in activeFolders) {
                    val dir = File(folder)
                    if (!dir.isDirectory) continue
                    scannedFolders++
                    try {
                        val index = desk.library
                        val scan = scanFolder(dir.toPath(), index.filter { it.source.isEmpty() }.associateBy { it.id })
                        warningsCount += scan.warnings.size
                        desk.importFolder(dir.toPath(), scan, announce = false)
                    } catch (ce: kotlinx.coroutines.CancellationException) {
                        throw ce
                    } catch (e: Exception) {
                        DiagLogger.warn("Library.scanFolders", "Scan folder failed: ${e.javaClass.simpleName}: ${e.message}")
                    }
                }
                // Prune stale/deleted local file entries whose files no longer exist on disk atomically.
                desk.updateSession { s ->
                    val currentLib = s.library ?: s.queue.filter { it.streamUrl.isEmpty() }.distinctBy { it.key }
                    val cleaned = currentLib.filter { it.source.isNotEmpty() || File(it.id).isFile }
                    if (cleaned.size != currentLib.size) s.copy(library = cleaned) else s
                }
                val localCount = desk.library.count { it.source.isEmpty() && File(it.id).isFile }
                libraryRevision.incrementAndGet()
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("folders", scannedFolders)
                    put("tracks", localCount)
                    put("warnings", warningsCount)
                }.toString())
            }
        }
        "addFolder" -> {
            val req = number(command, "req") ?: 0
            val path = text(command, "path").orEmpty()
            ioScope.launch(Dispatchers.IO) {
                try {
                    val dir = File(path)
                    if (dir.isDirectory) {
                        val index = desk.library
                        val scan = scanFolder(dir.toPath(), index.filter { it.source.isEmpty() }.associateBy { it.id })
                        desk.importFolder(dir.toPath(), scan, announce = false)
                    }
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (e: Exception) {
                    DiagLogger.warn("Library.addFolder", "Add folder failed: ${e.javaClass.simpleName}: ${e.message}")
                }
                libraryRevision.incrementAndGet()
                send(buildJsonObject { put("type", "done"); put("req", req) }.toString())
            }
        }
        "removeFolder" -> {
            val path = text(command, "path").orEmpty()
            if (path.isNotEmpty()) desk.removeFolder(path)
        }
        "refreshServer" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val error = try {
                    desk.forceRefreshServersNow()
                    null
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (t: Throwable) {
                    t.localizedMessage ?: t.javaClass.simpleName
                }
                libraryRevision.incrementAndGet()
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("connected", desk.connectedServerCount())
                    put("tracks", desk.remoteTracks().size)
                    put("playlists", desk.serverPlaylists.values.sumOf { it.size })
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "scanServerAccount" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            ioScope.launch(Dispatchers.IO) {
                var songs = 0
                var albums = 0
                var serverCount = -1L
                val error = try {
                    require(key.isNotBlank()) { "缺少服务器账号标识" }
                    val result = desk.forceScanSingleAccountNow(key)
                    songs = result.first
                    albums = result.second
                    serverCount = result.third
                    null
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (t: Throwable) {
                    t.localizedMessage ?: t.javaClass.simpleName
                }
                libraryRevision.incrementAndGet()
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("key", key)
                    put("songs", songs)
                    put("albums", albums)
                    put("serverCount", serverCount)
                    put("totalTracks", desk.remoteTracks().size)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "checkServerSync" -> {
            val req = number(command, "req") ?: 0
            val reason = text(command, "reason").orEmpty().ifBlank { "poll" }
            val includePlaylists = text(command, "includePlaylists")?.equals("true", ignoreCase = true) == true
            val force = text(command, "force")?.equals("true", ignoreCase = true) == true
            ioScope.launch(Dispatchers.IO) {
                val result = try {
                    desk.checkServerSyncNow(
                        reason = reason,
                        includePlaylists = includePlaylists,
                        force = force,
                    )
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (_: Throwable) {
                    Desk.SyncCheckResult()
                }
                if (req > 0) {
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("checked", result.checkedAccounts)
                        put("synced", result.syncedAccounts)
                        put("changed", result.changed)
                        put("scanning", result.scanningActive)
                        put("throttled", result.throttled)
                        put("tracks", desk.remoteTracks().size)
                        put("playlists", desk.serverPlaylists.values.sumOf { it.size })
                    }.toString())
                }
            }
        }
        "artistInfo" -> {
            val req = number(command, "req") ?: 0
            val artist = text(command, "artist").orEmpty().trim()
            val explicitArtistId = text(command, "artistId").orEmpty().trim()
            val explicitSource = text(command, "source").orEmpty().trim()
            ioScope.launch(Dispatchers.IO) {
                var info = ArtistInfo()
                try {
                    var targetApi: Subsonic? = if (explicitSource.isNotEmpty()) {
                        desk.serverApiFor(explicitSource) as? Subsonic
                    } else null
                    var resolvedArtistId = explicitArtistId

                    if (targetApi == null || resolvedArtistId.isEmpty()) {
                        val remoteMatch = desk.remoteTracks().firstOrNull { track ->
                            (explicitSource.isEmpty() || track.source == explicitSource) &&
                                ((explicitArtistId.isNotEmpty() && track.artistId == explicitArtistId) ||
                                    (artist.isNotEmpty() && matchesArtist(track, artist)))
                        }
                        if (remoteMatch != null) {
                            if (targetApi == null) targetApi = desk.serverApiFor(remoteMatch.source) as? Subsonic
                            if (resolvedArtistId.isEmpty() && remoteMatch.artistId.isNotBlank()) {
                                resolvedArtistId = remoteMatch.artistId.trim()
                            }
                        }
                    }

                    if (targetApi == null) {
                        targetApi = desk.session.accounts
                            .filter { it.enabled }
                            .firstNotNullOfOrNull { desk.serverApiFor(it.key) as? Subsonic }
                    }

                    if (targetApi != null) {
                        if (resolvedArtistId.isEmpty() && artist.isNotEmpty()) {
                            resolvedArtistId = targetApi.findArtistIdByName(artist).orEmpty()
                        }
                        if (resolvedArtistId.isNotEmpty()) {
                            info = targetApi.getArtistInfo(resolvedArtistId)
                        }
                    }
                } catch (ce: kotlinx.coroutines.CancellationException) {
                    throw ce
                } catch (ex: Exception) {
                    DiagLogger.warn(
                        "BackendLibrary.artistInfo",
                        "Failed resolving artistInfo (${ex.javaClass.simpleName}): ${ex.message}",
                    )
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("biography", info.biography)
                    put("imageUrl", info.imageUrl)
                    put("mediumImageUrl", info.mediumImageUrl)
                    put("largeImageUrl", info.largeImageUrl)
                    put("similarArtists", buildJsonArray {
                        info.similarArtists.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
                    })
                }.toString())
            }
        }
        else -> return false
    }
    return true
}

internal fun computeLocalFolderSongCounts(
    folders: List<String>,
    tracks: List<Track>,
): Pair<Int, Map<String, Int>> {
    val localTracks = tracks.filter { it.source.isEmpty() && it.id.isNotBlank() }
    val normalizedPaths = localTracks.mapNotNull { track ->
        runCatching { java.nio.file.Path.of(track.id).toAbsolutePath().normalize() }.getOrNull()
    }
    val counts = LinkedHashMap<String, Int>(folders.size)
    for (folder in folders) {
        val normFolder = runCatching { java.nio.file.Path.of(folder).toAbsolutePath().normalize() }.getOrNull()
        counts[folder] = if (normFolder == null) {
            0
        } else {
            normalizedPaths.count { it.startsWith(normFolder) }
        }
    }
    return localTracks.size to counts
}

internal val VALID_DOWNLOAD_QUALITIES: Set<String> = setOf(
    "highest", "spatial", "master", "hires", "lossless", "standard",
)

/**
 * Normalizes any persisted or user-supplied download quality string (including legacy
 * bitrate strings such as 320/192/128/original) to the canonical 6-tier download quality ID.
 */
internal fun normalizeDownloadQuality(raw: String?): String {
    val q = raw.orEmpty().trim().lowercase()
    return when {
        q.isEmpty() || q == "highest" || q == "original" || q == "best" || q == "dsd" -> "highest"
        q == "spatial" || q == "atmos" || q == "surround" || q == "dolby" || q == "eac3" || q == "臻品全景" || q == "臻品全景声" -> "spatial"
        q == "master" || q == "mastertape" || q == "臻品母带" -> "master"
        q == "hires" || q == "hi-res" || q == "hi_res" || q == "flac24bit" || q == "24bit" -> "hires"
        q == "lossless" || q == "sq" || q == "flac" || q == "alac" || q == "wav" -> "lossless"
        q == "standard" || q == "lossy" || q == "hq" || q == "320" || q == "320k" || q == "high" ||
            q == "192" || q == "192k" || q == "128" || q == "128k" || q == "low" || q == "mp3" -> "standard"
        else -> "highest"
    }
}

/**
 * Closest-tier fallback ladder for each canonical download quality target.
 * Always tries exact match first, then falls back cleanly to the closest available real tier.
 */
internal fun downloadTierPriority(requestedTier: String): List<TrackVersions.Tier> = when (normalizeDownloadQuality(requestedTier)) {
    "spatial" -> listOf(
        TrackVersions.Tier.SPATIAL,
        TrackVersions.Tier.MASTER,
        TrackVersions.Tier.DSD,
        TrackVersions.Tier.HIRES,
        TrackVersions.Tier.LOSSLESS,
        TrackVersions.Tier.HQ,
        TrackVersions.Tier.STANDARD,
    )
    "master" -> listOf(
        TrackVersions.Tier.MASTER,
        TrackVersions.Tier.DSD,
        TrackVersions.Tier.HIRES,
        TrackVersions.Tier.SPATIAL,
        TrackVersions.Tier.LOSSLESS,
        TrackVersions.Tier.HQ,
        TrackVersions.Tier.STANDARD,
    )
    "hires" -> listOf(
        TrackVersions.Tier.HIRES,
        TrackVersions.Tier.LOSSLESS,
        TrackVersions.Tier.MASTER,
        TrackVersions.Tier.SPATIAL,
        TrackVersions.Tier.DSD,
        TrackVersions.Tier.HQ,
        TrackVersions.Tier.STANDARD,
    )
    "lossless" -> listOf(
        TrackVersions.Tier.LOSSLESS,
        TrackVersions.Tier.HIRES,
        TrackVersions.Tier.HQ,
        TrackVersions.Tier.STANDARD,
        TrackVersions.Tier.SPATIAL,
        TrackVersions.Tier.MASTER,
        TrackVersions.Tier.DSD,
    )
    "standard" -> listOf(
        TrackVersions.Tier.STANDARD,
        TrackVersions.Tier.HQ,
        TrackVersions.Tier.LOSSLESS,
        TrackVersions.Tier.HIRES,
        TrackVersions.Tier.SPATIAL,
        TrackVersions.Tier.MASTER,
        TrackVersions.Tier.DSD,
    )
    else -> listOf( // "highest"
        TrackVersions.Tier.DSD,
        TrackVersions.Tier.MASTER,
        TrackVersions.Tier.SPATIAL,
        TrackVersions.Tier.HIRES,
        TrackVersions.Tier.LOSSLESS,
        TrackVersions.Tier.HQ,
        TrackVersions.Tier.STANDARD,
    )
}

internal fun selectVersionForDownloadTier(
    versions: List<TrackVersions.VersionEntry>,
    requestedTier: String,
): TrackVersions.VersionEntry? {
    if (versions.isEmpty()) return null
    val normalized = normalizeDownloadQuality(requestedTier)
    val order = downloadTierPriority(normalized)
    fun rankOf(tier: TrackVersions.Tier): Int {
        val idx = order.indexOf(tier)
        return if (idx >= 0) idx else order.size
    }
    return versions.minWithOrNull(
        Comparator { a, b ->
            val r = rankOf(a.tier).compareTo(rankOf(b.tier))
            if (r != 0) return@Comparator r
            val bd = b.specs.bitDepth.compareTo(a.specs.bitDepth)
            if (bd != 0) return@Comparator bd
            val sr = b.specs.samplingRate.compareTo(a.specs.samplingRate)
            if (sr != 0) return@Comparator sr
            val br = b.specs.bitRate.compareTo(a.specs.bitRate)
            if (br != 0) return@Comparator br
            b.fileBytes.compareTo(a.fileBytes)
        },
    )
}

internal fun classifyPluginQualityTier(token: String): TrackVersions.Tier {
    val q = token.trim().lowercase()
    return when {
        q.contains("atmos") || q.contains("spatial") || q.contains("surround") || q.contains("dolby") || q.contains("全景") -> TrackVersions.Tier.SPATIAL
        q.contains("master") || q.contains("母带") -> TrackVersions.Tier.MASTER
        q.contains("dsd") -> TrackVersions.Tier.DSD
        q.contains("24bit") || q.contains("hires") || q.contains("hi-res") || q.contains("hi_res") || q == "hr" -> TrackVersions.Tier.HIRES
        q.contains("flac") || q.contains("lossless") || q == "sq" || q.contains("ape") || q.contains("wav") || q.contains("alac") -> TrackVersions.Tier.LOSSLESS
        q.contains("320") || q == "hq" || q == "high" -> TrackVersions.Tier.HQ
        else -> TrackVersions.Tier.STANDARD
    }
}

internal fun resolvePluginDownloadQuality(requested: String, available: List<String>): String {
    val clean = available.map { it.trim() }.filter { it.isNotEmpty() }
    if (clean.isEmpty()) return "standard"
    val req = requested.trim()
    // Exact plugin quality token match first (used when user picked a specific real quality in single-track picker).
    clean.firstOrNull { it.equals(req, ignoreCase = true) }?.let { return it }
    val normalizedTier = normalizeDownloadQuality(req)
    val order = downloadTierPriority(normalizedTier)
    fun rankOf(token: String): Int {
        val tier = classifyPluginQualityTier(token)
        val idx = order.indexOf(tier)
        return if (idx >= 0) idx else order.size
    }
    return clean.minByOrNull { rankOf(it) } ?: clean.first()
}

internal fun resolveConfiguredDownloadDir(raw: String): java.nio.file.Path? {
    val trimmed = raw.trim()
    if (trimmed.isEmpty()) return null
    val path = runCatching { java.nio.file.Path.of(trimmed).toAbsolutePath().normalize() }.getOrNull()
        ?: return null
    if (!java.nio.file.Files.isDirectory(path)) return null
    val writable = runCatching {
        val probe = java.nio.file.Files.createTempFile(path, ".aurora-probe-", ".tmp")
        java.nio.file.Files.deleteIfExists(probe)
        true
    }.getOrDefault(false)
    return if (writable) path else null
}

internal fun downloadMedia(
    url: String,
    dir: java.nio.file.Path,
    title: String,
    ext: String,
    headers: Map<String, String> = emptyMap(),
    onProgress: (downloaded: Long, total: Long) -> Unit = { _, _ -> },
): java.nio.file.Path {
    require(ext.matches(Regex("[a-zA-Z0-9]{1,12}")))
    val connection = java.net.URI(url).toURL().openConnection() as java.net.HttpURLConnection
    connection.connectTimeout = 10000
    connection.readTimeout = 30000
    connection.instanceFollowRedirects = false
    headers.forEach { (k, v) ->
        val cleanKey = k.trim()
        if (cleanKey.isNotEmpty() &&
            cleanKey.none { it == '\r' || it == '\n' || it == '\u0000' } &&
            v.none { it == '\r' || it == '\n' || it == '\u0000' }
        ) {
            connection.setRequestProperty(cleanKey, v)
        }
    }
    val part = java.nio.file.Files.createTempFile(dir, ".aurora-", ".tmp")
    try {
        check(connection.responseCode == 200) { "Download HTTP ${connection.responseCode}" }
        val size = connection.contentLengthLong
        require(size <= MAX_DOWNLOAD_BYTES)
        connection.inputStream.use { input ->
            java.nio.file.Files.newOutputStream(part).use { out ->
                val buffer = ByteArray(65536)
                var total = 0L
                var lastEmitMs = 0L
                while (true) {
                    val count = input.read(buffer)
                    if (count < 0) break
                    total += count
                    check(total <= MAX_DOWNLOAD_BYTES)
                    out.write(buffer, 0, count)
                    val now = System.currentTimeMillis()
                    if (now - lastEmitMs >= 150L) {
                        lastEmitMs = now
                        onProgress(total, size)
                    }
                }
                onProgress(total, size)
                check(total > 0 && (size < 0 || total == size)) { "Incomplete download" }
            }
        }
        return uniqueDestination(dir, title, ".$ext") { target ->
            if (java.nio.file.Files.exists(target)) throw java.nio.file.FileAlreadyExistsException(target.toString())
            try {
                java.nio.file.Files.move(part, target, java.nio.file.StandardCopyOption.ATOMIC_MOVE)
            } catch (e: java.nio.file.FileAlreadyExistsException) {
                throw e
            } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                java.nio.file.Files.move(part, target)
            }
        }
    } finally {
        connection.disconnect()
        java.nio.file.Files.deleteIfExists(part)
    }
}

internal fun downloadExternalPublicMedia(
    url: String,
    dir: java.nio.file.Path,
    title: String,
    ext: String,
    client: okhttp3.OkHttpClient = HttpClients.externalPublicClient(30L),
    maxBytes: Long = MAX_DOWNLOAD_BYTES,
): java.nio.file.Path {
    require(ext.matches(Regex("[a-zA-Z0-9]{1,12}")))
    var currentUrl = HttpClients.validatePublicHttpsUrl(url, resolveDns = false)
    val maxRedirects = 4
    val part = java.nio.file.Files.createTempFile(dir, ".aurora-ext-", ".tmp")
    try {
        var saved = false
        for (hop in 0..maxRedirects) {
            val req = okhttp3.Request.Builder()
                .url(currentUrl)
                .header("User-Agent", "AuroraMusic/1.0")
                .get()
                .build()
            val redirectTarget: okhttp3.HttpUrl? = client.newCall(req).execute().use { resp ->
                if (resp.code in listOf(301, 302, 303, 307, 308)) {
                    check(hop < maxRedirects) { "Too many redirects" }
                    val loc = resp.header("Location")?.trim().orEmpty()
                    check(loc.isNotEmpty()) { "Empty redirect Location" }
                    val resolved = currentUrl.resolve(loc)
                        ?: throw SecurityException("Invalid redirect target")
                    HttpClients.validatePublicHttpsUrl(resolved.toString(), resolveDns = false)
                } else {
                    check(resp.code == 200) { "Download HTTP ${resp.code}" }
                    val body = resp.body ?: error("Empty download response")
                    val size = body.contentLength()
                    require(size <= maxBytes) { "Download exceeds size limit" }
                    body.byteStream().use { input ->
                        java.nio.file.Files.newOutputStream(part).use { out ->
                            val buffer = ByteArray(65536)
                            var total = 0L
                            while (true) {
                                val count = input.read(buffer)
                                if (count < 0) break
                                total += count
                                check(total <= maxBytes) { "Download exceeds size limit" }
                                out.write(buffer, 0, count)
                            }
                            check(total > 0 && (size < 0 || total == size)) { "Incomplete download" }
                        }
                    }
                    saved = true
                    null
                }
            }
            if (saved) break
            currentUrl = redirectTarget ?: error("Download redirect aborted")
        }
        check(saved) { "Download did not complete" }
        return uniqueDestination(dir, title, ".$ext") { target ->
            if (java.nio.file.Files.exists(target)) throw java.nio.file.FileAlreadyExistsException(target.toString())
            try {
                java.nio.file.Files.move(part, target, java.nio.file.StandardCopyOption.ATOMIC_MOVE)
            } catch (e: java.nio.file.FileAlreadyExistsException) {
                throw e
            } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                java.nio.file.Files.move(part, target)
            }
        }
    } finally {
        java.nio.file.Files.deleteIfExists(part)
    }
}
