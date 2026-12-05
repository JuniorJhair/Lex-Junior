package com.lexjunior.lexalerts.data.preferences

import android.content.Context
import android.content.SharedPreferences
import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.HistoryRetention
import com.lexjunior.lexalerts.domain.model.PcVoiceMode
import com.lexjunior.lexalerts.domain.model.ScheduleConfig
import com.lexjunior.lexalerts.domain.model.ThemeMode
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.VoiceBoostLevel
import com.lexjunior.lexalerts.domain.model.VoiceProfileMode
import com.lexjunior.lexalerts.domain.model.VoiceStyle
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.security.PinCrypto
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.time.DayOfWeek

sealed class PinVerifyResult {
    data object Success : PinVerifyResult()
    data class Invalid(val attemptsRemainingBeforeLock: Int) : PinVerifyResult()
    data class LockedOut(val remainingSeconds: Long) : PinVerifyResult()
}

class SettingsRepository(context: Context) {

    private val prefs: SharedPreferences =
        context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    private val _settings = MutableStateFlow(loadFromPrefs())
    val settings: StateFlow<AppSettings> = _settings.asStateFlow()

    val current: AppSettings
        get() = _settings.value

    @Synchronized
    fun update(transform: (AppSettings) -> AppSettings): AppSettings {
        val updated = transform(_settings.value)
        saveToPrefs(updated)
        _settings.value = updated
        return updated
    }

    fun setOwnerPin(
        pin: String,
        securityQuestion: String = "",
        securityAnswer: String = ""
    ) {
        val digest = PinCrypto.createDigest(pin)
        val cleanQuestion = securityQuestion.trim()
        val hasNewQuestion = cleanQuestion.isNotBlank() && PinCrypto.isValidSecurityAnswer(securityAnswer)
        val answerDigest = if (hasNewQuestion) PinCrypto.createSecurityAnswerDigest(securityAnswer) else null
        update {
            it.copy(
                ownerPinHash = digest.hashBase64,
                ownerPinSalt = digest.saltBase64,
                securityQuestion = if (answerDigest != null) cleanQuestion else it.securityQuestion,
                securityAnswerHash = answerDigest?.hashBase64 ?: it.securityAnswerHash,
                securityAnswerSalt = answerDigest?.saltBase64 ?: it.securityAnswerSalt,
                pinFailedAttempts = 0,
                pinLockedUntilEpochMs = 0L,
                requirePinToRevealTotals = true,
                hideTotals = true
            )
        }
    }

    fun resetPinAfterVerifiedRecovery(newPin: String?) {
        if (newPin == null) {
            clearOwnerPin()
            return
        }
        val digest = PinCrypto.createDigest(newPin)
        update {
            it.copy(
                ownerPinHash = digest.hashBase64,
                ownerPinSalt = digest.saltBase64,
                pinFailedAttempts = 0,
                pinLockedUntilEpochMs = 0L
            )
        }
    }

    fun clearOwnerPin() {
        update {
            it.copy(
                ownerPinHash = "",
                ownerPinSalt = "",
                securityQuestion = "",
                securityAnswerHash = "",
                securityAnswerSalt = "",
                pinFailedAttempts = 0,
                pinLockedUntilEpochMs = 0L,
                requirePinToRevealTotals = false,
                requirePinForSettings = false,
                requirePinForExports = false
            )
        }
    }

    fun verifyOwnerPin(pin: String): Boolean =
        verifyOwnerPinWithThrottle(pin) is PinVerifyResult.Success

    @Synchronized
    fun verifyOwnerPinWithThrottle(pin: String, nowMs: Long = System.currentTimeMillis()): PinVerifyResult =
        verifySecretWithThrottle(nowMs) { snapshot ->
            PinCrypto.verify(pin, snapshot.ownerPinHash, snapshot.ownerPinSalt)
        }

