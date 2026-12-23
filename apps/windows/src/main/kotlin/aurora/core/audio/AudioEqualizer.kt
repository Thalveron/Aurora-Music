package aurora.core.audio

import java.util.Locale
import kotlin.math.abs
import aurora.core.i18n.*

/**
 * Pure 10-band equalizer preset definitions, normalization, anti-clipping headroom calculation,
 * and libmpv/libavfilter (`lavfi`) filter graph builder.
 *
 * When disabled or flat, [buildMpvFilterGraph] returns an empty string so libmpv runs with zero
 * audio filter overhead.
 */
internal object AudioEqualizer {
    val FREQUENCIES_HZ: List<Int> = listOf(31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000)
    const val MIN_GAIN_DB: Double = -12.0
    const val MAX_GAIN_DB: Double = 12.0
    private const val ACTIVE_THRESHOLD_DB: Double = 0.05
    private const val BAND_Q: Double = 1.41

    val FLAT_BANDS: List<Double> = List(FREQUENCIES_HZ.size) { 0.0 }

    val PRESETS: Map<String, List<Double>> = linkedMapOf(
        "FLAT" to listOf(0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0),
        "POP" to listOf(-1.0, 2.0, 4.0, 3.0, 1.0, -1.0, 1.0, 2.0, 3.0, 2.0),
        "VOCAL" to listOf(-2.0, -1.0, 0.0, 2.0, 4.0, 4.0, 3.0, 1.0, 0.0, -1.0),
        "BASS_BOOST" to listOf(6.0, 5.0, 4.0, 2.0, 0.0, 0.0, 0.0, 0.0, 1.0, 1.0),
        "ROCK" to listOf(4.0, 3.0, 1.0, -1.0, -1.0, 1.0, 3.0, 4.0, 4.0, 3.0),
        "ACOUSTIC" to listOf(2.0, 2.0, 1.0, 1.0, 2.0, 2.0, 3.0, 3.0, 2.0, 1.0),
    )

    fun normalizeBands(raw: List<Double>?): List<Double> {
        if (raw == null || raw.isEmpty()) return FLAT_BANDS
        return List(FREQUENCIES_HZ.size) { idx ->
            val v = raw.getOrNull(idx) ?: 0.0
            if (v.isNaN() || v.isInfinite()) 0.0
            else (Math.round(v.coerceIn(MIN_GAIN_DB, MAX_GAIN_DB) * 10.0) / 10.0)
        }
    }

    fun normalizePreset(raw: String?): String {
        val upper = raw?.trim()?.uppercase(Locale.US).orEmpty()
        return when {
            upper in PRESETS -> upper
            upper == "CUSTOM" -> "CUSTOM"
            else -> "FLAT"
        }
    }

    /**
     * Computes protective negative preamp headroom (in dB) when positive band boosts are present
     * so bass/treble boosts never clip into digital distortion.
     */
    fun computePreampDb(bands: List<Double>): Double {
        val norm = normalizeBands(bands)
        val maxBoost = norm.maxOrNull()?.coerceAtLeast(0.0) ?: 0.0
        if (maxBoost < ACTIVE_THRESHOLD_DB) return 0.0
        val preamp = -(maxBoost * 0.75).coerceAtMost(9.0)
        return Math.round(preamp * 10.0) / 10.0
    }

    /**
     * Builds the mpv `af` filter string. Returns `""` when disabled or effectively flat so no
     * filter graph is inserted into the playback pipeline.
     */
    fun buildMpvFilterGraph(enabled: Boolean, bands: List<Double>): String {
        if (!enabled) return ""
        val norm = normalizeBands(bands)
        val activeStages = ArrayList<String>(FREQUENCIES_HZ.size + 2)
        val preamp = computePreampDb(norm)
        if (preamp < -ACTIVE_THRESHOLD_DB) {
            activeStages += String.format(Locale.US, "volume=%.1fdB", preamp)
        }
        var hasBand = false
        for (i in FREQUENCIES_HZ.indices) {
            val g = norm[i]
            if (abs(g) < ACTIVE_THRESHOLD_DB) continue
            hasBand = true
            activeStages += String.format(
                Locale.US,
                "equalizer=f=%d:t=q:w=%.2f:g=%.1f",
                FREQUENCIES_HZ[i],
                BAND_Q,
                g,
            )
        }
        if (!hasBand) return ""
        activeStages += "alimiter=limit=0.98:attack=5:release=50"
        return "lavfi=[" + activeStages.joinToString(",") + "]"
    }
}
