package aurora

import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.playback.*

class LostSongsTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun offlineServerRecordsAreNotClassifiedAsMissing() = runBlocking {
        val account = Account(address = "https://offline.example", user = "u")
        val remote = Track("remote-1", "Remote", "Artist", source = account.key)
        val local = Track(temp.root.resolve("gone.mp3").absolutePath, "Gone", "Artist")
        val file = SessionFile(temp.root.resolve("session.json").toPath())
        file.write(Session(accounts = listOf(account), library = listOf(local), queue = listOf(local, remote)))
        val d = Desk(file)
        val scan = d.scanLostSongs()
        assertEquals(listOf(local.key), scan.missing.map { it.key })
        assertEquals(listOf(remote.key), scan.inaccessible.map { it.key })
        d.purgeLostSongs(scan)
        assertTrue(d.session.library.orEmpty().isEmpty())
        assertTrue(d.session.queue.any { it.key == remote.key }, "offline server records must not be purged")
    }

    @Test fun removedAccountRecordsCanBeCleanedWithoutTouchingFiles() = runBlocking {
        val file = SessionFile(temp.root.resolve("session2.json").toPath())
        val missing = Track("remote-2", "Orphan", "Artist", source = "https://removed.example#u")
        file.write(Session(queue = listOf(missing)))
        val d = Desk(file)
        val scan = d.scanLostSongs()
        assertEquals(listOf(missing.key), scan.missing.map { it.key })
        d.purgeLostSongs(scan)
        assertTrue(d.session.queue.isEmpty())
    }
}
