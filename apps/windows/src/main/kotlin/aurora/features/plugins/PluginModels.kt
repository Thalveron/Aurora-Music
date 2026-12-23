package aurora.features.plugins

import kotlinx.serialization.Serializable

@Serializable
enum class PluginProtocol {
    MUSICFREE,
    LX_MUSIC,
    UNKNOWN,
}

@Serializable
data class PluginMetadata(
    val id: String,
    val name: String,
    val version: String = "0.0.0",
    val author: String = "",
    val description: String = "",
    val srcUrl: String = "",
    val homepage: String = "",
    val protocol: PluginProtocol = PluginProtocol.UNKNOWN,
    val supportedSearchTypes: List<String> = emptyList(),
    val supportedQualities: List<String> = emptyList(),
    val supportedSources: List<String> = emptyList(),
    val enabled: Boolean = true,
    val priority: Int = 0,
    val subscriptionUrl: String = "",
    val lastError: String = "",
    val lastUpdatedAt: Long = 0L,
    val fileName: String = "",
) {
    val supportsSearch: Boolean
        get() = protocol == PluginProtocol.MUSICFREE &&
            (supportedSearchTypes.isEmpty() || supportedSearchTypes.any { it.equals("music", ignoreCase = true) })
}

@Serializable
data class PluginSubscription(
    val url: String,
    val name: String = "",
    val lastRefreshedAt: Long = 0L,
    val pluginCount: Int = 0,
    val lastError: String = "",
)

@Serializable
data class PluginStoreData(
    val plugins: List<PluginMetadata> = emptyList(),
    val subscriptions: List<PluginSubscription> = emptyList(),
    val autoResolveWithLx: Boolean = true,
)

@Serializable
data class PluginTrack(
    val id: String,
    val pluginId: String,
    val pluginName: String,
    val title: String,
    val artist: String = "",
    val album: String = "",
    val artworkUrl: String = "",
    val durationMs: Long = 0L,
    val qualities: List<String> = emptyList(),
    val sourceHint: String = "",
    val rawJson: String = "{}",
) {
    val trackKey: String
        get() {
            val src = "plugin:$pluginId"
            return "${src.length}:$src$id"
        }
}

@Serializable
data class PluginSearchResult(
    val pluginId: String,
    val pluginName: String,
    val items: List<PluginTrack> = emptyList(),
    val isEnd: Boolean = true,
    val error: String? = null,
)

@Serializable
data class PluginMediaSource(
    val url: String,
    val headers: Map<String, String> = emptyMap(),
    val userAgent: String = "",
    val quality: String = "",
    val format: String = "",
    val resolvedByPluginId: String = "",
)

@Serializable
data class PluginLyricResult(
    val rawLrc: String = "",
    val translation: String = "",
)

@Serializable
data class PluginTopListItem(
    val id: String,
    val title: String,
    val description: String = "",
    val coverImg: String = "",
    val rawJson: String = "{}",
)

@Serializable
data class PluginTopListGroup(
    val title: String,
    val data: List<PluginTopListItem> = emptyList(),
)

@Serializable
data class PluginAlbumInfo(
    val id: String,
    val title: String,
    val artist: String = "",
    val artworkUrl: String = "",
    val description: String = "",
    val tracks: List<PluginTrack> = emptyList(),
    val isEnd: Boolean = true,
)

@Serializable
data class PluginSheetInfo(
    val id: String,
    val title: String,
    val description: String = "",
    val artworkUrl: String = "",
    val tracks: List<PluginTrack> = emptyList(),
    val isEnd: Boolean = true,
)

data class PluginInspectionResult(
    val protocol: PluginProtocol,
    val name: String,
    val version: String,
    val author: String,
    val description: String,
    val srcUrl: String,
    val homepage: String,
    val supportedSearchTypes: List<String>,
    val supportedQualities: List<String>,
    val supportedSources: List<String>,
)

data class PluginImportOutcome(
    val added: List<PluginMetadata> = emptyList(),
    val updated: List<PluginMetadata> = emptyList(),
    val skipped: Int = 0,
    val failed: List<String> = emptyList(),
    val isSubscription: Boolean = false,
    val subscriptionUrl: String = "",
    val isBackup: Boolean = false,
)

@Serializable
data class PluginBackupSubscriptionEntry(
    val url: String,
    val name: String = "",
)

@Serializable
data class PluginBackupEntry(
    val id: String = "",
    val name: String = "",
    val protocol: PluginProtocol = PluginProtocol.UNKNOWN,
    val version: String = "0.0.0",
    val author: String = "",
    val description: String = "",
    val enabled: Boolean = true,
    val priority: Int = 0,
    val srcUrl: String = "",
    val homepage: String = "",
    val subscriptionUrl: String = "",
    val script: String = "",
)

@Serializable
data class PluginBackupBundle(
    val format: String = "aurora-plugin-backup",
    val schemaVersion: Int = 1,
    val exportedAt: Long = 0L,
    val autoResolveWithLx: Boolean = true,
    val subscriptions: List<PluginBackupSubscriptionEntry> = emptyList(),
    val plugins: List<PluginBackupEntry> = emptyList(),
)
