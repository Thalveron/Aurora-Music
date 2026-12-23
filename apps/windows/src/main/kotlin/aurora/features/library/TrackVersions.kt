package aurora.features.library

import java.io.File
import java.text.Normalizer
import java.util.Locale
import kotlin.math.abs
import aurora.core.audio.*
import aurora.core.i18n.*

/**
 * Pure application-layer multi-version track pairing, 6-tier universal quality classification
 * (path + extension + real audio specs), readable label generation, and optional duplicate
 * collapsing. Never touches or deletes any disk or server files.
 */
internal object TrackVersions {
    private const val MAX_DURATION_DIFF_MS = 3_000L
    private const val MASTER_MIN_SAMPLE_RATE_HZ = 176_400
    private const val HQ_MIN_BITRATE_KBPS = 256

    val VALID_PREFERENCES: Set<String> = setOf(
        "highest", "master", "spatial", "hires", "lossless", "lossy",
    )

    private val DSD_EXTENSIONS = setOf("dsf", "dff")
    private val DSD_FORMATS = setOf("DSD", "DSF", "DFF")

    private val LOSSLESS_FORMATS = setOf(
        "FLAC", "ALAC", "WAV", "AIFF", "AIF", "APE", "WV", "WAVPACK", "PCM", "DSD", "DSF", "DFF", "TAK", "TTA",
    )

    private val SPATIAL_FORMATS = setOf("EAC3", "EC3", "TRUEHD", "MLP")

    private val EXTENSION_TO_FORMAT = mapOf(
        "dsf" to "DSF",
        "dff" to "DFF",
        "flac" to "FLAC",
        "alac" to "ALAC",
        "wav" to "WAV",
        "aiff" to "AIFF",
        "aif" to "AIF",
        "ape" to "APE",
        "wv" to "WV",
        "tak" to "TAK",
        "tta" to "TTA",
        "mp3" to "MP3",
        "aac" to "AAC",
        "m4a" to "M4A",
        "ogg" to "OGG",
        "oga" to "OGG",
        "opus" to "OPUS",
        "wma" to "WMA",
        "eac3" to "EAC3",
        "ec3" to "EAC3",
        "ac3" to "AC3",
    )

    private val TRAILING_UNDERSCORE_TAG = Regex(
        """[\s\-_]*(?:_(?:EG|SQ|HQ|HR|HIRES|MASTER|MASTERTAPE|SPATIAL|ATMOS|SURROUND|DSD|LOSSLESS|FLAC|24BIT|16BIT))$""",
        RegexOption.IGNORE_CASE,
    )

    private val TRAILING_BRACKET_TAG = Regex(
        """\s*[\(\[]\s*(?:臻品全景声|全景声|杜比全景声|母带|臻品母带|无损|sq\s*无损|高解析度?|hi[\s\-]?res|master(?:[\s_\-]?tape|\s+edition)?|spatial(?:\s+audio)?|dolby\s+atmos|atmos|surround|dsd(?:\d+)?|lossless|sq|hq|eg|24\s*bit(?:\s*/\s*\d+(?:\.\d+)?\s*k?hz)?|16\s*bit(?:\s*/\s*\d+(?:\.\d+)?\s*k?hz)?)\s*[\)\]]\s*$""",
        RegexOption.IGNORE_CASE,
    )

    private val DSD_MARKER_REGEX = Regex(
        """(?:^|[/\\_\-\s\(\[\{])dsd(?:64|128|256|512)?(?:$|[/\\_\-\s\)\]\}])""",
        RegexOption.IGNORE_CASE,
    )

    private val MASTER_MARKER_REGEX = Regex(
        """(?:^|[/\\_\-\s\(\[\{])master(?:[\s_\-]?tape)?(?:$|[/\\_\-\s\)\]\}])""",
        RegexOption.IGNORE_CASE,
    )

    private val EG_TAG_REGEX = Regex(
        """_eg(?:$|[\s\(\[\-_.])""",
        RegexOption.IGNORE_CASE,
    )

    private val HR_TAG_REGEX = Regex(
        """_hr(?:$|[\s\(\[\-_.])""",
        RegexOption.IGNORE_CASE,
    )

    private val ARTIST_SEP_SPACE = Regex("""\s*([/,&])\s*""")

    private val MULTI_SPACE = Regex("""\s+""")

