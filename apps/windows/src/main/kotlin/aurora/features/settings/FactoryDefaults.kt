package aurora.features.settings

import java.nio.file.Files
import java.nio.file.StandardOpenOption
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.playback.*

/**
 * The single source of truth for first-run and restored defaults.
 *
 * Only personal preferences live here: no account, library, queue, history, playlist,
 * favourite, cache path or device-specific endpoint is ever part of a factory session.
 */
internal object FactoryDefaults {
    const val BACKGROUND_RESOURCE = "/aurora/default-background.png"
    const val BACKGROUND_FILE = "factory-background.png"

    /**
     * Copies the bundled wallpaper into the user's background directory and returns its
     * stable local name. The image is a resource, not a user path, so a fresh profile works
     * on any installation directory.
     */
    fun installBackground(file: SessionFile): String? = runCatching {
        val bytes = FactoryDefaults::class.java.getResourceAsStream(BACKGROUND_RESOURCE)
            ?.use { it.readBytes() }
            ?.takeIf { it.isNotEmpty() }
            ?: return null
        val directory = file.backgroundDir
        Files.createDirectories(directory)
        val target = directory.resolve(BACKGROUND_FILE)
        Files.write(
            target,
            bytes,
            StandardOpenOption.CREATE,
            StandardOpenOption.TRUNCATE_EXISTING,
            StandardOpenOption.WRITE,
        )
        BACKGROUND_FILE
    }.getOrNull()

    val DEFAULT_HIDDEN_PAGES: Set<String> = emptySet()

    val DEFAULT_NAV_ORDER: List<String> = listOf(
        "HOME",
        "SEARCH",
        "PLAYING",
        "TOGETHER",
        "LOCAL",
        "REMOTE",
        "STARS",
        "LISTS",
        "RECENT",
        "STATS",
        "OFFLINE_CACHE",
        "ONLINE_LIBRARY",
        "RADIOS",
        "AMBIENT",
    )

    val DEFAULT_SHORTCUTS: Map<String, String> = mapOf(
        "playPause" to "Space",
    )

    /** Complete first-run session; personal collections and device endpoints stay empty. */
    fun fresh(
        backgroundFile: String = "",
        language: Language = Language.detectSystem(),
    ): Session = Session(
        // Current tuned appearance, made consistent across every module.
        appearance = Appearance.DARK,
        sidebarIconStyle = SidebarIconStyle.COLORED,
        themeFamily = ThemeFamily.CLASSIC,
        style = ThemeStyle.OCEAN,
        hoverColor = InteractionColor.LIGHT_BLUE,
        selectionColor = InteractionColor.LIGHT_BLUE,
        language = language,
        titleAlign = Align.CENTER,

        // Plain dark background by default; global cover backdrop follows playing track.
        backgroundMode = Backdrop.PLAIN,
        backgroundFile = backgroundFile,
        backgroundDim = 0.3f,
        backgroundBlur = 10.0f,
        globalCoverBackground = true,

        // Current lyrics and desktop overlay preferences (screen coordinates stay automatic).
        overlay = false,
        overlayFontSize = 36,
        overlayLocked = false,
        overlayLyricsStyle = OverlayLyricsStyle.TWO_LINES_STAGGERED,
        overlayWidth = 700,
        overlayX = Int.MIN_VALUE,
        overlayY = Int.MIN_VALUE,
        overlayBackgroundOpacity = 0f,
        overlayTextOpacity = 1f,
        sung = 0xFFFFFF,
        unsung = 0x7418FC,
        playerLyricFontSize = 20,
        playerLyricSpacing = 20,
        playerLyricSung = 0xDB63FF,
        playerLyricUnsung = 0x09A8EC,
        playerLyricFollowCover = true,
        overlayLyricFollowCover = true,
        playerLyricStyle = "LUMINOUS",
        lyricAlign = Align.LEFT,
        autoScroll = true,
        lyricWaveAnimation = true,
        lyricSources = emptyList(),
        coverSources = emptyList(),
        radioSources = emptyList(),

        // Playback, window & cache preferences that are not tied to one physical output endpoint.
        mpv = MpvConfig(),
        volume = 100,
        format = "flac",
        bitrate = 0,
        scrobblePercent = 100,
        statsSource = "merged",
        playbackCache = true,
        cacheLimitMb = 8192,
        cacheRetentionHours = 168,
        autoNextOnError = false,
        autoUpdateCheck = true,
        loop = Loop.ALL,
        shuffle = true,
        closeToTray = true,
        togetherSidebarOpen = false,
        checkActiveSec = 3,
        checkIdleSec = 30,
        checkTraySec = 60,

        // Current online/library presentation choices.
        onlineArtwork = false,
        shortcuts = DEFAULT_SHORTCUTS,
        hiddenPages = DEFAULT_HIDDEN_PAGES,
        navOrder = DEFAULT_NAV_ORDER,
        hiddenHome = emptySet(),

        // Personal/session data is intentionally absent.
        queue = emptyList(),
        library = null,
        folders = emptyList(),
        playlists = emptyMap(),
        favorites = emptyList(),
        history = emptyList(),
        historyPlayedAt = emptyMap(),
        playEvents = emptyList(),
        counts = emptyMap(),
        accounts = emptyList(),
        server = "",
        user = "",
        displayName = "",
        togetherServerUrl = "",
        updateFeed = "",
        downloadDir = "",
        cacheDirectory = "",
        uploadLog = emptyList(),
    )

    /**
     * Restores factory preferences while retaining the content the user must not lose.
     * Playback history, counts, queue, account credentials in defaults, upload logs and
     * device endpoints are reset; accounts and library collections are retained.
     */
    fun restore(current: Session, backgroundFile: String = ""): Session = fresh(
        backgroundFile = backgroundFile,
        language = current.language,
    ).copy(
        accounts = current.accounts,
        library = current.library,
        folders = current.folders,
        favorites = current.favorites,
        playlists = current.playlists,
        playlistVisibility = current.playlistVisibility,
        stations = current.stations,
        favoritePodcasts = current.favoritePodcasts,
        lyricSources = current.lyricSources,
        coverSources = current.coverSources,
        radioSources = current.radioSources,
        server = current.server,
        user = current.user,
    )
}
