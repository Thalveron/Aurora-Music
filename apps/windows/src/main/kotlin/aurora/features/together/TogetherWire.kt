package aurora.features.together

import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.Socket
import aurora.features.library.*

@Serializable
data class TogetherWire(
    val type: String,
    val version: Int = TogetherProtocol.VERSION,
    val roomId: String? = null,
    val roomName: String? = null,
    val creator: String? = null,
    val platform: String? = null,
    val memberCount: Int = 0,
    val maxMembers: Int = 0,
    val requiresApproval: Boolean = false,
    val locked: Boolean = false,
    val host: String? = null,
    val port: Int = 0,
    val publicKey: String? = null,
    val epoch: Long = 0,
    val proof: String? = null,
    val authMode: String? = null,
    val device: TogetherDevice? = null,
    val requestId: String? = null,
    val token: String? = null,
    val mediaHost: String? = null,
    val mediaPort: Int = 0,
    val mediaToken: String? = null,
    val invite: TogetherInvite? = null,
    val snapshot: TogetherSnapshot? = null,
    val command: TogetherControlCommand? = null,
    val error: String? = null,
    val revision: Long = 0,
    val sas: String? = null,
    val expiresAt: Long = 0,
    val sequence: Long = 0,
)

internal object TogetherProtocol {
    const val VERSION = 1
    const val DISCOVERY_PORT = 47_832
    const val MAX_FRAME = 2 * 1024 * 1024
    const val MAX_MEMBERS = 8
    const val AUTH_INVITE = "invite"
    const val AUTH_CODE = "code"
    const val AUTH_DISCOVERY = "discovery"
    const val AUTH_TOKEN = "token"

    val json = Json {
        encodeDefaults = true
        ignoreUnknownKeys = true
    }
}

internal class TogetherLink(private val socket: Socket, private val roomId: String) {
    private val input = DataInputStream(socket.getInputStream().buffered())
    private val output = DataOutputStream(socket.getOutputStream().buffered())
    private val outputLock = Any()
    private var outgoing = 0L
    private var incoming = 0L
    private val legacyNonces = HashSet<String>()

    fun send(wire: TogetherWire, key: ByteArray? = null) {
        synchronized(outputLock) {
            val message = if (key == null) wire else wire.copy(sequence = ++outgoing)
            val raw = TogetherProtocol.json.encodeToString(message).toByteArray(Charsets.UTF_8)
            val bytes = if (key == null) raw else TogetherCrypto.encrypt(key, roomId, raw)
            require(bytes.size <= TogetherProtocol.MAX_FRAME) { "together frame too large" }
            output.writeInt(bytes.size)
            output.write(bytes)
            output.flush()
        }
    }

    fun receive(key: ByteArray? = null): TogetherWire? {
        val length = runCatching { input.readInt() }.getOrNull() ?: return null
        require(length in 1..TogetherProtocol.MAX_FRAME) { "invalid together frame" }
        val bytes = ByteArray(length)
        input.readFully(bytes)
        val raw = if (key == null) bytes else TogetherCrypto.decrypt(key, roomId, bytes)
        val message = runCatching { TogetherProtocol.json.decodeFromString<TogetherWire>(raw.toString(Charsets.UTF_8)) }.getOrNull() ?: return null
        if (key != null) {
            if (message.sequence == 0L && incoming == 0L) {
                if (legacyNonces.size >= 65536 || !legacyNonces.add(java.util.HexFormat.of().formatHex(bytes, 0, 12))) return null
            } else {
                if (message.sequence != incoming + 1) return null
                incoming = message.sequence
            }
        }
        return message
    }

    fun close() = runCatching { socket.close() }.let { }
}
