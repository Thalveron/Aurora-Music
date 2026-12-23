package aurora

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*

/** Opt-in zero-sample libmpv exclusive test on the real Realtek endpoint. */
class MpvExclusiveTest {
    @Test fun libmpvExclusiveZeroOnRealRealtek() {
        assumeTrue("Set AURORA_REAL_MPV_EXCLUSIVE=1 after authorizing a real-endpoint test",
            System.getenv("AURORA_REAL_MPV_EXCLUSIVE") == "1")
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val device = MpvAudioEngine.devices(dllDir).firstOrNull {
            it.second.contains("Realtek", ignoreCase = true)
        }
        assumeTrue("Realtek mpv device not found", device != null)
        val rate = 48_000
        val file = File.createTempFile("aurora-mpv-exclusive-", ".wav")
        val data = ByteArray(rate * 2 * 3)
        val header = ByteBuffer.allocate(44).order(ByteOrder.LITTLE_ENDIAN)
        header.put("RIFF".toByteArray()).putInt(36 + data.size).put("WAVE".toByteArray())
        header.put("fmt ".toByteArray()).putInt(16).putShort(1).putShort(2)
            .putInt(rate).putInt(rate * 6).putShort(6).putShort(24)
        header.put("data".toByteArray()).putInt(data.size)
        file.outputStream().use { it.write(header.array()); it.write(data) }
        val engine = MpvAudioEngine(MpvConfig(outputMode = "exclusive", device = device!!.first, buffer = "low"),
            silent = false, dllOverride = dllDir)
        try {
            engine.play(file.absolutePath)
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            println("MPV EXCLUSIVE: state=${engine.state} time=${engine.time} length=${engine.length} error=${engine.currentError()}")
            assertEquals(PlaybackState.ENDED, engine.state)
            assertTrue(engine.length >= 900, "exclusive length ${engine.length}")
        } finally {
            engine.close(); file.delete()
        }
    }
}
