package com.lexjunior.lexalerts.domain.parser

import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.security.LanPairingCrypto
import java.text.Normalizer
import java.util.Locale

data class RawNotificationInput(
    val packageName: String,
    val title: String,
    val text: String,
    val bigText: String = "",
    val subText: String = "",
    val titleBig: String = "",
    val textLines: List<String> = emptyList(),
    val postTimeMs: Long,
    val notificationKey: String = "",
    val channelId: String = "",
    val isGroupSummary: Boolean = false,
    val isOngoing: Boolean = false
)

sealed class ParseOutcome {
    data class Matched(val payment: PaymentRecord) : ParseOutcome()
    data class Ignored(val reason: String) : ParseOutcome()
}

object WalletNotificationParser {

    const val TEST_CHANNEL_ID = "lexalerts_test_simulation"

    private val CURRENCY_REGEX = Regex(
        """(?i)(?:S\s*/\s*\.?|PEN)\s*([0-9]{1,3}(?:,[0-9]{3})+(?:\.[0-9]{1,2})?|[0-9]+(?:[.,][0-9]{1,2})?)"""
    )

    private val SECURITY_CODE_REGEX = Regex(
        """(?i)c[oó]d(?:\.|igo)?\s*(?:de\s*)?seguridad\s*(?:es)?\s*[:\-]?\s*(\d{3})\b"""
    )

    private val OUTGOING_OR_DENIED_KEYWORDS = listOf(
        "yapeaste",
        "yapeste",
        "enviaste",
        "transferiste",
        "pagaste",
        "realizaste un pago",
        "realizaste una transferencia",
        "tu pago a",
        "tu envio a",
        "plineaste",
        "retiraste",
        "retiro exitoso",
        "retiro de efectivo",
        "compra aprobada",
        "compra con tarjeta",
        "compra de dolares",
        "compra de cripto",
        "compra en ",
        "compraste",
        "convertiste",
        "cambiaste",
        "consumo con tarjeta",
        "cargamos",
        "se realizo un cargo",
        "pago de servicio",
        "recargaste",
        "recarga exitosa",
        "promocion",
        "descuento",
        "cashback",
        "beneficio",
        "cuota",
        "cuotas",
        "sorteo",
        "gana hasta",
        "pide tu prestamo",
        "credito aprobado",
        "solicita tu",
        "token digital",
        "clave dinamica",
        "codigo de verificacion",
        "no compartas este codigo",
        "tu clave sms",
        "codigo otp",
        "intento fallido",
        "operacion rechazada",
        "pago rechazado",
        "pendiente de confirmacion",
        "por confirmar",
        "no se pudo completar",
        "bimeaste",
        "enviaste un bim",
        "mandaste plata",
        "hiciste un bim"
    )

    private val INCOMING_CONFIRMATION_MARKERS = listOf(
        "te envio",
        "te enviaron",
        "te ha enviado",
        "te han enviado",
        "te yapeo",
        "te yapearon",
        "te ha yapeado",
        "te han yapeado",
        "te plineo",
        "te plinearon",
        "te ha plineado",
        "te han plineado",
        "te hicieron un plin",
        "te transfirio",
        "te transfirieron",
        "te ha transferido",
        "te han transferido",
        "te pago",
        "te pagaron",
        "te ha pagado",
        "te han pagado",
        "te acredito",
        "te acreditaron",
        "se acredito",
        "acreditado",
        "acreditacion",
        "recibiste",
        "has recibido",
        "pago recibido",
        "yape recibido",
        "plin recibido",
        "abono recibido",
        "abono en cuenta",
        "abono de",
        "se realizo un abono",
        "se ha realizado un abono",
        "transferencia recibida",
        "deposito recibido",
        "deposito acreditado",
        "ingreso recibido",
        "te llego",
        "cobro confirmado",
        "cobro exitoso",
        "cobro con qr",
        "cobro simulado",
        "te bimeo",
        "te ha bimeado",
        "recibiste un bim",
        "a tu bim"
    )

