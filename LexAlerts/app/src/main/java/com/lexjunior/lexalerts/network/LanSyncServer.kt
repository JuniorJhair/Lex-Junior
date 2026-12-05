package com.lexjunior.lexalerts.network

import android.util.Log
import com.lexjunior.lexalerts.data.local.PairedDeviceEntity
import com.lexjunior.lexalerts.data.repository.PaymentRepository
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.security.LanPairingCrypto
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.NetworkInterface
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

data class PendingPairingWindow(
    val pin6: String,
    val targetRole: DeviceRole,
    val createdAtMs: Long = System.currentTimeMillis(),
    val expiresAtMs: Long = createdAtMs + 5 * 60_000L,
    val failedAttempts: AtomicInteger = AtomicInteger(0)
)

data class ConnectedLanClient(
    val deviceId: String,
    val alias: String,
    val role: DeviceRole,
    val remoteAddress: String,
    val connectedAtMs: Long
)

class LanSyncServer(
    private val paymentRepository: PaymentRepository,
    private val principalAliasProvider: () -> String
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var serverSocket: ServerSocket? = null
    private var acceptJob: Job? = null
    private var discoverySocket: DatagramSocket? = null
    private var discoveryJob: Job? = null

    private val clientSessions = ConcurrentHashMap<String, ClientHandler>()
    private val connectionLimiter = Semaphore(16)

    @Volatile
    private var pendingPairing: PendingPairingWindow? = null

    @Volatile
    private var pairingCooldownUntilMs: Long = 0L

    private val _isRunning = MutableStateFlow(false)
    val isRunning: StateFlow<Boolean> = _isRunning.asStateFlow()

    private val _listeningPort = MutableStateFlow(LanSyncProtocol.DEFAULT_PORT)
    val listeningPort: StateFlow<Int> = _listeningPort.asStateFlow()

    private val _connectedClients = MutableStateFlow<List<ConnectedLanClient>>(emptyList())
    val connectedClients: StateFlow<List<ConnectedLanClient>> = _connectedClients.asStateFlow()

    fun start(preferredPort: Int = LanSyncProtocol.DEFAULT_PORT) {
        if (_isRunning.value) return
        startDiscoveryResponder()
        acceptJob = scope.launch {
            try {
                val socket = runCatching { ServerSocket(preferredPort) }
                    .getOrElse { ServerSocket(0) }
                serverSocket = socket
                _listeningPort.value = socket.localPort
                _isRunning.value = true

                while (isActive && !socket.isClosed) {
                    val clientSocket = try {
                        socket.accept()
                    } catch (_: Exception) {
                        break
                    }
                    if (!connectionLimiter.tryAcquire()) {
                        runCatching { clientSocket.close() }
                        continue
                    }
                    launch {
                        try {
                            handleConnection(clientSocket)
                        } finally {
                            connectionLimiter.release()
                        }
                    }
                }
            } catch (e: Exception) {
                Log.w(TAG, "LAN server start failed", e)
            } finally {
                _isRunning.value = false
            }
        }
    }

    fun stop() {
        discoveryJob?.cancel()
        discoveryJob = null
        runCatching { discoverySocket?.close() }
        discoverySocket = null
        acceptJob?.cancel()
        acceptJob = null
        runCatching { serverSocket?.close() }
        serverSocket = null
        clientSessions.values.forEach { it.close() }
        clientSessions.clear()
        refreshClientList()
        _isRunning.value = false
    }

    private fun startDiscoveryResponder() {
        if (discoveryJob?.isActive == true) return
        discoveryJob = scope.launch {
            try {
                val udp = DatagramSocket(LanSyncProtocol.DEFAULT_DISCOVERY_UDP_PORT).apply {
                    broadcast = true
                    reuseAddress = true
                }
                discoverySocket = udp
                val buf = ByteArray(512)
                while (isActive && !udp.isClosed) {
                    val packet = DatagramPacket(buf, buf.size)
                    udp.receive(packet)
                    val msg = String(packet.data, packet.offset, packet.length, Charsets.UTF_8).trim()
                    if (msg == "LEXALERTS_DISCOVER_V1") {
                        val open = pendingPairing?.let { System.currentTimeMillis() <= it.expiresAtMs } == true
                        val aliasClean = principalAliasProvider().replace("|", " ").take(36)
                        val ips = detectAllLocalIpv4s().joinToString(",")
                        val reply = "LEXALERTS_HERE|v=2|port=${_listeningPort.value}|alias=$aliasClean|pairingOpen=${if (open) 1 else 0}|ips=$ips"
                        val outBytes = reply.toByteArray(Charsets.UTF_8)
                        val replyPkt = DatagramPacket(outBytes, outBytes.size, packet.address, packet.port)
                        runCatching { udp.send(replyPkt) }
                    }
                }
            } catch (_: Exception) {
                // Puerto ocupado o cerrado durante stop()
            }
        }
    }

    fun openPairingWindow(role: DeviceRole): PairingQrPayload? {
        if (role == DeviceRole.PRINCIPAL) return null
        if (!_isRunning.value) {
            start()
        }
        val pin = LanPairingCrypto.generatePairingPin6()
        val window = PendingPairingWindow(pin6 = pin, targetRole = role)
        pendingPairing = window
        val ip = detectLocalWifiIpv4() ?: "192.168.1.1"
        return PairingQrPayload(
            hostIp = ip,
            port = _listeningPort.value,
            pin6 = pin,
            role = role,
            principalAlias = principalAliasProvider()
        )
    }

    fun getCurrentPairingPayload(): PairingQrPayload? {
        val w = pendingPairing ?: return null
        if (System.currentTimeMillis() > w.expiresAtMs) {
            pendingPairing = null
            return null
        }
        val ip = detectLocalWifiIpv4() ?: "192.168.1.1"
        return PairingQrPayload(
            hostIp = ip,
            port = _listeningPort.value,
            pin6 = w.pin6,
            role = w.targetRole,
            principalAlias = principalAliasProvider()
        )
    }

    fun broadcastPayment(payment: PaymentRecord) {
        if (clientSessions.isEmpty()) return
        val body = LanSyncProtocol.paymentToMap(payment)
        for (session in clientSessions.values) {
            session.sendPayment(body)
        }
    }

    fun hasActiveLexPosClient(): Boolean =
        clientSessions.values.any { it.device.role == DeviceRole.LEX_POS }

    fun broadcastBarcode(barcode: String, sourceAlias: String): Int {
        val clean = barcode.trim()
        if (clean.isEmpty()) return 0
        var delivered = 0
        val payload = mapOf(
            "barcode" to clean,
            "sourceAlias" to sourceAlias.take(36),
            "scannedAtMs" to System.currentTimeMillis().toString()
        )
        for (session in clientSessions.values) {
            if (session.device.role == DeviceRole.LEX_POS || session.device.role == DeviceRole.MULTICAJA) {
                session.sendSealed(LanSyncProtocol.TYPE_BARCODE, payload)
                delivered++
            }
        }
        return delivered
    }

    fun disconnectClient(deviceId: String) {
        clientSessions.remove(deviceId)?.close()
        refreshClientList()
    }

    fun closeAll() {
        stop()
        scope.cancel()
    }

    private suspend fun handleConnection(socket: Socket) {
        socket.soTimeout = 45_000
        var session: ClientHandler? = null
        try {
            val reader = BufferedReader(InputStreamReader(socket.getInputStream(), Charsets.UTF_8))
            val writer = BufferedWriter(OutputStreamWriter(socket.getOutputStream(), Charsets.UTF_8))

            val firstLine = WireCodec.readBoundedLine(reader) ?: return
            val hello = WireCodec.decodeMap(firstLine)
            when (hello["type"]) {
                LanSyncProtocol.TYPE_PAIR_REQ -> {
                    handlePairingHandshake(hello, writer)
                    return
                }
                LanSyncProtocol.TYPE_AUTH_REQ -> {
                    val deviceId = hello["deviceId"].orEmpty()
                    val device = paymentRepository.findActiveDevice(deviceId)
                    val replayGuard = ReplayGuard()
                    if (device == null || !LanSyncProtocol.verifySignedFrame(hello, device.sharedSecretHex, replayGuard)) {
                        writeLine(writer, WireCodec.encodeMap(mapOf("type" to LanSyncProtocol.TYPE_AUTH_ERR, "reason" to "Dispositivo no autorizado o revocado")))
                        return
                    }

                    paymentRepository.touchPairedDevice(deviceId, System.currentTimeMillis())
                    val handler = ClientHandler(device = device, socket = socket, writer = writer)
                    clientSessions[deviceId]?.close()
                    clientSessions[deviceId] = handler
                    session = handler
                    refreshClientList()

                    val ack = LanSyncProtocol.buildSealedSessionFrame(
                        type = LanSyncProtocol.TYPE_AUTH_OK,
                        secretHex = device.sharedSecretHex,
                        body = mapOf(
                            "role" to device.roleId,
                            "principalAlias" to principalAliasProvider(),
                            "serverTimeMs" to System.currentTimeMillis().toString()
                        )
                    )
                    writeLine(writer, ack)

                    while (true) {
                        val line = WireCodec.readBoundedLine(reader) ?: break
                        val frame = WireCodec.decodeMap(line)
                        val body = LanSyncProtocol.unwrapSealedSessionFrame(frame, device.sharedSecretHex, replayGuard)
                            ?: continue
                        when (frame["type"]) {
                            LanSyncProtocol.TYPE_PING -> {
                                handler.sendRaw(
                                    LanSyncProtocol.buildSealedSessionFrame(
                                        LanSyncProtocol.TYPE_PONG,
                                        device.sharedSecretHex,
                                        emptyMap()
                                    )
                                )
                            }
                            LanSyncProtocol.TYPE_MANUAL_SALE -> {
                                if (device.role == DeviceRole.MULTICAJA) {
                                    val cents = body["amountCents"]?.toLongOrNull() ?: 0L
                                    val customer = body["senderName"] ?: "Venta en Caja"
                                    val note = body["note"] ?: ""
                                    if (cents in 1L..50_000_000L) {
                                        val saved = paymentRepository.recordManualSale(
                                            amountCents = cents,
                                            customerName = customer,
                                            note = note,
                                            deviceAlias = device.alias
                                        )
                                        if (saved != null) broadcastPayment(saved)
                                    }
                                }
                            }
                            LanSyncProtocol.TYPE_SYNC_SINCE -> {
                                if (device.role == DeviceRole.LEX_POS || device.role == DeviceRole.MULTICAJA) {
                                    val sinceMs = body["sinceMs"]?.toLongOrNull()
                                        ?: (System.currentTimeMillis() - 12 * 3600_000L)
                                    val missing = paymentRepository.getPaymentsSince(sinceMs).take(300)
                                    for (rec in missing.asReversed()) {
                                        handler.sendPayment(LanSyncProtocol.paymentToMap(rec))
                                    }
                                }
                            }
                        }
                    }
                }
                else -> Unit
            }
        } catch (_: Exception) {
            // Desconexión normal
        } finally {
            session?.let {
                clientSessions.remove(it.device.deviceId, it)
                it.close()
                refreshClientList()
            } ?: runCatching { socket.close() }
        }
    }

    private suspend fun handlePairingHandshake(request: Map<String, String>, writer: BufferedWriter) {
        val now = System.currentTimeMillis()
        if (now < pairingCooldownUntilMs) {
            writeLine(
                writer,
                WireCodec.encodeMap(
                    mapOf(
                        "type" to LanSyncProtocol.TYPE_PAIR_ERR,
                        "reason" to "Demasiados intentos fallidos. Espera 30s y genera un nuevo QR."
                    )
                )
            )
            return
        }

        val window = pendingPairing
        if (window == null || now > window.expiresAtMs) {
            pendingPairing = null
            writeLine(
                writer,
                WireCodec.encodeMap(
                    mapOf(
                        "type" to LanSyncProtocol.TYPE_PAIR_ERR,
                        "reason" to "QR o PIN vencido. Genera uno nuevo en el teléfono Principal."
                    )
                )
            )
            return
        }

        val parsedPair = LanSyncProtocol.unwrapEncryptedPairRequest(request, window.pin6)
        if (parsedPair == null) {
            val fails = window.failedAttempts.incrementAndGet()
            if (fails >= 5) {
                pendingPairing = null
                pairingCooldownUntilMs = now + 30_000L
            }
            writeLine(
                writer,
                WireCodec.encodeMap(
                    mapOf(
                        "type" to LanSyncProtocol.TYPE_PAIR_ERR,
                        "reason" to if (fails >= 5) {
                            "PIN bloqueado por seguridad (5 intentos). Genera uno nuevo en Principal."
                        } else {
                            "PIN inválido. Verifica el código mostrado en Principal."
                        }
                    )
                )
            )
            return
        }

        val (clientNonce, alias) = parsedPair
        val deviceId = LanPairingCrypto.generateDeviceId()
        val secretHex = LanPairingCrypto.generateSharedSecretHex()

        paymentRepository.upsertPairedDevice(
            PairedDeviceEntity(
                deviceId = deviceId,
                alias = alias.take(36),
                roleId = window.targetRole.id,
                sharedSecretHex = secretHex,
                pairedAtEpochMs = now,
                lastSeenEpochMs = now,
                revoked = false
            )
        )
        pendingPairing = null

        writeLine(
            writer,
            LanSyncProtocol.buildEncryptedPairOk(
                pin6 = window.pin6,
                clientNonce = clientNonce,
                payload = mapOf(
                    "deviceId" to deviceId,
                    "sharedSecret" to secretHex,
                    "role" to window.targetRole.id,
                    "principalAlias" to principalAliasProvider()
                )
            )
        )
    }

    private fun refreshClientList() {
        _connectedClients.value = clientSessions.values.map {
            ConnectedLanClient(
                deviceId = it.device.deviceId,
                alias = it.device.alias,
                role = it.device.role,
                remoteAddress = it.socket.inetAddress?.hostAddress ?: "",
                connectedAtMs = it.connectedAtMs
            )
        }
    }

    private fun writeLine(writer: BufferedWriter, line: String) {
        writer.write(line)
        writer.newLine()
        writer.flush()
    }

    private inner class ClientHandler(
        val device: PairedDeviceEntity,
        val socket: Socket,
        private val writer: BufferedWriter,
        val connectedAtMs: Long = System.currentTimeMillis()
    ) {
        @Synchronized
        fun sendRaw(line: String) {
            try {
                writer.write(line)
                writer.newLine()
                writer.flush()
            } catch (_: Exception) {
                close()
            }
        }

        fun sendPayment(body: Map<String, String>) {
            sendRaw(LanSyncProtocol.buildSealedSessionFrame(LanSyncProtocol.TYPE_PAYMENT, device.sharedSecretHex, body))
        }

        fun sendSealed(frameType: String, body: Map<String, String>) {
            sendRaw(LanSyncProtocol.buildSealedSessionFrame(frameType, device.sharedSecretHex, body))
        }

        fun close() {
            runCatching { socket.close() }
        }
    }

    companion object {
        private const val TAG = "LexAlertsLanServer"

        fun detectAllLocalIpv4s(): List<String> {
            return try {
                val interfaces = NetworkInterface.getNetworkInterfaces()?.toList().orEmpty()
                val candidates = mutableListOf<Pair<Int, String>>()
                for (iface in interfaces) {
                    if (!iface.isUp || iface.isLoopback || iface.isVirtual) continue
                    val name = iface.name.lowercase()
                    val priority = when {
                        name.startsWith("wlan") || name.startsWith("wifi") -> 0
                        name.startsWith("swlan") || name.startsWith("ap") -> 1 // Hotspot móvil (Android/Samsung)
                        name.contains("rndis") || name.contains("usb") || name.contains("tether") -> 2 // Cable USB
                        name.startsWith("eth") -> 3
                        else -> 4
                    }
                    for (addr in iface.inetAddresses) {
                        if (addr is Inet4Address && !addr.isLoopbackAddress && addr.isSiteLocalAddress) {
                            val host = addr.hostAddress.orEmpty()
                            if (host.isNotBlank()) candidates += priority to host
                        }
                    }
                }
                candidates.sortedBy { it.first }.map { it.second }.distinct()
            } catch (_: Exception) {
                emptyList()
            }
        }

        fun detectLocalWifiIpv4(): String? = detectAllLocalIpv4s().firstOrNull()
    }
}
