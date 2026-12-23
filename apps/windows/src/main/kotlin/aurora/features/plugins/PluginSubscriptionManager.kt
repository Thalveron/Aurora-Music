package aurora.features.plugins

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

data class SubscriptionPluginEntry(
    val name: String,
    val url: String,
    val version: String = "",
    val author: String = "",
    val description: String = "",
)

data class ParsedSubscriptionManifest(
    val name: String,
    val entries: List<SubscriptionPluginEntry>,
)

/**
 * Parses standard MusicFree / community plugin subscription JSON manifests and provides
 * semantic version comparison and deduplication.
 */
internal object PluginSubscriptionManager {
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }

    fun looksLikeSubscriptionJson(text: String): Boolean {
        val trimmed = text.trimStart('\uFEFF', ' ', '\t', '\r', '\n')
        return trimmed.startsWith("{") || trimmed.startsWith("[")
    }

    fun parseManifest(rawJson: String, fallbackName: String = ""): ParsedSubscriptionManifest {
        val root = json.parseToJsonElement(rawJson)
        val (name, array) = when (root) {
            is JsonObject -> {
                val manifestName = (root["name"] as? JsonPrimitive)?.content.orEmpty().ifBlank { fallbackName }
                val arr = (root["plugins"] as? JsonArray)
                    ?: (root["data"] as? JsonArray)
                    ?: (root["items"] as? JsonArray)
                    ?: throw IllegalArgumentException("Subscription JSON does not contain a 'plugins' array")
                manifestName to arr
            }
            is JsonArray -> fallbackName to root
            else -> throw IllegalArgumentException("Unsupported subscription JSON root")
        }

        val seenUrls = LinkedHashSet<String>()
        val entries = ArrayList<SubscriptionPluginEntry>()
        for (el in array) {
            val obj = el as? JsonObject ?: continue
            val url = obj.str("url").ifBlank { obj.str("srcUrl") }.trim()
            if (url.isEmpty()) continue
            val normalizedUrl = url.lowercase()
            if (!seenUrls.add(normalizedUrl)) continue
            entries += SubscriptionPluginEntry(
                name = obj.str("name").ifBlank { obj.str("platform") },
                url = url,
                version = obj.str("version"),
                author = obj.str("author"),
                description = obj.str("description").ifBlank { obj.str("desc") },
            )
        }
        return ParsedSubscriptionManifest(name = name, entries = entries)
    }

    /**
     * Compares two version strings (e.g. "1.2.10" vs "1.2.3").
     * Returns > 0 if [a] is newer than [b], 0 if equal, < 0 if older.
     */
    fun compareVersions(a: String, b: String): Int {
        val pa = a.trim().removePrefix("v").removePrefix("V").split('.', '-', '_')
        val pb = b.trim().removePrefix("v").removePrefix("V").split('.', '-', '_')
        val len = maxOf(pa.size, pb.size)
        for (i in 0 until len) {
            val sa = pa.getOrElse(i) { "0" }
            val sb = pb.getOrElse(i) { "0" }
            val na = sa.toLongOrNull()
            val nb = sb.toLongOrNull()
            val cmp = if (na != null && nb != null) na.compareTo(nb) else sa.compareTo(sb, ignoreCase = true)
            if (cmp != 0) return cmp
        }
        return 0
    }

    private fun JsonObject.str(key: String): String =
        (this[key] as? JsonPrimitive)?.content.orEmpty()
}
