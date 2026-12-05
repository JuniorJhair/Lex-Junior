package com.lexjunior.lexalerts.network

import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.security.LanPairingCrypto
import java.io.BufferedReader
import java.net.URLDecoder
import java.net.URLEncoder
import kotlin.math.abs

data class PairingQrPayload(
    val hostIp: String,
    val port: Int,
    val pin6: String,
    val role: DeviceRole,
    val principalAlias: String
) {
    fun toUriString(): String {
        val encodedAlias = URLEncoder.encode(principalAlias, "UTF-8")
        return "lexalerts://pair?v=1&ip=$hostIp&port=$port&pin=$pin6&role=${role.id}&alias=$encodedAlias"
    }

    companion object {
        fun parse(raw: String): PairingQrPayload? {
            val trimmed = raw.trim()
            if (!trimmed.startsWith("lexalerts://pair") && !trimmed.startsWith("lexcaja://pair")) return null
            val query = trimmed.substringAfter('?', "")
            if (query.isBlank()) return null

            val params = query.split('&')
                .mapNotNull { pair ->
                    val idx = pair.indexOf('=')
                    if (idx <= 0) null
                    else URLDecoder.decode(pair.substring(0, idx), "UTF-8") to
                        URLDecoder.decode(pair.substring(idx + 1), "UTF-8")
                }
                .toMap()

            val ip = params["ip"]?.trim().orEmpty()
            val port = params["port"]?.toIntOrNull() ?: return null
            val pin = params["pin"]?.trim().orEmpty()
            val role = DeviceRole.fromId(params["role"] ?: "")
            val alias = params["alias"]?.ifBlank { "Principal" } ?: "Principal"

            if (ip.isBlank() || port !in 1024..65535 || pin.length != 6 || !pin.all { it.isDigit() }) {
                return null
            }
            if (role == DeviceRole.PRINCIPAL) return null

            return PairingQrPayload(
                hostIp = ip,
                port = port,
                pin6 = pin,
                role = role,
                principalAlias = alias
            )
        }
    }
}

object WireCodec {
    fun encodeMap(fields: Map<String, String>): String =
        fields.entries.joinToString("\u001F") { (k, v) ->
            "${escape(k)}=${escape(v)}"
        }

    fun decodeMap(line: String): Map<String, String> {
        if (line.isBlank()) return emptyMap()
        val result = linkedMapOf<String, String>()
        for (entry in line.split('\u001F')) {
            val idx = entry.indexOf('=')
            if (idx > 0) {
                val key = unescape(entry.substring(0, idx))
                val value = unescape(entry.substring(idx + 1))
                result[key] = value
            }
        }
        return result
    }

    fun readBoundedLine(reader: BufferedReader, maxChars: Int = 8_192): String? {
        val sb = StringBuilder()
        while (true) {
            val ch = reader.read()
            if (ch == -1) {
                return if (sb.isEmpty()) null else sb.toString()
            }
            if (ch == '\n'.code) {
                return sb.toString()
            }
            if (ch != '\r'.code) {
                if (sb.length >= maxChars) {
                    return null
                }
                sb.append(ch.toChar())
            }
        }
    }

    private fun escape(s: String): String = buildString(s.length) {
        for (ch in s) {
            when (ch) {
                '\\' -> append("\\\\")
                '\n' -> append("\\n")
                '\r' -> append("\\r")
                '=' -> append("\\e")
                '\u001F' -> append("\\u")
                else -> append(ch)
            }
        }
    }

    private fun unescape(s: String): String = buildString(s.length) {
        var i = 0
        while (i < s.length) {
            val ch = s[i]
            if (ch == '\\' && i + 1 < s.length) {
                when (s[i + 1]) {
                    '\\' -> append('\\')
                    'n' -> append('\n')
                    'r' -> append('\r')
                    'e' -> append('=')
                    'u' -> append('\u001F')
                    else -> append(s[i + 1])
                }
                i += 2
            } else {
                append(ch)
                i++
            }
        }
    }
}

class ReplayGuard(
    private val windowMs: Long = 60_000L,
    private val maxEntries: Int = 512
) {
    private val seen = object : LinkedHashMap<String, Long>(64, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, Long>?): Boolean =
            size > maxEntries
    }

    @Synchronized
    fun accept(nonce: String, tsMs: Long, nowMs: Long = System.currentTimeMillis()): Boolean {
        if (nonce.isBlank() || abs(nowMs - tsMs) > windowMs) return false
        val iterator = seen.entries.iterator()
        while (iterator.hasNext()) {
            val entry = iterator.next()
            if (nowMs - entry.value > windowMs) iterator.remove()
        }
        if (seen.containsKey(nonce)) return false
        seen[nonce] = nowMs
        return true
    }
}

