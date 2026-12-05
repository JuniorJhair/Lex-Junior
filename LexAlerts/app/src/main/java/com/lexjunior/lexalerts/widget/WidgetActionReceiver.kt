package com.lexjunior.lexalerts.widget

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import com.lexjunior.lexalerts.LexAlertsApp
import com.lexjunior.lexalerts.service.MonitorAutoResumeWorker
import com.lexjunior.lexalerts.service.OEMStabilityHelper
import com.lexjunior.lexalerts.service.PaymentForegroundService
import com.lexjunior.lexalerts.update.PlatformAppUpdater

/**
 * Receptor privado (no exportado) para acciones internas del widget, evitando que
 * aplicaciones externas puedan silenciar la voz o apagar el monitor enviando broadcasts falsos.
 */
class WidgetActionReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        val action = intent?.action ?: return
        if (PlatformAppUpdater.isForcedLockActive(context)) {
            LexAlertsWidgetProvider.requestUpdate(context)
            return
        }
        when (action) {
            LexAlertsWidgetProvider.ACTION_TOGGLE_VOICE -> {
                val app = LexAlertsApp.from(context.applicationContext)
                app.settingsRepository.update {
                    it.copy(voiceEnabled = !it.voiceEnabled, voiceMutedUntilEpochMs = 0L)
                }
                LexAlertsWidgetProvider.requestUpdate(context)
            }
            LexAlertsWidgetProvider.ACTION_TOGGLE_MONITOR -> {
                val app = LexAlertsApp.from(context.applicationContext)
                val updated = app.settingsRepository.update {
                    it.copy(monitorEnabled = !it.monitorEnabled, autoResumeAtEpochMs = 0L)
                }
                if (updated.monitorEnabled) {
                    MonitorAutoResumeWorker.cancel(context)
                    OEMStabilityHelper.requestListenerRebindIfPermitted(context)
                }
                PaymentForegroundService.syncState(context, updated)
                LexAlertsWidgetProvider.requestUpdate(context)
            }
            LexAlertsWidgetProvider.ACTION_WIDGET_PINNED,
            LexAlertsWidgetProvider.ACTION_REFRESH -> {
                LexAlertsWidgetProvider.syncPinnedState(context)
                LexAlertsWidgetProvider.requestUpdate(context)
            }
        }
    }
}
