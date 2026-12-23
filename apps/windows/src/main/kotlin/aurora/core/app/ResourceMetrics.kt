package aurora.core.app

import com.sun.jna.Library
import com.sun.jna.Memory
import com.sun.jna.Native
import com.sun.jna.Pointer
import com.sun.jna.ptr.IntByReference

/** Lightweight runtime metrics for the diagnostics page; no audio device is touched. */
internal data class ResourceMetrics(
    val heapUsedMiB: Long,
    val heapMaxMiB: Long,
    val workingSetMiB: Long?,
    val handles: Int?,
    val threads: Int,
    val systemCpuLoad: Double?,
    /** CPU load of this process, 0..1. Null when the OS does not expose it. */
    val processCpuLoad: Double? = null,
    /** GPU load is not available through a portable Java/Windows API; null means unavailable. */
    val gpuLoad: Double? = null,
    val uptimeSeconds: Long,
) {
    companion object {
        private val startedAt = System.nanoTime()
        private val processStartedAt = ProcessHandle.current().info().startInstant().orElse(null)

        fun systemCpuLoad(): Double? = runCatching {
            (java.lang.management.ManagementFactory.getOperatingSystemMXBean()
                as? com.sun.management.OperatingSystemMXBean)?.cpuLoad?.takeIf { it in 0.0..1.0 }
        }.getOrNull()

        fun processCpuLoad(): Double? = runCatching {
            (java.lang.management.ManagementFactory.getOperatingSystemMXBean()
                as? com.sun.management.OperatingSystemMXBean)?.processCpuLoad?.takeIf { it in 0.0..1.0 }
        }.getOrNull()

        private fun jvmThreads(): Int = runCatching {
            java.lang.management.ManagementFactory.getThreadMXBean().threadCount
        }.getOrDefault(Thread.activeCount())

        private interface Kernel32 : Library {
            fun GetCurrentProcess(): Pointer
            fun GetProcessHandleCount(process: Pointer, count: IntByReference): Boolean
        }

        private interface Psapi : Library {
            fun GetProcessMemoryInfo(process: Pointer, counters: Pointer, cb: Int): Boolean
        }

        private val processInfo: Pair<Kernel32, Pointer>? by lazy {
            runCatching {
                val kernel = Native.load("kernel32", Kernel32::class.java)
                kernel to kernel.GetCurrentProcess()
            }.getOrNull()
        }
        private val psapi: Psapi? by lazy { runCatching { Native.load("psapi", Psapi::class.java) }.getOrNull() }

        fun read(): ResourceMetrics {
            val runtime = Runtime.getRuntime()
            val process = processInfo
            var workingSet: Long? = null
            var handles: Int? = null
            if (process != null) {
                runCatching {
                    val count = IntByReference()
                    if (process.first.GetProcessHandleCount(process.second, count)) handles = count.value
                }
                val api = psapi
                if (api != null) {
                    runCatching {
                        val counters = Memory(72)
                        try {
                            counters.clear()
                            counters.setInt(0, 72)
                            if (api.GetProcessMemoryInfo(process.second, counters, 72)) {
                                workingSet = counters.getLong(16) / 1_048_576L
                            }
                        } finally {
                            counters.close()
                        }
                    }
                }
            }
            return ResourceMetrics(
                heapUsedMiB = (runtime.totalMemory() - runtime.freeMemory()) / 1_048_576L,
                heapMaxMiB = runtime.maxMemory() / 1_048_576L,
                workingSetMiB = workingSet,
                handles = handles,
                threads = jvmThreads(),
                systemCpuLoad = systemCpuLoad(),
                processCpuLoad = processCpuLoad(),
                gpuLoad = null,
                uptimeSeconds = processStartedAt?.let {
                    java.time.Duration.between(it, java.time.Instant.now()).seconds.coerceAtLeast(0)
                } ?: ((System.nanoTime() - startedAt) / 1_000_000_000L),
            )
        }
    }
}
