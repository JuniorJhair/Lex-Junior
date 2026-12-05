package com.lexjunior.lexalerts.domain.model

import java.time.DayOfWeek
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

enum class UsageMode(val id: String, val label: String, val subtitle: String) {
    BUSINESS(
        id = "business",
        label = "Modo Negocio",
        subtitle = "Para tiendas y comercios: totales de caja, PDF/Excel, PIN y equipos Wi-Fi."
    ),
    PERSONAL(
        id = "personal",
        label = "Modo Personal",
        subtitle = "Notificador limpio para ti: anuncia tus cobros, modo audífonos e historial simple."
    );

    companion object {
        fun fromId(id: String): UsageMode = entries.firstOrNull { it.id == id } ?: BUSINESS
    }
}

enum class ThemeMode(val id: String, val label: String, val subtitle: String) {
    LEX_LIGHT("lex_light", "LexJunior Claro", "Blanco limpio con acentos naranja Lex"),
    LEX_DARK("lex_dark", "LexJunior Oscuro", "Oscuro elegante con naranja sobrio"),
    GRAPHITE("graphite", "Grafito", "Tonos neutros de bajo contraste");

    companion object {
        fun fromId(id: String): ThemeMode = entries.firstOrNull { it.id == id } ?: LEX_LIGHT
    }
}

enum class VoiceProfileMode(val id: String, val label: String, val subtitle: String) {
    ORIGINAL_FEMALE("original_female", "Mujer (Original)", "Voz femenina estándar del dispositivo"),
    NATURAL_MALE("natural_male", "Hombre (Natural)", "Voz masculina grave disponible o adaptada"),
    CUSTOM_SYSTEM("custom_system", "Voz del teléfono", "Usa la voz exacta instalada que elijas");

    companion object {
        fun fromId(id: String): VoiceProfileMode = entries.firstOrNull { it.id == id } ?: ORIGINAL_FEMALE
    }
}

enum class VoiceBoostLevel(
    val id: String,
    val label: String,
    val subtitle: String,
    val loudnessGainMb: Int,
    val softPreGain: Float,
    val chimeAmplitude: Double,
    val streamVolumeFraction: Float
) {
    NORMAL(
        id = "normal",
        label = "Normal (88%)",
        subtitle = "Estándar cuidadoso con el altavoz",
        loudnessGainMb = 0,
        softPreGain = 1.0f,
        chimeAmplitude = 20_000.0,
        streamVolumeFraction = 0.88f
    ),
    HIGH(
        id = "high",
        label = "Alto (100%)",
        subtitle = "Aprovecha el 100% real del altavoz",
        loudnessGainMb = 400,
        softPreGain = 1.15f,
        chimeAmplitude = 25_000.0,
        streamVolumeFraction = 1.0f
    ),
    TURBO_MARKET(
        id = "turbo_market",
        label = "Turbo Mercado (+8 dB)",
        subtitle = "Ideal para bodegas, calle o locales con música",
        loudnessGainMb = 850,
        softPreGain = 1.32f,
        chimeAmplitude = 30_000.0,
        streamVolumeFraction = 1.0f
    ),
    MAX_BOOTH(
        id = "max_booth",
        label = "Máximo Feria (+13 dB)",
        subtitle = "Máxima potencia con limitador anti-distorsión",
        loudnessGainMb = 1300,
        softPreGain = 1.50f,
        chimeAmplitude = 31_800.0,
        streamVolumeFraction = 1.0f
    );

    companion object {
        fun fromId(id: String): VoiceBoostLevel =
            entries.firstOrNull { it.id == id } ?: TURBO_MARKET
    }
}

enum class VoiceStyle(val id: String, val label: String) {
    SHORT("short", "Corto (Monto + Nombre)"),
    DETAILED("detailed", "Detallado (Completo)");

    companion object {
        fun fromId(id: String): VoiceStyle = entries.firstOrNull { it.id == id } ?: DETAILED
    }
}

enum class HistoryRetention(val id: String, val label: String, val days: Int?) {
    ALL("all", "Conservar todo", null),
    TODAY("today", "Solo hoy", 1),
    DAYS_2("2d", "Últimos 2 días", 2),
    DAYS_7("7d", "Últimos 7 días", 7),
    DAYS_15("15d", "Últimos 15 días", 15),
    DAYS_30("30d", "Últimos 30 días", 30),
    YEAR_1("365d", "Último año", 365);

    companion object {
        fun fromId(id: String): HistoryRetention = entries.firstOrNull { it.id == id } ?: ALL
    }
}

