package aurora.together

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.together.*

class TogetherCoreTest {
    private fun device(name: String, id: String = name, platform: TogetherPlatform = TogetherPlatform.WINDOWS) =
        TogetherDevice(id, name, platform.wire)

    private fun hostSettings(
        requireApproval: Boolean = true,
        queueVisible: Boolean = true,
        memberControl: Boolean = false,
        memberAddSongs: Boolean = false,
        memberInvite: Boolean = false,
    ) = TogetherSettings(
        roomName = "客厅",
        maxMembers = 8,
        requireApproval = requireApproval,
        queueVisible = queueVisible,
        memberControl = memberControl,
        memberAddSongs = memberAddSongs,
        memberInvite = memberInvite,
    )

    @Test fun defaultsMatchTheProductContract() {
        val defaults = TogetherSettings.defaults("Aurora PC")
        assertEquals("Aurora PC", defaults.roomName)
        assertEquals(8, defaults.maxMembers)
        assertTrue(defaults.queueVisible)
        assertFalse(defaults.downloadAllowed)
        assertFalse(defaults.memberInvite)
        assertFalse(defaults.memberAddSongs)
        assertFalse(defaults.memberControl)
        assertTrue(defaults.requireApproval)
        assertTrue(defaults.allowNewMembers)
        assertTrue(defaults.discoverable)
    }

    @Test fun inviteRoundTripsAndContainsNoServerCredential() {
        val key = TogetherCrypto.encodeKey(TogetherCrypto.keyPair().public)
        val secret = TogetherIds.secret()
        val invite = TogetherInvite(
            roomId = "room-1234567890123456",
            roomName = "客厅",
            creatorName = "Aurora PC",
            host = "127.0.0.1",
            port = 45123,
            publicKey = key,
            secret = secret,
            epoch = 3,
            expiresAt = System.currentTimeMillis() + 60_000,
        )
        val parsed = assertNotNull(TogetherInvite.parse(invite.uri()))
        assertEquals(invite, parsed)
        val uri = invite.uri()
        assertFalse(uri.contains("password", ignoreCase = true))
        assertFalse(uri.contains("token", ignoreCase = true))
        assertFalse(uri.contains("music.example.com", ignoreCase = true))
        assertFalse(parsed.expired())
    }

    @Test fun malformedInviteIsRejected() {
        val key = TogetherCrypto.encodeKey(TogetherCrypto.keyPair().public)
        val good = TogetherInvite(
            roomId = "room-1234567890123456", roomName = "Room", creatorName = "PC",
            host = "127.0.0.1", port = 45123, publicKey = key, secret = TogetherIds.secret(),
            epoch = 1, expiresAt = System.currentTimeMillis() + 10_000,
        ).uri()
        assertNull(TogetherInvite.parse("https://example.com"))
        assertNull(TogetherInvite.parse(good.replace("version=1", "version=2")))
        assertNull(TogetherInvite.parse(good.replace("port=45123", "port=99999")))
        assertNull(TogetherInvite.parse(good.replace("host=127.0.0.1", "host=8.8.8.8")))
        assertNull(TogetherInvite.parse(good.replace(Regex("secret=[^&]+"), "secret=x")))
    }

    @Test fun admissionAndPermissionsAreEnforcedByTheCreator() {
        val room = TogetherRoom(device("PC"), hostSettings())
        val request = room.requestJoin(device("TV", "tv", TogetherPlatform.ANDROID_TV)) as TogetherJoinResult.Waiting
        assertTrue(room.members().size == 1)
        val accepted = room.approve(request.requestId) as TogetherJoinResult.Accepted
        assertEquals(2, room.memberCount())
        assertEquals(room.roomId, accepted.snapshot.roomId)

        val track = TogetherTrack("t1", "夜曲", durationMs = 180_000)
        room.setPlayback(track, 0, 10_000, playing = false, loop = "off", shuffle = false, queue = listOf(track))
        val member = accepted.member
        assertFalse(room.can(member, TogetherPermission.CONTROL))
        assertFalse(room.applyCommand(member, TogetherControlCommand.Play))
        room.updateSettings(room.settings.copy(memberControl = true))
        assertTrue(room.can(member, TogetherPermission.CONTROL))
        assertTrue(room.applyCommand(member, TogetherControlCommand.Play))

        assertFalse(room.applyCommand(member, TogetherControlCommand.AddTrack(TogetherTrack("t2", "B"))))
        room.updateSettings(room.settings.copy(memberAddSongs = true))
        assertTrue(room.applyCommand(member, TogetherControlCommand.AddTrack(TogetherTrack("t2", "B"))))
    }

