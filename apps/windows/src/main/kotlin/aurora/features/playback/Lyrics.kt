package aurora.features.playback

import java.nio.charset.Charset
import kotlin.math.pow
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*

data class Word(val at: Long, val text: String)
data class Cue(val at: Long, val text: String, val words: List<Word> = emptyList())
private const val timestamp = """(\d{1,3})[:：]([0-5]\d)(?:[.:,：](\d{1,6}))?"""
private val stamps = Regex("""[\[［]\s*$timestamp\s*[\]］]""")
private val syllables = Regex("""<$timestamp>""")
private val directiveTag = Regex("""\[![^\]]*]""")
private val timedLine = Regex("""^\[(\d+),(\d+)](.*)$""")
private val yrcWord = Regex("""\((\d+),(\d+)(?:,\d+)?\)([^(]*)""")
private val qrcWord = Regex("""([^(\r\n]+)\((\d+),(\d+)\)""")
private val offsetTag = Regex("""\[offset:\s*([+-]?\d+)\s*]""", RegexOption.IGNORE_CASE)
private val metadataHeaderLine = Regex("""^\s*\[(?:ti|ar|al|au|by|re|ve|length|offset|id|tool|sign|total|hash):[^]]*]\s*$""", RegexOption.IGNORE_CASE)
private val srtVttArrow = Regex("""^\s*(?:(\d{1,2}):)?(\d{1,2}):([0-5]\d)[.,](\d{1,3})\s*-->\s*(?:(\d{1,2}):)?(\d{1,2}):([0-5]\d)[.,](\d{1,3})(?:\s+.*)?$""")
private val htmlOrVttTag = Regex("""</?[a-zA-Z][^>]*>""")
private fun MatchResult.ms() = groupValues[1].toLong() * 60000 + groupValues[2].toLong() * 1000 +
    groupValues[3].take(3).padEnd(3, '0').toLong()

private val gb2312: Charset = runCatching { Charset.forName("GB2312") }.getOrDefault(Charsets.UTF_8)
private val gb18030: Charset = runCatching { Charset.forName("GB18030") }.getOrDefault(Charsets.UTF_8)
private val cp1252: Charset = runCatching { Charset.forName("windows-1252") }.getOrDefault(Charsets.ISO_8859_1)

/** Share of CJK characters that belong to the common (GB2312) set; mojibake scores far lower. */
private fun commonShare(text: String): Float {
    var seen = 0
    var common = 0
    for (ch in text) {
        if (ch.code in 0x4E00..0x9FFF) {
            seen++
            if (runCatching { gb2312.newEncoder().canEncode(ch) }.getOrDefault(false)) common++
            if (seen >= 160) break
        }
    }
    return if (seen == 0) 0f else common.toFloat() / seen
}

private fun suspicious(text: String): Int {
    var n = 0
    for (ch in text) {
        if (ch == '\uFFFD' || ch.code in 0x80..0x9F) n += 3
        else if (ch.code in 0xC0..0xFF) n += 1
    }
    return n
}

/**
 * Repairs text that went through a legacy encoding chain, which is what Chinese lyrics
 * usually suffer from: UTF-8 read as GBK ("鏄熸湀绁炶瘽"), GBK read as Latin-1, or UTF-8
 * stored as Latin-1 ("æ˜Ÿæœˆ"). Each candidate is scored by how many of its characters
 * are common Chinese; the original wins on ties so healthy text is never touched.
 */
internal fun repairMojibake(raw: String): String {
    if (raw.isEmpty() || raw.all { it.code < 0x80 }) return raw
    val candidates = ArrayList<String>(5)
    candidates += raw
    fun attempt(encode: Charset, decode: Charset) {
        runCatching {
            val bytes = raw.toByteArray(encode)
            if (encode == Charsets.ISO_8859_1 && bytes.any { it == '?'.code.toByte() }) return
            decode.newDecoder().decode(java.nio.ByteBuffer.wrap(bytes)).toString()
        }.getOrNull()?.takeIf { it != raw }?.let { candidates += it }
    }
    attempt(Charsets.ISO_8859_1, Charsets.UTF_8)
    attempt(Charsets.ISO_8859_1, gb18030)
    attempt(cp1252, Charsets.UTF_8)
    attempt(cp1252, gb18030)
    attempt(gb18030, Charsets.UTF_8)
    attempt(gb2312, Charsets.UTF_8)
    var best = raw
    var bestScore = commonShare(raw) * 10f - suspicious(raw) * .05f
    for (candidate in candidates.drop(1)) {
        val score = commonShare(candidate) * 10f - suspicious(candidate) * .05f
        if (score > bestScore + .5f) {
            best = candidate
            bestScore = score
        }
    }
    return best
}

