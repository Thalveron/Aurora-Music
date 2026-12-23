package aurora.features.together

import aurora.core.network.PeerRateLimiter

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import kotlinx.serialization.Serializable
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.io.InputStream
import java.io.RandomAccessFile
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.util.Base64
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import aurora.core.network.*
import aurora.features.library.*

internal data class TogetherMediaInfo(val host: String, val port: Int, val token: String)

internal data class TogetherMediaStream(
    val input: InputStream,
    val start: Long,
    val length: Long,
    val totalLength: Long,
    val contentType: String,
)

internal interface TogetherMediaSource {
    fun open(trackKey: String, start: Long, length: Long?): TogetherMediaStream?
}

/** Creator-side original-file source. It never exposes a server URL or credential. */
internal class TogetherFileMediaSource : TogetherMediaSource {
    private val files = ConcurrentHashMap<String, File>()

    fun put(trackKey: String, file: File) {
        files[trackKey] = file
    }

    fun remove(trackKey: String) {
        files.remove(trackKey)
    }

    override fun open(trackKey: String, start: Long, length: Long?): TogetherMediaStream? {
        val file = files[trackKey] ?: return null
        if (!file.isFile) return null
        val total = file.length()
        if (start !in 0..total) return null
        val available = total - start
        val wanted = length?.coerceIn(1, available) ?: available
        if (wanted <= 0) return null
        val raf = RandomAccessFile(file, "r")
        raf.seek(start)
        val input = object : InputStream() {
            override fun read(): Int = raf.read()
            override fun read(b: ByteArray, off: Int, len: Int): Int = raf.read(b, off, len)
            override fun close() = raf.close()
        }
        return TogetherMediaStream(input, start, wanted, total, contentType(file.name))
    }

    private fun contentType(name: String): String = when (name.substringAfterLast('.').lowercase()) {
        "flac" -> "audio/flac"
        "wav" -> "audio/wav"
        "mp3" -> "audio/mpeg"
        "ogg", "opus" -> "audio/ogg"
        "m4a", "alac" -> "audio/mp4"
        "dsf", "dff" -> "application/octet-stream"
        else -> "application/octet-stream"
    }
}

@Serializable
internal data class TogetherMediaRequest(
    val trackKey: String,
    val start: Long,
    val length: Long? = null,
    val download: Boolean = false,
)

@Serializable
internal data class TogetherMediaMeta(
    val start: Long,
    val length: Long,
    val totalLength: Long,
    val contentType: String,
)

/**
 * Creator-side encrypted media endpoint. The member proves possession of a grant by sending
 * only SHA-256(token); the token itself never appears on the wire. Every metadata/data frame
 * is AES-GCM encrypted with a key derived from that token.
 */
