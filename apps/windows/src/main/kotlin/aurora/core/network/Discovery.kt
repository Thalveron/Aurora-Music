package aurora.core.network

import aurora.core.i18n.*
import aurora.core.logging.DiagLogger
import aurora.features.library.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.OkHttpClient
import okhttp3.Request
import org.w3c.dom.Element
import java.io.ByteArrayInputStream
import java.io.File
import java.net.URI
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.time.Instant
import java.time.ZoneOffset
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.util.HexFormat
import java.util.Locale
import javax.xml.parsers.DocumentBuilderFactory

@Serializable
enum class RadioCategory { SLEEP, EMOTION, PHILOSOPHY, HISTORY, STORY, SCIENCE, MUSIC, NEWS }

internal fun RadioCategory.text() = when (this) {
    RadioCategory.SLEEP -> tr("助眠放松", "Sleep & relax")
    RadioCategory.EMOTION -> tr("情感治愈", "Emotional healing")
    RadioCategory.PHILOSOPHY -> tr("哲学人生", "Philosophy & life")
    RadioCategory.HISTORY -> tr("历史人文", "History & culture")
    RadioCategory.STORY -> tr("有声故事", "Audio stories")
    RadioCategory.SCIENCE -> tr("知识科普", "Knowledge & science")
    RadioCategory.MUSIC -> tr("音乐广播", "Music radio")
    RadioCategory.NEWS -> tr("新闻资讯", "News")
}

private data class CategorySpec(
    val radioTags: List<String>,
    val radioNames: List<String>,
    val appleTerms: List<String>,
)

private val categorySpecs = mapOf(
    RadioCategory.SLEEP to CategorySpec(
        listOf("ambient", "sleep", "chillout", "relaxing"), listOf("助眠", "放松", "轻音乐"),
        listOf("助眠", "白噪音", "冥想", "放松"),
    ),
    RadioCategory.EMOTION to CategorySpec(
        listOf("lofi", "chill", "lounge", "easy listening"), listOf("情感", "治愈", "夜听"),
        listOf("情感", "治愈", "心理", "情绪"),
    ),
    RadioCategory.PHILOSOPHY to CategorySpec(
        listOf("meditation", "classical", "talk", "culture"), listOf("哲学", "文化", "人文"),
        listOf("哲学", "人生", "思想", "成长"),
    ),
    RadioCategory.HISTORY to CategorySpec(
        listOf("history", "culture", "classical", "public radio"), listOf("历史", "文化", "戏曲"),
        listOf("历史", "人文", "文化", "读书"),
    ),
    RadioCategory.STORY to CategorySpec(
        listOf("audiobook", "storytelling", "drama", "talk"), listOf("故事", "小说", "评书"),
        listOf("故事", "有声书", "小说", "悬疑"),
    ),
    RadioCategory.SCIENCE to CategorySpec(
        listOf("science", "education", "talk", "public radio"), listOf("科普", "知识", "教育"),
        listOf("科普", "知识", "科学", "教育"),
    ),
    RadioCategory.MUSIC to CategorySpec(
        listOf("jazz", "classical", "acoustic", "indie"), listOf("音乐", "古典", "爵士"),
        listOf("音乐电台", "音乐", "古典音乐", "电台"),
    ),
    RadioCategory.NEWS to CategorySpec(
        listOf("news", "information", "talk", "world news"), listOf("新闻", "资讯", "财经"),
        listOf("新闻", "资讯", "时事", "财经"),
    ),
)

internal fun RadioCategory.radioTags(): List<String> = categorySpecs.getValue(this).radioTags
internal fun RadioCategory.radioNames(): List<String> = categorySpecs.getValue(this).radioNames
internal fun RadioCategory.appleTerms(): List<String> = categorySpecs.getValue(this).appleTerms

@Serializable
data class RadioStation(
    val id: String,
    val name: String,
    val url: String,
    val artworkUrl: String = "",
    val tags: String = "",
    val homepage: String = "",
    val language: String = "",
    val codec: String = "",
    val bitrate: Int = 0,
    val country: String = "",
    val sourceId: String = "",
) {
    fun toTrack() = Track(
        id = "radio-browser:$id", title = name, artist = tags, album = homepage,
        source = "radio-browser", streamUrl = url, artworkUrl = artworkUrl,
    )
}

