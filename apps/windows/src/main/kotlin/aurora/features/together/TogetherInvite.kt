package aurora.features.together

import kotlinx.serialization.Serializable
import java.net.InetAddress
import java.net.URI
import java.net.URLDecoder
import java.net.URLEncoder
import java.security.SecureRandom
import java.util.Base64
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

internal object TogetherLan {
    fun isLanAddress(value: String): Boolean = runCatching {
        val address = InetAddress.getByName(value)
        address.isSiteLocalAddress || address.isLoopbackAddress
    }.getOrDefault(false)
}

@Serializable
data class TogetherInvite(
    val version: Int = VERSION,
    val roomId: String,
    val roomName: String,
    val creatorName: String,
    val platform: String = TogetherPlatform.WINDOWS.wire,
    val host: String,
    val port: Int,
    val publicKey: String,
    val secret: String,
    val epoch: Long,
    val expiresAt: Long,
) {
    fun uri(): String {
        fun e(value: String) = URLEncoder.encode(value, Charsets.UTF_8)
        return "aurora://together?version=$version&room=${e(roomId)}&name=${e(roomName)}" +
            "&creator=${e(creatorName)}&platform=${e(platform)}&host=${e(host)}&port=$port" +
            "&key=${e(publicKey)}&secret=${e(secret)}&epoch=$epoch&exp=$expiresAt"
    }

    fun expired(now: Long = System.currentTimeMillis()): Boolean = now > expiresAt

    companion object {
        const val VERSION = 1

        fun parse(text: String): TogetherInvite? {
            val raw = text.trim()
            if (!raw.startsWith("aurora://together", ignoreCase = true)) return null
            val uri = runCatching { URI(raw) }.getOrNull() ?: return null
            val values = (uri.rawQuery ?: return null).split('&').mapNotNull { part ->
                val at = part.indexOf('=')
                if (at <= 0) null else URLDecoder.decode(part.substring(0, at), Charsets.UTF_8) to
                    URLDecoder.decode(part.substring(at + 1), Charsets.UTF_8)
            }.toMap()
            val version = values["version"]?.toIntOrNull() ?: return null
            val roomId = values["room"].orEmpty()
            val roomName = values["name"].orEmpty()
            val creator = values["creator"].orEmpty()
            val platform = TogetherPlatform.from(values["platform"]).wire
            val host = values["host"].orEmpty()
            val port = values["port"]?.toIntOrNull() ?: return null
            val key = values["key"].orEmpty()
            val secret = values["secret"].orEmpty()
            val epoch = values["epoch"]?.toLongOrNull() ?: return null
            val expires = values["exp"]?.toLongOrNull() ?: return null
            if (version != VERSION) return null
            if (!roomId.matches(Regex("[A-Za-z0-9_-]{6,80}"))) return null
            if (roomName.isBlank() || roomName.length > 64 || creator.length > 80) return null
            if (!TogetherLan.isLanAddress(host) || host.length > 255) return null
            if (port !in 1..65_535) return null
            if (decodeBytes(key, 32) == null || decodeBytes(secret, 24) == null) return null
            if (epoch < 0 || expires <= 0) return null
            return TogetherInvite(version, roomId, roomName, creator, platform, host, port, key, secret, epoch, expires)
        }

        internal fun decodeBytes(value: String, min: Int): ByteArray? = runCatching {
            Base64.getUrlDecoder().decode(value).takeIf { it.size >= min }
        }.getOrNull()
    }
}

internal object TogetherIds {
    private val random = SecureRandom()

    private const val ROOM_ID_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"

    fun roomId(): String = buildString(6) {
        repeat(6) { append(ROOM_ID_ALPHABET[random.nextInt(ROOM_ID_ALPHABET.length)]) }
    }
    fun secret(): String = token(32)
    fun memberId(): String = token(12)
    fun joinId(): String = token(12)
    fun token(bytes: Int = 24): String {
        val data = ByteArray(bytes)
        random.nextBytes(data)
        return Base64.getUrlEncoder().withoutPadding().encodeToString(data)
    }

    fun roomCode(): String = "%08d".format(random.nextInt(100_000_000))
}
