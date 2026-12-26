package aurora

import java.io.ByteArrayInputStream
import java.io.IOException
import java.io.InputStream
import java.net.URI
import java.nio.file.Files
import java.security.MessageDigest
import java.util.HexFormat
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import org.junit.Test
import kotlin.test.*
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

class UpdatesTest {
    private val hash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
    private val assets = listOf(
        UpdateAsset("Aurora-Music-0.10.0-windows-x64-setup.exe", UpdatePlatform.WINDOWS, "x64", 3,
            URI("https://github.com/Thalveron/Aurora-Music/releases/download/v0.10.0/setup.exe"), hash),
        UpdateAsset("Aurora-Music-0.10.0-macos-arm64.dmg", UpdatePlatform.MACOS, "arm64", 3,
            URI("https://github.com/Thalveron/Aurora-Music/releases/download/v0.10.0/mac.dmg"), hash),
        UpdateAsset("Aurora-Music-0.10.0-android-arm64-v8a.apk", UpdatePlatform.ANDROID, "arm64", 3,
            URI("https://github.com/Thalveron/Aurora-Music/releases/download/v0.10.0/app.apk"), hash),
    )
    private val release = UpdateRelease("0.10.0", "Notes", URI("https://github.com/Thalveron/Aurora-Music/releases/tag/v0.10.0"), assets)

    private fun manifestJson(
        version: String,
        notes: String,
        assetName: String,
        assetSize: Long,
        sha256: String,
        downloadUrl: String = "https://github.com/Thalveron/Aurora-Music/releases/download/v$version/$assetName",
    ): String =
        """
        {
          "schemaVersion": 1,
          "platform": "windows",
          "enabled": true,
          "status": "active",
          "version": "$version",
          "releaseNotes": "$notes",
          "packages": {
            "x64": {
              "enabled": true,
              "fileName": "$assetName",
              "downloadUrl": "$downloadUrl",
              "sizeBytes": $assetSize,
              "sha256": "$sha256"
            }
          }
        }
        """.trimIndent()

    @Test fun fixedConstantsUrlsAndPlatformSelection() {
        assertEquals("https://aurora.shihao.org", Updates.WEBSITE_URL)
        assertEquals("https://github.com/Thalveron/Aurora-Music", Updates.PROJECT_URL)
        assertEquals("https://github.com/Thalveron/Aurora-Music/issues", Updates.ISSUES_URL)
        assertEquals("https://github.com/Thalveron/Aurora-Music/releases", Updates.RELEASES_URL)
        assertEquals(
            "https://raw.githubusercontent.com/Thalveron/Aurora-Music/main/updates/windows.json",
            Updates.UPDATE_MANIFEST_PRIMARY_URL,
        )
        assertEquals(
            "https://gh-proxy.com/https://raw.githubusercontent.com/Thalveron/Aurora-Music/main/updates/windows.json",
            Updates.UPDATE_MANIFEST_MIRROR_URL,
        )
        assertFalse(Updates.UPDATE_MANIFEST_PRIMARY_URL.contains("/blob/"))
        assertFalse(Updates.UPDATE_MANIFEST_MIRROR_URL.contains("/blob/"))

        val directDl = URI("https://github.com/Thalveron/Aurora-Music/releases/download/v0.5.0/setup.exe")
        assertTrue(Updates.isTrustedReleaseUrl(directDl))
        assertEquals(
            URI("https://gh-proxy.com/https://github.com/Thalveron/Aurora-Music/releases/download/v0.5.0/setup.exe"),
            Updates.mirrorDownloadUrl(directDl),
        )
        // Must reject /releases web page and /blob/ URLs
        assertFalse(Updates.isTrustedReleaseUrl(URI("https://github.com/Thalveron/Aurora-Music/releases")))
        assertFalse(Updates.isTrustedReleaseUrl(URI("https://github.com/Thalveron/Aurora-Music/blob/main/updates/windows.json")))
        assertFails { Updates.mirrorDownloadUrl(URI("https://github.com/Thalveron/Aurora-Music/releases")) }

        assertEquals("0.10.0", Updates.normalizeVersion("v0.10.0"))
        assertTrue(Updates.isNewer("0.10.0", "0.3.1"))
        assertFalse(Updates.isNewer("0.10.0", "0.10.0"))
        assertFalse(Updates.isNewer("0.9.9", "1.0.0"))
        assertEquals(UpdatePlatform.WINDOWS, Updates.pickAsset(release, UpdatePlatform.WINDOWS, "x64")?.platform)
        assertEquals(UpdatePlatform.MACOS, Updates.pickAsset(release, UpdatePlatform.MACOS, "arm64")?.platform)
        assertEquals(UpdatePlatform.ANDROID, Updates.pickAsset(release, UpdatePlatform.ANDROID, "arm64")?.platform)
        assertNull(Updates.pickAsset(release, UpdatePlatform.WINDOWS, "arm64"))
    }