    private const val SENDER_CHAR_CLASS = """[@${'$'}A-Za-zÁÉÍÓÚÜÑáéíóúüñ0-9 .'\-_()*]"""

    private val LEADING_WALLET_HEADER_REGEX = Regex(
        """(?i)^(?:¡?\s*(?:confirmaci[oó]n\s+de\s+pago|notificaci[oó]n\s+(?:bcp|bbva|interbank|scotiabank)|oh!pay\s*\|\s*recibiste\s+un\s+pago|manda\s+plata|oh!pay|sip|yape|plin|bim|agora(?:\s+pay)?|lemon(?:\s+cash)?|izipay(?:\s*ya)?|bbva(?:\s+empresas|\s+per[uú])?|interbank(?:\s+app)?|scotiabank|bcp)\s*[:!\-•|]*\s+)+"""
    )

    private val MASKED_PHONE_SUFFIX_REGEX = Regex(
        """\(\s*[0-9*\s]{4,}\s*\)|\b9[0-9*]{1,2}\s*[0-9*]{3}\s*[0-9*]{3}\b"""
    )

    private val TRAILING_SECURITY_CODE_REGEX = Regex(
        """(?i)[.\s•\-]*(?:el\s+)?c[oó]d(?:\.|igo)?\s*(?:de\s*)?seguridad.*$"""
    )

    private val TRAILING_WALLET_CHANNEL_REGEX = Regex(
        """(?i)(?:\s+(?:en\s+(?:agora|sip|yape|plin|bim|lemon(?:\s+cash)?|izipay)|a\s+tu\s+bim|por\s+(?:yape|plin|bim|lemon(?:\s+cash)?|transferencia|izipay)|v[ií]a\s+(?:yape|plin|bim|interbank|bbva|bcp|scotiabank|lemon)|desde\s+(?:yape|plin|bim|bcp|bbva|interbank|scotiabank))|\s*[•|\-]\s*(?:yape|plin|bim|agora|sip|lemon(?:\s+cash)?|bcp|bbva|interbank|scotiabank|izipay))$"""
    )

    private val SPANISH_CONNECTOR_WORDS = setOf("de", "del", "la", "las", "los", "y", "e", "da", "do", "dos", "das")

    private const val TRANSFER_VERB_ALT =
        """(?:envi[oó]|enviado|enviaron|yape[oó]|yapeado|yapearon|pline[oó]|plineado|plinearon|bime[oó]|bimeado|bimearon|transfiri[oó]|transferido|transfirieron|pag[oó]|pagado|pagaron|acredit[oó]|acreditado|acreditaron|hicieron\s+un\s+plin|hizo\s+un\s+bim|hicieron\s+un\s+bim)"""

    private val PATTERN_SENDER_BEFORE_VERB = Regex(
        """(?i)^\s*[¡!\-•|]*\s*(${SENDER_CHAR_CLASS}{2,70}?)\s+te\s+(?:ha\s+|han\s+)?${TRANSFER_VERB_ALT}(?=\s|$|[.!])"""
    )

    private val PATTERN_SENDER_AFTER_DE = Regex(
        """(?i)(?:recibiste\s+(?:un\s+(?:yape|plin|bim|pago|abono|dep[oó]sito|cobro)|una\s+transferencia(?:\s+en\s+soles)?)|has\s+recibido\s+(?:un\s+(?:yape|plin|bim|pago|abono|dep[oó]sito)|una\s+transferencia(?:\s+en\s+soles)?)|pago(?:\s+recibido)?|plin(?:\s+recibido)?|bim(?:\s+recibido)?|yape(?:\s+recibido)?|transferencia(?:\s+recibida)?|abono(?:\s+(?:recibido|en\s+cuenta))?|dep[oó]sito(?:\s+recibido)?|cobro(?:\s+recibido|\s+exitoso)?|te\s+(?:ha\s+|han\s+)?${TRANSFER_VERB_ALT}.*?|recibiste(?:\s+(?:S\s*/|PEN).*?)?)\s+de\s+(?!S\s*/|PEN)(${SENDER_CHAR_CLASS}{2,70}?)(?=\s+(?:por\b|con\b|de\s+(?:S/|PEN)|en\b|v[ií]a\b|desde\b|mediante\b|el\s+c[oó]d|S\s*/|PEN)|\.(?=\s*(?:$|(?:el\s+)?c[oó]d|revisa|ver\b|ingresa|para\b|en\b))|,|!|\s+\d|$)"""
    )

