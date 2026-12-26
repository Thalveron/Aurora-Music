package aurora

import org.junit.Rule
import org.junit.rules.TemporaryFolder
import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.settings.*

class FactoryDefaultsTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun freshProfileUsesFactoryPreferencesAndContainsNoPersonalData() {
        val file = SessionFile(temp.root.resolve("session.json").toPath())
        val session = file.read()

        assertEquals(Appearance.DARK, session.appearance)
        assertEquals(ThemeFamily.CLASSIC, session.themeFamily)
        assertEquals(ThemeStyle.OCEAN, session.style)
        assertEquals(InteractionColor.LIGHT_BLUE, session.hoverColor)
        assertEquals(InteractionColor.LIGHT_BLUE, session.selectionColor)
        assertEquals(Backdrop.PLAIN, session.backgroundMode)
        assertEquals("", session.backgroundFile)
        assertEquals(0.3f, session.backgroundDim)
        assertEquals(10.0f, session.backgroundBlur)
        assertTrue(session.globalCoverBackground)
        assertEquals(FactoryDefaults.DEFAULT_HIDDEN_PAGES, session.hiddenPages)
        assertEquals(FactoryDefaults.DEFAULT_NAV_ORDER, session.navOrder)
        assertTrue(session.hiddenHome.isEmpty())
        assertFalse(session.togetherSidebarOpen)
        assertTrue(session.closeToTray)
        assertEquals(Loop.ALL, session.loop)
        assertTrue(session.shuffle)
        assertEquals("flac", session.format)
        assertEquals(8192, session.cacheLimitMb)
        assertEquals(100, session.volume)
        assertFalse(session.overlay)
        assertEquals(OverlayLyricsStyle.TWO_LINES_STAGGERED, session.overlayLyricsStyle)
        assertEquals(36, session.overlayFontSize)
        assertEquals(700, session.overlayWidth)
        assertFalse(session.overlayLocked)
        assertEquals(Int.MIN_VALUE, session.overlayX)
        assertEquals(Int.MIN_VALUE, session.overlayY)
        assertEquals(0x7418FC, session.unsung)
        assertEquals("LUMINOUS", session.playerLyricStyle)
        assertTrue(session.autoScroll)
        assertTrue(session.lyricWaveAnimation)
        assertEquals(Align.LEFT, session.lyricAlign)
        assertEquals(20, session.playerLyricFontSize)
        assertEquals(20, session.playerLyricSpacing)
        assertEquals(0xDB63FF, session.playerLyricSung)
        assertEquals(0x09A8EC, session.playerLyricUnsung)
        assertTrue(session.playerLyricFollowCover)
        assertTrue(session.overlayLyricFollowCover)
        assertFalse(session.onlineArtwork)
        assertEquals(FactoryDefaults.DEFAULT_SHORTCUTS, session.shortcuts)

