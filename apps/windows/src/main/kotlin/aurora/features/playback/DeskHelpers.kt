package aurora.features.playback

import java.nio.file.Path
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*

internal fun clock(ms: Long) = "%d:%02d".format(ms / 60000, ms / 1000 % 60)

/** Tolerates legacy or hand-edited ids that are not valid paths. */
internal fun pathOf(text: String): Path? = try { Path.of(text) } catch (_: Exception) { null }

internal fun cacheDirectoryPath(custom: String, sessionPath: Path): Path {
    val chosen = custom.trim()
    if (chosen.isNotEmpty()) {
        pathOf(chosen)?.let { return it.toAbsolutePath().normalize() }
    }
    return sessionPath.parent.resolve("audio-cache")
}

private val videoBackgroundExtensions = setOf("mp4", "webm", "mov", "mkv", "avi", "m4v")

/** Detects a video background from a file name or URL path, ignoring query/fragment suffixes. */
internal fun isVideoBackground(value: String): Boolean {
    val path = value.trim().substringBefore('?').substringBefore('#').substringAfterLast('/')
    return path.substringAfterLast('.', "").lowercase() in videoBackgroundExtensions
}
