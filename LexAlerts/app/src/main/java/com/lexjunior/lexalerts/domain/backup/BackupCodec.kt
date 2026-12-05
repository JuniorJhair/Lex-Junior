package com.lexjunior.lexalerts.domain.backup

import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.HistoryRetention
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.ScheduleConfig
import com.lexjunior.lexalerts.domain.model.ThemeMode
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.VoiceProfileMode
import com.lexjunior.lexalerts.domain.model.VoiceStyle
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.security.LanPairingCrypto
import com.lexjunior.lexalerts.network.WireCodec
import java.time.DayOfWeek

data class BackupSettingsSnapshot(
    val usageMode: UsageMode,
    val businessName: String,
    val deviceAlias: String,
    val themeMode: ThemeMode,
    val voiceProfileMode: VoiceProfileMode,
    val customTtsVoiceName: String,
    val voiceStyle: VoiceStyle,
    val announceYapeSecurityCode: Boolean,
    val speechRate: Float,
    val smartVolumeEnabled: Boolean,
    val speakOnlyWithHeadphones: Boolean,
    val autoDismissWalletNotifications: Boolean,
    val historyRetention: HistoryRetention,
    val scheduleConfig: ScheduleConfig,
    val enabledWalletIds: Set<String>
) {
    fun applyTo(current: AppSettings): AppSettings = current.copy(
        usageMode = usageMode,
        businessName = businessName,
        deviceAlias = deviceAlias,
        themeMode = themeMode,
        voiceProfileMode = voiceProfileMode,
        customTtsVoiceName = customTtsVoiceName,
        voiceStyle = voiceStyle,
        announceYapeSecurityCode = announceYapeSecurityCode,
        speechRate = speechRate,
        smartVolumeEnabled = smartVolumeEnabled,
        speakOnlyWithHeadphones = speakOnlyWithHeadphones,
        autoDismissWalletNotifications = autoDismissWalletNotifications,
        historyRetention = historyRetention,
        scheduleConfig = scheduleConfig,
        enabledWalletIds = enabledWalletIds
    )
}

data class DecodedBackup(
    val createdAtMs: Long,
    val settings: BackupSettingsSnapshot?,
    val payments: List<PaymentRecord>
)

sealed class BackupDecodeResult {
    data class Success(val backup: DecodedBackup) : BackupDecodeResult()
    data object NeedsPassword : BackupDecodeResult()
    data class Invalid(val reason: String) : BackupDecodeResult()
}

/**
 * Codificador 100% Kotlin (sin dependencia de org.json) para copias de seguridad locales
 * automáticas y portables `.lexbackup`, con verificación SHA-256 y cifrado opcional AES-256-GCM.
 */
object BackupCodec {
    private const val MAGIC_HEADER = "LEXALERTS_BACKUP_V1"
    private const val ENCRYPTED_PREFIX = "LEXALERTS_ENC_V1|"

    fun isEncryptedPayload(raw: String): Boolean =
        raw.trimStart().startsWith(ENCRYPTED_PREFIX)

