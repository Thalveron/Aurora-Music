package aurora

import aurora.features.together.TogetherControlCommand
import aurora.features.together.TogetherDevice
import aurora.features.together.TogetherJoinResult
import aurora.features.together.TogetherRoom
import aurora.features.together.TogetherSettings
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import aurora.features.together.*

class TogetherPermissionsTest {
    private fun roomWith(settings: TogetherSettings): Pair<TogetherRoom, aurora.features.together.TogetherMemberSession> {
        val room = TogetherRoom(TogetherDevice("host", "Host"), settings.copy(requireApproval = false))
        val accepted = room.requestJoin(TogetherDevice("member", "Member")) as TogetherJoinResult.Accepted
        return room to accepted.member
    }

    @Test fun granularMemberPermissionsAreEnforcedByTheRoom() {
        val (room, member) = roomWith(
            TogetherSettings(
                memberControl = true,
                memberChangeSong = true,
                memberPause = false,
                memberRepeat = false,
                memberShuffle = false,
                memberSequential = false,
            ),
        )
        assertFalse(room.applyCommand(member, TogetherControlCommand.Pause))
        assertTrue(room.applyCommand(member, TogetherControlCommand.Next))
        assertFalse(room.applyCommand(member, TogetherControlCommand.SetLoop("one")))
        assertFalse(room.applyCommand(member, TogetherControlCommand.SetShuffle(true)))
    }

    @Test fun personalListeningStateIsAlwaysAcceptedForMembers() {
        val (room, member) = roomWith(TogetherSettings(memberControl = false))
        assertTrue(room.applyCommand(member, TogetherControlCommand.SetListening(false)))
        assertFalse(member.view().listening)
        assertTrue(room.applyCommand(member, TogetherControlCommand.SetListening(true)))
        assertTrue(member.view().listening)
    }

    @Test fun playbackControlIsIndependentFromAddingSongs() {
        val (room, member) = roomWith(TogetherSettings(memberControl = false, memberAddSongs = true))
        val track = aurora.features.together.TogetherTrack("track", "Song")
        assertTrue(room.applyCommand(member, TogetherControlCommand.AddTrack(track)))
        assertFalse(room.applyCommand(member, TogetherControlCommand.Pause))

        val (room2, member2) = roomWith(TogetherSettings(memberControl = true, memberAddSongs = false))
        assertTrue(room2.applyCommand(member2, TogetherControlCommand.Pause))
        assertFalse(room2.applyCommand(member2, TogetherControlCommand.AddTrack(track)))
    }

    @Test fun playbackPermissionChangesTakeEffectImmediately() {
        val (room, member) = roomWith(TogetherSettings(memberControl = false))
        assertFalse(room.applyCommand(member, TogetherControlCommand.Pause))
        room.updateSettings(room.settings.copy(memberControl = true))
        assertTrue(room.applyCommand(member, TogetherControlCommand.Pause))
        room.updateSettings(room.settings.copy(memberControl = false))
        assertFalse(room.applyCommand(member, TogetherControlCommand.Pause))
    }

    @Test fun memberPlaybackActionIsPublishedToTheRoom() {
        val (room, member) = roomWith(TogetherSettings(memberControl = true))
        assertTrue(room.applyCommand(member, TogetherControlCommand.Pause))
        val notice = room.snapshotFor(room.creatorSession()).lastAction
        assertEquals("pause", notice?.action)
        assertEquals(member.device.name, notice?.actor)
    }

    @Test fun creatorAlwaysKeepsEveryControl() {
        val room = TogetherRoom(
            TogetherDevice("host", "Host"),
            TogetherSettings(memberControl = false, memberPause = false),
        )
        assertTrue(room.applyCommand(room.creatorSession(), TogetherControlCommand.Pause))
        assertTrue(room.applyCommand(room.creatorSession(), TogetherControlCommand.SetShuffle(true)))
        assertTrue(room.applyCommand(room.creatorSession(), TogetherControlCommand.SetLoop("one")))
        assertEquals("one", room.playback.loop)
    }
}
