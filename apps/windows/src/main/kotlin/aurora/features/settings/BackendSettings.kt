package aurora.features.settings

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import java.io.BufferedReader
import java.io.File
import java.io.FileDescriptor
import java.io.FileOutputStream
import java.io.InputStreamReader
import java.io.PrintStream
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.util.HexFormat
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Executors
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import aurora.core.app.*
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

internal fun BackendContext.handleSettingsCommand(cmd: String?, command: JsonObject): Boolean {
    when (cmd) {
        "hoverColorHex" -> text(command, "value")?.let { value ->
            val clean = value.trim()
            if (clean.isEmpty() || Regex("^#[0-9a-fA-F]{6}$").matches(clean)) {
                desk.updateSession { it.copy(hoverColorHex = clean) }
            }
        }
        "selectionColorHex" -> text(command, "value")?.let { value ->
            val clean = value.trim()
            if (clean.isEmpty() || Regex("^#[0-9a-fA-F]{6}$").matches(clean)) {
                desk.updateSession { it.copy(selectionColorHex = clean) }
            }
        }
        "appearance" -> text(command, "value")?.let { value ->
            runCatching { Appearance.valueOf(value) }.getOrNull()?.let { v -> desk.updateSession { it.copy(appearance = v) } }
        }
        "autoUpdateCheck" -> text(command, "value")?.toBooleanStrictOrNull()?.let { value ->
            desk.updateSession { it.copy(autoUpdateCheck = value) }
        }
        "nickname" -> text(command, "value")?.let { value ->
            desk.updateSession { it.copy(displayName = value.trim().take(80)) }
        }
        "hiddenPages" -> stringList(command, "value")?.let { values ->
            val valid = values.filter { name -> Page.entries.any { it.name == name } }.toSet()
            desk.updateSession { it.copy(hiddenPages = valid) }
        }
        "navOrder" -> stringList(command, "value")?.let { values ->
            val valid = values.filter { name -> Page.entries.any { it.name == name } }.distinct()
            desk.updateSession { it.copy(navOrder = valid) }
        }
        "hiddenHome" -> stringList(command, "value")?.let { values ->
            val valid = values.filter { name -> HomeSection.entries.any { it.name == name } }
                .mapNotNull { name -> HomeSection.entries.firstOrNull { it.name == name } }
                .toSet()
            desk.updateSession { it.copy(hiddenHome = valid) }
        }
        "hoverColor" -> text(command, "value")?.let { value ->
            val resolved = if (value.isBlank()) InteractionColor.WHITE else runCatching { InteractionColor.valueOf(value) }.getOrNull()
            resolved?.let { v -> desk.updateSession { it.copy(hoverColor = v) } }
        }
        "selectionColor" -> text(command, "value")?.let { value ->
            val resolved = if (value.isBlank()) InteractionColor.BLUE else runCatching { InteractionColor.valueOf(value) }.getOrNull()
            resolved?.let { v -> desk.updateSession { it.copy(selectionColor = v) } }
        }
        "style" -> text(command, "value")?.let { value ->
            runCatching { ThemeStyle.valueOf(value) }.getOrNull()
                ?.let { v -> desk.updateSession { it.copy(style = v) } }
        }
        "accentColorHex" -> text(command, "value")?.let { value ->
            val clean = value.trim()
            if (clean.isEmpty() || Regex("^#[0-9a-fA-F]{6}$").matches(clean)) {
                desk.updateSession { it.copy(accentColorHex = clean) }
            }
        }
        "sidebarIconStyle" -> text(command, "value")?.let { value ->
            runCatching { SidebarIconStyle.valueOf(value) }.getOrNull()
                ?.let { v -> desk.updateSession { it.copy(sidebarIconStyle = v) } }
        }
        "language" -> text(command, "value")?.let { value ->
            runCatching { Language.valueOf(value) }.getOrNull()?.let { v ->
                desk.updateSession { it.copy(language = v) }
                desk.save(force = true)
            }
        }
        "strings" -> {
            val req = number(command, "req") ?: 0
            val language = desk.session.language
            val values = exportStrings(language)
            send(buildJsonObject {
                put("type", "strings")
                put("req", req)
                put("language", language.name)
                put("strings", buildJsonObject { values.forEach { (key, value) -> put(key, value) } })
                put("languages", buildJsonArray {
                    Language.entries.forEach { lang ->
                        add(buildJsonObject {
                            put("name", lang.name)
                            put("label", lang.label)
                            put("code", lang.code)
                        })
                    }
                })
            }.toString())
        }
        "themeFamily" -> text(command, "value")?.let { value ->
            runCatching { ThemeFamily.valueOf(value) }.getOrNull()?.let { v -> desk.updateSession { it.copy(themeFamily = v) } }
        }
        "backgroundMode" -> text(command, "value")?.let { value ->
            runCatching { Backdrop.valueOf(value) }.getOrNull()?.let { v -> desk.updateSession { it.copy(backgroundMode = v) } }
        }
        "backgroundDim" -> text(command, "value")?.toFloatOrNull()?.let { value ->
            desk.updateSession { it.copy(backgroundDim = value.coerceIn(0f, 1f)) }
        }
        "backgroundBlur" -> text(command, "value")?.toFloatOrNull()?.let { value ->
            desk.updateSession { it.copy(backgroundBlur = value.coerceIn(0f, 48f)) }
        }
        "backgroundUrl" -> {
            val url = text(command, "value").orEmpty().trim()
            val safe = if (url.isNotEmpty()) {
                val u = runCatching { java.net.URI(url) }.getOrNull()
                if (u != null && u.host != null && u.userInfo == null &&
                    (u.scheme.equals("https", true) || (u.scheme.equals("http", true) && isPrivateHost(u.host)))
                ) url else ""
            } else ""
            desk.updateSession { s ->
                if (safe.isNotEmpty()) s.copy(backgroundUrl = safe, backgroundFile = "")
                else s.copy(backgroundUrl = "")
            }
        }
        "backgroundVideoUrl" -> {
            val v = text(command, "value").orEmpty()
            desk.updateSession { it.copy(backgroundVideoUrl = v) }
        }
        "backgroundFile" -> text(command, "value")?.let { source ->
            copyBackground(dataDir, File(source), video = false)?.let { stored ->
                desk.updateSession { it.copy(backgroundFile = stored, backgroundUrl = "") }
            }
        }
        "backgroundVideoFile" -> text(command, "value")?.let { source ->
            copyBackground(dataDir, File(source), video = true)?.let { stored ->
                desk.updateSession { it.copy(backgroundVideoFile = stored) }
            }
        }
        "clearBackground" -> desk.updateSession {
            it.copy(backgroundUrl = "", backgroundFile = "", backgroundVideoUrl = "", backgroundVideoFile = "")
        }
        "diagnostics" -> {
            val req = number(command, "req") ?: 0
            val e = desk.outputEvidence()
            val s = desk.session
            val enabledSources = s.effectiveLyricSources().filter { it.enabled }
            val remoteCount = runCatching { desk.remoteTracks().size }.getOrDefault(0)
            val track = desk.track
            val text = buildString {
                appendLine("Aurora Music ${runCatching { Updates.version }.getOrDefault("dev")}")
                appendLine("系统：${System.getProperty("os.name")} ${System.getProperty("os.version")} ${System.getProperty("os.arch")}")
                appendLine("运行时：Java ${System.getProperty("java.version")}")
                appendLine("── 播放与音频管线 ──")
                appendLine("引擎：libmpv")
                appendLine("状态：${if (desk.playing) "播放中" else "已暂停"}；音量：${s.volume}%")
                appendLine("当前曲目：${track?.let { "${it.title} - ${it.artist} (${desk.formatOf(it).ifBlank { "-" }})" } ?: "无"}")
                appendLine("输出模式：${e.outputMode}")
                appendLine("请求采样率：${e.requestedSampleRate}；请求格式：${e.requestedFormat}")
                appendLine("源码率/声道：${e.sourceRate ?: "-"} Hz / ${e.sourceChannels ?: "-"}")
                appendLine("解码：${e.decodedRate ?: "-"} Hz / ${e.decodedFormat ?: "-"} / ${e.decodedChannels ?: "-"} ch")
                appendLine("输出：${e.outputRate ?: "-"} Hz / ${e.outputFormat ?: "-"} / ${e.outputChannels ?: "-"} ch")
                appendLine("单位增益且无 DSP：${e.unityGainAndNoDsp?.let { if (it) "是" else "否" } ?: "未播放"}")
                appendLine("PCM 参考比对：${e.pcmBytesMatchReference?.toString() ?: "未执行"}；硬件回环：${if (e.hardwareLoopbackVerified) "已验证" else "未验证"}")
                appendLine("── 曲库与服务器 ──")
                appendLine("本地曲库：${desk.library.size} 首；服务器曲库：$remoteCount 首；缓存上限：${s.cacheLimitMb} MB")
                appendLine("服务器账号：${s.accounts.size} 个")
                val connected = desk.connectedKeys()
                s.accounts.forEach { acc ->
                    val err = desk.connectError[acc.key]
                    val statusStr = when {
                        !acc.enabled -> "已停用"
                        connected.contains(acc.key) -> "已连接 (${desk.accountSongCount(acc.key)} 首)"
                        !err.isNullOrBlank() -> "异常 ($err)"
                        else -> "连接中"
                    }
                    appendLine("  · ${acc.label.ifBlank { acc.address }} [${acc.serverType}]：$statusStr")
                }
                appendLine("── 歌词系统 ──")
                appendLine("播放页样式：${s.playerLyricStyle}；全局在线匹配：${if (s.onlineLyrics) "开启" else "关闭"}；桌面歌词：${if (s.overlay) "显示" else "隐藏"}")
                appendLine("已启用在线歌词源 (${enabledSources.size})：${enabledSources.joinToString(" → ") { it.name }.ifBlank { "无" }}")
            }
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("text", text)
            }.toString())
        }
        "testCoverSource" -> {
            val req = number(command, "req") ?: 0
            val id = text(command, "id").orEmpty()
            val providedApiKey = text(command, "apiKey").orEmpty().trim()
            val source = runCatching {
                CoverSource(
                    id = id,
                    name = text(command, "name").orEmpty(),
                    url = text(command, "url").orEmpty(),
                    type = CoverSourceType.valueOf(text(command, "type") ?: "GENERIC_JSON"),
                    enabled = true,
                    secondaryUrl = text(command, "secondaryUrl").orEmpty().trim(),
                    apiKeyHeader = text(command, "apiKeyHeader").orEmpty().trim(),
                    hasApiKey = providedApiKey.isNotEmpty() || (id.isNotBlank() && desk.file.restoredExternalApiKey("cover", id) != null),
                )
            }.getOrNull()
            ioScope.launch(Dispatchers.IO) {
                val resolvedKey = providedApiKey.ifBlank {
                    if (id.isNotBlank()) desk.file.restoredExternalApiKey("cover", id) else null
                }
                val message = if (source == null) tr("封面源参数无效", "Invalid cover source parameters")
                else OnlineArtwork.testCoverSource(source, apiKey = resolvedKey)
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("message", message)
                }.toString())
            }
        }
        "coverSourcesSet" -> {
            val req = number(command, "req") ?: 0
            val array = try {
                command["sources"]?.jsonArray ?: buildJsonArray { }
            } catch (e: Exception) {
                DiagLogger.warn("BackendSettings.coverSourcesSet", "Invalid cover sources payload: ${e.message}")
                buildJsonArray { }
            }
            val sources = array.mapNotNull { element ->
                try {
                    val obj = element.jsonObject
                    val id = obj["id"]?.jsonPrimitive?.content.orEmpty().trim()
                    val rawUrl = obj["url"]?.jsonPrimitive?.content.orEmpty().trim()
                    if (id.isBlank() || rawUrl.isBlank()) return@mapNotNull null
                    val normalizedUrl = OnlineArtwork.normalizeCoverSourceUrl(rawUrl)
                    val secondaryRaw = obj["secondaryUrl"]?.jsonPrimitive?.content.orEmpty().trim()
                    val secondaryUrl = if (secondaryRaw.isNotEmpty()) {
                        HttpClients.validatePublicHttpsUrl(secondaryRaw, resolveDns = false).toString().trimEnd('/')
                    } else ""
                    val apiKeyHeader = (obj["apiKeyHeader"] as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { it.isString }?.content.orEmpty().trim()
                    val rawApiKey = (obj["apiKey"] as? kotlinx.serialization.json.JsonPrimitive)?.takeIf { it.isString }?.content
                    if (rawApiKey != null) {
                        desk.file.rememberExternalApiKey("cover", id, rawApiKey.takeIf { it.isNotBlank() })
                    }
                    val hasStoredKey = desk.file.restoredExternalApiKey("cover", id) != null
                    CoverSource(
                        id = id,
                        name = obj["name"]?.jsonPrimitive?.content.orEmpty().trim(),
                        url = normalizedUrl,
                        type = CoverSourceType.valueOf(obj["type"]?.jsonPrimitive?.content ?: "GENERIC_JSON"),
                        enabled = obj["enabled"]?.jsonPrimitive?.booleanOrNull ?: true,
                        secondaryUrl = secondaryUrl,
                        apiKeyHeader = apiKeyHeader,
                        hasApiKey = hasStoredKey,
                    )
                } catch (e: Exception) {
                    DiagLogger.warn("BackendSettings.coverSourcesSet", "Rejected invalid cover source: ${e.message}")
                    null
                }
            }
            val keptIds = sources.mapTo(HashSet()) { it.id }
            desk.session.coverSources.filterNot { it.id in keptIds }.forEach { removed ->
                runCatching { desk.file.rememberExternalApiKey("cover", removed.id, null) }
            }
            desk.updateSession { it.copy(coverSources = sources) }
            send(settingsStateJson(req, desk.session))
        }
        "settingsState" -> send(settingsStateJson(number(command, "req") ?: 0, desk.session))
        "uploadTasks" -> {
            val req = number(command, "req") ?: 0
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("tasks", buildJsonArray {
                    desk.uploadManager.tasks.value.forEach { task ->
                        add(buildJsonObject {
                            put("id", task.id)
                            put("name", task.fileName)
                            put("status", task.status.name)
                            put("sent", task.bytesSent)
                            put("size", task.size)
                            put("speed", task.speed)
                            put("error", task.error)
                            put("serverLabel", task.serverLabel)
                            put("accountLabel", task.accountLabel)
                            put("remoteDir", task.remoteDir)
                            put("kind", task.kind.name)
                            put("routeLabel", task.routeLabel)
                        })
                    }
                })
            }.toString())
        }
        "uploadCancel" -> desk.uploadManager.cancel(text(command, "id").orEmpty())
        "uploadPause" -> desk.uploadManager.pause(text(command, "id").orEmpty())
        "uploadResume" -> desk.uploadManager.resume(text(command, "id").orEmpty())
        "uploadRetry" -> desk.uploadManager.retry(text(command, "id").orEmpty())
        "uploadClear" -> desk.uploadManager.clearFinished()
        "uploadConfigGet" -> {
            val req = number(command, "req") ?: 0
            val account = desk.session.accounts.firstOrNull { it.key == text(command, "account").orEmpty() }
            val config = account?.let { desk.transportConfig(it) } ?: TransportConfig()
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("kind", config.kind)
                put("url", config.url)
                put("lanUrl", config.lanUrl)
                put("wanUrl", config.effectiveWanUrl)
                put("lanHost", config.lanHost)
                put("host", config.host)
                put("port", config.port)
                put("share", config.share)
                put("domain", config.domain)
                put("user", config.user)
                put("basePath", config.basePath)
                put("hasPassword", account?.let { desk.uploadPassword(it).isNotEmpty() } ?: false)
                put("configured", config.configured)
            }.toString())
        }
        "uploadConfigSave" -> {
            val req = number(command, "req") ?: 0
            val account = desk.session.accounts.firstOrNull { it.key == text(command, "account").orEmpty() }
            if (account != null) {
                val lanUrl = text(command, "lanUrl").orEmpty().trim()
                val wanUrl = text(command, "wanUrl").orEmpty().trim()
                val legacyUrl = text(command, "url").orEmpty().trim()
                val config = TransportConfig(
                    kind = text(command, "kind").orEmpty().ifBlank { "webdav" },
                    url = wanUrl.ifBlank { legacyUrl.ifBlank { lanUrl } },
                    lanUrl = lanUrl,
                    wanUrl = wanUrl.ifBlank { legacyUrl },
                    lanHost = text(command, "lanHost").orEmpty().trim(),
                    host = text(command, "host").orEmpty().trim(),
                    port = number(command, "port") ?: 0,
                    share = text(command, "share").orEmpty().trim(),
                    domain = text(command, "domain").orEmpty().trim(),
                    user = text(command, "user").orEmpty().trim(),
                    basePath = text(command, "basePath").orEmpty().ifBlank { "/" },
                )
                checkedUploadEndpoint(config)
                val password = text(command, "password")?.takeIf { it.isNotBlank() }
                if (password == null && !config.sameDestination(desk.transportConfig(account))) {
                    require(desk.uploadPassword(account).isEmpty()) { tr("修改地址或用户名时请输入密码", "Enter the password to change the address or username") }
                }
                desk.saveTransport(account, config, password)
                val fingerprint = text(command, "fingerprint").orEmpty().trim()
                if (config.kind == "sftp" && fingerprint.isNotEmpty()) {
                    val known = desk.file.pathOf().parent.resolve("ssh-known_hosts")
                    val keys = TofuHostKeys(known)
                    val sftpPort = config.defaultPort
                    if (config.host.isNotBlank()) keys.pin(config.host, sftpPort, fingerprint)
                    if (config.lanHost.isNotBlank() && !config.lanHost.equals(config.host, ignoreCase = true)) {
                        keys.pin(config.lanHost, sftpPort, fingerprint)
                    }
                }
            }
            if (req != 0) {
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                }.toString())
            }
        }
        "uploadConfigTest" -> {
            val req = number(command, "req") ?: 0
            val accountKey = text(command, "account").orEmpty()
            val kind = text(command, "kind").orEmpty().ifBlank { "webdav" }
            val lanUrl = text(command, "lanUrl").orEmpty().trim()
            val wanUrl = text(command, "wanUrl").orEmpty().trim()
            val lanHost = text(command, "lanHost").orEmpty().trim()
            val host = text(command, "host").orEmpty().trim()
            val port = number(command, "port") ?: 0
            val share = text(command, "share").orEmpty().trim()
            val domain = text(command, "domain").orEmpty().trim()
            val user = text(command, "user").orEmpty().trim()
            val basePath = text(command, "basePath").orEmpty().ifBlank { "/" }
            val providedPassword = text(command, "password").orEmpty()
            ioScope.launch(Dispatchers.IO) {
                val account = desk.session.accounts.firstOrNull { it.key == accountKey }
                val password = providedPassword.ifBlank { account?.let { desk.uploadPassword(it) }.orEmpty() }
                val rawCfg = TransportConfig(
                    kind = kind,
                    url = wanUrl.ifBlank { lanUrl },
                    lanUrl = lanUrl,
                    wanUrl = wanUrl,
                    lanHost = lanHost,
                    host = host,
                    port = port,
                    share = share,
                    domain = domain,
                    user = user,
                    basePath = basePath,
                )
                var routeLabel = ""
                var endpoint = ""
                var warning = ""
                val error = try {
                    require(rawCfg.configured) { tr("上传通道参数不完整", "Upload channel configuration is incomplete") }
                    if (providedPassword.isBlank() && password.isNotBlank() && account != null) {
                        require(rawCfg.sameDestination(desk.transportConfig(account))) { "Enter password for the new endpoint" }
                    }
                    val resolved = resolveUploadRoute(rawCfg, password)
                    routeLabel = resolved.routeLabel
                    endpoint = resolved.endpoint
                    warning = resolved.warning
                    val known = desk.file.pathOf().parent.resolve("ssh-known_hosts")
                    val transport = if (kind == "sftp")
                        SftpTransport(resolved.effectiveConfig, password, known, text(command, "fingerprint").orEmpty())
                    else openUploadTransport(resolved.effectiveConfig, password, known)
                    val probe = transport.probeWrite(resolved.effectiveConfig.basePath.ifBlank { "/" })
                    require(probe.ok) { probe.reason.ifBlank { tr("上传通道连接测试失败", "Upload channel connection test failed") } }
                    null
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    e.localizedMessage ?: e.javaClass.simpleName
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("ok", error == null)
                    put("routeLabel", routeLabel)
                    put("endpoint", endpoint)
                    if (warning.isNotBlank()) put("warning", warning)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "uploadFile" -> {
            val req = number(command, "req") ?: 0
            val path = text(command, "path").orEmpty()
            val remoteName = text(command, "remoteName")?.trim().orEmpty()
            val accountKey = text(command, "account").orEmpty()
            val account = desk.session.accounts.firstOrNull { it.key == accountKey }
            ioScope.launch(Dispatchers.IO) {
                var routeLabel = ""
                var warning = ""
                val error = try {
                    require(accountKey.isNotBlank() && account != null) { "请先选择有效的目标服务器账号" }
                    require(account.enabled) { "所选服务器账号已停用" }
                    val file = java.nio.file.Path.of(path)
                    require(java.nio.file.Files.isRegularFile(file)) { "文件不存在" }
                    val savedCfg = desk.transportConfig(account)
                    val providedUrl = text(command, "url").orEmpty().trim()
                    val providedLanUrl = text(command, "lanUrl").orEmpty().trim()
                    val providedWanUrl = text(command, "wanUrl").orEmpty().trim()
                    val providedLanHost = text(command, "lanHost").orEmpty().trim()
                    val providedHost = text(command, "host").orEmpty().trim()
                    val providedUser = text(command, "user").orEmpty().trim()
                    val remoteDir = text(command, "remoteDir").orEmpty().ifBlank { savedCfg.basePath.ifBlank { "/" } }
                    val kind = text(command, "kind").orEmpty().ifBlank { savedCfg.kind.ifBlank { "webdav" } }
                    val cfg = TransportConfig(
                        kind = kind,
                        url = providedUrl.ifBlank { savedCfg.url },
                        lanUrl = providedLanUrl.ifBlank { savedCfg.lanUrl },
                        wanUrl = providedWanUrl.ifBlank { savedCfg.wanUrl.ifBlank { providedUrl } },
                        lanHost = providedLanHost.ifBlank { savedCfg.lanHost },
                        host = providedHost.ifBlank { savedCfg.host },
                        port = (number(command, "port") ?: 0).let { if (it > 0) it else savedCfg.port },
                        share = text(command, "share").orEmpty().ifBlank { savedCfg.share },
                        domain = text(command, "domain").orEmpty().ifBlank { savedCfg.domain },
                        user = providedUser.ifBlank { savedCfg.user },
                        basePath = remoteDir,
                    )
                    require(cfg.configured) { "上传通道参数不完整，请先点击“配置上传通道”完成配置" }
                    val providedPassword = text(command, "password").orEmpty()
                    val password = providedPassword.ifBlank {
                        require(cfg.sameDestination(savedCfg)) { "Upload destination changed" }
                        desk.uploadPassword(account)
                    }
                    val resolved = resolveUploadRoute(cfg, password)
                    routeLabel = resolved.routeLabel
                    warning = resolved.warning
                    val finalName = remoteName.ifBlank { file.fileName.toString() }
                    require(finalName !in setOf(".", "..") && finalName.none { it.isISOControl() || it in "/\\:*?\"<>|" })
                    val ext = finalName.substringAfterLast('.', "").lowercase()
                    val uploadKind = if (ext in setOf("lrc", "srt", "vtt", "txt")) UploadKind.LYRICS else UploadKind.AUDIO
                    val upload = UploadFile(uploadKind, file, finalName, lyricCodePage = number(command, "lyricCodePage") ?: 0)
                    val target = UploadTarget(
                        account = account,
                        serverLabel = account.displayName(null),
                        remoteDir = remoteDir,
                        transport = resolved.effectiveConfig,
                        password = password,
                        routeLabel = routeLabel,
                    )
                    desk.uploadManager.start(listOf(upload), listOf(target), ConflictStrategy.RENAME)
                    null
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    e.localizedMessage ?: e.javaClass.simpleName
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("routeLabel", routeLabel)
                    if (warning.isNotBlank()) put("warning", warning)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "serverDetails" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            ioScope.launch(Dispatchers.IO) {
                val account = desk.session.accounts.firstOrNull { it.key == key }
                if (account == null) {
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("error", tr("服务器账号不存在", "Server account not found"))
                    }.toString())
                    return@launch
                }
                val api = desk.serverApiFor(key)
                val safeKey = DiagLogger.redactSource(key)
                val startMs = System.currentTimeMillis()
                val pingErr = if (api != null) {
                    try {
                        api.ping()
                        null
                    } catch (ex: Exception) {
                        DiagLogger.warn(
                            "BackendSettings.serverDetails",
                            "ping failed for $safeKey (${ex.javaClass.simpleName}): ${ex.message}",
                        )
                        ex.localizedMessage ?: ex.javaClass.simpleName
                    }
                } else {
                    null
                }
                val latencyMs = if (api != null && pingErr == null) (System.currentTimeMillis() - startMs).coerceAtLeast(1L) else -1L
                val caps = if (api != null) {
                    try {
                        api.capabilities()
                    } catch (ex: Exception) {
                        DiagLogger.warn(
                            "BackendSettings.serverDetails",
                            "capabilities probe failed for $safeKey (${ex.javaClass.simpleName}): ${ex.message}",
                        )
                        desk.capabilities[key]
                    }
                } else {
                    desk.capabilities[key]
                }
                if (caps != null) desk.rememberCapabilities(key, caps)
                val extensions = if (api is Subsonic && (caps?.openSubsonic == true || (caps == null && pingErr == null))) {
                    api.openSubsonicExtensions()
                } else {
                    emptyList()
                }
                val isOpenSubsonic = caps?.openSubsonic == true || extensions.isNotEmpty()
                val songs = desk.accountSongCount(key)
                val albums = desk.accountAlbumCount(key)
                val serverErr = pingErr ?: desk.connectError[key].orEmpty()
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("key", account.key)
                    put("address", account.address)
                    put("publicAddress", account.publicAddress)
                    put("user", account.user)
                    put("protocol", account.protocol)
                    put("serverType", caps?.serverType.orEmpty().ifBlank { account.protocol })
                    put("serverVersion", caps?.serverVersion.orEmpty())
                    put("apiVersion", caps?.version.orEmpty())
                    put("openSubsonic", isOpenSubsonic)
                    put("openSubsonicExtensions", buildJsonArray {
                        extensions.forEach { ext ->
                            add(buildJsonObject {
                                put("name", ext.name)
                                put("versions", buildJsonArray {
                                    ext.versions.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) }
                                })
                            })
                        }
                    })
                    put("note", caps?.note.orEmpty())
                    put("status", when {
                        !account.enabled -> "DISABLED"
                        api != null && pingErr == null -> "CONNECTED"
                        else -> "FAILED"
                    })
                    if (serverErr.isNotBlank()) put("error", serverErr)
                    put("latencyMs", latencyMs)
                    put("songCount", songs)
                    put("albumCount", albums)
                }.toString())
            }
        }
        "deviceAuthStart" -> {
            val req = number(command, "req") ?: 0
            runCatching { pairingHost?.close() }
            pendingPairings.clear()
            val host = LanPairingHost(
                deviceName = desk.session.displayName.ifBlank { "Aurora Music" },
                onRequest = { pending -> pendingPairings[pending.sas] = pending },
                onImport = { accounts -> importPairedAccounts(desk, accounts) },
                onProblem = { },
            )
            host.start()
            pairingHost = host
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("code", host.invite.code)
                put("host", host.invite.host)
                put("port", host.invite.port)
                put("invite", host.invite.uri())
            }.toString())
        }
        "deviceAuthPoll" -> {
            val req = number(command, "req") ?: 0
            send(buildJsonObject {
                put("type", "done")
                put("req", req)
                put("pending", buildJsonArray {
                    pendingPairings.values.forEach { pending ->
                        add(buildJsonObject {
                            put("sas", pending.sas)
                            put("source", pending.sourceName)
                            put("requiresPassword", pending.requiresPasswordConsent)
                            put("accounts", buildJsonArray {
                                pending.accounts.forEach { account ->
                                    add(buildJsonObject {
                                        put("label", account.label.ifBlank { account.user })
                                        put("protocol", account.protocol)
                                    })
                                }
                            })
                        })
                    }
                })
            }.toString())
        }
        "deviceAuthDecision" -> {
            val sas = text(command, "sas").orEmpty()
            val approve = text(command, "approve")?.toBooleanStrictOrNull() ?: false
            val passwordConsent = text(command, "passwordConsent")?.toBooleanStrictOrNull() ?: false
            pendingPairings.remove(sas)?.let { pending ->
                if (approve) runCatching { pending.approve(passwordConsent) } else pending.deny()
            }
        }
        "deviceAuthStop" -> {
            runCatching { pairingHost?.close() }
            pairingHost = null
            pendingPairings.clear()
        }
        "cancelUpdateDownload" -> {
            updateDownloadCancelled.set(true)
        }
        "downloadUpdate" -> {
            val req = number(command, "req") ?: 0
            updateDownloadCancelled.set(false)
            ioScope.launch(Dispatchers.IO) {
                val result = try {
                    val asset = UpdateAsset(
                        name = text(command, "name").orEmpty(),
                        platform = UpdatePlatform.WINDOWS,
                        arch = "x64",
                        bytes = command["bytes"]?.jsonPrimitive?.contentOrNull?.toLongOrNull() ?: 0L,
                        url = java.net.URI(text(command, "url").orEmpty()),
                        sha256 = text(command, "sha256").orEmpty(),
                    )
                    Result.success(
                        Updates.download(
                            asset = asset,
                            onProgress = { downloaded, total, route ->
                                send(buildJsonObject {
                                    put("type", "updateProgress")
                                    put("downloaded", downloaded)
                                    put("total", total)
                                    put("route", route.code)
                                }.toString())
                            },
                            isCancelled = { updateDownloadCancelled.get() },
                        ).toString(),
                    )
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (t: Throwable) {
                    Result.failure(t)
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    result.onSuccess { put("path", it) }.onFailure { err ->
                        if (err is UpdateCancelledException) {
                            put("cancelled", true)
                            put("error", err.localizedMessage ?: "已取消下载")
                        } else {
                            put("error", err.localizedMessage ?: "下载失败")
                        }
                    }
                }.toString())
            }
        }
        "audioDevices" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val mpv = runCatching { AudioEngines.mpvDevices() }.getOrDefault(emptyList())
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("mpv", buildJsonArray { mpv.forEach { (id, name) -> add(buildJsonObject { put("id", id); put("name", name) }) } })
                }.toString())
            }
        }
        "checkUpdate" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val result = try {
                    Result.success(Updates.check())
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (t: Throwable) {
                    Result.failure(t)
                }
                val check = result.getOrNull()
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    when (check) {
                        is UpdateCheck.Available -> {
                            put("kind", "available")
                            put("version", check.release.version)
                            put("notes", check.release.notes)
                            put("page", check.release.page.toString())
                            put("assetUrl", check.asset.url.toString())
                            put("assetName", check.asset.name)
                            put("assetSha256", check.asset.sha256)
                            put("assetBytes", check.asset.bytes)
                            put("route", check.route.code)
                        }
                        is UpdateCheck.UpToDate -> {
                            put("kind", "upToDate")
                            put("version", check.release.version)
                            put("page", check.release.page.toString())
                            put("route", check.route.code)
                        }
                        is UpdateCheck.NoRelease -> put("kind", "noRelease")
                        is UpdateCheck.RateLimited -> put("kind", "rateLimited")
                        is UpdateCheck.NetworkError -> {
                            put("kind", "networkError")
                            put("error", check.message)
                        }
                        is UpdateCheck.NoAsset -> {
                            put("kind", "noAsset")
                            put("version", check.release.version)
                            put("page", check.release.page.toString())
                        }
                        is UpdateCheck.MissingChecksum -> {
                            put("kind", "missingChecksum")
                            put("version", check.release.version)
                            put("page", check.release.page.toString())
                        }
                        null -> {
                            put("kind", "error")
                            put("error", result.exceptionOrNull()?.localizedMessage ?: "检查更新失败")
                        }
                    }
                }.toString())
            }
        }
        "jellyfinQuickConnectStart" -> {
            val req = number(command, "req") ?: 0
            val address = text(command, "address").orEmpty().trim()
            ioScope.launch(Dispatchers.IO) {
                val error = try {
                    require(address.isNotBlank()) { tr("请先填写服务器地址", "Enter the server address first") }
                    val quick = Jellyfin.quickConnectInitiate(address)
                    val normalizedWebBase = Jellyfin.normalizedBase(address).trimEnd('/')
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("code", quick.code)
                        put("secret", quick.secret)
                        put("webUrl", "$normalizedWebBase/web")
                    }.toString())
                    null
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    e.localizedMessage ?: e.javaClass.simpleName
                }
                if (error != null) {
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("error", error)
                    }.toString())
                }
            }
        }
        "jellyfinQuickConnectPoll" -> {
            val req = number(command, "req") ?: 0
            val address = text(command, "address").orEmpty().trim()
            val secret = text(command, "secret").orEmpty()
            ioScope.launch(Dispatchers.IO) {
                val error = try {
                    val tok = Jellyfin.quickConnectToken(address, secret).orEmpty()
                    val resolvedUser = if (tok.isNotEmpty()) {
                        runCatching { Jellyfin(address, tok).resolveAuthenticatedUser() }.getOrDefault("")
                    } else ""
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("token", tok)
                        if (resolvedUser.isNotEmpty()) put("user", resolvedUser)
                    }.toString())
                    null
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    e.localizedMessage ?: e.javaClass.simpleName
                }
                if (error != null) {
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("error", error)
                    }.toString())
                }
            }
        }
        "plexAuthStart" -> {
            val req = number(command, "req") ?: 0
            ioScope.launch(Dispatchers.IO) {
                val error = try {
                    val pin = PlexAuth.createPin()
                    val link = PlexAuth.linkUrl(pin.code)
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("id", pin.id)
                        put("code", pin.code)
                        put("link", link)
                    }.toString())
                    null
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    e.localizedMessage ?: e.javaClass.simpleName
                }
                if (error != null) {
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("error", error)
                    }.toString())
                }
            }
        }
        "plexAuthPoll" -> {
            val req = number(command, "req") ?: 0
            val id = text(command, "id").orEmpty()
            ioScope.launch(Dispatchers.IO) {
                val error = try {
                    val token = PlexAuth.pinToken(id)
                    if (token.isNullOrBlank()) {
                        send(buildJsonObject {
                            put("type", "done")
                            put("req", req)
                            put("token", "")
                        }.toString())
                    } else {
                        val servers = PlexAuth.servers(token)
                        val server = servers.firstOrNull()
                        send(buildJsonObject {
                            put("type", "done")
                            put("req", req)
                            put("token", token)
                            put("address", server?.local.orEmpty())
                            put("publicAddress", server?.public.orEmpty())
                            put("name", server?.name.orEmpty())
                            put("serverFound", server != null)
                        }.toString())
                    }
                    null
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    e.localizedMessage ?: e.javaClass.simpleName
                }
                if (error != null) {
                    send(buildJsonObject {
                        put("type", "done")
                        put("req", req)
                        put("error", error)
                    }.toString())
                }
            }
        }
        "detectServerType" -> {
            val req = number(command, "req") ?: 0
            val rawAddress = text(command, "address").orEmpty().trim()
            ioScope.launch(Dispatchers.IO) {
                fun probeBase(base: String): Triple<String, String, String>? {
                    val http = sharedHttpNoRedirect
                    fun get(path: String): Pair<java.net.http.HttpResponse<String>, String>? = runCatching {
                        val r = java.net.http.HttpRequest.newBuilder(java.net.URI("$base$path"))
                            .timeout(java.time.Duration.ofMillis(3500))
                            .header("Accept", "application/json, application/xml, */*")
                            .GET()
                            .build()
                        val resp = http.send(r, limitedText(524288))
                        resp to (resp.body() ?: "")
                    }.getOrNull()

                    val fSubsonic = java.util.concurrent.CompletableFuture.supplyAsync {
                        val res = get("/rest/ping.view?f=json&v=1.16.1&c=AuroraMusic") ?: return@supplyAsync null
                        val body = res.second
                        if (body.contains("subsonic-response", ignoreCase = true)) {
                            val typeMatch = Regex("\"type\"\\s*:\\s*\"([^\"]+)\"", RegexOption.IGNORE_CASE).find(body)
                            val rawType = typeMatch?.groupValues?.getOrNull(1)?.trim().orEmpty()
                            val display = when {
                                rawType.contains("navidrome", ignoreCase = true) -> "Navidrome"
                                rawType.isNotBlank() -> rawType.replaceFirstChar { it.uppercase() }
                                else -> "Subsonic"
                            }
                            Triple("subsonic", display, base)
                        } else null
                    }
                    val fJellyfinEmby = java.util.concurrent.CompletableFuture.supplyAsync {
                        val res = get("/System/Info/Public") ?: return@supplyAsync null
                        val body = res.second
                        if (res.first.statusCode() in 200..299 && body.trimStart().startsWith("{")) {
                            val product = Regex("\"ProductName\"\\s*:\\s*\"([^\"]+)\"", RegexOption.IGNORE_CASE)
                                .find(body)?.groupValues?.getOrNull(1).orEmpty()
                            when {
                                product.contains("jellyfin", ignoreCase = true) -> Triple("jellyfin", "Jellyfin", base)
                                product.contains("emby", ignoreCase = true) -> Triple("emby", "Emby", base)
                                body.contains("ServerName", ignoreCase = true) && body.contains("Version", ignoreCase = true) ->
                                    Triple("jellyfin", "Jellyfin", base)
                                else -> null
                            }
                        } else null
                    }
                    val fEmbySub = java.util.concurrent.CompletableFuture.supplyAsync {
                        val res = get("/emby/System/Info/Public") ?: return@supplyAsync null
                        val body = res.second
                        if (res.first.statusCode() in 200..299 &&
                            (body.contains("emby", ignoreCase = true) || body.contains("ServerName", ignoreCase = true))
                        ) {
                            Triple("emby", "Emby", base)
                        } else null
                    }
                    val fPlex = java.util.concurrent.CompletableFuture.supplyAsync {
                        val res = get("/identity") ?: return@supplyAsync null
                        val hasHeader = res.first.headers().firstValue("X-Plex-Protocol").isPresent
                        if (hasHeader || res.second.contains("machineIdentifier", ignoreCase = true)) {
                            Triple("plex", "Plex", base)
                        } else null
                    }
                    val all = listOf(fSubsonic, fJellyfinEmby, fEmbySub, fPlex)
                    runCatching {
                        java.util.concurrent.CompletableFuture.allOf(*all.toTypedArray())
                            .get(4200, java.util.concurrent.TimeUnit.MILLISECONDS)
                    }
                    return all.firstNotNullOfOrNull { f -> runCatching { if (f.isDone) f.getNow(null) else null }.getOrNull() }
                }

                val cleaned = rawAddress.trim().trimEnd('/')
                val hasScheme = cleaned.startsWith("http://", ignoreCase = true) || cleaned.startsWith("https://", ignoreCase = true)
                val candidates = if (hasScheme) listOf(cleaned) else listOf("https://$cleaned")
                var found: Triple<String, String, String>? = null
                var errMsg: String? = null
                if (cleaned.isBlank()) {
                    errMsg = tr("服务器地址不能为空", "Server address is required")
                } else {
                    var validationError: String? = null
                    for (cand in candidates) {
                        val normalized = try {
                            Jellyfin.normalizedBase(cand)
                        } catch (e: Exception) {
                            validationError = e.localizedMessage
                            continue
                        }
                        found = probeBase(normalized)
                        if (found != null) break
                    }
                    if (found == null) {
                        errMsg = validationError ?: tr(
                            "无法自动识别服务器类型，请检查地址是否可达或手动指定类型。",
                            "Could not detect the server type automatically. Check the address or choose a type manually.",
                        )
                    }
                }
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    put("detected", found != null)
                    if (found != null) {
                        put("protocol", found.first)
                        put("displayType", found.second)
                        put("address", found.third)
                    }
                    if (errMsg != null) put("error", errMsg)
                }.toString())
            }
        }
        "addServer" -> {
            val req = number(command, "req") ?: 0
            val protocol = text(command, "protocol").orEmpty().lowercase().ifBlank { "subsonic" }
            val address = text(command, "address").orEmpty().trim()
            val user = text(command, "user").orEmpty().trim()
            val password = text(command, "password").orEmpty()
            val label = text(command, "label").orEmpty().trim().take(80)
            val accountUser = text(command, "accountUser").orEmpty().trim()
            val rawPublicAddress = text(command, "publicAddress").orEmpty()
            ioScope.launch(Dispatchers.IO) {
                val error = try {
                    require(address.isNotBlank()) { tr("服务器地址不能为空", "Server address is required") }
                    val publicAddress = publicServer(rawPublicAddress)
                    val normalizedBase = HttpClients.validateServerBaseUrl(address)
                    val probeBase = if (ServerEndpointResolver.isCleartextHttpUrl(normalizedBase)) {
                        val lanOk = ServerEndpointResolver.verifyLanIdentityForProtocol(
                            protocol = protocol,
                            lanUrl = normalizedBase,
                            expectedRemoteServerId = "",
                            hasPublicFallback = false,
                        )
                        if (!lanOk) {
                            if (publicAddress.isNotEmpty()) {
                                publicAddress
                            } else {
                                error(
                                    tr(
                                        "局域网服务器身份校验未通过，已拒绝通过明文 HTTP 发送凭据",
                                        "LAN server identity check failed; refused to send cleartext credentials",
                                    ),
                                )
                            }
                        } else {
                            normalizedBase
                        }
                    } else {
                        normalizedBase
                    }
                    when (protocol) {
                        "plex" -> {
                            require(password.isNotBlank()) { tr("请输入 Plex Token", "Enter a Plex token") }
                            val api = Plex(probeBase, password).apply { ping() }
                            val resolvedPlexUser = api.resolveUserIdentifier()
                            val remoteId = Plex.fetchMachineIdentifier(probeBase).orEmpty()
                            val serverId = ServerScopedId.deriveServerId("plex", normalizedBase, resolvedPlexUser)
                            val account = Account(
                                address = normalizedBase,
                                user = resolvedPlexUser,
                                label = label.ifBlank { "Plex" },
                                protocol = "plex",
                                publicAddress = publicAddress,
                                serverId = serverId,
                                remoteServerId = remoteId,
                            )
                            desk.file.rememberLoginForAccount(account, password)
                            desk.updateSession { s ->
                                s.copy(accounts = s.accounts.filterNot { it.key == account.key } + account)
                            }
                            desk.save(force = true)
                            desk.connectAccountsNow(force = true)
                            desk.scanAccount(account.key)
                            desk.refreshServerPlaylists()
                        }
                        "jellyfin", "emby" -> {
                            require(password.isNotBlank()) { tr("请输入密码或 API Key", "Enter a password or API key") }
                            val userHint = accountUser.ifBlank { user }
                            val api = if (Jellyfin.looksLikeApiKey(password)) {
                                Jellyfin(probeBase, password).apply { ping() }
                            } else {
                                Jellyfin.login(
                                    probeBase,
                                    userHint.ifBlank { if (protocol == "emby") "Emby" else "Jellyfin" },
                                    password,
                                ).apply { ping() }
                            }
                            val savedUser = api.resolveAuthenticatedUser(userHint)
                            val remoteId = Jellyfin.fetchPublicServerId(probeBase).orEmpty()
                            val detected = runCatching { api.capabilities().serverType }.getOrDefault(protocol)
                                .ifBlank { if (protocol == "emby") "Emby" else "Jellyfin" }
                            val serverId = ServerScopedId.deriveServerId("jellyfin", normalizedBase, savedUser)
                            val account = Account(
                                address = normalizedBase,
                                user = savedUser,
                                label = label.ifBlank { detected.replaceFirstChar { it.uppercase() } },
                                protocol = "jellyfin",
                                publicAddress = publicAddress,
                                serverId = serverId,
                                remoteServerId = remoteId,
                            )
                            desk.file.rememberLoginForAccount(account, api.token)
                            desk.updateSession { s ->
                                s.copy(accounts = s.accounts.filterNot { it.key == account.key } + account)
                            }
                            desk.save(force = true)
                            desk.connectAccountsNow(force = true)
                            desk.scanAccount(account.key)
                            desk.refreshServerPlaylists()
                        }
                        else -> {
                            require(user.isNotBlank()) { tr("用户名不能为空", "Username is required") }
                            val existingAccount = desk.session.accounts.firstOrNull {
                                it.protocol == "subsonic" && it.address == normalizedBase && it.user == user
                            }
                            val effectivePassword = password.ifBlank {
                                existingAccount?.let { desk.file.restoredSecretForAccount(it) }
                                    ?: desk.file.restoredPassword(normalizedBase, user)
                                    ?: ""
                            }
                            val api = Subsonic(probeBase, user, effectivePassword).apply { ping() }
                            val detectedType = runCatching { api.capabilities().serverType }.getOrDefault("")
                            val remoteId = if (detectedType.isNotBlank()) {
                                "subsonic:${detectedType.trim().lowercase()}"
                            } else {
                                ServerEndpointResolver.fetchSubsonicServerIdentityId(probeBase).orEmpty()
                            }
                            val autoLabel = label.ifBlank {
                                when {
                                    detectedType.contains("navidrome", ignoreCase = true) -> "Navidrome"
                                    detectedType.isNotBlank() -> detectedType.replaceFirstChar { it.uppercase() }
                                    else -> "Subsonic"
                                }
                            }
                            val serverId = ServerScopedId.deriveServerId("subsonic", normalizedBase, api.user)
                            val account = Account(
                                address = normalizedBase,
                                user = api.user,
                                label = autoLabel,
                                protocol = "subsonic",
                                publicAddress = publicAddress,
                                serverId = serverId,
                                remoteServerId = remoteId,
                            )
                            if (effectivePassword.isNotBlank()) {
                                desk.file.rememberLoginForAccount(account, effectivePassword)
                            }
                            desk.updateSession { s ->
                                s.copy(
                                    server = normalizedBase,
                                    user = api.user,
                                    accounts = s.accounts.filterNot { it.key == account.key } + account,
                                )
                            }
                            desk.save(force = true)
                            if (probeBase == normalizedBase) desk.server = api
                            desk.connectAccountsNow(force = true)
                            desk.scanAccount(account.key)
                            desk.refreshServerPlaylists()
                        }
                    }
                    null
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    e.localizedMessage ?: e.javaClass.simpleName
                }
                send(stateJson())
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "updateServer" -> {
            val req = number(command, "req") ?: 0
            val key = text(command, "key").orEmpty()
            val label = text(command, "label").orEmpty().trim().take(80)
            val password = text(command, "password").orEmpty()
            val hasPublicAddress = command.containsKey("publicAddress")
            val rawPublicAddress = text(command, "publicAddress").orEmpty()
            ioScope.launch(Dispatchers.IO) {
                val error = try {
                    val newPublicAddress = publicServer(rawPublicAddress)
                    val old = desk.session.accounts.firstOrNull { it.key == key }
                        ?: error(tr("服务器账号不存在", "Server account no longer exists"))
                    val address = text(command, "address")?.trim()?.takeIf { it.isNotBlank() } ?: old.address
                    val requestedUser = text(command, "user")?.trim().orEmpty()
                    val user = requestedUser.ifBlank { old.user }
                    val saved = desk.file.restoredSecretForAccount(old)
                    fun normAddr(raw: String): String =
                        runCatching { Jellyfin.normalizedBase(raw) }.getOrDefault(raw.trim().trimEnd('/'))
                    val normalizedAddress = HttpClients.validateServerBaseUrl(address)
                    val addressChanged = !normalizedAddress.equals(normAddr(old.address), ignoreCase = true)
                    val changingAddress = addressChanged || (requestedUser.isNotBlank() && requestedUser != old.user)
                    val effectivePublicAddress = if (hasPublicAddress) newPublicAddress else old.publicAddress
                    val changingBackup = hasPublicAddress && newPublicAddress.isNotEmpty() &&
                        !normAddr(newPublicAddress).equals(normAddr(old.publicAddress), ignoreCase = true)
                    require((!changingAddress && !changingBackup) || password.isNotBlank()) {
                        tr("修改地址或用户名时请输入密码", "Enter the password to change the address or username")
                    }

                    // SEC-05: Always execute H1 LAN identity verification before sending credentials over cleartext HTTP.
                    val expectedLanId = if (addressChanged) "" else old.remoteServerId
                    var probeBase = normalizedAddress
                    if (ServerEndpointResolver.isCleartextHttpUrl(normalizedAddress)) {
                        val lanOk = ServerEndpointResolver.verifyLanIdentityForProtocol(
                            protocol = old.protocol,
                            lanUrl = normalizedAddress,
                            expectedRemoteServerId = expectedLanId,
                            hasPublicFallback = effectivePublicAddress.isNotEmpty() && expectedLanId.isEmpty(),
                        )
                        if (!lanOk) {
                            if (effectivePublicAddress.isNotEmpty()) {
                                probeBase = effectivePublicAddress
                            } else {
                                error(
                                    tr(
                                        "局域网服务器身份校验未通过，已拒绝通过明文 HTTP 发送凭据",
                                        "LAN server identity check failed; refused to send cleartext credentials",
                                    ),
                                )
                            }
                        }
                    }

                    val (nextUser, secretToPersist, updatedRemoteId) = when (old.protocol.lowercase()) {
                        "jellyfin", "emby" -> {
                            val credential = password.ifBlank { saved ?: error(tr("没有保存 API Key", "No saved API key")) }
                            val userHint = requestedUser.ifBlank {
                                old.user.takeUnless { it.equals("jellyfin", ignoreCase = true) || it.equals("emby", ignoreCase = true) }.orEmpty()
                            }
                            val api = if (password.isNotBlank() && !Jellyfin.looksLikeApiKey(password)) {
                                Jellyfin.login(probeBase, userHint.ifBlank { user }, password)
                            } else {
                                Jellyfin(probeBase, credential)
                            }.apply { ping() }
                            val resolvedUser = api.resolveAuthenticatedUser(userHint)
                            val rid = Jellyfin.fetchPublicServerId(probeBase).orEmpty().ifBlank { old.remoteServerId }
                            Triple(resolvedUser, api.token, rid)
                        }
                        "plex" -> {
                            val token = password.ifBlank { saved ?: error(tr("没有保存 Token", "No saved token")) }
                            val api = Plex(probeBase, token).apply { ping() }
                            val resolvedUser = if (password.isNotBlank() || old.user.equals("plex", ignoreCase = true) || old.user.isBlank()) {
                                api.resolveUserIdentifier()
                            } else {
                                old.user
                            }
                            val rid = Plex.fetchMachineIdentifier(probeBase).orEmpty().ifBlank { old.remoteServerId }
                            Triple(resolvedUser, token, rid)
                        }
                        else -> {
                            val secret = password.ifBlank { saved ?: error(tr("没有保存密码", "No saved password")) }
                            val api = Subsonic(probeBase, user, secret).apply { ping() }
                            val detectedType = runCatching { api.capabilities().serverType }.getOrDefault("")
                            val rid = if (detectedType.isNotBlank()) {
                                "subsonic:${detectedType.trim().lowercase()}"
                            } else {
                                ServerEndpointResolver.fetchSubsonicServerIdentityId(probeBase).orEmpty().ifBlank { old.remoteServerId }
                            }
                            Triple(api.user, secret, rid)
                        }
                    }

                    val updatedServerId = ServerScopedId.deriveServerId(old.protocol, normalizedAddress, nextUser)
                    val updated = Account(
                        address = normalizedAddress,
                        user = nextUser,
                        label = label,
                        enabled = old.enabled,
                        protocol = old.protocol,
                        publicAddress = effectivePublicAddress,
                        serverId = updatedServerId,
                        remoteServerId = updatedRemoteId,
                    )
                    desk.file.rememberLoginForAccount(updated, secretToPersist)
                    if (old.effectiveServerId != updated.effectiveServerId || old.key != updated.key) {
                        if (old.effectiveServerId != updated.effectiveServerId) {
                            desk.file.rememberLoginForAccount(old, null)
                        }
                        desk.file.rememberLogin(old.address, old.user, null)
                    }
                    desk.updateSession { s ->
                        s.copy(accounts = s.accounts.map { if (it.key == key) updated else it })
                    }
                    desk.save(force = true)
                    desk.connectAccountsNow(force = true)
                    if (updated.enabled) {
                        desk.scanAccount(updated.key)
                        desk.refreshServerPlaylists()
                    }
                    null
                } catch (c: kotlinx.coroutines.CancellationException) {
                    throw c
                } catch (e: Exception) {
                    e.localizedMessage ?: e.javaClass.simpleName
                }
                send(stateJson())
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                    if (error != null) put("error", error)
                }.toString())
            }
        }
        "renameServer" -> {
            val key = text(command, "key").orEmpty()
            val label = text(command, "label").orEmpty().trim().take(80)
            desk.updateSession { s ->
                s.copy(accounts = s.accounts.map {
                    if (it.key == key) it.copy(label = label) else it
                })
            }
            desk.save(force = true)
            desk.remoteRevision.incrementAndGet()
            send(stateJson())
        }
        "toggleServer" -> {
            val key = text(command, "key").orEmpty()
            val enabled = text(command, "enabled")?.toBooleanStrictOrNull() ?: true
            desk.updateSession { s ->
                s.copy(accounts = s.accounts.map {
                    if (it.key == key) it.copy(enabled = enabled) else it
                })
            }
            desk.connectAccounts(force = true)
            send(stateJson())
        }
        "reconnectServer" -> {
            ioScope.launch(Dispatchers.IO) {
                desk.connectAccountsNow(force = true)
                send(stateJson())
            }
        }
        "removeServer" -> {
            val key = text(command, "key").orEmpty()
            val removed = desk.session.accounts.firstOrNull { it.key == key }
            if (removed != null) {
                try {
                    desk.file.rememberLoginForAccount(removed, null)
                    desk.file.rememberLogin(removed.address, removed.user, null)
                } catch (e: Exception) {
                    DiagLogger.warn("BackendSettings.removeServer", "Failed clearing login credential", e)
                }
                try {
                    desk.file.rememberUploadPassword(removed.key, null)
                } catch (e: Exception) {
                    DiagLogger.warn("BackendSettings.removeServer", "Failed clearing upload credential", e)
                }
            }
            desk.updateSession { s ->
                val nextUploads = if (removed != null) {
                    s.uploads.copy(
                        transports = s.uploads.transports - removed.key,
                        webdav = s.uploads.webdav - removed.key,
                    )
                } else {
                    s.uploads
                }
                s.copy(
                    accounts = s.accounts.filterNot { it.key == key },
                    uploads = nextUploads,
                )
            }
            desk.save(force = true)
            desk.connectAccounts(force = true)
            send(stateJson())
        }
        "shortcutSet" -> {
            val id = text(command, "id").orEmpty()
            val combo = text(command, "combo").orEmpty().trim()
            if (id.isNotEmpty()) {
                desk.updateSession { s ->
                    val map = s.shortcuts.toMutableMap()
                    if (combo.isEmpty()) map.remove(id) else map[id] = combo
                    s.copy(shortcuts = map)
                }
            }
            send(settingsStateJson(number(command, "req") ?: 0, desk.session))
        }
        "shortcutsReset" -> {
            desk.updateSession { it.copy(shortcuts = emptyMap()) }
            send(settingsStateJson(number(command, "req") ?: 0, desk.session))
        }
        "shortcutsBatch" -> {
            val entries = runCatching { command["shortcuts"]?.jsonObject }.getOrNull()
            val map = mutableMapOf<String, String>()
            entries?.forEach { (k, v) ->
                val combo = runCatching { v.jsonPrimitive.content }.getOrNull()?.trim().orEmpty()
                if (k.isNotEmpty() && combo.isNotEmpty()) map[k] = combo
            }
            desk.updateSession { it.copy(shortcuts = map) }
            send(settingsStateJson(number(command, "req") ?: 0, desk.session))
        }
        "settingsPatch" -> {
            val req = number(command, "req") ?: 0
            val values = runCatching { command["values"]!!.jsonObject }.getOrElse { buildJsonObject { } }
            fun vtext(name: String): String? = values[name]?.let { runCatching { it.jsonPrimitive.content }.getOrNull() }
            fun vint(name: String): Int? = vtext(name)?.toIntOrNull()
            fun vbool(name: String): Boolean? = vtext(name)?.toBooleanStrictOrNull()
            fun vfloat(name: String): Float? = vtext(name)?.toFloatOrNull()
            val mpvValues = runCatching { values["mpv"]?.jsonObject }.getOrNull()
            fun mpvText(name: String): String? = mpvValues?.get(name)?.let { runCatching { it.jsonPrimitive.content }.getOrNull() }
            fun mpvBool(name: String): Boolean? = mpvValues?.get(name)?.let { runCatching { it.jsonPrimitive.booleanOrNull }.getOrNull() }
            fun mpvBands(name: String): List<Double>? {
                val arr = mpvValues?.get(name) as? kotlinx.serialization.json.JsonArray ?: return null
                return AudioEqualizer.normalizeBands(arr.map { el ->
                    el.jsonPrimitive.contentOrNull?.toDoubleOrNull() ?: 0.0
                })
            }
            val s = desk.session
            val next = s.copy(
                autoNextOnError = vbool("autoNextOnError") ?: s.autoNextOnError,
                bitrate = (vint("bitrate") ?: s.bitrate).coerceAtLeast(0),
                format = vtext("format") ?: s.format,
                playbackCache = vbool("playbackCache") ?: s.playbackCache,
                cacheLimitMb = vint("cacheLimitMb") ?: s.cacheLimitMb,
                cacheRetentionHours = vint("cacheRetentionHours") ?: s.cacheRetentionHours,
                scrobblePercent = vint("scrobblePercent") ?: s.scrobblePercent,
                statsSource = vtext("statsSource")?.lowercase()?.takeIf { it == "merged" || it == "local" || it == "server" } ?: s.statsSource,
                mergeVersions = vbool("mergeVersions") ?: s.mergeVersions,
                versionPreference = vtext("versionPreference")?.takeIf { it in TrackVersions.VALID_PREFERENCES } ?: s.versionPreference,
                lyricAlign = vtext("lyricAlign")?.let { runCatching { Align.valueOf(it) }.getOrNull() } ?: s.lyricAlign,
                autoScroll = vbool("autoScroll") ?: s.autoScroll,
                lyricWaveAnimation = vbool("lyricWaveAnimation") ?: s.lyricWaveAnimation,
                onlineLyrics = vbool("onlineLyrics") ?: s.onlineLyrics,
                onlineArtwork = vbool("onlineArtwork") ?: s.onlineArtwork,
                playerLyricFontSize = vint("playerLyricFontSize") ?: s.playerLyricFontSize,
                playerLyricSpacing = vint("playerLyricSpacing") ?: s.playerLyricSpacing,
                playerLyricSung = vint("playerLyricSung") ?: s.playerLyricSung,
                playerLyricUnsung = vint("playerLyricUnsung") ?: s.playerLyricUnsung,
                playerLyricFollowCover = vbool("playerLyricFollowCover") ?: s.playerLyricFollowCover,
                overlayLyricFollowCover = vbool("overlayLyricFollowCover") ?: s.overlayLyricFollowCover,
                playerLyricStyle = vtext("playerLyricStyle")?.uppercase()?.takeIf { it == "DEFAULT" || it == "LUMINOUS" } ?: s.playerLyricStyle,
                sung = vint("sung") ?: s.sung,
                unsung = vint("unsung") ?: s.unsung,
                overlay = vbool("overlay") ?: s.overlay,
                overlayFontSize = vint("overlayFontSize") ?: s.overlayFontSize,
                overlayLyricsStyle = vtext("overlayLyricsStyle")?.let { runCatching { OverlayLyricsStyle.valueOf(it) }.getOrNull() } ?: s.overlayLyricsStyle,
                overlayBackgroundOpacity = vfloat("overlayBackgroundOpacity") ?: s.overlayBackgroundOpacity,
                overlayTextOpacity = vfloat("overlayTextOpacity") ?: s.overlayTextOpacity,
                overlayLocked = vbool("overlayLocked") ?: s.overlayLocked,
                overlayX = vint("overlayX") ?: s.overlayX,
                downloadDir = vtext("downloadDir") ?: s.downloadDir,
                downloadQuality = vtext("downloadQuality")?.let { normalizeDownloadQuality(it) } ?: s.downloadQuality,
                askDownloadQuality = vbool("askDownloadQuality") ?: s.askDownloadQuality,
                cacheDirectory = vtext("cacheDirectory") ?: s.cacheDirectory,
                checkActiveSec = (vint("checkActiveSec") ?: s.checkActiveSec).coerceIn(1, 3600),
                checkIdleSec = (vint("checkIdleSec") ?: s.checkIdleSec).coerceIn(5, 3600),
                checkTraySec = (vint("checkTraySec") ?: s.checkTraySec).coerceIn(10, 3600),
                titleAlign = vtext("titleAlign")?.let { runCatching { Align.valueOf(it) }.getOrNull() } ?: s.titleAlign,
                closeToTray = vbool("closeToTray") ?: s.closeToTray,
                crossfadeEnabled = vbool("crossfadeEnabled") ?: s.crossfadeEnabled,
                crossfadeSeconds = vfloat("crossfadeSeconds")?.coerceIn(0.5f, 5.0f) ?: s.crossfadeSeconds,
                globalCoverBackground = vbool("globalCoverBackground") ?: s.globalCoverBackground,
                overlayY = vint("overlayY") ?: s.overlayY,
                mpv = s.mpv.copy(
                    outputMode = mpvText("outputMode") ?: s.mpv.outputMode,
                    device = mpvText("device") ?: s.mpv.device,
                    sampleRate = mpvText("sampleRate") ?: s.mpv.sampleRate,
                    audioFormat = mpvText("audioFormat") ?: s.mpv.audioFormat,
                    buffer = mpvText("buffer") ?: s.mpv.buffer,
                    gapless = mpvBool("gapless") ?: s.mpv.gapless,
                    eqEnabled = mpvBool("eqEnabled") ?: s.mpv.eqEnabled,
                    eqPreset = mpvText("eqPreset")?.let { AudioEqualizer.normalizePreset(it) } ?: s.mpv.eqPreset,
                    eqBands = mpvBands("eqBands") ?: s.mpv.eqBands,
                ),
            )
            val prevMpv = s.mpv
            val prevCacheDir = s.cacheDirectory
            desk.update(next)
            if (next.cacheDirectory != prevCacheDir) {
                desk.applyCacheDirectory(next.cacheDirectory)
            }
            if (!next.crossfadeEnabled && s.crossfadeEnabled) {
                desk.cancelFadeAndRestoreVolume(restoreOutput = true)
            }
            if (next.mpv != prevMpv) {
                desk.applyAudioConfig(prevMpv, next.mpv)
            }
            if (next.mergeVersions != s.mergeVersions || next.versionPreference != s.versionPreference) {
                libraryRevision.incrementAndGet()
                stateDirty.set(true)
            }
            if (next.onlineArtwork && !s.onlineArtwork) {
                coverAttempts = 0
                lastCoverAttempt = System.currentTimeMillis()
                val current = desk.track
                if (current != null && coverPath.get().isEmpty()) {
                    requestCover(current, force = true)
                }
            }
            send(settingsStateJson(req, next))
        }
        "restoreDefaults" -> desk.restoreFactoryDefaults()
        "clearCache" -> {
            desk.clearCache()
            number(command, "req")?.let { req ->
                send(buildJsonObject {
                    put("type", "done")
                    put("req", req)
                }.toString())
            }
        }
        else -> return false
    }
    return true
}