    @Synchronized
    fun verifySecurityAnswerWithThrottle(answer: String, nowMs: Long = System.currentTimeMillis()): PinVerifyResult =
        verifySecretWithThrottle(nowMs) { snapshot ->
            snapshot.hasSecurityQuestion &&
                PinCrypto.verifySecurityAnswer(answer, snapshot.securityAnswerHash, snapshot.securityAnswerSalt)
        }

    private fun verifySecretWithThrottle(
        nowMs: Long,
        matcher: (AppSettings) -> Boolean
    ): PinVerifyResult {
        val snapshot = _settings.value
        if (snapshot.isPinLockedOut(nowMs)) {
            return PinVerifyResult.LockedOut(snapshot.pinLockRemainingSeconds(nowMs))
        }

        if (matcher(snapshot)) {
            if (snapshot.pinFailedAttempts != 0 || snapshot.pinLockedUntilEpochMs != 0L) {
                update { it.copy(pinFailedAttempts = 0, pinLockedUntilEpochMs = 0L) }
            }
            return PinVerifyResult.Success
        }

        val nextFails = snapshot.pinFailedAttempts + 1
        val remainder = nextFails % MAX_ATTEMPTS_PER_WINDOW
        return if (remainder == 0) {
            val escalationStage = (nextFails / MAX_ATTEMPTS_PER_WINDOW).coerceIn(1, 4)
            val lockSeconds = 30L * escalationStage
            update {
                it.copy(
                    pinFailedAttempts = nextFails,
                    pinLockedUntilEpochMs = nowMs + lockSeconds * 1_000L
                )
            }
            PinVerifyResult.LockedOut(lockSeconds)
        } else {
            update { it.copy(pinFailedAttempts = nextFails) }
            PinVerifyResult.Invalid(MAX_ATTEMPTS_PER_WINDOW - remainder)
        }
    }