    @Test fun manifestCheckStaysPinnedToOfficialGithubHostsAndRejectsMirror() {
        val json = manifestJson("0.5.1", "Official only", "Aurora-Music-0.5.1-windows-x64-setup.exe", 3, hash)
        val seenHosts = CopyOnWriteArrayList<String>()
        val result = Updates.check(
            installedVersion = "0.5.0",
            platform = UpdatePlatform.WINDOWS,
            arch = "x64",
        ) { uri, _, _ ->
            seenHosts += uri.host.orEmpty()
            UpdateHttpResponse(200, uri, ByteArrayInputStream(json.toByteArray()), "application/json")
        }
        val available = assertIs<UpdateCheck.Available>(result)
        assertEquals("0.5.1", available.release.version)
        assertEquals(UpdateRoute.DIRECT, available.route)
        assertEquals(listOf("raw.githubusercontent.com"), seenHosts.toList())

        // When primary GitHub Raw fails, fall back to official api.github.com raw manifest endpoint.
        val fallbackHosts = CopyOnWriteArrayList<String>()
        val fallbackResult = Updates.check(
            installedVersion = "0.5.0",
            platform = UpdatePlatform.WINDOWS,
            arch = "x64",
        ) { uri, accept, _ ->
            fallbackHosts += uri.host.orEmpty()
            if (uri.host == "raw.githubusercontent.com") {
                throw IOException("Primary raw timed out")
            }
            assertEquals("api.github.com", uri.host)
            assertEquals("application/vnd.github.raw+json", accept)
            UpdateHttpResponse(200, uri, ByteArrayInputStream(json.toByteArray()), "application/vnd.github.raw+json")
        }
        val fallbackAvail = assertIs<UpdateCheck.Available>(fallbackResult)
        assertEquals("0.5.1", fallbackAvail.release.version)
        assertEquals(UpdateRoute.DIRECT, fallbackAvail.route)
        assertEquals(listOf("raw.githubusercontent.com", "api.github.com"), fallbackHosts.toList())

        // If both primary (1st try) and api.github.com fail transiently, retry primary once and recover.
        val retryCalls = AtomicInteger(0)
        val retryResult = Updates.check(
            installedVersion = "0.5.0",
            platform = UpdatePlatform.WINDOWS,
            arch = "x64",
        ) { uri, _, _ ->
            val call = retryCalls.incrementAndGet()
            if (call <= 2) throw IOException("Transient failure #$call")
            assertEquals("raw.githubusercontent.com", uri.host)
            UpdateHttpResponse(200, uri, ByteArrayInputStream(json.toByteArray()), "application/json")
        }
        assertIs<UpdateCheck.Available>(retryResult)
        assertEquals(3, retryCalls.get())

        // Official failure must NEVER fall back to third-party gh-proxy.com for checksum manifest.
        val failedHosts = CopyOnWriteArrayList<String>()
        val failResult = Updates.check(
            installedVersion = "0.5.0",
            platform = UpdatePlatform.WINDOWS,
            arch = "x64",
        ) { uri, _, _ ->
            failedHosts += uri.host.orEmpty()
            assertTrue(uri.host in setOf("raw.githubusercontent.com", "api.github.com"), "Unexpected host: ${uri.host}")
            throw IOException("Direct connection timed out")
        }
        assertIs<UpdateCheck.NetworkError>(failResult)
        assertEquals(listOf("raw.githubusercontent.com", "api.github.com", "raw.githubusercontent.com"), failedHosts.toList())

        // Path traversal in release URL must be rejected.
        assertFalse(Updates.isTrustedReleaseUrl(URI("https://github.com/Thalveron/Aurora-Music/releases/download/../../evil/repo/setup.exe")))
        assertFalse(Updates.isTrustedReleaseUrl(URI("https://github.com/Thalveron/Aurora-Music/releases/download/%2e%2e/evil/setup.exe")))
    }

