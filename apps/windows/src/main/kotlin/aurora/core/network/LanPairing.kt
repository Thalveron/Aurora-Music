package aurora.core.network

import com.sun.jna.Library
import com.sun.jna.Native
import com.sun.jna.ptr.IntByReference
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.net.URI
import java.net.URLDecoder
import java.net.URLEncoder
import java.nio.ByteBuffer
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import aurora.core.audio.*
import aurora.core.i18n.*
import aurora.features.library.*
import aurora.features.playback.*
import aurora.features.servers.*

/**
 * Aurora LAN account pairing.
 *
 * The pending device is the host. It advertises a short-lived session over UDP and shows a
 * QR code and a six-digit code. The signed-in device connects directly over TCP, proves
 * knowledge of the code through the encrypted handshake, and only sends selected account
 * credentials after the pending device explicitly approves the request.
 *
 * Nothing here talks to the internet. The only secrets in the QR are the ephemeral session
 * public key and the one-time pairing code; account passwords and long-lived tokens never
 * enter the QR or the UDP advertisement.
 */
internal object LanPairingProtocol {
    const val VERSION = 1
    const val DISCOVERY_PORT = 47_831
    const val CODE_TTL_MS = 5 * 60_000L
    const val MAX_ATTEMPTS = 5
    const val MAX_FRAME = 512 * 1024
    const val MAX_ACCOUNTS = 32
    const val SAS_LABEL = "aurora-pair-sas-v1"
    const val KEY_INFO = "aurora-pair-key-v1"
}

@Serializable
internal data class PairingInvite(
    val version: Int = LanPairingProtocol.VERSION,
    val session: String,
    val host: String,
    val port: Int,
    val key: String,
    val code: String,
) {
    fun uri(): String {
        fun e(value: String) = URLEncoder.encode(value, Charsets.UTF_8)
        return "aurora://pair?version=$version&session=${e(session)}&host=${e(host)}&port=$port" +
            "&key=${e(key)}&code=${e(code)}"
    }

    companion object {
        fun parse(text: String): PairingInvite? {
            val raw = text.trim()
            if (!raw.startsWith("aurora://pair", ignoreCase = true)) return null
            val uri = runCatching { URI(raw) }.getOrNull() ?: return null
            val query = uri.rawQuery ?: return null
            val values = query.split('&').mapNotNull { part ->
                val at = part.indexOf('=')
                if (at <= 0) null else URLDecoder.decode(part.substring(0, at), Charsets.UTF_8) to
                    URLDecoder.decode(part.substring(at + 1), Charsets.UTF_8)
            }.toMap()
            val version = values["version"]?.toIntOrNull() ?: return null
            val session = values["session"].orEmpty()
            val host = values["host"].orEmpty()
            val port = values["port"]?.toIntOrNull() ?: return null
            val key = values["key"].orEmpty()
            val code = values["code"].orEmpty()
            if (version != LanPairingProtocol.VERSION) return null
            if (session.length !in 16..80 || host.isBlank() || host.length > 255) return null
            if (port !in 1..65_535 || !code.matches(Regex("\\d{6}"))) return null
            if (decodeKey(key) == null) return null
            return PairingInvite(version, session, host, port, key, code)
        }
    }
}

@Serializable
internal data class PairingBeacon(
    val version: Int = LanPairingProtocol.VERSION,
    val session: String,
    val host: String,
    val port: Int,
    val key: String,
    val device: String,
    val expiresAt: Long,
)

@Serializable
internal data class PairAccountMeta(
    val address: String,
    val user: String,
    val label: String = "",
    val protocol: String = "subsonic",
    val publicAddress: String = "",
    /** `password` for Subsonic, `token` for Jellyfin/Plex. */
    val credential: String = "password",
    val serverId: String = "",
    val remoteServerId: String = "",
)

@Serializable
internal data class PairAccountSecret(
    val meta: PairAccountMeta,
    val secret: String,
)

@Serializable
internal data class PairFailure(val label: String, val error: String)

