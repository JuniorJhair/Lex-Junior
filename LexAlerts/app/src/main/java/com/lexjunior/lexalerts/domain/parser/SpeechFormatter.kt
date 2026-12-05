package com.lexjunior.lexalerts.domain.parser

import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.VoiceStyle
import com.lexjunior.lexalerts.domain.model.WalletProvider
import java.text.Normalizer
import java.util.Locale

object SpeechFormatter {

    private val ES_PE = Locale("es", "PE")

    private val DOTTED_MULTI_REGEX = Regex("""([A-Za-zÁÉÍÓÚÜÑáéíóúüñ]{1,6}(?:\.[A-Za-zÁÉÍÓÚÜÑáéíóúüñ]{1,4})+)\.?""")
    private val DOTTED_SINGLE_REGEX = Regex("""\b([A-Za-zÁÉÍÓÚÜÑáéíóúüñ]{1,6})\.""")
    private val LETTER_DOT_LETTER_REGEX = Regex("""(?<=[A-Za-zÁÉÍÓÚÜÑáéíóúüñ])\.(?=[A-Za-zÁÉÍÓÚÜÑáéíóúüñ])""")
    private val MULTI_SPACE_REGEX = Regex("""\s{2,}""")

    // Reglas fonéticas generales (solo actúan si el diccionario exacto no encontró coincidencia)
    private val GENERAL_JH_VOWEL_REGEX = Regex("""^([jJ][hH])([aeiouáéíóúAEIOUÁÉÍÓÚ].*)$""")
    private val COMPOUND_POOL_REGEX = Regex("""(?i)^([a-zñáéíóú]{2,})pool$""")
    private val COMPOUND_PIERRE_REGEX = Regex("""(?i)^([a-zñáéíóú]{2,})pierr?e$""")
    private val QUECHUA_DOUBLE_C_REGEX = Regex("""^([cC])[cC]([aeouáéóúAEOUÁÉÓÚ].*)$""")
    private val QUECHUA_Q_NO_U_REGEX = Regex("""^([qQ])(?:[hH]([aeouáéóúAEOUÁÉÓÚ].*)|([aeoáéóAEOÁÉÓ].*))$""")
    private val FOREIGN_PH_REGEX = Regex("""(?i)ph([aeiouáéíóúny])""")
    private val FOREIGN_S_CLUSTER_REGEX = Regex("""^([sS])(th|[tkpmn][aeiouáéíóú])(.+)$""")
    private val FOREIGN_FINAL_TH_REGEX = Regex("""(?i)^(.{3,}[aeiouáéíóú])th$""")
    private val FOREIGN_FINAL_TT_REGEX = Regex("""(?i)^(.{3,}[aeiouáéíóú])tt$""")

    private val PRESERVED_NON_SPACE = setOf('*', '@', '$', '_', '-', '.', '&', '\'')

    fun formatSenderForSpeech(
        rawSender: String,
        customOverrides: Map<String, String> = emptyMap()
    ): String {
        val cleanedUnicode = stripEmojisAndSymbols(Normalizer.normalize(rawSender, Normalizer.Form.NFC))
        if (cleanedUnicode.isBlank()) return "un cliente"

        val dict = PeruvianSpeechDictionary.get()
        val preTokenized = expandDottedAbbreviations(cleanedUnicode, dict)
            .replace("@", "")
            .replace("$", "")
            .replace("_", " ")
            .replace("-", " ")
            .replace("&", " y ")
            .replace(LETTER_DOT_LETTER_REGEX, " ")
            .replace(Regex("""\b([A-Za-zÁÉÍÓÚÜÑáéíóúüñ]{1,2})\."""), "$1")
            .replace(".", "")
            .replace(MULTI_SPACE_REGEX, " ")
            .trim()

        if (preTokenized.isBlank()) return "un cliente"

        val rawTokens = preTokenized.split(Regex("""\s+""")).filter { it.isNotEmpty() }
        val maskedFlags = rawTokens.map { it.contains('*') }

        val displayBase = preTokenized
            .replace("*", "")
            .replace(MULTI_SPACE_REGEX, " ")
            .trim()

        if (displayBase.isBlank()) return "un cliente"

        val normalizedDisplay = WalletNotificationParser.formatHumanDisplayName(displayBase)
        val words = normalizedDisplay.split(Regex("""\s+""")).filter { it.isNotEmpty() }
        if (words.isEmpty()) return "un cliente"

        val normalizedCustom = if (customOverrides.isEmpty()) {
            emptyMap()
        } else {
            customOverrides.mapKeys { PeruvianSpeechDictionary.foldForLookup(it.key) }
        }

        return applyPhoneticPipeline(
            words = words,
            maskedFlags = maskedFlags,
            dict = dict,
            customOverrides = normalizedCustom
        )
    }