    private val PATTERN_DE_COLON = Regex(
        """(?i)\b(?:de|enviado\s+por|remitente|cliente|pagador)\s*:\s*(${SENDER_CHAR_CLASS}{2,70}?)(?=\s*(?:\n|•|\||monto|importe|el\s+c[oó]d|S\s*/|PEN)|$)"""
    )

    private val PATTERN_TITLE_TE_YAPEO = Regex(
        """(?i)(?:te\s+(?:ha\s+|han\s+)?${TRANSFER_VERB_ALT})\s+(?!S\s*/|PEN)(${SENDER_CHAR_CLASS}{2,70}?)(?=\s+(?:por\b|con\b|en\b|S\s*/|PEN)|\.|,|!|$)"""
    )

    fun parse(
        input: RawNotificationInput,
        enabledWalletIds: Set<String>,
        deviceAlias: String,
        selfPackageName: String,
        allowSelfTest: Boolean = false
    ): ParseOutcome {
        if (input.isGroupSummary) {
            return ParseOutcome.Ignored("group_summary")
        }
        if (input.isOngoing) {
            return ParseOutcome.Ignored("ongoing_notification")
        }

        val isSelfTest = allowSelfTest &&
            input.packageName.equals(selfPackageName, ignoreCase = true) &&
            input.channelId == TEST_CHANNEL_ID

        val wallet = when {
            isSelfTest -> WalletProvider.TEST_SIMULATION
            else -> WalletProvider.findByPackage(input.packageName)
                ?: return ParseOutcome.Ignored("unmonitored_package:${input.packageName}")
        }

        if (!isSelfTest && wallet.id !in enabledWalletIds) {
            return ParseOutcome.Ignored("wallet_disabled:${wallet.id}")
        }

        val effectiveTitle = input.titleBig.ifBlank { input.title }.trim()
        val bodyFromExtras = input.bigText.ifBlank { input.text }.trim()
        val linesFromInbox = input.textLines.map { it.trim() }.filter { it.isNotEmpty() }
        val primaryBody = bodyFromExtras.ifBlank { linesFromInbox.joinToString(" • ") }.trim()

        val combinedText = buildList {
            if (effectiveTitle.isNotEmpty()) add(effectiveTitle)
            if (primaryBody.isNotEmpty()) add(primaryBody)
            linesFromInbox.forEach { add(it) }
            if (input.subText.isNotBlank()) add(input.subText.trim())
        }
            .distinct()
            .joinToString(" • ")

        if (combinedText.isBlank()) {
            return ParseOutcome.Ignored("empty_notification")
        }

        val normalized = normalizeAsciiLower(combinedText)

        for (blocked in OUTGOING_OR_DENIED_KEYWORDS) {
            if (normalized.contains(blocked)) {
                return ParseOutcome.Ignored("blocked_keyword:$blocked")
            }
        }

        val securityCode = extractSecurityCode(combinedText)
        if (normalized.contains("codigo de seguridad") && securityCode.isEmpty()) {
            return ParseOutcome.Ignored("blocked_keyword:codigo de seguridad")
        }

        val hasIncomingMarker = INCOMING_CONFIRMATION_MARKERS.any { normalized.contains(it) } ||
            isSelfTest

        if (!hasIncomingMarker) {
            return ParseOutcome.Ignored("missing_incoming_marker")
        }

        val amountCents = extractAmountCents(combinedText)
            ?: return ParseOutcome.Ignored("no_valid_soles_amount")

        if (amountCents <= 0L || amountCents > 50_000_000L) {
            return ParseOutcome.Ignored("amount_out_of_range:$amountCents")
        }

        val senderName = extractSenderName(
            title = effectiveTitle,
            body = primaryBody.ifBlank { effectiveTitle },
            lines = linesFromInbox,
            combined = combinedText
        )
        val fingerprint = buildFingerprint(
            wallet = wallet,
            amountCents = amountCents,
            senderName = senderName,
            notificationKey = input.notificationKey,
            postTimeMs = input.postTimeMs,
            securityCode = securityCode
        )

        return ParseOutcome.Matched(
            PaymentRecord(
                wallet = wallet,
                amountCents = amountCents,
                senderName = senderName,
                sourcePackage = input.packageName,
                deviceAlias = deviceAlias.ifBlank { "Principal" },
                receivedAtEpochMs = input.postTimeMs,
                verifiedFromSystem = !isSelfTest,
                isManualEntry = false,
                securityCode = securityCode,
                fingerprint = fingerprint,
                rawPreview = combinedText.take(220)
            )
        )
    }

