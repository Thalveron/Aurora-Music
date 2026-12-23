package aurora.features.playback

import kotlinx.coroutines.CancellationException
import aurora.core.audio.*
import aurora.core.logging.*
import aurora.features.library.*
import aurora.features.servers.*

/**
 * Coordinates lightweight server "now playing" (`submission=false`) and scrobble
 * (`submission=true&time=<epochMs>`) reporting for server tracks only.
 *
 * Design guarantees:
 * - Strictly ignores local, radio, and plugin tracks.
 * - Sends `nowPlaying` at most once per playback session (both online stream and AudioCache hit).
 * - Sends `scrobble` at most once per playback session upon reaching the configured threshold
 *   (capped at 4 minutes per Last.fm / Subsonic convention) or natural track completion.
 * - Never emits network calls on pause, resume (after initial report), stop, or seek.
 * - Dispatches asynchronously off the engine thread and logs failures through sanitized [DiagLogger].
 */
internal class PlaybackScrobbler(
    private val nowMs: () -> Long = { System.currentTimeMillis() },
    private val onDispatch: (action: () -> Unit) -> Unit,
    private val onError: (stage: String, track: Track, error: Throwable) -> Unit = { stage, track, error ->
        val safeSource = DiagLogger.redactSource(track.source)
        DiagLogger.warnThrottled(
            "Scrobble",
            "$stage|$safeSource|${track.id}|${error.javaClass.simpleName}",
            "Server $stage failed source=$safeSource trackId=${track.id}: ${error.javaClass.simpleName}: ${error.message.orEmpty()}",
            error,
        )
    },
) {
    private companion object {
        const val FOUR_MINUTES_MS = 240_000L
        const val MAX_TICK_DELTA_MS = 2_000L
        const val END_PROXIMITY_MS = 5_000L
        const val MIN_RESUME_END_PLAYED_MS = 10_000L
        const val UNKNOWN_DURATION_END_MIN_MS = 30_000L
    }

    private data class ActivePlay(
        val sessionId: Long,
        val track: Track,
        val api: MusicServer,
        val startedAtMs: Long,
        var durationMs: Long,
        var playedMs: Long = 0L,
        var lastTickAtMs: Long = 0L,
        var nowPlayingSent: Boolean = false,
        var scrobbleSubmitted: Boolean = false,
    )

    private val lock = Any()
    private var nextSessionId = 0L
    private var active: ActivePlay? = null

    fun onTrackStarted(
        track: Track,
        api: MusicServer?,
        durationMs: Long,
        paused: Boolean,
        preserveIfSameTrack: Boolean = false,
        preserveVersionSession: Boolean = false,
    ) {
        var nowPlayingTarget: Pair<MusicServer, Track>? = null
        synchronized(lock) {
            if (!track.isServerTrack || track.streamUrl.isNotEmpty() || api == null) {
                active = null
                return
            }
            val now = nowMs()
            val existing = active
            if (preserveVersionSession && existing != null) {
                // Seamless version switch of the same song: keep playedMs, nowPlayingSent and scrobbleSubmitted
                // intact so switching quality versions never triggers a duplicate scrobble.
                active = existing.copy(
                    track = track,
                    api = api,
                    durationMs = maxOf(existing.durationMs, durationMs.coerceAtLeast(0L)),
                    lastTickAtMs = if (!paused) now else 0L,
                )
                return
            }
            if (preserveIfSameTrack && existing != null && existing.track.key == track.key && existing.api === api) {
                existing.durationMs = maxOf(existing.durationMs, durationMs.coerceAtLeast(0L))
                if (!paused) {
                    existing.lastTickAtMs = now
                    if (!existing.nowPlayingSent) {
                        existing.nowPlayingSent = true
                        nowPlayingTarget = existing.api to existing.track
                    }
                } else {
                    existing.lastTickAtMs = 0L
                }
            } else {
                val created = ActivePlay(
                    sessionId = ++nextSessionId,
                    track = track,
                    api = api,
                    startedAtMs = now,
                    durationMs = maxOf(durationMs.coerceAtLeast(0L), track.durationMs.coerceAtLeast(0L)),
                )
                active = created
                if (!paused) {
                    created.lastTickAtMs = now
                    created.nowPlayingSent = true
                    nowPlayingTarget = created.api to created.track
                }
            }
        }
        nowPlayingTarget?.let { (targetApi, targetTrack) ->
            dispatchNowPlaying(targetApi, targetTrack)
        }
    }

    fun onPlayStateChanged(isPlaying: Boolean) {
        var nowPlayingTarget: Pair<MusicServer, Track>? = null
        synchronized(lock) {
            val cur = active ?: return
            if (!isPlaying) {
                cur.lastTickAtMs = 0L
                return
            }
            cur.lastTickAtMs = nowMs()
            if (!cur.nowPlayingSent) {
                cur.nowPlayingSent = true
                nowPlayingTarget = cur.api to cur.track
            }
        }
        nowPlayingTarget?.let { (targetApi, targetTrack) ->
            dispatchNowPlaying(targetApi, targetTrack)
        }
    }

    fun onProgressTick(
        isPlaying: Boolean,
        positionMs: Long,
        lengthMs: Long,
        scrobblePercent: Int,
    ) {
        var nowPlayingTarget: Pair<MusicServer, Track>? = null
        var scrobbleTarget: Quad? = null
        synchronized(lock) {
            val cur = active ?: return
            if (lengthMs > 0L) {
                cur.durationMs = lengthMs
            }
            if (!isPlaying) {
                cur.lastTickAtMs = 0L
                return
            }
            val now = nowMs()
            if (!cur.nowPlayingSent) {
                cur.nowPlayingSent = true
                nowPlayingTarget = cur.api to cur.track
            }
            if (cur.lastTickAtMs > 0L) {
                cur.playedMs += (now - cur.lastTickAtMs).coerceIn(0L, MAX_TICK_DELTA_MS)
            }
            cur.lastTickAtMs = now
            if (!cur.scrobbleSubmitted && scrobblePercent > 0) {
                val percent = scrobblePercent.coerceIn(1, 100)
                val duration = cur.durationMs
                val thresholdMs = if (duration > 0L) {
                    minOf((duration * percent) / 100L, FOUR_MINUTES_MS).coerceAtLeast(1L)
                } else {
                    FOUR_MINUTES_MS
                }
                if (cur.playedMs >= thresholdMs) {
                    cur.scrobbleSubmitted = true
                    scrobbleTarget = Quad(cur.api, cur.track, cur.startedAtMs, maxOf(positionMs, cur.playedMs))
                }
            }
        }
        nowPlayingTarget?.let { (targetApi, targetTrack) ->
            dispatchNowPlaying(targetApi, targetTrack)
        }
        scrobbleTarget?.let { q ->
            dispatchScrobble(q.api, q.track, q.startedAtMs, q.positionMs)
        }
    }

    fun onTrackEndedNaturally(
        positionMs: Long,
        lengthMs: Long,
        scrobblePercent: Int,
    ) {
        var scrobbleTarget: Quad? = null
        synchronized(lock) {
            val cur = active
            active = null
            if (cur == null || cur.scrobbleSubmitted || scrobblePercent <= 0) return
            val now = nowMs()
            if (cur.lastTickAtMs > 0L) {
                cur.playedMs += (now - cur.lastTickAtMs).coerceIn(0L, MAX_TICK_DELTA_MS)
            }
            val duration = lengthMs.takeIf { it > 0L } ?: cur.durationMs
            val qualified = if (duration > 0L) {
                val halfOrFourMin = minOf(duration / 2L, FOUR_MINUTES_MS).coerceAtLeast(1L)
                val nearEndMin = minOf(MIN_RESUME_END_PLAYED_MS, (duration / 2L).coerceAtLeast(1L))
                cur.playedMs >= halfOrFourMin || (positionMs >= duration - END_PROXIMITY_MS && cur.playedMs >= nearEndMin)
            } else {
                cur.playedMs >= UNKNOWN_DURATION_END_MIN_MS
            }
            if (qualified) {
                cur.scrobbleSubmitted = true
                scrobbleTarget = Quad(cur.api, cur.track, cur.startedAtMs, maxOf(positionMs, duration))
            }
        }
        scrobbleTarget?.let { q ->
            dispatchScrobble(q.api, q.track, q.startedAtMs, q.positionMs)
        }
    }

    fun onStopped() {
        synchronized(lock) {
            active = null
        }
    }

    private data class Quad(
        val api: MusicServer,
        val track: Track,
        val startedAtMs: Long,
        val positionMs: Long,
    )

    private fun dispatchNowPlaying(api: MusicServer, track: Track) {
        onDispatch {
            try {
                api.reportNowPlaying(track)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                onError("nowPlaying", track, e)
            }
        }
    }

    private fun dispatchScrobble(api: MusicServer, track: Track, startedAtMs: Long, positionMs: Long) {
        onDispatch {
            try {
                api.reportScrobble(track, startedAtMs, positionMs)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                onError("scrobble", track, e)
            }
        }
    }
}