/** Copies a user-selected background into the data folder and returns the stored file name. */
internal fun copyBackground(dataDir: File, source: File, video: Boolean): String? {
    if (!source.isFile || source.length() > 512L * 1024 * 1024) return null
    val folder = File(dataDir, "backgrounds").apply { mkdirs() }
    val hash = MessageDigest.getInstance("SHA-256")
        .digest("${source.absolutePath}|${source.length()}|${source.lastModified()}".toByteArray())
    val extension = source.extension.lowercase()
        .takeIf { it in setOf("png", "jpg", "jpeg", "webp", "bmp", "gif", "mp4", "webm", "mkv") }
        ?: if (video) "mp4" else "png"
    val name = "background-" + HexFormat.of().formatHex(hash).take(24) + "." + extension
    val target = File(folder, name)
    if (!target.isFile) {
        val temp = File(folder, name + ".part").toPath()
        Files.copy(source.toPath(), temp, StandardCopyOption.REPLACE_EXISTING)
        Files.move(temp, target.toPath(), StandardCopyOption.REPLACE_EXISTING)
    }
    return name
}

internal data class ResolvedUploadRoute(
    val effectiveConfig: TransportConfig,
    val routeLabel: String,
    val endpoint: String,
    val warning: String = "",
)

internal fun probeTcpReachable(host: String, port: Int, timeoutMs: Int = 2000): Boolean {
    if (host.isBlank() || port <= 0) return false
    return runCatching {
        java.net.Socket().use { socket ->
            socket.connect(java.net.InetSocketAddress(host, port), timeoutMs)
            true
        }
    }.getOrDefault(false)
}

