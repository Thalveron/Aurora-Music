package aurora

import java.net.ConnectException
import java.net.UnknownHostException
import java.net.http.HttpTimeoutException
import javax.net.ssl.SSLHandshakeException
import kotlin.test.Test
import kotlin.test.assertTrue
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

class NetErrorTest {
    private fun describe(error: Throwable) = NetError.describe(error)

    @Test
    fun unknownHostMentionsDns() {
        val text = describe(UnknownHostException("demo.invalid"))
        assertTrue(text.contains("解析") || text.contains("DNS"), text)
    }

    @Test
    fun refusedPortIsActionable() {
        val text = describe(ConnectException("Connection refused"))
        assertTrue(text.contains("无法连接") || text.contains("Cannot connect"), text)
    }

    @Test
    fun timeoutIsReported() {
        val text = describe(HttpTimeoutException("request timed out"))
        assertTrue(text.contains("超时") || text.contains("Timed out"), text)
    }

    @Test
    fun tlsProblemsAreExplained() {
        val text = describe(SSLHandshakeException("PKIX path building failed"))
        assertTrue(text.contains("TLS"), text)
    }

    @Test
    fun badCredentialsKeepTheStatusCode() {
        val text = describe(RuntimeException("Jellyfin HTTP 401"))
        assertTrue(text.contains("401"), text)
    }

    @Test
    fun missingSubPathIsExplained() {
        val text = describe(RuntimeException("Jellyfin HTTP 404"))
        assertTrue(text.contains("404"), text)
    }
}