@Serializable
internal data class PairResult(
    val imported: Int,
    val skipped: Int = 0,
    val failed: List<PairFailure> = emptyList(),
)

@Serializable
private data class PairHello(
    val version: Int = LanPairingProtocol.VERSION,
    val session: String,
    val source: String,
    val publicKey: String,
)

@Serializable
private data class PairAuth(val marker: String = "auth")

@Serializable
private data class PairReady(val target: String, val sas: String)

@Serializable
private data class PairRequest(val accounts: List<PairAccountMeta>)

@Serializable
private data class PairDecision(val approved: Boolean, val reason: String = "")

@Serializable
private data class PairTransfer(val accounts: List<PairAccountSecret>)

@Serializable
private data class PairWireResult(val result: PairResult)

private val pairingJson = Json {
    encodeDefaults = true
    ignoreUnknownKeys = true
}

private fun randomToken(bytes: Int): String {
    val data = ByteArray(bytes)
    SecureRandom().nextBytes(data)
    return Base64.getUrlEncoder().withoutPadding().encodeToString(data)
}

private fun generateX25519(): KeyPair = KeyPairGenerator.getInstance("X25519").generateKeyPair()

private fun decodeKey(value: String): java.security.PublicKey? = runCatching {
    val bytes = Base64.getUrlDecoder().decode(value)
    KeyFactory.getInstance("X25519").generatePublic(X509EncodedKeySpec(bytes))
}.getOrNull()

private fun agree(privateKey: java.security.PrivateKey, publicKey: java.security.PublicKey): ByteArray =
    KeyAgreement.getInstance("X25519").run {
        init(privateKey)
        doPhase(publicKey, true)
        generateSecret()
    }

private fun hkdf(ikm: ByteArray, salt: ByteArray, info: ByteArray, length: Int = 32): ByteArray {
    val mac = Mac.getInstance("HmacSHA256")
    mac.init(SecretKeySpec(salt, "HmacSHA256"))
    val prk = mac.doFinal(ikm)
    mac.init(SecretKeySpec(prk, "HmacSHA256"))
    val output = ByteArray(length)
    var previous = ByteArray(0)
    var offset = 0
    var counter = 1
    while (offset < length) {
        mac.reset()
        mac.update(previous)
        mac.update(info)
        mac.update(counter.toByte())
        previous = mac.doFinal()
        val take = minOf(previous.size, length - offset)
        previous.copyInto(output, offset, 0, take)
        offset += take
        counter++
    }
    return output
}

private fun deriveSessionKey(
    shared: ByteArray,
    session: String,
    code: String,
    targetPublic: String,
    sourcePublic: String,
): ByteArray {
    val salt = MessageDigest.getInstance("SHA-256").digest(
        ("aurora-pair-salt-v1|$session|$code").toByteArray(Charsets.UTF_8),
    )
    val info = (LanPairingProtocol.KEY_INFO + "|" + session + "|" + targetPublic + "|" + sourcePublic)
        .toByteArray(Charsets.UTF_8)
    return hkdf(shared, salt, info)
}

private fun sasFor(key: ByteArray): String {
    val mac = Mac.getInstance("HmacSHA256")
    mac.init(SecretKeySpec(key, "HmacSHA256"))
    val digest = mac.doFinal(LanPairingProtocol.SAS_LABEL.toByteArray(Charsets.UTF_8))
    val number = (ByteBuffer.wrap(digest, 0, 4).int.toLong() and 0x7fff_ffffL) % 1_000_000
    return "%06d".format(number)
}

private fun encryptFrame(key: ByteArray, session: String, value: String): String {
    val nonce = ByteArray(12)
    SecureRandom().nextBytes(nonce)
    val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
    cipher.updateAAD(session.toByteArray(Charsets.UTF_8))
    val encrypted = cipher.doFinal(value.toByteArray(Charsets.UTF_8))
    val combined = ByteArray(nonce.size + encrypted.size)
    nonce.copyInto(combined)
    encrypted.copyInto(combined, nonce.size)
    return Base64.getUrlEncoder().withoutPadding().encodeToString(combined)
}

