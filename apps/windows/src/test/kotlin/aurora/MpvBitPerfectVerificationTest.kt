package aurora

import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.features.library.*

/**
 * Software-level bit-perfect verification. It compares libmpv's decoded PCM with a known
 * WAV reference and inspects libmpv's own audio-params/audio-out-params, not the settings UI.
 * No physical device is opened (ao=pcm).
 */
class MpvBitPerfectVerificationTest {
    @Test fun effectiveConfigAndPcmAreBitExactFor16BitWav() {
        val source = mediaFile("test-44100-16.wav")
        val reference = wavData(source.readBytes())
        val (captured, effective) = capture(source, "auto", "auto")
        println("BP 16: output=$effective")
        assertEquals(44100, effective.outputRate, "effective output rate")
        assertEquals(2, effective.outputChannels, "effective output channels")
        assertEquals("s16", effective.outputFormat, "effective output format")
        assertEquals("", effective.filters, "no audio filter may be active")
        assertEquals(100.0, effective.volume ?: -1.0, 0.001, "unity volume")
        assertEquals(reference.size, captured.size, "PCM length")
        assertTrue(reference.contentEquals(captured), "PCM bytes must match the source")
        val evidence = BitPerfectEvidence(
            outputMode = "exclusive",
            requestedSampleRate = "auto",
            requestedFormat = "auto",
            sourceRate = 44100, sourceChannels = 2, sourceValidBits = 16,
            decodedRate = effective.decodedRate, decodedFormat = effective.decodedFormat,
            decodedChannels = effective.decodedChannels,
            outputRate = effective.outputRate, outputFormat = effective.outputFormat,
            outputChannels = effective.outputChannels, outputValidBits = 16, outputIsFloat = false,
            pcmBytesMatchReference = true, unityGainAndNoDsp = true,
        )
        println("BP 16: status=${evidence.status()} reasons=${evidence.reasons()}")
        assertEquals(BitPerfectStatus.SOFTWARE_VERIFIED, evidence.status())
    }

    @Test fun sharedModeIsAConversionNotVerified() {
        val evidence = BitPerfectEvidence(outputMode = "shared", unityGainAndNoDsp = true,
            pcmBytesMatchReference = true)
        assertEquals(BitPerfectStatus.CONVERTED, evidence.status())
        assertTrue(evidence.reasons().isNotEmpty())
    }

    @Test fun fixedRateAndFormatAreConversions() {
        val rate = BitPerfectEvidence(outputMode = "exclusive", requestedSampleRate = "48000",
            unityGainAndNoDsp = true, pcmBytesMatchReference = true)
        assertEquals(BitPerfectStatus.CONVERTED, rate.status())
        val format = BitPerfectEvidence(outputMode = "exclusive", requestedFormat = "float",
            unityGainAndNoDsp = true, pcmBytesMatchReference = true)
        assertEquals(BitPerfectStatus.CONVERTED, format.status())
    }

    @Test fun nonUnityGainOrDspIsAConversion() {
        val evidence = BitPerfectEvidence(outputMode = "exclusive", unityGainAndNoDsp = false,
            pcmBytesMatchReference = true)
        assertEquals(BitPerfectStatus.CONVERTED, evidence.status())
    }

    @Test fun twentyFourBitIsLeftAlignedAndUses24ValidBits() {
        val source = mediaFile("test-48000-24.wav")
        val reference = wavData(source.readBytes())
        val (captured, effective) = capture(source, "auto", "auto")
        println("BP 24: output=$effective")
        assertEquals(48000, effective.outputRate, "effective output rate")
        assertEquals(2, effective.outputChannels, "effective output channels")
        assertTrue(effective.outputFormat == "s32" || effective.outputFormat == "s24",
            "unexpected 24-bit output format: ${effective.outputFormat}")
        assertEquals(reference.size / 3 * 4, captured.size, "24-bit output container length")
        var diff = -1
        for (i in 0 until reference.size / 3) {
            if (captured[i * 4] != 0.toByte() || captured[i * 4 + 1] != reference[i * 3] ||
                captured[i * 4 + 2] != reference[i * 3 + 1] || captured[i * 4 + 3] != reference[i * 3 + 2]) {
                diff = i; break
            }
        }
        println("BP 24: leftAlignedDiff=$diff")
        assertEquals(-1, diff, "24-bit samples must be left-aligned in the 32-bit container")
    }

