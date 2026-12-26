package aurora.features.plugins

import java.util.concurrent.CopyOnWriteArrayList

data class PluginAvailabilityResult(
    val available: Boolean,
    val protocol: PluginProtocol,
    val detail: String = "",
    val latencyMs: Long = 0L,
    val remoteChecked: Boolean = false,
)

/**
 * Unified extensible adapter contract for third-party music source plugin formats
 * (MusicFree subscription JSON / single .js, LX Music .js, and future community formats).
 *
 * Security & neutrality invariant:
 * - Zero built-in third-party plugin scripts or subscription URLs exist anywhere here.
 * - All network operations run strictly through unauthenticated public HTTPS + SafePublicDns.
 */
interface PluginSourceAdapter {
    val protocol: PluginProtocol
    val displayName: String

    fun canHandleScript(script: String): Boolean

    fun inspectScript(
        script: String,
        fallbackName: String = "",
        sourceUrl: String = "",
    ): PluginInspectionResult

    fun canHandleSubscription(rawPayload: String): Boolean = false

    fun parseSubscription(
        rawPayload: String,
        fallbackName: String = "",
    ): ParsedSubscriptionManifest? = null

    fun validateScriptAvailability(
        script: String,
        metadata: PluginMetadata,
    ): PluginAvailabilityResult
}

internal object LxMusicPluginSourceAdapter : PluginSourceAdapter {
    private val lxHeaderRx = Regex("""(?m)^\s*\*?\s*@(\w+)\s+(.+)$""")
    private val lxSignalRx = Regex("""\b(?:globalThis\s*\.\s*lx|EVENT_NAMES|lx\s*\.\s*(?:on|send|request|currentScriptInfo))\b""")

    override val protocol: PluginProtocol = PluginProtocol.LX_MUSIC
    override val displayName: String = "LX Music"

    override fun canHandleScript(script: String): Boolean {
        val header = script.take(8_192)
        val hasNameTag = lxHeaderRx.findAll(header).any { it.groupValues[1].equals("name", ignoreCase = true) }
        return lxSignalRx.containsMatchIn(header) || hasNameTag
    }

    override fun inspectScript(
        script: String,
        fallbackName: String,
        sourceUrl: String,
    ): PluginInspectionResult {
        val header = script.take(8_192)
        val tags = HashMap<String, String>()
        for (m in lxHeaderRx.findAll(header)) {
            tags.putIfAbsent(m.groupValues[1].lowercase(), m.groupValues[2].trim())
        }
        return PluginInspectionResult(
            protocol = PluginProtocol.LX_MUSIC,
            name = (tags["name"] ?: fallbackName).trim().ifBlank { "Unnamed Plugin" },
            version = tags["version"].orEmpty().ifBlank { "0.0.0" },
            author = tags["author"].orEmpty(),
            description = tags["description"].orEmpty(),
            srcUrl = sourceUrl,
            homepage = tags["homepage"].orEmpty(),
            supportedSearchTypes = emptyList(),
            supportedQualities = emptyList(),
            supportedSources = emptyList(),
        )
    }

    override fun validateScriptAvailability(
        script: String,
        metadata: PluginMetadata,
    ): PluginAvailabilityResult {
        val trimmed = script.trim()
        if (trimmed.isEmpty()) {
            return PluginAvailabilityResult(
                available = false,
                protocol = protocol,
                detail = "Empty plugin script",
            )
        }
        val hasRuntimeHook = lxSignalRx.containsMatchIn(trimmed)
        return if (hasRuntimeHook) {
            PluginAvailabilityResult(
                available = true,
                protocol = protocol,
                detail = "LX Music script ready",
            )
        } else {
            PluginAvailabilityResult(
                available = false,
                protocol = protocol,
                detail = "Missing LX Music runtime hooks",
            )
        }
    }
}

internal object MusicFreePluginSourceAdapter : PluginSourceAdapter {
    private val jsPropRx = Regex("""\b(platform|version|author|srcUrl|description|homepage)\s*:\s*['"]([^'"]+)['"]""")
    private val mfSignalRx = Regex("""\b(?:module\s*\.\s*exports|getMediaSource|getLyric|search)\b""")

    override val protocol: PluginProtocol = PluginProtocol.MUSICFREE
    override val displayName: String = "MusicFree"

    override fun canHandleScript(script: String): Boolean {
        val header = script.take(8_192)
        val hasPlatformProp = jsPropRx.findAll(header).any { it.groupValues[1] == "platform" }
        return hasPlatformProp || mfSignalRx.containsMatchIn(header)
    }

