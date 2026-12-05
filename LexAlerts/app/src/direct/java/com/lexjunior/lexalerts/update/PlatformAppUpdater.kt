package com.lexjunior.lexalerts.update

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import com.lexjunior.lexalerts.BuildConfig
import com.lexjunior.lexalerts.MainActivity
import com.lexjunior.lexalerts.R
import com.lexjunior.lexalerts.domain.update.AppUpdateChecker
import com.lexjunior.lexalerts.domain.update.AppUpdateEvaluator
import com.lexjunior.lexalerts.domain.update.InstallChannel
import com.lexjunior.lexalerts.domain.update.RemoteUpdateManifestParser
import com.lexjunior.lexalerts.domain.update.UpdateEvaluation
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.io.FileOutputStream
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest
import java.util.Locale
import javax.net.ssl.HttpsURLConnection

object PlatformAppUpdater {
    const val supportsInAppUpdate: Boolean = true
    private const val CONNECT_TIMEOUT_MS = 8_000
    private const val READ_TIMEOUT_MS = 20_000
    private const val MAX_APK_BYTES = 80L * 1024L * 1024L
    private const val USER_AGENT = "LexAlerts-Android-Updater/1.1"

    private const val GATE_PREFS = "lex_alerts_update_gate_v1"
    private const val KEY_FORCED_ACTIVE = "forced_active"
    private const val KEY_FORCED_MIN_CODE = "forced_min_code"
    private const val KEY_FORCED_LATEST_CODE = "forced_latest_code"
    private const val KEY_FORCED_VERSION_NAME = "forced_version_name"
    private const val KEY_FORCED_RELEASE_NOTES = "forced_release_notes"
    private const val KEY_FORCED_APK_URL = "forced_apk_url"
    private const val KEY_FORCED_BACKUP_APK_URL = "forced_backup_apk_url"
    private const val KEY_FORCED_ACTION_URL = "forced_action_url"
    private const val KEY_FORCED_SHA256 = "forced_sha256"
    private const val KEY_FORCED_SIZE = "forced_size"
    private const val KEY_FORCED_CHANNEL = "forced_channel"
    private const val KEY_LAST_BG_CHECK_MS = "last_bg_check_ms"
    private const val KEY_LAST_NOTIFIED_VERSION_CODE = "last_notified_forced_code"

    private const val NORMAL_BG_INTERVAL_MS = 2L * 60L * 60L * 1000L
    private const val FORCED_RECHECK_INTERVAL_MS = 15L * 60L * 1000L
    private const val UPDATE_ALERT_CHANNEL_ID = "lexalerts_mandatory_updates"
    private const val UPDATE_ALERT_NOTIFICATION_ID = 4099

    fun createChecker(context: Context? = null): AppUpdateChecker =
        DirectWebAppUpdateChecker(context?.applicationContext)

    fun isForcedLockActive(context: Context): Boolean {
        val prefs = context.applicationContext.getSharedPreferences(GATE_PREFS, Context.MODE_PRIVATE)
        if (!prefs.getBoolean(KEY_FORCED_ACTIVE, false)) return false
        val minRequired = prefs.getInt(KEY_FORCED_MIN_CODE, 0)
        val latestCode = prefs.getInt(KEY_FORCED_LATEST_CODE, 0)
        if (minRequired <= 0 || BuildConfig.VERSION_CODE >= minRequired) {
            clearForcedGate(prefs)
            return false
        }
        return latestCode >= minRequired
    }