/** True when a line is mostly replacement characters, i.e. the source data was already lossy. */
internal fun looksGarbled(text: String): Boolean {
    val dense = text.filterNot { it.isWhitespace() }
    if (dense.length < 4) return false
    val bad = dense.count { it == '\uFFFD' || it == '?' || it.code in 0x80..0x9F }
    return bad * 10 >= dense.length * 3
}
private fun parseSubtitleCues(normalized: String): List<Cue> {
    val lines = normalized.split('\n')
    val out = mutableListOf<Cue>()
    var i = 0
    while (i < lines.size) {
        val line = lines[i].trim()
        val match = srtVttArrow.matchEntire(line)
        if (match == null) {
            i++
            continue
        }
        val hours = match.groupValues[1].toLongOrNull() ?: 0L
        val mins = match.groupValues[2].toLongOrNull() ?: 0L
        val secs = match.groupValues[3].toLongOrNull() ?: 0L
        val millis = match.groupValues[4].padEnd(3, '0').take(3).toLongOrNull() ?: 0L
        val startMs = (hours * 3600L + mins * 60L + secs) * 1000L + millis
        i++
        val textLines = mutableListOf<String>()
        while (i < lines.size && lines[i].isNotBlank()) {
            val cleaned = htmlOrVttTag.replace(syllables.replace(lines[i], ""), "").trim()
            if (cleaned.isNotEmpty()) textLines += cleaned
            i++
        }
        if (textLines.isNotEmpty()) {
            out += Cue(startMs.coerceAtLeast(0L), textLines.joinToString("\n"))
        }
    }
    return out.sortedBy { it.at }.groupBy { it.at }.values.map { group ->
        if (group.size == 1) group.first()
        else Cue(group.first().at, group.map { it.text }.filter { it.isNotBlank() }.distinct().joinToString("\n"))
    }
}

