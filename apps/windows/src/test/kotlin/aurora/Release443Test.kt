package aurora

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.nio.file.Files
import kotlin.test.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*

class Release443Test {
    @Test fun loginPolicy() {
        assertEquals("https://music.example", Jellyfin.normalizedBase("music.example/"))
        assertEquals("http://127.0.0.1:8096", Jellyfin.normalizedBase("http://127.0.0.1:8096"))
        for (bad in listOf("http://music.example", "https://user@music.example", "https://music.example?q=x", "file:///music")) {
            assertFailsWith<IllegalArgumentException> { Jellyfin.normalizedBase(bad) }
        }
    }

    @Test fun publicDirectoryCannotReadLocalServices() {
        for (host in listOf("127.0.0.1", "192.168.1.1", "[::1]", "[fd00::1]", "169.254.1.1"))
            assertFailsWith<IllegalArgumentException> { publicContent(java.net.URI("http://$host")) }
    }

    @Test fun safeDownload() {
        val dir = Files.createTempDirectory("aurora-test-")
        val http = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        http.createContext("/") { exchange ->
            exchange.use {
                it.sendResponseHeaders(200, if (it.requestURI.path == "/short") 6L else 3L)
                it.responseBody.write("abc".toByteArray())
            }
        }
        http.start()
        try {
            val url = "http://127.0.0.1:${http.address.port}"
            val client = java.net.http.HttpClient.newHttpClient()
            val request = java.net.http.HttpRequest.newBuilder(java.net.URI(url)).build()
            assertFailsWith<java.io.IOException> { client.send(request, limitedBytes(2)) }
            assertEquals("abc", client.send(request, limitedText(3)).body())
            val original = Files.writeString(dir.resolve("title.mp3"), "old")
            val saved = downloadMedia(url, dir, "title", "mp3")
            assertEquals("old", Files.readString(original))
            assertEquals("abc", Files.readString(saved))
            assertEquals(dir, downloadMedia(url, dir, "../name", "mp3").parent)
            assertFails { downloadMedia("$url/short", dir, "broken", "mp3") }
            assertEquals(3L, Files.list(dir).use { it.count() })
        } finally {
            http.stop(0)
            dir.toFile().deleteRecursively()
        }
    }
}
