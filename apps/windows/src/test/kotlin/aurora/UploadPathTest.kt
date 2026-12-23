package aurora

import kotlin.test.Test
import kotlin.test.assertEquals
import aurora.features.library.*

/** Channel-root resolution regression: "/" must not escape to the share root. */
class UploadPathTest {
    @Test fun rootAndAbsoluteTargetsStayInsideTheChannel() {
        assertEquals("/music", transportPath("/music", "/"))
        assertEquals("/music", transportPath("/music", "."))
        assertEquals("/music/song.flac", transportPath("/music", "song.flac"))
        assertEquals("/music/song.flac", transportPath("/music", "/song.flac"))
        assertEquals("/music/inbox/song.flac", transportPath("/music", "/music/inbox/song.flac"))
        assertEquals("/music/inbox/song.flac", transportPath("/music", "/inbox/song.flac"))
        assertEquals("/other/song.flac", transportPath("/", "/other/song.flac"))
        assertEquals("/music/song.flac", transportPath("/music/", "/music/../music/song.flac"))
    }
}