fun parseLrc(raw: String): List<Cue> {
    if (raw.isBlank()) return emptyList()
    val source = repairMojibake(raw)
        .removePrefix("\uFEFF")
        .replace("\r\n", "\n")
        .replace('\r', '\n')

    // SRT / WebVTT subtitle lyrics (e.g. "00:01:23,450 --> 00:01:26,000").
    if (source.contains("-->")) {
        val subtitleCues = parseSubtitleCues(source)
        if (subtitleCues.isNotEmpty()) return subtitleCues
    }

    val offset = offsetTag.find(source)?.groupValues?.get(1)?.toIntOrNull()?.toLong() ?: 0L
    val cues = source.lineSequence().flatMap { line ->
        val trimmed = line.trim()
        if (trimmed.isEmpty() || metadataHeaderLine.matches(trimmed)) {
            return@flatMap emptySequence()
        }
        val timed = timedLine.matchEntire(trimmed)
        if (timed != null) {
            val start = (timed.groupValues[1].toLongOrNull() ?: 0L) + offset
            val body = timed.groupValues[3]
            val yrcMatches = yrcWord.findAll(body).toList()
            val qrcMatches = if (yrcMatches.isEmpty()) qrcWord.findAll(body).toList() else emptyList()
            val words = when {
                yrcMatches.isNotEmpty() -> yrcMatches.mapNotNull { m ->
                    val wAt = (m.groupValues[1].toLongOrNull() ?: start) + offset
                    val wText = m.groupValues[3]
                    if (wText.isEmpty()) null else Word(wAt.coerceAtLeast(0), wText)
                }
                qrcMatches.isNotEmpty() -> qrcMatches.mapNotNull { m ->
                    val wAt = (m.groupValues[2].toLongOrNull() ?: start) + offset
                    val wText = m.groupValues[1]
                    if (wText.isEmpty()) null else Word(wAt.coerceAtLeast(0), wText)
                }
                else -> emptyList()
            }
            val plainText = if (words.isNotEmpty()) words.joinToString("") { it.text }.trim() else syllables.replace(body, "").trim()
            if (plainText.isEmpty()) emptySequence()
            else sequenceOf(Cue(start.coerceAtLeast(0), plainText, words))
        } else {
            val times = stamps.findAll(line).toList()
            if (times.isEmpty()) return@flatMap emptySequence()
            val body = line.substring(times.last().range.last + 1).trim()
            val marks = syllables.findAll(body).toList()
            val plain = syllables.replace(body, "").trim()
            times.asSequence().map { time ->
                val start = time.ms() + offset
                val words = if (marks.isEmpty()) emptyList() else buildList {
                    if (marks.first().range.first > 0) {
                        val lead = body.take(marks.first().range.first)
                        if (lead.isNotEmpty()) add(Word(start.coerceAtLeast(0), lead))
                    }
                    marks.forEachIndexed { idx, m ->
                        val segment = body.substring(
                            m.range.last + 1,
                            marks.getOrNull(idx + 1)?.range?.first ?: body.length,
                        )
                        if (segment.isNotEmpty() || idx == marks.lastIndex) {
                            val wAt = (start + m.ms() - times.first().ms()).coerceAtLeast(0)
                            add(Word(wAt, segment))
                        }
                    }
                }
                Cue(start.coerceAtLeast(0), plain, words)
            }
        }
    }.sortedBy { it.at }.toList()

    if (cues.isEmpty()) {
        // Plain-text lyrics fallback (.txt or untimed LRC): split into scrollable lines,
        // filtering out metadata headers and stripping any stray inline timestamp tags.
        val plainLines = source.lineSequence()
            .map { directiveTag.replace(it, "").trim() }
            .filter { it.isNotEmpty() && !metadataHeaderLine.matches(it) && !it.equals("WEBVTT", ignoreCase = true) }
            .map { htmlOrVttTag.replace(syllables.replace(it, ""), "").trim() }
            .filter { it.isNotEmpty() }
            .map { Cue(-1, it) }
            .toList()
        if (plainLines.isNotEmpty()) {
            DiagLogger.warn("Lyrics.parseLrc", "Untimed plain-text lyrics fallback (lines=${plainLines.size}, sample='${plainLines.first().text.take(30)}')")
        }
        return plainLines
    }

    return cues.groupBy { it.at }.values.map { lines ->
        if (lines.size == 1) {
            lines.first()
        } else {
            val nonBlank = lines.filter { it.text.isNotBlank() }
            if (nonBlank.isEmpty()) lines.first()
            else if (nonBlank.size == 1) nonBlank.first()
            else {
                val primaryWords = nonBlank.first().words
                Cue(nonBlank.first().at, nonBlank.joinToString("\n") { it.text }, primaryWords)
            }
        }
    }
}

data class LyricFrame(val text: String, val progress: Float)
internal fun cueIndex(cues: List<Cue>, position: Long): Int {
    val match = cues.binarySearchBy(position) { it.at }
    return if (match >= 0) match else -match - 2
}

fun lyricFrame(cues: List<Cue>, position: Long, duration: Long): LyricFrame {
    val index = cueIndex(cues, position)
    val cue = cues.getOrNull(index) ?: return LyricFrame(cues.firstOrNull()?.text ?: tr("暂无歌词", "No lyrics"), 0f)
    if (cue.at < 0) return LyricFrame(cue.text, 0f)
    val end = cues.getOrNull(index + 1)?.at ?: duration.takeIf { it > cue.at } ?: (cue.at + 5000)
    fun part(from: Long, to: Long) = ((position - from).toFloat() / (to - from).coerceAtLeast(1)).coerceIn(0f, 1f)
    val progress = if (cue.words.isEmpty()) {
        val linear = part(cue.at, end)
        // A plain LRC gives line starts, not line ends. When the next timestamp is much
        // later than the text can plausibly be sung, the interval contains a breath or an
        // instrumental gap. Stretching the fill across that whole gap makes the highlight
        // trail the voice by a few characters, then catch up at the next line. Ease only
        // the visibly sparse lines; dense lines keep the linear duration and stay untouched.
        val spokenChars = cue.text.count { !it.isWhitespace() }
        val interval = (end - cue.at).coerceAtLeast(1)
        val natural = (spokenChars * 250L).coerceAtLeast(1500L)
        val gapRatio = natural.toFloat() / interval
        if (spokenChars >= 5 && gapRatio < 0.72f) linear.pow(0.5f) else linear
    } else {
        var done = 0f
        cue.words.forEachIndexed { i, word ->
            done += word.text.length * part(word.at, cue.words.getOrNull(i + 1)?.at ?: end)
        }
        done / cue.text.length.coerceAtLeast(1)
    }
    return LyricFrame(cue.text, progress.coerceIn(0f, 1f))
}
