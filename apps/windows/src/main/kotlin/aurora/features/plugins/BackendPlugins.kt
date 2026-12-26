package aurora.features.plugins

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import java.io.File
import java.nio.file.Files
import java.nio.file.Path
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*

private val AUDIO_EXTS = setOf("flac", "mp3", "m4a", "aac", "ogg", "opus", "wav", "ape", "alac", "wma", "dsf", "dff")
private val DUP_SUFFIX_RX = Regex("""\s*\(\d+\)\s*$""")

private object DownloadFolderIndex {
    private val lock = Any()
    private var cachedAt = 0L
    private var cachedDirKey = ""
    private var cachedStems: Set<String> = emptySet()

    fun invalidate() {
        synchronized(lock) {
            cachedAt = 0L
            cachedStems = emptySet()
        }
    }

    fun normalizeStem(raw: String): String =
        raw.trim()
            .replace(DUP_SUFFIX_RX, "")
            .replace(Regex("""[\\/:*?"<>|\r\n\t]+"""), " ")
            .replace(Regex("""\s{2,}"""), " ")
            .trim()
            .trimEnd('.')
            .lowercase()

    fun stemsFor(dirs: List<Path>): Set<String> {
        val dirKey = dirs.joinToString("|") { it.toAbsolutePath().normalize().toString() }
        val now = System.currentTimeMillis()
        synchronized(lock) {
            if (dirKey == cachedDirKey && now - cachedAt < 3_000L) {
                return cachedStems
            }
        }
        val stems = HashSet<String>()
        for (dir in dirs.distinct()) {
            if (!Files.isDirectory(dir)) continue
            runCatching {
                Files.walk(dir, 2).use { stream ->
                    stream.forEach { p ->
                        if (Files.isRegularFile(p)) {
                            val name = p.fileName?.toString().orEmpty()
                            val dot = name.lastIndexOf('.')
                            if (dot > 0) {
                                val ext = name.substring(dot + 1).lowercase()
                                if (ext in AUDIO_EXTS) {
                                    val stem = normalizeStem(name.substring(0, dot))
                                    if (stem.isNotEmpty()) stems += stem
                                }
                            }
                        }
                    }
                }
            }
        }
        synchronized(lock) {
            cachedAt = now
            cachedDirKey = dirKey
            cachedStems = stems
        }
        return stems
    }
}

internal fun BackendContext.downloadedTrackStems(): Set<String> {
    val dirs = ArrayList<Path>(2)
    desk.downloadTarget()?.let { dirs.add(it) }
    dirs.add(File(dataDir, "downloads").toPath())
    return DownloadFolderIndex.stemsFor(dirs)
}

internal fun BackendContext.isPluginTrackDownloaded(t: PluginTrack, stems: Set<String>): Boolean {
    if (stems.isEmpty()) return false
    val primaryStem = DownloadFolderIndex.normalizeStem(plugins.expectedDownloadStem(t.title, t.artist, t.id))
    if (primaryStem.isNotEmpty() && primaryStem in stems) return true
    val titleOnly = DownloadFolderIndex.normalizeStem(t.title)
    if (t.artist.isBlank() && titleOnly.isNotEmpty() && titleOnly in stems) return true
    if (t.title.isNotBlank() && t.artist.isNotBlank()) {
        val alt = DownloadFolderIndex.normalizeStem("${t.artist} - ${t.title}")
        if (alt in stems) return true
    }
    return false
}

