package aurora.core.logging

import java.io.File
import java.io.FileOutputStream
import java.io.OutputStreamWriter
import java.io.PrintWriter
import java.io.StringWriter
import java.nio.charset.StandardCharsets
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Lightweight async diagnostic logger for the Kotlin desktop backend.
 * Writes UTF-8 logs to %LocalAppData%\AuroraMusic\Logs\aurora-YYYY-MM-DD-backend.log
 * with 5 MB rotation, 14-day retention, credential redaction, and duplicate coalescing.
 */
internal object DiagLogger {
    private const val MAX_BYTES = 5L * 1024L * 1024L
    private const val RETENTION_MS = 14L * 24L * 60L * 60L * 1000L

    private val queue = LinkedBlockingQueue<String>(2048)
    private val tsFmt = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss.SSS")
    private val dateFmt = DateTimeFormatter.ofPattern("yyyy-MM-dd")
    private val fileLock = Any()
    private val dedupLock = Any()
    private val throttleMap = ConcurrentHashMap<String, Long>()
    private const val MAX_THROTTLE_KEYS = 512

    private var lastKey = ""
    private var lastAt = 0L
    private var repeatCount = 0

    private val headerSecretRx = Regex("""(?i)\b((?:[\w-]*authorization|(?:set-)?cookie|x-api-key|x-auth-token|x-token|x-access-token|x-plex-token|x-emby-token)\s*[:=]\s*)[^\r\n]*""")
    private val bearerRx = Regex("""(?i)\b((?:Bearer|Basic)\s+)[A-Za-z0-9._~+/=-]+""")
    private val mediaBrowserTokenRx = Regex("""(?i)(MediaBrowser\s+[^"\r\n]*Token=")([^"]*)(")""")
    private val proxyPathTokenRx = Regex("""(?i)(/(?:proxy/(?:stream|cover|lyrics)|stream|s|r)/)([^/\s?"']+)""")
    private val querySecretRx = Regex("(?i)([?&](?:u|user|username|p|password|pass|t|token|s|salt|api_key|apikey|access_token|auth|signature|sig|key|cookie|sign|secret|session|sid|uin|qq|vkey|purview|credential|jwt|X-Emby-Token|X-Plex-Token)=)([^&\\s\"']+)")
    private val jsonSecretRx = Regex("(?i)(\"(?:password|pass|token|secret|apiKey|authorization|cookie|accessToken|access_token|refreshToken|refresh_token|sessionId|memberToken|roomToken|hostToken|userVariables|pw)\"\\s*:\\s*\")([^\"]*)(\")")
    private val basicUrlRx = Regex("(?i)(https?://)([^:@/\\s]+):([^@/\\s]+)@")

    val logDir: File by lazy {
        val localApp = System.getenv("LOCALAPPDATA")
            ?.takeIf { it.isNotBlank() }
            ?: File(System.getProperty("user.home"), "AppData/Local").absolutePath
        File(File(localApp, "AuroraMusic"), "Logs").apply { runCatching { mkdirs() } }
    }

    init {
        runCatching { cleanupOldLogs() }
        Thread({
            while (true) {
                val entry = runCatching { queue.take() }.getOrNull() ?: continue
                writeDirect(entry)
            }
        }, "aurora-backend-logger").apply {
            isDaemon = true
            priority = Thread.MIN_PRIORITY + 1
            start()
        }
    }

    fun warn(module: String, message: String, error: Throwable? = null) =
        log("WARN", module, message, error, immediate = false)

    fun warnThrottled(
        module: String,
        throttleKey: String,
        message: String,
        error: Throwable? = null,
        windowMs: Long = 60_000L,
    ) {
        val now = System.currentTimeMillis()
        val prev = throttleMap[throttleKey]
        if (prev != null && now - prev < windowMs) return
        throttleMap[throttleKey] = now
        if (throttleMap.size > MAX_THROTTLE_KEYS) {
            throttleMap.entries.removeIf { now - it.value >= windowMs }
            if (throttleMap.size > MAX_THROTTLE_KEYS) throttleMap.clear()
        }
        warn(module, message, error)
    }

