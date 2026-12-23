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

    @Test fun defaultsAreThreeEnabledBuiltInsInPriorityOrder() {
        val sources = Session().effectiveLyricSources()
        assertEquals(listOf("网易云音乐", "LRCLIB", "LrcAPI"), sources.map { it.name })
        assertEquals(listOf("https://music.163.com", "https://lrclib.net", "https://api.lrc.cx"), sources.map { it.url })
        assertTrue(sources.all { it.enabled && it.builtIn })
    }

    @Test fun onlyEnabledSourcesAreRequestedAndOrderCanChange() {
        val sources = defaultLyricSources
        assertEquals(3, sources.enabledLyricSources().size)
        val reordered = sources.moveLyricSource("builtin-lrcapi", -2)
        assertEquals("LrcAPI", reordered.first().name)
        val disabled = sources.map { if (it.id == "builtin-netease") it.copy(enabled = false) else it }
        assertEquals(listOf("LRCLIB", "LrcAPI"), disabled.enabledLyricSources().map { it.name })
        runBlocking {
            assertTrue(onlineLyrics(Track("x", "title", "artist"), 120_000, sources.map { it.copy(enabled = false) }).isEmpty())
        }
    }

    @Test fun neteaseAndLrcApiParsersUseRealResponseShapes() {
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
        val custom = LyricSource("custom-1", "自建", "http://192.168.1.2:28883", LyricSourceType.LRCLIB, false, false)
        val file = SessionFile(temp.root.resolve("session.json").toPath())
        file.write(
            Session(lyricSources = listOf(
                custom,
                defaultLyricSources[1].copy(enabled = false),
                defaultLyricSources[0],
                defaultLyricSources[2],
            )),
        )
        val loaded = file.read()
        assertEquals(listOf("自建", "LRCLIB", "网易云音乐", "LrcAPI"), loaded.lyricSources.map { it.name })
        assertEquals(false, loaded.lyricSources[0].enabled)
        assertEquals(false, loaded.lyricSources[1].enabled)
        assertEquals("http://192.168.1.2:28883", loaded.lyricSources[0].url)
    }

    @Test fun urlNormalisationAcceptsLanHttpAndRejectsQueries() {
        assertEquals("http://192.168.1.2:28883", normalizeLyricSourceUrl("http://192.168.1.2:28883/"))
        assertEquals("https://lyrics.example.com/base", normalizeLyricSourceUrl("https://lyrics.example.com/base/"))
        assertTrue(runCatching { normalizeLyricSourceUrl("https://example.com?token=x") }.isFailure)
        assertTrue(runCatching { normalizeLyricSourceUrl("file:///tmp/lyrics") }.isFailure)
    }
}
