package aurora

import java.nio.file.Files
import java.util.concurrent.atomic.AtomicLong
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

class RecentHistoryTest {
    private fun createDesk(): Desk {
        val dir = Files.createTempDirectory("aurora-recent-history-")
        val desk = Desk(SessionFile(dir.resolve("session.json")))
        return desk
    }

    @Test fun allFourSourcesWriteLocalRecentPlaysAfterThreeSecondsWithoutLeakingScrobble() {
        val desk = createDesk()
        try {
            var now = 1_770_000_000_000L
            val localTrack = Track("C:/Music/rain.flac", "Local Song", "Local Artist", "Local Album", durationMs = 240_000L)
            val serverTrack = Track("srv-1", "Server Song", "Server Artist", "Server Album", source = "https://nav.example#u", coverId = "c-1", durationMs = 210_000L)
            val pluginTrack = Track("plug-1", "Online Song", "Online Artist", "Online Album", source = "plugin:demo", artworkUrl = "https://img.example/1.jpg", durationMs = 195_000L, pluginName = "Demo")
            val radioTrack = Track("rad-1", "Night FM", "Chill, Ambient", "https://night.fm", source = "radio-browser", streamUrl = "https://stream.night.fm/live", artworkUrl = "https://night.fm/logo.png", durationMs = 0L)

            assertEquals(TrackSourceKind.LOCAL, localTrack.sourceKind)
            assertEquals(TrackSourceKind.SERVER, serverTrack.sourceKind)
            assertEquals(TrackSourceKind.PLUGIN, pluginTrack.sourceKind)
            assertEquals(TrackSourceKind.RADIO, radioTrack.sourceKind)

            // 1. Local track: paused time does not count; < 3s does not record; >= 3s records immediately.
            desk.beginLocalRecord(localTrack, localTrack.durationMs, paused = true, preserveVersionSession = false, nowMs = now)
            now += 10_000L
            desk.tickLocalRecord(isPlaying = false, lengthMs = localTrack.durationMs, nowMs = now)
            assertTrue(desk.session.history.isEmpty(), "Paused track must not record to recent plays")

            desk.onLocalRecordPlayStateChanged(isPlaying = true, nowMs = now)
            now += 1_500L
            desk.tickLocalRecord(isPlaying = true, lengthMs = localTrack.durationMs, nowMs = now)
            assertTrue(desk.session.history.isEmpty(), "Track played < 3s must not record yet")

            now += 1_500L
            desk.tickLocalRecord(isPlaying = true, lengthMs = localTrack.durationMs, nowMs = now)
            assertEquals(listOf(localTrack.key), desk.session.history.map { it.key })
            assertEquals(now, desk.session.historyPlayedAt[localTrack.key])
            assertTrue(desk.session.playEvents.isEmpty(), "3s recent history must not prematurely bump listening stats")

            // 2. Server track records after 3s of playback.
            now += 5_000L
            desk.beginLocalRecord(serverTrack, serverTrack.durationMs, paused = false, preserveVersionSession = false, nowMs = now)
            repeat(3) {
                now += 1_000L
                desk.tickLocalRecord(isPlaying = true, lengthMs = serverTrack.durationMs, nowMs = now)
            }
            assertEquals(listOf(serverTrack.key, localTrack.key), desk.session.history.map { it.key })
            assertEquals(now, desk.session.historyPlayedAt[serverTrack.key])

            // 3. Online plugin track records after 3s with artwork & pluginName preserved.
            now += 5_000L
            desk.beginLocalRecord(pluginTrack, pluginTrack.durationMs, paused = false, preserveVersionSession = false, nowMs = now)
            repeat(3) {
                now += 1_000L
                desk.tickLocalRecord(isPlaying = true, lengthMs = pluginTrack.durationMs, nowMs = now)
            }
            assertEquals(pluginTrack.key, desk.session.history.first().key)
            assertEquals("Demo", desk.session.history.first().pluginName)
            assertEquals("https://img.example/1.jpg", desk.session.history.first().artworkUrl)

            // 4. Radio live stream (duration=0) records after 3s without waiting for end or 4-min threshold.
            now += 5_000L
            val revBeforeRadio = desk.historyRevision.get()
            desk.beginLocalRecord(radioTrack, 0L, paused = false, preserveVersionSession = false, nowMs = now)
            repeat(3) {
                now += 1_000L
                desk.tickLocalRecord(isPlaying = true, lengthMs = 0L, nowMs = now)
            }
            val radioFirstRecordedAt = now
            assertEquals(radioTrack.key, desk.session.history.first().key)
            assertEquals(radioFirstRecordedAt, desk.session.historyPlayedAt[radioTrack.key])
            assertEquals(revBeforeRadio + 1, desk.historyRevision.get())
            assertEquals(4, desk.session.history.size)

            // Rapid re-tuning to the same radio station within 30s is debounced (no duplicate churn).
            now += 5_000L
            desk.beginLocalRecord(radioTrack, 0L, paused = false, preserveVersionSession = false, nowMs = now)
            repeat(3) {
                now += 1_000L
                desk.tickLocalRecord(isPlaying = true, lengthMs = 0L, nowMs = now)
            }
            assertEquals(radioFirstRecordedAt, desk.session.historyPlayedAt[radioTrack.key], "Same radio station within debounce window must not overwrite timestamp")
            assertEquals(revBeforeRadio + 1, desk.historyRevision.get())

            // Rapid channel-surfing to another station for only 2s must not spam recent plays.
            val surfedRadio = radioTrack.copy(id = "rad-2", title = "Surfed FM", streamUrl = "https://stream.surfed.fm/live")
            now += 2_000L
            desk.beginLocalRecord(surfedRadio, 0L, paused = false, preserveVersionSession = false, nowMs = now)
            repeat(2) {
                now += 1_000L
                desk.tickLocalRecord(isPlaying = true, lengthMs = 0L, nowMs = now)
            }
            assertFalse(desk.session.history.any { it.key == surfedRadio.key }, "Channel-surfing < 3s must not record")

            // After debounce window (> 30s), re-tuning updates timestamp cleanly.
            now += Desk.RADIO_RECENT_DEBOUNCE_MS + 1_000L
            desk.beginLocalRecord(radioTrack, 0L, paused = false, preserveVersionSession = false, nowMs = now)
            repeat(3) {
                now += 1_000L
                desk.tickLocalRecord(isPlaying = true, lengthMs = 0L, nowMs = now)
            }
            assertEquals(now, desk.session.historyPlayedAt[radioTrack.key])
            assertEquals(revBeforeRadio + 2, desk.historyRevision.get())

            // Verify PlaybackScrobbler still strictly ignores local, plugin, and radio tracks.
            val scrobbleCalls = mutableListOf<String>()
            val fakeClock = AtomicLong(now)
            val fakeApi = object : MusicServer {
                override val source = "https://nav.example#u"
                override fun ping() = Unit
                override fun capabilities() = Capabilities("1.16.1", true, true, true, true, "")
                override fun streamTarget(track: Track) = ServerStreamTarget("https://nav.example/stream/${track.id}")
                override fun reportNowPlaying(track: Track) { scrobbleCalls += "np:${track.id}" }
                override fun reportScrobble(track: Track, startedAtMs: Long, positionMs: Long) { scrobbleCalls += "sub:${track.id}" }
            }
            val scrobbler = PlaybackScrobbler(nowMs = { fakeClock.get() }, onDispatch = { it() })
            scrobbler.onTrackStarted(localTrack, fakeApi, localTrack.durationMs, paused = false)
            scrobbler.onTrackStarted(pluginTrack, fakeApi, pluginTrack.durationMs, paused = false)
            scrobbler.onTrackStarted(radioTrack, fakeApi, 0L, paused = false)
            assertTrue(scrobbleCalls.isEmpty(), "Local, plugin, and radio tracks must never scrobble to server")
        } finally {
            desk.close()
        }
    }

    @Test fun shortTrackFinishingNaturallyAndClearHistoryWork() {
        val desk = createDesk()
        try {
            var now = 1_770_000_100_000L
            val jingle = Track("C:/Music/jingle.wav", "Jingle", "Studio", durationMs = 1_800L)
            desk.beginLocalRecord(jingle, 1_800L, paused = false, preserveVersionSession = false, nowMs = now)
            now += 1_500L
            desk.tickLocalRecord(isPlaying = true, lengthMs = 1_800L, nowMs = now)
            assertTrue(desk.session.history.isEmpty())

            now += 300L
            desk.finishLocalRecordNaturally(positionMs = 1_800L, lengthMs = 1_800L, nowMs = now)
            assertEquals(listOf(jingle.key), desk.session.history.map { it.key })

            val revBeforeClear = desk.historyRevision.get()
            desk.clearHistory()
            assertTrue(desk.session.history.isEmpty())
            assertTrue(desk.session.historyPlayedAt.isEmpty())
            assertEquals(revBeforeClear + 1, desk.historyRevision.get())
        } finally {
            desk.close()
        }
    }
}
