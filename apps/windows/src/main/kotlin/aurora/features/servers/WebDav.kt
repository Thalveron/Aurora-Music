package aurora.features.servers

import java.io.ByteArrayInputStream
import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.nio.ByteBuffer
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.Path
import java.time.Duration
import java.util.Base64
import java.util.UUID
import java.util.concurrent.Flow
import javax.xml.parsers.DocumentBuilderFactory
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/** One child returned by a WebDAV PROPFIND. */
internal data class DavEntry(val name: String, val path: String, val directory: Boolean, val size: Long)

internal data class WriteProbe(val ok: Boolean, val reason: String)

/**
 * File transport abstraction. WebDAV is the first implementation; SFTP/SMB can slot in behind
 * the same interface without touching the upload manager or the target dialog.
 */
internal interface UploadTransport {
    fun probeWrite(path: String = "/"): WriteProbe
    fun list(path: String = "/"): List<DavEntry>
    fun upload(
        file: Path,
        remotePath: String,
        onProgress: (Long) -> Unit,
        cancelled: () -> Boolean,
        resumeFrom: Long = 0,
        overwrite: Boolean = false,
        transferId: String = "",
    )
    fun delete(path: String)
}

internal class UploadHttpException(val status: Int, val body: String) :
    IllegalStateException("HTTP $status" + body.take(120).let { if (it.isBlank()) "" else "：$it" })

/**
 * Minimal WebDAV client used as the file transport for servers that have no media upload API
 * (Subsonic/Navidrome, Jellyfin, Plex). It only speaks the standard methods: PROPFIND for
 * listing, PUT for uploads, MKCOL for directories and DELETE for probing/cleanup.
 */
internal class WebDavClient(private val config: WebDavConfig, private val password: String) : UploadTransport {
    private val base = URI(config.url.trim().trimEnd('/')).also { uri ->
        require(uri.scheme.equals("https", true) || (uri.scheme.equals("http", true) && isPrivateHost(uri.host ?: ""))) {
            tr("WebDAV 地址必须使用 https；仅本机或局域网允许 http", "WebDAV addresses must use https; http is only allowed for local or LAN addresses")
        }
        require(uri.userInfo == null && uri.query == null && uri.fragment == null) { tr("WebDAV 地址不能包含账号或查询参数", "WebDAV address cannot contain credentials or query parameters") }
    }
    private val basePath = normalize(config.basePath)
    private val client get() = sharedHttpNoRedirect
    private val auth = "Basic " + Base64.getEncoder().encodeToString("${config.user}:$password".toByteArray())

    override fun list(path: String): List<DavEntry> {
        val target = effective(path)
        val body = """<?xml version="1.0" encoding="utf-8"?>
            <d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>"""
        val request = request(target, "PROPFIND")
            .header("Depth", "1")
            .header("Content-Type", "application/xml; charset=utf-8")
            .method("PROPFIND", HttpRequest.BodyPublishers.ofString(body))
            .build()
        val response = client.send(request, HttpResponse.BodyHandlers.ofInputStream())
        val responseBytes = response.body().use { input -> input.readNBytes(2 * 1024 * 1024 + 1) }
        check(responseBytes.size <= 2 * 1024 * 1024) { tr("WebDAV PROPFIND 响应过大", "WebDAV PROPFIND response is too large") }
        if (response.statusCode() == 404) throw UploadHttpException(404, tr("目录不存在", "Folder does not exist"))
        if (response.statusCode() !in 200..299) throw UploadHttpException(response.statusCode(), decodeText(responseBytes))
        // The PROPFIND document is untrusted. Disable DTDs and external entities so a hostile
        // WebDAV server cannot turn an href into a local-file read.
        val factory = DocumentBuilderFactory.newInstance().apply {
            isNamespaceAware = true
            setFeature("http://apache.org/xml/features/disallow-doctype-decl", true)
            setFeature("http://xml.org/sax/features/external-general-entities", false)
            setFeature("http://xml.org/sax/features/external-parameter-entities", false)
            setFeature("http://apache.org/xml/features/nonvalidating/load-external-dtd", false)
            isXIncludeAware = false
            isExpandEntityReferences = false
        }
        val doc = factory.newDocumentBuilder().parse(ByteArrayInputStream(responseBytes))
        val responses = doc.getElementsByTagNameNS("DAV:", "response")
        val out = mutableListOf<DavEntry>()
        for (i in 0 until responses.length) {
            val node = responses.item(i)
            val href = firstText(node, "href") ?: continue
            val path = runCatching { URI(href).path }.getOrNull() ?: continue
            if (normalize(path) == normalize(target.path)) continue
            val name = path.trimEnd('/').substringAfterLast('/')
            if (name.isBlank()) continue
            val directory = node.let { it is org.w3c.dom.Element && it.getElementsByTagNameNS("DAV:", "collection").length > 0 }
            val size = firstText(node, "getcontentlength")?.toLongOrNull() ?: 0L
            out += DavEntry(name, normalize(path), directory, size)
        }
        return out.sortedWith(compareBy({ !it.directory }, { it.name.lowercase() }))
    }

