package aurora.features.library

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import java.nio.file.Files
import java.nio.file.Path
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Runs real WebDAV uploads: one task per (account × file), at most two concurrent transfers
 * per server, with byte-accurate progress, speed, ETA, cancel, retry, duplicate detection and
 * a per-account library refresh when the last task finished. No progress is ever simulated.
 */
internal class UploadManager(
    private val notify: (String) -> Unit = {},
    private val record: (UploadLogEntry) -> Unit = {},
    private val refresh: (Account) -> Unit = {},
    /** Called for a finished lyric/cover file so a Jellyfin account can attach it natively. */
    private val nativeAttach: suspend (Account, UploadFile, UploadFile) -> Unit = { _, _, _ -> },
    private val knownHosts: java.nio.file.Path? = null,
    /** Test seam: lets the resume tests supply a deterministic transport. */
    private val transportFactory: ((TransportConfig, String) -> UploadTransport)? = null,
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val _tasks = MutableStateFlow<List<UploadTask>>(emptyList())
    val tasks: StateFlow<List<UploadTask>> = _tasks.asStateFlow()

    private val files = ConcurrentHashMap<String, UploadFile>()
    private val targets = ConcurrentHashMap<String, UploadTarget>()
    private val strategies = ConcurrentHashMap<String, ConflictStrategy>()
    private val jobs = ConcurrentHashMap<String, Job>()
    private val cancelled = ConcurrentHashMap.newKeySet<String>()
    private val paused = ConcurrentHashMap.newKeySet<String>()
    private val accounted = ConcurrentHashMap.newKeySet<String>()
    private val resumeOffsets = ConcurrentHashMap<String, Long>()
    private val claimed = ConcurrentHashMap<String, String>()
    private val claimKeys = ConcurrentHashMap<String, String>()
    private val semaphores = ConcurrentHashMap<String, Semaphore>()
    private val pending = ConcurrentHashMap<String, AtomicInteger>()
    private val marks = ConcurrentHashMap<String, ProgressMark>()
    private val hashes = ConcurrentHashMap<String, String>()

    val running: Boolean get() = _tasks.value.any { !it.finished }

    fun start(files: List<UploadFile>, targets: List<UploadTarget>, strategy: ConflictStrategy) {
        if (files.isEmpty() || targets.isEmpty()) return
        for (target in targets) {
            pending.computeIfAbsent(target.account.key) { AtomicInteger() }.addAndGet(files.size)
            for (file in files) {                val id = UUID.randomUUID().toString()
                this.files[id] = file
                this.targets[id] = target
                this.strategies[id] = strategy
                val task = UploadTask(
                    id = id,
                    accountKey = target.account.key,
                    serverLabel = target.serverLabel,
                    accountLabel = target.account.user.ifBlank { target.account.address },
                    remoteDir = target.remoteDir,
                    fileName = file.remoteName,
                    kind = file.kind,
                    size = file.size,
                    resumable = target.transport.kind == "sftp" || target.transport.kind == "smb",
                    routeLabel = target.routeLabel,
                )
                _tasks.update { it + task }
                val job = scope.launch { run(id, strategy) }
                jobs[id] = job
                // A job cancelled before its body starts never reaches run()'s finally.
                job.invokeOnCompletion {
                    if (id !in paused && accounted.add(id)) closePending(target.account.key)
                }
            }
        }
        notify(tf("已加入 %d 个上传任务", "Queued %d uploads", files.size * targets.size))
    }

    fun cancel(id: String) {
        val task = _tasks.value.firstOrNull { it.id == id } ?: return
        if (task.finished) return
        val wasPaused = id in paused
        paused -= id
        cancelled += id
        jobs[id]?.cancel()
        update(id) { it.copy(status = UploadStatus.CANCELLED, error = tr("已取消", "Cancelled"), finishedAt = System.currentTimeMillis()) }
        // A paused task left the pending counter untouched; cancel is the one place that closes it.
        if (wasPaused && accounted.add(id)) closePending(task.accountKey)
    }

    fun cancelAll() { _tasks.value.filterNot { it.finished }.forEach { cancel(it.id) } }

    fun pause(id: String) {
        val task = _tasks.value.firstOrNull { it.id == id } ?: return
        if (task.finished || !task.resumable || task.status == UploadStatus.PAUSED) return
        paused += id
        jobs[id]?.cancel()
        update(id) { it.copy(status = UploadStatus.PAUSED, error = tr("已暂停", "Paused"), speed = 0.0, etaSeconds = -1) }
    }

    fun resume(id: String) {
        val task = _tasks.value.firstOrNull { it.id == id } ?: return
        if (task.status != UploadStatus.PAUSED) return
        val previous = jobs[id]
        scope.launch {
            previous?.join()
            if (id !in paused) return@launch
            paused -= id
            resumeOffsets[id] = task.bytesSent
            update(id) { it.copy(status = UploadStatus.QUEUED, error = "", startedAt = 0) }
            jobs[id] = launch { run(id, strategies[id] ?: ConflictStrategy.SKIP) }
        }
    }

    fun retry(id: String) {
        val task = _tasks.value.firstOrNull { it.id == id } ?: return
        if (task.status == UploadStatus.PAUSED) { resume(id); return }
        if (!task.finished) return
        cancelled -= id
        resumeOffsets.remove(id)
        accounted.remove(id)
        pending.computeIfAbsent(task.accountKey) { AtomicInteger() }.incrementAndGet()
        update(id) {
            it.copy(
                status = UploadStatus.QUEUED, bytesSent = 0, speed = 0.0, etaSeconds = -1,
                error = "", attempts = it.attempts + 1, startedAt = 0, finishedAt = 0,
            )
        }
        requireNotNull(targets[id]) { "task target missing" }
        jobs[id] = scope.launch { run(id, strategies[id] ?: ConflictStrategy.SKIP) }
    }

    fun clearFinished() {
        val removed = _tasks.value.filter { it.finished }.map { it.id }
        _tasks.update { list -> list.filterNot { it.finished } }
        for (id in removed) {
            files.remove(id)
            targets.remove(id); strategies.remove(id); jobs.remove(id)
            cancelled.remove(id); paused.remove(id); accounted.remove(id)
            resumeOffsets.remove(id); marks.remove(id)
            claimKeys.remove(id)?.let { claimed.remove(it, id) }
        }
    }

    private suspend fun run(id: String, strategy: ConflictStrategy) {
        val source = files[id] ?: return
        val target = targets[id] ?: return
        var converted: Path? = null
        try {
            converted = source.convertedLyrics()
            val file = if (converted == null) source else source.copy(path = converted)
            if (converted != null) update(id) { it.copy(size = file.size) }
            update(id) { it.copy(status = UploadStatus.HASHING, startedAt = System.currentTimeMillis()) }
            val hash = hashOf(file.path)
            val key = canonical(target, file.remoteName, file.size, hash)
            claimKeys[id] = key
            val owner = claimed.putIfAbsent(key, id)
            if (owner != null && owner != id) {
                finish(id, UploadStatus.SKIPPED, tr("同一目标已由其他账号/任务上传，跳过重复写入", "Skipped duplicate write: the same target is already uploaded by another account or task"))
                return
            }
            val semaphore = semaphores.computeIfAbsent(transportKey(target)) { Semaphore(1) }
            semaphore.withPermit {
                val client = transportFor(target)
                var remoteName = file.remoteName.trim()
                require(
                    remoteName.isNotEmpty() && remoteName != "." && remoteName != ".." &&
                        remoteName.none { it == '/' || it == '\\' || it < ' ' || it in ":*?\"<>|" }
                ) { tr("上传文件名包含非法字符", "Upload filename contains invalid characters") }
                val entries = client.list(target.remoteDir)
                val knownNames = entries.mapTo(HashSet()) { it.name }
                val clash = entries.firstOrNull { !it.directory && it.name == remoteName }
                if (clash != null) {
                    when (strategy) {
                        ConflictStrategy.SKIP -> {
                            finish(id, UploadStatus.SKIPPED, tr("目标目录已有同名文件", "A file with the same name already exists in the target folder"))
                            return
                        }
                        ConflictStrategy.RENAME -> {
                            remoteName = uniqueName(remoteName, knownNames)
                            knownNames += remoteName
                            update(id) { it.copy(fileName = remoteName) }
                        }
                        ConflictStrategy.OVERWRITE -> Unit
                    }
                }
                update(id) { it.copy(status = UploadStatus.RUNNING) }
                var attempt = 0
                while (true) {
                    try {
                        client.upload(
                            file.path,
                            davJoin(target.remoteDir, remoteName),
                            onProgress = { sent -> progress(id, sent) },
                            cancelled = { id in cancelled || id in paused },
                            resumeFrom = resumeOffsets[id] ?: 0L,
                            overwrite = strategy == ConflictStrategy.OVERWRITE,
                            transferId = id,
                        )
                        break
                    } catch (e: Exception) {
                        val msg = e.message.orEmpty()
                        val isConflict = e is java.nio.file.FileAlreadyExistsException ||
                            msg.contains("412") ||
                            msg.contains("already exists", ignoreCase = true) ||
                            msg.contains("已存在")
                        if (strategy != ConflictStrategy.RENAME || !isConflict || attempt >= 3) throw e
                        attempt++
                        knownNames += remoteName
                        runCatching { client.list(target.remoteDir) }.getOrNull()?.forEach { knownNames += it.name }
                        remoteName = uniqueName(file.remoteName.trim(), knownNames)
                        update(id) { it.copy(fileName = remoteName) }
                    }
                }
            }
            if (file.kind != UploadKind.AUDIO) attachNative(target, file)
            finish(id, UploadStatus.DONE, "")
        } catch (e: CancellationException) {
            if (id in paused) {
                update(id) { it.copy(status = UploadStatus.PAUSED, speed = 0.0, etaSeconds = -1) }
            } else {
                finish(id, UploadStatus.CANCELLED, tr("已取消", "Cancelled"))
            }
        } catch (e: Exception) {
            finish(id, UploadStatus.FAILED, e.localizedMessage ?: e.javaClass.simpleName)
        } finally {
            converted?.let { path ->
                runCatching { java.nio.file.Files.deleteIfExists(path) }.onFailure {
                    DiagLogger.warn("Upload", "Temporary lyric cleanup failed: ${it.javaClass.simpleName}")
                }
            }
            val current = _tasks.value.firstOrNull { it.id == id }
            if (current?.status != UploadStatus.PAUSED && accounted.add(id)) closePending(target.account.key)
        }
    }

    private fun closePending(accountKey: String) {
        val account = targets.values.firstOrNull { it.account.key == accountKey }?.account ?: return
        val left = pending.computeIfAbsent(accountKey) { AtomicInteger() }.decrementAndGet()
        if (left <= 0) runCatching { refresh(account) }
            .onFailure { notify(tr("上传完成，但刷新音乐库失败：", "Uploads finished, but refreshing failed: ") + (it.localizedMessage ?: "")) }
    }

    private fun finish(id: String, status: UploadStatus, error: String) {
        val task = _tasks.value.firstOrNull { it.id == id } ?: return
        if (status == UploadStatus.FAILED || status == UploadStatus.CANCELLED) {
            // A failed transfer must not block another account from writing the same file.
            claimKeys.remove(id)?.let { claimed.remove(it, id) }
        }
        update(id) {
            it.copy(
                status = status, error = error, finishedAt = System.currentTimeMillis(),
                speed = if (status == UploadStatus.DONE) it.speed else 0.0,
                bytesSent = if (status == UploadStatus.DONE) it.size else it.bytesSent,
            )
        }
        record(
            UploadLogEntry(
                at = System.currentTimeMillis(), account = task.accountKey, server = task.serverLabel,
                remoteDir = task.remoteDir, fileName = task.fileName, kind = task.kind.label,
                status = status.label, error = error,
            ),
        )
        if (status == UploadStatus.FAILED) notify(tr("上传失败：", "Upload failed: ") + task.fileName + " · " + error)
    }

    private fun progress(id: String, sent: Long) {
        val task = _tasks.value.firstOrNull { it.id == id } ?: return
        val now = System.currentTimeMillis()
        val mark = marks.computeIfAbsent(id) { ProgressMark(now, 0, 0.0) }
        val elapsed = (now - mark.time).coerceAtLeast(1)
        var speed = mark.speed
        if (elapsed >= 250) {
            val instant = (sent - mark.bytes) * 1000.0 / elapsed
            speed = if (mark.speed <= 0.0) instant else mark.speed * 0.7 + instant * 0.3
            marks[id] = ProgressMark(now, sent, speed)
        } else if (sent < task.size && elapsed < 120) {
            return
        }
        val eta = if (speed > 1.0) ((task.size - sent) / speed).toLong().coerceAtLeast(0) else -1
        update(id) { it.copy(bytesSent = sent, speed = speed, etaSeconds = eta) }
    }

    private suspend fun attachNative(target: UploadTarget, extra: UploadFile) {
        val stem = extra.remoteName.substringBeforeLast('.')
        val audio = files.entries.firstOrNull { (id, file) ->
            file.kind == UploadKind.AUDIO &&
                targets[id]?.account?.key == target.account.key &&
                targets[id]?.remoteDir == target.remoteDir &&
                file.remoteName.substringBeforeLast('.') == stem
        }?.value ?: return
        nativeAttach(target.account, audio, extra)
    }

    private fun update(id: String, change: (UploadTask) -> UploadTask) {
        _tasks.update { list -> list.map { if (it.id == id) change(it) else it } }
    }

    private fun hashOf(path: Path): String {
        val size = runCatching { Files.size(path) }.getOrDefault(0L)
        val modified = runCatching { Files.getLastModifiedTime(path).toMillis() }.getOrDefault(0L)
        val key = "$path|$size|$modified"
        return hashes.computeIfAbsent(key) {
            val digest = MessageDigest.getInstance("SHA-256")
            Files.newInputStream(path).use { input ->
                val buffer = ByteArray(128 * 1024)
                while (true) {
                    val read = input.read(buffer)
                    if (read < 0) break
                    digest.update(buffer, 0, read)
                }
            }
            digest.digest().joinToString("") { "%02x".format(it) }
        }
    }

    private fun canonical(target: UploadTarget, name: String, size: Long, hash: String): String =
        transportKey(target) + "|" + davJoin(target.remoteDir, name) + "|" + size + "|" + hash

    private fun transportKey(target: UploadTarget): String = when (target.transport.kind) {
        "sftp" -> "sftp://${target.transport.host}:${target.transport.defaultPort}${target.transport.basePath.trimEnd('/')}"
        "smb" -> "smb://${target.transport.host}/${target.transport.share}${target.transport.basePath.trimEnd('/')}"
        else -> target.transport.url.trimEnd('/')
    }

    private fun transportFor(target: UploadTarget): UploadTransport {
        transportFactory?.let { return it(target.transport, target.password) }
        return when (target.transport.kind) {
            "sftp" -> SftpTransport(target.transport, target.password, knownHosts)
            "smb" -> SmbTransport(target.transport, target.password)
            else -> WebDavClient(WebDavConfig(target.transport.url, target.transport.user, target.transport.basePath), target.password)
        }
    }

    private fun uniqueName(name: String, taken: Set<String>): String {
        val dot = name.lastIndexOf('.')
        val stem = if (dot > 0) name.substring(0, dot) else name
        val ext = if (dot > 0) name.substring(dot) else ""
        var n = 2
        while (true) {
            val candidate = "$stem ($n)$ext"
            if (candidate !in taken) return candidate
            n++
        }
    }

    private data class ProgressMark(val time: Long, val bytes: Long, val speed: Double)
}