    enum class Tier(val id: String, val defaultRank: Int) {
        DSD("dsd", 6),
        MASTER("master", 5),
        SPATIAL("spatial", 4),
        HIRES("hires", 3),
        LOSSLESS("lossless", 2),
        HQ("hq", 1),
        STANDARD("standard", 0),
    }

    data class VersionEntry(
        val track: Track,
        val tier: Tier,
        val format: String,
        val specs: AudioSpecs,
        val fileBytes: Long,
        val filePath: String,
        val disambiguator: String,
        val specSignature: String,
    )

    private fun normalizeWidthAndPunctuation(raw: String): String {
        val trimmed = raw.trim()
        if (trimmed.isEmpty()) return ""
        val nfkc = Normalizer.normalize(trimmed, Normalizer.Form.NFKC)
        val sb = StringBuilder(nfkc.length)
        for (ch in nfkc) {
            sb.append(
                when (ch) {
                    '\u2018', '\u2019', '\u02BC', '\uFF07' -> '\''
                    '\u201C', '\u201D', '\u300C', '\u300D', '\u300E', '\u300F' -> '"'
                    '\u2013', '\u2014', '\u2015', '\u2212' -> '-'
                    '\u3001', '\uFF0C' -> ','
                    '\u3002' -> '.'
                    '\u3010' -> '['
                    '\u3011' -> ']'
                    '\u300A' -> '<'
                    '\u300B' -> '>'
                    '\u00B7', '\u30FB', '\u2022' -> ' '
                    else -> ch
                },
            )
        }
        return sb.toString()
    }

    fun normalizeTitle(raw: String): String {
        var s = normalizeWidthAndPunctuation(raw).trim()
        if (s.isEmpty()) return ""
        while (true) {
            val next = s
                .replace(TRAILING_BRACKET_TAG, "")
                .replace(TRAILING_UNDERSCORE_TAG, "")
                .trim()
            if (next.isEmpty() || next == s) break
            s = next
        }
        return s.replace(MULTI_SPACE, " ").lowercase(Locale.ROOT)
    }

    fun normalizeArtist(raw: String): String =
        normalizeWidthAndPunctuation(raw)
            .trim()
            .replace(ARTIST_SEP_SPACE, " $1 ")
            .replace(MULTI_SPACE, " ")
            .lowercase(Locale.ROOT)

    /** Stable persistent group key (normalized title + normalized artist, plus album if artist is blank). */
    fun groupKey(track: Track): String {
        val normTitle = normalizeTitle(track.title)
        if (normTitle.isEmpty()) return ""
        val normArtist = normalizeArtist(track.artist)
        if (normArtist.isNotEmpty()) return "$normTitle||$normArtist"
        val normAlbum = normalizeArtist(track.album)
        return if (normAlbum.isNotEmpty()) "$normTitle||||$normAlbum" else "$normTitle||"
    }

    /**
     * Two tracks pair into the same song group iff:
     * 1. Normalized titles match and are non-blank.
     * 2. Normalized artists match (and when both are blank, albums must also match and be non-blank).
     * 3. Duration difference is <= 3 seconds (if only one has duration > 0, reject to avoid false merges).
     */
    fun canPair(a: Track, b: Track): Boolean {
        val titleA = normalizeTitle(a.title)
        val titleB = normalizeTitle(b.title)
        if (titleA.isEmpty() || titleA != titleB) return false

        val artistA = normalizeArtist(a.artist)
        val artistB = normalizeArtist(b.artist)
        if (artistA != artistB) return false
        if (artistA.isEmpty()) {
            val albumA = normalizeArtist(a.album)
            val albumB = normalizeArtist(b.album)
            if (albumA.isEmpty() || albumA != albumB) return false
        }

        val durA = a.durationMs
        val durB = b.durationMs
        if (durA > 0L && durB > 0L) {
            if (abs(durA - durB) > MAX_DURATION_DIFF_MS) return false
        } else if ((durA > 0L) != (durB > 0L)) {
            return false
        }
        return true
    }

    private fun extractExtension(filePath: String, trackId: String): String {
        val fromPath = extractFileName(filePath).substringAfterLast('.', "").trim().lowercase(Locale.ROOT)
        if (fromPath.isNotEmpty() && fromPath.length <= 8) return fromPath
        val fromId = extractFileName(trackId).substringAfterLast('.', "").trim().lowercase(Locale.ROOT)
        if (fromId.isNotEmpty() && fromId.length <= 8) return fromId
        return ""
    }