        // Privacy redline: zero personal, server, local-path, or machine-specific state.
        assertTrue(session.accounts.isEmpty())
        assertTrue(session.folders.isEmpty())
        assertNull(session.library)
        assertTrue(session.favorites.isEmpty())
        assertTrue(session.playlists.isEmpty())
        assertTrue(session.history.isEmpty())
        assertTrue(session.queue.isEmpty())
        assertTrue(session.server.isEmpty())
        assertTrue(session.user.isEmpty())
        assertTrue(session.displayName.isEmpty())
        assertTrue(session.togetherServerUrl.isEmpty())
        assertTrue(session.downloadDir.isEmpty())
        assertTrue(session.cacheDirectory.isEmpty())
        assertTrue(session.mpv.device.isEmpty())
    }

    @Test fun freshProfileHonorsInstallerLocaleWithoutOverwritingExistingSession() {
        val dir = temp.newFolder("installer-locale").toPath()
        val localeFile = dir.resolve("locale.txt")
        val sessionPath = dir.resolve("session.json")
        Files.writeString(localeFile, "JAPANESE|ja")

        val fresh = SessionFile(sessionPath).read()
        assertEquals(Language.JAPANESE, fresh.language)

        // Existing user session keeps its chosen language even if locale.txt differs.
        SessionFile(sessionPath).write(Session(language = Language.GERMAN))
        Files.writeString(localeFile, "ENGLISH|en")
        assertEquals(Language.GERMAN, SessionFile(sessionPath).read().language)
    }

    @Test fun restoreKeepsAccountsLibraryFavouritesAndPlaylistsOnly() {
        val track = Track("/private/library/song.flac", "Song")
        val lyricSrc = LyricSource("ls-1", "My LRCLIB", "https://lyrics.example.com", LyricSourceType.LRCLIB)
        val coverSrc = CoverSource("cs-1", "My Covers", "https://covers.example.com/api", CoverSourceType.GENERIC_JSON)
        val radioSrc = RadioSource("rs-1", "My Radio Dir", "https://radio.example.com", RadioSourceType.RADIO_BROWSER_API)
        val current = Session(
            accounts = listOf(Account("https://private.example", "listener")),
            library = listOf(track),
            folders = listOf("/private/library"),
            favorites = listOf(track),
            playlists = mapOf(" favourites " to listOf(track)),
            stations = listOf(Track("radio", "Radio", streamUrl = "https://radio.example")),
            lyricSources = listOf(lyricSrc),
            coverSources = listOf(coverSrc),
            radioSources = listOf(radioSrc),
            history = listOf(track),
            counts = mapOf(track.key to 9),
            queue = listOf(track),
            displayName = "Listener",
            shortcuts = mapOf("PLAY_PAUSE" to "Ctrl+Space"),
            mpv = MpvConfig(device = "wasapi/{private-device}"),
            backgroundFile = "private-wallpaper.png",
        )
        val restored = FactoryDefaults.restore(current)

        assertEquals(current.accounts, restored.accounts)
        assertEquals(current.library, restored.library)
        assertEquals(current.folders, restored.folders)
        assertEquals(current.favorites, restored.favorites)
        assertEquals(current.playlists, restored.playlists)
        assertEquals(current.stations, restored.stations)
        assertEquals(current.lyricSources, restored.lyricSources)
        assertEquals(current.coverSources, restored.coverSources)
        assertEquals(current.radioSources, restored.radioSources)
        assertTrue(restored.history.isEmpty())
        assertTrue(restored.counts.isEmpty())
        assertTrue(restored.queue.isEmpty())
        assertTrue(restored.displayName.isEmpty())
        assertEquals(FactoryDefaults.DEFAULT_SHORTCUTS, restored.shortcuts)
        assertTrue(restored.mpv.device.isEmpty())
        assertEquals("", restored.backgroundFile)
    }

    @Test fun corruptSessionIsBackedUpBeforeFallbackCanOverwriteIt() {
        val path = temp.root.resolve("session.json").toPath()
        Files.writeString(path, """{"volume":1,"appearance":[corrupt-json""")
        kotlin.test.assertFailsWith<Exception> { SessionFile(path).read() }
        val backups = Files.list(path.parent).use { stream ->
            stream.filter { it.fileName.toString().startsWith("session.json.corrupt-") }.toList()
        }
        assertEquals(1, backups.size)
        assertFalse(Files.exists(path), "the unreadable original must not be overwritten in place")
    }

    @Test fun existingSessionIsNotOverwrittenByFactoryDefaults() {
        val path = temp.root.resolve("session.json").toPath()
        val original = Session(
            appearance = Appearance.DARK,
            backgroundFile = "mine.png",
            accounts = listOf(Account("https://my.example", "me")),
            folders = listOf("/my/music"),
            overlay = true,
            overlayLocked = true,
            onlineArtwork = true,
            globalCoverBackground = false,
            playerLyricStyle = "DEFAULT",
            lyricAlign = Align.CENTER,
            playerLyricFontSize = 16,
            playerLyricSpacing = 10,
            overlayFontSize = 24,
            overlayLyricsStyle = OverlayLyricsStyle.ONE_LINE,
            playerLyricFollowCover = false,
            overlayLyricFollowCover = false,
        )
        SessionFile(path).write(original)

        val read = SessionFile(path).read()
        assertEquals(Appearance.DARK, read.appearance)
        assertEquals("mine.png", read.backgroundFile)
        assertEquals(original.accounts, read.accounts)
        assertEquals(original.folders, read.folders)
        assertTrue(read.overlay)
        assertTrue(read.overlayLocked)
        assertTrue(read.onlineArtwork)
        assertFalse(read.globalCoverBackground)
        assertEquals("DEFAULT", read.playerLyricStyle)
        assertEquals(Align.CENTER, read.lyricAlign)
        assertEquals(16, read.playerLyricFontSize)
        assertEquals(10, read.playerLyricSpacing)
        assertEquals(24, read.overlayFontSize)
        assertEquals(OverlayLyricsStyle.ONE_LINE, read.overlayLyricsStyle)
        assertFalse(read.playerLyricFollowCover)
        assertFalse(read.overlayLyricFollowCover)
        assertFalse(read.accounts.isEmpty())
        assertNotNull(read.folders.firstOrNull())
    }

    @Test fun freshProfileRoundTripsAllFactoryDefaultsThroughDisk() {
        val path = temp.root.resolve("fresh-roundtrip.json").toPath()
        val store = SessionFile(path)
        val fresh = store.read()
        store.write(fresh)
        val reloaded = store.read()

        assertFalse(reloaded.overlay)
        assertFalse(reloaded.overlayLocked)
        assertFalse(reloaded.onlineArtwork)
        assertEquals("LUMINOUS", reloaded.playerLyricStyle)
        assertTrue(reloaded.autoScroll)
        assertTrue(reloaded.lyricWaveAnimation)
        assertEquals(Align.LEFT, reloaded.lyricAlign)
        assertEquals(20, reloaded.playerLyricFontSize)
        assertEquals(20, reloaded.playerLyricSpacing)
        assertEquals(36, reloaded.overlayFontSize)
        assertEquals(OverlayLyricsStyle.TWO_LINES_STAGGERED, reloaded.overlayLyricsStyle)
        assertTrue(reloaded.globalCoverBackground)
        assertTrue(reloaded.playerLyricFollowCover)
        assertTrue(reloaded.overlayLyricFollowCover)
    }
}