    internal fun extractSecurityCode(text: String): String =
        SECURITY_CODE_REGEX.find(text)?.groupValues?.getOrNull(1).orEmpty()

    internal fun extractAmountCents(text: String): Long? {
        val match = CURRENCY_REGEX.find(text) ?: return null
        val rawNumber = match.groupValues[1].trim()
        return parseAmountStringToCents(rawNumber)
    }

    internal fun parseAmountStringToCents(raw: String): Long? {
        val cleaned = raw.trim()
        if (cleaned.isEmpty()) return null

        val normalized = when {
            cleaned.contains('.') && cleaned.contains(',') -> cleaned.replace(",", "")
            cleaned.contains(',') -> {
                val afterComma = cleaned.substringAfterLast(',')
                if (afterComma.length == 2) cleaned.replace(',', '.') else cleaned.replace(",", "")
            }
            else -> cleaned
        }

        val parts = normalized.split('.')
        if (parts.size > 2) return null

        val wholePart = parts[0].toLongOrNull() ?: return null
        val decimalPart = when {
            parts.size == 1 -> 0L
            parts[1].length == 1 -> (parts[1] + "0").toLongOrNull() ?: return null
            parts[1].length == 2 -> parts[1].toLongOrNull() ?: return null
            else -> return null
        }

        return wholePart * 100L + decimalPart
    }

    internal fun extractSenderName(
        title: String,
        body: String,
        lines: List<String> = emptyList(),
        combined: String
    ): String {
        val textCandidates = (listOf(body) + lines + listOf(title, combined))
            .map { it.trim() }
            .filter { it.isNotEmpty() }
            .distinct()

        for (segment in textCandidates) {
            val strippedHeader = stripWalletPrefixes(segment)
            PATTERN_SENDER_BEFORE_VERB.find(strippedHeader)?.groupValues?.getOrNull(1)?.let { raw ->
                cleanSenderCandidate(raw)?.let { return it }
            }
            PATTERN_SENDER_AFTER_DE.find(segment)?.groupValues?.getOrNull(1)?.let { raw ->
                cleanSenderCandidate(raw)?.let { return it }
            }
            PATTERN_DE_COLON.find(segment)?.groupValues?.getOrNull(1)?.let { raw ->
                cleanSenderCandidate(raw)?.let { return it }
            }
            PATTERN_TITLE_TE_YAPEO.find(strippedHeader)?.groupValues?.getOrNull(1)?.let { raw ->
                cleanSenderCandidate(raw)?.let { return it }
            }
        }

        return "Cliente"
    }

