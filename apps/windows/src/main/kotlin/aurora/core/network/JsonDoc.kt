package aurora.core.network

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Small helpers over kotlinx.serialization for the Jellyfin and Plex adapters.
 *
 * Both used to scrape responses with regular expressions, which broke as soon as an object
 * contained nested objects (Plex `Media`/`Part`, Emby `CompletedInstallations`). Parsing the
 * document properly removes that whole class of bugs.
 */
internal object JsonDoc {
    private val parser = Json { ignoreUnknownKeys = true; isLenient = true; coerceInputValues = true }

    fun parse(text: String): JsonElement? = runCatching { parser.parseToJsonElement(text) }.getOrNull()

    fun obj(text: String): JsonObject? = parse(text) as? JsonObject

    /** Plex wraps everything in MediaContainer; helpers below look inside it when present. */
    fun mediaContainer(text: String): JsonObject? = obj(text)?.let { (it["MediaContainer"] as? JsonObject) ?: it }
}

internal fun JsonObject.str(key: String): String =
    decodeLiteralUnicodeEscapes((this[key] as? JsonPrimitive)?.contentOrNull.orEmpty())

internal fun JsonObject.int(key: String): Int =
    (this[key] as? JsonPrimitive)?.intOrNull ?: 0

internal fun JsonObject.bool(key: String): Boolean =
    (this[key] as? JsonPrimitive)?.booleanOrNull ?: false

internal fun JsonObject.obj(key: String): JsonObject? = this[key] as? JsonObject

/** Arrays of objects under [key]; a single object is accepted as a one-element list. */
internal fun JsonObject.objects(key: String): List<JsonObject> = when (val node = this[key]) {
    is JsonArray -> node.mapNotNull { it as? JsonObject }
    is JsonObject -> listOf(node)
    else -> emptyList()
}
