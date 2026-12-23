package aurora

import com.sun.net.httpserver.HttpServer
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.rules.TemporaryFolder
import java.io.ByteArrayInputStream
import java.net.InetSocketAddress
import java.net.URLDecoder
import java.security.MessageDigest
import java.util.HexFormat
import javax.sound.sampled.*
import kotlin.test.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

class DesktopTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun jellyfinParsesDoubleEscapedChineseMetadata() {
        val api = Jellyfin("http://127.0.0.1:8096", "fixture-key")
        val songs = api.songsFrom(
            """{"Items":[{"Id":"1","Name":"\\u539F\\u672C\\u4EE5\\u4E3A","AlbumArtist":"\\u590F\\u5A49\\u5B89","Album":"\\u539F\\u672C\\u4EE5\\u4E3A"}]}""",
        )
        assertTrue(songs.isNotEmpty())
        assertEquals("原本以为", songs.first().track.title)
        assertEquals("夏婉安", songs.first().track.artist)
    }

    @Test fun literalUnicodeMetadataIsDecodedAtBoundary() {
        assertEquals("原本以为", decodeLiteralUnicodeEscapes("\\u539F\\u672C\\u4EE5\\u4E3A"))
        assertEquals("原样保留", decodeLiteralUnicodeEscapes("原样保留"))
    }

    @Test fun perSongMapRoundTrips() {
        val file = SessionFile(temp.root.resolve("lyrics.json").toPath())
        file.write(Session(songOnlineLyrics = mapOf("1:song-1" to true)))
        assertEquals(mapOf("1:song-1" to true), file.read().songOnlineLyrics)
    }

    @Test fun playerLyricsMigrateAndRemainIndependentFromDesktop() {
        val file = SessionFile(temp.root.resolve("lyrics-migrate.json").toPath())
        file.write(Session(queue = listOf(Track("song-1", "歌曲", "歌手")), index = 0, sung = 0x112233, unsung = 0x445566))
        val migrated = file.read()
        assertEquals(0x112233, migrated.playerLyricSungColor())
        assertEquals(0x445566, migrated.playerLyricUnsungColor())
        assertEquals(18, migrated.playerLyricSize())
        assertEquals(12, migrated.playerLyricGap())

        file.write(migrated.copy(playerLyricSung = 0xAA0000, playerLyricUnsung = 0x00BB00,
            playerLyricFontSize = 27, playerLyricSpacing = 7))
        val saved = file.read()
        assertEquals(0xAA0000, saved.playerLyricSungColor())
        assertEquals(0x00BB00, saved.playerLyricUnsungColor())
        assertEquals(27, saved.playerLyricSize())
        assertEquals(7, saved.playerLyricGap())
        assertEquals(0x112233, saved.sung)
        assertEquals(0x445566, saved.unsung)
    }

    @Test fun karaokeFollowsClockInEitherDirection() {
        val lines = parseLrc("[offset:-100]\n[00:01.1][00:05.1]<00:01.1>你<00:02.1>好<00:04.1>\n[00:09.1]尾")
        assertEquals(listOf(1000L,5000L,9000L),lines.map { it.at })
        fun at(ms: Long) = lyricFrame(lines,ms,11000)
        assertEquals(LyricFrame("你好",0f),at(500))
        assertEquals(LyricFrame("你好",0.75f),at(3000))
        assertEquals(at(3000),at(7000))
        assertEquals(LyricFrame("尾",0.5f),at(10000))
        assertEquals(LyricFrame("你好",0.25f),at(1500))
        assertEquals(LyricFrame("无时间戳",0f),lyricFrame(parseLrc("无时间戳"),8000,10000))
    }

    @Test fun sparseLrcLineLightsFasterButStillSyncsAtNextLine() {        val lines = parseLrc("[00:00.00]一二三四五六七八九十\n[00:10.00]下一句")
        assertEquals("一二三四五六七八九十", lyricFrame(lines, 0, 20_000).text)
        assertTrue(lyricFrame(lines, 5_000, 20_000).progress > 0.65f,
            "a line with a long trailing gap should not lag halfway through")
        assertTrue(lyricFrame(lines, 9_900, 20_000).progress > 0.99f)
        // At the next timestamp the next line takes over; it must never be accelerated
        // into the previous line's text.
        assertEquals("下一句", lyricFrame(lines, 10_000, 20_000).text)
    }

    @Test fun mojibakeLyricsAreRepaired() {
        // UTF-8 bytes read as GBK: 星月神话 -> 鏄熸湀绁炶瘽
        val gbkBroken = String("星月神话".toByteArray(Charsets.UTF_8), charset("GB18030"))
        assertNotEquals("星月神话", gbkBroken)
        assertEquals("星月神话", repairMojibake(gbkBroken))
        // UTF-8 bytes read as windows-1252: 你好 -> ä½ å¥½
        val latinBroken = String("你好".toByteArray(Charsets.UTF_8), charset("windows-1252"))
        assertEquals("你好", repairMojibake(latinBroken))
        assertEquals("星月神话", repairMojibake("星月神话"))
        assertEquals("Hello world", repairMojibake("Hello world"))
        assertEquals("", repairMojibake(""))
        val parsed = parseLrc("[00:01.00]$gbkBroken")
        assertEquals(listOf(Cue(1000, "星月神话")), parsed)
    }

    private fun wav(name: String, seconds: Int = 6) = temp.newFile(name).also { file ->
        val pcm = ByteArray(16000 * seconds)
        AudioInputStream(ByteArrayInputStream(pcm),AudioFormat(8000f,16,1,true,false),8000L*seconds).use {
            AudioSystem.write(it,AudioFileFormat.Type.WAVE,file)
        }
    }
    @Test fun removableLibraryAndSettingsSurviveRestart() {
        val first = wav("中文 test.wav")
        temp.newFile("中文 test.lrc").writeText("[00:00.0]本地歌词")
        val store = SessionFile(temp.root.resolve("settings/session.json").toPath())
        store.write(Session(appearance = Appearance.LIGHT_BLUE, sung = 0x001122, unsung = 0xfeefef))
        val d = Desk(store)
        val songs = scanFolder(temp.root.toPath()).tracks
        assertEquals(first.absolutePath,songs.single().id)
        assertEquals("本地歌词",localExtras(songs.single()).first.single().text)
        d.add(songs); d.add(songs)
        d.position=2100
        d.update(d.session.copy(overlay=true,sung=0x001122,unsung=0xfeefef))
        d.close()
        val next = Desk(store)
        assertEquals(
            Session(
                songs, 0, 2100, true, 0x001122, 0xfeefef,
                playerLyricFontSize = 18, playerLyricSpacing = 12,
                playerLyricSung = 0x001122, playerLyricUnsung = 0xfeefef,
                library = emptyList(), appearance = Appearance.LIGHT_BLUE,
            ),
            next.session,
        )
        assertFalse(next.playing)
        assertTrue(first.delete())
        next.toggle()
        assertContains(next.message,"找不到")
        assertEquals(2100L,next.position)
    }
    @Test fun oldSessionKeepsItsLibraryWhenQueueChanges() {
        val path=temp.root.resolve("old.json").toPath()
        java.nio.file.Files.writeString(path,"""{"queue":[{"id":"first","title":"以前的歌"},{"id":"second","title":"第二首"}],"index":1,"position":4200,"overlay":true,"sung":123,"unsung":456}""")
        val d=Desk(SessionFile(path))
        d.remove(0)
        val restored=Desk(SessionFile(path))
        assertEquals(listOf("first","second"),restored.library.map { it.id })
        assertEquals("second",restored.track?.id)
        assertEquals(4200L,restored.position)
        assertTrue(restored.session.overlay)
        assertEquals(456,restored.session.unsung)
    }
    @Test fun untaggedFilesUseNamesAndReadChineseLrc() {
        wav("歌手 - 歌名.wav")
        temp.newFile("歌手 - 歌名.lrc").writeBytes("[00:01.0]这是歌词".toByteArray(charset("GB18030")))
        val track=scanFolder(temp.root.toPath()).tracks.single()
        assertEquals("歌手",track.artist)
        assertEquals("歌名",track.title)
        assertEquals("这是歌词",localExtras(track).first.single().text)
    }
    @Test fun subsonicSignsRequestsAndFallsBackForLegacyServers() {
        val fixture = HttpServer.create(InetSocketAddress("127.0.0.1",0),0)
        val queries = java.util.concurrent.ConcurrentHashMap<String, Map<String,String>>()
        fixture.createContext("/music/rest/") { ex ->
            val method = ex.requestURI.path.substringAfterLast('/').substringBefore('.')
            queries[method] = ex.requestURI.rawQuery.split('&').associate {
                it.substringBefore('=') to URLDecoder.decode(it.substringAfter('='),Charsets.UTF_8)
            }
            val data = when (method) {
                "search3" -> ""","searchResult3":{"song":[{"id":"9","title":"曲","artist":"甲","coverArt":"a"}]}"""
                "getLyrics" -> ""","lyrics":{"value":"[00:01.20]甲"}"""
                else -> ""
            }
            val bytes = """{"subsonic-response":{"status":"ok"$data}}""".toByteArray()
            ex.sendResponseHeaders(if (method=="getLyricsBySongId") 404 else 200,bytes.size.toLong())
            ex.responseBody.use { it.write(bytes) }
        }
        fixture.start()
        try {
            val api = Subsonic("http://127.0.0.1:${fixture.address.port}/music/","听 众","demo fixture")
            api.ping()
            val song = api.search("专 辑",50).single()
            assertEquals("专 辑",queries["search3"]!!["query"])
            assertEquals("50",queries["search3"]!!["songOffset"])
            val auth = queries["ping"]!!
            assertEquals(HexFormat.of().formatHex(MessageDigest.getInstance("MD5").digest(("demo fixture"+auth["s"]).toByteArray())),auth["t"])
            assertNotEquals(auth["s"],queries["search3"]!!["s"])
            assertFalse(api.stream(song).contains("demo"))
            assertFailsWith<IllegalArgumentException> { api.stream(song.copy(source="other")) }
            assertEquals(listOf(Cue(1200,"甲")),api.lyrics(song))
        } finally { fixture.stop(0) }
    }

    @Test fun realDecoderPausesSeeksAdvancesAndResumes() {
        val nativeDir = System.getenv("AURORA_TEST_VLC")
        assumeTrue("Set AURORA_TEST_VLC to exercise real native playback",!nativeDir.isNullOrBlank())
        System.setProperty("jna.library.path", nativeDir)
        val store = SessionFile(temp.root.resolve("prefs.json").toPath())
        var d = Desk(store)
        fun waitFor(condition: () -> Boolean) {
            val deadline = System.nanoTime() + 8_000_000_000
            do {
                d.tick()
                if (condition()) return
                Thread.sleep(40)
            } while (System.nanoTime()<deadline)
            fail("Playback timed out: ${d.message}, pos=${d.position}, length=${d.length}, index=${d.session.index}")
        }
        try {
            d.add(listOf(wav("带 空格.wav"),wav("next.wav")).map { Track(it.absolutePath,it.name) })
            d.toggle(); waitFor { d.seekable && d.position>100 }
            d.toggle(); Thread.sleep(500); d.tick()
            val paused = d.position
            Thread.sleep(350); d.tick(); assertEquals(paused,d.position)
            d.seek(3200); Thread.sleep(750); d.tick(); assertTrue(d.position in 3000..3450,"Paused seek: ${d.position}")
            d.close(); d=Desk(store)
            assertFalse(d.playing); assertTrue(d.position in 3000..3450)
            d.toggle(); waitFor { d.seekable && d.position>3500 }
            d.seek(5300); waitFor { d.session.index==1 && d.seekable && d.position>0 }
        } finally { d.close() }
    }
}