/** Joins two WebDAV paths and removes traversal segments. */
internal fun davJoin(parent: String, child: String): String {
    val raw = if (child.startsWith("/")) child else parent.trimEnd('/') + "/" + child
    val stack = mutableListOf<String>()
    for (part in raw.replace('\\', '/').split('/')) {
        when (part) {
            "", "." -> Unit
            ".." -> if (stack.isNotEmpty()) stack.removeAt(stack.size - 1)
            else -> stack += part
        }
    }
    return "/" + stack.joinToString("/")
}

/**
 * Resolves an upload path against the channel root. "/" means the root itself, a path below
 * the root is used as-is, and an unrelated absolute path is treated as the user's explicit
 * target (so a selected server folder is not silently glued onto the root).
 */
internal fun transportPath(base: String, path: String): String {
    val root = davJoin("/", base)
    val raw = path.trim()
    if (raw.isEmpty() || raw == "/" || raw == ".") return root
    val target = davJoin("/", raw)
    if (root == "/" || target == root || target.startsWith(root.trimEnd('/') + "/")) return target
    // Keep uploads strictly inside the configured channel root: `target` is already normalized
    // (no `..` segments), so joining onto `root` can never pop segments off `root`.
    return davJoin(root, target.trimStart('/'))
}

/** Each attempt owns exactly one temporary file. Retries always read the original. */
internal fun UploadFile.convertedLyrics(): Path? {
    if (lyricCodePage == 0) return null
    require(kind == UploadKind.LYRICS)
    val charset = when (lyricCodePage) {
        1200 -> "UTF-16LE"
        1201 -> "UTF-16BE"
        12000 -> "UTF-32LE"
        12001 -> "UTF-32BE"
        54936 -> "GB18030"
        950 -> "Big5"
        932 -> "windows-31j"
        51949 -> "EUC-KR"
        1252 -> "windows-1252"
        28591 -> "ISO-8859-1"
        else -> error("Unsupported lyric encoding")
    }
    val limit = 4 * 1024 * 1024
    val bytes = Files.newInputStream(path).use { it.readNBytes(limit + 1) }
    require(bytes.size <= limit)
    val text = java.nio.charset.Charset.forName(charset).newDecoder()
        .decode(java.nio.ByteBuffer.wrap(bytes)).toString().removePrefix("\uFEFF")
    val suffix = remoteName.substringAfterLast('.').lowercase()
    require(suffix in setOf("lrc", "srt", "vtt", "txt"))
    val temp = Files.createTempFile("aurora-upload-", ".$suffix")
    try {
        Files.writeString(temp, text)
        return temp
    } catch (error: Throwable) {
        Files.deleteIfExists(temp)
        throw error
    }
}