    fun encodePlain(
        settings: AppSettings,
        payments: List<PaymentRecord>,
        nowMs: Long = System.currentTimeMillis()
    ): String {
        val cleanPayments = payments.filter {
            it.wallet != WalletProvider.TEST_SIMULATION && it.amountCents > 0L
        }
        val headerMap = linkedMapOf(
            "createdAtMs" to nowMs.toString(),
            "paymentCount" to cleanPayments.size.toString(),
            "usageMode" to settings.usageMode.id,
            "businessName" to settings.businessName,
            "deviceAlias" to settings.deviceAlias,
            "themeMode" to settings.themeMode.id,
            "voiceProfileMode" to settings.voiceProfileMode.id,
            "customTtsVoiceName" to settings.customTtsVoiceName,
            "voiceStyle" to settings.voiceStyle.id,
            "announceYapeSecurityCode" to settings.announceYapeSecurityCode.toString(),
            "speechRate" to settings.speechRate.toString(),
            "smartVolumeEnabled" to settings.smartVolumeEnabled.toString(),
            "speakOnlyWithHeadphones" to settings.speakOnlyWithHeadphones.toString(),
            "autoDismiss" to settings.autoDismissWalletNotifications.toString(),
            "retention" to settings.historyRetention.id,
            "scheduleEnabled" to settings.scheduleConfig.enabled.toString(),
            "scheduleStartHour" to settings.scheduleConfig.startHour.toString(),
            "scheduleStartMin" to settings.scheduleConfig.startMinute.toString(),
            "scheduleEndHour" to settings.scheduleConfig.endHour.toString(),
            "scheduleEndMin" to settings.scheduleConfig.endMinute.toString(),
            "scheduleDays" to settings.scheduleConfig.activeDays.joinToString(",") { it.name },
            "enabledWallets" to settings.enabledWalletIds.joinToString(",")
        )

        val body = buildString {
            append(MAGIC_HEADER).append('\n')
            append("H|").append(WireCodec.encodeMap(headerMap)).append('\n')
            for (p in cleanPayments) {
                val pMap = linkedMapOf(
                    "walletId" to p.wallet.id,
                    "amountCents" to p.amountCents.toString(),
                    "senderName" to p.senderName,
                    "sourcePackage" to p.sourcePackage,
                    "deviceAlias" to p.deviceAlias,
                    "receivedAtEpochMs" to p.receivedAtEpochMs.toString(),
                    "verifiedFromSystem" to p.verifiedFromSystem.toString(),
                    "isManualEntry" to p.isManualEntry.toString(),
                    "note" to p.note,
                    "securityCode" to p.securityCode,
                    "fingerprint" to p.fingerprint,
                    "rawPreview" to p.rawPreview
                )
                append("P|").append(WireCodec.encodeMap(pMap)).append('\n')
            }
        }
        val digest = LanPairingCrypto.sha256Hex(body)
        return "${body}SHA256|$digest"
    }

    fun encode(
        settings: AppSettings,
        payments: List<PaymentRecord>,
        password: String? = null,
        nowMs: Long = System.currentTimeMillis()
    ): String {
        val plain = encodePlain(settings, payments, nowMs)
        val cleanPwd = password?.trim().orEmpty()
        return if (cleanPwd.isNotEmpty()) {
            LanPairingCrypto.encryptWithPassword(cleanPwd, plain)
        } else {
            plain
        }
    }

