package aurora.features.playback

import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull
import java.awt.image.BufferedImage
import java.io.File
import java.nio.file.Files
import java.nio.file.Path
import java.util.concurrent.locks.ReentrantReadWriteLock
import kotlin.concurrent.withLock
import aurora.core.app.*
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*
import aurora.features.settings.*

/** Application state shared by every screen; persists through [SessionFile]. */
internal class Desk(val file: SessionFile) {
    val showSignal: File get() = file.showSignal.toFile()
    private val engine = kotlinx.coroutines.CoroutineScope(kotlinx.coroutines.SupervisorJob() + kotlinx.coroutines.Dispatchers.IO)
    /** Image loaded from the user's wallpaper URL; takes precedence over album art. */
    var wallpaper: BufferedImage? = null
    var message = ""
    var messageId: Int = 0
        private set
    var actionLabel = ""
        private set
    var messageAction: (() -> Unit)? = null
        private set
    private var autoRetryAt = 0L
    val hasPendingRetry: Boolean get() = autoRetryAt > 0L
    val isLoaded: Boolean get() = loaded
    private var autoRetryAttempt = 0
    private var autoRetryIndex = -1
    private var autoRetryPosition = 0L
    fun notify(text: String, action: String = "", run: (() -> Unit)? = null) {
        message = text
        messageId++
        actionLabel = action
        messageAction = run
    }
    fun runMessageAction() {
        val action = messageAction
        messageAction = null
        actionLabel = ""
        action?.invoke()
    }
    @Volatile var session = try { file.read() } catch (e: Exception) {
        message = tr("无法读取上次的设置：", "Could not read the previous settings: ") + e.localizedMessage
        file.factorySession()
    }
    /** Server-audio cache, deliberately outside the local-library scanner. */
    val audioCache = AudioCache(cacheDirectoryPath(session.cacheDirectory, file.pathOf()))
    /** Loopback-only HTTP proxy enforcing strict JVM TLS & header auth for music-server streams. */
    private val serverStreamProxy = ServerStreamProxy()
    /** Unauthenticated loopback proxy dedicated to external internet radio (zero server credentials, SafePublicDns). */
    private val externalRadioProxy = ExternalRadioStreamProxy()
    /** Asynchronous server now-playing & scrobble reporter (strictly server tracks only). */
    private val scrobbler = PlaybackScrobbler(
        onDispatch = { action -> engine.launch { action() } },
    )
    var cacheChanged: Int = 0
        private set
    init {
        // Apply the retention/capacity policy once at startup, without delaying the UI.
        engine.launch {
            audioCache.cleanup(cacheLimitBytes(), session.cacheRetentionHours, null)
        }
    }

    fun cacheLimitBytes(): Long = if (session.cacheLimitMb <= 0) 0L else session.cacheLimitMb * 1024L * 1024L

    fun cacheKeyForCurrent(): String? =
        audioCache.currentKey(track, session.bitrate, session.format)

    data class PlayStat(val count: Int, val server: Boolean)

    /** Server count wins; local history is only a fallback when the protocol has no count. */
    fun playStat(track: Track): PlayStat {
        if (!track.isServerTrack) return PlayStat(session.counts[track.key] ?: 0, false)
        val serverCount = track.playCount ?: remoteSong(track)?.track?.playCount
        return if (serverCount != null) PlayStat(serverCount, true)
        else PlayStat(session.counts[track.key] ?: 0, false)
    }

    private val localSpecsCache = java.util.concurrent.ConcurrentHashMap<String, AudioSpecs>()

    fun audioSpecsOf(track: Track): AudioSpecs {
        if (track.samplingRate > 0 || track.bitDepth > 0 || track.channelCount > 0 || track.bitRate > 0) {
            return AudioSpecs(
                samplingRate = track.samplingRate,
                bitDepth = track.bitDepth,
                channelCount = track.channelCount,
                bitRate = track.bitRate,
            )
        }
        if (track.isServerTrack) {
            val remote = remoteSong(track)?.track
            if (remote != null && (remote.samplingRate > 0 || remote.bitDepth > 0 || remote.channelCount > 0 || remote.bitRate > 0)) {
                return AudioSpecs(
                    samplingRate = remote.samplingRate,
                    bitDepth = remote.bitDepth,
                    channelCount = remote.channelCount,
                    bitRate = remote.bitRate,
                )
            }
            return AudioSpecs()
        }
        if (track.isLocalTrack) {
            val f = File(track.id)
            if (f.isFile) {
                val cacheKey = "${f.absolutePath}|${f.length()}|${f.lastModified()}"
                return localSpecsCache.computeIfAbsent(cacheKey) { readLocalAudioSpecs(f) }
            }
        }
        return AudioSpecs()
    }

    fun formatOf(track: Track): String {
        if (track.format.isNotBlank()) return track.format.uppercase()
        if (track.isLocalTrack) {
            val ext = runCatching { File(track.id).extension }.getOrDefault("")
            return ext.uppercase()
        }
        if (!track.isServerTrack) return ""
        return remoteSong(track)?.suffix?.uppercase().orEmpty()
    }

    fun fileBytesOf(track: Track): Long {
        if (track.fileBytes > 0L) return track.fileBytes
        if (track.isServerTrack) {
            return remoteSong(track)?.track?.fileBytes?.takeIf { it > 0L } ?: 0L
        }
        if (track.isLocalTrack) {
            val f = File(track.id)
            if (f.isFile) return f.length().coerceAtLeast(0L)
        }
        return 0L
    }

    fun filePathOf(track: Track): String {
        if (track.filePath.isNotBlank()) return track.filePath
        if (track.isServerTrack) {
            return remoteSong(track)?.track?.filePath.orEmpty()
        }
        if (track.isLocalTrack) return track.id
        return ""
    }

    fun toggleSongColumn(id: String) {
        val hidden = session.hiddenSongColumns
        update(session.copy(hiddenSongColumns = if (id in hidden) hidden - id else hidden + id))
    }

    /** Do not create a second local tally for a server song that already has a server count. */
    private fun bumpedCounts(song: Track): Map<String, Int> {
        if (song.isServerTrack && song.playCount != null) return session.counts
        return session.counts + (song.key to ((session.counts[song.key] ?: 0) + 1))
    }

    private var localRecordTrack: Track? = null
    private var localRecordDurationMs: Long = 0L
    private var localRecordPlayedMs: Long = 0L
    private var localRecordLastTickMs: Long = 0L
    private var localHistoryCommitted: Boolean = false
    private var localStatCommitted: Boolean = false
    private var lastRadioRecordedKey: String = ""
    private var lastRadioRecordedAtMs: Long = 0L
    val historyRevision = java.util.concurrent.atomic.AtomicInteger(0)

    internal fun beginLocalRecord(
        song: Track,
        durationMs: Long,
        paused: Boolean,
        preserveVersionSession: Boolean,
        nowMs: Long = System.currentTimeMillis(),
    ) {
        if (song.source.startsWith("together") || song.id.startsWith("together:")) {
            resetLocalRecord()
            return
        }
        if (preserveVersionSession && localRecordTrack != null) {
            localRecordTrack = song
            localRecordDurationMs = maxOf(localRecordDurationMs, durationMs.coerceAtLeast(0L))
            localRecordLastTickMs = if (!paused) nowMs else 0L
            return
        }
        localRecordTrack = song
        localRecordDurationMs = maxOf(durationMs.coerceAtLeast(0L), song.durationMs.coerceAtLeast(0L))
        localRecordPlayedMs = 0L
        localRecordLastTickMs = if (!paused) nowMs else 0L
        localHistoryCommitted = false
        localStatCommitted = false
    }

    internal fun onLocalRecordPlayStateChanged(isPlaying: Boolean, nowMs: Long = System.currentTimeMillis()) {
        if (localRecordTrack == null) return
        localRecordLastTickMs = if (isPlaying) nowMs else 0L
    }

    internal fun resetLocalRecord() {
        localRecordTrack = null
        localRecordDurationMs = 0L
        localRecordPlayedMs = 0L
        localRecordLastTickMs = 0L
        localHistoryCommitted = false
        localStatCommitted = false
    }

    internal fun tickLocalRecord(isPlaying: Boolean, lengthMs: Long, nowMs: Long) {
        val track = localRecordTrack ?: return
        if (lengthMs > 0L) localRecordDurationMs = lengthMs
        if (!isPlaying) {
            localRecordLastTickMs = 0L
            return
        }
        if (localRecordLastTickMs > 0L) {
            localRecordPlayedMs += (nowMs - localRecordLastTickMs).coerceIn(0L, 2_000L)
        }
        localRecordLastTickMs = nowMs

        var dirty = false
        // Local Recent Plays covers all 4 sources (local, server, plugin, radio) after stable playback >= 3s.
        // Live radio streams have no duration/end event and use a debounce window to prevent rapid station-flip spam.
        if (!localHistoryCommitted && localRecordPlayedMs >= RECENT_HISTORY_MIN_PLAY_MS) {
            localHistoryCommitted = true
            val skipDebouncedRadio = track.isRadioTrack &&
                track.key == lastRadioRecordedKey &&
                (nowMs - lastRadioRecordedAtMs) in 0L until RADIO_RECENT_DEBOUNCE_MS
            if (!skipDebouncedRadio) {
                if (track.isRadioTrack) {
                    lastRadioRecordedKey = track.key
                    lastRadioRecordedAtMs = nowMs
                }
                session = recordRecentHistory(track, nowMs)
                historyRevision.incrementAndGet()
                dirty = true
            }
        }

        // Listening stats & local play counts remain gated by scrobblePercent (capped at 4 min).
        if (!localStatCommitted) {
            val percent = session.scrobblePercent.coerceIn(1, 100)
            val duration = localRecordDurationMs
            val thresholdMs = if (duration > 0L) {
                minOf((duration * percent) / 100L, 240_000L).coerceAtLeast(1L)
            } else {
                240_000L
            }
            if (localRecordPlayedMs >= thresholdMs) {
                localStatCommitted = true
                session = recordListeningStat(track, duration, nowMs)
                dirty = true
            }
        }

        if (dirty) {
            save(force = false)
        }
    }

    internal fun finishLocalRecordNaturally(
        positionMs: Long,
        lengthMs: Long,
        nowMs: Long = System.currentTimeMillis(),
    ) {
        val track = localRecordTrack
        val playedMs = localRecordPlayedMs + if (localRecordLastTickMs > 0L) {
            (nowMs - localRecordLastTickMs).coerceIn(0L, 2_000L)
        } else 0L
        val wasHistoryCommitted = localHistoryCommitted
        val wasStatCommitted = localStatCommitted
        val duration = lengthMs.takeIf { it > 0L } ?: localRecordDurationMs
        resetLocalRecord()
        if (track == null) return

        var dirty = false
        if (!wasHistoryCommitted && !track.isRadioTrack && playedMs >= SHORT_TRACK_END_MIN_PLAY_MS) {
            session = recordRecentHistory(track, nowMs)
            historyRevision.incrementAndGet()
            dirty = true
        }
        if (!wasStatCommitted) {
            val qualified = if (duration > 0L) {
                val halfOrFourMin = minOf(duration / 2L, 240_000L).coerceAtLeast(1L)
                val nearEndMin = minOf(10_000L, (duration / 2L).coerceAtLeast(1L))
                playedMs >= halfOrFourMin || (positionMs >= duration - 5_000L && playedMs >= nearEndMin)
            } else {
                playedMs >= 30_000L
            }
            if (qualified) {
                session = recordListeningStat(track, duration, nowMs)
                dirty = true
            }
        }
        if (dirty) {
            save(force = false)
        }
    }

    internal companion object {
        /** Unified cap shared between recent plays persistence and playEvents history. */
        const val MAX_HISTORY_ENTRIES = 2000
        /** Minimum continuous playing time before writing to local Recent Plays. */
        const val RECENT_HISTORY_MIN_PLAY_MS = 3_000L
        /** Fallback minimum playing time for ultra-short clips (< 3s) finishing naturally. */
        const val SHORT_TRACK_END_MIN_PLAY_MS = 500L
        /** Cooldown preventing repeated Recent Plays churn when re-tuning the same radio station. */
        const val RADIO_RECENT_DEBOUNCE_MS = 30_000L
        /** Buffering duration threshold before logging stall diagnostics and attempting cache failover. */
        const val BUFFERING_WARN_MS = 5_000L
        /** Maximum automatic buffering-to-cache failovers per track to prevent retry loops. */
        const val MAX_BUFFERING_FAILOVERS_PER_TRACK = 2
    }

    private fun recordRecentHistory(song: Track, now: Long): Session {
        val nextHistory = (listOf(song) + session.history).distinctBy { it.key }.take(MAX_HISTORY_ENTRIES)
        val retainedKeys = nextHistory.mapTo(HashSet(nextHistory.size)) { it.key }
        val nextPlayedAt = LinkedHashMap<String, Long>(nextHistory.size)
        session.historyPlayedAt.forEach { (k, ts) ->
            if (k in retainedKeys) nextPlayedAt[k] = ts
        }
        nextPlayedAt[song.key] = now
        return session.copy(
            history = nextHistory,
            historyPlayedAt = nextPlayedAt,
        )
    }

    private fun recordListeningStat(song: Track, durationHintMs: Long, now: Long): Session {
        val dur = durationHintMs.takeIf { it > 0L } ?: song.durationMs.coerceAtLeast(0L)
        val artistName = song.artist.ifBlank { song.albumArtist }
        val nextEvents = (session.playEvents + PlayEvent(song.key, now, dur, artistName)).takeLast(MAX_HISTORY_ENTRIES)
        return session.copy(
            playEvents = nextEvents,
            counts = bumpedCounts(song),
        )
    }

    @Synchronized fun clearHistory() {
        update(session.copy(history = emptyList(), historyPlayedAt = emptyMap()))
        historyRevision.incrementAndGet()
        save(force = true)
    }

    fun applyCacheDirectory(custom: String) {
        audioCache.setRoot(cacheDirectoryPath(custom, file.pathOf()))
        update(session.copy(cacheDirectory = custom))
    }

    fun cleanupCache() {
        engine.launch {
            audioCache.cleanup(cacheLimitBytes(), session.cacheRetentionHours, cacheKeyForCurrent())
            cacheChanged++
        }
    }

    fun clearCache() {
        audioCache.clear(cacheKeyForCurrent())
        cacheChanged++
    }

    data class LostSongs(val missing: List<Track>, val inaccessible: List<Track>)

