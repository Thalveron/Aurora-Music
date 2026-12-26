package aurora.features.library

import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import org.jaudiotagger.audio.AudioFileIO
import org.jaudiotagger.tag.FieldKey
import java.io.File
import java.io.IOException
import java.nio.file.*
import java.nio.file.attribute.BasicFileAttributes
import kotlin.io.path.extension
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.playback.*
import aurora.features.servers.*
import aurora.features.settings.*

@Serializable
data class Track(val id: String, val title: String, val artist: String = "", val album: String = "",
                 val source: String = "", val coverId: String = "", val streamUrl: String = "",
                 val number: Int = 0, val albumArtist: String = "", val disc: Int = 0,
                 val fileBytes: Long = -1, val modified: Long = -1, val artworkUrl: String = "", val durationMs: Long = 0,
                 val format: String = "",
                 val playCount: Int? = null,
                 val pluginName: String = "",
                 val samplingRate: Int = 0,
                 val bitDepth: Int = 0,
                 val channelCount: Int = 0,
                 val bitRate: Int = 0,
                 val filePath: String = "",
                 val artistId: String = "",
                 val userRating: Int = 0)

internal data class AudioSpecs(
    val samplingRate: Int = 0,
    val bitDepth: Int = 0,
    val channelCount: Int = 0,
    val bitRate: Int = 0,
) {
    val hasAny: Boolean get() = samplingRate > 0 || bitDepth > 0 || channelCount > 0 || bitRate > 0
}

internal fun parseChannelCount(raw: String?): Int {
    val s = raw?.trim()?.lowercase().orEmpty()
    if (s.isEmpty()) return 0
    s.toIntOrNull()?.let { if (it > 0) return it }
    return when {
        s.contains("7.1") -> 8
        s.contains("5.1") -> 6
        s.contains("2.1") -> 3
        s.contains("quad") || s.contains("4.0") -> 4
        s.contains("mono") -> 1
        s.contains("stereo") || s.contains("dual") -> 2
        else -> Regex("""\d+""").find(s)?.value?.toIntOrNull()?.takeIf { it > 0 } ?: 0
    }
}

internal fun readLocalAudioSpecs(file: File): AudioSpecs {
    val header = runCatching { AudioFileIO.read(file).audioHeader }.getOrNull() ?: return AudioSpecs()
    val sampleRate = runCatching { header.sampleRateAsNumber }.getOrDefault(0).coerceAtLeast(0)
    val bitDepth = runCatching { header.bitsPerSample }.getOrDefault(0).coerceAtLeast(0)
    val channels = runCatching { parseChannelCount(header.channels) }.getOrDefault(0).coerceAtLeast(0)
    val bitRate = runCatching { header.bitRateAsNumber.toInt() }.getOrDefault(0).coerceAtLeast(0)
    return AudioSpecs(samplingRate = sampleRate, bitDepth = bitDepth, channelCount = channels, bitRate = bitRate)
}

val Track.key get() = "${source.length}:$source$id"
val Track.albumGroup get() = (albumArtist.ifBlank { artist } to album)

enum class TrackSourceKind { LOCAL, SERVER, PLUGIN, RADIO }

val Track.isPluginTrack: Boolean get() = source.startsWith("plugin:")
val Track.isRadioTrack: Boolean get() =
    !isPluginTrack && (streamUrl.isNotEmpty() || source in setOf("radio", "radio-browser", "server-radio", "podcast", "Radio"))
val Track.isLocalTrack: Boolean get() = source.isEmpty() && streamUrl.isEmpty()
val Track.isServerTrack: Boolean get() = !isLocalTrack && !isPluginTrack && !isRadioTrack
val Track.sourceKind: TrackSourceKind get() = when {
    isPluginTrack -> TrackSourceKind.PLUGIN
    isRadioTrack -> TrackSourceKind.RADIO
    isLocalTrack -> TrackSourceKind.LOCAL
    else -> TrackSourceKind.SERVER
}

private val fingerprintNoise = Regex("""[\s\p{Punct}\u3000-\u303F\uFF00-\uFFEF]""")

/** Loose identity used to link the same song across local files, playlists and server copies. */
internal fun fingerprintOf(text: String) = fingerprintNoise.replace(text.lowercase(), "")

val Track.fingerprint: String get() = fingerprintOf(title) + "|" + fingerprintOf(artist)
enum class Loop(val label: String) { OFF("顺序播放"), ALL("列表循环"), ONE("单曲循环") }
enum class Appearance(val label: String) {
    SYSTEM("跟随系统"), DARK("深色"), LIGHT("浅色"),
    LIGHT_BLUE("浅蓝色"), LIGHT_PINK("浅粉色"),
}



@Serializable
enum class OverlayLyricsStyle { ONE_LINE, TWO_LINES, TWO_LINES_STAGGERED }
@Serializable
enum class Align(val label: String) { @SerialName("靠左") LEFT("靠左"), @SerialName("居中") CENTER("居中"), @SerialName("靠右") RIGHT("靠右") }
@Serializable
enum class Backdrop(val label: String) { @SerialName("纯色") PLAIN("纯色"), @SerialName("封面柔光") BLUR("封面模糊"), @SerialName("动态柔光") ANIMATED("动态模糊") }
@Serializable
enum class HomeSection(val label: String) {
    @SerialName("随机推荐") RANDOM("随机推荐"),
    @SerialName("最近添加") RECENT("最近添加"), @SerialName("最近播放") PLAYED("最近播放"),
    @SerialName("经常播放") FREQUENT("最常播放");

    companion object {
        fun parseKnownOrNull(raw: String): HomeSection? {
            val clean = raw.trim()
            if (clean.isEmpty()) return null
            return when (clean) {
                "随机推荐" -> RANDOM
                "最近添加" -> RECENT
                "最近播放" -> PLAYED
                "经常播放", "最常播放" -> FREQUENT
                else -> entries.firstOrNull { it.name.equals(clean, ignoreCase = true) }
            }
        }
    }
}

/**
 * Resilient serializer for `Set<HomeSection>` that filters out unknown/retired enum tokens
 * as strings during deserialization so schema evolution never triggers corrupt-session wipe.
 */
