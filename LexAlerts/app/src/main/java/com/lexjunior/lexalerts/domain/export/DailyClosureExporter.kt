package com.lexjunior.lexalerts.domain.export

import com.lexjunior.lexalerts.domain.model.PaymentRecord
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

data class DailyClosureSummary(
    val businessName: String,
    val dateLabel: String,
    val totalCents: Long,
    val totalCount: Int,
    val totalsByWallet: Map<String, Pair<Int, Long>>
)

object DailyClosureExporter {

    private val timeFormatter = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss")
    private val shortTimeFormatter = DateTimeFormatter.ofPattern("hh:mm a", Locale("es", "PE"))

    fun buildSummary(
        businessName: String,
        dateLabel: String,
        payments: List<PaymentRecord>
    ): DailyClosureSummary {
        val grouped = linkedMapOf<String, Pair<Int, Long>>()
        var totalCents = 0L

        for (payment in payments) {
            totalCents += payment.amountCents
            val key = payment.wallet.displayName
            val prev = grouped[key] ?: (0 to 0L)
            grouped[key] = (prev.first + 1) to (prev.second + payment.amountCents)
        }

        return DailyClosureSummary(
            businessName = businessName.ifBlank { "Mi Cuenta" },
            dateLabel = dateLabel,
            totalCents = totalCents,
            totalCount = payments.size,
            totalsByWallet = grouped
        )
    }

    fun toCsvUtf8Bom(
        payments: List<PaymentRecord>,
        zoneId: ZoneId = ZoneId.systemDefault()
    ): String {
        val sb = StringBuilder()
        sb.append('\uFEFF')
        sb.appendLine("FechaHora,Billetera,Remitente,MontoSoles,Dispositivo,TipoRegistro,Nota")

        for (item in payments) {
            val dateTime = Instant.ofEpochMilli(item.receivedAtEpochMs)
                .atZone(zoneId)
                .format(timeFormatter)
            val amountDecimal = String.format(Locale.US, "%.2f", item.amountCents / 100.0)
            val regType = when {
                item.isManualEntry -> "Manual"
                item.verifiedFromSystem -> "Verificado Sistema"
                else -> "Simulación"
            }

            sb.append(csvEscape(dateTime)).append(',')
            sb.append(csvEscape(item.wallet.displayName)).append(',')
            sb.append(csvEscape(item.senderName)).append(',')
            sb.append(csvEscape(amountDecimal)).append(',')
            sb.append(csvEscape(item.deviceAlias)).append(',')
            sb.append(csvEscape(regType)).append(',')
            sb.appendLine(csvEscape(item.note))
        }
        return sb.toString()
    }

    fun toShareableText(
        summary: DailyClosureSummary,
        payments: List<PaymentRecord>,
        zoneId: ZoneId = ZoneId.systemDefault()
    ): String {
        val sb = StringBuilder()
        sb.appendLine("REPORTE DE MOVIMIENTOS - LEX ALERTS")
        sb.appendLine("Perfil: ${summary.businessName}")
        sb.appendLine("Fecha: ${summary.dateLabel}")
        sb.appendLine("Total Recaudado: ${PaymentRecord.formatSoles(summary.totalCents)}")
        sb.appendLine("Total Operaciones: ${summary.totalCount}")
        sb.appendLine()
        sb.appendLine("Resumen por billetera:")
        summary.totalsByWallet.forEach { (wallet, stats) ->
            sb.appendLine("- $wallet (${stats.first}): ${PaymentRecord.formatSoles(stats.second)}")
        }
        if (payments.isNotEmpty()) {
            sb.appendLine()
            sb.appendLine("Últimos movimientos (máx. 15):")
            payments.take(15).forEach { p ->
                val hour = Instant.ofEpochMilli(p.receivedAtEpochMs).atZone(zoneId).format(shortTimeFormatter)
                val codeLabel = if (p.securityCode.isNotBlank()) " | Cód. ${p.securityCode}" else ""
                sb.appendLine("• $hour | ${p.wallet.shortBadge} | ${p.senderName} | ${p.formattedAmount}$codeLabel")
            }
        }
        sb.appendLine()
        sb.append("Generado con Lex Alerts (Por LexJunior)")
        return sb.toString()
    }

    private fun csvEscape(value: String): String {
        val flat = value.replace('\r', ' ').replace('\n', ' ')
        val firstNonSpace = flat.trimStart(' ', '\t').firstOrNull()
        val safe = if (flat.startsWith('\t') || (firstNonSpace != null && firstNonSpace in charArrayOf('=', '+', '-', '@'))) {
            "'$flat"
        } else {
            flat
        }
        val escaped = safe.replace("\"", "\"\"")
        return "\"$escaped\""
    }
}
