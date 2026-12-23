package aurora

import org.junit.Test
import kotlin.test.assertEquals
import aurora.features.library.*

/** The merge matrix that decides whether a playlist edit is pulled, pushed, skipped or conflicts. */
class PlaylistSyncTest {
    @Test fun untouchedOnBothSidesIsSkipped() {
        assertEquals(SyncAction.SKIP, decideSync(localDirty = false, localUpdatedAt = 0, serverChanged = 100, lastSyncedAt = 100))
    }

    @Test fun serverOnlyChangeIsPulled() {
        assertEquals(SyncAction.PULL, decideSync(localDirty = false, localUpdatedAt = 0, serverChanged = 200, lastSyncedAt = 100))
    }

    @Test fun localOnlyChangeIsPushed() {
        assertEquals(SyncAction.PUSH, decideSync(localDirty = true, localUpdatedAt = 200, serverChanged = 100, lastSyncedAt = 100))
    }

    @Test fun bothSidesChangedIsAConflict() {
        assertEquals(SyncAction.CONFLICT, decideSync(localDirty = true, localUpdatedAt = 200, serverChanged = 300, lastSyncedAt = 100))
    }

    @Test fun staleLocalEditWithoutDirtyFlagIsNotPushed() {
        assertEquals(SyncAction.SKIP, decideSync(localDirty = false, localUpdatedAt = 500, serverChanged = 100, lastSyncedAt = 100))
    }

    @Test fun syncedPlaylistKeySeparatesAccounts() {
        val a = SyncedPlaylist("https://a#u1", "pl1", "u1", "混合", 1, 1)
        val b = SyncedPlaylist("https://b#u2", "pl1", "u2", "混合", 1, 1)
        assertEquals(false, a.key == b.key, "same server playlist id on two accounts must not collide")
    }

    @Test fun mirrorKeepsOneEntryPerPlaylist() {
        val first = SyncedPlaylist("a#u", "pl1", "u", "第一版", 10, 10)
        val updated = first.copy(name = "改名后", changed = 20, updatedAt = 20)
        val mirror = upsertMirror(listOf(first), updated)
        assertEquals(1, mirror.size)
        assertEquals("改名后", mirror.single().name)
    }

    @Test fun pruneOnlyRemovesDeletedPlaylistsOfThatAccount() {
        val mine = SyncedPlaylist("a#u", "pl1", "u", "我的", 1, 1)
        val alsoMine = SyncedPlaylist("a#u", "pl2", "u", "也我的", 1, 1)
        val other = SyncedPlaylist("b#v", "pl1", "v", "别人的", 1, 1)
        val pruned = pruneMirror(listOf(mine, alsoMine, other), "a#u", setOf("pl2"))
        assertEquals(setOf(alsoMine.key, other.key), pruned.map { it.key }.toSet())
    }
}
