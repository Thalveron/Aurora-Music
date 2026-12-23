package aurora

import kotlinx.coroutines.runBlocking
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*

class LanPairingTest {
    @Test fun inviteRoundTripsAndContainsNoAccountSecret() {
        val key = java.security.KeyPairGenerator.getInstance("X25519").generateKeyPair().public.encoded
        val invite = PairingInvite(
            session = "session-1234567890",
            host = "192.168.1.20",
            port = 40123,
            key = java.util.Base64.getUrlEncoder().withoutPadding().encodeToString(key),
            code = "123456",
        )
        val parsed = assertNotNull(PairingInvite.parse(invite.uri()))
        assertEquals(invite, parsed)
        assertFalse(invite.uri().contains("password", ignoreCase = true))
        assertFalse(invite.uri().contains("token", ignoreCase = true))
        assertFalse(invite.uri().contains("secret", ignoreCase = true))
    }

    @Test fun malformedInviteIsRejected() {
        assertEquals(null, PairingInvite.parse("https://example.com"))
        assertEquals(null, PairingInvite.parse("aurora://pair?session=x&host=1.2.3.4&port=1&key=x&code=12345"))
        assertEquals(null, PairingInvite.parse("aurora://pair?session=x&host=1.2.3.4&port=90000&key=x&code=123456"))
    }

    @Test fun encryptedTransferRequiresCodeAndTargetApproval() = runBlocking {
        val imported = mutableListOf<PairAccountSecret>()
        var approve = true
        var seenSas = ""
        val host = LanPairingHost(
            deviceName = "Living room TV",
            onRequest = { pending ->
                seenSas = pending.sas
                if (approve) pending.approve(passwordConsent = true) else pending.deny()
            },
            onImport = { accounts ->
                imported += accounts
                PairResult(imported = accounts.size)
            },
        )
        try {
            host.start()
            val account = PairAccountSecret(
                PairAccountMeta(
                    address = "http://192.168.1.10:4533", user = "aurora", label = "Navidrome",
                    protocol = "subsonic", credential = "password",
                ),
                secret = "not-a-real-password",
            )
            // Wrong code must not get past the encrypted handshake.
            val wrong = if (host.invite.code == "000000") "000001" else "000000"
            runCatching {
                LanPairingSource.pair(
                    LanPairingSource.inviteBeacon(host.invite), wrong, "Phone", listOf(account),
                )
            }.onSuccess { error("wrong pairing code was accepted") }

            val result = LanPairingSource.pair(
                LanPairingSource.inviteBeacon(host.invite), host.invite.code, "Phone", listOf(account),
            )
            assertEquals(1, result.imported)
            assertEquals(1, imported.size)
            assertEquals(6, seenSas.length)
            assertTrue(seenSas.all(Char::isDigit))
        } finally {
            host.close()
        }
    }

    @Test fun successfulPairingIsOneTimeAndReturnsTheImportedResult() = runBlocking {
        var received: List<PairAccountSecret> = emptyList()
        val host = LanPairingHost(
            deviceName = "TV",
            onRequest = { it.approve() },
            onImport = { accounts ->
                received = accounts
                PairResult(accounts.size, failed = emptyList())
            },
        )
        try {
            host.start()
            val tokenAccount = PairAccountSecret(
                PairAccountMeta(
                    address = "http://192.168.1.10:8096",
                    user = "aurora",
                    label = "Jellyfin",
                    protocol = "jellyfin",
                    credential = "token",
                ),
                secret = "server-token",
            )
            val beacon = LanPairingSource.inviteBeacon(host.invite)
            val result = LanPairingSource.pair(beacon, host.invite.code, "Phone", listOf(tokenAccount))
            assertEquals(1, result.imported)
            assertEquals("token", received.single().meta.credential)
            assertEquals("server-token", received.single().secret)
            // The temporary service and its one-time code are already closed.
            val again = runCatching { LanPairingSource.pair(beacon, host.invite.code, "Phone", listOf(tokenAccount)) }
            assertTrue(again.isFailure, "a consumed pairing code must not authorize a second device")
        } finally {
            host.close()
        }
    }

    @Test fun targetCanDenyWithoutSendingSecrets() = runBlocking {
        var imported = 0
        val host = LanPairingHost(
            deviceName = "TV",
            onRequest = { it.deny() },
            onImport = { accounts -> imported += accounts.size; PairResult(accounts.size) },
        )
        try {
            host.start()
            val account = PairAccountSecret(
                PairAccountMeta("http://192.168.1.10:4533", "aurora", protocol = "subsonic"),
                "secret",
            )
            val result = runCatching {
                LanPairingSource.pair(
                    LanPairingSource.inviteBeacon(host.invite), host.invite.code, "Phone", listOf(account),
                )
            }
            assertTrue(result.isFailure)
            assertEquals(0, imported)
        } finally {
            host.close()
        }
    }
}
