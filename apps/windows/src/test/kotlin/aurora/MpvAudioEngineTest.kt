package aurora

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*

/** Silent libmpv smoke test through the official C API; ao=null, no device is opened. */
class MpvAudioEngineTest {
    @Test fun libmpvPlaysSilentlyAndReportsClock() {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found at $dllDir", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val wav = media.resolve("test-44100-16.wav")
        assumeTrue("WAV fixture missing", wav.isFile)

        val devices = MpvAudioEngine.devices(dllDir)
        println("MPV DEVICES: ${devices.take(8)}")
        assertTrue(devices.isNotEmpty(), "libmpv returned no audio devices")

        val engine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = true, dllOverride = dllDir)
        try {
            engine.play(wav.absolutePath)
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            println("MPV SILENT: state=${engine.state} time=${engine.time} length=${engine.length} error=${engine.currentError()}")
            assertEquals(PlaybackState.ENDED, engine.state)
            assertTrue(engine.length >= 1_400, "libmpv length ${engine.length}")
            assertTrue(engine.time >= 1_300, "libmpv time ${engine.time}")
        } finally {
            engine.close()
        }
    }

    @Test fun libmpvZeroPlaybackOnRealRealtekShared() {
        assumeTrue("Set AURORA_REAL_MPV=1 to open the real endpoint with zero samples",
            System.getenv("AURORA_REAL_MPV") == "1")
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val devices = MpvAudioEngine.devices(dllDir)
        val device = devices.firstOrNull { it.second.contains("Realtek", ignoreCase = true) }
        assumeTrue("Realtek mpv device not found", device != null)
        val rate = 48_000
        val file = File.createTempFile("aurora-mpv-real-", ".wav")
        val data = ByteArray(rate * 2 * 3)
        val header = java.nio.ByteBuffer.allocate(44).order(java.nio.ByteOrder.LITTLE_ENDIAN)
        header.put("RIFF".toByteArray()).putInt(36 + data.size).put("WAVE".toByteArray())
        header.put("fmt ".toByteArray()).putInt(16).putShort(1).putShort(2)
            .putInt(rate).putInt(rate * 6).putShort(6).putShort(24)
        header.put("data".toByteArray()).putInt(data.size)
        file.outputStream().use { it.write(header.array()); it.write(data) }
        val engine = MpvAudioEngine(MpvConfig(outputMode = "shared", device = device!!.first, buffer = "low"),
            silent = false, dllOverride = dllDir)
        try {
            engine.play(file.absolutePath)
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            println("MPV REAL ZERO: state=${engine.state} time=${engine.time} length=${engine.length} error=${engine.currentError()}")
            assertEquals(PlaybackState.ENDED, engine.state)
            assertTrue(engine.length >= 900, "real libmpv length ${engine.length}")
        } finally {
            engine.close(); file.delete()
        }
    }

    @Test fun libmpvGaplessAppendAdvancesTrackSerial() {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found at $dllDir", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val wav = media.resolve("test-44100-16.wav")
        assumeTrue("WAV fixture missing", wav.isFile)
        val engine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = true, dllOverride = dllDir)
        try {
            engine.play(wav.absolutePath)
            engine.setNext(wav.absolutePath)
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.trackSerial < 1 && System.currentTimeMillis() < deadline) Thread.sleep(20)
            println("MPV GAPLESS: serial=${engine.trackSerial} time=${engine.time} length=${engine.length} state=${engine.state}")
            assertEquals(1, engine.trackSerial)
        } finally {
            engine.close()
        }
    }
}
