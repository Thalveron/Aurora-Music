package aurora

import org.junit.Test
import kotlin.random.Random
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import aurora.core.audio.*

/**
 * T-05: the adaptive buffer must stay inside its 2–16 MiB window over an arbitrarily long run.
 * The policy deliberately does not measure throughput during playback, so the property under
 * test is bounded convergence rather than a "measured bandwidth" claim.
 */
class AdaptiveBufferConvergenceTest {
    private val mib = 1024 * 1024

    @Test fun randomWalkNeverEscapesTheBoundedWindow() {
        val random = Random(42)
        var current = AdaptiveBufferPolicy.INITIAL_BYTES
        var grew = 0
        var shrank = 0
        repeat(20_000) {
            val capacity = if (random.nextInt(4) == 0) 0 else random.nextInt(1 * mib, 40 * mib)
            val ceiling = if (capacity > 0) minOf(capacity, AdaptiveBufferPolicy.MAX_BYTES) else AdaptiveBufferPolicy.MAX_BYTES
            val floor = minOf(AdaptiveBufferPolicy.MIN_BYTES, ceiling)
            val underrun = random.nextBoolean()
            val before = current
            current = AdaptiveBufferPolicy.next(current, capacity, underrun)
            if (current > before) grew++ else if (current < before) shrank++
            assertTrue(current >= floor, "current=$current below floor=$floor ceiling=$ceiling capacity=$capacity")
            // One step may never rise above max(previous target, its ceiling): growth is clamped
            // and shrink only subtracts. A target that is already above a *shrunken* capacity
            // therefore survives for a while — that is the documented gap below.
            assertTrue(
                current <= maxOf(before, ceiling, AdaptiveBufferPolicy.INITIAL_BYTES),
                "current=$current above max(before=$before, ceiling=$ceiling)",
            )
            assertTrue(current <= AdaptiveBufferPolicy.MAX_BYTES, "current=$current above the hard ceiling")
            if (underrun) assertTrue(current <= ceiling, "underrun growth exceeded ceiling=$ceiling")
        }
        assertTrue(grew > 0 && shrank > 0, "the walk must exercise both directions: grew=$grew shrank=$shrank")
    }

    @Test fun underrunsGrowAndStablePlaybackShrinks() {
        assertEquals(
            AdaptiveBufferPolicy.INITIAL_BYTES + AdaptiveBufferPolicy.STEP_UP,
            AdaptiveBufferPolicy.next(AdaptiveBufferPolicy.INITIAL_BYTES, 16 * mib, underrunsIncreased = true),
        )
        assertEquals(
            AdaptiveBufferPolicy.INITIAL_BYTES - AdaptiveBufferPolicy.STEP_DOWN,
            AdaptiveBufferPolicy.next(AdaptiveBufferPolicy.INITIAL_BYTES, 16 * mib, underrunsIncreased = false),
        )
    }

    @Test fun growthStopsAtTheCeilingAndShrinkStopsAtTheFloor() {
        assertEquals(
            AdaptiveBufferPolicy.MAX_BYTES,
            AdaptiveBufferPolicy.next(AdaptiveBufferPolicy.MAX_BYTES, 0, underrunsIncreased = true),
        )
        assertEquals(
            AdaptiveBufferPolicy.MIN_BYTES,
            AdaptiveBufferPolicy.next(AdaptiveBufferPolicy.MIN_BYTES, 0, underrunsIncreased = false),
        )
        // Growth is clamped to a ring buffer smaller than the nominal window.
        assertEquals(mib, AdaptiveBufferPolicy.next(AdaptiveBufferPolicy.INITIAL_BYTES, mib, underrunsIncreased = true))
        // Known gap (documented, not fixed here because this change is tests-only): the shrink
        // branch subtracts STEP_DOWN and never clamps down to a shrunken capacity, so a target
        // that is already above `capacity` stays above it until enough stable steps run.
        assertEquals(
            AdaptiveBufferPolicy.INITIAL_BYTES - AdaptiveBufferPolicy.STEP_DOWN,
            AdaptiveBufferPolicy.next(AdaptiveBufferPolicy.INITIAL_BYTES, mib, underrunsIncreased = false),
        )
    }

    @Test fun fourSecondTargetTracksBitrateWithinTheWindow() {
        // 192 kHz / 24-bit stereo = 1,152,000 B/s; four seconds is 4,608,000 bytes.
        assertEquals(4_608_000, AdaptiveBufferPolicy.targetForBitrate(1_152_000))
        // 44.1 kHz / 16-bit stereo = 176,400 B/s; four seconds is below the floor.
        assertEquals(AdaptiveBufferPolicy.MIN_BYTES, AdaptiveBufferPolicy.targetForBitrate(176_400))
        // Extreme rates clamp at the ceiling instead of growing without bound.
        assertEquals(AdaptiveBufferPolicy.MAX_BYTES, AdaptiveBufferPolicy.targetForBitrate(20_000_000))
        // An unknown rate keeps the startup default instead of guessing zero.
        assertEquals(AdaptiveBufferPolicy.INITIAL_BYTES, AdaptiveBufferPolicy.targetForBitrate(0))
    }

    @Test fun holdIsInclusiveAndMonotonic() {
        assertFalse(AdaptiveBufferPolicy.shouldHold(used = 100, target = 101))
        assertTrue(AdaptiveBufferPolicy.shouldHold(used = 101, target = 101))
        assertTrue(AdaptiveBufferPolicy.shouldHold(used = 102, target = 101))
    }

    @Test fun mpvPolicyTradesLatencyForResilience() {
        val local = AdaptiveBufferPolicy.mpv(networked = false)
        assertEquals("0.15", local.audioBuffer)
        assertEquals(5, local.cacheSecs)

        val network = AdaptiveBufferPolicy.mpv(networked = true)
        assertEquals("0.35", network.audioBuffer)
        assertEquals(20, network.cacheSecs)

        val loaded = AdaptiveBufferPolicy.mpv(networked = true, cpuLoad = 0.9)
        assertEquals("0.7", loaded.audioBuffer)
        assertEquals(45, loaded.cacheSecs)

        // The threshold is exclusive: exactly 0.85 keeps the normal network profile.
        assertEquals(20, AdaptiveBufferPolicy.mpv(networked = true, cpuLoad = 0.85).cacheSecs)
        // Unknown CPU load must not silently pick the most aggressive profile.
        assertEquals(20, AdaptiveBufferPolicy.mpv(networked = true, cpuLoad = null).cacheSecs)
    }
}
