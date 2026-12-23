package aurora.core.audio

import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

/** Bounded retry policy for transient server-stream failures; no automatic retry for local or permanent HTTP errors. */
internal object AutoRetryPolicy {
    const val MAX_ATTEMPTS = 2

    fun delayMs(attempt: Int): Long = when (attempt) {
        1 -> 1_000L
        2 -> 3_000L
        else -> 0L
    }

    fun retryable(track: Track?, error: String): Boolean {
        if (track == null) return false
        val networked = track.streamUrl.startsWith("http", ignoreCase = true) || track.source.isNotBlank()
        if (!networked) return false
        val text = error.lowercase()
        // A 4xx usually means the URL/token is permanently wrong; retrying only hides it.
        return listOf("403", "404", "410", "401", "forbidden", "not found", "unauthorized")
            .none { text.contains(it) }
    }

    /** Next queue entry after an unrecoverable stream failure; never repeats the failed entry. */
    fun nextIndex(index: Int, size: Int, shuffle: Boolean, loopAll: Boolean): Int? {
        if (size <= 1 || index !in 0 until size) return null
        if (shuffle) {
            return (0 until size).filter { it != index }.randomOrNull()
        }
        if (index < size - 1) return index + 1
        return if (loopAll) 0 else null
    }
}
