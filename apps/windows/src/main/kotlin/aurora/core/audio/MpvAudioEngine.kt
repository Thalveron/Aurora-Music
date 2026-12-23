package aurora.core.audio

import aurora.core.app.ResourceMetrics
import aurora.core.logging.DiagLogger
import aurora.features.library.MpvConfig
import com.sun.jna.Library
import com.sun.jna.Memory
import com.sun.jna.Native
import com.sun.jna.Pointer
import com.sun.jna.StringArray
import com.sun.jna.Structure
import java.io.File

/**
 * Frozen, self-contained JNA binding to the official libmpv C API.
 * Upper layers (UI, lyrics, playlists, Backend) must never touch mpv handles,
 * property names, or command strings directly; interact exclusively via [AudioEngine].
 */
internal class MpvAudioEngine(
    initialConfig: MpvConfig,
    private val silent: Boolean = false,
    private val dllOverride: File? = null,
    private val aoOverride: String? = null,
    private val pcmFile: File? = null,
) : AudioEngine {
    internal interface LibMpv : Library {
        fun mpv_client_api_version(): Long
        fun mpv_create(): Pointer?
        fun mpv_initialize(ctx: Pointer): Int
        fun mpv_terminate_destroy(ctx: Pointer)
        fun mpv_set_option_string(ctx: Pointer, name: String, value: String): Int
        fun mpv_set_property_string(ctx: Pointer, name: String, value: String): Int
        fun mpv_get_property(ctx: Pointer, name: String, format: Int, data: Pointer): Int
        fun mpv_get_property_string(ctx: Pointer, name: String): Pointer?
        fun mpv_free(data: Pointer)
        fun mpv_command(ctx: Pointer, args: Pointer): Int
        fun mpv_wakeup(ctx: Pointer)
        fun mpv_observe_property(ctx: Pointer, reply: Long, name: String, format: Int): Int
        fun mpv_wait_event(ctx: Pointer, timeout: Double): Pointer?
        fun mpv_error_string(error: Int): Pointer?
        fun mpv_free_node_contents(node: Pointer)
    }

    @Structure.FieldOrder("eventId", "error", "replyUserdata", "data")
    class MpvEvent : Structure {
        @JvmField var eventId: Int = 0
        @JvmField var error: Int = 0
        @JvmField var replyUserdata: Long = 0
        @JvmField var data: Pointer? = null
        constructor() : super()
        constructor(p: Pointer) : super(p) { read() }
    }

    @Structure.FieldOrder("name", "format", "data")
    class MpvEventProperty : Structure {
        @JvmField var name: Pointer? = null
        @JvmField var format: Int = 0
        @JvmField var data: Pointer? = null
        constructor() : super()
        constructor(p: Pointer) : super(p) { read() }
    }

    @Volatile private var config: MpvConfig = initialConfig
    private var lib: LibMpv? = null
    private var ctx: Pointer? = null
    private var eventThread: Thread? = null
    @Volatile private var running = false
    @Volatile private var stateValue = PlaybackState.STOPPED
    @Volatile private var timeMs = 0L
    @Volatile private var lengthMs = 0L
    @Volatile private var errorText: String? = null
    @Volatile private var trackSerialValue = 0
    @Volatile private var playlistPos = -1
    @Volatile private var pendingVolume = 100
    @Volatile private var fileLoaded = false
    @Volatile private var lastEffective: EffectiveAudio? = null
    @Volatile private var lastMrl: String = ""
    private var pendingNext: String? = null

    // Monotonic load generation isolates stale END_FILE / ERROR events from previous tracks
    // during rapid skipping, and guarantees ENDED fires at most once per natural EOF.
    @Volatile private var loadGen: Long = 0L
    @Volatile private var activeFileGen: Long = 0L
    @Volatile private var endedEmittedForGen: Long = -1L
    @Volatile private var isPausedByUser: Boolean = false
    @Volatile private var exclusiveFallbackTriggered: Boolean = false
    @Volatile internal var onExclusiveFallback: ((String) -> Unit)? = null

    override val capabilities: AudioCapabilities
        get() = AudioCapabilities(
            id = "libmpv",
            name = "libmpv",
            version = MPV_VERSION,
            outputPath = when {
                silent -> "libmpv / ao=null (silent test)"
                config.outputMode == "exclusive" -> "libmpv -> WASAPI exclusive (driver-dependent)"
                else -> "libmpv -> WASAPI shared (Windows mixer)"
            },
            exclusiveMode = !silent && config.outputMode == "exclusive",
            bitPerfect = false,
            followsSourceSampleRate = config.sampleRate == "auto",
            nativeDsd = false,
            dop = false,
            gapless = config.gapless,
            softwareVolume = true,
            limitations = listOf(
                "libmpv is the default engine; bit-perfect output has not been verified with DAC loopback.",
                "Shared output passes through the Windows mixer; exclusive bypass depends on the driver.",
                "DSD/DoP passthrough is not a verified capability of this integration.",
                if (silent) "Silent test mode: ao=null, no physical device is opened." else "Output is negotiated by libmpv's ao and the driver.",
            ),
        )

    override val state: PlaybackState get() = stateValue
    override val time: Long get() = timeMs
    override val length: Long get() = lengthMs
    override val seekable: Boolean get() = stateValue != PlaybackState.STOPPED && stateValue != PlaybackState.ERROR
    internal val configKey: String get() = config.toString()
    internal val trackSerial: Int get() = trackSerialValue

    @Synchronized
    private fun ensureStarted(): LibMpv {
        lib?.let { if (ctx != null) return it }
        val library = loadLibrary(dllOverride)
        lib = library
        val handle = library.mpv_create() ?: error("libmpv: mpv_create failed")
        ctx = handle
        fun option(name: String, value: String) {
            val rc = library.mpv_set_option_string(handle, name, value)
            if (rc < 0) throw IllegalStateException("libmpv option $name=$value: " + library.errorText(rc))
        }
        fun optionalOption(name: String, value: String) {
            runCatching { library.mpv_set_option_string(handle, name, value) }
        }

        // Core headless audio-only pipeline with zero DSP coloration or dynamic compression.
        option("terminal", "no")
        option("msg-level", "all=no")
        option("vid", "no")
        option("vo", "null")
        option("audio-display", "no")
        option("gapless-audio", if (config.gapless) "yes" else "no")
        option("audio-exclusive", if (config.outputMode == "exclusive") "yes" else "no")
        option("audio-normalize-downmix", "no")
        option("replaygain", "no")
        option("audio-pitch-correction", "no")
        option("volume-max", "100")
        val initialAf = AudioEqualizer.buildMpvFilterGraph(config.eqEnabled, config.eqBands)
        val initialAfRc = library.mpv_set_option_string(handle, "af", initialAf)
        if (initialAfRc < 0 && initialAf.isNotEmpty()) {
            DiagLogger.warn("MpvAudioEngine", "Initial EQ filter rejected (${library.errorText(initialAfRc)}); falling back to flat")
            optionalOption("af", "")
        }
        optionalOption("audio-stream-silence", "no")
        optionalOption("audio-wait-open", "0.05")
        optionalOption("audio-fallback-to-null", "yes")

        // High-precision resampling when sample rate conversion is needed (ignored gracefully if unsupported).
        optionalOption("audio-swresample-o", "resampler=soxr,precision=28")
        optionalOption("audio-resample-cutoff", "0.96")

        // Network stream resilience (Navidrome / online radio): prevent dead-socket hangs.
        optionalOption("network-timeout", "12")
        optionalOption("demuxer-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_delay_max=4")

        option("ao", aoOverride ?: if (silent) "null" else "wasapi")
        if (pcmFile != null) {
            option("ao-pcm-file", pcmFile.absolutePath)
            option("ao-pcm-waveheader", "yes")
        }
        if (config.device.isNotBlank()) {
            // Fall back cleanly to system default if a previously chosen USB/BT device was unplugged.
            if (library.mpv_set_option_string(handle, "audio-device", config.device) < 0) {
                optionalOption("audio-device", "auto")
            }
        }
        if (config.sampleRate != "auto") option("audio-samplerate", config.sampleRate)
        if (config.audioFormat != "auto") option("audio-format", config.audioFormat)
        option("cache", "yes")
        applyBufferOptions(library, handle, config.buffer, useOptionApi = true)

        val init = library.mpv_initialize(handle)
        if (init < 0) {
            library.mpv_terminate_destroy(handle)
            ctx = null
            throw IllegalStateException("libmpv initialize: " + library.errorText(init))
        }
        observe(library, handle, "time-pos", MPV_FORMAT_DOUBLE)
        observe(library, handle, "duration", MPV_FORMAT_DOUBLE)
        observe(library, handle, "pause", MPV_FORMAT_FLAG)
        observe(library, handle, "paused-for-cache", MPV_FORMAT_FLAG)
        observe(library, handle, "playlist-pos", MPV_FORMAT_INT64)
        running = true
        eventThread = Thread({ eventLoop(library, handle) }, "aurora-libmpv-events").apply {
            isDaemon = true
            start()
        }
        return library
    }

    private fun applyBufferOptions(library: LibMpv, handle: Pointer, strategy: String, useOptionApi: Boolean) {
        fun set(name: String, value: String) {
            runCatching {
                if (useOptionApi) library.mpv_set_option_string(handle, name, value)
                else library.mpv_set_property_string(handle, name, value)
            }
        }
        when (strategy) {
            "low" -> {
                set("audio-buffer", "0.18")
                set("demuxer-max-bytes", "16MiB")
                set("cache-secs", "5")
            }
            "safe" -> {
                set("audio-buffer", "0.80")
                set("demuxer-max-bytes", "128MiB")
                set("cache-secs", "60")
            }
            else -> {
                // Generous 0.40s audio buffer avoids high-bitrate FLAC dropouts and pop/click on load.
                set("audio-buffer", "0.40")
                set("demuxer-max-bytes", "64MiB")
                set("cache-secs", "20")
            }
        }
    }

    private fun observe(library: LibMpv, handle: Pointer, name: String, format: Int) {
        val rc = library.mpv_observe_property(handle, 0, name, format)
        if (rc < 0) throw IllegalStateException("libmpv observe $name: " + library.errorText(rc))
    }

    private fun eventLoop(library: LibMpv, handle: Pointer) {
        while (running) {
            val eventPtr = library.mpv_wait_event(handle, 0.08) ?: continue
            val event = MpvEvent(eventPtr)
            when (event.eventId) {
                MPV_EVENT_SHUTDOWN -> running = false
                MPV_EVENT_START_FILE -> {
                    synchronized(this) {
                        activeFileGen = loadGen
                    }
                }
                MPV_EVENT_END_FILE -> {
                    val reason = event.data?.getInt(0) ?: MPV_END_FILE_REASON_EOF
                    val err = event.data?.getInt(4) ?: 0
                    synchronized(this) {
                        val isCurrent = activeFileGen == loadGen
                        when {
                            // Replaced by a new loadfile/stop/quit: never fire ENDED or ERROR.
                            reason == MPV_END_FILE_REASON_STOP ||
                                reason == MPV_END_FILE_REASON_QUIT ||
                                reason == MPV_END_FILE_REASON_REDIRECT -> Unit

                            reason == MPV_END_FILE_REASON_ERROR || err != 0 -> {
                                if (isCurrent) {
                                    val raw = library.errorText(err)
                                    errorText = if (raw.contains("no audio or video data", ignoreCase = true))
                                        "libmpv 无法解码此文件（DFF/DSD 编码可能不受支持）"
                                    else "libmpv end-file: $raw"
                                    stateValue = PlaybackState.ERROR
                                }
                            }

                            reason == MPV_END_FILE_REASON_EOF -> {
                                if (isCurrent && endedEmittedForGen != loadGen) {
                                    endedEmittedForGen = loadGen
                                    if (lengthMs > 0) timeMs = lengthMs
                                    stateValue = PlaybackState.ENDED
                                }
                            }
                        }
                    }
                }
                MPV_EVENT_FILE_LOADED -> {
                    synchronized(this) {
                        if (activeFileGen == loadGen) {
                            if (stateValue == PlaybackState.OPENING || stateValue == PlaybackState.BUFFERING) {
                                stateValue = if (isPausedByUser) PlaybackState.PAUSED else PlaybackState.PLAYING
                            }
                            fileLoaded = true
                            verifyExclusiveOutputOrFallback(library, handle)
                            pendingNext?.let { next -> runCatching { command(library, handle, "loadfile", next, "append") } }
                            pendingNext = null
                        }
                    }
                }
                MPV_EVENT_PLAYBACK_RESTART -> {
                    synchronized(this) {
                        if (activeFileGen == loadGen && stateValue != PlaybackState.PAUSED) {
                            stateValue = PlaybackState.PLAYING
                            verifyExclusiveOutputOrFallback(library, handle)
                        }
                    }
                }
                MPV_EVENT_PROPERTY_CHANGE -> {
                    val data = event.data ?: continue
                    val prop = MpvEventProperty(data)
                    val name = prop.name?.getString(0, "UTF-8") ?: continue
                    when (name) {
                        "time-pos" -> if (prop.format == MPV_FORMAT_DOUBLE && prop.data != null) {
                            if (activeFileGen == loadGen) {
                                timeMs = (prop.data!!.getDouble(0) * 1000.0).toLong().coerceAtLeast(0)
                            }
                        }
                        "duration" -> if (prop.format == MPV_FORMAT_DOUBLE && prop.data != null) {
                            if (activeFileGen == loadGen) {
                                lengthMs = (prop.data!!.getDouble(0) * 1000.0).toLong().coerceAtLeast(0)
                            }
                        }
                        "pause" -> if (prop.format == MPV_FORMAT_FLAG && prop.data != null) {
                            val paused = prop.data!!.getInt(0) != 0
                            isPausedByUser = paused
                            if (activeFileGen == loadGen && stateValue != PlaybackState.STOPPED &&
                                stateValue != PlaybackState.ENDED && stateValue != PlaybackState.ERROR) {
                                stateValue = if (paused) PlaybackState.PAUSED
                                else if (stateValue == PlaybackState.PAUSED) PlaybackState.PLAYING else stateValue
                            }
                        }
                        "paused-for-cache" -> if (prop.format == MPV_FORMAT_FLAG && prop.data != null) {
                            val buffering = prop.data!!.getInt(0) != 0
                            if (activeFileGen == loadGen && stateValue != PlaybackState.STOPPED &&
                                stateValue != PlaybackState.ENDED && stateValue != PlaybackState.ERROR) {
                                stateValue = when {
                                    buffering -> PlaybackState.BUFFERING
                                    isPausedByUser -> PlaybackState.PAUSED
                                    fileLoaded -> PlaybackState.PLAYING
                                    else -> stateValue
                                }
                            }
                        }
                        "playlist-pos" -> if (prop.format == MPV_FORMAT_INT64 && prop.data != null) {
                            val pos = prop.data!!.getLong(0).toInt()
                            if (pos > playlistPos) {
                                if (playlistPos >= 0 && pos > 0) trackSerialValue++
                                playlistPos = pos
                            }
                        }
                    }
                }
            }
        }
    }

    @Synchronized
    override fun play(mrl: String) {
        val library = ensureStarted()
        val handle = ctx ?: error("libmpv not initialized")
        lastMrl = mrl
        if (config.buffer == "auto") applyAutoBuffer(library, handle, mrl)
        loadGen++
        endedEmittedForGen = -1L
        errorText = null
        timeMs = 0
        lengthMs = 0
        trackSerialValue = 0
        playlistPos = -1
        fileLoaded = false
        pendingNext = null
        isPausedByUser = false
        stateValue = PlaybackState.OPENING
        setProperty(library, handle, "volume", mpvVolume(pendingVolume))
        command(library, handle, "loadfile", mrl, "replace")
        setProperty(library, handle, "pause", "no")
    }

    @Synchronized
    override fun setNext(mrl: String?) {
        if (!config.gapless) return
        val library = lib ?: return
        val handle = ctx ?: return
        if (!fileLoaded) {
            pendingNext = mrl
            return
        }
        runCatching {
            command(library, handle, "playlist-clear")
            if (!mrl.isNullOrBlank()) command(library, handle, "loadfile", mrl, "append")
        }
    }

    @Synchronized
    override fun pause(paused: Boolean) {
        val library = lib ?: return
        val handle = ctx ?: return
        isPausedByUser = paused
        setProperty(library, handle, "pause", if (paused) "yes" else "no")
        if (stateValue != PlaybackState.STOPPED && stateValue != PlaybackState.ENDED && stateValue != PlaybackState.ERROR) {
            stateValue = if (paused) PlaybackState.PAUSED else PlaybackState.PLAYING
        }
    }

    @Synchronized
    override fun seek(ms: Long) {
        val library = lib ?: return
        val handle = ctx ?: return
        val target = ms.coerceAtLeast(0)
        command(library, handle, "seek", "%.3f".format(target / 1000.0), "absolute")
        timeMs = target
    }

    @Synchronized
    override fun stop() {
        val library = lib ?: return
        val handle = ctx ?: return
        loadGen++
        pendingNext = null
        fileLoaded = false
        isPausedByUser = false
        runCatching { command(library, handle, "stop") }
        stateValue = PlaybackState.STOPPED
        timeMs = 0
    }

    @Synchronized
    override fun volume(percent: Int) {
        pendingVolume = percent.coerceIn(0, 100)
        val library = lib ?: return
        val handle = ctx ?: return
        setProperty(library, handle, "volume", mpvVolume(pendingVolume))
    }

    @Synchronized
    override fun applyLiveConfig(config: MpvConfig): Boolean {
        val prev = this.config
        if (prev.outputMode != config.outputMode ||
            prev.sampleRate != config.sampleRate ||
            prev.audioFormat != config.audioFormat) {
            return false
        }
        this.config = config
        val library = lib ?: return true
        val handle = ctx ?: return true
        if (prev.device != config.device) {
            val targetDevice = config.device.ifBlank { "auto" }
            if (library.mpv_set_property_string(handle, "audio-device", targetDevice) < 0) {
                runCatching { library.mpv_set_property_string(handle, "audio-device", "auto") }
            }
        }
        if (prev.gapless != config.gapless) {
            runCatching { library.mpv_set_property_string(handle, "gapless-audio", if (config.gapless) "yes" else "no") }
            if (!config.gapless) {
                pendingNext = null
                runCatching { command(library, handle, "playlist-clear") }
            }
        }
        if (prev.buffer != config.buffer) {
            if (config.buffer == "auto") {
                applyAutoBuffer(library, handle, lastMrl)
            } else {
                applyBufferOptions(library, handle, config.buffer, useOptionApi = false)
            }
        }
        if (prev.eqEnabled != config.eqEnabled || prev.eqBands != config.eqBands) {
            val af = AudioEqualizer.buildMpvFilterGraph(config.eqEnabled, config.eqBands)
            val rc = library.mpv_set_property_string(handle, "af", af)
            if (rc < 0) {
                DiagLogger.warn("MpvAudioEngine", "Live EQ filter rejected (${library.errorText(rc)}); clearing af")
                if (af.isNotEmpty()) {
                    library.mpv_set_property_string(handle, "af", "")
                }
            }
        }
        return true
    }

    /**
     * When WASAPI exclusive mode is requested on a device/driver that refuses exclusive open,
     * libmpv falls back to `current-ao=null` (silent). Detect that and smoothly switch back to
     * WASAPI shared mode with a sanitized log and user callback instead of playing silently.
     */
    private fun verifyExclusiveOutputOrFallback(library: LibMpv, handle: Pointer) {
        if (silent || config.outputMode != "exclusive" || exclusiveFallbackTriggered) return
        val currentAo = readPropertyString(library, handle, "current-ao")?.trim().orEmpty()
        if (currentAo.isEmpty() || currentAo.equals("null", ignoreCase = true)) {
            exclusiveFallbackTriggered = true
            config = config.copy(outputMode = "shared")
            DiagLogger.warn(
                "MpvAudioEngine",
                "WASAPI exclusive mode unavailable (current-ao=${currentAo.ifEmpty { "none" }}); falling back to shared mode",
            )
            val exRc = library.mpv_set_property_string(handle, "audio-exclusive", "no")
            if (exRc < 0) {
                DiagLogger.warn("MpvAudioEngine", "Reset audio-exclusive=no failed: ${library.errorText(exRc)}")
            }
            val aoRc = library.mpv_set_property_string(handle, "ao", "wasapi")
            if (aoRc < 0) {
                DiagLogger.warn("MpvAudioEngine", "Reset ao=wasapi failed: ${library.errorText(aoRc)}")
            }
            try {
                command(library, handle, "ao-reload")
            } catch (e: Exception) {
                DiagLogger.warn("MpvAudioEngine", "ao-reload after exclusive fallback failed: ${e.message}")
            }
            onExclusiveFallback?.invoke(currentAo.ifEmpty { "none" })
        }
    }

    /** mpv's volume property is cubic; Aurora's slider and native engine are linear. */
    private fun mpvVolume(percent: Int): String {
        val linear = percent.coerceIn(0, 100) / 100.0
        val mapped = if (linear <= 0.0) 0.0 else 100.0 * Math.cbrt(linear)
        return "%.3f".format(mapped)
    }

    override fun syncStartupVolume() = Unit

    fun currentError(): String? = errorText

    /** Actual decoded/output formats reported by libmpv while the track is open. */
    internal data class EffectiveAudio(
        val decodedRate: Int?,
        val decodedFormat: String?,
        val decodedChannels: Int?,
        val outputRate: Int?,
        val outputFormat: String?,
        val outputChannels: Int?,
        val filters: String,
        val volume: Double?,
    )

    internal fun effectiveAudio(): EffectiveAudio? {
        val library = lib ?: return lastEffective
        val handle = ctx ?: return lastEffective
        fun int(name: String): Int? {
            val memory = Memory(8)
            return try {
                if (library.mpv_get_property(handle, name, MPV_FORMAT_INT64, memory) < 0) null
                else memory.getLong(0).toInt()
            } finally {
                memory.close()
            }
        }
        fun string(name: String): String? = readPropertyString(library, handle, name)
        val result = EffectiveAudio(
            decodedRate = int("audio-params/samplerate"),
            decodedFormat = string("audio-params/format"),
            decodedChannels = int("audio-params/channel-count"),
            outputRate = int("audio-out-params/samplerate"),
            outputFormat = string("audio-out-params/format"),
            outputChannels = int("audio-out-params/channel-count"),
            filters = string("af").orEmpty(),
            volume = string("volume")?.toDoubleOrNull(),
        )
        if (result.outputRate != null || result.decodedRate != null) lastEffective = result
        return lastEffective ?: result
    }

    private fun readPropertyString(library: LibMpv, handle: Pointer, name: String): String? {
        val ptr = library.mpv_get_property_string(handle, name) ?: return null
        return try {
            ptr.getString(0, "UTF-8")
        } finally {
            runCatching { library.mpv_free(ptr) }
        }
    }

    override fun close() {
        var library: LibMpv? = null
        var handle: Pointer? = null
        var thread: Thread? = null
        synchronized(this) {
            running = false
            loadGen++
            val currentLibrary = lib
            val currentHandle = ctx
            library = currentLibrary
            handle = currentHandle
            ctx = null
            if (currentLibrary != null && currentHandle != null) {
                // Wake the event thread before releasing the lock; destroying a context while
                // another thread is inside mpv_wait_event is a use-after-free.
                runCatching { currentLibrary.mpv_wakeup(currentHandle) }
                runCatching { command(currentLibrary, currentHandle, "quit") }
            }
            thread = eventThread
            eventThread = null
        }
        // Never join while holding the monitor: eventLoop synchronizes on this object.
        thread?.let { runCatching { it.join(2000) } }
        val joined = thread?.isAlive != true
        val currentLibrary = library
        val currentHandle = handle
        if (currentLibrary != null && currentHandle != null && joined) {
            runCatching { currentLibrary.mpv_terminate_destroy(currentHandle) }
        }
        synchronized(this) { lib = null }
        stateValue = PlaybackState.STOPPED
    }

    private fun command(library: LibMpv, handle: Pointer, vararg args: String) {
        val array = StringArray(args, "UTF-8")
        val rc = library.mpv_command(handle, array)
        if (rc < 0) throw IllegalStateException("libmpv command ${args.firstOrNull()}: " + library.errorText(rc))
    }

    private fun setProperty(library: LibMpv, handle: Pointer, name: String, value: String) {
        val rc = library.mpv_set_property_string(handle, name, value)
        if (rc < 0) throw IllegalStateException("libmpv property $name: " + library.errorText(rc))
    }

    private fun LibMpv.errorText(code: Int): String =
        mpv_error_string(code)?.getString(0, "UTF-8") ?: "error $code"

    private fun applyAutoBuffer(library: LibMpv, handle: Pointer, mrl: String) {
        val networked = mrl.startsWith("http://", ignoreCase = true) || mrl.startsWith("https://", ignoreCase = true)
        val settings = AdaptiveBufferPolicy.mpv(networked, ResourceMetrics.systemCpuLoad())
        runCatching { setProperty(library, handle, "audio-buffer", settings.audioBuffer) }
        runCatching { setProperty(library, handle, "demuxer-max-bytes", settings.demuxerMax) }
        runCatching { setProperty(library, handle, "cache-secs", settings.cacheSecs.toString()) }
    }

    companion object {
        const val MPV_VERSION = "2026-11-27-git-1eab28e7b5"
        private const val MPV_FORMAT_FLAG = 3
        private const val MPV_FORMAT_INT64 = 4
        private const val MPV_FORMAT_DOUBLE = 5

        private const val MPV_EVENT_SHUTDOWN = 1
        private const val MPV_EVENT_START_FILE = 6
        private const val MPV_EVENT_END_FILE = 7
        private const val MPV_EVENT_FILE_LOADED = 8
        private const val MPV_EVENT_PLAYBACK_RESTART = 21
        private const val MPV_EVENT_PROPERTY_CHANGE = 22

        private const val MPV_END_FILE_REASON_EOF = 0
        private const val MPV_END_FILE_REASON_STOP = 2
        private const val MPV_END_FILE_REASON_QUIT = 3
        private const val MPV_END_FILE_REASON_ERROR = 4
        private const val MPV_END_FILE_REASON_REDIRECT = 5

        @Volatile private var cached: LibMpv? = null
        @Volatile private var cachedPath: String? = null

        fun loadLibrary(override: File? = null): LibMpv {
            val dir = override ?: System.getProperty("aurora.mpv")?.let(::File)
                ?: File(System.getProperty("user.dir"), "mpv")
            val dll = dir.resolve("libmpv-2.dll")
            require(dll.isFile) { "libmpv not found: ${dll.absolutePath}" }
            synchronized(this) {
                cached?.let { if (cachedPath == dll.absolutePath) return it }
                val loaded = Native.load(dll.absolutePath, LibMpv::class.java,
                    mapOf(Library.OPTION_STRING_ENCODING to "UTF-8"))
                cached = loaded
                cachedPath = dll.absolutePath
                return loaded
            }
        }

        /** Device list for the settings page; starts a short-lived mpv only when needed. */
        fun devices(dllOverride: File? = null): List<Pair<String, String>> {
            val library = loadLibrary(dllOverride)
            val handle = library.mpv_create() ?: return emptyList()
            val root = Memory(16)
            try {
                if (library.mpv_initialize(handle) < 0) return emptyList()
                val rc = library.mpv_get_property(handle, "audio-device-list", 6, root)
                if (rc < 0) return emptyList()
                val listPtr = root.getPointer(0) ?: return emptyList()
                val result = mutableListOf<Pair<String, String>>()
                val num = listPtr.getInt(0)
                val values = listPtr.getPointer(8) ?: return emptyList()
                for (i in 0 until num) {
                    val itemPtr = values.share(i.toLong() * 16) ?: continue
                    if (itemPtr.getInt(8) != 8) continue
                    val mapPtr = itemPtr.getPointer(0) ?: continue
                    val mapNum = mapPtr.getInt(0)
                    val mapValues = mapPtr.getPointer(8) ?: continue
                    val mapKeys = mapPtr.getPointer(16)
                    var name = ""; var description = ""
                    for (j in 0 until mapNum) {
                        val key = mapKeys?.getPointer(j.toLong() * 8)?.getString(0, "UTF-8") ?: continue
                        val valuePtr = mapValues.share(j.toLong() * 16) ?: continue
                        if (valuePtr.getInt(8) != 1) continue
                        val text = valuePtr.getPointer(0)?.getString(0, "UTF-8") ?: continue
                        if (key == "name") name = text
                        if (key == "description") description = text
                    }
                    if (name.isNotEmpty()) result += name to description.ifBlank { name }
                }
                return result
            } finally {
                runCatching { library.mpv_free_node_contents(root) }
                runCatching { library.mpv_terminate_destroy(handle) }
            }
        }
    }
}