    fun loadCachedForcedUpdate(context: Context): UpdateEvaluation.ForcedUpdateRequired? {
        val prefs = context.applicationContext.getSharedPreferences(GATE_PREFS, Context.MODE_PRIVATE)
        if (!isForcedLockActive(context)) return null
        val versionName = prefs.getString(KEY_FORCED_VERSION_NAME, "").orEmpty()
        if (versionName.isBlank()) return null
        val channelName = prefs.getString(KEY_FORCED_CHANNEL, InstallChannel.DIRECT_WEB.name).orEmpty()
        val channel = runCatching { InstallChannel.valueOf(channelName) }
            .getOrDefault(InstallChannel.DIRECT_WEB)
        return UpdateEvaluation.ForcedUpdateRequired(
            targetChannel = channel,
            actionUrl = prefs.getString(KEY_FORCED_ACTION_URL, "").orEmpty(),
            latestVersionName = versionName,
            releaseNotes = prefs.getString(KEY_FORCED_RELEASE_NOTES, "").orEmpty(),
            latestVersionCode = prefs.getInt(KEY_FORCED_LATEST_CODE, 0),
            apkDownloadUrl = prefs.getString(KEY_FORCED_APK_URL, "").orEmpty(),
            backupApkDownloadUrl = prefs.getString(KEY_FORCED_BACKUP_APK_URL, "").orEmpty(),
            sha256 = prefs.getString(KEY_FORCED_SHA256, "").orEmpty(),
            fileSizeBytes = prefs.getLong(KEY_FORCED_SIZE, 0L)
        )
    }

    suspend fun checkManually(context: Context): Result<UpdateEvaluation> = withContext(Dispatchers.IO) {
        val appCtx = context.applicationContext
        val prefs = appCtx.getSharedPreferences(GATE_PREFS, Context.MODE_PRIVATE)
        runCatching {
            val cacheBuster = System.currentTimeMillis() / 30_000L
            val primaryManifest = runCatching {
                val raw = fetchManifestText("${RemoteUpdateManifestParser.DIRECT_MANIFEST_URL}?t=$cacheBuster")
                RemoteUpdateManifestParser.parseJson(raw)
            }.getOrNull()

            val githubManifest = runCatching {
                val raw = fetchManifestText("${RemoteUpdateManifestParser.GITHUB_RAW_MANIFEST_URL}?t=$cacheBuster")
                RemoteUpdateManifestParser.parseJson(raw)
            }.getOrNull()

            val manifest = RemoteUpdateManifestParser.pickStrongerManifest(primaryManifest, githubManifest)
                ?: throw IllegalStateException("No se pudo conectar ni a Cloudflare Web ni a GitHub para comprobar actualizaciones.")
            val eval = AppUpdateEvaluator.evaluate(manifest)
            prefs.edit().putLong(KEY_LAST_BG_CHECK_MS, System.currentTimeMillis()).apply()
            syncForcedGateFromEvaluation(prefs, eval, manifest.minRequiredVersionCode)
            eval
        }
    }

    suspend fun checkInBackgroundIfDue(context: Context): UpdateEvaluation {
        val appCtx = context.applicationContext
        val prefs = appCtx.getSharedPreferences(GATE_PREFS, Context.MODE_PRIVATE)
        val nowMs = System.currentTimeMillis()
        val locked = isForcedLockActive(appCtx)
        val minInterval = if (locked) FORCED_RECHECK_INTERVAL_MS else NORMAL_BG_INTERVAL_MS
        val lastCheckMs = prefs.getLong(KEY_LAST_BG_CHECK_MS, 0L)
        if (nowMs - lastCheckMs < minInterval) {
            return loadCachedForcedUpdate(appCtx) ?: UpdateEvaluation.UpToDate
        }

        val result = checkManually(appCtx).getOrElse {
            return loadCachedForcedUpdate(appCtx) ?: UpdateEvaluation.UpToDate
        }

        if (result is UpdateEvaluation.ForcedUpdateRequired) {
            val lastNotified = prefs.getInt(KEY_LAST_NOTIFIED_VERSION_CODE, 0)
            if (result.latestVersionCode > lastNotified) {
                prefs.edit().putInt(KEY_LAST_NOTIFIED_VERSION_CODE, result.latestVersionCode).apply()
                postMandatoryUpdateNotification(appCtx, result.latestVersionName)
            }
        } else {
            runCatching { NotificationManagerCompat.from(appCtx).cancel(UPDATE_ALERT_NOTIFICATION_ID) }
        }
        return result
    }

