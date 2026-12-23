package aurora

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.app.*
import aurora.core.audio.*
import aurora.features.library.*
import aurora.features.playback.*

/** Retry snackbars must dispatch once and clear themselves. */
class RetryActionTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun runtimeMetricsAreSafeToSample() {
        val first = ResourceMetrics.read()
        Thread.sleep(20)
        val second = ResourceMetrics.read()
        assertTrue(first.heapUsedMiB >= 0 && first.heapMaxMiB > 0)
        assertTrue(first.threads > 0)
        assertTrue(second.uptimeSeconds >= first.uptimeSeconds)
        assertTrue(first.workingSetMiB == null || first.workingSetMiB > 0)
        assertTrue(first.handles == null || first.handles > 0)
        assertTrue(first.systemCpuLoad == null || first.systemCpuLoad!! in 0.0..1.0)
    }

    @Test fun windowsProcessMetricsAreAvailable() {
        org.junit.Assume.assumeTrue(
            "Windows-only process metrics",
            System.getProperty("os.name").contains("Windows", ignoreCase = true),
        )
        val metrics = ResourceMetrics.read()
        println("RESOURCE: working=${metrics.workingSetMiB}MiB handles=${metrics.handles} " +
            "heap=${metrics.heapUsedMiB}MiB threads=${metrics.threads}")
        assertTrue(metrics.workingSetMiB != null && metrics.workingSetMiB!! > 0)
        assertTrue(metrics.handles != null && metrics.handles!! > 0)
    }

    @Test fun messageActionRunsOnceAndClears() {
        val d = Desk(SessionFile(temp.root.resolve("retry.json").toPath()))
        var calls = 0
        d.notify("network failed", "Retry") { calls++ }
        assertEquals("Retry", d.actionLabel)
        assertTrue(d.messageAction != null)
        d.runMessageAction()
        assertEquals(1, calls)
        assertEquals("", d.actionLabel)
        assertTrue(d.messageAction == null)
        d.runMessageAction()
        assertEquals(1, calls, "action must not run twice")
        d.close()
    }

    @Test fun boundedPolicySkipsLocalAndPermanentHttpErrors() {
        val local = Track("file.flac", "local", "artist")
        val server = Track("id", "server", "artist").copy(streamUrl = "https://example.invalid/a.flac", source = "server")
        assertEquals(listOf(1000L, 3000L), listOf(1, 2).map(AutoRetryPolicy::delayMs))
        assertTrue(!AutoRetryPolicy.retryable(local, "connection reset"))
        assertTrue(AutoRetryPolicy.retryable(server, "connection reset"))
        assertTrue(!AutoRetryPolicy.retryable(server, "HTTP 404 not found"))
        assertTrue(!AutoRetryPolicy.retryable(server, "403 forbidden"))
    }

    @Test fun adaptiveBufferStaysBounded() {
        assertEquals(6 * 1024 * 1024,
            AdaptiveBufferPolicy.next(4 * 1024 * 1024, 16 * 1024 * 1024, underrunsIncreased = true))
        assertEquals(4 * 1024 * 1024 - 512 * 1024,
            AdaptiveBufferPolicy.next(4 * 1024 * 1024, 16 * 1024 * 1024, underrunsIncreased = false))
        assertEquals(16 * 1024 * 1024,
            AdaptiveBufferPolicy.next(16 * 1024 * 1024, 16 * 1024 * 1024, underrunsIncreased = true))
        assertEquals(AdaptiveBufferPolicy.MIN_BYTES,
            AdaptiveBufferPolicy.next(AdaptiveBufferPolicy.MIN_BYTES, 16 * 1024 * 1024, false))
        assertTrue(AdaptiveBufferPolicy.shouldHold(4 * 1024 * 1024, 4 * 1024 * 1024))
        assertEquals(AdaptiveBufferPolicy.MIN_BYTES,
            AdaptiveBufferPolicy.targetForBitrate(44_100L * 2 * 2))
        assertEquals(4_608_000,
            AdaptiveBufferPolicy.targetForBitrate(192_000L * 2 * 3))
    }

    @Test fun autoNextNeverRepeatsFailedEntry() {
        assertEquals(2, AutoRetryPolicy.nextIndex(1, 3, shuffle = false, loopAll = false))
        assertEquals(null, AutoRetryPolicy.nextIndex(2, 3, shuffle = false, loopAll = false))
        assertEquals(0, AutoRetryPolicy.nextIndex(2, 3, shuffle = false, loopAll = true))
        val shuffled = AutoRetryPolicy.nextIndex(1, 3, shuffle = true, loopAll = false)
        assertTrue(shuffled != null && shuffled != 1)
        assertEquals(null, AutoRetryPolicy.nextIndex(0, 1, shuffle = false, loopAll = true))
    }

    @Test fun mpvAutoBufferIsSourceAwareAndBounded() {
        assertEquals("0.15", AdaptiveBufferPolicy.mpv(networked = false).audioBuffer)
        assertEquals("0.35", AdaptiveBufferPolicy.mpv(networked = true).audioBuffer)
        assertEquals("0.7", AdaptiveBufferPolicy.mpv(networked = true, cpuLoad = 0.95).audioBuffer)
        assertTrue(AdaptiveBufferPolicy.mpv(networked = true).cacheSecs in 5..60)
    }
}
