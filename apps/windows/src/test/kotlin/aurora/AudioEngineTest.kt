package aurora

import kotlin.test.*
import aurora.core.audio.*
import aurora.features.library.*
import aurora.features.servers.*

/** The audio backend must describe the real Windows output path, not an aspirational one. */
class AudioEngineTest {
    @Test fun bundledBackendReportsMeasuredLimitations() {
        val caps = AudioEngines.mpvCapabilities
        assertEquals("libmpv", caps.id)
        assertTrue(caps.gapless)
        assertTrue(caps.softwareVolume)
        assertTrue(caps.outputPath.contains("WASAPI"))
        assertTrue(caps.limitations.isNotEmpty())
    }

    @Test fun serverStreamIsOriginalUnlessTheUserOptedIntoTranscoding() {
        val api = Subsonic("https://music.example", "user", "pass")
        val track = Track("42", "Song", source = api.source)
        val original = AudioEngines.streamTarget(api, track, 0, "opus").url
        assertFalse(original.contains("maxBitRate"), "the default must not cap the server bitrate")
        assertFalse(original.contains("estimateContentLength"), "the default must not request estimated transcoded length")
        assertTrue(original.contains("format=raw"), "the default must explicitly request format=raw to disable server-side transcoding")

        val transcoded = AudioEngines.streamTarget(api, track, 192, "mp3").url
        assertTrue(transcoded.contains("maxBitRate=192"))
        assertTrue(transcoded.contains("format=mp3"))
    }

    @Test fun nonSubsonicServersNeverGetTranscodingParameters() {
        val generic = object : MusicServer {
            override val source = "https://plex.example#user"
            override fun ping() = Unit
            override fun capabilities() = Capabilities("", false, false, false, false, "")
            override fun streamTarget(track: Track) =
                ServerStreamTarget("https://plex.example/library/parts/1/file.flac", mapOf("X-Plex-Token" to "tok"))
        }
        val track = Track("1", "Song", source = generic.source)
        val target = AudioEngines.streamTarget(generic, track, 320, "mp3")
        assertEquals("https://plex.example/library/parts/1/file.flac", target.url)
        assertEquals("tok", target.headers["X-Plex-Token"])
    }
}