@Serializable
data class PodcastShow(
    val id: String,
    val title: String,
    val author: String = "",
    val description: String = "",
    val artworkUrl: String = "",
    val feedUrl: String = "",
    val genre: String = "",
    val episodeCount: Int = 0,
    val category: String = "",
)

@Serializable
data class PodcastEpisode(
    val id: String,
    val showId: String,
    val title: String,
    val description: String = "",
    val audioUrl: String,
    val artworkUrl: String = "",
    val publishedAt: Long = 0,
    val durationMs: Long = 0,
) {
    fun toTrack(show: PodcastShow) = Track(
        id = "podcast:$showId:$id", title = title, artist = show.author, album = show.title,
        source = "podcast", streamUrl = audioUrl, artworkUrl = artworkUrl.ifBlank { show.artworkUrl },
    )
}

internal data class RssFeed(val show: PodcastShow, val episodes: List<PodcastEpisode>)

private val discoveryJson = Json { ignoreUnknownKeys = true }

internal object DiscoveryCache {
    private val root: Path by lazy {
        val base = System.getenv("LOCALAPPDATA")?.takeIf { it.isNotBlank() }
            ?: System.getProperty("java.io.tmpdir")
        Path.of(base, "AuroraMusicWindows", "discovery-cache")
    }
    @Serializable
    private data class Entry(val at: Long, val body: String)

    private val memory = object : LinkedHashMap<String, Entry>(16, 0.75f, true) {}
    private val inFlight = HashMap<String, CompletableDeferred<String?>>()
    private val mutex = Mutex()
    private const val MAX_MEMORY_ENTRIES = 64
    private const val MAX_MEMORY_CHARS = 8 * 1024 * 1024

    private fun remember(key: String, entry: Entry) {
        memory[key] = entry
        var chars = memory.values.sumOf { it.body.length }
        val iterator = memory.entries.iterator()
        while ((memory.size > MAX_MEMORY_ENTRIES || chars > MAX_MEMORY_CHARS) && iterator.hasNext()) {
            val remove = iterator.next()
            chars -= remove.value.body.length
            iterator.remove()
        }
    }

    private fun file(key: String): Path {
        val hash = MessageDigest.getInstance("SHA-256").digest(key.toByteArray())
        return root.resolve(HexFormat.of().formatHex(hash) + ".json")
    }

    private suspend fun read(key: String, ttl: Long): String? = mutex.withLock {
        withContext(Dispatchers.IO) {
            memory[key]?.let { cached ->
                if (System.currentTimeMillis() - cached.at <= ttl) return@withContext cached.body
                memory.remove(key)
            }
            try {
                val path = file(key)
                if (!Files.isRegularFile(path)) return@withContext null
                val entry = discoveryJson.decodeFromString<Entry>(Files.readString(path))
                if (System.currentTimeMillis() - entry.at > ttl) return@withContext null
                remember(key, entry)
                entry.body
            } catch (e: Exception) {
                DiagLogger.warnThrottled("discovery-cache-read", "DiscoveryCache", "Cache read failed: ${e.javaClass.simpleName}")
                null
            }
        }
    }

    private suspend fun stale(key: String): String? = mutex.withLock {
        withContext(Dispatchers.IO) {
            memory[key]?.body?.let { return@withContext it }
            try {
                val path = file(key)
                if (!Files.isRegularFile(path)) null
                else discoveryJson.decodeFromString<Entry>(Files.readString(path)).body
            } catch (e: Exception) {
                DiagLogger.warnThrottled("discovery-cache-stale", "DiscoveryCache", "Stale cache read failed: ${e.javaClass.simpleName}")
                null
            }
        }
    }

