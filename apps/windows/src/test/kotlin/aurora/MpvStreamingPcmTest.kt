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

/** libmpv HTTP streaming with ao=pcm, compared byte-for-byte with the source WAV. */
class MpvStreamingPcmTest {
    @Test fun libmpvHttpPcmMatchesSource() {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val source = media.resolve("test-44100-16.wav")
        assumeTrue("WAV fixture missing", source.isFile)
        val bytes = source.readBytes()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/tone.wav") { exchange ->
            exchange.responseHeaders.add("Content-Type", "audio/wav")
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
        }
        server.start()
        val out = File.createTempFile("aurora-mpv-http-", ".wav")
        val engine = MpvAudioEngine(
            MpvConfig(sampleRate = "44100", audioFormat = "s16", buffer = "low"),
            silent = false, dllOverride = dllDir, aoOverride = "pcm", pcmFile = out,
        )
        try {
            engine.play("http://127.0.0.1:${server.address.port}/tone.wav")
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            Thread.sleep(150)
            println("MPV HTTP PCM: state=${engine.state} time=${engine.time} file=${out.length()} error=${engine.currentError()}")
            assertEquals(PlaybackState.ENDED, engine.state)
            val sourcePcm = wavData(bytes)
            val captured = wavData(out.readBytes())
            assertEquals(sourcePcm.size, captured.size, "HTTP PCM length")
            var diff = -1
            for (i in sourcePcm.indices) if (sourcePcm[i] != captured[i]) { diff = i; break }
            assertEquals(-1, diff, "HTTP PCM differs at byte $diff")
            println("MPV HTTP PCM BITEXACT: ${captured.size} bytes")
        } finally {
            engine.close(); out.delete(); server.stop(0)
        }
    }

    private fun wavData(bytes: ByteArray): ByteArray {
        var i = 12
        while (i + 8 <= bytes.size) {
            val id = String(bytes, i, 4, Charsets.US_ASCII)
            val size = (bytes[i + 4].toInt() and 0xFF) or
                ((bytes[i + 5].toInt() and 0xFF) shl 8) or
                ((bytes[i + 6].toInt() and 0xFF) shl 16) or
                ((bytes[i + 7].toInt() and 0xFF) shl 24)
            if (id == "data") return bytes.copyOfRange(i + 8, minOf(bytes.size, i + 8 + size))
            i += 8 + size + (size and 1)
        }
        error("no data chunk")
    }
}
