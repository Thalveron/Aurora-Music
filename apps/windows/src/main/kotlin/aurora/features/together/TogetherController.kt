package aurora

import aurora.together.TogetherBeacon
import aurora.together.TogetherClient
import aurora.together.TogetherControlCommand
import aurora.together.TogetherDevice
import aurora.together.TogetherDiscovery
import aurora.together.TogetherHost
import aurora.together.TogetherInvite
import aurora.together.TogetherMediaInfo
import aurora.together.TogetherMediaProxy
import aurora.together.TogetherMemberView
import aurora.together.TogetherPendingJoin
import aurora.together.TogetherPlatform
import aurora.together.TogetherProtocol
import aurora.together.TogetherRoom
import aurora.together.TogetherSettings
import aurora.together.TogetherSnapshot
import aurora.together.TogetherTrack
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID
import java.util.concurrent.atomic.AtomicBoolean

internal enum class TogetherRole { NONE, HOST, MEMBER }

/**
 * App-level bridge between the existing Desk/player and the together protocol. It is not
 * torn down when the together page leaves the composition.
 */
internal class TogetherController(
    private val d: Desk,
    private val scope: CoroutineScope,
    private val mainDispatcher: CoroutineDispatcher =
        scope.coroutineContext[CoroutineDispatcher] ?: Dispatchers.Default,
    deviceOverride: TogetherDevice? = null,
) {
    var role = TogetherRole.NONE
        private set
    var snapshot : TogetherSnapshot? = null
        private set
    var pending: List<TogetherPendingJoin> = emptyList()
        private set
    var members: List<TogetherMemberView> = emptyList()
        private set
    var invite : TogetherInvite? = null
        private set
    var memberInvite : TogetherInvite? = null
        private set
    var roomCode = ""
    var personalPaused = false
        private set
    var status = ""
        private set
    var error = ""
        private set
    var discovered: List<TogetherBeacon> = emptyList()
        private set
    var discovering = false
        private set
    var busy = false
        private set
    val localAddresses: List<String> get() = lanAddresses().map { it.host }

    private var host: TogetherHost? = null
    private var client: TogetherClient? = null
    private var proxy: TogetherMediaProxy? = null
    private var mediaInfo: TogetherMediaInfo? = null
    private var previousSession: Session? = null
    private var syncJob: Job? = null
    private var lastTrackKey: String? = null
    private var lastPlaying: Boolean? = null
    private val departing = AtomicBoolean(false)

    private val device = deviceOverride ?: TogetherDevice(
        deviceId = stableDeviceId(),
        name = d.session.displayName.ifBlank { tr("Windows 设备", "Windows device") }.take(80),
        platform = TogetherPlatform.WINDOWS.wire,
    )

    private fun stableDeviceId(): String {
        val host = runCatching { java.net.InetAddress.getLocalHost().hostName }.getOrDefault("aurora")
        val user = System.getProperty("user.name").orEmpty()
        return UUID.nameUUIDFromBytes("aurora-together|$host|$user".toByteArray()).toString()
    }

    fun create(settings: TogetherSettings, bindHost: String? = null): Boolean {
        leave()
        val address = bindHost?.takeIf { it.isNotBlank() }
            ?: localAddresses.firstOrNull()
            ?: "127.0.0.1"
        return runCatching {
            val room = TogetherRoom(device, settings.normalized(device.name))
            val media = DeskTogetherMediaSource(d)
            val newHost = TogetherHost(
                room = room,
                hostAddress = address,
                mediaSource = media,
                coverProvider = { currentCoverJpeg() },
                onCommand = { command -> applyCreatorCommand(command) },
                onPending = { join -> scope.launch(mainDispatcher) { refreshHost() } },
                onMemberChanged = { scope.launch(mainDispatcher) { refreshHost() } },
                onError = { message -> scope.launch(mainDispatcher) { error = message } },
            )
            newHost.start()
            host = newHost
            role = TogetherRole.HOST
            personalPaused = false
            d.setPersonalMute(false)
            roomCode = room.roomCode
            invite = newHost.invite
            status = tr("房间已创建，等待设备加入。", "Room created; waiting for devices.")
            snapshot = room.snapshotFor(room.creatorSession())
            members = room.members()
            pending = room.pendingJoins()
            syncJob?.cancel()
            syncJob = scope.launch {
                while (role == TogetherRole.HOST) {
                    runCatching { publishCreatorSnapshot() }
                    delay(500)
                }
            }
            true
        }.getOrElse {
            error = it.localizedMessage ?: "create room failed"
            false
        }
    }

    private fun publishCreatorSnapshot() {
        val room = host?.room ?: return
        val sourceQueue = d.session.queue.take(500)
        val queue = sourceQueue.map(::toTogetherTrack)
        val index = d.session.index.coerceIn(0, (queue.size - 1).coerceAtLeast(0))
        val track = queue.getOrNull(index)
        room.setPlayback(
            track = track,
            index = index,
            positionMs = d.position,
            playing = d.playing,
            loop = d.session.loop.name.lowercase(),
            shuffle = d.session.shuffle,
            queue = queue,
            lyrics = d.cues.map { aurora.together.TogetherLyricLine(it.at, it.text) }.take(2_000),
        )
        if (room.settings.memberAddSongs) {
            val catalog = d.allSongs().asSequence()
                .distinctBy { it.key }
                .take(300)
                .map(::toTogetherTrack)
                .toList()
            room.setCatalog(catalog)
        } else {
            room.setCatalog(emptyList())
        }
        snapshot = host?.publish() ?: room.snapshotFor(room.creatorSession())
        members = room.members()
    }

    fun joinInvite(value: TogetherInvite) {
        leave()
        busy = true
        role = TogetherRole.MEMBER
        status = tr("正在连接房间…", "Connecting to the room…")
        val c = TogetherClient(
            roomId = value.roomId,
            host = value.host,
            port = value.port,
            expectedPublicKey = value.publicKey,
            authMode = TogetherProtocol.AUTH_INVITE,
            inviteSecret = value.secret,
            device = device,
            onPending = { requestId ->
                scope.launch(mainDispatcher) {
                    status = tr("等待创建者确认加入…", "Waiting for the creator to approve…")
                }
            },
            onAccepted = { accepted ->
                scope.launch(mainDispatcher) { applySnapshot(accepted, accepted = true) }
            },
            onReconnected = { accepted ->
                scope.launch(mainDispatcher) {
                    proxy?.close()
                    proxy = null
                    applySnapshot(accepted, accepted = false)
                    status = tr("已重新连接房间。", "Reconnected to the room.")
                }
            },
            onReconnecting = { attempt, maxAttempts ->
                scope.launch(mainDispatcher) {
                    status = tf("连接中断，正在重连 %d/%d…", "Connection lost; reconnecting %d/%d…", attempt, maxAttempts)
                }
            },
            onMedia = { info ->
                mediaInfo = info
                scope.launch(mainDispatcher) { status = tr("已连接，正在准备音频…", "Connected; preparing audio…") }
            },
            onInvite = { value ->
                scope.launch(mainDispatcher) { memberInvite = value }
            },
            onSnapshot = { value2 ->
                scope.launch(mainDispatcher) { applySnapshot(value2, accepted = false) }
            },
            onRemoved = {
                scope.launch(mainDispatcher) {
                    leave()
                    error = tr("你已被创建者移出房间。", "You were removed from the room by the creator.")
                }
            },
            onEnded = {
                scope.launch(mainDispatcher) {
                    leave()
                    error = tr("房间已结束。", "The room has ended.")
                }
            },
            onConnectionLost = { message ->
                scope.launch(mainDispatcher) {
                    val lost = snapshot == null || role == TogetherRole.MEMBER
                    if (lost) leave()
                    error = message
                }
            },
            onError = { message ->
                scope.launch(mainDispatcher) {
                    if (snapshot == null && role == TogetherRole.MEMBER) leave()
                    error = message
                    status = tr("连接失败。", "Connection failed.")
                    busy = false
                }
            },
        )
        client = c
        scope.launch(Dispatchers.IO) {
            c.connect()
            withContext(mainDispatcher) { busy = false }
        }
    }

    fun joinNearby(beacon: TogetherBeacon, code: String) {
        leave()
        busy = true
        role = TogetherRole.MEMBER
        status = tr("正在连接房间…", "Connecting to the room…")
        val c = TogetherClient(
            roomId = beacon.roomId,
            host = beacon.host,
            port = beacon.port,
            expectedPublicKey = beacon.publicKey,
            authMode = TogetherProtocol.AUTH_CODE,
            roomCode = code,
            device = device,
            onPending = {
                scope.launch(mainDispatcher) {
                    status = tr("等待创建者确认加入…", "Waiting for the creator to approve…")
                }
            },
            onAccepted = { accepted ->
                scope.launch(mainDispatcher) { applySnapshot(accepted, accepted = true) }
            },
            onReconnected = { accepted ->
                scope.launch(mainDispatcher) {
                    proxy?.close()
                    proxy = null
                    applySnapshot(accepted, accepted = false)
                    status = tr("已重新连接房间。", "Reconnected to the room.")
                }
            },
            onReconnecting = { attempt, maxAttempts ->
                scope.launch(mainDispatcher) {
                    status = tf("连接中断，正在重连 %d/%d…", "Connection lost; reconnecting %d/%d…", attempt, maxAttempts)
                }
            },
            onMedia = { info ->
                mediaInfo = info
            },
            onInvite = { value ->
                scope.launch(mainDispatcher) { memberInvite = value }
            },
            onSnapshot = { value ->
                scope.launch(mainDispatcher) { applySnapshot(value, accepted = false) }
            },
            onRemoved = {
                scope.launch(mainDispatcher) {
                    leave()
                    error = tr("你已被创建者移出房间。", "You were removed from the room by the creator.")
                }
            },
            onEnded = {
                scope.launch(mainDispatcher) {
                    leave()
                    error = tr("房间已结束。", "The room has ended.")
                }
            },
            onConnectionLost = { message ->
                scope.launch(mainDispatcher) {
                    if (snapshot == null || role == TogetherRole.MEMBER) leave()
                    error = message
                }
            },
            onError = { message ->
                scope.launch(mainDispatcher) {
                    if (snapshot == null && role == TogetherRole.MEMBER) leave()
                    error = message
                    status = tr("连接失败。", "Connection failed.")
                    busy = false
                }
            },
        )
        client = c
        scope.launch(Dispatchers.IO) {
            c.connect()
            withContext(mainDispatcher) { busy = false }
        }
    }

    fun discover() {
        if (discovering) return
        discovering = true
        scope.launch {
            try {
                discovered = withContext(Dispatchers.IO) {
                    runCatching { TogetherDiscovery.discover(2_500) }.getOrDefault(emptyList())
                }.filter { it.roomId != host?.room?.roomId }
            } finally {
                discovering = false
            }
        }
    }

    private fun applySnapshot(value: TogetherSnapshot, accepted: Boolean) {
        snapshot = value
        if (accepted) {
            previousSession = d.session
            busy = false
            status = tf("已加入「%s」。", "Joined “%s”.", value.roomName)
            error = ""
        }
        val info = mediaInfo
        if (info != null && proxy == null) {
            proxy = runCatching { TogetherMediaProxy(info.host, info.port, value.roomId, info.token) }.getOrNull()
        }
        val localProxy = proxy ?: return
        val remoteQueue = value.queue ?: listOfNotNull(value.playback.track)
        if (remoteQueue.isEmpty()) return
        val localQueue = remoteQueue.map { track ->
            Track(
                id = track.key,
                title = track.title,
                artist = track.artist,
                album = track.album,
                source = "",
                streamUrl = localProxy.url(track.key),
                durationMs = track.durationMs,
                format = track.format,
                coverId = track.coverKey,
            )
        }
        val currentKey = value.playback.track?.key
        val index = remoteQueue.indexOfFirst { it.key == currentKey }.coerceAtLeast(0)
        val keysChanged = d.session.queue.map { it.id } != localQueue.map { it.id }
        if (keysChanged) {
            d.update(d.session.copy(queue = localQueue, index = index))
            lastTrackKey = null
        }
        if (currentKey != lastTrackKey) {
            if (value.playback.playing) d.start(index, value.playback.positionMs)
            lastTrackKey = currentKey
            lastPlaying = value.playback.playing
            return
        }
        if (value.playback.playing != lastPlaying) {
            if (value.playback.playing) d.start(index, value.playback.positionMs) else d.toggle()
            lastPlaying = value.playback.playing
            return
        }
        if (value.playback.playing && d.track != null && kotlin.math.abs(d.position - value.playback.positionMs) > 1_200) {
            d.seek(value.playback.positionMs)
        }
    }

    fun sendControl(command: TogetherControlCommand): Boolean =
        if (role == TogetherRole.MEMBER) client?.sendCommand(command) == true else false

    private fun applyCreatorCommand(command: TogetherControlCommand): Boolean {
        scope.launch(mainDispatcher) {
            synchronized(d) {
                when (command) {
                    TogetherControlCommand.Play -> if (!d.playing) d.toggle()
                    TogetherControlCommand.Pause -> if (d.playing) d.toggle()
                    is TogetherControlCommand.Seek -> d.seek(command.positionMs)
                    TogetherControlCommand.Next -> d.advance(false)
                    TogetherControlCommand.Previous -> d.previous()
                    is TogetherControlCommand.AddTrack -> {
                        // A member can only add a track that is already available in the
                        // creator's room queue/library; no member file or URL is trusted.
                        (d.session.queue + d.library).firstOrNull { it.key == command.track.key }
                            ?.let { d.playNext(it) }
                    }
                    is TogetherControlCommand.SetLoop -> {
                        val mode = when (command.loop) {
                            "one" -> Loop.ONE
                            "all" -> Loop.ALL
                            else -> Loop.OFF
                        }
                        d.update(d.session.copy(loop = mode))
                    }
                    is TogetherControlCommand.SetShuffle -> d.update(d.session.copy(shuffle = command.shuffle))
                    is TogetherControlCommand.SetListening -> Unit
                }
            }
        }
        return true
    }

    fun approve(requestId: String, allow: Boolean) {
        host?.approve(requestId, allow)
        scope.launch(mainDispatcher) { refreshHost() }
    }

    fun remove(memberId: String) {
        host?.removeMember(memberId)
        scope.launch(mainDispatcher) { refreshHost() }
    }

    fun togglePersonalListening() {
        if (role == TogetherRole.NONE) return
        personalPaused = !personalPaused
        d.setPersonalMute(personalPaused)
        if (role == TogetherRole.MEMBER) {
            sendControl(TogetherControlCommand.SetListening(!personalPaused))
        } else {
            host?.room?.setCreatorListening(!personalPaused)
            scope.launch(mainDispatcher) { refreshHost() }
        }
    }

    fun updateSettings(settings: TogetherSettings) {
        val h = host ?: return
        // Publishing to every member performs socket writes. Keep them off the UI thread so
        // a slow/stalled member can never freeze the main window while the creator saves.
        scope.launch(Dispatchers.IO) {
            val result = runCatching { h.updateSettings(settings) }
            withContext(mainDispatcher) {
                result.onSuccess {
                    invite = h.invite
                    error = ""
                    refreshHost()
                }.onFailure {
                    error = it.localizedMessage ?: "room settings update failed"
                }
            }
        }
    }

    /** Small LAN-only JPEG of the creator's current cover; no server URL is exposed. */
    private fun currentCoverJpeg(): ByteArray? {
        val bitmap = d.cover ?: return null
        return runCatching {
            val source = bitmap
            val size = 96
            val scaled = java.awt.image.BufferedImage(size, size, java.awt.image.BufferedImage.TYPE_INT_RGB)
            val graphics = scaled.createGraphics()
            try {
                graphics.drawImage(source, 0, 0, size, size, null)
            } finally {
                graphics.dispose()
            }
            java.io.ByteArrayOutputStream().use { output ->
                javax.imageio.ImageIO.write(scaled, "jpg", output)
                output.toByteArray()
            }
        }.getOrNull()
    }

    fun regenerateInvite() {
        invite = host?.regenerateInvite() ?: return
        status = tr("已生成新的邀请信息，旧邀请立即失效。", "A new invitation was generated; old invitations are invalid.")
    }

    fun regenerateCode() {
        roomCode = host?.room?.rotateCode() ?: return
        status = tr("已生成新的八位房间码，旧房间码立即失效。", "A new eight-digit room code was generated; the old code is invalid.")
    }

    fun requestMemberInvite() {
        if (client?.requestInvite() != true) {
            error = tr("当前连接不支持生成成员邀请。", "This connection cannot create a member invitation.")
        }
    }

    fun download(track: aurora.together.TogetherTrack, target: java.io.File): Boolean {
        val server = proxy ?: return false
        return runCatching {
            val request = java.net.http.HttpRequest.newBuilder(
                java.net.URI(server.url(track.key, download = true)),
            ).timeout(java.time.Duration.ofMinutes(2)).GET().build()
            val response = sharedHttpNoRedirect
                .send(request, java.net.http.HttpResponse.BodyHandlers.ofInputStream())
            response.body().use { input ->
                require(response.statusCode() == 200)
                target.outputStream().use { output -> input.copyTo(output) }
            }
            true
        }.getOrElse {
            error = tr("下载失败：", "Download failed: ") + (it.localizedMessage ?: "")
            false
        }
    }

    private fun refreshHost() {
        val room = host?.room ?: return
        snapshot = room.snapshotFor(room.creatorSession())
        members = room.members()
        pending = room.pendingJoins()
    }

    fun leave() {
        if (!departing.compareAndSet(false, true)) return
        personalPaused = false
        d.setPersonalMute(false)
        syncJob?.cancel()
        syncJob = null
        if (role == TogetherRole.HOST) runCatching { host?.endRoom() } else runCatching { host?.close() }
        runCatching { client?.close() }
        runCatching { proxy?.close() }
        host = null
        client = null
        proxy = null
        mediaInfo = null
        if (role == TogetherRole.MEMBER) {
            previousSession?.let { saved ->
                runCatching { d.clearQueue() }
                d.update(saved)
            }
        }
        previousSession = null
        role = TogetherRole.NONE
        snapshot = null
        invite = null
        memberInvite = null
        roomCode = ""
        pending = emptyList()
        members = emptyList()
        status = ""
        busy = false
        lastTrackKey = null
        lastPlaying = null
        departing.set(false)
    }

    private fun toTogetherTrack(track: Track): TogetherTrack = TogetherTrack(
        key = track.key,
        title = track.title,
        artist = track.artist,
        album = track.album,
        durationMs = track.durationMs,
        format = track.format,
        coverKey = track.coverId,
    )
}
