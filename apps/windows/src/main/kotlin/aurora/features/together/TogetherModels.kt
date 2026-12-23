package aurora.features.together

import kotlinx.serialization.Serializable
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/** Permissions are checked by the creator, never only by hiding UI. */
enum class TogetherPermission {
    VIEW_QUEUE,
    DOWNLOAD,
    INVITE,
    ADD_SONG,
    CONTROL,
    JOIN,
}

@Serializable
data class TogetherSettings(
    val roomName: String = "",
    val maxMembers: Int = 8,
    val discoverable: Boolean = true,
    val requireApproval: Boolean = true,
    val queueVisible: Boolean = true,
    val downloadAllowed: Boolean = false,
    val memberInvite: Boolean = false,
    val memberAddSongs: Boolean = false,
    val memberControl: Boolean = false,
    val memberChangeSong: Boolean = true,
    val memberPause: Boolean = true,
    val memberRepeat: Boolean = true,
    val memberShuffle: Boolean = true,
    val memberSequential: Boolean = true,
    val allowNewMembers: Boolean = true,
) {
    fun normalized(deviceName: String): TogetherSettings = copy(
        roomName = roomName.trim().ifBlank { deviceName.trim().ifBlank { "Aurora Music" } }.take(64),
        maxMembers = maxMembers.coerceIn(2, MAX_MEMBERS),
    )

    fun allows(permission: TogetherPermission, creator: Boolean): Boolean {
        if (creator) return true
        return when (permission) {
            TogetherPermission.JOIN -> allowNewMembers
            TogetherPermission.VIEW_QUEUE -> queueVisible
            TogetherPermission.DOWNLOAD -> downloadAllowed
            TogetherPermission.INVITE -> memberInvite
            TogetherPermission.ADD_SONG -> memberAddSongs
            TogetherPermission.CONTROL -> memberControl
        }
    }

    companion object {
        const val MAX_MEMBERS = 8

        fun defaults(deviceName: String): TogetherSettings =
            TogetherSettings(roomName = deviceName.trim().ifBlank { "Aurora Music" }).normalized(deviceName)
    }
}

enum class TogetherPlatform(val wire: String) {
    WINDOWS("windows"),
    ANDROID_TV("android-tv"),
    ANDROID("android"),
    IOS("ios"),
    UNKNOWN("unknown");

    companion object {
        fun from(value: String?): TogetherPlatform =
            entries.firstOrNull { it.wire == value } ?: UNKNOWN
    }
}

@Serializable
data class TogetherDevice(
    val deviceId: String,
    val name: String,
    val platform: String = TogetherPlatform.UNKNOWN.wire,
) {
    fun platformValue(): TogetherPlatform = TogetherPlatform.from(platform)
}

enum class TogetherMemberStatus(val wire: String) {
    ONLINE("online"),
    BUFFERING("buffering"),
    SYNCING("syncing"),
    RECONNECTING("reconnecting"),
    WAITING("waiting"),
    REMOVED("removed"),
}

@Serializable
data class TogetherMemberView(
    val memberId: String,
    val device: TogetherDevice,
    val creator: Boolean = false,
    val status: String = TogetherMemberStatus.ONLINE.wire,
    val listening: Boolean = true,
    val joinedAt: Long = System.currentTimeMillis(),
)

@Serializable
data class TogetherTrack(
    /** Opaque creator-side key; never a server URL or credential. */
    val key: String,
    val title: String,
    val artist: String = "",
    val album: String = "",
    val durationMs: Long = 0,
    val format: String = "",
    val bitrateKbps: Int = 0,
    val sampleRate: Int = 0,
    val bits: Int = 0,
    val coverKey: String = "",
) {
    fun safe(): TogetherTrack = copy(
        key = key.take(256),
        title = title.take(512),
        artist = artist.take(512),
        album = album.take(512),
        format = format.take(32),
    )
}

@Serializable
data class TogetherPlayback(
    val track: TogetherTrack? = null,
    val index: Int = 0,
    val positionMs: Long = 0,
    val durationMs: Long = 0,
    val playing: Boolean = false,
    val loop: String = "off",
    val shuffle: Boolean = false,
    val queueRevision: Long = 0,
    val serverTimeMs: Long = System.currentTimeMillis(),
)

@Serializable
data class TogetherLyricLine(val atMs: Long, val text: String)

@Serializable
data class TogetherActionNotice(val actor: String, val action: String, val at: Long = System.currentTimeMillis())

@Serializable
data class TogetherSnapshot(
    val roomId: String,
    val roomName: String,
    val creatorName: String,
    val mode: String = "lan",
    val memberCount: Int,
    val maxMembers: Int,
    val settings: TogetherSettings,
    val playback: TogetherPlayback,
    /** Null when the creator has hidden the queue from this member. */
    val queue: List<TogetherTrack>? = null,
    val lyrics: List<TogetherLyricLine> = emptyList(),
    val members: List<TogetherMemberView> = emptyList(),
    /** Only exposed to the creator or when member invitations are enabled. */
    val roomCode: String? = null,
    /** Creator-shared catalogue, only when members are allowed to add songs. */
    val catalog: List<TogetherTrack>? = null,
    /** Last room-affecting action by a member, for a short client-side hint. */
    val lastAction: TogetherActionNotice? = null,
)

@Serializable
data class TogetherJoinRequest(
    val device: TogetherDevice,
    val inviteEpoch: Long? = null,
    val codeProof: String? = null,
)

@Serializable
data class TogetherPendingJoin(
    val requestId: String,
    val device: TogetherDevice,
    val requestedAt: Long = System.currentTimeMillis(),
)

@Serializable
sealed class TogetherControlCommand {
    @Serializable data object Play : TogetherControlCommand()
    @Serializable data object Pause : TogetherControlCommand()
    @Serializable data class Seek(val positionMs: Long) : TogetherControlCommand()
    @Serializable data object Next : TogetherControlCommand()
    @Serializable data object Previous : TogetherControlCommand()
    @Serializable data class AddTrack(val track: TogetherTrack) : TogetherControlCommand()
    @Serializable data class SetLoop(val loop: String) : TogetherControlCommand()
    @Serializable data class SetShuffle(val shuffle: Boolean) : TogetherControlCommand()
    @Serializable data class SetListening(val listening: Boolean) : TogetherControlCommand()
}

enum class TogetherJoinState { IDLE, JOINING, WAITING_APPROVAL, CONNECTED, RECONNECTING, ENDED, REMOVED }

data class TogetherRoomInfo(
    val roomId: String,
    val roomName: String,
    val creatorName: String,
    val memberCount: Int,
    val maxMembers: Int,
    val requiresApproval: Boolean,
    val locked: Boolean,
    val platform: TogetherPlatform,
)