    private fun syncForcedGateFromEvaluation(
        prefs: android.content.SharedPreferences,
        evaluation: UpdateEvaluation,
        minRequiredVersionCode: Int
    ) {
        if (evaluation is UpdateEvaluation.ForcedUpdateRequired &&
            minRequiredVersionCode > BuildConfig.VERSION_CODE
        ) {
            prefs.edit()
                .putBoolean(KEY_FORCED_ACTIVE, true)
                .putInt(KEY_FORCED_MIN_CODE, minRequiredVersionCode)
                .putInt(KEY_FORCED_LATEST_CODE, evaluation.latestVersionCode)
                .putString(KEY_FORCED_VERSION_NAME, evaluation.latestVersionName)
                .putString(KEY_FORCED_RELEASE_NOTES, evaluation.releaseNotes)
                .putString(KEY_FORCED_APK_URL, evaluation.apkDownloadUrl)
                .putString(KEY_FORCED_BACKUP_APK_URL, evaluation.backupApkDownloadUrl)
                .putString(KEY_FORCED_ACTION_URL, evaluation.actionUrl)
                .putString(KEY_FORCED_SHA256, evaluation.sha256)
                .putLong(KEY_FORCED_SIZE, evaluation.fileSizeBytes)
                .putString(KEY_FORCED_CHANNEL, evaluation.targetChannel.name)
                .apply()
        } else {
            clearForcedGate(prefs)
        }
    }

    private fun clearForcedGate(prefs: android.content.SharedPreferences) {
        prefs.edit()
            .putBoolean(KEY_FORCED_ACTIVE, false)
            .putInt(KEY_FORCED_MIN_CODE, 0)
            .putInt(KEY_FORCED_LATEST_CODE, 0)
            .remove(KEY_FORCED_VERSION_NAME)
            .remove(KEY_FORCED_RELEASE_NOTES)
            .remove(KEY_FORCED_APK_URL)
            .remove(KEY_FORCED_BACKUP_APK_URL)
            .remove(KEY_FORCED_ACTION_URL)
            .remove(KEY_FORCED_SHA256)
            .remove(KEY_FORCED_SIZE)
            .remove(KEY_FORCED_CHANNEL)
            .apply()
    }

