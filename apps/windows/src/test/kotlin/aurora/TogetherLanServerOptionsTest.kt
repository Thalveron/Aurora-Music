package aurora

import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.nio.charset.StandardCharsets
import java.time.Duration
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.together.*

class TogetherLanServerOptionsTest {
    @get:Rule val temp = TemporaryFolder()
    private val http = HttpClient.newBuilder().connectTimeout(Duration.ofSeconds(5)).build()

    @Test
    fun lanServerEnforcesTwoMemberLimitAndPermanentTtl() {
        val file = SessionFile(temp.root.resolve("host2.json").toPath())
        file.write(Session())
        val desk = Desk(file)
        val server = TogetherLanServer(desk)
        try {
            val started = server.start(
                name = "Two Person Permanent",
                hostNickname = "Host",
                maxMembersLimit = 2,
                roomTtlMode = "permanent",
                initialPreset = "radio",
            )
            assertEquals(2, started.snapshot["maxMembers"]?.jsonPrimitive?.intOrNull)
            assertEquals("permanent", started.snapshot["ttlMode"]?.jsonPrimitive?.content)
            assertEquals(0L, started.snapshot["expiresAtMs"]?.jsonPrimitive?.longOrNull)

            val inviteCode = started.snapshot["invite"]?.jsonObject?.get("inviteCode")?.jsonPrimitive?.content.orEmpty()
            assertTrue(inviteCode.length == 6, "Expected 6-char invite code")

            // 2nd member joins -> 200 OK
            val join2 = postJoin(started.localBaseUrl, inviteCode, "Friend1")
            assertEquals(200, join2.statusCode())

            // 3rd member joins -> 409 Conflict (room full)
            val join3 = postJoin(started.localBaseUrl, inviteCode, "Friend2")
            assertEquals(409, join3.statusCode())
        } finally {
            server.stop()
            desk.close()
        }
    }

    @Test
    fun lanServerSupportsUnlimitedMembersAnd24h7dTtl() {
        val file = SessionFile(temp.root.resolve("host_unlim.json").toPath())
        file.write(Session())
        val desk = Desk(file)
        try {
            for (ttl in listOf("24h", "7d")) {
                val server = TogetherLanServer(desk)
                try {
                    val started = server.start(
                        name = "Unlimited $ttl",
                        hostNickname = "Host",
                        maxMembersLimit = 0,
                        roomTtlMode = ttl,
                        initialPreset = "party",
                    )
                    assertEquals(0, started.snapshot["maxMembers"]?.jsonPrimitive?.intOrNull)
                    assertEquals(ttl, started.snapshot["ttlMode"]?.jsonPrimitive?.content)
                    val expiresAt = started.snapshot["expiresAtMs"]?.jsonPrimitive?.longOrNull ?: 0L
                    assertTrue(expiresAt > System.currentTimeMillis(), "Expected future expiry for $ttl")

                    val inviteCode = started.snapshot["invite"]?.jsonObject?.get("inviteCode")?.jsonPrimitive?.content.orEmpty()
                    assertEquals(200, postJoin(started.localBaseUrl, inviteCode, "GuestA").statusCode())
                    assertEquals(200, postJoin(started.localBaseUrl, inviteCode, "GuestB").statusCode())
                    assertEquals(200, postJoin(started.localBaseUrl, inviteCode, "GuestC").statusCode())
                } finally {
                    server.stop()
                }
            }
        } finally {
            desk.close()
        }
    }

    private fun postJoin(baseUrl: String, code: String, nickname: String): HttpResponse<String> {
        val body = buildJsonObject {
            put("inviteCode", code)
            put("nickname", nickname)
        }.toString()
        val req = HttpRequest.newBuilder(URI("$baseUrl/api/rooms/join"))
            .timeout(Duration.ofSeconds(5))
            .header("Content-Type", "application/json; charset=utf-8")
            .POST(HttpRequest.BodyPublishers.ofString(body, StandardCharsets.UTF_8))
            .build()
        return http.send(req, HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8))
    }
}