    /** Redacts account credentials/usernames from a Track source or URL for safe logging. */
    fun redactSource(source: String): String {
        val trimmed = source.trim()
        if (trimmed.isEmpty()) return "local"
        if (trimmed.startsWith("plugin:", ignoreCase = true)) return trimmed
        val withoutUser = trimmed.substringBefore('#')
        val uri = runCatching { java.net.URI(withoutUser) }.getOrNull()
        if (uri != null && !uri.scheme.isNullOrBlank() && !uri.host.isNullOrBlank()) {
            val portPart = if (uri.port > 0) ":${uri.port}" else ""
            return "${uri.scheme}://${uri.host}$portPart"
        }
        return redact(withoutUser)
    }

    fun error(module: String, message: String, error: Throwable? = null) =
        log("ERROR", module, message, error, immediate = false)

    fun diag(module: String, message: String) =
        log("DIAG", module, message, null, immediate = false)

    fun fatal(module: String, message: String, error: Throwable? = null) =
        log("FATAL", module, message, error, immediate = true)

    fun flush() {
        runCatching {
            var entry = queue.poll(50, TimeUnit.MILLISECONDS)
            while (entry != null) {
                writeDirect(entry)
                entry = queue.poll()
            }
        }
    }

    private fun log(level: String, module: String, message: String, error: Throwable?, immediate: Boolean) {
        runCatching {
            val clean = redact(message)
            val key = "$level|$module|$clean|${error?.javaClass?.simpleName.orEmpty()}"
            val now = System.currentTimeMillis()
            var repeatNote: String? = null
            if (!immediate) {
                synchronized(dedupLock) {
                    if (key == lastKey && now - lastAt < 5000L) {
                        repeatCount++
                        return
                    }
                    if (repeatCount > 0) {
                        repeatNote = "[Previous identical message repeated $repeatCount more time(s)]"
                        repeatCount = 0
                    }
                    lastKey = key
                    lastAt = now
                }
            }
            val ts = LocalDateTime.now().format(tsFmt)
            val tid = Thread.currentThread().name
            val ver = runCatching { Updates.version }.getOrDefault("dev")
            val sb = StringBuilder(256)
            if (repeatNote != null) {
                sb.append("$ts [DIAG] [Logger] [$tid] [v$ver] $repeatNote\n")
            }
            sb.append("$ts [$level] [$module] [$tid] [v$ver] $clean")
            if (error != null) {
                val sw = StringWriter()
                error.printStackTrace(PrintWriter(sw))
                sb.append('\n').append(redact(sw.toString().trimEnd()))
            }
            sb.append('\n')
            val line = sb.toString()
            if (immediate) writeDirect(line) else queue.offer(line)
        }
    }

    internal fun redact(text: String): String {
        if (text.isEmpty()) return ""
        var s = headerSecretRx.replace(text, "$1***")
        s = bearerRx.replace(s, "$1***")
        s = mediaBrowserTokenRx.replace(s, "$1***$3")
        s = proxyPathTokenRx.replace(s, "$1***")
        s = querySecretRx.replace(s, "$1***")
        s = jsonSecretRx.replace(s, "$1***$3")
        s = basicUrlRx.replace(s, "$1$2:***@")
        return s
    }

    private fun writeDirect(entry: String) {
        synchronized(fileLock) {
            runCatching {
                logDir.mkdirs()
                val file = resolveLogFile()
                OutputStreamWriter(FileOutputStream(file, true), StandardCharsets.UTF_8).use { w ->
                    w.write(entry)
                }
            }
        }
    }

    private fun resolveLogFile(): File {
        val date = LocalDate.now().format(dateFmt)
        val primary = File(logDir, "aurora-$date-backend.log")
        if (!primary.exists() || primary.length() < MAX_BYTES) return primary
        for (i in 1..99) {
            val rotated = File(logDir, "aurora-$date-backend.$i.log")
            if (!rotated.exists() || rotated.length() < MAX_BYTES) return rotated
        }
        return primary
    }

    private fun cleanupOldLogs() {
        val cutoff = System.currentTimeMillis() - RETENTION_MS
        logDir.listFiles { _, name -> name.startsWith("aurora-") && name.endsWith(".log") }?.forEach { f ->
            if (f.lastModified() < cutoff) runCatching { f.delete() }
        }
    }
}
