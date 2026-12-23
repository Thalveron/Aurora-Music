package aurora.together

import org.junit.Rule
import org.junit.rules.TemporaryFolder
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import aurora.core.i18n.*
import aurora.features.together.*

class TogetherNetworkTest {
    @get:Rule val temp = TemporaryFolder()

    private fun device(name: String, id: String = name) =
        TogetherDevice(id, name, TogetherPlatform.WINDOWS.wire)

    private fun room(approval: Boolean, control: Boolean = false) = TogetherRoom(
        host = device("Living room PC", "host"),
        settings = TogetherSettings(
            roomName = "客厅",
            maxMembers = 4,
            requireApproval = approval,
            memberControl = control,
        ),
    )

    @Test fun approvedInviteJoinReceivesSnapshotAndCommands() {
        val room = room(approval = true, control = true)
        val accepted = AtomicReference<TogetherSnapshot>()
        val snapshot = AtomicReference<TogetherSnapshot>()
        lateinit var host: TogetherHost
        host = TogetherHost(
            room, "127.0.0.1",
            onPending = { pending ->
                assertTrue(host.approve(pending.requestId, true))
            },
        )
        try {
            host.start()
            val acceptedLatch = CountDownLatch(1)
            val snapshotLatch = CountDownLatch(1)
            val client = TogetherClient(
                roomId = room.roomId,
                host = host.host,
                port = host.port,
                expectedPublicKey = host.invite.publicKey,
                authMode = TogetherProtocol.AUTH_INVITE,
                inviteSecret = host.invite.secret,
                device = device("TV", "tv"),
                onAccepted = {
                    accepted.set(it)
                    acceptedLatch.countDown()
                },
                onSnapshot = {
                    snapshot.set(it)
                    snapshotLatch.countDown()
                },
                onError = { error("client error: $it") },
            )
            val clientThread = thread { client.connect() }
            assertTrue(acceptedLatch.await(10, TimeUnit.SECONDS), "join was not accepted")
            assertEquals(2, room.memberCount())
            assertEquals(room.roomId, accepted.get().roomId)

            val track = TogetherTrack("t1", "夜曲", durationMs = 180_000)
            room.setPlayback(track, 0, 5_000, true, "off", false, queue = listOf(track))
            host.publish()
            assertTrue(snapshotLatch.await(10, TimeUnit.SECONDS), "snapshot was not received")
            assertEquals("夜曲", snapshot.get().playback.track?.title)

            client.close()
            clientThread.join(3_000)
        } finally {
            host.close()
        }
    }

    @Test fun acceptedMemberReceivesGrantedEncryptedMedia() {
        val room = room(approval = false)
        val trackBytes = ByteArray(220_000) { (it * 17 % 239).toByte() }
        val file = temp.newFile("together.flac").apply { writeBytes(trackBytes) }
        val source = TogetherFileMediaSource().apply { put("track-media", file) }
        val track = TogetherTrack("track-media", "Media", durationMs = 10_000)
        room.setPlayback(track, 0, 0, true, "off", false, queue = listOf(track))
        val host = TogetherHost(room, "127.0.0.1", source)
        try {
            host.start()
            val media = AtomicReference<TogetherMediaInfo>()
            val accepted = CountDownLatch(1)
            val client = TogetherClient(
                roomId = room.roomId,
                host = host.host,
                port = host.port,
                expectedPublicKey = host.invite.publicKey,
                authMode = TogetherProtocol.AUTH_CODE,
                roomCode = room.roomCode,
                device = device("TV", "tv"),
                onMedia = { media.set(it) },
                onAccepted = { accepted.countDown() },
                onError = { error("client error: $it") },
            )
            thread { client.connect() }
            assertTrue(accepted.await(10, TimeUnit.SECONDS), "member was not accepted")
            val info = assertNotNull(media.get())
            val proxy = TogetherMediaProxy(info.host, info.port, room.roomId, info.token)
            try {
                val response = HttpClient.newHttpClient().send(
                    HttpRequest.newBuilder(URI(proxy.url("track-media"))).GET().build(),
                    HttpResponse.BodyHandlers.ofByteArray(),
                )
                assertEquals(200, response.statusCode())
                assertContentEquals(trackBytes, response.body())
            } finally {
                proxy.close()
            }
            client.close()
        } finally {
            host.close()
        }
    }