    @Test fun hardwareVerificationIsNeverInferredFromSoftware() {
        val evidence = BitPerfectEvidence(
            outputMode = "exclusive", unityGainAndNoDsp = true, pcmBytesMatchReference = true,
        )
        assertEquals(BitPerfectStatus.SOFTWARE_VERIFIED, evidence.status())
        assertEquals(BitPerfectStatus.HARDWARE_VERIFIED, evidence.copy(hardwareLoopbackVerified = true).status())
    }

    @Test fun fourBitPerfectStatesHaveDistinctLabels() {
        val labels = BitPerfectStatus.entries.map { it.label() }
        println("BP LABELS: $labels")
        assertEquals(4, labels.toSet().size, "the four bit-perfect states must not collapse")
    }

    @Test fun nullOutputExposesEffectiveParams() {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val source = mediaFile("test-44100-16.wav")
        val engine = MpvAudioEngine(MpvConfig(buffer = "low"), silent = true, dllOverride = dllDir)
        try {
            engine.play(source.absolutePath)
            val deadline = System.currentTimeMillis() + 10_000
            while (System.currentTimeMillis() < deadline && engine.state != PlaybackState.ENDED) {
                if (engine.state == PlaybackState.PLAYING) {
                    println("NULL EFFECTIVE: ${engine.effectiveAudio()}")
                }
                Thread.sleep(50)
            }
            println("NULL FINAL: ${engine.effectiveAudio()}")
            assertTrue(engine.effectiveAudio()?.outputRate == 44100)
            assertTrue(engine.effectiveAudio()?.outputFormat == "s16")
        } finally {
            engine.close()
        }
    }

    private fun capture(source: File, rate: String, format: String): Pair<ByteArray, MpvAudioEngine.EffectiveAudio> {
        val dllDir = System.getenv("AURORA_MPV_DIR")?.let(::File)
            ?: File("../..", ".devtools/libmpv").absoluteFile.normalize()
        assumeTrue("libmpv-2.dll not found", File(dllDir, "libmpv-2.dll").isFile)
        val out = File.createTempFile("aurora-bp-", ".wav")
        val engine = MpvAudioEngine(
            MpvConfig(outputMode = "exclusive", sampleRate = rate, audioFormat = format, buffer = "low"),
            silent = true, dllOverride = dllDir, aoOverride = "pcm", pcmFile = out,
        )
        val params = MpvAudioEngine(
            MpvConfig(outputMode = "exclusive", sampleRate = rate, audioFormat = format, buffer = "low"),
            silent = true, dllOverride = dllDir,
        )
        try {
            params.play(source.absolutePath)
            var effective: MpvAudioEngine.EffectiveAudio? = null
            val pdeadline = System.currentTimeMillis() + 12_000
            while (System.currentTimeMillis() < pdeadline &&
                (effective?.outputRate == null || effective?.decodedRate == null ||
                    effective?.outputChannels == null || effective?.decodedChannels == null)) {
                if (params.state == PlaybackState.PLAYING || params.state == PlaybackState.ENDED) {
                    effective = params.effectiveAudio()
                }
                if (params.state == PlaybackState.ENDED && effective?.outputChannels != null) break
                Thread.sleep(20)
            }
            println("BP EFFECTIVE: $effective")
            assertTrue(effective?.outputRate != null, "libmpv did not expose audio-out-params")
            params.close()

            engine.play(source.absolutePath)
            val deadline = System.currentTimeMillis() + 20_000
            while (engine.state != PlaybackState.ENDED && System.currentTimeMillis() < deadline) Thread.sleep(20)
            assertEquals(PlaybackState.ENDED, engine.state)
            engine.close()
            assertTrue(out.isFile && out.length() > 44, "PCM output missing")
            val captured = wavData(out.readBytes())
            return captured to effective!!
        } finally {
            engine.close(); params.close(); out.delete()
        }
    }