    @Test fun rejectsHtmlErrorPageAndUntrustedRedirectOnManifestCheck() {
        val htmlError = "<!DOCTYPE html><html><body>502 Bad Gateway</body></html>"

        val htmlFail = Updates.check(
            installedVersion = "0.4.461",
            platform = UpdatePlatform.WINDOWS,
            arch = "x64",
        ) { uri, _, _ ->
            UpdateHttpResponse(200, uri, ByteArrayInputStream(htmlError.toByteArray()), "text/html")
        }
        assertIs<UpdateCheck.NetworkError>(htmlFail)

        val validJson = manifestJson("0.5.1", "Valid", "Aurora-Music-0.5.1-windows-x64-setup.exe", 3, hash)
        val redirectFail = Updates.check(
            installedVersion = "0.4.461",
            platform = UpdatePlatform.WINDOWS,
            arch = "x64",
        ) { _, _, _ ->
            UpdateHttpResponse(
                200,
                URI("https://gh-proxy.com/evil/windows.json"),
                ByteArrayInputStream(validJson.toByteArray()),
                "application/json",
            )
        }
        assertIs<UpdateCheck.NetworkError>(redirectFail)
    }

    @Test fun downloadSeamlessFallbackWhenFirstRouteBreaksMidStream() {
        val payload = ByteArray(160_000) { (it % 251).toByte() }
        val payloadHash = HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(payload))
        val assetName = "Aurora-Music-0.5.0-windows-x64-setup.exe"
        val asset = UpdateAsset(
            name = assetName,
            platform = UpdatePlatform.WINDOWS,
            arch = "x64",
            bytes = payload.size.toLong(),
            url = URI("https://github.com/Thalveron/Aurora-Music/releases/download/v0.5.0/$assetName"),
            sha256 = payloadHash,
        )

        val seenRoutes = CopyOnWriteArrayList<UpdateRoute>()
        val progressEvents = CopyOnWriteArrayList<Pair<Long, Long>>()
        val fetchCalls = AtomicInteger(0)

        val downloaded = Updates.download(
            asset = asset,
            onProgress = { dl, total, route ->
                seenRoutes += route
                progressEvents += dl to total
            },
            isCancelled = { false },
            directGraceMs = 100L,
            probe = { _, route, _ -> route == UpdateRoute.DIRECT },
        ) { uri, _, _ ->
            fetchCalls.incrementAndGet()
            if (uri.host == "github.com") {
                // Simulate mid-stream disconnect after 40 KB
                val brokenStream = object : InputStream() {
                    private var pos = 0
                    override fun read(): Int = -1
                    override fun read(b: ByteArray, off: Int, len: Int): Int {
                        if (pos >= 40_000) throw IOException("Connection reset by peer")
                        val chunk = minOf(len, 20_000)
                        System.arraycopy(payload, pos, b, off, chunk)
                        pos += chunk
                        return chunk
                    }
                }
                UpdateHttpResponse(
                    statusCode = 200,
                    finalUri = URI("https://release-assets.githubusercontent.com/$assetName"),
                    body = brokenStream,
                    contentType = "application/octet-stream",
                )
            } else {
                assertEquals("gh-proxy.com", uri.host)
                UpdateHttpResponse(
                    statusCode = 200,
                    finalUri = uri,
                    body = ByteArrayInputStream(payload),
                    contentType = "application/octet-stream",
                )
            }
        }