    /** Writes a probe file and deletes it again; this is the real permission test. */
    override fun probeWrite(path: String): WriteProbe {
        val dir = normalize(path)
        val probe = join(dir, ".aurora-probe-${UUID.randomUUID()}.tmp")
        return try {
            put(probe, "aurora".toByteArray(), null, null)
            runCatching { delete(probe) }
            WriteProbe(true, tr("可写入", "Writable"))
        } catch (e: UploadHttpException) {
            WriteProbe(false, reason(e.status))
        } catch (e: Exception) {
            WriteProbe(false, e.localizedMessage ?: e.javaClass.simpleName)
        }
    }

    override fun upload(
        file: Path,
        remotePath: String,
        onProgress: (Long) -> Unit,
        cancelled: () -> Boolean,
        resumeFrom: Long,
        overwrite: Boolean,
        transferId: String,
    ) {
        if (resumeFrom > 0) throw UnsupportedOperationException(tr("WebDAV 不支持断点续传", "WebDAV does not support resuming"))
        val size = Files.size(file)
        val target = effective(remotePath)
        val request = request(target, "PUT")
            .apply { if (!overwrite) header("If-None-Match", "*") }
            .header("Content-Type", mimeType(file.fileName.toString()))
            .timeout(Duration.ofMinutes(30))
            .PUT(FileBodyPublisher(file, size, onProgress, cancelled))
            .build()
        val response = client.send(request, limitedText(65536))
        if (response.statusCode() !in 200..299 || cancelled()) {
            if (cancelled()) throw java.util.concurrent.CancellationException(tr("上传已取消", "Upload cancelled"))
            throw UploadHttpException(response.statusCode(), response.body())
        }
    }

    fun mkdir(path: String) {
        val target = effective(path)
        val request = request(target, "MKCOL").method("MKCOL", HttpRequest.BodyPublishers.noBody()).build()
        val response = client.send(request, limitedText(65536))
        if (response.statusCode() !in listOf(200, 201, 204, 405)) throw UploadHttpException(response.statusCode(), response.body())
    }

    override fun delete(path: String) {
        val target = effective(path)
        val request = request(target, "DELETE").DELETE().build()
        val response = client.send(request, limitedText(65536))
        if (response.statusCode() !in listOf(200, 202, 204, 404)) throw UploadHttpException(response.statusCode(), response.body())
    }

    private fun put(path: String, bytes: ByteArray, contentType: String?, timeout: Duration?) {
        val request = request(effective(path), "PUT").apply {
            if (contentType != null) header("Content-Type", contentType)
            if (timeout != null) timeout(timeout)
        }.PUT(HttpRequest.BodyPublishers.ofByteArray(bytes)).build()
        val response = client.send(request, limitedText(65536))
        if (response.statusCode() !in 200..299) throw UploadHttpException(response.statusCode(), response.body())
    }

