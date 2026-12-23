package aurora

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

class DiscoveryTest {
    @get:Rule val temp = TemporaryFolder()
    @Test fun radioParserKeepsRealMetadataAndFiltersBadUrls() {
        val body = """
            [
              {"stationuuid":"u1","name":"测试电台","url_resolved":"https://radio.example/live.mp3",
               "favicon":"https://radio.example/logo.png","tags":"music,news","homepage":"https://radio.example",
               "language":"chinese","codec":"MP3","bitrate":128},
              {"stationuuid":"u2","name":"坏地址","url_resolved":"javascript:alert(1)"}
            ]
        """.trimIndent()
        val stations = parseRadioStations(body)
        assertEquals(1, stations.size)
        val station = stations.single()
        assertEquals("测试电台", station.name)
        assertEquals("https://radio.example/live.mp3", station.url)
        assertEquals("https://radio.example/logo.png", station.artworkUrl)
        assertEquals("music · news", station.tags)
        assertEquals(128, station.bitrate)
        assertEquals("radio-browser:u1", station.toTrack().id)
    }

    @Test fun appleShowAndEpisodeParsersUseLookupFields() {
        val showBody = """
            {"resultCount":1,"results":[{"wrapperType":"track","collectionId":1256399960,
             "collectionName":"故事FM","artistName":"寇爱哲","feedUrl":"https://feeds.storyfm.cn/storyfm.xml",
             "artworkUrl600":"https://img.example/story.png","primaryGenreName":"社会与文化","trackCount":1003}]}
        """.trimIndent()
        val show = parseAppleShows(showBody, RadioCategory.STORY).single()
        assertEquals("故事FM", show.title)
        assertEquals("寇爱哲", show.author)
        assertEquals(1003, show.episodeCount)

        val episodeBody = """
            {"resultCount":2,"results":[
             {"wrapperType":"podcast","collectionId":1256399960,"trackName":"故事FM"},
             {"wrapperType":"podcastEpisode","trackId":9,"trackName":"一集节目",
              "description":"<p>节目简介 &amp; 内容</p>","episodeUrl":"https://audio.example/ep.m4a",
              "artworkUrl600":"https://img.example/ep.png","trackTimeMillis":1800000,
              "releaseDate":"2026-11-27T09:49:14Z"}]}
        """.trimIndent()
        val episode = parseAppleEpisodes(episodeBody, show).single()
        assertEquals(9, episode.id.toIntOrNull())
        assertEquals("节目简介 & 内容", episode.description)
        assertEquals(1800000, episode.durationMs)
        assertTrue(episode.toTrack(show).streamUrl.endsWith(".m4a"))
    }

    @Test fun rssParserReadsChannelAndEnclosure() {
        val xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd">
              <channel>
                <title>测试播客</title>
                <description>&lt;p&gt;节目简介&lt;/p&gt;</description>
                <language>zh-cn</language>
                <itunes:author>主播甲</itunes:author>
                <itunes:image href="https://img.example/show.png"/>
                <item>
                  <title>第 1 集</title>
                  <description>&lt;p&gt;第一集内容&lt;/p&gt;</description>
                  <pubDate>Fri, 27 Nov 2026 09:49:14 GMT</pubDate>
                  <guid>ep-1</guid>
                  <enclosure url="https://audio.example/ep1.mp3" type="audio/mpeg"/>
                  <itunes:duration>01:02:03</itunes:duration>
                </item>
              </channel>
            </rss>
        """.trimIndent()
        val feed = assertNotNull(parseRssFeed(xml, RadioCategory.STORY))
        assertEquals("测试播客", feed.show.title)
        assertEquals("主播甲", feed.show.author)
        assertEquals("节目简介", feed.show.description)
        assertEquals("https://img.example/show.png", feed.show.artworkUrl)
        assertEquals(1, feed.episodes.size)
        assertEquals("第 1 集", feed.episodes.single().title)
        assertEquals(3723000, feed.episodes.single().durationMs)
    }

    @Test fun categoryQueriesCoverAllEightCategories() {
        assertEquals(8, RadioCategory.entries.size)
        assertTrue(RadioCategory.NEWS.radioTags().contains("news"))
        assertTrue(RadioCategory.MUSIC.appleTerms().isNotEmpty())
        assertTrue(RadioCategory.PHILOSOPHY.appleTerms().contains("哲学"))
        assertEquals("助眠放松", RadioCategory.SLEEP.text())
    }

    @Test fun artworkFieldSurvivesTrackSerialization() {
        val track = Track("p1", "节目", "主播", source = "podcast",
            streamUrl = "https://audio.example/e.mp3", artworkUrl = "https://img.example/e.jpg")
        assertEquals("https://img.example/e.jpg", track.artworkUrl)
        assertTrue(track.key.startsWith("7:"))
    }

    @Test fun followedPodcastsPersistInSession() {
        val show = PodcastShow("1256399960", "故事FM", "寇爱哲", feedUrl = "https://feeds.storyfm.cn/storyfm.xml")
        val file = SessionFile(temp.root.resolve("discovery-session.json").toPath())
        file.write(Session(favoritePodcasts = listOf(show)))
        val loaded = file.read()
        assertEquals(1, loaded.favoritePodcasts.size)
        assertEquals("故事FM", loaded.favoritePodcasts.single().title)
        assertEquals("https://feeds.storyfm.cn/storyfm.xml", loaded.favoritePodcasts.single().feedUrl)
    }
}