        try {
            assertEquals(2, fetchCalls.get())
            assertTrue(UpdateRoute.DIRECT in seenRoutes)
            assertTrue(UpdateRoute.MIRROR in seenRoutes)
            assertEquals(UpdateRoute.MIRROR, seenRoutes.last())
            assertTrue(Files.isRegularFile(downloaded))
            assertEquals(payload.size.toLong(), Files.size(downloaded))
            assertEquals(payload.size.toLong() to payload.size.toLong(), progressEvents.last())
        } finally {
            Files.deleteIfExists(downloaded)
        }
    }

    @Test fun sha256VerificationPassesValidAndDeletesTamperedPayload() {
        val asset = assets.first()
        val tmp = Files.createTempFile("aurora-test-", ".bin")
        try {
            Updates.verify("abc".byteInputStream(), tmp, asset)
            assertEquals("abc", Files.readString(tmp))
            assertFailsWith<IOException> { Updates.verify("ab".byteInputStream(), tmp, asset) }
            assertFailsWith<UpdateChecksumException> { Updates.verify("abd".byteInputStream(), tmp, asset) }
            assertFailsWith<UpdateChecksumException> { Updates.verify("abcd".byteInputStream(), tmp, asset) }
        } finally {
            Files.deleteIfExists(tmp)
        }

        // Full download flow must reject tampered payload on both routes and never return a file
        assertFailsWith<UpdateChecksumException> {
            Updates.download(
                asset = asset,
                probe = { _, _, _ -> true },
            ) { uri, _, _ ->
                UpdateHttpResponse(
                    statusCode = 200,
                    finalUri = if (uri.host == "gh-proxy.com") uri else URI("https://objects.githubusercontent.com/setup.exe"),
                    body = ByteArrayInputStream("abd".toByteArray()),
                    contentType = "application/octet-stream",
                )
            }
        }
    }

    @Test fun mockCheckUpToDateAndCancelDownloadMidStream() {
        val json = manifestJson("0.4.461", "Current release", "Aurora-Music-0.4.461-windows-x64-setup.exe", 3, hash)
        val upToDate = assertIs<UpdateCheck.UpToDate>(
            Updates.check(
                installedVersion = "0.4.461",
                platform = UpdatePlatform.WINDOWS,
                arch = "x64",
            ) { uri, _, _ ->
                UpdateHttpResponse(200, uri, ByteArrayInputStream(json.toByteArray()), "application/json")
            },
        )
        assertEquals("0.4.461", upToDate.release.version)

        val payload = ByteArray(200_000) { (it % 199).toByte() }
        val payloadHash = HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(payload))
        val asset = UpdateAsset(
            name = "Aurora-Music-0.5.0-windows-x64-setup.exe",
            platform = UpdatePlatform.WINDOWS,
            arch = "x64",
            bytes = payload.size.toLong(),
            url = URI("https://github.com/Thalveron/Aurora-Music/releases/download/v0.5.0/Aurora-Music-0.5.0-windows-x64-setup.exe"),
            sha256 = payloadHash,
        )
        val cancelled = AtomicBoolean(false)
        val fetchCount = AtomicInteger(0)
        assertFailsWith<UpdateCancelledException> {
            Updates.download(
                asset = asset,
                onProgress = { downloaded, _, _ ->
                    if (downloaded > 0) cancelled.set(true)
                },
                isCancelled = { cancelled.get() },
                probe = { _, _, _ -> true },
            ) { _, _, _ ->
                fetchCount.incrementAndGet()
                UpdateHttpResponse(
                    statusCode = 200,
                    finalUri = URI("https://objects.githubusercontent.com/setup.exe"),
                    body = ByteArrayInputStream(payload),
                    contentType = "application/octet-stream",
                )
            }
        }
        assertTrue(cancelled.get())
        assertEquals(1, fetchCount.get(), "Cancelled download must not fallback to backup route")
    }
}