internal class TogetherMediaServer(
    private val roomId: String,
    private val source: TogetherMediaSource,
    bindHost: String = "127.0.0.1",
) : AutoCloseable {
    private val active = AtomicBoolean(true)
    private val server = ServerSocket(0, 16, InetAddress.getByName(bindHost))
    private class Grant(
        val token: String,
        @Volatile var allowed: Set<String>,
        @Volatile var downloadAllowed: Boolean,
    )
    private val grants = ConcurrentHashMap<String, Grant>() // token hash -> grant
    private val thread = Thread(::acceptLoop, "aurora-together-media").apply { isDaemon = true }

    val host: String = bindHost
    val port: Int = server.localPort

    fun grant(memberId: String, trackKeys: Collection<String>, downloadAllowed: Boolean = false): String {
        val token = TogetherIds.token(32)
        grants[TogetherCrypto.tokenHash(token)] = Grant(token, trackKeys.toSet(), downloadAllowed)
        return token
    }

    fun updateGrant(token: String, trackKeys: Collection<String>, downloadAllowed: Boolean = false) {
        grants[TogetherCrypto.tokenHash(token)]?.apply {
            allowed = trackKeys.toSet()
            this.downloadAllowed = downloadAllowed
        }
    }

    fun revoke(token: String) {
        grants.remove(TogetherCrypto.tokenHash(token))
    }

    fun start() {
        thread.start()
    }

    private val peerSlots = java.util.concurrent.Semaphore(32)
    private val rateLimiter = aurora.core.network.PeerRateLimiter(maxPerWindow = 40, windowMs = 60_000L)

    private fun acceptLoop() {
        while (active.get()) {
            try {
                val socket = server.accept()
                val ip = socket.inetAddress.hostAddress.orEmpty()
                if (!rateLimiter.allow(ip) || !peerSlots.tryAcquire()) {
                    socket.close()
                    continue
                }
                Thread({ try { handle(socket) } finally { peerSlots.release() } }, "aurora-together-media-peer").apply {
                    isDaemon = true
                    start()
                }
            } catch (_: SocketException) {
                return
            } catch (_: Exception) {
                // Keep serving other members.
            }
        }
    }

    private fun handle(socket: Socket) {
        socket.soTimeout = 30_000
        val input = DataInputStream(socket.getInputStream().buffered())
        val output = DataOutputStream(socket.getOutputStream().buffered())
        try {
            val hash = readPlainText(input) ?: return
            val grant = grants[hash] ?: return
            val token = grant.token
            val key = TogetherCrypto.deriveMediaKey(token, roomId)
            val request = TogetherProtocol.json.decodeFromString<TogetherMediaRequest>(
                readSecure(input, key, roomId).toString(Charsets.UTF_8),
            )
            if (request.trackKey.isBlank() || request.trackKey.length > 256) return
            if (request.trackKey !in grant.allowed) return
            if (request.download && !grant.downloadAllowed) return
            if (request.start < 0 || (request.length ?: 0) < 0) return
            val stream = source.open(request.trackKey, request.start, request.length) ?: return
            try {
                writeSecure(
                    output, key, roomId,
                    TogetherProtocol.json.encodeToString(
                        TogetherMediaMeta(stream.start, stream.length, stream.totalLength, stream.contentType),
                    ).toByteArray(Charsets.UTF_8),
                )
                val buffer = ByteArray(256 * 1024)
                var remaining = stream.length
                while (remaining > 0 && active.get()) {
                    val read = stream.input.read(buffer, 0, minOf(buffer.size.toLong(), remaining).toInt())
                    if (read <= 0) break
                    val chunk = buffer.copyOf(read)
                    writeSecure(output, key, roomId, chunk)
                    remaining -= read
                }
            } finally {
                runCatching { stream.input.close() }
            }
        } catch (_: Exception) {
            // Invalid grants, ranges or disconnects are per-connection failures.
        } finally {
            runCatching { socket.close() }
        }
    }

    private fun readPlainText(input: DataInputStream): String? {
        val length = runCatching { input.readInt() }.getOrNull() ?: return null
        if (length !in 1..512) return null
        val bytes = ByteArray(length)
        input.readFully(bytes)
        return bytes.toString(Charsets.UTF_8)
    }

    override fun close() {
        active.set(false)
        grants.clear()
        runCatching { server.close() }
    }

    private fun readSecure(input: DataInputStream, key: ByteArray, aad: String): ByteArray {
        val length = input.readInt()
        require(length in 1..TogetherProtocol.MAX_FRAME) { "invalid media frame" }
        val bytes = ByteArray(length)
        input.readFully(bytes)
        return TogetherCrypto.decrypt(key, aad, bytes)
    }

    private fun writeSecure(output: DataOutputStream, key: ByteArray, aad: String, data: ByteArray) {
        val encrypted = TogetherCrypto.encrypt(key, aad, data)
        output.writeInt(encrypted.size)
        output.write(encrypted)
        output.flush()
    }
}

/**
 * Member-side loopback HTTP proxy. The existing audio engine plays this localhost URL; raw
 * media remains encrypted on the LAN and no creator/server credential is exposed.
 */
