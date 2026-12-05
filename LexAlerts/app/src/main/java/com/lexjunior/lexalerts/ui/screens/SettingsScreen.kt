package com.lexjunior.lexalerts.ui.screens

import android.content.Intent
import android.net.Uri
import android.os.Build
import android.speech.tts.TextToSpeech
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.automirrored.rounded.Chat
import androidx.compose.material.icons.rounded.AccountBalanceWallet
import androidx.compose.material.icons.rounded.Backup
import androidx.compose.material.icons.rounded.BatteryChargingFull
import androidx.compose.material.icons.rounded.BugReport
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.Favorite
import androidx.compose.material.icons.rounded.Headphones
import androidx.compose.material.icons.rounded.HealthAndSafety
import androidx.compose.material.icons.rounded.History
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Palette
import androidx.compose.material.icons.rounded.Person
import androidx.compose.material.icons.rounded.PictureAsPdf
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Policy
import androidx.compose.material.icons.rounded.RecordVoiceOver
import androidx.compose.material.icons.rounded.Replay
import androidx.compose.material.icons.rounded.Restore
import androidx.compose.material.icons.rounded.Share
import androidx.compose.material.icons.rounded.Storefront
import androidx.compose.material.icons.rounded.SystemUpdate
import androidx.compose.material.icons.rounded.TableChart
import androidx.compose.material.icons.rounded.VerifiedUser
import androidx.compose.material.icons.rounded.WarningAmber
import androidx.compose.material.icons.rounded.Widgets
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Slider
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.lexjunior.lexalerts.BuildConfig
import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.HistoryRetention
import com.lexjunior.lexalerts.domain.model.ScheduleConfig
import com.lexjunior.lexalerts.domain.model.ThemeMode
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.VoiceBoostLevel
import com.lexjunior.lexalerts.domain.model.VoiceProfileMode
import com.lexjunior.lexalerts.domain.model.VoiceStyle
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.schedule.ScheduleEvaluator
import com.lexjunior.lexalerts.domain.update.UpdateEvaluation
import com.lexjunior.lexalerts.service.DeviceAuthHelper
import com.lexjunior.lexalerts.service.OEMStabilityHelper
import com.lexjunior.lexalerts.ui.DashboardUiState
import com.lexjunior.lexalerts.ui.components.LexAlertsBrandLogo
import com.lexjunior.lexalerts.ui.components.LexCard
import com.lexjunior.lexalerts.ui.components.SetupPinDialog
import com.lexjunior.lexalerts.ui.components.ThemePreviewGrid
import com.lexjunior.lexalerts.ui.components.WalletAppIconBadge
import com.lexjunior.lexalerts.ui.theme.LocalLexColors
import com.lexjunior.lexalerts.update.UpdateInstallProgress
import java.time.DayOfWeek
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import kotlin.math.roundToInt

enum class SettingsSection(val title: String) {
    MENU("Ajustes"),
    PROFILE_MODE("Modo de Uso y Perfil"),
    WALLETS("Billeteras Monitoreadas"),
    VOICE("Voz, Audífonos y Timbre"),
    APPEARANCE("Apariencia Visual"),
    SECURITY_SCHEDULE("Privacidad, PIN y Horario"),
    HISTORY_EXPORTS("Historial y Reportes"),
    HEALTH_OEM("Estabilidad en Android")
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(
    state: DashboardUiState,
    initialSection: SettingsSection = SettingsSection.MENU,
    onConsumeInitialSection: () -> Unit,
    onSetUsageMode: (UsageMode) -> Unit,
    onSaveBusinessAndAlias: (String, String) -> Unit,
    onToggleWallet: (String, Boolean) -> Unit,
    onToggleVoice: (Boolean) -> Unit,
    onToggleChime: (Boolean) -> Unit,
    onSetVoiceProfile: (VoiceProfileMode, String?) -> Unit,
    onPreviewVoice: (VoiceProfileMode, String?) -> Unit,
    onSetVoiceStyle: (VoiceStyle) -> Unit,
    onToggleAnnounceYapeSecurityCode: (Boolean) -> Unit,
    onSetSpeechRate: (Float) -> Unit,
    onToggleSmartVolume: (Boolean) -> Unit,
    onSetVoiceBoostLevel: (VoiceBoostLevel) -> Unit,
    onToggleProtectHeadphonesFromBoost: (Boolean) -> Unit,
    onToggleClearMarketChime: (Boolean) -> Unit,
    onToggleHeadphonesOnly: (Boolean) -> Unit,
    onToggleEphemeralOnly: (Boolean) -> Unit,
    onTestVoice: () -> Unit,
    onToggleHideTotals: (Boolean) -> Unit,
    onSavePin: (String, String, String) -> Unit,
    onRemovePin: () -> Unit,
    onTogglePinForSettings: (Boolean) -> Unit,
    onTogglePinForExports: (Boolean) -> Unit,
    onToggleAutoDismiss: (Boolean) -> Unit,
    onUpdateSchedule: ((ScheduleConfig) -> ScheduleConfig) -> Unit,
    onToggleScheduleDay: (DayOfWeek) -> Unit,
    onSetRetention: (HistoryRetention) -> Unit,
    onSetTheme: (ThemeMode) -> Unit,
    onExportCsv: () -> Unit,
    onExportPdf: () -> Unit,
    onShareWhatsApp: () -> Unit,
    onCreateAutoBackupNow: () -> Unit,
    onRestoreAutoBackup: (String, Boolean) -> Unit,
    onExportBackupUri: (Uri, String?) -> Unit,
    onReadBackupUri: (Uri, (Result<String>) -> Unit) -> Unit,
    onRestoreRawBackup: (String, String?, Boolean, () -> Unit, (String) -> Unit, () -> Unit) -> Unit,
    onClearHistory: () -> Unit,
    onPinWidget: () -> Unit,
    onRepeatOnboarding: () -> Unit,
    onOpenDonations: () -> Unit,
    onOpenPrivacy: () -> Unit,
    onCheckForUpdates: () -> Unit,
    onDownloadAndInstallUpdate: () -> Unit,
    onInstallReadyApk: (String) -> Unit,
    onOpenUnknownSourcesSettings: () -> Unit
) {
    val context = LocalContext.current
    val lexColors = LocalLexColors.current
    val s = state.settings

    var section by remember(initialSection) { mutableStateOf(initialSection) }
    var showPinDialog by remember { mutableStateOf(false) }
    var showClearConfirm by remember { mutableStateOf(false) }
    var showExportBackupPwdDialog by remember { mutableStateOf(false) }
    var exportBackupPwd by remember { mutableStateOf("") }
    var pendingRestoreRaw by remember { mutableStateOf<String?>(null) }
    var restorePwdDialog by remember { mutableStateOf(false) }
    var restorePwd by remember { mutableStateOf("") }
    var restoreSettingsToo by remember { mutableStateOf(true) }
    var backupErrorMsg by remember { mutableStateOf<String?>(null) }
    var pendingAutoRestoreFile by remember { mutableStateOf<String?>(null) }
    var walletWarningTarget by remember { mutableStateOf<WalletProvider?>(null) }
    var walletConfirmEnable by remember { mutableStateOf(false) }

    val exportBackupLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.CreateDocument("application/octet-stream")
    ) { uri ->
        val pwd = exportBackupPwd.trim().ifBlank { null }
        exportBackupPwd = ""
        if (uri != null) {
            onExportBackupUri(uri, pwd)
        }
    }