object LanSyncProtocol {
    const val DEFAULT_PORT = 48720
    const val DEFAULT_DISCOVERY_UDP_PORT = 48721
    const val TYPE_PAIR_REQ = "PAIR_REQ"
    const val TYPE_PAIR_OK = "PAIR_OK"
    const val TYPE_PAIR_ERR = "PAIR_ERR"
    const val TYPE_AUTH_REQ = "AUTH_REQ"
    const val TYPE_AUTH_OK = "AUTH_OK"
    const val TYPE_AUTH_ERR = "AUTH_ERR"
    const val TYPE_PAYMENT = "PAYMENT"
    const val TYPE_MANUAL_SALE = "MANUAL_SALE"
    const val TYPE_SYNC_SINCE = "SYNC_SINCE"
    const val TYPE_BARCODE = "BARCODE"
    const val TYPE_PING = "PING"
    const val TYPE_PONG = "PONG"

    fun buildSignedFrame(
        type: String,
        secretHex: String,
        body: Map<String, String>
    ): String {
        val ts = System.currentTimeMillis().toString()
        val nonce = LanPairingCrypto.generateNonceHex(8)
        val payloadMap = linkedMapOf("type" to type, "ts" to ts, "nonce" to nonce).apply { putAll(body) }
        val canonicalPayload = payloadMap.entries
            .sortedBy { it.key }
            .joinToString("&") { "${it.key}=${it.value}" }
        val sig = LanPairingCrypto.signMessage(secretHex, canonicalPayload)
        payloadMap["sig"] = sig
        return WireCodec.encodeMap(payloadMap)
    }

    fun verifySignedFrame(
        fields: Map<String, String>,
        secretHex: String,
        replayGuard: ReplayGuard? = null,
        nowMs: Long = System.currentTimeMillis()
    ): Boolean {
        val sig = fields["sig"] ?: return false
        val canonicalPayload = fields.entries
            .filter { it.key != "sig" }
            .sortedBy { it.key }
            .joinToString("&") { "${it.key}=${it.value}" }
        if (!LanPairingCrypto.verifyMessage(secretHex, canonicalPayload, sig)) return false
        if (replayGuard != null) {
            val ts = fields["ts"]?.toLongOrNull() ?: return false
            val nonce = fields["nonce"] ?: return false
            if (!replayGuard.accept(nonce, ts, nowMs)) return false
        }
        return true
    }

    fun buildSealedSessionFrame(
        type: String,
        secretHex: String,
        body: Map<String, String>
    ): String {
        val encKey = LanPairingCrypto.deriveKey256("lexalerts-lan-enc", secretHex, "v2")
        val encodedBody = WireCodec.encodeMap(body)
        val cipher = LanPairingCrypto.encryptAesGcm(encKey, encodedBody, aad = type)
        return buildSignedFrame(type = type, secretHex = secretHex, body = mapOf("enc" to cipher))
    }

    fun unwrapSealedSessionFrame(
        fields: Map<String, String>,
        secretHex: String,
        replayGuard: ReplayGuard,
        nowMs: Long = System.currentTimeMillis()
    ): Map<String, String>? {
        if (!verifySignedFrame(fields, secretHex, replayGuard, nowMs)) return null
        val type = fields["type"] ?: return null
        val cipher = fields["enc"] ?: return null
        val encKey = LanPairingCrypto.deriveKey256("lexalerts-lan-enc", secretHex, "v2")
        val plaintext = LanPairingCrypto.decryptAesGcm(encKey, cipher, aad = type) ?: return null
        return WireCodec.decodeMap(plaintext)
    }