internal object SafeHomeSectionSetSerializer : kotlinx.serialization.KSerializer<Set<HomeSection>> {
    private val delegate = kotlinx.serialization.builtins.SetSerializer(HomeSection.serializer())
    override val descriptor: kotlinx.serialization.descriptors.SerialDescriptor = delegate.descriptor

    override fun serialize(encoder: kotlinx.serialization.encoding.Encoder, value: Set<HomeSection>) {
        delegate.serialize(encoder, value)
    }

    override fun deserialize(decoder: kotlinx.serialization.encoding.Decoder): Set<HomeSection> {
        val jsonDecoder = decoder as? kotlinx.serialization.json.JsonDecoder
            ?: return delegate.deserialize(decoder)
        val element = jsonDecoder.decodeJsonElement()
        val array = element as? kotlinx.serialization.json.JsonArray ?: return emptySet()
        val out = LinkedHashSet<HomeSection>(array.size)
        for (item in array) {
            val raw = (item as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { it.isString }?.content ?: continue
            HomeSection.parseKnownOrNull(raw)?.let { out += it }
        }
        return out
    }
}

/** Interface language. New locales use stable BCP-47 codes; the two legacy serial names
 *  ("中文" / "English") are kept so existing sessions keep loading. */
@Serializable
enum class Language(val label: String, val code: String) {
    @SerialName("中文") CHINESE("简体中文", "zh-CN"),
    @SerialName("繁體中文（台灣）") TRADITIONAL_TW("繁體中文（台灣）", "zh-TW"),
    @SerialName("繁體中文（香港）") TRADITIONAL_HK("繁體中文（香港）", "zh-HK"),
    @SerialName("English") ENGLISH("English", "en"),
    @SerialName("Deutsch") GERMAN("Deutsch", "de"),
    @SerialName("Français") FRENCH("Français", "fr"),
    @SerialName("Русский") RUSSIAN("Русский", "ru"),
    @SerialName("Español") SPANISH("Español", "es"),
    @SerialName("Português (Portugal)") PORTUGUESE_PT("Português (Portugal)", "pt-PT"),
    @SerialName("Português (Brasil)") PORTUGUESE_BR("Português (Brasil)", "pt-BR"),
    @SerialName("日本語") JAPANESE("日本語", "ja"),
    @SerialName("한국어") KOREAN("한국어", "ko"),
    @SerialName("Nederlands") DUTCH("Nederlands", "nl"),
    @SerialName("Italiano") ITALIAN("Italiano", "it"),
    @SerialName("Polski") POLISH("Polski", "pl"),
    @SerialName("Українська") UKRAINIAN("Українська", "uk"),
    @SerialName("Čeština") CZECH("Čeština", "cs"),
    @SerialName("Svenska") SWEDISH("Svenska", "sv"),
    @SerialName("Magyar") HUNGARIAN("Magyar", "hu");

