package aurora.features.servers

import aurora.core.i18n.*
import aurora.features.library.*

/** Lightweight snapshot of a server library's scan / change state. */
data class ServerScanSnapshot(
    val scanning: Boolean = false,
    val count: Long = -1L,
    val folderCount: Long = -1L,
    val lastScan: String = "",
    val fingerprint: String = "",
    val supportsScanStatus: Boolean = false,
) {
    /** Stable change token excluding the transient `scanning` flag. */
    val revisionToken: String
        get() = "$count|$folderCount|$lastScan|$fingerprint"
}

/** Result of creating a shareable link for a track (Subsonic `/rest/createShare`). */
data class ShareLinkResult(
    val id: String,
    val url: String,
    val description: String = "",
    val expires: Long? = null,
)

/** One OpenSubsonic extension entry returned by `/rest/getOpenSubsonicExtensions`. */
data class OpenSubsonicExtension(
    val name: String,
    val versions: List<Int> = emptyList(),
)

/** Artist biography and artwork metadata returned by Subsonic/OpenSubsonic `/rest/getArtistInfo2`. */
data class ArtistInfo(
    val biography: String = "",
    val imageUrl: String = "",
    val mediumImageUrl: String = "",
    val largeImageUrl: String = "",
    val similarArtists: List<String> = emptyList(),
)

private val artistSplitRegex = Regex("""(?i)\s*(?:[、/,，;；&×]|feat\.|ft\.|featuring)\s*""")

/** Splits multi-artist credits (e.g. "牙牙乐、格子兮", "A / B", "A feat. B") into normalized artist tokens. */
internal fun splitArtistNames(raw: String): List<String> {
    val clean = raw.trim()
    if (clean.isEmpty()) return emptyList()
    return artistSplitRegex.split(clean)
        .map { it.trim() }
        .filter { it.isNotEmpty() }
        .distinctBy { it.lowercase() }
}

/** True when [track] matches [artistFilter] by exact artist/albumArtist or by any split artist token. */
internal fun matchesArtist(track: Track, artistFilter: String): Boolean {
    val target = artistFilter.trim()
    if (target.isEmpty()) return false
    val artist = track.artist.trim()
    val albumArtist = track.albumArtist.trim()
    if (artist.equals(target, ignoreCase = true) || albumArtist.equals(target, ignoreCase = true)) {
        return true
    }
    if (artist.isNotEmpty() && splitArtistNames(artist).any { it.equals(target, ignoreCase = true) }) {
        return true
    }
    if (albumArtist.isNotEmpty() && splitArtistNames(albumArtist).any { it.equals(target, ignoreCase = true) }) {
        return true
    }
    return false
}

/** One active playback session reported by another device on the same server account. */
data class NowPlayingEntry(
    val accountKey: String,
    val serverName: String = "",
    val track: Track,
    val starred: Boolean = false,
    val suffix: String = "",
    val username: String,
    val playerName: String,
    val minutesAgo: Int,
)

/**
 * The slice of a music server the rest of the app needs. Implemented by [Subsonic]
 * (Navidrome, Gonic, Airsonic, Ampache…) and [Jellyfin] (Jellyfin, Emby), so the account
 * list and the player can work without knowing which protocol is in use.
 */
internal interface MusicServer {
    /** Stable identity of this server+account, used as `Track.source`. */
    val source: String

    /** Throws when the server or the credentials are not usable. */
    fun ping()

    /** Protocol version, type and which features the UI may offer. */
    fun capabilities(): Capabilities

    /** Direct, non-transcoded stream URL for one track. */
    fun streamUrl(track: Track): String

    /**
     * Authenticated upstream stream target (URL + optional HTTP headers) for local loopback proxying
     * and offline caching, avoiding long-lived tokens in URL query parameters where the protocol allows.
     */
    fun streamTarget(track: Track): ServerStreamTarget = ServerStreamTarget(streamUrl(track))

    /** Cover bytes for this server's track, or null when the server has no artwork endpoint. */
    fun cover(track: Track, size: Int): ByteArray? = null

    /** Lightweight library scan/change probe for near-real-time background sync. */
    fun probeScanStatus(): ServerScanSnapshot? = null

    /** Reads currently playing tracks on other devices for the same account (read-only). */
    fun nowPlaying(accountKey: String = source, serverName: String = ""): List<NowPlayingEntry> = emptyList()

    /** Creates a shareable link for a track (Subsonic `createShare`); throws when unsupported. */
    fun createShare(songId: String, description: String = "", expiresMs: Long? = null): ShareLinkResult =
        throw UnsupportedOperationException(tr("当前音乐服务器不支持创建分享链接", "This music server does not support share links"))

    /** Sets the user rating (0 = clear, 1..5 = stars) for a track; throws when unsupported. */
    fun setRating(songId: String, rating: Int): Unit =
        throw UnsupportedOperationException(tr("当前音乐服务器不支持评分", "This music server does not support ratings"))

    /** Reads artist biography and image metadata from the server's native endpoint; returns empty when unsupported. */
    fun getArtistInfo(artistId: String): ArtistInfo = ArtistInfo()

    /** Notifies the server that [track] is now playing (lightweight, fire-once per playback start). */
    fun reportNowPlaying(track: Track) = Unit

    /** Submits a completed or threshold playback scrobble to the server. */
    fun reportScrobble(track: Track, startedAtMs: Long, positionMs: Long = 0L) = Unit
}
