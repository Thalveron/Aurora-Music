package aurora

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.playback.*

class SongColumnStatsTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun formatAndPlaybackSourceAreResolvedPerTrack() {
        val local = Track(temp.root.resolve("Song.FLAC").absolutePath, "Local", "A")
        val server = Track("s1", "Remote", "A", source = "https://server#acct", format = "MP3", playCount = 12)
        val file = SessionFile(temp.root.resolve("columns.json").toPath())
        file.write(Session(
            library = listOf(local), queue = listOf(local, server),
            counts = mapOf(local.key to 4, server.key to 99),
        ))
        val d = Desk(file)
        assertEquals("FLAC", d.formatOf(local))
        assertEquals(4, d.playStat(local).count)
        assertFalse(d.playStat(local).server)
        assertEquals("MP3", d.formatOf(server))
        assertEquals(12, d.playStat(server).count)
        assertTrue(d.playStat(server).server, "server count must win over the local fallback")
    }

    @Test fun hiddenColumnsPersistInSession() {
        val file = SessionFile(temp.root.resolve("hidden.json").toPath())
        file.write(Session())
        val d = Desk(file)
        d.toggleSongColumn("format")
        d.toggleSongColumn("plays")
        assertTrue("format" in d.session.hiddenSongColumns)
        assertTrue("plays" in d.session.hiddenSongColumns)
        assertEquals(d.session.hiddenSongColumns, file.read().hiddenSongColumns)
    }
}
