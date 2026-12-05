package com.lexjunior.lexalerts.widget

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.os.Build
import android.widget.RemoteViews
import com.lexjunior.lexalerts.LexAlertsApp
import com.lexjunior.lexalerts.MainActivity
import com.lexjunior.lexalerts.R
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.schedule.ScheduleEvaluator
import com.lexjunior.lexalerts.update.PlatformAppUpdater
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

class LexAlertsWidgetProvider : AppWidgetProvider() {

    override fun onEnabled(context: Context) {
        super.onEnabled(context)
        syncPinnedState(context)
        updateAllAsync(context)
    }

    override fun onUpdate(
        context: Context,
        appWidgetManager: AppWidgetManager,
        appWidgetIds: IntArray
    ) {
        syncPinnedState(context)
        updateAllAsync(context)
    }

    override fun onDeleted(context: Context, appWidgetIds: IntArray) {
        super.onDeleted(context, appWidgetIds)
        syncPinnedState(context)
    }

    override fun onDisabled(context: Context) {
        super.onDisabled(context)
        _hasPinnedWidgetsFlow.value = false
    }

    override fun onReceive(context: Context, intent: Intent) {
        super.onReceive(context, intent)
        when (intent.action) {
            ACTION_TOGGLE_VOICE -> {
                val app = LexAlertsApp.from(context.applicationContext)
                app.settingsRepository.update {
                    it.copy(voiceEnabled = !it.voiceEnabled, voiceMutedUntilEpochMs = 0L)
                }
                updateAllAsync(context)
            }
            ACTION_REFRESH,
            ACTION_WIDGET_PINNED -> {
                syncPinnedState(context)
                updateAllAsync(context)
            }
        }
    }

