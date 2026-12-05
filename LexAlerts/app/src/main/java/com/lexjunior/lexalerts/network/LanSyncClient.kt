package com.lexjunior.lexalerts.network

import android.util.Log
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.BufferedReader
import java.io.BufferedWriter
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.net.InetSocketAddress
import java.net.Socket

sealed class ClientConnectionState {
    data object Idle : ClientConnectionState()
    data object Connecting : ClientConnectionState()
    data class Connected(val principalAlias: String) : ClientConnectionState()
    data class Rejected(val reason: String) : ClientConnectionState()
    data class Error(val message: String) : ClientConnectionState()
}

data class PairingCredentials(
    val hostIp: String,
    val port: Int,
    val deviceId: String,
    val sharedSecretHex: String,
    val role: DeviceRole,
    val principalAlias: String
)

class LanSyncClient(
    private val onPaymentReceived: suspend (PaymentRecord, DeviceRole) -> Unit
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var connectJob: Job? = null
    private var activeWriter: BufferedWriter? = null
    private var activeSocket: Socket? = null
    private var currentSecretHex: String = ""

    private val _connectionState = MutableStateFlow<ClientConnectionState>(ClientConnectionState.Idle)
    val connectionState: StateFlow<ClientConnectionState> = _connectionState.asStateFlow()

    suspend fun pairWithPrincipal(
        hostIp: String,
        port: Int,
        pin6: String,
        localAlias: String
    ): Result<PairingCredentials> = withContext(Dispatchers.IO) {
        runCatching {
            Socket().use { socket ->
                socket.connect(InetSocketAddress(hostIp.trim(), port), 6_000)
                socket.soTimeout = 8_000
                val writer = BufferedWriter(OutputStreamWriter(socket.getOutputStream(), Charsets.UTF_8))
                val reader = BufferedReader(InputStreamReader(socket.getInputStream(), Charsets.UTF_8))

                val (clientNonce, req) = LanSyncProtocol.buildEncryptedPairRequest(
                    pin6 = pin6,
                    alias = localAlias.trim().ifBlank { "Caja Secundaria" }
                )
                writer.write(req)
                writer.newLine()
                writer.flush()

                val respLine = WireCodec.readBoundedLine(reader)
                    ?: error("El teléfono Principal no respondió a la vinculación.")
                val respRaw = WireCodec.decodeMap(respLine)
                if (respRaw["type"] == LanSyncProtocol.TYPE_PAIR_ERR) {
                    error(respRaw["reason"] ?: "Error al vincular con Principal.")
                }
                val resp = LanSyncProtocol.unwrapEncryptedPairOk(respRaw, pin6, clientNonce)
                    ?: error("PIN inválido o respuesta de vinculación no verificada.")

                PairingCredentials(
                    hostIp = hostIp.trim(),
                    port = port,
                    deviceId = resp.getValue("deviceId"),
                    sharedSecretHex = resp.getValue("sharedSecret"),
                    role = DeviceRole.fromId(resp["role"] ?: ""),
                    principalAlias = resp["principalAlias"] ?: "Principal"
                )
            }
        }
    }

    fun startPersistentSync(
        hostIp: String,
        port: Int,
        deviceId: String,
        sharedSecretHex: String,
        expectedRole: DeviceRole
    ) {
        stop()
        if (hostIp.isBlank() || deviceId.isBlank() || sharedSecretHex.isBlank()) return
        currentSecretHex = sharedSecretHex

        connectJob = scope.launch {
            var retryDelayMs = 2_000L
            while (isActive) {
                _connectionState.value = ClientConnectionState.Connecting
                var wasRejected = false
                try {
                    Socket().use { socket ->
                        activeSocket = socket
                        socket.connect(InetSocketAddress(hostIp, port), 6_000)
                        socket.soTimeout = 35_000
                        val writer = BufferedWriter(OutputStreamWriter(socket.getOutputStream(), Charsets.UTF_8))
                        val reader = BufferedReader(InputStreamReader(socket.getInputStream(), Charsets.UTF_8))
                        activeWriter = writer

                        val authReq = LanSyncProtocol.buildSignedFrame(
                            type = LanSyncProtocol.TYPE_AUTH_REQ,
                            secretHex = sharedSecretHex,
                            body = mapOf("deviceId" to deviceId)
                        )
                        writer.write(authReq)
                        writer.newLine()
                        writer.flush()

                        val replayGuard = ReplayGuard()
                        val authRespLine = WireCodec.readBoundedLine(reader) ?: error("Conexión cerrada por Principal")
                        val authResp = WireCodec.decodeMap(authRespLine)
                        if (authResp["type"] == LanSyncProtocol.TYPE_AUTH_ERR) {
                            wasRejected = true
                            _connectionState.value = ClientConnectionState.Rejected(
                                authResp["reason"] ?: "Acceso revocado por Principal"
                            )
                            return@use
                        }

                        val authBody = LanSyncProtocol.unwrapSealedSessionFrame(authResp, sharedSecretHex, replayGuard)
                        if (authResp["type"] != LanSyncProtocol.TYPE_AUTH_OK || authBody == null) {
                            error("Respuesta no verificada")
                        }

                        retryDelayMs = 2_000L
                        val alias = authBody["principalAlias"] ?: "Principal"
                        _connectionState.value = ClientConnectionState.Connected(alias)

                        val heartbeatJob = launch {
                            while (isActive) {
                                delay(18_000L)
                                sendFrame(
                                    LanSyncProtocol.buildSealedSessionFrame(
                                        LanSyncProtocol.TYPE_PING,
                                        sharedSecretHex,
                                        emptyMap()
                                    )
                                )
                            }
                        }

                        try {
                            while (isActive) {
                                val line = WireCodec.readBoundedLine(reader) ?: break
                                val frame = WireCodec.decodeMap(line)
                                val body = LanSyncProtocol.unwrapSealedSessionFrame(frame, sharedSecretHex, replayGuard)
                                    ?: continue
                                if (frame["type"] == LanSyncProtocol.TYPE_PAYMENT) {
                                    val payment = LanSyncProtocol.mapToPayment(body)
                                    if (payment != null) {
                                        onPaymentReceived(payment, expectedRole)
                                    }
                                }
                            }
                        } finally {
                            heartbeatJob.cancel()
                        }
                    }
                } catch (e: Exception) {
                    if (!wasRejected && isActive) {
                        Log.d(TAG, "LAN reconnect pending: ${e.message}")
                        _connectionState.value = ClientConnectionState.Error(
                            "Reconectando con $hostIp..."
                        )
                    }
                } finally {
                    activeWriter = null
                    activeSocket = null
                }

                if (wasRejected) break
                delay(retryDelayMs)
                retryDelayMs = (retryDelayMs * 2).coerceAtMost(15_000L)
            }
        }
    }

    suspend fun sendManualSaleToPrincipal(
        amountCents: Long,
        senderName: String,
        note: String
    ): Boolean = withContext(Dispatchers.IO) {
        if (currentSecretHex.isBlank()) return@withContext false
        val frame = LanSyncProtocol.buildSealedSessionFrame(
            type = LanSyncProtocol.TYPE_MANUAL_SALE,
            secretHex = currentSecretHex,
            body = mapOf(
                "amountCents" to amountCents.toString(),
                "senderName" to senderName,
                "note" to note
            )
        )
        sendFrame(frame)
    }

    @Synchronized
    private fun sendFrame(line: String): Boolean {
        val writer = activeWriter ?: return false
        return try {
            writer.write(line)
            writer.newLine()
            writer.flush()
            true
        } catch (_: Exception) {
            false
        }
    }

    fun stop() {
        connectJob?.cancel()
        connectJob = null
        runCatching { activeSocket?.close() }
        activeWriter = null
        activeSocket = null
        _connectionState.value = ClientConnectionState.Idle
    }

    fun shutdown() {
        stop()
        scope.cancel()
    }

    private companion object {
        const val TAG = "LexAlertsLanClient"
    }
}