private fun decryptFrame(key: ByteArray, session: String, value: String): String {
    val combined = Base64.getUrlDecoder().decode(value)
    require(combined.size > 12) { "invalid encrypted frame" }
    val nonce = combined.copyOfRange(0, 12)
    val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
    cipher.updateAAD(session.toByteArray(Charsets.UTF_8))
    return cipher.doFinal(combined, 12, combined.size - 12).toString(Charsets.UTF_8)
}

private fun writeFrame(out: DataOutputStream, value: String) {
    val bytes = value.toByteArray(Charsets.UTF_8)
    require(bytes.size <= LanPairingProtocol.MAX_FRAME) { "pairing frame too large" }
    out.writeInt(bytes.size)
    out.write(bytes)
    out.flush()
}

private inline fun <reified T> readFrame(input: DataInputStream): T {
    val length = input.readInt()
    require(length in 1..LanPairingProtocol.MAX_FRAME) { "invalid pairing frame" }
    val bytes = ByteArray(length)
    input.readFully(bytes)
    return pairingJson.decodeFromString<T>(bytes.toString(Charsets.UTF_8))
}

private fun writeEncrypted(out: DataOutputStream, key: ByteArray, session: String, value: String) {
    // The encrypted payload is a JSON string, because readFrame<T> decodes JSON on both
    // plaintext and encrypted frames.
    writeFrame(out, pairingJson.encodeToString(encryptFrame(key, session, value)))
}

private inline fun <reified T> readEncrypted(input: DataInputStream, key: ByteArray, session: String): T =
    pairingJson.decodeFromString<T>(decryptFrame(key, session, readFrame<String>(input)))

private fun isLanAddress(value: String): Boolean = runCatching {
    val address = InetAddress.getByName(value)
    address.isSiteLocalAddress || address.isLoopbackAddress
}.getOrDefault(false)

private interface Iphlpapi : Library {
    fun GetBestInterface(destination: Int, index: IntByReference): Int
}

private val iphlpapi: Iphlpapi? by lazy {
    runCatching { Native.load("iphlpapi", Iphlpapi::class.java) }.getOrNull()
}

private fun defaultRouteInterfaceIndex(): Int = runCatching {
    val index = IntByReference()
    // 8.8.8.8 is only a route lookup key; no packet is sent to it.
    if (iphlpapi?.GetBestInterface(0x08080808, index) == 0) index.value else 0
}.getOrDefault(0)

private fun siteLocalIPv4(iface: NetworkInterface?): String? = runCatching {
    if (iface == null || !iface.isUp || iface.isLoopback || iface.isPointToPoint) return null
    iface.inetAddresses.toList()
        .filterIsInstance<Inet4Address>()
        .firstOrNull { it.isSiteLocalAddress && !it.isLoopbackAddress && !it.isLinkLocalAddress }
        ?.hostAddress
}.getOrNull()

internal data class LanAddress(val host: String, val interfaceName: String, val defaultRoute: Boolean = false)

/**
 * Every LAN-usable IPv4 address, with the Windows default-route interface first. A Hyper-V
 * switch can be the real uplink, so virtual adapters are listed rather than silently dropped;
 * the UI lets the user pick the one that the phone can actually reach.
 */
internal fun lanAddresses(): List<LanAddress> = runCatching {
    val defaultIndex = defaultRouteInterfaceIndex()
    NetworkInterface.getNetworkInterfaces().toList()
        .filter { it.isUp && !it.isLoopback && !it.isPointToPoint }
        .flatMap { iface ->
            iface.inetAddresses.toList()
                .filterIsInstance<Inet4Address>()
                .filter { it.isSiteLocalAddress && !it.isLoopbackAddress && !it.isLinkLocalAddress }
                .map {
                    LanAddress(
                        it.hostAddress.orEmpty(),
                        iface.displayName.ifBlank { iface.name },
                        defaultRoute = defaultIndex > 0 && iface.index == defaultIndex,
                    )
                }
        }
        .filter { it.host.isNotBlank() }
        .distinctBy(LanAddress::host)
        .sortedWith(compareBy<LanAddress> { if (it.defaultRoute) 0 else 1 }.thenBy {
            val name = it.interfaceName.lowercase()
            when {
                name.contains("vmware") || name.contains("virtualbox") || name.contains("docker") -> 2
                name.contains("wsl") || name.contains("default switch") -> 1
                else -> 0
            }
        }.thenBy { it.host })
}.getOrDefault(emptyList())

