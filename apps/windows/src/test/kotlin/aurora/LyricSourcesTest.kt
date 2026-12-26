package aurora

import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

class LyricSourcesTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun defaultsContainZeroBuiltInThirdPartySources() {
        assertTrue(defaultLyricSources.isEmpty(), "defaultLyricSources must be empty (zero built-in third-party URLs)")
        assertTrue(Session().effectiveLyricSources().isEmpty(), "Fresh Session must have 0 lyric sources")
    }

    @Test fun onlyEnabledSourcesAreRequestedAndOrderCanChange() {
        val sources = listOf(
            LyricSource("src-1", "Source A", "https://a.example.com", LyricSourceType.LRCLIB, true, false),
            LyricSource("src-2", "Source B", "https://b.example.com", LyricSourceType.GENERIC_JSON, true, false),
            LyricSource("src-3", "Source C", "https://c.example.com/lrc?t={title}", LyricSourceType.PLAIN_LRC, true, false),
        )
        assertEquals(3, sources.enabledLyricSources().size)
        val reordered = sources.moveLyricSource("src-3", -2)
        assertEquals("Source C", reordered.first().name)
        val disabled = sources.map { if (it.id == "src-1") it.copy(enabled = false) else it }
        assertEquals(listOf("Source B", "Source C"), disabled.enabledLyricSources().map { it.name })
        runBlocking {
            assertTrue(onlineLyrics(Track("x", "title", "artist"), 120_000, sources.map { it.copy(enabled = false) }).isEmpty())
        }
    }

    @Test fun genericJsonAndPlainLrcParsersUseRealResponseShapes() {
        val search = """
            {"result":{"songs":[{"id":347230,"name":"海阔天空","duration":326000,
            "artists":[{"name":"Beyond"}]}]}}
        """.trimIndent()
        val songs = parseNeteaseSearch(search)
        assertEquals(1, songs.size)
        assertEquals(347230L, songs.first().id)
        assertEquals("海阔天空", songs.first().name)
        assertEquals(326.0, songs.first().seconds, .01)

        val lyric = parseNeteaseLyric("""{"lrc":{"lyric":"[00:01.00]第一句\n[00:03.00]第二句"}}""")
        assertEquals(listOf("第一句", "第二句"), parseLrc(lyric!!).map { it.text })
        assertEquals(listOf("第一句", "第二句"), parseLrcApiBody("[00:01.00]第一句\n[00:03.00]第二句").map { it.text })
    }

    @Test fun customSourcesPersistIncludingOrderAndEnabledState() {
        val customA = LyricSource("custom-1", "自建 LAN", "http://192.168.1.2:28883", LyricSourceType.LRCLIB, false, false)
        val customB = LyricSource("custom-2", "公网 JSON", "https://lyrics.example.com/api", LyricSourceType.GENERIC_JSON, true, false, apiKeyHeader = "X-API-Key", hasApiKey = true)
        val file = SessionFile(temp.root.resolve("session.json").toPath())
        file.write(Session(lyricSources = listOf(customA, customB)))
        val loaded = file.read()
        assertEquals(listOf("自建 LAN", "公网 JSON"), loaded.lyricSources.map { it.name })
        assertEquals(false, loaded.lyricSources[0].enabled)
        assertEquals(true, loaded.lyricSources[1].enabled)
        assertEquals("http://192.168.1.2:28883", loaded.lyricSources[0].url)
        assertEquals("X-API-Key", loaded.lyricSources[1].apiKeyHeader)
    }

    @Test fun urlNormalisationAcceptsLanHttpTemplatesAndRejectsUnsafeUrls() {
        assertEquals("http://192.168.1.2:28883", normalizeLyricSourceUrl("http://192.168.1.2:28883/"))
        assertEquals("https://lyrics.example.com/base", normalizeLyricSourceUrl("https://lyrics.example.com/base/"))
        assertEquals(
            "https://lyrics.example.com/lrc?t={title}&a={artist}",
            normalizeLyricSourceUrl("https://lyrics.example.com/lrc?t={title}&a={artist}"),
        )
        assertTrue(runCatching { normalizeLyricSourceUrl("https://example.com?token=x") }.isFailure)
        assertTrue(runCatching { normalizeLyricSourceUrl("file:///tmp/lyrics") }.isFailure)
        assertTrue(runCatching { normalizeLyricSourceUrl("http://lyrics.example.com") }.isFailure)
    }
}
