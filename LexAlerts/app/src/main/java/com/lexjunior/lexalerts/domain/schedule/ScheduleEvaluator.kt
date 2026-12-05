package com.lexjunior.lexalerts.domain.schedule

import com.lexjunior.lexalerts.domain.model.ScheduleConfig
import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

object ScheduleEvaluator {

    fun isWithinSchedule(
        config: ScheduleConfig,
        nowEpochMs: Long = System.currentTimeMillis(),
        zoneId: ZoneId = ZoneId.systemDefault()
    ): Boolean {
        if (!config.enabled) return true
        if (config.activeDays.isEmpty()) return false

        val dateTime = LocalDateTime.ofInstant(Instant.ofEpochMilli(nowEpochMs), zoneId)
        val startMinutes = config.startHour.coerceIn(0, 23) * 60 + config.startMinute.coerceIn(0, 59)
        val endMinutes = config.endHour.coerceIn(0, 23) * 60 + config.endMinute.coerceIn(0, 59)
        val currentMinutes = dateTime.hour * 60 + dateTime.minute

        if (startMinutes == endMinutes) {
            return dateTime.dayOfWeek in config.activeDays
        }

        return if (startMinutes < endMinutes) {
            dateTime.dayOfWeek in config.activeDays &&
                currentMinutes in startMinutes until endMinutes
        } else {
            val todayActive = dateTime.dayOfWeek in config.activeDays && currentMinutes >= startMinutes
            val yesterday = dateTime.dayOfWeek.minus(1)
            val yesterdayActive = yesterday in config.activeDays && currentMinutes < endMinutes
            todayActive || yesterdayActive
        }
    }

    fun formatWindowLabel(config: ScheduleConfig): String {
        if (!config.enabled) return "24 horas (siempre activo)"
        val start = "%02d:%02d".format(config.startHour, config.startMinute)
        val end = "%02d:%02d".format(config.endHour, config.endMinute)
        return "$start - $end"
    }

    /**
     * Calcula la próxima hora de apertura para "Finalizar por hoy":
     * usa la hora de inicio configurada si el horario está activo o las 08:00 a. m. por defecto.
     * Exige al menos 4 horas de descanso para evitar re-encenderse en unos minutos durante la mañana.
     */
    fun computeNextResumeEpochMs(
        config: ScheduleConfig,
        nowEpochMs: Long = System.currentTimeMillis(),
        zoneId: ZoneId = ZoneId.systemDefault()
    ): Long {
        val targetHour = if (config.enabled) config.startHour.coerceIn(0, 23) else 8
        val targetMinute = if (config.enabled) config.startMinute.coerceIn(0, 59) else 0
        val useDaysFilter = config.enabled && config.activeDays.isNotEmpty()
        val nowZoned = Instant.ofEpochMilli(nowEpochMs).atZone(zoneId)
        val minLeadMs = 4L * 60 * 60 * 1_000L

        for (dayOffset in 0L..8L) {
            val date = nowZoned.toLocalDate().plusDays(dayOffset)
            if (useDaysFilter && date.dayOfWeek !in config.activeDays) continue
            val candidateMs = date.atTime(targetHour, targetMinute)
                .atZone(zoneId)
                .toInstant()
                .toEpochMilli()
            if (candidateMs >= nowEpochMs + minLeadMs) {
                return candidateMs
            }
        }

        return nowZoned.toLocalDate().plusDays(1)
            .atTime(targetHour, targetMinute)
            .atZone(zoneId)
            .toInstant()
            .toEpochMilli()
    }

    fun formatResumeTimeLabel(
        resumeEpochMs: Long,
        nowEpochMs: Long = System.currentTimeMillis(),
        zoneId: ZoneId = ZoneId.systemDefault(),
        locale: Locale = Locale("es", "PE")
    ): String {
        val nowDate = Instant.ofEpochMilli(nowEpochMs).atZone(zoneId).toLocalDate()
        val targetZoned = Instant.ofEpochMilli(resumeEpochMs).atZone(zoneId)
        val targetDate = targetZoned.toLocalDate()
        val timeText = targetZoned.format(DateTimeFormatter.ofPattern("hh:mm a", locale))
        return when (targetDate) {
            nowDate -> "hoy $timeText"
            nowDate.plusDays(1) -> "mañana $timeText"
            else -> "${targetZoned.format(DateTimeFormatter.ofPattern("EEE d/MM", locale))} $timeText"
        }
    }
}