    fun buildAnnouncementText(payment: PaymentRecord, settings: AppSettings): String {
        val amountSpeech = PaymentRecord.formatSpeechAmount(payment.amountCents)
        val sender = formatSenderForSpeech(payment.senderName)
        val business = settings.businessName.trim()
        val walletLabel = payment.wallet.speechLabel
        val codeDigits = payment.securityCode.trim().takeIf {
            it.length == 3 && it.all(Char::isDigit)
        }
        val codeClause = if (codeDigits != null && settings.announceYapeSecurityCode) {
            ", código ${codeDigits.toCharArray().joinToString(" ")}"
        } else {
            ""
        }

        if (settings.voiceStyle == VoiceStyle.SHORT) {
            return if (payment.wallet == WalletProvider.MANUAL_CASH) {
                "Efectivo, $amountSpeech"
            } else {
                "$walletLabel, $amountSpeech, de $sender"
            }
        }

        if (settings.usageMode == UsageMode.PERSONAL) {
            return "Recibiste $amountSpeech en $walletLabel, de $sender$codeClause."
        }

        val hasCustomBusiness = business.isNotBlank() && business != "Mi Negocio"
        return if (payment.wallet == WalletProvider.MANUAL_CASH) {
            if (hasCustomBusiness) {
                "Pago en efectivo en $business: $amountSpeech."
            } else {
                "Venta en efectivo por $amountSpeech."
            }
        } else {
            if (hasCustomBusiness) {
                "Pago recibido en $business: $amountSpeech en $walletLabel, de $sender$codeClause."
            } else {
                "Recibiste $amountSpeech en $walletLabel, de $sender$codeClause."
            }
        }
    }

    private fun stripEmojisAndSymbols(input: String): String {
        val sb = StringBuilder(input.length)
        var i = 0
        while (i < input.length) {
            val cp = Character.codePointAt(input, i)
            val charCount = Character.charCount(cp)
            val type = Character.getType(cp)
            val keep = when {
                Character.isLetterOrDigit(cp) -> true
                Character.isWhitespace(cp) -> true
                type == Character.NON_SPACING_MARK.toInt() -> true
                cp <= 0xFFFF && cp.toChar() in PRESERVED_NON_SPACE -> true
                else -> false
            }
            if (keep) {
                sb.appendCodePoint(cp)
            } else if (type == Character.OTHER_SYMBOL.toInt() || cp > 0xFFFF) {
                sb.append(' ')
            }
            i += charCount
        }
        return sb.toString().replace(MULTI_SPACE_REGEX, " ").trim()
    }

    private fun expandDottedAbbreviations(text: String, dict: PeruvianDictionaryData): String {
        if (!text.contains('.')) return text
        val afterMulti = DOTTED_MULTI_REGEX.replace(text) { match ->
            val stem = PeruvianSpeechDictionary.foldForLookup(match.groupValues[1])
            dict.dottedAbbreviations[stem] ?: match.value
        }
        return DOTTED_SINGLE_REGEX.replace(afterMulti) { match ->
            val stem = PeruvianSpeechDictionary.foldForLookup(match.groupValues[1])
            dict.dottedAbbreviations[stem] ?: match.value
        }
    }

