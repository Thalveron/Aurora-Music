package aurora

import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import aurora.features.library.*

class DsdRoutingTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun retiredEngineSettingsDoNotDiscardTheUserProfile() {
        val file = temp.newFile("session.json")
        file.writeText("""{"activeAudioEngine":"native","native":{"backend":"ASIO"},"mpv":{"nativeDsd":true,"gapless":false},"volume":37}""")
        val store = SessionFile(file.toPath())
        val session = store.read()
        assertEquals(37, session.volume)
        assertFalse(session.mpv.gapless)
        store.write(session)
        assertFalse(file.readText().contains("nativeDsd"))
        assertFalse(file.readText().contains("activeAudioEngine"))
    }
}
