package aurora

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import org.junit.After
import org.junit.Before
import org.junit.Test
import java.net.InetSocketAddress
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.features.servers.*

class JellyfinPlaylistTest {
    private lateinit var server: HttpServer
    private val updateBodies = CopyOnWriteArrayList<String>()

    @Before fun start() {
        server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            when {
                exchange.requestURI.path == "/Items" -> respond(exchange, """{"Items":[{"Id":"p1","Name":"Mix","ChildCount":2,"IsPublic":true}]}""")
                exchange.requestURI.path == "/Items/p1" -> respond(exchange, """{"Id":"p1","Name":"Mix"}""")
                exchange.requestURI.path == "/Playlists/p1/Items" -> respond(exchange, """{"Items":[
                    {"Id":"s1","Name":"A","Album":"Al","Artists":["Ar"]},
                    {"Id":"s2","Name":"B","Album":"Al","Artists":["Ar"]}]}""")
                exchange.requestURI.path == "/Playlists/p1" -> {
                    updateBodies += exchange.requestBody.readBytes().toString(Charsets.UTF_8)
                    respond(exchange, "")
                }
                else -> respond(exchange, "{}")
            }
        }
        server.start()
    }

    @After fun stop() = server.stop(0)

    private fun respond(exchange: HttpExchange, body: String) {
        val bytes = body.toByteArray()
        exchange.sendResponseHeaders(200, bytes.size.toLong())
        exchange.responseBody.use { it.write(bytes) }
    }

    @Test fun publicStateIsReadFromServerAndIsPublicIsSentBack() {
        val api = Jellyfin("http://127.0.0.1:${server.address.port}", "token")
        val playlist = api.playlists().single()
        assertEquals("p1", playlist.id)
        assertEquals(true, playlist.isPublic)
        assertEquals(2, api.playlistSongs("p1").size)

        api.setPlaylistPublic("p1", false)
        assertTrue(updateBodies.single().contains("\"IsPublic\":false"))
        assertTrue(updateBodies.single().contains("\"Ids\":[\"s1\",\"s2\"]"))
    }

    @Test fun removeSongRewritesPlaylistWithoutThatTrack() {
        val api = Jellyfin("http://127.0.0.1:${server.address.port}", "token")
        api.removeSong("p1", "s1", isPublic = false)
        val body = updateBodies.last()
        assertTrue(body.contains("\"Ids\":[\"s2\"]"))
        assertTrue(body.contains("\"IsPublic\":false"))
    }
}
