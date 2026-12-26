package aurora

import aurora.features.plugins.PluginManager
import aurora.features.plugins.PluginProtocol
import aurora.features.plugins.PluginSandbox
import aurora.features.plugins.PluginSecurity
import aurora.features.plugins.PluginSubscriptionManager
import com.sun.net.httpserver.HttpServer
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import java.io.File
import java.net.InetSocketAddress
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.plugins.*

class PluginSystemTest {

    private fun startMockServer(routesBuilder: (String) -> Map<String, Pair<Int, String>>): Pair<HttpServer, String> {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val baseUrl = "http://127.0.0.1:${server.address.port}"
        val routes = routesBuilder(baseUrl)
        server.createContext("/") { ex ->
            val path = ex.requestURI.path
            val (code, body) = routes[path] ?: (404 to "not found")
            val bytes = body.toByteArray(StandardCharsets.UTF_8)
            ex.responseHeaders.set("Content-Type", "application/json; charset=utf-8")
            ex.sendResponseHeaders(code, bytes.size.toLong())
            ex.responseBody.use { it.write(bytes) }
        }
        server.start()
        return server to baseUrl
    }

    @Test
    fun musicFreePluginLifecycleSearchMediaAndLyric() = runBlocking {
        val tempDir = Files.createTempDirectory("aurora-mf-test").toFile()
        val (server, baseUrl) = startMockServer { base ->
            mapOf(
                "/api/search" to (200 to """{"tracks":[{"id":"mf-1","title":"星海","artist":"极光","album":"测试集","duration":215,"artwork":"$base/cover.jpg"}]}"""),
                "/api/url" to (200 to """{"url":"$base/audio/mf-1.flac"}"""),
                "/api/lyric" to (200 to """{"lrc":"[00:01.00]极光之夜\n[00:05.50]星海流淌"}"""),
            )
        }
        PluginSecurity.allowLoopbackForTests = true
        val manager = PluginManager(tempDir)
        try {
            val mockMusicFreeScript = """
                const axios = require("axios");
                const CryptoJS = require("crypto-js");
                const cheerio = require("cheerio");

                module.exports = {
                  platform: "MockFreeSource",
                  version: "1.2.0",
                  author: "AuroraTest",
                  supportedSearchType: ["music", "album"],
                  async search(query, page, type) {
                    const $ = cheerio.load('<div class="q">' + query + '</div>');
                    const parsedQuery = $(".q").text();
                    const sig = CryptoJS.MD5(parsedQuery).toString();
                    const { data } = await axios.get("$baseUrl/api/search", { params: { q: parsedQuery, page, type, sig } });
                    return {
                      isEnd: true,
                      data: data.tracks.map(({ id, title, artist, album, duration, artwork }) => ({
                        id, title, artist, album, duration, artwork
                      }))
                    };
                  },
                  async getMediaSource(musicItem, quality) {
                    const { data } = await axios.get("$baseUrl/api/url", { params: { id: musicItem.id, quality } });
                    return {
                      url: data.url,
                      headers: { Referer: "$baseUrl/", "User-Agent": "MockUA/1.0" }
                    };
                  },
                  async getLyric(musicItem) {
                    const { data } = await axios.get("$baseUrl/api/lyric", { params: { id: musicItem.id } });
                    return { rawLrc: data.lrc };
                  }
                };
            """.trimIndent()

            val meta = manager.installScript(mockMusicFreeScript)
            assertEquals(PluginProtocol.MUSICFREE, meta.protocol)
            assertEquals("MockFreeSource", meta.name)
            assertEquals("1.2.0", meta.version)
            assertTrue(meta.supportsSearch)

            val searchRes = manager.searchSingle(meta.id, "星海", 1, "music")
            assertNull(searchRes.error)
            assertEquals(1, searchRes.items.size)
            val track = searchRes.items.first()
            assertEquals("星海", track.title)
            assertEquals(215_000L, track.durationMs)

            val resolved = manager.resolvePlayableUrl(track, "high")
            assertNotNull(resolved)
            val (playableUrl, source) = resolved
            assertEquals("$baseUrl/audio/mf-1.flac", source.url)
            assertTrue(playableUrl.startsWith("http://127.0.0.1:"), "Custom headers should route via loopback stream proxy")

            val lyric = manager.getLyric(track)
            assertNotNull(lyric)
            assertTrue(lyric.rawLrc.contains("极光之夜"))
            val cues = parseLrc(lyric.rawLrc)
            assertEquals(2, cues.size)
            assertEquals("极光之夜", cues[0].text)
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun lxMusicBridgeDetectionAndFallbackResolution() = runBlocking {
        val tempDir = Files.createTempDirectory("aurora-lx-test").toFile()
        val (server, baseUrl) = startMockServer { base ->
            mapOf(
                "/lx/resolve" to (200 to """{"playUrl":"$base/stream/lx-track.mp3"}"""),
            )
        }
        PluginSecurity.allowLoopbackForTests = true
        val manager = PluginManager(tempDir)
        try {
            val mockLxScript = """
                /**
                 * @name MockLXResolver
                 * @description Local mock LX Music resolver
                 * @version 2.1.0
                 * @author AuroraTest
                 */
                const { EVENT_NAMES, on, send, request, utils } = globalThis.lx;
                on(EVENT_NAMES.request, ({ source, action, info }) => {
                  const hash = utils.crypto.md5(info.musicInfo.name || "x");
                  return new Promise((resolve, reject) => {
                    request("$baseUrl/lx/resolve?h=" + hash, { method: "GET" }, (err, resp, body) => {
                      if (err) return reject(err);
                      resolve(body.playUrl);
                    });
                  });
                });
                send(EVENT_NAMES.inited, {
                  sources: {
                    tx: { name: "MockTX", type: "music", actions: ["musicUrl"], qualitys: ["128k", "320k", "flac"] }
                  }
                });
            """.trimIndent()

            val mockMfNoUrl = """
                module.exports = {
                  platform: "CatalogOnlyMF",
                  version: "1.0.0",
                  async search(query) {
                    return { isEnd: true, data: [{ id: "song-99", title: "Night Sky", artist: "Aurora" }] };
                  },
                  async getMediaSource() { return null; }
                };
            """.trimIndent()

            val lxMeta = manager.installScript(mockLxScript)
            assertEquals(PluginProtocol.LX_MUSIC, lxMeta.protocol)
            assertEquals("MockLXResolver", lxMeta.name)
            assertFalse(lxMeta.supportsSearch)
            assertTrue("tx" in lxMeta.supportedSources)

            val mfMeta = manager.installScript(mockMfNoUrl)
            val search = manager.searchSingle(mfMeta.id, "Night", 1, "music")
            assertEquals(1, search.items.size)

            // MusicFree returns null -> automatically falls back to enabled LX Music resolver
            val media = manager.resolveMediaSource(search.items.first(), "high", allowLxFallback = true)
            assertNotNull(media)
            assertEquals("$baseUrl/stream/lx-track.mp3", media.url)
            assertEquals(lxMeta.id, media.resolvedByPluginId)
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun subscriptionManifestParsingAndIncrementalUpdate() = runBlocking {
        val tempDir = Files.createTempDirectory("aurora-sub-test").toFile()
        var version = "1.0.0"
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val baseUrl = "http://127.0.0.1:${server.address.port}"
        server.createContext("/") { ex ->
            val body = when (ex.requestURI.path) {
                "/sub.json" -> """
                    {
                      "name": "MockSub",
                      "plugins": [
                        { "name": "SubPluginA", "url": "$baseUrl/a.js", "version": "$version" },
                        { "name": "SubPluginA-Dup", "url": "$baseUrl/a.js", "version": "$version" }
                      ]
                    }
                """.trimIndent()
                "/a.js" -> """
                    module.exports = {
                      platform: "SubPluginA",
                      version: "$version",
                      async search() { return { isEnd: true, data: [] }; }
                    };
                """.trimIndent()
                else -> "{}"
            }
            val bytes = body.toByteArray(StandardCharsets.UTF_8)
            ex.sendResponseHeaders(200, bytes.size.toLong())
            ex.responseBody.use { it.write(bytes) }
        }
        server.start()
        PluginSecurity.allowLoopbackForTests = true
        val manager = PluginManager(tempDir)
        try {
            val first = manager.importFromUrl("$baseUrl/sub.json")
            assertTrue(first.isSubscription)
            assertEquals(1, first.added.size) // duplicate URL deduplicated
            assertEquals(0, first.failed.size)

            // Same version -> skipped
            val second = manager.refreshAllSubscriptions()
            assertEquals(0, second.added.size)
            assertEquals(0, second.updated.size)
            assertEquals(1, second.skipped)

            // Bump version -> updated
            version = "1.1.0"
            val third = manager.refreshAllSubscriptions()
            assertEquals(1, third.updated.size)
            assertEquals("1.1.0", manager.listPlugins().first().version)
            assertTrue(PluginSubscriptionManager.compareVersions("1.10.0", "1.2.0") > 0)
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun isolationSecurityCleanupAndRedaction() = runBlocking {
        val tempDir = Files.createTempDirectory("aurora-sec-test").toFile()
        val manager = PluginManager(tempDir)
        try {
            // 1. Security: block file:// and loopback in production mode
            PluginSecurity.allowLoopbackForTests = false
            assertFailsWith<SecurityException> { PluginSecurity.validateUrl("file:///C:/Windows/win.ini") }
            assertFailsWith<SecurityException> { PluginSecurity.validateUrl("http://127.0.0.1:4533/rest/ping") }
            assertFailsWith<SecurityException> { PluginSecurity.validateUrl("http://localhost:8080/admin") }

            // 2. Sandbox blocks fs/child_process and isolates failing plugin from healthy sibling
            val badPlugin = """
                module.exports = {
                  platform: "BrokenPlugin",
                  version: "1.0.0",
                  async search() {
                    const fs = require("fs");
                    return { isEnd: true, data: [fs.readFileSync("/etc/passwd")] };
                  }
                };
            """.trimIndent()
            val goodPlugin = """
                module.exports = {
                  platform: "HealthyPlugin",
                  version: "1.0.0",
                  async search(q) {
                    return { isEnd: true, data: [{ id: "ok-1", title: "Found " + q, artist: "Tester" }] };
                  }
                };
            """.trimIndent()

            val badMeta = manager.installScript(badPlugin)
            val goodMeta = manager.installScript(goodPlugin)

            val allResults = manager.searchAllEnabled("Aurora", 1, "music")
            assertEquals(2, allResults.size)
            val badRes = allResults.first { it.pluginId == badMeta.id }
            val goodRes = allResults.first { it.pluginId == goodMeta.id }
            assertNotNull(badRes.error)
            assertTrue(badRes.error!!.contains("blocked", ignoreCase = true))
            assertNull(goodRes.error)
            assertEquals(1, goodRes.items.size)
            val cachedKey = goodRes.items.first().trackKey
            assertNotNull(manager.findCachedTrack(cachedKey))

            // 3. Disable & delete cleanup
            manager.setPluginEnabled(goodMeta.id, false)
            assertNull(manager.findCachedTrack(cachedKey))
            assertTrue(manager.removePlugin(goodMeta.id))
            assertNull(manager.getPlugin(goodMeta.id))
            assertFalse(File(tempDir, "scripts/${goodMeta.id}.js").exists())

            // 4. Redaction of sensitive headers, tokens, cookies, and query params
            val leaked = "Authorization: Bearer secret_jwt_12345\nCookie: sid=abc999\nhttps://api.example.com/play?token=myToken99&api_key=xyz&password=pw1"
            val redacted = PluginSecurity.redact(leaked)
            assertFalse(redacted.contains("secret_jwt_12345"))
            assertFalse(redacted.contains("abc999"))
            assertFalse(redacted.contains("myToken99"))
            assertFalse(redacted.contains("pw1"))
        } finally {
            manager.close()
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun all19LocalesHaveAlignedKeysAndNoEmptyValues() {
        val i18nDir = listOf(File("src/main/resources/i18n"), File("desktop/src/main/resources/i18n"))
            .firstOrNull { it.isDirectory }
            ?: error("i18n directory not found")
        val files = i18nDir.listFiles { f -> f.extension == "json" }.orEmpty().sortedBy { it.name }
        assertEquals(19, files.size, "Expected exactly 19 locale JSON files")

        val maps = files.associate { file ->
            val obj = Json.parseToJsonElement(file.readText(StandardCharsets.UTF_8)).jsonObject
            val entries = obj.mapValues { (_, v) -> v.jsonPrimitive.content }
            file.name to entries
        }
        val refKeys = maps.getValue("en.json").keys
        val requiredNewKeys = listOf(
            "Online library",
            "Plugin management",
            "Go to plugin management",
            "Audio source resolver plugin",
            "Import local .js file",
            "Import from URL",
            "Refresh all subscriptions",
            "Plugin search degraded hint",
        )
        for (req in requiredNewKeys) {
            assertTrue(req in refKeys, "Missing required new key in en.json: $req")
        }
        for ((name, entries) in maps) {
            assertEquals(refKeys.size, entries.size, "Key count mismatch in $name")
            assertEquals(refKeys, entries.keys, "Key set mismatch in $name")
            val empty = entries.filterValues { it.isBlank() }.keys
            assertTrue(empty.isEmpty(), "Empty values in $name: $empty")
        }
    }

    @Test
    fun sandboxTimersCallbackClearAndInterval() = runBlocking {
        val raw = PluginSandbox.evaluateJson(
            """
            (async () => {
              const events = [];
              let cancelledFired = false;
              const cancelledId = setTimeout(() => { cancelledFired = true; }, 40);
              clearTimeout(cancelledId);

              const argResult = await new Promise((resolve) => {
                setTimeout((a, b) => resolve(a + "-" + b), 25, "hello", 42);
              });
              events.push(argResult);

              const negResult = await new Promise((resolve) => {
                setTimeout((v) => resolve(v), -100, "negOk");
              });
              events.push(negResult);

              const nanResult = await new Promise((resolve) => {
                setTimeout((v) => resolve(v), NaN, "nanOk");
              });
              events.push(nanResult);

              let ticks = 0;
              await new Promise((resolve) => {
                const iv = setInterval((step) => {
                  ticks += step;
                  if (ticks >= 3) {
                    clearInterval(iv);
                    setTimeout(() => resolve(), 60);
                  }
                }, 15, 1);
              });

              return { events, cancelledFired, ticks };
            })()
            """.trimIndent(),
            timeoutMs = 5_000L,
        )
        val obj = Json.parseToJsonElement(raw).jsonObject
        assertEquals("false", obj["cancelledFired"]?.jsonPrimitive?.content)
        assertEquals("3", obj["ticks"]?.jsonPrimitive?.content)
        val eventsJson = obj["events"].toString()
        assertTrue(eventsJson.contains("hello-42"), "Expected forwarded timer args in $eventsJson")
        assertTrue(eventsJson.contains("negOk"), "Expected negative delay sanitization in $eventsJson")
        assertTrue(eventsJson.contains("nanOk"), "Expected NaN delay sanitization in $eventsJson")
        assertEquals(0, PluginSandbox.activeTimerCountForTests(), "All timers must be cleaned up after completion")
    }

    @Test
    fun sandboxStandardGlobalPolyfills() = runBlocking {
        val raw = PluginSandbox.evaluateJson(
            """
            (async () => {
              const aliasOk = (global === globalThis) && (self === globalThis);

              let microtaskRan = false;
              await new Promise((resolve) => {
                queueMicrotask(() => {
                  microtaskRan = true;
                  resolve();
                });
              });

              const b64 = btoa("Aurora-Music");
              const decodedB64 = atob(b64);

              const bufUtf8 = Buffer.from("极光音乐", "utf8");
              const bufHex = bufUtf8.toString("hex");
              const bufRoundTrip = Buffer.from(bufHex, "hex").toString("utf8");
              const bufFromB64 = Buffer.from(bufUtf8.toString("base64"), "base64").toString("utf8");
              const bufLen = bufUtf8.length;

              const emojiInput = "极光\uD83C\uDFB5";
              const encodedEmoji = new TextEncoder().encode(emojiInput);
              const decodedEmojiOk = new TextDecoder("utf-8").decode(encodedEmoji) === emojiInput;
              const encodedEmojiLen = encodedEmoji.length;
              const decoded = new TextDecoder("utf-8").decode(new TextEncoder().encode("极光音乐"));

              const u = new URL("/api/search?q=old&page=1", "https://music.example.com:8443");
              u.searchParams.set("q", "极光");
              u.searchParams.append("tag", "hi-res");
              u.searchParams.delete("page");
              const urlHref = u.href;
              const urlHost = u.hostname;
              const urlPort = u.port;
              const urlQ = u.searchParams.get("q");

              console.log("poly test", { ok: true });
              console.warn("warn test");
              console.error("err test");

              return {
                aliasOk,
                microtaskRan,
                b64,
                decodedB64,
                bufRoundTrip,
                bufFromB64,
                bufLen,
                decoded,
                decodedEmojiOk,
                encodedEmojiLen,
                urlHref,
                urlHost,
                urlPort,
                urlQ,
              };
            })()
            """.trimIndent(),
            timeoutMs = 5_000L,
        )
        val obj = Json.parseToJsonElement(raw).jsonObject
        assertEquals("true", obj["aliasOk"]?.jsonPrimitive?.content)
        assertEquals("true", obj["microtaskRan"]?.jsonPrimitive?.content)
        assertEquals("QXVyb3JhLU11c2lj", obj["b64"]?.jsonPrimitive?.content)
        assertEquals("Aurora-Music", obj["decodedB64"]?.jsonPrimitive?.content)
        assertEquals("极光音乐", obj["bufRoundTrip"]?.jsonPrimitive?.content)
        assertEquals("极光音乐", obj["bufFromB64"]?.jsonPrimitive?.content)
        assertEquals("12", obj["bufLen"]?.jsonPrimitive?.content)
        assertEquals("极光音乐", obj["decoded"]?.jsonPrimitive?.content)
        assertEquals("true", obj["decodedEmojiOk"]?.jsonPrimitive?.content)
        assertEquals("10", obj["encodedEmojiLen"]?.jsonPrimitive?.content)
        assertEquals("music.example.com", obj["urlHost"]?.jsonPrimitive?.content)
        assertEquals("8443", obj["urlPort"]?.jsonPrimitive?.content)
        assertEquals("极光", obj["urlQ"]?.jsonPrimitive?.content)
        assertTrue(obj["urlHref"]?.jsonPrimitive?.content.orEmpty().contains("tag=hi-res"))
    }

    @Test
    fun sandboxPluginUninstallCancelsActiveTimers() = runBlocking {
        val tempDir = Files.createTempDirectory("aurora-timer-cleanup-test").toFile()
        val pingCount = AtomicInteger(0)
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val baseUrl = "http://127.0.0.1:${server.address.port}"
        server.createContext("/ping") { ex ->
            pingCount.incrementAndGet()
            val bytes = """{"ok":true}""".toByteArray(StandardCharsets.UTF_8)
            ex.responseHeaders.set("Content-Type", "application/json; charset=utf-8")
            ex.sendResponseHeaders(200, bytes.size.toLong())
            ex.responseBody.use { it.write(bytes) }
        }
        server.start()
        PluginSecurity.allowLoopbackForTests = true
        val manager = PluginManager(tempDir)
        try {
            val timerPluginScript = """
                const axios = require("axios");
                // Reproduces top-level setTimeout during plugin import/inspect
                const bootTimer = setTimeout(() => {}, 5000);
                clearTimeout(bootTimer);

                module.exports = {
                  platform: "TimerCleanupPlugin",
                  version: "1.0.0",
                  async search(query) {
                    return await new Promise((resolve) => {
                      setInterval(() => {
                        axios.get("$baseUrl/ping").catch(() => {});
                      }, 40);
                      // Never resolves on its own unless cancelled or timed out
                      setTimeout(() => resolve({ isEnd: true, data: [] }), 10000);
                    });
                  }
                };
            """.trimIndent()

            val meta = manager.installScript(timerPluginScript)
            assertEquals("TimerCleanupPlugin", meta.name)

            val searchJob = async(Dispatchers.IO) {
                manager.searchSingle(meta.id, "test", 1, "music", timeoutMs = 8_000L)
            }
            // Allow interval to start and fire at least once
            delay(180)
            assertTrue(manager.removePlugin(meta.id))
            searchJob.await()

            val countRightAfterRemove = pingCount.get()
            delay(200)
            val countLater = pingCount.get()
            assertEquals(0, PluginSandbox.activeTimerCountForTests(), "Removed plugin must leave zero active timers")
            assertTrue(
                countLater <= countRightAfterRemove + 1,
                "Timers must not keep firing after plugin uninstall (before=$countRightAfterRemove, after=$countLater)",
            )
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun chartTrackFallsBackToLxWithPlatformAndSongmidMapping(): Unit = runBlocking {
        val tempDir = Files.createTempDirectory("aurora-chart-lx-test").toFile()
        val (server, baseUrl) = startMockServer { base ->
            mapOf(
                "/lx/qq" to (200 to """{"url":"$base/stream/qilixiang.flac"}"""),
            )
        }
        PluginSecurity.allowLoopbackForTests = true
        val manager = PluginManager(tempDir)
        try {
            val qqChartPlugin = """
                module.exports = {
                  platform: "QQ音乐",
                  version: "1.0.0",
                  supportedSearchType: ["music"],
                  async getTopLists() {
                    return [{ title: "热门", data: [{ id: "top-hot", title: "热歌榜" }] }];
                  },
                  async getTopListDetail(topItem, page) {
                    return {
                      musicList: [
                        {
                          id: "10086",
                          songmid: "001MockMidXYZ",
                          title: "七里香",
                          artist: "周杰伦",
                          album: "七里香",
                          duration: 299
                        }
                      ]
                    };
                  },
                  async getMediaSource() {
                    return null;
                  }
                };
            """.trimIndent()

            val lxResolver = """
                /**
                 * @name MockMultiPlatformLX
                 * @version 1.0.0
                 */
                const { EVENT_NAMES, on, send, request } = globalThis.lx;
                on(EVENT_NAMES.request, ({ source, action, info }) => {
                  if (source !== "tx") {
                    return Promise.reject(new Error("Wrong platform code: " + source));
                  }
                  if (!info || !info.musicInfo || info.musicInfo.songmid !== "001MockMidXYZ") {
                    return Promise.reject(new Error("Missing real songmid"));
                  }
                  return new Promise((resolve, reject) => {
                    request("$baseUrl/lx/qq", { method: "GET" }, (err, resp, body) => {
                      if (err) return reject(err);
                      resolve(body.url);
                    });
                  });
                });
                send(EVENT_NAMES.inited, {
                  sources: {
                    kw: { name: "酷我", type: "music", actions: ["musicUrl"], qualitys: ["128k", "320k", "flac"] },
                    tx: { name: "QQ", type: "music", actions: ["musicUrl"], qualitys: ["128k", "320k", "flac"] },
                    wy: { name: "网易", type: "music", actions: ["musicUrl"], qualitys: ["128k", "320k", "flac"] }
                  }
                });
            """.trimIndent()

            val mfMeta = manager.installScript(qqChartPlugin)
            val lxMeta = manager.installScript(lxResolver)
            assertTrue(mfMeta.supportsSearch)
            assertFalse(lxMeta.supportsSearch)

            val topLists = manager.getTopListsForPlugin(mfMeta.id)
            assertEquals(1, topLists.size)
            val chartTracks = manager.getTopListDetailForPlugin(mfMeta.id, topLists.first(), page = 1)
            assertEquals(1, chartTracks.size)

            val outcome = manager.resolveMediaSourceDetailed(chartTracks.first(), quality = "super")
            assertNotNull(outcome.source, "Chart track should fall back to LX resolver when primary returns null")
            assertEquals("$baseUrl/stream/qilixiang.flac", outcome.source!!.url)
            assertEquals(lxMeta.id, outcome.source!!.resolvedByPluginId)
            assertNotNull(outcome.playableUrl)
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun backupExportClearDedupAndRestorePreservesStateAndPriority() = runBlocking {
        val tempDir1 = Files.createTempDirectory("aurora-backup-src").toFile()
        val tempDir2 = Files.createTempDirectory("aurora-backup-dst").toFile()
        val backupFile = File(tempDir1, "aurora-plugins-backup.json")
        val manifestFile = File(tempDir1, "standard-sub.json")

        val remoteScript = """
            module.exports = {
              platform: "RemoteMockSource",
              version: "1.1.0",
              author: "RemoteDev",
              supportedSearchType: ["music"],
              async search() { return { isEnd: true, data: [] }; },
              async getMediaSource() { return null; }
            };
        """.trimIndent()
        val localMfScript = """
            module.exports = {
              platform: "LocalMockSource",
              version: "2.0.0",
              author: "LocalDev",
              supportedSearchType: ["music"],
              async search() { return { isEnd: true, data: [] }; },
              async getMediaSource() { return null; }
            };
        """.trimIndent()
        val localLxScript = """
            /**
             * @name LocalLxResolver
             * @version 1.5.0
             * @author LxDev
             */
            const { EVENT_NAMES, on, send } = globalThis.lx;
            on(EVENT_NAMES.request, async () => null);
            send(EVENT_NAMES.inited, {
              sources: { tx: { name: "QQ", type: "music", actions: ["musicUrl"], qualitys: ["128k", "320k"] } }
            });
        """.trimIndent()

        val (server, baseUrl) = startMockServer { _ ->
            mapOf("/plugins/remote.js" to (200 to remoteScript))
        }
        PluginSecurity.allowLoopbackForTests = true
        val srcManager = PluginManager(tempDir1)
        val dstManager = PluginManager(tempDir2)
        try {
            val localMf = srcManager.installScript(localMfScript)
            val remoteOutcome = srcManager.importFromUrl("$baseUrl/plugins/remote.js")
            assertEquals(1, remoteOutcome.added.size)
            val remoteMf = remoteOutcome.added.first()
            val localLx = srcManager.installScript(localLxScript)

            // Reorder: LocalLx (0), LocalMf (1), RemoteMf (2) and disable LocalMf
            srcManager.movePlugin(localLx.id, -2)
            srcManager.setPluginEnabled(localMf.id, false)
            srcManager.setAutoResolveWithLx(false)

            val beforeOrder = srcManager.listPlugins().map { it.name to it.enabled }
            assertEquals(
                listOf("LocalLxResolver" to true, "LocalMockSource" to false, "RemoteMockSource" to true),
                beforeOrder,
            )

            // 1. Export backup to file and verify security baseline
            val exportedCount = srcManager.exportBackupToFile(backupFile)
            assertEquals(3, exportedCount)
            val backupText = backupFile.readText(StandardCharsets.UTF_8)
            assertTrue(backupText.contains("aurora-plugin-backup"))
            assertFalse(backupText.contains(tempDir1.absolutePath), "Backup must never leak local disk paths")
            assertFalse(backupText.contains("fileName"), "Backup must not include internal script filenames")
            assertFalse(backupText.contains("password", ignoreCase = true))
            assertFalse(backupText.contains("together-server", ignoreCase = true))

            // 2. Dedup: re-importing same backup on srcManager skips all 3 without duplicating
            val dedupOutcome = srcManager.importLocalFileOutcome(backupFile)
            assertTrue(dedupOutcome.isBackup)
            assertEquals(0, dedupOutcome.added.size)
            assertEquals(0, dedupOutcome.updated.size)
            assertEquals(3, dedupOutcome.skipped)
            assertEquals(3, srcManager.listPlugins().size)

            // 3. Clear & Restore into fresh manager: all 3 added with exact priority & enabled state
            val restoreOutcome = dstManager.importLocalFileOutcome(backupFile)
            assertTrue(restoreOutcome.isBackup)
            assertEquals(3, restoreOutcome.added.size)
            assertEquals(0, restoreOutcome.updated.size)
            assertEquals(0, restoreOutcome.skipped)
            assertTrue(restoreOutcome.failed.isEmpty())
            assertFalse(dstManager.autoResolveWithLx())
            val afterOrder = dstManager.listPlugins().map { it.name to it.enabled }
            assertEquals(beforeOrder, afterOrder)

            // 4. Standard subscription manifest auto-detection via local .json import
            manifestFile.writeText(
                """{"name":"LocalSub","plugins":[{"name":"RemoteMockSource","url":"$baseUrl/plugins/remote.js","version":"1.1.0"}]}""",
                StandardCharsets.UTF_8,
            )
            val manifestOutcome = dstManager.importLocalFileOutcome(manifestFile)
            assertTrue(manifestOutcome.isSubscription)
            assertFalse(manifestOutcome.isBackup)
            assertEquals(1, manifestOutcome.skipped)
        } finally {
            srcManager.close()
            dstManager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir1.deleteRecursively()
            tempDir2.deleteRecursively()
        }
    }

    @Test
    fun qualityNegotiationAndConsoleGroupSupportResolveTracks() = runBlocking {
        val tempDir = Files.createTempDirectory("aurora-quality-test").toFile()
        val (server, baseUrl) = startMockServer { base ->
            mapOf(
                "/api/play" to (200 to """{"url":"$base/audio/track-320k.mp3"}"""),
                "/lx/fallback" to (200 to """{"url":"$base/audio/lx-128k.mp3"}"""),
            )
        }
        PluginSecurity.allowLoopbackForTests = true
        val manager = PluginManager(tempDir)
        try {
            // Simulates ikun0014 MusicFree plugins whose track.qualities uses "128k"/"320k"/"flac"
            val numericQualityPlugin = """
                const axios = require("axios");
                module.exports = {
                  platform: "酷狗音乐",
                  version: "0.2.0",
                  supportedSearchType: ["music"],
                  async search() {
                    return {
                      isEnd: true,
                      data: [{
                        id: "kg-1",
                        title: "测试曲目",
                        artist: "测试歌手",
                        qualities: { "128k": { hash: "H128" }, "320k": { hash: "H320" } }
                      }]
                    };
                  },
                  async getMediaSource(musicItem, quality) {
                    if (!musicItem.qualities || !musicItem.qualities[quality]) {
                      throw new Error("该歌曲不支持 " + quality + " 音质");
                    }
                    const { data } = await axios.get("$baseUrl/api/play", { params: { q: quality } });
                    return { url: data.url };
                  }
                };
            """.trimIndent()

            val meta = manager.installScript(numericQualityPlugin)
            val track = manager.searchSingle(meta.id, "测试").items.first()
            val resolved = manager.resolvePlayableUrl(track, quality = "standard")
            assertNotNull(resolved, "MusicFree adapter should negotiate 320k when track only advertises 128k/320k")
            assertEquals("$baseUrl/audio/track-320k.mp3", resolved.second.url)
            assertEquals("320k", resolved.second.quality)

            // Simulates gdstudio LX script calling console.group / console.groupEnd + 320k->128k fallback
            val emptyPrimary = """
                module.exports = {
                  platform: "网易云音乐",
                  version: "0.0.2",
                  supportedSearchType: ["music"],
                  async search() {
                    return { isEnd: true, data: [{ id: "wy-1", title: "云曲", artist: "歌手" }] };
                  },
                  async getMediaSource() { throw new Error("该歌曲暂无音源"); }
                };
            """.trimIndent()
            val gdstudioLikeLx = """
                /**
                 * @name gdstudioMock
                 * @version 1.0.1
                 */
                const { EVENT_NAMES, on, send, request } = globalThis.lx;
                on(EVENT_NAMES.request, ({ source, info }) => {
                  console.group("[gdstudio] musicUrl");
                  console.log("source:", source, "quality:", info.type);
                  console.groupEnd();
                  if (info.type !== "128k") {
                    return Promise.reject(new Error("320k unavailable"));
                  }
                  return new Promise((resolve, reject) => {
                    request("$baseUrl/lx/fallback", { method: "GET" }, (err, resp, body) => {
                      if (err) return reject(err);
                      resolve(body.url);
                    });
                  });
                });
                send(EVENT_NAMES.inited, {
                  sources: { wy: { name: "wy", type: "music", actions: ["musicUrl"], qualitys: ["128k", "320k"] } }
                });
            """.trimIndent()

            val wyMeta = manager.installScript(emptyPrimary)
            val lxMeta = manager.installScript(gdstudioLikeLx)
            val wyTrack = manager.searchSingle(wyMeta.id, "云曲").items.first()
            val lxOutcome = manager.resolveMediaSourceDetailed(wyTrack, quality = "standard")
            assertNotNull(lxOutcome.source, "LX script using console.group and 128k fallback should succeed: ${lxOutcome.detail}")
            assertEquals("$baseUrl/audio/lx-128k.mp3", lxOutcome.source!!.url)
            assertEquals(lxMeta.id, lxOutcome.source!!.resolvedByPluginId)
            assertEquals("128k", lxOutcome.source!!.quality)
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun crossPlatformLxFallbackAndLooseUrlValidationWork() = runBlocking {
        // Loose HTTPS URL with CJK + spaces (like Kugou lyrics search) should be safely encoded instead of throwing
        val validated = PluginSecurity.validateUrl(
            "https://example.com/search?keyword=北京没有你 (温柔戏腔)&hash=ABC123",
        )
        assertTrue(validated.toString().contains("%20"))
        assertFailsWith<SecurityException>("Cleartext HTTP plugin URLs must be rejected by default") {
            PluginSecurity.validateUrl("http://example.com/search?keyword=test")
        }

        val tempDir = Files.createTempDirectory("aurora-cross-platform-lx").toFile()
        val (server, baseUrl) = startMockServer { base ->
            mapOf("/lx/wy" to (200 to """{"url":"$base/audio/wy-resolved.mp3"}"""))
        }
        PluginSecurity.allowLoopbackForTests = true
        val manager = PluginManager(tempDir)
        try {
            val brokenQq = """
                module.exports = {
                  platform: "QQ音乐",
                  version: "0.2.0",
                  supportedSearchType: ["music"],
                  async search() {
                    return { isEnd: true, data: [{ id: "qq-1", songmid: "M001", title: "葡萄成熟时", artist: "陈奕迅" }] };
                  },
                  async getMediaSource() { throw new Error("Remote host terminated the handshake"); }
                };
            """.trimIndent()
            val wyWorkingLx = """
                /**
                 * @name CrossPlatformLxMock
                 * @version 1.0.0
                 */
                const { EVENT_NAMES, on, send, request } = globalThis.lx;
                on(EVENT_NAMES.request, ({ source, info }) => {
                  if (source === "tx") {
                    return Promise.reject(new Error("Invalid search response"));
                  }
                  if (source === "wy" && info.musicInfo.name === "葡萄成熟时") {
                    return new Promise((resolve, reject) => {
                      request("$baseUrl/lx/wy", { method: "GET" }, (err, resp, body) => {
                        if (err) return reject(err);
                        resolve(body.url);
                      });
                    });
                  }
                  return Promise.resolve(null);
                });
                send(EVENT_NAMES.inited, {
                  sources: {
                    tx: { name: "tx", type: "music", actions: ["musicUrl"], qualitys: ["128k", "320k"] },
                    wy: { name: "wy", type: "music", actions: ["musicUrl"], qualitys: ["128k", "320k"] }
                  }
                });
            """.trimIndent()

            val qqMeta = manager.installScript(brokenQq)
            val lxMeta = manager.installScript(wyWorkingLx)
            val qqTrack = manager.searchSingle(qqMeta.id, "葡萄成熟时").items.first()
            val outcome = manager.resolveMediaSourceDetailed(qqTrack, quality = "standard")
            assertNotNull(outcome.source, "Cross-platform LX fallback should resolve tx track via wy: ${outcome.detail}")
            assertEquals("$baseUrl/audio/wy-resolved.mp3", outcome.source!!.url)
            assertEquals(lxMeta.id, outcome.source!!.resolvedByPluginId)
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir.deleteRecursively()
        }
    }

    @Test
    fun concurrentSearchSubscriptionRemovalUpdateErrorAndCachedUrlRefresh(): Unit = runBlocking {
        val tempDir = Files.createTempDirectory("aurora-plugin-concurrency-test").toFile()
        var resolveCounter = 0
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val baseUrl = "http://127.0.0.1:${server.address.port}"
        server.createContext("/resolve") { ex ->
            val n = ++resolveCounter
            val body = """{"url":"$baseUrl/stream/$n.mp3"}""".toByteArray(StandardCharsets.UTF_8)
            ex.responseHeaders.add("Content-Type", "application/json; charset=utf-8")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.createContext("/sub.json") { ex ->
            val body = """{"name":"SubOne","plugins":[{"name":"SubPluginA","url":"$baseUrl/pA.js","version":"1.0.0"}]}""".toByteArray(StandardCharsets.UTF_8)
            ex.responseHeaders.add("Content-Type", "application/json; charset=utf-8")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.createContext("/pA.js") { ex ->
            val body = """
                module.exports = {
                  platform: "SubPluginA",
                  version: "1.0.0",
                  supportedSearchType: ["music"],
                  async search(q) { return { isEnd: true, data: [{ id: "a1", title: q, artist: "A" }] }; },
                  async getMediaSource(item) {
                    const axios = require("axios");
                    const r = await axios.get("$baseUrl/resolve");
                    return { url: r.data.url };
                  }
                };
            """.trimIndent().toByteArray(StandardCharsets.UTF_8)
            ex.responseHeaders.add("Content-Type", "application/javascript; charset=utf-8")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.createContext("/broken-update.js") { ex ->
            val body = "Not Found".toByteArray(StandardCharsets.UTF_8)
            ex.sendResponseHeaders(404, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.start()
        PluginSecurity.allowLoopbackForTests = true
        val manager = PluginManager(tempDir)
        try {
            // 1. Subscription import + removal keeps plugins
            val subOutcome = manager.importFromUrl("$baseUrl/sub.json")
            assertEquals(1, subOutcome.added.size)
            assertEquals(1, manager.listSubscriptions().size)
            assertTrue(manager.removeSubscription("$baseUrl/sub.json"))
            assertEquals(0, manager.listSubscriptions().size)
            assertEquals(1, manager.listPlugins().size)

            // 2. Concurrent multi-plugin search across 4 plugins
            for (i in 1..3) {
                manager.installScript(
                    """
                    module.exports = {
                      platform: "ParallelPlugin$i",
                      version: "1.0.0",
                      supportedSearchType: ["music"],
                      async search(q) {
                        await new Promise(r => setTimeout(r, 120));
                        return { isEnd: true, data: [{ id: "p$i", title: q + "-$i", artist: "Art$i" }] };
                      }
                    };
                    """.trimIndent(),
                )
            }
            val results = manager.searchAllEnabled("hello", page = 1)
            assertEquals(4, results.size)
            assertTrue(results.all { it.error.isNullOrBlank() && it.items.size == 1 })

            // 3. Cached playable URL avoids double resolution, forceRefresh re-resolves
            val pluginA = manager.listPlugins().first { it.name == "SubPluginA" }
            val trackA = manager.searchSingle(pluginA.id, "hello").items.first()
            val first = manager.resolvePlayableUrlCached(trackA, forceRefresh = false)
            assertNotNull(first)
            val second = manager.resolvePlayableUrlCached(trackA, forceRefresh = false)
            assertEquals(first.first, second?.first)
            assertEquals(1, resolveCounter, "Second call within TTL should hit resolvedUrlCache")
            val third = manager.resolvePlayableUrlCached(trackA, forceRefresh = true)
            assertNotNull(third)
            assertEquals(2, resolveCounter, "forceRefresh=true should bypass resolvedUrlCache")
            assertTrue(third.first != first.first)

            // 4. checkAndUpdatePluginDetailed reports network/HTTP error instead of upToDate
            val brokenMeta = manager.installScript(
                """
                module.exports = {
                  platform: "BrokenUpdatePlugin",
                  version: "1.0.0",
                  srcUrl: "$baseUrl/broken-update.js",
                  supportedSearchType: ["music"],
                  async search() { return { isEnd: true, data: [] }; }
                };
                """.trimIndent(),
            )
            val updateRes = manager.checkAndUpdatePluginDetailed(brokenMeta.id)
            assertFalse(updateRes.changed)
            assertTrue(updateRes.error.contains("404"), "Expected 404 error, got: '${updateRes.error}'")
        } finally {
            manager.close()
            PluginSecurity.allowLoopbackForTests = false
            server.stop(0)
            tempDir.deleteRecursively()
        }
    }
}