    fun resolveEffectiveFormat(format: String, filePath: String, trackId: String = ""): String {
        val clean = format.trim().uppercase(Locale.ROOT)
        if (clean.isNotEmpty()) return clean
        val ext = extractExtension(filePath, trackId)
        return EXTENSION_TO_FORMAT[ext] ?: ""
    }

    fun detectTier(track: Track, filePath: String, specs: AudioSpecs, format: String): Tier {
        val pathNorm = normalizeWidthAndPunctuation(filePath).lowercase(Locale.ROOT)
        val titleNorm = normalizeWidthAndPunctuation(track.title).lowercase(Locale.ROOT)
        val fileNameLower = extractFileName(pathNorm)
        val folderPathLower = pathNorm.replace('\\', '/').substringBeforeLast('/', "")
        val pathAndFile = "$folderPathLower\n$fileNameLower"
        val combined = "$pathNorm\n$fileNameLower\n$titleNorm"
        val ext = extractExtension(filePath, track.id)
        val effectiveFormat = resolveEffectiveFormat(format, filePath, track.id)

        // Check real codec / lossless nature FIRST so lossy files (MP3/AAC/OGG/OPUS) in a folder or
        // title containing "Master" / "Spatial" / "Hi-Res" / "DSD" are NEVER misclassified as lossless/master.
        val isDsdCodec = ext in DSD_EXTENSIONS || effectiveFormat in DSD_FORMATS
        val isSpatialCodec = effectiveFormat in SPATIAL_FORMATS
        val isLossless = isDsdCodec || (effectiveFormat.isNotEmpty() && effectiveFormat in LOSSLESS_FORMATS)
        val isUnknownFormat = effectiveFormat.isEmpty()

        // 1. DSD: genuine .dsf/.dff extension or DSD format (or lossless/unknown with explicit DSD folder/tag)
        if (isDsdCodec || ((isLossless || isUnknownFormat) && DSD_MARKER_REGEX.containsMatchIn(pathAndFile))) {
            return Tier.DSD
        }

        // 2. Real multichannel / native spatial codecs (e.g. EAC3 5.1, TrueHD Atmos)
        if (isSpatialCodec || specs.channelCount > 2) {
            return Tier.SPATIAL
        }

        // 3. Genuine lossless formats (FLAC, ALAC, WAV, AIFF, APE, WV, etc.):
        //    evaluate real sample rate / bit depth FIRST, then folder/filename quality tags.
        if (isLossless) {
            // 3a. Master by real audio specs (>= 176.4 kHz, e.g. 24/192)
            if (specs.samplingRate >= MASTER_MIN_SAMPLE_RATE_HZ) {
                return Tier.MASTER
            }
            // 3b. Master by explicit folder/filename or trailing quality tag (never arbitrary song title words)
            if (containsMasterMarker(pathAndFile) ||
                TRAILING_UNDERSCORE_TAG.find(titleNorm)?.value?.contains("master", ignoreCase = true) == true ||
                TRAILING_BRACKET_TAG.find(titleNorm)?.value?.let { it.contains("master", ignoreCase = true) || it.contains("母带") } == true
            ) {
                return Tier.MASTER
            }
            // 3c. Spatial by explicit lossless folder/filename or trailing tag (_EG / Spatial / Atmos / 全景声)
            if (containsSpatialMarker(pathAndFile, fileNameLower, titleNorm)) {
                return Tier.SPATIAL
            }
            // 3d. Hi-Res by real audio specs (bitDepth >= 24 or samplingRate > 48 kHz)
            if (specs.bitDepth >= 24 || specs.samplingRate > 48_000) {
                return Tier.HIRES
            }
            // 3e. Hi-Res by explicit folder/filename or trailing tag (_HR / Hi-Res / 高解析)
            if (containsHiResMarker(pathAndFile) ||
                HR_TAG_REGEX.containsMatchIn(titleNorm) ||
                TRAILING_BRACKET_TAG.find(titleNorm)?.value?.let { it.contains("hi", ignoreCase = true) || it.contains("高解析") } == true
            ) {
                return Tier.HIRES
            }
            // 3f. SQ Lossless (e.g. 16/44.1, 16/48)
            return Tier.LOSSLESS
        }

        // 4. Unknown format with no codec hint: check high-spec hints cautiously before falling back to bitrate
        if (isUnknownFormat) {
            if (specs.samplingRate >= MASTER_MIN_SAMPLE_RATE_HZ) return Tier.MASTER
            if (specs.bitDepth >= 24 || specs.samplingRate > 48_000) return Tier.HIRES
            if (containsSpatialMarker(combined, fileNameLower, titleNorm)) return Tier.SPATIAL
        }

        // 5. HQ High Quality: lossy format with bitrate >= 256 kbps (e.g. MP3 320k, AAC 256k)
        if (specs.bitRate >= HQ_MIN_BITRATE_KBPS) {
            return Tier.HQ
        }

        // 6. Standard Quality: remaining lossy formats
        return Tier.STANDARD
    }