    companion object {
        const val ACTION_TOGGLE_VOICE = "com.lexjunior.lexalerts.ACTION_WIDGET_TOGGLE_VOICE"
        const val ACTION_TOGGLE_MONITOR = "com.lexjunior.lexalerts.ACTION_WIDGET_TOGGLE_MONITOR"
        const val ACTION_WIDGET_PINNED = "com.lexjunior.lexalerts.ACTION_WIDGET_PINNED"
        const val ACTION_REFRESH = "com.lexjunior.lexalerts.ACTION_WIDGET_REFRESH"

        private val widgetScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        private val TIME_FMT = DateTimeFormatter.ofPattern("d MMM • hh:mm a", Locale("es", "PE"))
        private val _hasPinnedWidgetsFlow = MutableStateFlow(false)
        val hasPinnedWidgetsFlow: StateFlow<Boolean> = _hasPinnedWidgetsFlow.asStateFlow()

        fun requestUpdate(context: Context) {
            updateAllAsync(context.applicationContext)
        }

        fun isWidgetPinned(context: Context): Boolean {
            val manager = AppWidgetManager.getInstance(context)
            val component = ComponentName(context, LexAlertsWidgetProvider::class.java)
            return runCatching { manager.getAppWidgetIds(component).isNotEmpty() }.getOrDefault(false)
        }

        fun syncPinnedState(context: Context): Boolean {
            val pinned = isWidgetPinned(context.applicationContext)
            _hasPinnedWidgetsFlow.value = pinned
            return pinned
        }

        fun canRequestPinWidget(context: Context): Boolean {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return false
            val manager = AppWidgetManager.getInstance(context)
            return runCatching { manager.isRequestPinAppWidgetSupported }.getOrDefault(false)
        }

        fun requestPinWidget(context: Context): Boolean {
            if (!canRequestPinWidget(context)) return false
            val appCtx = context.applicationContext
            val manager = AppWidgetManager.getInstance(appCtx)
            val component = ComponentName(appCtx, LexAlertsWidgetProvider::class.java)
            val callbackIntent = Intent(appCtx, WidgetActionReceiver::class.java).apply {
                action = ACTION_WIDGET_PINNED
            }
            val successCallback = PendingIntent.getBroadcast(
                appCtx,
                204,
                callbackIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            return runCatching {
                manager.requestPinAppWidget(component, null, successCallback)
            }.getOrDefault(false)
        }

        private fun updateAllAsync(context: Context) {
            val appWidgetManager = AppWidgetManager.getInstance(context)
            val component = ComponentName(context, LexAlertsWidgetProvider::class.java)
            val ids = appWidgetManager.getAppWidgetIds(component)
            _hasPinnedWidgetsFlow.value = ids.isNotEmpty()
            if (ids.isEmpty()) return

            widgetScope.launch {
                val app = LexAlertsApp.from(context.applicationContext)
                val settings = app.settingsRepository.current
                val (summary, latest) = app.paymentRepository.getTodaySnapshot()

                val isSatellite = settings.usageMode == UsageMode.BUSINESS &&
                    settings.deviceRole == DeviceRole.SATELLITE

                val customBiz = settings.businessName.trim().takeIf {
                    it.isNotBlank() && it != "Mi Negocio"
                }
                val titleText = when {
                    settings.usageMode == UsageMode.PERSONAL -> "Lex Alerts"
                    customBiz != null -> customBiz
                    else -> "Lex Alerts"
                }

                val totalPrefix = if (settings.usageMode == UsageMode.PERSONAL) "Recibido hoy" else "Total hoy"
                val totalLabel = if (isSatellite) {
                    "Modo Satélite"
                } else {
                    "$totalPrefix (${summary.paymentCount} cobros)"
                }
                val totalDisplay = when {
                    isSatellite -> "Solo Voz"
                    settings.hideTotals -> "S/ ****"
                    else -> PaymentRecord.formatSoles(summary.totalCents)
                }

                val nowMs = System.currentTimeMillis()
                val forcedLock = PlatformAppUpdater.isForcedLockActive(context)
                val withinSchedule = ScheduleEvaluator.isWithinSchedule(settings.scheduleConfig, nowMs)
                val isActive = !forcedLock && settings.monitorEnabled && withinSchedule

                val lastSender = when {
                    forcedLock -> "Actualización obligatoria"
                    isSatellite -> "Escucha sincronizada"
                    latest == null -> if (settings.monitorEnabled) "Esperando cobros..." else "Monitor apagado"
                    else -> latest.senderName
                }
                val lastMeta = when {
                    forcedLock -> "Toca aquí para actualizar Lex Alerts"
                    !settings.monitorEnabled && settings.autoResumeAtEpochMs > nowMs ->
                        "Finalizado • Reactiva ${ScheduleEvaluator.formatResumeTimeLabel(settings.autoResumeAtEpochMs, nowMs)}"
                    !settings.monitorEnabled -> "Ahorrando batería • Toca APAGADO para encender"
                    isSatellite -> "Los montos están ocultos aquí"
                    latest == null -> "Mantén el monitor encendido"
                    else -> {
                        val whenStr = Instant.ofEpochMilli(latest.receivedAtEpochMs)
                            .atZone(ZoneId.systemDefault())
                            .format(TIME_FMT)
                        "${latest.wallet.displayName} • $whenStr"
                    }
                }
                val lastAmount = when {
                    isSatellite || latest == null -> ""
                    settings.hideTotals -> "S/ ***"
                    else -> "+${latest.formattedAmount}"
                }

                val openPending = PendingIntent.getActivity(
                    context,
                    201,
                    Intent(context, MainActivity::class.java),
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
                )
                val toggleVoicePending = PendingIntent.getBroadcast(
                    context,
                    202,
                    Intent(context, WidgetActionReceiver::class.java).apply { action = ACTION_TOGGLE_VOICE },
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
                )
                val toggleMonitorPending = PendingIntent.getBroadcast(
                    context,
                    203,
                    Intent(context, WidgetActionReceiver::class.java).apply { action = ACTION_TOGGLE_MONITOR },
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
                )

                val badgeText = when {
                    forcedLock -> "ACTUALIZAR"
                    isActive -> "EN VIVO"
                    settings.monitorEnabled -> "HORARIO"
                    else -> "APAGADO"
                }

                for (widgetId in ids) {
                    val views = RemoteViews(context.packageName, R.layout.lex_alerts_widget).apply {
                        setTextViewText(R.id.widget_title, titleText)
                        setTextViewText(R.id.widget_status_badge, badgeText)
                        setInt(
                            R.id.widget_status_badge,
                            "setBackgroundResource",
                            if (isActive) R.drawable.widget_badge_live else R.drawable.widget_badge_pause
                        )
                        setTextColor(
                            R.id.widget_status_badge,
                            if (isActive) Color.parseColor("#FF6EE7B7") else Color.parseColor("#FFFCD34D")
                        )
                        setTextViewText(R.id.widget_last_sender, lastSender)
                        setTextViewText(R.id.widget_last_meta, lastMeta)
                        setTextViewText(R.id.widget_last_amount, lastAmount)
                        setTextViewText(R.id.widget_total_label, totalLabel)
                        setTextViewText(R.id.widget_total_amount, totalDisplay)
                        setTextViewText(
                            R.id.widget_toggle_voice,
                            if (settings.voiceEnabled && !settings.isVoiceTemporarilyMuted()) "Voz ON" else "Silencio"
                        )
                        setOnClickPendingIntent(R.id.widget_root, openPending)
                        setOnClickPendingIntent(R.id.widget_status_badge, toggleMonitorPending)
                        setOnClickPendingIntent(R.id.widget_toggle_voice, toggleVoicePending)
                    }
                    appWidgetManager.updateAppWidget(widgetId, views)
                }
            }
        }
    }
}