internal fun BackendContext.pluginMetaJson(p: PluginMetadata): JsonObject = buildJsonObject {
    put("id", p.id)
    put("name", p.name)
    put("version", p.version)
    put("author", p.author)
    put("description", p.description)
    put("srcUrl", p.srcUrl)
    put("homepage", p.homepage)
    put("protocol", p.protocol.name)
    put("supportsSearch", p.supportsSearch)
    put("supportedSearchTypes", buildJsonArray { p.supportedSearchTypes.forEach { add(JsonPrimitive(it)) } })
    put("supportedQualities", buildJsonArray { p.supportedQualities.forEach { add(JsonPrimitive(it)) } })
    put("supportedSources", buildJsonArray { p.supportedSources.forEach { add(JsonPrimitive(it)) } })
    put("enabled", p.enabled)
    put("priority", p.priority)
    put("subscriptionUrl", p.subscriptionUrl)
    put("lastError", PluginSecurity.redact(p.lastError))
    put("lastUpdatedAt", p.lastUpdatedAt)
}

internal fun BackendContext.pluginSubscriptionJson(s: PluginSubscription): JsonObject = buildJsonObject {
    put("url", s.url)
    put("name", s.name)
    put("lastRefreshedAt", s.lastRefreshedAt)
    put("pluginCount", s.pluginCount)
    put("lastError", PluginSecurity.redact(s.lastError))
}

internal fun BackendContext.pluginTrackJson(t: PluginTrack, downloadedStems: Set<String> = emptySet()): JsonObject = buildJsonObject {
    put("id", t.id)
    put("key", t.trackKey)
    put("pluginId", t.pluginId)
    put("pluginName", t.pluginName)
    put("source", "plugin:${t.pluginId}")
    put("sourceKind", TrackSourceKind.PLUGIN.name)
    put("title", t.title)
    put("artist", t.artist)
    put("album", t.album)
    put("artworkUrl", t.artworkUrl)
    put("durationMs", t.durationMs)
    put("qualities", buildJsonArray { t.qualities.forEach { add(JsonPrimitive(it)) } })
    put("sourceHint", t.sourceHint)
    put("rawJson", t.rawJson)
    put("favorite", desk.session.favorites.any { it.key == t.trackKey })
    put("downloaded", isPluginTrackDownloaded(t, downloadedStems))
}

internal fun BackendContext.pluginsStateJson(
    req: Int,
    message: String = "",
    error: String = "",
    outcome: PluginImportOutcome? = null,
): String = buildJsonObject {
    put("type", "pluginsState")
    put("req", req)
    put("autoResolveWithLx", plugins.autoResolveWithLx())
    put("message", message)
    put("error", PluginSecurity.redact(error))
    put("plugins", buildJsonArray {
        plugins.listPlugins().forEach { add(pluginMetaJson(it)) }
    })
    put("subscriptions", buildJsonArray {
        plugins.listSubscriptions().forEach { add(pluginSubscriptionJson(it)) }
    })
    if (outcome != null) {
        put("importOutcome", buildJsonObject {
            put("added", outcome.added.size)
            put("updated", outcome.updated.size)
            put("skipped", outcome.skipped)
            put("failed", buildJsonArray { outcome.failed.forEach { add(JsonPrimitive(PluginSecurity.redact(it))) } })
            put("isSubscription", outcome.isSubscription)
            put("subscriptionUrl", outcome.subscriptionUrl)
            put("isBackup", outcome.isBackup)
        })
    }
}.toString()

