package aurora

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.net.InetSocketAddress
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.util.Base64
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/** Jellyfin native lyrics/cover endpoints, validated against a real HTTP server. */
class JellyfinUploadTest {
    @get:Rule val temp = TemporaryFolder()
    private lateinit var server: HttpServer
    private var lastQuery = ""
    private var lastAuth = ""
    private var lastContentType = ""
    private var lastBody: ByteArray = ByteArray(0)

    @Before fun start() {
        server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/Items") { exchange ->
            if (exchange.requestMethod == "GET") {
                val body = """{"Items":[{"Id":"item-1","Name":"Aurora Signal","Artists":["Lumi"],"AlbumArtist":"Lumi"}]}"""
                respond(exchange, 200, body.toByteArray())
            } else {
                capture(exchange); respond(exchange, 204, ByteArray(0))
            }
        }
        server.createContext("/Audio/") { exchange ->
            capture(exchange); respond(exchange, 200, """{"Lyrics":[]}""".toByteArray())
        }
        server.start()
    }

    @After fun stop() = server.stop(0)

    private fun capture(exchange: HttpExchange) {
        lastQuery = exchange.requestURI.query.orEmpty()
        lastAuth = exchange.requestHeaders.getFirst("Authorization").orEmpty()
        lastContentType = exchange.requestHeaders.getFirst("Content-Type").orEmpty()
        lastBody = exchange.requestBody.readBytes()
    }

    private fun respond(exchange: HttpExchange, status: Int, bytes: ByteArray) {
        exchange.sendResponseHeaders(status, if (bytes.isEmpty()) 0 else bytes.size.toLong())
        if (bytes.isNotEmpty()) exchange.responseBody.write(bytes)
        exchange.close()
    }

    private fun api() = Jellyfin("http://127.0.0.1:${server.address.port}", "token-1")

    @Test fun findsTheItemAndUploadsLyricsAndCover() {
        val client = api()
        assertEquals("item-1", client.findAudioItem("Aurora Signal", "Lumi"))
        assertEquals(null, client.findAudioItem("Different Song", "Lumi"))

        val lrc = temp.newFile("夜明け.lrc").toPath()
        Files.writeString(lrc, "[00:01.00]歌词")
        client.uploadLyrics("item-1", lrc, "夜明け.lrc")
        assertTrue(lastQuery.contains("fileName="), lastQuery)
        assertEquals("[00:01.00]歌词", lastBody.toString(StandardCharsets.UTF_8))
        assertTrue(lastContentType.startsWith("text/plain"))
        assertEquals("MediaBrowser Token=\"token-1\"", lastAuth)

        val cover = temp.newFile("cover.jpg").toPath()
        Files.write(cover, byteArrayOf(1, 2, 3))
        client.uploadCover("item-1", cover)
        assertEquals("image/jpeg", lastContentType)
        assertEquals(listOf<Byte>(1, 2, 3), lastBody.toList())
    }
}
