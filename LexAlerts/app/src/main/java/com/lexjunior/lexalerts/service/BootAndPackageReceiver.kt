package com.lexjunior.lexalerts.service

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import com.lexjunior.lexalerts.LexAlertsApp
import com.lexjunior.lexalerts.widget.LexAlertsWidgetProvider

class BootAndPackageReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        val action = intent?.action ?: return
        if (action == Intent.ACTION_BOOT_COMPLETED ||
            action == Intent.ACTION_MY_PACKAGE_REPLACED
        ) {
            val appCtx = context.applicationContext
            val app = LexAlertsApp.from(appCtx)
            val nowMs = System.currentTimeMillis()
            var settings = app.settingsRepository.current

            if (!settings.monitorEnabled && settings.autoResumeAtEpochMs > 0L) {
                if (nowMs >= settings.autoResumeAtEpochMs) {
                    settings = app.settingsRepository.update {
                        it.copy(monitorEnabled = true, autoResumeAtEpochMs = 0L)
                    }
                    LexAlertsWidgetProvider.requestUpdate(appCtx)
                } else {
                    MonitorAutoResumeWorker.scheduleAt(appCtx, settings.autoResumeAtEpochMs)
                }
            }

            OEMStabilityHelper.requestListenerRebindIfPermitted(appCtx)
            PaymentForegroundService.syncState(appCtx, settings)
            MonitorWatchdogWorker.schedulePeriodic(appCtx)
        }
    }
}