internal fun BackendContext.handlePluginsCommand(cmd: String?, command: JsonObject): Boolean {
    if (cmd != "plugins") return false
    val req = number(command, "req") ?: 0
    val action = text(command, "action").orEmpty()
    when (action) {
        "list" -> send(pluginsStateJson(req))
        "setEnabled" -> {
            val id = text(command, "pluginId").orEmpty()
            val enabled = command["enabled"]?.jsonPrimitive?.booleanOrNull ?: true
            plugins.setPluginEnabled(id, enabled)
            send(pluginsStateJson(req))
        }
        "move" -> {
            val id = text(command, "pluginId").orEmpty()
            val direction = number(command, "direction") ?: 0
            plugins.movePlugin(id, direction)
            send(pluginsStateJson(req))
        }
        "remove" -> {
            val id = text(command, "pluginId").orEmpty()
            plugins.removePlugin(id)
            send(pluginsStateJson(req))
        }
        "removeSubscription" -> {
            val url = text(command, "url").orEmpty()
            plugins.removeSubscription(url)
            send(pluginsStateJson(req))
        }
        "setAutoResolveLx" -> {
            val enabled = command["enabled"]?.jsonPrimitive?.booleanOrNull ?: true
            plugins.setAutoResolveWithLx(enabled)
            send(pluginsStateJson(req))
        }
        "importFile" -> {
            val path = text(command, "path").orEmpty()
            pluginScope.launch(Dispatchers.IO) {
                try {
                    val outcome = plugins.importLocalFileOutcome(File(path))
                    val firstName = outcome.added.firstOrNull()?.name ?: outcome.updated.firstOrNull()?.name.orEmpty()
                    send(pluginsStateJson(req, message = firstName, outcome = outcome))
                } catch (e: Exception) {
                    val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                    DiagLogger.warn("Plugins", "importFile failed: $msg")
                    send(pluginsStateJson(req, error = msg))
                }
            }
        }
        "importFiles" -> {
            val paths = (command["paths"] as? JsonArray).orEmpty()
                .mapNotNull { (it as? JsonPrimitive)?.content?.takeIf(String::isNotBlank) }
            pluginScope.launch(Dispatchers.IO) {
                try {
                    val outcome = plugins.importLocalFiles(paths.map(::File))
                    val firstName = outcome.added.firstOrNull()?.name ?: outcome.updated.firstOrNull()?.name.orEmpty()
                    send(pluginsStateJson(req, message = firstName, outcome = outcome))
                } catch (e: Exception) {
                    val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                    DiagLogger.warn("Plugins", "importFiles failed: $msg")
                    send(pluginsStateJson(req, error = msg))
                }
            }
        }
        "exportBackup" -> {
            val path = text(command, "path").orEmpty()
            pluginScope.launch(Dispatchers.IO) {
                try {
                    require(path.isNotBlank()) { "Export path is empty" }
                    val count = plugins.exportBackupToFile(File(path))
                    send(pluginsStateJson(req, message = "exported:$count"))
                } catch (e: Exception) {
                    val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                    DiagLogger.warn("Plugins", "exportBackup failed: $msg")
                    send(pluginsStateJson(req, error = msg))
                }
            }
        }
        "importUrl" -> {
            val url = text(command, "url").orEmpty()
            pluginScope.launch(Dispatchers.IO) {
                try {
                    val outcome = plugins.importFromUrl(url)
                    send(pluginsStateJson(req, outcome = outcome))
                } catch (e: Exception) {
                    val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                    DiagLogger.warn("Plugins", "importUrl failed: $msg")
                    send(pluginsStateJson(req, error = msg))
                }
            }
        }
        "refreshSubscriptions" -> {
            pluginScope.launch(Dispatchers.IO) {
                try {
                    val outcome = plugins.refreshAllSubscriptions()
                    send(pluginsStateJson(req, outcome = outcome))
                } catch (e: Exception) {
                    val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                    DiagLogger.warn("Plugins", "refreshSubscriptions failed: $msg")
                    send(pluginsStateJson(req, error = msg))
                }
            }
        }
        "checkUpdate" -> {
            val id = text(command, "pluginId").orEmpty()
            pluginScope.launch(Dispatchers.IO) {
                val res = plugins.checkAndUpdatePluginDetailed(id)
                if (res.error.isNotBlank()) {
                    send(pluginsStateJson(req, error = res.error))
                } else {
                    val msg = if (res.changed && res.metadata != null) "updated:${res.metadata.version}" else "upToDate"
                    send(pluginsStateJson(req, message = msg))
                }
            }
        }
        "test" -> {
            val id = text(command, "pluginId").orEmpty()
            pluginScope.launch(Dispatchers.IO) {
                val res = plugins.testPluginAvailability(id)
                send(buildJsonObject {
                    put("type", "pluginTest")
                    put("req", req)
                    put("pluginId", id)
                    put("available", res.available)
                    put("protocol", res.protocol.name)
                    put("detail", PluginSecurity.redact(res.detail))
                    put("latencyMs", res.latencyMs)
                    put("remoteChecked", res.remoteChecked)
                }.toString())
            }
        }
        "search" -> {
            val pluginId = text(command, "pluginId").orEmpty()
            val query = text(command, "query").orEmpty().trim()
            val page = (number(command, "page") ?: 1).coerceAtLeast(1)
            val searchType = text(command, "searchType").orEmpty().ifBlank { "music" }
            val requestedTimeout = command["timeoutMs"]?.jsonPrimitive?.longOrNull
            pluginScope.launch(Dispatchers.IO) {
                val results: List<PluginSearchResult> = when {
                    query.isEmpty() -> emptyList()
                    pluginId.isBlank() || pluginId == "all" ->
                        plugins.searchAllEnabled(query, page, searchType, perPluginTimeoutMs = requestedTimeout ?: 11_000L)
                    else -> listOf(
                        plugins.searchSingle(
                            pluginId,
                            query,
                            page,
                            searchType,
                            timeoutMs = requestedTimeout ?: 11_000L,
                        ),
                    )
                }
                val dlStems = downloadedTrackStems()
                send(buildJsonObject {
                    put("type", "pluginSearch")
                    put("req", req)
                    put("query", query)
                    put("pluginId", pluginId)
                    put("page", page)
                    put("results", buildJsonArray {
                        results.forEach { res ->
                            add(buildJsonObject {
                                put("pluginId", res.pluginId)
                                put("pluginName", res.pluginName)
                                put("isEnd", res.isEnd)
                                put("error", PluginSecurity.redact(res.error))
                                put("items", buildJsonArray {
                                    res.items.forEach { add(pluginTrackJson(it, dlStems)) }
                                })
                            })
                        }
                    })
                }.toString())
            }
        }
        "hotTracks" -> {
            val force = command["force"]?.jsonPrimitive?.booleanOrNull ?: false
            val maxTotal = (number(command, "limit") ?: 24).coerceIn(1, 60)
            pluginScope.launch(Dispatchers.IO) {
                val items = try {
                    plugins.getHotTracks(forceRefresh = force, perPluginTimeoutMs = 4_500L, maxTotal = maxTotal)
                } catch (e: kotlinx.coroutines.CancellationException) {
                    throw e
                } catch (e: Exception) {
                    DiagLogger.warn("Plugins", "hotTracks failed: ${PluginSecurity.redact(e.message)}")
                    emptyList()
                }
                val dlStems = downloadedTrackStems()
                send(buildJsonObject {
                    put("type", "pluginHotTracks")
                    put("req", req)
                    put("items", buildJsonArray {
                        items.forEach { add(pluginTrackJson(it, dlStems)) }
                    })
                }.toString())
            }
        }
        "topLists" -> {
            val pluginId = text(command, "pluginId").orEmpty()
            pluginScope.launch(Dispatchers.IO) {
                val lists = try {
                    plugins.getTopListsForPlugin(pluginId, timeoutMs = 10_000L)
                } catch (e: kotlinx.coroutines.CancellationException) {
                    throw e
                } catch (e: Exception) {
                    DiagLogger.warn("Plugins", "topLists failed: ${PluginSecurity.redact(e.message)}")
                    emptyList()
                }
                send(buildJsonObject {
                    put("type", "pluginTopLists")
                    put("req", req)
                    put("pluginId", pluginId)
                    put("items", buildJsonArray {
                        lists.forEach { item ->
                            add(buildJsonObject {
                                put("id", item.id)
                                put("title", item.title)
                                put("description", item.description)
                                put("coverImg", item.coverImg)
                                put("rawJson", item.rawJson)
                            })
                        }
                    })
                }.toString())
            }
        }
        "topListDetail" -> {
            val pluginId = text(command, "pluginId").orEmpty()
            val topListId = text(command, "topListId").orEmpty()
            val title = text(command, "title").orEmpty()
            val rawJson = text(command, "rawJson").orEmpty().ifBlank { "{}" }
            val page = (number(command, "page") ?: 1).coerceAtLeast(1)
            pluginScope.launch(Dispatchers.IO) {
                val topItem = aurora.features.plugins.PluginTopListItem(
                    id = topListId,
                    title = title,
                    rawJson = rawJson,
                )
                val tracks = try {
                    plugins.getTopListDetailForPlugin(pluginId, topItem, page = page, timeoutMs = 11_000L)
                } catch (e: kotlinx.coroutines.CancellationException) {
                    throw e
                } catch (e: Exception) {
                    DiagLogger.warn("Plugins", "topListDetail failed: ${PluginSecurity.redact(e.message)}")
                    emptyList()
                }
                val dlStems = downloadedTrackStems()
                send(buildJsonObject {
                    put("type", "pluginTopListDetail")
                    put("req", req)
                    put("pluginId", pluginId)
                    put("topListId", topListId)
                    put("items", buildJsonArray {
                        tracks.forEach { add(pluginTrackJson(it, dlStems)) }
                    })
                }.toString())
            }
        }
        "download" -> {
            val pluginId = text(command, "pluginId").orEmpty()
            val trackId = text(command, "trackId").orEmpty()
            val trackKey = text(command, "trackKey").orEmpty()
            val requestedQuality = text(command, "quality").orEmpty().ifBlank { desk.session.downloadQuality }
            val fallbackItem = PluginTrack(
                id = trackId,
                pluginId = pluginId,
                pluginName = text(command, "pluginName").orEmpty(),
                title = text(command, "title").orEmpty(),
                artist = text(command, "artist").orEmpty(),
                album = text(command, "album").orEmpty(),
                artworkUrl = text(command, "artworkUrl").orEmpty(),
                durationMs = command["durationMs"]?.jsonPrimitive?.longOrNull ?: 0L,
                sourceHint = text(command, "sourceHint").orEmpty(),
                rawJson = text(command, "rawJson").orEmpty().ifBlank { "{}" },
            )
            val cached = plugins.findCachedTrack(trackKey) ?: fallbackItem
            plugins.cacheTrack(cached)
            pluginScope.launch(Dispatchers.IO) {
                try {
                    val targetDir = resolveConfiguredDownloadDir(desk.session.downloadDir)
                    if (targetDir == null) {
                        send(buildJsonObject {
                            put("type", "pluginDownload")
                            put("req", req)
                            put("ok", false)
                            put("errorCode", "DOWNLOAD_DIR_NOT_SET")
                            put("error", tr("尚未设置下载目录，请先选择保存位置", "No download folder is set yet. Please choose a save location first."))
                        }.toString())
                        return@launch
                    }
                    send(buildJsonObject {
                        put("type", "downloadProgress")
                        put("req", req)
                        put("index", 0)
                        put("total", 1)
                        put("title", cached.title)
                        put("artist", cached.artist)
                        put("downloadedBytes", 0L)
                        put("totalBytes", -1L)
                        put("percent", 0)
                    }.toString())
                    val resolvedQuality = resolvePluginDownloadQuality(requestedQuality, cached.qualities)
                    val (savedPath, lyricsSaved) = plugins.downloadTrack(
                        item = cached,
                        targetDir = targetDir,
                        quality = resolvedQuality,
                        lyricFallback = { auroraTrack ->
                            val sources = desk.session.effectiveLyricSources()
                            if (sources.isEmpty()) {
                                ""
                            } else {
                                val cues = withTimeoutOrNull(8_000L) {
                                    onlineLyrics(
                                        auroraTrack,
                                        auroraTrack.durationMs,
                                        sources,
                                        apiKeyProvider = { id -> desk.file.restoredExternalApiKey("lyric", id) },
                                    )
                                }.orEmpty()
                                if (cues.isEmpty()) "" else formatPluginCuesAsLrc(auroraTrack, cues)
                            }
                        },
                        onProgress = { dl, tot ->
                            val pct = if (tot > 0L) ((dl.toDouble() / tot.toDouble()) * 100.0).toInt().coerceIn(0, 99) else 0
                            send(buildJsonObject {
                                put("type", "downloadProgress")
                                put("req", req)
                                put("index", 0)
                                put("total", 1)
                                put("title", cached.title)
                                put("artist", cached.artist)
                                put("downloadedBytes", dl)
                                put("totalBytes", tot)
                                put("percent", pct)
                            }.toString())
                        },
                    )
                    val normTarget = targetDir.toAbsolutePath().normalize()
                    val inLibrary = desk.session.folders.any { folder ->
                        runCatching {
                            normTarget.startsWith(java.nio.file.Path.of(folder).toAbsolutePath().normalize())
                        }.getOrDefault(false)
                    }
                    if (inLibrary) desk.refreshLocal()
                    DownloadFolderIndex.invalidate()
                    send(buildJsonObject {
                        put("type", "pluginDownload")
                        put("req", req)
                        put("ok", true)
                        put("path", savedPath.toString())
                        put("directory", targetDir.toString())
                        put("lyricsSaved", lyricsSaved)
                    }.toString())
                } catch (e: kotlinx.coroutines.CancellationException) {
                    throw e
                } catch (e: Exception) {
                    val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                    DiagLogger.warn("Plugins", "Plugin download failed: $msg")
                    send(buildJsonObject {
                        put("type", "pluginDownload")
                        put("req", req)
                        put("ok", false)
                        put("error", msg)
                    }.toString())
                }
            }
        }
        "play" -> {
            val pluginId = text(command, "pluginId").orEmpty()
            val trackId = text(command, "trackId").orEmpty()
            val trackKey = text(command, "trackKey").orEmpty()
            val quality = text(command, "quality").orEmpty().ifBlank { "standard" }
            val fallbackItem = PluginTrack(
                id = trackId,
                pluginId = pluginId,
                pluginName = text(command, "pluginName").orEmpty(),
                title = text(command, "title").orEmpty(),
                artist = text(command, "artist").orEmpty(),
                album = text(command, "album").orEmpty(),
                artworkUrl = text(command, "artworkUrl").orEmpty(),
                durationMs = command["durationMs"]?.jsonPrimitive?.longOrNull ?: 0L,
                sourceHint = text(command, "sourceHint").orEmpty(),
                rawJson = text(command, "rawJson").orEmpty().ifBlank { "{}" },
            )
            val cached = plugins.findCachedTrack(trackKey) ?: fallbackItem
            plugins.cacheTrack(cached)
            val playEpoch = cancelPendingPluginPlay()
            val playSeq = pluginPlaySeq.get()
            val launchedJob = pluginScope.launch(Dispatchers.IO) {
                try {
                    val outcome = plugins.resolveMediaSourceDetailed(cached, quality, overallBudgetMs = 18_000L)
                    if (playSeq != pluginPlaySeq.get() || desk.playbackEpoch.get() != playEpoch) {
                        send(buildJsonObject {
                            put("type", "pluginPlay")
                            put("req", req)
                            put("ok", false)
                            put("errorKind", "cancelled")
                            put("error", "")
                        }.toString())
                        return@launch
                    }
                    if (outcome.playableUrl == null || outcome.source == null) {
                        send(buildJsonObject {
                            put("type", "pluginPlay")
                            put("req", req)
                            put("ok", false)
                            put("errorKind", outcome.errorKind.ifBlank { "no_url" })
                            put("error", PluginSecurity.redact(outcome.detail.ifBlank { "No playable stream URL returned" }))
                        }.toString())
                        return@launch
                    }
                    val source = outcome.source
                    // Keep streamUrl empty on the Track model so ephemeral loopback proxy tokens or
                    // expiring CDN URLs are never persisted to session.json; Desk.start() hits
                    // PluginManager's 90s resolvedUrlCache immediately and re-resolves on retry/restart.
                    val track = plugins.toAuroraTrack(cached, streamUrl = "").copy(
                        format = source.format.ifBlank { source.quality },
                    )
                    // Optionally build queue if sibling items were supplied
                    val queueArray = command["queue"] as? JsonArray
                    val committed = if (queueArray != null && queueArray.isNotEmpty()) {
                        val tracks = ArrayList<Track>(queueArray.size)
                        var startIdx = 0
                        queueArray.forEachIndexed { _, el ->
                            val obj = el as? JsonObject ?: return@forEachIndexed
                            val k = obj["key"]?.jsonPrimitive?.content.orEmpty()
                            if (k == track.key) {
                                startIdx = tracks.size
                                tracks += track
                            } else {
                                val sibling = plugins.findCachedTrack(k)
                                if (sibling != null) {
                                    tracks += plugins.toAuroraTrack(sibling)
                                }
                            }
                        }
                        if (tracks.isEmpty()) {
                            desk.playTracksIfEpochMatches(playEpoch, listOf(track), 0)
                        } else {
                            desk.playTracksIfEpochMatches(playEpoch, tracks, startIdx)
                        }
                    } else {
                        desk.playTracksIfEpochMatches(playEpoch, listOf(track), 0)
                    }
                    if (!committed) {
                        send(buildJsonObject {
                            put("type", "pluginPlay")
                            put("req", req)
                            put("ok", false)
                            put("errorKind", "cancelled")
                            put("error", "")
                        }.toString())
                        return@launch
                    }
                    stateDirty.set(true)
                    send(buildJsonObject {
                        put("type", "pluginPlay")
                        put("req", req)
                        put("ok", true)
                        put("trackKey", track.key)
                        put("resolvedBy", source.resolvedByPluginId)
                    }.toString())
                } catch (_: kotlinx.coroutines.CancellationException) {
                    send(buildJsonObject {
                        put("type", "pluginPlay")
                        put("req", req)
                        put("ok", false)
                        put("errorKind", "cancelled")
                        put("error", "")
                    }.toString())
                } catch (e: Exception) {
                    val msg = PluginSecurity.redact(e.message ?: e.javaClass.simpleName)
                    DiagLogger.warn("Plugins", "Plugin playback failed: $msg")
                    send(buildJsonObject {
                        put("type", "pluginPlay")
                        put("req", req)
                        put("ok", false)
                        put("error", msg)
                    }.toString())
                }
            }
            pluginPlayJob.set(launchedJob)
        }
        else -> send(pluginsStateJson(req))
    }
    return true
}

private fun formatPluginCuesAsLrc(track: Track, cues: List<Cue>): String {
    fun fmt(ms: Long): String {
        val safe = ms.coerceAtLeast(0L)
        val minutes = safe / 60000L
        val seconds = (safe % 60000L) / 1000L
        val centis = (safe % 1000L) / 10L
        return String.format("%02d:%02d.%02d", minutes, seconds, centis)
    }
    val sb = StringBuilder()
    if (track.title.isNotBlank()) sb.appendLine("[ti:${track.title.trim()}]")
    if (track.artist.isNotBlank()) sb.appendLine("[ar:${track.artist.trim()}]")
    if (track.album.isNotBlank()) sb.appendLine("[al:${track.album.trim()}]")
    for (cue in cues) {
        if (cue.at >= 0L) {
            sb.append('[').append(fmt(cue.at)).append(']')
            if (cue.words.isNotEmpty()) {
                for (w in cue.words) {
                    if (w.at >= 0L) sb.append('<').append(fmt(w.at)).append('>')
                    sb.append(w.text)
                }
                sb.appendLine()
            } else {
                sb.appendLine(cue.text)
            }
        } else if (cue.text.isNotBlank()) {
            sb.appendLine(cue.text)
        }
    }
    return sb.toString()
}
