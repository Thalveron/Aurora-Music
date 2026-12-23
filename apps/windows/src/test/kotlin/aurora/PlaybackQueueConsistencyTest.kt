package aurora

import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.playback.*

class PlaybackQueueConsistencyTest {
    private fun track(i: Int) = Track(
        id = "track-$i",
        title = "Song $i",
        artist = "Artist $i",
        album = "Album 1",
        durationMs = 180_000L,
        source = "srv",
    )

    @Test
    fun resolveQueueIndexPrioritizesTrackKeyOverStaleIndex() {
        val dir = Files.createTempDirectory("aurora-queue-test-")
        val desk = Desk(SessionFile(dir.resolve("session.json")))
        try {
            val songs = (0..5).map(::track)
            desk.update(desk.session.copy(queue = songs, index = 0))
            assertEquals(3, desk.resolveQueueIndex(index = 1, trackKey = songs[3].key))
            assertEquals(4, desk.resolveQueueIndex(index = 4, trackKey = songs[4].key))
            assertNull(desk.resolveQueueIndex(index = 2, trackKey = "srv|missing"))
        } finally {
            desk.close()
            dir.toFile().deleteRecursively()
        }
    }

    @Test
    fun shuffleMaterializesQueueOrderPreservesCurrentAndRestores() {
        val dir = Files.createTempDirectory("aurora-shuffle-test-")
        val desk = Desk(SessionFile(dir.resolve("session.json")))
        try {
            val songs = (0..11).map(::track)
            desk.update(desk.session.copy(queue = songs, index = 4, shuffle = false))
            val playingKey = songs[4].key

            desk.setShuffle(true)
            assertTrue(desk.session.shuffle)
            assertEquals(0, desk.session.index)
            assertEquals(playingKey, desk.track?.key)
            assertEquals(songs.map { it.key }.toSet(), desk.session.queue.map { it.key }.toSet())

            val targetNext = songs[9]
            desk.playNext(targetNext)
            assertEquals(0, desk.session.index)
            assertEquals(playingKey, desk.track?.key)
            assertEquals(targetNext.key, desk.session.queue[1].key)

            desk.setShuffle(false)
            assertFalse(desk.session.shuffle)
            assertEquals(playingKey, desk.track?.key)
            assertEquals(songs.map { it.key }, desk.session.queue.map { it.key })
            assertEquals(4, desk.session.index)
        } finally {
            desk.close()
            dir.toFile().deleteRecursively()
        }
    }

    @Test
    fun moveAndRemoveKeepCurrentTrackAligned() {
        val dir = Files.createTempDirectory("aurora-move-test-")
        val desk = Desk(SessionFile(dir.resolve("session.json")))
        try {
            val songs = (0..4).map(::track)
            desk.update(desk.session.copy(queue = songs, index = 2))
            val currentKey = songs[2].key

            desk.move(4, 0)
            assertEquals(currentKey, desk.track?.key)
            assertEquals(3, desk.session.index)

            desk.remove(0)
            assertEquals(currentKey, desk.track?.key)
            assertEquals(2, desk.session.index)
        } finally {
            desk.close()
            dir.toFile().deleteRecursively()
        }
    }
}