    override fun inspectScript(
        script: String,
        fallbackName: String,
        sourceUrl: String,
    ): PluginInspectionResult {
        val header = script.take(8_192)
        val props = HashMap<String, String>()
        for (m in jsPropRx.findAll(header)) {
            props.putIfAbsent(m.groupValues[1], m.groupValues[2].trim())
        }
        return PluginInspectionResult(
            protocol = PluginProtocol.MUSICFREE,
            name = (props["platform"] ?: fallbackName).trim().ifBlank { "Unnamed Plugin" },
            version = props["version"].orEmpty().ifBlank { "0.0.0" },
            author = props["author"].orEmpty(),
            description = props["description"].orEmpty(),
            srcUrl = props["srcUrl"].orEmpty().ifBlank { sourceUrl },
            homepage = props["homepage"].orEmpty(),
            supportedSearchTypes = listOf("music"),
            supportedQualities = emptyList(),
            supportedSources = emptyList(),
        )
    }

    override fun canHandleSubscription(rawPayload: String): Boolean =
        PluginSubscriptionManager.looksLikeSubscriptionJson(rawPayload)

    override fun parseSubscription(
        rawPayload: String,
        fallbackName: String,
    ): ParsedSubscriptionManifest? = runCatching {
        PluginSubscriptionManager.parseManifest(rawPayload, fallbackName)
    }.getOrNull()

    override fun validateScriptAvailability(
        script: String,
        metadata: PluginMetadata,
    ): PluginAvailabilityResult {
        val trimmed = script.trim()
        if (trimmed.isEmpty()) {
            return PluginAvailabilityResult(
                available = false,
                protocol = protocol,
                detail = "Empty plugin script",
            )
        }
        val hasExport = mfSignalRx.containsMatchIn(trimmed)
        return if (hasExport) {
            PluginAvailabilityResult(
                available = true,
                protocol = protocol,
                detail = "MusicFree script ready",
            )
        } else {
            PluginAvailabilityResult(
                available = false,
                protocol = protocol,
                detail = "Missing MusicFree exports",
            )
        }
    }
}

/**
 * Registry of [PluginSourceAdapter] implementations supporting MusicFree and LX Music out of the
 * box (with zero built-in plugin URLs) and open for additional format adapters via [register].
 */
internal object PluginSourceAdapterRegistry {
    private val customAdapters = CopyOnWriteArrayList<PluginSourceAdapter>()

    val builtInAdapters: List<PluginSourceAdapter> = listOf(
        LxMusicPluginSourceAdapter,
        MusicFreePluginSourceAdapter,
    )

    fun allAdapters(): List<PluginSourceAdapter> = customAdapters + builtInAdapters

    fun register(adapter: PluginSourceAdapter) {
        if (customAdapters.none { it === adapter }) {
            customAdapters.add(adapter)
        }
    }

    fun unregister(adapter: PluginSourceAdapter) {
        customAdapters.remove(adapter)
    }

    fun adapterForScript(script: String): PluginSourceAdapter? =
        allAdapters().firstOrNull { it.canHandleScript(script) }

    fun adapterForProtocol(protocol: PluginProtocol): PluginSourceAdapter? =
        allAdapters().firstOrNull { it.protocol == protocol }

    fun inspectScript(
        script: String,
        fallbackName: String = "",
        sourceUrl: String = "",
    ): PluginInspectionResult {
        val adapter = adapterForScript(script)
        if (adapter != null) {
            return adapter.inspectScript(script, fallbackName, sourceUrl)
        }
        return PluginInspectionResult(
            protocol = PluginProtocol.UNKNOWN,
            name = fallbackName.trim().ifBlank { "Unnamed Plugin" },
            version = "0.0.0",
            author = "",
            description = "",
            srcUrl = sourceUrl,
            homepage = "",
            supportedSearchTypes = emptyList(),
            supportedQualities = emptyList(),
            supportedSources = emptyList(),
        )
    }

    fun parseSubscription(
        rawPayload: String,
        fallbackName: String = "",
    ): ParsedSubscriptionManifest? {
        for (adapter in allAdapters()) {
            if (adapter.canHandleSubscription(rawPayload)) {
                val parsed = adapter.parseSubscription(rawPayload, fallbackName)
                if (parsed != null) return parsed
            }
        }
        return null
    }

    fun validateScriptAvailability(
        script: String,
        metadata: PluginMetadata,
    ): PluginAvailabilityResult {
        val adapter = adapterForProtocol(metadata.protocol) ?: adapterForScript(script)
        return adapter?.validateScriptAvailability(script, metadata)
            ?: PluginAvailabilityResult(
                available = script.isNotBlank(),
                protocol = metadata.protocol,
                detail = if (script.isNotBlank()) "Generic JS script present" else "Empty script",
            )
    }
}
