package aurora.features.together

import java.security.MessageDigest
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

internal data class TogetherMemberSession(
    val memberId: String,
    val device: TogetherDevice,
    val token: String,
    val creator: Boolean = false,
    val joinedAt: Long = System.currentTimeMillis(),
    var status: TogetherMemberStatus = TogetherMemberStatus.ONLINE,
    var listening: Boolean = true,
) {
    fun view(): TogetherMemberView = TogetherMemberView(
        memberId = memberId,
        device = device,
        creator = creator,
        status = status.wire,
        listening = listening,
        joinedAt = joinedAt,
    )
}

internal sealed class TogetherJoinResult {
    data class Waiting(val requestId: String) : TogetherJoinResult()
    data class Accepted(val member: TogetherMemberSession, val snapshot: TogetherSnapshot) : TogetherJoinResult()
    data class Rejected(val reason: String) : TogetherJoinResult()
}

/**
 * Creator-side authoritative room state. Network code may wrap this class, but permission
 * checks and queue redaction live here so they cannot be bypassed by a client UI.
 */
internal class TogetherRoom(
    val host: TogetherDevice,
    settings: TogetherSettings,
    val roomId: String = TogetherIds.roomId(),
    roomCode: String = TogetherIds.roomCode(),
) {
    var roomCode: String = roomCode
        private set
    private val lock = Any()
    private val creator: TogetherMemberSession
    private val members = LinkedHashMap<String, TogetherMemberSession>()
    private val pending = LinkedHashMap<String, TogetherPendingJoin>()
    private val bannedDevices = mutableSetOf<String>()

    var settings: TogetherSettings = settings.normalized(host.name)
        private set
    var playback: TogetherPlayback = TogetherPlayback()
        private set
    var lyrics: List<TogetherLyricLine> = emptyList()
        private set
    private var catalog: List<TogetherTrack> = emptyList()

    private var queue: MutableList<TogetherTrack> = mutableListOf()
    private var queueRevision: Long = 0
    private var lastAction: TogetherActionNotice? = null

    init {
        creator = TogetherMemberSession(
            memberId = "creator",
            device = host,
            token = "",
            creator = true,
        )
        members[creator.memberId] = creator
    }

    fun creatorSession(): TogetherMemberSession = creator

    fun setCreatorListening(listening: Boolean) = synchronized(lock) { creator.listening = listening }

    fun rotateCode(): String = synchronized(lock) {
        roomCode = TogetherIds.roomCode()
        roomCode
    }

    fun memberCount(): Int = synchronized(lock) { members.size }

    fun members(): List<TogetherMemberView> = synchronized(lock) {
        members.values.map { it.view() }
    }

    fun pendingJoins(): List<TogetherPendingJoin> = synchronized(lock) { pending.values.toList() }

    fun requestJoin(device: TogetherDevice, inviteEpoch: Long? = null): TogetherJoinResult = synchronized(lock) {
        if (!settings.allowNewMembers) return TogetherJoinResult.Rejected("room locked")
        if (members.size >= settings.maxMembers) return TogetherJoinResult.Rejected("room full")
        if (device.deviceId.isBlank() || device.deviceId.length > 128) return TogetherJoinResult.Rejected("invalid device")
        if (device.deviceId in bannedDevices) return TogetherJoinResult.Rejected("device removed")
        if (members.values.any { it.device.deviceId == device.deviceId }) return TogetherJoinResult.Rejected("already joined")
        if (settings.requireApproval) {
            val id = TogetherIds.joinId()
            pending[id] = TogetherPendingJoin(id, device)
            return TogetherJoinResult.Waiting(id)
        }
        acceptLocked(device)
    }

    fun approve(requestId: String): TogetherJoinResult = synchronized(lock) {
        val request = pending.remove(requestId) ?: return TogetherJoinResult.Rejected("request expired")
        if (!settings.allowNewMembers) return TogetherJoinResult.Rejected("room locked")
        if (members.size >= settings.maxMembers) return TogetherJoinResult.Rejected("room full")
        if (request.device.deviceId in bannedDevices) return TogetherJoinResult.Rejected("device removed")
        acceptLocked(request.device)
    }

    fun reject(requestId: String): Boolean = synchronized(lock) {
        pending.remove(requestId) != null
    }

    private fun acceptLocked(device: TogetherDevice): TogetherJoinResult {
        val session = TogetherMemberSession(
            memberId = TogetherIds.memberId(),
            device = device,
            token = TogetherIds.token(32),
        )
        members[session.memberId] = session
        return TogetherJoinResult.Accepted(session, snapshotLocked(session))
    }

    fun sessionForToken(token: String): TogetherMemberSession? = synchronized(lock) {
        members.values.firstOrNull {
            it.token.isNotEmpty() && MessageDigest.isEqual(
                it.token.toByteArray(Charsets.UTF_8),
                token.toByteArray(Charsets.UTF_8),
            )
        }
    }

    fun removeMember(memberId: String): Boolean = synchronized(lock) {
        val member = members[memberId] ?: return false
        if (member.creator) return false
        members.remove(memberId)
        bannedDevices += member.device.deviceId
        true
    }

    fun unban(deviceId: String): Boolean = synchronized(lock) { bannedDevices.remove(deviceId) }

    fun isBanned(deviceId: String): Boolean = synchronized(lock) { deviceId in bannedDevices }

    fun updateSettings(next: TogetherSettings): TogetherSettings = synchronized(lock) {
        settings = next.normalized(host.name).copy(
            maxMembers = next.maxMembers.coerceIn(members.size.coerceAtLeast(2), TogetherSettings.MAX_MEMBERS),
        )
        settings
    }

    fun setPlayback(
        track: TogetherTrack?,
        index: Int,
        positionMs: Long,
        playing: Boolean,
        loop: String,
        shuffle: Boolean,
        queue: List<TogetherTrack>? = null,
        lyrics: List<TogetherLyricLine>? = null,
    ) = synchronized(lock) {
        if (queue != null) {
            val next = queue.map(TogetherTrack::safe)
            if (next != this.queue) {
                this.queue = next.toMutableList()
                queueRevision++
            }
        }
        this.lyrics = (lyrics ?: this.lyrics).take(MAX_LYRIC_LINES).map {
            TogetherLyricLine(it.atMs.coerceAtLeast(0), it.text.take(MAX_LYRIC_CHARS))
        }
        playback = TogetherPlayback(
            track = track?.safe(),
            index = index.coerceAtLeast(0),
            positionMs = positionMs.coerceAtLeast(0),
            durationMs = track?.durationMs?.coerceAtLeast(0) ?: 0,
            playing = playing,
            loop = loop,
            shuffle = shuffle,
            queueRevision = queueRevision,
            serverTimeMs = System.currentTimeMillis(),
        )
    }

    fun setCatalog(entries: List<TogetherTrack>) = synchronized(lock) {
        catalog = entries.take(300).map(TogetherTrack::safe).distinctBy { it.key }
    }

    fun snapshotFor(member: TogetherMemberSession): TogetherSnapshot = synchronized(lock) {
        snapshotLocked(member)
    }

    private fun snapshotLocked(member: TogetherMemberSession): TogetherSnapshot {
        val canSeeQueue = settings.allows(TogetherPermission.VIEW_QUEUE, member.creator)
        return TogetherSnapshot(
            roomId = roomId,
            roomName = settings.roomName,
            creatorName = host.name,
            memberCount = members.size,
            maxMembers = settings.maxMembers,
            settings = settings,
            playback = playback,
            queue = if (canSeeQueue) queue.toList() else null,
            lyrics = lyrics,
            members = members.values.map { it.view() },
            roomCode = if (member.creator || settings.memberInvite) roomCode else null,
            catalog = if (member.creator || settings.memberAddSongs) catalog else null,
            lastAction = lastAction,
        )
    }

    fun can(member: TogetherMemberSession, permission: TogetherPermission): Boolean =
        settings.allows(permission, member.creator)

    /**
     * Applies a member intent. Returns null when rejected; callers broadcast a new snapshot
     * only after the creator has actually applied the change.
     */
    fun applyCommand(member: TogetherMemberSession, command: TogetherControlCommand): Boolean = synchronized(lock) {
        if (!member.creator) {
            when (command) {
                TogetherControlCommand.Play -> if (!settings.memberControl || !settings.memberPause) return false
                TogetherControlCommand.Pause -> if (!settings.memberControl || !settings.memberPause) return false
                is TogetherControlCommand.Seek -> if (!settings.memberControl) return false
                TogetherControlCommand.Next, TogetherControlCommand.Previous ->
                    if (!settings.memberControl || !settings.memberChangeSong) return false
                is TogetherControlCommand.AddTrack -> if (!settings.memberAddSongs) return false
                is TogetherControlCommand.SetLoop -> if (!settings.memberControl || !settings.memberRepeat || (command.loop == "off" && !settings.memberSequential)) return false
                is TogetherControlCommand.SetShuffle -> if (!settings.memberControl || !settings.memberShuffle) return false
                is TogetherControlCommand.SetListening -> Unit
            }
        }
        when (command) {
            TogetherControlCommand.Play -> playback = playback.copy(playing = true, serverTimeMs = System.currentTimeMillis())
            TogetherControlCommand.Pause -> playback = playback.copy(playing = false, serverTimeMs = System.currentTimeMillis())
            is TogetherControlCommand.Seek -> {
                playback = playback.copy(
                    positionMs = command.positionMs.coerceIn(0, playback.durationMs.coerceAtLeast(0)),
                    serverTimeMs = System.currentTimeMillis(),
                )
            }
            TogetherControlCommand.Next,
            TogetherControlCommand.Previous -> Unit // resolved by the player bridge
            is TogetherControlCommand.AddTrack -> {
                if (!member.creator && !settings.memberAddSongs) return false
                queue += command.track.safe()
                queueRevision++
            }
            is TogetherControlCommand.SetLoop -> {
                if (command.loop !in setOf("off", "all", "one")) return false
                playback = playback.copy(loop = command.loop, serverTimeMs = System.currentTimeMillis())
            }
            is TogetherControlCommand.SetShuffle ->
                playback = playback.copy(shuffle = command.shuffle, serverTimeMs = System.currentTimeMillis())
            is TogetherControlCommand.SetListening -> member.listening = command.listening
        }
        if (!member.creator) {
            val action = when (command) {
                TogetherControlCommand.Pause -> "pause"
                TogetherControlCommand.Play -> "play"
                TogetherControlCommand.Next, TogetherControlCommand.Previous -> "track"
                is TogetherControlCommand.AddTrack -> "add"
                is TogetherControlCommand.SetLoop, is TogetherControlCommand.SetShuffle -> "mode"
                else -> null
            }
            if (action != null) lastAction = TogetherActionNotice(member.device.name, action, System.currentTimeMillis())
        }
        true
    }

    companion object {
        const val MAX_LYRIC_LINES = 2_000
        const val MAX_LYRIC_CHARS = 500
    }
}
