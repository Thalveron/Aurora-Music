package aurora.together

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.features.together.*

class TogetherMediaTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun downloadGrantIsCheckedSeparatelyFromPlayback() {
        val bytes = ByteArray(64_000) { (it * 7 % 241).toByte() }
        val file = temp.newFile("download.flac").apply { writeBytes(bytes) }
        val source = TogetherFileMediaSource().apply { put("download", file) }
        val server = TogetherMediaServer("room-download", source)
        val noDownload = server.grant("member-1", listOf("download"), downloadAllowed = false)
        val withDownload = server.grant("member-2", listOf("download"), downloadAllowed = true)
        server.start()
        val denied = TogetherMediaProxy(server.host, server.port, "room-download", noDownload)
        val allowed = TogetherMediaProxy(server.host, server.port, "room-download", withDownload)
        try {
            val client = HttpClient.newHttpClient()
            val deniedResult = runCatching {
                client.send(
                    HttpRequest.newBuilder(URI(denied.url("download", download = true))).GET().build(),
                    HttpResponse.BodyHandlers.ofByteArray(),
                )
            }
            assertTrue(deniedResult.isFailure || deniedResult.getOrNull()?.statusCode() != 200)
            val response = client.send(
                HttpRequest.newBuilder(URI(allowed.url("download", download = true))).GET().build(),
                HttpResponse.BodyHandlers.ofByteArray(),
            )
            assertEquals(200, response.statusCode())
            assertContentEquals(bytes, response.body())
        } finally {
            denied.close()
            allowed.close()
            server.close()
        }
    }

    @Test fun encryptedMediaProxyReturnsOriginalBytesAndRange() {
        val bytes = ByteArray(300_000) { (it * 31 % 251).toByte() }
        val file = temp.newFile("song.flac").apply { writeBytes(bytes) }
        val source = TogetherFileMediaSource().apply { put("track-1", file) }
        val server = TogetherMediaServer("room-test", source)
        val token = server.grant("member-1", listOf("track-1"))
        server.start()
        val proxy = TogetherMediaProxy(server.host, server.port, "room-test", token)
        try {
            val client = HttpClient.newHttpClient()
            val full = client.send(
                HttpRequest.newBuilder(URI(proxy.url("track-1"))).GET().build(),
                HttpResponse.BodyHandlers.ofByteArray(),
            )
            assertEquals(200, full.statusCode())
            assertContentEquals(bytes, full.body())

            val ranged = client.send(
                HttpRequest.newBuilder(URI(proxy.url("track-1"))).header("Range", "bytes=1000-1999").GET().build(),
                HttpResponse.BodyHandlers.ofByteArray(),
            )
            assertEquals(206, ranged.statusCode())
            assertContentEquals(bytes.copyOfRange(1000, 2000), ranged.body())
            assertEquals("bytes 1000-1999/300000", ranged.headers().firstValue("Content-Range").orElse(""))
        } finally {
            proxy.close()
            server.close()
        }
    }
}