/**
 * Pick the address Windows actually routes through. Hyper-V external switches expose their
 * uplink as a vEthernet adapter and are valid; VMware/WSL/Default-Switch adapters are only a
 * fallback when no default-route IPv4 exists. This prevents the first enumerated virtual NIC
 * from being advertised to a phone.
 */
private fun localLanHost(): String {
    val defaultIndex = defaultRouteInterfaceIndex()
    val defaultAddress = runCatching { NetworkInterface.getByIndex(defaultIndex) }.getOrNull()
        .let(::siteLocalIPv4)
    if (defaultAddress != null) return defaultAddress

    return runCatching {
        NetworkInterface.getNetworkInterfaces().toList()
            .filter { it.isUp && !it.isLoopback && !it.isPointToPoint }
            .sortedBy { iface ->
                val name = (iface.name + " " + iface.displayName).lowercase()
                when {
                    "vmware" in name || "virtualbox" in name || "docker" in name -> 30
                    "wsl" in name || "default switch" in name || "默认开关" in name -> 20
                    else -> 0
                }
            }
            .firstNotNullOfOrNull(::siteLocalIPv4)
    }.getOrNull() ?: "127.0.0.1"
}

/** A request waiting for the pending device's explicit approval. */
internal class PendingPairing internal constructor(
    val sourceName: String,
    val accounts: List<PairAccountMeta>,
    val sas: String,
) {
    private val decision = CompletableDeferred<Boolean>()
    internal val answered get() = decision.isCompleted

    /** Subsonic has no independent device token, so its password needs explicit consent. */
    val requiresPasswordConsent: Boolean get() = accounts.any { it.credential == "password" }

    fun approve(passwordConsent: Boolean = !requiresPasswordConsent) {
        require(!requiresPasswordConsent || passwordConsent) {
            "The receiver must explicitly consent to password-based accounts"
        }
        decision.complete(true)
    }

    fun deny() { decision.complete(false) }
    internal suspend fun awaitDecision(): Boolean =
        withTimeoutOrNull(LanPairingProtocol.CODE_TTL_MS) { decision.await() } ?: false
}

/**
 * Pending-device side. Start it only while the authorization dialog is open; close it when
 * the dialog is dismissed, after success, or after the code expires.
 */