    @Test fun memberCanIssueAnIndependentInviteWhenAllowed() {
        val room = room(approval = false).also { it.updateSettings(it.settings.copy(memberInvite = true)) }
        val host = TogetherHost(room, "127.0.0.1")
        try {
            host.start()
            val firstAccepted = CountDownLatch(1)
            val inviteReady = CountDownLatch(1)
            val memberInvite = AtomicReference<TogetherInvite>()
            val first = TogetherClient(
                roomId = room.roomId, host = host.host, port = host.port,
                expectedPublicKey = host.invite.publicKey, authMode = TogetherProtocol.AUTH_CODE,
                roomCode = room.roomCode, device = device("TV", "tv"),
                onAccepted = { firstAccepted.countDown() },
                onInvite = { memberInvite.set(it); inviteReady.countDown() },
                onError = { error("member error: $it") },
            )
            thread { first.connect() }
            assertTrue(firstAccepted.await(10, TimeUnit.SECONDS))
            assertTrue(first.requestInvite())
            assertTrue(inviteReady.await(10, TimeUnit.SECONDS))
            val issued = assertNotNull(memberInvite.get())
            val secondAccepted = CountDownLatch(1)
            val second = TogetherClient(
                roomId = room.roomId, host = host.host, port = host.port,
                expectedPublicKey = issued.publicKey, authMode = TogetherProtocol.AUTH_INVITE,
                inviteSecret = issued.secret, device = device("Phone", "phone"),
                onAccepted = { secondAccepted.countDown() },
                onError = { error("member invite failed: $it") },
            )
            thread { second.connect() }
            assertTrue(secondAccepted.await(10, TimeUnit.SECONDS), "member-issued invite was rejected")
            assertEquals(3, room.memberCount())
            first.close()
            second.close()
        } finally {
            host.close()
        }
    }

    @Test fun removedMemberIsNotifiedAndDoesNotReconnect() {
        val room = room(approval = false)
        val host = TogetherHost(room, "127.0.0.1")
        try {
            host.start()
            val accepted = CountDownLatch(1)
            val removed = CountDownLatch(1)
            val client = TogetherClient(
                roomId = room.roomId, host = host.host, port = host.port,
                expectedPublicKey = host.invite.publicKey, authMode = TogetherProtocol.AUTH_CODE,
                roomCode = room.roomCode, device = device("TV", "tv"),
                onAccepted = { accepted.countDown() },
                onRemoved = { removed.countDown() },
                onError = { error("removed client error: $it") },
            )
            thread { client.connect() }
            assertTrue(accepted.await(10, TimeUnit.SECONDS))
            val member = room.members().first { !it.creator }
            assertTrue(host.removeMember(member.memberId))
            assertTrue(removed.await(10, TimeUnit.SECONDS), "removed member was not notified")
            assertEquals(1, room.memberCount())
            client.close()
        } finally {
            host.close()
        }
    }

    @Test fun memberReconnectsWithItsSessionTokenAfterANetworkDrop() {
        val room = room(approval = false)
        val host = TogetherHost(room, "127.0.0.1")
        try {
            host.start()
            val accepted = CountDownLatch(1)
            val reconnecting = CountDownLatch(1)
            val reconnected = CountDownLatch(1)
            val client = TogetherClient(
                roomId = room.roomId, host = host.host, port = host.port,
                expectedPublicKey = host.invite.publicKey, authMode = TogetherProtocol.AUTH_CODE,
                roomCode = room.roomCode, device = device("TV", "tv"),
                onAccepted = { accepted.countDown() },
                onReconnecting = { _, _ -> reconnecting.countDown() },
                onReconnected = { reconnected.countDown() },
                onError = { error("reconnect error: $it") },
            )
            thread { client.connect() }
            assertTrue(accepted.await(10, TimeUnit.SECONDS))
            val member = room.members().first { !it.creator }
            assertEquals(2, room.memberCount())
            host.dropConnection(member.memberId)
            assertTrue(reconnecting.await(10, TimeUnit.SECONDS), "client did not notice the drop")
            assertTrue(reconnected.await(20, TimeUnit.SECONDS), "client did not reconnect")
            assertEquals(2, room.memberCount(), "reconnect must reuse the member slot")
            client.close()
        } finally {
            host.close()
        }
    }

