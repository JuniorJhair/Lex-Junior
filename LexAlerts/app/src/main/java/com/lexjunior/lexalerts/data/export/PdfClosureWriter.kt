package com.lexjunior.lexalerts.data.export

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Typeface
import android.graphics.pdf.PdfDocument
import com.lexjunior.lexalerts.domain.export.DailyClosureExporter
import com.lexjunior.lexalerts.domain.export.DailyClosureSummary
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import java.io.File
import java.io.FileOutputStream
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

object PdfClosureWriter {

    private val rowTimeFormat = DateTimeFormatter.ofPattern("dd/MM hh:mm a", Locale("es", "PE"))

    fun writeCsvToCache(
        context: Context,
        payments: List<PaymentRecord>,
        fileNameSuffix: String
    ): File {
        val dir = File(context.cacheDir, "exports").apply { mkdirs() }
        val file = File(dir, "reporte_lex_alerts_$fileNameSuffix.csv")
        val content = DailyClosureExporter.toCsvUtf8Bom(payments)
        file.writeText(content, Charsets.UTF_8)
        return file
    }

    fun writePdfToCache(
        context: Context,
        summary: DailyClosureSummary,
        payments: List<PaymentRecord>,
        fileNameSuffix: String,
        zoneId: ZoneId = ZoneId.systemDefault()
    ): File {
        val dir = File(context.cacheDir, "exports").apply { mkdirs() }
        val file = File(dir, "reporte_lex_alerts_$fileNameSuffix.pdf")

        val doc = PdfDocument()
        val pageWidth = 595
        val pageHeight = 842
        val margin = 40f

        val titlePaint = Paint().apply {
            color = Color.rgb(17, 24, 39)
            textSize = 20f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            isAntiAlias = true
        }
        val headerPaint = Paint().apply {
            color = Color.rgb(107, 114, 128)
            textSize = 11f
            isAntiAlias = true
        }
        val sectionPaint = Paint().apply {
            color = Color.rgb(17, 24, 39)
            textSize = 13f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            isAntiAlias = true
        }
        val bodyPaint = Paint().apply {
            color = Color.rgb(31, 41, 55)
            textSize = 10.5f
            isAntiAlias = true
        }
        val accentPaint = Paint().apply {
            color = Color.rgb(234, 88, 12)
            textSize = 16f
            typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
            isAntiAlias = true
        }
        val linePaint = Paint().apply {
            color = Color.rgb(229, 231, 235)
            strokeWidth = 1f
        }

        var pageNumber = 1
        var page = doc.startPage(PdfDocument.PageInfo.Builder(pageWidth, pageHeight, pageNumber).create())
        var canvas: Canvas = page.canvas
        var y = 48f

        canvas.drawText("LEX ALERTS • REPORTE DE COBROS", margin, y, titlePaint)
        y += 20f
        canvas.drawText("Perfil: ${summary.businessName}   |   Fecha: ${summary.dateLabel}", margin, y, headerPaint)
        y += 14f
        canvas.drawLine(margin, y, pageWidth - margin, y, linePaint)
        y += 26f

        canvas.drawText(
            "Total recaudado: ${PaymentRecord.formatSoles(summary.totalCents)}   (${summary.totalCount} pagos)",
            margin,
            y,
            accentPaint
        )
        y += 24f

        canvas.drawText("Desglose por billetera", margin, y, sectionPaint)
        y += 16f
        summary.totalsByWallet.forEach { (wallet, stats) ->
            canvas.drawText(
                "• $wallet (${stats.first} oper.): ${PaymentRecord.formatSoles(stats.second)}",
                margin + 8f,
                y,
                bodyPaint
            )
            y += 15f
        }

        y += 10f
        canvas.drawLine(margin, y, pageWidth - margin, y, linePaint)
        y += 20f
        canvas.drawText("Detalle de operaciones", margin, y, sectionPaint)
        y += 18f

        for (item in payments) {
            if (y > pageHeight - 54f) {
                doc.finishPage(page)
                pageNumber++
                page = doc.startPage(PdfDocument.PageInfo.Builder(pageWidth, pageHeight, pageNumber).create())
                canvas = page.canvas
                y = 48f
                canvas.drawText("LEX ALERTS • Detalle (cont. pág. $pageNumber)", margin, y, headerPaint)
                y += 22f
            }

            val time = Instant.ofEpochMilli(item.receivedAtEpochMs).atZone(zoneId).format(rowTimeFormat)
            val line = "$time  |  ${item.wallet.shortBadge.padEnd(8)}  |  ${item.senderName.take(26)}"
            canvas.drawText(line, margin, y, bodyPaint)
            val amountStr = item.formattedAmount
            val amountWidth = bodyPaint.measureText(amountStr)
            canvas.drawText(amountStr, pageWidth - margin - amountWidth, y, bodyPaint)
            y += 15f
        }

        y = (pageHeight - 24f).coerceAtLeast(y + 16f)
        canvas.drawText("Generado localmente por Lex Alerts (Familia LexJunior)", margin, y, headerPaint)
        doc.finishPage(page)

        FileOutputStream(file).use { out ->
            doc.writeTo(out)
        }
        doc.close()
        return file
    }
}