    private fun postMandatoryUpdateNotification(context: Context, latestVersionName: String) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            return
        }
        val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        val channel = NotificationChannel(
            UPDATE_ALERT_CHANNEL_ID,
            "Actualizaciones obligatorias",
            NotificationManager.IMPORTANCE_HIGH
        ).apply {
            description = "Avisa cuando existe una actualización obligatoria para seguir usando Lex Alerts."
        }
        manager.createNotificationChannel(channel)

        val openIntent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val pending = PendingIntent.getActivity(
            context,
            UPDATE_ALERT_NOTIFICATION_ID,
            openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val notification = NotificationCompat.Builder(context, UPDATE_ALERT_CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_stat_lexalerts)
            .setContentTitle("Actualización obligatoria (v$latestVersionName)")
            .setContentText("Lex Alerts está pausado. Toca aquí para actualizar y seguir anunciando cobros.")
            .setStyle(
                NotificationCompat.BigTextStyle().bigText(
                    "Hay una actualización obligatoria (v$latestVersionName) de Lex Alerts. El monitor estará detenido hasta instalarla."
                )
            )
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setContentIntent(pending)
            .build()

        runCatching { NotificationManagerCompat.from(context).notify(UPDATE_ALERT_NOTIFICATION_ID, notification) }
    }

    fun canInstallPackages(context: Context): Boolean {
        return Build.VERSION.SDK_INT < Build.VERSION_CODES.O ||
            context.packageManager.canRequestPackageInstalls()
    }

    suspend fun downloadVerifiedApk(
        context: Context,
        apkUrl: String,
        backupApkUrl: String = "",
        expectedSha256: String,
        targetVersionCode: Int,
        targetVersionName: String,
        onProgress: (UpdateInstallProgress) -> Unit
    ): UpdateInstallProgress = withContext(Dispatchers.IO) {
        val candidateUrls = listOf(apkUrl, backupApkUrl)
            .map { RemoteUpdateManifestParser.resolveUrl(it) }
            .filter { it.isNotBlank() && RemoteUpdateManifestParser.isAllowedUpdateUrl(it) }
            .distinct()

        val normExpected = expectedSha256.trim().lowercase(Locale.ROOT)
        if (candidateUrls.isEmpty()) {
            val err = UpdateInstallProgress.Error("Origen de descarga no autorizado.")
            onProgress(err)
            return@withContext err
        }
        if (normExpected.length != 64 || !normExpected.all { it in '0'..'9' || it in 'a'..'f' }) {
            val err = UpdateInstallProgress.Error("Falta firma SHA-256 válida para instalar con seguridad.")
            onProgress(err)
            return@withContext err
        }

        val updatesDir = File(context.cacheDir, "updates").apply { mkdirs() }
        val safeVersion = targetVersionName.replace(Regex("[^A-Za-z0-9._-]"), "_")
        val finalApk = File(updatesDir, "LexAlerts-v${safeVersion}-c${targetVersionCode}.apk")
        val partFile = File(updatesDir, "${finalApk.name}.part")

        updatesDir.listFiles().orEmpty().forEach { existing ->
            if (existing.name != finalApk.name) {
                runCatching { existing.delete() }
            }
        }

        if (finalApk.exists() && finalApk.length() > 100_000L) {
            onProgress(UpdateInstallProgress.VerifyingIntegrity)
            val cachedHex = computeFileSha256Hex(finalApk)
            if (RemoteUpdateManifestParser.isValidSha256Match(cachedHex, normExpected)) {
                val next = readyOrPermissionState(context, finalApk, normExpected)
                onProgress(next)
                return@withContext next
            }
            runCatching { finalApk.delete() }
        }

        var lastErrorMsg = "No se pudo descargar la actualización."
        for (resolvedUrl in candidateUrls) {
            onProgress(UpdateInstallProgress.Downloading(percent = 0, downloadedBytes = 0L, totalBytes = 0L))
            val conn = try {
                openAllowedHttpsConnection(resolvedUrl)
            } catch (e: Exception) {
                lastErrorMsg = e.message ?: lastErrorMsg
                continue
            }

            try {
                val status = conn.responseCode
                if (status !in 200..299) {
                    lastErrorMsg = "Servidor respondió HTTP $status al descargar."
                    continue
                }

                val totalBytes = conn.contentLengthLong.coerceAtLeast(0L)
                if (totalBytes > MAX_APK_BYTES) {
                    lastErrorMsg = "Archivo de actualización excede el límite seguro."
                    continue
                }

                val digest = MessageDigest.getInstance("SHA-256")
                var downloaded = 0L
                var lastReportedPct = -1

                conn.inputStream.use { input ->
                    FileOutputStream(partFile, false).use { output ->
                        val buffer = ByteArray(16_384)
                        while (true) {
                            val read = input.read(buffer)
                            if (read <= 0) break
                            downloaded += read
                            if (downloaded > MAX_APK_BYTES) {
                                throw IllegalStateException("La descarga superó el tamaño máximo permitido.")
                            }
                            output.write(buffer, 0, read)
                            digest.update(buffer, 0, read)

                            val pct = if (totalBytes > 0L) {
                                ((downloaded * 100L) / totalBytes).toInt().coerceIn(0, 100)
                            } else {
                                0
                            }
                            if (pct != lastReportedPct || pct == 100) {
                                lastReportedPct = pct
                                onProgress(UpdateInstallProgress.Downloading(pct, downloaded, totalBytes))
                            }
                        }
                        output.fd.sync()
                    }
                }

                onProgress(UpdateInstallProgress.VerifyingIntegrity)
                val actualHex = digest.digest().joinToString("") { "%02x".format(it) }
                if (!RemoteUpdateManifestParser.isValidSha256Match(actualHex, normExpected)) {
                    runCatching { partFile.delete() }
                    lastErrorMsg = "La verificación SHA-256 falló. Descarga descartada por seguridad."
                    continue
                }

                if (finalApk.exists()) finalApk.delete()
                if (!partFile.renameTo(finalApk)) {
                    partFile.copyTo(finalApk, overwrite = true)
                    partFile.delete()
                }

                val resultState = readyOrPermissionState(context, finalApk, normExpected)
                onProgress(resultState)
                return@withContext resultState
            } catch (e: Exception) {
                runCatching { partFile.delete() }
                lastErrorMsg = e.message ?: lastErrorMsg
            } finally {
                conn.disconnect()
            }
        }

        val err = UpdateInstallProgress.Error(lastErrorMsg)
        onProgress(err)
        return@withContext err
    }

    fun createInstallIntent(context: Context, filePath: String): Intent? {
        val file = File(filePath)
        if (!file.exists()) return null
        val uri = FileProvider.getUriForFile(context, "${context.packageName}.fileprovider", file)
        return Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(uri, "application/vnd.android.package-archive")
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
    }

    fun createUnknownSourcesIntent(context: Context): Intent? {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return null
        return Intent(
            Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
            Uri.parse("package:${context.packageName}")
        ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    }

    private fun readyOrPermissionState(
        context: Context,
        apkFile: File,
        shaHex: String
    ): UpdateInstallProgress {
        return if (canInstallPackages(context)) {
            UpdateInstallProgress.ReadyToInstall(
                filePath = apkFile.absolutePath,
                sha256Short = shaHex.take(12)
            )
        } else {
            UpdateInstallProgress.PermissionRequired(filePath = apkFile.absolutePath)
        }
    }

    private fun fetchManifestText(urlString: String): String {
        val conn = openAllowedHttpsConnection(urlString)
        return try {
            val status = conn.responseCode
            if (status !in 200..299) {
                throw IllegalStateException("No se pudo consultar versión (HTTP $status)")
            }
            conn.inputStream.bufferedReader(Charsets.UTF_8).use { reader ->
                val text = reader.readText()
                if (text.length > 128_000) {
                    throw IllegalStateException("Manifiesto demasiado grande")
                }
                text
            }
        } finally {
            conn.disconnect()
        }
    }

    private fun openAllowedHttpsConnection(initialUrl: String): HttpURLConnection {
        var currentUrl = initialUrl
        repeat(5) {
            if (!RemoteUpdateManifestParser.isAllowedUpdateUrl(currentUrl)) {
                throw SecurityException("Host bloqueado por política de actualizaciones: $currentUrl")
            }
            val conn = (URL(currentUrl).openConnection() as? HttpsURLConnection)
                ?: throw SecurityException("Se requiere conexión HTTPS")
            conn.instanceFollowRedirects = false
            conn.connectTimeout = CONNECT_TIMEOUT_MS
            conn.readTimeout = READ_TIMEOUT_MS
            conn.useCaches = false
            conn.setRequestProperty("User-Agent", USER_AGENT)
            conn.setRequestProperty("Cache-Control", "no-cache")

            val code = conn.responseCode
            if (code in 300..399) {
                val location = conn.getHeaderField("Location").orEmpty()
                conn.disconnect()
                if (location.isBlank()) throw IllegalStateException("Redirección vacía")
                currentUrl = URL(URL(currentUrl), location).toString()
            } else {
                return conn
            }
        }
        throw IllegalStateException("Demasiadas redirecciones al consultar actualización")
    }

    private fun computeFileSha256Hex(file: File): String {
        val digest = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { input ->
            val buf = ByteArray(16_384)
            while (true) {
                val read = input.read(buf)
                if (read <= 0) break
                digest.update(buf, 0, read)
            }
        }
        return digest.digest().joinToString("") { "%02x".format(it) }
    }

    private class DirectWebAppUpdateChecker(
        private val context: Context?
    ) : AppUpdateChecker {
        override suspend fun checkForUpdates(): UpdateEvaluation {
            val ctx = context ?: return UpdateEvaluation.UpToDate
            return checkManually(ctx).getOrElse {
                loadCachedForcedUpdate(ctx) ?: UpdateEvaluation.UpToDate
            }
        }
    }
}
