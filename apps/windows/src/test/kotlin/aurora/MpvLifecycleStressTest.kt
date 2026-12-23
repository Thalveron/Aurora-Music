package aurora

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*

/** Repeated libmpv create/play/close cycles; catches thread leaks and use-after-free regressions. */
class MpvLifecycleStressTest {
    @Test fun repeatedCreatePlayCloseDoesNotLeakThreads() {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val source = media.resolve("test-44100-16.wav")
        assumeTrue("WAV fixture missing", source.isFile)
        val before = Thread.getAllStackTraces().keys.count { it.name.contains("mpv", ignoreCase = true) }
        repeat(30) { n ->
            val engine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = true, dllOverride = dllDir)
            try {
                engine.play(source.absolutePath)
                val deadline = System.currentTimeMillis() + 5_000
                while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(5)
                assertTrue(engine.state == PlaybackState.ENDED, "cycle $n state=${engine.state}")
            } finally {
                engine.close()
            }
        }
        Thread.sleep(200)
        val after = Thread.getAllStackTraces().keys.count { it.name.contains("mpv", ignoreCase = true) }
        println("MPV LIFECYCLE: cycles=30 mpvThreadsBefore=$before after=$after")
        assertTrue(after <= before + 1, "libmpv thread leak before=$before after=$after")
    }
}
