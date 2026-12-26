package aurora

import java.net.URLDecoder
import kotlin.test.*
import aurora.features.library.*
import aurora.features.playback.*

class OnlineLyricsTest {
    private val track = Track("D:\\private\\recording.flac", "Play & Sing", "A-B", album = "private album")
    private fun response(title: String = "play sing", artist: String = "ab", duration: String = "103.25",
                         lyrics: String = """"syncedLyrics":"[00:01]<00:01>字","plainLyrics":"plain"""") =
        """{"trackName":"$title","artistName":"$artist","duration":$duration,$lyrics}"""

    @Test fun validatesBothNamesAndDurationBeforeAcceptingWordLyrics() {
        val query = assertNotNull(LyricsLookup.from(track, 100250))
        val cue = query.select(response()).single()
        assertEquals(listOf(Word(1000, "字")), cue.words)
        assertTrue(query.select(response(title = "Play Sing live")).isEmpty())
        assertTrue(query.select(response(artist = "other")).isEmpty())
        assertTrue(query.select(response(duration = "103.251")).isEmpty())
        assertTrue(query.select(response(duration = "null")).isEmpty())
    }

    @Test fun plainResponseHasNoSeekTimeAndInstrumentalsAreIgnored() {
        val query = assertNotNull(LyricsLookup.from(track, 100250))
        assertEquals(listOf(Cue(-1, "one"), Cue(-1, "two")), query.select(response(
            lyrics = """"syncedLyrics":null,"plainLyrics":"one\ntwo"""")))
        assertTrue(query.select(response(lyrics = """"instrumental":true,"plainLyrics":"one"""")).isEmpty())
    }

    @Test fun sendsOnlyTrackMetadataAndNeverLooksUpStationsOrPaths() {
        val remote = track.copy(source = "https://private.example#user", coverId = "private cover")
        val uri = assertNotNull(LyricsLookup.from(remote, 100250)).uri("https://lyrics.example.com")
        assertEquals("https://lyrics.example.com/api/get", uri.toString().substringBefore('?'))
        assertEquals(listOf("track_name=Play & Sing", "artist_name=A-B", "duration=100.25"),
            uri.rawQuery.split('&').map { URLDecoder.decode(it, Charsets.UTF_8) })
        assertNull(LyricsLookup.from(track, 0))
        for (ineligible in listOf(track.copy(streamUrl = "https://radio.example/stream"),
            track.copy(title = track.id), track.copy(artist = "未知歌手"), track.copy(artist = " -- "),
            track.copy(title = "https://private.example/file?token=secret"))) {
            assertNull(LyricsLookup.from(ineligible, 100250))
        }
    }
}
