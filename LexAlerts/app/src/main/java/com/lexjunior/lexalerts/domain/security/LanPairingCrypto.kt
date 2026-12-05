package com.lexjunior.lexalerts.domain.security

import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec

object LanPairingCrypto {
    private const val HMAC_ALG = "HmacSHA256"
    private const val AES_GCM_ALG = "AES/GCM/NoPadding"
    private const val PBKDF2_ALG = "PBKDF2WithHmacSHA256"
    private const val PBKDF2_ITERATIONS = 120_000
    private val random = SecureRandom()

    fun generateSharedSecretHex(): String {
        val bytes = ByteArray(32)
        random.nextBytes(bytes)
        return bytes.joinToString("") { "%02x".format(it) }
    }

    fun generatePairingPin6(): String {
        val code = random.nextInt(1_000_000)
        return "%06d".format(code)
    }

    fun generateDeviceId(): String {
        val bytes = ByteArray(8)
        random.nextBytes(bytes)
        return "dev_${bytes.joinToString("") { "%02x".format(it) }}"
    }

    fun generateNonceHex(byteCount: Int = 12): String {
        val bytes = ByteArray(byteCount.coerceIn(8, 32))
        random.nextBytes(bytes)
        return bytes.joinToString("") { "%02x".format(it) }
    }

    fun constantTimeEquals(a: String, b: String): Boolean {
        if (a.length != b.length) return false
        return MessageDigest.isEqual(
            a.toByteArray(Charsets.UTF_8),
            b.toByteArray(Charsets.UTF_8)
        )
    }

    fun deriveKey256(purpose: String, secretOrPin: String, saltOrNonce: String): ByteArray {
        val material = "$purpose|$secretOrPin|$saltOrNonce".toByteArray(Charsets.UTF_8)
        return MessageDigest.getInstance("SHA-256").digest(material)
    }

    fun encryptAesGcm(key32: ByteArray, plaintext: String, aad: String = ""): String {
        val iv = ByteArray(12)
        random.nextBytes(iv)
        val cipher = Cipher.getInstance(AES_GCM_ALG)
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key32, "AES"), GCMParameterSpec(128, iv))
        if (aad.isNotEmpty()) {
            cipher.updateAAD(aad.toByteArray(Charsets.UTF_8))
        }
        val encrypted = cipher.doFinal(plaintext.toByteArray(Charsets.UTF_8))
        val encoder = Base64.getUrlEncoder().withoutPadding()
        return "${encoder.encodeToString(iv)}.${encoder.encodeToString(encrypted)}"
    }

    fun decryptAesGcm(key32: ByteArray, sealed: String, aad: String = ""): String? {
        val dot = sealed.indexOf('.')
        if (dot <= 0 || dot >= sealed.lastIndex) return null
        return try {
            val decoder = Base64.getUrlDecoder()
            val iv = decoder.decode(sealed.substring(0, dot))
            val encrypted = decoder.decode(sealed.substring(dot + 1))
            if (iv.size != 12 || encrypted.size < 16) return null
            val cipher = Cipher.getInstance(AES_GCM_ALG)
            cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(key32, "AES"), GCMParameterSpec(128, iv))
            if (aad.isNotEmpty()) {
                cipher.updateAAD(aad.toByteArray(Charsets.UTF_8))
            }
            String(cipher.doFinal(encrypted), Charsets.UTF_8)
        } catch (_: Exception) {
            null
        }
    }

    fun encryptWithPassword(password: String, plaintext: String): String {
        val salt = ByteArray(16)
        random.nextBytes(salt)
        val key = derivePasswordKey(password, salt)
        val sealed = encryptAesGcm(key, plaintext, aad = "LEXBACKUP_V1")
        val saltB64 = Base64.getUrlEncoder().withoutPadding().encodeToString(salt)
        return "LEXALERTS_ENC_V1|$saltB64|$sealed"
    }

    fun decryptWithPassword(password: String, payload: String): String? {
        val parts = payload.trim().split('|')
        if (parts.size != 3 || parts[0] != "LEXALERTS_ENC_V1") return null
        return try {
            val salt = Base64.getUrlDecoder().decode(parts[1])
            if (salt.size < 8) return null
            val key = derivePasswordKey(password, salt)
            decryptAesGcm(key, parts[2], aad = "LEXBACKUP_V1")
        } catch (_: Exception) {
            null
        }
    }

    private fun derivePasswordKey(password: String, salt: ByteArray): ByteArray {
        val spec = PBEKeySpec(password.toCharArray(), salt, PBKDF2_ITERATIONS, 256)
        return try {
            SecretKeyFactory.getInstance(PBKDF2_ALG).generateSecret(spec).encoded
        } finally {
            spec.clearPassword()
        }
    }

    fun signMessage(secretHex: String, payload: String): String {
        val mac = Mac.getInstance(HMAC_ALG)
        val keyBytes = decodeHexOrUtf8(secretHex)
        mac.init(SecretKeySpec(keyBytes, HMAC_ALG))
        val signature = mac.doFinal(payload.toByteArray(Charsets.UTF_8))
        return Base64.getUrlEncoder().withoutPadding().encodeToString(signature)
    }

    fun verifyMessage(secretHex: String, payload: String, signature: String): Boolean {
        if (secretHex.isBlank() || signature.isBlank()) return false
        val expected = signMessage(secretHex, payload)
        return MessageDigest.isEqual(
            expected.toByteArray(Charsets.UTF_8),
            signature.toByteArray(Charsets.UTF_8)
        )
    }

    fun sha256Hex(input: String): String {
        val digest = MessageDigest.getInstance("SHA-256")
            .digest(input.toByteArray(Charsets.UTF_8))
        return digest.joinToString("") { "%02x".format(it) }
    }

    private fun decodeHexOrUtf8(value: String): ByteArray {
        val clean = value.trim()
        if (clean.length % 2 == 0 && clean.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }) {
            return ByteArray(clean.length / 2) { idx ->
                clean.substring(idx * 2, idx * 2 + 2).toInt(16).toByte()
            }
        }
        return clean.toByteArray(Charsets.UTF_8)
    }
}
