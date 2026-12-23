package aurora

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*
import aurora.features.playback.*

/** Software seek control check with ao=null; no audio device or PCM output plugin. */
class MpvSeekTest {
    @Test fun libmpvSeekMovesClock() {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val source = media.resolve("test-44100-16.wav")
        assumeTrue("WAV fixture missing", source.isFile)
        val engine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = true, dllOverride = dllDir)
        try {
            engine.play(source.absolutePath)
            val startDeadline = System.currentTimeMillis() + 5_000
            while (engine.time < 300 && System.currentTimeMillis() < startDeadline) Thread.sleep(10)
            engine.pause(true)
            engine.seek(1_000)
            Thread.sleep(250)
            println("MPV SEEK: time=${engine.time} state=${engine.state}")
            assertTrue(engine.time in 700..1_300, "seek clock ${engine.time}")
            assertEquals(PlaybackState.PAUSED, engine.state)
        } finally {
            engine.close()
        }
    }
}
