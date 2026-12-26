package aurora.core.app

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import java.io.IOException
import java.io.InputStream
import java.net.Proxy
import java.net.ProxySelector
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.net.http.HttpTimeoutException
import java.nio.file.Files
import java.nio.file.Path
import java.security.MessageDigest
import java.time.Duration
import java.util.HexFormat
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

internal enum class UpdatePlatform { WINDOWS, MACOS, ANDROID, ANDROID_TV }

internal enum class UpdateRoute(val code: String) {
    DIRECT("direct"),
    MIRROR("mirror"),
}

internal data class UpdateAsset(
    val name: String,
    val platform: UpdatePlatform,
    val arch: String,
    val bytes: Long,
    val url: URI,
    val sha256: String,
)

internal data class UpdateRelease(
    val version: String,
    val notes: String,
    val page: URI,
    val assets: List<UpdateAsset>,
)

internal sealed interface UpdateCheck {
    data object NoRelease : UpdateCheck
    data object RateLimited : UpdateCheck
    data class NetworkError(val message: String) : UpdateCheck
    data class UpToDate(val release: UpdateRelease, val route: UpdateRoute = UpdateRoute.DIRECT) : UpdateCheck
    data class NoAsset(val release: UpdateRelease, val platform: UpdatePlatform, val arch: String) : UpdateCheck
    data class MissingChecksum(val release: UpdateRelease, val asset: UpdateAsset) : UpdateCheck
    data class Available(
        val release: UpdateRelease,
        val asset: UpdateAsset,
        val route: UpdateRoute = UpdateRoute.DIRECT,
    ) : UpdateCheck
}

internal data class UpdateHttpResponse(
    val statusCode: Int,
    val finalUri: URI,
    val body: InputStream,
    val contentType: String = "",
)

internal class UpdateCancelledException(message: String) : RuntimeException(message)

internal class UpdateChecksumException(message: String) : RuntimeException(message)

/**
 * Dual-route updater (GitHub Official Direct + gh-proxy.com Accelerated Mirror).
 * All URLs are centralized here so no third-party or /blob/ webpage URLs can be injected.
 * Assets must pass strict SHA-256 integrity verification before installation is permitted.
 */
internal object Updates {
    private const val OWNER = "Thalveron"
    private const val REPO = "Aurora-Music"
    const val WEBSITE_URL = "https://aurora.shihao.org"
    const val PROJECT_URL = "https://github.com/$OWNER/$REPO"
    const val ISSUES_URL = "$PROJECT_URL/issues"
    const val RELEASES_URL = "$PROJECT_URL/releases"
    const val GH_PROXY_PREFIX = "https://gh-proxy.com/"
    const val UPDATE_MANIFEST_PRIMARY_URL =
        "https://raw.githubusercontent.com/$OWNER/$REPO/main/updates/windows.json"
    const val UPDATE_MANIFEST_API_URL =
        "https://api.github.com/repos/$OWNER/$REPO/contents/updates/windows.json"
    const val UPDATE_MANIFEST_MIRROR_URL = "$GH_PROXY_PREFIX$UPDATE_MANIFEST_PRIMARY_URL"

    val pageUri: URI get() = URI(PROJECT_URL)

    internal val CHECK_TIMEOUT: Duration = Duration.ofMillis(8000)
    internal val PROBE_TIMEOUT: Duration = Duration.ofMillis(4500)
    internal val DOWNLOAD_TIMEOUT: Duration = Duration.ofMinutes(5)
    internal const val DEFAULT_DIRECT_GRACE_MS: Long = 250L

    private val trustedDirectHosts = setOf(
        "github.com",
        "api.github.com",
        "raw.githubusercontent.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
    )
    private val trustedMirrorHosts = trustedDirectHosts + "gh-proxy.com"
    internal const val MAX_UPDATE_BYTES = 250L * 1024L * 1024L