    fun buildEncryptedPairRequest(pin6: String, alias: String): Pair<String, String> {
        val clientNonce = LanPairingCrypto.generateNonceHex(16)
        val pinKey = LanPairingCrypto.deriveKey256("lexalerts-pair", pin6.trim(), clientNonce)
        val inner = WireCodec.encodeMap(
            mapOf(
                "alias" to alias.trim().ifBlank { "Equipo Secundario" },
                "proof" to "PAIR_V2|$clientNonce"
            )
        )
        val cipher = LanPairingCrypto.encryptAesGcm(pinKey, inner, aad = TYPE_PAIR_REQ)
        val frame = WireCodec.encodeMap(
            mapOf(
                "type" to TYPE_PAIR_REQ,
                "cnonce" to clientNonce,
                "enc" to cipher
            )
        )
        return clientNonce to frame
    }

    fun unwrapEncryptedPairRequest(fields: Map<String, String>, expectedPin6: String): Pair<String, String>? {
        if (fields["type"] != TYPE_PAIR_REQ) return null
        val clientNonce = fields["cnonce"]?.takeIf { it.length in 16..64 } ?: return null
        val cipher = fields["enc"] ?: return null
        val pinKey = LanPairingCrypto.deriveKey256("lexalerts-pair", expectedPin6.trim(), clientNonce)
        val plain = LanPairingCrypto.decryptAesGcm(pinKey, cipher, aad = TYPE_PAIR_REQ) ?: return null
        val inner = WireCodec.decodeMap(plain)
        if (!LanPairingCrypto.constantTimeEquals(inner["proof"].orEmpty(), "PAIR_V2|$clientNonce")) return null
        val alias = inner["alias"]?.trim().orEmpty().ifBlank { "Equipo Secundario" }
        return clientNonce to alias
    }

    fun buildEncryptedPairOk(
        pin6: String,
        clientNonce: String,
        payload: Map<String, String>
    ): String {
        val pinKey = LanPairingCrypto.deriveKey256("lexalerts-pair", pin6.trim(), clientNonce)
        val cipher = LanPairingCrypto.encryptAesGcm(pinKey, WireCodec.encodeMap(payload), aad = TYPE_PAIR_OK)
        return WireCodec.encodeMap(
            mapOf(
                "type" to TYPE_PAIR_OK,
                "enc" to cipher
            )
        )
    }

    fun unwrapEncryptedPairOk(
        fields: Map<String, String>,
        pin6: String,
        clientNonce: String
    ): Map<String, String>? {
        if (fields["type"] != TYPE_PAIR_OK) return null
        val cipher = fields["enc"] ?: return null
        val pinKey = LanPairingCrypto.deriveKey256("lexalerts-pair", pin6.trim(), clientNonce)
        val plain = LanPairingCrypto.decryptAesGcm(pinKey, cipher, aad = TYPE_PAIR_OK) ?: return null
        return WireCodec.decodeMap(plain)
    }

    fun paymentToMap(record: PaymentRecord): Map<String, String> = mapOf(
        "walletId" to record.wallet.id,
        "amountCents" to record.amountCents.toString(),
        "senderName" to record.senderName,
        "deviceAlias" to record.deviceAlias,
        "receivedAtEpochMs" to record.receivedAtEpochMs.toString(),
        "isManualEntry" to record.isManualEntry.toString(),
        "note" to record.note,
        "securityCode" to record.securityCode,
        "fingerprint" to record.fingerprint
    )

    fun mapToPayment(fields: Map<String, String>): PaymentRecord? {
        val walletId = fields["walletId"] ?: return null
        val amountCents = fields["amountCents"]?.toLongOrNull() ?: return null
        if (amountCents <= 0L) return null
        val senderName = fields["senderName"] ?: "Cliente"
        val deviceAlias = fields["deviceAlias"] ?: "Principal"
        val timestamp = fields["receivedAtEpochMs"]?.toLongOrNull() ?: System.currentTimeMillis()
        val isManual = fields["isManualEntry"]?.toBooleanStrictOrNull() ?: false
        val note = fields["note"] ?: ""
        val securityCode = fields["securityCode"] ?: ""
        val fingerprint = fields["fingerprint"] ?: LanPairingCrypto.sha256Hex("lan|$timestamp|$amountCents|$senderName")
        return PaymentRecord(
            wallet = WalletProvider.fromId(walletId),
            amountCents = amountCents,
            senderName = senderName,
            sourcePackage = "lan.sync",
            deviceAlias = deviceAlias,
            receivedAtEpochMs = timestamp,
            verifiedFromSystem = true,
            isManualEntry = isManual,
            note = note,
            securityCode = securityCode,
            fingerprint = fingerprint,
            rawPreview = "Sincronizado vía Wi-Fi local"
        )
    }
}
