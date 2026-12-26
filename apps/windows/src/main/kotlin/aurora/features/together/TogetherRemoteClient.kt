package aurora.features.together

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import java.net.URI
import java.net.URLDecoder
import java.net.http.HttpClient
import java.net.http.HttpRequest
import java.net.http.HttpResponse
import java.net.http.WebSocket
import java.nio.charset.StandardCharsets
import java.time.Duration
import java.util.concurrent.CompletableFuture
import java.util.concurrent.CompletionStage
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import kotlin.math.abs
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.plugins.*
import aurora.features.servers.*

/**
 * Client for Aurora Music's standalone `together-server` (Go HTTP + WebSocket room signaling
 * and short-lived HMAC single-track guest proxy).
 *
 * Strictly drives playback through `Desk` public APIs without touching libmpv internals.
 * Never logs credentials, tokens, salts, invite tokens, or signed proxy URLs.
 */
internal class TogetherRemoteClient(
    private val desk: Desk,
    private val scope: CoroutineScope,
) {
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    private val http: HttpClient = HttpClient.newBuilder()
        .connectTimeout(Duration.ofSeconds(10))
        .followRedirects(HttpClient.Redirect.NEVER)
        .build()

    private val syncMutex = Mutex()
    private val stateLock = Any()

    @Volatile private var activeBaseUrl: String = ""
    @Volatile private var activeRoomMode: String = "" // "" | "lan" | "public"
    @Volatile private var activeLanAddress: String = ""
    @Volatile private var sessionToken: String = ""
    @Volatile private var snapshot: JsonObject? = null
    @Volatile private var statusText: String = ""
    @Volatile private var errorText: String = ""
    @Volatile private var syncStatus: String = "idle" // idle | synced | buffering | reconnecting
    @Volatile private var busyFlag: Boolean = false

    private val lanDiscovery = TogetherLanDiscovery()
    @Volatile private var lanServer: TogetherLanServer? = null

    private val rttMs = AtomicLong(-1L)
    private val clockOffsetMs = AtomicLong(0L)
    private val wsGeneration = AtomicInteger(0)

    @Volatile private var activeWs: WebSocket? = null
    @Volatile private var wsJob: Job? = null
    @Volatile private var pingJob: Job? = null
    @Volatile private var syncJob: Job? = null

    @Volatile private var appliedTrackKey: String = ""
    @Volatile private var appliedTrackGen: Long = -1L
    @Volatile private var lastSeekAtMs: Long = 0L

    // Ephemeral guest media URLs bound strictly to the currently playing track key.
    @Volatile private var guestTrackKey: String = ""
    @Volatile private var guestCoverUrl: String = ""
    @Volatile private var guestLyricsUrl: String = ""

    private val reactions = CopyOnWriteArrayList<JsonObject>()

    val inRoom: Boolean
        get() = sessionToken.isNotBlank() && snapshot != null

    fun configuredServerUrl(): String = normalizeBaseUrl(desk.session.togetherServerUrl)

    fun setServerUrl(rawUrl: String): String {
        val clean = normalizeBaseUrl(rawUrl)
        if (clean.isNotEmpty()) {
            validateServerUrl(clean)
        }
        desk.updateSession { it.copy(togetherServerUrl = clean) }
        statusText = if (clean.isEmpty()) "" else tr("已保存房间服务地址", "Room server address saved")
        errorText = ""
        return clean
    }

    fun activeSubsonic(): Subsonic? {
        desk.server?.let { return it }
        return desk.connections.values.firstOrNull()
    }

    private fun resolveAuthorizedSubsonic(targetTogetherUrl: String): Subsonic? {
        val configured = configuredServerUrl()
        if (configured.isEmpty()) return null
        val explicitKey = desk.session.togetherAccountKey.trim()
        val candidates = ArrayList<Pair<Subsonic, Account?>>()
        if (explicitKey.isNotEmpty()) {
            val sub = desk.connections[explicitKey]
            val acct = desk.session.accounts.firstOrNull { it.key == explicitKey }
            if (sub != null) candidates += sub to acct
        }
        desk.server?.let { primary ->
            val acct = desk.session.accounts.firstOrNull { it.key == primary.source }
            if (candidates.none { it.first === primary }) candidates += primary to acct
        }
        for ((key, sub) in desk.connections) {
            if (candidates.none { it.first === sub }) {
                val acct = desk.session.accounts.firstOrNull { it.key == key || it.key == sub.source }
                candidates += sub to acct
            }
        }
        return candidates.firstOrNull { (sub, acct) ->
            val bound = explicitKey.isNotEmpty() && (acct?.key == explicitKey || sub.source == explicitKey)
            canAttachSubsonicAuth(
                targetTogetherUrl = targetTogetherUrl,
                configuredTogetherUrl = configured,
                subBaseUrl = sub.base,
                accountAddress = acct?.address.orEmpty(),
                accountPublicAddress = acct?.publicAddress.orEmpty(),
                explicitAccountBound = bound,
                expectedRemoteServerId = acct?.remoteServerId.orEmpty(),
            )
        }?.first
    }

    fun testServer(rawUrl: String): JsonObject {
        val clean = normalizeBaseUrl(rawUrl.ifBlank { configuredServerUrl() })
        if (clean.isEmpty()) {
            return buildJsonObject {
                put("ok", false)
                put("error", tr("请先输入房间服务地址", "Please enter a room server address first"))
            }
        }
        return runCatching {
            validateServerUrl(clean)
            val started = System.currentTimeMillis()
            val req = HttpRequest.newBuilder(URI("$clean/healthz"))
                .timeout(Duration.ofSeconds(8))
                .GET()
                .build()
            val resp = http.send(req, limitedText(256 * 1024))
            val elapsed = (System.currentTimeMillis() - started).coerceAtLeast(1L)
            if (resp.statusCode() !in 200..299) {
                return buildJsonObject {
                    put("ok", false)
                    put("rttMs", elapsed)
                    put("error", "HTTP ${resp.statusCode()}")
                }
            }
            val body = json.parseToJsonElement(resp.body()).jsonObject
            val ok = body["status"]?.jsonPrimitive?.contentOrNull.equals("ok", ignoreCase = true)
            val serverNow = body["serverNowMs"]?.jsonPrimitive?.longOrNull ?: 0L
            buildJsonObject {
                put("ok", ok)
                put("rttMs", elapsed)
                put("serverNowMs", serverNow)
                put("error", if (ok) "" else tr("服务响应格式异常", "Unexpected healthz response"))
            }
        }.getOrElse { ex ->
            DiagLogger.warn("TogetherRemote", "Health check failed: ${ex.javaClass.simpleName}")
            buildJsonObject {
                put("ok", false)
                put("error", ex.message ?: tr("无法连接到房间服务", "Unable to reach room server"))
            }
        }
    }

    fun setDiscoveryActive(active: Boolean) {
        if (active && !inRoom) {
            lanDiscovery.start()
        } else {
            lanDiscovery.stop()
        }
    }

    fun shutdown() {
        runCatching { lanDiscovery.stop() }
        runCatching { lanServer?.stop() }
        lanServer = null
        wsJob?.cancel()
        pingJob?.cancel()
        syncJob?.cancel()
        runCatching { activeWs?.sendClose(WebSocket.NORMAL_CLOSURE, "shutdown") }
        runCatching { activeWs?.abort() }
        activeWs = null
    }

    fun createRoom(
        roomName: String,
        nickname: String,
        maxMembers: Int,
        ttlMode: String,
        preset: String,
        mode: String = "lan",
    ) {
        if (mode.equals("lan", ignoreCase = true)) {
            createLanRoom(roomName, nickname, maxMembers, ttlMode, preset)
            return
        }
        val base = configuredServerUrl()
        if (base.isEmpty()) {
            errorText = tr("请先在右上角「自建房间服务」中配置服务地址", "Configure the room server address first")
            return
        }
        val anySub = activeSubsonic()
        if (anySub == null) {
            errorText = tr("仅登录同服务器账号可创建公网房间", "Sign in to a music server to create a public room")
            return
        }
        val sub = resolveAuthorizedSubsonic(base)
        if (sub == null) {
            errorText = tr(
                "出于安全考虑，房间服务地址必须使用 HTTPS（或通过校验的内网 IP，严禁 http://*.local）且与当前 Subsonic/Navidrome 服务器同源",
                "For security, the room server URL must use HTTPS (or verified LAN IP, never http://*.local) and share the same origin as your Subsonic/Navidrome server",
            )
            return
        }
        busyFlag = true
        errorText = ""
        try {
            cleanupSession(stopGuestPlayback = false)
            lanDiscovery.stop()
            val auth = sub.authPayload()
            val effectiveName = roomName.trim().ifBlank { tr("${auth.username} 的一起听房间", "${auth.username}'s Room") }
            val effectiveNick = nickname.trim().ifBlank { desk.session.displayName.trim().ifBlank { auth.username } }
            val normalizedMax = if (maxMembers <= 0) 0 else maxMembers.coerceIn(2, 32)
            val body = buildJsonObject {
                put("name", effectiveName)
                put("nickname", effectiveNick)
                put("maxMembers", normalizedMax)
                put("ttlMode", ttlMode.ifBlank { "dissolve" })
                put("preset", if (preset == "party") "party" else "radio")
                put("auth", buildJsonObject {
                    put("username", auth.username)
                    put("token", auth.token)
                    put("salt", auth.salt)
                    put("version", auth.version)
                    put("client", auth.client)
                })
            }
            val resp = postJson("$base/api/rooms", body, bearer = null)
            activeRoomMode = "public"
            activeLanAddress = ""
            applyJoinResponse(base, resp)
            statusText = tr("公网房间已创建", "Public room created")
        } catch (ex: Exception) {
            DiagLogger.warn("TogetherRemote", "Create room failed: ${ex.javaClass.simpleName}")
            errorText = ex.message ?: tr("创建房间失败", "Failed to create room")
        } finally {
            busyFlag = false
        }
    }

    private fun createLanRoom(
        roomName: String,
        nickname: String,
        maxMembers: Int,
        ttlMode: String,
        preset: String,
    ) {
        busyFlag = true
        errorText = ""
        try {
            cleanupSession(stopGuestPlayback = false)
            lanDiscovery.stop()
            val sub = activeSubsonic()
            val fallbackNick = desk.session.displayName.trim()
                .ifBlank { sub?.user.orEmpty() }
                .ifBlank { runCatching { java.net.InetAddress.getLocalHost().hostName }.getOrDefault("") }
                .ifBlank { tr("房主", "Host") }
            val effectiveNick = nickname.trim().ifBlank { fallbackNick }
            val effectiveName = roomName.trim().ifBlank { tr("$effectiveNick 的局域网房间", "$effectiveNick's LAN Room") }

            val server = TogetherLanServer(desk)
            val started = server.start(
                name = effectiveName,
                hostNickname = effectiveNick,
                maxMembersLimit = maxMembers,
                roomTtlMode = ttlMode,
                initialPreset = preset,
            )
            lanServer = server
            activeRoomMode = "lan"
            activeLanAddress = started.lanAddress
            val joinPayload = buildJsonObject {
                put("sessionToken", started.sessionToken)
                put("snapshot", started.snapshot)
            }
            applyJoinResponse(started.localBaseUrl, joinPayload)
            statusText = tr("局域网直连房间已创建（无需服务器）", "LAN Direct room created (no server required)")
        } catch (ex: Exception) {
            runCatching { lanServer?.stop() }
            lanServer = null
            DiagLogger.warn("TogetherRemote", "Create LAN room failed: ${ex.javaClass.simpleName}")
            errorText = ex.message ?: tr("创建局域网房间失败", "Failed to create LAN room")
        } finally {
            busyFlag = false
        }
    }

    fun joinRoom(rawInviteOrCode: String, nickname: String, mode: String = "", lanAddress: String = "") {
        val parsed = parseInviteInput(rawInviteOrCode)
        val hasDiscoveredLan = lanDiscovery.listRooms().isNotEmpty()
        val hasPublicServer = configuredServerUrl().isNotBlank()
        val isLanTarget = mode.equals("lan", ignoreCase = true) ||
            lanAddress.isNotBlank() ||
            (parsed.baseUrl.isNotBlank() && isLanOrLocalUrl(parsed.baseUrl)) ||
            (mode.isBlank() && parsed.baseUrl.isBlank() && !hasPublicServer && hasDiscoveredLan)

        if (isLanTarget) {
            joinLanRoom(parsed, nickname, lanAddress)
            return
        }
        if (mode.isBlank() && parsed.baseUrl.isBlank() && hasDiscoveredLan && hasPublicServer) {
            // Try discovered LAN rooms first when user enters a bare 6-char code; fall back to public server.
            joinLanRoom(parsed, nickname, lanAddress)
            if (inRoom) return
        }

        val base = parsed.baseUrl.ifBlank { configuredServerUrl() }
        if (base.isEmpty()) {
            errorText = tr("请先配置公网房间服务地址，或粘贴完整邀请链接", "Configure room server URL or paste a full invite link")
            return
        }
        val sub = activeSubsonic()
        if (sub == null && parsed.inviteToken.isEmpty()) {
            errorText = tr("游客仅支持通过房主邀请链接加入，无法使用 6 位邀请码", "Guests must join with a host invite link")
            return
        }
        busyFlag = true
        errorText = ""
        try {
            validateServerUrl(base)
            cleanupSession(stopGuestPlayback = false)
            lanDiscovery.stop()
            val effectiveNick = nickname.trim().ifBlank {
                desk.session.displayName.trim().ifBlank {
                    sub?.user ?: tr("游客", "Guest")
                }
            }
            val authSub = resolveAuthorizedSubsonic(base)
            val body = buildJsonObject {
                if (parsed.inviteToken.isNotEmpty()) put("inviteToken", parsed.inviteToken)
                else put("inviteCode", parsed.inviteCode)
                put("nickname", effectiveNick)
                if (authSub != null) {
                    val auth = authSub.authPayload()
                    put("auth", buildJsonObject {
                        put("username", auth.username)
                        put("token", auth.token)
                        put("salt", auth.salt)
                        put("version", auth.version)
                        put("client", auth.client)
                    })
                }
            }
            val resp = postJson("$base/api/rooms/join", body, bearer = null)
            activeRoomMode = "public"
            activeLanAddress = ""
            applyJoinResponse(base, resp)
            statusText = tr("已加入公网房间", "Joined public room")
        } catch (ex: Exception) {
            DiagLogger.warn("TogetherRemote", "Join room failed: ${ex.javaClass.simpleName}")
            errorText = ex.message ?: tr("加入房间失败", "Failed to join room")
        } finally {
            busyFlag = false
        }
    }

    private fun joinLanRoom(parsed: ParsedInvite, nickname: String, rawLanAddress: String) {
        val candidateBases = mutableListOf<String>()
        if (parsed.baseUrl.isNotBlank()) {
            candidateBases.add(parsed.baseUrl)
        } else if (rawLanAddress.isNotBlank()) {
            candidateBases.add(normalizeLanAddressUrl(rawLanAddress))
        } else {
            lanDiscovery.listRooms().forEach { candidateBases.add(it.baseUrl) }
        }

        if (candidateBases.isEmpty()) {
            errorText = tr("请选择附近房间、输入房主局域网地址，或粘贴局域网邀请链接", "Select a nearby room, enter host LAN address, or paste a LAN invite link")
            return
        }
        if (parsed.inviteToken.isEmpty() && parsed.inviteCode.isEmpty()) {
            errorText = tr("请输入 6 位邀请码或粘贴完整邀请链接", "Enter a 6-character invite code or paste an invite link")
            return
        }

        val sub = activeSubsonic()
        busyFlag = true
        errorText = ""
        try {
            cleanupSession(stopGuestPlayback = false)
            val effectiveNick = nickname.trim().ifBlank {
                desk.session.displayName.trim().ifBlank {
                    sub?.user ?: tr("局域网成员", "LAN Member")
                }
            }
            // Never transmit replayable Subsonic credentials over plaintext LAN HTTP.
            val body = buildJsonObject {
                if (parsed.inviteToken.isNotEmpty()) put("inviteToken", parsed.inviteToken)
                else put("inviteCode", parsed.inviteCode)
                put("nickname", effectiveNick)
            }

            var lastError: Exception? = null
            var joinedBase = ""
            var joinedResp: JsonObject? = null
            for (base in candidateBases.distinct()) {
                try {
                    validateServerUrl(base)
                    joinedResp = postJson("$base/api/rooms/join", body, bearer = null)
                    joinedBase = base
                    break
                } catch (ex: Exception) {
                    lastError = ex
                }
            }
            if (joinedResp == null || joinedBase.isBlank()) {
                throw lastError ?: IllegalStateException(tr("无法连接到局域网房主", "Unable to reach LAN host"))
            }
            lanDiscovery.stop()
            activeRoomMode = "lan"
            val uri = runCatching { URI(joinedBase) }.getOrNull()
            activeLanAddress = if (uri != null && !uri.host.isNullOrBlank()) {
                if (uri.port > 0) "${uri.host}:${uri.port}" else uri.host
            } else ""
            applyJoinResponse(joinedBase, joinedResp)
            statusText = tr("已通过局域网直连加入房间", "Joined room via LAN Direct")
        } catch (ex: Exception) {
            DiagLogger.warn("TogetherRemote", "Join LAN room failed: ${ex.javaClass.simpleName}")
            errorText = ex.message ?: tr("加入局域网房间失败", "Failed to join LAN room")
        } finally {
            busyFlag = false
        }
    }

    fun leaveRoom() {
        val base = activeBaseUrl
        val tok = sessionToken
        val roomId = currentRoomId()
        if (base.isNotEmpty() && tok.isNotEmpty() && roomId.isNotEmpty()) {
            runCatching { postJson("$base/api/rooms/$roomId/leave", buildJsonObject {}, bearer = tok) }
        }
        cleanupSession(stopGuestPlayback = true)
        statusText = tr("已退出房间", "Left room")
        errorText = ""
    }

    fun dissolveRoom() {
        val base = activeBaseUrl
        val tok = sessionToken
        val roomId = currentRoomId()
        if (base.isNotEmpty() && tok.isNotEmpty() && roomId.isNotEmpty()) {
            runCatching { deleteReq("$base/api/rooms/$roomId", bearer = tok) }
        }
        cleanupSession(stopGuestPlayback = true)
        statusText = tr("房间已解散", "Room dissolved")
        errorText = ""
    }

    fun resetInvite() {
        val (base, tok, roomId) = requireSession() ?: return
        try {
            postJson("$base/api/rooms/$roomId/invite/reset", buildJsonObject {}, bearer = tok)
            refreshSnapshotFromRest()
            statusText = tr("已重置邀请码与邀请链接，旧链接立即失效", "Invite reset; old link invalidated")
            errorText = ""
        } catch (ex: Exception) {
            errorText = ex.message ?: tr("重置邀请失败", "Failed to reset invite")
        }
    }

    fun updatePermissions(preset: String?, memberPerms: JsonObject?, guestPerms: JsonObject?) {
        val (base, tok, roomId) = requireSession() ?: return
        try {
            val body = buildJsonObject {
                if (!preset.isNullOrBlank()) put("preset", preset)
                if (memberPerms != null) put("member", memberPerms)
                if (guestPerms != null) put("guest", guestPerms)
            }
            val updated = putJson("$base/api/rooms/$roomId/permissions", body, bearer = tok)
            applySnapshot(updated)
            statusText = tr("权限已更新", "Permissions updated")
            errorText = ""
        } catch (ex: Exception) {
            errorText = ex.message ?: tr("更新权限失败", "Failed to update permissions")
        }
    }

    fun kickMember(memberId: String) {
        val (base, tok, roomId) = requireSession() ?: return
        try {
            postJson("$base/api/rooms/$roomId/kick", buildJsonObject { put("memberId", memberId) }, bearer = tok)
            refreshSnapshotFromRest()
            statusText = tr("已移出成员", "Member removed")
            errorText = ""
        } catch (ex: Exception) {
            errorText = ex.message ?: tr("踢出成员失败", "Failed to kick member")
        }
    }

    fun transferHost(memberId: String) {
        val (base, tok, roomId) = requireSession() ?: return
        try {
            postJson("$base/api/rooms/$roomId/transfer-host", buildJsonObject { put("memberId", memberId) }, bearer = tok)
            refreshSnapshotFromRest()
            statusText = tr("房主已转交", "Host transferred")
            errorText = ""
        } catch (ex: Exception) {
            errorText = ex.message ?: tr("转交房主失败", "Failed to transfer host")
        }
    }

    fun controlPlayback(action: String, positionMs: Long? = null, index: Int? = null) {
        val (base, tok, roomId) = requireSession() ?: return
        val normalized = when (action.lowercase()) {
            "previous" -> "prev"
            "toggle" -> {
                val isPlaying = snapshot?.get("playback")?.jsonObject?.get("playing")?.jsonPrimitive?.booleanOrNull ?: desk.playing
                if (isPlaying) "pause" else "play"
            }
            else -> action.lowercase()
        }
        try {
            val body = buildJsonObject {
                put("action", normalized)
                if (positionMs != null) put("positionMs", positionMs.coerceAtLeast(0L))
                if (index != null) put("index", index)
            }
            val updated = postJson("$base/api/rooms/$roomId/playback", body, bearer = tok)
            applySnapshot(updated)
            errorText = ""
        } catch (ex: Exception) {
            errorText = ex.message ?: tr("播放控制失败", "Playback control failed")
            desk.notify(errorText)
        }
    }

    fun addTrack(track: Track, playNow: Boolean = false) {
        val (base, tok, roomId) = requireSession() ?: return
        if (currentSelfRole() == "guest") {
            errorText = tr("游客无法添加歌曲", "Guests cannot add tracks")
            return
        }
        val isLocal = track.source.isBlank() && track.streamUrl.isBlank()
        if (isLocal && activeRoomMode != "lan") {
            errorText = tr("公网房间仅支持添加服务器曲库中的歌曲", "Public rooms only support server library tracks")
            return
        }
        if (!isLocal && (track.source.isBlank() || track.id.isBlank())) {
            errorText = tr("仅支持添加曲库中的歌曲", "Only library tracks can be added")
            return
        }
        try {
            val body = buildJsonObject {
                if (activeRoomMode == "lan") {
                    put("sourceType", if (isLocal) "local_track" else "subsonic_track")
                }
                if (isLocal) {
                    put("localTrackKey", track.key)
                } else {
                    put("subsonicId", track.id)
                    put("coverArtId", track.coverId.ifBlank { track.id })
                }
                put("title", track.title)
                put("artist", track.artist)
                put("album", track.album)
                put("durationMs", track.durationMs.coerceAtLeast(0L))
                put("playNow", playNow)
            }
            postJson("$base/api/rooms/$roomId/tracks", body, bearer = tok)
            refreshSnapshotFromRest()
            statusText = tr("已添加到房间队列", "Added to room queue")
            errorText = ""
        } catch (ex: Exception) {
            errorText = ex.message ?: tr("添加歌曲失败", "Failed to add track")
        }
    }

    fun removeTrack(index: Int) {
        val (base, tok, roomId) = requireSession() ?: return
        try {
            deleteReq("$base/api/rooms/$roomId/tracks/$index", bearer = tok)
            refreshSnapshotFromRest()
            errorText = ""
        } catch (ex: Exception) {
            errorText = ex.message ?: tr("移除曲目失败", "Failed to remove track")
        }
    }

    fun switchRadio(sourceType: String, title: String, subsonicId: String, coverArtId: String, publicStreamUrl: String) {
        val (base, tok, roomId) = requireSession() ?: return
        if (currentSelfRole() == "guest") {
            errorText = tr("游客无法切换电台", "Guests cannot switch radio")
            return
        }
        try {
            val body = buildJsonObject {
                put("sourceType", sourceType)
                put("title", title.trim())
                if (subsonicId.isNotBlank()) put("subsonicId", subsonicId.trim())
                if (coverArtId.isNotBlank()) put("coverArtId", coverArtId.trim())
                if (publicStreamUrl.isNotBlank()) put("publicStreamUrl", publicStreamUrl.trim())
            }
            postJson("$base/api/rooms/$roomId/radio", body, bearer = tok)
            refreshSnapshotFromRest()
            statusText = tr("已切换电台：$title", "Switched radio: $title")
            errorText = ""
        } catch (ex: Exception) {
            errorText = ex.message ?: tr("切换电台失败", "Failed to switch radio")
        }
    }

    fun sendReaction(text: String) {
        val clean = text.trim()
        if (clean.isEmpty() || !inRoom) return
        val ws = activeWs
        if (ws == null) {
            errorText = tr("实时连接未就绪，请稍候重试", "Realtime connection not ready")
            return
        }
        val payload = buildJsonObject {
            put("type", "reaction")
            put("text", clean)
        }.toString()
        ws.sendText(payload, true).whenComplete { _, err ->
            if (err != null) {
                DiagLogger.warn("TogetherRemote", "Failed to send reaction: ${err.javaClass.simpleName}")
            }
        }
    }

    fun searchOwnTracks(query: String, limit: Int = 50): JsonArray {
        val sub = activeSubsonic()
        val q = query.trim().lowercase()
        val pool = mutableListOf<Track>()
        if (sub != null) {
            pool.addAll(desk.remoteTracks().filter { it.source == sub.source && it.streamUrl.isEmpty() })
        }
        if (activeRoomMode == "lan") {
            pool.addAll(desk.library.filter { it.source.isBlank() && it.streamUrl.isBlank() })
        }
        val tracks = pool
            .distinctBy { it.key }
            .filter {
                q.isEmpty() ||
                    it.title.lowercase().contains(q) ||
                    it.artist.lowercase().contains(q) ||
                    it.album.lowercase().contains(q)
            }
            .take(limit.coerceIn(1, 100))
        return buildJsonArray {
            tracks.forEach { t ->
                add(buildJsonObject {
                    put("key", t.key)
                    put("id", t.id)
                    put("title", t.title)
                    put("artist", t.artist)
                    put("album", t.album)
                    put("durationMs", t.durationMs)
                    put("coverId", t.coverId)
                })
            }
        }
    }

    fun fetchServerRadios(): JsonArray {
        val sub = activeSubsonic() ?: return buildJsonArray {}
        val list = runCatching { sub.radios() }.getOrElse { ex ->
            DiagLogger.warn("TogetherRemote", "Fetch server radios failed: ${ex.javaClass.simpleName}")
            emptyList()
        }
        return buildJsonArray {
            list.forEach { item ->
                add(buildJsonObject {
                    put("id", item.id)
                    put("title", item.name)
                    put("subtitle", item.subtitle)
                    put("streamUrl", item.streamUrl)
                    put("coverId", item.coverId)
                })
            }
        }
    }

    fun fetchClientRadios(): JsonArray {
        return buildJsonArray {
            desk.session.stations.forEach { st ->
                add(buildJsonObject {
                    put("id", st.id)
                    put("title", st.title)
                    put("subtitle", st.artist.ifBlank { st.album })
                    put("streamUrl", st.streamUrl)
                    put("artworkUrl", st.artworkUrl)
                })
            }
        }
    }

    fun stateJson(req: Int): String {
        val sub = activeSubsonic()
        val snap = snapshot
        val localIp = lanAddresses().firstOrNull()?.host.orEmpty()
        val nearby = if (inRoom) emptyList() else lanDiscovery.listRooms()
        return buildJsonObject {
            put("type", "together")
            put("req", req)
            put("inRoom", inRoom)
            put("roomMode", if (inRoom) activeRoomMode else "")
            put("serverUrl", configuredServerUrl())
            put("activeServerUrl", activeBaseUrl)
            put("localLanAddress", localIp)
            put("activeLanAddress", if (inRoom) activeLanAddress else "")
            put("discovering", lanDiscovery.active)
            put("discoveredLanRooms", buildJsonArray {
                nearby.forEach { r ->
                    add(buildJsonObject {
                        put("roomId", r.roomId)
                        put("name", r.name)
                        put("hostName", r.hostName)
                        put("host", r.host)
                        put("port", r.port)
                        put("address", r.address)
                        put("memberCount", r.memberCount)
                        put("maxMembers", r.maxMembers)
                        put("preset", r.preset)
                    })
                }
            })
            put("loggedIn", sub != null)
            put("serverUsername", sub?.user.orEmpty())
            put("syncStatus", syncStatus)
            put("rttMs", rttMs.get())
            put("status", statusText)
            put("error", errorText)
            put("busy", busyFlag)
            put("room", snap ?: JsonNull)
            put("reactions", buildJsonArray {
                reactions.forEach { add(it) }
            })
        }.toString()
    }

    /**
     * Fetches guest cover art bytes from the signed `together-server` proxy URL when the
     * requested track matches the active guest synchronized track. Never logs the URL.
     */
    fun fetchGuestCoverIfMatching(trackKey: String): ByteArray? {
        if (trackKey.isBlank() || trackKey != guestTrackKey) return null
        val url = resolveFullUrl(guestCoverUrl)
        if (url.isBlank()) return null
        return try {
            val req = HttpRequest.newBuilder(URI(url))
                .timeout(Duration.ofSeconds(10))
                .GET()
                .build()
            val resp = http.send(req, limitedBytes(4 * 1024 * 1024))
            if (resp.statusCode() in 200..299 && resp.body().isNotEmpty()) resp.body() else null
        } catch (ex: Exception) {
            DiagLogger.warnThrottled("together-guest-cover", "TogetherRemote", "Fetch guest cover failed: ${ex.javaClass.simpleName}")
            null
        }
    }

    /**
     * Fetches guest lyrics from the signed `together-server` proxy URL when the requested
     * track matches the active guest synchronized track. Never logs the URL.
     */
    fun fetchGuestLyricsIfMatching(trackKey: String): List<Cue>? {
        if (trackKey.isBlank() || trackKey != guestTrackKey) return null
        val url = resolveFullUrl(guestLyricsUrl)
        if (url.isBlank()) return emptyList()
        return try {
            val req = HttpRequest.newBuilder(URI(url))
                .timeout(Duration.ofSeconds(10))
                .GET()
                .build()
            val resp = http.send(req, limitedText(2 * 1024 * 1024))
            if (resp.statusCode() !in 200..299) return emptyList()
            parseSubsonicLyricsJson(resp.body())
        } catch (ex: Exception) {
            DiagLogger.warnThrottled("together-guest-lyrics", "TogetherRemote", "Fetch guest lyrics failed: ${ex.javaClass.simpleName}")
            emptyList()
        }
    }

    private fun parseSubsonicLyricsJson(raw: String): List<Cue> {
        val root = runCatching { json.parseToJsonElement(raw).jsonObject }.getOrNull() ?: return emptyList()
        val subResp = root["subsonic-response"]?.jsonObject ?: root
        val structured = subResp["lyricsList"]?.jsonObject?.get("structuredLyrics")?.jsonArray.orEmpty()
        for (el in structured) {
            val entry = runCatching { el.jsonObject }.getOrNull() ?: continue
            val lines = entry["line"]?.jsonArray.orEmpty()
            val synced = entry["synced"]?.jsonPrimitive?.booleanOrNull
                ?: entry["synced"]?.jsonPrimitive?.contentOrNull.equals("true", ignoreCase = true)
            if (synced) {
                val offset = entry["offset"]?.jsonPrimitive?.longOrNull ?: 0L
                val parsed = lines.mapNotNull { lineEl ->
                    val obj = runCatching { lineEl.jsonObject }.getOrNull() ?: return@mapNotNull null
                    val start = obj["start"]?.jsonPrimitive?.longOrNull ?: return@mapNotNull null
                    val text = obj["value"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    if (text.isBlank()) null else Cue((start + offset).coerceAtLeast(0L), repairMojibake(text))
                }.sortedBy { it.at }
                if (parsed.isNotEmpty()) return parsed
            } else {
                val plain = lines.mapNotNull { runCatching { it.jsonObject["value"]?.jsonPrimitive?.contentOrNull }.getOrNull() }
                    .joinToString("\n")
                val parsed = parseLrc(repairMojibake(plain))
                if (parsed.isNotEmpty()) return parsed
            }
        }
        val legacy = subResp["lyrics"]?.jsonObject?.get("value")?.jsonPrimitive?.contentOrNull.orEmpty()
        return if (legacy.isNotBlank()) parseLrc(repairMojibake(legacy)) else emptyList()
    }

    private fun applyJoinResponse(base: String, resp: JsonObject) {
        val tok = resp["sessionToken"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val snap = resp["snapshot"]?.jsonObject
        require(tok.isNotBlank() && snap != null) { tr("服务端返回了无效的会话信息", "Invalid room session response") }
        synchronized(stateLock) {
            activeBaseUrl = base
            sessionToken = tok
            snapshot = snap
            reactions.clear()
            appliedTrackKey = ""
            appliedTrackGen = -1L
            syncStatus = "buffering"
        }
        schedulePlaybackSync(snap)
        startWebSocketLoop()
    }

    private fun applySnapshot(snap: JsonObject) {
        synchronized(stateLock) {
            snapshot = snap
        }
        schedulePlaybackSync(snap)
    }

    private fun startWebSocketLoop() {
        val gen = wsGeneration.incrementAndGet()
        wsJob?.cancel()
        pingJob?.cancel()
        wsJob = scope.launch(Dispatchers.IO) {
            var backoffMs = 1000L
            while (isActive && wsGeneration.get() == gen && sessionToken.isNotBlank()) {
                val base = activeBaseUrl
                val tok = sessionToken
                if (base.isBlank() || tok.isBlank()) break
                try {
                    val wsUri = buildWsUri(base)
                    val closedFuture = CompletableFuture<String>()
                    val listener = object : WebSocket.Listener {
                        private val buf = StringBuilder()
                        override fun onOpen(webSocket: WebSocket) {
                            webSocket.request(1)
                        }

                        override fun onText(webSocket: WebSocket, data: CharSequence, last: Boolean): CompletionStage<*>? {
                            buf.append(data)
                            if (last) {
                                val full = buf.toString()
                                buf.setLength(0)
                                handleWsMessage(full)
                            }
                            webSocket.request(1)
                            return null
                        }

                        override fun onClose(webSocket: WebSocket, statusCode: Int, reason: String): CompletionStage<*>? {
                            closedFuture.complete("closed:$statusCode")
                            return null
                        }

                        override fun onError(webSocket: WebSocket, error: Throwable) {
                            closedFuture.completeExceptionally(error)
                        }
                    }

                    val ws = http.newWebSocketBuilder()
                        .connectTimeout(Duration.ofSeconds(10))
                        .header("Authorization", "Bearer $tok")
                        .buildAsync(wsUri, listener)
                        .join()

                    if (wsGeneration.get() != gen) {
                        runCatching { ws.sendClose(WebSocket.NORMAL_CLOSURE, "superseded") }
                        break
                    }
                    activeWs = ws
                    backoffMs = 1000L
                    syncStatus = "synced"
                    startHeartbeat(gen, ws)

                    // On reconnect, ensure latest room snapshot is applied.
                    runCatching { refreshSnapshotFromRest() }

                    try {
                        closedFuture.join()
                    } catch (_: Exception) {
                        // Handled by reconnect loop below.
                    } finally {
                        pingJob?.cancel()
                        if (activeWs === ws) activeWs = null
                    }
                } catch (ex: CancellationException) {
                    throw ex
                } catch (ex: Exception) {
                    DiagLogger.warn("TogetherRemote", "WebSocket connection interrupted: ${ex.javaClass.simpleName}")
                }

                if (!isActive || wsGeneration.get() != gen || sessionToken.isBlank()) break
                syncStatus = "reconnecting"
                delay(backoffMs)
                backoffMs = (backoffMs * 2).coerceAtMost(15000L)
            }
        }
    }

    private fun startHeartbeat(gen: Int, ws: WebSocket) {
        pingJob?.cancel()
        pingJob = scope.launch(Dispatchers.IO) {
            while (isActive && wsGeneration.get() == gen && activeWs === ws) {
                val now = System.currentTimeMillis()
                val ping = buildJsonObject {
                    put("type", "ping")
                    put("clientSentMs", now)
                }.toString()
                runCatching { ws.sendText(ping, true) }
                // Periodic drift check while playing
                snapshot?.let { schedulePlaybackSync(it) }
                delay(5000L)
            }
        }
    }

    private fun handleWsMessage(raw: String) {
        val msg = runCatching { json.parseToJsonElement(raw).jsonObject }.getOrNull() ?: return
        when (msg["type"]?.jsonPrimitive?.contentOrNull.orEmpty()) {
            "pong" -> {
                val sent = msg["clientSentMs"]?.jsonPrimitive?.longOrNull ?: return
                val serverNow = msg["serverNowMs"]?.jsonPrimitive?.longOrNull ?: return
                val now = System.currentTimeMillis()
                val rtt = (now - sent).coerceAtLeast(1L)
                rttMs.set(rtt)
                clockOffsetMs.set(serverNow - (sent + rtt / 2L))
                syncStatus = "synced"
            }
            "room_state" -> {
                val snap = msg["snapshot"]?.jsonObject ?: return
                applySnapshot(snap)
            }
            "reaction" -> {
                val item = buildJsonObject {
                    put("fromName", msg["from"]?.jsonObject?.get("nickname")?.jsonPrimitive?.contentOrNull.orEmpty())
                    put("fromRole", msg["from"]?.jsonObject?.get("role")?.jsonPrimitive?.contentOrNull.orEmpty())
                    put("text", msg["text"]?.jsonPrimitive?.contentOrNull.orEmpty())
                    put("serverNowMs", msg["serverNowMs"]?.jsonPrimitive?.longOrNull ?: System.currentTimeMillis())
                }
                reactions.add(item)
                while (reactions.size > 50) {
                    reactions.removeAt(0)
                }
            }
            "error" -> {
                val message = msg["message"]?.jsonPrimitive?.contentOrNull.orEmpty()
                if (message.isNotBlank()) {
                    errorText = message
                    desk.notify(message)
                }
            }
            "closed" -> {
                val reason = msg["message"]?.jsonPrimitive?.contentOrNull.orEmpty()
                cleanupSession(stopGuestPlayback = true)
                statusText = when (reason) {
                    "kicked" -> tr("你已被房主移出房间", "You were removed from the room")
                    "room_dissolved" -> tr("房间已解散", "Room was dissolved")
                    else -> tr("已断开房间连接", "Disconnected from room")
                }
                desk.notify(statusText)
            }
        }
    }

    private fun schedulePlaybackSync(snap: JsonObject) {
        syncJob?.cancel()
        syncJob = scope.launch(Dispatchers.IO) {
            syncMutex.withLock {
                applyPlaybackSyncLocked(snap)
            }
        }
    }

    private fun applyPlaybackSyncLocked(snap: JsonObject) {
        if (sessionToken.isBlank()) return
        val pb = snap["playback"]?.jsonObject ?: return
        val playing = pb["playing"]?.jsonPrimitive?.booleanOrNull ?: false
        val posMs = pb["positionMs"]?.jsonPrimitive?.longOrNull ?: 0L
        val updatedAtMs = pb["updatedAtMs"]?.jsonPrimitive?.longOrNull ?: 0L
        val trackGen = pb["trackGeneration"]?.jsonPrimitive?.longOrNull ?: 0L
        val curTrackObj = pb["currentTrack"]?.takeIf { it !is JsonNull }?.jsonObject

        if (curTrackObj == null) {
            guestTrackKey = ""
            guestCoverUrl = ""
            guestLyricsUrl = ""
            if (desk.playing && appliedTrackKey.isNotEmpty()) {
                desk.toggle()
            }
            appliedTrackKey = ""
            appliedTrackGen = trackGen
            syncStatus = "synced"
            return
        }

        val sourceType = curTrackObj["sourceType"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val trackId = curTrackObj["id"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val title = curTrackObj["title"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val artist = curTrackObj["artist"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val album = curTrackObj["album"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val durationMs = curTrackObj["durationMs"]?.jsonPrimitive?.longOrNull ?: 0L
        val selfRole = snap["self"]?.jsonObject?.get("role")?.jsonPrimitive?.contentOrNull.orEmpty()

        val desiredTrack: Track? = when (sourceType) {
            "public_radio" -> {
                val rawStreamUrl = curTrackObj["publicStreamUrl"]?.jsonPrimitive?.contentOrNull.orEmpty()
                val safeStreamUrl = if (rawStreamUrl.isBlank()) null
                else runCatching { aurora.features.plugins.PluginSecurity.validateUrl(rawStreamUrl).toASCIIString() }.getOrNull()
                if (safeStreamUrl.isNullOrBlank()) null
                else Track(
                    id = "together:radio:$trackId:$trackGen",
                    title = title.ifBlank { tr("网络电台", "Internet Radio") },
                    artist = artist.ifBlank { tr("一起听电台", "Together Radio") },
                    source = "together:radio",
                    streamUrl = safeStreamUrl,
                    durationMs = 0L,
                )
            }
            "local_track" -> {
                val localKey = curTrackObj["localTrackKey"]?.jsonPrimitive?.contentOrNull.orEmpty()
                val hostId = snap["hostMemberId"]?.jsonPrimitive?.contentOrNull.orEmpty()
                val selfId = snap["self"]?.jsonObject?.get("id")?.jsonPrimitive?.contentOrNull.orEmpty()
                val isCreatorHost = lanServer != null && (selfRole == "host" || (hostId.isNotBlank() && hostId == selfId))
                if (isCreatorHost && localKey.isNotBlank()) {
                    (desk.library + desk.session.queue).firstOrNull { it.key == localKey }
                } else {
                    val streamUrl = resolveFullUrl(curTrackObj["guestStreamUrl"]?.jsonPrimitive?.contentOrNull.orEmpty())
                    val coverUrl = resolveFullUrl(curTrackObj["guestCoverUrl"]?.jsonPrimitive?.contentOrNull.orEmpty())
                    val lyricsUrl = resolveFullUrl(curTrackObj["guestLyricsUrl"]?.jsonPrimitive?.contentOrNull.orEmpty())
                    if (streamUrl.isBlank()) null
                    else Track(
                        id = "together:guest:$trackId:$trackGen",
                        title = title,
                        artist = artist,
                        album = album,
                        source = "together:guest",
                        streamUrl = streamUrl,
                        artworkUrl = coverUrl,
                        durationMs = durationMs,
                    ).also { t ->
                        guestTrackKey = t.key
                        guestCoverUrl = coverUrl
                        guestLyricsUrl = lyricsUrl
                    }
                }
            }
            "subsonic_track", "subsonic_radio" -> {
                if (selfRole != "guest") {
                    val sub = activeSubsonic()
                    val subId = curTrackObj["subsonicId"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    val coverId = curTrackObj["coverArtId"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank { subId }
                    if (sub != null && subId.isNotBlank()) {
                        Track(
                            id = subId,
                            title = title,
                            artist = artist,
                            album = album,
                            source = sub.source,
                            coverId = coverId,
                            durationMs = durationMs,
                        )
                    } else null
                } else {
                    val streamUrl = resolveFullUrl(curTrackObj["guestStreamUrl"]?.jsonPrimitive?.contentOrNull.orEmpty())
                    val coverUrl = resolveFullUrl(curTrackObj["guestCoverUrl"]?.jsonPrimitive?.contentOrNull.orEmpty())
                    val lyricsUrl = resolveFullUrl(curTrackObj["guestLyricsUrl"]?.jsonPrimitive?.contentOrNull.orEmpty())
                    if (streamUrl.isBlank()) null
                    else Track(
                        id = "together:guest:$trackId:$trackGen",
                        title = title,
                        artist = artist,
                        album = album,
                        source = "together:guest",
                        streamUrl = streamUrl,
                        artworkUrl = coverUrl,
                        durationMs = durationMs,
                    ).also { t ->
                        guestTrackKey = t.key
                        guestCoverUrl = coverUrl
                        guestLyricsUrl = lyricsUrl
                    }
                }
            }
            else -> null
        }

        if (desiredTrack == null) {
            errorText = tr("当前曲目无法加载，等待房主切歌", "Current track unavailable; waiting for next track")
            return
        }

        val nowServerMs = System.currentTimeMillis() + clockOffsetMs.get()
        val expectedPosMs = if (playing && updatedAtMs > 0L) {
            val rawPos = posMs + (nowServerMs - updatedAtMs).coerceAtLeast(0L)
            if (durationMs > 0L) rawPos.coerceIn(0L, durationMs) else rawPos.coerceAtLeast(0L)
        } else {
            posMs.coerceAtLeast(0L)
        }

        val isSeekableTrack = sourceType == "subsonic_track" || sourceType == "local_track"
        val trackChanged = appliedTrackGen != trackGen || appliedTrackKey != desiredTrack.key || desk.track?.key != desiredTrack.key
        if (trackChanged) {
            if (selfRole != "guest" && sourceType != "local_track") {
                guestTrackKey = ""
                guestCoverUrl = ""
                guestLyricsUrl = ""
            }
            syncStatus = "buffering"
            appliedTrackKey = desiredTrack.key
            appliedTrackGen = trackGen
            desk.playTracks(listOf(desiredTrack), 0)
            if (isSeekableTrack && expectedPosMs > 1200L) {
                lastSeekAtMs = System.currentTimeMillis()
                desk.seek(expectedPosMs, desiredTrack.key)
            }
            if (!playing && desk.playing) {
                desk.toggle()
            }
            syncStatus = "synced"
            return
        }

        if (playing != desk.playing) {
            desk.toggle()
        }

        // Drift alignment: if > 0.8s off on seekable tracks, gently seek to align.
        if (isSeekableTrack && playing && desk.seekable) {
            val drift = abs(desk.position - expectedPosMs)
            val now = System.currentTimeMillis()
            if (drift > 800L && now - lastSeekAtMs > 1500L) {
                lastSeekAtMs = now
                desk.seek(expectedPosMs, desiredTrack.key)
            }
        }
        syncStatus = "synced"
    }

    private fun refreshSnapshotFromRest() {
        val (base, tok, roomId) = requireSession() ?: return
        val snap = getJson("$base/api/rooms/$roomId", bearer = tok)
        applySnapshot(snap)
    }

    private fun cleanupSession(stopGuestPlayback: Boolean) {
        wsGeneration.incrementAndGet()
        pingJob?.cancel()
        pingJob = null
        wsJob?.cancel()
        wsJob = null
        syncJob?.cancel()
        syncJob = null
        val ws = activeWs
        activeWs = null
        if (ws != null) {
            runCatching { ws.sendClose(WebSocket.NORMAL_CLOSURE, "leave") }
            runCatching { ws.abort() }
        }
        val srv = lanServer
        lanServer = null
        if (srv != null) {
            runCatching { srv.stop() }
        }
        val wasGuestTrack = guestTrackKey.isNotEmpty() && desk.track?.key == guestTrackKey
        synchronized(stateLock) {
            sessionToken = ""
            activeBaseUrl = ""
            activeRoomMode = ""
            activeLanAddress = ""
            snapshot = null
            appliedTrackKey = ""
            appliedTrackGen = -1L
            guestTrackKey = ""
            guestCoverUrl = ""
            guestLyricsUrl = ""
            reactions.clear()
            rttMs.set(-1L)
            clockOffsetMs.set(0L)
            syncStatus = "idle"
        }
        if (stopGuestPlayback && wasGuestTrack) {
            runCatching { desk.clearQueue() }
        }
    }

    private fun currentRoomId(): String =
        snapshot?.get("roomId")?.jsonPrimitive?.contentOrNull.orEmpty()

    private fun currentSelfRole(): String =
        snapshot?.get("self")?.jsonObject?.get("role")?.jsonPrimitive?.contentOrNull.orEmpty()

    private fun requireSession(): Triple<String, String, String>? {
        val base = activeBaseUrl
        val tok = sessionToken
        val roomId = currentRoomId()
        if (base.isBlank() || tok.isBlank() || roomId.isBlank()) return null
        return Triple(base, tok, roomId)
    }

    private fun effectivePort(uri: URI): Int = when {
        uri.port > 0 -> uri.port
        uri.scheme.equals("https", ignoreCase = true) -> 443
        uri.scheme.equals("http", ignoreCase = true) -> 80
        else -> -1
    }

    private fun resolveFullUrl(raw: String): String {
        val trimmed = raw.trim()
        if (trimmed.isEmpty() || trimmed.any { it.isISOControl() }) return ""
        val baseUri = try {
            URI(activeBaseUrl)
        } catch (ex: Exception) {
            DiagLogger.warnThrottled("together-base-uri", "TogetherRemote", "Invalid activeBaseUrl: ${ex.javaClass.simpleName}")
            return ""
        }
        val baseScheme = baseUri.scheme?.lowercase().orEmpty()
        val baseHost = baseUri.host?.trim().orEmpty()
        if (baseScheme !in setOf("http", "https") || baseHost.isEmpty()) return ""
        val resolved = try {
            if (trimmed.startsWith("http://", ignoreCase = true) || trimmed.startsWith("https://", ignoreCase = true)) {
                URI(trimmed)
            } else {
                val origin = buildString {
                    append(baseScheme).append("://").append(baseUri.rawAuthority)
                }
                val candidate = if (trimmed.startsWith("/")) origin + trimmed else "$activeBaseUrl/$trimmed"
                URI(candidate)
            }
        } catch (ex: Exception) {
            DiagLogger.warnThrottled("together-resolve-url", "TogetherRemote", "Rejected malformed room media URL: ${ex.javaClass.simpleName}")
            return ""
        }
        val resScheme = resolved.scheme?.lowercase().orEmpty()
        val resHost = resolved.host?.trim().orEmpty()
        val sameOrigin = resScheme == baseScheme &&
            resHost.equals(baseHost, ignoreCase = true) &&
            effectivePort(resolved) == effectivePort(baseUri) &&
            resolved.userInfo == null
        if (!sameOrigin) {
            DiagLogger.warnThrottled("together-ssrf-block", "TogetherRemote", "Blocked cross-origin or unsafe room media URL")
            return ""
        }
        return resolved.toASCIIString()
    }

    private fun buildWsUri(baseUrl: String): URI {
        val uri = URI(baseUrl)
        val wsScheme = if (uri.scheme.equals("https", ignoreCase = true)) "wss" else "ws"
        val portPart = if (uri.port > 0) ":${uri.port}" else ""
        val pathPart = uri.rawPath.orEmpty().trimEnd('/')
        return URI("$wsScheme://${uri.host}$portPart$pathPart/ws")
    }

    private fun getJson(url: String, bearer: String?): JsonObject {
        val builder = HttpRequest.newBuilder(URI(url))
            .timeout(Duration.ofSeconds(12))
            .GET()
        if (!bearer.isNullOrBlank()) builder.header("Authorization", "Bearer $bearer")
        return executeJson(builder.build())
    }

    private fun postJson(url: String, body: JsonObject, bearer: String?): JsonObject {
        val builder = HttpRequest.newBuilder(URI(url))
            .timeout(Duration.ofSeconds(12))
            .header("Content-Type", "application/json; charset=utf-8")
            .POST(HttpRequest.BodyPublishers.ofString(body.toString(), StandardCharsets.UTF_8))
        if (!bearer.isNullOrBlank()) builder.header("Authorization", "Bearer $bearer")
        return executeJson(builder.build())
    }

    private fun putJson(url: String, body: JsonObject, bearer: String?): JsonObject {
        val builder = HttpRequest.newBuilder(URI(url))
            .timeout(Duration.ofSeconds(12))
            .header("Content-Type", "application/json; charset=utf-8")
            .PUT(HttpRequest.BodyPublishers.ofString(body.toString(), StandardCharsets.UTF_8))
        if (!bearer.isNullOrBlank()) builder.header("Authorization", "Bearer $bearer")
        return executeJson(builder.build())
    }

    private fun deleteReq(url: String, bearer: String?): JsonObject {
        val builder = HttpRequest.newBuilder(URI(url))
            .timeout(Duration.ofSeconds(12))
            .DELETE()
        if (!bearer.isNullOrBlank()) builder.header("Authorization", "Bearer $bearer")
        return executeJson(builder.build())
    }

    private fun executeJson(req: HttpRequest): JsonObject {
        val resp = http.send(req, limitedText(2 * 1024 * 1024))
        val parsed = runCatching { json.parseToJsonElement(resp.body()).jsonObject }.getOrNull()
        if (resp.statusCode() !in 200..299) {
            val serverMsg = parsed?.get("message")?.jsonPrimitive?.contentOrNull.orEmpty()
            val friendly = when (resp.statusCode()) {
                401 -> serverMsg.ifBlank { tr("邀请码/链接无效或已过期", "Invalid or expired invite") }
                403 -> serverMsg.ifBlank { tr("没有执行此操作的权限", "Permission denied") }
                404 -> serverMsg.ifBlank { tr("房间不存在或已解散", "Room not found or dissolved") }
                409 -> serverMsg.ifBlank { tr("房间人数已满", "Room is full") }
                429 -> tr("尝试过于频繁，请稍后再试", "Too many attempts; please try again later")
                else -> serverMsg.ifBlank { "HTTP ${resp.statusCode()}" }
            }
            throw IllegalStateException(friendly)
        }
        return parsed ?: buildJsonObject {}
    }

    private data class ParsedInvite(
        val baseUrl: String,
        val inviteCode: String,
        val inviteToken: String,
    )

    private fun parseInviteInput(raw: String): ParsedInvite {
        val trimmed = raw.trim()
        if (trimmed.startsWith("http://", ignoreCase = true) || trimmed.startsWith("https://", ignoreCase = true)) {
            val uri = runCatching { URI(trimmed) }.getOrNull()
            if (uri != null && !uri.host.isNullOrBlank()) {
                val token = queryParam(uri.rawQuery.orEmpty(), "token")
                val portPart = if (uri.port > 0) ":${uri.port}" else ""
                val rawPath = uri.rawPath.orEmpty().trimEnd('/')
                val basePath = if (rawPath.endsWith("/join")) rawPath.removeSuffix("/join") else rawPath
                val base = "${uri.scheme.lowercase()}://${uri.host}$portPart$basePath"
                return ParsedInvite(baseUrl = base, inviteCode = "", inviteToken = token)
            }
        }
        val compact = trimmed.replace("-", "").replace(" ", "")
        return if (compact.length == 6 && compact.all { it.isLetterOrDigit() }) {
            ParsedInvite(baseUrl = "", inviteCode = compact.uppercase(), inviteToken = "")
        } else {
            ParsedInvite(baseUrl = "", inviteCode = "", inviteToken = trimmed)
        }
    }

    private fun queryParam(rawQuery: String, key: String): String {
        if (rawQuery.isBlank()) return ""
        for (pair in rawQuery.split('&')) {
            val idx = pair.indexOf('=')
            if (idx <= 0) continue
            val k = pair.substring(0, idx)
            if (k == key) {
                return runCatching { URLDecoder.decode(pair.substring(idx + 1), StandardCharsets.UTF_8) }.getOrDefault("")
            }
        }
        return ""
    }

    private fun normalizeBaseUrl(raw: String): String =
        raw.trim().trimEnd('/')

    private fun normalizeLanAddressUrl(raw: String): String {
        val trimmed = raw.trim().trimEnd('/')
        if (trimmed.startsWith("http://", ignoreCase = true) || trimmed.startsWith("https://", ignoreCase = true)) {
            return trimmed
        }
        return "http://$trimmed"
    }

    private fun isLanOrLocalUrl(url: String): Boolean {
        val host = runCatching { URI(url).host?.lowercase().orEmpty() }.getOrDefault("")
        if (host.isBlank()) return false
        if (host == "localhost" || host == "127.0.0.1" || host == "::1" || host.endsWith(".local")) return true
        val addr = runCatching { java.net.InetAddress.getByName(host) }.getOrNull() ?: return false
        return addr.isLoopbackAddress || addr.isSiteLocalAddress || addr.isLinkLocalAddress
    }

    private fun validateServerUrl(url: String) {
        require(url.none { it.isISOControl() }) {
            tr("请输入有效的 HTTP(S) 服务地址", "Enter a valid HTTP(S) server address")
        }
        val uri = try {
            URI(url)
        } catch (_: Exception) {
            throw IllegalArgumentException(tr("请输入有效的 HTTP(S) 服务地址", "Enter a valid HTTP(S) server address"))
        }
        val scheme = uri.scheme?.lowercase().orEmpty()
        val host = uri.host?.trim().orEmpty()
        require(scheme in setOf("http", "https") && host.isNotEmpty() && uri.userInfo == null) {
            tr("服务地址必须是有效的 HTTP(S) 地址且不含账号信息", "Server address must be a valid HTTP(S) URL without credentials")
        }
        require(scheme == "https" || isPrivateHost(host)) {
            tr("公网服务器必须使用 HTTPS（不允许明文 http://*.local）", "Public servers require HTTPS (cleartext http://*.local is not allowed)")
        }
    }

    companion object {
        private fun portOf(uri: URI): Int = when {
            uri.port > 0 -> uri.port
            uri.scheme.equals("https", ignoreCase = true) -> 443
            uri.scheme.equals("http", ignoreCase = true) -> 80
            else -> -1
        }

        private fun sameOrigin(a: URI, b: URI): Boolean =
            a.scheme.equals(b.scheme, ignoreCase = true) &&
                a.host.equals(b.host, ignoreCase = true) &&
                portOf(a) == portOf(b)

        /**
         * SEC-03 gate: determines whether Subsonic `authPayload()` (`u`/`t`/`s`) may be sent to
         * [targetTogetherUrl].
         * - Strictly forbids cleartext mDNS `.local` hosts (and any non-canonical or cleartext non-private host).
         * - Requires [targetTogetherUrl] to match [configuredTogetherUrl].
         * - Requires same-origin with [subBaseUrl] / [accountAddress] / [accountPublicAddress]
         *   (or [explicitAccountBound] == true).
         * - Requires `https://`, OR cleartext `http://` to a literal private IP that passes H1
         *   LAN identity verification via [lanIdentityVerifier].
         */
        internal fun canAttachSubsonicAuth(
            targetTogetherUrl: String,
            configuredTogetherUrl: String,
            subBaseUrl: String,
            accountAddress: String = "",
            accountPublicAddress: String = "",
            explicitAccountBound: Boolean = false,
            expectedRemoteServerId: String = "",
            lanIdentityVerifier: (lanUrl: String, expectedId: String) -> Boolean = { url, exp ->
                ServerEndpointResolver.verifyLanIdentityForProtocol("subsonic", url, exp, hasPublicFallback = false)
            },
        ): Boolean {
            val cleanTarget = targetTogetherUrl.trim().trimEnd('/')
            val cleanConfigured = configuredTogetherUrl.trim().trimEnd('/')
            if (cleanTarget.isEmpty() || cleanConfigured.isEmpty()) return false
            if (!cleanTarget.equals(cleanConfigured, ignoreCase = true)) return false
            if (cleanTarget.any { it.isISOControl() } || HttpClients.hasRawUserInfoOrNonCanonicalHost(cleanTarget)) {
                return false
            }
            val targetUri = runCatching { URI(cleanTarget) }.getOrNull() ?: return false
            val scheme = targetUri.scheme?.lowercase().orEmpty()
            val host = targetUri.host?.trim()?.lowercase()?.trim('[', ']').orEmpty()
            if (scheme !in setOf("https", "http") || host.isEmpty() || targetUri.userInfo != null) return false

            // Strictly block cleartext http://*.local (mDNS spoofing) and any non-private cleartext host
            if (scheme == "http") {
                if (host.endsWith(".local") || host.endsWith(".lan") || host.endsWith(".home") || host.endsWith(".internal")) {
                    return false
                }
                if (!HttpClients.isPrivateHost(host)) return false
            }

            val candidateOrigins = listOf(subBaseUrl, accountAddress, accountPublicAddress)
                .map { it.trim().trimEnd('/') }
                .filter { it.isNotEmpty() }
                .mapNotNull { runCatching { URI(it) }.getOrNull() }
            if (candidateOrigins.isEmpty()) return false

            val originMatched = explicitAccountBound || candidateOrigins.any { sameOrigin(targetUri, it) }
            if (!originMatched) return false

            if (scheme == "https") {
                return true
            }
            // Cleartext private IP requires H1 LAN verification on the target/Subsonic LAN base
            val lanCheckBase = if (ServerEndpointResolver.isCleartextHttpUrl(subBaseUrl)) subBaseUrl else cleanTarget
            return lanIdentityVerifier(lanCheckBase, expectedRemoteServerId)
        }
    }
}
