package aurora.core.network

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.w3c.dom.Element
import org.w3c.dom.Node
import java.io.ByteArrayInputStream
import java.net.URI
import java.net.URLEncoder
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.time.Duration
import java.time.Instant
import java.time.ZoneOffset
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.util.HexFormat
import java.util.Locale
import javax.xml.parsers.DocumentBuilderFactory
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.playback.*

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

/** Verified, free, no-key, high-uptime HTTPS public live streams (SomaFM) as reliable category supplements. */
private val curatedPublicStations: Map<RadioCategory, List<RadioStation>> = mapOf(
    RadioCategory.SLEEP to listOf(
        RadioStation("somafm-dronezone", "SomaFM · Drone Zone", "https://ice1.somafm.com/dronezone-128-mp3", "https://somafm.com/img3/dronezone-400.jpg", "Ambient · Sleep", "https://somafm.com/dronezone/", "english", "MP3", 128),
        RadioStation("somafm-deepspaceone", "SomaFM · Deep Space One", "https://ice1.somafm.com/deepspaceone-128-mp3", "https://somafm.com/img3/deepspaceone-400.jpg", "Deep Ambient · Relax", "https://somafm.com/deepspaceone/", "english", "MP3", 128),
        RadioStation("somafm-spacestation", "SomaFM · Space Station Soma", "https://ice1.somafm.com/spacestation-128-mp3", "https://somafm.com/img3/spacestation-400.jpg", "Space · Chill", "https://somafm.com/spacestation/", "english", "MP3", 128),
    ),
    RadioCategory.EMOTION to listOf(
        RadioStation("somafm-groovesalad", "SomaFM · Groove Salad", "https://ice1.somafm.com/groovesalad-128-mp3", "https://somafm.com/img3/groovesalad-400.jpg", "Chillout · Downtempo", "https://somafm.com/groovesalad/", "english", "MP3", 128),
        RadioStation("somafm-lush", "SomaFM · Lush", "https://ice1.somafm.com/lush-128-mp3", "https://somafm.com/img3/lush-400.jpg", "Dreamy · Vocals", "https://somafm.com/lush/", "english", "MP3", 128),
        RadioStation("somafm-fluid", "SomaFM · Fluid", "https://ice1.somafm.com/fluid-128-mp3", "https://somafm.com/img3/fluid-400.jpg", "Instrumental · Lo-fi", "https://somafm.com/fluid/", "english", "MP3", 128),
    ),
    RadioCategory.PHILOSOPHY to listOf(
        RadioStation("somafm-vaporwaves", "SomaFM · Vaporwaves", "https://ice1.somafm.com/vaporwaves-128-mp3", "https://somafm.com/img3/vaporwaves-400.jpg", "Reflective · Synth", "https://somafm.com/vaporwaves/", "english", "MP3", 128),
        RadioStation("somafm-synphaera", "SomaFM · Synphaera Radio", "https://ice1.somafm.com/synphaera-128-mp3", "https://somafm.com/img3/synphaera-400.jpg", "Electronic · Contemplative", "https://somafm.com/synphaera/", "english", "MP3", 128),
    ),
    RadioCategory.HISTORY to listOf(
        RadioStation("somafm-folkfwd", "SomaFM · Folk Forward", "https://ice1.somafm.com/folkfwd-128-mp3", "https://somafm.com/img3/folkfwd-400.jpg", "Folk · Culture", "https://somafm.com/folkfwd/", "english", "MP3", 128),
        RadioStation("somafm-thistle", "SomaFM · ThistleRadio", "https://ice1.somafm.com/thistle-128-mp3", "https://somafm.com/img3/thistle-400.jpg", "Celtic · Heritage", "https://somafm.com/thistle/", "english", "MP3", 128),
    ),
    RadioCategory.STORY to listOf(
        RadioStation("somafm-secretagent", "SomaFM · Secret Agent", "https://ice1.somafm.com/secretagent-128-mp3", "https://somafm.com/img3/secretagent-400.jpg", "Soundtrack · Lounge", "https://somafm.com/secretagent/", "english", "MP3", 128),
        RadioStation("somafm-suburbsofgoa", "SomaFM · Suburbs of Goa", "https://ice1.somafm.com/suburbsofgoa-128-mp3", "https://somafm.com/img3/suburbsofgoa-400.jpg", "World · Beats", "https://somafm.com/suburbsofgoa/", "english", "MP3", 128),
    ),
    RadioCategory.SCIENCE to listOf(
        RadioStation("somafm-missioncontrol", "SomaFM · Mission Control", "https://ice1.somafm.com/missioncontrol-128-mp3", "https://somafm.com/img3/missioncontrol-400.jpg", "NASA · Space Ambient", "https://somafm.com/missioncontrol/", "english", "MP3", 128),
        RadioStation("somafm-defcon", "SomaFM · DEF CON Radio", "https://ice1.somafm.com/defcon-128-mp3", "https://somafm.com/img3/defcon-400.jpg", "Tech · Electronic", "https://somafm.com/defcon/", "english", "MP3", 128),
    ),
    RadioCategory.MUSIC to listOf(
        RadioStation("somafm-sonicuniverse", "SomaFM · Sonic Universe", "https://ice1.somafm.com/sonicuniverse-128-mp3", "https://somafm.com/img3/sonicuniverse-400.jpg", "Jazz · Live Groove", "https://somafm.com/sonicuniverse/", "english", "MP3", 128),
        RadioStation("somafm-indiepop", "SomaFM · Indie Pop Rocks!", "https://ice1.somafm.com/indiepop-128-mp3", "https://somafm.com/img3/indiepop-400.jpg", "Indie · Live", "https://somafm.com/indiepop/", "english", "MP3", 128),
        RadioStation("somafm-covers", "SomaFM · Covers", "https://ice1.somafm.com/covers-128-mp3", "https://somafm.com/img3/covers-400.jpg", "Acoustic · Covers", "https://somafm.com/covers/", "english", "MP3", 128),
    ),
    RadioCategory.NEWS to listOf(
        RadioStation("somafm-sf1033", "SomaFM · SF 10-33", "https://ice1.somafm.com/sf1033-128-mp3", "https://somafm.com/img3/sf1033-400.jpg", "Scanner · Ambient", "https://somafm.com/sf1033/", "english", "MP3", 128),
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

    // Bounded in-memory layer: long sessions with many searches must not retain every body.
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
            runCatching {
                val path = file(key)
                if (!Files.isRegularFile(path)) return@runCatching null
                val entry = discoveryJson.decodeFromString<Entry>(Files.readString(path))
                if (System.currentTimeMillis() - entry.at > ttl) return@runCatching null
                remember(key, entry)
                entry.body
            }.getOrNull()
        }
    }

    private suspend fun stale(key: String): String? = mutex.withLock {
        withContext(Dispatchers.IO) {
            memory[key]?.body?.let { return@withContext it }
            runCatching { Files.readString(file(key)).let { discoveryJson.decodeFromString<Entry>(it).body } }
                .getOrNull()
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
            val fresh = runCatching { fetch() }.getOrNull()
            val result = if (fresh != null) {
                mutex.withLock {
                    withContext(Dispatchers.IO) {
                        runCatching {
                            Files.createDirectories(root)
                            val temp = Files.createTempFile(root, "cache", ".part")
                            try {
                                Files.writeString(temp, discoveryJson.encodeToString(Entry(System.currentTimeMillis(), fresh)))
                                Files.move(temp, file(key), StandardCopyOption.REPLACE_EXISTING)
                            } finally {
                                Files.deleteIfExists(temp)
                            }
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
            runCatching {
                if (Files.isDirectory(root)) Files.list(root).use { stream -> stream.forEach { Files.deleteIfExists(it) } }
            }
        }
    }
}

private val discoveryHttp get() = sharedHttpNoRedirect

private fun validHttp(value: String): String? = runCatching {
    val uri = URI(value.trim())
    require(uri.scheme == "http" || uri.scheme == "https")
    require(!uri.host.isNullOrBlank() && uri.userInfo == null)
    uri.toASCIIString()
}.getOrNull()

private suspend fun getText(url: String, maxBytes: Int, headers: Map<String, String> = emptyMap()): String? =
    withContext(Dispatchers.IO) {
        runCatching {
            val request = HttpRequest.newBuilder(publicContent(URI(url))).timeout(Duration.ofSeconds(12))
                .header("User-Agent", "AuroraMusic/0.4 (Windows discovery)")
                .apply { headers.forEach { (k, v) -> header(k, v) } }
                .GET().build()
            val response = discoveryHttp.send(request, limitedBytes(maxBytes))
            if (response.statusCode() !in 200..299) return@runCatching null
            val bytes = response.body()
            if (bytes.size > maxBytes) return@runCatching null
            val type = response.headers().firstValue("content-type").orElse("")
            val charset = Regex("""charset=([A-Za-z0-9._-]+)""", RegexOption.IGNORE_CASE)
                .find(type)?.groupValues?.get(1)?.let { runCatching { charset(it) }.getOrNull() } ?: Charsets.UTF_8
            String(bytes, charset)
        }.getOrNull()
    }

private fun enc(value: String) = URLEncoder.encode(value, Charsets.UTF_8)

internal fun parseRadioStations(body: String): List<RadioStation> {
    val array = runCatching { discoveryJson.parseToJsonElement(body).jsonArray }.getOrNull() ?: return emptyList()
    return array.mapNotNull { element ->
        val obj = runCatching { element.jsonObject }.getOrNull() ?: return@mapNotNull null
        fun text(key: String) = runCatching { obj[key]?.jsonPrimitive?.content }.getOrNull().orEmpty()
        // Filter out streams that failed the last health check.
        if (text("lastcheckok") == "0") return@mapNotNull null
        val url = validHttp(text("url_resolved").ifBlank { text("url") }) ?: return@mapNotNull null
        val name = text("name").trim().ifBlank { return@mapNotNull null }
        val codec = text("codec").trim().uppercase()
        if (codec.isNotEmpty() && codec !in setOf("MP3", "AAC", "AAC+", "OGG", "OPUS", "FLAC", "M3U8", "UNKNOWN")) {
            return@mapNotNull null
        }
        val cleanTags = text("tags").split(',').map { it.trim() }.filter { it.isNotEmpty() }.take(3).joinToString(" · ")
        RadioStation(
            id = text("stationuuid").ifBlank { url },
            name = name,
            url = url,
            artworkUrl = validHttp(text("favicon")).orEmpty(),
            tags = cleanTags,
            homepage = validHttp(text("homepage")).orEmpty(),
            language = text("language"),
            codec = codec,
            bitrate = text("bitrate").toIntOrNull() ?: 0,
        )
    }.distinctBy { it.id }.distinctBy { it.url.lowercase() }
        .sortedWith(compareByDescending<RadioStation> { it.url.startsWith("https://", ignoreCase = true) }
            .thenByDescending { it.artworkUrl.isNotEmpty() }
            .thenByDescending { it.bitrate })
}

internal fun parseAppleShows(body: String, category: RadioCategory): List<PodcastShow> {
    val array = runCatching {
        discoveryJson.parseToJsonElement(body).jsonObject["results"]?.jsonArray
    }.getOrNull() ?: return emptyList()
    return array.mapNotNull { element ->
        val obj = runCatching { element.jsonObject }.getOrNull() ?: return@mapNotNull null
        fun text(key: String) = runCatching { obj[key]?.jsonPrimitive?.content }.getOrNull().orEmpty()
        if (runCatching { obj["wrapperType"]?.jsonPrimitive?.content }.getOrNull() != "track") return@mapNotNull null
        val feed = validHttp(text("feedUrl")) ?: return@mapNotNull null
        val id = text("collectionId").ifBlank { feed }
        val title = text("collectionName").trim().ifBlank { return@mapNotNull null }
        PodcastShow(
            id = id,
            title = title,
            author = text("artistName"),
            artworkUrl = validHttp(text("artworkUrl600").ifBlank { text("artworkUrl100") }).orEmpty(),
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
        val audio = validHttp(text("episodeUrl")) ?: return@mapNotNull null
        val title = text("trackName").trim().ifBlank { return@mapNotNull null }
        val date = parseIsoInstant(text("releaseDate"))
        PodcastEpisode(
            id = text("trackId").ifBlank { audio },
            showId = show.id,
            title = title,
            description = plainText(text("description")),
            audioUrl = audio,
            artworkUrl = validHttp(text("artworkUrl600").ifBlank { text("artworkUrl100") }).orEmpty(),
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
        artworkUrl = validHttp(image).orEmpty(),
        feedUrl = "",
        genre = firstText(ch, "category"),
        category = category.name,
    )
    val episodes = directChildren(ch, "item").mapNotNull { item ->
        val enclosure = directChildren(item, "enclosure").firstOrNull()
        val audio = validHttp(enclosure?.getAttribute("url").orEmpty()) ?: return@mapNotNull null
        val itemTitle = firstText(item, "title").ifBlank { return@mapNotNull null }
        val itemImage = directChildren(item, "itunes:image").firstOrNull()?.getAttribute("href").orEmpty()
        PodcastEpisode(
            id = firstText(item, "guid").ifBlank { audio },
            showId = show.id,
            title = itemTitle,
            description = plainText(firstText(item, "description")),
            audioUrl = audio,
            artworkUrl = validHttp(itemImage).orEmpty().ifBlank { show.artworkUrl },
            publishedAt = parseDate(firstText(item, "pubDate")),
            durationMs = parseDuration(firstText(item, "itunes:duration")),
        )
    }.sortedByDescending { it.publishedAt }
    return RssFeed(show.copy(episodeCount = episodes.size), episodes)
}

private const val DEFAULT_RADIO_BASE = "https://de1.api.radio-browser.info"
private var radioBaseCache: String? = null
private suspend fun radioBase(): String {
    radioBaseCache?.let { return it }
    val body = getText("https://all.api.radio-browser.info/json/servers", 256 * 1024)
    val list = body?.let { runCatching { discoveryJson.parseToJsonElement(it).jsonArray }.getOrNull() }.orEmpty()
    val name = list.mapNotNull {
        runCatching { it.jsonObject["name"]?.jsonPrimitive?.content }.getOrNull()
    }.firstOrNull()
    val base = name?.let { "https://$it" } ?: DEFAULT_RADIO_BASE
    radioBaseCache = base
    return base
}

internal object DiscoverApi {
    private suspend fun queryRadioBrowser(base: String, cacheKey: String, params: Map<String, String>): List<RadioStation> {
        fun buildUrl(actualBase: String) = "$actualBase/json/stations/search?" +
            params.entries.joinToString("&") { "${it.key}=${enc(it.value)}" }
        val body = DiscoveryCache.cached(cacheKey, 6 * 60 * 60 * 1000L) {
            getText(buildUrl(base), 4 * 1024 * 1024)
        }
        var result = parseRadioStations(body.orEmpty())
        if (body == null && base != DEFAULT_RADIO_BASE) {
            val fallback = DiscoveryCache.cached("fb:$cacheKey", 6 * 60 * 60 * 1000L) {
                getText(buildUrl(DEFAULT_RADIO_BASE), 4 * 1024 * 1024)
            }
            result = parseRadioStations(fallback.orEmpty())
        }
        return result
    }

    suspend fun stations(category: RadioCategory, query: String = "", offset: Int = 0, limit: Int = 24): List<RadioStation> {
        val base = radioBase()
        val spec = categorySpecs.getValue(category)
        val merged = mutableListOf<RadioStation>()
        val seenUrls = HashSet<String>()
        fun append(items: List<RadioStation>) {
            for (item in items) {
                if (seenUrls.add(item.url.lowercase())) merged += item
            }
        }

        if (query.isNotBlank()) {
            // Search globally (online-verified, ordered by clickcount) + Chinese stations first.
            append(queryRadioBrowser(base, "radio:q:cn:${query.lowercase()}:$offset:$limit", linkedMapOf(
                "name" to query, "countrycode" to "CN", "hidebroken" to "true", "lastcheckok" to "1",
                "order" to "clickcount", "reverse" to "true", "limit" to limit.toString(), "offset" to offset.toString(),
            )))
            if (merged.size < limit) {
                append(queryRadioBrowser(base, "radio:q:global:${query.lowercase()}:$offset:$limit", linkedMapOf(
                    "name" to query, "hidebroken" to "true", "lastcheckok" to "1",
                    "order" to "votes", "reverse" to "true", "limit" to limit.toString(), "offset" to offset.toString(),
                )))
            }
            return merged.take(limit)
        }

        // 1. Chinese stations matching category tag or name.
        spec.radioTags.firstOrNull()?.let { primaryTag ->
            append(queryRadioBrowser(base, "radio:cn:${category.name}:$primaryTag:$offset", linkedMapOf(
                "countrycode" to "CN", "tag" to primaryTag, "hidebroken" to "true", "lastcheckok" to "1",
                "order" to "clickcount", "reverse" to "true", "limit" to "12", "offset" to offset.toString(),
            )))
        }
        if (merged.size < 4) {
            spec.radioNames.firstOrNull()?.let { cnName ->
                append(queryRadioBrowser(base, "radio:cnname:${category.name}:$cnName:$offset", linkedMapOf(
                    "countrycode" to "CN", "name" to cnName, "hidebroken" to "true", "lastcheckok" to "1",
                    "order" to "clickcount", "reverse" to "true", "limit" to "10", "offset" to offset.toString(),
                )))
            }
        }

        // 2. Global high-vote online HTTPS stations across category tags so every category is rich and playable.
        for (tag in spec.radioTags.take(2)) {
            if (merged.size >= 15) break
            append(queryRadioBrowser(base, "radio:global:${category.name}:$tag:$offset", linkedMapOf(
                "tag" to tag, "hidebroken" to "true", "lastcheckok" to "1",
                "order" to "votes", "reverse" to "true", "limit" to "18", "offset" to offset.toString(),
            )))
        }

        // 3. Curated SomaFM high-uptime HTTPS streams as reliable supplement/fallback.
        append(curatedPublicStations[category].orEmpty())
        return merged.distinctBy { it.id }.take(limit)
    }

    suspend fun podcasts(category: RadioCategory, query: String = "", limit: Int = 30): List<PodcastShow> {
        suspend fun fetchTerm(term: String, max: Int): List<PodcastShow> {
            val url = "https://itunes.apple.com/search?" + listOf(
                "term" to term, "country" to "cn", "media" to "podcast", "entity" to "podcast",
                "limit" to max.toString(),
            ).joinToString("&") { "${it.first}=${enc(it.second)}" }
            val body = DiscoveryCache.cached("apple:${category.name}:${term.lowercase()}:$max", 12 * 60 * 60 * 1000L) {
                appleText(url)
            }
            return parseAppleShows(body.orEmpty(), category)
        }
        if (query.isNotBlank()) return fetchTerm(query, limit)
        val terms = categorySpecs.getValue(category).appleTerms
        val primary = fetchTerm(terms.first(), limit)
        if (primary.size >= 12 || terms.size < 2) return primary
        val secondary = fetchTerm(terms[1], limit)
        return (primary + secondary).distinctBy { it.id }.take(limit)
    }

    suspend fun episodes(show: PodcastShow, limit: Int = 50): List<PodcastEpisode> {
        val numeric = show.id.filter(Char::isDigit)
        if (numeric.isNotBlank()) {
            val url = "https://itunes.apple.com/lookup?" + listOf(
                "id" to numeric, "country" to "cn", "entity" to "podcastEpisode", "limit" to limit.toString(),
            ).joinToString("&") { "${it.first}=${enc(it.second)}" }
            val body = DiscoveryCache.cached("apple:eps:${show.id}:$limit", 2 * 60 * 60 * 1000L) {
                appleText(url)
            }
            val found = parseAppleEpisodes(body.orEmpty(), show)
            if (found.isNotEmpty()) return found
        }
        return rssEpisodes(show, limit)
    }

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
        val body = DiscoveryCache.cached("rss:${show.feedUrl}", 2 * 60 * 60 * 1000L) {
            getText(show.feedUrl, 12 * 1024 * 1024, mapOf("Accept" to "application/rss+xml, application/xml;q=0.9, */*;q=0.8"))
        } ?: return null
        val category = runCatching { RadioCategory.valueOf(show.category) }.getOrDefault(RadioCategory.STORY)
        val parsed = withContext(Dispatchers.IO) { parseRssFeed(body, category) } ?: return null
        return parsed.copy(show = parsed.show.copy(id = show.id, feedUrl = show.feedUrl))
    }

    private suspend fun rssEpisodes(show: PodcastShow, limit: Int): List<PodcastEpisode> =
        rssFeed(show)?.episodes?.take(limit).orEmpty()
}

private val appleMutex = Mutex()
private var lastApple = 0L

private suspend fun appleText(url: String): String? = appleMutex.withLock {
    val wait = 3000L - (System.currentTimeMillis() - lastApple)
    if (wait > 0) delay(wait)
    lastApple = System.currentTimeMillis()
    getText(url, 4 * 1024 * 1024)
}
