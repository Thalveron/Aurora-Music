package aurora.core.audio

import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/**
 * Bit-perfect evidence is deliberately split from the user-facing promise:
 * - UNVERIFIED: no software capture proves the current path
 * - SOFTWARE_VERIFIED: byte-exact PCM was proven, but no DAC loopback
 * - CONVERTED: a known mixer/resampler/DSP/format conversion is active
 * - HARDWARE_VERIFIED: reserved for an actual DAC/SPDIF loopback
 */
internal enum class BitPerfectStatus {
    UNVERIFIED,
    SOFTWARE_VERIFIED,
    CONVERTED,
    HARDWARE_VERIFIED,
}

internal data class BitPerfectEvidence(
    val outputMode: String = "shared",
    val requestedSampleRate: String = "auto",
    val requestedFormat: String = "auto",
    val sourceRate: Int? = null,
    val sourceChannels: Int? = null,
    val sourceValidBits: Int? = null,
    val decodedRate: Int? = null,
    val decodedFormat: String? = null,
    val decodedChannels: Int? = null,
    val outputRate: Int? = null,
    val outputFormat: String? = null,
    val outputChannels: Int? = null,
    val outputValidBits: Int? = null,
    val outputIsFloat: Boolean? = null,
    /** Result of comparing the decoded PCM bytes with a known reference. */
    val pcmBytesMatchReference: Boolean? = null,
    /** True only when no volume/ReplayGain/DSP filter was active. */
    val unityGainAndNoDsp: Boolean? = null,
    /** Hardware loopback result; never inferred from a WASAPI submission. */
    val hardwareLoopbackVerified: Boolean = false,
) {
    fun reasons(): List<String> = buildList {
        if (outputMode == "unknown") add("尚未播放，无法判断实际输出链路")
        else if (outputMode != "exclusive") add("共享模式经过 Windows 混音器")
        if (requestedSampleRate != "auto") add("固定采样率触发重采样")
        if (requestedFormat != "auto") add("固定采样格式可能触发转换")
        if (pcmBytesMatchReference == false) add("PCM 输出与源参考不一致")
        if (unityGainAndNoDsp == false) add("音量/DSP/ReplayGain 改变了样本")
        if (outputRate != null && sourceRate != null && outputRate != sourceRate) add("采样率改变")
        if (outputChannels != null && sourceChannels != null && outputChannels != sourceChannels) add("声道数改变")
        if (outputValidBits != null && sourceValidBits != null && outputValidBits != sourceValidBits) add("有效位深改变")
        if (outputIsFloat == true) add("输出为浮点格式")
    }

    fun status(): BitPerfectStatus {
        if (hardwareLoopbackVerified) return BitPerfectStatus.HARDWARE_VERIFIED
        if (outputMode == "unknown") return BitPerfectStatus.UNVERIFIED
        if (outputMode != "exclusive" || requestedSampleRate != "auto" || requestedFormat != "auto") {
            return BitPerfectStatus.CONVERTED
        }
        if (reasons().isNotEmpty()) return BitPerfectStatus.CONVERTED
        if (pcmBytesMatchReference == true && unityGainAndNoDsp == true) {
            return BitPerfectStatus.SOFTWARE_VERIFIED
        }
        return BitPerfectStatus.UNVERIFIED
    }
}

/** UI text for the four states; keep the words distinct from "支持/不可用". */
internal fun BitPerfectStatus.label(): String = when (this) {
    BitPerfectStatus.UNVERIFIED -> tr("未验证", "Unverified")
    BitPerfectStatus.SOFTWARE_VERIFIED -> tr("软件验证通过", "Software verified")
    BitPerfectStatus.CONVERTED -> tr("当前输出存在数据转换", "Conversion in current output")
    BitPerfectStatus.HARDWARE_VERIFIED -> tr("真实硬件验证通过", "Hardware verified")
}

/** Build evidence for the current libmpv configuration before any playback probe. */
internal fun libmpvBitPerfectEvidence(config: MpvConfig): BitPerfectEvidence =
    BitPerfectEvidence(
        outputMode = config.outputMode,
        requestedSampleRate = config.sampleRate,
        requestedFormat = config.audioFormat,
        unityGainAndNoDsp = null,
        pcmBytesMatchReference = null,
    )
