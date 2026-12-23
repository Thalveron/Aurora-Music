package aurora

import com.sun.net.httpserver.HttpServer
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import java.net.InetSocketAddress
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*
import aurora.features.playback.*

/** libmpv HTTP Range + seek, without a real server or audio device. */
class MpvHttpSeekTest {
    @Test fun libmpvSeeksOnHttpRange() {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val source = media.resolve("test-44100-16.wav")
        assumeTrue("WAV fixture missing", source.isFile)
        val bytes = source.readBytes()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/tone.wav") { exchange ->
            val range = exchange.requestHeaders.getFirst("Range")
            exchange.responseHeaders.add("Accept-Ranges", "bytes")
            if (range != null && range.startsWith("bytes=")) {
                val spec = range.removePrefix("bytes=").substringBefore(',')
                val start = spec.substringBefore('-').toIntOrNull() ?: 0
                val end = spec.substringAfter('-', "").toIntOrNull() ?: (bytes.size - 1)
                val last = minOf(end, bytes.size - 1)
                val slice = bytes.copyOfRange(start, last + 1)
                exchange.responseHeaders.add("Content-Range", "bytes $start-$last/${bytes.size}")
                exchange.sendResponseHeaders(206, slice.size.toLong())
                exchange.responseBody.use { it.write(slice) }
            } else {
                exchange.sendResponseHeaders(200, bytes.size.toLong())
                exchange.responseBody.use { it.write(bytes) }
            }
        }
        server.start()
        val engine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = true, dllOverride = dllDir)
        try {
            engine.play("http://127.0.0.1:${server.address.port}/tone.wav")
            val startDeadline = System.currentTimeMillis() + 10_000
            while (engine.time < 300 && System.currentTimeMillis() < startDeadline) Thread.sleep(10)
            engine.pause(true)
            engine.seek(1_000)
            Thread.sleep(300)
            println("MPV HTTP SEEK: time=${engine.time} state=${engine.state}")
            assertTrue(engine.time in 700..1_300, "HTTP seek clock ${engine.time}")
            assertEquals(PlaybackState.PAUSED, engine.state)
        } finally {
            engine.close(); server.stop(0)
        }
    }
}