    suspend fun cached(key: String, ttl: Long, fetch: suspend () -> String?): String? {
        read(key, ttl)?.let { return it }
        val deferred: CompletableDeferred<String?>
        val owner: Boolean
        mutex.withLock {
            val existing = inFlight[key]
            if (existing != null) {
                deferred = existing
                owner = false
            } else {
                deferred = CompletableDeferred()
                inFlight[key] = deferred
                owner = true
            }
        }
        if (!owner) return deferred.await()
        return try {
            val fresh = try {
                fetch()
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (e: Exception) {
                DiagLogger.warnThrottled("discovery-fetch", "DiscoveryCache", "Fetch failed: ${e.javaClass.simpleName}")
                null
            }
            val result = if (fresh != null) {
                mutex.withLock {
                    withContext(Dispatchers.IO) {
                        try {
                            Files.createDirectories(root)
                            val temp = Files.createTempFile(root, "cache", ".tmp")
                            try {
                                Files.writeString(temp, discoveryJson.encodeToString(Entry(System.currentTimeMillis(), fresh)))
                                try {
                                    Files.move(temp, file(key), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
                                } catch (_: java.nio.file.AtomicMoveNotSupportedException) {
                                    Files.move(temp, file(key), StandardCopyOption.REPLACE_EXISTING)
                                }
                            } finally {
                                Files.deleteIfExists(temp)
                            }
                        } catch (e: Exception) {
                            DiagLogger.warnThrottled("discovery-cache-write", "DiscoveryCache", "Cache write failed: ${e.javaClass.simpleName}")
                        }
                    }
                    remember(key, Entry(System.currentTimeMillis(), fresh))
                }
                fresh
            } else stale(key)
            deferred.complete(result)
            result
        } catch (e: Throwable) {
            deferred.complete(null)
            throw e
        } finally {
            withContext(NonCancellable) {
                mutex.withLock { if (inFlight[key] === deferred) inFlight.remove(key) }
            }
        }
    }

    suspend fun clear() = mutex.withLock {
        memory.clear()
        withContext(Dispatchers.IO) {
            try {
                if (Files.isDirectory(root)) Files.list(root).use { stream -> stream.forEach { Files.deleteIfExists(it) } }
            } catch (e: Exception) {
                DiagLogger.warn("DiscoveryCache", "Cache clear failed: ${e.javaClass.simpleName}")
            }
        }
    }
}

private fun validPublicHttps(value: String): String? = runCatching {
    HttpClients.validatePublicHttpsUrl(value.trim(), resolveDns = false).toString()
}.getOrNull()

private suspend fun getExternalText(
    url: String,
    maxBytes: Int,
    headers: Map<String, String> = emptyMap(),
    client: OkHttpClient = HttpClients.externalPublicClient(12L),
): String? = withContext(Dispatchers.IO) {
    try {
        val validated = HttpClients.validatePublicHttpsUrl(url, resolveDns = false)
        val reqBuilder = Request.Builder()
            .url(validated)
            .header("User-Agent", "AuroraMusic/1.0 (Windows Radio)")
            .get()
        headers.forEach { (k, v) ->
            if (k.lowercase() !in HttpClients.SENSITIVE_HEADERS) {
                reqBuilder.header(k, v)
            }
        }
        client.newCall(reqBuilder.build()).execute().use { response ->
            if (response.code !in 200..299) return@withContext null
            val bytes = HttpClients.readBoundedBytes(response, maxBytes)
            val ct = response.header("Content-Type").orEmpty()
            val charset = Regex("""charset=([A-Za-z0-9._-]+)""", RegexOption.IGNORE_CASE)
                .find(ct)?.groupValues?.get(1)?.let { runCatching { charset(it) }.getOrNull() } ?: Charsets.UTF_8
            String(bytes, charset)
        }
    } catch (cancel: CancellationException) {
        throw cancel
    } catch (e: Exception) {
        DiagLogger.warnThrottled("discovery-http", "Discovery", "External fetch failed: ${e.javaClass.simpleName}")
        null
    }
}

private fun enc(value: String) = URLEncoder.encode(value, Charsets.UTF_8)

internal fun parseRadioStations(body: String, sourceId: String = "", allowPrivateLan: Boolean = false): List<RadioStation> =
    RadioJsonAdapter.parseStations(body, sourceId = sourceId, allowPrivateLan = allowPrivateLan)

internal fun parseAppleShows(body: String, category: RadioCategory): List<PodcastShow> {
    val array = runCatching {
        discoveryJson.parseToJsonElement(body).jsonObject["results"]?.jsonArray
    }.getOrNull() ?: return emptyList()
    return array.mapNotNull { element ->
        val obj = runCatching { element.jsonObject }.getOrNull() ?: return@mapNotNull null
        fun text(key: String) = runCatching { obj[key]?.jsonPrimitive?.content }.getOrNull().orEmpty()
        if (runCatching { obj["wrapperType"]?.jsonPrimitive?.content }.getOrNull() != "track") return@mapNotNull null
        val feed = validPublicHttps(text("feedUrl")) ?: return@mapNotNull null
        val id = text("collectionId").ifBlank { feed }
        val title = text("collectionName").trim().ifBlank { return@mapNotNull null }
        PodcastShow(
            id = id,
            title = title,
            author = text("artistName"),
            artworkUrl = validPublicHttps(text("artworkUrl600").ifBlank { text("artworkUrl100") }).orEmpty(),
            feedUrl = feed,
            genre = text("primaryGenreName"),
            episodeCount = text("trackCount").toIntOrNull() ?: 0,
            category = category.name,
        )
    }.distinctBy { it.feedUrl }
}

internal fun parseAppleEpisodes(body: String, show: PodcastShow): List<PodcastEpisode> {
    val array = runCatching {
        discoveryJson.parseToJsonElement(body).jsonObject["results"]?.jsonArray
    }.getOrNull() ?: return emptyList()
    return array.mapNotNull { element ->
        val obj = runCatching { element.jsonObject }.getOrNull() ?: return@mapNotNull null
        if (runCatching { obj["wrapperType"]?.jsonPrimitive?.content }.getOrNull() != "podcastEpisode") return@mapNotNull null
        fun text(key: String) = runCatching { obj[key]?.jsonPrimitive?.content }.getOrNull().orEmpty()
        val audio = validPublicHttps(text("episodeUrl")) ?: return@mapNotNull null
        val title = text("trackName").trim().ifBlank { return@mapNotNull null }
        val date = parseIsoInstant(text("releaseDate"))
        PodcastEpisode(
            id = text("trackId").ifBlank { audio },
            showId = show.id,
            title = title,
            description = plainText(text("description")),
            audioUrl = audio,
            artworkUrl = validPublicHttps(text("artworkUrl600").ifBlank { text("artworkUrl100") }).orEmpty(),
            publishedAt = date,
            durationMs = text("trackTimeMillis").toLongOrNull() ?: 0,
        )
    }.sortedByDescending { it.publishedAt }
}

private fun parseIsoInstant(value: String): Long = runCatching { Instant.parse(value).toEpochMilli() }.getOrDefault(0)

private fun parseDate(value: String): Long {
    if (value.isBlank()) return 0
    runCatching { return Instant.parse(value).toEpochMilli() }
    val patterns = listOf(
        "EEE, dd MMM yyyy HH:mm:ss zzz", "EEE, dd MMM yyyy HH:mm:ss Z",
        "yyyy-MM-dd'T'HH:mm:ssXXX", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd",
    )
    for (pattern in patterns) {
        runCatching {
            val formatter = DateTimeFormatter.ofPattern(pattern, Locale.ENGLISH)
            val parsed = ZonedDateTime.parse(value, formatter)
            return parsed.toInstant().toEpochMilli()
        }
        runCatching {
            val formatter = DateTimeFormatter.ofPattern(pattern, Locale.ENGLISH)
            val parsed = java.time.LocalDateTime.parse(value.replace("Z", ""), formatter)
            return parsed.toInstant(ZoneOffset.UTC).toEpochMilli()
        }
    }
    return 0
}

private fun parseDuration(value: String): Long {
    val text = value.trim()
    if (text.isEmpty()) return 0
    if (text.all { it.isDigit() }) return text.toLong() * 1000
    val parts = text.split(':').mapNotNull { it.toDoubleOrNull() }
    if (parts.isEmpty()) return 0
    var seconds = 0.0
    parts.forEach { seconds = seconds * 60 + it }
    return (seconds * 1000).toLong()
}

internal fun plainText(value: String): String = runCatching {
    value.replace(Regex("(?is)<(script|style).*?</\\1>"), " ")
        .replace(Regex("<[^>]+>"), " ")
        .replace("&nbsp;", " ").replace("&amp;", "&").replace("&quot;", "\"")
        .replace("&#39;", "'").replace("&apos;", "'").replace(Regex("\\s+"), " ").trim()
}.getOrDefault("")

private fun directChildren(parent: Element, tag: String): List<Element> =
    (0 until parent.childNodes.length).map { parent.childNodes.item(it) }
        .filterIsInstance<Element>().filter { it.tagName == tag }

private fun firstText(parent: Element, tag: String): String =
    directChildren(parent, tag).firstOrNull()?.textContent?.trim().orEmpty()

private fun channel(doc: org.w3c.dom.Document): Element? =
    directChildren(doc.documentElement, "channel").firstOrNull()

internal fun parseRssFeed(body: String, category: RadioCategory = RadioCategory.STORY): RssFeed? {
    val doc = runCatching {
        val factory = DocumentBuilderFactory.newInstance()
        factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true)
        factory.setFeature("http://xml.org/sax/features/external-general-entities", false)
        factory.setFeature("http://xml.org/sax/features/external-parameter-entities", false)
        factory.isNamespaceAware = false
        factory.newDocumentBuilder().parse(ByteArrayInputStream(body.toByteArray(Charsets.UTF_8)))
    }.getOrNull() ?: return null
    val ch = channel(doc) ?: return null
    val title = firstText(ch, "title").ifBlank { return null }
    val image = directChildren(ch, "itunes:image").firstOrNull()?.getAttribute("href").orEmpty()
        .ifBlank {
            directChildren(ch, "image").firstOrNull()?.let { firstText(it, "url") }.orEmpty()
        }
        .ifBlank { firstText(ch, "image") }
    val show = PodcastShow(
        id = "rss:${title.hashCode()}",
        title = title,
        author = firstText(ch, "itunes:author").ifBlank { firstText(ch, "author") },
        description = plainText(firstText(ch, "description")),
        artworkUrl = validPublicHttps(image).orEmpty(),
        feedUrl = "",
        genre = firstText(ch, "category"),
        category = category.name,
    )
    val episodes = directChildren(ch, "item").mapNotNull { item ->
        val enclosure = directChildren(item, "enclosure").firstOrNull()
        val audio = validPublicHttps(enclosure?.getAttribute("url").orEmpty()) ?: return@mapNotNull null
        val itemTitle = firstText(item, "title").ifBlank { return@mapNotNull null }
        val itemImage = directChildren(item, "itunes:image").firstOrNull()?.getAttribute("href").orEmpty()
        PodcastEpisode(
            id = firstText(item, "guid").ifBlank { audio },
            showId = show.id,
            title = itemTitle,
            description = plainText(firstText(item, "description")),
            audioUrl = audio,
            artworkUrl = validPublicHttps(itemImage).orEmpty().ifBlank { show.artworkUrl },
            publishedAt = parseDate(firstText(item, "pubDate")),
            durationMs = parseDuration(firstText(item, "itunes:duration")),
        )
    }.sortedByDescending { it.publishedAt }
    return RssFeed(show.copy(episodeCount = episodes.size), episodes)
}

/**
 * Zero-builtin internet radio & user RSS discovery engine.
 *
 * Security & neutrality invariants:
 * - Zero built-in third-party radio directory URLs, zero built-in curated SomaFM stations,
 *   zero built-in Apple iTunes podcast URLs.
 * - Queries ONLY user-configured [RadioSource] entries via [HttpClients.externalPublicClient]
 *   (strict public HTTPS + SafePublicDns + unauthenticated).
 */
internal object DiscoverApi {
    private const val MAX_PLAYLIST_BYTES = 4 * 1024 * 1024