    private fun stripWalletPrefixes(raw: String): String =
        LEADING_WALLET_HEADER_REGEX.replace(raw.trim(), "").trim()

    internal fun cleanSenderCandidate(raw: String?): String? {
        if (raw.isNullOrBlank()) return null
        var value = stripWalletPrefixes(raw)
            .replace(TRAILING_SECURITY_CODE_REGEX, "")
            .replace(MASKED_PHONE_SUFFIX_REGEX, " ")
            .replace(TRAILING_WALLET_CHANNEL_REGEX, "")
            .replace("*", "")
            .trim(' ', '.', ',', ':', ';', '-', '!', '¡', '|', '•', '(', ')')
            .replace(Regex("\\s{2,}"), " ")

        if (value.length < 2) return null
        val lowered = normalizeAsciiLower(value)
        if (lowered in setOf(
                "pago", "yape", "plin", "bim", "agora", "sip", "lemon", "lemon cash", "izipay",
                "un pago", "tu cliente", "transferencia", "transferencia en soles", "cliente"
            )
        ) {
            return null
        }

        value = formatHumanDisplayName(value)
        return value.take(60)
    }

    internal fun formatHumanDisplayName(name: String): String {
        val trimmed = name.trim()
        if (trimmed.isEmpty()) return trimmed
        if (trimmed.startsWith("@") || trimmed.startsWith("$")) {
            return trimmed
        }

        val words = trimmed.replace("_", " ").split(Regex("\\s+")).filter { it.isNotEmpty() }
        if (words.isEmpty()) return trimmed

        return words.mapIndexed { index, token ->
            normalizeNameWord(token, isFirstWord = index == 0)
        }.joinToString(" ")
    }

    private fun normalizeNameWord(token: String, isFirstWord: Boolean): String {
        val letters = token.filter { it.isLetter() }
        if (letters.isEmpty()) return token

        val allUpper = letters.all { it.isUpperCase() }
        val allLower = letters.all { it.isLowerCase() }
        val isConnector = !isFirstWord && token.lowercase(Locale("es", "PE")) in SPANISH_CONNECTOR_WORDS

        return when {
            isConnector && (allUpper || allLower) -> token.lowercase(Locale("es", "PE"))
            allUpper || (allLower && letters.length >= 2) -> capitalizePreservingPunctuation(token)
            else -> token
        }
    }

    private fun capitalizePreservingPunctuation(token: String): String {
        val locale = Locale("es", "PE")
        val lower = token.lowercase(locale)
        val firstLetterIdx = lower.indexOfFirst { it.isLetter() }
        if (firstLetterIdx < 0) return lower
        val prefix = lower.substring(0, firstLetterIdx)
        val firstChar = lower[firstLetterIdx].toString().uppercase(locale)
        val rest = lower.substring(firstLetterIdx + 1)
        return prefix + firstChar + rest
    }

    fun buildFingerprint(
        wallet: WalletProvider,
        amountCents: Long,
        senderName: String,
        notificationKey: String,
        postTimeMs: Long,
        securityCode: String = ""
    ): String {
        val timeBucket = postTimeMs / 30_000L
        val canonicalSender = normalizeAsciiLower(senderName).replace(Regex("[^a-z0-9]"), "")
        val stableKeyPart = notificationKey.substringBeforeLast('|', notificationKey)
        val raw = "${wallet.id}|$amountCents|$canonicalSender|$stableKeyPart|$securityCode|$timeBucket"
        return LanPairingCrypto.sha256Hex(raw)
    }

    internal fun normalizeAsciiLower(text: String): String {
        val decomposed = Normalizer.normalize(text, Normalizer.Form.NFD)
        return decomposed
            .replace(Regex("\\p{InCombiningDiacriticalMarks}+"), "")
            .lowercase(Locale.ROOT)
    }
}
