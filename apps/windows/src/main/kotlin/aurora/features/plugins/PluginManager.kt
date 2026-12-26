package aurora.features.plugins

import aurora.core.logging.DiagLogger
import aurora.core.network.HttpClients
import kotlinx.coroutines.CancellationException
import okhttp3.OkHttpClient
import okhttp3.Request
import aurora.features.library.Track
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import java.io.File
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.time.Duration
import java.util.HexFormat
import java.util.concurrent.ConcurrentHashMap
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Central manager for Aurora Music's multi-protocol third-party plugin system.
 *
 * Responsibilities:
 * - Persisting plugin metadata, priority order, subscriptions, and downloaded `.js` scripts
 *   under `%LocalAppData%\AuroraMusicWindows\plugins\`.
 * - Auto-detecting protocol (`MusicFree` vs `LX Music`) on import.
 * - Executing each plugin call with independent timeout, exception isolation, and redacted logging.
 * - Caching plugin search result tracks so playback and lyrics lookups can resolve them cleanly.
 */
internal class PluginManager(
    private val rootDir: File,
) : AutoCloseable {
    private val json = Json { prettyPrint = true; ignoreUnknownKeys = true; encodeDefaults = true }
    private val storeFile = File(rootDir, "store.json")
    private val scriptsDir = File(rootDir, "scripts").apply { mkdirs() }
    private val lock = Any()
    private val refreshMutex = Mutex()

    private val musicFreeAdapter = MusicFreeAdapter()
    private val lxMusicAdapter = LxMusicAdapter()
    val streamProxy = PluginStreamProxy()

    private val httpClient: OkHttpClient
        get() = if (PluginSecurity.allowLoopbackForTests) {
            HttpClients.externalClientForTests(dns = okhttp3.Dns.SYSTEM, allowLoopbackHttp = true, timeoutSeconds = 12L)
        } else {
            HttpClients.externalPublicClient(12L)
        }

    @Volatile
    private var store: PluginStoreData = loadStore()

    private data class CachedPluginTrack(
        val track: PluginTrack,
        @Volatile var lastAccessAt: Long = System.currentTimeMillis(),
    )

    private data class CachedPlayableUrl(
        val playableUrl: String,
        val source: PluginMediaSource,
        val pluginId: String,
        val resolvedAt: Long = System.currentTimeMillis(),
    )

    /** In-memory cache of recently discovered plugin tracks, keyed by `Track.key` (`plugin:<id>`). */
    private val trackCache = ConcurrentHashMap<String, CachedPluginTrack>()

    /** Short-lived cache of resolved playable URLs so immediate playback after `plugins.play` avoids double resolution. */
    private val resolvedUrlCache = ConcurrentHashMap<String, CachedPlayableUrl>()

    /** In-memory cache for online hot/top-list tracks blended into Home Random Picks (45-minute TTL). */
    private val hotTracksLock = Any()
    private var hotTracksCachedAt: Long = 0L
    private var hotTracksCache: List<PluginTrack> = emptyList()

    /** Per-plugin cache for top list catalogs (30-minute TTL). */
    private data class CachedTopLists(val cachedAt: Long, val items: List<PluginTopListItem>)
    private val topListsCache = ConcurrentHashMap<String, CachedTopLists>()

    /** Short cooldown for primary plugins whose API server recently failed TLS/network handshakes. */
    private val primaryUnreachableUntil = ConcurrentHashMap<String, Long>()

    /** Short cooldown for LX fallback plugins whose upstream API recently timed out or returned broken payloads. */
    private val lxUnreachableUntil = ConcurrentHashMap<String, Long>()

    private fun invalidateHotTracksCache() {
        synchronized(hotTracksLock) {
            hotTracksCachedAt = 0L
            hotTracksCache = emptyList()
        }
        topListsCache.clear()
    }

    private fun loadStore(): PluginStoreData {
        if (!storeFile.isFile) return PluginStoreData()
        return runCatching {
            val loaded = json.decodeFromString<PluginStoreData>(storeFile.readText(StandardCharsets.UTF_8))
            loaded.copy(plugins = loaded.plugins.sortedBy { it.priority }.mapIndexed { i, p -> p.copy(priority = i) })
        }.onFailure {
            DiagLogger.warn("Plugins", "Failed to load plugin store: ${PluginSecurity.redact(it.message)}")
            runCatching {
                val backup = File(rootDir, "store.json.corrupt.${System.currentTimeMillis()}")
                Files.copy(storeFile.toPath(), backup.toPath(), StandardCopyOption.REPLACE_EXISTING)
            }
        }.getOrDefault(PluginStoreData())
    }

    private fun saveStore(next: PluginStoreData) {
        synchronized(lock) {
            val normalized = next.copy(
                plugins = next.plugins.sortedBy { it.priority }.mapIndexed { i, p -> p.copy(priority = i) },
            )
            store = normalized
            rootDir.mkdirs()
            val temp = File(rootDir, "store.json.tmp")
            temp.writeText(json.encodeToString(normalized), StandardCharsets.UTF_8)
            Files.move(temp.toPath(), storeFile.toPath(), StandardCopyOption.REPLACE_EXISTING)
        }
    }

    fun listPlugins(): List<PluginMetadata> = store.plugins.sortedBy { it.priority }

    fun listSubscriptions(): List<PluginSubscription> = store.subscriptions

    fun autoResolveWithLx(): Boolean = store.autoResolveWithLx

    fun setAutoResolveWithLx(enabled: Boolean) {
        synchronized(lock) {
            saveStore(store.copy(autoResolveWithLx = enabled))
        }
    }

    fun getPlugin(id: String): PluginMetadata? = store.plugins.firstOrNull { it.id == id }

    fun findCachedTrack(trackKey: String): PluginTrack? {
        val entry = trackCache[trackKey] ?: return null
        entry.lastAccessAt = System.currentTimeMillis()
        return entry.track
    }

    fun cacheTrack(track: PluginTrack) {
        if (trackCache.size > 4096) {
            val victims = trackCache.entries
                .sortedBy { it.value.lastAccessAt }
                .take(1024)
            for (v in victims) {
                trackCache.remove(v.key, v.value)
            }
        }
        trackCache[track.trackKey] = CachedPluginTrack(track)
    }

    fun invalidateResolvedUrl(trackKey: String) {
        if (trackKey.isNotBlank()) resolvedUrlCache.remove(trackKey)
    }

    private fun cacheResolvedUrl(trackKey: String, playableUrl: String, source: PluginMediaSource, pluginId: String) {
        if (resolvedUrlCache.size > 256) {
            val cutoff = System.currentTimeMillis() - RESOLVED_URL_TTL_MS
            resolvedUrlCache.entries.removeIf { it.value.resolvedAt < cutoff }
        }
        resolvedUrlCache[trackKey] = CachedPlayableUrl(playableUrl, source, pluginId)
    }

    suspend fun resolvePlayableUrlCached(
        item: PluginTrack,
        quality: String = "standard",
        forceRefresh: Boolean = false,
    ): Pair<String, PluginMediaSource>? {
        if (!forceRefresh) {
            val cached = resolvedUrlCache[item.trackKey]
            if (cached != null && System.currentTimeMillis() - cached.resolvedAt < RESOLVED_URL_TTL_MS) {
                return cached.playableUrl to cached.source
            }
        } else {
            resolvedUrlCache.remove(item.trackKey)
        }
        return resolvePlayableUrl(item, quality)
    }

    fun toAuroraTrack(item: PluginTrack, streamUrl: String = ""): Track = Track(
        id = item.id,
        title = item.title,
        artist = item.artist,
        album = item.album,
        source = "plugin:${item.pluginId}",
        streamUrl = streamUrl,
        artworkUrl = item.artworkUrl,
        durationMs = item.durationMs,
        format = item.qualities.firstOrNull().orEmpty(),
        pluginName = item.pluginName.ifBlank { listPlugins().firstOrNull { it.id == item.pluginId }?.name.orEmpty() },
    )

    private fun adapterFor(protocol: PluginProtocol): MusicPluginAdapter? = when (protocol) {
        PluginProtocol.MUSICFREE -> musicFreeAdapter
        PluginProtocol.LX_MUSIC -> lxMusicAdapter
        PluginProtocol.UNKNOWN -> null
    }

    private fun readScript(plugin: PluginMetadata): String {
        val file = File(scriptsDir, plugin.fileName.ifBlank { "${plugin.id}.js" })
        if (!file.isFile) throw IllegalStateException("Plugin script file missing for ${plugin.name}")
        return file.readText(StandardCharsets.UTF_8)
    }

    private fun writeScript(id: String, script: String): String {
        scriptsDir.mkdirs()
        val fileName = "$id.js"
        val file = File(scriptsDir, fileName)
        val temp = File(scriptsDir, "$id.js.tmp")
        temp.writeText(script, StandardCharsets.UTF_8)
        Files.move(temp.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING)
        return fileName
    }

    private fun computePluginId(protocol: PluginProtocol, name: String, srcUrl: String, script: String): String {
        val basis = when {
            srcUrl.isNotBlank() -> "${protocol.name}|url|${srcUrl.trim().lowercase()}"
            name.isNotBlank() -> "${protocol.name}|name|${name.trim().lowercase()}"
            else -> "${protocol.name}|hash|${sha256Hex(script).take(16)}"
        }
        return "plg_" + sha256Hex(basis).take(16)
    }

    private fun sha256Hex(text: String): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(text.toByteArray(StandardCharsets.UTF_8))
        return HexFormat.of().formatHex(digest)
    }

    private suspend fun fetchUrlText(rawUrl: String): String = withContext(Dispatchers.IO) {
        var currentUri = PluginSecurity.validateDownloadUrl(rawUrl)
        var finalBytes: ByteArray? = null
        val client = httpClient
        for (hop in 0..5) {
            val request = Request.Builder()
                .url(currentUri.toASCIIString())
                .header("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AuroraMusic/1.0")
                .get()
                .build()
            client.newCall(request).execute().use { candidate ->
                val status = candidate.code
                if (status in setOf(301, 302, 303, 307, 308)) {
                    val location = candidate.header("Location").orEmpty()
                    if (location.isBlank() || hop == 5) {
                        throw IllegalStateException("Redirect failed (HTTP $status) while fetching ${PluginSecurity.redact(rawUrl)}")
                    }
                    currentUri = PluginSecurity.validateDownloadUrl(currentUri.resolve(location).toString())
                    return@use
                }
                if (status !in 200..299) {
                    throw IllegalStateException("HTTP $status while fetching ${PluginSecurity.redact(rawUrl)}")
                }
                finalBytes = HttpClients.readBoundedBytes(candidate, PluginSecurity.MAX_SCRIPT_BYTES)
            }
            if (finalBytes != null) break
        }
        val bytes = finalBytes ?: throw IllegalStateException("No HTTP response while fetching ${PluginSecurity.redact(rawUrl)}")
        PluginSecurity.decodeUtf8Safe(bytes)
    }

    /**
     * Checks local script validity via [PluginSourceAdapterRegistry] and optionally verifies remote
     * HTTPS reachability when `srcUrl` is configured.
     */
    suspend fun testPluginAvailability(pluginId: String): PluginAvailabilityResult = withContext(Dispatchers.IO) {
        val plugin = getPlugin(pluginId)
            ?: return@withContext PluginAvailabilityResult(
                available = false,
                protocol = PluginProtocol.UNKNOWN,
                detail = "Plugin not found",
            )
        val started = System.currentTimeMillis()
        val script = try {
            readScript(plugin)
        } catch (e: Exception) {
            return@withContext PluginAvailabilityResult(
                available = false,
                protocol = plugin.protocol,
                detail = PluginSecurity.redact(e.message ?: "Script missing"),
            )
        }
        val localCheck = PluginSourceAdapterRegistry.validateScriptAvailability(script, plugin)
        if (!localCheck.available || plugin.srcUrl.isBlank()) {
            return@withContext localCheck.copy(latencyMs = (System.currentTimeMillis() - started).coerceAtLeast(1L))
        }
        try {
            val uri = PluginSecurity.validateDownloadUrl(plugin.srcUrl)
            val req = Request.Builder()
                .url(uri.toASCIIString())
                .header("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AuroraMusic/1.0")
                .head()
                .build()
            httpClient.newCall(req).execute().use { resp ->
                val ok = resp.code in 200..399 || resp.code == 405
                PluginAvailabilityResult(
                    available = ok,
                    protocol = plugin.protocol,
                    detail = if (ok) "HTTP ${resp.code} · ${localCheck.detail}" else "Remote HTTP ${resp.code}",
                    latencyMs = (System.currentTimeMillis() - started).coerceAtLeast(1L),
                    remoteChecked = true,
                )
            }
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (e: Exception) {
            PluginAvailabilityResult(
                available = false,
                protocol = plugin.protocol,
                detail = PluginSecurity.redact(e.message ?: e.javaClass.simpleName),
                latencyMs = (System.currentTimeMillis() - started).coerceAtLeast(1L),
                remoteChecked = true,
            )
        }
    }

    private fun sanitizeBackupUrl(raw: String): String {
        val trimmed = raw.trim()
        if (trimmed.isEmpty()) return ""
        val lower = trimmed.lowercase()
        if (!lower.startsWith("http://") && !lower.startsWith("https://")) return ""
        // Preserve legitimate query parameters (e.g. ?t=... / ?key=...); only strip embedded userinfo credentials.
        return runCatching {
            val uri = java.net.URI(trimmed)
            if (uri.rawUserInfo == null) trimmed
            else java.net.URI(uri.scheme, null, uri.host, uri.port, uri.rawPath, uri.rawQuery, uri.rawFragment).toASCIIString()
        }.getOrDefault(trimmed)
    }

    /**
     * Builds a portable, privacy-safe backup bundle of all installed plugins and subscriptions.
     * Security guarantees:
     * - Never includes Navidrome/Subsonic credentials, together-server tokens, or local disk paths.
     * - Embeds script source code for locally imported plugins (where srcUrl is blank).
     */
    fun exportBackupBundle(): PluginBackupBundle {
        val ordered = listPlugins()
        val entries = ordered.mapIndexed { idx, p ->
            val cleanSrcUrl = sanitizeBackupUrl(p.srcUrl)
            val embeddedScript = if (cleanSrcUrl.isBlank()) {
                runCatching { readScript(p) }.getOrDefault("")
            } else {
                ""
            }
            PluginBackupEntry(
                id = p.id,
                name = p.name,
                protocol = p.protocol,
                version = p.version,
                author = p.author,
                description = p.description,
                enabled = p.enabled,
                priority = idx,
                srcUrl = cleanSrcUrl,
                homepage = sanitizeBackupUrl(p.homepage),
                subscriptionUrl = sanitizeBackupUrl(p.subscriptionUrl),
                script = embeddedScript,
            )
        }
        val subs = listSubscriptions()
            .mapNotNull { s ->
                val url = sanitizeBackupUrl(s.url)
                if (url.isBlank()) null else PluginBackupSubscriptionEntry(url = url, name = s.name)
            }
        return PluginBackupBundle(
            format = "aurora-plugin-backup",
            schemaVersion = 1,
            exportedAt = System.currentTimeMillis(),
            autoResolveWithLx = autoResolveWithLx(),
            subscriptions = subs,
            plugins = entries,
        )
    }

    fun exportBackupJson(): String = json.encodeToString(exportBackupBundle())

    suspend fun exportBackupToFile(file: File): Int = withContext(Dispatchers.IO) {
        val bundle = exportBackupBundle()
        val content = json.encodeToString(bundle)
        file.parentFile?.mkdirs()
        val temp = File(file.parentFile ?: rootDir, "${file.name}.tmp")
        temp.writeText(content, StandardCharsets.UTF_8)
        Files.move(temp.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING)
        bundle.plugins.size
    }

    /**
     * Imports a local `.js` plugin file from disk (read by host, never by plugin sandbox).
     */
    suspend fun importLocalFile(file: File): PluginMetadata {
        require(file.isFile) { "File not found: ${file.name}" }
        require(file.length() <= PluginSecurity.MAX_SCRIPT_BYTES) { "Plugin script exceeds 2 MiB limit" }
        val script = withContext(Dispatchers.IO) { file.readText(StandardCharsets.UTF_8) }
        return installScript(script = script, sourceUrl = "", subscriptionUrl = "", sourceHint = file.name)
    }

    /**
     * Imports a single local `.js` plugin script or `.json` backup/subscription manifest file.
     */
    suspend fun importLocalFileOutcome(file: File): PluginImportOutcome {
        require(file.isFile) { "File not found: ${file.name}" }
        val maxBytes: Long = if (file.extension.equals("json", ignoreCase = true)) {
            MAX_BACKUP_BYTES
        } else {
            PluginSecurity.MAX_SCRIPT_BYTES.toLong()
        }
        require(file.length() <= maxBytes) { "File exceeds size limit: ${file.name}" }
        val content = withContext(Dispatchers.IO) { file.readText(StandardCharsets.UTF_8) }
        val looksJson = file.extension.equals("json", ignoreCase = true) ||
            PluginSourceAdapterRegistry.allAdapters().any { it.canHandleSubscription(content) } ||
            PluginSubscriptionManager.looksLikeSubscriptionJson(content)
        if (looksJson) {
            return importJsonBackupOrManifest(content, sourceHint = file.nameWithoutExtension)
        }
        val inspection = inspectScriptUnified(content, fallbackName = file.name, sourceUrl = "")
        val effectiveSrcUrl = inspection.srcUrl
        val existing = store.plugins.firstOrNull { p ->
            (effectiveSrcUrl.isNotBlank() && p.srcUrl.equals(effectiveSrcUrl, ignoreCase = true)) ||
                (p.protocol == inspection.protocol && p.name.equals(inspection.name, ignoreCase = true))
        }
        if (existing != null) {
            val sameScript = runCatching { sha256Hex(readScript(existing)) == sha256Hex(content) }.getOrDefault(false)
            val verCmp = PluginSubscriptionManager.compareVersions(inspection.version, existing.version)
            if (sameScript && verCmp <= 0) {
                return PluginImportOutcome(skipped = 1)
            }
        }
        val meta = installScript(
            script = content,
            sourceUrl = "",
            subscriptionUrl = "",
            sourceHint = file.name,
            precomputedInspection = inspection,
        )
        return if (existing == null) {
            PluginImportOutcome(added = listOf(meta))
        } else {
            PluginImportOutcome(updated = listOf(meta))
        }
    }

    /**
     * Imports one or more local `.js` plugin scripts and/or `.json` backup/subscription files.
     */
    suspend fun importLocalFiles(files: List<File>): PluginImportOutcome {
        require(files.isNotEmpty()) { "No files selected" }
        val added = ArrayList<PluginMetadata>()
        val updated = ArrayList<PluginMetadata>()
        val failed = ArrayList<String>()
        var skipped = 0
        var anyBackup = false
        var anySub = false
        for (file in files) {
            try {
                val res = importLocalFileOutcome(file)
                added += res.added
                updated += res.updated
                skipped += res.skipped
                failed += res.failed
                if (res.isBackup) anyBackup = true
                if (res.isSubscription) anySub = true
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (e: Exception) {
                val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                failed += "${file.name}: $msg"
                DiagLogger.warn("Plugins", "Local import failed (${file.name}): $msg")
            }
        }
        return PluginImportOutcome(
            added = added,
            updated = updated,
            skipped = skipped,
            failed = failed,
            isSubscription = anySub,
            isBackup = anyBackup,
        )
    }

    /**
     * Auto-detects whether [rawJson] is an Aurora plugin backup bundle or a standard
     * plugin subscription manifest, then imports accordingly.
     */
    suspend fun importJsonBackupOrManifest(rawJson: String, sourceHint: String = ""): PluginImportOutcome {
        val root = json.parseToJsonElement(rawJson)
        if (isAuroraBackupJson(root)) {
            val bundle = json.decodeFromString<PluginBackupBundle>(rawJson)
            return applyBackupBundle(bundle)
        }
        val manifest = PluginSourceAdapterRegistry.parseSubscription(rawJson, fallbackName = sourceHint)
            ?: PluginSubscriptionManager.parseManifest(rawJson, fallbackName = sourceHint)
        return applyLocalManifestEntries(manifest)
    }

    private fun isAuroraBackupJson(root: kotlinx.serialization.json.JsonElement): Boolean {
        val obj = root as? JsonObject ?: return false
        val format = (obj["format"] as? JsonPrimitive)?.content.orEmpty()
        if (format.equals("aurora-plugin-backup", ignoreCase = true)) return true
        val pluginsArr = obj["plugins"] as? JsonArray ?: return false
        if (obj.containsKey("schemaVersion") || obj.containsKey("autoResolveWithLx")) return true
        return pluginsArr.any { el ->
            val pObj = el as? JsonObject ?: return@any false
            pObj.containsKey("protocol") || pObj.containsKey("enabled") ||
                pObj.containsKey("priority") || pObj.containsKey("script")
        }
    }

    private suspend fun applyBackupBundle(bundle: PluginBackupBundle): PluginImportOutcome {
        val added = ArrayList<PluginMetadata>()
        val updated = ArrayList<PluginMetadata>()
        val failed = ArrayList<String>()
        var skipped = 0

        val sortedEntries = bundle.plugins.sortedBy { it.priority }
        val restoredOrderIds = ArrayList<String>()
        val desiredEnabled = LinkedHashMap<String, Boolean>()

        for (entry in sortedEntries) {
            val displayName = entry.name.ifBlank { entry.srcUrl.ifBlank { entry.id.ifBlank { "plugin" } } }
            try {
                val cleanSrcUrl = sanitizeBackupUrl(entry.srcUrl)
                val cleanSubUrl = sanitizeBackupUrl(entry.subscriptionUrl)
                val existing = store.plugins.firstOrNull { p ->
                    (entry.id.isNotBlank() && p.id == entry.id) ||
                        (cleanSrcUrl.isNotBlank() && p.srcUrl.equals(cleanSrcUrl, ignoreCase = true)) ||
                        (entry.name.isNotBlank() && p.name.equals(entry.name, ignoreCase = true) &&
                            (entry.protocol == PluginProtocol.UNKNOWN || p.protocol == entry.protocol))
                }

                if (existing != null) {
                    val verCmp = if (entry.version.isNotBlank() && existing.version.isNotBlank()) {
                        PluginSubscriptionManager.compareVersions(entry.version, existing.version)
                    } else {
                        0
                    }
                    val hasScript = entry.script.isNotBlank()
                    val scriptChanged = hasScript && runCatching {
                        sha256Hex(readScript(existing)) != sha256Hex(entry.script)
                    }.getOrDefault(true)

                    if (verCmp > 0 || scriptChanged) {
                        val scriptText = if (hasScript) {
                            entry.script
                        } else if (cleanSrcUrl.isNotBlank()) {
                            fetchUrlText(cleanSrcUrl)
                        } else {
                            ""
                        }
                        if (scriptText.isNotBlank()) {
                            val meta = installScript(
                                script = scriptText,
                                sourceUrl = cleanSrcUrl,
                                subscriptionUrl = cleanSubUrl.ifBlank { existing.subscriptionUrl },
                                sourceHint = displayName,
                            )
                            restoredOrderIds += meta.id
                            desiredEnabled[meta.id] = entry.enabled
                            updated += meta
                        } else {
                            restoredOrderIds += existing.id
                            desiredEnabled[existing.id] = entry.enabled
                            skipped++
                        }
                    } else {
                        restoredOrderIds += existing.id
                        desiredEnabled[existing.id] = entry.enabled
                        skipped++
                    }
                } else {
                    val scriptText = when {
                        entry.script.isNotBlank() -> entry.script
                        cleanSrcUrl.isNotBlank() -> fetchUrlText(cleanSrcUrl)
                        else -> throw IllegalArgumentException("Backup entry '$displayName' has neither source script nor srcUrl")
                    }
                    val meta = installScript(
                        script = scriptText,
                        sourceUrl = cleanSrcUrl,
                        subscriptionUrl = cleanSubUrl,
                        sourceHint = displayName,
                    )
                    restoredOrderIds += meta.id
                    desiredEnabled[meta.id] = entry.enabled
                    added += meta
                }
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (e: Exception) {
                val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                failed += "$displayName: $msg"
                DiagLogger.warn("Plugins", "Backup entry failed ($displayName): $msg")
            }
        }

        // Restore exact priority order, enabled states, subscriptions, and autoResolveWithLx
        synchronized(lock) {
            val byId = store.plugins.associateBy { it.id }
            val orderedList = ArrayList<PluginMetadata>(store.plugins.size)
            val seen = HashSet<String>()
            for (id in restoredOrderIds) {
                val p = byId[id] ?: continue
                if (seen.add(id)) {
                    val en = desiredEnabled[id] ?: p.enabled
                    orderedList += p.copy(enabled = en)
                }
            }
            for (p in store.plugins.sortedBy { it.priority }) {
                if (seen.add(p.id)) {
                    orderedList += p
                }
            }
            val mergedSubs = LinkedHashMap<String, PluginSubscription>()
            for (s in store.subscriptions) {
                mergedSubs[s.url.lowercase()] = s
            }
            for (bs in bundle.subscriptions) {
                val cleanUrl = sanitizeBackupUrl(bs.url)
                if (cleanUrl.isNotBlank() && !mergedSubs.containsKey(cleanUrl.lowercase())) {
                    mergedSubs[cleanUrl.lowercase()] = PluginSubscription(
                        url = cleanUrl,
                        name = bs.name.ifBlank { cleanUrl },
                    )
                }
            }
            saveStore(
                store.copy(
                    plugins = orderedList.mapIndexed { idx, p -> p.copy(priority = idx) },
                    subscriptions = mergedSubs.values.toList(),
                    autoResolveWithLx = bundle.autoResolveWithLx,
                ),
            )
        }
        for ((id, en) in desiredEnabled) {
            if (!en) {
                PluginSandbox.cancelPlugin(id)
                purgeTracksForPlugin(id)
            }
        }
        invalidateHotTracksCache()

        return PluginImportOutcome(
            added = added,
            updated = updated,
            skipped = skipped,
            failed = failed,
            isBackup = true,
        )
    }

    private suspend fun applyLocalManifestEntries(manifest: ParsedSubscriptionManifest): PluginImportOutcome {
        val added = ArrayList<PluginMetadata>()
        val updated = ArrayList<PluginMetadata>()
        val failed = ArrayList<String>()
        var skipped = 0
        val fetchSem = Semaphore(permits = 4)
        data class FetchedEntry(
            val entry: SubscriptionPluginEntry,
            val existing: PluginMetadata?,
            val skipped: Boolean = false,
            val script: String? = null,
            val error: String? = null,
        )
        val fetched = coroutineScope {
            manifest.entries.map { entry ->
                async(Dispatchers.IO) {
                    val existing = store.plugins.firstOrNull {
                        it.srcUrl.equals(entry.url, ignoreCase = true) ||
                            (entry.name.isNotBlank() && it.name.equals(entry.name, ignoreCase = true))
                    }
                    if (existing != null && entry.version.isNotBlank() &&
                        PluginSubscriptionManager.compareVersions(entry.version, existing.version) <= 0
                    ) {
                        return@async FetchedEntry(entry, existing, skipped = true)
                    }
                    try {
                        val script = fetchSem.withPermit { fetchUrlText(entry.url) }
                        FetchedEntry(entry, existing, script = script)
                    } catch (cancel: CancellationException) {
                        throw cancel
                    } catch (e: Exception) {
                        val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                        DiagLogger.warn("Plugins", "Local manifest entry failed (${entry.name}): $msg")
                        FetchedEntry(entry, existing, error = msg)
                    }
                }
            }.awaitAll()
        }
        for (item in fetched) {
            if (item.skipped) {
                skipped++
                continue
            }
            if (item.error != null || item.script == null) {
                failed += "${item.entry.name.ifBlank { item.entry.url }}: ${item.error ?: "Download failed"}"
                continue
            }
            try {
                val meta = installScript(
                    script = item.script,
                    sourceUrl = item.entry.url,
                    subscriptionUrl = "",
                    sourceHint = item.entry.name.ifBlank { item.entry.url },
                )
                if (item.existing == null) added += meta else updated += meta
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (e: Exception) {
                val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                failed += "${item.entry.name.ifBlank { item.entry.url }}: $msg"
                DiagLogger.warn("Plugins", "Local manifest entry failed (${item.entry.name}): $msg")
            }
        }
        return PluginImportOutcome(
            added = added,
            updated = updated,
            skipped = skipped,
            failed = failed,
            isSubscription = true,
        )
    }

    private suspend fun tryRuntimeInspect(adapter: MusicPluginAdapter, script: String, sourceHint: String): PluginInspectionResult? =
        try {
            adapter.inspect(script, sourceHint)
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (_: Exception) {
            null
        }

    /**
     * Unified script protocol detection & metadata inspection delegated through [PluginSourceAdapterRegistry],
     * enriched with sandboxed QuickJS runtime inspection for built-in MusicFree / LX Music protocols.
     */
    private suspend fun inspectScriptUnified(
        script: String,
        fallbackName: String = "",
        sourceUrl: String = "",
    ): PluginInspectionResult {
        val sourceAdapter = PluginSourceAdapterRegistry.adapterForScript(script)
        val staticInfo = sourceAdapter?.inspectScript(script, fallbackName, sourceUrl)
        return when (staticInfo?.protocol) {
            PluginProtocol.MUSICFREE -> {
                val runtime = tryRuntimeInspect(musicFreeAdapter, script, fallbackName)
                runtime?.copy(
                    srcUrl = runtime.srcUrl.ifBlank { staticInfo.srcUrl },
                    homepage = runtime.homepage.ifBlank { staticInfo.homepage },
                ) ?: staticInfo
            }
            PluginProtocol.LX_MUSIC -> {
                val runtime = tryRuntimeInspect(lxMusicAdapter, script, fallbackName)
                runtime?.copy(
                    srcUrl = runtime.srcUrl.ifBlank { staticInfo.srcUrl },
                    homepage = runtime.homepage.ifBlank { staticInfo.homepage },
                ) ?: staticInfo
            }
            null, PluginProtocol.UNKNOWN -> {
                if (staticInfo != null && sourceAdapter !in PluginSourceAdapterRegistry.builtInAdapters) {
                    staticInfo
                } else {
                    tryRuntimeInspect(musicFreeAdapter, script, fallbackName)
                        ?: tryRuntimeInspect(lxMusicAdapter, script, fallbackName)
                        ?: throw IllegalArgumentException("Unrecognized plugin protocol; expected MusicFree or LX Music .js script")
                }
            }
        }
    }

    /**
     * Imports a plugin script directly from source code (also used in tests).
     */
    suspend fun installScript(
        script: String,
        sourceUrl: String = "",
        subscriptionUrl: String = "",
        sourceHint: String = "",
        precomputedInspection: PluginInspectionResult? = null,
    ): PluginMetadata {
        require(script.toByteArray(StandardCharsets.UTF_8).size <= PluginSecurity.MAX_SCRIPT_BYTES) {
            "Plugin script exceeds 2 MiB limit"
        }
        val inspection = precomputedInspection
            ?: inspectScriptUnified(script = script, fallbackName = sourceHint, sourceUrl = sourceUrl)
        val effectiveSrcUrl = sourceUrl.ifBlank { inspection.srcUrl }
        val existing = store.plugins.firstOrNull { p ->
            (effectiveSrcUrl.isNotBlank() && p.srcUrl.equals(effectiveSrcUrl, ignoreCase = true)) ||
                (p.protocol == inspection.protocol && p.name.equals(inspection.name, ignoreCase = true))
        }
        val id = existing?.id ?: computePluginId(inspection.protocol, inspection.name, effectiveSrcUrl, script)
        val fileName = writeScript(id, script)
        val meta = PluginMetadata(
            id = id,
            name = inspection.name,
            version = inspection.version,
            author = inspection.author,
            description = inspection.description,
            srcUrl = effectiveSrcUrl,
            homepage = inspection.homepage,
            protocol = inspection.protocol,
            supportedSearchTypes = inspection.supportedSearchTypes,
            supportedQualities = inspection.supportedQualities,
            supportedSources = inspection.supportedSources,
            enabled = existing?.enabled ?: true,
            priority = existing?.priority ?: store.plugins.size,
            subscriptionUrl = subscriptionUrl.ifBlank { existing?.subscriptionUrl.orEmpty() },
            lastError = "",
            lastUpdatedAt = System.currentTimeMillis(),
            fileName = fileName,
        )
        synchronized(lock) {
            val others = store.plugins.filterNot { it.id == id }
            saveStore(store.copy(plugins = others + meta))
        }
        invalidateHotTracksCache()
        return meta
    }

    /**
     * Imports from a remote URL: automatically detects whether the response is a
     * subscription manifest `.json` or a single `.js` plugin script.
     */
    suspend fun importFromUrl(rawUrl: String, refreshOnly: Boolean = false): PluginImportOutcome {
        val cleanUrl = rawUrl.trim()
        PluginSecurity.validateDownloadUrl(cleanUrl)
        val content = fetchUrlText(cleanUrl)
        val looksJson = cleanUrl.substringBefore('?').endsWith(".json", ignoreCase = true) ||
            PluginSourceAdapterRegistry.allAdapters().any { it.canHandleSubscription(content) } ||
            PluginSubscriptionManager.looksLikeSubscriptionJson(content)
        if (looksJson) {
            val rootEl = runCatching { json.parseToJsonElement(content) }.getOrNull()
            if (rootEl != null && isAuroraBackupJson(rootEl)) {
                val bundle = json.decodeFromString<PluginBackupBundle>(content)
                return applyBackupBundle(bundle)
            }
            val manifest = PluginSourceAdapterRegistry.parseSubscription(content, cleanUrl)
                ?: runCatching { PluginSubscriptionManager.parseManifest(content, cleanUrl) }.getOrNull()
            if (manifest != null) {
                return applySubscription(cleanUrl, manifest, refreshOnly = refreshOnly)
            }
        }
        val existed = store.plugins.any { it.srcUrl.equals(cleanUrl, ignoreCase = true) }
        val meta = installScript(script = content, sourceUrl = cleanUrl, sourceHint = cleanUrl)
        return PluginImportOutcome(
            added = if (existed) emptyList() else listOf(meta),
            updated = if (existed) listOf(meta) else emptyList(),
            isSubscription = false,
        )
    }

    private suspend fun applySubscription(
        subscriptionUrl: String,
        manifest: ParsedSubscriptionManifest,
        refreshOnly: Boolean = false,
    ): PluginImportOutcome {
        val added = ArrayList<PluginMetadata>()
        val updated = ArrayList<PluginMetadata>()
        val failed = ArrayList<String>()
        var skipped = 0
        val fetchSem = Semaphore(permits = 4)

        data class FetchedSubEntry(
            val entry: SubscriptionPluginEntry,
            val existing: PluginMetadata?,
            val skipped: Boolean = false,
            val script: String? = null,
            val error: String? = null,
        )

        val fetched = coroutineScope {
            manifest.entries.map { entry ->
                async(Dispatchers.IO) {
                    val existing = store.plugins.firstOrNull {
                        it.srcUrl.equals(entry.url, ignoreCase = true) ||
                            (entry.name.isNotBlank() && it.name.equals(entry.name, ignoreCase = true) && it.subscriptionUrl.equals(subscriptionUrl, ignoreCase = true))
                    }
                    if (existing != null && entry.version.isNotBlank() &&
                        PluginSubscriptionManager.compareVersions(entry.version, existing.version) <= 0
                    ) {
                        return@async FetchedSubEntry(entry, existing, skipped = true)
                    }
                    try {
                        val script = fetchSem.withPermit { fetchUrlText(entry.url) }
                        FetchedSubEntry(entry, existing, script = script)
                    } catch (cancel: CancellationException) {
                        throw cancel
                    } catch (e: Exception) {
                        val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                        DiagLogger.warn("Plugins", "Subscription entry failed (${entry.name}): $msg")
                        FetchedSubEntry(entry, existing, error = msg)
                    }
                }
            }.awaitAll()
        }

        for (item in fetched) {
            if (item.skipped) {
                skipped++
                continue
            }
            if (item.error != null || item.script == null) {
                failed += "${item.entry.name.ifBlank { item.entry.url }}: ${item.error ?: "Download failed"}"
                continue
            }
            try {
                val meta = installScript(
                    script = item.script,
                    sourceUrl = item.entry.url,
                    subscriptionUrl = subscriptionUrl,
                    sourceHint = item.entry.name.ifBlank { item.entry.url },
                )
                if (item.existing == null) added += meta else updated += meta
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (e: Exception) {
                val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                failed += "${item.entry.name.ifBlank { item.entry.url }}: $msg"
                DiagLogger.warn("Plugins", "Subscription entry failed (${item.entry.name}): $msg")
            }
        }

        val sub = PluginSubscription(
            url = subscriptionUrl,
            name = manifest.name.ifBlank { subscriptionUrl },
            lastRefreshedAt = System.currentTimeMillis(),
            pluginCount = manifest.entries.size,
            lastError = if (failed.isEmpty()) "" else PluginSecurity.redact(failed.first()),
        )
        synchronized(lock) {
            val exists = store.subscriptions.any { it.url.equals(subscriptionUrl, ignoreCase = true) }
            if (!refreshOnly || exists) {
                val others = store.subscriptions.filterNot { it.url.equals(subscriptionUrl, ignoreCase = true) }
                saveStore(store.copy(subscriptions = others + sub))
            }
        }
        return PluginImportOutcome(
            added = added,
            updated = updated,
            skipped = skipped,
            failed = failed,
            isSubscription = true,
            subscriptionUrl = subscriptionUrl,
        )
    }

    suspend fun refreshAllSubscriptions(): PluginImportOutcome = refreshMutex.withLock {
        val subs = listSubscriptions()
        val added = ArrayList<PluginMetadata>()
        val updated = ArrayList<PluginMetadata>()
        val failed = ArrayList<String>()
        val refreshedSrcUrls = HashSet<String>()
        var skipped = 0

        for (sub in subs) {
            try {
                val res = importFromUrl(sub.url, refreshOnly = true)
                added += res.added
                updated += res.updated
                skipped += res.skipped
                failed += res.failed
                res.added.forEach { if (it.srcUrl.isNotBlank()) refreshedSrcUrls += it.srcUrl.trim().lowercase() }
                res.updated.forEach { if (it.srcUrl.isNotBlank()) refreshedSrcUrls += it.srcUrl.trim().lowercase() }
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (e: Exception) {
                val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                DiagLogger.warn("Plugins", "Subscription refresh failed (${sub.name}): $msg")
                failed += "${sub.name}: $msg"
                synchronized(lock) {
                    val nextSubs = store.subscriptions.map {
                        if (it.url.equals(sub.url, ignoreCase = true)) it.copy(lastError = msg) else it
                    }
                    saveStore(store.copy(subscriptions = nextSubs))
                }
            }
        }

        // Also refresh standalone installed plugins that have a remote srcUrl (not already refreshed above).
        val standaloneRemote = listPlugins().filter { p ->
            val src = p.srcUrl.trim()
            p.subscriptionUrl.isBlank() && src.isNotEmpty() && src.lowercase() !in refreshedSrcUrls
        }
        if (standaloneRemote.isNotEmpty()) {
            val semaphore = Semaphore(4)
            val results = coroutineScope {
                standaloneRemote.map { plugin ->
                    async(Dispatchers.IO) {
                        semaphore.withPermit {
                            plugin to checkAndUpdatePluginDetailed(plugin.id)
                        }
                    }
                }.awaitAll()
            }
            for ((plugin, res) in results) {
                when {
                    res.error.isNotBlank() -> failed += "${plugin.name}: ${res.error}"
                    res.changed && res.metadata != null -> updated += res.metadata
                    else -> skipped++
                }
            }
        }

        return PluginImportOutcome(
            added = added,
            updated = updated,
            skipped = skipped,
            failed = failed,
            isSubscription = subs.isNotEmpty(),
        )
    }

    internal data class PluginUpdateResult(
        val changed: Boolean,
        val metadata: PluginMetadata?,
        val error: String = "",
    )

    suspend fun checkAndUpdatePluginDetailed(pluginId: String): PluginUpdateResult {
        val plugin = getPlugin(pluginId) ?: return PluginUpdateResult(false, null, "Plugin not found")
        if (plugin.srcUrl.isBlank()) return PluginUpdateResult(false, plugin)
        return try {
            val script = fetchUrlText(plugin.srcUrl)
            val oldVersion = plugin.version
            val updated = installScript(
                script = script,
                sourceUrl = plugin.srcUrl,
                subscriptionUrl = plugin.subscriptionUrl,
                sourceHint = plugin.name,
            )
            val changed = PluginSubscriptionManager.compareVersions(updated.version, oldVersion) > 0
            PluginUpdateResult(changed = changed, metadata = updated)
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (e: Exception) {
            val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
            recordError(pluginId, msg)
            DiagLogger.warn("Plugins", "Plugin update failed (${plugin.name}): $msg")
            PluginUpdateResult(changed = false, metadata = getPlugin(pluginId), error = msg)
        }
    }

    suspend fun checkAndUpdatePlugin(pluginId: String): Pair<Boolean, PluginMetadata?> {
        val res = checkAndUpdatePluginDetailed(pluginId)
        return res.changed to res.metadata
    }

    fun removeSubscription(url: String): Boolean {
        val clean = url.trim()
        if (clean.isEmpty()) return false
        synchronized(lock) {
            val before = store.subscriptions.size
            val remaining = store.subscriptions.filterNot { it.url.equals(clean, ignoreCase = true) }
            if (remaining.size == before) return false
            saveStore(store.copy(subscriptions = remaining))
            return true
        }
    }

    fun setPluginEnabled(pluginId: String, enabled: Boolean): PluginMetadata? {
        synchronized(lock) {
            val updated = store.plugins.map {
                if (it.id == pluginId) it.copy(enabled = enabled, lastError = if (enabled) "" else it.lastError) else it
            }
            saveStore(store.copy(plugins = updated))
        }
        if (enabled) {
            primaryUnreachableUntil.remove(pluginId)
        } else {
            PluginSandbox.cancelPlugin(pluginId)
            purgeTracksForPlugin(pluginId)
        }
        invalidateHotTracksCache()
        return getPlugin(pluginId)
    }

    fun movePlugin(pluginId: String, direction: Int): List<PluginMetadata> {
        synchronized(lock) {
            val sorted = store.plugins.sortedBy { it.priority }.toMutableList()
            val idx = sorted.indexOfFirst { it.id == pluginId }
            if (idx < 0) return sorted
            val target = (idx + direction).coerceIn(0, sorted.lastIndex)
            if (target == idx) return sorted
            val item = sorted.removeAt(idx)
            sorted.add(target, item)
            saveStore(store.copy(plugins = sorted.mapIndexed { i, p -> p.copy(priority = i) }))
        }
        invalidateHotTracksCache()
        return listPlugins()
    }

    fun removePlugin(pluginId: String): Boolean {
        val existing = getPlugin(pluginId) ?: return false
        synchronized(lock) {
            val remaining = store.plugins.filterNot { it.id == pluginId }
            saveStore(store.copy(plugins = remaining))
        }
        primaryUnreachableUntil.remove(pluginId)
        PluginSandbox.cancelPlugin(pluginId)
        purgeTracksForPlugin(pluginId)
        invalidateHotTracksCache()
        runCatching {
            val file = File(scriptsDir, existing.fileName.ifBlank { "${existing.id}.js" })
            if (file.isFile) file.delete()
        }
        return true
    }

    private fun purgeTracksForPlugin(pluginId: String) {
        trackCache.entries.removeIf { it.value.track.pluginId == pluginId }
        resolvedUrlCache.entries.removeIf { it.value.pluginId == pluginId || it.value.source.resolvedByPluginId == pluginId }
    }

    private fun recordError(pluginId: String, rawError: String) {
        val clean = PluginSecurity.redact(rawError).take(300)
        synchronized(lock) {
            val next = store.plugins.map {
                if (it.id == pluginId) it.copy(lastError = clean) else it
            }
            saveStore(store.copy(plugins = next))
        }
    }

    private fun clearError(pluginId: String) {
        val current = getPlugin(pluginId) ?: return
        if (current.lastError.isEmpty()) return
        synchronized(lock) {
            val next = store.plugins.map {
                if (it.id == pluginId) it.copy(lastError = "") else it
            }
            saveStore(store.copy(plugins = next))
        }
    }

    suspend fun searchSingle(
        pluginId: String,
        query: String,
        page: Int = 1,
        type: String = "music",
        timeoutMs: Long = PluginSecurity.DEFAULT_TIMEOUT_MS,
    ): PluginSearchResult {
        val plugin = getPlugin(pluginId)
            ?: return PluginSearchResult(pluginId, pluginId, emptyList(), isEnd = true, error = "Plugin not found")
        if (!plugin.enabled) {
            return PluginSearchResult(plugin.id, plugin.name, emptyList(), isEnd = true, error = "Plugin is disabled")
        }
        val adapter = adapterFor(plugin.protocol)
        if (adapter == null || !adapter.supportsSearch) {
            return PluginSearchResult(plugin.id, plugin.name, emptyList(), isEnd = true, error = "Plugin does not support search")
        }
        val safeTimeout = PluginSecurity.sanitizeTimeoutMs(timeoutMs)
        return try {
            val script = readScript(plugin)
            val result = adapter.search(plugin, script, query, page, type, timeoutMs = safeTimeout)
            result.items.forEach(::cacheTrack)
            clearError(plugin.id)
            result
        } catch (cancel: CancellationException) {
            kotlin.coroutines.coroutineContext.ensureActive()
            val msg = PluginSecurity.redact(cancel.message ?: "Plugin execution cancelled")
            recordError(plugin.id, msg)
            PluginSearchResult(plugin.id, plugin.name, emptyList(), isEnd = true, error = msg)
        } catch (e: Exception) {
            val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
            recordError(plugin.id, msg)
            DiagLogger.warn("Plugins", "Search failed in '${plugin.name}': $msg")
            PluginSearchResult(plugin.id, plugin.name, emptyList(), isEnd = true, error = msg)
        }
    }

    /**
     * Searches all enabled searchable plugins concurrently. Individual plugin failures or timeouts
     * are isolated and returned per-plugin so other plugins and local/server results are never blocked.
     */
    suspend fun searchAllEnabled(
        query: String,
        page: Int = 1,
        type: String = "music",
        perPluginTimeoutMs: Long = 11_000L,
    ): List<PluginSearchResult> = coroutineScope {
        val targets = listPlugins().filter { it.enabled && it.supportsSearch }
        targets.map { plugin ->
            async(Dispatchers.IO) {
                searchSingle(plugin.id, query, page, type, timeoutMs = perPluginTimeoutMs)
            }
        }.awaitAll()
    }

    suspend fun getTopListsForPlugin(
        pluginId: String,
        timeoutMs: Long = 10_000L,
    ): List<PluginTopListItem> {
        val plugin = getPlugin(pluginId) ?: return emptyList()
        if (!plugin.enabled || plugin.protocol != PluginProtocol.MUSICFREE) return emptyList()
        val now = System.currentTimeMillis()
        topListsCache[pluginId]?.let { cached ->
            if (now - cached.cachedAt < 30L * 60L * 1000L) return cached.items
        }
        val adapter = adapterFor(plugin.protocol) ?: return emptyList()
        return try {
            val script = readScript(plugin)
            if (!script.contains("getTopLists") || !script.contains("getTopListDetail")) {
                topListsCache[pluginId] = CachedTopLists(now, emptyList())
                return emptyList()
            }
            val safeTimeout = timeoutMs.coerceIn(1_500L, 12_000L)
            val groups = withTimeoutOrNull(safeTimeout) {
                adapter.getTopLists(plugin, script, timeoutMs = safeTimeout)
            }.orEmpty()
            val flat = groups.flatMap { it.data }.filter { it.id.isNotBlank() || it.title.isNotBlank() }
            if (flat.isNotEmpty()) {
                topListsCache[pluginId] = CachedTopLists(now, flat)
                clearError(plugin.id)
            }
            flat
        } catch (cancel: CancellationException) {
            kotlin.coroutines.coroutineContext.ensureActive()
            emptyList()
        } catch (e: Exception) {
            DiagLogger.warn("Plugins", "getTopLists failed for '${plugin.name}': ${PluginSecurity.redact(e.message)}")
            emptyList()
        }
    }

    suspend fun getTopListDetailForPlugin(
        pluginId: String,
        topListItem: PluginTopListItem,
        page: Int = 1,
        timeoutMs: Long = 11_000L,
    ): List<PluginTrack> {
        val plugin = getPlugin(pluginId) ?: return emptyList()
        if (!plugin.enabled || plugin.protocol != PluginProtocol.MUSICFREE) return emptyList()
        val adapter = adapterFor(plugin.protocol) ?: return emptyList()
        return try {
            val script = readScript(plugin)
            if (!script.contains("getTopListDetail")) return emptyList()
            val safeTimeout = timeoutMs.coerceIn(1_500L, 12_000L)
            val tracks = withTimeoutOrNull(safeTimeout) {
                adapter.getTopListDetail(plugin, script, topListItem, page = page, timeoutMs = safeTimeout)
            }.orEmpty()
            if (tracks.isNotEmpty()) {
                tracks.forEach(::cacheTrack)
                clearError(plugin.id)
            }
            tracks
        } catch (cancel: CancellationException) {
            kotlin.coroutines.coroutineContext.ensureActive()
            emptyList()
        } catch (e: Exception) {
            DiagLogger.warn("Plugins", "getTopListDetail failed for '${plugin.name}': ${PluginSecurity.redact(e.message)}")
            emptyList()
        }
    }

    /**
     * Fetches hot/popular songs from enabled plugins that implement `getTopLists` + `getTopListDetail`.
     * Uses a 45-minute in-memory cache and per-plugin 4.5s timeout; plugins without top-list support
     * or failing requests are silently skipped.
     */
    suspend fun getHotTracks(
        forceRefresh: Boolean = false,
        perPluginTimeoutMs: Long = 4_500L,
        maxTotal: Int = 24,
    ): List<PluginTrack> {
        val now = System.currentTimeMillis()
        if (!forceRefresh) {
            synchronized(hotTracksLock) {
                if (hotTracksCache.isNotEmpty() && now - hotTracksCachedAt < HOT_TRACKS_TTL_MS) {
                    return hotTracksCache.take(maxTotal)
                }
            }
        }
        val candidates = listPlugins().filter { it.enabled && it.protocol == PluginProtocol.MUSICFREE }
        if (candidates.isEmpty()) return emptyList()

        val perPluginLists: List<List<PluginTrack>> = coroutineScope {
            candidates.map { plugin ->
                async(Dispatchers.IO) {
                    fetchHotTracksForPlugin(plugin, perPluginTimeoutMs)
                }
            }.awaitAll()
        }

        // Round-robin blend across plugins and deduplicate by key
        val merged = ArrayList<PluginTrack>(maxTotal)
        val seenKeys = HashSet<String>()
        var round = 0
        while (merged.size < maxTotal) {
            var addedThisRound = false
            for (list in perPluginLists) {
                if (round < list.size) {
                    val track = list[round]
                    if (seenKeys.add(track.trackKey)) {
                        merged += track
                        cacheTrack(track)
                        if (merged.size >= maxTotal) break
                    }
                    addedThisRound = true
                }
            }
            if (!addedThisRound) break
            round++
        }

        if (merged.isNotEmpty()) {
            synchronized(hotTracksLock) {
                hotTracksCache = merged.toList()
                hotTracksCachedAt = System.currentTimeMillis()
            }
        }
        return merged
    }

    private suspend fun fetchHotTracksForPlugin(
        plugin: PluginMetadata,
        timeoutMs: Long,
    ): List<PluginTrack> {
        val adapter = adapterFor(plugin.protocol) ?: return emptyList()
        return try {
            val script = readScript(plugin)
            // Quick static check: skip scripts that don't mention getTopLists / getTopListDetail
            if (!script.contains("getTopLists") || !script.contains("getTopListDetail")) {
                return emptyList()
            }
            val safeTimeout = timeoutMs.coerceIn(1_500L, 6_000L)
            val tracks = withTimeoutOrNull(safeTimeout) {
                adapter.fetchHotTracks(plugin, script, limit = 16, timeoutMs = safeTimeout)
            }.orEmpty()
            tracks.filter { it.title.isNotBlank() }.take(16)
        } catch (cancel: CancellationException) {
            kotlin.coroutines.coroutineContext.ensureActive()
            emptyList()
        } catch (e: Exception) {
            DiagLogger.warn("Plugins", "Hot tracks skipped for '${plugin.name}': ${PluginSecurity.redact(e.message)}")
            emptyList()
        }
    }

    /**
     * Downloads a plugin track's audio stream using the plugin's custom headers and redirect-safe
     * upstream client, and writes a UTF-8 sidecar `.lrc` file when lyrics are available.
     */
    suspend fun downloadTrack(
        item: PluginTrack,
        targetDir: java.nio.file.Path,
        quality: String = "standard",
        lyricFallback: suspend (Track) -> String = { "" },
        onProgress: (downloaded: Long, total: Long) -> Unit = { _, _ -> },
        maxDownloadBytes: Long = MAX_DOWNLOAD_BYTES,
    ): Pair<java.nio.file.Path, Boolean> = withContext(Dispatchers.IO) {
        val source = resolveMediaSource(item, quality)
            ?: throw IllegalStateException("No playable stream URL returned")
        val normalizedDir = targetDir.toAbsolutePath().normalize()
        Files.createDirectories(normalizedDir)

        streamProxy.openUpstream(source, method = "GET").use { resp ->
            val status = resp.code
            if (status !in 200..299) {
                throw IllegalStateException("HTTP $status")
            }

            val contentType = resp.header("Content-Type").orEmpty().lowercase()
            val expectedLength = resp.body?.contentLength() ?: -1L
            if (expectedLength > maxDownloadBytes) {
                throw SecurityException("Plugin download exceeds $maxDownloadBytes bytes limit")
            }
            val ext = inferAudioExtension(source.format, contentType, source.url)
            val rawBase = listOf(item.title.trim(), item.artist.trim())
                .filter(String::isNotBlank)
                .joinToString(" - ")
                .ifBlank { item.id }
            val safeBase = sanitizeFileName(rawBase).ifBlank { "track" }
            var dest = normalizedDir.resolve("$safeBase.$ext").normalize()
            if (Files.exists(dest)) {
                var n = 1
                while (Files.exists(dest) && n < 100) {
                    dest = normalizedDir.resolve("$safeBase ($n).$ext").normalize()
                    n++
                }
            }
            require(dest.parent == normalizedDir) { "Invalid destination path" }
            val tmp = Files.createTempFile(normalizedDir, ".aurora-", ".tmp")
            try {
                val bodyStream = resp.body?.byteStream() ?: throw IllegalStateException("Empty download response")
                bodyStream.use { input ->
                    Files.newOutputStream(tmp).use { output ->
                        val buf = ByteArray(16 * 1024)
                        var total = 0L
                        var lastEmitMs = 0L
                        while (true) {
                            val read = input.read(buf)
                            if (read < 0) break
                            total += read
                            if (total > maxDownloadBytes) {
                                throw SecurityException("Plugin download exceeds $maxDownloadBytes bytes limit")
                            }
                            output.write(buf, 0, read)
                            val now = System.currentTimeMillis()
                            if (now - lastEmitMs >= 150L) {
                                lastEmitMs = now
                                onProgress(total, expectedLength)
                            }
                        }
                        onProgress(total, expectedLength)
                    }
                }
                try {
                    Files.move(tmp, dest, StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
                } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                    Files.move(tmp, dest, StandardCopyOption.REPLACE_EXISTING)
                }
            } catch (e: kotlinx.coroutines.CancellationException) {
                runCatching { Files.deleteIfExists(tmp) }
                throw e
            } catch (e: Exception) {
                runCatching { Files.deleteIfExists(tmp) }
                throw e
            } finally {
                runCatching { Files.deleteIfExists(tmp) }
            }

            var lyricsSaved = false
            try {
                val pluginLrc = getLyric(item)?.rawLrc.orEmpty().trim()
                val lrcText = if (pluginLrc.isNotBlank()) pluginLrc else lyricFallback(toAuroraTrack(item)).trim()
                if (lrcText.isNotBlank()) {
                    val stem = dest.fileName.toString().substringBeforeLast('.', dest.fileName.toString())
                    val lrcPath = dest.resolveSibling("$stem.lrc")
                    val lrcTmp = Files.createTempFile(normalizedDir, ".aurora-lrc-", ".tmp")
                    try {
                        Files.writeString(lrcTmp, lrcText, StandardCharsets.UTF_8)
                        try {
                            Files.move(lrcTmp, lrcPath, StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
                        } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                            Files.move(lrcTmp, lrcPath, StandardCopyOption.REPLACE_EXISTING)
                        }
                        lyricsSaved = true
                    } finally {
                        runCatching { Files.deleteIfExists(lrcTmp) }
                    }
                }
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (e: Exception) {
                DiagLogger.warn("Plugins", "Sidecar lyric save failed: ${PluginSecurity.redact(e.message)}")
            }
            return@withContext dest to lyricsSaved
        }
    }

    private fun inferAudioExtension(formatHint: String, contentType: String, url: String): String {
        val hint = formatHint.lowercase().filter { it in 'a'..'z' || it.isDigit() }
        if (hint in setOf("flac", "mp3", "m4a", "aac", "ogg", "opus", "wav", "ape", "alac", "wma")) {
            return hint
        }
        val path = url.substringBefore('?').lowercase()
        return when {
            path.endsWith(".flac") || contentType.contains("flac") -> "flac"
            path.endsWith(".m4s") || path.endsWith(".m4a") || contentType.contains("mp4") || contentType.contains("aac") -> "m4a"
            path.endsWith(".ogg") || contentType.contains("ogg") -> "ogg"
            path.endsWith(".opus") || contentType.contains("opus") -> "opus"
            path.endsWith(".wav") || contentType.contains("wav") -> "wav"
            path.endsWith(".mp3") || contentType.contains("mpeg") -> "mp3"
            else -> "m4a"
        }
    }

    internal fun expectedDownloadStem(title: String, artist: String, fallbackId: String): String {
        val rawBase = listOf(title.trim(), artist.trim())
            .filter(String::isNotBlank)
            .joinToString(" - ")
            .ifBlank { fallbackId }
        return sanitizeFileName(rawBase).ifBlank { "track" }
    }

    internal fun sanitizeFileName(raw: String): String {
        val cleaned = raw
            .replace("..", "_")
            .replace(Regex("""[\\/:*?"<>|\p{Cntrl}]+"""), " ")
            .replace(Regex("""\s{2,}"""), " ")
            .trim()
            .trim('.')
            .take(120)
            .trimEnd(' ', '.')
        if (cleaned.isEmpty()) return ""
        val reserved = Regex("""(?i)^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])$""")
        val stem = cleaned.substringBefore('.').trimEnd()
        return if (reserved.matches(stem)) "_$cleaned" else cleaned
    }

    companion object {
        private const val HOT_TRACKS_TTL_MS = 45L * 60L * 1000L
        private const val RESOLVED_URL_TTL_MS = 90L * 1000L
        private const val MAX_BACKUP_BYTES = 16L * 1024L * 1024L
        internal const val MAX_DOWNLOAD_BYTES = 512L * 1024L * 1024L
        private const val PRIMARY_UNREACHABLE_COOLDOWN_MS = 60_000L
    }

    internal data class PluginResolveOutcome(
        val playableUrl: String? = null,
        val source: PluginMediaSource? = null,
        val errorKind: String = "",
        val detail: String = "",
    )

    private fun classifyResolveError(message: String): String {
        val low = message.lowercase()
        return when {
            low.contains("timed out") || low.contains("timeout") -> "timeout"
            low.contains("connect") || low.contains("unknownhost") || low.contains("network") ||
                low.contains("socket") || low.contains("ssl") || low.contains("http ") ||
                low.contains("eof") || low.contains("reset") -> "network"
            else -> "no_url"
        }
    }

    private fun shouldCooldownPluginFailure(msg: String): Boolean {
        val low = msg.lowercase()
        return low.contains("handshake") ||
            low.contains("connect") ||
            low.contains("timed out") ||
            low.contains("timeout") ||
            low.contains("ssl") ||
            low.contains("unknownhost")
    }

    /**
     * Resolves a playable media source for [item] with redacted diagnostic trace.
     * First asks the owning plugin; if that fails or returns null and [allowLxFallback] is enabled,
     * tries enabled LX Music source scripts in priority order within a strict wall-clock budget.
     */
    suspend fun resolveMediaSourceDetailed(
        item: PluginTrack,
        quality: String = "standard",
        allowLxFallback: Boolean = store.autoResolveWithLx,
        overallBudgetMs: Long = 10_000L,
    ): PluginResolveOutcome {
        val traces = ArrayList<String>()
        var lastKind = "no_url"
        val boundedBudget = overallBudgetMs.coerceIn(3_000L, 12_000L)
        val deadlineAt = System.currentTimeMillis() + boundedBudget
        fun remainingMs(): Long = (deadlineAt - System.currentTimeMillis()).coerceAtLeast(0L)

        val lxPlugins = if (allowLxFallback) {
            listPlugins().filter {
                it.enabled && it.protocol == PluginProtocol.LX_MUSIC && it.id != item.pluginId
            }
        } else {
            emptyList()
        }

        val owner = getPlugin(item.pluginId)
        val now = System.currentTimeMillis()
        if (owner != null && lxPlugins.isNotEmpty() && (primaryUnreachableUntil[owner.id] ?: 0L) > now) {
            traces += "primary(${owner.name}):cooldown_fast_fallback"
        } else if (owner != null && owner.enabled && remainingMs() > 900L) {
            val adapter = adapterFor(owner.protocol)
            if (adapter != null) {
                val stepBudget = remainingMs().coerceAtMost(4_500L)
                var resolved: PluginMediaSource? = null
                var failure: Throwable? = null
                try {
                    resolved = withTimeout(stepBudget) {
                        adapter.getMediaSource(owner, readScript(owner), item, quality, timeoutMs = stepBudget)
                    }
                } catch (e: kotlinx.coroutines.TimeoutCancellationException) {
                    failure = e
                } catch (e: kotlinx.coroutines.CancellationException) {
                    kotlin.coroutines.coroutineContext.ensureActive()
                    failure = e
                } catch (e: Exception) {
                    failure = e
                }
                if (resolved != null && resolved.url.isNotBlank()) {
                    primaryUnreachableUntil.remove(owner.id)
                    clearError(owner.id)
                    val playable = streamProxy.playableUrlFor(resolved)
                    cacheResolvedUrl(item.trackKey, playable, resolved, owner.id)
                    return PluginResolveOutcome(
                        playableUrl = playable,
                        source = resolved,
                    )
                }
                if (failure != null) {
                    val msg = PluginSecurity.redact(failure.message ?: failure.javaClass.simpleName)
                    recordError(owner.id, msg)
                    val kind = classifyResolveError(msg)
                    if (kind != "no_url") {
                        lastKind = kind
                        if (shouldCooldownPluginFailure(msg)) {
                            primaryUnreachableUntil[owner.id] = System.currentTimeMillis() + PRIMARY_UNREACHABLE_COOLDOWN_MS
                        }
                    }
                    traces += "primary(${owner.name}):error=$msg"
                } else {
                    traces += "primary(${owner.name}):empty"
                }
            }
        } else {
            traces += "primary(${item.pluginId}):missing_or_disabled"
        }

        if (allowLxFallback) {
            if (lxPlugins.isEmpty()) {
                traces += "lxFallback:none_enabled"
            }
            val failedLxThisResolve = HashSet<String>()
            for (lx in lxPlugins) {
                val nowLx = System.currentTimeMillis()
                if ((lxUnreachableUntil[lx.id] ?: 0L) > nowLx) {
                    failedLxThisResolve.add(lx.id)
                    traces += "lx(${lx.name}):cooldown_skip"
                    continue
                }
                val rem = remainingMs()
                if (rem <= 900L) {
                    lastKind = "timeout"
                    traces += "lx(${lx.name}):budget_exhausted"
                    break
                }
                val stepBudget = rem.coerceAtMost(3_800L)
                var resolved: PluginMediaSource? = null
                var failure: Throwable? = null
                try {
                    resolved = withTimeout(stepBudget) {
                        lxMusicAdapter.getMediaSource(lx, readScript(lx), item, quality, timeoutMs = stepBudget)
                    }
                } catch (e: kotlinx.coroutines.TimeoutCancellationException) {
                    failure = e
                } catch (e: kotlinx.coroutines.CancellationException) {
                    kotlin.coroutines.coroutineContext.ensureActive()
                    failure = e
                } catch (e: Exception) {
                    failure = e
                }
                if (resolved != null && resolved.url.isNotBlank()) {
                    lxUnreachableUntil.remove(lx.id)
                    clearError(lx.id)
                    DiagLogger.diag(
                        "Plugins",
                        "LX fallback resolved '${item.title}' via '${lx.name}' (primary: ${traces.joinToString("; ")})",
                    )
                    val playable = streamProxy.playableUrlFor(resolved)
                    cacheResolvedUrl(item.trackKey, playable, resolved, item.pluginId)
                    return PluginResolveOutcome(
                        playableUrl = playable,
                        source = resolved,
                    )
                }
                if (failure != null) {
                    val msg = PluginSecurity.redact(failure.message ?: failure.javaClass.simpleName)
                    recordError(lx.id, msg)
                    val kind = classifyResolveError(msg)
                    if (kind != "no_url") lastKind = kind
                    if (shouldCooldownPluginFailure(msg)) {
                        lxUnreachableUntil[lx.id] = System.currentTimeMillis() + PRIMARY_UNREACHABLE_COOLDOWN_MS
                        failedLxThisResolve.add(lx.id)
                    }
                    traces += "lx(${lx.name}):error=$msg"
                } else {
                    traces += "lx(${lx.name}):empty"
                }
            }

            // Cross-platform fallback only for healthy LX resolvers that declare supportedSources
            // and did not already time out / fail handshake during this resolve.
            if (item.title.isNotBlank() && lxPlugins.isNotEmpty() && remainingMs() > 1_200L) {
                val nativeCode = lxMusicAdapter.resolveLxSourceCode(item, supportedSources = emptyList())
                val altSources = listOf("wy", "kw").filter { it != nativeCode }
                outer@ for (altSource in altSources) {
                    for (lx in lxPlugins) {
                        if (lx.id in failedLxThisResolve) continue
                        if ((lxUnreachableUntil[lx.id] ?: 0L) > System.currentTimeMillis()) continue
                        if (lx.supportedSources.isEmpty() || altSource !in lx.supportedSources) continue
                        val rem = remainingMs()
                        if (rem <= 900L) {
                            lastKind = "timeout"
                            traces += "lxCross($altSource):budget_exhausted"
                            break@outer
                        }
                        val stepBudget = rem.coerceAtMost(3_000L)
                        var resolved: PluginMediaSource? = null
                        var failure: Throwable? = null
                        try {
                            resolved = withTimeout(stepBudget) {
                                lxMusicAdapter.getMediaSourceWithSource(
                                    lx, readScript(lx), item, quality, sourceOverride = altSource, timeoutMs = stepBudget,
                                )
                            }
                        } catch (e: kotlinx.coroutines.TimeoutCancellationException) {
                            failure = e
                        } catch (e: kotlinx.coroutines.CancellationException) {
                            throw e
                        } catch (e: Exception) {
                            failure = e
                        }
                        if (resolved != null && resolved.url.isNotBlank()) {
                            lxUnreachableUntil.remove(lx.id)
                            clearError(lx.id)
                            DiagLogger.diag(
                                "Plugins",
                                "LX cross-platform($altSource) resolved '${item.title}' via '${lx.name}' (primary: ${traces.joinToString("; ")})",
                            )
                            val playable = streamProxy.playableUrlFor(resolved)
                            cacheResolvedUrl(item.trackKey, playable, resolved, item.pluginId)
                            return PluginResolveOutcome(
                                playableUrl = playable,
                                source = resolved,
                            )
                        }
                        if (failure != null) {
                            val msg = PluginSecurity.redact(failure.message ?: failure.javaClass.simpleName)
                            if (shouldCooldownPluginFailure(msg)) {
                                lxUnreachableUntil[lx.id] = System.currentTimeMillis() + PRIMARY_UNREACHABLE_COOLDOWN_MS
                                failedLxThisResolve.add(lx.id)
                            }
                            traces += "lxCross(${lx.name}/$altSource):error=$msg"
                        }
                    }
                }
            }
        } else {
            traces += "lxFallback:disabled"
        }

        val summary = PluginSecurity.redact(traces.joinToString(" | ")).take(400)
        DiagLogger.warn("Plugins", "Media resolve failed for '${item.title}' (${item.sourceHint}): $summary")
        return PluginResolveOutcome(
            errorKind = lastKind,
            detail = summary,
        )
    }

    suspend fun resolveMediaSource(
        item: PluginTrack,
        quality: String = "standard",
        allowLxFallback: Boolean = store.autoResolveWithLx,
    ): PluginMediaSource? = resolveMediaSourceDetailed(item, quality, allowLxFallback).source

    /**
     * Resolves a track to a ready-to-play URL (proxying custom headers through [streamProxy] if needed).
     */
    suspend fun resolvePlayableUrl(
        item: PluginTrack,
        quality: String = "standard",
    ): Pair<String, PluginMediaSource>? {
        val outcome = resolveMediaSourceDetailed(item, quality)
        val playable = outcome.playableUrl ?: return null
        val source = outcome.source ?: return null
        return playable to source
    }

    suspend fun getLyric(item: PluginTrack): PluginLyricResult? {
        val owner = getPlugin(item.pluginId) ?: return null
        if (!owner.enabled) return null
        val adapter = adapterFor(owner.protocol) ?: return null
        return try {
            val res = adapter.getLyric(owner, readScript(owner), item)
            if (res != null && (!res.rawLrc.isNullOrBlank() || !res.translation.isNullOrBlank())) {
                clearError(owner.id)
            }
            res
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (e: Exception) {
            val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
            DiagLogger.warn("Plugins", "getLyric failed in '${owner.name}': $msg")
            null
        }
    }

    override fun close() {
        PluginSandbox.cancelAll()
        streamProxy.close()
        trackCache.clear()
        resolvedUrlCache.clear()
    }
}