enum class DateFilterPreset(val id: String, val label: String) {
    ALL("all", "Todo el historial"),
    TODAY("today", "Hoy"),
    YESTERDAY("yesterday", "Ayer"),
    DAYS_2("2d", "Últimos 2 días"),
    WEEK_7("7d", "Últimos 7 días"),
    FORTNIGHT_15("15d", "Últimos 15 días"),
    MONTH_30("30d", "Últimos 30 días"),
    YEAR_365("365d", "Este año"),
    CUSTOM("custom", "Fechas personalizadas");
}

enum class PaymentSortOrder(val id: String, val label: String) {
    NEWEST("newest", "Más recientes"),
    OLDEST("oldest", "Más antiguos"),
    HIGHEST_AMOUNT("highest", "Mayor monto"),
    LOWEST_AMOUNT("lowest", "Menor monto");
}

data class DateRangeSelection(
    val preset: DateFilterPreset = DateFilterPreset.ALL,
    val customStartDate: LocalDate? = null,
    val customEndDate: LocalDate? = null
) {
    fun resolveBounds(
        zone: ZoneId = ZoneId.systemDefault(),
        today: LocalDate = LocalDate.now(zone)
    ): Pair<Long, Long>? {
        val (startDate, endDate) = when (preset) {
            DateFilterPreset.ALL -> return null
            DateFilterPreset.TODAY -> today to today
            DateFilterPreset.YESTERDAY -> today.minusDays(1) to today.minusDays(1)
            DateFilterPreset.DAYS_2 -> today.minusDays(1) to today
            DateFilterPreset.WEEK_7 -> today.minusDays(6) to today
            DateFilterPreset.FORTNIGHT_15 -> today.minusDays(14) to today
            DateFilterPreset.MONTH_30 -> today.minusDays(29) to today
            DateFilterPreset.YEAR_365 -> today.withDayOfYear(1) to today
            DateFilterPreset.CUSTOM -> {
                val s = customStartDate ?: today
                val e = customEndDate ?: s
                if (s.isAfter(e)) e to s else s to e
            }
        }
        val startMs = startDate.atStartOfDay(zone).toInstant().toEpochMilli()
        val endMs = endDate.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()
        return startMs to endMs
    }

    fun displayLabel(
        locale: Locale = Locale("es", "PE"),
        compactAll: Boolean = false
    ): String {
        if (preset != DateFilterPreset.CUSTOM) {
            return if (compactAll && preset == DateFilterPreset.ALL) "Todo" else preset.label
        }
        val s = customStartDate
        val e = customEndDate ?: s
        if (s == null) return preset.label
        val fmt = DateTimeFormatter.ofPattern("dd/MM/yy", locale)
        return if (s == e || e == null) s.format(fmt) else "${s.format(fmt)} - ${e.format(fmt)}"
    }
}

enum class DeviceRole(val id: String, val label: String, val description: String) {
    PRINCIPAL(
        id = "principal",
        label = "Principal (Central)",
        description = "Escucha notificaciones de pago aquí y las comparte por Wi-Fi local."
    ),
    SATELLITE(
        id = "satellite",
        label = "Satélite (Solo Voz)",
        description = "Solo anuncia cada cobro por voz o parlante. Oculta montos del día y ajustes."
    ),
    MULTICAJA(
        id = "multicaja",
        label = "Multicaja (Cajero)",
        description = "Anuncia pagos en tiempo real, ve cobros del turno y registra ventas en efectivo."
    ),
    LEX_POS(
        id = "lexpos",
        label = "PC / Laptop (Lex POS)",
        description = "Envía cobros en vivo, historial reciente y códigos de barras hacia tu caja Windows LexPOS."
    );

    companion object {
        fun fromId(id: String): DeviceRole = entries.firstOrNull { it.id == id } ?: PRINCIPAL
    }
}

enum class PcVoiceMode(val id: String, val label: String, val subtitle: String) {
    MOBILE_ONLY("mobile_only", "Solo Celular", "El teléfono siempre anuncia los cobros."),
    PC_WHEN_CONNECTED("pc_when_connected", "Priorizar PC / Bluetooth", "Habla por LexPOS en tu laptop mientras esté conectada; si se desconecta, el celular retoma."),
    BOTH("both", "Ambos a la vez", "Suena en el teléfono y en la laptop simultáneamente.");

    companion object {
        fun fromId(id: String): PcVoiceMode = entries.firstOrNull { it.id == id } ?: PC_WHEN_CONNECTED
    }
}

