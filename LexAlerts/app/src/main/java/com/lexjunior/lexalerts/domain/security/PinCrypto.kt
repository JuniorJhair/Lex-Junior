package com.lexjunior.lexalerts.domain.security

import java.security.MessageDigest
import java.security.SecureRandom
import java.text.Normalizer
import java.util.Base64
import java.util.Locale
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.PBEKeySpec

data class PinDigest(
    val hashBase64: String,
    val saltBase64: String
)

object PinCrypto {
    private const val ALGORITHM = "PBKDF2WithHmacSHA256"
    private const val ITERATIONS = 120_000
    private const val KEY_LENGTH_BITS = 256
    private val random = SecureRandom()

    fun isValidPinFormat(pin: String): Boolean =
        pin.length in 4..6 && pin.all { it.isDigit() }

    fun normalizeSecurityAnswer(answer: String): String {
        val collapsed = answer.trim().replace(Regex("\\s{2,}"), " ").lowercase(Locale.ROOT)
        val decomposed = Normalizer.normalize(collapsed, Normalizer.Form.NFD)
        return decomposed.replace(Regex("\\p{InCombiningDiacriticalMarks}+"), "")
    }

    fun isValidSecurityAnswer(answer: String): Boolean =
        normalizeSecurityAnswer(answer).length >= 3

    fun createDigest(pin: String): PinDigest {
        require(isValidPinFormat(pin)) { "El PIN debe tener entre 4 y 6 dígitos numéricos." }
        return createSecretDigestRaw(pin)
    }

    fun createSecurityAnswerDigest(answer: String): PinDigest {
        val normalized = normalizeSecurityAnswer(answer)
        require(normalized.length >= 3) { "La respuesta de seguridad debe tener al menos 3 caracteres." }
        return createSecretDigestRaw(normalized)
    }

    private fun createSecretDigestRaw(secret: String): PinDigest {
        val salt = ByteArray(16)
        random.nextBytes(salt)
        val derived = derive(secret.toCharArray(), salt)
        return PinDigest(
            hashBase64 = Base64.getEncoder().encodeToString(derived),
            saltBase64 = Base64.getEncoder().encodeToString(salt)
        )
    }

    fun verify(pin: String, expectedHashBase64: String, saltBase64: String): Boolean {
        if (!isValidPinFormat(pin)) return false
        return verifySecretRaw(pin, expectedHashBase64, saltBase64)
    }

    fun verifySecurityAnswer(answer: String, expectedHashBase64: String, saltBase64: String): Boolean {
        val normalized = normalizeSecurityAnswer(answer)
        if (normalized.length < 3) return false
        return verifySecretRaw(normalized, expectedHashBase64, saltBase64)
    }

    private fun verifySecretRaw(secret: String, expectedHashBase64: String, saltBase64: String): Boolean {
        if (expectedHashBase64.isBlank() || saltBase64.isBlank()) {
            return false
        }
        return try {
            val salt = Base64.getDecoder().decode(saltBase64)
            val expectedHash = Base64.getDecoder().decode(expectedHashBase64)
            val actualHash = derive(secret.toCharArray(), salt)
            MessageDigest.isEqual(expectedHash, actualHash)
        } catch (_: IllegalArgumentException) {
            false
        }
    }

    private fun derive(pin: CharArray, salt: ByteArray): ByteArray {
        val spec = PBEKeySpec(pin, salt, ITERATIONS, KEY_LENGTH_BITS)
        return try {
            SecretKeyFactory.getInstance(ALGORITHM).generateSecret(spec).encoded
        } finally {
            spec.clearPassword()
        }
    }
}