    private fun loadFromPrefs(): AppSettings {
        val storedDays = prefs.getStringSet(KEY_SCHEDULE_DAYS, null)
            ?.mapNotNull { name -> DayOfWeek.entries.firstOrNull { it.name == name } }
            ?.toSet()
            ?.takeIf { it.isNotEmpty() }
            ?: DayOfWeek.entries.toSet()

        val storedEnabled = prefs.getStringSet(KEY_ENABLED_WALLETS, null)?.toSet()
        val knownWallets = prefs.getStringSet(KEY_KNOWN_WALLETS, null)?.toSet()
        val enabledWallets = if (storedEnabled == null) {
            WalletProvider.defaultEnabledIds
        } else {
            val newlyAdded = WalletProvider.defaultEnabledIds - (knownWallets ?: storedEnabled)
            if (newlyAdded.isNotEmpty()) {
                val merged = storedEnabled + newlyAdded
                prefs.edit()
                    .putStringSet(KEY_ENABLED_WALLETS, merged)
                    .putStringSet(KEY_KNOWN_WALLETS, WalletProvider.defaultEnabledIds)
                    .apply()
                merged
            } else {
                storedEnabled
            }
        }
        if (knownWallets == null) {
            prefs.edit().putStringSet(KEY_KNOWN_WALLETS, WalletProvider.defaultEnabledIds).apply()
        }

        val existingFirstSeen = prefs.getLong(KEY_FIRST_SEEN_AT, 0L)
        val firstSeenMs = if (existingFirstSeen > 0L) {
            existingFirstSeen
        } else {
            val now = System.currentTimeMillis()
            prefs.edit().putLong(KEY_FIRST_SEEN_AT, now).apply()
            now
        }

        return AppSettings(
            usageMode = UsageMode.fromId(prefs.getString(KEY_USAGE_MODE, UsageMode.BUSINESS.id) ?: ""),
            businessName = prefs.getString(KEY_BUSINESS_NAME, "Mi Negocio") ?: "Mi Negocio",
            deviceAlias = prefs.getString(KEY_DEVICE_ALIAS, "Principal") ?: "Principal",
            monitorEnabled = prefs.getBoolean(KEY_MONITOR_ENABLED, true),
            voiceEnabled = prefs.getBoolean(KEY_VOICE_ENABLED, true),
            chimeEnabled = prefs.getBoolean(KEY_CHIME_ENABLED, true),
            voiceProfileMode = VoiceProfileMode.fromId(
                prefs.getString(KEY_VOICE_PROFILE, VoiceProfileMode.ORIGINAL_FEMALE.id) ?: ""
            ),
            customTtsVoiceName = prefs.getString(KEY_CUSTOM_TTS_VOICE, "") ?: "",
            voiceStyle = VoiceStyle.fromId(prefs.getString(KEY_VOICE_STYLE, VoiceStyle.DETAILED.id) ?: ""),
            announceYapeSecurityCode = prefs.getBoolean(KEY_ANNOUNCE_YAPE_CODE, true),
            speechRate = prefs.getFloat(KEY_SPEECH_RATE, 1.0f).coerceIn(0.6f, 1.6f),
            smartVolumeEnabled = prefs.getBoolean(KEY_SMART_VOLUME, true),
            voiceBoostLevel = VoiceBoostLevel.fromId(
                prefs.getString(KEY_VOICE_BOOST_LEVEL, VoiceBoostLevel.TURBO_MARKET.id) ?: ""
            ),
            protectHeadphonesFromBoost = prefs.getBoolean(KEY_PROTECT_HEADPHONES_BOOST, true),
            clearMarketChime = prefs.getBoolean(KEY_CLEAR_MARKET_CHIME, true),
            speakOnlyWithHeadphones = prefs.getBoolean(KEY_HEADPHONES_ONLY, false),
            ephemeralAlertOnly = prefs.getBoolean(KEY_EPHEMERAL_ONLY, false),
            voiceMutedUntilEpochMs = prefs.getLong(KEY_VOICE_MUTED_UNTIL, 0L),
            autoResumeAtEpochMs = prefs.getLong(KEY_AUTO_RESUME_AT, 0L),
            firstSeenEpochMs = firstSeenMs,
            lastSetupReminderEpochMs = prefs.getLong(KEY_LAST_SETUP_REMINDER_AT, 0L),
            lastListenerAlertEpochMs = prefs.getLong(KEY_LAST_LISTENER_ALERT_AT, 0L),
            autoDismissWalletNotifications = prefs.getBoolean(KEY_AUTO_DISMISS, false),
            hideTotals = prefs.getBoolean(KEY_HIDE_TOTALS, false),
            ownerPinHash = prefs.getString(KEY_OWNER_PIN_HASH, "") ?: "",
            ownerPinSalt = prefs.getString(KEY_OWNER_PIN_SALT, "") ?: "",
            securityQuestion = prefs.getString(KEY_SECURITY_QUESTION, "") ?: "",
            securityAnswerHash = prefs.getString(KEY_SECURITY_ANSWER_HASH, "") ?: "",
            securityAnswerSalt = prefs.getString(KEY_SECURITY_ANSWER_SALT, "") ?: "",
            pinFailedAttempts = prefs.getInt(KEY_PIN_FAILED_ATTEMPTS, 0),
            pinLockedUntilEpochMs = prefs.getLong(KEY_PIN_LOCKED_UNTIL, 0L),
            requirePinToRevealTotals = prefs.getBoolean(KEY_PIN_TOTALS, false),
            requirePinForSettings = prefs.getBoolean(KEY_PIN_SETTINGS, false),
            requirePinForExports = prefs.getBoolean(KEY_PIN_EXPORTS, false),
            historyRetention = HistoryRetention.fromId(
                prefs.getString(KEY_RETENTION, HistoryRetention.ALL.id) ?: ""
            ),
            scheduleConfig = ScheduleConfig(
                enabled = prefs.getBoolean(KEY_SCHEDULE_ENABLED, false),
                startHour = prefs.getInt(KEY_SCHEDULE_START_HOUR, 8).coerceIn(0, 23),
                startMinute = prefs.getInt(KEY_SCHEDULE_START_MIN, 0).coerceIn(0, 59),
                endHour = prefs.getInt(KEY_SCHEDULE_END_HOUR, 22).coerceIn(0, 23),
                endMinute = prefs.getInt(KEY_SCHEDULE_END_MIN, 0).coerceIn(0, 59),
                activeDays = storedDays
            ),
            enabledWalletIds = enabledWallets,
            themeMode = ThemeMode.fromId(prefs.getString(KEY_THEME_MODE, ThemeMode.LEX_LIGHT.id) ?: ""),
            deviceRole = DeviceRole.fromId(prefs.getString(KEY_DEVICE_ROLE, DeviceRole.PRINCIPAL.id) ?: ""),
            onboardingCompleted = prefs.getBoolean(KEY_ONBOARDING_DONE, false),
            disclosureAccepted = prefs.getBoolean(KEY_DISCLOSURE_ACCEPTED, false),
            widgetBannerDismissed = prefs.getBoolean(KEY_WIDGET_BANNER_DISMISSED, false),
            pairedHostIp = prefs.getString(KEY_PAIRED_IP, "") ?: "",
            pairedHostPort = prefs.getInt(KEY_PAIRED_PORT, 48720),
            pairedDeviceId = prefs.getString(KEY_PAIRED_DEVICE_ID, "") ?: "",
            pairedSharedSecret = prefs.getString(KEY_PAIRED_SECRET, "") ?: "",
            pairedPrincipalAlias = prefs.getString(KEY_PAIRED_ALIAS, "") ?: "",
            pcVoiceMode = PcVoiceMode.fromId(
                prefs.getString(KEY_PC_VOICE_MODE, PcVoiceMode.PC_WHEN_CONNECTED.id) ?: ""
            ),
            personalLexPosEnabled = prefs.getBoolean(KEY_PERSONAL_LEXPOS_ENABLED, false),
            directDonationPhone = (prefs.getString(KEY_DONATION_PHONE, "") ?: "")
                .ifBlank { AppSettings.DEFAULT_DONATION_PHONE },
            directDonationOwner = (prefs.getString(KEY_DONATION_OWNER, "") ?: "")
                .takeIf { it.isNotBlank() && it != "LexJunior" }
                ?: AppSettings.DEFAULT_DONATION_OWNER
        )
    }