internal class LanPairingHost(
    private val deviceName: String,
    private val onRequest: (PendingPairing) -> Unit,
    private val onImport: suspend (List<PairAccountSecret>) -> PairResult,
    private val onFinished: (PairResult) -> Unit = {},
    private val onProblem: (String) -> Unit = {},
    bindHost: String? = null,
) : AutoCloseable {
    private val random = SecureRandom()
    private val session = randomToken(18)
    private val code = "%06d".format(random.nextInt(1_000_000))
    private val keyPair = generateX25519()
    private val publicKey = Base64.getUrlEncoder().withoutPadding().encodeToString(keyPair.public.encoded)
    private val expiresAt = System.currentTimeMillis() + LanPairingProtocol.CODE_TTL_MS
    private val active = AtomicBoolean(true)
    private val attempts = AtomicInteger(0)
    private val host = bindHost?.takeIf(::isLanAddress) ?: localLanHost()
    private val server = ServerSocket(0, 20, InetAddress.getByName(host))
    private val discovery = DatagramSocket()
    private var acceptThread: Thread? = null
    private var advertiseThread: Thread? = null

    val invite = PairingInvite(
        session = session, host = host, port = server.localPort, key = publicKey, code = code,
    )

    internal val isActive: Boolean get() = active.get()

    init {
        server.soTimeout = 900
        discovery.broadcast = true
    }

    fun start() {
        acceptThread = Thread({ acceptLoop() }, "aurora-pair-accept").apply {
            isDaemon = true
            start()
        }
        advertiseThread = Thread({ advertiseLoop() }, "aurora-pair-advertise").apply {
            isDaemon = true
            start()
        }
    }

    private fun beacon(): PairingBeacon = PairingBeacon(
        session = session, host = host, port = server.localPort, key = publicKey,
        device = deviceName, expiresAt = expiresAt,
    )

    private fun advertiseLoop() {
        val target = InetAddress.getByName("255.255.255.255")
        while (active.get() && System.currentTimeMillis() < expiresAt) {
            runCatching {
                val bytes = pairingJson.encodeToString(beacon()).toByteArray(Charsets.UTF_8)
                discovery.send(DatagramPacket(bytes, bytes.size, target, LanPairingProtocol.DISCOVERY_PORT))
            }
            Thread.sleep(900)
        }
    }

    private val peerSlots = java.util.concurrent.Semaphore(8)
    private val rateLimiter = PeerRateLimiter(maxPerWindow = 12, windowMs = 60_000L)

    private fun acceptLoop() {
        while (active.get()) {
            if (System.currentTimeMillis() >= expiresAt) {
                fail("Pairing code expired")
                return
            }
            try {
                val socket = server.accept()
                val ip = socket.inetAddress.hostAddress.orEmpty()
                if (!isLanAddress(ip) || !rateLimiter.allow(ip) || !peerSlots.tryAcquire()) {
                    runCatching { socket.close() }
                    continue
                }
                Thread({
                    try {
                        socket.use { peer ->
                            peer.soTimeout = 4_000
                            runBlocking { handle(peer) }
                        }
                    } catch (_: SocketTimeoutException) {
                        // Peer stalled before completing handshake.
                    } catch (_: Exception) {
                        if (!active.get()) return@Thread
                        if (System.currentTimeMillis() >= expiresAt) {
                            fail(tr("配对码已过期", "Pairing code expired"))
                        }
                    } finally {
                        peerSlots.release()
                    }
                }, "aurora-pairing-peer").apply { isDaemon = true; start() }
            } catch (_: SocketTimeoutException) {
                // Re-check expiry and keep advertising.
            } catch (e: Exception) {
                if (!active.get()) return
                if (System.currentTimeMillis() >= expiresAt) {
                    fail(tr("配对码已过期", "Pairing code expired"))
                    return
                }
            }
        }
    }

    private suspend fun handle(socket: Socket) {
        val input = DataInputStream(socket.getInputStream().buffered())
        val output = DataOutputStream(socket.getOutputStream().buffered())
        val hello = readFrame<PairHello>(input)
        require(System.currentTimeMillis() < expiresAt) { "Pairing code expired" }
        require(hello.version == LanPairingProtocol.VERSION) { "Unsupported pairing protocol version" }
        require(hello.session == session) { "Pairing session not found" }
        require(hello.source.isNotBlank() && hello.source.length <= 80) { "Invalid device name" }
        val sourceKey = decodeKey(hello.publicKey) ?: error("Invalid ephemeral public key")
        val shared = agree(keyPair.private, sourceKey)
        val key = deriveSessionKey(shared, session, code, publicKey, hello.publicKey)

        // Pre-reserve attempt slot before crypto verification to prevent concurrent bursts exceeding MAX_ATTEMPTS.
        val currentAttempts = attempts.incrementAndGet()
        if (currentAttempts > LanPairingProtocol.MAX_ATTEMPTS) {
            fail("Too many incorrect pairing codes; the session is invalid")
            return
        }
        try {
            readEncrypted<PairAuth>(input, key, session)
            attempts.decrementAndGet()
            socket.soTimeout = 20_000
        } catch (e: Exception) {
            val left = (LanPairingProtocol.MAX_ATTEMPTS - currentAttempts).coerceAtLeast(0)
            if (left == 0) {
                fail("Too many incorrect pairing codes; the session is invalid")
            } else {
                onProblem("Wrong pairing code; $left attempt(s) left")
            }
            return
        }

        val ready = PairReady(deviceName, sasFor(key))
        writeEncrypted(output, key, session, pairingJson.encodeToString(ready))

        val request = readEncrypted<PairRequest>(input, key, session)
        require(request.accounts.isNotEmpty()) { "No server account was selected" }
        require(request.accounts.size <= LanPairingProtocol.MAX_ACCOUNTS) { "Too many accounts" }
        request.accounts.forEach {
            require(it.address.isNotBlank() && it.address.length <= 2048) { "Invalid server address" }
            require(it.user.isNotBlank() && it.user.length <= 256) { "Invalid account name" }
            require(it.protocol in setOf("subsonic", "jellyfin", "plex")) { "Unsupported server protocol" }
            require(it.credential in setOf("password", "token")) { "Unsupported credential type" }
            // A sender must not label a Subsonic password as a token to bypass the receiver's
            // explicit password-consent step, or vice versa.
            require((it.protocol == "subsonic") == (it.credential == "password")) {
                "Credential type does not match the server protocol"
            }
        }

        val pending = PendingPairing(hello.source, request.accounts, ready.sas)
        onRequest(pending)
        if (!pending.awaitDecision()) {
            writeEncrypted(output, key, session, pairingJson.encodeToString(PairDecision(false, "Denied by the pending device")))
            fail("The pairing request was denied")
            return
        }
        require(System.currentTimeMillis() < expiresAt) { "Pairing code expired" }
        writeEncrypted(output, key, session, pairingJson.encodeToString(PairDecision(true)))

        val transfer = readEncrypted<PairTransfer>(input, key, session)
        require(transfer.accounts.size <= LanPairingProtocol.MAX_ACCOUNTS) { "Too many accounts" }
        val requested = request.accounts.map { it.address + "\u0000" + it.user }.toSet()
        require(transfer.accounts.all { it.meta.address + "\u0000" + it.meta.user in requested }) {
            "The transfer contains an account that was not requested"
        }
        require(transfer.accounts.all { it.secret.isNotEmpty() && it.secret.length <= 16_384 }) {
            "Invalid account credential"
        }
        val result = runCatching { onImport(transfer.accounts) }
            .getOrElse {
                PairResult(0, failed = transfer.accounts.map { a -> PairFailure(a.meta.label.ifBlank { a.meta.user }, it.localizedMessage ?: "Import failed") })
            }
        writeEncrypted(output, key, session, pairingJson.encodeToString(PairWireResult(result)))
        active.set(false)
        onFinished(result)
        close()
    }

    private fun fail(message: String) {
        if (!active.compareAndSet(true, false)) return
        onProblem(message)
        close()
    }

    override fun close() {
        active.set(false)
        runCatching { discovery.close() }
        runCatching { server.close() }
    }
}