    private fun containsSpatialMarker(combined: String, fileNameLower: String, titleLower: String): Boolean {
        if (combined.contains("spatial") ||
            combined.contains("atmos") ||
            combined.contains("surround") ||
            combined.contains("全景声")
        ) {
            return true
        }
        val stem = fileNameLower.substringBeforeLast('.')
        return EG_TAG_REGEX.containsMatchIn(stem) || EG_TAG_REGEX.containsMatchIn(titleLower)
    }

    private fun containsMasterMarker(combined: String): Boolean {
        if (combined.contains("母带")) return true
        return MASTER_MARKER_REGEX.containsMatchIn(combined)
    }

    private fun containsHiResMarker(combined: String): Boolean =
        combined.contains("hi-res") ||
            combined.contains("hires") ||
            combined.contains("hi_res") ||
            combined.contains("高解析") ||
            HR_TAG_REGEX.containsMatchIn(combined)

    private fun extractFileName(path: String): String {
        val clean = path.trim()
        if (clean.isEmpty()) return ""
        val normalized = clean.replace('\\', '/')
        return normalized.substringAfterLast('/')
    }

    fun extractDisambiguator(track: Track, filePath: String): String {
        val clean = filePath.trim().replace('\\', '/')
        if (clean.isNotEmpty()) {
            val parts = clean.split('/').filter { it.isNotBlank() }
            if (parts.size >= 2) {
                val parent = parts[parts.size - 2]
                if (parent.isNotBlank() && parent.length <= 36) return parent
            }
            val fileName = parts.lastOrNull().orEmpty().substringBeforeLast('.')
            val suffixMatch = TRAILING_UNDERSCORE_TAG.find(fileName)?.value?.trim()
                ?: TRAILING_BRACKET_TAG.find(normalizeWidthAndPunctuation(fileName))?.value?.trim()
            if (!suffixMatch.isNullOrBlank()) return suffixMatch
            if (fileName.isNotBlank()) return fileName.take(36)
        }
        val titleSuffix = TRAILING_UNDERSCORE_TAG.find(track.title)?.value?.trim()
            ?: TRAILING_BRACKET_TAG.find(normalizeWidthAndPunctuation(track.title))?.value?.trim()
        if (!titleSuffix.isNullOrBlank()) return titleSuffix
        if (track.source.isNotBlank()) return track.source.take(28)
        return File(track.id).parentFile?.name.orEmpty().take(28)
    }

    fun buildEntry(
        track: Track,
        format: String,
        specs: AudioSpecs,
        fileBytes: Long,
        filePath: String,
    ): VersionEntry {
        val effectiveFmt = resolveEffectiveFormat(format, filePath, track.id)
        val tier = detectTier(track, filePath, specs, effectiveFmt)
        val sig = buildSpecSignature(tier, effectiveFmt, specs)
        val disambig = extractDisambiguator(track, filePath)
        return VersionEntry(
            track = track,
            tier = tier,
            format = effectiveFmt,
            specs = specs,
            fileBytes = fileBytes,
            filePath = filePath,
            disambiguator = disambig,
            specSignature = sig,
        )
    }

    fun buildSpecSignature(tier: Tier, format: String, specs: AudioSpecs): String {
        val parts = mutableListOf<String>()
        parts += tier.id
        val spec = buildCompactAudioSpec(tier, format, specs)
        if (spec.isNotEmpty()) parts += spec
        val chTag = formatMultichannelTag(specs.channelCount)
        if (chTag.isNotEmpty()) parts += chTag
        return parts.joinToString("|")
    }