    private fun saveToPrefs(s: AppSettings) {
        prefs.edit()
            .putString(KEY_USAGE_MODE, s.usageMode.id)
            .putString(KEY_BUSINESS_NAME, s.businessName)
            .putString(KEY_DEVICE_ALIAS, s.deviceAlias)
            .putBoolean(KEY_MONITOR_ENABLED, s.monitorEnabled)
            .putBoolean(KEY_VOICE_ENABLED, s.voiceEnabled)
            .putBoolean(KEY_CHIME_ENABLED, s.chimeEnabled)
            .putString(KEY_VOICE_PROFILE, s.voiceProfileMode.id)
            .putString(KEY_CUSTOM_TTS_VOICE, s.customTtsVoiceName)
            .putString(KEY_VOICE_STYLE, s.voiceStyle.id)
            .putBoolean(KEY_ANNOUNCE_YAPE_CODE, s.announceYapeSecurityCode)
            .putFloat(KEY_SPEECH_RATE, s.speechRate)
            .putBoolean(KEY_SMART_VOLUME, s.smartVolumeEnabled)
            .putString(KEY_VOICE_BOOST_LEVEL, s.voiceBoostLevel.id)
            .putBoolean(KEY_PROTECT_HEADPHONES_BOOST, s.protectHeadphonesFromBoost)
            .putBoolean(KEY_CLEAR_MARKET_CHIME, s.clearMarketChime)
            .putBoolean(KEY_HEADPHONES_ONLY, s.speakOnlyWithHeadphones)
            .putBoolean(KEY_EPHEMERAL_ONLY, s.ephemeralAlertOnly)
            .putLong(KEY_VOICE_MUTED_UNTIL, s.voiceMutedUntilEpochMs)
            .putLong(KEY_AUTO_RESUME_AT, s.autoResumeAtEpochMs)
            .putLong(KEY_FIRST_SEEN_AT, s.firstSeenEpochMs)
            .putLong(KEY_LAST_SETUP_REMINDER_AT, s.lastSetupReminderEpochMs)
            .putLong(KEY_LAST_LISTENER_ALERT_AT, s.lastListenerAlertEpochMs)
            .putBoolean(KEY_AUTO_DISMISS, s.autoDismissWalletNotifications)
            .putBoolean(KEY_HIDE_TOTALS, s.hideTotals)
            .putString(KEY_OWNER_PIN_HASH, s.ownerPinHash)
            .putString(KEY_OWNER_PIN_SALT, s.ownerPinSalt)
            .putString(KEY_SECURITY_QUESTION, s.securityQuestion)
            .putString(KEY_SECURITY_ANSWER_HASH, s.securityAnswerHash)
            .putString(KEY_SECURITY_ANSWER_SALT, s.securityAnswerSalt)
            .putInt(KEY_PIN_FAILED_ATTEMPTS, s.pinFailedAttempts)
            .putLong(KEY_PIN_LOCKED_UNTIL, s.pinLockedUntilEpochMs)
            .putBoolean(KEY_PIN_TOTALS, s.requirePinToRevealTotals)
            .putBoolean(KEY_PIN_SETTINGS, s.requirePinForSettings)
            .putBoolean(KEY_PIN_EXPORTS, s.requirePinForExports)
            .putString(KEY_RETENTION, s.historyRetention.id)
            .putBoolean(KEY_SCHEDULE_ENABLED, s.scheduleConfig.enabled)
            .putInt(KEY_SCHEDULE_START_HOUR, s.scheduleConfig.startHour)
            .putInt(KEY_SCHEDULE_START_MIN, s.scheduleConfig.startMinute)
            .putInt(KEY_SCHEDULE_END_HOUR, s.scheduleConfig.endHour)
            .putInt(KEY_SCHEDULE_END_MIN, s.scheduleConfig.endMinute)
            .putStringSet(KEY_SCHEDULE_DAYS, s.scheduleConfig.activeDays.map { it.name }.toSet())
            .putStringSet(KEY_ENABLED_WALLETS, s.enabledWalletIds)
            .putStringSet(KEY_KNOWN_WALLETS, WalletProvider.defaultEnabledIds)
            .putString(KEY_THEME_MODE, s.themeMode.id)
            .putString(KEY_DEVICE_ROLE, s.deviceRole.id)
            .putBoolean(KEY_ONBOARDING_DONE, s.onboardingCompleted)
            .putBoolean(KEY_DISCLOSURE_ACCEPTED, s.disclosureAccepted)
            .putBoolean(KEY_WIDGET_BANNER_DISMISSED, s.widgetBannerDismissed)
            .putString(KEY_PAIRED_IP, s.pairedHostIp)
            .putInt(KEY_PAIRED_PORT, s.pairedHostPort)
            .putString(KEY_PAIRED_DEVICE_ID, s.pairedDeviceId)
            .putString(KEY_PAIRED_SECRET, s.pairedSharedSecret)
            .putString(KEY_PAIRED_ALIAS, s.pairedPrincipalAlias)
            .putString(KEY_PC_VOICE_MODE, s.pcVoiceMode.id)
            .putBoolean(KEY_PERSONAL_LEXPOS_ENABLED, s.personalLexPosEnabled)
            .putString(KEY_DONATION_PHONE, s.directDonationPhone)
            .putString(KEY_DONATION_OWNER, s.directDonationOwner)
            .apply()
    }

