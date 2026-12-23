package aurora

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*

/**
 * Parsing tests built from the shapes the real servers return. These are the cases the old
 * regex scraping got wrong: nested objects (Plex Media/Part), nested arrays (Emby plugins)
 * and arrays of strings (Jellyfin Artists).
 */
class JsonParsingTest {

    private val jellyfinItems = """
        {"Items":[
          {"Id":"a1","Name":"晴天","Album":"叶惠美","AlbumArtist":"周杰伦","AlbumId":"alb1",
           "IndexNumber":3,"ParentIndexNumber":1,"Path":"/music/周杰伦/叶惠美/03 晴天.flac",
           "ImageTags":{"Primary":"tag1"},"MediaSources":[{"Id":"ms1","Path":"/music/x.flac"}]},
          {"Id":"a2","Name":"以父之名","Album":"叶惠美",
           "Artists":["周杰伦"],"IndexNumber":1,
           "Path":"/music/周杰伦/叶惠美/01 以父之名.mp3"}
        ],"TotalRecordCount":2}
    """.trimIndent()

    @Test
    fun jellyfinItemsAreParsed() {
        val songs = Jellyfin("http://127.0.0.1:8096", "token").songsFrom(jellyfinItems)
        assertEquals(2, songs.size)
        val first = songs.first().track
        assertEquals("晴天", first.title)
        assertEquals("叶惠美", first.album)
        assertEquals("周杰伦", first.artist)
        assertEquals(3, first.number)
        assertEquals("flac", songs.first().suffix)
    }

    @Test
    fun jellyfinFallsBackToArtistsArray() {
        val songs = Jellyfin("http://127.0.0.1:8096", "token").songsFrom(jellyfinItems)
        val second = songs[1].track
        assertEquals("周杰伦", second.artist, "Artists[0] should be used when AlbumArtist is absent")
        assertEquals("mp3", songs[1].suffix)
    }

    private val plexTracks = """
        {"MediaContainer":{"size":2,"Metadata":[
          {"ratingKey":"100","key":"/library/metadata/100","title":"夜曲",
           "grandparentTitle":"周杰伦","parentTitle":"十一月的萧邦","index":1,"parentIndex":1,
           "container":"flac",
           "Media":[{"id":7,"Part":[{"id":555,"key":"/library/parts/555/file.flac"}]}]},
          {"ratingKey":"101","title":"发如雪","parentTitle":"十一月的萧邦","index":2,"container":"mp3",
           "Media":[{"Part":[{"id":556}]}]}
        ]}}
    """.trimIndent()

    @Test
    fun plexTracksUseTheNestedPartId() {
        val songs = Plex("http://127.0.0.1:32400", "token").parseTracks(plexTracks)
        assertEquals(2, songs.size)
        assertEquals("555", songs[0].track.id, "the part id is what /library/parts streams")
        assertEquals("556", songs[1].track.id)
        assertEquals("夜曲", songs[0].track.title)
        assertEquals("周杰伦", songs[0].track.artist)
        assertEquals("十一月的萧邦", songs[0].track.album)
    }

    @Test
    fun plexFallsBackToRatingKeyWhenNoPartExists() {
        val body = """{"MediaContainer":{"Metadata":[{"ratingKey":"42","title":"x"}]}}"""
        val songs = Plex("http://127.0.0.1:32400", "token").parseTracks(body)
        assertEquals("42", songs.single().track.id)
    }

    private val embyInfo = """
        {"SystemUpdateLevel":"Release","HasPendingRestart":true,
         "CompletedInstallations":[
           {"Id":"1","Name":"Backup & Restore","Version":"1.8.9.0"},
           {"Id":"2","Name":"Cinema Intros","Version":"1.0.56.0"}],
         "ServerName":"40b57d287523","Version":"4.10.2.0","Id":"abc"}
    """.trimIndent()

    @Test
    fun serverVersionIsTheRootOneNotAPluginVersion() {
        val version = JsonDoc.obj(embyInfo)?.str("Version").orEmpty()
        assertEquals("4.10.2.0", version, "plugin versions must not win")
    }

    @Test
    fun malformedJsonDoesNotThrow() {
        assertTrue(JsonDoc.obj("not json at all") == null)
        assertTrue(JsonDoc.obj("") == null)
    }
}