internal fun probeUrlReachable(rawUrl: String, timeoutMs: Int = 2000): Boolean {
    val uri = runCatching { java.net.URI(rawUrl.trim()) }.getOrNull() ?: return false
    val host = uri.host ?: return false
    val port = if (uri.port > 0) uri.port else if (uri.scheme.equals("https", true)) 443 else 80
    return probeTcpReachable(host, port, timeoutMs)
}

internal fun resolveUploadRoute(cfg: TransportConfig, @Suppress("UNUSED_PARAMETER") password: String): ResolvedUploadRoute {
    return when (cfg.kind) {
        "sftp" -> {
            val lanHost = cfg.lanHost.trim()
            val wanHost = cfg.host.trim()
            val port = cfg.defaultPort
            if (lanHost.isNotBlank() && probeTcpReachable(lanHost, port, 2000)) {
                ResolvedUploadRoute(
                    effectiveConfig = cfg.copy(host = lanHost),
                    routeLabel = "LAN",
                    endpoint = "$lanHost:$port",
                )
            } else if (wanHost.isNotBlank()) {
                ResolvedUploadRoute(
                    effectiveConfig = cfg.copy(host = wanHost),
                    routeLabel = "WAN",
                    endpoint = "$wanHost:$port",
                )
            } else {
                ResolvedUploadRoute(
                    effectiveConfig = cfg.copy(host = lanHost),
                    routeLabel = "LAN",
                    endpoint = "$lanHost:$port",
                )
            }
        }
        "smb" -> {
            ResolvedUploadRoute(
                effectiveConfig = cfg,
                routeLabel = "LAN",
                endpoint = "\\\\${cfg.host}\\${cfg.share}",
            )
        }
        else -> {
            checkedUploadEndpoint(cfg)
            val lanUrl = cfg.effectiveLanUrl
            val wanUrl = cfg.effectiveWanUrl.takeUnless { it == lanUrl }.orEmpty()
            if (lanUrl.isNotBlank() && (wanUrl.isEmpty() || lanUrl.startsWith("https://", true)) && probeUrlReachable(lanUrl, 2000)) {
                ResolvedUploadRoute(
                    effectiveConfig = cfg.copy(url = lanUrl),
                    routeLabel = "LAN",
                    endpoint = lanUrl,
                )
            } else if (wanUrl.isNotBlank()) {
                val secureUrl = publicServer(wanUrl)
                ResolvedUploadRoute(
                    effectiveConfig = cfg.copy(url = secureUrl),
                    routeLabel = "WAN",
                    endpoint = secureUrl,
                )
            } else {
                ResolvedUploadRoute(
                    effectiveConfig = cfg.copy(url = lanUrl),
                    routeLabel = "LAN",
                    endpoint = lanUrl,
                )
            }
        }
    }
}

internal fun openUploadTransport(config: TransportConfig, password: String, knownHosts: java.nio.file.Path?): UploadTransport =
    when (config.kind) {
        "sftp" -> SftpTransport(config, password, knownHosts)
        "smb" -> SmbTransport(config, password)
        else -> WebDavClient(WebDavConfig(config.url, config.user, config.basePath), password)
    }