    /** Queries a user-configured Radio Browser compatible API URL. */
    private suspend fun queryRadioBrowserApi(
        source: RadioSource,
        cacheKey: String,
        params: Map<String, String>,
        client: OkHttpClient = HttpClients.externalPublicClient(12L),
    ): List<RadioStation> {
        val base = runCatching { HttpClients.validatePublicHttpsUrl(source.url, resolveDns = false).toString().trimEnd('/') }
            .getOrNull() ?: return emptyList()
        val searchEndpoint = if (base.contains("/json/stations")) base else "$base/json/stations/search"
        val sep = if ('?' in searchEndpoint) '&' else '?'
        val url = searchEndpoint + sep + params.entries.joinToString("&") { "${it.key}=${enc(it.value)}" }
        val body = DiscoveryCache.cached(cacheKey, 2 * 60 * 60 * 1000L) {
            getExternalText(url, MAX_PLAYLIST_BYTES, client = client)
        } ?: return emptyList()
        return RadioJsonAdapter.parseStations(body, sourceId = source.id, allowPrivateLan = false)
    }

    /** Imports stations from a user-supplied remote URL (`.m3u`/`.m3u8`/`.pls`/JSON/Radio Browser). */
    suspend fun fetchFromSource(
        source: RadioSource,
        query: String = "",
        category: RadioCategory? = null,
        offset: Int = 0,
        limit: Int = 40,
        client: OkHttpClient = HttpClients.externalPublicClient(12L),
    ): List<RadioStation> {
        if (!source.enabled) return emptyList()
        val cleanUrl = HttpClients.validatePublicHttpsUrl(source.url, resolveDns = false).toString()
        return when (source.type) {
            RadioSourceType.CUSTOM_STATION -> {
                val safeStream = RadioUrlSanitizer.sanitizeStreamUrl(cleanUrl, allowPrivateLan = false)
                if (safeStream.isEmpty()) emptyList()
                else listOf(
                    RadioStation(
                        id = RadioUrlSanitizer.stableStationId(source.id, safeStream, source.name),
                        name = source.name.ifBlank { "Radio Station" },
                        url = safeStream,
                        codec = RadioUrlSanitizer.inferCodecFromUrl(safeStream),
                        sourceId = source.id,
                    ),
                )
            }
            RadioSourceType.RADIO_BROWSER_API -> {
                val params = linkedMapOf(
                    "hidebroken" to "true",
                    "lastcheckok" to "1",
                    "order" to "votes",
                    "reverse" to "true",
                    "limit" to limit.toString(),
                    "offset" to offset.toString(),
                )
                if (query.isNotBlank()) {
                    params["name"] = query
                } else if (category != null) {
                    categorySpecs[category]?.radioTags?.firstOrNull()?.let { params["tag"] = it }
                }
                val key = "radio-src:${source.id}:${category?.name.orEmpty()}:${query.lowercase()}:$offset:$limit"
                queryRadioBrowserApi(source, key, params, client)
            }
            RadioSourceType.JSON_LIST, RadioSourceType.M3U_PLAYLIST, RadioSourceType.PLS_PLAYLIST -> {
                val body = DiscoveryCache.cached("radio-list:${source.id}:${cleanUrl.lowercase()}", 60 * 60 * 1000L) {
                    getExternalText(cleanUrl, MAX_PLAYLIST_BYTES, client = client)
                } ?: return emptyList()
                val parsed = RadioSourceAdapterRegistry.parseAuto(
                    rawContent = body,
                    sourceId = source.id,
                    hintName = cleanUrl.substringBefore('?'),
                    allowPrivateLan = false,
                )
                if (query.isBlank()) parsed.take(limit)
                else parsed.filter {
                    it.name.contains(query, ignoreCase = true) ||
                        it.tags.contains(query, ignoreCase = true) ||
                        it.country.contains(query, ignoreCase = true)
                }.take(limit)
            }
        }
    }

