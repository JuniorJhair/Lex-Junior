package com.lexjunior.lexalerts.service

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.ExistingWorkPolicy
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.lexjunior.lexalerts.LexAlertsApp
import com.lexjunior.lexalerts.widget.LexAlertsWidgetProvider
import java.util.concurrent.TimeUnit

/**
 * Reactiva automáticamente el monitoreo cuando el usuario eligió "Finalizar por hoy".
 */
class MonitorAutoResumeWorker(
    appContext: Context,
    params: WorkerParameters
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result {
        val app = LexAlertsApp.from(applicationContext)
        val current = app.settingsRepository.current
        if (!current.monitorEnabled && current.autoResumeAtEpochMs > 0L) {
            val updated = app.settingsRepository.update {
                it.copy(monitorEnabled = true, autoResumeAtEpochMs = 0L)
            }
            OEMStabilityHelper.requestListenerRebindIfPermitted(applicationContext)
            PaymentForegroundService.syncState(applicationContext, updated)
            LexAlertsWidgetProvider.requestUpdate(applicationContext)
        }
        return Result.success()
    }

    companion object {
        private const val WORK_NAME = "lexalerts_monitor_auto_resume"

        fun scheduleAt(context: Context, resumeAtEpochMs: Long) {
            val delayMs = (resumeAtEpochMs - System.currentTimeMillis()).coerceAtLeast(1_000L)
            val request = OneTimeWorkRequestBuilder<MonitorAutoResumeWorker>()
                .setInitialDelay(delayMs, TimeUnit.MILLISECONDS)
                .build()
            WorkManager.getInstance(context.applicationContext).enqueueUniqueWork(
                WORK_NAME,
                ExistingWorkPolicy.REPLACE,
                request
            )
        }

        fun cancel(context: Context) {
            WorkManager.getInstance(context.applicationContext).cancelUniqueWork(WORK_NAME)
        }
    }
}
