package aurora.core.app

import aurora.features.plugins.PluginManager
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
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
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.plugins.*
import aurora.features.servers.*
import aurora.features.settings.*
import aurora.features.together.*

internal class BackendContext(
    val dataDir: File,
    val desk: Desk,
    val lyricsScope: CoroutineScope,
    val lyricJobs: ConcurrentHashMap<Triple<String, Boolean, List<LyricSource>>, kotlinx.coroutines.Deferred<LyricResult>>,
    val togetherScope: CoroutineScope,
    val together: TogetherController,
    val togetherRemote: TogetherRemoteClient,
    val pluginScope: CoroutineScope,
    val plugins: PluginManager,
    val out: PrintStream,
    val coverDir: File,
) {
    var pairingHost: LanPairingHost? = null
    val pendingPairings = ConcurrentHashMap<String, PendingPairing>()
    val updateDownloadCancelled = java.util.concurrent.atomic.AtomicBoolean(false)
    val pluginPlaySeq = java.util.concurrent.atomic.AtomicLong(0L)
    val pluginPlayJob = AtomicReference<kotlinx.coroutines.Job?>(null)
    fun cancelPendingPluginPlay(): Long {
        pluginPlaySeq.incrementAndGet()
        pluginPlayJob.getAndSet(null)?.cancel()
        return desk.nextPlaybackEpoch()
    }
    val stateDirty = java.util.concurrent.atomic.AtomicBoolean(false)
    val ioScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    val homeInFlightLock = Any()
    var homeInFlight: kotlinx.coroutines.CompletableDeferred<Pair<List<Track>, Map<String, List<Track>>>>? = null
    var homeInFlightForce = false
    private val coverThreadCounter = AtomicInteger(0)
    val coverExecutor = Executors.newFixedThreadPool(6) { runnable ->
        Thread(runnable, "aurora-backend-cover-${coverThreadCounter.incrementAndGet()}").apply { isDaemon = true }
    }
    val coverInFlight = ConcurrentHashMap<String, java.util.concurrent.CompletableFuture<String>>()
    val coverKey = AtomicReference("")
    val coverPath = AtomicReference("")
    val coverRevision = AtomicInteger(0)
    private data class CachedTrackVersions(
        val cacheKey: String,
        val json: JsonArray?,
    )
    @Volatile private var cachedTrackVersions: CachedTrackVersions? = null
    val libraryRevision = AtomicInteger(0)
    val scopeCoverCache = ConcurrentHashMap<String, String>()
    val serverPlaylistCoverKeys = ConcurrentHashMap<String, List<String>>()
    var lastState = ""
    var lastTick = 0L
    var lastSave = 0L
    var lastStateAt = 0L
    var lastTrackKey: String? = null
    var lastCoverAttempt = 0L
    var coverAttempts = 0
    var lastMessageId = -1
    var lastStateKey = ""

    fun coverCacheKey(track: Track): String =
        if (track.source.isNotBlank() && track.coverId.isNotBlank()) {
            val serverId = desk.session.accounts.firstOrNull { it.key == track.source }?.effectiveServerId ?: track.source
            ServerScopedId.scopedCoverCacheKey(serverId, track)
        } else {
            track.key
        }

    fun pickCoverKeys(tracks: List<Track>): List<String> {
        if (tracks.isEmpty()) return emptyList()
        val chosen = ArrayList<Track>(4)
        val seenAlbums = HashSet<Pair<String, String>>()
        for (t in tracks) {
            if (chosen.size >= 4) break
            if (seenAlbums.add(t.albumGroup)) chosen += t
        }
        if (chosen.size < 4) {
            for (t in tracks) {
                if (chosen.size >= 4) break
                if (chosen.none { it.key == t.key }) chosen += t
            }
        }
        return chosen.map { it.key }
    }

    private val shuttingDown = java.util.concurrent.atomic.AtomicBoolean(false)

    fun shutdownAll() {
        if (!shuttingDown.compareAndSet(false, true)) return
        runCatching { pairingHost?.close() }
        pairingHost = null
        pendingPairings.clear()
        runCatching { cancelPendingPluginPlay() }
        runCatching { togetherRemote.setDiscoveryActive(false) }
        runCatching { togetherRemote.leaveRoom() }
        runCatching { togetherRemote.shutdown() }
        runCatching { together.leave() }
        runCatching { lyricsScope.cancel() }
        runCatching { togetherScope.cancel() }
        runCatching { pluginScope.cancel() }
        runCatching { ioScope.cancel() }
        runCatching { coverExecutor.shutdownNow() }
        runCatching { plugins.close() }
        runCatching { desk.save(force = true) }
        runCatching { desk.close() }
        runCatching { out.flush() }
        runCatching { DiagLogger.flush() }
    }

    fun requestCover(track: Track?, force: Boolean = false, preserveCurrentCover: Boolean = false) {
        if (track == null) {
            coverKey.set("")
            coverPath.set("")
            coverRevision.incrementAndGet()
            return
        }
        if (!force && track.key == coverKey.get()) return
        coverKey.set(track.key)
        if (!preserveCurrentCover) {
            coverPath.set("")
        }
        val key = track.key
        resolveCoverAsync(track, px = 640) { path ->
            if (coverKey.get() == key) {
                if (path.isNotEmpty() || !preserveCurrentCover) {
                    val prev = coverPath.get()
                    if (path != prev) {
                        coverPath.set(path)
                        coverRevision.incrementAndGet()
                    }
                }
            }
        }
    }

    fun resolveBackground(name: String): String {
        if (name.isBlank()) return ""
        val dir = File(dataDir, "backgrounds").toPath().toAbsolutePath().normalize()
        val cleanName = name.substringAfterLast('/').substringAfterLast('\\')
        val candidate = dir.resolve(cleanName).normalize()
        return if (candidate.startsWith(dir) && Files.isRegularFile(candidate)) candidate.toAbsolutePath().toString() else ""
    }

    fun send(json: String) {
        synchronized(out) { out.println(json) }
    }

    fun resolvePluginId(t: Track): String =
        if (t.isPluginTrack) t.source.removePrefix("plugin:").trim() else ""

    fun resolvePluginName(t: Track): String {
        if (!t.isPluginTrack) return ""
        if (t.pluginName.isNotBlank()) return t.pluginName.trim()
        val pid = resolvePluginId(t)
        if (pid.isNotEmpty()) {
            plugins.listPlugins().firstOrNull { it.id.equals(pid, ignoreCase = true) }?.name
                ?.takeIf { it.isNotBlank() }
                ?.let { return it }
            plugins.findCachedTrack(t.key)?.pluginName
                ?.takeIf { it.isNotBlank() }
                ?.let { return it }
        }
        // Safe non-mutating display fallback for legacy history entries without pluginName.
        val idLower = t.id.lowercase()
        if (idLower.startsWith("bv1") || idLower.contains("bilibili") || pid.contains("bili", ignoreCase = true)) {
            return "B站"
        }
        if (pid.isNotEmpty() && pid.length <= 24 && !pid.all { it.isDigit() || it in "abcdef-" }) {
            return pid
        }
        return ""
    }

    internal data class MergedArtistTrack(
        val track: Track,
        val mergedPlayCount: Int,
        val mergedSources: List<String>,
    )

    internal fun normalizedTrackKey(t: Track): String {
        val titleFp = fingerprintOf(t.title.trim())
        val artistFp = fingerprintOf(t.artist.ifBlank { t.albumArtist }.trim())
        if (titleFp.isEmpty()) return t.key
        return "$titleFp|$artistFp"
    }

    internal fun sourceDisplayTag(t: Track): String = when {
        t.isPluginTrack -> resolvePluginName(t).ifBlank { "插件" }
        t.isRadioTrack -> "电台"
        t.isLocalTrack -> "本地"
        else -> "服务器"
    }

    internal fun deduplicateArtistTracks(tracks: List<Track>): List<MergedArtistTrack> {
        if (tracks.isEmpty()) return emptyList()
        data class Bucket(
            val items: MutableList<Track>,
            var totalPlays: Int,
            val seenKeys: MutableSet<String>,
            val sources: LinkedHashSet<String>,
        )
        val buckets = LinkedHashMap<String, Bucket>()
        for (t in tracks) {
            val norm = normalizedTrackKey(t)
            val stat = desk.playStat(t)
            val existing = buckets[norm]
            if (existing == null) {
                buckets[norm] = Bucket(
                    items = mutableListOf(t),
                    totalPlays = stat.count,
                    seenKeys = linkedSetOf(t.key),
                    sources = linkedSetOf(sourceDisplayTag(t)),
                )
            } else {
                if (existing.seenKeys.add(t.key)) {
                    existing.items.add(t)
                    existing.totalPlays += stat.count
                }
                existing.sources.add(sourceDisplayTag(t))
            }
        }
        val pref = desk.session.versionPreference
        val manual = desk.session.manualTrackVersions
        return buckets.values.map { b ->
            val best = if (b.items.size == 1) {
                b.items[0]
            } else {
                TrackVersions.collapseTracks(
                    tracks = b.items,
                    preference = pref,
                    formatProvider = { desk.formatOf(it) },
                    specsProvider = { desk.audioSpecsOf(it) },
                    bytesProvider = { desk.fileBytesOf(it) },
                    pathProvider = { desk.filePathOf(it) },
                    manualVersions = manual,
                ).firstOrNull() ?: b.items[0]
            }
            MergedArtistTrack(best, b.totalPlays, b.sources.toList())
        }
    }

    internal fun preserveArtistTracks(tracks: List<Track>): List<MergedArtistTrack> {
        if (tracks.isEmpty()) return emptyList()
        val seen = HashSet<String>(tracks.size)
        return tracks.mapNotNull { t ->
            if (!seen.add(t.key)) null
            else MergedArtistTrack(t, desk.playStat(t).count, emptyList())
        }
    }

    /**
     * Lightweight track availability check used for playlists and favorites:
     * - Local tracks: verifies the audio file still exists on disk.
     * - Server tracks: checks whether the server is connected or a valid offline audio cache exists.
     */
    fun evaluateTrackAvailability(t: Track): String {
        if (t.isPluginTrack || t.isRadioTrack || t.streamUrl.isNotEmpty()) return ""
        if (t.source.isEmpty()) {
            return if (File(t.id).isFile) "" else "missing_file"
        }
        if (desk.apiFor(t) != null) return ""
        val hasCache = desk.audioCache.cachedFile(t, desk.session.bitrate, desk.session.format) != null ||
            desk.audioCache.cachedFile(t, 0, "raw") != null
        return if (hasCache) "" else "server_offline"
    }

    fun trackJson(
        t: Track,
        playCountOverride: Int? = null,
        mergedSources: List<String>? = null,
        checkAvailability: Boolean = false,
    ): JsonElement {
        val stat = desk.playStat(t)
        val pid = resolvePluginId(t)
        val pname = resolvePluginName(t)
        val specs = desk.audioSpecsOf(t)
        val fileBytes = desk.fileBytesOf(t)
        val filePath = desk.filePathOf(t)
        val fmt = desk.formatOf(t)
        val tier = TrackVersions.detectTier(t, filePath, specs, fmt).id
        val unavailableReason = if (checkAvailability) evaluateTrackAvailability(t) else ""
        return buildJsonObject {
            put("id", t.id)
            put("key", t.key)
            put("title", t.title)
            put("artist", t.artist)
            if (t.artistId.isNotBlank()) put("artistId", t.artistId)
            put("album", t.album)
            put("albumArtist", t.albumArtist)
            put("durationMs", t.durationMs)
            put("source", t.source)
            put("sourceKind", t.sourceKind.name)
            if (pid.isNotEmpty()) put("pluginId", pid)
            if (pname.isNotEmpty()) put("pluginName", pname)
            put("coverId", t.coverId)
            put("format", fmt)
            put("tier", tier)
            put("samplingRate", specs.samplingRate)
            put("bitDepth", specs.bitDepth)
            put("channelCount", specs.channelCount)
            put("bitRate", specs.bitRate)
            if (fileBytes > 0L) put("fileBytes", fileBytes)
            if (filePath.isNotEmpty()) put("filePath", filePath)
            put("playCount", playCountOverride ?: stat.count)
            put("playCountServer", stat.server)
            put("favorite", desk.isFavorite(t))
            put("userRating", desk.userRatingOf(t))
            put("canRate", desk.supportsRating(t))
            if (unavailableReason.isNotEmpty()) put("unavailableReason", unavailableReason)
            if (!mergedSources.isNullOrEmpty()) {
                put("mergedSources", mergedSources.joinToString(" / "))
            }
        }
    }

    /** Flat catalogue for one client scope; search merges every visible collection. */
    fun scopeTracks(
        scope: String,
        playlist: String,
        query: String,
        album: String = "",
        artist: String = "",
    ): List<Track> {
        val base = when (scope) {
            "local" -> desk.library.filter { it.source.isEmpty() && File(it.id).isFile }
            "server" -> desk.remoteTracks().filterNot { it.source.startsWith("plugin:") }
            "serverFavorites" -> desk.favoritesIn(null).filter { it.source.isNotEmpty() && !it.source.startsWith("plugin:") }
            "favorites" -> desk.session.favorites
            "playlist" -> desk.session.playlists[playlist].orEmpty()
            "all" -> desk.allSongs()
            "search" -> (
                desk.library +
                    desk.remoteTracks() +
                    desk.session.favorites +
                    desk.session.playlists.values.flatten() +
                    desk.session.queue
                ).filterNot { it.source.startsWith("plugin:") }
                .distinctBy { it.key }
            else -> emptyList()
        }
        var filtered = base
        val albumFilter = album.trim()
        val artistFilter = artist.trim()
        if (albumFilter.isNotEmpty()) {
            filtered = filtered.filter { it.album.trim().equals(albumFilter, ignoreCase = true) }
        }
        if (artistFilter.isNotEmpty()) {
            filtered = if (albumFilter.isNotEmpty()) {
                filtered.filter {
                    val effArtist = it.albumArtist.ifBlank { it.artist }.trim()
                    effArtist.equals(artistFilter, ignoreCase = true)
                }
            } else {
                val direct = filtered.filter { matchesArtist(it, artistFilter) }
                if (direct.isNotEmpty()) {
                    direct
                } else {
                    val primary = splitArtistNames(artistFilter).firstOrNull().orEmpty()
                    if (primary.isNotEmpty() && !primary.equals(artistFilter, ignoreCase = true)) {
                        filtered.filter { matchesArtist(it, primary) }
                    } else {
                        direct
                    }
                }
            }
        }
        val q = query.trim()
        if (q.isNotEmpty()) {
            filtered = filtered.filter {
                it.title.contains(q, ignoreCase = true) ||
                    it.artist.contains(q, ignoreCase = true) ||
                    it.albumArtist.contains(q, ignoreCase = true) ||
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
        return filtered
    }

    fun findTrack(key: String): Track? {
        if (key.isBlank()) return null
        return (desk.library.asSequence() +
            desk.remoteTracks().asSequence() +
            desk.serverSupplementalTracks.values.asSequence() +
            desk.favoritesIn(null).asSequence() +
            desk.session.favorites.asSequence() +
            desk.session.history.asSequence() +
            desk.session.playlists.values.asSequence().flatten() +
            desk.session.queue.asSequence())
            .firstOrNull { it.key == key }
            ?: plugins.findCachedTrack(key)?.let { plugins.toAuroraTrack(it) }
    }

    private fun coverCacheFile(rawKey: String): File {
        val hash = MessageDigest.getInstance("SHA-256").digest(rawKey.toByteArray())
        return File(coverDir, HexFormat.of().formatHex(hash) + ".img")
    }

    private fun existingCoverPath(rawKey: String): String {
        if (rawKey.isBlank()) return ""
        scopeCoverCache[rawKey]?.let { if (File(it).isFile && File(it).length() > 0L) return it }
        val file = coverCacheFile(rawKey)
        if (file.isFile && file.length() > 0L) {
            return file.absolutePath.also { scopeCoverCache[rawKey] = it }
        }
        return ""
    }

    private fun persistCoverBytes(file: File, bytes: ByteArray): String {
        if (!file.isFile || file.length() != bytes.size.toLong()) {
            val temp = File(coverDir, "${file.name}.${Thread.currentThread().threadId()}.tmp")
            temp.writeBytes(bytes)
            Files.move(temp.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING)
        }
        return file.absolutePath
    }

    private fun hasDirectCoverHint(t: Track): Boolean =
        t.coverId.isNotBlank() || t.artworkUrl.isNotBlank() || (t.source.isEmpty() && File(t.id).isFile)

    /**
     * Enriches stale/historical Track snapshots (history, stats, home sections) against the live
     * local + server library so coverId, artworkUrl, albumArtist, and duration stay current.
     */
    fun enrichTracksFromLiveLibrary(tracks: List<Track>): List<Track> {
        if (tracks.isEmpty()) return tracks
        val livePool = desk.library + desk.remoteTracks() + desk.serverSupplementalTracks.values
        val stationsByKey = desk.session.stations.associateBy { it.key }
        val stationsByUrl = desk.session.stations.filter { it.streamUrl.isNotBlank() }.associateBy { it.streamUrl }

        val byKey = HashMap<String, Track>(livePool.size)
        val byId = HashMap<Pair<String, String>, Track>(livePool.size)
        val byTitleArtist = HashMap<Triple<String, String, String>, Track>()
        val byAlbum = HashMap<Triple<String, String, String>, Track>()

        fun preferLive(existing: Track?, candidate: Track): Track {
            if (existing == null) return candidate
            val exCover = hasDirectCoverHint(existing)
            val candCover = hasDirectCoverHint(candidate)
            if (!exCover && candCover) return candidate
            if (exCover && !candCover) return existing
            if (existing.durationMs <= 0L && candidate.durationMs > 0L) return candidate
            return existing
        }

        for (lt in livePool) {
            byKey[lt.key] = preferLive(byKey[lt.key], lt)
            if (lt.id.isNotBlank()) {
                val idKey = lt.source to lt.id
                byId[idKey] = preferLive(byId[idKey], lt)
            }
            val normT = lt.title.trim().lowercase()
            val normA = lt.artist.trim().lowercase()
            if (normT.isNotEmpty()) {
                val ta = Triple(lt.source, normT, normA)
                byTitleArtist[ta] = preferLive(byTitleArtist[ta], lt)
            }
            val normAlb = lt.album.trim().lowercase()
            if (normAlb.isNotEmpty() && hasDirectCoverHint(lt)) {
                val effArt = lt.albumArtist.ifBlank { lt.artist }.trim().lowercase()
                val albKey = Triple(lt.source, normAlb, effArt)
                byAlbum[albKey] = preferLive(byAlbum[albKey], lt)
            }
        }

        return tracks.map { t ->
            if (t.isPluginTrack) {
                val cached = plugins.findCachedTrack(t.key)
                return@map if (cached != null) {
                    t.copy(
                        artworkUrl = t.artworkUrl.ifBlank { cached.artworkUrl },
                        pluginName = t.pluginName.ifBlank { cached.pluginName },
                        album = t.album.ifBlank { cached.album },
                        artist = t.artist.ifBlank { cached.artist },
                        durationMs = if (t.durationMs > 0L) t.durationMs else cached.durationMs,
                    )
                } else {
                    t
                }
            }
            if (t.isRadioTrack) {
                val st = stationsByKey[t.key] ?: t.streamUrl.takeIf { it.isNotBlank() }?.let { stationsByUrl[it] }
                return@map if (st != null) {
                    t.copy(
                        artworkUrl = t.artworkUrl.ifBlank { st.artworkUrl },
                        streamUrl = t.streamUrl.ifBlank { st.streamUrl },
                        title = t.title.ifBlank { st.title },
                        artist = t.artist.ifBlank { st.artist },
                    )
                } else {
                    t
                }
            }
            if (livePool.isEmpty()) return@map t
            val live = byKey[t.key]
                ?: t.id.takeIf { it.isNotBlank() }?.let { byId[t.source to it] }
                ?: t.title.trim().lowercase().takeIf { it.isNotEmpty() }?.let { nt ->
                    val na = t.artist.trim().lowercase()
                    byTitleArtist[Triple(t.source, nt, na)]
                        ?: if (t.source.isNotEmpty()) byTitleArtist[Triple("", nt, na)] else null
                }
            val merged = if (live != null) {
                val sameSource = live.source == t.source
                t.copy(
                    coverId = if (t.coverId.isNotBlank() || !sameSource) t.coverId else live.coverId,
                    artworkUrl = if (t.artworkUrl.isNotBlank() || (!sameSource && live.source.isNotEmpty())) t.artworkUrl else live.artworkUrl,
                    album = t.album.ifBlank { live.album },
                    artist = t.artist.ifBlank { live.artist },
                    albumArtist = t.albumArtist.ifBlank { live.albumArtist },
                    durationMs = if (t.durationMs > 0L) t.durationMs else live.durationMs,
                )
            } else {
                t
            }
            if (merged.coverId.isBlank() && merged.artworkUrl.isBlank() && merged.album.isNotBlank()) {
                val effArt = merged.albumArtist.ifBlank { merged.artist }.trim().lowercase()
                val albPeer = byAlbum[Triple(merged.source, merged.album.trim().lowercase(), effArt)]
                if (albPeer != null && albPeer.source == merged.source) {
                    merged.copy(
                        coverId = merged.coverId.ifBlank { albPeer.coverId },
                        artworkUrl = merged.artworkUrl.ifBlank { albPeer.artworkUrl },
                    )
                } else {
                    merged
                }
            } else {
                merged
            }
        }
    }

    internal fun collectCoverFallbackCandidates(track: Track): List<Track> {
        val livePool = desk.library + desk.remoteTracks() + desk.serverSupplementalTracks.values
        if (livePool.isEmpty()) return emptyList()

        val normTitle = track.title.trim().lowercase()
        val normArtist = track.artist.trim().lowercase()
        val normAlbum = track.album.trim().lowercase()
        val normAlbumArtist = track.albumArtist.ifBlank { track.artist }.trim().lowercase()
        val targetGroup = TrackVersions.groupKey(track)

        val exactOrId = ArrayList<Track>()
        val versionSiblings = ArrayList<Track>()
        val titleArtistPeers = ArrayList<Track>()
        val albumPeers = ArrayList<Track>()

        for (cand in livePool) {
            if (cand.source != track.source && cand.source.isNotEmpty()) continue
            if (cand.key == track.key && cand.coverId == track.coverId && cand.artworkUrl == track.artworkUrl) continue
            when {
                cand.key == track.key || (track.id.isNotBlank() && cand.source == track.source && cand.id == track.id) -> exactOrId += cand
                targetGroup.isNotEmpty() && TrackVersions.groupKey(cand) == targetGroup -> versionSiblings += cand
                normTitle.isNotEmpty() && cand.title.trim().lowercase() == normTitle
                    && (normArtist.isEmpty() || cand.artist.trim().lowercase() == normArtist) -> titleArtistPeers += cand
                normAlbum.isNotEmpty() && cand.album.trim().lowercase() == normAlbum
                    && (normAlbumArtist.isEmpty() || cand.albumArtist.ifBlank { cand.artist }.trim().lowercase() == normAlbumArtist) -> albumPeers += cand
            }
        }

        val ordered = ArrayList<Track>(8)
        val seenCanonical = HashSet<String>()
        seenCanonical += coverCacheKey(track)

        fun appendPrioritized(bucket: List<Track>, limit: Int) {
            if (bucket.isEmpty()) return
            var added = 0
            for (pass in 0..1) {
                for (c in bucket) {
                    if (added >= limit || ordered.size >= 6) return
                    val direct = hasDirectCoverHint(c)
                    if ((pass == 0) != direct) continue
                    val ck = coverCacheKey(c)
                    if (seenCanonical.add(ck)) {
                        ordered += c
                        added++
                    }
                }
            }
        }

        appendPrioritized(exactOrId, 2)
        appendPrioritized(versionSiblings, 3)
        appendPrioritized(titleArtistPeers, 2)
        appendPrioritized(albumPeers, 2)
        return ordered
    }

    internal fun fastCachedCoverPath(track: Track, canonical: String = coverCacheKey(track)): String {
        existingCoverPath(canonical).takeIf { it.isNotEmpty() }?.let { return it }
        existingCoverPath(track.key).takeIf { it.isNotEmpty() }?.let { matchedPath ->
            scopeCoverCache[canonical] = matchedPath
            return matchedPath
        }
        return ""
    }

    private fun computeCoverNow(track: Track, canonical: String, px: Int): String {
        val file = coverCacheFile(canonical)
        return try {
            val directBytes = togetherRemote.fetchGuestCoverIfMatching(track.key)
                ?: runBlocking { loadCoverBytes(desk, track, px) }
            if (directBytes != null && directBytes.isNotEmpty()) {
                persistCoverBytes(file, directBytes).also { scopeCoverCache[canonical] = it }
            } else {
                resolveFallbackCover(track, canonical, file, px)
            }
        } catch (t: Throwable) {
            val safeSource = DiagLogger.redactSource(track.source)
            val safeId = if (track.source.isEmpty()) File(track.id).name else track.coverId.ifBlank { track.id }
            DiagLogger.warnThrottled(
                "Cover.coverFor",
                "coverFor|$safeSource|$safeId|${t.javaClass.simpleName}",
                "coverFor failed source=$safeSource id=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
            )
            ""
        }
    }

    /**
     * Non-blocking cover resolution:
     * 1. Fast-hits `existingCoverPath` synchronously on caller thread without executor submission.
     * 2. Deduplicates concurrent requests via `coverInFlight.whenComplete` so duplicate requests
     *    never block `coverExecutor` worker threads waiting on `.get(25s)`.
     */
    fun resolveCoverAsync(track: Track, px: Int = 320, onResolved: (String) -> Unit) {
        val canonical = coverCacheKey(track)
        val fast = fastCachedCoverPath(track, canonical)
        if (fast.isNotEmpty()) {
            onResolved(fast)
            return
        }

        val created = java.util.concurrent.CompletableFuture<String>()
        val existing = coverInFlight.putIfAbsent(canonical, created)
        if (existing != null) {
            existing.whenComplete { path, err ->
                if (err != null) {
                    DiagLogger.warnThrottled(
                        "Cover.resolveAsync",
                        "await|$canonical|${err.javaClass.simpleName}",
                        "cover in-flight callback failed: ${err.javaClass.simpleName}: ${err.message.orEmpty()}",
                    )
                }
                onResolved(path.orEmpty())
            }
            return
        }

        created.whenComplete { path, _ -> onResolved(path.orEmpty()) }
        try {
            coverExecutor.submit {
                var resolved = ""
                try {
                    resolved = fastCachedCoverPath(track, canonical).ifEmpty {
                        computeCoverNow(track, canonical, px)
                    }
                } finally {
                    coverInFlight.remove(canonical, created)
                    created.complete(resolved)
                }
            }
        } catch (rej: Throwable) {
            coverInFlight.remove(canonical, created)
            created.complete("")
        }
    }

    /**
     * Unified global cover resolver shared by all pages (Home, ListeningStats, RecentPlays,
     * Music Servers, Local Library, Playlists, Album Detail, and NowPlaying).
     * Callers on IPC / playback paths should prefer [resolveCoverAsync] so `coverExecutor` threads never block.
     */
    fun coverFor(track: Track, px: Int = 320): String {
        val canonical = coverCacheKey(track)
        fastCachedCoverPath(track, canonical).takeIf { it.isNotEmpty() }?.let { return it }

        val created = java.util.concurrent.CompletableFuture<String>()
        val existing = coverInFlight.putIfAbsent(canonical, created)
        if (existing != null) {
            return existing.getNow("")
        }

        return try {
            val resolved = computeCoverNow(track, canonical, px)
            created.complete(resolved)
            resolved
        } finally {
            coverInFlight.remove(canonical, created)
        }
    }

    private fun resolveFallbackCover(track: Track, canonical: String, targetFile: File, px: Int): String {
        val candidates = collectCoverFallbackCandidates(track)
        for (cand in candidates) {
            val candCanonical = coverCacheKey(cand)
            val cached = existingCoverPath(candCanonical).ifEmpty { existingCoverPath(cand.key) }
            if (cached.isNotEmpty()) {
                scopeCoverCache[canonical] = cached
                return cached
            }
            val bytes = try {
                runBlocking { loadCoverBytes(desk, cand, px) }
            } catch (t: Throwable) {
                val safeSource = DiagLogger.redactSource(cand.source)
                DiagLogger.warnThrottled(
                    "Cover.fallback",
                    "fb|$safeSource|${t.javaClass.simpleName}",
                    "Fallback cover fetch failed source=$safeSource: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
                )
                null
            }
            if (bytes != null && bytes.isNotEmpty()) {
                val candFile = coverCacheFile(candCanonical)
                val savedCand = persistCoverBytes(candFile, bytes)
                scopeCoverCache[candCanonical] = savedCand
                val savedTarget = if (targetFile.absolutePath == candFile.absolutePath) {
                    savedCand
                } else {
                    persistCoverBytes(targetFile, bytes)
                }
                scopeCoverCache[canonical] = savedTarget
                return savedTarget
            }
        }
        return ""
    }

    /**
     * Explicitly matches online artwork for a single track (bypasses global onlineArtwork switch
     * and 24h miss cache), caches the result, and immediately refreshes current playback cover state.
     */
    fun matchOnlineCoverFor(track: Track): Pair<String, String> {
        val safeSource = DiagLogger.redactSource(track.source)
        val safeId = if (track.source.isEmpty()) File(track.id).name else track.coverId.ifBlank { track.id }
        val effectiveDurationMs = when {
            track.durationMs > 0 -> track.durationMs
            desk.track?.key == track.key && desk.length > 0 -> desk.length
            else -> 0L
        }
        val cacheDir = desk.showSignal.parentFile.toPath().resolve("online-artwork")
        val bytes = try {
            runBlocking {
                OnlineArtwork.find(
                    song = track,
                    duration = effectiveDurationMs,
                    cache = cacheDir,
                    sources = desk.session.coverSources,
                    apiKeyProvider = { id -> desk.file.restoredExternalApiKey("cover", id) },
                    bypassMissCache = true,
                )
            }
        } catch (t: Throwable) {
            DiagLogger.warnThrottled(
                "Cover.matchSingle",
                "matchSingle|$safeSource|$safeId|${t.javaClass.simpleName}",
                "Single-track online artwork failed source=$safeSource id=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
            )
            return "" to "network_error"
        }
        if (bytes == null || bytes.isEmpty()) {
            return "" to "not_found"
        }
        val path = try {
            val keyHash = HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(track.key.toByteArray()))
            val trackFile = File(coverDir, "$keyHash.img")
            val tempTrack = File(coverDir, "${trackFile.name}.${Thread.currentThread().threadId()}.tmp")
            tempTrack.writeBytes(bytes)
            Files.move(tempTrack.toPath(), trackFile.toPath(), StandardCopyOption.REPLACE_EXISTING)

            val canonical = coverCacheKey(track)
            val canonicalHash = HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(canonical.toByteArray()))
            val canonicalFile = File(coverDir, "$canonicalHash.img")
            if (canonicalFile.absolutePath != trackFile.absolutePath) {
                val tempCanonical = File(coverDir, "${canonicalFile.name}.${Thread.currentThread().threadId()}.tmp")
                tempCanonical.writeBytes(bytes)
                Files.move(tempCanonical.toPath(), canonicalFile.toPath(), StandardCopyOption.REPLACE_EXISTING)
            }
            scopeCoverCache[canonical] = canonicalFile.absolutePath
            trackFile.absolutePath
        } catch (t: Throwable) {
            DiagLogger.warnThrottled(
                "Cover.matchSingle",
                "write|$safeSource|$safeId|${t.javaClass.simpleName}",
                "Single-track cover cache write failed source=$safeSource id=$safeId: ${t.javaClass.simpleName}",
            )
            return "" to "network_error"
        }
        if (desk.track?.key == track.key) {
            coverKey.set(track.key)
            coverPath.set(path)
            coverRevision.incrementAndGet()
            stateDirty.set(true)
        }
        return path to "ok"
    }


    fun accountJson(account: Account): JsonObject {
        val caps = desk.capabilities[account.key]
        val fallbackType = when (account.protocol.lowercase()) {
            "jellyfin" -> "Jellyfin"
            "plex" -> "Plex"
            else -> "Subsonic"
        }
        val serverType = caps?.serverType?.trim()?.takeIf { it.isNotEmpty() } ?: fallbackType
        val displayName = account.label.trim().ifBlank { serverType.replaceFirstChar { it.uppercase() } }
        return buildJsonObject {
            put("key", account.key)
            put("name", displayName)
            put("displayName", displayName)
            put("label", account.label)
            put("address", account.address)
            put("publicAddress", account.publicAddress)
            put("user", account.user)
            put("protocol", account.protocol)
            put("serverType", serverType)
            put("serverVersion", caps?.serverVersion.orEmpty())
            put("apiVersion", caps?.version.orEmpty())
            put("openSubsonic", caps?.openSubsonic == true)
            put("note", caps?.note.orEmpty())
            put("enabled", account.enabled)
            put("status", when {
                !account.enabled -> "DISABLED"
                desk.connectedKeys().contains(account.key) -> "CONNECTED"
                desk.connectError.containsKey(account.key) -> "FAILED"
                else -> "CONNECTING"
            })
            put("error", desk.connectError[account.key] ?: "")
            put("songCount", desk.accountSongCount(account.key))
            put("albumCount", desk.accountAlbumCount(account.key))
            put("scanning", desk.scanProgress.containsKey(account.key))
        }
    }

    fun stateJson(): String {
        val session = desk.session
        val track = desk.track
        val trackElement: JsonElement = track?.let {
            val specs = desk.audioSpecsOf(it)
            val fileBytes = desk.fileBytesOf(it)
            val filePath = desk.filePathOf(it)
            val pid = resolvePluginId(it)
            val pname = resolvePluginName(it)
            buildJsonObject {
                put("id", it.id)
                put("key", it.key)
                put("title", it.title)
                put("artist", it.artist)
                put("album", it.album)
                put("albumArtist", it.albumArtist)
                put("durationMs", it.durationMs)
                put("source", it.source)
                put("sourceKind", it.sourceKind.name)
                if (pid.isNotEmpty()) put("pluginId", pid)
                if (pname.isNotEmpty()) put("pluginName", pname)
                put("coverId", it.coverId)
                val fmt = desk.formatOf(it)
                put("format", fmt)
                put("tier", TrackVersions.detectTier(it, filePath, specs, fmt).id)
                put("samplingRate", specs.samplingRate)
                put("bitDepth", specs.bitDepth)
                put("channelCount", specs.channelCount)
                put("bitRate", specs.bitRate)
                if (fileBytes > 0L) put("fileBytes", fileBytes)
                if (filePath.isNotEmpty()) put("filePath", filePath)
                put("favorite", desk.isFavorite(it))
                put("userRating", desk.userRatingOf(it))
                put("canRate", desk.supportsRating(it))
                val verCacheKey = "${it.key}|${libraryRevision.get()}|${desk.remoteRevision.get()}|${desk.session.library?.size ?: 0}|${desk.session.queue.size}|${desk.session.versionPreference}"
                val cachedVer = cachedTrackVersions
                val versionsJson = if (cachedVer != null && cachedVer.cacheKey == verCacheKey) {
                    cachedVer.json
                } else {
                    val versionPool = desk.library + desk.remoteTracks() + desk.serverSupplementalTracks.values + desk.session.queue
                    val versions = TrackVersions.findVersions(
                        target = it,
                        pool = versionPool,
                        preference = desk.session.versionPreference,
                        formatProvider = { t -> desk.formatOf(t) },
                        specsProvider = { t -> desk.audioSpecsOf(t) },
                        bytesProvider = { t -> desk.fileBytesOf(t) },
                        pathProvider = { t -> desk.filePathOf(t) },
                    )
                    val built = if (versions.size >= 2) {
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
                                    put("current", v.track.key == it.key)
                                })
                            }
                        }
                    } else {
                        null
                    }
                    cachedTrackVersions = CachedTrackVersions(verCacheKey, built)
                    built
                }
                if (versionsJson != null) {
                    put("versions", versionsJson)
                }
            }
        } ?: JsonNull
        val queueStart = if (session.queue.size <= 300) 0 else (session.index - 50).coerceAtLeast(0)
        val queueEnd = (queueStart + 300).coerceAtMost(session.queue.size)
        val queueElement: JsonElement = buildJsonArray {
            for (idx in queueStart until queueEnd) {
                val item = session.queue[idx]
                add(buildJsonObject {
                    put("index", idx)
                    put("key", item.key)
                    put("title", item.title)
                    put("artist", item.artist)
                    put("album", item.album)
                    put("durationMs", item.durationMs)
                    put("source", item.source)
                })
            }
        }
        val accountsElement: JsonElement = buildJsonArray {
            session.accounts.forEach { account ->
                add(accountJson(account))
            }
        }
        val versionSwitching = desk.isSwitchingVersion
        val effectivePos = if (versionSwitching && desk.switchingVersionResumePos > desk.position) {
            desk.switchingVersionResumePos
        } else {
            desk.position
        }
        return buildJsonObject {
            put("type", "state")
            put("playing", desk.playing)
            put("versionSwitch", versionSwitching)
            put("stopAfterCurrent", desk.stopAfterCurrent)
            put("stopAfterCurrentSeq", desk.stopAfterCurrentSeq)
            put("position", effectivePos)
            put("length", desk.length.takeIf { it > 0L } ?: desk.track?.durationMs?.coerceAtLeast(0L) ?: 0L)
            put("volume", session.volume)
            put("shuffle", session.shuffle)
            put("trackOnlineLyrics", track != null && session.prefersOnlineLyrics(track.key))
            put("canMatchLyrics", track != null && track.id.isNotBlank() && (track.streamUrl.isEmpty() || track.source.startsWith("plugin:")))
            put("loop", session.loop.name)
            put("queueIndex", session.index)
            put("queueOffset", queueStart)
            put("queueCount", session.queue.size)
            put("libraryCount", desk.library.size)
            put("remoteCount", desk.remoteTracks().size)
            put("serverPlaylistsCount", desk.serverPlaylists.values.sumOf { it.size })
            put("scanning", desk.scanProgress.isNotEmpty())
            put("favoritesCount", session.favorites.size)
            put("libraryRevision", libraryRevision.get() + desk.remoteRevision.get())
            put("historyRevision", desk.historyRevision.get())
            put("playlists", buildJsonArray {
                session.playlists.forEach { (name, songs) ->
                    add(buildJsonObject {
                        put("name", name)
                        put("count", songs.size)
                        put("public", desk.session.playlistVisibility[name] ?: false)
                        put("coverKeys", buildJsonArray {
                            pickCoverKeys(songs).forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
                        })
                    })
                }
            })
            put("folders", buildJsonArray { session.folders.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) } })
            val (localCount, folderCounts) = computeLocalFolderSongCounts(session.folders, desk.library)
            put("localSongCount", localCount)
            put("folderSongCounts", buildJsonObject {
                folderCounts.forEach { (folder, count) -> put(folder, count) }
            })
            put("version", runCatching { Updates.version }.getOrDefault("dev"))
            put("message", desk.message)
            put("messageId", desk.messageId)
            put("appearance", session.appearance.name)
            put("hoverColor", session.hoverColor.name)
            put("selectionColor", session.selectionColor.name)
            put("hoverColorHex", session.hoverColorHex)
            put("selectionColorHex", session.selectionColorHex)
            put("backgroundDim", session.backgroundDim)
            put("backgroundBlur", session.backgroundBlur)
            put("style", session.style.name)
            put("accentColorHex", session.accentColorHex)
            put("language", session.language.name)
            put("autoUpdateCheck", session.autoUpdateCheck)
            put("displayName", session.displayName)
            put("hiddenPages", buildJsonArray {
                session.hiddenPages.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
            })
            put("navOrder", buildJsonArray {
                session.navOrder.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
            })
            put("navOrderText", session.navOrder.joinToString(","))
            put("hiddenHome", buildJsonArray {
                session.hiddenHome.forEach { add(kotlinx.serialization.json.JsonPrimitive(it.name)) }
            })
            put("sidebarIconStyle", session.sidebarIconStyle.name)
            put("hiddenPagesText", session.hiddenPages.joinToString(","))
            put("hiddenHomeText", session.hiddenHome.joinToString(",") { it.name })
            put("themeFamily", session.themeFamily.name)
            put("backgroundMode", session.backgroundMode.name)
            put("backgroundUrl", session.backgroundUrl)
            put("backgroundFile", resolveBackground(session.backgroundFile))
            put("backgroundVideoUrl", session.backgroundVideoUrl)
            put("backgroundVideoFile", resolveBackground(session.backgroundVideoFile))
            put("coverRevision", coverRevision.get())
            put("coverPath", coverPath.get())
            put("track", trackElement)
            put("queue", queueElement)
            put("accounts", accountsElement)
        }.toString()
    }

    fun text(command: JsonObject, name: String): String? =
        command[name]?.jsonPrimitive?.let { runCatching { it.content }.getOrNull() }

    fun number(command: JsonObject, name: String): Int? = text(command, name)?.toIntOrNull()

    fun stringList(command: JsonObject, name: String): List<String>? =
        command[name]?.let { element ->
            runCatching { element.jsonArray.map { it.jsonPrimitive.content } }.getOrNull()
        }

    fun radioStationJson(station: RadioStation) = buildJsonObject {
        put("id", station.id)
        put("name", station.name)
        put("url", station.url)
        put("artworkUrl", station.artworkUrl)
        put("tags", station.tags)
        put("homepage", station.homepage)
        put("language", station.language)
        put("codec", station.codec)
        put("bitrate", station.bitrate)
    }

    fun radioShowJson(show: PodcastShow) = buildJsonObject {
        put("id", show.id)
        put("title", show.title)
        put("author", show.author)
        put("description", show.description)
        put("artworkUrl", show.artworkUrl)
        put("feedUrl", show.feedUrl)
        put("genre", show.genre)
        put("episodeCount", show.episodeCount)
        put("category", show.category)
    }

    fun radioEpisodeJson(episode: PodcastEpisode) = buildJsonObject {
        put("id", episode.id)
        put("showId", episode.showId)
        put("title", episode.title)
        put("description", episode.description)
        put("audioUrl", episode.audioUrl)
        put("artworkUrl", episode.artworkUrl)
        put("publishedAt", episode.publishedAt)
        put("durationMs", episode.durationMs)
    }

    fun radioMineJson(req: Int, error: String? = null, importedCount: Int? = null): String {
        val stations = desk.session.stations.map { track ->
            buildJsonObject {
                put("id", track.id)
                put("name", track.title)
                put("url", track.streamUrl)
                put("artworkUrl", track.artworkUrl)
                put("tags", track.artist)
                put("homepage", track.album)
                put("language", "")
                put("codec", "")
                put("bitrate", 0)
            }
        }
        return buildJsonObject {
            put("type", "radio")
            put("req", req)
            put("stations", buildJsonArray { stations.forEach(::add) })
            put("podcasts", buildJsonArray {
                desk.session.favoritePodcasts.forEach { add(radioShowJson(it)) }
            })
            put("episodes", buildJsonArray { })
            if (importedCount != null) put("importedCount", importedCount)
            if (!error.isNullOrBlank()) put("error", error)
        }.toString()
    }

    fun sendRadio(req: Int, stations: List<RadioStation>, shows: List<PodcastShow>,
                  episodes: List<PodcastEpisode> = emptyList(), favorites: List<PodcastShow>? = null) {
        val payload = buildJsonObject {
            put("type", "radio")
            put("req", req)
            put("stations", buildJsonArray { stations.forEach { add(radioStationJson(it)) } })
            put("podcasts", buildJsonArray { (favorites ?: shows).forEach { add(radioShowJson(it)) } })
            put("episodes", buildJsonArray { episodes.forEach { add(radioEpisodeJson(it)) } })
        }.toString()
        send(payload)
    }

    fun togetherJson(req: Int): String {
        val snap = together.snapshot
        val payload = buildJsonObject {
            put("type", "together")
            put("req", req)
            put("role", together.role.name)
            put("roomCode", together.roomCode)
            put("status", together.status)
            put("error", together.error)
            put("busy", together.busy)
            put("invite", together.invite?.uri() ?: "")
            put("members", buildJsonArray {
                together.members.forEach { member ->
                    add(buildJsonObject {
                        put("id", member.memberId)
                        put("name", member.device.name)
                        put("creator", member.creator)
                        put("status", member.status)
                        put("listening", member.listening)
                    })
                }
            })
            put("pending", buildJsonArray {
                together.pending.forEach { join ->
                    add(buildJsonObject {
                        put("id", join.requestId)
                        put("name", join.device.name)
                    })
                }
            })
            put("discovered", buildJsonArray {
                together.discovered.forEach { beacon ->
                    add(buildJsonObject {
                        put("roomId", beacon.roomId)
                        put("roomName", beacon.roomName)
                        put("creatorName", beacon.creatorName)
                        put("memberCount", beacon.memberCount)
                        put("maxMembers", beacon.maxMembers)
                        put("locked", beacon.locked)
                        put("host", beacon.host)
                        put("port", beacon.port)
                    })
                }
            })
            if (snap == null) {
                put("snapshot", JsonNull)
            } else {
                put("snapshot", buildJsonObject {
                    put("roomName", snap.roomName)
                    put("creatorName", snap.creatorName)
                    put("memberCount", snap.memberCount)
                    put("maxMembers", snap.maxMembers)
                    put("queueVisible", snap.settings.queueVisible)
                    put("settings", buildJsonObject {
                        put("roomName", snap.settings.roomName)
                        put("maxMembers", snap.settings.maxMembers)
                        put("discoverable", snap.settings.discoverable)
                        put("requireApproval", snap.settings.requireApproval)
                        put("queueVisible", snap.settings.queueVisible)
                        put("downloadAllowed", snap.settings.downloadAllowed)
                        put("memberInvite", snap.settings.memberInvite)
                        put("memberAddSongs", snap.settings.memberAddSongs)
                        put("memberControl", snap.settings.memberControl)
                        put("memberChangeSong", snap.settings.memberChangeSong)
                        put("memberPause", snap.settings.memberPause)
                        put("memberRepeat", snap.settings.memberRepeat)
                        put("memberShuffle", snap.settings.memberShuffle)
                        put("memberSequential", snap.settings.memberSequential)
                        put("allowNewMembers", snap.settings.allowNewMembers)
                    })
                    put("playback", buildJsonObject {
                        put("title", snap.playback.track?.title.orEmpty())
                        put("artist", snap.playback.track?.artist.orEmpty())
                        put("positionMs", snap.playback.positionMs)
                        put("durationMs", snap.playback.durationMs)
                        put("playing", snap.playback.playing)
                    })
                })
            }
        }
        return payload.toString()
    }

    fun settingsStateJson(req: Int, s: Session, error: String? = null): String = buildJsonObject {
        put("type", "settingsState")
        put("req", req)
        if (!error.isNullOrBlank()) put("error", error)
        put("autoNextOnError", s.autoNextOnError)
        put("bitrate", s.bitrate)
        put("format", s.format)
        put("playbackCache", s.playbackCache)
        put("cacheLimitMb", s.cacheLimitMb)
        put("cacheRetentionHours", s.cacheRetentionHours)
        put("scrobblePercent", s.scrobblePercent)
        put("statsSource", s.statsSource)
        put("mergeVersions", s.mergeVersions)
        put("versionPreference", s.versionPreference)
        put("lyricAlign", s.lyricAlign.name)
        put("autoScroll", s.autoScroll)
        put("lyricWaveAnimation", s.lyricWaveAnimation)
        put("onlineLyrics", s.onlineLyrics)
        put("onlineArtwork", s.onlineArtwork)
        put("playerLyricFontSize", s.playerLyricFontSize)
        put("playerLyricSpacing", s.playerLyricSpacing)
        put("playerLyricSung", s.playerLyricSung)
        put("playerLyricUnsung", s.playerLyricUnsung)
        put("playerLyricFollowCover", s.playerLyricFollowCover)
        put("overlayLyricFollowCover", s.overlayLyricFollowCover)
        put("playerLyricStyle", s.playerLyricStyle)
        put("sung", s.sung)
        put("unsung", s.unsung)
        put("overlay", s.overlay)
        put("overlayFontSize", s.overlayFontSize)
        put("overlayLyricsStyle", s.overlayLyricsStyle.name)
        put("overlayBackgroundOpacity", s.overlayBackgroundOpacity)
        put("overlayTextOpacity", s.overlayTextOpacity)
        put("overlayLocked", s.overlayLocked)
        put("overlayX", s.overlayX)
        put("downloadDir", s.downloadDir)
        put("downloadQuality", normalizeDownloadQuality(s.downloadQuality))
        put("askDownloadQuality", s.askDownloadQuality)
        put("cacheDirectory", s.cacheDirectory)
        put("effectiveCacheDir", desk.audioCache.directory().absolutePath)
        put("cacheUsedBytes", desk.audioCache.totalBytes())
        put("checkActiveSec", s.checkActiveSec)
        put("checkIdleSec", s.checkIdleSec)
        put("checkTraySec", s.checkTraySec)
        put("titleAlign", s.titleAlign.name)
        put("closeToTray", s.closeToTray)
        put("crossfadeEnabled", s.crossfadeEnabled)
        put("crossfadeSeconds", s.crossfadeSeconds)
        put("activeAudioEngine", "LIBMPV")
        put("mpv", buildJsonObject {
            put("outputMode", s.mpv.outputMode)
            put("device", s.mpv.device)
            put("sampleRate", s.mpv.sampleRate)
            put("audioFormat", s.mpv.audioFormat)
            put("buffer", s.mpv.buffer)
            put("gapless", s.mpv.gapless)
            put("eqEnabled", s.mpv.eqEnabled)
            put("eqPreset", AudioEqualizer.normalizePreset(s.mpv.eqPreset))
            put("eqBands", buildJsonArray {
                AudioEqualizer.normalizeBands(s.mpv.eqBands).forEach {
                    add(kotlinx.serialization.json.JsonPrimitive(it))
                }
            })
        })
        put("lyricSources", buildJsonArray {
            desk.session.effectiveLyricSources().forEach { source ->
                add(buildJsonObject {
                    put("id", source.id)
                    put("name", source.name)
                    put("url", source.url)
                    put("type", source.type.name)
                    put("enabled", source.enabled)
                    put("builtIn", source.builtIn)
                    put("apiKeyHeader", source.apiKeyHeader)
                    put("hasApiKey", source.hasApiKey)
                })
            }
        })
        put("coverSources", buildJsonArray {
            desk.session.coverSources.forEach { source ->
                add(buildJsonObject {
                    put("id", source.id)
                    put("name", source.name)
                    put("url", source.url)
                    put("type", source.type.name)
                    put("enabled", source.enabled)
                    put("secondaryUrl", source.secondaryUrl)
                    put("apiKeyHeader", source.apiKeyHeader)
                    put("hasApiKey", source.hasApiKey)
                })
            }
        })
        put("radioSources", buildJsonArray {
            desk.session.radioSources.forEach { source ->
                add(buildJsonObject {
                    put("id", source.id)
                    put("name", source.name)
                    put("url", source.url)
                    put("type", source.type.name)
                    put("enabled", source.enabled)
                    put("priority", source.priority)
                    put("stationCount", source.stationCount)
                })
            }
        })
        put("shortcuts", buildJsonObject { s.shortcuts.forEach { (k, v) -> put(k, v) } })
        put("defaultShortcuts", buildJsonObject { ShortcutAction.entries.forEach { a -> put(a.id, defaultKeys.getValue(a)) } })
        put("globalCoverBackground", s.globalCoverBackground)
        put("overlayY", s.overlayY)
    }.toString()


    fun handle(command: JsonObject) {
        val cmd = text(command, "cmd")
        if (handleLibraryCommand(cmd, command)) { lastState = ""; return }
        if (handleLyricsCommand(cmd, command)) { lastState = ""; return }
        if (handleSettingsCommand(cmd, command)) { lastState = ""; return }
        if (handlePluginsCommand(cmd, command)) { lastState = ""; return }
        when (cmd) {
            "toggle" -> {
                if (togetherRemote.inRoom) togetherScope.launch(Dispatchers.IO) { togetherRemote.controlPlayback("toggle") } else desk.toggle()
                lastState = ""; lastStateAt = 0L
            }
            "pause" -> {
                if (togetherRemote.inRoom) {
                    if (desk.playing) togetherScope.launch(Dispatchers.IO) { togetherRemote.controlPlayback("pause") }
                } else {
                    desk.pause()
                }
                lastState = ""; lastStateAt = 0L
            }
            "stopAfterCurrent" -> {
                val enabled = command["value"]?.jsonPrimitive?.booleanOrNull ?: false
                desk.setStopAfterCurrent(enabled)
                lastState = ""; lastStateAt = 0L
            }
            "next" -> {
                cancelPendingPluginPlay()
                if (togetherRemote.inRoom) togetherScope.launch(Dispatchers.IO) { togetherRemote.controlPlayback("next") } else desk.advance(false)
                lastState = ""; lastStateAt = 0L
            }
            "previous" -> {
                cancelPendingPluginPlay()
                if (togetherRemote.inRoom) togetherScope.launch(Dispatchers.IO) { togetherRemote.controlPlayback("prev") } else desk.previous()
                lastState = ""; lastStateAt = 0L
            }
            "playIndex", "queuePlay" -> {
                val reqIndex = number(command, "index")
                val reqKey = text(command, "trackKey")?.takeIf { it.isNotBlank() }
                    ?: text(command, "key")?.takeIf { it.isNotBlank() }
                val resolved = desk.resolveQueueIndex(reqIndex, reqKey)
                if (resolved != null) {
                    cancelPendingPluginPlay()
                    desk.start(resolved)
                    if (reqKey != null && desk.track?.key != reqKey) {
                        DiagLogger.warn("PlaybackQueue", "$cmd mismatch: requested=$reqKey actual=${desk.track?.key} index=$resolved")
                    }
                    lastState = ""; lastStateAt = 0L
                }
            }
            "seek" -> {
                number(command, "position")?.let { pos ->
                    val target = pos.toLong().coerceAtLeast(0L)
                    if (togetherRemote.inRoom) togetherScope.launch(Dispatchers.IO) { togetherRemote.controlPlayback("seek", positionMs = target) }
                    else desk.seek(target, text(command, "trackKey"))
                }
                lastState = ""; lastStateAt = 0L
            }
            "switchVersion" -> {
                val targetKey = text(command, "key").orEmpty()
                val target = findTrack(targetKey)
                if (target != null && desk.switchVersion(target)) {
                    libraryRevision.incrementAndGet()
                    stateDirty.set(true)
                }
                lastState = ""; lastStateAt = 0L
            }
            "volume" -> number(command, "value")?.let { desk.volume(it.coerceIn(0, 100)) }
            "shuffle" -> desk.setShuffle(text(command, "value")?.toBoolean() ?: false)
            "loop" -> text(command, "value")?.let { value ->
                runCatching { Loop.valueOf(value) }.getOrNull()?.let { loop -> desk.updateSession { it.copy(loop = loop) } }
            }
            "queueMove" -> {
                val reqFrom = number(command, "from")
                val reqKey = text(command, "trackKey")?.takeIf { it.isNotBlank() }
                val from = desk.resolveQueueIndex(reqFrom, reqKey) ?: return
                val to = number(command, "to") ?: return
                desk.move(from, to)
            }
            "queueRemove" -> {
                val reqIndex = number(command, "index")
                val reqKey = text(command, "trackKey")?.takeIf { it.isNotBlank() }
                val resolved = desk.resolveQueueIndex(reqIndex, reqKey) ?: return
                desk.remove(resolved)
            }
            "queueClear" -> {
                cancelPendingPluginPlay()
                desk.clearQueue()
            }
            "playNext" -> {
                val reqKey = text(command, "trackKey")?.takeIf { it.isNotBlank() } ?: text(command, "key").orEmpty()
                val track = findTrack(reqKey)
                if (track != null) desk.playNext(track)
                else DiagLogger.warn("PlaybackQueue", "playNext track not found for key=$reqKey")
            }
            "radio" -> {
                val req = number(command, "req") ?: 0
                when (text(command, "action").orEmpty()) {
                    "discover" -> {
                        val category = runCatching {
                            RadioCategory.valueOf((text(command, "category") ?: "SLEEP").uppercase())
                        }.getOrDefault(RadioCategory.SLEEP)
                        val query = text(command, "query").orEmpty()
                        val limit = (number(command, "limit") ?: 40).coerceIn(1, 80)
                        val configuredSources = desk.session.radioSources
                        ioScope.launch(Dispatchers.IO) {
                            val stations = try {
                                DiscoverApi.stations(category, query, 0, limit, sources = configuredSources)
                            } catch (ce: kotlinx.coroutines.CancellationException) {
                                throw ce
                            } catch (e: Exception) {
                                DiagLogger.warn("Radio.discover", "Discover stations failed: ${e.javaClass.simpleName}: ${e.message}")
                                emptyList()
                            }
                            val shows = try {
                                DiscoverApi.podcasts(category, query, limit)
                            } catch (ce: kotlinx.coroutines.CancellationException) {
                                throw ce
                            } catch (e: Exception) {
                                DiagLogger.warn("Radio.discover", "Discover podcasts failed: ${e.javaClass.simpleName}: ${e.message}")
                                emptyList()
                            }
                            sendRadio(req, stations, shows)
                        }
                    }
                    "sources" -> send(settingsStateJson(req, desk.session))
                    "addSource" -> {
                        val rawUrl = text(command, "url").orEmpty().trim()
                        val name = text(command, "name").orEmpty().trim()
                        val type = runCatching {
                            RadioSourceType.valueOf((text(command, "type") ?: "RADIO_BROWSER_API").uppercase())
                        }.getOrDefault(RadioSourceType.RADIO_BROWSER_API)
                        var errMsg: String? = null
                        if (rawUrl.isBlank()) {
                            errMsg = tr("请输入电台源 HTTPS 地址", "Please enter an HTTPS radio source URL")
                        } else {
                            try {
                                val cleanUrl = HttpClients.validatePublicHttpsUrl(rawUrl, resolveDns = false).toString()
                                val src = RadioSource(
                                    id = text(command, "id")?.takeIf { it.isNotBlank() }
                                        ?: ("radio-src-" + java.util.UUID.randomUUID().toString().take(8)),
                                    name = name.ifBlank { cleanUrl },
                                    url = cleanUrl,
                                    type = type,
                                    enabled = true,
                                    priority = desk.session.radioSources.size,
                                )
                                desk.updateSession { s ->
                                    s.copy(radioSources = s.radioSources.filterNot { it.id == src.id } + src)
                                }
                            } catch (e: Exception) {
                                DiagLogger.warn("Radio.addSource", "Rejected radio source URL: ${e.javaClass.simpleName}: ${DiagLogger.redact(e.message.orEmpty())}")
                                errMsg = localizedRadioUrlError(e)
                            }
                        }
                        send(settingsStateJson(req, desk.session, error = errMsg))
                    }
                    "removeSource" -> {
                        val id = text(command, "id").orEmpty()
                        desk.updateSession { s -> s.copy(radioSources = s.radioSources.filterNot { it.id == id }) }
                        send(settingsStateJson(req, desk.session))
                    }
                    "toggleSource" -> {
                        val id = text(command, "id").orEmpty()
                        val enabled = command["enabled"]?.jsonPrimitive?.booleanOrNull ?: true
                        desk.updateSession { s ->
                            s.copy(radioSources = s.radioSources.map { if (it.id == id) it.copy(enabled = enabled) else it })
                        }
                        send(settingsStateJson(req, desk.session))
                    }
                    "testSource" -> {
                        val rawUrl = text(command, "url").orEmpty().trim()
                        val name = text(command, "name").orEmpty().trim()
                        val type = runCatching {
                            RadioSourceType.valueOf((text(command, "type") ?: "RADIO_BROWSER_API").uppercase())
                        }.getOrDefault(RadioSourceType.RADIO_BROWSER_API)
                        ioScope.launch(Dispatchers.IO) {
                            val (ok, msg) = if (rawUrl.isBlank()) {
                                false to tr("请输入电台源 HTTPS 地址", "Please enter an HTTPS radio source URL")
                            } else {
                                try {
                                    HttpClients.validatePublicHttpsUrl(rawUrl, resolveDns = false)
                                    val src = RadioSource(id = "test", name = name, url = rawUrl, type = type, enabled = true)
                                    DiscoverApi.testRadioSource(src)
                                } catch (ce: kotlinx.coroutines.CancellationException) {
                                    throw ce
                                } catch (e: Exception) {
                                    false to localizedRadioUrlError(e)
                                }
                            }
                            send(buildJsonObject {
                                put("type", "done")
                                put("req", req)
                                put("ok", ok)
                                put("message", msg)
                            }.toString())
                        }
                    }
                    "importFile" -> {
                        val path = text(command, "path").orEmpty().trim()
                        ioScope.launch(Dispatchers.IO) {
                            var errMsg: String? = null
                            var addedCount = 0
                            try {
                                val file = File(path)
                                if (path.isBlank() || !file.isFile) {
                                    errMsg = tr("所选导入文件不存在或无法读取", "Selected import file does not exist or cannot be read")
                                } else {
                                    val imported = DiscoverApi.importLocalFile(file)
                                    if (imported.isEmpty()) {
                                        errMsg = tr("未在文件中解析到有效的公网 HTTPS 电台地址", "No valid public HTTPS radio stream URLs were found in the file")
                                    } else {
                                        val tracks = imported.map { it.toTrack() }
                                        val existingUrls = desk.session.stations.mapTo(HashSet()) { it.streamUrl.lowercase() }
                                        val added = tracks.filter { existingUrls.add(it.streamUrl.lowercase()) }
                                        addedCount = added.size
                                        if (added.isNotEmpty()) {
                                            desk.updateSession { s -> s.copy(stations = s.stations + added) }
                                        }
                                    }
                                }
                            } catch (ce: kotlinx.coroutines.CancellationException) {
                                throw ce
                            } catch (e: Exception) {
                                DiagLogger.warn("Radio.importFile", "Import failed: ${e.javaClass.simpleName}: ${DiagLogger.redact(e.message.orEmpty())}")
                                errMsg = localizedRadioUrlError(e)
                            }
                            send(radioMineJson(req, error = errMsg, importedCount = addedCount))
                        }
                    }
                    "mine" -> send(radioMineJson(req))
                    "addStation" -> {
                        val rawUrl = text(command, "url").orEmpty().trim()
                        val name = text(command, "name").orEmpty().trim()
                        var errMsg: String? = null
                        if (rawUrl.isBlank() || name.isBlank()) {
                            errMsg = tr("请填写电台名称与公网 HTTPS 直播流地址", "Please enter both station name and public HTTPS stream URL")
                        } else {
                            try {
                                val safeUrl = HttpClients.validateRadioStreamUrl(rawUrl, allowPrivateLan = false).toString()
                                val safeArt = RadioUrlSanitizer.sanitizeArtworkUrl(text(command, "artworkUrl").orEmpty())
                                val station = RadioStation(
                                    id = safeUrl, name = name, url = safeUrl,
                                    artworkUrl = safeArt,
                                    tags = text(command, "tags").orEmpty(),
                                    codec = RadioUrlSanitizer.inferCodecFromUrl(safeUrl),
                                )
                                val track = station.toTrack()
                                val current = desk.session
                                desk.update(current.copy(stations =
                                    (current.stations.filterNot { it.streamUrl == safeUrl } + track)))
                            } catch (e: Exception) {
                                DiagLogger.warn("Radio.addStation", "Rejected station URL: ${e.javaClass.simpleName}: ${DiagLogger.redact(e.message.orEmpty())}")
                                errMsg = localizedRadioUrlError(e)
                            }
                        }
                        send(radioMineJson(req, error = errMsg))
                    }
                    "editStation" -> {
                        val oldId = text(command, "id").orEmpty()
                        val oldUrl = text(command, "oldUrl").orEmpty()
                        val rawUrl = text(command, "url").orEmpty().trim()
                        val name = text(command, "name").orEmpty().trim()
                        var errMsg: String? = null
                        if (rawUrl.isBlank() || name.isBlank()) {
                            errMsg = tr("请填写电台名称与公网 HTTPS 直播流地址", "Please enter both station name and public HTTPS stream URL")
                        } else {
                            try {
                                val safeUrl = HttpClients.validateRadioStreamUrl(rawUrl, allowPrivateLan = false).toString()
                                val safeArt = RadioUrlSanitizer.sanitizeArtworkUrl(text(command, "artworkUrl").orEmpty())
                                val station = RadioStation(
                                    id = safeUrl, name = name, url = safeUrl,
                                    artworkUrl = safeArt,
                                    tags = text(command, "tags").orEmpty(),
                                    codec = RadioUrlSanitizer.inferCodecFromUrl(safeUrl),
                                )
                                val current = desk.session
                                desk.update(current.copy(stations =
                                    (current.stations.filterNot {
                                        (oldId.isNotEmpty() && it.id == oldId) || (oldUrl.isNotEmpty() && it.streamUrl == oldUrl)
                                    } + station.toTrack())))
                            } catch (e: Exception) {
                                DiagLogger.warn("Radio.editStation", "Rejected station URL: ${e.javaClass.simpleName}: ${DiagLogger.redact(e.message.orEmpty())}")
                                errMsg = localizedRadioUrlError(e)
                            }
                        }
                        send(radioMineJson(req, error = errMsg))
                    }
                    "removeStation" -> {
                        val url = text(command, "url").orEmpty()
                        val id = text(command, "id").orEmpty()
                        val current = desk.session
                        desk.update(current.copy(stations = current.stations.filterNot {
                            (url.isNotEmpty() && it.streamUrl == url) || (id.isNotEmpty() && it.id == id)
                        }))
                        send(radioMineJson(req))
                    }
                    "episodes" -> {
                        val show = PodcastShow(
                            id = text(command, "id").orEmpty(),
                            title = text(command, "title").orEmpty(),
                            author = text(command, "author").orEmpty(),
                            description = text(command, "description").orEmpty(),
                            artworkUrl = text(command, "artworkUrl").orEmpty(),
                            feedUrl = text(command, "feedUrl").orEmpty(),
                            genre = text(command, "genre").orEmpty(),
                            episodeCount = number(command, "episodeCount") ?: 0,
                            category = text(command, "category").orEmpty(),
                        )
                        ioScope.launch(Dispatchers.IO) {
                            val episodes = try {
                                DiscoverApi.episodes(show, 50)
                            } catch (ce: kotlinx.coroutines.CancellationException) {
                                throw ce
                            } catch (e: Exception) {
                                DiagLogger.warn("Radio.episodes", "Load episodes failed: ${e.javaClass.simpleName}: ${e.message}")
                                emptyList()
                            }
                            sendRadio(req, emptyList(), emptyList(), episodes)
                        }
                    }
                    "favoriteShow" -> {
                        val show = PodcastShow(
                            id = text(command, "id").orEmpty(),
                            title = text(command, "title").orEmpty(),
                            author = text(command, "author").orEmpty(),
                            description = text(command, "description").orEmpty(),
                            artworkUrl = text(command, "artworkUrl").orEmpty(),
                            feedUrl = text(command, "feedUrl").orEmpty(),
                            genre = text(command, "genre").orEmpty(),
                            episodeCount = number(command, "episodeCount") ?: 0,
                            category = text(command, "category").orEmpty(),
                        )
                        val current = desk.session
                        val exists = current.favoritePodcasts.any {
                            it.id == show.id || (show.feedUrl.isNotEmpty() && it.feedUrl == show.feedUrl)
                        }
                        desk.update(current.copy(favoritePodcasts = if (exists) {
                            current.favoritePodcasts.filterNot {
                                it.id == show.id || (show.feedUrl.isNotEmpty() && it.feedUrl == show.feedUrl)
                            }
                        } else current.favoritePodcasts + show))
                        send(radioMineJson(req))
                    }
                    "play" -> {
                        val url = text(command, "url").orEmpty()
                        if (url.isNotBlank()) {
                            val track = Track(
                                id = text(command, "id")?.takeIf { it.isNotBlank() } ?: url,
                                title = text(command, "title").orEmpty(),
                                artist = text(command, "artist").orEmpty(),
                                album = text(command, "album").orEmpty(),
                                source = text(command, "source")?.takeIf { it.isNotBlank() } ?: "radio",
                                streamUrl = url,
                                artworkUrl = text(command, "artworkUrl").orEmpty(),
                            )
                            cancelPendingPluginPlay()
                            desk.playTracks(listOf(track), 0)
                        }
                    }
                }
            }
            "presence" -> {
                val value = text(command, "value")?.uppercase().orEmpty()
                runCatching { Desk.Presence.valueOf(value) }.getOrNull()?.let { desk.presence = it }
            }
            "together" -> {
                val req = number(command, "req") ?: 0
                val action = text(command, "action").orEmpty()
                when (action) {
                    "state" -> send(togetherRemote.stateJson(req))
                    "discover" -> {
                        val active = command["active"]?.jsonPrimitive?.booleanOrNull ?: true
                        togetherRemote.setDiscoveryActive(active)
                        send(togetherRemote.stateJson(req))
                    }
                    "setServer" -> {
                        runCatching { togetherRemote.setServerUrl(text(command, "serverUrl").orEmpty()) }
                        send(togetherRemote.stateJson(req))
                    }
                    "testServer" -> {
                        val url = text(command, "serverUrl").orEmpty()
                        togetherScope.launch(Dispatchers.IO) {
                            val res = togetherRemote.testServer(url)
                            send(buildJsonObject {
                                put("type", "togetherTest")
                                put("req", req)
                                res.forEach { (k, v) -> put(k, v) }
                            }.toString())
                        }
                    }
                    "create" -> {
                        val roomName = text(command, "roomName").orEmpty()
                        val nickname = text(command, "nickname").orEmpty()
                        val maxMembers = number(command, "maxMembers") ?: 8
                        val ttlMode = text(command, "ttlMode").orEmpty().ifBlank { "dissolve" }
                        val preset = text(command, "preset").orEmpty().ifBlank { "radio" }
                        val mode = text(command, "mode").orEmpty().ifBlank { "lan" }
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.createRoom(roomName, nickname, maxMembers, ttlMode, preset, mode)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "join" -> {
                        val invite = text(command, "invite").orEmpty()
                        val nickname = text(command, "nickname").orEmpty()
                        val mode = text(command, "mode").orEmpty()
                        val lanAddress = text(command, "lanAddress").orEmpty()
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.joinRoom(invite, nickname, mode, lanAddress)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "leave" -> {
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.leaveRoom()
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "dissolve" -> {
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.dissolveRoom()
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "resetInvite" -> {
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.resetInvite()
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "setPermissions" -> {
                        val preset = text(command, "preset")
                        val memberPerms = command["member"]?.takeIf { it is JsonObject }?.jsonObject
                        val guestPerms = command["guest"]?.takeIf { it is JsonObject }?.jsonObject
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.updatePermissions(preset, memberPerms, guestPerms)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "kick" -> {
                        val targetId = text(command, "memberId").orEmpty()
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.kickMember(targetId)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "transferHost" -> {
                        val targetId = text(command, "memberId").orEmpty()
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.transferHost(targetId)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "control" -> {
                        val kind = text(command, "kind").orEmpty()
                        val pos = text(command, "position")?.toLongOrNull()
                        val idx = number(command, "index")
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.controlPlayback(kind, positionMs = pos, index = idx)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "addTrack" -> {
                        val key = text(command, "trackKey").orEmpty()
                        val playNow = command["playNow"]?.jsonPrimitive?.booleanOrNull ?: false
                        val track = findTrack(key)
                        togetherScope.launch(Dispatchers.IO) {
                            if (track != null) togetherRemote.addTrack(track, playNow)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "removeTrack" -> {
                        val idx = number(command, "index") ?: -1
                        togetherScope.launch(Dispatchers.IO) {
                            if (idx >= 0) togetherRemote.removeTrack(idx)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "switchRadio" -> {
                        val sourceType = text(command, "sourceType").orEmpty()
                        val title = text(command, "title").orEmpty()
                        val subsonicId = text(command, "subsonicId").orEmpty()
                        val coverArtId = text(command, "coverArtId").orEmpty()
                        val publicStreamUrl = text(command, "publicStreamUrl").orEmpty()
                        togetherScope.launch(Dispatchers.IO) {
                            togetherRemote.switchRadio(sourceType, title, subsonicId, coverArtId, publicStreamUrl)
                            send(togetherRemote.stateJson(req))
                        }
                    }
                    "reaction" -> {
                        val msg = text(command, "text").orEmpty()
                        togetherRemote.sendReaction(msg)
                        send(togetherRemote.stateJson(req))
                    }
                    "searchTracks" -> {
                        val q = text(command, "query").orEmpty()
                        val items = togetherRemote.searchOwnTracks(q)
                        send(buildJsonObject {
                            put("type", "togetherTracks")
                            put("req", req)
                            put("items", items)
                        }.toString())
                    }
                    "serverRadios" -> {
                        togetherScope.launch(Dispatchers.IO) {
                            val items = togetherRemote.fetchServerRadios()
                            send(buildJsonObject {
                                put("type", "togetherRadios")
                                put("req", req)
                                put("items", items)
                            }.toString())
                        }
                    }
                    "clientRadios" -> {
                        val items = togetherRemote.fetchClientRadios()
                        send(buildJsonObject {
                            put("type", "togetherRadios")
                            put("req", req)
                            put("items", items)
                        }.toString())
                    }
                    else -> send(togetherRemote.stateJson(req))
                }
            }
            "shutdown", "__shutdown" -> {
                shutdownAll()
                kotlin.system.exitProcess(0)
            }
        }
        lastState = ""
    }
}

internal fun backendMain() {
    val parent = System.getenv("LOCALAPPDATA") ?: File(System.getProperty("user.home"), ".local/share").path
    val dataDir = File(parent, "AuroraMusicWindows").apply { mkdirs() }
    // Reserve FD 1 exclusively for JSON-Lines IPC and redirect System.out to stderr so
    // third-party libraries (e.g. jaudiotagger) or stray println calls cannot corrupt IPC frames.
    val ipcOut = PrintStream(FileOutputStream(FileDescriptor.out), true, StandardCharsets.UTF_8)
    val errOut = PrintStream(FileOutputStream(FileDescriptor.err), true, StandardCharsets.UTF_8)
    System.setErr(errOut)
    System.setOut(errOut)

    val desk = Desk(SessionFile(File(dataDir, "session.json").toPath()))
    L.language = desk.session.language
    desk.warmUp()
    desk.connectAccounts()
    desk.startMonitor()
    val lyricsScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    val lyricJobs = ConcurrentHashMap<Triple<String, Boolean, List<LyricSource>>, kotlinx.coroutines.Deferred<LyricResult>>()
    val togetherScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    val together = TogetherController(desk, togetherScope)
    val togetherRemote = TogetherRemoteClient(desk, togetherScope)
    val pluginScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    val plugins = PluginManager(File(dataDir, "plugins"))
    desk.pluginStreamResolver = { track, forceRefresh ->
        val cached = plugins.findCachedTrack(track.key)
            ?: aurora.features.plugins.PluginTrack(
                id = track.id,
                pluginId = track.source.removePrefix("plugin:"),
                pluginName = track.pluginName,
                title = track.title,
                artist = track.artist,
                album = track.album,
                artworkUrl = track.artworkUrl,
                durationMs = track.durationMs,
            )
        plugins.resolvePlayableUrlCached(cached, forceRefresh = forceRefresh)?.first
    }
    val restored = runCatching { desk.file.restoredServer(desk.session.server, desk.session.user) }.getOrNull()
    if (desk.server == null && desk.session.server.isNotBlank()) desk.server = restored

    val commands = LinkedBlockingQueue<JsonObject>(512)

    Thread({
        runCatching {
            BufferedReader(InputStreamReader(System.`in`, StandardCharsets.UTF_8)).use { input ->
                readCommands(input) { commands.put(it) }
            }
        }.onFailure { DiagLogger.warn("IPC", "Input closed: ${it.javaClass.simpleName}") }
        commands.put(buildJsonObject { put("cmd", "__shutdown") })
    }, "aurora-backend-stdin").apply { isDaemon = true; start() }

    val coverDir = File(dataDir, "winui-covers").apply { mkdirs() }
    pruneCoverDir(coverDir)

    val ctx = BackendContext(dataDir, desk, lyricsScope, lyricJobs, togetherScope, together, togetherRemote, pluginScope, plugins, ipcOut, coverDir)

    Thread.setDefaultUncaughtExceptionHandler { thread, throwable ->
        DiagLogger.fatal("Uncaught", "Uncaught exception on thread ${thread.name}", throwable)
    }

    Thread({
        while (true) {
            try {
                val waitMs = when {
                    desk.playing || desk.hasPendingRetry -> 50L
                    desk.isLoaded -> 200L
                    else -> 500L
                }
                var handledCommand = false
                var nextCmd = commands.poll(waitMs, java.util.concurrent.TimeUnit.MILLISECONDS)
                while (nextCmd != null) {
                    handledCommand = true
                    val command = nextCmd
                    runCatching { ctx.handle(command) }.onFailure { failure ->
                        DiagLogger.error("BackendCmd", "Command '${ctx.text(command, "cmd").orEmpty()}' failed", failure)
                        ctx.number(command, "req")?.let { id ->
                            ctx.send(buildJsonObject {
                                put("type", "commandError")
                                put("req", id)
                                put("error", failure.javaClass.simpleName)
                            }.toString())
                        }
                    }
                    nextCmd = commands.poll()
                }
                val now = System.currentTimeMillis()
                val tickInterval = if (desk.playing || desk.hasPendingRetry) 100L else 500L
                if ((desk.isLoaded || desk.hasPendingRetry) && now - ctx.lastTick >= tickInterval) {
                    runCatching { desk.tick() }.onFailure { DiagLogger.error("Playback", "desk.tick failed", it) }
                    ctx.lastTick = now
                }
                if (now - ctx.lastSave >= 5000) {
                    runCatching { desk.save() }.onFailure { DiagLogger.warn("Storage", "desk.save failed", it) }
                    ctx.lastSave = now
                }
                val track = desk.track
                if (track?.key != ctx.lastTrackKey) {
                    val isVersionSwitch = track != null && track.key == desk.switchingVersionTargetKey
                    ctx.lastTrackKey = track?.key
                    ctx.lastCoverAttempt = now
                    ctx.coverAttempts = 0
                    runCatching { ctx.requestCover(track, preserveCurrentCover = isVersionSwitch) }.onFailure { DiagLogger.warn("Cover", "requestCover failed", it) }
                } else if (track != null && ctx.coverPath.get().isEmpty() && ctx.coverAttempts < 2 && now - ctx.lastCoverAttempt >= 5000) {
                    ctx.lastCoverAttempt = now
                    ctx.coverAttempts++
                    runCatching { ctx.requestCover(track, force = true) }.onFailure { DiagLogger.warn("Cover", "retry requestCover failed", it) }
                }
                if (desk.messageId != ctx.lastMessageId) {
                    ctx.lastMessageId = desk.messageId
                    ctx.lastState = ""
                    ctx.lastStateKey = ""
                }
                if (ctx.stateDirty.getAndSet(false)) {
                    ctx.lastState = ""
                    ctx.lastStateAt = 0L
                    ctx.lastStateKey = ""
                }
                val stateInterval = if (desk.playing) 100L else 250L
                if (handledCommand || now - ctx.lastStateAt >= stateInterval) {
                    ctx.lastStateAt = now
                    val quickKey = "${desk.playing}|${desk.position}|${desk.length}|${desk.isLoaded}|${desk.seekable}|" +
                        "${track?.key}|${System.identityHashCode(desk.session)}|${desk.remoteRevision.get()}|" +
                        "${ctx.libraryRevision.get()}|${desk.historyRevision.get()}|${ctx.coverRevision.get()}|${ctx.coverPath.get()}|" +
                        "${desk.messageId}|${desk.personalMuted}|${desk.connectedKeys().size}|${desk.message}"
                    if (handledCommand || ctx.lastState.isEmpty() || quickKey != ctx.lastStateKey) {
                        ctx.lastStateKey = quickKey
                        val state = ctx.stateJson()
                        if (state != ctx.lastState) {
                            ctx.lastState = state
                            ctx.send(state)
                        }
                    }
                }
                if (ctx.scopeCoverCache.size > 1024) ctx.scopeCoverCache.clear()
            } catch (t: Throwable) {
                DiagLogger.error("BackendLoop", "Recovered from unexpected engine loop exception", t)
            }
        }
    }, "aurora-backend-engine").apply { isDaemon = false; start() }

    Runtime.getRuntime().addShutdownHook(Thread({
        ctx.shutdownAll()
    }, "aurora-shutdown-hook"))
}

internal fun localizedRadioUrlError(t: Throwable): String {
    val raw = DiagLogger.redact(t.message.orEmpty()).trim()
    return when {
        raw.contains("HTTPS", ignoreCase = true) || raw.contains("scheme", ignoreCase = true) || raw.contains("http", ignoreCase = true) ->
            tr("仅支持公网 HTTPS 地址（请使用 https:// 开头）", "Only public HTTPS URLs are supported (must start with https://)")
        raw.contains("private", ignoreCase = true) || raw.contains("loopback", ignoreCase = true) ||
            raw.contains("local", ignoreCase = true) || raw.contains("non-public", ignoreCase = true) ||
            raw.contains("LAN", ignoreCase = true) ->
            tr("禁止使用内网、回环或本地保留地址，请填写公网 HTTPS 地址", "Private, loopback, or reserved local addresses are not allowed; please enter a public HTTPS URL")
        raw.contains("credentials", ignoreCase = true) || raw.contains("userinfo", ignoreCase = true) ->
            tr("地址中禁止包含用户名或密码", "URLs must not contain embedded credentials")
        raw.contains("port", ignoreCase = true) ->
            tr("端口无效，请检查地址格式", "Invalid port in URL")
        raw.isNotEmpty() && raw.any { it.code > 127 } -> raw
        else -> tr("无效的公网 HTTPS 地址，请检查输入格式", "Invalid public HTTPS URL; please check the format")
    }
}

/** Bounded on-disk cover cache; stale/partial files are regenerated on demand. */
internal fun pruneCoverDir(dir: File) {
    val files = dir.listFiles()?.filter { it.isFile } ?: return
    val cutoff = System.currentTimeMillis() - 30L * 24 * 60 * 60 * 1000
    files.filter { it.name.endsWith(".tmp") || it.lastModified() < cutoff }
        .forEach { runCatching { it.delete() } }
    val remaining = dir.listFiles()?.filter { it.isFile }?.sortedBy { it.lastModified() } ?: return
    var total = remaining.sumOf { it.length() }
    var count = remaining.size
    for (file in remaining) {
        if (count <= 600 && total <= 128L * 1024 * 1024) break
        total -= file.length()
        count--
        runCatching { file.delete() }
    }
}

/** Reads a small cover for the track: remote artwork, local tags/sidecar, server API, or online artwork fallback. */
internal suspend fun loadCoverBytes(desk: Desk, track: Track, px: Int): ByteArray? {
    val safeSource = DiagLogger.redactSource(track.source)
    val safeId = if (track.source.isEmpty()) File(track.id).name else track.coverId.ifBlank { track.id }
    val effectiveDurationMs = when {
        track.durationMs > 0 -> track.durationMs
        desk.track?.key == track.key && desk.length > 0 -> desk.length
        else -> 0L
    }
    if (track.artworkUrl.isNotBlank()) {
        val remote = try {
            RemoteArtwork.loadBytes(track.artworkUrl)
        } catch (t: Throwable) {
            DiagLogger.warnThrottled(
                "Cover.loadCoverBytes",
                "remote|$safeSource|$safeId|${t.javaClass.simpleName}",
                "Remote artwork failed source=$safeSource id=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
            )
            null
        }
        if (remote != null && remote.isNotEmpty()) return remote
    }
    if (track.source.isEmpty()) {
        val local = try {
            localArt(track)
        } catch (t: Throwable) {
            DiagLogger.warnThrottled(
                "Cover.loadCoverBytes",
                "local|$safeId|${t.javaClass.simpleName}",
                "Local art read failed id=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
            )
            null
        }
        if (local != null && local.isNotEmpty()) return local
        if (desk.session.onlineArtwork && desk.session.coverSources.any { it.enabled }) {
            return try {
                OnlineArtwork.find(
                    song = track,
                    duration = effectiveDurationMs,
                    cache = desk.showSignal.parentFile.toPath().resolve("online-artwork"),
                    sources = desk.session.coverSources,
                    apiKeyProvider = { id -> desk.file.restoredExternalApiKey("cover", id) },
                )
            } catch (t: Throwable) {
                DiagLogger.warnThrottled(
                    "Cover.onlineArtwork",
                    "online|local|$safeId|${t.javaClass.simpleName}",
                    "OnlineArtwork fallback failed source=local id=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
                )
                null
            }
        }
        return null
    }
    val serverBytes = try {
        desk.apiFor(track)?.cover(track, px)
    } catch (t: Throwable) {
        DiagLogger.warnThrottled(
            "Cover.loadCoverBytes",
            "server|$safeSource|$safeId|${t.javaClass.simpleName}",
            "Server cover fetch failed source=$safeSource id=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
        )
        null
    }
    if (serverBytes != null && serverBytes.isNotEmpty()) return serverBytes
    if (track.isRadioTrack) return null
    if (desk.session.onlineArtwork && desk.session.coverSources.any { it.enabled }) {
        return try {
            OnlineArtwork.find(
                song = track,
                duration = effectiveDurationMs,
                cache = desk.showSignal.parentFile.toPath().resolve("online-artwork"),
                sources = desk.session.coverSources,
                apiKeyProvider = { id -> desk.file.restoredExternalApiKey("cover", id) },
            )
        } catch (t: Throwable) {
            DiagLogger.warnThrottled(
                "Cover.onlineArtwork",
                "online|$safeSource|$safeId|${t.javaClass.simpleName}",
                "OnlineArtwork fallback failed source=$safeSource id=$safeId: ${t.javaClass.simpleName}: ${t.message.orEmpty()}",
            )
            null
        }
    }
    return null
}


internal fun readCommands(input: java.io.Reader, maxChars: Int = 4 * 1024 * 1024, accept: (JsonObject) -> Unit) {
    val frame = StringBuilder()
    val chunk = CharArray(8192)
    var oversized = false
    fun finish() {
        if (oversized) DiagLogger.warn("IPC", "Discarded oversized command")
        else if (frame.isNotBlank()) {
            val command = runCatching { Json.parseToJsonElement(frame.toString()).jsonObject }.getOrNull()
            if (command == null) DiagLogger.warn("IPC", "Invalid JSON command") else accept(command)
        }
        oversized = false
        frame.clear()
    }
    while (true) {
        val count = input.read(chunk)
        if (count < 0) break
        for (index in 0 until count) {
            val ch = chunk[index]
            if (ch == '\n') finish()
            else if (frame.length >= maxChars) oversized = true
            else frame.append(ch)
        }
    }
    finish()
}
