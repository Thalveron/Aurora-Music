package aurora.features.together

import kotlinx.coroutines.runBlocking
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.net.SocketTimeoutException
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import kotlin.concurrent.thread
import aurora.core.app.*
import aurora.core.i18n.*
import aurora.core.logging.*
import aurora.core.network.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.plugins.*

internal data class DiscoveredLanRoom(
    val roomId: String,
    val name: String,
    val hostName: String,
    val host: String,
    val port: Int,
    val memberCount: Int,
    val maxMembers: Int,
    val preset: String,
    val lastSeenMs: Long,
) {
    val address: String get() = "$host:$port"
    val baseUrl: String get() = "http://$host:$port"
}

/**
 * Lightweight UDP listener for discovering nearby LAN Direct Listen-Together rooms.
 * Only active while the user is browsing the Together lobby; stops immediately on leave or room entry.
 */
internal class TogetherLanDiscovery {
    companion object {
        const val DISCOVERY_PORT = 47_833
        const val PROTO = "aurora-together-lan-v1"
        private const val TTL_MS = 8_000L
    }

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    private val running = AtomicBoolean(false)
    private val rooms = ConcurrentHashMap<String, DiscoveredLanRoom>()
    @Volatile private var socket: DatagramSocket? = null

    val active: Boolean get() = running.get()