    /** Imports stations from a local `.m3u` / `.m3u8` / `.pls` / `.json` file on disk. */
    suspend fun importLocalFile(file: File, sourceId: String = "local-file"): List<RadioStation> =
        withContext(Dispatchers.IO) {
            require(file.isFile) { tr("找不到电台列表文件", "Radio playlist file not found") }
            require(file.length() <= MAX_PLAYLIST_BYTES.toLong()) {
                tr("电台列表文件超过 4 MiB 上限", "Radio playlist file exceeds 4 MiB limit")
            }
            val content = file.readText(StandardCharsets.UTF_8)
            RadioSourceAdapterRegistry.parseAuto(
                rawContent = content,
                sourceId = sourceId,
                hintName = file.name,
                allowPrivateLan = false,
            )
        }

    /** Queries ONLY user-configured radio sources (0 built-in third-party URLs). */
    suspend fun stations(
        category: RadioCategory,
        query: String = "",
        offset: Int = 0,
        limit: Int = 24,
        sources: List<RadioSource> = emptyList(),
        client: OkHttpClient = HttpClients.externalPublicClient(12L),
    ): List<RadioStation> {
        val enabled = sources.filter { it.enabled }.sortedBy { it.priority }
        if (enabled.isEmpty()) return emptyList()
        val merged = mutableListOf<RadioStation>()
        val seenUrls = HashSet<String>()
        for (src in enabled) {
            if (merged.size >= limit) break
            val items = try {
                fetchFromSource(src, query = query, category = category, offset = offset, limit = limit, client = client)
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (e: Exception) {
                DiagLogger.warn("DiscoverApi", "Radio source ${src.name} failed: ${e.javaClass.simpleName}")
                emptyList()
            }
            for (item in items) {
                if (seenUrls.add(item.url.lowercase())) {
                    merged += item
                    if (merged.size >= limit) break
                }
            }
        }
        return merged.distinctBy { it.id }.take(limit)
    }

    /** Tests connectivity & parses sample stations for one user-configured [RadioSource]. */
    suspend fun testRadioSource(
        source: RadioSource,
        client: OkHttpClient = HttpClients.externalPublicClient(10L),
    ): Pair<Boolean, String> = withContext(Dispatchers.IO) {
        try {
            val cleanUrl = HttpClients.validatePublicHttpsUrl(source.url, resolveDns = false).toString()
            val list = fetchFromSource(source.copy(url = cleanUrl, enabled = true), limit = 10, client = client)
            if (list.isEmpty()) {
                false to tr("连接成功但未解析到有效电台流", "Connected, but no valid radio stations were parsed")
            } else {
                true to tf("连接成功，解析到 %d 个电台", "Connected; parsed %d stations", list.size)
            }
        } catch (cancel: CancellationException) {
            throw cancel
        } catch (e: Exception) {
            false to (tr("连接失败：", "Connection failed: ") + DiagLogger.redact(e.message ?: e.javaClass.simpleName))
        }
    }

    /** Zero built-in third-party podcast directory URLs; returns empty unless user subscribes via RSS. */
    @Suppress("UNUSED_PARAMETER")
    suspend fun podcasts(category: RadioCategory, query: String = "", limit: Int = 30): List<PodcastShow> = emptyList()

    /** Fetches episodes strictly from the user's subscribed RSS feed URL. */
    suspend fun episodes(show: PodcastShow, limit: Int = 50): List<PodcastEpisode> =
        rssEpisodes(show, limit)

    suspend fun details(show: PodcastShow): PodcastShow {
        if (show.feedUrl.isBlank()) return show
        val feed = rssFeed(show) ?: return show
        return show.copy(
            author = show.author.ifBlank { feed.show.author },
            description = show.description.ifBlank { feed.show.description },
            artworkUrl = show.artworkUrl.ifBlank { feed.show.artworkUrl },
        )
    }

    private suspend fun rssFeed(show: PodcastShow): RssFeed? {
        if (show.feedUrl.isBlank()) return null
        val safeUrl = validPublicHttps(show.feedUrl) ?: return null
        val body = DiscoveryCache.cached("rss:$safeUrl", 2 * 60 * 60 * 1000L) {
            getExternalText(safeUrl, 12 * 1024 * 1024, mapOf("Accept" to "application/rss+xml, application/xml;q=0.9, */*;q=0.8"))
        } ?: return null
        val category = runCatching { RadioCategory.valueOf(show.category) }.getOrDefault(RadioCategory.STORY)
        val parsed = withContext(Dispatchers.IO) { parseRssFeed(body, category) } ?: return null
        return parsed.copy(show = parsed.show.copy(id = show.id, feedUrl = safeUrl))
    }

    private suspend fun rssEpisodes(show: PodcastShow, limit: Int): List<PodcastEpisode> =
        rssFeed(show)?.episodes?.take(limit).orEmpty()
}
