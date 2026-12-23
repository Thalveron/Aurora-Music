package aurora.features.library

/** What a sync pass should do for one playlist of one account. */
internal enum class SyncAction { PULL, PUSH, CONFLICT, SKIP }

/**
 * Merge decision for a single playlist. The server reports a `changed` timestamp and the
 * client keeps the time of its own last write, so the newer side wins and a genuine
 * two-sided edit is reported as a conflict instead of silently overwriting either side.
 */
internal fun decideSync(
    localDirty: Boolean,
    localUpdatedAt: Long,
    serverChanged: Long,
    lastSyncedAt: Long,
): SyncAction {
    val localChangedSinceSync = localDirty && localUpdatedAt > lastSyncedAt
    val serverChangedSinceSync = serverChanged > lastSyncedAt
    return when {
        !localChangedSinceSync && !serverChangedSinceSync -> SyncAction.SKIP
        serverChangedSinceSync && !localChangedSinceSync -> SyncAction.PULL
        localChangedSinceSync && !serverChangedSinceSync -> SyncAction.PUSH
        else -> SyncAction.CONFLICT
    }
}

/** State of one server playlist mirrored locally; persisted with the session. */
@kotlinx.serialization.Serializable
data class SyncedPlaylist(
    val accountKey: String,
    val serverId: String,
    val owner: String,
    val name: String,
    val changed: Long,
    val updatedAt: Long,
    val lastSyncedAt: Long = 0,
    val dirty: Boolean = false,
) {
    val key get() = "$accountKey#$serverId"
}
/** Applies one pulled server playlist to the mirror list, replacing its previous state. */
internal fun upsertMirror(mirror: List<SyncedPlaylist>, entry: SyncedPlaylist): List<SyncedPlaylist> =
    mirror.filterNot { it.key == entry.key } + entry

/** Drops mirrors whose playlist no longer exists on the server for that account. */
internal fun pruneMirror(mirror: List<SyncedPlaylist>, accountKey: String, liveIds: Set<String>): List<SyncedPlaylist> =
    mirror.filterNot { it.accountKey == accountKey && it.serverId !in liveIds }