    private fun request(uri: URI, method: String) = HttpRequest.newBuilder(uri)
        .header("Authorization", auth)
        .timeout(Duration.ofSeconds(30))

    private fun effective(path: String): URI {
        val joined = transportPath(basePath, path)
        val encoded = joined.split('/').filter { it.isNotEmpty() }
            .joinToString("/") { URLEncoder.encode(it, StandardCharsets.UTF_8).replace("+", "%20") }
        return URI(base.toString().trimEnd('/') + "/" + encoded)
    }

    private fun reason(status: Int) = when (status) {
        401 -> tr("认证失败，无法写入", "Authentication failed; cannot write")
        403 -> tr("账号没有写入权限", "The account has no write permission")
        404 -> tr("目标目录不存在", "Target folder does not exist")
        405 -> tr("WebDAV 不允许 PUT", "WebDAV does not allow PUT")
        409 -> tr("目标目录层级不存在", "Target folder hierarchy does not exist")
        507 -> tr("服务器空间不足", "The server is out of space")
        else -> tf("写入失败（HTTP %d）", "Write failed (HTTP %d)", status)
    }

    private fun join(parent: String, child: String): String = transportPath(parent, child)

    private fun normalize(raw: String): String {
        val parts = raw.replace('\\', '/').split('/')
        val stack = mutableListOf<String>()
        for (part in parts) {
            when (part) {
                "", "." -> Unit
                ".." -> if (stack.isNotEmpty()) stack.removeAt(stack.size - 1)
                else -> stack += part
            }
        }
        return "/" + stack.joinToString("/")
    }

    private fun firstText(node: org.w3c.dom.Node, local: String): String? {
        val list = (node as? org.w3c.dom.Element)?.getElementsByTagNameNS("DAV:", local) ?: return null
        return list.item(0)?.textContent?.trim()?.takeIf { it.isNotEmpty() }
    }

    private fun mimeType(name: String): String = when (name.substringAfterLast('.', "").lowercase()) {
        "mp3" -> "audio/mpeg"; "flac" -> "audio/flac"; "m4a", "mp4", "aac" -> "audio/mp4"
        "ogg", "oga", "opus" -> "audio/ogg"; "wav" -> "audio/wav"; "aiff", "aif" -> "audio/aiff"
        "lrc", "txt" -> "text/plain; charset=utf-8"
        "jpg", "jpeg" -> "image/jpeg"; "png" -> "image/png"; "webp" -> "image/webp"
        else -> "application/octet-stream"
    }

    /** Streams the file with a real content length, so progress comes from bytes actually sent. */
    private class FileBodyPublisher(
        private val file: Path,
        private val size: Long,
        private val onProgress: (Long) -> Unit,
        private val cancelled: () -> Boolean,
    ) : HttpRequest.BodyPublisher {
        override fun contentLength() = size
        override fun subscribe(subscriber: Flow.Subscriber<in ByteBuffer>) {
            val input = Files.newInputStream(file)
            val subscription = object : Flow.Subscription {
                private var closed = false
                private var sent = 0L
                override fun request(n: Long) {
                    if (closed) return
                    var demand = n
                    try {
                        while (demand > 0) {
                            if (cancelled()) {
                                closed = true
                                runCatching { input.close() }
                                subscriber.onError(java.util.concurrent.CancellationException(tr("上传已取消", "Upload cancelled")))
                                return
                            }
                            val buffer = ByteArray(64 * 1024)
                            val read = input.read(buffer)
                            if (read < 0) {
                                closed = true
                                runCatching { input.close() }
                                subscriber.onComplete()
                                return
                            }
                            sent += read
                            onProgress(sent)
                            subscriber.onNext(ByteBuffer.wrap(buffer.copyOf(read)))
                            demand--
                        }
                    } catch (e: Throwable) {
                        closed = true
                        runCatching { input.close() }
                        subscriber.onError(e)
                    }
                }
                override fun cancel() {
                    closed = true
                    runCatching { input.close() }
                }
            }
            subscriber.onSubscribe(subscription)
        }
    }
}
