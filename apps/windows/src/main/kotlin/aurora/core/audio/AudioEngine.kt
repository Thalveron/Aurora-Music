package aurora.core.audio

import java.io.File
import aurora.features.library.*
import aurora.features.servers.*

/** Playback states the UI understands, independent of any particular audio backend. */
internal enum class PlaybackState { STOPPED, OPENING, BUFFERING, PLAYING, PAUSED, ENDED, ERROR }

/**
 * What an audio backend can actually guarantee on this machine. A backend may only set
 * [bitPerfect] when it bypasses the Windows mixer and neither resamples nor changes the
 * sample format; the UI must never claim more than this record says.
 */
internal data class AudioCapabilities(
    val id: String,
    val name: String,
    val version: String,
    /** Human readable description of the real output path, including the measured format. */
    val outputPath: String,
    val exclusiveMode: Boolean,
    val bitPerfect: Boolean,
    val followsSourceSampleRate: Boolean,
    val nativeDsd: Boolean,
    val dop: Boolean,
    val gapless: Boolean,
    /** True while the application gain is applied in software to the decoded samples. */
    val softwareVolume: Boolean,
    val limitations: List<String>,
)

/** One pluggable playback backend; the player UI and session logic only talk to this. */
internal interface AudioEngine : AutoCloseable {
    val capabilities: AudioCapabilities
    val state: PlaybackState
    val time: Long
    val length: Long
    val seekable: Boolean
    /** True when this backend can play [mrl] without a fallback. */
    fun supports(mrl: String): Boolean = true
    fun play(mrl: String)
    fun pause(paused: Boolean)
    fun seek(ms: Long)

    /**
     * Arms the next track for sample-continuous playback where the backend can do it (native
     * WASAPI with identical source format). Backends without gapless simply ignore this.
     */
    fun setNext(mrl: String?) = Unit
    fun stop()
    fun volume(percent: Int)
    fun syncStartupVolume()

    /**
     * Applies live-mutable mpv settings (device, buffer, gapless) without interrupting playback.
     * Returns true when applied in-place, or false when a full engine reopen is required
     * (e.g. WASAPI exclusive/shared, sample rate, or sample format changed).
     */
    fun applyLiveConfig(config: MpvConfig): Boolean = false
}

/**
 * Backend registry plus the two policies the professional-audio requirements depend on:
 * how a stream URL is chosen (original unless the user opted in to transcoding) and the
 * gain mapping of the bundled LibVLC backend.
 *
 * The bundled engine is LibVLC 3.0.24. Its Windows output chain is WASAPI *shared* mode
 * (millisecond evidence: VLC log `wasapi: modified format`, `output 'f32l' 48000 Hz`), it
 * runs a float mixer and a samplerate converter, so it is deliberately reported as neither
 * exclusive nor bit-perfect. A native WASAPI-exclusive/ASIO backend is not part of this
 * build; the UI says so instead of silently pretending.
 */
internal object AudioEngines {
    val mpvCapabilities: AudioCapabilities = AudioCapabilities(
        id = "libmpv",
        name = "libmpv（开源正式引擎）",
        version = MpvAudioEngine.MPV_VERSION,
        outputPath = "libmpv → WASAPI（共享；可在设置中选择独占）",
        exclusiveMode = false,
        bitPerfect = false,
        followsSourceSampleRate = true,
        nativeDsd = false,
        dop = false,
        gapless = true,
        softwareVolume = true,
        limitations = listOf(
            "libmpv 是默认正式引擎；Aurora 通过官方 C API 调用，不修改其音频核心。",
            "共享模式经过 Windows 混音器；独占模式是否真正绕过混音取决于驱动。",
            "位完美尚未做 DAC loopback 验证，因此不标记为 bitPerfect。",
            "DSD/DoP 直通未作为该引擎的已验证能力。",
        ),
    )

    fun mpvDllDir(): File? {
        System.getProperty("aurora.mpv")?.let { return File(it) }
        val local = File(System.getProperty("user.dir"), "mpv")
        if (local.isDirectory) return local
        val app = System.getProperty("aurora.app")?.let(::File)?.resolve("mpv")
        return app?.takeIf { it.isDirectory }
    }

    fun createMpv(config: MpvConfig = MpvConfig()): AudioEngine {
        val dir = mpvDllDir() ?: error("libmpv 组件未安装（mpv/libmpv-2.dll）")
        return MpvAudioEngine(config, silent = System.getProperty("aurora.audio.silent", "0") == "1", dllOverride = dir)
    }

    fun mpvDevices(): List<Pair<String, String>> {
        val dir = mpvDllDir() ?: return emptyList()
        return runCatching { MpvAudioEngine.devices(dir) }.getOrDefault(emptyList())
    }


    /**
     * Server tracks play the original file unless the user explicitly picked a transcoding
     * bitrate in Settings. Local files and server downloads never pass through this path.
     */
    internal fun streamUrl(api: MusicServer, track: Track, bitrate: Int, format: String): String =
        if (api is Subsonic && bitrate > 0) api.stream(track, bitrate, format) else api.streamUrl(track)

    internal fun streamTarget(api: MusicServer, track: Track, bitrate: Int, format: String): ServerStreamTarget =
        if (api is Subsonic && bitrate > 0) ServerStreamTarget(api.stream(track, bitrate, format)) else api.streamTarget(track)
}
