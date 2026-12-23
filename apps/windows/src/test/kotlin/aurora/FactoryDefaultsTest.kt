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
        assertFalse(session.globalCoverBackground)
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
        assertTrue(session.overlay)
        assertEquals(OverlayLyricsStyle.TWO_LINES_STAGGERED, session.overlayLyricsStyle)
        assertEquals(36, session.overlayFontSize)
        assertEquals(700, session.overlayWidth)
        assertTrue(session.overlayLocked)
        assertEquals(Int.MIN_VALUE, session.overlayX)
        assertEquals(Int.MIN_VALUE, session.overlayY)
        assertEquals(0x7418FC, session.unsung)
        assertEquals("LUMINOUS", session.playerLyricStyle)
        assertEquals(20, session.playerLyricFontSize)
        assertEquals(20, session.playerLyricSpacing)
        assertEquals(0xDB63FF, session.playerLyricSung)
        assertEquals(0x09A8EC, session.playerLyricUnsung)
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
        val current = Session(
            accounts = listOf(Account("https://private.example", "listener")),
            library = listOf(track),
            folders = listOf("/private/library"),
            favorites = listOf(track),
            playlists = mapOf(" favourites " to listOf(track)),
            stations = listOf(Track("radio", "Radio", streamUrl = "https://radio.example")),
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
        Files.writeString(path, """{"volume":1,"appearance":"NOT_A_REAL_VALUE"}""")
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
        )
        SessionFile(path).write(original)

        val read = SessionFile(path).read()
        assertEquals(Appearance.DARK, read.appearance)
        assertEquals("mine.png", read.backgroundFile)
        assertEquals(original.accounts, read.accounts)
        assertEquals(original.folders, read.folders)
        assertFalse(read.accounts.isEmpty())
        assertNotNull(read.folders.firstOrNull())
    }
}
