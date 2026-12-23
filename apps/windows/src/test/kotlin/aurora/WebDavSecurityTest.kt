package aurora

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlin.test.Test
import kotlin.test.assertFailsWith
import kotlin.test.assertTrue
import aurora.features.library.*
import aurora.features.servers.*

/** A malicious PROPFIND document must be rejected instead of resolving local entities. */
class WebDavSecurityTest {
    @Test fun redirectDoesNotForwardBasicCredentials() {
        val targetRequests = java.util.concurrent.CopyOnWriteArrayList<String>()
        val target = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        target.createContext("/") { exchange ->
            targetRequests += exchange.requestHeaders.getFirst("Authorization").orEmpty()
            exchange.sendResponseHeaders(204, -1)
            exchange.close()
        }
        target.start()
        val redirect = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        redirect.createContext("/") { exchange ->
            exchange.responseHeaders.add("Location", "http://127.0.0.1:${target.address.port}/steal")
            exchange.sendResponseHeaders(302, -1)
            exchange.close()
        }
        redirect.start()
        try {
            val client = WebDavClient(
                WebDavConfig("http://127.0.0.1:${redirect.address.port}", "listener", "/"),
                "password",
            )
            assertFailsWith<Exception> { client.list("/") }
            // The client is configured with Redirect.NEVER, so the target must never see
            // the Basic credential (or any request at all).
            assertTrue(targetRequests.isEmpty(), "redirect target must not receive the credential")
        } finally {
            redirect.stop(0); target.stop(0)
        }
    }

    @Test fun propfindRejectsDoctypeAndExternalEntities() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val body = """
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE d [<!ENTITY secret SYSTEM "file:///C:/Windows/win.ini">]>
                <d:multistatus xmlns:d="DAV:">
                  <d:response><d:href>/music/&secret;</d:href></d:response>
                </d:multistatus>
            """.trimIndent().toByteArray()
            exchange.sendResponseHeaders(200, body.size.toLong())
            exchange.responseBody.use { it.write(body) }
        }
        server.start()
        try {
            val client = WebDavClient(WebDavConfig("http://127.0.0.1:${server.address.port}", "listener", "/"), "password")
            assertFailsWith<Exception> { client.list("/") }
        } finally {
            server.stop(0)
        }
    }
}