    fun buildCompactAudioSpec(tier: Tier, format: String, specs: AudioSpecs): String {
        val fmt = format.trim().uppercase(Locale.ROOT)
        if (tier == Tier.HQ || tier == Tier.STANDARD) {
            return when {
                fmt.isNotEmpty() && specs.bitRate > 0 -> "$fmt ${specs.bitRate}k"
                fmt.isNotEmpty() && specs.samplingRate > 0 -> "$fmt ${formatSampleRateShort(specs.samplingRate)}kHz"
                fmt.isNotEmpty() -> fmt
                specs.bitRate > 0 -> "${specs.bitRate}k"
                else -> ""
            }
        }
        val rateShort = formatSampleRateShort(specs.samplingRate)
        return when {
            fmt.isNotEmpty() && specs.bitDepth > 0 && rateShort.isNotEmpty() -> "$fmt ${specs.bitDepth}/$rateShort"
            fmt.isNotEmpty() && specs.bitDepth > 0 -> "$fmt ${specs.bitDepth}bit"
            fmt.isNotEmpty() && rateShort.isNotEmpty() -> "$fmt ${formatSampleRateWithUnit(specs.samplingRate)}"
            fmt.isNotEmpty() && specs.bitRate > 0 -> "$fmt ${specs.bitRate}k"
            fmt.isNotEmpty() -> fmt
            specs.bitDepth > 0 && rateShort.isNotEmpty() -> "${specs.bitDepth}/$rateShort"
            specs.bitRate > 0 -> "${specs.bitRate}k"
            else -> ""
        }
    }

    private fun formatSampleRateShort(samplingRateHz: Int): String {
        if (samplingRateHz <= 0) return ""
        if (samplingRateHz >= 1_000_000) {
            val mhz = samplingRateHz / 1_000_000.0
            return (if (mhz % 1.0 == 0.0) mhz.toInt().toString() else String.format(Locale.US, "%.1f", mhz)) + "M"
        }
        val khz = samplingRateHz / 1000.0
        return if (khz % 1.0 == 0.0) khz.toInt().toString() else String.format(Locale.US, "%.1f", khz)
    }

    private fun formatSampleRateWithUnit(samplingRateHz: Int): String {
        if (samplingRateHz <= 0) return ""
        if (samplingRateHz >= 1_000_000) {
            val mhz = samplingRateHz / 1_000_000.0
            return (if (mhz % 1.0 == 0.0) mhz.toInt().toString() else String.format(Locale.US, "%.1f", mhz)) + " MHz"
        }
        val khz = samplingRateHz / 1000.0
        return (if (khz % 1.0 == 0.0) khz.toInt().toString() else String.format(Locale.US, "%.1f", khz)) + " kHz"
    }

    private fun formatMultichannelTag(channelCount: Int): String = when {
        channelCount <= 2 -> ""
        channelCount == 6 -> "5.1"
        channelCount == 8 -> "7.1"
        else -> "${channelCount}ch"
    }

    fun tierDisplayName(tier: Tier, chinese: Boolean = true): String = when (tier) {
        Tier.DSD -> "DSD"
        Tier.MASTER -> if (chinese) "臻品母带" else "Master"
        Tier.SPATIAL -> if (chinese) "臻品全景声" else "Spatial Audio"
        Tier.HIRES -> "Hi-Res"
        Tier.LOSSLESS -> if (chinese) "SQ无损" else "SQ Lossless"
        Tier.HQ -> if (chinese) "HQ高品质" else "HQ"
        Tier.STANDARD -> if (chinese) "标准音质" else "Standard"
    }

    fun formatReadableLabel(entry: VersionEntry, includeDisambiguator: Boolean, chinese: Boolean = true): String {
        val parts = mutableListOf<String>()
        parts += tierDisplayName(entry.tier, chinese)
        val spec = buildCompactAudioSpec(entry.tier, entry.format, entry.specs)
        if (spec.isNotEmpty()) parts += spec
        val chTag = formatMultichannelTag(entry.specs.channelCount)
        if (chTag.isNotEmpty()) parts += chTag
        if (includeDisambiguator && entry.disambiguator.isNotEmpty()) {
            parts += entry.disambiguator
        }
        return parts.joinToString(" · ")
    }

