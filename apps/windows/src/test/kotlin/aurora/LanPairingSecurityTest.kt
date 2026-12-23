package aurora

import kotlinx.coroutines.runBlocking
import org.junit.Test
import java.security.KeyPairGenerator
import java.util.Base64
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import aurora.core.audio.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.servers.*

/**
 * Negative and security-relevant paths of LAN account pairing: attempt lockout, SAS agreement,
 * import failures and the input validation that keeps a malformed QR/TCP frame out of the
 * handshake. All cases run on loopback and never touch a real server account.
 */
class LanPairingSecurityTest {
    private fun account(label: String = "Navidrome") = PairAccountSecret(
        PairAccountMeta(
            address = "http://192.168.1.10:4533",
            user = "aurora",
            label = label,
            protocol = "subsonic",
            credential = "password",
        ),
        secret = "not-a-real-password",
    )

    private fun invite(host: String = "192.168.1.20"): PairingInvite {
        val key = KeyPairGenerator.getInstance("X25519").generateKeyPair().public.encoded
        return PairingInvite(
            session = "session-1234567890",
            host = host,
            port = 40_123,
            key = Base64.getUrlEncoder().withoutPadding().encodeToString(key),
            code = "123456",
        )
    }

    private fun wrongCode(code: String): String = if (code == "000000") "000001" else "000000"

    @Test fun fiveWrongCodesInvalidateTheSession() = runBlocking {
        val problems = mutableListOf<String>()
        var imported = 0
        val host = LanPairingHost(
            deviceName = "TV",
            onRequest = { it.approve(passwordConsent = true) },
            onImport = { accounts -> imported += accounts.size; PairResult(accounts.size) },
            onProblem = { problems += it },
        )
        try {
            host.start()
            val beacon = LanPairingSource.inviteBeacon(host.invite)
            repeat(LanPairingProtocol.MAX_ATTEMPTS) { attempt ->
                val result = runCatching {
                    LanPairingSource.pair(beacon, wrongCode(host.invite.code), "Phone", listOf(account()))
                }
                assertTrue(result.isFailure, "attempt ${attempt + 1} with a wrong code must fail")
            }
            assertTrue(
                problems.any { it.contains("Too many", ignoreCase = true) },
                "host must report the lockout, saw $problems",
            )
            val afterLockout = runCatching {
                LanPairingSource.pair(beacon, host.invite.code, "Phone", listOf(account()))
            }
            assertTrue(afterLockout.isFailure, "the correct code must not work after the lockout")
            assertEquals(0, imported, "a locked session must import nothing")
        } finally {
            host.close()
        }
    }

    @Test fun bothSidesDeriveTheSameSas() = runBlocking {
        var hostSas = ""
        var sourceSas = ""
        val host = LanPairingHost(
            deviceName = "TV",
            onRequest = { hostSas = it.sas; it.approve(passwordConsent = true) },
            onImport = { accounts -> PairResult(accounts.size) },
        )
        try {
            host.start()
            LanPairingSource.pair(
                LanPairingSource.inviteBeacon(host.invite),
                host.invite.code,
                "Phone",
                listOf(account()),
                onSas = { sourceSas = it },
            )
            assertEquals(hostSas, sourceSas, "both devices must show the same short code")
            assertEquals(6, sourceSas.length)
            assertTrue(sourceSas.all(Char::isDigit), sourceSas)
        } finally {
            host.close()
        }
    }

    @Test fun passwordCredentialsRequireExplicitConsent() = runBlocking {
        val pending = PendingPairing(
            sourceName = "Phone",
            accounts = listOf(account().meta),
            sas = "123456",
        )
        assertTrue(pending.requiresPasswordConsent)
        assertFailsWith<IllegalArgumentException> { pending.approve() }
        pending.approve(passwordConsent = true)
        assertTrue(pending.awaitDecision())
    }

    @Test fun deviceTokensDoNotRequirePasswordConsent() = runBlocking {
        val pending = PendingPairing(
            sourceName = "Phone",
            accounts = listOf(
                PairAccountMeta(
                    address = "http://192.168.1.10:8096",
                    user = "aurora",
                    label = "Jellyfin",
                    protocol = "jellyfin",
                    credential = "token",
                ),
            ),
            sas = "123456",
        )
        assertFalse(pending.requiresPasswordConsent)
        pending.approve()
        assertTrue(pending.awaitDecision())
    }