/** Signed-in-device side. All calls block; run them on Dispatchers.IO. */
internal object LanPairingSource {
    fun discover(timeoutMs: Long = 3_500): List<PairingBeacon> {
        val found = LinkedHashMap<String, PairingBeacon>()
        DatagramSocket(null).use { socket ->
            socket.reuseAddress = true
            socket.bind(InetSocketAddress(LanPairingProtocol.DISCOVERY_PORT))
            socket.soTimeout = 300
            val deadline = System.currentTimeMillis() + timeoutMs
            val buffer = ByteArray(8 * 1024)
            while (System.currentTimeMillis() < deadline) {
                try {
                    val packet = DatagramPacket(buffer, buffer.size)
                    socket.receive(packet)
                    val beacon = runCatching {
                        pairingJson.decodeFromString<PairingBeacon>(
                            String(packet.data, packet.offset, packet.length, Charsets.UTF_8),
                        )
                    }.getOrNull() ?: continue
                    if (beacon.version != LanPairingProtocol.VERSION) continue
                    if (beacon.expiresAt <= System.currentTimeMillis()) continue
                    if (decodeKey(beacon.key) == null) continue
                    if (!isLanAddress(beacon.host)) continue
                    found[beacon.session] = beacon
                } catch (_: SocketTimeoutException) {
                    // Keep listening until the deadline.
                }
            }
        }
        return found.values.sortedBy { it.device.lowercase() }
    }

