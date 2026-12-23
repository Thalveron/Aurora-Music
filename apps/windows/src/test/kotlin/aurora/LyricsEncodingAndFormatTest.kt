package aurora

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.charset.Charset
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

class LyricsEncodingAndFormatTest {

    private fun withBom(bom: ByteArray, body: ByteArray): ByteArray = bom + body

    @Test
    fun decodesAllBomEncodingsWithoutMojibake() {
        val sample = "[00:12.34]成都的街头走一走"
        val utf8Bom = withBom(byteArrayOf(0xEF.toByte(), 0xBB.toByte(), 0xBF.toByte()), sample.toByteArray(Charsets.UTF_8))
        val utf16Le = withBom(byteArrayOf(0xFF.toByte(), 0xFE.toByte()), sample.toByteArray(Charsets.UTF_16LE))
        val utf16Be = withBom(byteArrayOf(0xFE.toByte(), 0xFF.toByte()), sample.toByteArray(Charsets.UTF_16BE))
        val utf32Le = withBom(byteArrayOf(0xFF.toByte(), 0xFE.toByte(), 0x00, 0x00), sample.toByteArray(Charset.forName("UTF-32LE")))
        val utf32Be = withBom(byteArrayOf(0x00, 0x00, 0xFE.toByte(), 0xFF.toByte()), sample.toByteArray(Charset.forName("UTF-32BE")))

        assertEquals(sample, decodeText(utf8Bom))
        assertEquals(sample, decodeText(utf16Le))
        assertEquals(sample, decodeText(utf16Be))
        assertEquals(sample, decodeText(utf32Le))
        assertEquals(sample, decodeText(utf32Be))
    }

    @Test
    fun decodesStrictUtf8AndEastAsianLegacyEncodings() {
        val utf8Sample = "[00:05.00]夜空中最亮的星"
        assertEquals(utf8Sample, decodeText(utf8Sample.toByteArray(Charsets.UTF_8)))

        val gbkSample = "[00:10.00]和我一起在成都的街头走一走，直到所有的灯都熄灭了也不停留"
        val gbkDecoded = decodeText(gbkSample.toByteArray(Charset.forName("GB18030")))
        assertEquals(gbkSample, gbkDecoded)
        assertFalse(gbkDecoded.contains('\uFFFD'))

        val big5Sample = "[00:15.00]讓風吹過這座熟悉的城市，記錄我們最珍貴的回憶與感動"
        val big5Decoded = decodeText(big5Sample.toByteArray(Charset.forName("Big5")))
        assertEquals(big5Sample, big5Decoded)
        assertFalse(big5Decoded.contains('\uFFFD'))

        val shiftJisSample = "[00:20.00]夢ならばどれほどよかったでしょう、未だにあなたのことを夢にみる"
        val shiftJisDecoded = decodeText(shiftJisSample.toByteArray(Charset.forName("Shift_JIS")))
        assertEquals(shiftJisSample, shiftJisDecoded)
        assertFalse(shiftJisDecoded.contains('\uFFFD'))

        val eucKrSample = "[00:25.00]밤편지처럼 이 밤 그날의 반딧불을 당신의 창 가까이 보낼게요"
        val eucKrDecoded = decodeText(eucKrSample.toByteArray(Charset.forName("EUC-KR")))
        assertEquals(eucKrSample, eucKrDecoded)
        assertFalse(eucKrDecoded.contains('\uFFFD'))
    }

    @Test
    fun parsesStandardEnhancedBilingualSrtVttAndPlainTextLyrics() {
        // 1. Standard LRC: [mm:ss], [mm:ss.xx], [mm:ss.xxx], multi-timestamps, [offset:], CRLF/CR, bilingual
        val lrc = "[ti:Test Song]\r\n[ar:Singer]\r[offset:200]\n" +
            "[00:10][01:00.50]副歌第一句\r\n" +
            "[00:20.125]Hello world\n" +
            "[00:20.125]你好世界\n"
        val lrcCues = parseLrc(lrc)
        assertEquals(3, lrcCues.size)
        assertEquals(10_200L, lrcCues[0].at)
        assertEquals("副歌第一句", lrcCues[0].text)
        assertEquals(20_325L, lrcCues[1].at)
        assertEquals("Hello world\n你好世界", lrcCues[1].text)
        assertEquals(60_700L, lrcCues[2].at)
        assertEquals("副歌第一句", lrcCues[2].text)

        // 2. Enhanced LRC <mm:ss.xx> word-level timestamps stripped from display text
        val enhanced = "[00:05.00]<00:05.00>和<00:05.50>我<00:06.00>走"
        val enhancedCues = parseLrc(enhanced)
        assertEquals(1, enhancedCues.size)
        assertEquals("和我走", enhancedCues[0].text)
        assertEquals(3, enhancedCues[0].words.size)
        assertFalse(enhancedCues[0].text.contains("<"))

        // 3. SRT subtitle format with sequence numbers and HTML tags
        val srt = "1\r\n00:01:23,450 --> 00:01:26,000\r\n<i>First line</i>\r\n译文第一行\r\n\r\n" +
            "2\r\n00:01:27,000 --> 00:01:30,000\r\n<b>Second line</b>\r\n"
        val srtCues = parseLrc(srt)
        assertEquals(2, srtCues.size)
        assertEquals(83_450L, srtCues[0].at)
        assertEquals("First line\n译文第一行", srtCues[0].text)
        assertEquals(87_000L, srtCues[1].at)
        assertEquals("Second line", srtCues[1].text)

        // 4. WebVTT format with WEBVTT header and <c> tags
        val vtt = "WEBVTT\n\n00:12.500 --> 00:15.000\n<c.color>VTT line one</c>\n"
        val vttCues = parseLrc(vtt)
        assertEquals(1, vttCues.size)
        assertEquals(12_500L, vttCues[0].at)
        assertEquals("VTT line one", vttCues[0].text)

        // 5. Plain text (.txt) splits into multiple scrollable untimed lines
        val plain = "[ti:Plain]\n第一行纯文本歌词\n\n第二行纯文本歌词\n"
        val plainCues = parseLrc(plain)
        assertEquals(2, plainCues.size)
        assertTrue(plainCues.all { it.at == -1L })
        assertEquals("第一行纯文本歌词", plainCues[0].text)
        assertEquals("第二行纯文本歌词", plainCues[1].text)
    }
}