    companion object {
        /** Parses an installer/UI locale string such as `ENGLISH|en`, `CHINESE`, `zh-TW`, or `English`. */
        fun parseOrNull(raw: String?): Language? {
            val cleaned = raw?.trim()?.takeIf { it.isNotEmpty() } ?: return null
            val tokens = cleaned.split('|', '\r', '\n').map { it.trim() }.filter { it.isNotEmpty() }
            for (token in tokens) {
                val upper = token.uppercase()
                entries.firstOrNull { it.name == upper }?.let { return it }
                val normalized = token.replace('_', '-').lowercase()
                entries.firstOrNull { it.code.lowercase() == normalized }?.let { return it }
                entries.firstOrNull { it.label.equals(token, ignoreCase = true) }?.let { return it }
                if (token == "中文") return CHINESE
            }
            return null
        }

        /** Maps the host OS locale to one of the 19 supported languages, defaulting to ENGLISH if unsupported. */
        fun detectSystem(): Language {
            val locale = java.util.Locale.getDefault()
            val tag = locale.toLanguageTag().lowercase()
            val lang = locale.language.lowercase()
            val country = locale.country.uppercase()
            val script = locale.script.lowercase()
            return when {
                lang == "zh" && (country == "HK" || country == "MO") -> TRADITIONAL_HK
                lang == "zh" && (country == "TW" || script == "hant" || tag.contains("hant")) -> TRADITIONAL_TW
                lang == "zh" -> CHINESE
                lang == "pt" && country == "BR" -> PORTUGUESE_BR
                lang == "pt" -> PORTUGUESE_PT
                lang == "de" -> GERMAN
                lang == "fr" -> FRENCH
                lang == "ru" -> RUSSIAN
                lang == "es" -> SPANISH
                lang == "ja" -> JAPANESE
                lang == "ko" -> KOREAN
                lang == "nl" -> DUTCH
                lang == "it" -> ITALIAN
                lang == "pl" -> POLISH
                lang == "uk" -> UKRAINIAN
                lang == "cs" -> CZECH
                lang == "sv" -> SWEDISH
                lang == "hu" -> HUNGARIAN
                else -> ENGLISH
            }
        }
    }
}

/**
 * Surface look of the whole interface. Each family is a complete built-in theme: the
 * frosted-glass cards keep the animated aurora backdrop, while the classic family is a
 * flat, solid desktop look that never starts those render tasks.
 */
@Serializable
enum class ThemeFamily(val label: String) {
    @SerialName("glass") GLASS("毛玻璃卡片"),
    @SerialName("classic") CLASSIC("经典主题"),
}

@Serializable
data class MpvConfig(
    val outputMode: String = "shared",   // shared | exclusive
    val device: String = "",
    val sampleRate: String = "auto",    // auto | 44100 | 48000 | 96000 | 192000
    val audioFormat: String = "auto",   // auto | s16 | s32 | float
    val buffer: String = "balanced",    // auto | low | balanced | safe
    val gapless: Boolean = true,
    val eqEnabled: Boolean = false,
    val eqPreset: String = "FLAT",
    val eqBands: List<Double> = AudioEqualizer.FLAT_BANDS,
)


/** Colour themes; each one supplies its own accents, background orbs and gradients. */
@Serializable
enum class ThemeStyle(val label: String) {
    @SerialName("樱花粉") SAKURA("樱花粉"), @SerialName("深海蓝") OCEAN("深海蓝"),
    @SerialName("紫罗兰") VIOLET("紫罗兰"), @SerialName("薄荷绿") MINT("薄荷绿")
}

/** Global interaction accents: independent hover and selection colours. */
@Serializable
enum class InteractionColor(val label: String) {
    @SerialName("pink") PINK("粉色"),
    @SerialName("light_blue") LIGHT_BLUE("浅蓝色"),
    @SerialName("blue") BLUE("蓝色"),
    @SerialName("purple") PURPLE("紫色"),
    @SerialName("white") WHITE("白色"),
}

internal fun InteractionColor.text() = when (this) {
    InteractionColor.PINK -> tr("粉色", "Pink")
    InteractionColor.LIGHT_BLUE -> tr("浅蓝色", "Light blue")
    InteractionColor.BLUE -> tr("蓝色", "Blue")
    InteractionColor.PURPLE -> tr("紫色", "Purple")
    InteractionColor.WHITE -> tr("白色", "White")
}

@Serializable
data class PlayEvent(
    val key: String,
    val playedAt: Long,
    val durationMs: Long = 0,
    val artist: String = "",
)

@Serializable
data class Session(val queue: List<Track> = emptyList(), val index: Int = 0, val position: Long = 0,
                   val overlay: Boolean = false, val sung: Int = 0xFFFFFF, val unsung: Int = 0xA8B6C8,
                   val server: String = "", val user: String = "", val updateFeed: String = "",
                   /** Fixed GitHub Releases updater; checked on start when installed. */
                   val autoUpdateCheck: Boolean = true,
                   val library: List<Track>? = null, val folders: List<String> = emptyList(),
                   val playlists: Map<String,List<Track>> = emptyMap(), val playlistVisibility: Map<String,Boolean> = emptyMap(), val favorites: List<Track> = emptyList(),
                   val history: List<Track> = emptyList(), val counts: Map<String,Int> = emptyMap(),
                   val historyPlayedAt: Map<String, Long> = emptyMap(),
                   val playEvents: List<PlayEvent> = emptyList(),
                   /** Column ids hidden by the user in song tables. */
                   val hiddenSongColumns: Set<String> = emptySet(),
                   val stations: List<Track> = emptyList(), val favoritePodcasts: List<PodcastShow> = emptyList(),
                   val loop: Loop = Loop.OFF, val shuffle: Boolean = false, val togetherSidebarOpen: Boolean = true,
                   val volume: Int = 80, val appearance: Appearance = Appearance.LIGHT,
                   val sidebarIconStyle: SidebarIconStyle = SidebarIconStyle.COLORED,
                   val onlineLyrics: Boolean = false,
                   val onlineLyricTrackKeys: Set<String> = emptySet(),
                   /** Per-song override, keyed by Track.key; true means prefer online lyrics for this song only. */
                   val songOnlineLyrics: Map<String, Boolean> = emptyMap(),
                   val autoNextOnError: Boolean = false,
                   /** Independent server-audio cache; new installs start with it enabled. */
                   val playbackCache: Boolean = true,
                   val cacheLimitMb: Int = 2048,
                   val cacheRetentionHours: Int = 168,
                   val cacheDirectory: String = "",
                   val mpv: MpvConfig = MpvConfig(),
                   val accounts: List<Account> = emptyList(), val bitrate: Int = 0, val format: String = "opus",
                   val scrobblePercent: Int = 70, val statsSource: String = "merged", val displayName: String = "", val autoScroll: Boolean = true,
                   val lyricWaveAnimation: Boolean = true,
                   val lyricAlign: Align = Align.CENTER, val titleAlign: Align = Align.LEFT,
                   /** Player-window lyric typography, independent from the desktop overlay. */
                   val playerLyricFontSize: Int = 0, val playerLyricSpacing: Int = 0,
                   val playerLyricSung: Int = -1, val playerLyricUnsung: Int = -1,
                   val playerLyricFollowCover: Boolean = true, val overlayLyricFollowCover: Boolean = true,
                   val playerLyricStyle: String = "DEFAULT",
                   val lyricServices: List<String> = emptyList(), val lyricSources: List<LyricSource> = emptyList(),
                   val coverSources: List<CoverSource> = emptyList(),
                   val radioSources: List<RadioSource> = emptyList(),
                   val backgroundMode: Backdrop = Backdrop.BLUR,
                   val backgroundUrl: String = "", val backgroundVideoUrl: String = "", val backgroundVideoFile: String = "", val downloadDir: String = "", val downloadQuality: String = "highest", val askDownloadQuality: Boolean = true, val playlistSync: List<SyncedPlaylist> = emptyList(), val checkActiveSec: Int = 3, val checkIdleSec: Int = 30, val checkTraySec: Int = 60,
                   val uploads: UploadSettings = UploadSettings(), val uploadLog: List<UploadLogEntry> = emptyList(),
                   val hiddenPages: Set<String> = emptySet(), val navOrder: List<String> = emptyList(), @Serializable(with = SafeHomeSectionSetSerializer::class) val hiddenHome: Set<HomeSection> = emptySet(), val onlineArtwork: Boolean = true, val shortcuts: Map<String, String> = emptyMap(),
                   val overlayX: Int = Int.MIN_VALUE, val overlayY: Int = Int.MIN_VALUE, val overlayWidth: Int = 720,
                   val overlayFontSize: Int = 30, val overlayLocked: Boolean = false,
                   val closeToTray: Boolean = true,
                   val crossfadeEnabled: Boolean = false, val crossfadeSeconds: Float = 1.5f,
                   val overlayBackgroundOpacity: Float = 0f, val overlayTextOpacity: Float = 1f,
                   val overlayLyricsStyle: OverlayLyricsStyle = OverlayLyricsStyle.TWO_LINES,
                   val language: Language = Language.CHINESE, val style: ThemeStyle = ThemeStyle.SAKURA, val accentColorHex: String = "",
                   /** Fresh installs start with the flat classic theme in light mode. */
                   val themeFamily: ThemeFamily = ThemeFamily.CLASSIC,
                   val hoverColor: InteractionColor = InteractionColor.LIGHT_BLUE,
                   val selectionColor: InteractionColor = InteractionColor.BLUE,
                   /** Optional #RRGGBB overrides for the WinUI client; empty means use the enum colour. */
                   val hoverColorHex: String = "", val selectionColorHex: String = "",
                   /** 0 = show the custom background at full brightness, 1 = fully dimmed. */
                   val backgroundDim: Float = 0f,
                   /** Gaussian blur radius in DIP for the custom background, 0 = sharp. */
                   val backgroundBlur: Float = 0f,
                   /** File name inside the user data `backgrounds` folder, or blank. */
                   val backgroundFile: String = "",
                   /** When true, all pages follow current track's dynamic cover background & palette; default false (Now Playing only). */
                   val globalCoverBackground: Boolean = false,
                   /** Configured together-server base URL (LAN or public, e.g. https://music.example.com/together). */
                   val togetherServerUrl: String = "",
                   /** Optional explicit account key bound to togetherServerUrl for Subsonic auth isolation. */
                   val togetherAccountKey: String = "",
                   /** When true, collapse duplicate quality versions of the same song into one row in lists/search. */
                   val mergeVersions: Boolean = false,
                   /** Preferred quality version when collapsing: highest | master | spatial | hires | lossless | lossy. */
                   val versionPreference: String = "highest",
                   /** Per-song manually selected quality version: TrackVersions.groupKey(track) -> track.key. */
                   val manualTrackVersions: Map<String, String> = emptyMap())

@Serializable
data class Account(
    val address: String,
    val user: String,
    val label: String = "",
    val enabled: Boolean = true,
    val protocol: String = "subsonic",
    val publicAddress: String = "",
    val serverType: String = "",
    val serverVersion: String = "",
    val apiVersion: String = "",
    /** Stable per-account unique server identifier isolating same-domain multi-account state/caches/DPAPI. */
    val serverId: String = "",
    /** Remote server identity (`Id` for Jellyfin/Emby, `machineIdentifier` for Plex) for H1 LAN verification. */
    val remoteServerId: String = "",
) {
    val key get() = "$address#$user"

    val effectiveServerId: String
        get() = ServerScopedId.deriveServerId(protocol, address, user, serverId)

    val isLanEndpoint: Boolean
        get() = runCatching {
            val host = java.net.URI(address.trim()).host.orEmpty()
            HttpClients.isPrivateHost(host)
        }.getOrDefault(false)
}

class SessionFile(private val path: Path) {
    /** Location of session.json, used to place caches beside it. */
    fun pathOf(): Path = path
    private fun credentialPath(address: String, user: String): Path {
        val key = java.security.MessageDigest.getInstance("SHA-256").digest("$address\u0000$user".toByteArray())
        return path.resolveSibling("login-" + java.util.HexFormat.of().formatHex(key))
    }

