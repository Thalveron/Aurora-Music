package aurora

import java.util.Base64
import java.io.File
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Rule
import org.junit.rules.TemporaryFolder
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/** Custom wallpapers: a URL, an uploaded image, and the storage beside the session file. */
class WallpaperTest {
    @get:Rule val temp = TemporaryFolder()

    // 1x1 red PNG
    private val pixel = Base64.getDecoder().decode(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==",
    )

    @Test fun fetchesImageOverHttpAndRejectsOtherSchemes() {
        val server = com.sun.net.httpserver.HttpServer.create(java.net.InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/bg.png") { ex ->
            ex.sendResponseHeaders(200, pixel.size.toLong())
            ex.responseBody.use { it.write(pixel) }
        }
        server.createContext("/missing.png") { ex ->
            ex.sendResponseHeaders(404, -1)
            ex.close()
        }
        server.start()
        try {
            val base = "http://127.0.0.1:${server.address.port}"
            kotlin.test.assertFailsWith<IllegalArgumentException> { OnlineArtwork.wallpaper("$base/bg.png") }
            val data = OnlineArtwork.wallpaper("$base/bg.png", allowLoopbackForTests = true)
            assertNotNull(data, "expected image bytes")
            assertTrue(data.size == pixel.size)
            kotlin.test.assertFailsWith<IllegalArgumentException> { OnlineArtwork.wallpaper("file:///C:/Windows/win.ini") }
            kotlin.test.assertFailsWith<Exception> { OnlineArtwork.wallpaper("$base/missing.png", allowLoopbackForTests = true) }
        } finally {
            server.stop(0)
        }
    }

    /** Uploaded images are copied into the user data folder and read back safely. */
    @Test fun storesUploadedImageBesideTheSession() {
        val store = SessionFile(temp.root.resolve("data/session.json").toPath())
        val stored = store.storeBackground("my photo!.PNG", pixel)
        assertTrue(stored.startsWith("wallpaper-"), "stored name should be content addressed: $stored")
        assertTrue(stored.endsWith(".png"), "the extension is kept: $stored")
        assertTrue(File(store.backgroundDir.toFile(), stored).isFile)
        assertContentEquals(pixel, store.backgroundBytes(stored))
        // Applying the same bytes again reuses the same content-addressed name.
        val again = store.storeBackground("another name.JPG", pixel)
        assertEquals(stored.substringBeforeLast('.'), again.substringBeforeLast('.'))
        assertEquals(".png", stored.substring(stored.lastIndexOf('.')))
        assertContentEquals(pixel, store.backgroundBytes(again))
        // Names that would leave the wallpaper folder are rejected, as are blanks.
        assertNull(store.backgroundBytes("../session.json"))
        assertNull(store.backgroundBytes("..\\session.json"))
        assertNull(store.backgroundBytes(""))
        assertNull(store.backgroundBytes("missing.png"))
    }

    /** Desk applies an upload, replaces it with a URL and clears both. */
    @Test fun deskAppliesUploadsUrlsAndClearsThem() {
        val store = SessionFile(temp.root.resolve("settings/session.json").toPath())
        val d = Desk(store)
        val source = temp.newFile("wall.png").apply { writeBytes(pixel) }

        d.setBackgroundImage(source)
        assertTrue(d.session.backgroundFile.isNotBlank(), "the upload must be remembered")
        assertEquals("", d.session.backgroundUrl)
        assertNotNull(d.wallpaper, "the wallpaper must be decoded immediately")
        val saved = store.read()
        assertEquals(d.session.backgroundFile, saved.backgroundFile, "the choice must survive a restart")

        d.applyBackgroundUrl("https://img.example/bg.jpg")
        assertEquals("https://img.example/bg.jpg", d.session.backgroundUrl)
        assertEquals("", d.session.backgroundFile, "a URL replaces the uploaded image")

        d.clearBackground()
        assertEquals("", d.session.backgroundUrl)
        assertEquals("", d.session.backgroundFile)
        assertNull(d.wallpaper)
    }

    /** A file that is not a decodable image is rejected with a message, not a crash. */
    @Test fun rejectsFilesThatAreNotImages() {
        val store = SessionFile(temp.root.resolve("bad/session.json").toPath())
        store.write(Session())
        val d = Desk(store)
        val text = temp.newFile("notes.txt").apply { writeText("not an image") }
        d.setBackgroundImage(text)
        assertEquals("", d.session.backgroundFile)
        assertTrue(d.message.contains("背景图"), "the user must get an actionable message: ${d.message}")
    }
}