    fun preferenceComparator(preference: String): Comparator<VersionEntry> {
        val pref = preference.trim().lowercase(Locale.ROOT)
        fun tierWeight(tier: Tier): Int = when (pref) {
            "master" -> when (tier) {
                Tier.MASTER -> 7
                Tier.DSD -> 6
                Tier.SPATIAL -> 5
                Tier.HIRES -> 4
                Tier.LOSSLESS -> 3
                Tier.HQ -> 2
                Tier.STANDARD -> 1
            }
            "spatial" -> when (tier) {
                Tier.SPATIAL -> 7
                Tier.MASTER -> 6
                Tier.DSD -> 5
                Tier.HIRES -> 4
                Tier.LOSSLESS -> 3
                Tier.HQ -> 2
                Tier.STANDARD -> 1
            }
            "hires" -> when (tier) {
                Tier.HIRES -> 7
                Tier.LOSSLESS -> 6
                Tier.SPATIAL -> 5
                Tier.MASTER -> 4
                Tier.DSD -> 3
                Tier.HQ -> 2
                Tier.STANDARD -> 1
            }
            "lossless" -> when (tier) {
                Tier.LOSSLESS -> 7
                Tier.HIRES -> 6
                Tier.SPATIAL -> 5
                Tier.MASTER -> 4
                Tier.DSD -> 3
                Tier.HQ -> 2
                Tier.STANDARD -> 1
            }
            "lossy" -> when (tier) {
                Tier.STANDARD -> 7
                Tier.HQ -> 6
                Tier.LOSSLESS -> 5
                Tier.HIRES -> 4
                Tier.SPATIAL -> 3
                Tier.MASTER -> 2
                Tier.DSD -> 1
            }
            else -> when (tier) { // "highest"
                Tier.DSD -> 7
                Tier.MASTER -> 6
                Tier.HIRES -> 5
                Tier.SPATIAL -> 4
                Tier.LOSSLESS -> 3
                Tier.HQ -> 2
                Tier.STANDARD -> 1
            }
        }
        return Comparator { a, b ->
            val tw = tierWeight(b.tier).compareTo(tierWeight(a.tier))
            if (tw != 0) return@Comparator tw
            val bd = b.specs.bitDepth.compareTo(a.specs.bitDepth)
            if (bd != 0) return@Comparator bd
            val sr = b.specs.samplingRate.compareTo(a.specs.samplingRate)
            if (sr != 0) return@Comparator sr
            val br = b.specs.bitRate.compareTo(a.specs.bitRate)
            if (br != 0) return@Comparator br
            b.fileBytes.compareTo(a.fileBytes)
        }
    }

    fun findVersions(
        target: Track,
        pool: Collection<Track>,
        preference: String,
        formatProvider: (Track) -> String,
        specsProvider: (Track) -> AudioSpecs,
        bytesProvider: (Track) -> Long,
        pathProvider: (Track) -> String,
    ): List<VersionEntry> {
        val seenKeys = LinkedHashSet<String>()
        val matched = mutableListOf<Track>()
        seenKeys += target.key
        matched += target
        for (candidate in pool) {
            if (candidate.key in seenKeys) continue
            if (canPair(target, candidate)) {
                seenKeys += candidate.key
                matched += candidate
            }
        }
        val entries = matched.map { t ->
            buildEntry(
                track = t,
                format = formatProvider(t),
                specs = specsProvider(t),
                fileBytes = bytesProvider(t),
                filePath = pathProvider(t),
            )
        }
        return entries.sortedWith(preferenceComparator(preference))
    }

    fun collapseTracks(
        tracks: List<Track>,
        preference: String,
        formatProvider: (Track) -> String,
        specsProvider: (Track) -> AudioSpecs,
        bytesProvider: (Track) -> Long,
        pathProvider: (Track) -> String,
        manualVersions: Map<String, String> = emptyMap(),
    ): List<Track> {
        if (tracks.size <= 1) return tracks
        val comparator = preferenceComparator(preference)
        val buckets = LinkedHashMap<String, MutableList<MutableList<Track>>>()
        val orderedGroups = mutableListOf<MutableList<Track>>()

        for (t in tracks) {
            val key = groupKey(t)
            if (key.isEmpty()) {
                orderedGroups += mutableListOf(t)
                continue
            }
            val candidateGroups = buckets.getOrPut(key) { mutableListOf() }
            val existing = candidateGroups.firstOrNull { group -> canPair(group.first(), t) }
            if (existing != null) {
                existing += t
            } else {
                val created = mutableListOf(t)
                candidateGroups += created
                orderedGroups += created
            }
        }

        return orderedGroups.map { group ->
            if (group.size == 1) {
                group.first()
            } else {
                val gKey = groupKey(group.first())
                val manualKey = if (gKey.isNotEmpty()) manualVersions[gKey] else null
                val manualHit = if (!manualKey.isNullOrBlank()) {
                    group.firstOrNull { it.key == manualKey }
                } else null
                manualHit ?: group.map { t ->
                    buildEntry(t, formatProvider(t), specsProvider(t), bytesProvider(t), pathProvider(t))
                }.sortedWith(comparator).first().track
            }
        }
    }
}
