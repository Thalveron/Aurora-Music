package aurora

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/** Unified library: local and server copies of one song are linked, de-duplicated and resolved. */
class UnifiedLibraryTest {
    @get:Rule val temp = TemporaryFolder()

    private fun desk() = Desk(SessionFile(temp.root.resolve("session.json").toPath()))

    private val api = Subsonic("https://music.example", "user", "pass")
    private val remote = Track(id = "77", title = "星月神话", artist = "金莎", album = "星月神话", source = api.source)

    @Test fun localFileWinsOverServerCopy() {
        val file = temp.newFile("song.mp3").apply { writeText("audio") }
        val local = Track(id = file.absolutePath, title = "星月神话", artist = "金莎")
        val d = desk()
        d.update(d.session.copy(library = listOf(local)))
        d.rememberRemote(listOf(ServerSong(remote, false)))

        assertEquals(local.id, d.resolve(remote).id, "playing the server copy should use the local file")
        assertEquals(listOf(local), d.allSongs(), "the same song must appear once")
    }

    @Test fun missingLocalFileFallsBackToServer() {
        val local = Track(id = temp.root.resolve("gone.mp3").absolutePath, title = "星月神话", artist = "金莎")
        val d = desk()
        d.server = api
        d.update(d.session.copy(library = listOf(local)))
        d.rememberRemote(listOf(ServerSong(remote, false)))

        assertEquals(remote.key, d.resolve(local).key, "a missing local file should play the server copy")
    }

    @Test fun offlineHidesRemoteTracksButKeepsRecords() {
        val local = Track(id = temp.newFile("a.mp3").apply { writeText("x") }.absolutePath, title = "本地歌", artist = "歌手")
        val d = desk()
        d.update(d.session.copy(library = listOf(local), favorites = listOf(local, remote)))
        d.rememberRemote(listOf(ServerSong(remote, false)))

        assertEquals(listOf(local), d.allSongs(), "server tracks are unavailable while offline")
        assertEquals(2, d.session.favorites.size, "favourites keep the offline record")
    }

    @Test fun favouritesAndPlaylistsAreLinkedBySongNotBySource() {
        val file = temp.newFile("b.mp3").apply { writeText("x") }
        val local = Track(id = file.absolutePath, title = "星月神话", artist = "金莎")
        val d = desk()
        d.update(d.session.copy(library = listOf(local)))
        d.rememberRemote(listOf(ServerSong(remote, false)))

        d.favorite(remote)
        assertTrue(d.isFavorite(local), "favouriting one copy marks both")
        d.favorite(local)
        assertFalse(d.isFavorite(remote), "un-favouriting removes the whole song")
        assertTrue(d.session.favorites.isEmpty())

        d.playlist("混合", listOf(local, remote))
        assertEquals(1, d.session.playlists["混合"]?.size, "a playlist holds one entry per song")
    }

    @Test fun eachAccountOnlyExposesItsOwnTracks() {
        val a = Subsonic("https://a.example", "u1", "p")
        val b = Subsonic("https://b.example", "u2", "p")
        val fromA = Track("1", "一号歌", "甲", source = a.source)
        val fromB = Track("2", "二号歌", "乙", source = b.source)
        val d = desk()
        d.connections = mapOf(a.source to a, b.source to b)
        d.rememberRemote(listOf(ServerSong(fromA, false), ServerSong(fromB, false)))
        assertEquals(2, d.allSongs().size, "both accounts contribute tracks")

        // Disabling one account hides exactly its tracks and keeps the other ones playable.
        d.connections = mapOf(a.source to a)
        assertEquals(listOf(fromA), d.allSongs())
        assertFalse(d.playable(fromB))
        assertTrue(d.playable(fromA))
    }

    @Test fun sameSongOnTwoServersIsMergedButKeepsItsSource() {
        val a = Subsonic("https://a.example", "u1", "p")
        val b = Subsonic("https://b.example", "u2", "p")
        val onA = Track("1", "同一首歌", "同一人", source = a.source)
        val onB = Track("2", "同一首歌", "同一人", source = b.source)
        val d = desk()
        d.connections = mapOf(a.source to a, b.source to b)
        d.rememberRemote(listOf(ServerSong(onA, false), ServerSong(onB, false)))
        assertEquals(1, d.allSongs().size, "one row per song across servers")
        assertEquals(a.source, d.allSongs().first().source, "the first connected server wins")
    }

    @Test fun favouritesAreSeparatedPerAccount() {
        val a = Subsonic("https://a.example", "u1", "p")
        val b = Subsonic("https://b.example", "u2", "p")
        val local = Track(id = temp.newFile("loc.mp3").apply { writeText("x") }.absolutePath, title = "本地歌", artist = "本")
        val fromA = Track("1", "甲歌", "甲", source = a.source)
        val fromB = Track("2", "乙歌", "乙", source = b.source)
        val d = desk()
        d.connections = mapOf(a.source to a, b.source to b)
        d.rememberRemote(listOf(ServerSong(fromA, false), ServerSong(fromB, false)))
        d.update(d.session.copy(library = listOf(local), favorites = listOf(local, fromA, fromB)))

        assertEquals(3, d.favoritesIn(null).size, "all accounts together")
        assertEquals(listOf(local), d.favoritesIn(""), "local bucket holds only local files")
        assertEquals(listOf(fromA), d.favoritesIn(a.source))
        assertEquals(listOf(fromB), d.favoritesIn(b.source))

        // Disabling an account hides its favourites but keeps the record.
        d.connections = mapOf(a.source to a)
        assertEquals(2, d.favoritesIn(null).size)
        assertEquals(3, d.session.favorites.size)
    }}
