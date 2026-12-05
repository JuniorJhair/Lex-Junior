package com.lexjunior.lexalerts.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import com.lexjunior.lexalerts.LexAlertsApp
import com.lexjunior.lexalerts.MainActivity
import com.lexjunior.lexalerts.R
import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.PcVoiceMode
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.schedule.ScheduleEvaluator
import com.lexjunior.lexalerts.update.PlatformAppUpdater
import com.lexjunior.lexalerts.widget.LexAlertsWidgetProvider
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch

class PaymentForegroundService : Service() {

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var paymentCollectorJob: Job? = null
    private var simulatedCollectorJob: Job? = null
    private var settingsCollectorJob: Job? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        ensureChannel()
        val app = LexAlertsApp.from(applicationContext)

        paymentCollectorJob = scope.launch {
            app.paymentRepository.newPayments.collect { payment ->
                val settings = app.settingsRepository.current
                if (!PlatformAppUpdater.isForcedLockActive(applicationContext) &&
                    settings.monitorEnabled &&
                    ScheduleEvaluator.isWithinSchedule(settings.scheduleConfig)
                ) {
                    if (settings.usageMode == UsageMode.PERSONAL || settings.deviceRole == DeviceRole.PRINCIPAL) {
                        val bridgeActive = settings.usageMode == UsageMode.BUSINESS || settings.personalLexPosEnabled
                        val pcConnected = bridgeActive && app.lanSyncServer.hasActiveLexPosClient()
                        val shouldSpeakOnMobile = when {
                            !pcConnected -> true
                            settings.pcVoiceMode == PcVoiceMode.PC_WHEN_CONNECTED -> false
                            else -> true
                        }
                        if (shouldSpeakOnMobile) {
                            app.voiceEngine.enqueue(payment)
                        }
                        if (bridgeActive) {
                            app.lanSyncServer.broadcastPayment(payment)
                        }
                    }
                }
            }
        }

        simulatedCollectorJob = scope.launch {
            app.paymentRepository.simulatedAlerts.collect { simPayment ->
                val settings = app.settingsRepository.current
                if (!PlatformAppUpdater.isForcedLockActive(applicationContext) &&
                    settings.monitorEnabled &&
                    ScheduleEvaluator.isWithinSchedule(settings.scheduleConfig)
                ) {
                    if (settings.usageMode == UsageMode.PERSONAL || settings.deviceRole == DeviceRole.PRINCIPAL) {
                        val bridgeActive = settings.usageMode == UsageMode.BUSINESS || settings.personalLexPosEnabled
                        val pcConnected = bridgeActive && app.lanSyncServer.hasActiveLexPosClient()
                        val shouldSpeakOnMobile = when {
                            !pcConnected -> true
                            settings.pcVoiceMode == PcVoiceMode.PC_WHEN_CONNECTED -> false
                            else -> true
                        }
                        if (shouldSpeakOnMobile) {
                            app.voiceEngine.enqueue(simPayment)
                        }
                        if (bridgeActive) {
                            app.lanSyncServer.broadcastPayment(simPayment)
                        }
                    }
                }
            }
        }

