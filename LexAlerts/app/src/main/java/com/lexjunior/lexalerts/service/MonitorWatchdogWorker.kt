package com.lexjunior.lexalerts.service

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.lexjunior.lexalerts.LexAlertsApp
import com.lexjunior.lexalerts.update.PlatformAppUpdater
import com.lexjunior.lexalerts.widget.LexAlertsWidgetProvider
import java.util.concurrent.TimeUnit

class MonitorWatchdogWorker(
    appContext: Context,
    params: WorkerParameters
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result {
        val app = LexAlertsApp.from(applicationContext)
        val nowMs = System.currentTimeMillis()
        var settings = app.settingsRepository.current

        if (!settings.monitorEnabled &&
            settings.autoResumeAtEpochMs > 0L &&
            nowMs >= settings.autoResumeAtEpochMs
        ) {
            settings = app.settingsRepository.update {
                it.copy(monitorEnabled = true, autoResumeAtEpochMs = 0L)
            }
            LexAlertsWidgetProvider.requestUpdate(applicationContext)
        }

        app.paymentRepository.applyRetention(settings.historyRetention)
        val snapshot = app.paymentRepository.getAllPaymentsSnapshot()
        app.localBackupManager.createDailyAutoBackupIfNeeded(settings, snapshot)
        if (PlatformAppUpdater.supportsInAppUpdate) {
            PlatformAppUpdater.checkInBackgroundIfDue(applicationContext)
        }
        OEMStabilityHelper.requestListenerRebindIfPermitted(applicationContext)
        PaymentForegroundService.syncState(applicationContext, settings)
        LexAlertsWidgetProvider.requestUpdate(applicationContext)
        SetupReminderNotifier.evaluateAndNotifyIfNeeded(applicationContext, app.settingsRepository, nowMs)
        return Result.success()
    }

    companion object {
        private const val WORK_NAME = "lexalerts_watchdog_periodic"

        fun schedulePeriodic(context: Context) {
            val request = PeriodicWorkRequestBuilder<MonitorWatchdogWorker>(15, TimeUnit.MINUTES)
                .build()
            WorkManager.getInstance(context.applicationContext).enqueueUniquePeriodicWork(
                WORK_NAME,
                ExistingPeriodicWorkPolicy.KEEP,
                request
            )
        }
    }
}
