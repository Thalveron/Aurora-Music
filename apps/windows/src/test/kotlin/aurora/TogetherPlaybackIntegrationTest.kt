package aurora

import aurora.features.together.TogetherDevice
import aurora.features.together.TogetherPlatform
import aurora.features.together.TogetherSettings
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.together.*

/** Real host/member player path: creator WAV -> encrypted proxy -> existing libmpv (silent). */
class TogetherPlaybackIntegrationTest {
    @get:Rule val temp = TemporaryFolder()

    @Test fun memberStartsPlaybackThroughTheEncryptedProxy() {
        val dllDir = listOf(File(".devtools/libmpv"), File("../..", ".devtools/libmpv"))
            .map { it.absoluteFile.normalize() }
            .firstOrNull { File(it, "libmpv-2.dll").isFile }
        val wav = listOf(
            File(".devtools/wasapi-spike/media/test-44100-16.wav"),
            File("../..", ".devtools/wasapi-spike/media/test-44100-16.wav"),
        ).map { it.absoluteFile.normalize() }.firstOrNull { it.isFile }
        assumeTrue("libmpv test build is unavailable", dllDir != null)
        assumeTrue("WAV fixture is unavailable", wav != null)
        val mpvDir = dllDir ?: return
        val mediaFile = wav ?: return
        val oldMpv = System.getProperty("aurora.mpv")
        val oldSilent = System.getProperty("aurora.audio.silent")
        System.setProperty("aurora.mpv", mpvDir.absolutePath)
        System.setProperty("aurora.audio.silent", "1")
        val track = Track(mediaFile.absolutePath, "Together Playback", "Aurora", durationMs = 5_000)
        val hostFile = SessionFile(temp.root.resolve("host-play.json").toPath())
        hostFile.write(Session(library = listOf(track), queue = listOf(track), index = 0))
        val memberFile = SessionFile(temp.root.resolve("member-play.json").toPath())
        memberFile.write(Session())
        val hostDesk = Desk(hostFile)
        val memberDesk = Desk(memberFile)
        val scope = CoroutineScope(Dispatchers.Unconfined)
        val host = TogetherController(hostDesk, scope, Dispatchers.Unconfined)
        val member = TogetherController(
            memberDesk, scope, Dispatchers.Unconfined,
            TogetherDevice("play-member", "Playback Member", TogetherPlatform.WINDOWS.wire),
        )
        try {
            assertTrue(host.create(
                TogetherSettings.defaults("Host").copy(requireApproval = false),
                bindHost = "127.0.0.1",
            ))
            hostDesk.start(0)
            val hostDeadline = System.currentTimeMillis() + 10_000
            while (System.currentTimeMillis() < hostDeadline && !hostDesk.playing) {
                hostDesk.tick()
                Thread.sleep(50)
            }
            assertTrue(hostDesk.playing, "creator did not start")
            val invite = assertNotNull(host.invite)
            member.joinInvite(invite)
            val deadline = System.currentTimeMillis() + 15_000
            while (System.currentTimeMillis() < deadline && !memberDesk.playing) {
                hostDesk.tick()
                memberDesk.tick()
                Thread.sleep(50)
            }
            assertTrue(member.snapshot?.playback?.track?.title == "Together Playback")
            assertTrue(memberDesk.playing, "member did not enter playback: ${member.error} ${member.status}")
            assertEquals("libmpv", memberDesk.activeEngineId)
        } finally {
            member.leave()
            host.leave()
            hostDesk.close()
            memberDesk.close()
            if (oldMpv != null) System.setProperty("aurora.mpv", oldMpv) else System.clearProperty("aurora.mpv")
            if (oldSilent != null) System.setProperty("aurora.audio.silent", oldSilent)
            else System.clearProperty("aurora.audio.silent")
        }
    }
}