    @Test fun regeneratedInviteInvalidatesOnlyTheOldInvitation() {
        val room = room(approval = false)
        val host = TogetherHost(room, "127.0.0.1")
        try {
            host.start()
            val old = host.invite
            val fresh = host.regenerateInvite()
            assertTrue(old.secret != fresh.secret)
            val oldRejected = CountDownLatch(1)
            val oldClient = TogetherClient(
                roomId = room.roomId, host = host.host, port = host.port,
                expectedPublicKey = old.publicKey, authMode = TogetherProtocol.AUTH_INVITE,
                inviteSecret = old.secret, device = device("Old", "old"),
                onError = { oldRejected.countDown() },
            )
            thread { oldClient.connect() }
            assertTrue(oldRejected.await(10, TimeUnit.SECONDS), "old invitation must be rejected")

            val accepted = CountDownLatch(1)
            val freshClient = TogetherClient(
                roomId = room.roomId, host = host.host, port = host.port,
                expectedPublicKey = fresh.publicKey, authMode = TogetherProtocol.AUTH_INVITE,
                inviteSecret = fresh.secret, device = device("New", "new"),
                onAccepted = { accepted.countDown() },
                onError = { error("new invitation failed: $it") },
            )
            thread { freshClient.connect() }
            assertTrue(accepted.await(10, TimeUnit.SECONDS), "new invitation must still work")
            oldClient.close()
            freshClient.close()
        } finally {
            host.close()
        }
    }

    @Test fun roomCodeCanJoinWhenApprovalIsOff() {
        val room = room(approval = false)
        val host = TogetherHost(room, "127.0.0.1")
        try {
            host.start()
            val accepted = CountDownLatch(1)
            val error = AtomicReference<String?>()
            val client = TogetherClient(
                roomId = room.roomId,
                host = host.host,
                port = host.port,
                expectedPublicKey = host.invite.publicKey,
                authMode = TogetherProtocol.AUTH_CODE,
                roomCode = room.roomCode,
                device = device("Phone", "phone"),
                onAccepted = { accepted.countDown() },
                onError = { error.set(it) },
            )
            val t = thread { client.connect() }
            assertTrue(accepted.await(10, TimeUnit.SECONDS), "code join failed: ${error.get()}")
            assertEquals(2, room.memberCount())
            client.close()
            t.join(3_000)
        } finally {
            host.close()
        }
    }

    @Test fun wrongRoomCodeIsRejected() {
        val room = room(approval = false)
        val host = TogetherHost(room, "127.0.0.1")
        try {
            host.start()
            val failed = CountDownLatch(1)
            val accepted = CountDownLatch(1)
            val wrong = if (room.roomCode == "00000000") "00000001" else "00000000"
            val client = TogetherClient(
                roomId = room.roomId,
                host = host.host,
                port = host.port,
                expectedPublicKey = host.invite.publicKey,
                authMode = TogetherProtocol.AUTH_CODE,
                roomCode = wrong,
                device = device("Phone", "phone"),
                onAccepted = { accepted.countDown() },
                onError = { failed.countDown() },
            )
            thread { client.connect() }
            assertTrue(failed.await(10, TimeUnit.SECONDS), "wrong code was not rejected")
            assertEquals(1L, accepted.count, "a rejected join must not produce an accepted callback")
            client.close()
        } finally {
            host.close()
        }
    }
}