internal class TogetherMediaProxy(
    private val mediaHost: String,
    private val mediaPort: Int,
    private val roomId: String,
    private val token: String,
) : AutoCloseable {
    private val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
    private val active = AtomicBoolean(true)

    fun url(trackKey: String, download: Boolean = false): String =
        "http://127.0.0.1:${server.address.port}/media?key=" +
            java.net.URLEncoder.encode(trackKey, Charsets.UTF_8) +
            if (download) "&download=1" else ""

    init {
        server.createContext("/media") { exchange ->
            try {
                serve(exchange)
            } catch (_: Exception) {
                runCatching { exchange.sendResponseHeaders(502, -1) }
                runCatching { exchange.close() }
            }
        }
        server.executor = null
        server.start()
    }

    private fun serve(exchange: HttpExchange) {
        if (!active.get()) {
            exchange.sendResponseHeaders(503, -1); exchange.close(); return
        }
        val query = exchange.requestURI.rawQuery.orEmpty().split('&')
        val trackKey = query.firstOrNull { it.startsWith("key=") }
            ?.substringAfter("key=")
            ?.let { java.net.URLDecoder.decode(it, Charsets.UTF_8) }
            .orEmpty()
        val download = query.any { it == "download=1" }
        if (trackKey.isBlank()) {
            exchange.sendResponseHeaders(400, -1); exchange.close(); return
        }
        val key = TogetherCrypto.deriveMediaKey(token, roomId)
        val range = parseRange(exchange.requestHeaders.getFirst("Range"))
        Socket().use { socket ->
            socket.connect(InetSocketAddress(mediaHost, mediaPort), 5_000)
            socket.soTimeout = 30_000
            val input = DataInputStream(socket.getInputStream().buffered())
            val output = DataOutputStream(socket.getOutputStream().buffered())
            val hash = TogetherCrypto.tokenHash(token).toByteArray(Charsets.UTF_8)
            output.writeInt(hash.size); output.write(hash); output.flush()
            writeSecure(
                output, key, roomId,
                TogetherProtocol.json.encodeToString(
                    TogetherMediaRequest(trackKey, range?.first ?: 0, range?.second, download = download),
                ).toByteArray(Charsets.UTF_8),
            )
            val meta = TogetherProtocol.json.decodeFromString<TogetherMediaMeta>(
                readSecure(input, key, roomId).toString(Charsets.UTF_8),
            )
            val partial = meta.start > 0 || meta.length < meta.totalLength
            exchange.responseHeaders.add("Accept-Ranges", "bytes")
            exchange.responseHeaders.add("Content-Type", meta.contentType)
            if (partial) {
                exchange.responseHeaders.add("Content-Range", "bytes ${meta.start}-${meta.start + meta.length - 1}/${meta.totalLength}")
            }
            exchange.sendResponseHeaders(if (partial) 206 else 200, meta.length)
            exchange.responseBody.use { body ->
                var remaining = meta.length
                while (remaining > 0 && active.get()) {
                    val chunk = readSecure(input, key, roomId)
                    if (chunk.isEmpty()) break
                    val take = minOf(chunk.size.toLong(), remaining).toInt()
                    body.write(chunk, 0, take)
                    remaining -= take
                }
            }
        }
    }

    private fun parseRange(value: String?): Pair<Long, Long?>? {
        val raw = value?.trim()?.removePrefix("bytes=") ?: return null
        val first = raw.substringBefore('-').toLongOrNull() ?: return null
        val last = raw.substringAfter('-', "").toLongOrNull()
        val length = if (last == null) null else (last - first + 1).coerceAtLeast(0)
        return first.coerceAtLeast(0) to length
    }

    override fun close() {
        active.set(false)
        runCatching { server.stop(0) }
    }

    private fun readSecure(input: DataInputStream, key: ByteArray, aad: String): ByteArray {
        val length = input.readInt()
        require(length in 1..TogetherProtocol.MAX_FRAME) { "invalid media frame" }
        val bytes = ByteArray(length)
        input.readFully(bytes)
        return TogetherCrypto.decrypt(key, aad, bytes)
    }

    private fun writeSecure(output: DataOutputStream, key: ByteArray, aad: String, data: ByteArray) {
        val encrypted = TogetherCrypto.encrypt(key, aad, data)
        output.writeInt(encrypted.size)
        output.write(encrypted)
        output.flush()
    }
}
