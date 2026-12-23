package aurora

import org.junit.Rule
import org.junit.rules.TemporaryFolder
import java.io.File
import kotlin.test.*
import aurora.core.audio.*
import aurora.features.library.*
import aurora.features.playback.*

class StopAfterCurrentTest {
    @get:Rule val temp = TemporaryFolder()

    private class FakeAudioEngine : AudioEngine {
        override val capabilities = AudioEngines.mpvCapabilities
        override var state: PlaybackState = PlaybackState.PLAYING
        override var time: Long = 12_000L
        override var length: Long = 180_000L
        override var seekable: Boolean = true
        var pausedFlag: Boolean = false
        var nextArmed: String? = "initial-next.flac"
        var pauseCalls: Int = 0

        override fun play(mrl: String) {
            state = PlaybackState.PLAYING
            pausedFlag = false
        }

        override fun pause(paused: Boolean) {
            pauseCalls++
            pausedFlag = paused
            state = if (paused) PlaybackState.PAUSED else PlaybackState.PLAYING
        }

        override fun seek(ms: Long) {
            time = ms
        }

        override fun setNext(mrl: String?) {
            nextArmed = mrl
        }

        override fun stop() {
            state = PlaybackState.STOPPED
        }

        override fun volume(percent: Int) = Unit
        override fun syncStartupVolume() = Unit
        override fun close() = Unit
    }

    private fun attachLoadedPlayer(desk: Desk, engine: AudioEngine) {
        val playerField = Desk::class.java.getDeclaredField("player")
        playerField.isAccessible = true
        playerField.set(desk, engine)

        val loadedField = Desk::class.java.getDeclaredField("loaded")
        loadedField.isAccessible = true
        loadedField.setBoolean(desk, true)

        desk.playing = true
        desk.position = 12_000L
        desk.length = 180_000L
        desk.seekable = true
    }

    @Test fun stopAfterCurrentAllowsMidTrackPauseResumeStopsOnEndedAndReplaysManually() {
        val song1File = File(temp.root, "song1.flac").apply { writeBytes(ByteArray(32)) }
        val song2File = File(temp.root, "song2.flac").apply { writeBytes(ByteArray(32)) }
        val track1 = Track(song1File.absolutePath, "Song One", "Artist A", durationMs = 180_000L)
        val track2 = Track(song2File.absolutePath, "Song Two", "Artist B", durationMs = 200_000L)

        val sessionFile = SessionFile(temp.root.resolve("session.json").toPath())
        sessionFile.write(Session(queue = listOf(track1, track2), index = 0, crossfadeEnabled = false, loop = Loop.ALL))

        val desk = Desk(sessionFile)
        val fake = FakeAudioEngine()
        attachLoadedPlayer(desk, fake)

        // 1. Enable stopAfterCurrent -> disarms gapless next track
        desk.setStopAfterCurrent(true)
        assertTrue(desk.stopAfterCurrent)
        assertNull(fake.nextArmed, "gapless next track must be disarmed when stopAfterCurrent is enabled")

        // 2. Mid-track pause via toggle() works normally and preserves stopAfterCurrent
        desk.toggle()
        assertFalse(desk.playing, "toggle() must pause playback while stopAfterCurrent is active")
        assertTrue(fake.pausedFlag)
        assertTrue(desk.stopAfterCurrent, "user pause must not cancel stopAfterCurrent")

        // 3. Dedicated pause() while already paused is idempotent and never resumes
        desk.pause()
        assertFalse(desk.playing, "pause() while paused must remain paused")

        // 4. Mid-track resume via toggle() works normally
        desk.toggle()
        assertTrue(desk.playing, "toggle() must resume playback normally while stopAfterCurrent is active")
        assertFalse(fake.pausedFlag)
        assertTrue(desk.stopAfterCurrent)

        // 5. Natural track end stops playback, resets stopAfterCurrent, and does NOT advance to track2
        fake.state = PlaybackState.ENDED
        desk.tick()
        assertFalse(desk.playing, "playback must stop on natural ENDED when stopAfterCurrent is active")
        assertFalse(desk.isLoaded, "loaded must reset after natural stop")
        assertFalse(desk.stopAfterCurrent, "stopAfterCurrent must auto-reset after triggering")
        assertEquals(1, desk.stopAfterCurrentSeq, "stopAfterCurrentSeq must increment on natural trigger")
        assertEquals(0, desk.session.index, "queue index must stay on current track and not advance to next")
        assertEquals(track1.key, desk.track?.key, "current track must remain track1")
        assertEquals(0L, desk.position, "position must reset to 0 so manual play restarts cleanly")

        // 6. Manual play after natural stop starts playback cleanly
        desk.toggle()
        assertTrue(desk.playing, "manual toggle() after stopAfterCurrent stop must start playing")
        assertEquals(0, desk.session.index)

        // 7. Pause while track is still opening (!loaded && playing) pauses cleanly instead of restarting
        desk.pause()
        assertFalse(desk.playing, "pause() while opening must pause cleanly")

        desk.close()
    }
}