    val importBackupLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.OpenDocument()
    ) { uri ->
        if (uri != null) {
            onReadBackupUri(uri) { result ->
                result.onSuccess { raw ->
                    onRestoreRawBackup(
                        raw,
                        null,
                        restoreSettingsToo,
                        {
                            pendingRestoreRaw = raw
                            restorePwd = ""
                            backupErrorMsg = null
                            restorePwdDialog = true
                        },
                        { err -> backupErrorMsg = err },
                        {}
                    )
                }.onFailure { err ->
                    backupErrorMsg = err.message ?: "No se pudo leer el archivo."
                }
            }
        }
    }

    if (initialSection != SettingsSection.MENU) {
        onConsumeInitialSection()
    }

    BackHandler(enabled = section != SettingsSection.MENU) {
        section = SettingsSection.MENU
    }

    Scaffold(
        topBar = {
            if (section != SettingsSection.MENU) {
                TopAppBar(
                    title = { Text(section.title) },
                    navigationIcon = {
                        IconButton(onClick = { section = SettingsSection.MENU }) {
                            Icon(Icons.AutoMirrored.Rounded.ArrowBack, contentDescription = "Volver")
                        }
                    },
                    colors = TopAppBarDefaults.topAppBarColors(
                        containerColor = MaterialTheme.colorScheme.background,
                        scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainerLow
                    )
                )
            }
        }
    ) { padding ->
        Box(
            modifier = Modifier
                .fillMaxSize()
                .imePadding()
        ) {
            when (section) {
            SettingsSection.MENU -> {
                LazyColumn(
                    modifier = Modifier
                        .fillMaxSize()
                        .padding(padding),
                    contentPadding = PaddingValues(16.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    item {
                        Text("Ajustes", style = MaterialTheme.typography.headlineMedium)
                    }

                    item {
                        LexCard {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                LexAlertsBrandLogo(size = 44.dp)
                                Spacer(Modifier.width(12.dp))
                                Column(Modifier.weight(1f)) {
                                    Text(
                                        text = if (s.usageMode == UsageMode.PERSONAL) "Uso Personal" else s.businessName,
                                        style = MaterialTheme.typography.titleMedium
                                    )
                                    Text(
                                        text = "${s.usageMode.label} • ${s.themeMode.label}",
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = lexColors.mutedText
                                    )
                                }
                            }
                        }
                    }

                    item {
                        LexCard {
                            SettingsMenuRow(
                                icon = if (s.usageMode == UsageMode.PERSONAL) Icons.Rounded.Person else Icons.Rounded.Storefront,
                                title = "Modo de Uso y Perfil",
                                summary = s.usageMode.label,
                                onClick = { section = SettingsSection.PROFILE_MODE }
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            SettingsMenuRow(
                                icon = Icons.Rounded.AccountBalanceWallet,
                                title = "Billeteras Monitoreadas",
                                summary = "${s.enabledWalletIds.size} de ${WalletProvider.monitorableWallets.size} activas",
                                onClick = { section = SettingsSection.WALLETS }
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            SettingsMenuRow(
                                icon = Icons.Rounded.RecordVoiceOver,
                                title = "Voz, Audífonos y Timbre",
                                summary = s.voiceProfileMode.label,
                                onClick = { section = SettingsSection.VOICE }
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            SettingsMenuRow(
                                icon = Icons.Rounded.Palette,
                                title = "Apariencia Visual",
                                summary = s.themeMode.label,
                                onClick = { section = SettingsSection.APPEARANCE }
                            )
                        }
                    }

                    item {
                        LexCard {
                            SettingsMenuRow(
                                icon = Icons.Rounded.Lock,
                                title = "Privacidad, PIN y Horario",
                                summary = if (s.hasOwnerPin) "Protegido con PIN" else "Sin PIN",
                                onClick = { section = SettingsSection.SECURITY_SCHEDULE }
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            SettingsMenuRow(
                                icon = Icons.Rounded.History,
                                title = "Historial y Reportes",
                                summary = s.historyRetention.label,
                                onClick = { section = SettingsSection.HISTORY_EXPORTS }
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            val healthOk = state.health?.notificationListenerGranted == true &&
                                state.health.ignoringBatteryOptimizations
                            SettingsMenuRow(
                                icon = Icons.Rounded.HealthAndSafety,
                                title = "Estabilidad en Android",
                                summary = if (healthOk) "Todo optimizado" else "Revisar permisos",
                                onClick = { section = SettingsSection.HEALTH_OEM }
                            )
                            if (state.canPinWidget) {
                                HorizontalDivider(color = lexColors.cardBorder)
                                SettingsMenuRow(
                                    icon = Icons.Rounded.Widgets,
                                    title = "Widget en Pantalla de Inicio",
                                    summary = if (state.hasPinnedWidget) "Activo en tu inicio (añadir otro)" else "Mira cobros al instante",
                                    onClick = onPinWidget
                                )
                            }
                        }
                    }

                    item {
                        LexCard {
                            Text("Ayuda y Soporte", style = MaterialTheme.typography.titleMedium)
                            SettingsMenuRow(
                                icon = Icons.AutoMirrored.Rounded.Chat,
                                title = "Soporte WhatsApp",
                                summary = AppSettings.DEFAULT_DONATION_PHONE,
                                onClick = {
                                    val msg = Uri.encode(
                                        "Hola soporte Lex Alerts (v${BuildConfig.VERSION_NAME}, ${BuildConfig.DISTRIBUTION_LABEL}, ${Build.MANUFACTURER} ${Build.MODEL}): "
                                    )
                                    val waIntent = Intent(
                                        Intent.ACTION_VIEW,
                                        Uri.parse("https://wa.me/${AppSettings.SUPPORT_WHATSAPP_DIGITS}?text=$msg")
                                    ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                    runCatching { context.startActivity(waIntent) }
                                }
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            SettingsMenuRow(
                                icon = Icons.Rounded.Replay,
                                title = "Repetir Configuración Inicial",
                                summary = "Asistente paso a paso (permisos, batería y voz)",
                                onClick = onRepeatOnboarding
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            SettingsMenuRow(
                                icon = Icons.Rounded.BugReport,
                                title = "Reportar un Problema",
                                summary = AppSettings.SUPPORT_EMAIL,
                                onClick = {
                                    val subject = "Reporte Lex Alerts v${BuildConfig.VERSION_NAME} (${BuildConfig.VERSION_CODE})"
                                    val body = buildString {
                                        appendLine("Describe tu problema aquí:")
                                        appendLine()
                                        appendLine("---")
                                        appendLine("Versión: ${BuildConfig.VERSION_NAME} (${BuildConfig.VERSION_CODE})")
                                        appendLine("Edición: ${BuildConfig.DISTRIBUTION_LABEL}")
                                        appendLine("Android: ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})")
                                        appendLine("Dispositivo: ${Build.MANUFACTURER} ${Build.MODEL}")
                                    }
                                    val mailIntent = Intent(Intent.ACTION_SENDTO).apply {
                                        data = Uri.parse("mailto:")
                                        putExtra(Intent.EXTRA_EMAIL, arrayOf(AppSettings.SUPPORT_EMAIL))
                                        putExtra(Intent.EXTRA_SUBJECT, subject)
                                        putExtra(Intent.EXTRA_TEXT, body)
                                        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                    }
                                    runCatching { context.startActivity(mailIntent) }.onFailure {
                                        val fallbackUri = Uri.parse(
                                            "mailto:${AppSettings.SUPPORT_EMAIL}?subject=${Uri.encode(subject)}&body=${Uri.encode(body)}"
                                        )
                                        runCatching {
                                            context.startActivity(
                                                Intent(Intent.ACTION_SENDTO, fallbackUri).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                            )
                                        }
                                    }
                                }
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            SettingsMenuRow(
                                icon = Icons.Rounded.Policy,
                                title = "Política de Privacidad y Uso Local",
                                summary = "100% local, sin nube ni Firebase",
                                onClick = onOpenPrivacy
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            SettingsMenuRow(
                                icon = Icons.Rounded.Favorite,
                                title = "Apoyar a Lex Alerts",
                                summary = "100% gratis sin bloqueos",
                                onClick = onOpenDonations
                            )
                            Spacer(Modifier.height(2.dp))
                            Text(
                                text = "Versión ${BuildConfig.VERSION_NAME} (${BuildConfig.VERSION_CODE}) • ${BuildConfig.DISTRIBUTION_LABEL} • LexJunior",
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText
                            )
                        }
                    }

                    if (state.updateState.supportsInAppUpdate) {
                        item {
                            val u = state.updateState
                            val eval = u.evaluation
                            val progress = u.installProgress
                            LexCard {
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(10.dp)
                                ) {
                                    Icon(
                                        imageVector = Icons.Rounded.SystemUpdate,
                                        contentDescription = null,
                                        tint = MaterialTheme.colorScheme.primary
                                    )
                                    Column(Modifier.weight(1f)) {
                                        Text(
                                            text = "Actualizaciones de la App",
                                            style = MaterialTheme.typography.titleMedium
                                        )
                                        Text(
                                            text = when (eval) {
                                                is UpdateEvaluation.OptionalUpdate ->
                                                    "Disponible: v${eval.latestVersionName}"
                                                is UpdateEvaluation.ForcedUpdateRequired ->
                                                    "Recomendada / urgente: v${eval.latestVersionName}"
                                                UpdateEvaluation.UpToDate ->
                                                    "Instalada: v${BuildConfig.VERSION_NAME} (Al día)"
                                            },
                                            style = MaterialTheme.typography.bodyMedium,
                                            color = lexColors.mutedText
                                        )
                                    }
                                    if (u.isChecking) {
                                        CircularProgressIndicator(
                                            modifier = Modifier.size(20.dp),
                                            strokeWidth = 2.dp
                                        )
                                    }
                                }

                                val releaseNotes = when (eval) {
                                    is UpdateEvaluation.OptionalUpdate -> eval.releaseNotes
                                    is UpdateEvaluation.ForcedUpdateRequired -> eval.releaseNotes
                                    UpdateEvaluation.UpToDate -> ""
                                }
                                if (releaseNotes.isNotBlank()) {
                                    Text(
                                        text = releaseNotes,
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = lexColors.mutedText
                                    )
                                }

                                when (progress) {
                                    is UpdateInstallProgress.Downloading -> {
                                        LinearProgressIndicator(
                                            progress = { (progress.percent / 100f).coerceIn(0f, 1f) },
                                            modifier = Modifier.fillMaxWidth()
                                        )
                                        val downloadedMb = String.format("%.2f", progress.downloadedBytes / (1024f * 1024f))
                                        val totalMb = if (progress.totalBytes > 0L) {
                                            " / ${String.format("%.2f", progress.totalBytes / (1024f * 1024f))} MB"
                                        } else {
                                            ""
                                        }
                                        Text(
                                            text = "Descargando ${progress.percent}% ($downloadedMb$totalMb)",
                                            style = MaterialTheme.typography.bodyMedium,
                                            color = lexColors.mutedText
                                        )
                                    }
                                    UpdateInstallProgress.VerifyingIntegrity -> {
                                        LinearProgressIndicator(modifier = Modifier.fillMaxWidth())
                                        Text(
                                            text = "Verificando integridad SHA-256...",
                                            style = MaterialTheme.typography.bodyMedium,
                                            color = lexColors.mutedText
                                        )
                                    }
                                    is UpdateInstallProgress.ReadyToInstall -> {
                                        Surface(
                                            color = lexColors.emeraldSoft,
                                            shape = RoundedCornerShape(10.dp),
                                            modifier = Modifier.fillMaxWidth()
                                        ) {
                                            Row(
                                                modifier = Modifier.padding(10.dp),
                                                verticalAlignment = Alignment.CenterVertically,
                                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                                            ) {
                                                Icon(
                                                    imageVector = Icons.Rounded.VerifiedUser,
                                                    contentDescription = null,
                                                    tint = lexColors.emerald
                                                )
                                                Text(
                                                    text = "Firma SHA-256 verificada. Lista para instalar (se guardó respaldo previo).",
                                                    style = MaterialTheme.typography.bodyMedium,
                                                    color = lexColors.emerald
                                                )
                                            }
                                        }
                                        Button(
                                            onClick = { onInstallReadyApk(progress.filePath) },
                                            shape = RoundedCornerShape(12.dp),
                                            modifier = Modifier.fillMaxWidth()
                                        ) {
                                            Text("Instalar ahora")
                                        }
                                    }
                                    is UpdateInstallProgress.PermissionRequired -> {
                                        Text(
                                            text = "Activa 'Permitir instalar aplicaciones de esta fuente' para continuar.",
                                            style = MaterialTheme.typography.bodyMedium,
                                            color = lexColors.warning
                                        )
                                        Button(
                                            onClick = onOpenUnknownSourcesSettings,
                                            shape = RoundedCornerShape(12.dp),
                                            modifier = Modifier.fillMaxWidth()
                                        ) {
                                            Text("Activar permiso de instalación")
                                        }
                                    }
                                    is UpdateInstallProgress.Error -> {
                                        Text(
                                            text = progress.message,
                                            style = MaterialTheme.typography.bodyMedium,
                                            color = MaterialTheme.colorScheme.error
                                        )
                                    }
                                    UpdateInstallProgress.Idle,
                                    UpdateInstallProgress.Checking -> Unit
                                }

                                if (u.lastCheckFailedMessage != null && progress !is UpdateInstallProgress.Error) {
                                    Text(
                                        text = u.lastCheckFailedMessage,
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = MaterialTheme.colorScheme.error
                                    )
                                }

                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                                ) {
                                    OutlinedButton(
                                        onClick = onCheckForUpdates,
                                        enabled = !u.isChecking &&
                                            progress !is UpdateInstallProgress.Downloading &&
                                            progress !is UpdateInstallProgress.VerifyingIntegrity,
                                        shape = RoundedCornerShape(12.dp),
                                        modifier = Modifier.weight(1f)
                                    ) {
                                        Text("Buscar")
                                    }
                                    if (eval is UpdateEvaluation.OptionalUpdate ||
                                        eval is UpdateEvaluation.ForcedUpdateRequired
                                    ) {
                                        Button(
                                            onClick = onDownloadAndInstallUpdate,
                                            enabled = progress !is UpdateInstallProgress.Downloading &&
                                                progress !is UpdateInstallProgress.VerifyingIntegrity,
                                            shape = RoundedCornerShape(12.dp),
                                            modifier = Modifier.weight(1.4f)
                                        ) {
                                            Text("Actualizar ahora")
                                        }
                                    }
                                }
                            }
                        }
                    }

                    item { Spacer(Modifier.height(16.dp)) }
                }
            }

            SettingsSection.PROFILE_MODE -> {
                var businessInput by remember(s.businessName) { mutableStateOf(s.businessName) }
                var aliasInput by remember(s.deviceAlias) { mutableStateOf(s.deviceAlias) }
                LazyColumn(
                    modifier = Modifier.fillMaxSize().padding(padding),
                    contentPadding = PaddingValues(16.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    item {
                        LexCard {
                            Text("Tipo de Uso", style = MaterialTheme.typography.titleMedium)
                            UsageMode.entries.forEach { mode ->
                                val selected = s.usageMode == mode
                                Surface(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .clickable { onSetUsageMode(mode) },
                                    shape = RoundedCornerShape(14.dp),
                                    color = if (selected) lexColors.chipSelectedBg.copy(alpha = 0.55f) else MaterialTheme.colorScheme.surfaceVariant,
                                    border = BorderStroke(
                                        1.dp,
                                        if (selected) MaterialTheme.colorScheme.primary else lexColors.cardBorder
                                    )
                                ) {
                                    Row(
                                        modifier = Modifier.padding(12.dp),
                                        verticalAlignment = Alignment.CenterVertically
                                    ) {
                                        RadioButton(selected = selected, onClick = { onSetUsageMode(mode) })
                                        Spacer(Modifier.width(6.dp))
                                        Column(Modifier.weight(1f)) {
                                            Text(mode.label, fontWeight = FontWeight.SemiBold)
                                            Text(mode.subtitle, style = MaterialTheme.typography.bodyMedium, color = lexColors.mutedText)
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (s.usageMode == UsageMode.PERSONAL) {
                        item {
                            LexCard {
                                Text("Opciones de Modo Personal", style = MaterialTheme.typography.titleMedium)
                                SwitchRow(
                                    title = "Hablar solo con audífonos o Bluetooth",
                                    subtitle = "No suena por altavoz en espacios públicos si no llevas auriculares",
                                    checked = s.speakOnlyWithHeadphones,
                                    onCheckedChange = onToggleHeadphonesOnly
                                )
                                SwitchRow(
                                    title = "Solo Alerta (sin guardar historial)",
                                    subtitle = "Solo anuncia cada cobro por voz sin almacenarlo localmente",
                                    checked = s.ephemeralAlertOnly,
                                    onCheckedChange = onToggleEphemeralOnly
                                )
                            }
                        }
                    } else {
                        item {
                            LexCard {
                                Text("Datos del Negocio", style = MaterialTheme.typography.titleMedium)
                                OutlinedTextField(
                                    value = businessInput,
                                    onValueChange = { businessInput = it },
                                    label = { Text("Nombre del negocio") },
                                    singleLine = true,
                                    shape = RoundedCornerShape(12.dp),
                                    modifier = Modifier.fillMaxWidth()
                                )
                                OutlinedTextField(
                                    value = aliasInput,
                                    onValueChange = { aliasInput = it },
                                    label = { Text("Alias de este dispositivo (ej. Caja 1)") },
                                    singleLine = true,
                                    shape = RoundedCornerShape(12.dp),
                                    modifier = Modifier.fillMaxWidth()
                                )
                                Button(
                                    onClick = { onSaveBusinessAndAlias(businessInput, aliasInput) },
                                    shape = RoundedCornerShape(12.dp),
                                    modifier = Modifier.fillMaxWidth()
                                ) {
                                    Text("Guardar Nombres")
                                }
                            }
                        }
                    }
                }
            }

            SettingsSection.WALLETS -> {
                LazyColumn(
                    modifier = Modifier.fillMaxSize().padding(padding),
                    contentPadding = PaddingValues(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    item {
                        LexCard {
                            Text(
                                "Elige las billeteras que Lex Alerts escuchará. Todas están incluidas gratis.",
                                color = lexColors.mutedText
                            )
                            WalletProvider.monitorableWallets.forEachIndexed { idx, wallet ->
                                if (idx > 0) HorizontalDivider(color = lexColors.cardBorder)
                                val isChecked = wallet.id in s.enabledWalletIds
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .padding(vertical = 8.dp),
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    WalletAppIconBadge(wallet = wallet, size = 38.dp)
                                    Spacer(Modifier.width(12.dp))
                                    Column(
                                        modifier = Modifier.weight(1f),
                                        verticalArrangement = Arrangement.spacedBy(4.dp)
                                    ) {
                                        Text(
                                            text = wallet.displayName,
                                            fontWeight = FontWeight.Medium,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis
                                        )
                                        val badgeShape = RoundedCornerShape(6.dp)
                                        Surface(
                                            color = if (wallet.isRecommended) lexColors.emeraldSoft else lexColors.warningSoft,
                                            shape = badgeShape,
                                            modifier = if (!wallet.isRecommended) {
                                                Modifier
                                                    .clip(badgeShape)
                                                    .clickable {
                                                        walletConfirmEnable = false
                                                        walletWarningTarget = wallet
                                                    }
                                            } else {
                                                Modifier
                                            }
                                        ) {
                                            Row(
                                                modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp),
                                                verticalAlignment = Alignment.CenterVertically,
                                                horizontalArrangement = Arrangement.spacedBy(4.dp)
                                            ) {
                                                Text(
                                                    text = if (wallet.isRecommended) "Recomendado" else "No recomendado",
                                                    color = if (wallet.isRecommended) lexColors.emerald else lexColors.warning,
                                                    style = MaterialTheme.typography.labelSmall,
                                                    fontWeight = FontWeight.SemiBold,
                                                    maxLines = 1,
                                                    softWrap = false
                                                )
                                                if (!wallet.isRecommended) {
                                                    Icon(
                                                        imageVector = Icons.Rounded.Info,
                                                        contentDescription = "Ver motivo",
                                                        tint = lexColors.warning,
                                                        modifier = Modifier.size(13.dp)
                                                    )
                                                }
                                            }
                                        }
                                    }
                                    Spacer(Modifier.width(8.dp))
                                    Switch(
                                        checked = isChecked,
                                        onCheckedChange = { wantEnable ->
                                            if (wantEnable && !wallet.isRecommended) {
                                                walletConfirmEnable = true
                                                walletWarningTarget = wallet
                                            } else {
                                                onToggleWallet(wallet.id, wantEnable)
                                            }
                                        }
                                    )
                                }
                            }
                        }
                    }
                }
            }

            SettingsSection.VOICE -> {
                LazyColumn(
                    modifier = Modifier.fillMaxSize().padding(padding),
                    contentPadding = PaddingValues(16.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    item {
                        LexCard {
                            SwitchRow(
                                title = "Anunciar cobros en voz alta",
                                subtitle = "Lectura instantánea por Text-to-Speech",
                                checked = s.voiceEnabled,
                                onCheckedChange = onToggleVoice
                            )
                            SwitchRow(
                                title = "Timbre previo de alerta",
                                subtitle = "Sonido breve antes del anuncio",
                                checked = s.chimeEnabled,
                                onCheckedChange = onToggleChime
                            )
                            SwitchRow(
                                title = "Volumen Inteligente",
                                subtitle = "Sube temporalmente en altavoz o Bluetooth y restaura al finalizar",
                                checked = s.smartVolumeEnabled,
                                onCheckedChange = onToggleSmartVolume
                            )
                            HorizontalDivider(color = lexColors.cardBorder)
                            Text(
                                text = "Potencia de Sonido y Voz (Turbo)",
                                style = MaterialTheme.typography.titleSmall,
                                fontWeight = FontWeight.SemiBold
                            )
                            Text(
                                text = s.voiceBoostLevel.subtitle,
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText
                            )
                            val boostRows = VoiceBoostLevel.entries.chunked(2)
                            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                val boostChipColors = FilterChipDefaults.filterChipColors(
                                    selectedContainerColor = lexColors.chipSelectedBg,
                                    selectedLabelColor = lexColors.chipSelectedText
                                )
                                boostRows.forEach { rowItems ->
                                    Row(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                                    ) {
                                        rowItems.forEach { level ->
                                            FilterChip(
                                                selected = s.voiceBoostLevel == level,
                                                onClick = { onSetVoiceBoostLevel(level) },
                                                label = {
                                                    Text(
                                                        text = level.label,
                                                        maxLines = 1,
                                                        overflow = TextOverflow.Ellipsis
                                                    )
                                                },
                                                colors = boostChipColors,
                                                modifier = Modifier.weight(1f)
                                            )
                                        }
                                    }
                                }
                            }
                            SwitchRow(
                                title = "Timbre nítido de bodega",
                                subtitle = "Refuerza armónicos de campana para destacar entre ruido callejero",
                                checked = s.clearMarketChime,
                                onCheckedChange = onToggleClearMarketChime
                            )
                            SwitchRow(
                                title = "Proteger oídos en audífonos / BT",
                                subtitle = "Desactiva la amplificación Turbo automáticamente al conectar auriculares",
                                checked = s.protectHeadphonesFromBoost,
                                onCheckedChange = onToggleProtectHeadphonesFromBoost
                            )
                            if (state.headphonesConnected && s.protectHeadphonesFromBoost) {
                                Text(
                                    text = "Audífonos/BT detectados: el refuerzo Turbo queda limitado para cuidar tus oídos.",
                                    style = MaterialTheme.typography.bodyMedium,
                                    color = lexColors.emerald
                                )
                            }
                            if (s.usageMode == UsageMode.PERSONAL) {
                                SwitchRow(
                                    title = "Hablar solo con audífonos",
                                    subtitle = "Silencia el altavoz si no hay auriculares/BT conectados",
                                    checked = s.speakOnlyWithHeadphones,
                                    onCheckedChange = onToggleHeadphonesOnly
                                )
                            }
                        }
                    }

                    item {
                        LexCard {
                            Text("Selector de Voz", style = MaterialTheme.typography.titleMedium)
                            Text(
                                "Puedes usar la voz femenina original, voz masculina o probar las voces reales instaladas en tu teléfono:",
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText
                            )

                            VoiceProfileMode.entries.forEach { profile ->
                                val selected = s.voiceProfileMode == profile
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .clickable { onSetVoiceProfile(profile, null) }
                                        .padding(vertical = 4.dp),
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    RadioButton(
                                        selected = selected,
                                        onClick = { onSetVoiceProfile(profile, null) }
                                    )
                                    Column(Modifier.weight(1f)) {
                                        Text(profile.label, fontWeight = FontWeight.SemiBold)
                                        Text(profile.subtitle, style = MaterialTheme.typography.bodyMedium, color = lexColors.mutedText)
                                    }
                                    IconButton(onClick = { onPreviewVoice(profile, null) }) {
                                        Icon(Icons.Rounded.PlayArrow, contentDescription = "Probar ${profile.label}")
                                    }
                                }
                            }

                            if (state.installedVoices.isNotEmpty()) {
                                HorizontalDivider(color = lexColors.cardBorder)
                                Text(
                                    "Voces en español instaladas en tu dispositivo",
                                    fontWeight = FontWeight.SemiBold
                                )
                                state.installedVoices.take(8).forEach { voiceOpt ->
                                    val chosen = s.voiceProfileMode == VoiceProfileMode.CUSTOM_SYSTEM &&
                                        s.customTtsVoiceName == voiceOpt.voiceName
                                    Surface(
                                        shape = RoundedCornerShape(12.dp),
                                        color = if (chosen) lexColors.chipSelectedBg else MaterialTheme.colorScheme.surfaceVariant,
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .clickable {
                                                onSetVoiceProfile(VoiceProfileMode.CUSTOM_SYSTEM, voiceOpt.voiceName)
                                            }
                                    ) {
                                        Row(
                                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                                            verticalAlignment = Alignment.CenterVertically
                                        ) {
                                            RadioButton(
                                                selected = chosen,
                                                onClick = {
                                                    onSetVoiceProfile(VoiceProfileMode.CUSTOM_SYSTEM, voiceOpt.voiceName)
                                                }
                                            )
                                            Column(Modifier.weight(1f)) {
                                                Text(voiceOpt.displayLabel, fontWeight = FontWeight.Medium)
                                                Text(
                                                    text = "${voiceOpt.localeTag}${if (voiceOpt.isOffline) " • Offline" else " • Red"}",
                                                    style = MaterialTheme.typography.bodyMedium,
                                                    color = lexColors.mutedText
                                                )
                                            }
                                            IconButton(
                                                onClick = {
                                                    onPreviewVoice(VoiceProfileMode.CUSTOM_SYSTEM, voiceOpt.voiceName)
                                                }
                                            ) {
                                                Icon(Icons.Rounded.PlayArrow, contentDescription = "Escuchar")
                                            }
                                        }
                                    }
                                }
                            }

                            HorizontalDivider(color = lexColors.cardBorder)
                            Text("Estilo de frase", fontWeight = FontWeight.SemiBold)
                            val chipColors = FilterChipDefaults.filterChipColors(
                                selectedContainerColor = lexColors.chipSelectedBg,
                                selectedLabelColor = lexColors.chipSelectedText
                            )
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                VoiceStyle.entries.forEach { style ->
                                    FilterChip(
                                        selected = s.voiceStyle == style,
                                        onClick = { onSetVoiceStyle(style) },
                                        label = { Text(if (style == VoiceStyle.SHORT) "Corto" else "Detallado") },
                                        colors = chipColors
                                    )
                                }
                            }

                            SwitchRow(
                                title = "Decir código de seguridad de Yape",
                                subtitle = "En modo Detallado: lee los 3 dígitos cuando Yape los envía",
                                checked = s.announceYapeSecurityCode,
                                onCheckedChange = onToggleAnnounceYapeSecurityCode
                            )

                            Text("Velocidad (${(s.speechRate * 100).roundToInt()}%)")
                            Slider(
                                value = s.speechRate,
                                onValueChange = onSetSpeechRate,
                                valueRange = 0.7f..1.4f
                            )

                            Button(
                                onClick = onTestVoice,
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Icon(Icons.Rounded.RecordVoiceOver, contentDescription = null)
                                Spacer(Modifier.width(8.dp))
                                Text("Probar Anuncio Seleccionado")
                            }

                            TextButton(
                                onClick = {
                                    runCatching {
                                        context.startActivity(
                                            Intent(TextToSpeech.Engine.ACTION_INSTALL_TTS_DATA)
                                                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                        )
                                    }
                                },
                                modifier = Modifier.align(Alignment.End)
                            ) {
                                Text("Descargar más voces en Android")
                            }
                        }
                    }
                }
            }

            SettingsSection.APPEARANCE -> {
                LazyColumn(
                    modifier = Modifier.fillMaxSize().padding(padding),
                    contentPadding = PaddingValues(16.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    item {
                        LexCard {
                            Text("Elige el estilo visual", style = MaterialTheme.typography.titleMedium)
                            Text(
                                "Toca una vista previa para cambiar el tema de Lex Alerts al instante.",
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText
                            )
                            ThemePreviewGrid(
                                selected = s.themeMode,
                                onSelect = onSetTheme
                            )
                        }
                    }
                }
            }

            SettingsSection.SECURITY_SCHEDULE -> {
                val chipColors = FilterChipDefaults.filterChipColors(
                    selectedContainerColor = lexColors.chipSelectedBg,
                    selectedLabelColor = lexColors.chipSelectedText
                )
                LazyColumn(
                    modifier = Modifier.fillMaxSize().padding(padding),
                    contentPadding = PaddingValues(16.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    item {
                        LexCard {
                            Text("Privacidad y PIN", style = MaterialTheme.typography.titleMedium)
                            SwitchRow(
                                title = "Ocultar monto total (S/ ****)",
                                subtitle = "Evita que terceros vean cuánto llevas acumulado",
                                checked = s.hideTotals,
                                onCheckedChange = onToggleHideTotals
                            )
                            SwitchRow(
                                title = "Auto-limpiar notificaciones",
                                subtitle = "Descarta la alerta original en la barra tras leerla",
                                checked = s.autoDismissWalletNotifications,
                                onCheckedChange = onToggleAutoDismiss
                            )
                            if (s.hasOwnerPin) {
                                SwitchRow(
                                    title = "Pedir PIN para abrir Ajustes",
                                    subtitle = "Protege cambios de configuración",
                                    checked = s.requirePinForSettings,
                                    onCheckedChange = onTogglePinForSettings
                                )
                                SwitchRow(
                                    title = "Pedir PIN para exportar reportes",
                                    subtitle = "Protege PDF, Excel/CSV, resumen y copias de seguridad",
                                    checked = s.requirePinForExports,
                                    onCheckedChange = onTogglePinForExports
                                )
                                val recoveryParts = buildList {
                                    if (DeviceAuthHelper.isDeviceSecure(context)) add("Huella/PIN del teléfono")
                                    if (s.hasSecurityQuestion) add("Pregunta secreta")
                                }
                                if (recoveryParts.isNotEmpty()) {
                                    Text(
                                        text = "Recuperación activa: ${recoveryParts.joinToString(" + ")}",
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = lexColors.emerald
                                    )
                                }
                            }
                            OutlinedButton(
                                onClick = { showPinDialog = true },
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Icon(Icons.Rounded.Lock, contentDescription = null)
                                Spacer(Modifier.width(8.dp))
                                Text(if (s.hasOwnerPin) "Cambiar / Quitar PIN" else "Configurar PIN de Privacidad")
                            }
                        }
                    }

                    item {
                        LexCard {
                            Text("Horario Automático", style = MaterialTheme.typography.titleMedium)
                            SwitchRow(
                                title = "Activar horario programado",
                                subtitle = ScheduleEvaluator.formatWindowLabel(s.scheduleConfig),
                                checked = s.scheduleConfig.enabled,
                                onCheckedChange = { enabled -> onUpdateSchedule { it.copy(enabled = enabled) } }
                            )
                            if (s.scheduleConfig.enabled) {
                                Row(horizontalArrangement = Arrangement.spacedBy(12.dp), modifier = Modifier.fillMaxWidth()) {
                                    HourAdjustBox(
                                        label = "Inicio",
                                        hour = s.scheduleConfig.startHour,
                                        minute = s.scheduleConfig.startMinute,
                                        onMinus = { onUpdateSchedule { cfg -> cfg.copy(startHour = (cfg.startHour + 23) % 24) } },
                                        onPlus = { onUpdateSchedule { cfg -> cfg.copy(startHour = (cfg.startHour + 1) % 24) } },
                                        modifier = Modifier.weight(1f)
                                    )
                                    HourAdjustBox(
                                        label = "Cierre",
                                        hour = s.scheduleConfig.endHour,
                                        minute = s.scheduleConfig.endMinute,
                                        onMinus = { onUpdateSchedule { cfg -> cfg.copy(endHour = (cfg.endHour + 23) % 24) } },
                                        onPlus = { onUpdateSchedule { cfg -> cfg.copy(endHour = (cfg.endHour + 1) % 24) } },
                                        modifier = Modifier.weight(1f)
                                    )
                                }
                                val dayShorts = listOf(
                                    DayOfWeek.MONDAY to "L",
                                    DayOfWeek.TUESDAY to "M",
                                    DayOfWeek.WEDNESDAY to "X",
                                    DayOfWeek.THURSDAY to "J",
                                    DayOfWeek.FRIDAY to "V",
                                    DayOfWeek.SATURDAY to "S",
                                    DayOfWeek.SUNDAY to "D"
                                )
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.SpaceBetween
                                ) {
                                    dayShorts.forEach { (day, label) ->
                                        FilterChip(
                                            selected = day in s.scheduleConfig.activeDays,
                                            onClick = { onToggleScheduleDay(day) },
                                            label = { Text(label) },
                                            colors = chipColors
                                        )
                                    }
                                }
                            }
                        }
                    }
                }
            }

            SettingsSection.HISTORY_EXPORTS -> {
                LazyColumn(
                    modifier = Modifier.fillMaxSize().padding(padding),
                    contentPadding = PaddingValues(16.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp)
                ) {
                    item {
                        LexCard {
                            Text("Exportar Reporte de Hoy", style = MaterialTheme.typography.titleMedium)
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                                OutlinedButton(onClick = onExportPdf, shape = RoundedCornerShape(12.dp), modifier = Modifier.weight(1f)) {
                                    Icon(Icons.Rounded.PictureAsPdf, contentDescription = null)
                                    Spacer(Modifier.width(4.dp))
                                    Text("PDF")
                                }
                                OutlinedButton(onClick = onExportCsv, shape = RoundedCornerShape(12.dp), modifier = Modifier.weight(1f)) {
                                    Icon(Icons.Rounded.TableChart, contentDescription = null)
                                    Spacer(Modifier.width(4.dp))
                                    Text("Excel/CSV")
                                }
                            }
                            OutlinedButton(
                                onClick = onShareWhatsApp,
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Icon(Icons.Rounded.Share, contentDescription = null)
                                Spacer(Modifier.width(8.dp))
                                Text("Compartir Resumen por Texto")
                            }
                        }
                    }

                    item {
                        LexCard {
                            Text("Copias de Seguridad Locales (Sin Nube)", style = MaterialTheme.typography.titleMedium)
                            Text(
                                "Guarda o restaura tu historial y preferencias en un archivo .lexbackup (cifrable con contraseña) o recupera una copia automática temporal.",
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText
                            )
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                                OutlinedButton(
                                    onClick = {
                                        exportBackupPwd = ""
                                        showExportBackupPwdDialog = true
                                    },
                                    shape = RoundedCornerShape(12.dp),
                                    modifier = Modifier.weight(1f)
                                ) {
                                    Icon(Icons.Rounded.Backup, contentDescription = null)
                                    Spacer(Modifier.width(4.dp))
                                    Text("Guardar Copia")
                                }
                                OutlinedButton(
                                    onClick = {
                                        backupErrorMsg = null
                                        importBackupLauncher.launch(arrayOf("*/*"))
                                    },
                                    shape = RoundedCornerShape(12.dp),
                                    modifier = Modifier.weight(1f)
                                ) {
                                    Icon(Icons.Rounded.Restore, contentDescription = null)
                                    Spacer(Modifier.width(4.dp))
                                    Text("Restaurar")
                                }
                            }
                            if (backupErrorMsg != null) {
                                Text(
                                    text = backupErrorMsg!!,
                                    color = MaterialTheme.colorScheme.error,
                                    style = MaterialTheme.typography.bodyMedium
                                )
                            }
                            HorizontalDivider(color = lexColors.cardBorder)
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Column(Modifier.weight(1f)) {
                                    Text("Copias automáticas temporales (7 días)", fontWeight = FontWeight.SemiBold)
                                    Text(
                                        "Se rotan localmente cada día sin ocupar espacio ni subir a la nube.",
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = lexColors.mutedText
                                    )
                                }
                                TextButton(onClick = onCreateAutoBackupNow) {
                                    Text("Crear ahora")
                                }
                            }
                            if (state.autoBackups.isEmpty()) {
                                Text(
                                    "Aún no hay copias temporales guardadas.",
                                    style = MaterialTheme.typography.bodyMedium,
                                    color = lexColors.mutedText
                                )
                            } else {
                                state.autoBackups.forEach { entry ->
                                    Row(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.SpaceBetween,
                                        verticalAlignment = Alignment.CenterVertically
                                    ) {
                                        Column(Modifier.weight(1f)) {
                                            Text(entry.label, fontWeight = FontWeight.Medium)
                                            Text(
                                                "${entry.paymentCount} cobros • ${(entry.sizeBytes / 1024).coerceAtLeast(1)} KB",
                                                style = MaterialTheme.typography.bodyMedium,
                                                color = lexColors.mutedText
                                            )
                                        }
                                        TextButton(onClick = { pendingAutoRestoreFile = entry.fileName }) {
                                            Text("Restaurar")
                                        }
                                    }
                                }
                            }
                        }
                    }

                    item {
                        LexCard {
                            Text("Retención Automática", style = MaterialTheme.typography.titleMedium)
                            HistoryRetention.entries.forEach { option ->
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .clickable { onSetRetention(option) }
                                        .padding(vertical = 4.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.SpaceBetween
                                ) {
                                    Text(option.label)
                                    RadioButton(
                                        selected = s.historyRetention == option,
                                        onClick = { onSetRetention(option) }
                                    )
                                }
                            }
                            TextButton(
                                onClick = { showClearConfirm = true },
                                modifier = Modifier.align(Alignment.End)
                            ) {
                                Text("Borrar historial local", color = MaterialTheme.colorScheme.error)
                            }
                        }
                    }
                }
            }

            SettingsSection.HEALTH_OEM -> {
                val h = state.health
                LazyColumn(
                    modifier = Modifier.fillMaxSize().padding(padding),
                    contentPadding = PaddingValues(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    item {
                        HealthActionCard(
                            title = "Lector de Notificaciones",
                            description = "Necesario para detectar pagos reales al instante.",
                            ok = h?.notificationListenerGranted == true,
                            actionLabel = "Abrir Permisos",
                            onAction = { OEMStabilityHelper.openNotificationListenerSettings(context) }
                        )
                    }
                    item {
                        HealthActionCard(
                            title = "Batería Sin Restricciones",
                            description = "Abre directo la configuración de batería de Lex Alerts para elegir 'Sin restricciones' y evitar cierres.",
                            ok = h?.ignoringBatteryOptimizations == true,
                            actionLabel = "Ajustar Batería",
                            onAction = { OEMStabilityHelper.openBatteryOptimizationSettings(context) }
                        )
                    }
                    item {
                        HealthActionCard(
                            title = "Inicio Automático (Xiaomi / OPPO / Otros)",
                            description = "Permite arrancar automáticamente al reiniciar el celular.",
                            ok = true,
                            actionLabel = "Abrir Inicio Automático",
                            onAction = { OEMStabilityHelper.openOemAutostartSettings(context) },
                            neutralBadge = h?.manufacturer?.name?.substringBefore('_') ?: "OEM"
                        )
                    }
                    item {
                        HealthActionCard(
                            title = "Ajustes Restringidos Android 13+",
                            description = "Si instalaste el APK fuera de Play Store, habilita 'Permitir ajustes restringidos' en los 3 puntos (⋮).",
                            ok = true,
                            actionLabel = "Abrir Info de App",
                            onAction = { OEMStabilityHelper.openAppDetailsForRestrictedSettings(context) },
                            neutralBadge = h?.androidVersionLabel ?: "Android"
                        )
                    }
                }
            }
        }
        }
    }

    if (showPinDialog) {
        SetupPinDialog(
            hasExistingPin = s.hasOwnerPin,
            existingQuestion = s.securityQuestion,
            onDismiss = { showPinDialog = false },
            onSavePin = onSavePin,
            onRemovePin = onRemovePin
        )
    }

    if (showExportBackupPwdDialog) {
        AlertDialog(
            onDismissRequest = { showExportBackupPwdDialog = false },
            title = { Text("Exportar Copia de Seguridad") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(
                        "Opcional: escribe una contraseña para cifrar el archivo con AES-256 (si la dejas vacía se guardará sin contraseña).",
                        style = MaterialTheme.typography.bodyMedium
                    )
                    OutlinedTextField(
                        value = exportBackupPwd,
                        onValueChange = { exportBackupPwd = it },
                        label = { Text("Contraseña (opcional)") },
                        visualTransformation = PasswordVisualTransformation(),
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            },
            confirmButton = {
                Button(onClick = {
                    showExportBackupPwdDialog = false
                    val suffix = LocalDate.now().format(DateTimeFormatter.BASIC_ISO_DATE)
                    exportBackupLauncher.launch("lexalerts_respaldo_$suffix.lexbackup")
                }) { Text("Elegir carpeta") }
            },
            dismissButton = {
                TextButton(onClick = { showExportBackupPwdDialog = false }) { Text("Cancelar") }
            }
        )
    }

    if (restorePwdDialog && pendingRestoreRaw != null) {
        AlertDialog(
            onDismissRequest = {
                restorePwdDialog = false
                pendingRestoreRaw = null
            },
            title = { Text("Copia Cifrada") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Ingresa la contraseña de esta copia de seguridad:", style = MaterialTheme.typography.bodyMedium)
                    OutlinedTextField(
                        value = restorePwd,
                        onValueChange = {
                            restorePwd = it
                            backupErrorMsg = null
                        },
                        label = { Text("Contraseña") },
                        visualTransformation = PasswordVisualTransformation(),
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Checkbox(checked = restoreSettingsToo, onCheckedChange = { restoreSettingsToo = it })
                        Text("Restaurar también ajustes y billeteras")
                    }
                    if (backupErrorMsg != null) {
                        Text(backupErrorMsg!!, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.labelMedium)
                    }
                }
            },
            confirmButton = {
                Button(
                    onClick = {
                        val raw = pendingRestoreRaw ?: return@Button
                        backupErrorMsg = null
                        onRestoreRawBackup(
                            raw,
                            restorePwd,
                            restoreSettingsToo,
                            {},
                            { err -> backupErrorMsg = err },
                            {
                                restorePwdDialog = false
                                pendingRestoreRaw = null
                            }
                        )
                    },
                    enabled = restorePwd.isNotBlank()
                ) { Text("Restaurar") }
            },
            dismissButton = {
                TextButton(onClick = {
                    restorePwdDialog = false
                    pendingRestoreRaw = null
                }) { Text("Cancelar") }
            }
        )
    }

    if (pendingAutoRestoreFile != null) {
        val fileName = pendingAutoRestoreFile!!
        AlertDialog(
            onDismissRequest = { pendingAutoRestoreFile = null },
            title = { Text("¿Restaurar copia temporal?") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Se recuperarán los movimientos guardados que no estén repetidos.")
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Checkbox(checked = restoreSettingsToo, onCheckedChange = { restoreSettingsToo = it })
                        Text("Restaurar también ajustes y billeteras")
                    }
                }
            },
            confirmButton = {
                Button(onClick = {
                    onRestoreAutoBackup(fileName, restoreSettingsToo)
                    pendingAutoRestoreFile = null
                }) { Text("Restaurar") }
            },
            dismissButton = {
                TextButton(onClick = { pendingAutoRestoreFile = null }) { Text("Cancelar") }
            }
        )
    }

    if (showClearConfirm) {
        AlertDialog(
            onDismissRequest = { showClearConfirm = false },
            title = { Text("¿Limpiar historial local?") },
            text = { Text("Se guardará una copia temporal por 7 días antes de vaciar la lista (salvo si está activo Solo Alerta).") },
            confirmButton = {
                Button(onClick = {
                    onClearHistory()
                    showClearConfirm = false
                }) { Text("Borrar todo") }
            },
            dismissButton = {
                TextButton(onClick = { showClearConfirm = false }) { Text("Cancelar") }
            }
        )
    }

    if (walletWarningTarget != null) {
        val target = walletWarningTarget!!
        AlertDialog(
            onDismissRequest = { walletWarningTarget = null },
            title = { Text("${target.displayName} — No recomendado") },
            text = {
                Text(
                    target.recommendationNote.ifBlank {
                        "Las notificaciones de esta app pueden no llegar o demorar varias horas."
                    }
                )
            },
            confirmButton = {
                if (walletConfirmEnable) {
                    Button(onClick = {
                        onToggleWallet(target.id, true)
                        walletWarningTarget = null
                    }) { Text("Activar igual") }
                } else {
                    Button(onClick = { walletWarningTarget = null }) { Text("Entendido") }
                }
            },
            dismissButton = {
                if (walletConfirmEnable) {
                    TextButton(onClick = { walletWarningTarget = null }) { Text("Cancelar") }
                }
            }
        )
    }
}

@Composable
private fun SettingsMenuRow(
    icon: ImageVector,
    title: String,
    summary: String,
    onClick: () -> Unit
) {
    val lexColors = LocalLexColors.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
            .padding(vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Surface(
            color = lexColors.chipSelectedBg,
            shape = RoundedCornerShape(10.dp),
            modifier = Modifier.size(36.dp)
        ) {
            Icon(
                imageVector = icon,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.primary,
                modifier = Modifier.padding(8.dp)
            )
        }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.SemiBold)
            Text(summary, style = MaterialTheme.typography.bodyMedium, color = lexColors.mutedText)
        }
        Icon(Icons.Rounded.ChevronRight, contentDescription = null, tint = lexColors.mutedText)
    }
}

@Composable
private fun SwitchRow(
    title: String,
    subtitle: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit
) {
    val lexColors = LocalLexColors.current
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.Medium)
            if (subtitle.isNotBlank()) {
                Text(subtitle, style = MaterialTheme.typography.bodyMedium, color = lexColors.mutedText)
            }
        }
        Spacer(Modifier.width(10.dp))
        Switch(checked = checked, onCheckedChange = onCheckedChange)
    }
}

@Composable
private fun HourAdjustBox(
    label: String,
    hour: Int,
    minute: Int,
    onMinus: () -> Unit,
    onPlus: () -> Unit,
    modifier: Modifier = Modifier
) {
    Surface(
        color = MaterialTheme.colorScheme.surfaceVariant,
        shape = RoundedCornerShape(14.dp),
        modifier = modifier
    ) {
        Column(
            modifier = Modifier.padding(10.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Text(label, style = MaterialTheme.typography.labelLarge)
            Text("%02d:%02d".format(hour, minute), style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
            Row {
                TextButton(onClick = onMinus) { Text("-1h") }
                TextButton(onClick = onPlus) { Text("+1h") }
            }
        }
    }
}

@Composable
private fun HealthActionCard(
    title: String,
    description: String,
    ok: Boolean,
    actionLabel: String,
    onAction: () -> Unit,
    neutralBadge: String? = null
) {
    val lexColors = LocalLexColors.current
    LexCard {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(title, style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
            Spacer(Modifier.width(8.dp))
            Surface(
                color = when {
                    neutralBadge != null -> lexColors.chipSelectedBg
                    ok -> lexColors.emeraldSoft
                    else -> lexColors.warningSoft
                },
                shape = RoundedCornerShape(8.dp)
            ) {
                Text(
                    text = neutralBadge ?: if (ok) "Activo" else "Pendiente",
                    color = when {
                        neutralBadge != null -> lexColors.chipSelectedText
                        ok -> lexColors.emerald
                        else -> lexColors.warning
                    },
                    style = MaterialTheme.typography.labelLarge,
                    modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
                )
            }
        }
        Text(description, style = MaterialTheme.typography.bodyMedium, color = lexColors.mutedText)
        OutlinedButton(
            onClick = onAction,
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Text(actionLabel)
        }
    }
}