    private val probePool: ExecutorService = Executors.newCachedThreadPool { runnable ->
        Thread(runnable, "aurora-update-probe").apply { isDaemon = true }
    }

    val version: String get() = checkNotNull(javaClass.`package`.implementationVersion) {
        tr("请从正式发布包启动更新", "Start the update from a signed release build")
    }

    val currentPlatform: UpdatePlatform
        get() {
            val declared = System.getProperty("aurora.platform").orEmpty().lowercase()
            if (declared == "androidtv" || declared == "android_tv" || declared == "tv") return UpdatePlatform.ANDROID_TV
            val os = System.getProperty("os.name").orEmpty().lowercase()
            return when {
                os.contains("windows") -> UpdatePlatform.WINDOWS
                os.contains("mac") || os.contains("darwin") -> UpdatePlatform.MACOS
                os.contains("android") -> if (System.getProperty("aurora.tv") == "true") UpdatePlatform.ANDROID_TV else UpdatePlatform.ANDROID
                else -> UpdatePlatform.WINDOWS
            }
        }

    val currentArch: String
        get() = normalizeArch(System.getProperty("os.arch").orEmpty())

    private fun hasActiveSystemProxy(uri: URI): Boolean = runCatching {
        ProxySelector.getDefault()?.select(uri)?.any { it.type() != Proxy.Type.DIRECT } == true
    }.getOrDefault(false)

    private fun sendUpdateRequest(client: HttpClient, uri: URI, accept: String, timeout: Duration): UpdateHttpResponse {
        val builder = HttpRequest.newBuilder(uri)
            .header("Accept", accept)
            .header("User-Agent", "Aurora-Music-Updater")
            .header("Cache-Control", "no-cache")
            .timeout(timeout)
            .GET()
        if (uri.host.equals("api.github.com", ignoreCase = true)) {
            builder.header("X-GitHub-Api-Version", "2022-11-28")
        }
        val resp: HttpResponse<InputStream> = client.send(builder.build(), HttpResponse.BodyHandlers.ofInputStream())
        val contentType = resp.headers().firstValue("Content-Type").orElse("")
        return UpdateHttpResponse(resp.statusCode(), resp.uri(), resp.body(), contentType)
    }

    private fun defaultFetch(uri: URI, accept: String, timeout: Duration): UpdateHttpResponse =
        try {
            sendUpdateRequest(updateHttpClient, uri, accept, timeout)
        } catch (e: IOException) {
            if (!hasActiveSystemProxy(uri)) throw e
            DiagLogger.warn(
                "Updates.fetch",
                "System proxy request failed for ${uri.host}; retrying direct: ${e.javaClass.simpleName}: ${e.message}",
            )
            sendUpdateRequest(updateHttpDirectClient, uri, accept, timeout)
        }

    private fun defaultProbe(uri: URI, route: UpdateRoute, timeout: Duration): Boolean {
        fun tryRequest(client: HttpClient, useRangeGet: Boolean): Int {
            val builder = HttpRequest.newBuilder(uri)
                .header("User-Agent", "Aurora-Music-Updater")
                .header("Cache-Control", "no-cache")
                .timeout(timeout)
            val req = if (useRangeGet) {
                builder.header("Range", "bytes=0-0").GET().build()
            } else {
                builder.method("HEAD", HttpRequest.BodyPublishers.noBody()).build()
            }
            val resp = client.send(req, HttpResponse.BodyHandlers.discarding())
            val ct = resp.headers().firstValue("Content-Type").orElse("").lowercase()
            if (ct.contains("text/html")) return 406
            if (!isTrustedFinalHost(resp.uri().host, route)) return 403
            return resp.statusCode()
        }
        fun probeWith(client: HttpClient): Boolean {
            val headStatus = tryRequest(client, useRangeGet = false)
            if (headStatus == 200 || headStatus == 206) return true
            if (headStatus == 405 || headStatus == 501 || headStatus == 400) {
                val rangeStatus = tryRequest(client, useRangeGet = true)
                return rangeStatus == 200 || rangeStatus == 206
            }
            return false
        }
        return try {
            probeWith(updateHttpClient)
        } catch (_: Exception) {
            if (!hasActiveSystemProxy(uri)) return false
            try {
                probeWith(updateHttpDirectClient)
            } catch (_: Exception) {
                false
            }
        }
    }