    @Test fun stereoChannelIdentityIsPreserved() {
        val source = File.createTempFile("aurora-bp-stereo-", ".wav")
        try {
            writeDistinctStereoWav(source)
            val reference = wavData(source.readBytes())
            val (captured, effective) = capture(source, "auto", "auto")
            println("BP CHANNELS: output=$effective")
            assertEquals(48000, effective.outputRate)
            assertEquals("s16", effective.outputFormat)
            assertEquals(reference.size, captured.size)
            assertTrue(reference.contentEquals(captured), "left/right must not be swapped or mixed")
        } finally {
            source.delete()
        }
    }

    @Test fun fixedOutputRateIsExposedAsConversion() {
        val source = mediaFile("test-44100-16.wav")
        val (_, effective) = capture(source, "48000", "auto")
        println("BP RESAMPLE: output=$effective")
        assertEquals(48000, effective.outputRate)
        val evidence = BitPerfectEvidence(
            outputMode = "exclusive", requestedSampleRate = "48000", requestedFormat = "auto",
            sourceRate = 44100, sourceChannels = 2, sourceValidBits = 16,
            outputRate = effective.outputRate, outputChannels = effective.outputChannels,
            outputValidBits = 16, unityGainAndNoDsp = true, pcmBytesMatchReference = null,
        )
        assertEquals(BitPerfectStatus.CONVERTED, evidence.status())
        assertTrue(evidence.reasons().any { it.contains("采样率") || it.contains("重采样") })
    }

    @Test fun noDspFilterIsActive() {
        val source = mediaFile("test-44100-16.wav")
        val (_, effective) = capture(source, "auto", "auto")
        assertEquals("", effective.filters, "libmpv af must be empty")
    }

    private fun writeDistinctStereoWav(file: File) {
        val rate = 48_000
        val frames = 96_000
        val data = ByteArray(frames * 4)
        val buffer = java.nio.ByteBuffer.wrap(data).order(java.nio.ByteOrder.LITTLE_ENDIAN)
        for (i in 0 until frames) {
            val left = (kotlin.math.sin(2 * Math.PI * 440.0 * i / rate) * 0.2 * Short.MAX_VALUE).toInt()
            val right = (kotlin.math.sin(2 * Math.PI * 880.0 * i / rate) * 0.1 * Short.MAX_VALUE).toInt()
            buffer.putShort(left.toShort()); buffer.putShort(right.toShort())
        }
        val header = java.nio.ByteBuffer.allocate(44).order(java.nio.ByteOrder.LITTLE_ENDIAN)
        header.put("RIFF".toByteArray()).putInt(36 + data.size).put("WAVE".toByteArray())
        header.put("fmt ".toByteArray()).putInt(16).putShort(1).putShort(2)
            .putInt(rate).putInt(rate * 4).putShort(4).putShort(16)
        header.put("data".toByteArray()).putInt(data.size)
        file.outputStream().use { it.write(header.array()); it.write(data) }
    }

    private fun mediaFile(name: String): File {
        val media = File(System.getenv("AURORA_WASAPI_MEDIA") ?: "../../.devtools/wasapi-spike/media").absoluteFile.normalize()
        val file = media.resolve(name)
        assumeTrue("fixture $name missing", file.isFile)
        return file
    }

    private fun wavData(bytes: ByteArray): ByteArray {
        var i = 12
        while (i + 8 <= bytes.size) {
            val id = String(bytes, i, 4, Charsets.US_ASCII)
            val size = (bytes[i + 4].toInt() and 0xFF) or ((bytes[i + 5].toInt() and 0xFF) shl 8) or
                ((bytes[i + 6].toInt() and 0xFF) shl 16) or ((bytes[i + 7].toInt() and 0xFF) shl 24)
            if (id == "data") return bytes.copyOfRange(i + 8, minOf(bytes.size, i + 8 + size))
            i += 8 + size + (size and 1)
        }
        error("no data chunk")
    }
}
