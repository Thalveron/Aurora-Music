package aurora

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*
import aurora.features.playback.*

/**
 * Non-hardware verification: libmpv's PCM audio output plugin writes decoded samples to a
 * file. Compare those bytes with the source WAV; no audio device is opened.
 */
class MpvPcmCaptureTest {
    @Test fun libmpvPcmOutputIsBitExactWithSourceWav() {
        assertPcmMatches("test-44100-16.wav", "test-44100-16.wav")
    }

    @Test fun libmpvFlacDecodeMatchesWavReference() {
        assertPcmMatches("test-44100-16.flac", "test-44100-16.wav", "44100", "s16")
    }

    private fun assertPcmMatches(
        sourceName: String,
        referenceName: String,
        rate: String = "44100",
        format: String = "s16",
    ) {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val source = media.resolve(sourceName)
        val reference = media.resolve(referenceName)
        assumeTrue("fixture missing", source.isFile && reference.isFile)
        val referencePcm = wavData(reference.readBytes())
        val out = File.createTempFile("aurora-mpv-pcm-", ".wav")
        val engine = MpvAudioEngine(
            MpvConfig(sampleRate = rate, audioFormat = format, buffer = "low"),
            silent = false,
            dllOverride = dllDir,
            aoOverride = "pcm",
            pcmFile = out,
        )
        try {
            engine.play(source.absolutePath)
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            println("MPV PCM: source=$sourceName state=${engine.state} time=${engine.time} length=${engine.length} " +
                "error=${engine.currentError()} file=${out.length()}")
            assertEquals(PlaybackState.ENDED, engine.state)
            Thread.sleep(150)
            assertTrue(out.isFile && out.length() > 44, "libmpv PCM file missing/empty")
            val captured = wavData(out.readBytes())
            assertEquals(referencePcm.size, captured.size, "libmpv PCM length differs for $sourceName")
            var diff = -1
            for (i in referencePcm.indices) if (referencePcm[i] != captured[i]) { diff = i; break }
            assertEquals(-1, diff, "libmpv PCM differs at byte $diff for $sourceName")
            println("MPV PCM BITEXACT: source=$sourceName bytes=${captured.size}")
        } finally {
            engine.close(); out.delete()
        }
    }

    @Test fun libmpvGaplessPcmIsExact() {
        val source = mediaFile("test-44100-16.wav")
        val sourcePcm = wavData(source.readBytes())
        val captured = capturePcm(source, "44100", "s16", next = source)
        val expected = sourcePcm + sourcePcm
        assertEquals(expected.size, captured.size, "libmpv gapless PCM length")
        var diff = -1
        for (i in expected.indices) if (expected[i] != captured[i]) { diff = i; break }
        assertEquals(-1, diff, "libmpv gapless PCM differs at byte $diff")
        println("MPV GAPLESS PCM BITEXACT: ${captured.size} bytes")
    }

    @Test fun libmpvVolumeZeroIsSilent() {
        val source = mediaFile("test-44100-16.wav")
        val captured = capturePcm(source, "44100", "s16", volume = 0)
        assertTrue(captured.isNotEmpty())
        assertTrue(captured.all { it == 0.toByte() }, "libmpv volume=0 must be digital silence")
        println("MPV VOLUME 0: ${captured.size} bytes all zero")
    }

    @Test fun libmpvResampleTo48kProducesExpectedFrames() {
        val source = mediaFile("test-44100-16.wav")
        val captured = capturePcm(source, "48000", "s16")
        // 1.5 s at 48 kHz, stereo, 16-bit.
        assertEquals(288_000, captured.size, "libmpv 44.1->48k PCM length")
        println("MPV RESAMPLE 44.1->48: ${captured.size} bytes")
    }

    private fun mediaFile(name: String): File {
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val file = media.resolve(name)
        assumeTrue("fixture $name missing", file.isFile)
        return file
    }

