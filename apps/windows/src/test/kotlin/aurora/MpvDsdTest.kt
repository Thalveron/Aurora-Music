package aurora

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*

/** Probe libmpv DSD container handling with ao=null; no DAC and no DoP output. */
class MpvDsdTest {
    @Test fun libmpvDsfProducesPcmWithoutDevice() {
        assumeTrue("Set AURORA_DSD_TEST=1", System.getenv("AURORA_DSD_TEST") == "1")
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val source = media.resolve("test-2822400-2ch.dsf")
        assumeTrue("DSF fixture missing", source.isFile)
        val out = File.createTempFile("aurora-mpv-dsf-", ".wav")
        val engine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = false,
            dllOverride = dllDir, aoOverride = "pcm", pcmFile = out)
        try {
            engine.play(source.absolutePath)
            val deadline = System.currentTimeMillis() + 15_000
            while (engine.state != PlaybackState.ENDED && engine.state != PlaybackState.ERROR &&
                System.currentTimeMillis() < deadline) Thread.sleep(20)
            Thread.sleep(150)
            println("MPV DSF PCM: state=${engine.state} time=${engine.time} length=${engine.length} " +
                "file=${out.length()} error=${engine.currentError()}")
            assertEquals(PlaybackState.ENDED, engine.state)
            assertTrue(out.length() > 44, "DSF produced no PCM")
        } finally {
            engine.close(); out.delete()
        }
    }

    @Test fun libmpvDsfWorksAndDffIsExplicitlyUnsupported() {
        assumeTrue("Set AURORA_DSD_TEST=1", System.getenv("AURORA_DSD_TEST") == "1")
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val dsf = media.resolve("test-2822400-2ch.dsf")
        val dff = media.resolve("test-2822400-2ch.dff")
        assumeTrue("DSD fixtures missing", dsf.isFile && dff.isFile)
        val dsfEngine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = true, dllOverride = dllDir)
        try {
            dsfEngine.play(dsf.absolutePath)
            val deadline = System.currentTimeMillis() + 15_000
            while (dsfEngine.state != PlaybackState.ENDED && dsfEngine.state != PlaybackState.ERROR &&
                System.currentTimeMillis() < deadline) Thread.sleep(20)
            println("MPV DSD DSF: state=${dsfEngine.state} time=${dsfEngine.time} length=${dsfEngine.length} error=${dsfEngine.currentError()}")
            assertEquals(PlaybackState.ENDED, dsfEngine.state)
            assertTrue(dsfEngine.length > 0)
        } finally {
            dsfEngine.close()
        }
        val dffEngine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = true, dllOverride = dllDir)
        try {
            dffEngine.play(dff.absolutePath)
            val deadline = System.currentTimeMillis() + 15_000
            while (dffEngine.state != PlaybackState.ENDED && dffEngine.state != PlaybackState.ERROR &&
                System.currentTimeMillis() < deadline) Thread.sleep(20)
            println("MPV DSD DFF: state=${dffEngine.state} time=${dffEngine.time} length=${dffEngine.length} error=${dffEngine.currentError()}")
            assertEquals(PlaybackState.ERROR, dffEngine.state, "pinned libmpv unexpectedly decoded DFF")
            assertTrue(dffEngine.currentError()?.contains("DFF") == true, "DFF error not actionable: ${dffEngine.currentError()}")
        } finally {
            dffEngine.close()
        }
    }
}
