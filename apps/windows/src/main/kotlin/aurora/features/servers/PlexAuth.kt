package aurora.features.servers

import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.time.Duration
import aurora.core.network.*

/**
 * Plex PIN (OAuth) sign-in: the app shows a short code, the user approves it at
 * https://plex.tv/link, and the server token is then fetched from plex.tv.
 *
 * This is how every official Plex client signs in; it never asks for a password.
 */
internal object PlexAuth {
    private const val CLIENT_ID = "aurora-music-desktop"
    private const val PRODUCT = "Aurora Music"
    private const val VERSION = "1.0.0"

    data class Pin(val id: String, val code: String)

    /** A server advertised by the account, with both of its reachable addresses. */
    data class Server(val name: String, val token: String, val local: String, val public: String)

    private fun http(): HttpClient = sharedHttpNoRedirect

    private fun request(url: String, token: String? = null): HttpRequest.Builder {
        val builder = HttpRequest.newBuilder(URI(url))
            .header("Accept", "application/json")
            .header("X-Plex-Product", PRODUCT)
            .header("X-Plex-Version", VERSION)
            .header("X-Plex-Client-Identifier", CLIENT_ID)
            .timeout(Duration.ofSeconds(20))
        if (token != null) builder.header("X-Plex-Token", token)
        return builder
    }

    /** Starts the handshake and returns the code the user must enter on plex.tv/link. */
    fun createPin(): Pin {
        val response = http().send(
            request("https://plex.tv/api/v2/pins?strong=true").POST(HttpRequest.BodyPublishers.noBody()).build(),
            limitedText(2 * 1024 * 1024),
        )
        check(response.statusCode() in 200..201) { "Plex 授权请求失败：HTTP ${response.statusCode()}" }
        val body = response.body()
        val id = Regex("\"id\"\\s*:\\s*(\\d+)").find(body)?.groupValues?.get(1)
            ?: error("Plex 授权响应缺少 id")
        val code = Regex("\"code\"\\s*:\\s*\"([^\"]+)\"").find(body)?.groupValues?.get(1)
            ?: error("Plex 授权响应缺少 code")
        return Pin(id, code)
    }

    /** Returns the account token once the user approved the code, or null while pending. */
    fun pinToken(id: String): String? {
        val cleanId = id.trim()
        require(cleanId.isNotEmpty() && cleanId.all(Char::isDigit)) { "Invalid Plex PIN id" }
        val response = http().send(
            request("https://plex.tv/api/v2/pins/$cleanId").GET().build(),
            limitedText(2 * 1024 * 1024),
        )
        if (response.statusCode() != 200) return null
        return Regex("\"authToken\"\\s*:\\s*\"([^\"]+)\"").find(response.body())?.groupValues?.get(1)
    }

    /** Link the user has to open in a browser to approve the code. */
    fun linkUrl(code: String): String =
        "https://plex.tv/link?clientID=$CLIENT_ID&code=" + URLEncoder.encode(code, "UTF-8")

    /**
     * Servers owned by this account. Each one carries a token and the addresses Plex reports,
     * which is exactly what the dual-address support needs.
     */
    fun servers(token: String): List<Server> {
        val response = http().send(
            request("https://plex.tv/api/v2/resources?includeHttps=1&includeRelay=0", token).GET().build(),
            limitedText(2 * 1024 * 1024),
        )
        check(response.statusCode() == 200) { "读取 Plex 服务器列表失败：HTTP ${response.statusCode()}" }
        val body = response.body()
        val result = ArrayList<Server>()
        for (chunk in objects(body)) {
            if (!chunk.contains("\"provides\"") || !chunk.contains("server")) continue
            val name = Regex("\"name\"\\s*:\\s*\"([^\"]*)\"").find(chunk)?.groupValues?.get(1).orEmpty().ifBlank { "Plex" }
            val accessToken = Regex("\"accessToken\"\\s*:\\s*\"([^\"]*)\"").find(chunk)?.groupValues?.get(1).orEmpty()
            val uris = Regex("\"uri\"\\s*:\\s*\"([^\"]+)\"").findAll(chunk).map { it.groupValues[1] }.toList()
            if (uris.isEmpty()) continue
            val local = uris.firstOrNull { isPrivate(it) } ?: uris.first()
            val public = uris.firstOrNull { !isPrivate(it) && it != local }.orEmpty()
            result.add(Server(name, accessToken.ifBlank { token }, local, public))
        }
        return result
    }

    private fun isPrivate(uri: String): Boolean {
        val host = runCatching { URI(uri).host ?: "" }.getOrDefault("")
        return host.startsWith("127.") || host.startsWith("10.") || host.startsWith("192.168.") ||
            host == "localhost" || Regex("^172\\.(1[6-9]|2\\d|3[01])\\.").containsMatchIn(host)
    }

    /** Splits a JSON array into its top-level objects, tolerating nesting. */
    private fun objects(body: String): List<String> {
        val result = ArrayList<String>()
        var depth = 0
        var start = -1
        var inString = false
        var escaped = false
        for ((index, ch) in body.withIndex()) {
            if (inString) {
                when {
                    escaped -> escaped = false
                    ch == '\\' -> escaped = true
                    ch == '"' -> inString = false
                }
                continue
            }
            when (ch) {
                '"' -> inString = true
                '{' -> {
                    if (depth == 0) start = index
                    depth++
                }
                '}' -> {
                    depth--
                    if (depth == 0 && start >= 0) {
                        result.add(body.substring(start, index + 1))
                        start = -1
                    }
                }
            }
        }
        return result
    }
}
