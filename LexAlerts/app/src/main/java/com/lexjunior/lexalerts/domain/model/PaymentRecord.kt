package com.lexjunior.lexalerts.domain.model

import java.text.NumberFormat
import java.util.Locale

data class PaymentRecord(
    val id: Long = 0L,
    val wallet: WalletProvider,
    val amountCents: Long,
    val senderName: String,
    val sourcePackage: String,
    val deviceAlias: String,
    val receivedAtEpochMs: Long,
    val verifiedFromSystem: Boolean,
    val isManualEntry: Boolean = false,
    val note: String = "",
    val securityCode: String = "",
    val fingerprint: String,
    val rawPreview: String = ""
) {
    val formattedAmount: String
        get() = formatSoles(amountCents)

    companion object {
        private val groupingFormat: NumberFormat = NumberFormat.getNumberInstance(Locale.US).apply {
            minimumFractionDigits = 2
            maximumFractionDigits = 2
            isGroupingUsed = true
        }

        fun formatSoles(amountCents: Long): String {
            val safeCents = amountCents.coerceAtLeast(0L)
            val whole = safeCents / 100.0
            val formatted = synchronized(groupingFormat) { groupingFormat.format(whole) }
            return "S/ $formatted"
        }

        fun formatSpeechAmount(amountCents: Long): String {
            val safe = amountCents.coerceAtLeast(0L)
            val soles = safe / 100L
            val cents = (safe % 100L).toInt()
            val solUnit = if (soles == 1L) "sol" else "soles"
            return when {
                cents == 0 -> "$soles $solUnit"
                else -> "$soles $solUnit con $cents céntimos"
            }
        }
    }
}
