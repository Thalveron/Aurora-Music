package aurora.features.together

import kotlinx.serialization.Serializable
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketTimeoutException

@Serializable
internal data class TogetherBeacon(
    val version: Int = TogetherProtocol.VERSION,
    val roomId: String,
    val roomName: String,
    val creatorName: String,
    val platform: String,
    val memberCount: Int,
    val maxMembers: Int,
    val requiresApproval: Boolean,
    val locked: Boolean,
    val host: String,
    val port: Int,
    val publicKey: String,
    val expiresAt: Long,
    /** Optional LAN cover endpoint for the creator's current track. */
    val coverUrl: String = "",
)

internal object TogetherDiscovery {
    fun discover(timeoutMs: Long = 2_800): List<TogetherBeacon> {
        val found = LinkedHashMap<String, TogetherBeacon>()
        DatagramSocket(null).use { socket ->
            runCatching {
                socket.reuseAddress = true
                socket.bind(InetSocketAddress(TogetherProtocol.DISCOVERY_PORT))
            }.getOrElse { return emptyList() }
            socket.soTimeout = 300
            val deadline = System.currentTimeMillis() + timeoutMs
            val buffer = ByteArray(16 * 1024)
            while (System.currentTimeMillis() < deadline) {
                try {
                    val packet = DatagramPacket(buffer, buffer.size)
                    socket.receive(packet)
                    val beacon = runCatching {
                        TogetherProtocol.json.decodeFromString<TogetherBeacon>(
                            String(packet.data, packet.offset, packet.length, Charsets.UTF_8),
                        )
                    }.getOrNull() ?: continue
                    if (beacon.version != TogetherProtocol.VERSION) continue
                    if (beacon.expiresAt <= System.currentTimeMillis()) continue
                    if (!TogetherLan.isLanAddress(beacon.host)) continue
                    if (TogetherCrypto.decodeKey(beacon.publicKey) == null) continue
                    found[beacon.roomId] = beacon
                } catch (_: SocketTimeoutException) {
                    // Keep listening until the deadline.
                }
            }
        }
        return found.values.sortedBy { it.roomName.lowercase() }
    }
}