data class ScheduleConfig(
    val enabled: Boolean = false,
    val startHour: Int = 8,
    val startMinute: Int = 0,
    val endHour: Int = 22,
    val endMinute: Int = 0,
    val activeDays: Set<DayOfWeek> = DayOfWeek.entries.toSet()
)

data class AppSettings(
    val usageMode: UsageMode = UsageMode.BUSINESS,
    val businessName: String = "Mi Negocio",
    val deviceAlias: String = "Principal",
    val monitorEnabled: Boolean = true,
    val voiceEnabled: Boolean = true,
    val chimeEnabled: Boolean = true,
    val voiceProfileMode: VoiceProfileMode = VoiceProfileMode.ORIGINAL_FEMALE,
    val customTtsVoiceName: String = "",
    val voiceStyle: VoiceStyle = VoiceStyle.DETAILED,
    val announceYapeSecurityCode: Boolean = true,
    val speechRate: Float = 1.0f,
    val smartVolumeEnabled: Boolean = true,
    val voiceBoostLevel: VoiceBoostLevel = VoiceBoostLevel.TURBO_MARKET,
    val protectHeadphonesFromBoost: Boolean = true,
    val clearMarketChime: Boolean = true,
    val speakOnlyWithHeadphones: Boolean = false,
    val ephemeralAlertOnly: Boolean = false,
    val voiceMutedUntilEpochMs: Long = 0L,
    val autoResumeAtEpochMs: Long = 0L,
    val firstSeenEpochMs: Long = 0L,
    val lastSetupReminderEpochMs: Long = 0L,
    val lastListenerAlertEpochMs: Long = 0L,
    val autoDismissWalletNotifications: Boolean = false,
    val hideTotals: Boolean = false,
    val ownerPinHash: String = "",
    val ownerPinSalt: String = "",
    val securityQuestion: String = "",
    val securityAnswerHash: String = "",
    val securityAnswerSalt: String = "",
    val pinFailedAttempts: Int = 0,
    val pinLockedUntilEpochMs: Long = 0L,
    val requirePinToRevealTotals: Boolean = false,
    val requirePinForSettings: Boolean = false,
    val requirePinForExports: Boolean = false,
    val historyRetention: HistoryRetention = HistoryRetention.ALL,
    val scheduleConfig: ScheduleConfig = ScheduleConfig(),
    val enabledWalletIds: Set<String> = WalletProvider.defaultEnabledIds,
    val themeMode: ThemeMode = ThemeMode.LEX_LIGHT,
    val deviceRole: DeviceRole = DeviceRole.PRINCIPAL,
    val onboardingCompleted: Boolean = false,
    val disclosureAccepted: Boolean = false,
    val widgetBannerDismissed: Boolean = false,
    val pairedHostIp: String = "",
    val pairedHostPort: Int = 48720,
    val pairedDeviceId: String = "",
    val pairedSharedSecret: String = "",
    val pairedPrincipalAlias: String = "",
    val pcVoiceMode: PcVoiceMode = PcVoiceMode.PC_WHEN_CONNECTED,
    val personalLexPosEnabled: Boolean = false,
    val directDonationPhone: String = DEFAULT_DONATION_PHONE,
    val directDonationOwner: String = DEFAULT_DONATION_OWNER
) {
    companion object {
        const val DEFAULT_DONATION_PHONE = "+51 922 840 585"
        const val DEFAULT_DONATION_OWNER = "Junior Jhair Pacherrez Neira"
        const val SUPPORT_WHATSAPP_DIGITS = "51922840585"
        const val SUPPORT_EMAIL = "juniortopscr7@gmail.com"
        const val OFFICIAL_YAPE_QR_PAYLOAD =
            "0002010102113944ys+Mou7eF1mM5q2t1pHenRo26WZJiGPOGXe9B1lVrns=5204561153036045802PE5906YAPERO6004Lima63048E08"
    }
    val hasOwnerPin: Boolean
        get() = ownerPinHash.isNotBlank() && ownerPinSalt.isNotBlank()

    val hasSecurityQuestion: Boolean
        get() = securityQuestion.isNotBlank() && securityAnswerHash.isNotBlank() && securityAnswerSalt.isNotBlank()

    fun isPinLockedOut(nowMs: Long = System.currentTimeMillis()): Boolean =
        pinLockedUntilEpochMs > nowMs

    fun pinLockRemainingSeconds(nowMs: Long = System.currentTimeMillis()): Long =
        ((pinLockedUntilEpochMs - nowMs).coerceAtLeast(0L) + 999L) / 1000L

    fun isVoiceTemporarilyMuted(nowMs: Long = System.currentTimeMillis()): Boolean =
        voiceMutedUntilEpochMs > nowMs
}