    private fun capturePcm(
        source: File,
        rate: String,
        format: String,
        volume: Int = 100,
        next: File? = null,
    ): ByteArray {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val out = File.createTempFile("aurora-mpv-capture-", ".wav")
        val engine = MpvAudioEngine(
            MpvConfig(sampleRate = rate, audioFormat = format, buffer = "low"),
            silent = false, dllOverride = dllDir, aoOverride = "pcm", pcmFile = out,
        )
        try {
            engine.volume(volume)
            engine.play(source.absolutePath)
            if (next != null) engine.setNext(next.absolutePath)
            var drained = false
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) {
                if (next != null && !drained && engine.trackSerial > 0) {
                    // Match Desk.armNextTrack at the end of a two-item queue.
                    engine.setNext(null)
                    drained = true
                }
                Thread.sleep(10)
            }
            assertEquals(PlaybackState.ENDED, engine.state, "serial=${engine.trackSerial}, time=${engine.time}, bytes=${out.length()}")
            Thread.sleep(150)
            assertTrue(out.isFile && out.length() > 44, "libmpv PCM output missing")
            return wavData(out.readBytes())
        } finally {
            engine.close(); out.delete()
        }
    }

    @Test fun libmpvAlac24MatchesWav() {
        assertPcm24("test-48000-24.m4a", "test-48000-24.wav", "48000")
    }

    @Test fun libmpv96k24FlacMatchesWav() {
        assertPcm24("test-96000-24.flac", "test-96000-24.wav", "96000")
    }

    @Test fun libmpv192k24FlacMatchesWav() {
        assertPcm24("test-192000-24.flac", "test-192000-24.wav", "192000")
    }

    private fun assertPcm24(sourceName: String, referenceName: String, rate: String) {
        val source = mediaFile(sourceName)
        val reference = mediaFile(referenceName)
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val out = File.createTempFile("aurora-mpv-hires-", ".wav")
        val engine = MpvAudioEngine(
            MpvConfig(sampleRate = rate, audioFormat = "s32", buffer = "low"),
            silent = false, dllOverride = dllDir, aoOverride = "pcm", pcmFile = out,
        )
        try {
            engine.play(source.absolutePath)
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            Thread.sleep(150)
            assertEquals(PlaybackState.ENDED, engine.state)
            val referencePcm = wavData(reference.readBytes())
            val captured = wavData(out.readBytes())
            assertEquals(referencePcm.size / 3 * 4, captured.size, "24-bit container length $sourceName")
            var diff = -1
            for (i in 0 until referencePcm.size / 3) {
                if (captured[i * 4] != 0.toByte() ||
                    captured[i * 4 + 1] != referencePcm[i * 3] ||
                    captured[i * 4 + 2] != referencePcm[i * 3 + 1] ||
                    captured[i * 4 + 3] != referencePcm[i * 3 + 2]) {
                    diff = i; break
                }
            }
            println("MPV HIRES: source=$sourceName rate=$rate bytes=${captured.size} diff=$diff")
            assertEquals(-1, diff, "libmpv hi-res PCM differs for $sourceName")
        } finally {
            engine.close(); out.delete()
        }
    }

    @Test fun libmpvVolumeHalfScalesRms() {
        val source = mediaFile("test-44100-16.wav")
        val full = capturePcm(source, "44100", "s16", volume = 100)
        val half = capturePcm(source, "44100", "s16", volume = 50)
        val fullRms = rms(full)
        val halfRms = rms(half)
        val ratio = halfRms / fullRms
        println("MPV VOLUME 50: fullRms=$fullRms halfRms=$halfRms ratio=$ratio")
        assertTrue(ratio in 0.35..0.65, "volume 50 ratio $ratio")
    }

    private fun rms(pcm: ByteArray): Double {
        var sum = 0.0
        var n = 0
        for (i in 0 until pcm.size - 1 step 2) {
            val v = ((pcm[i].toInt() and 0xFF) or (pcm[i + 1].toInt() shl 8)).toShort().toDouble()
            sum += v * v; n++
        }
        return kotlin.math.sqrt(sum / n.coerceAtLeast(1))
    }

    @Test fun libmpv24BitPcmIsLeftAligned() {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val source = media.resolve("test-48000-24.wav")
        assumeTrue("24-bit WAV missing", source.isFile)
        val out = File.createTempFile("aurora-mpv-24-", ".wav")
        val engine = MpvAudioEngine(
            MpvConfig(sampleRate = "48000", audioFormat = "s32", buffer = "low"),
            silent = false, dllOverride = dllDir, aoOverride = "pcm", pcmFile = out,
        )
        try {
            engine.play(source.absolutePath)
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            Thread.sleep(150)
            val bytes = out.readBytes()
            println("MPV 24 PROBE: state=${engine.state} file=${bytes.size} bits=${wavBits(bytes)} " +
                "fmt=${wavFormat(bytes)} sourceData=${wavData(source.readBytes()).size}")
            assertTrue(out.length() > 44)
            val sourcePcm = wavData(source.readBytes())
            val captured = wavData(bytes)
            assertEquals(sourcePcm.size / 3 * 4, captured.size, "24-bit->32-bit container size")
            var diff = -1
            for (i in 0 until sourcePcm.size / 3) {
                if (captured[i * 4] != 0.toByte() ||
                    captured[i * 4 + 1] != sourcePcm[i * 3] ||
                    captured[i * 4 + 2] != sourcePcm[i * 3 + 1] ||
                    captured[i * 4 + 3] != sourcePcm[i * 3 + 2]) {
                    diff = i; break
                }
            }
            println("MPV 24 LEFT-ALIGNED: diff=$diff")
            assertEquals(-1, diff, "libmpv 24-bit samples are not left-aligned in 32-bit")
        } finally {
            engine.close(); out.delete()
        }
    }

    private fun wavBits(bytes: ByteArray): Int {
        var i = 12
        while (i + 8 <= bytes.size) {
            val id = String(bytes, i, 4, Charsets.US_ASCII)
            val size = (bytes[i + 4].toInt() and 0xFF) or
                ((bytes[i + 5].toInt() and 0xFF) shl 8) or
                ((bytes[i + 6].toInt() and 0xFF) shl 16) or
                ((bytes[i + 7].toInt() and 0xFF) shl 24)
            if (id == "fmt " && i + 8 + 16 <= bytes.size) {
                return (bytes[i + 8 + 14].toInt() and 0xFF) or ((bytes[i + 8 + 15].toInt() and 0xFF) shl 8)
            }
            i += 8 + size + (size and 1)
        }
        return -1
    }

    private fun wavFormat(bytes: ByteArray): Int {
        var i = 12
        while (i + 8 <= bytes.size) {
            val id = String(bytes, i, 4, Charsets.US_ASCII)
            val size = (bytes[i + 4].toInt() and 0xFF) or
                ((bytes[i + 5].toInt() and 0xFF) shl 8) or
                ((bytes[i + 6].toInt() and 0xFF) shl 16) or
                ((bytes[i + 7].toInt() and 0xFF) shl 24)
            if (id == "fmt " && i + 10 <= bytes.size) {
                return (bytes[i + 8].toInt() and 0xFF) or ((bytes[i + 9].toInt() and 0xFF) shl 8)
            }
            i += 8 + size + (size and 1)
        }
        return -1
    }

    private fun wavData(bytes: ByteArray): ByteArray {
        var i = 12
        while (i + 8 <= bytes.size) {
            val id = String(bytes, i, 4, Charsets.US_ASCII)
            val size = (bytes[i + 4].toInt() and 0xFF) or
                ((bytes[i + 5].toInt() and 0xFF) shl 8) or
                ((bytes[i + 6].toInt() and 0xFF) shl 16) or
                ((bytes[i + 7].toInt() and 0xFF) shl 24)
            if (id == "data") {
                val end = minOf(bytes.size, i + 8 + size)
                return bytes.copyOfRange(i + 8, end)
            }
            i += 8 + size + (size and 1)
        }
        error("no data chunk")
    }
}