    /**
     * Performs the encrypted handshake and transfers only the selected accounts. The target
     * must approve the request before any secret is sent.
     */
    fun pair(
        target: PairingBeacon,
        code: String,
        sourceName: String,
        accounts: List<PairAccountSecret>,
        onStatus: (String) -> Unit = {},
        onSas: (String) -> Unit = {},
    ): PairResult {
        require(code.matches(Regex("\\d{6}"))) { "The pairing code must contain six digits" }
        require(isLanAddress(target.host)) { "Pairing is LAN-only" }
        require(accounts.isNotEmpty()) { "Select at least one server account" }
        require(accounts.size <= LanPairingProtocol.MAX_ACCOUNTS) { "Too many accounts" }
        val keyPair = generateX25519()
        val sourcePublic = Base64.getUrlEncoder().withoutPadding().encodeToString(keyPair.public.encoded)
        val targetKey = decodeKey(target.key) ?: error("Invalid target ephemeral public key")
        Socket().use { socket ->
            socket.connect(InetSocketAddress(target.host, target.port), 5_000)
            // The receiver may take up to its five-minute pairing window to approve.
            socket.soTimeout = (LanPairingProtocol.CODE_TTL_MS + 10_000).toInt()
            val input = DataInputStream(socket.getInputStream().buffered())
            val output = DataOutputStream(socket.getOutputStream().buffered())
            onStatus("Establishing an end-to-end encrypted connection...")
            writeFrame(output, pairingJson.encodeToString(PairHello(session = target.session, source = sourceName, publicKey = sourcePublic)))
            val key = deriveSessionKey(agree(keyPair.private, targetKey), target.session, code, target.key, sourcePublic)
            writeEncrypted(output, key, target.session, pairingJson.encodeToString(PairAuth()))
            val ready = readEncrypted<PairReady>(input, key, target.session)
            onSas(ready.sas)
            onStatus("Waiting for ${ready.target} to confirm...")
            writeEncrypted(output, key, target.session, pairingJson.encodeToString(PairRequest(accounts.map { it.meta })))
            val decision = readEncrypted<PairDecision>(input, key, target.session)
            if (!decision.approved) error(decision.reason.ifBlank { "The target denied the request" })
            onStatus("Confirmed; transferring encrypted credentials...")
            writeEncrypted(output, key, target.session, pairingJson.encodeToString(PairTransfer(accounts)))
            return readEncrypted<PairWireResult>(input, key, target.session).result
        }
    }

    fun inviteBeacon(invite: PairingInvite): PairingBeacon = PairingBeacon(
        session = invite.session, host = invite.host, port = invite.port, key = invite.key,
        device = "QR code device", expiresAt = System.currentTimeMillis() + LanPairingProtocol.CODE_TTL_MS,
    )
}