    /** Checks local files and every connected account's real catalogue; never guesses offline servers. */
    suspend fun scanLostSongs(): LostSongs = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
        val records = buildList {
            addAll(session.library.orEmpty())
            addAll(session.queue)
            addAll(session.favorites)
            addAll(session.history)
            session.playlists.values.forEach(::addAll)
        }.filter { it.streamUrl.isEmpty() && !it.isPluginTrack && !it.isRadioTrack }.distinctBy { it.key }
        val missing = LinkedHashMap<String, Track>()
        val inaccessible = LinkedHashMap<String, Track>()
        // One catalogue walk per account, not one per song. With several thousand records the
        // old per-song implementation issued millions of HTTP requests.
        val catalogIds = HashMap<String, Set<String>?>()
        fun idsFor(source: String): Set<String>? {
            if (catalogIds.containsKey(source)) return catalogIds[source]
            val api = connections[source] ?: jellyfinConnections[source] ?: plexConnections[source]
            val ids = if (api == null) null else runCatching {
                when (api) {
                    is Subsonic -> api.allSongs().mapTo(hashSetOf()) { it.track.id }
                    is Jellyfin -> api.songs(100_000).mapTo(hashSetOf()) { it.track.id }
                    is Plex -> api.songs().mapTo(hashSetOf()) { it.track.id }
                    else -> emptySet()
                }
            }.getOrNull()
            catalogIds[source] = ids
            return ids
        }
        for (song in records) {
            if (song.source.isEmpty()) {
                if (!File(song.id).isFile) missing[song.key] = song
                continue
            }
            val account = session.accounts.firstOrNull { it.key == song.source }
            if (account == null || !account.enabled) {
                missing[song.key] = song
                continue
            }
            val ids = idsFor(song.source)
            if (ids == null) {
                inaccessible[song.key] = song
                continue
            }
            if (song.id !in ids) missing[song.key] = song
        }
        LostSongs(missing.values.toList(), inaccessible.values.toList())
    }

    /** Removes player-side references only; audio files and server data are never touched. */
    fun purgeLostSongs(lost: LostSongs): Int {
        val bad = lost.missing.mapTo(hashSetOf()) { it.key }
        if (bad.isEmpty()) return 0
        updateSession { s ->
            val currentKey = s.queue.getOrNull(s.index)?.key
            val queue = s.queue.filterNot { it.key in bad }
            val index = currentKey?.let { k -> queue.indexOfFirst { it.key == k } }?.coerceAtLeast(0)
                ?.coerceAtMost(queue.lastIndex.coerceAtLeast(0)) ?: 0
            s.copy(
                library = s.library?.filterNot { it.key in bad },
                queue = queue, index = index,
                favorites = s.favorites.filterNot { it.key in bad },
                history = s.history.filterNot { it.key in bad },
                playlists = s.playlists.mapValues { (_, songs) -> songs.filterNot { it.key in bad } },
            )
        }
        remoteIndex = remoteIndex.filterValues { it.key !in bad }
        notify(tf("已清理 %d 条失效歌曲记录", "Removed %d stale song records", bad.size))
        return bad.size
    }
    var position: Long = session.position
    var length: Long = session.queue.getOrNull(session.index)?.durationMs?.coerceAtLeast(0L) ?: 0L
    var drag : Long? = null
    var seekable = false
    var playing = false
    @Volatile var stopAfterCurrent: Boolean = false
        private set
    @Volatile var stopAfterCurrentSeq: Int = 0
        private set
    var personalMuted = false
        private set
    var cues = emptyList<Cue>()
    var lyricsBroken = false
    var cover: BufferedImage? = null
    var server : Subsonic? = null
    /** Optional lazy resolver for `plugin:*` tracks; second arg forces bypassing short TTL cache on retry. */
    @Volatile var pluginStreamResolver: (suspend (Track, Boolean) -> String?)? = null
    var searchRequest: Int = 0
        private set
    /** While a shortcut recorder is open, the window must not consume the keys being assigned. */
    var capturingShortcut = false
    fun focusSearch() { searchRequest++ }
    val library get() = session.library ?: session.queue.filter { it.streamUrl.isEmpty() }.distinctBy { it.key }
    private val played = mutableSetOf<String>()
    private var unshuffledQueue: List<Track> = emptyList()
    private var mpvSerial = -1
    var generation: Int = 0
    // Serialises overlapping start() calls; UI can click a row while a stream is buffering.
    private var startJob: kotlinx.coroutines.Job? = null
    private val openGate = kotlinx.coroutines.sync.Mutex()
    // Guards external native-handle readers (e.g. outputEvidence -> effectiveAudio) against concurrent AudioEngine.close().
    private val engineHandleLock = ReentrantReadWriteLock()
    @Volatile private var startEpoch = 0
        private set

    private fun closeEngineSafely(target: AudioEngine?) {
        if (target == null) return
        engineHandleLock.writeLock().withLock {
            try {
                target.stop()
            } catch (e: Exception) {
                DiagLogger.warn("Desk.closeEngine", "Engine stop failed", e)
            }
            try {
                target.close()
            } catch (e: Exception) {
                DiagLogger.warn("Desk.closeEngine", "Engine close failed", e)
            }
        }
    }
    @Volatile private var fadeJob: kotlinx.coroutines.Job? = null
    @Volatile private var fadeToken = 0
    private var playingDesyncSinceMs = 0L
    private var bufferingSinceMs = 0L
    private var bufferingLoggedForGen = -1
    private var bufferingFailoverCount = 0
    private var bufferingFailoverTrackKey = ""

    /** Cancels any active fade coroutine and immediately restores real output volume to targetVolume. */
    @Synchronized fun cancelFadeAndRestoreVolume(restoreOutput: Boolean = true) {
        fadeToken++
        fadeJob?.cancel()
        fadeJob = null
        if (restoreOutput) {
            runCatching { player?.volume(if (personalMuted) 0 else session.volume) }
        }
    }

    private fun crossfadeDurationMs(): Long =
        (session.crossfadeSeconds.coerceIn(0.5f, 5.0f) * 1000f).toLong()

    private suspend fun rampOutputVolume(
        engineRef: AudioEngine,
        from: Int,
        to: Int,
        durationMs: Long,
        token: Int,
    ) {
        val steps = (durationMs / 25L).coerceIn(1L, 220L).toInt()
        val stepDelay = (durationMs / steps).coerceAtLeast(15L)
        for (i in 1..steps) {
            if (token != fadeToken || personalMuted || player !== engineRef) return
            val t = i.toDouble() / steps.toDouble()
            val eased = 0.5 * (1.0 - kotlin.math.cos(kotlin.math.PI * t))
            val current = (from + (to - from) * eased).toInt().coerceIn(0, 100)
            synchronized(this) {
                if (token != fadeToken || player !== engineRef || personalMuted) return
                runCatching { engineRef.volume(current) }
            }
            kotlinx.coroutines.delay(stepDelay)
        }
        synchronized(this) {
            if (token == fadeToken && player === engineRef) runCatching { engineRef.volume(if (personalMuted) 0 else to.coerceIn(0, 100)) }
        }
    }

    fun importFolder(path: Path, result: Scan, announce: Boolean = true) {
        val root = path.toAbsolutePath().normalize()
        val new = result.tracks
        val fresh = new.mapTo(hashSetOf()) { it.key }
        var changed = false
        updateSession { s ->
            val currentLib = s.library ?: s.queue.filter { it.streamUrl.isEmpty() }.distinctBy { it.key }
            val nextLib = (currentLib.filterNot { it.source.isEmpty() && it.streamUrl.isEmpty() && pathOf(it.id)?.startsWith(root) == true &&
                (result.warnings.isEmpty() || it.key in fresh) } + new).distinctBy { it.key }
            changed = nextLib != currentLib
            s.copy(library = nextLib, folders = (s.folders + root.toString()).distinct())
        }
        if (announce || changed) notify(tf("已扫描「%s」，共 %d 首歌曲", "Scanned “%s”, %d songs", root.fileName ?: root, new.size) + result.warnings.firstOrNull()?.let { "；$it" }.orEmpty())
    }
    fun removeFolder(folder: String) {
        updateSession { s ->
            val rest = s.folders - folder
            val currentLib = s.library ?: s.queue.filter { it.streamUrl.isEmpty() }.distinctBy { it.key }
            s.copy(folders = rest, library = currentLib.filterNot {
                it.source.isEmpty() && pathOf(it.id)?.startsWith(folder) == true && rest.none { f -> pathOf(it.id)?.startsWith(f) == true }
            })
        }
        notify(tr("已移除文件夹，歌曲文件未被删除", "Folder removed; the audio files stay on disk"))
    }
    /** Plex connections, kept apart from the other protocols. */
    @Volatile var plexConnections: Map<String, Plex> = emptyMap()
        internal set

    /** Jellyfin/Emby connections, kept apart from the Subsonic ones. */
    @Volatile var jellyfinConnections: Map<String, Jellyfin> = emptyMap()
        internal set

    /** Live connections for every enabled account, keyed by "address#user". */
    @Volatile var connections: Map<String, Subsonic> = emptyMap()
        internal set

    /** What each connected account can do, keyed by account key; drives sync/UI gating. */
    @Volatile var capabilities: Map<String, Capabilities> = emptyMap()
        private set

    /** Monotonic revision bumped whenever remote connections, tracks or playlists change. */
    val remoteRevision = java.util.concurrent.atomic.AtomicInteger(0)

    /** One in-flight probe set, so start-up and the health monitor cannot duplicate requests. */
    private var connectJob: kotlinx.coroutines.Job? = null
    @Volatile private var connectPending = false
    @Volatile private var playlistsFetchedOnce = false
    private val autoScannedAccounts = java.util.concurrent.ConcurrentHashMap.newKeySet<String>()

    /** Opens every enabled account that has a stored credential; failures stay isolated. */
    fun connectAccounts(force: Boolean = false) {
        if (connectJob?.isActive == true) {
            if (force) connectPending = true
            return
        }
        connectJob = engine.launch {
            do {
                connectPending = false
                runConnectPass()
            } while (connectPending)
        }
    }

    /** Connects all enabled accounts and suspends until the pass finishes. */
    suspend fun connectAccountsNow(force: Boolean = false) {
        connectAccounts(force = force)
        connectJob?.join()
    }

    private fun runConnectPass() {
        val accounts = session.accounts.filter { it.enabled }
        val previousConnected = connectedKeys()
        val opened = LinkedHashMap<String, Subsonic>()
        val caps = LinkedHashMap(capabilities)
        val errs = LinkedHashMap<String, String>()
        val usedAddrs = LinkedHashMap<String, String>()
        val jf = LinkedHashMap<String, Jellyfin>()
        val px = LinkedHashMap<String, Plex>()
        val backfilledRemoteIds = LinkedHashMap<String, String>()
        for (account in accounts) {
            // Reuse the live client when it still answers: creating a new one every few
            // seconds made the server page reload (and visibly flicker) on each check.
            val existing = connections[account.key] ?: jellyfinConnections[account.key] ?: plexConnections[account.key]
            if (existing != null && runCatching { existing.ping() }.isSuccess) {
                when (existing) {
                    is Subsonic -> opened[account.key] = existing
                    is Jellyfin -> jf[account.key] = existing
                    is Plex -> px[account.key] = existing
                }
                capabilities[account.key]?.let { caps[account.key] = it }
                usedAddress[account.key]?.let { usedAddrs[account.key] = it }
                continue
            }
            // Security H1: Never send credentials over cleartext HTTP to an unverified LAN host.
            if (ServerEndpointResolver.isCleartextHttpUrl(account.address)) {
                val lanVerified = ServerEndpointResolver.verifyLanIdentityForProtocol(
                    protocol = account.protocol,
                    lanUrl = account.address,
                    expectedRemoteServerId = account.remoteServerId,
                    hasPublicFallback = account.publicAddress.isNotBlank(),
                )
                if (!lanVerified) {
                    if (account.publicAddress.isNotBlank()) {
                        // Skip unverified cleartext LAN silently and let the public HTTPS fallback connect.
                        continue
                    }
                    errs[account.key] = tr(
                        "局域网服务器身份校验未通过，已拒绝发送明文凭据",
                        "LAN server identity check failed; refused to send cleartext credentials",
                    )
                    continue
                }
            }
            if (account.protocol == "plex") {
                val key = runCatching { file.restoredSecretForAccount(account) }.getOrNull()
                if (key == null) { errs[account.key] = tr("没有保存 Token，请重新填写", "no saved token"); continue }
                val apiAttempt = runCatching { Plex(account.address, key, account.key) }
                val api = apiAttempt.getOrNull()
                if (api == null) {
                    errs[account.key] = apiAttempt.exceptionOrNull()?.let { NetError.describe(it) }
                        ?: tr("Plex 地址无效", "invalid Plex address")
                    continue
                }
                runCatching { api.ping() }.onSuccess {
                    px[account.key] = api
                    usedAddrs[account.key] = tr("内网", "LAN")
                    caps[account.key] = api.capabilities()
                    if (account.remoteServerId.isBlank()) {
                        Plex.fetchMachineIdentifier(api.base)?.takeIf { it.isNotBlank() }?.let {
                            backfilledRemoteIds[account.key] = it
                        }
                    }
                }.onFailure { errs[account.key] = NetError.describe(it) }
                continue
            }
            if (account.protocol == "jellyfin") {
                val key = runCatching { file.restoredSecretForAccount(account) }.getOrNull()
                if (key == null) { errs[account.key] = tr("没有保存 API Key，请重新填写", "no saved API key"); continue }
                val apiAttempt = runCatching { Jellyfin(account.address, key, account.key) }
                val api = apiAttempt.getOrNull()
                if (api == null) {
                    errs[account.key] = apiAttempt.exceptionOrNull()?.let { NetError.describe(it) }
                        ?: tr("Jellyfin 地址无效", "invalid Jellyfin address")
                    continue
                }
                runCatching { api.ping() }.onSuccess {
                    jf[account.key] = api
                    usedAddrs[account.key] = tr("内网", "LAN")
                    caps[account.key] = api.capabilities()
                    if (account.remoteServerId.isBlank()) {
                        Jellyfin.fetchPublicServerId(api.base)?.takeIf { it.isNotBlank() }?.let {
                            backfilledRemoteIds[account.key] = it
                        }
                    }
                }.onFailure { errs[account.key] = NetError.describe(it) }
                continue
            }
            val password = runCatching { file.restoredSecretForAccount(account) }.getOrNull()
            if (password == null) {
                errs[account.key] = tr("没有保存密码，请重新填写", "no saved password")
                continue
            }
            val apiAttempt = runCatching { Subsonic(account.address, account.user, password, account.key) }
            val api = apiAttempt.getOrNull()
            if (api == null) {
                errs[account.key] = apiAttempt.exceptionOrNull()?.let { NetError.describe(it) }
                    ?: tr("服务器地址无效", "invalid server address")
                continue
            }
            runCatching { api.ping() }.onSuccess {
                opened[account.key] = api
                usedAddrs[account.key] = tr("内网", "LAN")
                val detectedCaps = runCatching { api.capabilities() }.getOrNull()
                    ?: Capabilities("", false, false, false, false, tr("探测失败", "probe failed"))
                caps[account.key] = detectedCaps
                if (account.remoteServerId.isBlank()) {
                    val rid = if (detectedCaps.serverType.isNotBlank()) {
                        "subsonic:${detectedCaps.serverType.trim().lowercase()}"
                    } else {
                        ServerEndpointResolver.fetchSubsonicServerIdentityId(api.base).orEmpty()
                    }
                    if (rid.isNotBlank()) backfilledRemoteIds[account.key] = rid
                }
            }.onFailure { errs[account.key] = NetError.describe(it) }
        }
        // Accounts whose local address failed get one more try over the public address.
        for (account in accounts) {
            if (opened.containsKey(account.key) || jf.containsKey(account.key) || px.containsKey(account.key)) continue
            val pub = runCatching { publicServer(account.publicAddress) }.getOrElse { errs[account.key] = it.message.orEmpty(); "" }
            if (pub.isEmpty()) continue
            val attempt = runCatching {
                when (account.protocol) {
                    "plex" -> {
                        val key = file.restoredSecretForAccount(account) ?: error("no token")
                        Plex(pub, key, account.key).apply { ping() }
                    }
                    "jellyfin" -> {
                        val key = file.restoredSecretForAccount(account) ?: error("no api key")
                        Jellyfin(pub, key, account.key).apply { ping() }
                    }
                    else -> {
                        val password = file.restoredSecretForAccount(account) ?: error("no password")
                        Subsonic(pub, account.user, password, account.key).apply { ping() }
                    }
                }
            }
            val client = attempt.getOrNull()
            if (client == null) {
                attempt.exceptionOrNull()?.let { failure ->
                    if (!errs.containsKey(account.key)) errs[account.key] = NetError.describe(failure)
                }
                continue
            }
            when (client) {
                is Subsonic -> opened[account.key] = client
                is Jellyfin -> jf[account.key] = client
                is Plex -> px[account.key] = client
            }
            val wanCaps = runCatching { client.capabilities() }.getOrNull()
            caps[account.key] = wanCaps
            usedAddrs[account.key] = tr("公网", "WAN")
            errs.remove(account.key)
            if (account.remoteServerId.isBlank()) {
                val rid = when (client) {
                    is Plex -> Plex.fetchMachineIdentifier(pub).orEmpty()
                    is Jellyfin -> Jellyfin.fetchPublicServerId(pub).orEmpty()
                    is Subsonic -> {
                        val st = wanCaps?.serverType.orEmpty().trim()
                        if (st.isNotBlank()) "subsonic:${st.lowercase()}"
                        else ServerEndpointResolver.fetchSubsonicServerIdentityId(pub).orEmpty()
                    }
                    else -> ""
                }
                if (rid.isNotBlank()) backfilledRemoteIds[account.key] = rid
            }
        }
        if (backfilledRemoteIds.isNotEmpty() || session.accounts.any { it.serverId.isBlank() }) {
            updateSession { s ->
                s.copy(
                    accounts = s.accounts.map { acc ->
                        val rid = backfilledRemoteIds[acc.key].orEmpty()
                        val nextRemote = acc.remoteServerId.ifBlank { rid }
                        val nextSrv = acc.serverId.ifBlank { acc.effectiveServerId }
                        if (nextRemote != acc.remoteServerId || nextSrv != acc.serverId) {
                            acc.copy(remoteServerId = nextRemote, serverId = nextSrv)
                        } else acc
                    },
                )
            }
        }
        connections = opened
        jellyfinConnections = jf
        plexConnections = px
        capabilities = caps
        connectError = errs
        usedAddress = usedAddrs
        // Never keep a handle to a disabled account, otherwise its songs would remain
        // visible in "all music" after the user unchecks it.
        server = opened.values.firstOrNull { it.source == server?.source } ?: opened.values.firstOrNull()

        val newConnected = opened.keys + jf.keys + px.keys
        if (newConnected != previousConnected) {
            remoteRevision.incrementAndGet()
        }
        // Auto-scan newly connected accounts (or accounts with no indexed tracks yet) so real
        // server songs appear immediately without forcing a manual rescan.
        val freshCache = hasFreshIndex()
        for (key in newConnected) {
            val api = opened[key] ?: jf[key] ?: px[key] ?: continue
            val hasIndexed = remoteIndex.values.any { it.source == api.source || it.source == key }
            val newlyOnline = key !in previousConnected
            if ((newlyOnline && (!freshCache || !hasIndexed)) || (!hasIndexed && autoScannedAccounts.add(key))) {
                autoScannedAccounts.add(key)
                scanAccount(key)
            }
        }
        if (newConnected != previousConnected || (newConnected.isNotEmpty() && !playlistsFetchedOnce)) {
            refreshServerPlaylists()
        }
    }

    /** Song count per account after a manual full scan, and live progress while scanning. */
    @Volatile var serverCounts: Map<String, Int> = emptyMap()
        private set
    /** '内网'/'公网' for each connected account, so the UI can say which address is live. */
    @Volatile var usedAddress: Map<String, String> = emptyMap()
        private set
    @Volatile var connectError: Map<String, String> = emptyMap()
        private set
    @Volatile var scanProgress: Map<String, String> = emptyMap()
        private set

    /** Walks the whole server library for one account and remembers the result. */
    /** Playlists actually present on each connected server account; refreshed on demand. */
    @Volatile var serverPlaylists: Map<String, List<ServerItem>> = emptyMap()
        private set

    /** Reads the real playlist list from every connected server synchronously on IO. */
    suspend fun refreshServerPlaylistsNow(): Map<String, List<ServerItem>> =
        kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            val accounts = session.accounts.filter { it.enabled && connectedKeys().contains(it.key) }
            val collected = LinkedHashMap<String, List<ServerItem>>()
            for (account in accounts) {
                val fetched = runCatching {
                    when (val api = serverApiFor(account.key)) {
                        is Subsonic -> api.playlists()
                        is Jellyfin -> api.playlists()
                        is Plex -> api.playlists()
                        else -> null
                    }
                }.onFailure { ex ->
                    DiagLogger.warn(
                        "Desk.refreshServerPlaylistsNow",
                        "Failed fetching playlists for account=${account.key}: ${ex.javaClass.simpleName}: ${ex.message}",
                    )
                }.getOrNull()
                val lists = fetched ?: serverPlaylists[account.key].orEmpty()
                if (lists.isNotEmpty()) collected[account.key] = lists
            }
            playlistsFetchedOnce = true
            if (collected != serverPlaylists) {
                serverPlaylists = collected
                remoteRevision.incrementAndGet()
            }
            collected
        }

    /** Reads the real playlist list from every connected server, keeping only non-empty ones. */
    fun refreshServerPlaylists() {
        engine.launch { refreshServerPlaylistsNow() }
    }

    /** Updates a single server playlist's cached metadata immediately after fetching its tracks. */
    fun updateServerPlaylistMetadata(accountKey: String, playlistId: String, updatedItem: ServerItem?, songCount: Int) {
        val existing = serverPlaylists[accountKey] ?: return
        var changed = false
        val updated = existing.map { item ->
            if (item.id != playlistId) {
                item
            } else {
                val nextSubtitle = updatedItem?.subtitle?.takeIf { it.isNotBlank() }
                    ?: run {
                        val countLabel = tf("%s 首", "%s songs", songCount.toString())
                        val prefix = item.subtitle.substringBefore(" · ", "").takeIf {
                            item.subtitle.contains(" · ")
                        }
                        if (prefix.isNullOrBlank()) countLabel else "$prefix · $countLabel"
                    }
                val nextName = updatedItem?.name?.takeIf { it.isNotBlank() } ?: item.name
                val nextPublic = updatedItem?.isPublic ?: item.isPublic
                val nextItem = item.copy(name = nextName, subtitle = nextSubtitle, isPublic = nextPublic)
                if (nextItem != item) changed = true
                nextItem
            }
        }
        if (changed) {
            serverPlaylists = serverPlaylists + (accountKey to updated)
            remoteRevision.incrementAndGet()
        }
    }

    /** Keeps the list and open detail in sync before the server's refresh completes. */
    fun markServerPlaylistPublic(accountKey: String, playlistId: String, public: Boolean) {
        val existing = serverPlaylists[accountKey] ?: return
        serverPlaylists = serverPlaylists + (accountKey to existing.map {
            if (it.id == playlistId) it.copy(isPublic = public) else it
        })
        remoteRevision.incrementAndGet()
    }

    /**
     * Queries Subsonic `/rest/getNowPlaying` across connected Subsonic accounts on IO.
     * Strictly filtered per-account and excluding this client; errors are logged and ignored.
     */
    suspend fun fetchNowPlayingAcrossServers(): List<NowPlayingEntry> =
        kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            val connected = connectedKeys()
            val accounts = session.accounts.filter { it.enabled && it.key in connected }
            if (accounts.isEmpty()) return@withContext emptyList()
            val results = ArrayList<NowPlayingEntry>()
            for (account in accounts) {
                val api = serverApiFor(account.key)
                if (api !is Subsonic) continue
                val serverName = account.displayName(capabilities[account.key]?.serverType)
                try {
                    val entries = api.nowPlaying(account.key, serverName)
                    if (entries.isNotEmpty()) {
                        results.addAll(entries)
                    }
                } catch (ex: Exception) {
                    DiagLogger.warn(
                        "Desk.fetchNowPlaying",
                        "getNowPlaying failed for account=${account.key}: ${ex.javaClass.simpleName}: ${ex.message}",
                    )
                }
            }
            if (results.isNotEmpty()) {
                rememberRemote(results.map { ServerSong(it.track, it.starred, it.suffix) })
            }
            results.sortedWith(compareBy<NowPlayingEntry> { it.minutesAgo }.thenBy { it.playerName }.thenBy { it.track.id })
        }

    /**
     * Resolves a handoff target track against the live library when multi-version merging is enabled,
     * honoring the user's quality preference and manual version selection.
     */
    fun resolveHandoffTrack(target: Track): Track {
        if (!session.mergeVersions) return target
        val pool = ArrayList<Track>(allSongs().size + 1)
        val existing = allSongs()
        pool.addAll(existing)
        if (existing.none { it.key == target.key }) {
            pool.add(target)
        }
        val collapsed = TrackVersions.collapseTracks(
            tracks = pool,
            preference = session.versionPreference,
            formatProvider = { formatOf(it) },
            specsProvider = { audioSpecsOf(it) },
            bytesProvider = { fileBytesOf(it) },
            pathProvider = { filePathOf(it) },
            manualVersions = session.manualTrackVersions,
        )
        val targetGroup = TrackVersions.groupKey(target)
        val matched = collapsed.firstOrNull { candidate ->
            candidate.key == target.key
                || (targetGroup.isNotEmpty() && TrackVersions.groupKey(candidate) == targetGroup)
        }
        return matched ?: target
    }

    private data class AccountSyncRecord(
        val lastProbeAt: Long = 0L,
        val lastFullSyncAt: Long = 0L,
        val lastSnapshot: ServerScanSnapshot? = null,
    )

    internal data class SyncCheckResult(
        val checkedAccounts: Int = 0,
        val syncedAccounts: Int = 0,
        val changed: Boolean = false,
        val scanningActive: Boolean = false,
        val throttled: Boolean = false,
    )

    private val serverSyncMutex = kotlinx.coroutines.sync.Mutex()
    private val syncRecords = java.util.concurrent.ConcurrentHashMap<String, AccountSyncRecord>()
    private val scanFollowJobs = java.util.concurrent.ConcurrentHashMap<String, kotlinx.coroutines.Job>()
    private val lastAutoCheckAt = java.util.concurrent.atomic.AtomicLong(0L)

    /**
     * Scans one connected account on IO and atomically replaces that account's cached remote
     * catalogue (supporting both additions and deletions). When [silent] is true, network
     * errors are ignored silently without notifying the user.
     */
    suspend fun scanAccountNow(key: String, silent: Boolean = false): List<ServerSong> =
        kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            val api: MusicServer = connections[key] ?: jellyfinConnections[key] ?: plexConnections[key]
                ?: return@withContext emptyList()
            if (!silent) scanProgress = scanProgress + (key to tr("正在读取…", "Reading…"))
            try {
                val songs = try {
                    when (api) {
                        is Subsonic -> api.allSongs { done, total ->
                            if (!silent) scanProgress = scanProgress + (key to "$done/$total")
                        }
                        is Jellyfin -> api.songs()
                        is Plex -> api.songs()
                        else -> return@withContext emptyList()
                    }
                } catch (e: kotlinx.coroutines.CancellationException) {
                    throw e
                } catch (e: Exception) {
                    DiagLogger.warn("Desk.scanAccountNow", "Scan failed for ${api.source}; preserving cached index", e)
                    if (!silent) notify(tr("扫描失败：", "Scan failed: ") + (e.message ?: ""))
                    return@withContext emptyList()
                }
                val changed = replaceRemoteForSource(api.source, songs)
                val previousCount = serverCounts[key]
                serverCounts = serverCounts + (key to songs.size)
                val now = System.currentTimeMillis()
                val snapshot = runCatching { api.probeScanStatus() }.getOrNull()
                syncRecords[key] = AccountSyncRecord(
                    lastProbeAt = now,
                    lastFullSyncAt = now,
                    lastSnapshot = snapshot ?: syncRecords[key]?.lastSnapshot,
                )
                if (changed || previousCount != songs.size) {
                    schedulePersistIndex()
                }
                songs
            } finally {
                if (!silent) scanProgress = scanProgress - key
            }
        }

    fun scanAccount(key: String) {
        if (scanProgress.containsKey(key)) return
        if (serverApiFor(key) == null) return
        engine.launch {
            serverSyncMutex.withLock {
                scanAccountNow(key, silent = false)
            }
        }
    }

    /** Scans every enabled and connected account and suspends until all complete. */
    suspend fun scanAllNow(silent: Boolean = false) {
        for (account in session.accounts.filter { it.enabled }) {
            if (connectedKeys().contains(account.key)) {
                scanAccountNow(account.key, silent = silent)
            }
        }
    }

    /**
     * Unified manual/force server refresh guarded by [serverSyncMutex] so it never races
     * with background auto-sync or post-upload polling.
     */
    suspend fun forceRefreshServersNow() {
        serverSyncMutex.withLock {
            invalidateHomeSectionCache()
            connectAccountsNow(force = true)
            scanAllNow(silent = false)
            refreshServerPlaylistsNow()
            invalidateHomeSectionCache()
        }
    }

    /**
     * Lightweight near-real-time change detection across connected servers.
     * - Debounces foreground/navigation bursts (8s window) unless [force] is true.
     * - Skips immediately if a manual refresh or another sync pass is already holding the lock.
     * - Probes `getScanStatus` (or Jellyfin/Plex/Subsonic fallback) first and only pulls the
     *   full song list when scanning finishes (`true -> false`), count/folderCount/lastScan
     *   changes, or the fallback TTL expires.
     * - Silently ignores all network failures so background checks never disturb the user.
     */
    suspend fun checkServerSyncNow(
        reason: String = "poll",
        includePlaylists: Boolean = false,
        force: Boolean = false,
        throttleMs: Long = 8_000L,
        scanStatusTtlMs: Long = 10 * 60_000L,
        fallbackTtlMs: Long = 5 * 60_000L,
    ): SyncCheckResult = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
        val now = System.currentTimeMillis()
        if (!force) {
            if (serverSyncMutex.isLocked) {
                return@withContext SyncCheckResult(throttled = true)
            }
            if (reason in setOf("foreground", "navigate")) {
                val elapsed = now - lastAutoCheckAt.get()
                if (elapsed in 0 until throttleMs) {
                    return@withContext SyncCheckResult(throttled = true)
                }
            }
        }
        serverSyncMutex.withLock {
            val checkStart = System.currentTimeMillis()
            lastAutoCheckAt.set(checkStart)
            val accounts = session.accounts.filter { it.enabled }
            if (accounts.isEmpty()) return@withLock SyncCheckResult()

            if (connectedKeys().isEmpty()) {
                try {
                    connectAccountsNow(force = false)
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    DiagLogger.warn("Desk.checkServerSyncNow", "Auto connect check failed: ${e.javaClass.simpleName}")
                }
            }

            var checked = 0
            var synced = 0
            var changed = false
            var scanningActive = false
            var needPlaylistCheck = false

            for (account in accounts) {
                val api = serverApiFor(account.key) ?: continue
                checked++
                val revBefore = remoteRevision.get()
                val prev = syncRecords[account.key]
                val snapshot = runCatching { api.probeScanStatus() }.getOrNull()

                if (snapshot?.scanning == true) {
                    scanningActive = true
                    syncRecords[account.key] = AccountSyncRecord(
                        lastProbeAt = checkStart,
                        lastFullSyncAt = prev?.lastFullSyncAt ?: 0L,
                        lastSnapshot = snapshot,
                    )
                    launchScanFollower(account.key)
                    continue
                }

                val ttl = if (snapshot?.supportsScanStatus == true) scanStatusTtlMs else fallbackTtlMs
                val ttlExpired = prev != null && prev.lastFullSyncAt > 0L && (checkStart - prev.lastFullSyncAt) >= ttl
                val scanFinished = prev?.lastSnapshot?.scanning == true && snapshot?.scanning == false
                val tokenChanged = snapshot != null && prev?.lastSnapshot != null &&
                    snapshot.revisionToken != prev.lastSnapshot.revisionToken
                val countChanged = snapshot != null && snapshot.count >= 0L &&
                    serverCounts[account.key]?.let { it.toLong() != snapshot.count } == true
                val noInitialSync = prev == null && !serverCounts.containsKey(account.key)

                val needsFullSync = force || scanFinished || tokenChanged || countChanged || ttlExpired || noInitialSync
                if (needsFullSync) {
                    val songs = scanAccountNow(account.key, silent = true)
                    synced++
                    if (snapshot != null) {
                        val updated = syncRecords[account.key]
                        syncRecords[account.key] = (updated ?: AccountSyncRecord()).copy(
                            lastProbeAt = checkStart,
                            lastFullSyncAt = checkStart,
                            lastSnapshot = snapshot,
                        )
                    }
                    if (remoteRevision.get() != revBefore || songs.isNotEmpty() && prev == null) {
                        if (remoteRevision.get() != revBefore) changed = true
                    }
                    needPlaylistCheck = true
                } else {
                    syncRecords[account.key] = AccountSyncRecord(
                        lastProbeAt = checkStart,
                        lastFullSyncAt = prev?.lastFullSyncAt ?: checkStart,
                        lastSnapshot = snapshot ?: prev?.lastSnapshot,
                    )
                    if (includePlaylists) needPlaylistCheck = true
                }
            }

            if (needPlaylistCheck) {
                val revBeforePl = remoteRevision.get()
                try {
                    refreshServerPlaylistsNow()
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    DiagLogger.warn("Desk.checkServerSyncNow", "Playlist refresh failed: ${e.javaClass.simpleName}")
                }
                if (remoteRevision.get() != revBeforePl) changed = true
            }

            SyncCheckResult(
                checkedAccounts = checked,
                syncedAccounts = synced,
                changed = changed,
                scanningActive = scanningActive,
            )
        }
    }

    /** Short-interval `getScanStatus` follower while a server reports `scanning = true`. */
    private fun launchScanFollower(accountKey: String) {
        val existing = scanFollowJobs[accountKey]
        if (existing != null && existing.isActive) return
        scanFollowJobs[accountKey] = engine.launch {
            try {
                repeat(36) { // up to 90s at 2.5s cadence
                    kotlinx.coroutines.delay(2_500)
                    val api = serverApiFor(accountKey) ?: return@launch
                    val snapshot = runCatching { api.probeScanStatus() }.getOrNull() ?: return@repeat
                    if (!snapshot.scanning) {
                        serverSyncMutex.withLock {
                            scanAccountNow(accountKey, silent = true)
                            try {
                                refreshServerPlaylistsNow()
                            } catch (c: kotlinx.coroutines.CancellationException) {
                                throw c
                            } catch (_: Exception) {
                            }
                        }
                        return@launch
                    }
                }
            } finally {
                scanFollowJobs.remove(accountKey)
            }
        }
    }

    /**
     * Post-upload tracker: polls `getScanStatus` on a short 2.5s cadence right after
     * `startScan()`, waiting for the server scan to finish before pulling fresh tracks
     * and playlists silently.
     */
    private fun launchUploadSyncTracker(accountKey: String, baseline: ServerScanSnapshot?) {
        scanFollowJobs.remove(accountKey)?.cancel()
        scanFollowJobs[accountKey] = engine.launch {
            try {
                var sawScanning = false
                var idleChecks = 0
                repeat(24) { // up to 60s at 2.5s cadence
                    kotlinx.coroutines.delay(2_500)
                    val api = serverApiFor(accountKey) ?: return@launch
                    val snapshot = runCatching { api.probeScanStatus() }.getOrNull()
                    if (snapshot == null || !snapshot.supportsScanStatus) {
                        serverSyncMutex.withLock {
                            scanAccountNow(accountKey, silent = true)
                            try {
                                refreshServerPlaylistsNow()
                            } catch (c: kotlinx.coroutines.CancellationException) {
                                throw c
                            } catch (_: Exception) {
                            }
                        }
                        serverRefresh++
                        return@launch
                    }
                    if (snapshot.scanning) {
                        sawScanning = true
                        idleChecks = 0
                        return@repeat
                    }
                    val changed = baseline != null && snapshot.revisionToken != baseline.revisionToken
                    if (sawScanning || changed || ++idleChecks >= 2) {
                        serverSyncMutex.withLock {
                            scanAccountNow(accountKey, silent = true)
                            try {
                                refreshServerPlaylistsNow()
                            } catch (c: kotlinx.coroutines.CancellationException) {
                                throw c
                            } catch (_: Exception) {
                            }
                        }
                        serverRefresh++
                        return@launch
                    }
                }
                // Fallback final sync after max wait window.
                serverSyncMutex.withLock {
                    scanAccountNow(accountKey, silent = true)
                    try {
                        refreshServerPlaylistsNow()
                    } catch (c: kotlinx.coroutines.CancellationException) {
                        throw c
                    } catch (_: Exception) {
                    }
                }
                serverRefresh++
            } finally {
                scanFollowJobs.remove(accountKey)
            }
        }
    }

    /** Tracks returned by server-side starred/playlist endpoints so cover/play lookups stay valid after atomic library replacement. */
    val serverSupplementalTracks = java.util.concurrent.ConcurrentHashMap<String, Track>()

    /** Fetches real starred/favourite songs from every connected server and syncs them with session.favorites. */
    suspend fun fetchServerFavoritesNow(): List<Track> =
        kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            val connectedAccounts = session.accounts.filter { it.enabled && connectedKeys().contains(it.key) }
            val remote = mutableListOf<ServerSong>()
            val queriedSources = HashSet<String>()
            for (account in connectedAccounts) {
                val api = serverApiFor(account.key)
                val songs = when (api) {
                    is Subsonic -> runCatching { api.starred().songs }.getOrNull()
                    is Jellyfin -> runCatching { api.favoriteSongs() }.getOrNull()
                    is Plex -> runCatching { api.favoriteSongs() }.getOrNull()
                    else -> null
                }
                if (songs != null) {
                    queriedSources += account.key
                    remote += songs
                }
            }
            if (remote.isNotEmpty()) {
                remote.forEach { serverSupplementalTracks[it.track.key] = it.track }
                rememberRemote(remote)
            }
            if (queriedSources.isNotEmpty()) {
                val remoteTracks = remote.map { it.track }
                synchronized(this@Desk) {
                    val kept = session.favorites.filter { it.source.isEmpty() || it.source !in queriedSources }
                    val merged = (remoteTracks + kept).distinctBy { it.fingerprint }
                    if (merged.map { it.fingerprint } != session.favorites.map { it.fingerprint }) {
                        updateSession { it.copy(favorites = merged) }
                    }
                }
            }
            (remote.map { it.track } + favoritesIn(null).filter { it.source.isNotEmpty() })
                .distinctBy { it.fingerprint }
        }

    /** Returns unified local + connected-server favorites deduplicated by fingerprint. */
    suspend fun allFavoritesSyncedNow(): List<Track> {
        if (session.accounts.any { it.enabled }) {
            try {
                if (connectedKeys().isEmpty()) connectAccountsNow(force = true)
                fetchServerFavoritesNow()
            } catch (c: kotlinx.coroutines.CancellationException) {
                throw c
            } catch (e: Exception) {
                DiagLogger.warn("Desk.allFavoritesSyncedNow", "Favorites sync failed: ${e.javaClass.simpleName}")
            }
        }
        return favoritesIn(null).distinctBy { it.fingerprint }
    }

    private var persistIndexJob: kotlinx.coroutines.Job? = null

    private fun schedulePersistIndex() {
        persistIndexJob?.cancel()
        persistIndexJob = engine.launch {
            kotlinx.coroutines.delay(500)
            persistIndex()
        }
    }

    /** Where the window is, which decides how often connections are re-checked. */
    enum class Presence { ACTIVE, IDLE, TRAY }

    var presence = Presence.ACTIVE

    private var monitorJob: kotlinx.coroutines.Job? = null

    /** Scans every enabled and connected account; used at start-up and by "refresh all". */
    fun scanAll() {
        for (account in session.accounts.filter { it.enabled }) {
            if (connections.containsKey(account.key) || jellyfinConnections.containsKey(account.key) || plexConnections.containsKey(account.key)) {
                scanAccount(account.key)
            }
        }
    }

    /** Account currently browsed on the server page (any protocol). */
    var browsedKey : String? = null

    /** Pings every enabled account once and updates the status shown in the account list. */
    fun checkConnections() {
        // One implementation for both start-up and the periodic health check, so the two
        // can never disagree about which accounts are online.
        connectAccounts()
    }

    /** Starts the health monitor; the interval follows the window state and settings. */
    fun startMonitor() {
        if (monitorJob?.isActive == true) return
        monitorJob = engine.launch {
            while (true) {
                checkConnections()
                val seconds = when (presence) {
                    Presence.ACTIVE -> session.checkActiveSec
                    Presence.IDLE -> session.checkIdleSec
                    Presence.TRAY -> session.checkTraySec
                }.coerceIn(1, 3600)
                kotlinx.coroutines.delay(seconds * 1000L)
            }
        }
    }

    fun rememberCapabilities(key: String, caps: Capabilities) { capabilities = capabilities + (key to caps) }

    /** Uploads run in their own manager; callbacks only touch state, never protocol clients. */
    val uploadManager = UploadManager(
        notify = ::notify,
        record = ::recordUploadLog,
        refresh = ::refreshUploadTarget,
        nativeAttach = ::attachNative,
        knownHosts = file.pathOf().parent.resolve("ssh-known_hosts"),
    )

    /** Bumped after an upload so the open server page reloads its list. */
    var serverRefresh: Int = 0
        private set

    /** Per-account upload channel, with a one-time migration from the 0.4.47 WebDAV field. */
    fun transportConfig(account: Account): TransportConfig {
        session.uploads.transports[account.key]?.let { return it }
        val legacy = session.uploads.webdav[account.key] ?: return TransportConfig()
        return TransportConfig(kind = "webdav", url = legacy.url, user = legacy.user, basePath = legacy.basePath)
    }

    fun uploadPassword(account: Account): String = file.restoredUploadPassword(account.key).orEmpty()

    /** Library names for the upload target picker; empty when the account cannot list them. */
    fun serverLibraries(account: Account): List<String> {
        val api = connections[account.key] ?: jellyfinConnections[account.key] ?: plexConnections[account.key] ?: return emptyList()
        return runCatching {
            when (api) {
                is Subsonic -> api.musicFolders()
                is Jellyfin -> api.libraries()
                is Plex -> api.sections().map { it.second }
                else -> emptyList()
            }
        }.getOrDefault(emptyList())
    }

    /** Saves the per-account upload endpoint and stores its password with DPAPI. */
    fun saveTransport(account: Account, config: TransportConfig, password: String?) {
        updateSession { s -> s.copy(uploads = s.uploads.copy(transports = s.uploads.transports + (account.key to config))) }
        if (password != null) file.rememberUploadPassword(account.key, password)
    }

    fun webDavConfig(account: Account): WebDavConfig {
        val transport = transportConfig(account)
        return WebDavConfig(transport.url, transport.user, transport.basePath)
    }

    fun saveWebDav(account: Account, config: WebDavConfig, password: String?) =
        saveTransport(account, TransportConfig(kind = "webdav", url = config.url, user = config.user, basePath = config.basePath), password)

    private fun recordUploadLog(entry: UploadLogEntry) {
        updateSession { s -> s.copy(uploadLog = (s.uploadLog + entry).takeLast(200)) }
    }

    /** Asks the server to rescan after files were written through WebDAV, then tracks scan completion. */
    fun refreshUploadTarget(account: Account) {
        val api = connections[account.key] ?: jellyfinConnections[account.key] ?: plexConnections[account.key]
        if (api == null) {
            notify(tr("上传完成，但账号未连接，未请求扫描", "Uploads finished, but the account is offline; no scan requested"))
            return
        }
        val baseline = syncRecords[account.key]?.lastSnapshot ?: runCatching { api.probeScanStatus() }.getOrNull()
        val scanned = runCatching {
            when (api) {
                is Subsonic -> api.startScan()
                is Jellyfin -> api.refreshLibrary()
                is Plex -> api.refreshLibrary()
                else -> Unit
            }
        }
        scanned.onSuccess {
            notify(tr("上传完成，已请求服务器重新扫描音乐库", "Uploads finished; the server was asked to rescan"))
        }.onFailure {
            notify(tr("上传完成，但扫描请求失败：", "Uploads finished, but the scan request failed: ") + (it.localizedMessage ?: ""))
        }
        // Poll getScanStatus on a short cadence until server scanning completes, then silently sync
        // songs, albums, artists, playlists, and home sections without disturbing playback.
        launchUploadSyncTracker(account.key, baseline)
    }

    /**
     * Jellyfin can attach lyrics and covers natively. The item only exists after the server scan,
     * so this retries in the background instead of blocking the upload task.
     */
    private suspend fun attachNative(account: Account, audio: UploadFile, extra: UploadFile) {
        val api = jellyfinConnections[account.key] ?: return
        if (audio.title.isBlank()) return
        kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            repeat(12) {
                val itemId = runCatching { api.findAudioItem(audio.title, audio.artist) }.getOrNull()
                if (itemId != null) {
                    val result = runCatching {
                        when (extra.kind) {
                            UploadKind.COVER -> api.uploadCover(itemId, extra.path)
                            else -> api.uploadLyrics(itemId, extra.path, extra.remoteName)
                        }
                    }
                    result.onSuccess {
                        notify(tr("已通过 Jellyfin 原生接口附加", "Attached through Jellyfin") + " · " + extra.remoteName)
                    }.onFailure {
                        notify(tr("Jellyfin 原生附件失败：", "Jellyfin attach failed: ") + (it.localizedMessage ?: ""))
                    }
                    return@withContext
                }
                kotlinx.coroutines.delay(5_000)
            }
        }
    }

    /** Keys of the accounts whose server connection is currently alive, whatever the protocol. */
    fun connectedKeys(): Set<String> = connections.keys + jellyfinConnections.keys + plexConnections.keys

    /** Distinct server hosts, so two accounts on one host count as one server. */
    fun connectedServerCount(): Int = connectedKeys().map { it.substringBefore('#') }.distinct().size

    /**
     * Only Subsonic-family servers can create playlists from this app; Jellyfin/Emby and Plex
     * report read-only, so the create dialog lists them but does not let them be selected.
     */
    fun canCreatePlaylist(account: Account): Boolean =
        serverApiFor(account.key) != null && capabilities[account.key]?.playlistWrite != false

    /** The connection a track belongs to, if that account is currently connected. */
    fun serverApiFor(key: String): MusicServer? =
        connections[key] ?: jellyfinConnections[key] ?: plexConnections[key]

    fun apiFor(song: Track): MusicServer? {
        if (song.source.isEmpty()) return null
        return connections[song.source]
            ?: jellyfinConnections[song.source]
            ?: plexConnections[song.source]
            ?: connections.values.firstOrNull { it.source == song.source }
            ?: jellyfinConnections.values.firstOrNull { it.source == song.source || "jellyfin#${it.base}" == song.source }
            ?: plexConnections.values.firstOrNull { it.source == song.source || "plex#${it.base}" == song.source }
            ?: server?.takeIf { it.source == song.source }
    }

    /** A server track is playable only while its own account is connected; plugin tracks resolve lazily. */
    fun playable(song: Track): Boolean = when {
        song.isPluginTrack -> true
        song.streamUrl.isNotEmpty() -> true
        song.source.isEmpty() -> true
        else -> apiFor(song) != null
    }

    /** Remote tracks seen while browsing, so offline/online switching can find the other copy. */
    @Volatile var remoteIndex: Map<String, Track> = emptyMap()
        private set
    @Volatile private var remoteCatalog: Map<String, ServerSong> = emptyMap()
    @Volatile private var remoteBySourceAndFp: Map<Pair<String, String>, ServerSong> = emptyMap()
    @Volatile private var remoteByFp: Map<String, ServerSong> = emptyMap()

    private fun rebuildRemoteIndexes(full: Map<String, ServerSong>) {
        val bySrcFp = HashMap<Pair<String, String>, ServerSong>(full.size)
        val byFp = HashMap<String, ServerSong>(full.size)
        for (entry in full.values) {
            val t = entry.track
            bySrcFp.putIfAbsent(t.source to t.fingerprint, entry)
            byFp.putIfAbsent(t.fingerprint, entry)
        }
        remoteBySourceAndFp = bySrcFp
        remoteByFp = byFp
    }

    /**
     * Atomically replaces every cached remote entry belonging to [source] with [songs],
     * accurately reflecting both newly added and deleted server tracks without touching
     * other accounts, local tracks, playback state, or the current play queue.
     */
    @Synchronized fun replaceRemoteForSource(source: String, songs: List<ServerSong>): Boolean {
        if (source.isBlank()) return false
        val previous = remoteIndex
        val previousCatalog = remoteCatalog
        val tracks = LinkedHashMap<String, Track>()
        val full = LinkedHashMap<String, ServerSong>()
        for ((k, v) in previous) {
            if (v.source != source) tracks[k] = v
        }
        for ((k, v) in previousCatalog) {
            if (v.track.source != source) full[k] = v
        }
        songs.filter { it.track.source == source }.forEach {
            val mapKey = it.track.key
            tracks[mapKey] = it.track
            full[mapKey] = it
        }
        remoteIndex = tracks
        remoteCatalog = full
        rebuildRemoteIndexes(full)
        val changed = tracks != previous || full != previousCatalog
        if (changed) {
            remoteRevision.incrementAndGet()
        }
        return changed
    }

    @Synchronized fun rememberRemote(songs: List<ServerSong>) {
        if (songs.none { it.track.source.isNotEmpty() }) return
        val previous = remoteIndex
        val tracks = LinkedHashMap(previous)
        val full = LinkedHashMap(remoteCatalog)
        songs.filter { it.track.source.isNotEmpty() }.forEach {
            val mapKey = it.track.key
            tracks[mapKey] = it.track
            full[mapKey] = it
        }
        remoteIndex = tracks
        remoteCatalog = full
        rebuildRemoteIndexes(full)
        if (tracks != previous) {
            remoteRevision.incrementAndGet()
        }
    }

    @JvmName("rememberRemoteTracks")
    fun rememberRemote(tracks: List<Track>) = rememberRemote(tracks.map { ServerSong(it, false) })

    /** The server copy of a track, including its file suffix, when one has been seen. */
    fun remoteSong(song: Track): ServerSong? = remoteCatalog[song.key]
        ?: remoteBySourceAndFp[song.source to song.fingerprint]
        ?: remoteByFp[song.fingerprint]

    /** True when [song] belongs to a connected or configured Subsonic-compatible music server. */
    fun supportsRating(song: Track): Boolean {
        if (!song.isServerTrack || song.source.isBlank() || song.id.isBlank()) return false
        val api = serverApiFor(song.source)
        if (api != null) return api is Subsonic
        val account = session.accounts.firstOrNull { it.key == song.source } ?: return false
        return account.protocol.equals("subsonic", ignoreCase = true)
    }

    /** Returns the latest known user rating (0..5) for [song] from live in-memory caches. */
    fun userRatingOf(song: Track): Int =
        (remoteIndex[song.key]?.userRating
            ?: serverSupplementalTracks[song.key]?.userRating
            ?: song.userRating).coerceIn(0, 5)

    /** Synchronizes a track's user rating (0..5) across all in-memory server caches and session lists. */
    @Synchronized
    fun updateTrackRating(trackKey: String, rating: Int): Boolean {
        val clamped = rating.coerceIn(0, 5)
        var changed = false

        val existingRemote = remoteIndex[trackKey]
        val existingCatalog = remoteCatalog[trackKey]
        if (existingRemote != null || existingCatalog != null) {
            val updatedTracks = LinkedHashMap(remoteIndex)
            val updatedCatalog = LinkedHashMap(remoteCatalog)
            var remoteChanged = false
            if (existingRemote != null && existingRemote.userRating != clamped) {
                updatedTracks[trackKey] = existingRemote.copy(userRating = clamped)
                remoteChanged = true
            }
            if (existingCatalog != null && existingCatalog.track.userRating != clamped) {
                updatedCatalog[trackKey] = existingCatalog.copy(track = existingCatalog.track.copy(userRating = clamped))
                remoteChanged = true
            }
            if (remoteChanged) {
                remoteIndex = updatedTracks
                remoteCatalog = updatedCatalog
                rebuildRemoteIndexes(updatedCatalog)
                remoteRevision.incrementAndGet()
                changed = true
            }
        }

        serverSupplementalTracks[trackKey]?.let { sup ->
            if (sup.userRating != clamped) {
                serverSupplementalTracks[trackKey] = sup.copy(userRating = clamped)
                changed = true
            }
        }

        val curSession = session
        var sessionChanged = false
        val newQueue = curSession.queue.map { t ->
            if (t.key == trackKey && t.userRating != clamped) { sessionChanged = true; t.copy(userRating = clamped) } else t
        }
        val newFavorites = curSession.favorites.map { t ->
            if (t.key == trackKey && t.userRating != clamped) { sessionChanged = true; t.copy(userRating = clamped) } else t
        }
        val newHistory = curSession.history.map { t ->
            if (t.key == trackKey && t.userRating != clamped) { sessionChanged = true; t.copy(userRating = clamped) } else t
        }
        val newPlaylists = curSession.playlists.mapValues { (_, list) ->
            list.map { t ->
                if (t.key == trackKey && t.userRating != clamped) { sessionChanged = true; t.copy(userRating = clamped) } else t
            }
        }
        val newLibrary = curSession.library?.map { t ->
            if (t.key == trackKey && t.userRating != clamped) { sessionChanged = true; t.copy(userRating = clamped) } else t
        }
        if (unshuffledQueue.any { it.key == trackKey && it.userRating != clamped }) {
            unshuffledQueue = unshuffledQueue.map { t ->
                if (t.key == trackKey && t.userRating != clamped) t.copy(userRating = clamped) else t
            }
        }
        if (sessionChanged) {
            update(curSession.copy(
                queue = newQueue,
                favorites = newFavorites,
                history = newHistory,
                playlists = newPlaylists,
                library = newLibrary,
            ))
            changed = true
        }
        return changed
    }

    private class RemoteStats(
        val rev: Int,
        val sessionId: Int,
        val connectedCount: Int,
        val tracks: List<Track>,
        val songCounts: Map<String, Int>,
        val albumCounts: Map<String, Int>,
    )
    @Volatile private var cachedRemoteStats: RemoteStats? = null

    private fun remoteStats(): RemoteStats {
        val rev = remoteRevision.get()
        val sid = System.identityHashCode(session)
        val conn = connectedKeys().size
        cachedRemoteStats?.takeIf { it.rev == rev && it.sessionId == sid && it.connectedCount == conn }?.let { return it }
        val all = remoteIndex.values.toList()
        val playableTracks = all.filter { playable(it) }.distinctBy { it.key }
        val songsBySource = HashMap<String, Int>()
        val albumsBySource = HashMap<String, MutableSet<Pair<String, String>>>()
        for (t in all) {
            songsBySource[t.source] = (songsBySource[t.source] ?: 0) + 1
            if (t.album.isNotBlank()) {
                albumsBySource.getOrPut(t.source) { HashSet() }.add(t.albumGroup)
            }
        }
        return RemoteStats(rev, sid, conn, playableTracks, songsBySource, albumsBySource.mapValues { it.value.size })
            .also { cachedRemoteStats = it }
    }

    /** Every distinct playable track on connected servers, preserving the server's true song count. */
    fun remoteTracks(): List<Track> = remoteStats().tracks

    /** Real scanned track count for one server account. */
    fun accountSongCount(accountKey: String): Int {
        val stats = remoteStats()
        val source = serverApiFor(accountKey)?.source ?: accountKey
        return if (source == accountKey) stats.songCounts[source] ?: 0
        else (stats.songCounts[source] ?: 0) + (stats.songCounts[accountKey] ?: 0)
    }

    /** Real distinct album count for one server account. */
    fun accountAlbumCount(accountKey: String): Int {
        val stats = remoteStats()
        val source = serverApiFor(accountKey)?.source ?: accountKey
        return if (source == accountKey) stats.albumCounts[source] ?: 0
        else maxOf(stats.albumCounts[source] ?: 0, stats.albumCounts[accountKey] ?: 0)
    }

    /** Force-scans one specific server account under the shared sync lock and refreshes playlists. */
    suspend fun forceScanSingleAccountNow(accountKey: String): Triple<Int, Int, Long> =
        serverSyncMutex.withLock {
            if (!connectedKeys().contains(accountKey)) {
                try {
                    connectAccountsNow(force = false)
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (_: Exception) {
                }
            }
            scanAccountNow(accountKey, silent = false)
            try {
                refreshServerPlaylistsNow()
            } catch (c: kotlinx.coroutines.CancellationException) {
                throw c
            } catch (_: Exception) {
            }
            val songs = accountSongCount(accountKey)
            val albums = accountAlbumCount(accountKey)
            val serverCount = syncRecords[accountKey]?.lastSnapshot?.count ?: -1L
            Triple(songs, albums, serverCount)
        }

    /** Where downloads go: the folder chosen in settings, else the first library folder. */
    fun downloadTarget(): Path? {
        val explicit = session.downloadDir.takeIf(String::isNotBlank)?.let { runCatching { Path.of(it) }.getOrNull() }
        if (explicit != null && Files.isDirectory(explicit)) return explicit
        return session.folders.asSequence().mapNotNull { runCatching { Path.of(it) }.getOrNull() }
            .firstOrNull { Files.isDirectory(it) }
    }

    /**
     * Applies an image from disk as the window background. The bytes are copied into the
     * user data folder, so the picture keeps working when the original file is moved.
     */
    fun setBackgroundImage(source: File) {
        runCatching {
            require(source.isFile) { tr("找不到图片文件", "The image file was not found") }
            require(source.length() in 1..(24L * 1024 * 1024)) {
                tr("背景图需小于 24 MiB", "The wallpaper must be smaller than 24 MiB")
            }
            val bytes = Files.readAllBytes(source.toPath())
            // Validate decodability without retaining an uncompressed BufferedImage in headless JVM heap.
            val bitmap = runCatching { javax.imageio.ImageIO.read(bytes.inputStream()) }.getOrNull()
            requireNotNull(bitmap) { tr("无法解码这张图片", "The image could not be decoded") }
            val stored = file.storeBackground(source.name, bytes)
            val previous = session.backgroundFile
            val previousVideo = session.backgroundVideoFile
            update(session.copy(backgroundFile = stored, backgroundUrl = "", backgroundVideoFile = "", backgroundVideoUrl = ""))
            // Replacing a picture should not leave the old copy behind.
            if (previous.isNotBlank() && previous != stored) {
                runCatching { Files.deleteIfExists(file.backgroundDir.resolve(previous)) }
            }
            if (previousVideo.isNotBlank()) runCatching { Files.deleteIfExists(file.backgroundDir.resolve(previousVideo)) }
            // Keep a 1x1 sentinel instead of retaining a multi-megabyte uncompressed 4K BufferedImage in headless JVM heap.
            wallpaper = java.awt.image.BufferedImage(1, 1, java.awt.image.BufferedImage.TYPE_INT_ARGB)
            notify(tr("已应用本地背景图", "Local wallpaper applied"))
        }.onFailure {
            notify(t("Could not set the wallpaper: ") + (it.message ?: it.javaClass.simpleName))
        }
    }

    /** Applies (or clears) a wallpaper URL; it replaces a previously uploaded image. */
    fun applyBackgroundUrl(url: String) {
        val clean = url.trim()
        if (clean.isEmpty()) {
            clearBackground()
            return
        }
        update(session.copy(backgroundUrl = clean, backgroundFile = "", backgroundVideoFile = "", backgroundVideoUrl = ""))
        notify(tr("正在加载背景图…", "Loading the wallpaper…"))
    }

    /** Applies a background link, choosing the still-image or video path from its extension. */
    fun applyBackgroundLink(url: String) {
        val clean = url.trim()
        if (clean.isEmpty()) { clearBackground(); return }
        if (isVideoBackground(clean)) applyBackgroundVideoUrl(clean) else applyBackgroundUrl(clean)
    }

    /** Applies a local video background; it replaces image and URL backgrounds. */
    fun setBackgroundVideo(source: File) {
        runCatching {
            val stored = file.storeBackgroundVideo(source)
            val previousVideo = session.backgroundVideoFile
            val previousImage = session.backgroundFile
            update(session.copy(
                backgroundVideoFile = stored, backgroundVideoUrl = "",
                backgroundFile = "", backgroundUrl = "",
            ))
            if (previousVideo.isNotBlank() && previousVideo != stored) {
                runCatching { Files.deleteIfExists(file.backgroundDir.resolve(previousVideo)) }
            }
            if (previousImage.isNotBlank()) runCatching { Files.deleteIfExists(file.backgroundDir.resolve(previousImage)) }
            // Keep a 1x1 sentinel instead of retaining a multi-megabyte uncompressed 4K BufferedImage in headless JVM heap.
            wallpaper = java.awt.image.BufferedImage(1, 1, java.awt.image.BufferedImage.TYPE_INT_ARGB)
            notify(tr("已应用本地视频背景", "Local video wallpaper applied"))
        }.onFailure {
            notify(t("Could not set the video wallpaper: ") + (it.message ?: it.javaClass.simpleName))
        }
    }

    fun applyBackgroundVideoUrl(url: String) {
        val clean = url.trim()
        if (clean.isEmpty()) { clearBackground(); return }
        update(session.copy(
            backgroundVideoUrl = clean, backgroundVideoFile = "",
            backgroundFile = "", backgroundUrl = "",
        ))
        notify(tr("正在加载视频背景…", "Loading the video wallpaper…"))
    }

    fun clearBackground() {
        update(session.copy(backgroundUrl = "", backgroundFile = "", backgroundVideoUrl = "", backgroundVideoFile = ""))
        wallpaper = null
        notify(tr("已清除自定义背景，恢复专辑封面背景", "Custom background removed; album art is used again"))
    }

    /**
     * Restores factory preferences while keeping the user's servers, library, favourites,
     * playlists and radio content.
     */
    fun restoreFactoryDefaults() {
        val restored = FactoryDefaults.restore(
            current = session,
            backgroundFile = "",
        )
        session = restored
        save(force = true)
        notify(
            tr(
                tr("已恢复默认设置；服务器账号、音乐库、收藏和歌单已保留", "Default settings restored; server accounts, library, favourites and playlists were kept"),
                "Default settings restored; servers, library, favourites and playlists were kept",
            ),
        )
    }

    /** Re-scans the library folders in the background, e.g. after a download landed in one. */
    fun refreshLocal() {
        val folders = session.folders.mapNotNull { runCatching { Path.of(it) }.getOrNull() }.filter { Files.isDirectory(it) }
        if (folders.isEmpty()) return
        engine.launch {
            val index = library.filter { it.source.isEmpty() }.associateBy { it.id }
            for (folder in folders) {
                runCatching { importFolder(folder, scanFolder(folder, index), announce = false) }
            }
        }
    }

    /**
     * Resolves a track for playback while preserving any concrete, playable track version
     * (local file that exists on disk, or an online server track selected explicitly/manually).
     * Falls back across local/remote copies only when the exact requested version is unavailable.
     */
    fun resolve(song: Track, preserveExplicit: Boolean = false): Track {
        if (song.isPluginTrack || song.isRadioTrack) return song
        // Never hijack a concrete playable local file to a different local copy of the same fingerprint.
        if (song.source.isEmpty() && File(song.id).isFile) return song
        // Honor explicitly selected or manually remembered server versions when that server is online.
        val gKey = TrackVersions.groupKey(song)
        val isManualChoice = gKey.isNotEmpty() && session.manualTrackVersions[gKey] == song.key
        if (song.isServerTrack && apiFor(song) != null && (preserveExplicit || isManualChoice)) {
            return remoteIndex[song.key] ?: song
        }
        val local = localIndex()[song.fingerprint]
            ?.takeIf { it.source.isEmpty() && File(it.id).isFile }
        if (local != null) return local
        val remote = remoteIndex[song.key]
            ?: remoteIndex.values.firstOrNull { it.source == song.source && it.fingerprint == song.fingerprint }
            ?: remoteIndex.values.firstOrNull { it.fingerprint == song.fingerprint }
        if (remote != null && apiFor(remote) != null) return remote
        return song
    }

    /**
     * Everything playable right now: local files plus remote tracks.
     * Local files shadow remote copies of the same song and cross-server duplicates merge once,
     * while distinct tracks belonging to the SAME server are all preserved faithfully.
     */
    @Volatile private var homeOrderCacheAtMs: Long = 0L
    @Volatile private var homeOrderCacheRefreshEpoch: Long = -1L
    @Volatile private var homeOrderCache: Map<AlbumOrder, List<Pair<String, ServerItem>>> = emptyMap()
    private val homeOrderLock = Any()

    fun invalidateHomeSectionCache() {
        synchronized(homeOrderLock) {
            homeOrderCacheAtMs = 0L
            homeOrderCache = emptyMap()
        }
    }

    private fun fetchServerHomeAlbums(forceServerQuery: Boolean): Map<AlbumOrder, List<Pair<String, ServerItem>>> {
        val subs = connections.values.toList()
        if (subs.isEmpty()) return emptyMap()
        val epoch = (serverRefresh.toLong() shl 32) xor (remoteRevision.get().toLong() shl 8) xor subs.size.toLong()
        val now = System.currentTimeMillis()
        if (!forceServerQuery && homeOrderCache.isNotEmpty() &&
            homeOrderCacheRefreshEpoch == epoch && (now - homeOrderCacheAtMs) < 30_000L
        ) {
            return homeOrderCache
        }
        synchronized(homeOrderLock) {
            val recheckNow = System.currentTimeMillis()
            if (!forceServerQuery && homeOrderCache.isNotEmpty() &&
                homeOrderCacheRefreshEpoch == epoch && (recheckNow - homeOrderCacheAtMs) < 30_000L
            ) {
                return homeOrderCache
            }
            val orders = listOf(AlbumOrder.RANDOM, AlbumOrder.NEWEST, AlbumOrder.RECENT, AlbumOrder.FREQUENT)
            val fetched = runBlocking(kotlinx.coroutines.Dispatchers.IO) {
                coroutineScope {
                    orders.map { order ->
                        async {
                            val list = mutableListOf<Pair<String, ServerItem>>()
                            for (api in subs) {
                                val items = runCatching { api.albums(order, offset = 0, size = 48) }.getOrDefault(emptyList())
                                items.forEach { item -> list += api.source to item }
                            }
                            order to list.toList()
                        }
                    }.map { it.await() }
                }
            }
            val immutable = linkedMapOf<AlbumOrder, List<Pair<String, ServerItem>>>()
            fetched.forEach { (order, list) -> immutable[order] = list }
            // Do not cache transient all-empty failures for 30s.
            if (immutable.values.any { it.isNotEmpty() }) {
                homeOrderCache = immutable
                homeOrderCacheRefreshEpoch = epoch
                homeOrderCacheAtMs = System.currentTimeMillis()
            }
            return immutable
        }
    }

    /**
     * Builds the four Home sections (`RANDOM`, `RECENT`, `PLAYED`, `FREQUENT`) by combining
     * real server `getAlbumList2` lists with local tracks, play history, and server play counts.
     * Album-based sections preserve full album track lists so card song counts stay accurate.
     */
    fun homeSections(forceServerQuery: Boolean = false, precomputedAll: List<Track>? = null): Map<String, List<Track>> {
        val all = precomputedAll ?: allSongs()
        val liveByKey = HashMap<String, Track>(all.size)
        for (song in all) {
            liveByKey[song.key] = song
        }
        val history = session.history.map { h -> liveByKey[h.key] ?: h }
        val bySourceAndAlbum = HashMap<Pair<String, String>, MutableList<Track>>()
        val bySourceAndCover = HashMap<Pair<String, String>, MutableList<Track>>()
        for (song in all) {
            if (song.source.isNotEmpty()) {
                val alb = song.album.trim().lowercase()
                if (alb.isNotEmpty()) {
                    bySourceAndAlbum.getOrPut(song.source to alb) { mutableListOf() } += song
                }
                val cov = song.coverId.trim()
                if (cov.isNotEmpty()) {
                    bySourceAndCover.getOrPut(song.source to cov) { mutableListOf() } += song
                }
            }
        }
        val serverAlbums = fetchServerHomeAlbums(forceServerQuery)
        fun resolveServerAlbums(order: AlbumOrder): List<Track> {
            val out = mutableListOf<Track>()
            val seenKeys = HashSet<String>()
            for ((source, item) in serverAlbums[order].orEmpty()) {
                val matched = bySourceAndAlbum[source to item.name.trim().lowercase()]
                    ?: item.coverId.trim().takeIf { it.isNotEmpty() }?.let { bySourceAndCover[source to it] }
                if (matched != null) {
                    val albumCover = item.coverId.trim()
                    for (t in matched) {
                        if (seenKeys.add(t.key)) {
                            out += if (t.coverId.isBlank() && albumCover.isNotEmpty()) t.copy(coverId = albumCover) else t
                        }
                    }
                }
            }
            return out
        }
        fun distinctTracks(list: List<Track>, limit: Int = 500): List<Track> =
            list.distinctBy { it.key }.take(limit)

        val serverRandom = resolveServerAlbums(AlbumOrder.RANDOM)
        val randomTracks = if (serverRandom.isNotEmpty()) {
            val localShuffled = all.filter { it.source.isEmpty() }
                .groupBy { it.albumGroup }.values.shuffled().flatten()
            distinctTracks(serverRandom + localShuffled, 500)
        } else {
            distinctTracks(all.groupBy { it.albumGroup }.values.shuffled().take(48).flatten(), 500)
        }

        val serverNewest = resolveServerAlbums(AlbumOrder.NEWEST)
        val modifiedNewest = all.filter { it.modified > 0 }.sortedByDescending { it.modified }
        val recentTracks = distinctTracks(serverNewest + modifiedNewest, 500)

        val serverPlayed = resolveServerAlbums(AlbumOrder.RECENT)
        val playedTracks = distinctTracks(history + serverPlayed, 500)

        val frequentByCount = distinctTracks(history + all, Int.MAX_VALUE)
            .mapNotNull { t -> playStat(t).count.takeIf { it > 0 }?.let { t to it } }
            .sortedByDescending { it.second }
            .map { it.first }
        val serverFrequent = resolveServerAlbums(AlbumOrder.FREQUENT)
        val frequentTracks = distinctTracks(frequentByCount + serverFrequent, 500)

        return linkedMapOf(
            "RANDOM" to randomTracks,
            "RECENT" to recentTracks,
            "PLAYED" to playedTracks,
            "FREQUENT" to frequentTracks,
        )
    }

    fun allSongs(): List<Track> {
        val out = mutableListOf<Track>()
        val ownerByFp = HashMap<String, String>()
        for (song in library) {
            if (song.source.isEmpty() && !File(song.id).isFile) continue
            out += song
            ownerByFp.putIfAbsent(song.fingerprint, "")
        }
        for (song in remoteTracks()) {
            val owner = ownerByFp[song.fingerprint]
            if (owner != null && owner != song.source) continue
            ownerByFp.putIfAbsent(song.fingerprint, song.source)
            out += song
        }
        return out
    }

    /** One row per saved account, for the server manager UI. */
    data class AccountStatus(
        val key: String,
        val name: String,
        val address: String,
        val user: String,
        val enabled: Boolean,
        val connected: Boolean,
        val type: String,
        val protocol: String,
        val songs: Int,
    )

    fun accountStatuses(): List<AccountStatus> = session.accounts.map { account ->
        val api = connections[account.key]
        val caps = capabilities[account.key]
        AccountStatus(
            key = account.key,
            name = account.label.ifBlank { account.user },
            address = account.address,
            user = account.user,
            enabled = account.enabled,
            connected = api != null,
            type = runCatching { api?.capabilities()?.let { if (it.openSubsonic) "OpenSubsonic" else "Subsonic" } }.getOrNull() ?: "Subsonic",
            protocol = caps?.version ?: "",
            songs = api?.let { a -> remoteIndex.values.count { it.source == a.source } } ?: 0,
        )
    }

    /** Scope that owns a track: "" for local files, otherwise the server source (account). */
    fun ownerOf(song: Track): String = if (song.source.isEmpty()) "" else song.source

    /** Scopes shown in the favourites page: local songs, then one entry per connected server. */
    fun scopes(): List<Pair<String, String>> = buildList {
        add("" to tr("本地歌曲", "Local songs"))
        val connected = connectedKeys()
        for (account in session.accounts) {
            if (!account.enabled || account.key !in connected) continue
            val type = capabilities[account.key]?.serverType?.takeIf { it.isNotBlank() }?.replaceFirstChar { it.uppercase() }
            add(account.key to account.label.ifBlank { type ?: account.user })
        }
    }
    // Resolving a favourite used to scan the whole library once per track. Keep one
    // fingerprint index until the library list itself changes.
    @Volatile private var localIndexSnapshot: Pair<List<Track>?, Map<String, Track>> = null to emptyMap()

    private fun localIndex(): Map<String, Track> {
        val source = session.library ?: session.queue
        val snap = localIndexSnapshot
        if (source === snap.first) return snap.second
        val built = source.asSequence()
            .filter { it.source.isEmpty() }
            .associateBy { it.fingerprint }
        localIndexSnapshot = source to built
        return built
    }

    @Volatile private var favoriteSnapshot: Pair<List<Track>?, Set<String>> = null to emptySet()

    private fun favouriteSet(): Set<String> {
        val source = session.favorites
        val snap = favoriteSnapshot
        if (source === snap.first) return snap.second
        val built = source.mapTo(HashSet(source.size)) { it.fingerprint }
        favoriteSnapshot = source to built
        return built
    }

    fun favoritesIn(scope: String?): List<Track> {
        return session.favorites
            .filter { it.isLocalTrack || it.isPluginTrack || apiFor(it) != null }
            .filter { scope == null || ownerOf(it) == scope }
            .filter { playable(it) }
            .map { resolve(it) }
            .distinctBy { it.key }
    }

    fun isFavorite(song: Track) = song.fingerprint in favouriteSet()
    fun favorite(song: Track) {
        var removed = false
        updateSession { s ->
            val items = s.favorites
            removed = items.any { it.fingerprint == song.fingerprint }
            s.copy(favorites = if (removed) items.filterNot { it.fingerprint == song.fingerprint } else items + song)
        }
        notify(if (removed) tr("已取消收藏「", "Removed from favourites: “") + song.title + "”" else tr("已收藏「", "Added to favourites: “") + song.title + "”")
    }
    fun playlist(name: String, songs: List<Track>) {
        updateSession { s -> s.copy(playlists = s.playlists + (name to songs.distinctBy { it.fingerprint })) }
    }

    /** Reorders a local playlist; server order is left to server-supported endpoints. */
    fun movePlaylistSong(name: String, from: Int, to: Int) {
        updateSession { s ->
            val songs = s.playlists[name].orEmpty().toMutableList()
            if (from !in songs.indices || to !in songs.indices || from == to) return@updateSession s
            songs.add(to, songs.removeAt(from))
            s.copy(playlists = s.playlists + (name to songs))
        }
    }
    @Synchronized fun resolveQueueIndex(index: Int?, trackKey: String?): Int? {
        val queue = session.queue
        if (queue.isEmpty()) return null
        if (!trackKey.isNullOrBlank()) {
            if (index != null && index in queue.indices && queue[index].key == trackKey) {
                return index
            }
            val found = queue.indexOfFirst { it.key == trackKey }
            if (found >= 0) {
                if (index != null && index != found) {
                    DiagLogger.warn("PlaybackQueue", "Corrected queue index from $index to $found for trackKey=$trackKey")
                }
                return found
            }
            DiagLogger.warn("PlaybackQueue", "Requested trackKey=$trackKey not found in queue (size=${queue.size}, requestedIndex=$index)")
            return null
        }
        return index?.takeIf { it in queue.indices }
    }

    val playbackEpoch = java.util.concurrent.atomic.AtomicLong(0L)
    fun nextPlaybackEpoch(): Long = playbackEpoch.incrementAndGet()

    @Synchronized fun playTracksIfEpochMatches(expectedEpoch: Long, tracks: List<Track>, index: Int = 0, requestedKey: String? = null): Boolean {
        if (closed || playbackEpoch.get() != expectedEpoch) return false
        playTracks(tracks, index, requestedKey)
        return true
    }

    @Synchronized fun playTracks(tracks: List<Track>, index: Int = 0, requestedKey: String? = null) {
        if (tracks.isEmpty()) return
        playbackEpoch.incrementAndGet()
        val resolvedIndex = if (!requestedKey.isNullOrBlank()) {
            val found = tracks.indexOfFirst { it.key == requestedKey }
            if (found >= 0) found else {
                DiagLogger.warn("PlaybackQueue", "playTracks requestedKey=$requestedKey not found in ${tracks.size} tracks; falling back to index=$index")
                index.coerceIn(0, tracks.lastIndex)
            }
        } else {
            if (index !in tracks.indices) return
            index
        }
        val targetTrack = tracks[resolvedIndex]
        if (!requestedKey.isNullOrBlank() && targetTrack.key != requestedKey) {
            DiagLogger.warn("PlaybackQueue", "playTracks mismatch: requested=$requestedKey actual=${targetTrack.key} index=$resolvedIndex")
        }
        val finalQueue: List<Track>
        val finalIndex: Int
        if (session.shuffle && tracks.size > 1) {
            unshuffledQueue = tracks
            val rest = tracks.filterIndexed { i, _ -> i != resolvedIndex }.shuffled()
            finalQueue = listOf(targetTrack) + rest
            finalIndex = 0
        } else {
            unshuffledQueue = emptyList()
            finalQueue = tracks
            finalIndex = resolvedIndex
        }
        player?.stop(); loaded = false; playing = false; seekable = false; length = 0; position = 0; drag = null
        played.clear()
        update(session.copy(queue = finalQueue, index = finalIndex, library = library))
        start(finalIndex)
    }

    @Synchronized fun move(from: Int, to: Int) {
        if (from !in session.queue.indices || to !in session.queue.indices || from == to) return
        val ids = session.queue.indices.toMutableList().apply { add(to, removeAt(from)) }
        update(session.copy(queue = ids.map(session.queue::get), index = ids.indexOf(session.index), library = library))
    }

    @Synchronized fun clearQueue() {
        playbackEpoch.incrementAndGet()
        scrobbler.onStopped()
        resetLocalRecord()
        val old = player
        loaded = false; playing = false; seekable = false; length = 0; position = 0; drag = null; pendingSeek = null
        runCatching { old?.stop() }
        unshuffledQueue = emptyList()
        update(session.copy(queue = emptyList(), index = 0, position = 0, library = library))
        notify(tr("已清空播放队列", "Queue cleared"))
    }
    val hasNext get() = track != null && (session.loop == Loop.ALL || session.index < session.queue.lastIndex)
    val hasPrevious get() = session.index > 0
    fun previous() {
        if (position > 3000 && seekable) seek(0) else if (hasPrevious) start(session.index - 1)
    }
    fun advance(ended: Boolean) {
        val s = session
        if (s.queue.isEmpty()) return
        val next = when {
            ended && s.loop == Loop.ONE -> s.index
            s.index < s.queue.lastIndex -> s.index + 1
            s.loop == Loop.ALL -> 0
            else -> null
        }
        if (next != null) start(next)
    }
    @Synchronized fun setShuffle(on: Boolean) {
        if (on == session.shuffle) return
        if (on) {
            unshuffledQueue = session.queue
            if (session.queue.size > 1) {
                val current = session.queue.getOrNull(session.index)
                val shuffled = if (current != null) {
                    listOf(current) + session.queue.filterIndexed { i, _ -> i != session.index }.shuffled()
                } else {
                    session.queue.shuffled()
                }
                update(session.copy(shuffle = true, queue = shuffled, index = 0, library = library))
            } else {
                update(session.copy(shuffle = true))
            }
        } else {
            if (unshuffledQueue.isNotEmpty()) {
                val currentKey = track?.key
                val activeKeys = session.queue.mapTo(HashSet()) { it.key }
                val restored = unshuffledQueue.filter { it.key in activeKeys }.toMutableList()
                val restoredKeys = restored.mapTo(HashSet()) { it.key }
                session.queue.forEach { if (it.key !in restoredKeys) restored.add(it) }
                val newIndex = currentKey?.let { k -> restored.indexOfFirst { it.key == k } }?.takeIf { it >= 0 } ?: 0
                unshuffledQueue = emptyList()
                update(session.copy(shuffle = false, queue = restored, index = newIndex, library = library))
            } else {
                update(session.copy(shuffle = false))
            }
        }
    }
    fun toggleShuffle() {
        val on = !session.shuffle
        setShuffle(on)
        notify(if (on) tr("随机播放已开启", "Shuffle on") else tr("随机播放已关闭", "Shuffle off"))
    }
    fun cycleLoop() {
        val mode = Loop.entries[(session.loop.ordinal + 1) % Loop.entries.size]
        update(session.copy(loop = mode)); notify(mode.text())
    }
    @Synchronized fun previewVolume(n: Int) {
        cancelFadeAndRestoreVolume(restoreOutput = false)
        val level = n.coerceIn(0, 100)
        // Keep the session as the single source of truth so the slider follows the drag;
        // this does not write the session file, only in-memory state.
        if (session.volume != level) session = session.copy(volume = level)
        player?.volume(if (personalMuted) 0 else level)
    }
    @Synchronized fun volume(n: Int) {
        cancelFadeAndRestoreVolume(restoreOutput = false)
        val level = n.coerceIn(0, 100)
        player?.volume(if (personalMuted) 0 else level); update(session.copy(volume = level))
    }

    /** Personal listening only mutes this device; room playback and sync keep running. */
    @Synchronized fun setPersonalMute(muted: Boolean) {
        cancelFadeAndRestoreVolume(restoreOutput = false)
        personalMuted = muted
        player?.volume(if (muted) 0 else session.volume)
    }
    val track get() = session.queue.getOrNull(session.index)

    /** The track actually loaded in the player; null while nothing has been started yet. */
    val active: Track? get() = if (loaded || playing) track else null
    @Volatile private var player: AudioEngine? = null

    /** Backend currently owning playback; used by diagnostics and tests. */
    internal val activeEngineId: String? get() = player?.capabilities?.id

    /**
     * Evidence from the live output chain for Advanced Diagnostics. This deliberately does
     * not treat "exclusive requested" as proof: without byte-exact capture or a hardware
     * loopback the status remains UNVERIFIED.
     */
    internal fun outputEvidence(): BitPerfectEvidence {
        if (closed) return BitPerfectEvidence(outputMode = "unknown")
        return engineHandleLock.readLock().withLock {
            if (closed) return@withLock BitPerfectEvidence(outputMode = "unknown")
            val current = synchronized(this) { if (closed) null else player }
            when (current) {
                is MpvAudioEngine -> {
                    val actual = try {
                        current.effectiveAudio()
                    } catch (e: Exception) {
                        DiagLogger.warnThrottled("mpv-evidence", "Desk.outputEvidence", "effectiveAudio query failed", e)
                        null
                    }
                    val config = session.mpv
                    BitPerfectEvidence(
                        outputMode = if (config.outputMode == "exclusive") "exclusive" else "shared",
                        requestedSampleRate = config.sampleRate,
                        requestedFormat = config.audioFormat,
                        sourceRate = actual?.decodedRate,
                        sourceChannels = actual?.decodedChannels,
                        decodedRate = actual?.decodedRate,
                        decodedFormat = actual?.decodedFormat,
                        decodedChannels = actual?.decodedChannels,
                        outputRate = actual?.outputRate,
                        outputFormat = actual?.outputFormat,
                        outputChannels = actual?.outputChannels,
                        unityGainAndNoDsp = actual?.let { it.filters.isBlank() && it.volume == 100.0 },
                        pcmBytesMatchReference = null,
                    )
                }
                else -> BitPerfectEvidence(outputMode = "unknown")
            }
        }
    }
    private var loaded = false
    private var cachedPlayback = false
    private var pendingSeek: Long? = null
    private var settleUntil = 0L
    private var saved = session
    private var lastWrite = 0L
    private var saveJob: kotlinx.coroutines.Job? = null

    /**
     * The session also carries the whole library, so a write is not free. Playback position moves
     * constantly, therefore a position-only change is written at most every 20 s unless the caller
     * forces it (pause, seek, close), while any real change is written immediately.
     */
    private fun persistableSnapshot(): Session {
        val hasTogether = session.queue.any { it.source.startsWith("together") || it.id.startsWith("together:") }
        if (!hasTogether) return session.copy(position = position)
        val cleanQueue = session.queue.filterNot { it.source.startsWith("together") || it.id.startsWith("together:") }
        val cleanIndex = if (cleanQueue.isEmpty()) 0 else session.index.coerceIn(0, cleanQueue.lastIndex)
        return session.copy(queue = cleanQueue, index = cleanIndex, position = position)
    }

    @Synchronized
    fun saveOrThrow(force: Boolean = false) {
        val snapshot = persistableSnapshot()
        if (snapshot == saved) return
        val positionOnly = snapshot.copy(position = saved.position) == saved
        if (positionOnly && !force && System.nanoTime() - lastWrite < 20_000_000_000L) return
        file.write(snapshot); saved = snapshot; lastWrite = System.nanoTime()
    }

    @Synchronized
    fun save(force: Boolean = false) {
        // Position/periodic saves in a large library belong off the main engine loop,
        // but must still honor the unchanged check and 20-second position-only throttle.
        if (!force && isLargeSession(session)) {
            val snapshot = persistableSnapshot()
            if (snapshot == saved) return
            val positionOnly = snapshot.copy(position = saved.position) == saved
            if (positionOnly && System.nanoTime() - lastWrite < 20_000_000_000L) return
            scheduleSave()
            return
        }
        try { saveOrThrow(force) }
        catch (e: Exception) { notify(tr("保存设置失败：", "Could not save settings: ") + e.localizedMessage) }
    }

    /**
     * Small sessions stay synchronously persisted for immediate durability. Large libraries
     * are written on the IO scope with a short debounce, so a theme/favourite toggle no longer
     * blocks the UI for the full ~55 ms JSON serialization; close() flushes synchronously.
     */
    private fun isLargeSession(value: Session): Boolean =
        (value.library?.size ?: 0) + value.queue.size + value.favorites.size +
            value.history.size + value.playlists.values.sumOf { it.size } >= 2000

    private fun scheduleSave() {
        saveJob?.cancel()
        saveJob = engine.launch {
            kotlinx.coroutines.delay(180)
            try { saveOrThrow(force = false) }
            catch (e: Exception) { notify(tr("保存设置失败：", "Could not save settings: ") + e.localizedMessage) }
        }
    }

    @Synchronized fun update(value: Session) {
        val previous = session
        session = value
        if (L.language != value.language) {
            L.language = value.language
        }
        if (loaded && (previous.queue !== value.queue || previous.loop != value.loop || previous.shuffle != value.shuffle)) {
            player?.let { armNextTrack(it, value.index) }
        }
        if (isLargeSession(value)) scheduleSave() else save(force = true)
    }

    @Synchronized fun updateSession(transform: (Session) -> Session): Session {
        val next = transform(session)
        update(next)
        return next
    }

    /**
     * Updates Compose state without touching the session file. Used by continuous controls
     * such as lyric sliders; the page still previews every frame on the UI thread, while
     * the final value is persisted on drag end.
     */
    fun updateTransient(value: Session) { session = value }
    fun add(items: List<Track>) {
        var added = 0
        updateSession { s ->
            val queue = (s.queue + items).distinctBy { it.source to it.id }
            added = queue.size - s.queue.size
            val lib = s.library ?: s.queue.filter { it.streamUrl.isEmpty() }.distinctBy { it.key }
            s.copy(queue = queue, library = lib)
        }
        notify(if (added == 0) tr("这些歌曲已在播放队列中", "Those songs are already in the queue") else tf("已添加 %d 首到播放队列", "Added %d song(s) to the queue", added))
    }
    @Synchronized fun playNext(song: Track) {
        val currentKey = track?.key
        if (currentKey != null && song.key == currentKey) {
            notify(tr("这首歌正在播放", "This track is already playing"))
            return
        }
        if (session.queue.isEmpty()) {
            update(session.copy(queue = listOf(song), index = 0, library = library))
            notify(tr("「", "“") + song.title + tr("」将在下一首播放", "” plays next"))
            return
        }
        val queue = session.queue.filterNot { it.key == song.key }.toMutableList()
        val curIdx = currentKey?.let { k -> queue.indexOfFirst { it.key == k } }?.takeIf { it >= 0 }
            ?: session.index.coerceIn(0, (queue.size - 1).coerceAtLeast(0))
        val at = (curIdx + 1).coerceIn(0, queue.size)
        queue.add(at, song)
        if (unshuffledQueue.isNotEmpty() && unshuffledQueue.none { it.key == song.key }) {
            unshuffledQueue = unshuffledQueue + song
        }
        update(session.copy(queue = queue, index = curIdx, library = library))
        notify(tr("「", "“") + song.title + tr("」将在下一首播放", "” plays next"))
    }
    /**
     * Resolves the stream URL on the caller thread (fast, and a missing file must report
     * immediately) but creates and starts the engine on a worker thread: loading libVLC on
     * the UI thread is what made the first click after a cold start freeze the window.
     */

    /** Retry the current queue entry at the last known position. */
    fun retryActive() {
        val index = session.index
        if (index !in session.queue.indices) return
        autoRetryAt = 0
        autoRetryAttempt = 0
        val resume = position
        loaded = false
        playing = false
        seekable = false
        start(index, resumeAt = resume)
    }

    /** Retry a transient server stream with bounded exponential backoff. */
    private fun scheduleAutoRetry(error: String): Boolean {
        val song = session.queue.getOrNull(session.index) ?: return false
        if (!AutoRetryPolicy.retryable(song, error)) return false
        if (autoRetryAttempt >= AutoRetryPolicy.MAX_ATTEMPTS) return false
        autoRetryAttempt++
        autoRetryIndex = session.index
        autoRetryPosition = position
        val delay = AutoRetryPolicy.delayMs(autoRetryAttempt)
        autoRetryAt = System.currentTimeMillis() + delay
        notify(
            tf("服务器连接断开，%d 秒后重试（%d/%d）…", "Server connection lost; retrying in %ds (%d/%d)…", delay / 1000, autoRetryAttempt, AutoRetryPolicy.MAX_ATTEMPTS),
        )
        return true
    }

    private fun clearAutoRetry() {
        autoRetryAt = 0
        autoRetryAttempt = 0
        autoRetryIndex = -1
        autoRetryPosition = 0
    }

    /** P-08: skip a failed server stream only when the user opted in. */
    private fun autoNextAfterFailure(): Boolean {
        if (!session.autoNextOnError) return false
        val track = session.queue.getOrNull(session.index) ?: return false
        if (!track.streamUrl.startsWith("http", ignoreCase = true) && track.source.isBlank()) return false
        val next = AutoRetryPolicy.nextIndex(
            session.index, session.queue.size, session.shuffle, session.loop == Loop.ALL,
        ) ?: return false
        notify(tr("服务器流不可用，已切换到下一首", "Server stream unavailable; skipped to the next track"))
        start(next)
        return true
    }

    @Volatile var switchingVersionTargetKey: String = ""
        private set
    @Volatile var switchingVersionResumePos: Long = 0L
        private set
    @Volatile var switchingVersionUntilMs: Long = 0L
        private set

    val isSwitchingVersion: Boolean
        get() {
            val key = switchingVersionTargetKey
            if (key.isEmpty()) return false
            val now = System.currentTimeMillis()
            if (track?.key != key || now >= switchingVersionUntilMs) {
                switchingVersionTargetKey = ""
                switchingVersionResumePos = 0L
                switchingVersionUntilMs = 0L
                return false
            }
            val resume = switchingVersionResumePos
            if (loaded && (resume <= 1500L || position >= (resume - 2500L).coerceAtLeast(0L))) {
                switchingVersionTargetKey = ""
                switchingVersionResumePos = 0L
                switchingVersionUntilMs = 0L
                return false
            }
            return true
        }

    @Synchronized fun switchVersion(target: Track): Boolean {
        if (closed) return false
        val current = track ?: return false
        if (current.key == target.key) return true
        val idx = session.index.coerceIn(0, (session.queue.size - 1).coerceAtLeast(0))
        if (idx !in session.queue.indices) return false
        val resumePos = position.coerceAtLeast(0L)
        val wasPlaying = playing
        switchingVersionTargetKey = target.key
        switchingVersionResumePos = resumePos
        switchingVersionUntilMs = System.currentTimeMillis() + 8_000L
        val updatedQueue = session.queue.toMutableList()
        updatedQueue[idx] = target
        val gKey = TrackVersions.groupKey(target)
        val updatedManual = if (gKey.isNotEmpty()) {
            session.manualTrackVersions + (gKey to target.key)
        } else {
            session.manualTrackVersions
        }
        session = session.copy(queue = updatedQueue, manualTrackVersions = updatedManual)
        save(force = false)
        start(idx, resumeAt = resumePos, recovering = false, paused = !wasPlaying, preserveScrobble = true)
        return true
    }

    @Synchronized fun start(index: Int, resumeAt: Long = 0, recovering: Boolean = false, paused: Boolean = false, preserveScrobble: Boolean = false) {
        if (closed) return
        // A skip must not leave the previous track's full-file cache download running.
        audioCache.cancelInFlight()
        if (!recovering) clearAutoRetry()
        val rawSong = session.queue.getOrNull(index) ?: return
        val song = if (rawSong.source.startsWith("plugin:")) rawSong else resolve(rawSong, preserveExplicit = true)
        if (song.source.isEmpty() && song.streamUrl.isEmpty() && !File(song.id).isFile) {
            playing = false
            loaded = false
            seekable = false
            notify(tr("找不到文件「", "File not found: “") + song.title + tr("」，请确认 U 盘或文件夹已接入", "” Check that the drive or folder is connected"))
            return
        }
        val cacheEnabled = session.playbackCache && song.source.isNotEmpty() && !song.source.startsWith("plugin:") && song.streamUrl.isEmpty()
        val bitrateSnapshot = session.bitrate
        val formatSnapshot = session.format
        val mpvConfigSnapshot = session.mpv
        val volumeSnapshot = session.volume
        val shouldFade = session.crossfadeEnabled && !personalMuted && volumeSnapshot > 0 && !recovering
        val shouldFadeOut = shouldFade && loaded && playing && player != null
        val fadeInMs = crossfadeDurationMs()
        val fadeOutMs = (fadeInMs * 4L / 10L).coerceIn(120L, 600L)

        generation++
        val epoch = ++startEpoch
        val fadeId = ++fadeToken
        fadeJob?.cancel()
        fadeJob = null
        // Publish the new track immediately so rapid next/prev and UI/lyrics/desktop-lyrics
        // never bounce back to the previous track while stream resolution or libmpv opens.
        if (!preserveScrobble) {
            switchingVersionTargetKey = ""
            switchingVersionResumePos = 0L
            switchingVersionUntilMs = 0L
        }
        if (!recovering && !preserveScrobble && resumeAt == 0L) {
            scrobbler.onStopped()
            resetLocalRecord()
        }
        loaded = false
        playing = !paused
        seekable = false
        mpvSerial = -1
        bufferingSinceMs = 0L
        bufferingLoggedForGen = -1
        if (!recovering || song.key != bufferingFailoverTrackKey) {
            bufferingFailoverCount = 0
            bufferingFailoverTrackKey = song.key
        }
        length = song.durationMs.coerceAtLeast(0L)
        position = resumeAt
        drag = null
        settleUntil = 0
        message = ""
        session = session.copy(index = index)
        startJob?.cancel()
        startJob = engine.launch {
            var cacheSourceTarget: ServerStreamTarget? = null
            var cacheFile: File? = null
            val url = try {
                cacheFile = if (cacheEnabled) audioCache.cachedFile(song, bitrateSnapshot, formatSnapshot) else null
                if (cacheFile != null) {
                    cacheFile.absolutePath
                } else if (song.source.startsWith("plugin:")) {
                    val resolver = pluginStreamResolver
                    val resolved = resolver?.invoke(song, recovering)
                        ?: error(tr("插件未能解析播放地址", "Plugin could not resolve a playable stream URL"))
                    val uri = java.net.URI(resolved)
                    require(uri.scheme in setOf("http", "https") && uri.host != null) { tr("插件返回的播放地址无效", "Invalid stream URL returned by plugin") }
                    uri.toASCIIString()
                } else if (song.streamUrl.isNotEmpty()) {
                    val uri = java.net.URI(song.streamUrl)
                    require(uri.scheme in setOf("http", "https") && uri.host != null && uri.userInfo == null) { tr("电台地址无效", "Invalid station URL") }
                    val isTogetherGuest = song.source == "together:guest" || song.source.startsWith("together:guest")
                    val isLegacyLoopbackTogether = song.source.isEmpty() && uri.host == "127.0.0.1" && uri.path == "/media"
                    when {
                        isTogetherGuest && uri.scheme.equals("https", ignoreCase = true) -> {
                            serverStreamProxy.register(ServerStreamTarget(uri.toASCIIString()))
                        }
                        isTogetherGuest && isPrivateHost(uri.host.orEmpty()) -> {
                            uri.toASCIIString()
                        }
                        isLegacyLoopbackTogether -> {
                            uri.toASCIIString()
                        }
                        else -> {
                            val owningAccount = session.accounts.firstOrNull { it.key == song.source }
                            val allowPrivateLan = owningAccount?.isLanEndpoint == true
                            val validatedRadio = HttpClients.validateRadioStreamUrl(
                                song.streamUrl,
                                allowPrivateLan = allowPrivateLan,
                            ).toString()
                            // External radio streams ALWAYS route through the unauthenticated independent
                            // ExternalRadioStreamProxy (SafePublicDns, zero server credentials/cookies).
                            externalRadioProxy.register(validatedRadio, allowPrivateLan = allowPrivateLan)
                        }
                    }
                } else if (song.source.isEmpty()) {
                    val f = File(song.id)
                    require(f.isFile) { tr("找不到文件「", "File not found: “") + f.name + tr("」，请确认 U 盘或文件夹已接入", "” Check that the drive or folder is connected") }
                    f.absolutePath
                } else {
                    val api = apiFor(song) ?: error(tr("这首歌所属的服务器账号未启用或已断开", "The account for this song is disabled or offline"))
                    val target = AudioEngines.streamTarget(api, song, bitrateSnapshot, formatSnapshot)
                    cacheSourceTarget = target
                    serverStreamProxy.register(target)
                }
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: LinkageError) {
                synchronized(this@Desk) {
                    if (epoch != startEpoch) return@launch
                    loaded = false; playing = false; seekable = false
                }
                notify(tr("播放组件加载失败：", "Playback engine failed: ") + e.javaClass.simpleName)
                return@launch
            } catch (e: Exception) {
                synchronized(this@Desk) {
                    if (epoch != startEpoch) return@launch
                    loaded = false; playing = false; seekable = false
                }
                notify(tr("播放失败：", "Playback failed: ") + (e.localizedMessage ?: e.javaClass.simpleName))
                return@launch
            }

            if (closed || epoch != startEpoch) return@launch
            cachedPlayback = cacheFile != null
            if (cacheEnabled && cacheFile == null && cacheSourceTarget != null) {
                // Playback streams immediately; this downloads the whole file independently so
                // a later play (or a server disconnect) can switch to the completed cache.
                audioCache.cacheInBackground(
                    scope = engine,
                    song = song,
                    url = cacheSourceTarget.url,
                    bitrate = bitrateSnapshot,
                    format = formatSnapshot,
                    headers = cacheSourceTarget.headers,
                ) {
                    cleanupCache()
                    cacheChanged++
                }
            }

            openGate.lock()
            try {
                var p: AudioEngine? = null
                if (closed || epoch != startEpoch) return@launch
                try {
                    if (shouldFadeOut) {
                        val prev = synchronized(this@Desk) { player }
                        if (prev != null) {
                            try {
                                rampOutputVolume(prev, session.volume, 0, fadeOutMs, fadeId)
                            } catch (c: kotlinx.coroutines.CancellationException) {
                                throw c
                            } catch (e: Exception) {
                                DiagLogger.warnThrottled("desk-fadeout", "Desk", "Fade-out failed: ${e.javaClass.simpleName}")
                            }
                        }
                    }
                    if (closed || epoch != startEpoch) return@launch
                    val key = mpvConfigSnapshot.toString()
                    val (reused, toClose) = synchronized(this@Desk) {
                        val cur = player
                        if (cur is MpvAudioEngine && cur.configKey == key) {
                            cur to null
                        } else {
                            player = null
                            null to cur
                        }
                    }
                    if (toClose != null) {
                        closeEngineSafely(toClose)
                    }
                    if (closed || epoch != startEpoch) return@launch
                    p = reused ?: AudioEngines.createMpv(mpvConfigSnapshot).also { created ->
                        if (created is MpvAudioEngine) {
                            created.onExclusiveFallback = {
                                engine.launch {
                                    synchronized(this@Desk) {
                                        if (!closed && session.mpv.outputMode == "exclusive") {
                                            update(session.copy(mpv = session.mpv.copy(outputMode = "shared")))
                                        }
                                    }
                                    notify(
                                        tr(
                                            "当前音频设备不支持 WASAPI 独占模式，已自动平滑回退至共享模式",
                                            "Current audio device does not support WASAPI exclusive mode; automatically fell back to shared mode",
                                        ),
                                    )
                                }
                            }
                        }
                        val installed = synchronized(this@Desk) {
                            if (closed || epoch != startEpoch) {
                                false
                            } else {
                                player = created
                                true
                            }
                        }
                        if (!installed) {
                            closeEngineSafely(created)
                            return@launch
                        }
                    }
                    if (closed || epoch != startEpoch) return@launch
                    val active = p
                    active.volume(if (personalMuted || shouldFade) 0 else session.volume)
                    active.play(url)
                    // play() can block for seconds on a native server stream. A newer start
                    // wins; never let this stale coroutine publish state or keep audio alive.
                    if (closed || epoch != startEpoch) {
                        val shouldDispose = synchronized(this@Desk) { player !== active }
                        if (shouldDispose) {
                            closeEngineSafely(active)
                        }
                        return@launch
                    }
                    synchronized(this@Desk) {
                        if (closed || epoch != startEpoch || player !== active) return@launch
                        if (paused) active.pause(true)
                        if (shouldFade && !personalMuted && !paused && fadeToken == fadeId) {
                            active.volume(0)
                        } else {
                            active.volume(if (personalMuted) 0 else session.volume)
                        }
                        val committedIndex = session.queue.indexOfFirst { it.key == song.key }
                            .takeIf { it >= 0 }
                            ?: index.coerceIn(0, (session.queue.size - 1).coerceAtLeast(0))
                        if (active is MpvAudioEngine) {
                            mpvSerial = active.trackSerial
                            armNextTrack(active, committedIndex)
                        } else mpvSerial = -1
                        played += song.key
                        loaded = true; playing = !paused; seekable = active.seekable
                        length = active.length.takeIf { it > 0L } ?: song.durationMs.coerceAtLeast(0L)
                        position = resumeAt
                        pendingSeek = resumeAt.takeIf { it > 0 }
                        if (shouldFade && !personalMuted && !paused && fadeToken == fadeId) {
                            fadeJob = engine.launch {
                                try {
                                    rampOutputVolume(active, 0, session.volume, fadeInMs, fadeId)
                                } finally {
                                    synchronized(this@Desk) {
                                        if (fadeId == fadeToken && player === active) runCatching { active.volume(if (personalMuted) 0 else session.volume) }
                                    }
                                }
                            }
                        }
                        if (resumeAt > 0) runCatching { active.seek(resumeAt) }
                        drag = null; settleUntil = 0
                        session = session.copy(index = committedIndex)
                        beginLocalRecord(
                            song = song,
                            durationMs = length,
                            paused = paused,
                            preserveVersionSession = preserveScrobble || (recovering && localRecordTrack?.key == song.key),
                        )
                        message = ""
                        val scrobbleApi = if (song.isServerTrack) apiFor(song) else null
                        scrobbler.onTrackStarted(
                            track = song,
                            api = scrobbleApi,
                            durationMs = length,
                            paused = paused,
                            preserveIfSameTrack = recovering || resumeAt > 0L,
                            preserveVersionSession = preserveScrobble,
                        )
                    }
                } catch (e: kotlinx.coroutines.CancellationException) {
                    throw e
                } catch (e: Throwable) {
                    if (closed || epoch != startEpoch) return@launch
                    val shouldClose = synchronized(this@Desk) {
                        if (epoch != startEpoch) return@synchronized false
                        val owned = (player === p)
                        if (owned) player = null
                        loaded = false; playing = false; seekable = false
                        owned
                    }
                    if (shouldClose) {
                        closeEngineSafely(p)
                    }
                    notify(tr("播放失败：", "Playback failed: ") + (e.localizedMessage ?: e.javaClass.simpleName))
                } finally {
                    val orphan = p
                    if (orphan != null && (closed || epoch != startEpoch)) {
                        val isOrphan = synchronized(this@Desk) { player !== orphan }
                        if (isOrphan) {
                            // A superseded start must not strand its engine/native threads.
                            closeEngineSafely(orphan)
                        }
                    }
                }
            } finally { openGate.unlock() }
        }
    }

    /** Where the scanned catalogue is cached; sits beside session.json. */
    private val indexFile = IndexCache.path(file.pathOf())

    /** Reloads the cached catalogue so "all music" has content before any server answers. */
    private fun restoreIndex() {
        val cached = IndexCache.load(indexFile)
        if (cached.isEmpty()) return
        val tracks = LinkedHashMap(remoteIndex)
        val full = LinkedHashMap(remoteCatalog)
        cached.forEach {
            val key = it.key
            tracks[key] = it
            full[key] = ServerSong(it, false)
        }
        remoteIndex = tracks
        remoteCatalog = full
        rebuildRemoteIndexes(full)
    }

    /** Writes the catalogue to disk so the next start does not have to wait for a scan. */
    fun persistIndex() {
        if (remoteCatalog.isEmpty()) return
        IndexCache.save(indexFile, remoteCatalog.values.map { it.track })
    }

    fun warmUp() {
        // On-demand: no engine is loaded until the user actually starts playback. This keeps
        // the inactive engine from holding CPU, memory or an audio device at start-up.
        restoreIndex()
    }

    /** Avoid a full server sweep on quick restarts; a manual refresh still forces one. */
    fun hasFreshIndex(maxAgeMillis: Long = 15 * 60 * 1000L): Boolean {
        if (remoteCatalog.isEmpty() || !Files.isRegularFile(indexFile)) return false
        val modified = runCatching { Files.getLastModifiedTime(indexFile).toMillis() }.getOrDefault(0L)
        return System.currentTimeMillis() - modified in 0..maxAgeMillis
    }
    @Synchronized fun setStopAfterCurrent(enabled: Boolean) {
        if (stopAfterCurrent == enabled) return
        stopAfterCurrent = enabled
        val active = player ?: return
        if (enabled) {
            runCatching { active.setNext(null) }
        } else if (loaded) {
            runCatching { armNextTrack(active, session.index) }
        }
    }
    @Synchronized fun pause() {
        if (track == null || !playing) return
        if (!loaded) {
            startEpoch++
            startJob?.cancel()
            startJob = null
            playing = false
            scrobbler.onPlayStateChanged(false)
            onLocalRecordPlayStateChanged(false)
            save(force = true)
            return
        }
        val active = player
        if (active == null || !session.crossfadeEnabled || personalMuted || session.volume <= 0) {
            cancelFadeAndRestoreVolume(restoreOutput = true)
            active?.pause(true)
            playing = false
            scrobbler.onPlayStateChanged(false)
            onLocalRecordPlayStateChanged(false)
            save(force = true)
            return
        }
        playing = false
        scrobbler.onPlayStateChanged(false)
        onLocalRecordPlayStateChanged(false)
        save(force = true)
        val fadeId = ++fadeToken
        fadeJob?.cancel()
        fadeJob = engine.launch {
            try {
                rampOutputVolume(active, session.volume, 0, 180L, fadeId)
                synchronized(this@Desk) {
                    if (fadeId == fadeToken && player === active) runCatching { active.pause(true) }
                }
            } finally {
                synchronized(this@Desk) {
                    if (fadeId == fadeToken && player === active) runCatching { active.volume(if (personalMuted) 0 else session.volume) }
                }
            }
        }
    }
    @Synchronized fun toggle() {
        if (track == null) return
        if (!loaded) {
            if (playing) pause() else start(session.index, position)
            return
        }
        if (playing) {
            pause()
            return
        }
        val active = player
        if (active == null || !session.crossfadeEnabled || personalMuted || session.volume <= 0) {
            cancelFadeAndRestoreVolume(restoreOutput = true)
            active?.pause(false)
            playing = true
            scrobbler.onPlayStateChanged(true)
            onLocalRecordPlayStateChanged(true)
            save(force = true)
            return
        }
        playing = true
        scrobbler.onPlayStateChanged(true)
        onLocalRecordPlayStateChanged(true)
        save(force = true)
        val fadeId = ++fadeToken
        fadeJob?.cancel()
        fadeJob = engine.launch {
            try {
                synchronized(this@Desk) {
                    if (fadeId != fadeToken || player !== active) return@launch
                    runCatching { active.volume(0) }
                    runCatching { active.pause(false) }
                }
                rampOutputVolume(active, 0, session.volume, 200L, fadeId)
            } finally {
                synchronized(this@Desk) {
                    if (fadeId == fadeToken && player === active) runCatching { active.volume(if (personalMuted) 0 else session.volume) }
                }
            }
        }
    }
    @Synchronized fun seek(value: Long, trackKey: String? = null) {
        if (trackKey != null && trackKey != track?.key) return
        val target = player ?: return
        if (!loaded || !seekable || closed) return
        val next = value.coerceIn(0L, length.takeIf { it > 0L } ?: Long.MAX_VALUE)
        runCatching { target.seek(next) }.onFailure {
            settleUntil = 0
            DiagLogger.warn("Playback", "Seek failed: ${it.javaClass.simpleName}")
            return
        }
        pendingSeek = null
        position = next
        drag = null
        settleUntil = System.nanoTime() + 600_000_000
        save(force = true)
    }
    fun seekBy(delta: Long) {
        if (seekable && length > 0) seek((position + delta).coerceIn(0, length))
    }

    /**
     * Applies updated mpv audio settings live: device/buffer/gapless update in-place without
     * interrupting audio; outputMode/sampleRate/audioFormat seamlessly reopen at current position.
     */
    fun applyAudioConfig(prev: MpvConfig, next: MpvConfig) {
        if (prev == next) return
        val active: AudioEngine
        val wasLoaded: Boolean
        val resumeAt: Long
        val wasPaused: Boolean
        val currentIdx: Int
        val epoch: Int
        synchronized(this) {
            val cur = player ?: return
            if (cur.applyLiveConfig(next)) {
                if (next.gapless && loaded) {
                    runCatching { armNextTrack(cur, session.index) }
                }
                return
            }
            active = cur
            wasLoaded = loaded && track != null
            resumeAt = position.coerceAtLeast(0)
            wasPaused = !playing
            currentIdx = session.index
            epoch = startEpoch
        }
        engine.launch {
            openGate.lock()
            try {
                val shouldClose = synchronized(this@Desk) {
                    if (closed || epoch != startEpoch || player !== active) return@synchronized false
                    cancelFadeAndRestoreVolume(false)
                    player = null
                    true
                }
                if (!shouldClose) return@launch
                closeEngineSafely(active)
                synchronized(this@Desk) {
                    if (!closed && epoch == startEpoch && wasLoaded && currentIdx in session.queue.indices) {
                        start(currentIdx, resumeAt = resumeAt, paused = wasPaused)
                    }
                }
            } finally { openGate.unlock() }
        }
    }

    /** Arms the next queue item when it is a local file; the DLL still verifies the format. */
    private fun armNextTrack(p: AudioEngine, index: Int) {
        if (stopAfterCurrent) {
            p.setNext(null)
            return
        }
        val next = session.queue.getOrNull(index + 1)?.takeUnless { session.loop == Loop.ONE }
        if (next == null || next.source.isNotEmpty() || next.streamUrl.isNotEmpty()) {
            p.setNext(null)
            return
        }
        val file = File(next.id)
        if (!file.isFile) {
            p.setNext(null)
            return
        }
        p.setNext(file.absolutePath)
    }

    /**
     * libmpv crossed a gapless boundary. Advance the session without reopening the
     * device or restarting playback; the audio thread is already playing the next file.
     */
    private fun advanceMpvGapless(p: MpvAudioEngine, serial: Int) {
        scrobbler.onTrackEndedNaturally(length, length, session.scrobblePercent)
        finishLocalRecordNaturally(length, length)
        if (stopAfterCurrent) {
            stopAfterCurrent = false
            stopAfterCurrentSeq++
            runCatching { p.pause(true) }
            scrobbler.onStopped()
            loaded = false; playing = false; position = 0; seekable = false
            mpvSerial = -1
            save(force = true)
            return
        }
        val nextIndex = session.index + 1
        val song = session.queue.getOrNull(nextIndex)
        mpvSerial = serial
        if (song == null) {
            scrobbler.onStopped()
            loaded = false; playing = false; position = 0; seekable = false
            return
        }
        session = session.copy(index = nextIndex)
        beginLocalRecord(song, p.length, paused = false, preserveVersionSession = false)
        played += song.key
        loaded = true; playing = true; seekable = p.seekable
        position = 0; length = p.length; pendingSeek = null; drag = null; settleUntil = 0
        val scrobbleApi = if (song.isServerTrack) apiFor(song) else null
        scrobbler.onTrackStarted(
            track = song,
            api = scrobbleApi,
            durationMs = length,
            paused = false,
            preserveIfSameTrack = false,
        )
        armNextTrack(p, nextIndex)
    }

    @Synchronized fun tick() {
        val now = System.currentTimeMillis()
        if (autoRetryAt > 0) {
            if (now >= autoRetryAt) {
                val index = autoRetryIndex
                val resume = autoRetryPosition
                autoRetryAt = 0
                notify(tr("正在重新连接服务器…", "Reconnecting to the server…"))
                start(index, resumeAt = resume, recovering = true)
            }
            return
        }
        val p = player ?: return
        if (!loaded) return
        if (p is MpvAudioEngine && mpvSerial >= 0) {
            val serial = p.trackSerial
            if (serial != mpvSerial) {
                advanceMpvGapless(p, serial)
                return
            }
        }
        when (p.state) {
            PlaybackState.ENDED -> {
                bufferingSinceMs = 0L
                // A server stream can report ENDED early when the connection drops. If the
                // complete cache exists, finish the song from it instead of advancing.
                val endedSong = session.queue.getOrNull(session.index)
                if (!cachedPlayback && endedSong != null && endedSong.source.isNotEmpty() &&
                    length > 0 && position < length - 3_000) {
                    val cached = audioCache.cachedFile(endedSong, session.bitrate, session.format)
                    if (cached != null) {
                        notify(tr("服务器连接中断，已切换到已缓存音频继续播放",
                            "Server connection lost; continuing from the cached audio"))
                        if (player === p) player = null
                        loaded = false; playing = false; seekable = false; mpvSerial = -1
                        engine.launch {
                            openGate.withLock {
                                closeEngineSafely(p)
                            }
                        }
                        start(session.index, position, recovering = true)
                        return
                    }
                }
                scrobbler.onTrackEndedNaturally(position, length, session.scrobblePercent)
                finishLocalRecordNaturally(position, length)
                loaded = false; playing = false; position = 0; seekable = false
                mpvSerial = -1
                if (stopAfterCurrent) {
                    stopAfterCurrent = false
                    stopAfterCurrentSeq++
                    scrobbler.onStopped()
                    save(force = true)
                    return
                }
                advance(true)
                return
            }
            PlaybackState.ERROR -> {
                bufferingSinceMs = 0L
                // A completed cache can take over when the live stream dies because the
                // server went away. The track metadata, cover, lyrics and queue stay as-is.
                val failedSong = session.queue.getOrNull(session.index)
                if (!cachedPlayback && failedSong != null && failedSong.source.isNotEmpty()) {
                    val cached = audioCache.cachedFile(failedSong, session.bitrate, session.format)
                    if (cached != null) {
                        val resume = maxOf(position, p.time)
                        notify(tr("服务器连接中断，已切换到已缓存音频继续播放",
                            "Server connection lost; continuing from the cached audio"))
                        if (player === p) player = null
                        loaded = false; playing = false; seekable = false; mpvSerial = -1
                        engine.launch {
                            openGate.withLock {
                                closeEngineSafely(p)
                            }
                        }
                        start(session.index, resume, recovering = true)
                        return
                    }
                }

                loaded = false; playing = false; seekable = false
                mpvSerial = -1
                val errorText = p.let { (it as? MpvAudioEngine)?.currentError().orEmpty() }
                if (scheduleAutoRetry(errorText)) return
                scrobbler.onStopped()
                resetLocalRecord()
                if (autoNextAfterFailure()) return
                val retryable = session.queue.getOrNull(session.index)?.let {
                    it.streamUrl.startsWith("http") || it.source.isNotEmpty()
                } == true
                if (retryable) {
                    notify(tr("播放失败：请检查文件格式、U 盘或服务器连接", "Playback failed: check the file format, the drive or the server connection"),
                        tr("重试", "Retry")) { retryActive() }
                } else {
                    notify(tr("播放失败：请检查文件格式、U 盘或服务器连接", "Playback failed: check the file format, the drive or the server connection"))
                }
                return
            }
            PlaybackState.BUFFERING -> {
                if (!playing) {
                    bufferingSinceMs = 0L
                    return
                }
                if (bufferingSinceMs == 0L) {
                    bufferingSinceMs = now
                }
                val stalledMs = now - bufferingSinceMs
                if (stalledMs >= BUFFERING_WARN_MS) {
                    val activeSong = session.queue.getOrNull(session.index)
                    if (bufferingLoggedForGen != generation) {
                        bufferingLoggedForGen = generation
                        DiagLogger.warnThrottled(
                            "desk-buffering-stall",
                            "Playback",
                            "Stream buffering stalled for ${stalledMs}ms (track=${activeSong?.title.orEmpty()}, source=${DiagLogger.redactSource(activeSong?.source.orEmpty())}, pos=$position, len=$length, cached=$cachedPlayback)",
                        )
                    }
                    if (!cachedPlayback &&
                        activeSong != null &&
                        activeSong.source.isNotEmpty() &&
                        !activeSong.isPluginTrack &&
                        activeSong.streamUrl.isEmpty() &&
                        bufferingFailoverCount < MAX_BUFFERING_FAILOVERS_PER_TRACK
                    ) {
                        val cached = audioCache.cachedFile(activeSong, session.bitrate, session.format)
                        if (cached != null) {
                            val resumePos = maxOf(position, p.time)
                            bufferingFailoverTrackKey = activeSong.key
                            bufferingFailoverCount++
                            bufferingSinceMs = 0L
                            DiagLogger.warn(
                                "Playback",
                                "Buffering stall failover to local audio cache (attempt=$bufferingFailoverCount/$MAX_BUFFERING_FAILOVERS_PER_TRACK, pos=$resumePos)",
                            )
                            notify(
                                tr(
                                    "网络缓冲较慢，已自动切换到本地缓存继续播放",
                                    "Slow network buffering; switched to local cached audio",
                                ),
                            )
                            if (player === p) player = null
                            loaded = false; playing = false; seekable = false; mpvSerial = -1
                            engine.launch {
                                openGate.withLock {
                                    closeEngineSafely(p)
                                }
                            }
                            start(session.index, resumePos, recovering = true)
                            return
                        }
                    }
                }
                return
            }
            PlaybackState.PLAYING, PlaybackState.PAUSED -> {
                bufferingSinceMs = 0L
                if (autoRetryAttempt > 0) clearAutoRetry()
                p.syncStartupVolume()
                length = p.length; seekable = p.seekable
                val enginePlaying = (p.state == PlaybackState.PLAYING)
                if (fadeJob?.isActive != true && enginePlaying != playing) {
                    if (playingDesyncSinceMs == 0L) {
                        playingDesyncSinceMs = now
                    } else if (now - playingDesyncSinceMs >= 450L) {
                        val was = playing
                        playing = enginePlaying
                        playingDesyncSinceMs = 0L
                        DiagLogger.diag(
                            "Playback",
                            "Self-healed Desk.playing=$was -> $playing from engine state=${p.state}, time=${p.time}, length=$length",
                        )
                    }
                } else {
                    playingDesyncSinceMs = 0L
                }
                val pending = pendingSeek
                if (pending != null && seekable) seek(pending.coerceAtMost(length.takeIf { it > 0 } ?: pending))
                else if (pending == null && System.nanoTime() >= settleUntil) position = p.time
                scrobbler.onProgressTick(
                    isPlaying = enginePlaying,
                    positionMs = position,
                    lengthMs = length,
                    scrobblePercent = session.scrobblePercent,
                )
                tickLocalRecord(enginePlaying, length, now)
            }
            else -> Unit
        }
    }
    @Synchronized fun remove(index: Int) {
        if (index !in session.queue.indices) return
        val current = index == session.index
        val wasPlaying = current && loaded && playing
        val songs = session.queue.toMutableList().apply { removeAt(index) }
        if (current) {
            scrobbler.onStopped()
            resetLocalRecord()
            loaded = false; player?.stop(); playing = false; seekable = false
            mpvSerial = -1
            position = 0; length = 0; drag = null; pendingSeek = null
        }
        val next = if (index < session.index) session.index - 1 else session.index
        update(session.copy(queue = songs, index = next.coerceIn(0, songs.lastIndex.coerceAtLeast(0)), library = library))
        // Removing the song that was playing should keep the music going with the next one.
        if (wasPlaying && songs.isNotEmpty()) start(session.index)
    }
    @Volatile private var closed = false
    fun close() {
        val inFlightStart: kotlinx.coroutines.Job?
        synchronized(this) {
            if (closed) return
            closed = true
            scrobbler.onStopped()
            resetLocalRecord()
            startEpoch++
            inFlightStart = startJob
            startJob = null
            cancelFadeAndRestoreVolume(false)
            monitorJob?.cancel()
            connectJob?.cancel()
            saveJob?.cancel()
            persistIndexJob?.cancel()
            persistIndexJob = null
            save(force = true)
        }
        inFlightStart?.cancel()
        scanFollowJobs.values.forEach { it.cancel() }
        scanFollowJobs.clear()
        audioCache.cancelInFlight()
        serverStreamProxy.close()
        externalRadioProxy.close()
        uploadManager.cancelAll()

        val gatedClosed = runBlocking {
            withTimeoutOrNull(4_000L) {
                try {
                    inFlightStart?.join()
                } catch (e: Exception) {
                    DiagLogger.warn("Desk.close", "Waiting for in-flight startJob failed", e)
                }
                openGate.withLock {
                    val toClose = synchronized(this@Desk) {
                        val cur = player
                        player = null
                        loaded = false
                        playing = false
                        seekable = false
                        mpvSerial = -1
                        cur
                    }
                    closeEngineSafely(toClose)
                    true
                }
            }
        }
        if (gatedClosed != true) {
            DiagLogger.warn("Desk.close", "Timed out waiting for openGate/startJob; forcing engine teardown")
            val toClose = synchronized(this) {
                val cur = player
                player = null
                loaded = false
                playing = false
                seekable = false
                mpvSerial = -1
                cur
            }
            closeEngineSafely(toClose)
        }
        engine.cancel()
    }
}
