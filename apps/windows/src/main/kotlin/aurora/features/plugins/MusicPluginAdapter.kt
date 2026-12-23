package aurora.features.plugins

/**
 * Unified adapter interface for all supported third-party music plugin protocols.
 *
 * Every protocol (MusicFree .js, LX Music .js, and future protocols) normalizes its
 * results into Aurora's standard [PluginTrack], [PluginMediaSource], and [PluginLyricResult]
 * models so playback, search, and UI stay protocol-agnostic.
 */
interface MusicPluginAdapter {
    val protocol: PluginProtocol
    val supportsSearch: Boolean

    suspend fun inspect(script: String, sourceHint: String = ""): PluginInspectionResult

    suspend fun search(
        plugin: PluginMetadata,
        script: String,
        query: String,
        page: Int = 1,
        type: String = "music",
        timeoutMs: Long = PluginSecurity.DEFAULT_TIMEOUT_MS,
    ): PluginSearchResult

    suspend fun getMediaSource(
        plugin: PluginMetadata,
        script: String,
        item: PluginTrack,
        quality: String = "standard",
        timeoutMs: Long = PluginSecurity.DEFAULT_TIMEOUT_MS,
    ): PluginMediaSource?

    suspend fun getLyric(
        plugin: PluginMetadata,
        script: String,
        item: PluginTrack,
    ): PluginLyricResult?

    // Optional extension hooks for top lists, albums, artist works, and music sheets.
    suspend fun getTopLists(
        plugin: PluginMetadata,
        script: String,
        timeoutMs: Long = PluginSecurity.DEFAULT_TIMEOUT_MS,
    ): List<PluginTopListGroup> = emptyList()

    suspend fun getTopListDetail(
        plugin: PluginMetadata,
        script: String,
        topListItem: PluginTopListItem,
        page: Int = 1,
        timeoutMs: Long = PluginSecurity.DEFAULT_TIMEOUT_MS,
    ): List<PluginTrack> = emptyList()

    /**
     * Fetches hot/popular tracks from a plugin's top lists in a single sandbox session when possible.
     */
    suspend fun fetchHotTracks(
        plugin: PluginMetadata,
        script: String,
        limit: Int = 16,
        timeoutMs: Long = 4_500L,
    ): List<PluginTrack> = emptyList()

    suspend fun getAlbumInfo(
        plugin: PluginMetadata,
        script: String,
        albumId: String,
        rawJson: String = "{}",
    ): PluginAlbumInfo? = null

    suspend fun getArtistWorks(
        plugin: PluginMetadata,
        script: String,
        artistId: String,
        page: Int = 1,
        type: String = "music",
        rawJson: String = "{}",
    ): PluginSearchResult = PluginSearchResult(plugin.id, plugin.name, emptyList(), isEnd = true)

    suspend fun getMusicSheetInfo(
        plugin: PluginMetadata,
        script: String,
        sheetId: String,
        page: Int = 1,
        rawJson: String = "{}",
    ): PluginSheetInfo? = null
}

internal object PluginProtocolDetector {
    private val lxHeaderRx = Regex("""@name\s+.+""", RegexOption.IGNORE_CASE)
    private val lxApiRx = Regex("""\b(?:globalThis\s*\.\s*)?lx\s*\.\s*(?:on|send|EVENT_NAMES|request|currentScriptInfo)\b""")
    private val musicFreeRx = Regex("""module\s*\.\s*exports\b""")
    private val musicFreeFieldsRx = Regex("""\b(?:platform|getMediaSource|supportedSearchType|getLyric)\b""")

    /**
     * Automatically identifies the plugin protocol from script content without requiring
     * manual user selection.
     */
    fun detect(script: String): PluginProtocol {
        val hasLxApi = lxApiRx.containsMatchIn(script)
        val hasLxHeader = lxHeaderRx.containsMatchIn(script)
        val hasModuleExports = musicFreeRx.containsMatchIn(script)
        val hasMfFields = musicFreeFieldsRx.containsMatchIn(script)

        return when {
            hasLxApi -> PluginProtocol.LX_MUSIC
            hasModuleExports && hasMfFields -> PluginProtocol.MUSICFREE
            hasModuleExports -> PluginProtocol.MUSICFREE
            hasLxHeader -> PluginProtocol.LX_MUSIC
            else -> PluginProtocol.UNKNOWN
        }
    }
}
