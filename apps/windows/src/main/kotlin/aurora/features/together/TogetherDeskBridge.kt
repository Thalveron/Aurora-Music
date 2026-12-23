package aurora.features.together

import java.io.File
import java.io.InputStream
import java.io.RandomAccessFile
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.time.Duration
import aurora.core.audio.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Creator-side bridge between the existing catalogue/server clients and the encrypted
 * together media channel. The member receives only opaque track keys and raw bytes.
 */
internal class DeskTogetherMediaSource(private val d: Desk) : TogetherMediaSource {
    private val http get() = sharedHttpNoRedirect
    private val local = TogetherFileMediaSource()

    override fun open(trackKey: String, start: Long, length: Long?): TogetherMediaStream? {
        val track = (d.session.queue + d.library + d.remoteTracks()).firstOrNull { it.key == trackKey } ?: return null
        if (track.source.isEmpty() && track.streamUrl.isEmpty()) {
            val file = File(track.id)
            if (file.isFile) {
                local.put(trackKey, file)
                return local.open(trackKey, start, length)
            }
        }
        val target = if (track.streamUrl.isNotEmpty()) {
            val uri = try {
                publicContent(URI(track.streamUrl))
            } catch (e: Exception) {
                DiagLogger.warnThrottled("together-bridge-uri", "TogetherDeskBridge", "Blocked streamUrl: ${e.message}")
                return null
            }
            ServerStreamTarget(uri.toASCIIString())
        } else {
            val api = d.apiFor(track) ?: return null
            AudioEngines.streamTarget(api, track, d.session.bitrate, d.session.format)
        }
        return openHttp(target, track, start, length)
    }

    private fun openHttp(
        target: ServerStreamTarget,
        track: Track,
        start: Long,
        length: Long?,
    ): TogetherMediaStream? = try {
        val uri = URI(target.url)
        require(uri.scheme in setOf("http", "https") && uri.host != null && uri.userInfo == null)
        val builder = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(30)).GET()
        target.headers.forEach { (k, v) ->
            val cleanKey = k.trim()
            if (cleanKey.isNotEmpty() &&
                !cleanKey.equals("range", ignoreCase = true) &&
                !cleanKey.equals("host", ignoreCase = true) &&
                cleanKey.none { it == '\r' || it == '\n' || it == '\u0000' } &&
                v.none { it == '\r' || it == '\n' || it == '\u0000' }
            ) {
                builder.header(cleanKey, v)
            }
        }
        if (start > 0 || length != null) {
            val end = length?.let { start + it - 1 }
            builder.header("Range", "bytes=$start-${end ?: ""}")
        }
        val response = http.send(builder.build(), HttpResponse.BodyHandlers.ofInputStream())
        if (response.statusCode() !in setOf(200, 206)) {
            response.body().close()
            null
        } else {
            val total = response.headers().firstValue("Content-Range").orElse("")
                .substringAfterLast('/', "").toLongOrNull()
                ?: response.headers().firstValue("Content-Length").orElse("").toLongOrNull()?.plus(start)
                ?: 0
            val contentLength = if (response.statusCode() == 200 && start > 0) {
                length ?: (total - start)
            } else {
                response.headers().firstValue("Content-Length").orElse("").toLongOrNull()
                    ?: length
                    ?: (total - start)
            }
            // Some servers ignore Range. Do not serve the wrong byte window as if it were a
            // range: skip the prefix on the creator side before forwarding original bytes.
            val input = if (response.statusCode() == 200 && start > 0) {
                val body = response.body()
                var skipped = 0L
                while (skipped < start) {
                    val n = body.skip(start - skipped)
                    if (n <= 0) { body.close(); return null }
                    skipped += n
                }
                body
            } else response.body()
            TogetherMediaStream(
                input = input,
                start = start,
                length = contentLength.coerceAtLeast(0),
                totalLength = total.coerceAtLeast(contentLength + start),
                contentType = response.headers().firstValue("Content-Type").orElse(
                    when (track.format.lowercase()) {
                        "flac" -> "audio/flac"
                        "wav" -> "audio/wav"
                        "mp3" -> "audio/mpeg"
                        else -> "application/octet-stream"
                    },
                ),
            )
        }
    } catch (e: Exception) {
        DiagLogger.warnThrottled("together-bridge-http", "TogetherDeskBridge", "Open upstream failed: ${e.javaClass.simpleName}: ${e.message}")
        null
    }
}
