package aurora

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.PI
import kotlin.math.sin
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*

/**
 * Opt-in real-output test. Plays a very short, very quiet 440 Hz tone through libmpv
 * on the real Realtek endpoint so the last non-zero-sample path is exercised.
 */
class MpvAudibleTest {
    @Test fun libmpvVeryQuietToneOnRealRealtek() {
        assumeTrue("Set AURORA_AUDIBLE_MPV=1 after authorizing audible output",
            System.getenv("AURORA_AUDIBLE_MPV") == "1")
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val device = MpvAudioEngine.devices(dllDir).firstOrNull {
            it.second.contains("Realtek", ignoreCase = true)
        }
        assumeTrue("Realtek mpv device not found", device != null)
        val file = toneWav(48_000, 24_000, 440.0, 0.02) // 0.5 s, about -34 dBFS
        val engine = MpvAudioEngine(MpvConfig(outputMode = "shared", device = device!!.first, buffer = "low"),
            silent = false, dllOverride = dllDir)
        try {
            engine.volume(20)
            engine.play(file.absolutePath)
            val deadline = System.currentTimeMillis() + 10_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            println("MPV AUDIBLE: state=${engine.state} time=${engine.time} length=${engine.length} error=${engine.currentError()}")
            assertEquals(PlaybackState.ENDED, engine.state)
            assertTrue(engine.length >= 450, "tone length ${engine.length}")
        } finally {
            engine.close(); file.delete()
        }
    }

    private fun toneWav(rate: Int, frames: Int, hz: Double, amplitude: Double): File {
        val data = ByteArray(frames * 2 * 2)
        val buf = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN)
        for (i in 0 until frames) {
            val v = (sin(2 * PI * hz * i / rate) * amplitude * Short.MAX_VALUE).toInt()
            buf.putShort(v.toShort()); buf.putShort(v.toShort())
        }
        val header = ByteBuffer.allocate(44).order(ByteOrder.LITTLE_ENDIAN)
        header.put("RIFF".toByteArray()).putInt(36 + data.size).put("WAVE".toByteArray())
        header.put("fmt ".toByteArray()).putInt(16).putShort(1).putShort(2)
            .putInt(rate).putInt(rate * 4).putShort(4).putShort(16)
        header.put("data".toByteArray()).putInt(data.size)
        val file = File.createTempFile("aurora-mpv-tone-", ".wav")
        file.outputStream().use { it.write(header.array()); it.write(data) }
        return file
    }
}