    private fun normalizeArch(raw: String): String = when (raw.lowercase()) {
        "amd64", "x86_64", "x64" -> "x64"
        "aarch64", "arm64" -> "arm64"
        "x86", "i386", "i686" -> "x86"
        "arm", "armv7", "armeabi-v7a" -> "armv7"
        else -> raw.lowercase()
    }

    internal fun normalizeVersion(tag: String): String {
        val value = tag.trim().removePrefix("v").removePrefix("V")
        require(value.matches(Regex("""(?:0|[1-9]\d{0,3})(?:\.(?:0|[1-9]\d{0,3})){2}"""))) {
            tf("无效的发布版本：%s", "Invalid release version: %s", tag)
        }
        return value
    }

    private fun parts(v: String): List<Int> = normalizeVersion(v).split(".").map(String::toInt)

    internal fun isNewer(remote: String, installed: String): Boolean =
        parts(remote).zip(parts(installed)).firstOrNull { it.first != it.second }?.let { it.first > it.second } == true

    internal fun isTrustedReleaseUrl(uri: URI): Boolean {
        if (uri.scheme != "https" || uri.host != "github.com") return false
        if (uri.userInfo != null || uri.rawQuery != null || uri.rawFragment != null) return false
        val rawPath = uri.rawPath.orEmpty()
        if (rawPath.contains("..") || rawPath.contains("%2e", ignoreCase = true)) return false
        val normalizedPath = uri.normalize().path.orEmpty()
        return normalizedPath.startsWith("/$OWNER/$REPO/releases/download/") &&
            !normalizedPath.contains("/blob/")
    }

    internal fun mirrorDownloadUrl(directUrl: URI): URI {
        require(isTrustedReleaseUrl(directUrl)) {
            tr("更新资源不是来自固定的 GitHub Releases 仓库", "Update resource is not from the trusted GitHub Releases repository")
        }
        return URI("$GH_PROXY_PREFIX$directUrl")
    }

    internal fun isTrustedFinalHost(host: String?, route: UpdateRoute): Boolean {
        val h = host?.lowercase().orEmpty()
        return when (route) {
            UpdateRoute.DIRECT -> h in trustedDirectHosts
            UpdateRoute.MIRROR -> h in trustedMirrorHosts
        }
    }

    private fun matchesArch(assetArch: String, wanted: String): Boolean =
        assetArch == "universal" || assetArch == wanted

    internal fun pickAsset(release: UpdateRelease, platform: UpdatePlatform, arch: String): UpdateAsset? {
        val candidates = release.assets.filter { it.platform == platform }.filter { matchesArch(it.arch, arch) }
        return when (platform) {
            UpdatePlatform.WINDOWS -> candidates.sortedByDescending {
                it.name.contains("setup", true)
            }.firstOrNull()
            UpdatePlatform.MACOS -> candidates.sortedByDescending { it.name.endsWith(".dmg", true) }.firstOrNull()
            UpdatePlatform.ANDROID, UpdatePlatform.ANDROID_TV -> candidates.sortedByDescending {
                it.arch == arch
            }.firstOrNull()
        }
    }

    private fun readSmall(response: UpdateHttpResponse): String = response.body.use { input ->
        val bytes = input.readNBytes(2 * 1024 * 1024 + 1)
        check(bytes.size <= 2 * 1024 * 1024) { tr("更新清单响应过大", "Update manifest response is too large") }
        bytes.decodeToString()
    }