    private companion object {
        const val MAX_ATTEMPTS_PER_WINDOW = 5
        const val PREFS_NAME = "lex_alerts_settings_v1"
        const val KEY_USAGE_MODE = "usage_mode"
        const val KEY_BUSINESS_NAME = "business_name"
        const val KEY_DEVICE_ALIAS = "device_alias"
        const val KEY_MONITOR_ENABLED = "monitor_enabled"
        const val KEY_VOICE_ENABLED = "voice_enabled"
        const val KEY_CHIME_ENABLED = "chime_enabled"
        const val KEY_VOICE_PROFILE = "voice_profile"
        const val KEY_CUSTOM_TTS_VOICE = "custom_tts_voice"
        const val KEY_VOICE_STYLE = "voice_style"
        const val KEY_ANNOUNCE_YAPE_CODE = "announce_yape_code"
        const val KEY_SPEECH_RATE = "speech_rate"
        const val KEY_SMART_VOLUME = "smart_volume"
        const val KEY_HEADPHONES_ONLY = "headphones_only"
        const val KEY_EPHEMERAL_ONLY = "ephemeral_only"
        const val KEY_VOICE_MUTED_UNTIL = "voice_muted_until"
        const val KEY_AUTO_RESUME_AT = "auto_resume_at"
        const val KEY_FIRST_SEEN_AT = "first_seen_at"
        const val KEY_LAST_SETUP_REMINDER_AT = "last_setup_reminder_at"
        const val KEY_LAST_LISTENER_ALERT_AT = "last_listener_alert_at"
        const val KEY_AUTO_DISMISS = "auto_dismiss"
        const val KEY_HIDE_TOTALS = "hide_totals"
        const val KEY_OWNER_PIN_HASH = "owner_pin_hash"
        const val KEY_OWNER_PIN_SALT = "owner_pin_salt"
        const val KEY_SECURITY_QUESTION = "security_question"
        const val KEY_SECURITY_ANSWER_HASH = "security_answer_hash"
        const val KEY_SECURITY_ANSWER_SALT = "security_answer_salt"
        const val KEY_PIN_FAILED_ATTEMPTS = "pin_failed_attempts"
        const val KEY_PIN_LOCKED_UNTIL = "pin_locked_until"
        const val KEY_PIN_TOTALS = "pin_totals"
        const val KEY_PIN_SETTINGS = "pin_settings"
        const val KEY_PIN_EXPORTS = "pin_exports"
        const val KEY_RETENTION = "history_retention"
        const val KEY_SCHEDULE_ENABLED = "schedule_enabled"
        const val KEY_SCHEDULE_START_HOUR = "schedule_start_hour"
        const val KEY_SCHEDULE_START_MIN = "schedule_start_min"
        const val KEY_SCHEDULE_END_HOUR = "schedule_end_hour"
        const val KEY_SCHEDULE_END_MIN = "schedule_end_min"
        const val KEY_SCHEDULE_DAYS = "schedule_days"
        const val KEY_ENABLED_WALLETS = "enabled_wallets"
        const val KEY_KNOWN_WALLETS = "known_wallets"
        const val KEY_THEME_MODE = "theme_mode"
        const val KEY_DEVICE_ROLE = "device_role"
        const val KEY_ONBOARDING_DONE = "onboarding_done"
        const val KEY_DISCLOSURE_ACCEPTED = "disclosure_accepted"
        const val KEY_WIDGET_BANNER_DISMISSED = "widget_banner_dismissed"
        const val KEY_PAIRED_IP = "paired_ip"
        const val KEY_PAIRED_PORT = "paired_port"
        const val KEY_PAIRED_DEVICE_ID = "paired_device_id"
        const val KEY_PAIRED_SECRET = "paired_secret"
        const val KEY_PAIRED_ALIAS = "paired_alias"
        const val KEY_PC_VOICE_MODE = "pc_voice_mode"
        const val KEY_PERSONAL_LEXPOS_ENABLED = "personal_lexpos_enabled"
        const val KEY_DONATION_PHONE = "donation_phone"
        const val KEY_DONATION_OWNER = "donation_owner"
        const val KEY_VOICE_BOOST_LEVEL = "voice_boost_level"
        const val KEY_PROTECT_HEADPHONES_BOOST = "protect_headphones_boost"
        const val KEY_CLEAR_MARKET_CHIME = "clear_market_chime"
    }
}