    private fun applyPhoneticPipeline(
        words: List<String>,
        maskedFlags: List<Boolean>,
        dict: PeruvianDictionaryData,
        customOverrides: Map<String, String>
    ): String {
        val output = ArrayList<String>(words.size)
        var i = 0
        while (i < words.size) {
            // 1. Frases compuestas de 2 palabras (p. ej. "Jean Carlos" -> "Yan Carlos")
            if (i + 1 < words.size) {
                val twoWordKey = PeruvianSpeechDictionary.foldForLookup("${words[i]} ${words[i + 1]}")
                val phraseHit = customOverrides[twoWordKey] ?: dict.phrases[twoWordKey]
                if (phraseHit != null) {
                    output.add(phraseHit)
                    i += 2
                    continue
                }
            }
            // 1b. Frases compuestas de 3 palabras (p. ej. "de la o", "del aguila")
            if (i + 2 < words.size) {
                val threeWordKey = PeruvianSpeechDictionary.foldForLookup("${words[i]} ${words[i + 1]} ${words[i + 2]}")
                val phraseHit3 = customOverrides[threeWordKey] ?: dict.phrases[threeWordKey]
                if (phraseHit3 != null) {
                    output.add(phraseHit3)
                    i += 3
                    continue
                }
            }

            val word = words[i]
            val wasMasked = maskedFlags.getOrNull(i) == true && i == words.lastIndex
            output.add(normalizeSingleWordForSpeech(word, wasMasked, dict, customOverrides))
            i++
        }
        return output.joinToString(" ").replace(MULTI_SPACE_REGEX, " ").trim()
    }

    private fun normalizeSingleWordForSpeech(
        word: String,
        isTrailingYapeMaskedToken: Boolean,
        dict: PeruvianDictionaryData,
        customOverrides: Map<String, String>
    ): String {
        val key = PeruvianSpeechDictionary.foldForLookup(word)
        if (key.isEmpty()) return word

        // 2. Evita que TTS expanda apellidos truncados de Yape como "Ing***" -> "Ingeniero"
        if (isTrailingYapeMaskedToken && key in dict.ambiguousYapeTruncations) {
            return word.uppercase(ES_PE).toCharArray().joinToString(" ")
        }

        // 3. Prioridad máxima al diccionario personalizado y diccionario peruano JSON
        customOverrides[key]?.let { return it }
        dict.exactWords[key]?.let { return it }

        // 4. Reglas fonéticas generales seguras para cualquier grafía nueva en Perú
        var current = word

        // jha/jhe/jhi/jho/jhu -> ya/ye/yi/yo/yu (sin tocar ja/je/ji/jo/ju como Javier o Julio)
        current = GENERAL_JH_VOWEL_REGEX.replace(current) { match ->
            val prefix = if (match.groupValues[1][0].isUpperCase()) "Y" else "y"
            prefix + match.groupValues[2].lowercase(ES_PE)
        }

        // Compuestos comunes terminados en -pool / -pierre (ej. Jhanpool -> Yanpol, Jhanpierre -> Yanpier)
        current = COMPOUND_POOL_REGEX.replace(current) { match ->
            "${match.groupValues[1]}pol"
        }
        current = COMPOUND_PIERRE_REGEX.replace(current) { match ->
            "${match.groupValues[1]}pier"
        }

        // Grafías quechuas/andinas: Ccahuana -> Cahuana, Ccori -> Cori, Qori -> Cori
        current = QUECHUA_DOUBLE_C_REGEX.replace(current) { match ->
            "${match.groupValues[1]}${match.groupValues[2]}"
        }
        current = QUECHUA_Q_NO_U_REGEX.replace(current) { match ->
            val cChar = if (match.groupValues[1][0].isUpperCase()) "C" else "c"
            val rest = match.groupValues[2].ifEmpty { match.groupValues[3] }
            "$cChar$rest"
        }

        // ph + vocal -> f + vocal (p. ej. Phiona -> Fiona, Daphne -> Dafne)
        current = FOREIGN_PH_REGEX.replace(current) { match ->
            val fChar = if (match.value[0].isUpperCase()) "F" else "f"
            "$fChar${match.groupValues[1]}"
        }

        // Inicial inglesa s + consonante (Stiven -> Estiven, Snayder -> Esnayder, Sthefania -> Estefania)
        current = FOREIGN_S_CLUSTER_REGEX.replace(current) { match ->
            val eChar = if (match.groupValues[1][0].isUpperCase()) "Es" else "es"
            val cluster = match.groupValues[2].let { if (it.equals("th", ignoreCase = true)) "t" else it }
            "$eChar$cluster${match.groupValues[3]}"
        }

        // Final extranjero -th / -tt (Yamileth -> Yamilet, Lilibeth -> Lilibet, Margott -> Margot)
        current = FOREIGN_FINAL_TH_REGEX.replace(current) { match ->
            "${match.groupValues[1]}t"
        }
        current = FOREIGN_FINAL_TT_REGEX.replace(current) { match ->
            "${match.groupValues[1]}t"
        }

        return current
    }
}
