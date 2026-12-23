package aurora

import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * P-08: a failed connection must always produce text a user can act on, and the HTTP status
 * must survive translation. Unknown statuses fall back to the raw message rather than being
 * replaced by a generic "failed".
 */
class NetErrorStatusMatrixTest {
    private fun describe(message: String) = NetError.describe(RuntimeException(message))

    @Test fun forbiddenAndRateLimitedAreExplained() {
        assertTrue(describe("Jellyfin HTTP 403").contains("403"))
        assertTrue(describe("Jellyfin HTTP 429").contains("429"))
    }

    @Test fun serverErrorsKeepTheDetail() {
        val text = describe("HTTP 500 upstream exploded")
        assertTrue(text.contains("500"), text)
        assertTrue(text.contains("服务器内部错误") || text.contains("Server error"), text)
        assertTrue(describe("HTTP 502").contains("502"))
    }

    @Test fun unknownFailuresKeepTheirMessage() {
        assertEquals("kaboom", describe("kaboom"))
    }

    @Test fun aMissingMessageStillProducesSomething() {
        val text = NetError.describe(RuntimeException())
        assertTrue(text.isNotBlank())
        assertTrue(text.contains("RuntimeException"), text)
    }

    @Test fun everyStatusCodeSurvivesTranslation() {
        listOf("401", "403", "404", "429", "416", "418", "500", "502", "503").forEach { code ->
            val text = describe("HTTP $code")
            assertTrue(text.isNotBlank(), "status $code produced empty text")
            assertTrue(text.contains(code), "status $code must survive translation: $text")
        }
    }

    @Test fun translatedTextIsNeverAStackTrace() {
        listOf("HTTP 401", "HTTP 404", "HTTP 500", "boom").forEach { message ->
            val text = describe(message)
            assertTrue(!text.contains("\tat "), "leaked a stack trace for '$message': $text")
        }
    }
}
