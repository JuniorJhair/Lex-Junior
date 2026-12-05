package com.lexjunior.lexalerts.data.backup

import android.content.Context
import android.net.Uri
import com.lexjunior.lexalerts.domain.backup.BackupCodec
import com.lexjunior.lexalerts.domain.backup.BackupDecodeResult
import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.WalletProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

data class AutoBackupEntry(
    val fileName: String,
    val label: String,
    val createdAtMs: Long,
    val paymentCount: Int,
    val sizeBytes: Long
)

/**
 * Administra copias de seguridad 100% locales y temporales:
 * - Respaldos diarios rotativos (máx. 7 días) en directorio privado de la app.
 * - Snapshot temporal previo a "Borrar historial local".
 * - Exportación/importación manual `.lexbackup` mediante el selector nativo SAF.
 */
class LocalBackupManager(private val context: Context) {

    private val backupDir: File
        get() = File(context.applicationContext.filesDir, "auto_backups").apply { mkdirs() }

    suspend fun createDailyAutoBackupIfNeeded(
        settings: AppSettings,
        payments: List<PaymentRecord>,
        nowMs: Long = System.currentTimeMillis(),
        zoneId: ZoneId = ZoneId.systemDefault(),
        forceUpdateToday: Boolean = false
    ): Boolean = withContext(Dispatchers.IO) {
        if (settings.usageMode == UsageMode.PERSONAL && settings.ephemeralAlertOnly) {
            clearAllAutoBackupsInternal()
            return@withContext false
        }

        val realPayments = payments.filter { it.wallet != WalletProvider.TEST_SIMULATION && it.amountCents > 0L }
        if (realPayments.isEmpty()) {
            pruneOldBackups(nowMs)
            return@withContext false
        }

        val todayStr = LocalDate.now(zoneId).format(DateTimeFormatter.BASIC_ISO_DATE)
        val targetFile = File(backupDir, "auto_$todayStr.lexbak")
        val shouldWrite = forceUpdateToday || !targetFile.exists() || (nowMs - targetFile.lastModified() >= 6 * 60 * 60_000L)
        if (shouldWrite) {
            val encoded = BackupCodec.encodePlain(settings, realPayments, nowMs)
            writeAtomically(targetFile, encoded)
        }
        pruneOldBackups(nowMs)
        true
    }

    suspend fun createPreClearSafetySnapshot(
        settings: AppSettings,
        payments: List<PaymentRecord>,
        nowMs: Long = System.currentTimeMillis()
    ): Boolean = withContext(Dispatchers.IO) {
        if (settings.usageMode == UsageMode.PERSONAL && settings.ephemeralAlertOnly) {
            return@withContext false
        }
        val realPayments = payments.filter { it.wallet != WalletProvider.TEST_SIMULATION && it.amountCents > 0L }
        if (realPayments.isEmpty()) return@withContext false

        val targetFile = File(backupDir, "preclear_$nowMs.lexbak")
        val encoded = BackupCodec.encodePlain(settings, realPayments, nowMs)
        writeAtomically(targetFile, encoded)
        pruneOldBackups(nowMs)
        true
    }

    suspend fun listAutoBackups(): List<AutoBackupEntry> = withContext(Dispatchers.IO) {
        val dir = backupDir
        val files = dir.listFiles { file ->
            file.isFile && file.name.endsWith(".lexbak")
        }.orEmpty()

        val displayFmt = DateTimeFormatter.ofPattern("dd/MM/yyyy hh:mm a", Locale("es", "PE"))
        val zone = ZoneId.systemDefault()

        files.mapNotNull { file ->
            val raw = runCatching { file.readText(Charsets.UTF_8) }.getOrNull() ?: return@mapNotNull null
            val meta = BackupCodec.readSummaryMetadata(raw)
            val createdMs = meta?.first ?: file.lastModified()
            val count = meta?.second ?: 0
            val formattedTime = Instant.ofEpochMilli(createdMs).atZone(zone).format(displayFmt)
            val kind = if (file.name.startsWith("preclear_")) "Antes de limpiar" else "Copia automática"
            AutoBackupEntry(
                fileName = file.name,
                label = "$kind • $formattedTime",
                createdAtMs = createdMs,
                paymentCount = count,
                sizeBytes = file.length()
            )
        }.sortedByDescending { it.createdAtMs }
    }

    suspend fun readAutoBackup(fileName: String): BackupDecodeResult = withContext(Dispatchers.IO) {
        val dir = backupDir
        val candidate = File(dir, fileName)
        val safePath = runCatching { candidate.canonicalPath }.getOrNull().orEmpty()
        val baseDirPath = runCatching { dir.canonicalPath }.getOrNull().orEmpty()
        if (safePath.isEmpty() || !safePath.startsWith(baseDirPath + File.separator) || !candidate.isFile) {
            return@withContext BackupDecodeResult.Invalid("Copia temporal no encontrada.")
        }
        val raw = runCatching { candidate.readText(Charsets.UTF_8) }.getOrNull()
            ?: return@withContext BackupDecodeResult.Invalid("No se pudo leer el respaldo.")
        BackupCodec.decode(raw)
    }

    suspend fun exportToUri(
        uri: Uri,
        settings: AppSettings,
        payments: List<PaymentRecord>,
        password: String?
    ): Result<Int> = withContext(Dispatchers.IO) {
        runCatching {
            val realPayments = payments.filter { it.wallet != WalletProvider.TEST_SIMULATION && it.amountCents > 0L }
            val payload = BackupCodec.encode(settings, realPayments, password)
            context.contentResolver.openOutputStream(uri)?.use { out ->
                out.write(payload.toByteArray(Charsets.UTF_8))
                out.flush()
            } ?: error("No se pudo abrir la ubicación de destino.")
            realPayments.size
        }
    }

    suspend fun readRawFromUri(uri: Uri): Result<String> = withContext(Dispatchers.IO) {
        runCatching {
            context.contentResolver.openInputStream(uri)?.use { input ->
                val bytes = input.readBytes()
                if (bytes.size > 15 * 1024 * 1024) error("El archivo supera el límite permitido (15 MB).")
                String(bytes, Charsets.UTF_8)
            } ?: error("No se pudo leer el archivo seleccionado.")
        }
    }

    private fun clearAllAutoBackupsInternal() {
        backupDir.listFiles()?.forEach { runCatching { it.delete() } }
    }

    private fun pruneOldBackups(nowMs: Long) {
        val cutoffMs = nowMs - RETENTION_DAYS * 86_400_000L
        val all = backupDir.listFiles { f -> f.isFile && f.name.endsWith(".lexbak") }.orEmpty()

        val dailyFiles = all.filter { it.name.startsWith("auto_") }
            .sortedByDescending { it.lastModified() }
        dailyFiles.drop(RETENTION_DAYS).forEach { runCatching { it.delete() } }

        val safetyFiles = all.filter { it.name.startsWith("preclear_") }
            .sortedByDescending { it.lastModified() }
        safetyFiles.drop(3).forEach { runCatching { it.delete() } }

        all.filter { it.lastModified() < cutoffMs }.forEach { runCatching { it.delete() } }
    }

    private fun writeAtomically(targetFile: File, content: String) {
        val tmp = File(targetFile.parentFile, "${targetFile.name}.tmp")
        tmp.writeText(content, Charsets.UTF_8)
        if (targetFile.exists()) targetFile.delete()
        if (!tmp.renameTo(targetFile)) {
            targetFile.writeText(content, Charsets.UTF_8)
            tmp.delete()
        }
    }

    private companion object {
        const val RETENTION_DAYS = 7
    }
}
