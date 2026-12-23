package aurora

import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.*
import aurora.features.library.*
import aurora.features.playback.*

class TrackLyricsTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun restorePreferenceForOnlyThisRecording() {
        val file = temp.newFile("session.json").toPath()
        val track = Track("88", "same", source = "A")
        val other = track.copy(source = "B")
        SessionFile(file).write(Session().withTrackLyrics(track, true))
        val restored = SessionFile(file).read()
        assertFalse(restored.onlineLyrics)
        assertTrue(track.key in restored.onlineLyricTrackKeys)
        assertFalse(other.key in restored.onlineLyricTrackKeys)
        assertFalse(track.copy(id = "89").key in restored.onlineLyricTrackKeys)
        SessionFile(file).write(restored.withTrackLyrics(track, false))
        assertTrue(SessionFile(file).read().onlineLyricTrackKeys.isEmpty())
    }

    @Test fun onlineCanReplaceExistingLyrics() = runBlocking {
        val online = listOf(Cue(100, "online"))
        assertEquals(LyricResult(online, true), resolveTrackLyrics(true, { online }) { error("unexpected") })
    }

    @Test fun noOnlineRequestByDefaultAndOriginalSurvivesFailure() = runBlocking {
        var requests = 0
        val local = listOf(Cue(10, "original"))
        assertEquals(local, resolveTrackLyrics(false, { requests++; emptyList() }) { local }.cues)
        assertEquals(0, requests)
        assertEquals(LyricResult(local, false), resolveTrackLyrics(true, { error("offline") }) { local })
        assertEquals(local, resolveTrackLyrics(true, { emptyList() }) { local }.cues)
    }
}