    fun start() {
        if (!running.compareAndSet(false, true)) return
        thread(isDaemon = true, name = "aurora-together-lan-discovery") {
            val sock = runCatching {
                DatagramSocket(null).apply {
                    reuseAddress = true
                    broadcast = true
                    soTimeout = 1000
                    bind(InetSocketAddress(DISCOVERY_PORT))
                }
            }.getOrElse { ex ->
                DiagLogger.warn("TogetherLanDiscovery", "Unable to bind discovery port: ${ex.javaClass.simpleName}")
                running.set(false)
                return@thread
            }
            socket = sock
            val buf = ByteArray(4096)
            try {
                while (running.get() && !sock.isClosed) {
                    val packet = DatagramPacket(buf, buf.size)
                    try {
                        sock.receive(packet)
                    } catch (_: SocketTimeoutException) {
                        pruneExpired()
                        continue
                    } catch (_: SocketException) {
                        break
                    }
                    val text = String(packet.data, packet.offset, packet.length, StandardCharsets.UTF_8)
                    val obj = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull() ?: continue
                    if (obj["proto"]?.jsonPrimitive?.contentOrNull != PROTO) continue
                    val roomId = obj["roomId"]?.jsonPrimitive?.contentOrNull.orEmpty().trim()
                    val name = obj["name"]?.jsonPrimitive?.contentOrNull.orEmpty().trim()
                    val hostName = obj["hostName"]?.jsonPrimitive?.contentOrNull.orEmpty().trim()
                    val senderAddr = packet.address
                    if (senderAddr == null || (!senderAddr.isLoopbackAddress && !senderAddr.isSiteLocalAddress && !senderAddr.isLinkLocalAddress)) {
                        continue
                    }
                    // Security (SEC-M2): Never trust a self-reported UDP host field; always use the verified packet source IP.
                    val host = senderAddr.hostAddress.orEmpty().trim()
                    val port = obj["port"]?.jsonPrimitive?.intOrNull ?: 0
                    val memberCount = obj["memberCount"]?.jsonPrimitive?.intOrNull ?: 1
                    val maxMembers = obj["maxMembers"]?.jsonPrimitive?.intOrNull ?: 8
                    val preset = obj["preset"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank { "radio" }
                    if (roomId.isBlank() || host.isBlank() || port !in 1..65535) continue
                    rooms[roomId] = DiscoveredLanRoom(
                        roomId = roomId,
                        name = name.ifBlank { hostName.ifBlank { "LAN Room" } },
                        hostName = hostName,
                        host = host,
                        port = port,
                        memberCount = memberCount.coerceAtLeast(1),
                        maxMembers = if (maxMembers <= 0) 0 else maxMembers.coerceIn(2, 32),
                        preset = preset,
                        lastSeenMs = System.currentTimeMillis(),
                    )
                    pruneExpired()
                }
            } finally {
                runCatching { sock.close() }
                if (socket === sock) socket = null
                running.set(false)
            }
        }
    }

    fun stop() {
        running.set(false)
        val sock = socket
        socket = null
        if (sock != null) runCatching { sock.close() }
        rooms.clear()
    }

    fun listRooms(): List<DiscoveredLanRoom> {
        pruneExpired()
        return rooms.values.sortedBy { it.name.lowercase() }
    }

    private fun pruneExpired() {
        val cutoff = System.currentTimeMillis() - TTL_MS
        rooms.entries.removeIf { it.value.lastSeenMs < cutoff }
    }
}

/**
 * Lightweight embedded HTTP/1.1 + RFC-6455 WebSocket + UDP beacon server for
 * zero-deployment LAN Direct Listen-Together mode.
 *
 * Started ONLY when the host creates a LAN room; stopped immediately when the room
 * is dissolved or left. Speaks the exact same REST + WebSocket JSON schema as
 * `together-server` so `TogetherRemoteClient` and the unified WinUI room view work
 * seamlessly across both LAN Direct and Public modes.
 */
internal class TogetherLanServer(
    private val desk: Desk,
) {
    companion object {
        private const val WS_GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"
        private const val CODE_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"
        private const val MAX_HEADER_BYTES = 16 * 1024
        private const val MAX_BODY_BYTES = 256 * 1024
        private const val MAX_WS_PAYLOAD_BYTES = 64 * 1024
        private const val MAX_CONCURRENT_CONNECTIONS = 32
        private const val MAX_CONNECTIONS_PER_IP_PER_MINUTE = 60
        private const val MAX_FAILED_JOIN_ATTEMPTS = 8
        private const val RATE_LIMIT_WINDOW_MS = 60_000L
    }

    internal data class StartResult(
        val localBaseUrl: String,
        val lanBaseUrl: String,
        val lanAddress: String,
        val sessionToken: String,
        val snapshot: JsonObject,
    )

    private data class RolePerms(
        var controlPlayback: Boolean,
        var skipTrack: Boolean,
        var addOwnTracks: Boolean,
        var manageQueue: Boolean,
        var switchRadio: Boolean,
        var chatReaction: Boolean,
        var shareInvite: Boolean,
    ) {
        fun toJson(): JsonObject = buildJsonObject {
            put("controlPlayback", controlPlayback)
            put("skipTrack", skipTrack)
            put("addOwnTracks", addOwnTracks)
            put("manageQueue", manageQueue)
            put("switchRadio", switchRadio)
            put("chatReaction", chatReaction)
            put("shareInvite", shareInvite)
        }
    }

    private data class LanTrack(
        val id: String,
        val sourceType: String, // subsonic_track | local_track | subsonic_radio | public_radio
        val title: String,
        val artist: String,
        val album: String,
        val durationMs: Long,
        val subsonicId: String = "",
        val coverArtId: String = "",
        val localTrackKey: String = "",
        val publicStreamUrl: String = "",
        val addedByMemberId: String = "",
        val addedByName: String = "",
    )

    private data class LanMember(
        val id: String,
        val nickname: String,
        var role: String, // host | member | guest
        val sessionToken: String,
        val joinedAtMs: Long,
        @Volatile var online: Boolean = true,
        @Volatile var offlineSinceMs: Long = 0L,
    )

    private class WsClient(
        val memberId: String,
        val socket: Socket,
        private val out: OutputStream,
    ) {
        private val writeLock = Any()

        fun sendText(text: String): Boolean = synchronized(writeLock) {
            runCatching {
                val payload = text.toByteArray(StandardCharsets.UTF_8)
                writeFrame(0x1, payload)
                true
            }.getOrDefault(false)
        }

        fun sendPong(payload: ByteArray) = synchronized(writeLock) {
            runCatching { writeFrame(0xA, payload) }
        }

        fun sendClose() = synchronized(writeLock) {
            runCatching { writeFrame(0x8, ByteArray(0)) }
        }

        private fun writeFrame(opcode: Int, payload: ByteArray) {
            out.write(0x80 or (opcode and 0x0F))
            when {
                payload.size < 126 -> out.write(payload.size)
                payload.size <= 0xFFFF -> {
                    out.write(126)
                    out.write((payload.size ushr 8) and 0xFF)
                    out.write(payload.size and 0xFF)
                }
                else -> {
                    out.write(127)
                    val len = payload.size.toLong()
                    for (shift in 56 downTo 0 step 8) {
                        out.write(((len ushr shift) and 0xFF).toInt())
                    }
                }
            }
            if (payload.isNotEmpty()) out.write(payload)
            out.flush()
        }
    }

    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    private val rng = SecureRandom()
    private val mediaSource = DeskTogetherMediaSource(desk)
    private val roomLock = Any()
    private val running = AtomicBoolean(false)
    private val trackIdSeq = AtomicInteger(0)
    private val trackGenSeq = AtomicLong(0L)

    @Volatile private var serverSocket: ServerSocket? = null
    @Volatile private var beaconSocket: DatagramSocket? = null
    @Volatile private var lanHost: String = "127.0.0.1"
    @Volatile private var listenPort: Int = 0

    // Room state (protected by roomLock)
    private var roomId: String = ""
    private var roomName: String = ""
    private var hostMemberId: String = ""
    private var maxMembers: Int = 8
    private var ttlMode: String = "dissolve"
    private var expiresAtMs: Long = 0L
    private var inviteCode: String = ""
    private var inviteToken: String = ""
    private var inviteEpoch: Long = 1L
    private var preset: String = "radio"
    private var memberPerms = radioMemberPerms()
    private var guestPerms = radioGuestPerms()
    private val members = LinkedHashMap<String, LanMember>()
    private val queue = ArrayList<LanTrack>()
    private var currentIndex: Int = -1
    private var currentTrack: LanTrack? = null
    private var playing: Boolean = false
    private var positionMs: Long = 0L
    private var updatedAtMs: Long = 0L
    private var mediaToken: String = ""

    private val wsClients = CopyOnWriteArrayList<WsClient>()
    private val openSockets = CopyOnWriteArrayList<Socket>()
    private val failedJoinsByIp = ConcurrentHashMap<String, MutableList<Long>>()
    private val connectionSlots = java.util.concurrent.Semaphore(MAX_CONCURRENT_CONNECTIONS)
    private val connectLimiter = PeerRateLimiter(MAX_CONNECTIONS_PER_IP_PER_MINUTE, RATE_LIMIT_WINDOW_MS)

    val activePort: Int get() = listenPort
    val activeLanAddress: String get() = if (listenPort > 0) "$lanHost:$listenPort" else ""

    fun start(
        name: String,
        hostNickname: String,
        maxMembersLimit: Int,
        roomTtlMode: String,
        initialPreset: String,
    ): StartResult {
        check(running.compareAndSet(false, true)) { "LAN server already running" }
        val ss = ServerSocket(0)
        serverSocket = ss
        listenPort = ss.localPort
        lanHost = lanAddresses().firstOrNull()?.host?.takeIf { it.isNotBlank() } ?: "127.0.0.1"

        val now = System.currentTimeMillis()
        val hostTok = randomToken(32)
        val hostMember = LanMember(
            id = randomHex(12),
            nickname = hostNickname.trim().ifBlank { tr("房主", "Host") }.take(48),
            role = "host",
            sessionToken = hostTok,
            joinedAtMs = now,
            online = true,
        )

        val initialSnap: JsonObject
        synchronized(roomLock) {
            roomId = randomHex(16)
            roomName = name.trim().ifBlank { tr("${hostMember.nickname} 的局域网房间", "${hostMember.nickname}'s LAN Room") }.take(64)
            hostMemberId = hostMember.id
            maxMembers = if (maxMembersLimit <= 0) 0 else maxMembersLimit.coerceIn(2, 32)
            ttlMode = roomTtlMode.ifBlank { "dissolve" }
            expiresAtMs = when (ttlMode) {
                "2h" -> now + 2L * 3600_000L
                "6h" -> now + 6L * 3600_000L
                "24h" -> now + 24L * 3600_000L
                "7d" -> now + 7L * 24L * 3600_000L
                "permanent", "dissolve" -> 0L
                else -> 0L
            }
            inviteCode = randomCode(6)
            inviteToken = randomToken(32)
            inviteEpoch = 1L
            applyPresetLocked(if (initialPreset == "party") "party" else "radio")
            members.clear()
            members[hostMember.id] = hostMember
            queue.clear()
            currentIndex = -1
            currentTrack = null
            playing = false
            positionMs = 0L
            updatedAtMs = now
            mediaToken = randomToken(24)
            initialSnap = snapshotLocked(hostMember)
        }

        startAcceptLoop(ss)
        startBeaconLoop()

        val localBase = "http://127.0.0.1:$listenPort"
        val lanBase = "http://$lanHost:$listenPort"
        return StartResult(
            localBaseUrl = localBase,
            lanBaseUrl = lanBase,
            lanAddress = "$lanHost:$listenPort",
            sessionToken = hostTok,
            snapshot = initialSnap,
        )
    }

    fun stop() {
        if (!running.compareAndSet(true, false)) return
        // Immediately close listening & UDP beacon sockets FIRST so ports are freed without waiting on slow clients.
        val ss = serverSocket
        serverSocket = null
        if (ss != null) runCatching { ss.close() }
        val bs = beaconSocket
        beaconSocket = null
        if (bs != null) runCatching { bs.close() }
        listenPort = 0

        val clientsSnapshot = wsClients.toList()
        wsClients.clear()
        val socketsSnapshot = openSockets.toList()
        openSockets.clear()

        synchronized(roomLock) {
            members.clear()
            queue.clear()
            currentTrack = null
            currentIndex = -1
            playing = false
            inviteCode = ""
            inviteToken = ""
            mediaToken = ""
        }

        if (clientsSnapshot.isNotEmpty() || socketsSnapshot.isNotEmpty()) {
            val closeMsg = buildJsonObject {
                put("type", "closed")
                put("message", "room_dissolved")
            }.toString()
            thread(isDaemon = true, name = "aurora-together-lan-drain") {
                clientsSnapshot.forEach { client ->
                    runCatching { client.socket.soTimeout = 500 }
                    runCatching { client.sendText(closeMsg) }
                    runCatching { client.sendClose() }
                    runCatching { client.socket.close() }
                }
                socketsSnapshot.forEach { sock -> runCatching { sock.close() } }
            }
        }
    }

    private fun startAcceptLoop(ss: ServerSocket) {
        thread(isDaemon = true, name = "aurora-together-lan-http") {
            while (running.get() && !ss.isClosed) {
                val sock = try {
                    ss.accept()
                } catch (_: SocketException) {
                    break
                } catch (ex: Exception) {
                    if (running.get()) {
                        DiagLogger.warn("TogetherLanServer", "Accept error: ${ex.javaClass.simpleName}")
                    }
                    continue
                }
                val remoteAddr = sock.inetAddress
                if (remoteAddr != null && !remoteAddr.isLoopbackAddress && !remoteAddr.isSiteLocalAddress && !remoteAddr.isLinkLocalAddress) {
                    try { sock.close() } catch (e: Exception) { DiagLogger.warnThrottled("lan-close-nonlan", "TogetherLanServer", "Close non-LAN socket failed", e) }
                    continue
                }
                val remoteIp = remoteAddr?.hostAddress.orEmpty()
                if (!connectLimiter.allow(remoteIp)) {
                    DiagLogger.warnThrottled("lan-rate-$remoteIp", "TogetherLanServer", "Rate limited LAN peer $remoteIp")
                    try { sock.close() } catch (e: Exception) { DiagLogger.warnThrottled("lan-close-rl", "TogetherLanServer", "Close rate-limited socket failed", e) }
                    continue
                }
                if (!connectionSlots.tryAcquire()) {
                    DiagLogger.warnThrottled("lan-max-conn", "TogetherLanServer", "Rejected LAN connection: concurrent limit reached")
                    try { sock.close() } catch (e: Exception) { DiagLogger.warnThrottled("lan-close-cap", "TogetherLanServer", "Close capped socket failed", e) }
                    continue
                }
                openSockets.add(sock)
                thread(isDaemon = true, name = "aurora-together-lan-conn") {
                    try {
                        handleConnection(sock)
                    } catch (ex: Exception) {
                        if (running.get()) {
                            DiagLogger.warn("TogetherLanServer", "Connection error: ${ex.javaClass.simpleName}")
                        }
                    } finally {
                        openSockets.remove(sock)
                        connectionSlots.release()
                        try { sock.close() } catch (e: Exception) { DiagLogger.warnThrottled("lan-close-fin", "TogetherLanServer", "Close socket failed", e) }
                    }
                }
            }
        }
    }

    private fun startBeaconLoop() {
        thread(isDaemon = true, name = "aurora-together-lan-beacon") {
            val sock = runCatching {
                DatagramSocket().apply { broadcast = true }
            }.getOrNull() ?: return@thread
            beaconSocket = sock
            try {
                while (running.get() && !sock.isClosed) {
                    val now = System.currentTimeMillis()
                    var roomExpired = false
                    var ghostsPruned = false
                    val payloadBytes = synchronized(roomLock) {
                        if (expiresAtMs > 0L && now > expiresAtMs) {
                            roomExpired = true
                            null
                        } else {
                            ghostsPruned = pruneOfflineGhostsLocked(now)
                            if (roomId.isBlank() || listenPort <= 0) null
                            else buildJsonObject {
                                put("proto", TogetherLanDiscovery.PROTO)
                                put("roomId", roomId)
                                put("name", roomName)
                                put("hostName", members[hostMemberId]?.nickname.orEmpty())
                                put("host", lanHost)
                                put("port", listenPort)
                                put("memberCount", members.size)
                                put("maxMembers", maxMembers)
                                put("preset", preset)
                                put("ts", now)
                            }.toString().toByteArray(StandardCharsets.UTF_8)
                        }
                    }
                    if (roomExpired) {
                        DiagLogger.diag("TogetherLanServer", "Room TTL expired ($ttlMode), stopping LAN room")
                        thread(isDaemon = true, name = "aurora-together-lan-ttl-stop") { stop() }
                        break
                    }
                    if (ghostsPruned) {
                        broadcastRoomState()
                    }
                    if (payloadBytes != null) {
                        broadcastTargets().forEach { addr ->
                            runCatching {
                                sock.send(DatagramPacket(payloadBytes, payloadBytes.size, addr, TogetherLanDiscovery.DISCOVERY_PORT))
                            }
                        }
                    }
                    var slept = 0L
                    while (running.get() && slept < 2000L) {
                        Thread.sleep(200L)
                        slept += 200L
                    }
                }
            } catch (_: InterruptedException) {
                // Normal shutdown
            } finally {
                runCatching { sock.close() }
                if (beaconSocket === sock) beaconSocket = null
            }
        }
    }

    private fun broadcastTargets(): List<InetAddress> {
        val targets = LinkedHashSet<InetAddress>()
        runCatching { targets.add(InetAddress.getByName("255.255.255.255")) }
        runCatching {
            val ifaces = NetworkInterface.getNetworkInterfaces()
            while (ifaces.hasMoreElements()) {
                val iface = ifaces.nextElement()
                if (!iface.isUp || iface.isLoopback) continue
                for (ia in iface.interfaceAddresses) {
                    if (ia.address is Inet4Address && ia.broadcast != null) {
                        targets.add(ia.broadcast)
                    }
                }
            }
        }
        return targets.toList()
    }

    private fun handleConnection(sock: Socket) {
        sock.soTimeout = 15_000
        sock.tcpNoDelay = true
        val input = BufferedInputStream(sock.getInputStream(), 8192)
        val out = sock.getOutputStream()

        val headerBytes = readHttpHeaderBytes(input) ?: return
        val headerText = String(headerBytes, StandardCharsets.ISO_8859_1)
        val lines = headerText.split("\r\n")
        if (lines.isEmpty()) return
        val reqParts = lines[0].split(' ')
        if (reqParts.size < 2) return
        val method = reqParts[0].uppercase()
        val rawTarget = reqParts[1]
        val rawPath = rawTarget.substringBefore('?')
        val path = if (rawPath.startsWith("/together/")) rawPath.removePrefix("/together") else rawPath

        val headers = HashMap<String, String>()
        for (i in 1 until lines.size) {
            val line = lines[i]
            val colon = line.indexOf(':')
            if (colon > 0) {
                headers[line.substring(0, colon).trim().lowercase()] = line.substring(colon + 1).trim()
            }
        }

        if (method == "GET" && path == "/ws" && headers["upgrade"].equals("websocket", ignoreCase = true)) {
            val origin = headers["origin"].orEmpty().trim()
            if (origin.isNotEmpty()) {
                val originHost = try { java.net.URI(origin).host.orEmpty() } catch (_: Exception) { "" }
                if (!originHost.equals(lanHost, ignoreCase = true) && !originHost.equals("127.0.0.1") && !originHost.equals("localhost", ignoreCase = true)) {
                    writeJson(out, 403, "Forbidden", errorJson("Cross-origin WebSocket rejected"))
                    return
                }
            }
            handleWebSocket(sock, input, out, headers)
            return
        }

        val contentLength = headers["content-length"]?.toIntOrNull()?.coerceAtLeast(0) ?: 0
        if (contentLength > MAX_BODY_BYTES) {
            writeJson(out, 413, "Payload Too Large", errorJson("Payload too large"))
            return
        }
        val bodyBytes = if (contentLength > 0) readExact(input, contentLength) ?: return else ByteArray(0)
        val remoteIp = sock.inetAddress?.hostAddress.orEmpty()
        val bearer = extractBearer(headers["authorization"])

        routeHttp(method, path, headers, bodyBytes, remoteIp, bearer, out)
    }

    private fun routeHttp(
        method: String,
        path: String,
        headers: Map<String, String>,
        bodyBytes: ByteArray,
        remoteIp: String,
        bearer: String?,
        out: OutputStream,
    ) {
        if (method == "GET" && path == "/healthz") {
            writeJson(out, 200, "OK", buildJsonObject {
                put("status", "ok")
                put("mode", "lan")
                put("serverNowMs", System.currentTimeMillis())
            })
            return
        }

        if (method == "GET" && path.startsWith("/proxy/stream/")) {
            val tok = path.removePrefix("/proxy/stream/")
            handleProxyStream(tok, headers["range"], out)
            return
        }
        if (method == "GET" && path.startsWith("/proxy/cover/")) {
            val tok = path.removePrefix("/proxy/cover/")
            handleProxyCover(tok, out)
            return
        }
        if (method == "GET" && path.startsWith("/proxy/lyrics/")) {
            val tok = path.removePrefix("/proxy/lyrics/")
            handleProxyLyrics(tok, out)
            return
        }

        if (method == "POST" && path == "/api/rooms/join") {
            handleJoin(bodyBytes, remoteIp, out)
            return
        }

        val member = authenticateMember(bearer)
        if (member == null) {
            writeJson(out, 401, "Unauthorized", errorJson(tr("未授权的房间会话", "Unauthorized room session")))
            return
        }

        val expectedPrefix = synchronized(roomLock) { "/api/rooms/$roomId" }
        if (!path.startsWith(expectedPrefix)) {
            writeJson(out, 404, "Not Found", errorJson(tr("房间不存在或已解散", "Room not found or dissolved")))
            return
        }
        val subPath = path.removePrefix(expectedPrefix)

        when {
            method == "GET" && subPath.isEmpty() -> {
                val snap = synchronized(roomLock) { snapshotLocked(member) }
                writeJson(out, 200, "OK", snap)
            }
            method == "PUT" && subPath == "/permissions" -> handlePermissions(member, bodyBytes, out)
            method == "POST" && subPath == "/playback" -> handlePlayback(member, bodyBytes, out)
            method == "POST" && subPath == "/tracks" -> handleAddTrack(member, bodyBytes, out)
            method == "DELETE" && subPath.startsWith("/tracks/") -> {
                val idx = subPath.removePrefix("/tracks/").toIntOrNull() ?: -1
                handleRemoveTrack(member, idx, out)
            }
            method == "POST" && subPath == "/radio" -> handleSwitchRadio(member, bodyBytes, out)
            method == "POST" && subPath == "/kick" -> handleKick(member, bodyBytes, out)
            method == "POST" && subPath == "/transfer-host" -> handleTransferHost(member, bodyBytes, out)
            method == "POST" && subPath == "/invite/reset" -> handleResetInvite(member, out)
            method == "POST" && subPath == "/leave" -> handleLeave(member, out)
            method == "DELETE" && subPath.isEmpty() -> handleDissolve(member, out)
            else -> writeJson(out, 404, "Not Found", errorJson("Not found"))
        }
    }

    private data class LanHttpReply(
        val status: Int,
        val reason: String,
        val body: JsonObject,
        val shouldBroadcast: Boolean = false,
    )

    private fun handleJoin(bodyBytes: ByteArray, remoteIp: String, out: OutputStream) {
        if (isRateLimited(remoteIp)) {
            writeJson(out, 429, "Too Many Requests", errorJson(tr("尝试过于频繁，请稍后再试", "Too many attempts")))
            return
        }
        val body = parseBodyJson(bodyBytes)
        if (body == null) {
            writeJson(out, 400, "Bad Request", errorJson("Invalid JSON"))
            return
        }
        val reqToken = body["inviteToken"]?.jsonPrimitive?.contentOrNull.orEmpty().trim()
        val reqCode = body["inviteCode"]?.jsonPrimitive?.contentOrNull.orEmpty().trim().uppercase()
        val nickname = body["nickname"]?.jsonPrimitive?.contentOrNull.orEmpty().trim().ifBlank { tr("局域网成员", "LAN Member") }.take(48)

        val reply = synchronized(roomLock) {
            if (!running.get() || roomId.isBlank()) {
                return@synchronized LanHttpReply(404, "Not Found", errorJson(tr("房间不存在或已解散", "Room not found or dissolved")))
            }
            val tokenMatch = reqToken.isNotEmpty() && constantTimeEquals(reqToken, inviteToken)
            val codeMatch = reqCode.isNotEmpty() && constantTimeEquals(reqCode, inviteCode)
            if (!tokenMatch && !codeMatch) {
                recordFailedJoin(remoteIp)
                return@synchronized LanHttpReply(401, "Unauthorized", errorJson(tr("邀请码或邀请链接无效", "Invalid invite code or link")))
            }
            val now = System.currentTimeMillis()
            if (expiresAtMs > 0L && now > expiresAtMs) {
                return@synchronized LanHttpReply(404, "Not Found", errorJson(tr("房间已过期", "Room has expired")))
            }
            pruneOfflineGhostsLocked(now)
            if (maxMembers > 0 && members.size >= maxMembers) {
                // Evict oldest offline non-host ghost member past short grace so 2-person rooms never lock up after crashes.
                val ghost = members.values
                    .filter { it.id != hostMemberId && !it.online && it.offlineSinceMs > 0L && now - it.offlineSinceMs >= 15_000L }
                    .minByOrNull { it.offlineSinceMs }
                if (ghost != null) {
                    members.remove(ghost.id)
                }
            }
            if (maxMembers > 0 && members.size >= maxMembers) {
                return@synchronized LanHttpReply(409, "Conflict", errorJson(tr("房间人数已满", "Room is full")))
            }
            // Never elevate unverified LAN clients to "member" based on self-declared auth.username.
            val role = "guest"
            val newMember = LanMember(
                id = randomHex(12),
                nickname = nickname,
                role = role,
                sessionToken = randomToken(32),
                joinedAtMs = now,
                online = true,
            )
            members[newMember.id] = newMember
            val snap = snapshotLocked(newMember)
            LanHttpReply(
                status = 200,
                reason = "OK",
                body = buildJsonObject {
                    put("sessionToken", newMember.sessionToken)
                    put("snapshot", snap)
                },
                shouldBroadcast = true,
            )
        }

        if (reply.shouldBroadcast) broadcastRoomState()
        writeJson(out, reply.status, reply.reason, reply.body)
    }

    private fun handlePermissions(member: LanMember, bodyBytes: ByteArray, out: OutputStream) {
        if (member.role != "host") {
            writeJson(out, 403, "Forbidden", errorJson(tr("仅房主可修改权限", "Only host can update permissions")))
            return
        }
        val body = parseBodyJson(bodyBytes) ?: run {
            writeJson(out, 400, "Bad Request", errorJson("Invalid JSON"))
            return
        }
        val snap = synchronized(roomLock) {
            val reqPreset = body["preset"]?.jsonPrimitive?.contentOrNull.orEmpty()
            if (reqPreset == "radio" || reqPreset == "party") {
                applyPresetLocked(reqPreset)
            }
            body["member"]?.takeIf { it is JsonObject }?.jsonObject?.let { obj ->
                applyRolePermsJson(memberPerms, obj)
                preset = "custom"
            }
            body["guest"]?.takeIf { it is JsonObject }?.jsonObject?.let { obj ->
                applyRolePermsJson(guestPerms, obj)
                preset = "custom"
            }
            snapshotLocked(member)
        }
        broadcastRoomState()
        writeJson(out, 200, "OK", snap)
    }

    private fun handlePlayback(member: LanMember, bodyBytes: ByteArray, out: OutputStream) {
        val body = parseBodyJson(bodyBytes) ?: run {
            writeJson(out, 400, "Bad Request", errorJson("Invalid JSON"))
            return
        }
        val action = body["action"]?.jsonPrimitive?.contentOrNull.orEmpty().lowercase()
        val reqPos = body["positionMs"]?.jsonPrimitive?.longOrNull
        val reqIdx = body["index"]?.jsonPrimitive?.intOrNull

        val reply = synchronized(roomLock) {
            val needsSkip = action in setOf("next", "prev", "jump", "index")
            val allowed = if (needsSkip) canSkipTrackLocked(member) else canControlPlaybackLocked(member)
            if (!allowed) {
                return@synchronized LanHttpReply(403, "Forbidden", errorJson(tr("当前没有播放控制权限", "No playback control permission")))
            }
            val now = System.currentTimeMillis()
            val curPos = currentEffectivePosLocked(now)
            when (action) {
                "play" -> {
                    if (currentTrack == null && queue.isNotEmpty()) {
                        setCurrentTrackLocked(0, autoPlay = true, now = now)
                    } else if (currentTrack != null) {
                        positionMs = curPos
                        playing = true
                        updatedAtMs = now
                    }
                }
                "pause" -> {
                    positionMs = curPos
                    playing = false
                    updatedAtMs = now
                }
                "seek" -> {
                    if (currentTrack != null) {
                        val dur = currentTrack!!.durationMs
                        val target = (reqPos ?: 0L).coerceAtLeast(0L)
                        positionMs = if (dur > 0L) target.coerceAtMost(dur) else target
                        updatedAtMs = now
                    }
                }
                "next" -> {
                    if (queue.isNotEmpty()) {
                        val nextIdx = if (currentIndex + 1 < queue.size) currentIndex + 1 else 0
                        setCurrentTrackLocked(nextIdx, autoPlay = true, now = now)
                    }
                }
                "prev" -> {
                    if (queue.isNotEmpty()) {
                        val prevIdx = if (currentIndex > 0) currentIndex - 1 else queue.lastIndex
                        setCurrentTrackLocked(prevIdx, autoPlay = true, now = now)
                    }
                }
                "jump", "index" -> {
                    if (reqIdx != null && reqIdx in queue.indices) {
                        setCurrentTrackLocked(reqIdx, autoPlay = true, now = now)
                    }
                }
            }
            LanHttpReply(200, "OK", snapshotLocked(member), shouldBroadcast = true)
        }
        if (reply.shouldBroadcast) broadcastRoomState()
        writeJson(out, reply.status, reply.reason, reply.body)
    }

    private fun handleAddTrack(member: LanMember, bodyBytes: ByteArray, out: OutputStream) {
        val body = parseBodyJson(bodyBytes) ?: run {
            writeJson(out, 400, "Bad Request", errorJson("Invalid JSON"))
            return
        }
        val sourceType = body["sourceType"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank { "subsonic_track" }
        val subId = body["subsonicId"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val localKey = body["localTrackKey"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val coverId = body["coverArtId"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank { subId }
        val title = body["title"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank { "Unknown" }
        val artist = body["artist"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val album = body["album"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val durationMs = body["durationMs"]?.jsonPrimitive?.longOrNull?.coerceAtLeast(0L) ?: 0L
        val playNow = body["playNow"]?.jsonPrimitive?.booleanOrNull ?: false

        val reply = synchronized(roomLock) {
            if (!canAddOwnTracksLocked(member)) {
                return@synchronized LanHttpReply(403, "Forbidden", errorJson(tr("当前没有添加歌曲权限", "No permission to add tracks")))
            }
            if (sourceType == "local_track" && member.role != "host") {
                return@synchronized LanHttpReply(403, "Forbidden", errorJson(tr("仅房主可添加本地文件曲目", "Only host can add local file tracks")))
            }

            val track = LanTrack(
                id = "lan-${trackIdSeq.incrementAndGet()}",
                sourceType = if (sourceType == "local_track") "local_track" else "subsonic_track",
                title = title,
                artist = artist,
                album = album,
                durationMs = durationMs,
                subsonicId = subId,
                coverArtId = coverId,
                localTrackKey = localKey,
                addedByMemberId = member.id,
                addedByName = member.nickname,
            )
            queue.add(track)
            if (playNow || currentTrack == null) {
                setCurrentTrackLocked(queue.lastIndex, autoPlay = true, now = System.currentTimeMillis())
            }
            LanHttpReply(200, "OK", snapshotLocked(member), shouldBroadcast = true)
        }
        if (reply.shouldBroadcast) broadcastRoomState()
        writeJson(out, reply.status, reply.reason, reply.body)
    }

    private fun handleRemoveTrack(member: LanMember, index: Int, out: OutputStream) {
        val reply = synchronized(roomLock) {
            if (!canManageQueueLocked(member)) {
                return@synchronized LanHttpReply(403, "Forbidden", errorJson(tr("当前没有管理队列权限", "No permission to manage queue")))
            }
            if (index !in queue.indices) {
                return@synchronized LanHttpReply(400, "Bad Request", errorJson("Invalid track index"))
            }
            queue.removeAt(index)
            val now = System.currentTimeMillis()
            when {
                queue.isEmpty() -> {
                    currentIndex = -1
                    currentTrack = null
                    playing = false
                    positionMs = 0L
                    updatedAtMs = now
                    trackGenSeq.incrementAndGet()
                    mediaToken = randomToken(24)
                }
                index < currentIndex -> {
                    currentIndex -= 1
                }
                index == currentIndex -> {
                    val nextIdx = currentIndex.coerceIn(0, queue.lastIndex)
                    setCurrentTrackLocked(nextIdx, autoPlay = playing, now = now)
                }
            }
            LanHttpReply(200, "OK", snapshotLocked(member), shouldBroadcast = true)
        }
        if (reply.shouldBroadcast) broadcastRoomState()
        writeJson(out, reply.status, reply.reason, reply.body)
    }

    private fun handleSwitchRadio(member: LanMember, bodyBytes: ByteArray, out: OutputStream) {
        val body = parseBodyJson(bodyBytes) ?: run {
            writeJson(out, 400, "Bad Request", errorJson("Invalid JSON"))
            return
        }
        val sourceType = body["sourceType"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val title = body["title"]?.jsonPrimitive?.contentOrNull.orEmpty().ifBlank { tr("电台", "Radio") }
        val subId = body["subsonicId"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val coverId = body["coverArtId"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val publicUrl = body["publicStreamUrl"]?.jsonPrimitive?.contentOrNull.orEmpty()
        if (sourceType != "subsonic_radio" && sourceType != "public_radio") {
            writeJson(out, 400, "Bad Request", errorJson("Invalid radio sourceType"))
            return
        }
        val preAllowed = synchronized(roomLock) { canSwitchRadioLocked(member) }
        if (!preAllowed) {
            writeJson(out, 403, "Forbidden", errorJson(tr("当前没有切换电台权限", "No permission to switch radio")))
            return
        }
        // Perform DNS/SSRF validation completely outside roomLock so slow DNS never stalls the room.
        val validatedPublicUrl = if (sourceType == "public_radio") {
            try {
                aurora.features.plugins.PluginSecurity.validateUrl(publicUrl).toASCIIString()
            } catch (e: Exception) {
                DiagLogger.warn("TogetherLanServer.SwitchRadio", "Blocked invalid radio URL", e)
                writeJson(out, 400, "Bad Request", errorJson(tr("电台地址不合法或受安全策略限制", "Radio stream URL is invalid or blocked")))
                return
            }
        } else {
            ""
        }

        val reply = synchronized(roomLock) {
            if (!canSwitchRadioLocked(member)) {
                return@synchronized LanHttpReply(403, "Forbidden", errorJson(tr("当前没有切换电台权限", "No permission to switch radio")))
            }
            val radioTrack = LanTrack(
                id = "radio-${trackIdSeq.incrementAndGet()}",
                sourceType = sourceType,
                title = title,
                artist = if (sourceType == "public_radio") tr("网络电台", "Internet Radio") else tr("服务器电台", "Server Radio"),
                album = "",
                durationMs = 0L,
                subsonicId = subId,
                coverArtId = coverId,
                publicStreamUrl = validatedPublicUrl,
                addedByMemberId = member.id,
                addedByName = member.nickname,
            )
            currentIndex = -1
            currentTrack = radioTrack
            playing = true
            positionMs = 0L
            updatedAtMs = System.currentTimeMillis()
            trackGenSeq.incrementAndGet()
            mediaToken = randomToken(24)
            LanHttpReply(200, "OK", snapshotLocked(member), shouldBroadcast = true)
        }
        if (reply.shouldBroadcast) broadcastRoomState()
        writeJson(out, reply.status, reply.reason, reply.body)
    }

    private fun handleKick(member: LanMember, bodyBytes: ByteArray, out: OutputStream) {
        if (member.role != "host") {
            writeJson(out, 403, "Forbidden", errorJson(tr("仅房主可移出成员", "Only host can kick members")))
            return
        }
        val body = parseBodyJson(bodyBytes) ?: run {
            writeJson(out, 400, "Bad Request", errorJson("Invalid JSON"))
            return
        }
        val targetId = body["memberId"]?.jsonPrimitive?.contentOrNull.orEmpty()
        if (targetId.isBlank() || targetId == member.id) {
            writeJson(out, 400, "Bad Request", errorJson("Invalid memberId"))
            return
        }
        val snap = synchronized(roomLock) {
            members.remove(targetId)
            mediaToken = randomToken(24)
            snapshotLocked(member)
        }
        val kickedMsg = buildJsonObject {
            put("type", "closed")
            put("message", "kicked")
        }.toString()
        wsClients.filter { it.memberId == targetId }.forEach { client ->
            client.sendText(kickedMsg)
            client.sendClose()
            runCatching { client.socket.close() }
            wsClients.remove(client)
        }
        broadcastRoomState()
        writeJson(out, 200, "OK", snap)
    }

    private fun handleTransferHost(member: LanMember, bodyBytes: ByteArray, out: OutputStream) {
        if (member.role != "host") {
            writeJson(out, 403, "Forbidden", errorJson(tr("仅房主可转交房主", "Only host can transfer host")))
            return
        }
        val body = parseBodyJson(bodyBytes) ?: run {
            writeJson(out, 400, "Bad Request", errorJson("Invalid JSON"))
            return
        }
        val targetId = body["memberId"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val reply = synchronized(roomLock) {
            val target = members[targetId]
            if (target == null || target.id == member.id || target.role == "guest") {
                return@synchronized LanHttpReply(400, "Bad Request", errorJson(tr("只能转交给同服成员", "Can only transfer to a member")))
            }
            member.role = "member"
            target.role = "host"
            hostMemberId = target.id
            LanHttpReply(200, "OK", snapshotLocked(member), shouldBroadcast = true)
        }
        if (reply.shouldBroadcast) broadcastRoomState()
        writeJson(out, reply.status, reply.reason, reply.body)
    }

    private fun handleResetInvite(member: LanMember, out: OutputStream) {
        if (member.role != "host") {
            writeJson(out, 403, "Forbidden", errorJson(tr("仅房主可重置邀请", "Only host can reset invite")))
            return
        }
        val snap = synchronized(roomLock) {
            inviteCode = randomCode(6)
            inviteToken = randomToken(32)
            inviteEpoch += 1L
            snapshotLocked(member)
        }
        broadcastRoomState()
        writeJson(out, 200, "OK", snap)
    }

    private fun pruneOfflineGhostsLocked(now: Long): Boolean {
        val graceMs = 180_000L
        val staleIds = members.values
            .filter { it.id != hostMemberId && !it.online && it.offlineSinceMs > 0L && (now - it.offlineSinceMs) >= graceMs }
            .map { it.id }
        if (staleIds.isEmpty()) return false
        staleIds.forEach { members.remove(it) }
        return true
    }

    private fun handleLeave(member: LanMember, out: OutputStream) {
        val shouldStop = synchronized(roomLock) {
            val isHost = member.id == hostMemberId || member.role == "host"
            members.remove(member.id)
            mediaToken = randomToken(24)
            isHost || members.isEmpty()
        }
        writeJson(out, 200, "OK", buildJsonObject { put("ok", true) })
        if (shouldStop) {
            thread(isDaemon = true, name = "aurora-together-lan-stop") { stop() }
        } else {
            wsClients.filter { it.memberId == member.id }.forEach { client ->
                client.sendClose()
                runCatching { client.socket.close() }
                wsClients.remove(client)
            }
            broadcastRoomState()
        }
    }

    private fun handleDissolve(member: LanMember, out: OutputStream) {
        if (member.role != "host") {
            writeJson(out, 403, "Forbidden", errorJson(tr("仅房主可解散房间", "Only host can dissolve room")))
            return
        }
        writeJson(out, 200, "OK", buildJsonObject { put("ok", true) })
        thread(isDaemon = true, name = "aurora-together-lan-dissolve") { stop() }
    }

    private fun handleProxyStream(reqMediaToken: String, rangeHeader: String?, out: OutputStream) {
        val track = synchronized(roomLock) {
            if (reqMediaToken.isBlank() || mediaToken.isBlank() || !constantTimeEquals(reqMediaToken, mediaToken)) null
            else currentTrack
        }
        if (track == null) {
            writeJson(out, 403, "Forbidden", errorJson("Invalid or expired media token"))
            return
        }
        val trackKey = resolveHostTrackKey(track)
        if (trackKey.isBlank()) {
            writeJson(out, 404, "Not Found", errorJson("Track unavailable"))
            return
        }
        val (start, length) = parseRangeHeader(rangeHeader)
        val stream = mediaSource.open(trackKey, start, length)
        if (stream == null) {
            writeJson(out, 404, "Not Found", errorJson("Unable to open track stream"))
            return
        }
        stream.input.use { input ->
            val isPartial = rangeHeader != null && stream.totalLength > 0L
            val statusLine = if (isPartial) "HTTP/1.1 206 Partial Content" else "HTTP/1.1 200 OK"
            val hdr = buildString {
                append(statusLine).append("\r\n")
                append("Content-Type: ").append(stream.contentType).append("\r\n")
                append("Accept-Ranges: bytes\r\n")
                if (stream.length > 0L) append("Content-Length: ").append(stream.length).append("\r\n")
                if (isPartial) {
                    val end = (stream.start + stream.length - 1L).coerceAtLeast(stream.start)
                    append("Content-Range: bytes ").append(stream.start).append('-').append(end).append('/').append(stream.totalLength).append("\r\n")
                }
                append("Cache-Control: no-store\r\n")
                append("Connection: close\r\n\r\n")
            }
            out.write(hdr.toByteArray(StandardCharsets.ISO_8859_1))
            val buf = ByteArray(32 * 1024)
            var remaining = if (stream.length > 0L) stream.length else Long.MAX_VALUE
            while (remaining > 0L && running.get()) {
                val toRead = minOf(buf.size.toLong(), remaining).toInt()
                val n = input.read(buf, 0, toRead)
                if (n <= 0) break
                out.write(buf, 0, n)
                if (remaining != Long.MAX_VALUE) remaining -= n
            }
            out.flush()
        }
    }

    private fun handleProxyCover(reqMediaToken: String, out: OutputStream) {
        val track = synchronized(roomLock) {
            if (reqMediaToken.isBlank() || mediaToken.isBlank() || !constantTimeEquals(reqMediaToken, mediaToken)) null
            else currentTrack
        }
        if (track == null) {
            writeJson(out, 403, "Forbidden", errorJson("Invalid media token"))
            return
        }
        val bytes = resolveHostCoverBytes(track)
        if (bytes == null || bytes.isEmpty()) {
            writeJson(out, 404, "Not Found", errorJson("No cover"))
            return
        }
        val contentType = if (bytes.size >= 4 && bytes[0] == 0x89.toByte() && bytes[1] == 0x50.toByte()) "image/png" else "image/jpeg"
        val hdr = "HTTP/1.1 200 OK\r\nContent-Type: $contentType\r\nContent-Length: ${bytes.size}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"
        out.write(hdr.toByteArray(StandardCharsets.ISO_8859_1))
        out.write(bytes)
        out.flush()
    }

    private fun handleProxyLyrics(reqMediaToken: String, out: OutputStream) {
        val track = synchronized(roomLock) {
            if (reqMediaToken.isBlank() || mediaToken.isBlank() || !constantTimeEquals(reqMediaToken, mediaToken)) null
            else currentTrack
        }
        if (track == null) {
            writeJson(out, 403, "Forbidden", errorJson("Invalid media token"))
            return
        }
        val cues = desk.cues.take(2000)
        val payload = buildJsonObject {
            put("subsonic-response", buildJsonObject {
                put("status", "ok")
                put("lyricsList", buildJsonObject {
                    put("structuredLyrics", buildJsonArray {
                        if (cues.isNotEmpty()) {
                            add(buildJsonObject {
                                put("synced", true)
                                put("offset", 0)
                                put("line", buildJsonArray {
                                    cues.forEach { c ->
                                        add(buildJsonObject {
                                            put("start", c.at)
                                            put("value", c.text)
                                        })
                                    }
                                })
                            })
                        }
                    })
                })
            })
        }
        writeJson(out, 200, "OK", payload)
    }

    private fun handleWebSocket(sock: Socket, input: InputStream, out: OutputStream, headers: Map<String, String>) {
        val bearer = extractBearer(headers["authorization"])
        val member = authenticateMember(bearer)
        if (member == null) {
            writeJson(out, 401, "Unauthorized", errorJson("Unauthorized"))
            return
        }
        val wsKey = headers["sec-websocket-key"].orEmpty()
        if (wsKey.isBlank()) {
            writeJson(out, 400, "Bad Request", errorJson("Missing Sec-WebSocket-Key"))
            return
        }
        val acceptHash = MessageDigest.getInstance("SHA-1")
            .digest((wsKey + WS_GUID).toByteArray(StandardCharsets.ISO_8859_1))
        val accept = Base64.getEncoder().encodeToString(acceptHash)
        val handshake = "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Accept: $accept\r\n\r\n"
        out.write(handshake.toByteArray(StandardCharsets.ISO_8859_1))
        out.flush()

        sock.soTimeout = 0
        val client = WsClient(member.id, sock, out)
        wsClients.add(client)
        synchronized(roomLock) {
            members[member.id]?.let {
                it.online = true
                it.offlineSinceMs = 0L
            }
        }
        broadcastRoomState()

        try {
            while (running.get() && !sock.isClosed) {
                val frame = readWsFrame(input) ?: break
                when (frame.opcode) {
                    0x1 -> handleWsText(member, client, String(frame.payload, StandardCharsets.UTF_8))
                    0x8 -> {
                        client.sendClose()
                        break
                    }
                    0x9 -> client.sendPong(frame.payload)
                    0xA -> Unit
                }
            }
        } finally {
            wsClients.remove(client)
            val hasOtherWs = wsClients.any { it.memberId == member.id }
            if (!hasOtherWs) {
                synchronized(roomLock) {
                    members[member.id]?.let {
                        it.online = false
                        it.offlineSinceMs = System.currentTimeMillis()
                    }
                }
                if (running.get()) broadcastRoomState()
            }
        }
    }

    private fun handleWsText(member: LanMember, client: WsClient, text: String) {
        val obj = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull() ?: return
        when (obj["type"]?.jsonPrimitive?.contentOrNull.orEmpty()) {
            "ping" -> {
                val sent = obj["clientSentMs"]?.jsonPrimitive?.longOrNull ?: System.currentTimeMillis()
                client.sendText(buildJsonObject {
                    put("type", "pong")
                    put("clientSentMs", sent)
                    put("serverNowMs", System.currentTimeMillis())
                }.toString())
            }
            "reaction" -> {
                val clean = obj["text"]?.jsonPrimitive?.contentOrNull.orEmpty().trim().take(120)
                if (clean.isEmpty()) return
                val allowed = synchronized(roomLock) { canChatReactionLocked(member) }
                if (!allowed) {
                    client.sendText(buildJsonObject {
                        put("type", "error")
                        put("message", tr("当前没有发送互动的权限", "No permission to send reactions"))
                    }.toString())
                    return
                }
                val msg = buildJsonObject {
                    put("type", "reaction")
                    put("from", buildJsonObject {
                        put("nickname", member.nickname)
                        put("role", member.role)
                    })
                    put("text", clean)
                    put("serverNowMs", System.currentTimeMillis())
                }.toString()
                wsClients.forEach { it.sendText(msg) }
            }
        }
    }

    private fun broadcastRoomState() {
        val snapshots = synchronized(roomLock) {
            if (!running.get() || roomId.isBlank()) return
            wsClients.mapNotNull { client ->
                val m = members[client.memberId] ?: return@mapNotNull null
                client to buildJsonObject {
                    put("type", "room_state")
                    put("snapshot", snapshotLocked(m))
                }.toString()
            }
        }
        snapshots.forEach { (client, payload) ->
            if (!client.sendText(payload)) {
                wsClients.remove(client)
                runCatching { client.socket.close() }
            }
        }
    }

    private fun setCurrentTrackLocked(index: Int, autoPlay: Boolean, now: Long) {
        currentIndex = index
        currentTrack = queue.getOrNull(index)
        playing = autoPlay && currentTrack != null
        positionMs = 0L
        updatedAtMs = now
        trackGenSeq.incrementAndGet()
        mediaToken = randomToken(24)
    }

    private fun currentEffectivePosLocked(now: Long): Long {
        if (!playing || updatedAtMs <= 0L) return positionMs.coerceAtLeast(0L)
        val raw = positionMs + (now - updatedAtMs).coerceAtLeast(0L)
        val dur = currentTrack?.durationMs ?: 0L
        return if (dur > 0L) raw.coerceIn(0L, dur) else raw.coerceAtLeast(0L)
    }

    private fun snapshotLocked(viewer: LanMember): JsonObject {
        val now = System.currentTimeMillis()
        val canSeeInvite = viewer.role == "host" || canShareInviteLocked(viewer)
        val cur = currentTrack
        val effectivePos = currentEffectivePosLocked(now)
        val needsProxy = viewer.role == "guest" || (cur?.sourceType == "local_track" && viewer.id != hostMemberId)
        val encodedTok = URLEncoder.encode(inviteToken, StandardCharsets.UTF_8)
        val inviteUrl = "http://$lanHost:$listenPort/join?token=$encodedTok"

        return buildJsonObject {
            put("roomId", roomId)
            put("name", roomName)
            put("mode", "lan")
            put("lanAddress", "$lanHost:$listenPort")
            put("hostMemberId", hostMemberId)
            put("maxMembers", maxMembers)
            put("ttlMode", ttlMode)
            put("expiresAtMs", expiresAtMs)
            put("permissions", buildJsonObject {
                put("preset", preset)
                put("member", memberPerms.toJson())
                put("guest", guestPerms.toJson())
            })
            put("playback", buildJsonObject {
                put("playing", playing)
                put("positionMs", effectivePos)
                put("updatedAtMs", now)
                put("serverNowMs", now)
                put("trackGeneration", trackGenSeq.get())
                put("currentIndex", currentIndex)
                put("currentTrack", if (cur == null) JsonNull else trackJson(cur, includeProxy = needsProxy, isHost = viewer.id == hostMemberId))
            })
            put("queue", buildJsonArray {
                queue.forEach { t -> add(trackJson(t, includeProxy = false, isHost = viewer.id == hostMemberId)) }
            })
            put("members", buildJsonArray {
                members.values.forEach { m -> add(memberJson(m)) }
            })
            put("self", memberJson(viewer))
            if (canSeeInvite) {
                put("invite", buildJsonObject {
                    put("inviteCode", inviteCode)
                    put("inviteToken", inviteToken)
                    put("inviteUrl", inviteUrl)
                    put("epoch", inviteEpoch)
                })
            } else {
                put("invite", JsonNull)
            }
            put("serverNowMs", now)
        }
    }

    private fun trackJson(t: LanTrack, includeProxy: Boolean, isHost: Boolean): JsonObject = buildJsonObject {
        put("id", t.id)
        put("sourceType", t.sourceType)
        put("title", t.title)
        put("artist", t.artist)
        put("album", t.album)
        put("durationMs", t.durationMs)
        put("subsonicId", t.subsonicId)
        put("coverArtId", t.coverArtId)
        put("localTrackKey", if (isHost) t.localTrackKey else "")
        put("publicStreamUrl", t.publicStreamUrl)
        put("addedByMemberId", t.addedByMemberId)
        put("addedByName", t.addedByName)
        if (includeProxy && mediaToken.isNotBlank() && t.sourceType != "public_radio") {
            put("guestStreamUrl", "/proxy/stream/$mediaToken")
            put("guestCoverUrl", "/proxy/cover/$mediaToken")
            put("guestLyricsUrl", "/proxy/lyrics/$mediaToken")
        }
    }

    private fun memberJson(m: LanMember): JsonObject = buildJsonObject {
        put("id", m.id)
        put("nickname", m.nickname)
        put("role", m.role)
        put("network", "lan")
        put("online", m.online)
        put("joinedAtMs", m.joinedAtMs)
    }

    private fun resolveHostTrackKey(track: LanTrack): String {
        if (track.sourceType == "local_track" && track.localTrackKey.isNotBlank()) {
            return track.localTrackKey
        }
        if (track.subsonicId.isNotBlank()) {
            val sub = desk.server ?: desk.connections.values.firstOrNull()
            if (sub != null) {
                val match = (desk.session.queue + desk.library + desk.remoteTracks()).firstOrNull {
                    it.source == sub.source && it.id == track.subsonicId
                }
                if (match != null) return match.key
                return "${sub.source.length}:${sub.source}${track.subsonicId}"
            }
        }
        return desk.track?.key.orEmpty()
    }

    private fun resolveHostCoverBytes(track: LanTrack): ByteArray? {
        if (track.sourceType == "local_track" && track.localTrackKey.isNotBlank()) {
            val local = (desk.session.queue + desk.library).firstOrNull { it.key == track.localTrackKey }
            if (local != null) {
                return runCatching { runBlocking { loadCoverBytes(desk, local, 500) } }.getOrNull()
            }
        }
        if (track.coverArtId.isNotBlank()) {
            val sub = desk.server ?: desk.connections.values.firstOrNull()
            if (sub != null) {
                val synthetic = Track(
                    id = track.subsonicId.ifBlank { track.coverArtId },
                    title = track.title,
                    source = sub.source,
                    coverId = track.coverArtId,
                )
                return runCatching { runBlocking { loadCoverBytes(desk, synthetic, 500) } }.getOrNull()
            }
        }
        return null
    }

    private fun authenticateMember(bearer: String?): LanMember? {
        if (bearer.isNullOrBlank()) return null
        return synchronized(roomLock) {
            members.values.firstOrNull { constantTimeEquals(bearer, it.sessionToken) }
        }
    }

    private fun canControlPlaybackLocked(m: LanMember): Boolean = when (m.role) {
        "host" -> true
        "guest" -> guestPerms.controlPlayback
        else -> memberPerms.controlPlayback
    }

    private fun canSkipTrackLocked(m: LanMember): Boolean = when (m.role) {
        "host" -> true
        "guest" -> guestPerms.skipTrack
        else -> memberPerms.skipTrack
    }

    private fun canAddOwnTracksLocked(m: LanMember): Boolean = when (m.role) {
        "host" -> true
        "guest" -> false
        else -> memberPerms.addOwnTracks
    }

    private fun canManageQueueLocked(m: LanMember): Boolean = when (m.role) {
        "host" -> true
        "guest" -> false
        else -> memberPerms.manageQueue
    }

    private fun canSwitchRadioLocked(m: LanMember): Boolean = when (m.role) {
        "host" -> true
        "guest" -> false
        else -> memberPerms.switchRadio
    }

    private fun canChatReactionLocked(m: LanMember): Boolean = when (m.role) {
        "host" -> true
        "guest" -> guestPerms.chatReaction
        else -> memberPerms.chatReaction
    }

    private fun canShareInviteLocked(m: LanMember): Boolean = when (m.role) {
        "host" -> true
        "guest" -> guestPerms.shareInvite
        else -> memberPerms.shareInvite
    }

    private fun applyPresetLocked(name: String) {
        preset = name
        if (name == "party") {
            memberPerms = RolePerms(
                controlPlayback = true,
                skipTrack = true,
                addOwnTracks = true,
                manageQueue = true,
                switchRadio = true,
                chatReaction = true,
                shareInvite = true,
            )
            guestPerms = RolePerms(
                controlPlayback = true,
                skipTrack = true,
                addOwnTracks = false,
                manageQueue = false,
                switchRadio = false,
                chatReaction = true,
                shareInvite = false,
            )
        } else {
            memberPerms = radioMemberPerms()
            guestPerms = radioGuestPerms()
        }
    }

    private fun applyRolePermsJson(target: RolePerms, obj: JsonObject) {
        obj["controlPlayback"]?.jsonPrimitive?.booleanOrNull?.let { target.controlPlayback = it }
        obj["skipTrack"]?.jsonPrimitive?.booleanOrNull?.let { target.skipTrack = it }
        obj["addOwnTracks"]?.jsonPrimitive?.booleanOrNull?.let { target.addOwnTracks = it }
        obj["manageQueue"]?.jsonPrimitive?.booleanOrNull?.let { target.manageQueue = it }
        obj["switchRadio"]?.jsonPrimitive?.booleanOrNull?.let { target.switchRadio = it }
        obj["chatReaction"]?.jsonPrimitive?.booleanOrNull?.let { target.chatReaction = it }
        obj["shareInvite"]?.jsonPrimitive?.booleanOrNull?.let { target.shareInvite = it }
    }

    private fun radioMemberPerms() = RolePerms(
        controlPlayback = false,
        skipTrack = false,
        addOwnTracks = false,
        manageQueue = false,
        switchRadio = false,
        chatReaction = true,
        shareInvite = true,
    )

    private fun radioGuestPerms() = RolePerms(
        controlPlayback = false,
        skipTrack = false,
        addOwnTracks = false,
        manageQueue = false,
        switchRadio = false,
        chatReaction = true,
        shareInvite = false,
    )

    private fun isRateLimited(ip: String): Boolean {
        if (ip.isBlank() || ip == "127.0.0.1" || ip == "::1") return false
        val list = failedJoinsByIp[ip] ?: return false
        val cutoff = System.currentTimeMillis() - RATE_LIMIT_WINDOW_MS
        synchronized(list) {
            list.removeIf { it < cutoff }
            return list.size >= MAX_FAILED_JOIN_ATTEMPTS
        }
    }

    private fun recordFailedJoin(ip: String) {
        if (ip.isBlank() || ip == "127.0.0.1" || ip == "::1") return
        val list = failedJoinsByIp.computeIfAbsent(ip) { mutableListOf() }
        synchronized(list) {
            list.add(System.currentTimeMillis())
        }
    }

    private fun extractBearer(authHeader: String?): String? {
        if (authHeader.isNullOrBlank()) return null
        val trimmed = authHeader.trim()
        return if (trimmed.startsWith("Bearer ", ignoreCase = true)) {
            trimmed.substring(7).trim().takeIf { it.isNotEmpty() }
        } else null
    }

    private fun parseBodyJson(bytes: ByteArray): JsonObject? {
        if (bytes.isEmpty()) return buildJsonObject {}
        val raw = String(bytes, StandardCharsets.UTF_8)
        return runCatching { json.parseToJsonElement(raw).jsonObject }.getOrNull()
    }

    private fun parseRangeHeader(header: String?): Pair<Long, Long?> {
        if (header.isNullOrBlank() || !header.startsWith("bytes=", ignoreCase = true)) return 0L to null
        val spec = header.substring(6).substringBefore(',').trim()
        val parts = spec.split('-', limit = 2)
        val start = parts.getOrNull(0)?.trim()?.toLongOrNull()?.coerceAtLeast(0L) ?: 0L
        val end = parts.getOrNull(1)?.trim()?.toLongOrNull()
        val length = if (end != null && end >= start) (end - start + 1L) else null
        return start to length
    }

    private fun errorJson(message: String): JsonObject = buildJsonObject {
        put("message", message)
    }

    private fun writeJson(out: OutputStream, status: Int, reason: String, body: JsonObject) {
        val bytes = body.toString().toByteArray(StandardCharsets.UTF_8)
        val hdr = "HTTP/1.1 $status $reason\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            "Content-Length: ${bytes.size}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n"
        out.write(hdr.toByteArray(StandardCharsets.ISO_8859_1))
        out.write(bytes)
        out.flush()
    }

    private fun readHttpHeaderBytes(input: InputStream): ByteArray? {
        val baos = ByteArrayOutputStream(512)
        var state = 0
        while (baos.size() < MAX_HEADER_BYTES) {
            val b = input.read()
            if (b < 0) return null
            baos.write(b)
            state = when (state) {
                0 -> if (b == '\r'.code) 1 else 0
                1 -> if (b == '\n'.code) 2 else if (b == '\r'.code) 1 else 0
                2 -> if (b == '\r'.code) 3 else 0
                3 -> if (b == '\n'.code) return baos.toByteArray() else if (b == '\r'.code) 1 else 0
                else -> 0
            }
        }
        return null
    }

    private fun readExact(input: InputStream, count: Int): ByteArray? {
        val buf = ByteArray(count)
        var offset = 0
        while (offset < count) {
            val n = input.read(buf, offset, count - offset)
            if (n < 0) return null
            offset += n
        }
        return buf
    }

    private data class WsFrame(val opcode: Int, val payload: ByteArray)

    private fun readWsFrame(input: InputStream): WsFrame? {
        val b0 = input.read()
        if (b0 < 0) return null
        val b1 = input.read()
        if (b1 < 0) return null
        val opcode = b0 and 0x0F
        val masked = (b1 and 0x80) != 0
        var len = (b1 and 0x7F).toLong()
        if (len == 126L) {
            val ext = readExact(input, 2) ?: return null
            len = (((ext[0].toInt() and 0xFF) shl 8) or (ext[1].toInt() and 0xFF)).toLong()
        } else if (len == 127L) {
            val ext = readExact(input, 8) ?: return null
            len = 0L
            for (i in 0 until 8) {
                len = (len shl 8) or (ext[i].toLong() and 0xFFL)
            }
        }
        if (len < 0L || len > MAX_WS_PAYLOAD_BYTES) return null
        val maskKey = if (masked) (readExact(input, 4) ?: return null) else null
        val payload = readExact(input, len.toInt()) ?: return null
        if (maskKey != null) {
            for (i in payload.indices) {
                payload[i] = (payload[i].toInt() xor maskKey[i % 4].toInt()).toByte()
            }
        }
        return WsFrame(opcode, payload)
    }

    private fun constantTimeEquals(a: String, b: String): Boolean =
        MessageDigest.isEqual(a.toByteArray(StandardCharsets.UTF_8), b.toByteArray(StandardCharsets.UTF_8))

    private fun randomHex(byteCount: Int): String {
        val bytes = ByteArray(byteCount)
        rng.nextBytes(bytes)
        return bytes.joinToString("") { "%02x".format(it) }
    }

    private fun randomToken(byteCount: Int): String {
        val bytes = ByteArray(byteCount)
        rng.nextBytes(bytes)
        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
    }

    private fun randomCode(length: Int): String {
        val chars = CharArray(length)
        for (i in 0 until length) {
            chars[i] = CODE_ALPHABET[rng.nextInt(CODE_ALPHABET.length)]
        }
        return String(chars)
    }
}