        settingsCollectorJob = scope.launch {
            app.settingsRepository.settings.collectLatest { settings ->
                applyNetworkMode(app, settings)
                if (shouldRunForeground(this@PaymentForegroundService, settings)) {
                    updateForegroundNotification(settings)
                } else {
                    stopMonitorCleanly()
                }
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val app = LexAlertsApp.from(applicationContext)
        when (intent?.action) {
            ACTION_TOGGLE_VOICE -> {
                app.settingsRepository.update {
                    it.copy(voiceEnabled = !it.voiceEnabled, voiceMutedUntilEpochMs = 0L)
                }
                LexAlertsWidgetProvider.requestUpdate(applicationContext)
            }
            ACTION_PAUSE_MONITOR -> {
                app.settingsRepository.update {
                    it.copy(monitorEnabled = false, autoResumeAtEpochMs = 0L)
                }
                MonitorAutoResumeWorker.cancel(applicationContext)
                LexAlertsWidgetProvider.requestUpdate(applicationContext)
                stopMonitorCleanly()
                return START_NOT_STICKY
            }
        }

        val settings = app.settingsRepository.current
        if (!shouldRunForeground(this, settings)) {
            stopMonitorCleanly()
            return START_NOT_STICKY
        }

        val notification = buildNotification(settings)
        val fgsType = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE
        } else {
            0
        }
        ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, fgsType)
        applyNetworkMode(app, settings)
        OEMStabilityHelper.requestListenerRebindIfPermitted(applicationContext)
        return START_STICKY
    }

    private fun applyNetworkMode(app: LexAlertsApp, settings: AppSettings) {
        if (PlatformAppUpdater.isForcedLockActive(this)) {
            app.lanSyncClient.stop()
            app.lanSyncServer.stop()
            return
        }
        if (settings.usageMode == UsageMode.PERSONAL) {
            app.lanSyncClient.stop()
            if (settings.monitorEnabled && settings.personalLexPosEnabled) {
                app.lanSyncServer.start()
            } else {
                app.lanSyncServer.stop()
            }
            return
        }

        when (settings.deviceRole) {
            DeviceRole.PRINCIPAL -> {
                app.lanSyncClient.stop()
                if (settings.monitorEnabled) {
                    app.lanSyncServer.start()
                } else {
                    app.lanSyncServer.stop()
                }
            }
            DeviceRole.SATELLITE, DeviceRole.MULTICAJA, DeviceRole.LEX_POS -> {
                app.lanSyncServer.stop()
                if (settings.monitorEnabled && settings.pairedHostIp.isNotBlank()) {
                    app.lanSyncClient.startPersistentSync(
                        hostIp = settings.pairedHostIp,
                        port = settings.pairedHostPort,
                        deviceId = settings.pairedDeviceId,
                        sharedSecretHex = settings.pairedSharedSecret,
                        expectedRole = settings.deviceRole
                    )
                } else {
                    app.lanSyncClient.stop()
                }
            }
        }
    }

    private fun updateForegroundNotification(settings: AppSettings) {
        if (!shouldRunForeground(this, settings)) {
            stopMonitorCleanly()
            return
        }
        val manager = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        manager.notify(NOTIFICATION_ID, buildNotification(settings))
    }

    private fun stopMonitorCleanly() {
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        val manager = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        manager.cancel(NOTIFICATION_ID)
        stopSelf()
    }

    private fun buildNotification(settings: AppSettings): Notification {
        val openAppIntent = PendingIntent.getActivity(
            this,
            100,
            Intent(this, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val toggleVoiceIntent = PendingIntent.getService(
            this,
            101,
            Intent(this, PaymentForegroundService::class.java).apply { action = ACTION_TOGGLE_VOICE },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val pauseIntent = PendingIntent.getService(
            this,
            102,
            Intent(this, PaymentForegroundService::class.java).apply { action = ACTION_PAUSE_MONITOR },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val customBiz = settings.businessName.trim().takeIf {
            it.isNotBlank() && it != "Mi Negocio"
        }
        val titleText = if (settings.usageMode == UsageMode.PERSONAL) {
            "Atento a tus pagos en vivo"
        } else {
            when (settings.deviceRole) {
                DeviceRole.PRINCIPAL -> if (customBiz != null) {
                    "Atento a cobros de $customBiz"
                } else {
                    "Atento a cobros de tu negocio"
                }
                DeviceRole.SATELLITE -> "Atento en modo Satélite"
                DeviceRole.MULTICAJA, DeviceRole.LEX_POS -> if (customBiz != null) {
                    "Atento a cobros de $customBiz"
                } else {
                    "Atento a cobros • ${settings.deviceAlias}"
                }
            }
        }
        val voiceState = when {
            !settings.voiceEnabled -> "Voz en silencio"
            settings.isVoiceTemporarilyMuted() -> "Voz pausada 1h"
            else -> "Voz activa"
        }
        val subtitleText = if (settings.usageMode == UsageMode.BUSINESS && settings.deviceRole == DeviceRole.SATELLITE) {
            "Solo Voz • Escucha en segundo plano"
        } else {
            "$voiceState • Escucha en segundo plano"
        }

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_stat_lexalerts)
            .setContentTitle(titleText)
            .setContentText(subtitleText)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setContentIntent(openAppIntent)
            .addAction(
                0,
                if (settings.voiceEnabled) "Silenciar voz" else "Activar voz",
                toggleVoiceIntent
            )
            .addAction(0, "Apagar", pauseIntent)
            .build()
    }

    private fun ensureChannel() {
        val manager = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        val channel = NotificationChannel(
            CHANNEL_ID,
            "Monitor Activo de Pagos",
            NotificationManager.IMPORTANCE_LOW
        ).apply {
            description = "Mantiene Lex Alerts escuchando cobros en segundo plano."
            setShowBadge(false)
        }
        manager.createNotificationChannel(channel)
    }

    override fun onDestroy() {
        paymentCollectorJob?.cancel()
        simulatedCollectorJob?.cancel()
        settingsCollectorJob?.cancel()
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        runCatching {
            val manager = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            manager.cancel(NOTIFICATION_ID)
        }
        runCatching {
            val app = LexAlertsApp.from(applicationContext)
            app.lanSyncClient.stop()
            app.lanSyncServer.stop()
        }
        scope.cancel()
        super.onDestroy()
    }

    companion object {
        const val CHANNEL_ID = "lexalerts_monitor_channel"
        const val NOTIFICATION_ID = 4041
        const val ACTION_TOGGLE_VOICE = "com.lexjunior.lexalerts.TOGGLE_VOICE"
        const val ACTION_PAUSE_MONITOR = "com.lexjunior.lexalerts.PAUSE_MONITOR"

        fun shouldRunForeground(context: Context, settings: AppSettings): Boolean =
            !PlatformAppUpdater.isForcedLockActive(context) &&
                settings.monitorEnabled &&
                ScheduleEvaluator.isWithinSchedule(settings.scheduleConfig)

        fun syncState(context: Context, settings: AppSettings) {
            val appCtx = context.applicationContext
            val intent = Intent(appCtx, PaymentForegroundService::class.java)
            if (shouldRunForeground(appCtx, settings)) {
                runCatching { appCtx.startForegroundService(intent) }
            } else {
                runCatching { appCtx.stopService(intent) }
                runCatching {
                    val manager = appCtx.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
                    manager.cancel(NOTIFICATION_ID)
                }
            }
        }
    }
}
