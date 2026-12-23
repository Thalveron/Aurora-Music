package aurora

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.features.library.*

class AudioEqualizerTest {
    @Test fun disabledOrFlatProducesEmptyFilter() {
        assertEquals("", AudioEqualizer.buildMpvFilterGraph(false, listOf(6.0, 5.0, 4.0, 2.0, 0.0, 0.0, 0.0, 0.0, 1.0, 1.0)))
        assertEquals("", AudioEqualizer.buildMpvFilterGraph(true, AudioEqualizer.FLAT_BANDS))
        assertEquals("", AudioEqualizer.buildMpvFilterGraph(true, List(10) { 0.02 }))
    }

    @Test fun defaultsAreOffAndShared() {
        val cfg = MpvConfig()
        assertFalse(cfg.eqEnabled)
        assertEquals("FLAT", cfg.eqPreset)
        assertEquals(AudioEqualizer.FLAT_BANDS, cfg.eqBands)
        assertEquals("shared", cfg.outputMode)
    }

    @Test fun boostAppliesAntiClippingPreampAndLimiter() {
        val bass = AudioEqualizer.PRESETS.getValue("BASS_BOOST")
        val graph = AudioEqualizer.buildMpvFilterGraph(true, bass)
        assertTrue(graph.startsWith("lavfi=["), "Expected lavfi chain: $graph")
        assertTrue(graph.contains("volume=-4.5dB"), "Expected -4.5dB preamp for +6dB boost: $graph")
        assertTrue(graph.contains("equalizer=f=31:t=q:w=1.41:g=6.0"), "Expected 31Hz band: $graph")
        assertTrue(graph.contains("equalizer=f=62:t=q:w=1.41:g=5.0"), "Expected 62Hz band: $graph")
        assertFalse(graph.contains("equalizer=f=500:"), "Flat 0dB bands should be omitted: $graph")
        assertTrue(graph.endsWith("alimiter=limit=0.98:attack=5:release=50]"), "Expected safety limiter: $graph")
    }

    @Test fun cutOnlySkipsPreampButKeepsBandsAndLimiter() {
        val bands = listOf(-4.0, -2.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, -3.0)
        assertEquals(0.0, AudioEqualizer.computePreampDb(bands))
        val graph = AudioEqualizer.buildMpvFilterGraph(true, bands)
        assertFalse(graph.contains("volume="), "Cut-only EQ should not attenuate preamp: $graph")
        assertTrue(graph.contains("equalizer=f=31:t=q:w=1.41:g=-4.0"))
        assertTrue(graph.contains("equalizer=f=16000:t=q:w=1.41:g=-3.0"))
    }

    @Test fun clampsOutOfRangeAndNaNValues() {
        val norm = AudioEqualizer.normalizeBands(listOf(25.0, -99.0, Double.NaN, Double.POSITIVE_INFINITY))
        assertEquals(10, norm.size)
        assertEquals(12.0, norm[0])
        assertEquals(-12.0, norm[1])
        assertEquals(0.0, norm[2])
        assertEquals(0.0, norm[3])
        assertEquals(0.0, norm[9])
        assertEquals(-9.0, AudioEqualizer.computePreampDb(listOf(12.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0)))
    }
}
