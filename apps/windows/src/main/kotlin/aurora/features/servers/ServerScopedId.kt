package aurora.features.servers

import aurora.features.library.Track
import aurora.features.library.key
import java.security.MessageDigest
import java.util.HexFormat

/**
 * Canonical composite identifier and cache-scoping utility binding remote server entities
 * (tracks, cover art, lyrics, audio cache, DPAPI credentials, stream tokens) to their owning
 * `serverId` (`srv:<serverId>:<rawId>`).
 *
 * Guarantees:
 * - Prevents cross-server and same-domain multi-account collisions when two accounts share
 *   the same host/domain (e.g. `https://music.example.com` with `alice` and `bob`, or Subsonic
 *   and Jellyfin on the same host).
 * - Never wraps local, radio, plugin, or Together special IDs.
 */
internal object ServerScopedId {
    const val PREFIX = "srv:"

    data class Parsed(
        val serverId: String,
        val rawId: String,
    )

    fun deriveServerId(protocol: String, address: String, user: String, explicitServerId: String = ""): String {
        val cleanExplicit = explicitServerId.trim()
        if (cleanExplicit.isNotEmpty()) return cleanExplicit
        val normalizedProto = protocol.trim().lowercase().ifEmpty { "subsonic" }
        val normalizedAddr = address.trim().trimEnd('/').lowercase()
        val normalizedUser = user.trim().lowercase()
        val digest = MessageDigest.getInstance("SHA-256")
            .digest("$normalizedProto\u0000$normalizedAddr\u0000$normalizedUser".toByteArray(Charsets.UTF_8))
        return "srv-" + HexFormat.of().formatHex(digest).take(16)
    }

    fun isNonServerSpecialId(id: String): Boolean {
        val clean = id.trim()
        return clean.isEmpty() ||
            clean.startsWith("local:", ignoreCase = true) ||
            clean.startsWith("radio:", ignoreCase = true) ||
            clean.startsWith("radio-browser:", ignoreCase = true) ||
            clean.startsWith("plugin:", ignoreCase = true) ||
            clean.startsWith("together:", ignoreCase = true) ||
            clean.startsWith("podcast:", ignoreCase = true)
    }

    fun wrap(serverId: String, rawId: String): String {
        val cleanRaw = rawId.trim()
        if (cleanRaw.isEmpty() || isNonServerSpecialId(cleanRaw)) return cleanRaw
        val cleanSrv = serverId.trim()
        val existing = parse(cleanRaw)
        if (existing != null) {
            return if (cleanSrv.isEmpty() || existing.serverId == cleanSrv) {
                cleanRaw
            } else {
                buildScoped(cleanSrv, existing.rawId)
            }
        }
        if (cleanSrv.isEmpty()) return cleanRaw
        return buildScoped(cleanSrv, cleanRaw)
    }

    fun parse(scopedOrRawId: String): Parsed? {
        val clean = scopedOrRawId.trim()
        if (!clean.startsWith(PREFIX)) return null
        val sep = clean.indexOf(':', startIndex = PREFIX.length)
        if (sep <= PREFIX.length || sep >= clean.lastIndex) return null
        val encodedSrv = clean.substring(PREFIX.length, sep)
        val raw = clean.substring(sep + 1)
        val decodedSrv = encodedSrv.replace("%3A", ":").replace("%25", "%")
        if (decodedSrv.isBlank() || raw.isBlank()) return null
        return Parsed(serverId = decodedSrv, rawId = raw)
    }

    fun unwrapRawId(scopedOrRawId: String): String =
        parse(scopedOrRawId)?.rawId ?: scopedOrRawId.trim()

    fun extractServerId(scopedOrRawId: String): String? =
        parse(scopedOrRawId)?.serverId

    /** Scopes a cover cache key with explicit `serverId` so same-domain accounts never share covers. */
    fun scopedCoverCacheKey(serverId: String, track: Track): String {
        val cleanSrv = serverId.trim().ifBlank { track.source.trim() }
        val artToken = track.coverId.ifBlank { track.id }
        return if (cleanSrv.isNotBlank()) "cover:$cleanSrv|$artToken" else track.key
    }

    /** Scopes a lyric cache key with explicit `serverId` so same-domain accounts never share lyrics. */
    fun scopedLyricCacheKey(serverId: String, track: Track): String {
        val cleanSrv = serverId.trim().ifBlank { track.source.trim() }
        return "lyrics:$cleanSrv|${track.id}|${track.album}|${track.title}"
    }

    private fun buildScoped(serverId: String, rawId: String): String {
        val escapedSrv = serverId.replace("%", "%25").replace(":", "%3A")
        return "$PREFIX$escapedSrv:$rawId"
    }
}
