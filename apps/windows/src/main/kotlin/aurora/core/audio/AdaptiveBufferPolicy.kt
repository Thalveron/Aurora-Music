package aurora.core.audio

/** Bounded adaptive buffer target: grow after underruns, shrink when stable. */
internal object AdaptiveBufferPolicy {
    const val MIN_BYTES = 2 * 1024 * 1024
    const val INITIAL_BYTES = 4 * 1024 * 1024
    const val MAX_BYTES = 16 * 1024 * 1024
    const val STEP_UP = 2 * 1024 * 1024
    const val STEP_DOWN = 512 * 1024

    fun next(current: Int, capacity: Int, underrunsIncreased: Boolean): Int {
        val ceiling = if (capacity > 0) minOf(capacity, MAX_BYTES) else MAX_BYTES
        val floor = minOf(MIN_BYTES, ceiling)
        return if (underrunsIncreased) {
            (current + STEP_UP).coerceAtMost(ceiling)
        } else {
            (current - STEP_DOWN).coerceAtLeast(floor)
        }
    }

    fun shouldHold(used: Int, target: Int): Boolean = used >= target

    /** Four seconds of source PCM, bounded by the existing 2–16 MiB window. */
    fun targetForBitrate(bytesPerSecond: Long): Int {
        if (bytesPerSecond <= 0) return INITIAL_BYTES
        return (bytesPerSecond * 4).coerceIn(MIN_BYTES.toLong(), MAX_BYTES.toLong()).toInt()
    }

    data class MpvBufferSettings(val audioBuffer: String, val demuxerMax: String, val cacheSecs: Int)

    /**
     * Source-aware startup policy for libmpv. It is deliberately conservative:
     * local files favour startup latency; network streams favour resilience.
     * It does not pretend to measure throughput or re-tune during playback.
     */
    fun mpv(networked: Boolean, cpuLoad: Double? = null): MpvBufferSettings = when {
        !networked -> MpvBufferSettings("0.15", "16MiB", 5)
        cpuLoad != null && cpuLoad > 0.85 -> MpvBufferSettings("0.7", "128MiB", 45)
        else -> MpvBufferSettings("0.35", "64MiB", 20)
    }
}