    @Test fun importFailuresAreReportedPerAccount() = runBlocking {
        val host = LanPairingHost(
            deviceName = "TV",
            onRequest = { it.approve(passwordConsent = true) },
            onImport = { accounts ->
                PairResult(
                    imported = 0,
                    skipped = 1,
                    failed = listOf(PairFailure(accounts.first().meta.label, "wrong password")),
                )
            },
        )
        try {
            host.start()
            val result = LanPairingSource.pair(
                LanPairingSource.inviteBeacon(host.invite),
                host.invite.code,
                "Phone",
                listOf(account("Jellyfin")),
            )
            assertEquals(0, result.imported)
            assertEquals(1, result.skipped)
            assertEquals("wrong password", result.failed.single().error)
            assertEquals("Jellyfin", result.failed.single().label)
        } finally {
            host.close()
        }
    }

    @Test fun credentialTypeCannotBypassProtocolValidation() = runBlocking {
        var requested = false
        var imported = 0
        val host = LanPairingHost(
            deviceName = "TV",
            onRequest = { requested = true; it.approve(passwordConsent = true) },
            onImport = { imported += it.size; PairResult(it.size) },
        )
        try {
            host.start()
            val disguised = account().copy(meta = account().meta.copy(credential = "token"))
            val result = runCatching {
                LanPairingSource.pair(
                    LanPairingSource.inviteBeacon(host.invite),
                    host.invite.code,
                    "Phone",
                    listOf(disguised),
                )
            }
            assertTrue(result.isFailure, "a Subsonic password disguised as a token must be rejected")
            assertFalse(requested, "the request must fail before it reaches the approval UI")
            assertEquals(0, imported)
        } finally {
            host.close()
        }
    }

    @Test fun malformedPairingCodeIsRejectedBeforeAnySocket() {
        val beacon = LanPairingSource.inviteBeacon(invite())
        listOf("12345", "1234567", "abcdef", "", "12345a").forEach { code ->
            assertFailsWith<IllegalArgumentException>("code '$code' must be rejected") {
                LanPairingSource.pair(beacon, code, "Phone", listOf(account()))
            }
        }
    }

    @Test fun nonLanTargetAndEmptySelectionAreRejected() {
        val remote = LanPairingSource.inviteBeacon(invite(host = "8.8.8.8"))
        assertFailsWith<IllegalArgumentException>("a public address must not be paired") {
            LanPairingSource.pair(remote, "123456", "Phone", listOf(account()))
        }
        val local = LanPairingSource.inviteBeacon(invite())
        assertFailsWith<IllegalArgumentException>("an empty selection must be rejected") {
            LanPairingSource.pair(local, "123456", "Phone", emptyList())
        }
        val tooMany = List(LanPairingProtocol.MAX_ACCOUNTS + 1) { account("account-$it") }
        assertFailsWith<IllegalArgumentException>("more than ${LanPairingProtocol.MAX_ACCOUNTS} accounts must be rejected") {
            LanPairingSource.pair(local, "123456", "Phone", tooMany)
        }
    }

    @Test fun inviteParsingRejectsWeakOrMismatchedFields() {
        val good = invite().uri()
        assertNotNull(PairingInvite.parse(good))
        assertNull(PairingInvite.parse(good.replace("version=1", "version=2")), "unknown protocol version")
        assertNull(PairingInvite.parse(good.replace("code=123456", "code=12a456")), "non-numeric code")
        assertNull(PairingInvite.parse(good.replace("code=123456", "code=12345")), "five-digit code")
        assertNull(PairingInvite.parse(good.replace(Regex("key=[^&]+"), "key=bm90LWEta2V5")), "non-X25519 key")
        assertNull(PairingInvite.parse(good.replace(Regex("session=[^&]+"), "session=short")), "short session id")
        assertNull(PairingInvite.parse(good.replace(Regex("host=[^&]+"), "host=")), "blank host")
        assertNull(PairingInvite.parse("https://example.com/pair"), "foreign scheme")
    }
}