internal suspend fun importPairedAccounts(d: Desk, accounts: List<PairAccountSecret>): PairResult {
    val failures = mutableListOf<PairFailure>()
    val accepted = mutableListOf<Account>()
    var skipped = 0
    for (item in accounts) {
        val meta = item.meta
        val safePublicAddress = try {
            publicServer(meta.publicAddress)
        } catch (e: Exception) {
            failures += PairFailure(
                meta.label.ifBlank { meta.user },
                e.localizedMessage ?: tr("公网地址必须使用 HTTPS", "Public address requires HTTPS"),
            )
            continue
        }
        val normalizedAddress = try {
            HttpClients.validateServerBaseUrl(meta.address)
        } catch (e: Exception) {
            failures += PairFailure(
                meta.label.ifBlank { meta.user },
                e.localizedMessage ?: tr("服务器地址无效", "Invalid server address"),
            )
            continue
        }
        val proto = meta.protocol.trim().lowercase().ifBlank { "subsonic" }
        var probeEndpoint = normalizedAddress
        if (ServerEndpointResolver.isCleartextHttpUrl(normalizedAddress)) {
            val lanVerified = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                ServerEndpointResolver.verifyLanIdentityForProtocol(
                    protocol = proto,
                    lanUrl = normalizedAddress,
                    expectedRemoteServerId = meta.remoteServerId,
                    hasPublicFallback = safePublicAddress.isNotEmpty(),
                )
            }
            if (!lanVerified) {
                if (safePublicAddress.isNotEmpty()) {
                    probeEndpoint = safePublicAddress
                } else {
                    failures += PairFailure(
                        meta.label.ifBlank { meta.user },
                        tr("局域网服务器身份校验未通过，已拒绝发送明文凭据", "LAN server identity check failed; refused to send cleartext credentials"),
                    )
                    continue
                }
            }
        }
        try {
            val (effectiveUser, resolvedRemoteId, secretToStore) = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                when (proto) {
                    "subsonic" -> {
                        val api = Subsonic(probeEndpoint, meta.user, item.secret).apply { ping() }
                        val rid = meta.remoteServerId.ifBlank {
                            ServerEndpointResolver.fetchSubsonicServerIdentityId(probeEndpoint).orEmpty()
                        }
                        Triple(api.user, rid, item.secret)
                    }
                    "jellyfin", "emby" -> {
                        val api = Jellyfin(probeEndpoint, item.secret).apply { ping() }
                        val resolvedUser = api.resolveAuthenticatedUser(meta.user)
                        val rid = meta.remoteServerId.ifBlank {
                            Jellyfin.fetchPublicServerId(probeEndpoint).orEmpty()
                        }
                        Triple(resolvedUser, rid, api.token)
                    }
                    "plex" -> {
                        val api = Plex(probeEndpoint, item.secret).apply { ping() }
                        val resolvedUser = meta.user.trim().takeIf { it.isNotEmpty() && !it.equals("plex", ignoreCase = true) }
                            ?: api.resolveUserIdentifier()
                        val rid = meta.remoteServerId.ifBlank {
                            Plex.fetchMachineIdentifier(probeEndpoint).orEmpty()
                        }
                        Triple(resolvedUser, rid, item.secret)
                    }
                    else -> error("unsupported protocol")
                }
            }
            val derivedServerId = ServerScopedId.deriveServerId(proto, normalizedAddress, effectiveUser, meta.serverId)
            val candidate = Account(
                address = normalizedAddress,
                user = effectiveUser,
                label = meta.label,
                enabled = true,
                protocol = if (proto == "emby") "jellyfin" else proto,
                publicAddress = safePublicAddress,
                serverId = derivedServerId,
                remoteServerId = resolvedRemoteId,
            )
            if (d.session.accounts.any { it.key == candidate.key || it.effectiveServerId == candidate.effectiveServerId }) {
                skipped++
                continue
            }
            kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                d.file.rememberLoginForAccount(candidate, secretToStore)
            }
            accepted += candidate
        } catch (cancel: kotlinx.coroutines.CancellationException) {
            throw cancel
        } catch (error: Exception) {
            failures += PairFailure(
                meta.label.ifBlank { meta.user },
                error.localizedMessage ?: tr("验证失败", "Validation failed"),
            )
        }
    }
    if (accepted.isNotEmpty()) {
        d.updateSession { s -> s.copy(accounts = s.accounts + accepted) }
        d.connectAccounts()
        val keys = accepted.map { it.key }.toSet()
        val deadline = System.currentTimeMillis() + 8_000
        while (System.currentTimeMillis() < deadline &&
            keys.any { it !in d.connections && it !in d.jellyfinConnections && it !in d.plexConnections }
        ) {
            kotlinx.coroutines.delay(100)
        }
        d.scanAll()
    }
    return PairResult(accepted.size, skipped, failures)
}