    @Test fun hiddenQueueIsRedactedForMembersButNotTheCreator() {
        val room = TogetherRoom(device("PC"), hostSettings(queueVisible = false))
        val accepted = room.requestJoin(device("TV", "tv")) as TogetherJoinResult.Waiting
        val member = (room.approve(accepted.requestId) as TogetherJoinResult.Accepted).member
        val track = TogetherTrack("t1", "A")
        room.setPlayback(track, 0, 0, false, "off", false, queue = listOf(track, TogetherTrack("t2", "B")))
        assertNull(room.snapshotFor(member).queue)
        assertNotNull(room.snapshotFor(room.creatorSession()).queue)
    }

    @Test fun memberCatalogIsOnlyExposedWhenAddingIsAllowed() {
        val room = TogetherRoom(device("PC"), hostSettings(memberAddSongs = false))
        val accepted = room.requestJoin(device("TV", "tv")) as TogetherJoinResult.Waiting
        val member = (room.approve(accepted.requestId) as TogetherJoinResult.Accepted).member
        room.setCatalog(listOf(TogetherTrack("t1", "A"), TogetherTrack("t2", "B")))
        assertNull(room.snapshotFor(member).catalog)
        room.updateSettings(room.settings.copy(memberAddSongs = true))
        assertEquals(listOf("t1", "t2"), room.snapshotFor(member).catalog?.map { it.key })
    }

    @Test fun removedMemberCannotReconnectWithTheOldToken() {
        val room = TogetherRoom(device("PC"), hostSettings(requireApproval = false))
        val accepted = room.requestJoin(device("TV", "tv")) as TogetherJoinResult.Accepted
        assertNotNull(room.sessionForToken(accepted.member.token))
        assertTrue(room.removeMember(accepted.member.memberId))
        assertNull(room.sessionForToken(accepted.member.token))
        assertTrue(room.isBanned("tv"))
        assertTrue(room.requestJoin(device("TV", "tv")) is TogetherJoinResult.Rejected)
        assertFalse(room.removeMember(room.creatorSession().memberId))
    }

    @Test fun lockedAndFullRoomsRejectNewMembersAndBansCanBeLifted() {
        val room = TogetherRoom(device("PC"), hostSettings(requireApproval = false).copy(maxMembers = 2))
        val first = room.requestJoin(device("TV", "tv")) as TogetherJoinResult.Accepted
        assertTrue(room.requestJoin(device("Phone", "phone")) is TogetherJoinResult.Rejected)
        assertTrue(room.removeMember(first.member.memberId))
        assertTrue(room.unban("tv"))
        assertTrue(room.requestJoin(device("TV", "tv")) is TogetherJoinResult.Accepted)
        room.updateSettings(room.settings.copy(allowNewMembers = false))
        assertTrue(room.requestJoin(device("Other", "other")) is TogetherJoinResult.Rejected)
    }

    @Test fun cryptoRoundTripAndSecurityCodeAgree() {
        val a = TogetherCrypto.keyPair()
        val b = TogetherCrypto.keyPair()
        val aPub = TogetherCrypto.encodeKey(a.public)
        val bPub = TogetherCrypto.encodeKey(b.public)
        val keyA = TogetherCrypto.deriveKey(TogetherCrypto.shared(a.private, b.public), "room-1", 2, aPub, bPub)
        val keyB = TogetherCrypto.deriveKey(TogetherCrypto.shared(b.private, a.public), "room-1", 2, aPub, bPub)
        assertTrue(keyA.contentEquals(keyB))
        assertEquals(TogetherCrypto.sas(keyA), TogetherCrypto.sas(keyB))
        val plain = "queue and playback".toByteArray()
        assertTrue(TogetherCrypto.decrypt(keyB, "room-1", TogetherCrypto.encrypt(keyA, "room-1", plain)).contentEquals(plain))
        assertFalse(TogetherCrypto.codeProof("12345678", "room-1", 2) == TogetherCrypto.codeProof("87654321", "room-1", 2))
    }
}
