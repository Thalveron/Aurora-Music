package aurora

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.file.Files
import aurora.core.audio.*
import aurora.features.library.*

class MpvEngineFreezeTest {

    private fun resolveMpvDir(): File? {
        val candidates = listOfNotNull(
            System.getProperty("aurora.mpv")?.let(::File),
            File("D:/Aurora-Music/Aurora Music/mpv"),
            File("mpv"),
            File("../mpv"),
        )
        return candidates.firstOrNull { it.resolve("libmpv-2.dll").isFile }
    }

    private fun writeSilentWav(file: File, durationMs: Int, sampleRate: Int = 44100) {
        val channels = 2
        val bitsPerSample = 16
        val numSamples = (sampleRate.toLong() * durationMs / 1000L).toInt()
        val dataSize = numSamples * channels * (bitsPerSample / 8)
        val buf = ByteBuffer.allocate(44 + dataSize).order(ByteOrder.LITTLE_ENDIAN)
        buf.put("RIFF".toByteArray())
        buf.putInt(36 + dataSize)
        buf.put("WAVE".toByteArray())
        buf.put("fmt ".toByteArray())
        buf.putInt(16)
        buf.putShort(1) // PCM
        buf.putShort(channels.toShort())
        buf.putInt(sampleRate)
        buf.putInt(sampleRate * channels * (bitsPerSample / 8))
        buf.putShort((channels * (bitsPerSample / 8)).toShort())
        buf.putShort(bitsPerSample.toShort())
        buf.put("data".toByteArray())
        buf.putInt(dataSize)
        file.writeBytes(buf.array())
    }

    private fun waitUntil(timeoutMs: Long = 5000, predicate: () -> Boolean): Boolean {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (System.currentTimeMillis() < deadline) {
            if (predicate()) return true
            Thread.sleep(25)
        }
        return predicate()
    }

    @Test
    fun rapidSwitchSeekPauseVolumeEofErrorRecoveryAndCleanShutdown() {
        val mpvDir = resolveMpvDir()
        assumeTrue("Bundled libmpv-2.dll not present on test machine", mpvDir != null)

        val dir = Files.createTempDirectory("aurora-mpv-freeze").toFile()
        val wavLongA = File(dir, "long-a.wav").also { writeSilentWav(it, 3000) }
        val wavLongB = File(dir, "long-b.wav").also { writeSilentWav(it, 3000) }
        val wavShort = File(dir, "short.wav").also { writeSilentWav(it, 350) }

        val engine = MpvAudioEngine(MpvConfig(), silent = true, dllOverride = mpvDir)
        try {
            // 1. Rapid track switching: replaced tracks must NEVER emit spurious ENDED or ERROR.
            engine.play(wavLongA.absolutePath)
            Thread.sleep(30)
            engine.play(wavLongB.absolutePath)
            Thread.sleep(30)
            engine.play(wavLongA.absolutePath)
            assertTrue("Expected PLAYING after rapid switch, got ${engine.state}", waitUntil(4000) { engine.state == PlaybackState.PLAYING })
            assertNotEquals(PlaybackState.ENDED, engine.state)

            // 2. Volume (clamped 0..100), Pause/Resume, Seek.
            engine.volume(75)
            engine.volume(150) // clamped safely to 100
            engine.pause(true)
            assertTrue("Expected PAUSED", waitUntil(2000) { engine.state == PlaybackState.PAUSED })
            engine.seek(1200)
            assertTrue("Expected seeked position >= 1000ms, got ${engine.time}", engine.time >= 1000)
            engine.pause(false)
            assertTrue("Expected PLAYING after resume", waitUntil(2000) { engine.state == PlaybackState.PLAYING })

            // 3. Live config update vs full reopen classification.
            assertTrue(engine.applyLiveConfig(MpvConfig(buffer = "safe", gapless = false)))
            assertFalse(engine.applyLiveConfig(MpvConfig(outputMode = "exclusive")))
            assertFalse(engine.applyLiveConfig(MpvConfig(sampleRate = "96000")))
            assertFalse(engine.applyLiveConfig(MpvConfig(audioFormat = "s32")))

            // 4. Natural EOF triggers ENDED cleanly.
            engine.play(wavShort.absolutePath)
            assertTrue("Expected ENDED at natural EOF, got ${engine.state}", waitUntil(4000) { engine.state == PlaybackState.ENDED })

            // 5. Invalid/missing file reports ERROR, then engine recovers cleanly on next valid track.
            engine.play(File(dir, "does-not-exist-404.flac").absolutePath)
            assertTrue("Expected ERROR for missing file, got ${engine.state}", waitUntil(4000) { engine.state == PlaybackState.ERROR })
            engine.play(wavLongB.absolutePath)
            assertTrue("Expected engine recovery to PLAYING, got ${engine.state}", waitUntil(4000) { engine.state == PlaybackState.PLAYING })
            engine.stop()
            assertEquals(PlaybackState.STOPPED, engine.state)
        } finally {
            engine.close()
            dir.deleteRecursively()
        }

        // 6. Verify event thread exited cleanly with zero leaks.
        val leaked = Thread.getAllStackTraces().keys.any { it.name == "aurora-libmpv-events" && it.isAlive }
        assertFalse("aurora-libmpv-events thread leaked after close()", leaked)
    }
}
