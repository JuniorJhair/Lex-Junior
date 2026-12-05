package com.lexjunior.lexalerts.service

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.lexjunior.lexalerts.MainActivity
import com.lexjunior.lexalerts.R
import com.lexjunior.lexalerts.data.preferences.SettingsRepository
import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.UsageMode

enum class SetupReminderKind {
    NONE,
    INCOMPLETE_SETUP,
    LOST_LISTENER
}

/**
 * Envía avisos respetuosos (máximo 1 cada 24 horas, sin spam) cuando el usuario dejó pendiente
 * la configuración inicial o cuando Android/OEM desconectó el Lector de Notificaciones.
 */
object SetupReminderNotifier {

    const val CHANNEL_ID = "lexalerts_setup_reminders"
    const val NOTIFICATION_ID_INCOMPLETE = 4042
    const val NOTIFICATION_ID_LOST_LISTENER = 4043
    const val EXTRA_TARGET_ROUTE = "lexalerts_target_route"
    const val ROUTE_ONBOARDING_SETUP = "onboarding_setup"
    const val ROUTE_SETTINGS_HEALTH = "settings_health"

    const val REMINDER_COOLDOWN_MS = 24L * 60 * 60 * 1_000L
    const val MIN_GRACE_AFTER_FIRST_SEEN_MS = 10L * 60 * 1_000L

    fun determineReminderKind(
        settings: AppSettings,
        notificationsAllowed: Boolean,
        listenerGranted: Boolean,
        nowMs: Long = System.currentTimeMillis()
    ): SetupReminderKind {
        if (!notificationsAllowed) return SetupReminderKind.NONE

        if (!settings.onboardingCompleted) {
            val enoughGrace = settings.firstSeenEpochMs > 0L &&
                (nowMs - settings.firstSeenEpochMs) >= MIN_GRACE_AFTER_FIRST_SEEN_MS
            val outsideCooldown = (nowMs - settings.lastSetupReminderEpochMs) >= REMINDER_COOLDOWN_MS
            return if (enoughGrace && outsideCooldown) {
                SetupReminderKind.INCOMPLETE_SETUP
            } else {
                SetupReminderKind.NONE
            }
        }

        val needsListener = settings.usageMode == UsageMode.PERSONAL ||
            settings.deviceRole == DeviceRole.PRINCIPAL
        if (settings.monitorEnabled && needsListener && !listenerGranted) {
            val outsideCooldown = (nowMs - settings.lastListenerAlertEpochMs) >= REMINDER_COOLDOWN_MS
            if (outsideCooldown) {
                return SetupReminderKind.LOST_LISTENER
            }
        }

        return SetupReminderKind.NONE
    }

    fun evaluateAndNotifyIfNeeded(
        context: Context,
        settingsRepo: SettingsRepository,
        nowMs: Long = System.currentTimeMillis()
    ) {
        val appCtx = context.applicationContext
        val notificationsAllowed = canPostNotifications(appCtx)
        val listenerGranted = OEMStabilityHelper.isNotificationListenerEnabled(appCtx)
        val settings = settingsRepo.current

        val decision = determineReminderKind(
            settings = settings,
            notificationsAllowed = notificationsAllowed,
            listenerGranted = listenerGranted,
            nowMs = nowMs
        )

        if (decision == SetupReminderKind.NONE) {
            val needsListener = settings.usageMode == UsageMode.PERSONAL ||
                settings.deviceRole == DeviceRole.PRINCIPAL
            if (settings.onboardingCompleted && (!needsListener || listenerGranted)) {
                cancelAllReminders(appCtx)
            }
            return
        }

        ensureChannel(appCtx)
        when (decision) {
            SetupReminderKind.INCOMPLETE_SETUP -> {
                showNotification(
                    context = appCtx,
                    notificationId = NOTIFICATION_ID_INCOMPLETE,
                    title = "Termina de configurar Lex Alerts",
                    text = "Completa los pasos pendientes para escuchar tus cobros al instante.",
                    targetRoute = ROUTE_ONBOARDING_SETUP
                )
                settingsRepo.update { it.copy(lastSetupReminderEpochMs = nowMs) }
            }
            SetupReminderKind.LOST_LISTENER -> {
                showNotification(
                    context = appCtx,
                    notificationId = NOTIFICATION_ID_LOST_LISTENER,
                    title = "Activa el Lector de Notificaciones",
                    text = "Lex Alerts necesita el permiso de lectura para anunciar tus cobros. Toca para activarlo.",
                    targetRoute = ROUTE_SETTINGS_HEALTH
                )
                settingsRepo.update { it.copy(lastListenerAlertEpochMs = nowMs) }
            }
            SetupReminderKind.NONE -> Unit
        }
    }

    fun cancelAllReminders(context: Context) {
        val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        manager.cancel(NOTIFICATION_ID_INCOMPLETE)
        manager.cancel(NOTIFICATION_ID_LOST_LISTENER)
    }

    private fun canPostNotifications(context: Context): Boolean {
        val runtimeGranted = Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
            ContextCompat.checkSelfPermission(
                context,
                Manifest.permission.POST_NOTIFICATIONS
            ) == PackageManager.PERMISSION_GRANTED
        return runtimeGranted && NotificationManagerCompat.from(context).areNotificationsEnabled()
    }

    private fun showNotification(
        context: Context,
        notificationId: Int,
        title: String,
        text: String,
        targetRoute: String
    ) {
        val launchIntent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            putExtra(EXTRA_TARGET_ROUTE, targetRoute)
        }
        val pendingIntent = PendingIntent.getActivity(
            context,
            notificationId,
            launchIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val notification = NotificationCompat.Builder(context, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_stat_lexalerts)
            .setContentTitle(title)
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setPriority(NotificationCompat.PRIORITY_DEFAULT)
            .setAutoCancel(true)
            .setContentIntent(pendingIntent)
            .build()

        val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        manager.notify(notificationId, notification)
    }

    private fun ensureChannel(context: Context) {
        val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        val channel = NotificationChannel(
            CHANNEL_ID,
            "Recordatorios de Configuración",
            NotificationManager.IMPORTANCE_DEFAULT
        ).apply {
            description = "Avisos puntuales si falta un permiso necesario o dejaste la configuración incompleta."
        }
        manager.createNotificationChannel(channel)
    }
}
