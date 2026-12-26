package aurora.features.together

import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.atomic.AtomicBoolean
import aurora.features.library.*

internal class TogetherClient(
    private val roomId: String,
    private val host: String,
    private val port: Int,
    private val expectedPublicKey: String?,
    private val authMode: String,
    private val inviteSecret: String? = null,
    private val roomCode: String? = null,
    private val device: TogetherDevice,
    private val onPending: (requestId: String) -> Unit = {},
    private val onAccepted: (TogetherSnapshot) -> Unit = {},
    private val onReconnected: (TogetherSnapshot) -> Unit = {},
    private val onReconnecting: (attempt: Int, maxAttempts: Int) -> Unit = { _, _ -> },
    private val onMedia: (TogetherMediaInfo) -> Unit = {},
    private val onInvite: (TogetherInvite) -> Unit = {},
    private val onSnapshot: (TogetherSnapshot) -> Unit = {},
    private val onRemoved: (String) -> Unit = {},
    private val onEnded: (String) -> Unit = {},
    private val onConnectionLost: (String) -> Unit = {},
    private val onError: (String) -> Unit = {},
) : AutoCloseable {
    private val active = AtomicBoolean(true)
    private val stopped = AtomicBoolean(false)
    private var socket: Socket? = null
    private var link: TogetherLink? = null
    private var key: ByteArray? = null
    private var token: String? = null
    private var media: TogetherMediaInfo? = null

    fun connect() {
        val sock = Socket()
        socket = sock
        try {
            sock.connect(InetSocketAddress(host, port), 5_000)
            sock.soTimeout = 30_000
            val channel = TogetherLink(sock, roomId)
            link = channel
            val kp = TogetherCrypto.keyPair()
            val clientPublic = TogetherCrypto.encodeKey(kp.public)
            channel.send(
                TogetherWire(
                    type = "hello",
                    roomId = roomId,
                    publicKey = clientPublic,
                    device = device,
                ),
            )
            val server = channel.receive() ?: error("host closed the connection")
            require(server.type == "server_hello") { "invalid host handshake" }
            require(server.version == TogetherProtocol.VERSION) { "unsupported protocol version" }
            require(server.roomId == roomId) { "room not found" }
            val serverPublic = server.publicKey.orEmpty()
            if (expectedPublicKey != null && expectedPublicKey != serverPublic) {
                error("host identity does not match the invitation")
            }
            val serverKey = TogetherCrypto.decodeKey(serverPublic) ?: error("invalid host key")
            val epoch = server.epoch
            val sessionKey = TogetherCrypto.deriveKey(
                TogetherCrypto.shared(kp.private, serverKey),
                roomId, epoch, serverPublic, clientPublic,
            )
            key = sessionKey
            val proof = when (authMode) {
                TogetherProtocol.AUTH_INVITE -> TogetherCrypto.inviteProof(inviteSecret.orEmpty(), roomId, epoch)
                TogetherProtocol.AUTH_CODE -> TogetherCrypto.codeProof(roomCode.orEmpty(), roomId, epoch)
                else -> ""
            }
            channel.send(
                TogetherWire(type = "auth", roomId = roomId, authMode = authMode, proof = proof, epoch = epoch),
                sessionKey,
            )
            channel.send(TogetherWire(type = "join_request", roomId = roomId, device = device), sessionKey)
            readInitial(sessionKey)
        } catch (e: Exception) {
            if (active.get()) onError(e.localizedMessage ?: "connection failed")
            close()
        }
    }

    private fun readInitial(key: ByteArray) {
        val channel = link ?: return
        while (active.get()) {
            val message = channel.receive(key) ?: break
            when (message.type) {
                "join_pending" -> message.requestId?.let(onPending)
                "join_accepted" -> {
                    token = message.token
                    if (!message.mediaHost.isNullOrBlank() && message.mediaPort > 0 && !message.mediaToken.isNullOrBlank()) {
                        val mediaInfo = TogetherMediaInfo(message.mediaHost, message.mediaPort, message.mediaToken)
                        media = mediaInfo
                        onMedia(mediaInfo)
                    }
                    message.snapshot?.let(onAccepted)
                    readLoop(key)
                    if (active.get() && !stopped.get() && token != null) reconnectLoop()
                    return
                }
                "join_rejected" -> {
                    onError(message.error ?: "join rejected")
                    close()
                    return
                }
                "member_removed" -> {
                    stopped.set(true)
                    onRemoved(message.error ?: "removed by the creator")
                    close()
                    return
                }
                "room_ended" -> {
                    stopped.set(true)
                    onEnded(message.error ?: "room ended")
                    close()
                    return
                }
                "error" -> {
                    onError(message.error ?: "host error")
                    return
                }
            }
        }
    }

    private fun readLoop(key: ByteArray) {
        val channel = link ?: return
        while (active.get()) {
            val message = channel.receive(key) ?: break
            when (message.type) {
                "snapshot" -> message.snapshot?.let(onSnapshot)
                "invite_grant" -> message.invite?.let(onInvite)
                "pong" -> Unit
                "member_removed" -> {
                    stopped.set(true)
                    onRemoved(message.error ?: "removed by the creator")
                    close()
                    return
                }
                "room_ended" -> {
                    stopped.set(true)
                    onEnded(message.error ?: "room ended")
                    close()
                    return
                }
                "error" -> onError(message.error ?: "host error")
            }
        }
    }

    /**
     * Reconnect uses the per-member session token, never the invitation. The creator can
     * therefore keep the same member slot and media grant policy without exposing a new invite.
     */
    private fun reconnectLoop() {
        var delayMs = 1_000L
        var attempts = 0
        while (active.get() && !stopped.get() && token != null && attempts < 8) {
            attempts++
            onReconnecting(attempts, 8)
            runCatching { Thread.sleep(delayMs) }
            if (!active.get() || stopped.get()) return
            if (reconnectOnce()) return
            delayMs = (delayMs * 2).coerceAtMost(10_000L)
        }
        if (active.get() && !stopped.get() && token != null) {
            onConnectionLost("connection to the room was lost")
            close()
        }
    }

    private fun reconnectOnce(): Boolean {
        val savedToken = token ?: return false
        runCatching { link?.close() }
        runCatching { socket?.close() }
        link = null
        socket = null
        val sock = Socket()
        socket = sock
        var channel: TogetherLink? = null
        return try {
            sock.connect(InetSocketAddress(host, port), 5_000)
            sock.soTimeout = 30_000
            channel = TogetherLink(sock, roomId)
            link = channel
            val kp = TogetherCrypto.keyPair()
            val clientPublic = TogetherCrypto.encodeKey(kp.public)
            channel.send(TogetherWire(type = "hello", roomId = roomId, publicKey = clientPublic, device = device))
            val server = channel.receive() ?: return false
            require(server.type == "server_hello" && server.version == TogetherProtocol.VERSION)
            require(server.roomId == roomId)
            val serverPublic = server.publicKey.orEmpty()
            if (expectedPublicKey != null && expectedPublicKey != serverPublic) return false
            val serverKey = TogetherCrypto.decodeKey(serverPublic) ?: return false
            val sessionKey = TogetherCrypto.deriveKey(
                TogetherCrypto.shared(kp.private, serverKey), roomId, server.epoch, serverPublic, clientPublic,
            )
            key = sessionKey
            channel.send(
                TogetherWire(
                    type = "auth", roomId = roomId, authMode = TogetherProtocol.AUTH_TOKEN,
                    proof = savedToken, epoch = server.epoch,
                ),
                sessionKey,
            )
            while (active.get() && !stopped.get()) {
                val message = channel.receive(sessionKey) ?: return false
                if (message.type == "join_accepted") {
                    message.token?.let { token = it }
                    if (!message.mediaHost.isNullOrBlank() && message.mediaPort > 0 && !message.mediaToken.isNullOrBlank()) {
                        val mediaInfo = TogetherMediaInfo(message.mediaHost, message.mediaPort, message.mediaToken)
                        media = mediaInfo
                        onMedia(mediaInfo)
                    }
                    message.snapshot?.let(onReconnected)
                    readLoop(sessionKey)
                    return false
                }
                if (message.type == "join_rejected") {
                    stopped.set(true)
                    onError(message.error ?: "session expired")
                    return false
                }
            }
            false
        } catch (_: Exception) {
            false
        } finally {
            runCatching { channel?.close() }
            runCatching { sock.close() }
            if (link === channel) link = null
            if (socket === sock) socket = null
        }
    }

    fun sendCommand(command: TogetherControlCommand): Boolean {
        val channel = link ?: return false
        val sessionKey = key ?: return false
        return runCatching {
            channel.send(TogetherWire(type = "command", roomId = roomId, command = command), sessionKey)
            true
        }.getOrDefault(false)
    }

    fun requestInvite(): Boolean {
        val channel = link ?: return false
        val sessionKey = key ?: return false
        return runCatching {
            channel.send(TogetherWire(type = "invite_request", roomId = roomId), sessionKey)
            true
        }.getOrDefault(false)
    }

    fun token(): String? = token
    fun mediaInfo(): TogetherMediaInfo? = media

    override fun close() {
        active.set(false)
        runCatching { link?.close() }
        runCatching { socket?.close() }
        link = null
        socket = null
    }
}
