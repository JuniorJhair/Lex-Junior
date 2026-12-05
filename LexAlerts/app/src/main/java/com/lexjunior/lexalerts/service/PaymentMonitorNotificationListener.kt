package com.lexjunior.lexalerts.service

import android.app.Notification
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Log
import com.lexjunior.lexalerts.LexAlertsApp
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.parser.ParseOutcome
import com.lexjunior.lexalerts.domain.parser.RawNotificationInput
import com.lexjunior.lexalerts.domain.parser.WalletNotificationParser
import com.lexjunior.lexalerts.domain.schedule.ScheduleEvaluator
import com.lexjunior.lexalerts.update.PlatformAppUpdater
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class PaymentMonitorNotificationListener : NotificationListenerService() {

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    override fun onListenerConnected() {
        super.onListenerConnected()
        Log.d(TAG, "NotificationListener connected")
        runCatching {
            val app = LexAlertsApp.from(applicationContext)
            PaymentForegroundService.syncState(applicationContext, app.settingsRepository.current)
        }
    }

    override fun onListenerDisconnected() {
        super.onListenerDisconnected()
        OEMStabilityHelper.requestListenerRebindIfPermitted(applicationContext)
    }

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        if (sbn == null) return
        val app = LexAlertsApp.from(applicationContext)
        val settings = app.settingsRepository.current

        if (settings.usageMode == UsageMode.BUSINESS && settings.deviceRole != DeviceRole.PRINCIPAL) return
        if (!settings.monitorEnabled) return
        if (PlatformAppUpdater.isForcedLockActive(applicationContext)) return
        if (!ScheduleEvaluator.isWithinSchedule(settings.scheduleConfig)) return

        val notification = sbn.notification ?: return
        val extras = notification.extras
        val textLines = extras?.getCharSequenceArray(Notification.EXTRA_TEXT_LINES)
            ?.mapNotNull { it?.toString()?.trim() }
            ?.filter { it.isNotEmpty() }
            .orEmpty()
        val infoText = extras?.getCharSequence(Notification.EXTRA_INFO_TEXT)?.toString()?.trim().orEmpty()
        val subText = extras?.getCharSequence(Notification.EXTRA_SUB_TEXT)?.toString().orEmpty()
            .ifBlank { infoText }

        val input = RawNotificationInput(
            packageName = sbn.packageName.orEmpty(),
            title = extras?.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty(),
            titleBig = extras?.getCharSequence(Notification.EXTRA_TITLE_BIG)?.toString().orEmpty(),
            text = extras?.getCharSequence(Notification.EXTRA_TEXT)?.toString().orEmpty(),
            bigText = extras?.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString().orEmpty(),
            subText = subText,
            textLines = textLines,
            postTimeMs = sbn.postTime.takeIf { it > 0L } ?: System.currentTimeMillis(),
            notificationKey = sbn.key.orEmpty(),
            channelId = notification.channelId.orEmpty(),
            isGroupSummary = (notification.flags and Notification.FLAG_GROUP_SUMMARY) != 0,
            isOngoing = (notification.flags and Notification.FLAG_ONGOING_EVENT) != 0
        )

        val outcome = WalletNotificationParser.parse(
            input = input,
            enabledWalletIds = settings.enabledWalletIds,
            deviceAlias = settings.deviceAlias,
            selfPackageName = applicationContext.packageName,
            allowSelfTest = true
        )

        if (outcome is ParseOutcome.Matched) {
            if (outcome.payment.wallet == WalletProvider.TEST_SIMULATION) {
                app.paymentRepository.emitSimulatedTestAlert(outcome.payment)
                scope.launch {
                    delay(2_800L)
                    runCatching { cancelNotification(sbn.key) }
                }
                return
            }

            val shouldPersist = !(settings.usageMode == UsageMode.PERSONAL && settings.ephemeralAlertOnly)
            scope.launch {
                val accepted = app.paymentRepository.ingestPayment(
                    record = outcome.payment,
                    persistToHistory = shouldPersist
                )
                if (accepted != null &&
                    settings.autoDismissWalletNotifications &&
                    accepted.verifiedFromSystem
                ) {
                    runCatching { cancelNotification(sbn.key) }
                }
            }
        }
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    private companion object {
        const val TAG = "LexAlertsListener"
    }
}
