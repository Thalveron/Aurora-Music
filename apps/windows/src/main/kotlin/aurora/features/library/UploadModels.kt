package aurora.features.library

import kotlinx.serialization.Serializable
import java.nio.file.Files
import java.nio.file.Path
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.playback.*

/**
 * Upload channel settings are kept per account, never per protocol: two accounts on the same
 * server can point at different WebDAV roots and must not share a password.
 */
@Serializable
data class WebDavConfig(
    val url: String = "",
    val user: String = "",
    val basePath: String = "/",
) {
    val configured: Boolean get() = url.isNotBlank() && user.isNotBlank()
}

/**
 * One upload channel for one account. Kept per account so two accounts on the same server can
 * use different endpoints/credentials; [kind] selects the transport implementation.
 */
@Serializable
data class TransportConfig(
    val kind: String = "webdav",
    val url: String = "",
    val lanUrl: String = "",
    val wanUrl: String = "",
    val lanHost: String = "",
    val host: String = "",
    val port: Int = 0,
    val share: String = "",
    val domain: String = "",
    val user: String = "",
    val basePath: String = "/",
) {
    val label: String get() = when (kind) { "sftp" -> "SFTP"; "smb" -> "SMB"; else -> "WebDAV" }
    val effectiveWanUrl: String get() = wanUrl.trim().ifBlank { url.trim() }
    val effectiveLanUrl: String get() = lanUrl.trim()
    val configured: Boolean get() = when (kind) {
        "sftp" -> (lanHost.isNotBlank() || host.isNotBlank()) && user.isNotBlank()
        "smb" -> host.isNotBlank() && share.isNotBlank()
        else -> (lanUrl.isNotBlank() || wanUrl.isNotBlank() || url.isNotBlank()) && user.isNotBlank()
    }
    val defaultPort: Int get() = if (port > 0) port else if (kind == "sftp") 22 else 0
}

@Serializable
data class UploadSettings(
    val transports: Map<String, TransportConfig> = emptyMap(),
    /** Legacy WebDAV settings from 0.4.47; read once and migrated in [Desk.transportConfig]. */
    val webdav: Map<String, WebDavConfig> = emptyMap(),
)

@Serializable
data class UploadLogEntry(
    val at: Long = 0,
    val account: String = "",
    val server: String = "",
    val remoteDir: String = "",
    val fileName: String = "",
    val kind: String = "",
    val status: String = "",
    val error: String = "",
)

internal enum class UploadKind(val label: String) {
    AUDIO("歌曲"), LYRICS("LRC 歌词"), ENHANCED("增强歌词"), COVER("专辑封面");

    fun text(): String = when (this) {
        AUDIO -> tr("歌曲", "Song")
        LYRICS -> tr("LRC 歌词", "LRC lyrics")
        ENHANCED -> tr("增强歌词", "Enhanced lyrics")
        COVER -> tr("专辑封面", "Album art")
    }
}

internal enum class UploadStatus(val label: String) {
    QUEUED("排队"), HASHING("校验"), RUNNING("上传中"), DONE("完成"),
    FAILED("失败"), CANCELLED("已取消"), SKIPPED("已跳过"),
    RETRY("重试中"), PAUSED("已暂停");

    fun text(): String = when (this) {
        QUEUED -> tr("排队", "Queued")
        HASHING -> tr("校验", "Verifying")
        RUNNING -> tr("上传中", "Uploading")
        DONE -> tr("完成", "Done")
        FAILED -> tr("失败", "Failed")
        CANCELLED -> tr("已取消", "Cancelled")
        SKIPPED -> tr("已跳过", "Skipped")
        RETRY -> tr("重试中", "Retrying")
        PAUSED -> tr("已暂停", "Paused")
    }
}

internal enum class ConflictStrategy(val label: String) {
    SKIP("跳过同名"), OVERWRITE("覆盖"), RENAME("重命名");

    fun text(): String = when (this) {
        SKIP -> tr("跳过同名", "Skip duplicates")
        OVERWRITE -> tr("覆盖", "Overwrite")
        RENAME -> tr("重命名", "Rename")
    }
}

/** One local file prepared for upload, with the name it will keep on the server. */
internal data class UploadFile(
    val kind: UploadKind,
    val path: Path,
    val remoteName: String,
    val title: String = "",
    val artist: String = "",
    val lyricCodePage: Int = 0,
) {
    val size: Long get() = runCatching { Files.size(path) }.getOrDefault(0L)
}

/** One account + one directory that the user explicitly selected. */
internal data class UploadTarget(
    val account: Account,
    val serverLabel: String,
    val remoteDir: String,
    val transport: TransportConfig,
    val password: String,
    val library: String = "",
    val routeLabel: String = "",
)

internal data class UploadTask(
    val id: String,
    val accountKey: String,
    val serverLabel: String,
    val accountLabel: String,
    val remoteDir: String,
    val fileName: String,
    val kind: UploadKind,
    val size: Long,
    /** SFTP/SMB can resume from a .part offset; WebDAV cannot. */
    val resumable: Boolean = false,
    val status: UploadStatus = UploadStatus.QUEUED,
    val bytesSent: Long = 0,
    val speed: Double = 0.0,
    val etaSeconds: Long = -1,
    val error: String = "",
    val attempts: Int = 1,
    val startedAt: Long = 0,
    val finishedAt: Long = 0,
    val routeLabel: String = "",
) {
    val finished: Boolean get() = status in setOf(
        UploadStatus.DONE, UploadStatus.FAILED, UploadStatus.CANCELLED, UploadStatus.SKIPPED,
    )
    val progress: Float get() = if (size <= 0) 0f else (bytesSent.toFloat() / size).coerceIn(0f, 1f)
}