    private fun parseManifest(
        rawBody: String,
        installedVersion: String?,
        platform: UpdatePlatform,
        arch: String,
        route: UpdateRoute,
    ): UpdateCheck {
        val trimmed = rawBody.trimStart()
        if (!trimmed.startsWith("{")) {
            throw IOException("Invalid update manifest (non-JSON response)")
        }
        val root = Json.parseToJsonElement(trimmed).jsonObject
        val enabled = root["enabled"]?.jsonPrimitive?.booleanOrNull ?: true
        if (!enabled) return UpdateCheck.NoRelease

        val rawVersion = root["version"]?.jsonPrimitive?.contentOrNull.orEmpty().trim()
        if (rawVersion.isBlank()) throw IOException("Update manifest missing version")
        val remoteVersion = normalizeVersion(rawVersion)

        val notes = root["releaseNotes"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val page = URI(RELEASES_URL)

        val assets = mutableListOf<UpdateAsset>()
        val packagesObj = root["packages"] as? JsonObject
        if (packagesObj != null) {
            for ((pkgArch, node) in packagesObj) {
                val obj = node as? JsonObject ?: continue
                if (obj["enabled"]?.jsonPrimitive?.booleanOrNull == false) continue
                val urlStr = obj["downloadUrl"]?.jsonPrimitive?.contentOrNull.orEmpty().trim()
                if (urlStr.isBlank()) continue
                val uri = runCatching { URI(urlStr) }.getOrNull() ?: continue
                if (!isTrustedReleaseUrl(uri)) continue
                val fileName = obj["fileName"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank {
                    uri.path.substringAfterLast('/')
                }
                val sizeBytes = obj["sizeBytes"]?.jsonPrimitive?.longOrNull ?: 0L
                val sha256 = obj["sha256"]?.jsonPrimitive?.contentOrNull.orEmpty().trim().lowercase()
                assets += UpdateAsset(
                    name = fileName,
                    platform = platform,
                    arch = normalizeArch(pkgArch),
                    bytes = sizeBytes,
                    url = uri,
                    sha256 = sha256,
                )
            }
        } else {
            val urlStr = root["downloadUrl"]?.jsonPrimitive?.contentOrNull.orEmpty().trim()
            val uri = runCatching { URI(urlStr) }.getOrNull()
            if (uri != null && isTrustedReleaseUrl(uri)) {
                val fileName = root["fileName"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank {
                    uri.path.substringAfterLast('/')
                }
                val sizeBytes = root["sizeBytes"]?.jsonPrimitive?.longOrNull ?: 0L
                val sha256 = root["sha256"]?.jsonPrimitive?.contentOrNull.orEmpty().trim().lowercase()
                assets += UpdateAsset(
                    name = fileName,
                    platform = platform,
                    arch = arch,
                    bytes = sizeBytes,
                    url = uri,
                    sha256 = sha256,
                )
            }
        }

        if (assets.isEmpty()) {
            throw IOException("Update manifest missing valid downloadUrl")
        }

        val release = UpdateRelease(remoteVersion, notes, page, assets)
        if (!installedVersion.isNullOrBlank()) {
            val normalizedInstalled = runCatching { normalizeVersion(installedVersion) }.getOrNull()
            if (normalizedInstalled != null && !isNewer(remoteVersion, normalizedInstalled)) {
                return UpdateCheck.UpToDate(release, route)
            }
        }
        val asset = pickAsset(release, platform, arch)
            ?: return UpdateCheck.NoAsset(release, platform, arch)
        if (!asset.sha256.matches(Regex("[0-9a-fA-F]{64}"))) {
            return UpdateCheck.MissingChecksum(release, asset)
        }
        return UpdateCheck.Available(release, asset, route)
    }

    private sealed interface RouteAttempt<out T> {
        data class Ok<T>(val route: UpdateRoute, val value: T) : RouteAttempt<T>
        data class Err(val route: UpdateRoute, val error: String) : RouteAttempt<Nothing>
    }

    /**
     * Race DIRECT and MIRROR concurrently.
     * - If DIRECT succeeds first: return DIRECT immediately.
     * - If MIRROR succeeds first: wait up to [directGraceMs] for DIRECT; if DIRECT succeeds within
     *   the grace window (both routes are fast), prefer DIRECT, otherwise return MIRROR.
     * - Only return failure if both routes fail.
     */
    private fun <T> raceDualRoute(
        directTask: () -> T,
        mirrorTask: () -> T,
        directGraceMs: Long = DEFAULT_DIRECT_GRACE_MS,
    ): RouteAttempt<T> {
        val lock = Object()
        var directResult: RouteAttempt<T>? = null
        var mirrorResult: RouteAttempt<T>? = null
        val remaining = AtomicInteger(2)

        fun launch(route: UpdateRoute, task: () -> T): CompletableFuture<Void> =
            CompletableFuture.runAsync({
                val outcome: RouteAttempt<T> = try {
                    RouteAttempt.Ok(route, task())
                } catch (e: Exception) {
                    RouteAttempt.Err(route, e.localizedMessage ?: e.javaClass.simpleName)
                }
                synchronized(lock) {
                    if (route == UpdateRoute.DIRECT) directResult = outcome else mirrorResult = outcome
                    remaining.decrementAndGet()
                    lock.notifyAll()
                }
            }, probePool)

        val directFuture = launch(UpdateRoute.DIRECT, directTask)
        val mirrorFuture = launch(UpdateRoute.MIRROR, mirrorTask)

        var mirrorWonAt = 0L
        synchronized(lock) {
            while (true) {
                val d = directResult
                val m = mirrorResult
                if (d is RouteAttempt.Ok) {
                    mirrorFuture.cancel(true)
                    return d
                }
                if (m is RouteAttempt.Ok) {
                    if (d != null) return m
                    if (directGraceMs <= 0L) {
                        directFuture.cancel(true)
                        return m
                    }
                    val now = System.currentTimeMillis()
                    if (mirrorWonAt == 0L) mirrorWonAt = now
                    val elapsed = now - mirrorWonAt
                    if (elapsed >= directGraceMs) {
                        directFuture.cancel(true)
                        return m
                    }
                    lock.wait((directGraceMs - elapsed).coerceAtLeast(1L))
                    continue
                }
                if (remaining.get() <= 0) {
                    val dErr = (d as? RouteAttempt.Err)?.error.orEmpty()
                    val mErr = (m as? RouteAttempt.Err)?.error.orEmpty()
                    val combined = listOf(dErr, mErr).filter { it.isNotBlank() }.distinct().joinToString(" / ")
                    return RouteAttempt.Err(
                        UpdateRoute.DIRECT,
                        combined.ifBlank { tr("网络连接失败", "Network connection failed") },
                    )
                }
                lock.wait(100L)
            }
        }
    }

    fun check(): UpdateCheck = check(
        installedVersion = runCatching { this.version }.getOrNull(),
        platform = currentPlatform,
        arch = currentArch,
        fetch = ::defaultFetch,
    )

    private fun summarizeCheckError(e: Exception): String = when (e) {
        is HttpTimeoutException, is java.net.SocketTimeoutException ->
            tr("请求超时", "Request timed out")
        is java.net.UnknownHostException -> "DNS"
        is javax.net.ssl.SSLException -> "TLS"
        is java.net.ConnectException -> "Connection refused"
        else -> {
            val msg = e.localizedMessage?.trim().orEmpty()
            if (msg.isNotBlank()) msg.take(80) else e.javaClass.simpleName
        }
    }

    internal fun check(
        installedVersion: String?,
        platform: UpdatePlatform = currentPlatform,
        arch: String = currentArch,
        directGraceMs: Long = DEFAULT_DIRECT_GRACE_MS,
        fetch: (URI, String, Duration) -> UpdateHttpResponse = ::defaultFetch,
    ): UpdateCheck {
        // Security (SEC-H1): Always fetch the authoritative SHA-256 manifest strictly from
        // official first-party GitHub hosts (raw.githubusercontent.com -> api.github.com ->
        // retry raw.githubusercontent.com). Never trust a third-party mirror (gh-proxy.com)
        // to supply both the checksum manifest and the mirrored binary.
        val _unusedGrace = directGraceMs
        if (_unusedGrace < -1L) return UpdateCheck.NoRelease

        val primaryUri = URI(UPDATE_MANIFEST_PRIMARY_URL)
        val apiUri = URI(UPDATE_MANIFEST_API_URL)
        val attempts = listOf(
            primaryUri to "application/json",
            apiUri to "application/vnd.github.raw+json",
            primaryUri to "application/json",
        )

        var lastError = tr("网络连接失败", "Network connection failed")
        var sawUntrustedRedirect = false
        for ((idx, target) in attempts.withIndex()) {
            val (uri, accept) = target
            val attemptNo = idx + 1
            // Do not waste a third retry on primary if an untrusted redirect already happened on both hosts.
            if (idx == 2 && sawUntrustedRedirect) break
            val t0 = System.currentTimeMillis()
            try {
                val response = fetch(uri, accept, CHECK_TIMEOUT)
                val elapsedMs = System.currentTimeMillis() - t0
                if (response.statusCode != 200) {
                    response.body.close()
                    lastError = "HTTP ${response.statusCode}"
                    DiagLogger.warn(
                        "Updates.check",
                        "Official manifest attempt $attemptNo/${attempts.size} failed host=${uri.host} status=${response.statusCode} elapsed=${elapsedMs}ms",
                    )
                    continue
                }
                if (response.contentType.lowercase().contains("text/html")) {
                    response.body.close()
                    lastError = "Unexpected HTML response"
                    DiagLogger.warn(
                        "Updates.check",
                        "Official manifest attempt $attemptNo/${attempts.size} returned HTML host=${uri.host} ct=${response.contentType} elapsed=${elapsedMs}ms",
                    )
                    continue
                }
                if (!response.finalUri.scheme.equals("https", ignoreCase = true) ||
                    !isTrustedFinalHost(response.finalUri.host, UpdateRoute.DIRECT)
                ) {
                    response.body.close()
                    sawUntrustedRedirect = true
                    lastError = tf(
                        "更新清单被重定向到不可信来源：%s",
                        "Update manifest redirected to an untrusted source: %s",
                        response.finalUri.host.orEmpty(),
                    )
                    DiagLogger.warn(
                        "Updates.check",
                        "Official manifest attempt $attemptNo/${attempts.size} untrusted redirect from=${uri.host} to=${response.finalUri.host} elapsed=${elapsedMs}ms",
                    )
                    continue
                }
                val body = readSmall(response)
                return parseManifest(body, installedVersion, platform, arch, UpdateRoute.DIRECT)
            } catch (e: Exception) {
                val elapsedMs = System.currentTimeMillis() - t0
                lastError = summarizeCheckError(e)
                DiagLogger.warn(
                    "Updates.check",
                    "Official manifest attempt $attemptNo/${attempts.size} exception host=${uri.host} elapsed=${elapsedMs}ms: ${e.javaClass.simpleName}: ${e.message}",
                )
            }
        }
        return UpdateCheck.NetworkError(lastError)
    }

    internal fun probeDownloadRoute(
        directUrl: URI,
        directGraceMs: Long = DEFAULT_DIRECT_GRACE_MS,
        probe: (URI, UpdateRoute, Duration) -> Boolean = ::defaultProbe,
    ): UpdateRoute {
        val mirrorUrl = mirrorDownloadUrl(directUrl)
        val raced = raceDualRoute(
            directTask = {
                if (!probe(directUrl, UpdateRoute.DIRECT, PROBE_TIMEOUT)) throw IOException("direct probe failed")
                UpdateRoute.DIRECT
            },
            mirrorTask = {
                if (!probe(mirrorUrl, UpdateRoute.MIRROR, PROBE_TIMEOUT)) throw IOException("mirror probe failed")
                UpdateRoute.MIRROR
            },
            directGraceMs = directGraceMs,
        )
        return when (raced) {
            is RouteAttempt.Ok -> raced.value
            is RouteAttempt.Err -> UpdateRoute.DIRECT
        }
    }

    fun verify(
        input: InputStream,
        file: Path,
        asset: UpdateAsset,
        onProgress: (Long, Long) -> Unit = { _, _ -> },
        isCancelled: () -> Boolean = { false },
    ) {
        val digest = MessageDigest.getInstance("SHA-256")
        var total = 0L
        var lastEmit = 0L
        Files.newOutputStream(file).use { out ->
            val buffer = ByteArray(65536)
            while (true) {
                if (isCancelled()) {
                    throw UpdateCancelledException(tr("已取消下载", "Download cancelled"))
                }
                val n = input.read(buffer)
                if (n == -1) break
                total += n
                if (total > MAX_UPDATE_BYTES || (asset.bytes > 0 && total > asset.bytes)) {
                    throw UpdateChecksumException(tr("更新包超出发布大小", "Update package exceeds the release size"))
                }
                digest.update(buffer, 0, n)
                out.write(buffer, 0, n)
                val now = System.currentTimeMillis()
                if (now - lastEmit >= 100L || (asset.bytes > 0 && total == asset.bytes)) {
                    lastEmit = now
                    onProgress(total, asset.bytes)
                }
            }
        }
        if (isCancelled()) {
            throw UpdateCancelledException(tr("已取消下载", "Download cancelled"))
        }
        if (asset.bytes > 0 && total != asset.bytes) {
            throw IOException(tr("更新包不完整", "Update package is incomplete"))
        }
        if (!HexFormat.of().formatHex(digest.digest()).equals(asset.sha256, true)) {
            throw UpdateChecksumException(
                tr(
                    "安装包 SHA-256 校验失败，已删除损坏文件，请重试",
                    "Installer SHA-256 verification failed. The corrupted file has been removed; please retry.",
                ),
            )
        }
    }

    internal fun download(
        asset: UpdateAsset,
        onProgress: (Long, Long, UpdateRoute) -> Unit = { _, _, _ -> },
        isCancelled: () -> Boolean = { false },
        directGraceMs: Long = DEFAULT_DIRECT_GRACE_MS,
        probe: (URI, UpdateRoute, Duration) -> Boolean = ::defaultProbe,
        fetch: (URI, String, Duration) -> UpdateHttpResponse = ::defaultFetch,
    ): Path {
        require(asset.sha256.matches(Regex("[0-9a-fA-F]{64}"))) {
            tr("发布资源缺少 SHA-256，已拒绝更新", "Release asset has no SHA-256; update refused")
        }
        require(isTrustedReleaseUrl(asset.url)) {
            tr("更新资源不是来自固定的 GitHub Releases 仓库", "Update resource is not from the trusted GitHub Releases repository")
        }
        if (isCancelled()) {
            throw UpdateCancelledException(tr("已取消下载", "Download cancelled"))
        }

        val preferred = probeDownloadRoute(asset.url, directGraceMs, probe)
        val routes = if (preferred == UpdateRoute.DIRECT) {
            listOf(UpdateRoute.DIRECT, UpdateRoute.MIRROR)
        } else {
            listOf(UpdateRoute.MIRROR, UpdateRoute.DIRECT)
        }

        val rawExt = asset.name.substringAfterLast('.', "bin").lowercase().filter { it.isLetterOrDigit() }.take(8).ifBlank { "bin" }
        val suffix = ".$rawExt"
        var lastError: Exception? = null

        for (route in routes) {
            if (isCancelled()) {
                throw UpdateCancelledException(tr("已取消下载", "Download cancelled"))
            }
            val uri = if (route == UpdateRoute.DIRECT) asset.url else mirrorDownloadUrl(asset.url)
            onProgress(0L, asset.bytes, route)
            val file = Files.createTempFile("AuroraMusic-update-", suffix)
            try {
                val response = fetch(uri, "application/octet-stream", DOWNLOAD_TIMEOUT)
                if (response.statusCode != 200) {
                    response.body.close()
                    throw IOException(tf("下载更新失败：HTTP %d", "Update download failed: HTTP %d", response.statusCode))
                }
                if (response.contentType.lowercase().contains("text/html")) {
                    response.body.close()
                    throw IOException("Unexpected HTML response during download")
                }
                val finalHost = response.finalUri.host
                if (!response.finalUri.scheme.equals("https", ignoreCase = true) || !isTrustedFinalHost(finalHost, route)) {
                    response.body.close()
                    throw IOException(
                        tf("更新下载被重定向到不可信来源：%s", "Update download redirected to an untrusted source: %s", finalHost.orEmpty()),
                    )
                }
                response.body.use { stream ->
                    verify(
                        input = stream,
                        file = file,
                        asset = asset,
                        onProgress = { dl, tot -> onProgress(dl, tot, route) },
                        isCancelled = isCancelled,
                    )
                }
                return file
            } catch (e: UpdateCancelledException) {
                Files.deleteIfExists(file)
                throw e
            } catch (e: Exception) {
                Files.deleteIfExists(file)
                lastError = e
                DiagLogger.warn("Updates.download", "Route ${route.code} failed: ${e.message}")
            }
        }
        throw lastError ?: IOException(tr("下载更新失败", "Update download failed"))
    }

    fun download(asset: UpdateAsset): Path = download(asset, { _, _, _ -> }, { false })

    internal fun resolveInstallRoot(): Path? {
        for (prop in listOf("aurora.mpv", "aurora.vlc")) {
            val raw = System.getProperty(prop)
            if (!raw.isNullOrBlank()) {
                val parent = runCatching { Path.of(raw).toAbsolutePath().normalize().parent }.getOrNull()
                if (parent != null && Files.isRegularFile(parent.resolve("lib/AuroraMusic.jar"))) {
                    return parent
                }
            }
        }
        val jarParent = runCatching {
            Path.of(Updates::class.java.protectionDomain.codeSource.location.toURI())
                .toAbsolutePath().normalize().parent?.parent
        }.getOrNull()
        if (jarParent != null && Files.isRegularFile(jarParent.resolve("lib/AuroraMusic.jar"))) {
            return jarParent
        }
        for (raw in listOf(System.getenv("AURORA_HOME"), System.getProperty("user.dir"))) {
            if (!raw.isNullOrBlank()) {
                val dir = runCatching { Path.of(raw).toAbsolutePath().normalize() }.getOrNull()
                if (dir != null) {
                    if (Files.isRegularFile(dir.resolve("lib/AuroraMusic.jar"))) return dir
                    val parent = dir.parent
                    if (parent != null && Files.isRegularFile(parent.resolve("lib/AuroraMusic.jar"))) return parent
                }
            }
        }
        return null
    }

    fun install(exe: Path) {
        val root = checkNotNull(resolveInstallRoot()) {
            tr("请从 Windows 发布包启动更新", "Start the update from the Windows release package")
        }
        require(root.isAbsolute && Files.isRegularFile(root.resolve("lib/AuroraMusic.jar")) && Files.isWritable(root)) {
            tr("当前程序目录不可写，不能覆盖升级", "The program folder is not writable; cannot update in place")
        }
        val waitPid = ProcessHandle.current().parent().map { it.pid() }.orElse(ProcessHandle.current().pid())
        ProcessBuilder(exe.toString(), "/S", "/AURORAUPDATE").apply {
            environment()["AURORA_UPDATE_DIR"] = root.toString()
            environment()["AURORA_UPDATE_PID"] = waitPid.toString()
            directory(exe.parent.toFile())
        }.start()
    }
}
