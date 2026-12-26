package aurora

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import aurora.features.library.*
import aurora.features.playback.*

class OnlineArtworkTest {
    private val lookup = LyricsLookup("Creep", "Radiohead", 238.0, local = true)
    private val releaseId = "b1392450-e666-3926-a536-22c65f834433"

    private fun response(
        title: String = "Creep",
        artist: String = "Radiohead",
        length: Long = 238000,
        release: String = releaseId,
    ) = """
        {"recordings":[{
          "title":"$title",
          "length":$length,
          "artist-credit":[{"artist":{"name":"$artist"}}],
          "releases":[{"id":"$release"}]
        }]}
    """.trimIndent()

    @Test fun matchesOnlyTheSameTitleArtistAndDuration() {
        assertEquals(releaseId, OnlineArtwork.release(response(), lookup))
        assertNull(OnlineArtwork.release(response(title = "Creep (Live)"), lookup))
        assertNull(OnlineArtwork.release(response(artist = "Another Artist"), lookup))
        assertNull(OnlineArtwork.release(response(length = 200000), lookup))
        assertNull(OnlineArtwork.release(response(release = "not-a-release-id"), lookup))
    }

    @Test fun matchesGenericMetadataArtworkUpgradesResolutionAndBlocksUnsafeUrls() {
        val metaJson = """
            {"results":[
              {"trackName":"Creep","artistName":"Radiohead","trackTimeMillis":238640,
               "artworkUrl100":"https://cdn.example.com/image/thumb/100x100bb.jpg"},
              {"trackName":"Creep (Acoustic)","artistName":"Radiohead","trackTimeMillis":238000,
               "artworkUrl100":"https://cdn.example.com/image/thumb/other/100x100bb.jpg"}
            ]}
        """.trimIndent()
        assertEquals(
            "https://cdn.example.com/image/thumb/600x600bb.jpg",
            OnlineArtwork.parseMetadataArtworkUrl(metaJson, lookup),
        )
        val unsafePrivateJson = """
            {"results":[
              {"trackName":"Creep","artistName":"Radiohead","trackTimeMillis":238000,
               "artworkUrl100":"http://192.168.1.50/100x100bb.jpg"}
            ]}
        """.trimIndent()
        assertNull(OnlineArtwork.parseMetadataArtworkUrl(unsafePrivateJson, lookup))
    }

    @Test fun matchesMultiArtistAndMultipleReleases() {
        val secondRelease = "c2392450-e666-3926-a536-22c65f834444"
        val mbJson = """
            {"recordings":[{
              "title":"千里之外",
              "length":256000,
              "artist-credit":[{"artist":{"name":"周杰伦"}}],
              "releases":[{"id":"$releaseId"},{"id":"$secondRelease"}]
            }]}
        """.trimIndent()
        val multiLookup = LyricsLookup("千里之外", "周杰伦 / 费玉清", 256.0, local = true)
        assertEquals(listOf(releaseId, secondRelease), OnlineArtwork.releases(mbJson, multiLookup))
    }
}