    private fun scopedCredentialPath(serverId: String): Path {
        val key = java.security.MessageDigest.getInstance("SHA-256").digest("serverId\u0000$serverId".toByteArray(Charsets.UTF_8))
        return path.resolveSibling("login-srv-" + java.util.HexFormat.of().formatHex(key))
    }

    private fun externalApiKeyPath(scope: String, sourceId: String): Path {
        val key = java.security.MessageDigest.getInstance("SHA-256")
            .digest("extkey\u0000${scope.lowercase()}\u0000${sourceId.trim()}".toByteArray(Charsets.UTF_8))
        return path.resolveSibling("extkey-" + java.util.HexFormat.of().formatHex(key))
    }

    private fun writeDpapiBlobAtomic(target: Path, secret: String?) {
        if (secret == null) {
            java.nio.file.Files.deleteIfExists(target)
            return
        }
        val protected = com.sun.jna.platform.win32.Crypt32Util.cryptProtectData(secret.toByteArray(Charsets.UTF_8))
        java.nio.file.Files.createDirectories(target.parent)
        val temp = java.nio.file.Files.createTempFile(target.parent, "dpapi-", ".tmp")
        try {
            java.nio.file.Files.write(temp, protected)
            try {
                java.nio.file.Files.move(temp, target, java.nio.file.StandardCopyOption.ATOMIC_MOVE, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
            } catch (_: AtomicMoveNotSupportedException) {
                java.nio.file.Files.move(temp, target, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
            }
        } finally {
            java.nio.file.Files.deleteIfExists(temp)
        }
    }

    private fun readDpapiBlob(target: Path): String? {
        if (!java.nio.file.Files.isRegularFile(target)) return null
        val bytes = com.sun.jna.platform.win32.Crypt32Util.cryptUnprotectData(java.nio.file.Files.readAllBytes(target))
        return try { bytes.toString(Charsets.UTF_8) } finally { bytes.fill(0) }
    }

    /** Stores or removes an account secret scoped by `serverId` (same-domain multi-account isolated). */
    fun rememberLoginForAccount(account: Account, secret: String?) {
        writeDpapiBlobAtomic(scopedCredentialPath(account.effectiveServerId), secret)
        if (secret == null) {
            java.nio.file.Files.deleteIfExists(credentialPath(account.address, account.user))
        }
    }

    /** Restores an account secret scoped by `serverId`, with seamless fallback to legacy address#user storage. */
    fun restoredSecretForAccount(account: Account): String? {
        readDpapiBlob(scopedCredentialPath(account.effectiveServerId))?.let { return it }
        return readDpapiBlob(credentialPath(account.address, account.user))
    }

    /** Stores or deletes an optional DPAPI-encrypted API key for an external lyric/cover source. */
    fun rememberExternalApiKey(scope: String, sourceId: String, apiKey: String?) {
        val clean = apiKey?.trim()?.takeIf { it.isNotEmpty() }
        writeDpapiBlobAtomic(externalApiKeyPath(scope, sourceId), clean)
    }

    /** Restores an optional DPAPI-encrypted API key for an external lyric/cover source. */
    fun restoredExternalApiKey(scope: String, sourceId: String): String? =
        readDpapiBlob(externalApiKeyPath(scope, sourceId))

    fun rememberLogin(address: String, user: String, password: String?) {
        writeDpapiBlobAtomic(credentialPath(address, user), password)
    }

    /** Raw secret (Jellyfin API key) for accounts that are not Subsonic. */
    fun restoredSecret(address: String, user: String): String? =
        readDpapiBlob(credentialPath(address, user))

    fun rememberUploadPassword(accountKey: String, password: String?) {
        val digest = java.security.MessageDigest.getInstance("SHA-256").digest(("upload\u0000" + accountKey).toByteArray())
        val target = path.resolveSibling("upload-" + java.util.HexFormat.of().formatHex(digest))
        if (password == null) {
            java.nio.file.Files.deleteIfExists(target)
            return
        }
        val protected = com.sun.jna.platform.win32.Crypt32Util.cryptProtectData(password.toByteArray())
        java.nio.file.Files.createDirectories(target.parent)
        val temp = java.nio.file.Files.createTempFile(target.parent, "upload-", ".tmp")
        try {
            java.nio.file.Files.write(temp, protected)
            java.nio.file.Files.move(temp, target, java.nio.file.StandardCopyOption.ATOMIC_MOVE, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
        } finally {
            java.nio.file.Files.deleteIfExists(temp)
        }
    }

    fun restoredUploadPassword(accountKey: String): String? {
        val digest = java.security.MessageDigest.getInstance("SHA-256").digest(("upload\u0000" + accountKey).toByteArray())
        val target = path.resolveSibling("upload-" + java.util.HexFormat.of().formatHex(digest))
        if (!java.nio.file.Files.isRegularFile(target)) return null
        val bytes = com.sun.jna.platform.win32.Crypt32Util.cryptUnprotectData(java.nio.file.Files.readAllBytes(target))
        return try { bytes.toString(Charsets.UTF_8) } finally { bytes.fill(0) }
    }

    fun restoredPassword(address: String, user: String): String? {
        val target = credentialPath(address, user)
        if (!java.nio.file.Files.isRegularFile(target)) return null
        val bytes = com.sun.jna.platform.win32.Crypt32Util.cryptUnprotectData(java.nio.file.Files.readAllBytes(target))
        return try { bytes.toString(Charsets.UTF_8) } finally { bytes.fill(0) }
    }

    fun restoredServer(address: String, user: String, sourceKey: String? = null): Subsonic? {
        val target = credentialPath(address, user)
        if (!java.nio.file.Files.isRegularFile(target)) return null
        val bytes = com.sun.jna.platform.win32.Crypt32Util.cryptUnprotectData(java.nio.file.Files.readAllBytes(target))
        return try { Subsonic(address, user, bytes.toString(Charsets.UTF_8), sourceKey) } finally { bytes.fill(0) }
    }

    val artworkCache:Path get()=path.parent.resolve("artwork")
    /** Wallpapers uploaded from disk live beside session.json so the original can move. */
    val backgroundDir:Path get()=path.parent.resolve("backgrounds")

    /** Copies an uploaded image into [backgroundDir] and returns the stored file name. */
    fun storeBackground(name: String, bytes: ByteArray): String {
        Files.createDirectories(backgroundDir)
        // Content-addressed names keep Chinese or duplicated file names from colliding and
        // make re-applying the same picture reuse one file.
        val digest = java.security.MessageDigest.getInstance("SHA-256").digest(bytes)
        val hash = java.util.HexFormat.of().formatHex(digest).take(16)
        val ext = name.substringAfterLast('.', "").lowercase().filter { it.isLetterOrDigit() }.take(5)
        val clean = "wallpaper-$hash" + if (ext.isEmpty()) "" else ".$ext"
        Files.write(backgroundDir.resolve(clean), bytes)
        return clean
    }

    /** Stored wallpaper bytes; a name that would escape the folder is rejected. */
    fun backgroundBytes(name: String): ByteArray? {
        if (name.isBlank()) return null
        val dir = backgroundDir.toAbsolutePath().normalize()
        val file = dir.resolve(name.substringAfterLast('/').substringAfterLast('\\')).normalize()
        if (!file.startsWith(dir) || !Files.isRegularFile(file)) return null
        if (Files.size(file) !in 1..(24L * 1024 * 1024)) return null
        return Files.readAllBytes(file)
    }

    /** Stored video background path; the caller owns playback and must not treat it as an image. */
    fun backgroundVideoPath(name: String): Path? {
        if (name.isBlank()) return null
        val dir = backgroundDir.toAbsolutePath().normalize()
        val file = dir.resolve(name.substringAfterLast('/').substringAfterLast('\\')).normalize()
        return file.takeIf { it.startsWith(dir) && Files.isRegularFile(it) && Files.size(it) > 0 }
    }

    /** Copies a potentially large video into [backgroundDir] without loading it into the heap. */
    fun storeBackgroundVideo(source: java.io.File, maxBytes: Long = 512L * 1024 * 1024): String {
        require(source.isFile) { tr("找不到视频文件", "The video file was not found") }
        require(source.length() in 1..maxBytes) { tr("视频需小于 512 MiB", "The video must be smaller than 512 MiB") }
        Files.createDirectories(backgroundDir)
        val digest = java.security.MessageDigest.getInstance("SHA-256")
        Files.newInputStream(source.toPath()).use { input ->
            val buffer = ByteArray(1024 * 1024)
            while (true) {
                val read = input.read(buffer)
                if (read < 0) break
                digest.update(buffer, 0, read)
            }
        }
        val hash = java.util.HexFormat.of().formatHex(digest.digest()).take(16)
        val ext = source.name.substringAfterLast('.', "").lowercase().filter { it.isLetterOrDigit() }.take(5)
        val clean = "video-$hash" + if (ext.isEmpty()) "" else ".$ext"
        val target = backgroundDir.resolve(clean)
        if (!Files.isRegularFile(target)) {
            val temp = Files.createTempFile(backgroundDir, "video-", ".tmp")
            Files.copy(source.toPath(), temp, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
            Files.move(temp, target, java.nio.file.StandardCopyOption.REPLACE_EXISTING)
        }
        return clean
    }
    val showSignal:Path get()=path.resolveSibling("show.signal")
    private val json = Json {
        ignoreUnknownKeys = true
        coerceInputValues = true
    }
    fun read(): Session {
        // A truly fresh install starts with the light-blue classic theme; existing sessions
        // keep their stored appearance (or the historical light default when the field is absent).
        if (Files.notExists(path)) return factorySession()
        val text = Files.readString(path)
        val decoded = try {
            json.decodeFromString<Session>(text).withDecodedMetadata()
        } catch (e: Exception) {
            // Keep the unreadable file instead of letting the fallback session overwrite it.
            runCatching {
                Files.move(
                    path,
                    path.resolveSibling("${path.fileName}.corrupt-${System.currentTimeMillis()}"),
                    StandardCopyOption.REPLACE_EXISTING,
                )
            }
            throw e
        }
        // Migrate pre-split lyrics settings and strip retired platform placeholder IDs smoothly.
        val validPageNames = Page.entries.map { it.name }.toSet()
        val normalizedDownloadQuality = normalizeDownloadQuality(decoded.downloadQuality)
        val lyricMigrated = decoded.copy(
            downloadQuality = normalizedDownloadQuality,
            playerLyricFontSize = decoded.playerLyricFontSize.takeIf { it in 12..36 } ?: 18,
            playerLyricSpacing = decoded.playerLyricSpacing.takeIf { it in 4..32 } ?: 12,
            playerLyricSung = if (decoded.playerLyricSung == -1) decoded.sung else decoded.playerLyricSung,
            playerLyricUnsung = if (decoded.playerLyricUnsung == -1) decoded.unsung else decoded.playerLyricUnsung,
            hiddenPages = decoded.hiddenPages.filterTo(linkedSetOf()) { it in validPageNames },
            navOrder = decoded.navOrder.filter { it in validPageNames }.distinct(),
        )
        return lyricMigrated
    }
    /**
     * Fresh profile: factory preferences with no personal/device-specific data.
     * Honors an initial `locale.txt` written by the installer if present, falling back to OS locale.
     */
    fun factorySession(): Session {
        val installerLanguage = try {
            val localeFile = path.resolveSibling("locale.txt")
            if (Files.isRegularFile(localeFile)) Language.parseOrNull(Files.readString(localeFile)) else null
        } catch (e: Exception) {
            DiagLogger.warn("SessionFile", "Could not read initial locale.txt: ${e.message}")
            null
        }
        return FactoryDefaults.fresh(
            backgroundFile = "",
            language = installerLanguage ?: Language.detectSystem(),
        )
    }

    fun write(session: Session) {
        Files.createDirectories(path.parent)
        val temp = Files.createTempFile(path.parent, "session-", ".tmp")
        try {
            Files.writeString(temp, json.encodeToString(session))
            try { Files.move(temp, path, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING) }
            catch (_: AtomicMoveNotSupportedException) { Files.move(temp, path, StandardCopyOption.REPLACE_EXISTING) }
        } finally { Files.deleteIfExists(temp) }
    }
}

private val extensions = setOf("mp3","flac","ogg","oga","opus","m4a","mp4","aac","wav","aiff","aif","ape","wma","alac","dsf","dff","wv")
data class Scan(val tracks: List<Track>, val warnings: List<String>)
fun scanFolder(root: Path, indexed: Map<String,Track> = emptyMap()): Scan {
    require(Files.isDirectory(root)) { tf("文件夹不可用：%s", "Folder is unavailable: %s", root) }
    val tracks = mutableListOf<Track>()
    val warnings = mutableListOf<String>()
    Files.walkFileTree(root, object : SimpleFileVisitor<Path>() {
        override fun visitFile(file: Path, attrs: BasicFileAttributes): FileVisitResult {
            if (attrs.isRegularFile && file.extension.lowercase() in extensions) {
                val path=file.toAbsolutePath().toString()
                val previous=indexed[path]
                if(previous!=null && previous.fileBytes==attrs.size() && previous.modified==attrs.lastModifiedTime().toMillis() &&
                    previous.durationMs > 0L && previous.format.isNotEmpty() &&
                    (previous.samplingRate > 0 || previous.bitRate > 0)) {
                    tracks+=previous
                    return FileVisitResult.CONTINUE
                }
                val audio = try { AudioFileIO.read(file.toFile()) } catch (e: Exception) {
                    warnings += tf("%s：无法读取标签（%s）", "%s: could not read tags (%s)", file.fileName, e.javaClass.simpleName); null
                }
                val tag = audio?.tag
                val header = audio?.audioHeader
                val durationMs = runCatching { (header?.trackLength ?: 0).coerceAtLeast(0).toLong() * 1000L }.getOrDefault(0L)
                val samplingRate = runCatching { header?.sampleRateAsNumber ?: 0 }.getOrDefault(0).coerceAtLeast(0)
                val bitDepth = runCatching { header?.bitsPerSample ?: 0 }.getOrDefault(0).coerceAtLeast(0)
                val channelCount = runCatching { parseChannelCount(header?.channels) }.getOrDefault(0).coerceAtLeast(0)
                val bitRate = runCatching { header?.bitRateAsNumber?.toInt() ?: 0 }.getOrDefault(0).coerceAtLeast(0)
                val format = file.extension.uppercase()
                val filename=file.toFile().nameWithoutExtension
                val parts=filename.split(" - ",limit=2)
                val title=tag?.getFirst(FieldKey.TITLE).orEmpty().ifBlank { filename }
                val infer=title==filename && parts.size==2
                tracks += Track(path,if(infer) parts[1].trim() else title,
                    tag?.getFirst(FieldKey.ARTIST).orEmpty().ifBlank { if(infer) parts[0].trim() else tr("未知歌手", "Unknown artist") },
                    tag?.getFirst(FieldKey.ALBUM).orEmpty().ifBlank { file.parent?.fileName?.toString() ?: tr("本地音乐", "Local music") },
                    number=tag?.getFirst(FieldKey.TRACK)?.substringBefore('/')?.toIntOrNull() ?: 0,
                    albumArtist=tag?.getFirst(FieldKey.ALBUM_ARTIST).orEmpty(),
                    disc=tag?.getFirst(FieldKey.DISC_NO)?.substringBefore('/')?.toIntOrNull() ?: 0,
                    fileBytes=attrs.size(),modified=attrs.lastModifiedTime().toMillis(),
                    durationMs=durationMs,format=format,
                    samplingRate=samplingRate,bitDepth=bitDepth,channelCount=channelCount,bitRate=bitRate)
            }
            return FileVisitResult.CONTINUE
        }
        override fun visitFileFailed(file: Path, exc: IOException): FileVisitResult {
            warnings += "$file：${exc.localizedMessage}"; return FileVisitResult.CONTINUE
        }
    })
    return Scan(tracks.sortedWith(compareBy({ it.album }, { it.id })), warnings)
}

/**
 * Text files around music (LRC, playlists, server JSON) come in every encoding imaginable:
 * UTF-8 with or without BOM, UTF-16 with a BOM, or legacy GB18030 from Chinese taggers.
 * Decoding strictly as UTF-8 first and only then falling back keeps mojibake out of the lyrics.
 */
internal fun Session.playerLyricSize(): Int = playerLyricFontSize.takeIf { it in 12..36 } ?: 18
internal fun Session.playerLyricGap(): Int = playerLyricSpacing.takeIf { it in 4..32 } ?: 12
internal fun Session.playerLyricSungColor(): Int = if (playerLyricSung == -1) sung else playerLyricSung
internal fun Session.playerLyricUnsungColor(): Int = if (playerLyricUnsung == -1) unsung else playerLyricUnsung

/**
 * Some servers (notably Jellyfin libraries populated by older importers) double-escape
 * non-ASCII metadata, so JSON decoding leaves the literal six-character sequence `\uXXXX`
 * in a title. Decode only those literal escapes; already decoded text, Chinese characters,
 * and ordinary backslashes are left untouched. This runs at the data boundary, never as a
 * UI-only display substitution.
 */
internal fun decodeLiteralUnicodeEscapes(value: String): String {
    val first = value.indexOf("\\u")
    if (first < 0) return value
    val out = StringBuilder(value.length)
    var index = 0
    while (index < value.length) {
        if (value[index] == '\\' && index + 5 < value.length && value[index + 1] == 'u') {
            val hex = value.substring(index + 2, index + 6)
            val code = hex.toIntOrNull(16)
            if (code != null) {
                out.append(code.toChar())
                index += 6
                continue
            }
        }
        out.append(value[index])
        index++
    }
    return out.toString()
}

internal fun Track.withDecodedMetadata(): Track {
    val title = decodeLiteralUnicodeEscapes(title)
    val artist = decodeLiteralUnicodeEscapes(artist)
    val album = decodeLiteralUnicodeEscapes(album)
    val albumArtist = decodeLiteralUnicodeEscapes(albumArtist)
    return if (title != this.title || artist != this.artist || album != this.album || albumArtist != this.albumArtist) {
        copy(title = title, artist = artist, album = album, albumArtist = albumArtist)
    } else this
}

private fun Session.withDecodedMetadata(): Session = copy(
    queue = queue.map { it.withDecodedMetadata() },
    library = library?.map { it.withDecodedMetadata() },
    favorites = favorites.map { it.withDecodedMetadata() },
    history = history.map { it.withDecodedMetadata() },
    playlists = playlists.mapValues { (_, tracks) -> tracks.map { it.withDecodedMetadata() } },
    stations = stations.map { it.withDecodedMetadata() },
)

private val lyricSidecarExtensions = listOf("lrc", "srt", "vtt", "txt")

private fun scoreDecodedCandidate(charsetName: String, text: String, rawBytes: ByteArray): Double {
    if (text.isEmpty()) return -1000.0
    val gb18030Cs = runCatching { java.nio.charset.Charset.forName("GB18030") }.getOrNull()
    val big5Cs = runCatching { java.nio.charset.Charset.forName("Big5") }.getOrNull()
    val gb2312Enc = runCatching { java.nio.charset.Charset.forName("GB2312").newEncoder() }.getOrNull()
    val big5Enc = big5Cs?.newEncoder()
    var score = 0.0
    var nonAscii = 0
    var cjkCount = 0
    var gbL1 = 0
    var big5L1 = 0
    var kanaCount = 0
    var hangulCount = 0
    for (ch in text) {
        val code = ch.code
        if (code < 0x80) {
            if (code < 0x20 && ch != '\n' && ch != '\r' && ch != '\t') score -= 12.0
            continue
        }
        nonAscii++
        when {
            ch == '\uFFFD' -> score -= 30.0
            code in 0x80..0x9F -> score -= 15.0
            code in 0x3040..0x30FF -> { // Hiragana & Katakana
                kanaCount++
                score += 3.6
            }
            code in 0xAC00..0xD7A3 || code in 0x1100..0x11FF || code in 0x3130..0x318F -> { // Hangul
                hangulCount++
                score += 3.5
            }
            code in 0x4E00..0x9FFF || code in 0xF900..0xFAFF -> { // CJK Unified + Compatibility Ideographs
                cjkCount++
                if (code in 0xF900..0xFAFF) {
                    // CJK Compatibility Ideographs rarely appear in normal lyrics; common artifact of EUC-KR misdecode.
                    score -= 3.0
                    continue
                }
                val isGb = gb2312Enc?.canEncode(ch) == true
                val isGbL1 = if (isGb && gb18030Cs != null) {
                    val b = runCatching { ch.toString().toByteArray(gb18030Cs) }.getOrNull()
                    b != null && b.size == 2 && (b[0].toInt() and 0xFF) in 0xB0..0xD7
                } else false
                if (isGbL1) gbL1++

                val isBig5L1 = if (big5Enc != null && big5Enc.canEncode(ch)) {
                    val b = runCatching { ch.toString().toByteArray(big5Cs) }.getOrNull()
                    b != null && b.size == 2 && (b[0].toInt() and 0xFF) in 0xA4..0xC6
                } else false
                if (isBig5L1) big5L1++

                when (charsetName) {
                    "GB18030" -> score += when {
                        isGbL1 -> 3.2
                        isGb -> 0.4
                        else -> -1.8
                    }
                    "Big5" -> score += if (isBig5L1) 3.1 else -1.5
                    "EUC-KR" -> score -= 1.5 // Modern Korean lyrics are overwhelmingly Hangul, not mixed Hanja.
                    "Shift_JIS" -> score += if (isGbL1 || isBig5L1) 2.0 else -1.0
                    else -> score -= 0.8
                }
            }
            code in 0x3000..0x303F || code in 0xFF01..0xFF60 -> score += 1.2 // Fullwidth punctuation
            code in 0xFF61..0xFF9F -> score -= 2.5 // Halfwidth katakana noise
            code in 0xE000..0xF8FF -> score -= 10.0 // Private use area
            else -> score -= 0.5
        }
    }
    if (charsetName == "EUC-KR" && nonAscii > 0) {
        // Real Korean lyrics have >= 65% Hangul among non-ASCII characters; random GBK-as-EUC-KR fails this.
        if (hangulCount * 100 >= nonAscii * 65) score += hangulCount * 1.2
        else score -= nonAscii * 2.0
    }
    if (charsetName == "Shift_JIS" && nonAscii > 0) {
        if (kanaCount * 100 >= nonAscii * 25) score += kanaCount * 1.2
        else if (kanaCount == 0 && cjkCount > 0) score -= cjkCount * 1.5
    }
    if (charsetName == "GB18030" && cjkCount > 0 && kanaCount == 0 && hangulCount == 0 && gbL1 >= big5L1) {
        score += 1.5
    }
    if (charsetName == "Big5" && cjkCount > 0 && kanaCount == 0 && hangulCount == 0 && big5L1 > gbL1) {
        score += 2.0
    }
    return score
}

internal fun decodeText(bytes: ByteArray): String {
    if (bytes.isEmpty()) return ""
    // 1. BOM detection (UTF-32 must precede UTF-16LE because both start with FF FE).
    if (bytes.size >= 4 && bytes[0] == 0x00.toByte() && bytes[1] == 0x00.toByte() && bytes[2] == 0xFE.toByte() && bytes[3] == 0xFF.toByte()) {
        return runCatching { String(bytes, 4, bytes.size - 4, java.nio.charset.Charset.forName("UTF-32BE")) }.getOrElse { "" }
    }
    if (bytes.size >= 4 && bytes[0] == 0xFF.toByte() && bytes[1] == 0xFE.toByte() && bytes[2] == 0x00.toByte() && bytes[3] == 0x00.toByte()) {
        return runCatching { String(bytes, 4, bytes.size - 4, java.nio.charset.Charset.forName("UTF-32LE")) }.getOrElse { "" }
    }
    if (bytes.size >= 3 && bytes[0] == 0xEF.toByte() && bytes[1] == 0xBB.toByte() && bytes[2] == 0xBF.toByte()) {
        return String(bytes, 3, bytes.size - 3, Charsets.UTF_8)
    }
    if (bytes.size >= 2 && bytes[0] == 0xFF.toByte() && bytes[1] == 0xFE.toByte()) {
        return String(bytes, 2, bytes.size - 2, Charsets.UTF_16LE)
    }
    if (bytes.size >= 2 && bytes[0] == 0xFE.toByte() && bytes[1] == 0xFF.toByte()) {
        return String(bytes, 2, bytes.size - 2, Charsets.UTF_16BE)
    }

    // 2. Strict UTF-8 (throws on any invalid byte sequence so we never silently swallow bytes into U+FFFD).
    runCatching {
        Charsets.UTF_8.newDecoder()
            .onMalformedInput(java.nio.charset.CodingErrorAction.REPORT)
            .onUnmappableCharacter(java.nio.charset.CodingErrorAction.REPORT)
            .decode(java.nio.ByteBuffer.wrap(bytes))
            .toString()
    }.getOrNull()?.let { return it }

    // 3. Strict East Asian & legacy fallback with scoring (GB18030 / Big5 / Shift_JIS / EUC-KR / windows-1252).
    val candidates = listOf("GB18030", "Big5", "Shift_JIS", "EUC-KR", "windows-1252")
    var bestText: String? = null
    var bestScore = Double.NEGATIVE_INFINITY
    for (name in candidates) {
        val cs = runCatching { java.nio.charset.Charset.forName(name) }.getOrNull() ?: continue
        val decoded = runCatching {
            cs.newDecoder()
                .onMalformedInput(java.nio.charset.CodingErrorAction.REPORT)
                .onUnmappableCharacter(java.nio.charset.CodingErrorAction.REPORT)
                .decode(java.nio.ByteBuffer.wrap(bytes))
                .toString()
        }.getOrNull() ?: continue
        val score = scoreDecodedCandidate(name, decoded, bytes)
        if (score > bestScore) {
            bestScore = score
            bestText = decoded
        }
    }
    if (bestText != null) return bestText

    // 4. Last-resort forgiving decode (preferring GB18030 over ISO-8859-1).
    return runCatching { String(bytes, java.nio.charset.Charset.forName("GB18030")) }
        .getOrElse { String(bytes, Charsets.ISO_8859_1) }
}

private fun findSidecarLyricFile(audioFile: File): File? {
    val parent = audioFile.parentFile ?: return null
    val stem = audioFile.nameWithoutExtension
    for (ext in lyricSidecarExtensions) {
        val exact = File(parent, "$stem.$ext")
        if (exact.isFile) return exact
    }
    return null
}

fun localExtras(track: Track): Pair<List<Cue>, ByteArray?> {
    val file = File(track.id)
    require(file.isFile) { tr("文件不可用，请检查 U 盘或文件夹：", "File not available, check the drive or folder: ") + file.name }
    val sidecar = findSidecarLyricFile(file)
    val tag = try { AudioFileIO.read(file).tag } catch (e: Exception) {
        System.err.println("标签读取失败：${file.name} (${e.javaClass.simpleName})"); null
    }
    val embedded = parseLrc(tag?.getFirst(FieldKey.LYRICS).orEmpty())
    val sidecarLines = if (sidecar != null && sidecar.isFile && sidecar.length() in 1L..(1024L * 1024L)) {
        runCatching { parseLrc(decodeText(sidecar.readBytes())) }.getOrDefault(emptyList())
    } else emptyList()
    // External sidecar .lrc/.srt/.vtt always wins when valid; embedded audio tag is fallback.
    val sidecarValid = sidecarLines.isNotEmpty() && sidecarLines.count { looksGarbled(it.text) } * 2 < sidecarLines.size
    val lines = if (sidecarValid) sidecarLines else embedded.ifEmpty { sidecarLines }
    return lines to artwork(file, tag)
}

private fun artwork(file: File,tag: org.jaudiotagger.tag.Tag?) =
    tag?.firstArtwork?.binaryData?.takeIf { it.size<=8*1024*1024 } ?: listOf("cover.jpg","folder.jpg","cover.png","folder.png","front.jpg","front.png")
        .map { File(file.parentFile, it) }.firstOrNull { it.isFile && it.length()<=8*1024*1024 }?.readBytes()

fun localArt(track: Track): ByteArray? {
    val file=File(track.id)
    if (!file.isFile) return null
    val tag = runCatching { AudioFileIO.read(file).tag }.getOrNull()
    return artwork(file, tag)
}
/** The name shown for an account: the user's own label, then the detected server type, then the login. */
internal fun Account.displayName(serverType: String? = null): String =
    label.ifBlank { serverType?.takeIf { it.isNotBlank() }?.replaceFirstChar { it.uppercase() } ?: user }