    fun decode(rawPayload: String, password: String? = null): BackupDecodeResult {
        val trimmed = rawPayload.trim()
        if (trimmed.isEmpty()) return BackupDecodeResult.Invalid("El archivo está vacío.")

        val plain = if (isEncryptedPayload(trimmed)) {
            val pwd = password?.trim().orEmpty()
            if (pwd.isEmpty()) return BackupDecodeResult.NeedsPassword
            LanPairingCrypto.decryptWithPassword(pwd, trimmed)
                ?: return BackupDecodeResult.Invalid("Contraseña incorrecta o archivo dañado.")
        } else {
            trimmed
        }

        val lines = plain.split('\n').map { it.trimEnd('\r') }.filter { it.isNotEmpty() }
        if (lines.size < 3 || lines.first() != MAGIC_HEADER) {
            return BackupDecodeResult.Invalid("Formato de copia no compatible.")
        }

        val lastLine = lines.last()
        if (!lastLine.startsWith("SHA256|")) {
            return BackupDecodeResult.Invalid("La copia no tiene firma de integridad.")
        }
        val expectedDigest = lastLine.removePrefix("SHA256|")
        val contentBeforeDigest = lines.dropLast(1).joinToString("\n") + "\n"
        val actualDigest = LanPairingCrypto.sha256Hex(contentBeforeDigest)
        if (!LanPairingCrypto.constantTimeEquals(expectedDigest, actualDigest)) {
            return BackupDecodeResult.Invalid("Archivo alterado o corrupto.")
        }

        var createdAtMs = 0L
        var settingsSnapshot: BackupSettingsSnapshot? = null
        val payments = mutableListOf<PaymentRecord>()

        for (line in lines.subList(1, lines.lastIndex)) {
            when {
                line.startsWith("H|") -> {
                    val map = WireCodec.decodeMap(line.removePrefix("H|"))
                    createdAtMs = map["createdAtMs"]?.toLongOrNull() ?: 0L
                    val days = map["scheduleDays"]
                        ?.split(',')
                        ?.mapNotNull { name -> DayOfWeek.entries.firstOrNull { it.name == name } }
                        ?.toSet()
                        ?.takeIf { it.isNotEmpty() }
                        ?: DayOfWeek.entries.toSet()
                    val wallets = map["enabledWallets"]
                        ?.split(',')
                        ?.filter { it.isNotBlank() }
                        ?.toSet()
                        ?.takeIf { it.isNotEmpty() }
                        ?: WalletProvider.defaultEnabledIds

                    settingsSnapshot = BackupSettingsSnapshot(
                        usageMode = UsageMode.fromId(map["usageMode"].orEmpty()),
                        businessName = map["businessName"]?.ifBlank { "Mi Negocio" } ?: "Mi Negocio",
                        deviceAlias = map["deviceAlias"]?.ifBlank { "Principal" } ?: "Principal",
                        themeMode = ThemeMode.fromId(map["themeMode"].orEmpty()),
                        voiceProfileMode = VoiceProfileMode.fromId(map["voiceProfileMode"].orEmpty()),
                        customTtsVoiceName = map["customTtsVoiceName"].orEmpty(),
                        voiceStyle = VoiceStyle.fromId(map["voiceStyle"].orEmpty()),
                        announceYapeSecurityCode = map["announceYapeSecurityCode"]?.toBooleanStrictOrNull() ?: true,
                        speechRate = (map["speechRate"]?.toFloatOrNull() ?: 1.0f).coerceIn(0.6f, 1.6f),
                        smartVolumeEnabled = map["smartVolumeEnabled"]?.toBooleanStrictOrNull() ?: true,
                        speakOnlyWithHeadphones = map["speakOnlyWithHeadphones"]?.toBooleanStrictOrNull() ?: false,
                        autoDismissWalletNotifications = map["autoDismiss"]?.toBooleanStrictOrNull() ?: false,
                        historyRetention = HistoryRetention.fromId(map["retention"].orEmpty()),
                        scheduleConfig = ScheduleConfig(
                            enabled = map["scheduleEnabled"]?.toBooleanStrictOrNull() ?: false,
                            startHour = (map["scheduleStartHour"]?.toIntOrNull() ?: 8).coerceIn(0, 23),
                            startMinute = (map["scheduleStartMin"]?.toIntOrNull() ?: 0).coerceIn(0, 59),
                            endHour = (map["scheduleEndHour"]?.toIntOrNull() ?: 22).coerceIn(0, 23),
                            endMinute = (map["scheduleEndMin"]?.toIntOrNull() ?: 0).coerceIn(0, 59),
                            activeDays = days
                        ),
                        enabledWalletIds = wallets
                    )
                }

                line.startsWith("P|") -> {
                    val map = WireCodec.decodeMap(line.removePrefix("P|"))
                    val wallet = WalletProvider.fromId(map["walletId"].orEmpty())
                    val amountCents = map["amountCents"]?.toLongOrNull() ?: 0L
                    val fingerprint = map["fingerprint"].orEmpty()
                    if (wallet != WalletProvider.TEST_SIMULATION && amountCents > 0L && fingerprint.isNotBlank()) {
                        payments += PaymentRecord(
                            wallet = wallet,
                            amountCents = amountCents,
                            senderName = map["senderName"].orEmpty().ifBlank { "Cliente" },
                            sourcePackage = map["sourcePackage"].orEmpty(),
                            deviceAlias = map["deviceAlias"].orEmpty().ifBlank { "Principal" },
                            receivedAtEpochMs = map["receivedAtEpochMs"]?.toLongOrNull() ?: createdAtMs,
                            verifiedFromSystem = map["verifiedFromSystem"]?.toBooleanStrictOrNull() ?: true,
                            isManualEntry = map["isManualEntry"]?.toBooleanStrictOrNull() ?: false,
                            note = map["note"].orEmpty(),
                            securityCode = map["securityCode"].orEmpty(),
                            fingerprint = fingerprint,
                            rawPreview = map["rawPreview"].orEmpty()
                        )
                    }
                }
            }
        }

        return BackupDecodeResult.Success(
            DecodedBackup(
                createdAtMs = createdAtMs,
                settings = settingsSnapshot,
                payments = payments
            )
        )
    }

    fun readSummaryMetadata(rawPlainOrEncrypted: String): Pair<Long, Int>? {
        val lines = rawPlainOrEncrypted.split('\n').take(3)
        val headerLine = lines.firstOrNull { it.startsWith("H|") } ?: return null
        val map = WireCodec.decodeMap(headerLine.removePrefix("H|"))
        val ts = map["createdAtMs"]?.toLongOrNull() ?: return null
        val count = map["paymentCount"]?.toIntOrNull() ?: 0
        return ts to count
    }
}
