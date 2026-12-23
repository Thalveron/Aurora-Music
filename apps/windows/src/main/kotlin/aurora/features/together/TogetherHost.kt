package aurora.features.together

import aurora.core.network.PeerRateLimiter

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

internal data class TogetherPendingConnection(
    val requestId: String,
    val device: TogetherDevice,
    val host: String,
)

internal class TogetherHost(
    val room: TogetherRoom,
    hostAddress: String,
    mediaSource: TogetherMediaSource? = null,
    coverProvider: (() -> ByteArray?)? = null,
    private val onCommand: ((TogetherControlCommand) -> Boolean)? = null,
    private val onPending: (TogetherPendingJoin) -> Unit = {},
    private val onMemberChanged: () -> Unit = {},
    private val onError: (String) -> Unit = {},
) : AutoCloseable {
    private val active = AtomicBoolean(true)
    private val server = ServerSocket(0, 16, InetAddress.getByName(hostAddress))
    private val mediaServer = mediaSource?.let { TogetherMediaServer(room.roomId, it, hostAddress) }
    private val keyPair = TogetherCrypto.keyPair()
    private val publicKey = TogetherCrypto.encodeKey(keyPair.public)
    private var inviteSecret = TogetherIds.secret()
    private var epoch = 0L
    private val members = ConcurrentHashMap<String, MemberConnection>()
    private val pending = ConcurrentHashMap<String, PendingConnection>()
    private data class MemberInviteGrant(val memberId: String, val expiresAt: Long)
    private val memberInvites = ConcurrentHashMap<String, MemberInviteGrant>()
    private data class AuthFailure(var count: Int, var blockedUntil: Long)
    private val authFailures = ConcurrentHashMap<String, AuthFailure>()
    private var acceptThread: Thread? = null
    private var advertiseThread: Thread? = null
    private var discovery: DatagramSocket? = null

    val host: String = hostAddress
    val port: Int = server.localPort
    var invite: TogetherInvite = buildInvite()
        private set

    private fun buildInvite(): TogetherInvite = TogetherInvite(
        roomId = room.roomId,
        roomName = room.settings.roomName,
        creatorName = room.host.name,
        platform = room.host.platform,
        host = host,
        port = port,
        publicKey = publicKey,
        secret = inviteSecret,
        epoch = epoch,
        expiresAt = System.currentTimeMillis() + 10 * 60_000,
    )

    /** Rotates only the invitation; existing members keep their independent session tokens. */
    fun regenerateInvite(): TogetherInvite {
        epoch++
        inviteSecret = TogetherIds.secret()
        invite = buildInvite()
        return invite
    }

    fun start() {
        mediaServer?.start()
        // Discovery is public. Do not expose current artwork over unauthenticated HTTP.
        acceptThread = Thread(::acceptLoop, "aurora-together-host").apply {
            isDaemon = true
            start()
        }
        advertiseThread = Thread(::advertiseLoop, "aurora-together-advertise").apply {
            isDaemon = true
            start()
        }
    }

    private fun advertiseLoop() {
        val socket = runCatching { DatagramSocket() }.getOrNull() ?: return
        discovery = socket
        socket.broadcast = true
        val target = runCatching { InetAddress.getByName("255.255.255.255") }.getOrNull() ?: return
        while (active.get()) {
            if (room.settings.discoverable) {
                runCatching {
                    val beacon = TogetherBeacon(
                        roomId = room.roomId,
                        roomName = room.settings.roomName,
                        creatorName = room.host.name,
                        platform = room.host.platform,
                        memberCount = room.memberCount(),
                        maxMembers = room.settings.maxMembers,
                        requiresApproval = room.settings.requireApproval,
                        locked = !room.settings.allowNewMembers,
                        host = host,
                        port = port,
                        publicKey = publicKey,
                        expiresAt = System.currentTimeMillis() + 8_000,
                        coverUrl = "",
                    )
                    val bytes = TogetherProtocol.json.encodeToString(beacon).toByteArray(Charsets.UTF_8)
                    socket.send(DatagramPacket(bytes, bytes.size, target, TogetherProtocol.DISCOVERY_PORT))
                }
            }
            runCatching { Thread.sleep(1_200) }
        }
    }

    private val peerSlots = java.util.concurrent.Semaphore(32)
    private val rateLimiter = aurora.core.network.PeerRateLimiter(maxPerWindow = 20, windowMs = 60_000L)

    private fun acceptLoop() {
        while (active.get()) {
            try {
                val socket = server.accept()
                val ip = socket.inetAddress.hostAddress.orEmpty()
                if (!rateLimiter.allow(ip) || !peerSlots.tryAcquire()) {
                    socket.close()
                    continue
                }
                Thread({ try { handle(socket) } finally { peerSlots.release() } }, "aurora-together-peer").apply {
                    isDaemon = true
                    start()
                }
            } catch (_: SocketException) {
                return
            } catch (e: Exception) {
                if (active.get()) onError(e.localizedMessage ?: "accept failed")
            }
        }
    }

    private fun handle(socket: Socket) {
        socket.soTimeout = 20_000
        val link = TogetherLink(socket, room.roomId)
        try {
            val hello = link.receive() ?: return
            require(hello.type == "hello") { "expected hello" }
            require(hello.version == TogetherProtocol.VERSION) { "protocol version" }
            require(hello.roomId == room.roomId) { "room not found" }
            val clientKey = TogetherCrypto.decodeKey(hello.publicKey.orEmpty()) ?: error("invalid client key")
            val serverPublic = publicKey
            link.send(
                TogetherWire(
                    type = "server_hello",
                    roomId = room.roomId,
                    publicKey = serverPublic,
                    epoch = epoch,
                    requiresApproval = room.settings.requireApproval,
                    locked = !room.settings.allowNewMembers,
                ),
            )
            val key = TogetherCrypto.deriveKey(
                TogetherCrypto.shared(keyPair.private, clientKey),
                room.roomId,
                epoch,
                serverPublic,
                hello.publicKey.orEmpty(),
            )
            val auth = link.receive(key) ?: return
            require(auth.type == "auth") { "expected auth" }
            val mode = auth.authMode.orEmpty()
            val remote = socket.inetAddress.hostAddress.orEmpty()
            val now = System.currentTimeMillis()
            if ((authFailures[remote]?.blockedUntil ?: 0) > now) {
                link.send(TogetherWire(type = "join_rejected", roomId = room.roomId, error = "too many attempts; try again later"), key)
                return
            }
            if (!validAuth(mode, auth.proof.orEmpty(), auth.epoch)) {
                val failure = authFailures.compute(remote) { _, existing ->
                    val next = existing ?: AuthFailure(0, 0)
                    next.count++
                    if (next.count >= 5) next.blockedUntil = now + 60_000
                    next
                } ?: AuthFailure(1, 0)
                val message = if (failure.count >= 5) "too many attempts; try again later" else "authorization failed"
                link.send(TogetherWire(type = "join_rejected", roomId = room.roomId, error = message), key)
                return
            }
            authFailures.remove(remote)
            if (mode == TogetherProtocol.AUTH_TOKEN) {
                val member = room.sessionForToken(auth.proof.orEmpty())
                if (member == null) {
                    link.send(TogetherWire(type = "join_rejected", roomId = room.roomId, error = "session expired"), key)
                    return
                }
                resumeMember(member, link, key)
                return
            }
            val join = link.receive(key) ?: return
            require(join.type == "join_request" && join.device != null) { "expected join request" }
            val device = join.device!!
            when (val result = room.requestJoin(device)) {
                is TogetherJoinResult.Rejected -> link.send(
                    TogetherWire(type = "join_rejected", roomId = room.roomId, error = result.reason),
                    key,
                )
                is TogetherJoinResult.Waiting -> {
                    val pendingJoin = room.pendingJoins().firstOrNull { it.requestId == result.requestId }
                        ?: run {
                            link.send(TogetherWire(type = "join_rejected", roomId = room.roomId, error = "request expired"), key)
                            return
                        }
                    val connection = PendingConnection(result.requestId, device, link, key)
                    pending[result.requestId] = connection
                    link.send(
                        TogetherWire(
                            type = "join_pending",
                            roomId = room.roomId,
                            requestId = result.requestId,
                            device = device,
                            host = socket.inetAddress.hostAddress,
                        ),
                        key,
                    )
                    onPending(pendingJoin)
                    val decision = connection.await()
                    pending.remove(result.requestId)
                    if (!decision) {
                        room.reject(result.requestId)
                        link.send(TogetherWire(type = "join_rejected", roomId = room.roomId, error = "denied"), key)
                        return
                    }
                    when (val approved = room.approve(result.requestId)) {
                        is TogetherJoinResult.Accepted -> acceptMember(approved, link, key)
                        is TogetherJoinResult.Rejected -> link.send(
                            TogetherWire(type = "join_rejected", roomId = room.roomId, error = approved.reason), key,
                        )
                        is TogetherJoinResult.Waiting -> Unit
                    }
                }
                is TogetherJoinResult.Accepted -> acceptMember(result, link, key)
            }
        } catch (_: Exception) {
            // A malformed/aborted peer must not stop the room.
        } finally {
            if (pending.values.none { it.link === link }) runCatching { link.close() }
        }
    }

    private fun acceptMember(result: TogetherJoinResult.Accepted, link: TogetherLink, key: ByteArray) {
        serveMember(result.member, result.snapshot, link, key)
    }

    private fun resumeMember(member: TogetherMemberSession, link: TogetherLink, key: ByteArray) {
        member.status = TogetherMemberStatus.ONLINE
        serveMember(member, room.snapshotFor(member), link, key)
    }

    private fun serveMember(
        member: TogetherMemberSession,
        initial: TogetherSnapshot,
        link: TogetherLink,
        key: ByteArray,
    ) {
        val allowedTracks = initial.queue?.map { it.key }.orEmpty()
            .ifEmpty { listOfNotNull(initial.playback.track?.key) }
        val mediaToken = mediaServer?.grant(member.memberId, allowedTracks, room.settings.downloadAllowed)
        val connection = MemberConnection(member, link, key, mediaToken)
        val previous = members.put(member.memberId, connection)
        previous?.let {
            it.mediaToken?.let { token -> mediaServer?.revoke(token) }
            runCatching { it.link.close() }
        }
        link.send(
            TogetherWire(
                type = "join_accepted",
                roomId = room.roomId,
                token = member.token,
                mediaHost = mediaServer?.host,
                mediaPort = mediaServer?.port ?: 0,
                mediaToken = mediaToken,
                snapshot = initial,
                sas = TogetherCrypto.sas(key),
            ),
            key,
        )
        onMemberChanged()
        while (active.get()) {
            val message = link.receive(key) ?: break
            when (message.type) {
                "command" -> {
                    val command = message.command ?: continue
                    val allowed = room.applyCommand(member, command)
                    if (!allowed) {
                        link.send(TogetherWire(type = "error", roomId = room.roomId, error = "permission denied"), key)
                    } else {
                        // The room check is the security boundary; this callback moves the
                        // creator's actual Desk/player, if this command needs it.
                        onCommand?.invoke(command)
                        publish()
                    }
                }
                "ping" -> link.send(TogetherWire(type = "pong", roomId = room.roomId, revision = message.revision), key)
                "invite_request" -> {
                    if (!room.settings.memberInvite) {
                        link.send(TogetherWire(type = "error", roomId = room.roomId, error = "member invites disabled"), key)
                    } else {
                        val secret = TogetherIds.secret()
                        val expiresAt = System.currentTimeMillis() + 10 * 60_000
                        memberInvites[secret] = MemberInviteGrant(member.memberId, expiresAt)
                        val memberInvite = invite.copy(secret = secret, expiresAt = expiresAt)
                        link.send(
                            TogetherWire(type = "invite_grant", roomId = room.roomId, invite = memberInvite),
                            key,
                        )
                    }
                }
            }
        }
        if (members.remove(member.memberId, connection)) {
            member.status = TogetherMemberStatus.RECONNECTING
            onMemberChanged()
        }
        runCatching { link.close() }
    }

    private fun validAuth(mode: String, proof: String, epoch: Long): Boolean {
        val result = when (mode) {
            TogetherProtocol.AUTH_INVITE -> {
                if (epoch != this.epoch || invite.expired()) false
                else if (constantTime(TogetherCrypto.inviteProof(inviteSecret, room.roomId, epoch), proof)) true
                else {
                    // Member-issued invitations are independent secrets. Turning off the
                    // member-invite permission or removing the member invalidates them.
                    room.settings.memberInvite && memberInvites.any { (secret, grant) ->
                        members.containsKey(grant.memberId) && grant.expiresAt > System.currentTimeMillis() &&
                            constantTime(TogetherCrypto.inviteProof(secret, room.roomId, epoch), proof)
                    }
                }
            }
            TogetherProtocol.AUTH_CODE -> constantTime(
                TogetherCrypto.codeProof(room.roomCode, room.roomId, this.epoch), proof,
            )
            TogetherProtocol.AUTH_TOKEN -> room.sessionForToken(proof) != null
            TogetherProtocol.AUTH_DISCOVERY -> room.settings.requireApproval
            else -> false
        }
        return result
    }

    private fun constantTime(expected: String, actual: String): Boolean {
        val a = expected.toByteArray(Charsets.UTF_8)
        val b = actual.toByteArray(Charsets.UTF_8)
        return java.security.MessageDigest.isEqual(a, b)
    }

    fun approve(requestId: String, allow: Boolean): Boolean {
        val connection = pending.remove(requestId) ?: return false
        connection.decide(allow)
        return true
    }

    fun publish(): TogetherSnapshot {
        val creatorSnapshot = room.snapshotFor(room.creatorSession())
        members.values.forEach { member ->
            // Redact the queue per member; never broadcast the creator's full snapshot.
            val snapshot = room.snapshotFor(member.member)
            val allowedTracks = snapshot.queue?.map { it.key }.orEmpty()
                .ifEmpty { listOfNotNull(snapshot.playback.track?.key) }
            member.mediaToken?.let { mediaServer?.updateGrant(it, allowedTracks, room.settings.downloadAllowed) }
            runCatching {
                member.link.send(
                    TogetherWire(type = "snapshot", roomId = room.roomId, snapshot = snapshot),
                    member.key,
                )
            }
        }
        return creatorSnapshot
    }

    fun memberConnections(): Int = members.size

    /** Simulates a network drop without removing the member's session or permission. */
    fun dropConnection(memberId: String) {
        members.remove(memberId)?.let { connection ->
            runCatching { connection.link.close() }
            connection.member.status = TogetherMemberStatus.RECONNECTING
            onMemberChanged()
        }
    }

    fun removeMember(memberId: String): Boolean {
        val connection = members.remove(memberId) ?: return false
        val removed = room.removeMember(memberId)
        memberInvites.entries.removeIf { it.value.memberId == memberId }
        connection.mediaToken?.let { mediaServer?.revoke(it) }
        runCatching {
            connection.link.send(
                TogetherWire(
                    type = "member_removed",
                    roomId = room.roomId,
                    error = "removed by the creator",
                ),
                connection.key,
            )
        }
        runCatching { connection.link.close() }
        onMemberChanged()
        publish()
        return removed
    }

    /** Notifies members before the creator stops the temporary room services. */
    fun endRoom(reason: String = "creator ended the room") {
        members.values.forEach { member ->
            runCatching {
                member.link.send(
                    TogetherWire(type = "room_ended", roomId = room.roomId, error = reason),
                    member.key,
                )
            }
        }
        close()
    }

    fun updateSettings(next: TogetherSettings): TogetherSettings {
        val updated = room.updateSettings(next)
        invite = invite.copy(roomName = updated.roomName, expiresAt = System.currentTimeMillis() + 10 * 60_000)
        publish()
        return updated
    }

    override fun close() {
        active.set(false)
        memberInvites.clear()
        authFailures.clear()
        runCatching { mediaServer?.close() }
        runCatching { discovery?.close() }
        runCatching { server.close() }
        pending.values.forEach { it.cancel() }
        pending.clear()
        members.values.forEach { runCatching { it.link.close() } }
        members.clear()
    }

    private class PendingConnection(
        val requestId: String,
        val device: TogetherDevice,
        val link: TogetherLink,
        val key: ByteArray,
    ) {
        private val monitor = Object()
        private var decided: Boolean? = null

        fun await(): Boolean {
            val deadline = System.currentTimeMillis() + 5 * 60_000
            synchronized(monitor) {
                while (decided == null && System.currentTimeMillis() < deadline) {
                    runCatching { monitor.wait(1_000) }
                }
                return decided == true
            }
        }

        fun decide(allow: Boolean) = synchronized(monitor) {
            decided = allow
            monitor.notifyAll()
        }

        fun cancel() = synchronized(monitor) {
            decided = false
            monitor.notifyAll()
        }
    }

    private class MemberConnection(
        val member: TogetherMemberSession,
        val link: TogetherLink,
        val key: ByteArray,
        val mediaToken: String?,
    )
}
