package com.lexjunior.lexalerts.ui

import android.app.Application
import android.content.Intent
import android.net.Uri
import androidx.core.content.FileProvider
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.lexjunior.lexalerts.BuildConfig
import com.lexjunior.lexalerts.LexAlertsApp
import com.lexjunior.lexalerts.data.backup.AutoBackupEntry
import com.lexjunior.lexalerts.data.export.PdfClosureWriter
import com.lexjunior.lexalerts.data.local.DailySummaryTuple
import com.lexjunior.lexalerts.data.local.PairedDeviceEntity
import com.lexjunior.lexalerts.data.preferences.PinVerifyResult
import com.lexjunior.lexalerts.domain.backup.BackupCodec
import com.lexjunior.lexalerts.domain.backup.BackupDecodeResult
import com.lexjunior.lexalerts.domain.export.DailyClosureExporter
import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.domain.model.DateFilterPreset
import com.lexjunior.lexalerts.domain.model.DateRangeSelection
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.HistoryRetention
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.PaymentSortOrder
import com.lexjunior.lexalerts.domain.model.PcVoiceMode
import com.lexjunior.lexalerts.domain.model.ScheduleConfig
import com.lexjunior.lexalerts.domain.model.ThemeMode
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.VoiceBoostLevel
import com.lexjunior.lexalerts.domain.model.VoiceProfileMode
import com.lexjunior.lexalerts.domain.model.VoiceStyle
import com.lexjunior.lexalerts.domain.schedule.ScheduleEvaluator
import com.lexjunior.lexalerts.domain.security.PinCrypto
import com.lexjunior.lexalerts.domain.update.InstallChannel
import com.lexjunior.lexalerts.domain.update.UpdateEvaluation
import com.lexjunior.lexalerts.network.ClientConnectionState
import com.lexjunior.lexalerts.network.ConnectedLanClient
import com.lexjunior.lexalerts.network.LanSyncServer
import com.lexjunior.lexalerts.network.PairingQrPayload
import com.lexjunior.lexalerts.service.InstalledVoiceOption
import com.lexjunior.lexalerts.service.MonitorAutoResumeWorker
import com.lexjunior.lexalerts.service.NotificationTestHelper
import com.lexjunior.lexalerts.service.OEMStabilityHelper
import com.lexjunior.lexalerts.service.PaymentForegroundService
import com.lexjunior.lexalerts.service.SetupReminderNotifier
import com.lexjunior.lexalerts.service.SystemHealthSnapshot
import com.lexjunior.lexalerts.update.PlatformAppUpdater
import com.lexjunior.lexalerts.update.UpdateInstallProgress
import com.lexjunior.lexalerts.update.UpdateUiState
import com.lexjunior.lexalerts.widget.LexAlertsWidgetProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.DayOfWeek
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

data class DashboardUiState(
    val settings: AppSettings = AppSettings(),
    val allPayments: List<PaymentRecord> = emptyList(),
    val filteredPayments: List<PaymentRecord> = emptyList(),
    val todayTotalCents: Long = 0L,
    val todayPaymentCount: Int = 0,
    val weekTotalCents: Long = 0L,
    val weekPaymentCount: Int = 0,
    val selectedWalletFilter: String? = null,
    val dateRange: DateRangeSelection = DateRangeSelection(),
    val sortOrder: PaymentSortOrder = PaymentSortOrder.NEWEST,
    val searchQuery: String = "",
    val hasPinnedWidget: Boolean = false,
    val canPinWidget: Boolean = false,
    val health: SystemHealthSnapshot? = null,
    val isWithinSchedule: Boolean = true,
    val headphonesConnected: Boolean = false,
    val connectedLanClients: List<ConnectedLanClient> = emptyList(),
    val pairedDevices: List<PairedDeviceEntity> = emptyList(),
    val clientConnectionState: ClientConnectionState = ClientConnectionState.Idle,
    val satelliteEphemeralFeed: List<PaymentRecord> = emptyList(),
    val installedVoices: List<InstalledVoiceOption> = emptyList(),
    val autoBackups: List<AutoBackupEntry> = emptyList(),
    val updateState: UpdateUiState = UpdateUiState(supportsInAppUpdate = PlatformAppUpdater.supportsInAppUpdate)
)

class LexAlertsViewModel(application: Application) : AndroidViewModel(application) {

    private val app = LexAlertsApp.from(application)
    private val settingsRepo = app.settingsRepository
    private val paymentRepo = app.paymentRepository

    private val _selectedWalletFilter = MutableStateFlow<String?>(null)
    private val _dateRangeSelection = MutableStateFlow(DateRangeSelection())
    private val _sortOrder = MutableStateFlow(PaymentSortOrder.NEWEST)
    private val _searchQuery = MutableStateFlow("")
    private val _healthSnapshot = MutableStateFlow(OEMStabilityHelper.inspect(application))
    private val _headphonesConnected = MutableStateFlow(app.voiceEngine.isExternalAudioOutputConnected())
    private val _activePairingQr = MutableStateFlow<PairingQrPayload?>(null)
    val activePairingQr: StateFlow<PairingQrPayload?> = _activePairingQr.asStateFlow()

    private val _statusBannerMessage = MutableStateFlow<String?>(null)
    val statusBannerMessage: StateFlow<String?> = _statusBannerMessage.asStateFlow()

    private val _autoBackups = MutableStateFlow<List<AutoBackupEntry>>(emptyList())
    private val _updateState = MutableStateFlow(
        UpdateUiState(
            supportsInAppUpdate = PlatformAppUpdater.supportsInAppUpdate,
            evaluation = if (PlatformAppUpdater.supportsInAppUpdate) {
                PlatformAppUpdater.loadCachedForcedUpdate(application) ?: UpdateEvaluation.UpToDate
            } else {
                UpdateEvaluation.UpToDate
            }
        )
    )

    init {
        LexAlertsWidgetProvider.syncPinnedState(application)
        refreshAutoBackups()
        viewModelScope.launch {
            paymentRepo.simulatedAlerts.collect { sim ->
                showMessage("Prueba OK: lector detectó ${sim.formattedAmount} simulados (no suma a caja)")
            }
        }
        if (PlatformAppUpdater.supportsInAppUpdate) {
            viewModelScope.launch {
                delay(1_200L)
                checkForUpdates(manual = false)
            }
        }
    }

    private val filterCriteriaFlow = combine(
        _selectedWalletFilter,
        _dateRangeSelection,
        _sortOrder,
        _searchQuery
    ) { walletFilter, dateRange, sortOrder, query ->
        FilterCriteria(walletFilter, dateRange, sortOrder, query)
    }

    private val baseStateFlow = combine(
        settingsRepo.settings,
        paymentRepo.observeAllPayments(),
        paymentRepo.observeTodaySummary(),
        filterCriteriaFlow
    ) { settings, allPayments, todayTuple, criteria ->
        val cleanQuery = criteria.query.trim().lowercase()
        val bounds = criteria.dateRange.resolveBounds(ZoneId.systemDefault())
        val matched = allPayments.filter { p ->
            val matchesWallet = criteria.walletFilter == null || p.wallet.id == criteria.walletFilter
            val matchesDate = bounds == null || (
                p.receivedAtEpochMs >= bounds.first && p.receivedAtEpochMs < bounds.second
                )
            val matchesQuery = cleanQuery.isEmpty() ||
                p.senderName.lowercase().contains(cleanQuery) ||
                p.wallet.displayName.lowercase().contains(cleanQuery) ||
                p.note.lowercase().contains(cleanQuery) ||
                p.formattedAmount.lowercase().contains(cleanQuery)
            matchesWallet && matchesDate && matchesQuery
        }
        val sorted = when (criteria.sortOrder) {
            PaymentSortOrder.NEWEST -> matched.sortedByDescending { it.receivedAtEpochMs }
            PaymentSortOrder.OLDEST -> matched.sortedBy { it.receivedAtEpochMs }
            PaymentSortOrder.HIGHEST_AMOUNT -> matched.sortedWith(
                compareByDescending<PaymentRecord> { it.amountCents }
                    .thenByDescending { it.receivedAtEpochMs }
            )
            PaymentSortOrder.LOWEST_AMOUNT -> matched.sortedWith(
                compareBy<PaymentRecord> { it.amountCents }
                    .thenByDescending { it.receivedAtEpochMs }
            )
        }
        BaseSlice(settings, allPayments, sorted, todayTuple, criteria)
    }

    private val telemetryStateFlow = combine(
        _healthSnapshot,
        app.lanSyncServer.connectedClients,
        paymentRepo.observePairedDevices(),
        app.lanSyncClient.connectionState,
        app.satelliteEphemeralFeed
    ) { health, connectedClients, pairedDevices, clientState, satelliteFeed ->
        TelemetryBundle(health, connectedClients, pairedDevices, clientState, satelliteFeed)
    }

    private val extrasFlow = combine(
        app.voiceEngine.availableSpanishVoices,
        _headphonesConnected,
        _autoBackups,
        LexAlertsWidgetProvider.hasPinnedWidgetsFlow
    ) { voices, headphones, backups, widgetPinned ->
        UiExtrasBundle(voices, headphones, backups, widgetPinned)
    }

    val uiState: StateFlow<DashboardUiState> = combine(
        baseStateFlow,
        telemetryStateFlow,
        extrasFlow,
        _updateState
    ) { base, telemetry, extras, updates ->
        val weekStartMs = LocalDate.now(ZoneId.systemDefault())
            .minusDays(6)
            .atStartOfDay(ZoneId.systemDefault())
            .toInstant()
            .toEpochMilli()
        val weekItems = base.allPayments.filter { it.receivedAtEpochMs >= weekStartMs }

        DashboardUiState(
            settings = base.settings,
            allPayments = base.allPayments,
            filteredPayments = base.filteredPayments,
            todayTotalCents = base.todayTuple.totalCents,
            todayPaymentCount = base.todayTuple.paymentCount,
            weekTotalCents = weekItems.sumOf { it.amountCents },
            weekPaymentCount = weekItems.size,
            selectedWalletFilter = base.criteria.walletFilter,
            dateRange = base.criteria.dateRange,
            sortOrder = base.criteria.sortOrder,
            searchQuery = base.criteria.query,
            hasPinnedWidget = extras.widgetPinned,
            canPinWidget = LexAlertsWidgetProvider.canRequestPinWidget(app),
            health = telemetry.health,
            isWithinSchedule = ScheduleEvaluator.isWithinSchedule(base.settings.scheduleConfig),
            headphonesConnected = extras.headphones,
            connectedLanClients = telemetry.connectedClients,
            pairedDevices = telemetry.pairedDevices,
            clientConnectionState = telemetry.clientState,
            satelliteEphemeralFeed = telemetry.satelliteFeed,
            installedVoices = extras.voices,
            autoBackups = extras.backups,
            updateState = updates
        )
    }.stateIn(
        scope = viewModelScope,
        started = SharingStarted.WhileSubscribed(5_000),
        initialValue = DashboardUiState(
            settings = settingsRepo.current,
            health = _healthSnapshot.value,
            hasPinnedWidget = LexAlertsWidgetProvider.hasPinnedWidgetsFlow.value,
            canPinWidget = LexAlertsWidgetProvider.canRequestPinWidget(app)
        )
    )

    fun clearBanner() {
        _statusBannerMessage.value = null
    }

    fun showMessage(msg: String) {
        _statusBannerMessage.value = msg
    }

    fun refreshSystemHealth() {
        val health = OEMStabilityHelper.inspect(app)
        _healthSnapshot.value = health
        _headphonesConnected.value = app.voiceEngine.isExternalAudioOutputConnected()
        LexAlertsWidgetProvider.syncPinnedState(app)
        app.voiceEngine.refreshInstalledVoices()
        refreshAutoBackups()
        val settings = settingsRepo.current
        if (settings.onboardingCompleted) {
            PaymentForegroundService.syncState(app, settings)
            val needsListener = settings.usageMode == UsageMode.PERSONAL ||
                settings.deviceRole == DeviceRole.PRINCIPAL
            if (!needsListener || health.notificationListenerGranted) {
                SetupReminderNotifier.cancelAllReminders(app)
            }
        }
        val progress = _updateState.value.installProgress
        if (progress is UpdateInstallProgress.PermissionRequired &&
            PlatformAppUpdater.canInstallPackages(app)
        ) {
            _updateState.value = _updateState.value.copy(
                installProgress = UpdateInstallProgress.ReadyToInstall(
                    filePath = progress.filePath,
                    sha256Short = ""
                )
            )
            showMessage("Permiso activado. Toca 'Instalar ahora' para actualizar.")
        }
        if (PlatformAppUpdater.supportsInAppUpdate &&
            System.currentTimeMillis() - _updateState.value.lastCheckedEpochMs >= 60_000L
        ) {
            checkForUpdates(manual = false)
        }
    }

    fun setDateRange(selection: DateRangeSelection) {
        _dateRangeSelection.value = selection
    }

    fun setSortOrder(order: PaymentSortOrder) {
        _sortOrder.value = order
    }

    fun dismissWidgetBanner() {
        settingsRepo.update { it.copy(widgetBannerDismissed = true) }
    }

    fun requestPinWidgetFromUi() {
        val launched = LexAlertsWidgetProvider.requestPinWidget(app)
        if (!launched) {
            showMessage("Mantén pulsada tu pantalla de inicio y añade el widget Lex Alerts")
            return
        }
        viewModelScope.launch {
            delay(1_200L)
            LexAlertsWidgetProvider.syncPinnedState(app)
            delay(2_200L)
            LexAlertsWidgetProvider.syncPinnedState(app)
        }
    }

    fun refreshAutoBackups() {
        viewModelScope.launch {
            _autoBackups.value = app.localBackupManager.listAutoBackups()
        }
    }

    fun acceptDisclosureAndStartOnboarding() {
        settingsRepo.update { it.copy(disclosureAccepted = true) }
    }

    fun setUsageMode(mode: UsageMode) {
        val updated = settingsRepo.update { current ->
            if (mode == UsageMode.PERSONAL) {
                current.copy(
                    usageMode = mode,
                    deviceRole = DeviceRole.PRINCIPAL,
                    deviceAlias = "Personal"
                )
            } else {
                current.copy(
                    usageMode = mode,
                    ephemeralAlertOnly = false,
                    speakOnlyWithHeadphones = false,
                    deviceAlias = if (current.deviceAlias == "Personal") "Principal" else current.deviceAlias
                )
            }
        }
        PaymentForegroundService.syncState(app, updated)
        LexAlertsWidgetProvider.requestUpdate(app)
    }

    fun completeOnboarding() {
        val updated = settingsRepo.update {
            it.copy(disclosureAccepted = true, onboardingCompleted = true)
        }
        SetupReminderNotifier.cancelAllReminders(app)
        PaymentForegroundService.syncState(app, updated)
        LexAlertsWidgetProvider.requestUpdate(app)
    }

    fun setBusinessAndAlias(businessName: String, deviceAlias: String) {
        settingsRepo.update {
            it.copy(
                businessName = businessName.trim().ifBlank { "Mi Negocio" },
                deviceAlias = deviceAlias.trim().ifBlank { "Principal" }
            )
        }
        LexAlertsWidgetProvider.requestUpdate(app)
        showMessage("Cambios guardados")
    }

    fun toggleMonitor(enabled: Boolean) {
        val updated = settingsRepo.update {
            it.copy(monitorEnabled = enabled, autoResumeAtEpochMs = 0L)
        }
        if (enabled) {
            MonitorAutoResumeWorker.cancel(app)
            OEMStabilityHelper.requestListenerRebindIfPermitted(app)
        }
        PaymentForegroundService.syncState(app, updated)
        LexAlertsWidgetProvider.requestUpdate(app)
    }

    fun finishMonitorForToday() {
        val resumeAt = ScheduleEvaluator.computeNextResumeEpochMs(settingsRepo.current.scheduleConfig)
        val updated = settingsRepo.update {
            it.copy(monitorEnabled = false, autoResumeAtEpochMs = resumeAt)
        }
        PaymentForegroundService.syncState(app, updated)
        MonitorAutoResumeWorker.scheduleAt(app, resumeAt)
        LexAlertsWidgetProvider.requestUpdate(app)
        showMessage("Finalizado por hoy. Se reactivará ${ScheduleEvaluator.formatResumeTimeLabel(resumeAt)}.")
    }

    fun toggleVoice(enabled: Boolean) {
        settingsRepo.update { it.copy(voiceEnabled = enabled, voiceMutedUntilEpochMs = 0L) }
        LexAlertsWidgetProvider.requestUpdate(app)
    }

    fun toggleTempMuteOneHour() {
        val now = System.currentTimeMillis()
        val currentlyMuted = settingsRepo.current.isVoiceTemporarilyMuted(now)
        settingsRepo.update {
            it.copy(voiceMutedUntilEpochMs = if (currentlyMuted) 0L else now + 60 * 60_000L)
        }
        LexAlertsWidgetProvider.requestUpdate(app)
        showMessage(if (currentlyMuted) "Silencio temporal desactivado" else "Voz silenciada por 1 hora (sigue registrando)")
    }

    fun toggleHeadphonesOnly(enabled: Boolean) {
        settingsRepo.update { it.copy(speakOnlyWithHeadphones = enabled) }
        _headphonesConnected.value = app.voiceEngine.isExternalAudioOutputConnected()
    }

    fun toggleEphemeralAlertOnly(enabled: Boolean) {
        settingsRepo.update { it.copy(ephemeralAlertOnly = enabled) }
    }

    fun toggleChime(enabled: Boolean) {
        settingsRepo.update { it.copy(chimeEnabled = enabled) }
    }

    fun setVoiceProfile(mode: VoiceProfileMode, customVoiceName: String? = null) {
        settingsRepo.update {
            it.copy(
                voiceProfileMode = mode,
                customTtsVoiceName = customVoiceName ?: it.customTtsVoiceName
            )
        }
    }

    fun previewSpecificVoice(mode: VoiceProfileMode, customVoiceName: String? = null) {
        app.voiceEngine.previewVoice(mode, customVoiceName)
    }

    fun setVoiceStyle(style: VoiceStyle) {
        settingsRepo.update { it.copy(voiceStyle = style) }
    }

    fun toggleAnnounceYapeSecurityCode(enabled: Boolean) {
        settingsRepo.update { it.copy(announceYapeSecurityCode = enabled) }
    }

    fun setSpeechRate(rate: Float) {
        settingsRepo.update { it.copy(speechRate = rate.coerceIn(0.6f, 1.6f)) }
    }

    fun toggleSmartVolume(enabled: Boolean) {
        settingsRepo.update { it.copy(smartVolumeEnabled = enabled) }
    }

    fun setVoiceBoostLevel(level: VoiceBoostLevel) {
        settingsRepo.update { it.copy(voiceBoostLevel = level) }
    }

    fun toggleProtectHeadphonesFromBoost(enabled: Boolean) {
        settingsRepo.update { it.copy(protectHeadphonesFromBoost = enabled) }
    }

    fun toggleClearMarketChime(enabled: Boolean) {
        settingsRepo.update { it.copy(clearMarketChime = enabled) }
    }

    fun checkForUpdates(manual: Boolean = true) {
        if (!PlatformAppUpdater.supportsInAppUpdate) return
        if (_updateState.value.isChecking) return

        viewModelScope.launch {
            _updateState.value = _updateState.value.copy(
                isChecking = true,
                lastCheckFailedMessage = null
            )
            val result = PlatformAppUpdater.checkManually(app)
            result.onSuccess { evaluation ->
                _updateState.value = _updateState.value.copy(
                    isChecking = false,
                    evaluation = evaluation,
                    lastCheckedEpochMs = System.currentTimeMillis(),
                    lastCheckFailedMessage = null
                )
                PaymentForegroundService.syncState(app, settingsRepo.current)
                LexAlertsWidgetProvider.requestUpdate(app)
                if (manual) {
                    when (evaluation) {
                        is UpdateEvaluation.UpToDate ->
                            showMessage("Ya tienes la última versión (v${BuildConfig.VERSION_NAME})")
                        is UpdateEvaluation.OptionalUpdate ->
                            showMessage("Nueva versión ${evaluation.latestVersionName} disponible")
                        is UpdateEvaluation.ForcedUpdateRequired ->
                            showMessage("Actualización importante ${evaluation.latestVersionName} disponible")
                    }
                }
            }.onFailure { err ->
                val msg = err.message ?: "No se pudo consultar actualizaciones"
                _updateState.value = _updateState.value.copy(
                    isChecking = false,
                    lastCheckedEpochMs = System.currentTimeMillis(),
                    lastCheckFailedMessage = if (manual) msg else null
                )
                if (manual) {
                    showMessage("Sin conexión al servidor de actualizaciones")
                }
            }
        }
    }

    fun dismissUpdateBanner() {
        val code = when (val eval = _updateState.value.evaluation) {
            is UpdateEvaluation.OptionalUpdate -> eval.latestVersionCode.coerceAtLeast(1)
            else -> return
        }
        _updateState.value = _updateState.value.copy(bannerDismissedForVersion = code)
    }

    fun downloadAndInstallUpdate(onOpenIntent: (Intent) -> Unit) {
        if (!PlatformAppUpdater.supportsInAppUpdate) return
        val currentProgress = _updateState.value.installProgress
        if (currentProgress is UpdateInstallProgress.Downloading ||
            currentProgress is UpdateInstallProgress.VerifyingIntegrity
        ) {
            return
        }

        val eval = _updateState.value.evaluation
        val targetChannel: InstallChannel
        val actionUrl: String
        val apkUrl: String
        val backupApkUrl: String
        val sha256: String
        val versionCode: Int
        val versionName: String

        when (eval) {
            is UpdateEvaluation.OptionalUpdate -> {
                targetChannel = eval.targetChannel
                actionUrl = eval.actionUrl
                apkUrl = eval.apkDownloadUrl
                backupApkUrl = eval.backupApkDownloadUrl
                sha256 = eval.sha256
                versionCode = eval.latestVersionCode
                versionName = eval.latestVersionName
            }
            is UpdateEvaluation.ForcedUpdateRequired -> {
                targetChannel = eval.targetChannel
                actionUrl = eval.actionUrl
                apkUrl = eval.apkDownloadUrl
                backupApkUrl = eval.backupApkDownloadUrl
                sha256 = eval.sha256
                versionCode = eval.latestVersionCode
                versionName = eval.latestVersionName
            }
            is UpdateEvaluation.UpToDate -> {
                checkForUpdates(manual = true)
                return
            }
        }

        if (targetChannel == InstallChannel.PLAY_STORE || (apkUrl.isBlank() && backupApkUrl.isBlank())) {
            val uri = Uri.parse(actionUrl.ifBlank { "https://lexjunior.pages.dev/#lex-alerts" })
            onOpenIntent(Intent(Intent.ACTION_VIEW, uri).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            return
        }

        viewModelScope.launch {
            runCatching {
                val all = paymentRepo.getAllPaymentsSnapshot()
                app.localBackupManager.createDailyAutoBackupIfNeeded(
                    settings = settingsRepo.current,
                    payments = all,
                    forceUpdateToday = true
                )
                _autoBackups.value = app.localBackupManager.listAutoBackups()
            }

            val outcome = PlatformAppUpdater.downloadVerifiedApk(
                context = app,
                apkUrl = apkUrl,
                backupApkUrl = backupApkUrl,
                expectedSha256 = sha256,
                targetVersionCode = versionCode,
                targetVersionName = versionName
            ) { progress ->
                _updateState.value = _updateState.value.copy(installProgress = progress)
            }

            when (outcome) {
                is UpdateInstallProgress.ReadyToInstall -> {
                    PlatformAppUpdater.createInstallIntent(app, outcome.filePath)?.let(onOpenIntent)
                }
                is UpdateInstallProgress.PermissionRequired -> {
                    showMessage("Activa 'Permitir desde esta fuente' y regresa para instalar")
                    openUnknownSourcesPermission(onOpenIntent)
                }
                is UpdateInstallProgress.Error -> {
                    showMessage(outcome.message)
                }
                else -> Unit
            }
        }
    }

    fun installReadyApk(filePath: String, onOpenIntent: (Intent) -> Unit) {
        if (!PlatformAppUpdater.canInstallPackages(app)) {
            _updateState.value = _updateState.value.copy(
                installProgress = UpdateInstallProgress.PermissionRequired(filePath)
            )
            openUnknownSourcesPermission(onOpenIntent)
            return
        }
        val intent = PlatformAppUpdater.createInstallIntent(app, filePath)
        if (intent != null) {
            onOpenIntent(intent)
        } else {
            _updateState.value = _updateState.value.copy(installProgress = UpdateInstallProgress.Idle)
            showMessage("El instalador expiró; vuelve a descargar la actualización")
        }
    }

    fun openUnknownSourcesPermission(onOpenIntent: (Intent) -> Unit) {
        PlatformAppUpdater.createUnknownSourcesIntent(app)?.let(onOpenIntent)
    }

    fun toggleAutoDismiss(enabled: Boolean) {
        settingsRepo.update { it.copy(autoDismissWalletNotifications = enabled) }
    }

    fun toggleHideTotals(hide: Boolean) {
        settingsRepo.update { it.copy(hideTotals = hide) }
        LexAlertsWidgetProvider.requestUpdate(app)
    }

    fun verifyPinWithThrottle(pin: String): PinVerifyResult = settingsRepo.verifyOwnerPinWithThrottle(pin)

    fun verifySecurityAnswerWithThrottle(answer: String): PinVerifyResult =
        settingsRepo.verifySecurityAnswerWithThrottle(answer)

    fun resetPinAfterRecovery(newPin: String?): Boolean {
        if (newPin != null && !PinCrypto.isValidPinFormat(newPin)) return false
        settingsRepo.resetPinAfterVerifiedRecovery(newPin)
        LexAlertsWidgetProvider.requestUpdate(app)
        showMessage(if (newPin == null) "PIN desactivado tras verificación" else "Nuevo PIN de privacidad guardado")
        return true
    }

    fun saveOwnerPin(pin: String, securityQuestion: String = "", securityAnswer: String = ""): Boolean {
        if (!PinCrypto.isValidPinFormat(pin)) return false
        settingsRepo.setOwnerPin(pin, securityQuestion, securityAnswer)
        LexAlertsWidgetProvider.requestUpdate(app)
        showMessage("PIN de privacidad activado")
        return true
    }

    fun removeOwnerPin() {
        settingsRepo.clearOwnerPin()
        LexAlertsWidgetProvider.requestUpdate(app)
        showMessage("PIN eliminado")
    }

    fun togglePinForSettings(requirePin: Boolean) {
        settingsRepo.update { it.copy(requirePinForSettings = requirePin && it.hasOwnerPin) }
    }

    fun togglePinForExports(requirePin: Boolean) {
        settingsRepo.update { it.copy(requirePinForExports = requirePin && it.hasOwnerPin) }
    }

    fun toggleWalletEnabled(walletId: String, enabled: Boolean) {
        settingsRepo.update { current ->
            val next = current.enabledWalletIds.toMutableSet()
            if (enabled) next.add(walletId) else next.remove(walletId)
            current.copy(enabledWalletIds = next)
        }
    }

    fun setThemeMode(mode: ThemeMode) {
        settingsRepo.update { it.copy(themeMode = mode) }
    }

    fun setRetention(retention: HistoryRetention) {
        settingsRepo.update { it.copy(historyRetention = retention) }
        viewModelScope.launch { paymentRepo.applyRetention(retention) }
    }

    fun updateSchedule(transform: (ScheduleConfig) -> ScheduleConfig) {
        val updated = settingsRepo.update { it.copy(scheduleConfig = transform(it.scheduleConfig)) }
        PaymentForegroundService.syncState(app, updated)
    }

    fun toggleScheduleDay(day: DayOfWeek) {
        updateSchedule { cfg ->
            val days = cfg.activeDays.toMutableSet()
            if (day in days && days.size > 1) days.remove(day) else days.add(day)
            cfg.copy(activeDays = days)
        }
    }

    fun setWalletFilter(walletId: String?) {
        _selectedWalletFilter.value = walletId
    }

    fun setSearchQuery(query: String) {
        _searchQuery.value = query
    }

    fun testVoiceAnnouncement() {
        val settings = settingsRepo.current
        val health = OEMStabilityHelper.inspect(app)
        _headphonesConnected.value = app.voiceEngine.isExternalAudioOutputConnected()

        if (settings.isVoiceTemporarilyMuted()) {
            app.voiceEngine.previewVoice(settings.voiceProfileMode, settings.customTtsVoiceName)
            showMessage("Voz en pausa temporal (probando vista previa directa)")
            return
        }

        if (settings.usageMode == UsageMode.PERSONAL &&
            settings.speakOnlyWithHeadphones &&
            !_headphonesConnected.value
        ) {
            app.voiceEngine.previewVoice(settings.voiceProfileMode, settings.customTtsVoiceName)
            showMessage("Solo Audífonos está activo: en cobros reales esperará auriculares")
            return
        }

        val fullPipelineReady = (settings.usageMode == UsageMode.PERSONAL || settings.deviceRole == DeviceRole.PRINCIPAL) &&
            settings.monitorEnabled &&
            health.notificationListenerGranted &&
            health.postNotificationsGranted &&
            ScheduleEvaluator.isWithinSchedule(settings.scheduleConfig)

        if (fullPipelineReady && NotificationTestHelper.dispatchSystemTestNotification(app)) {
            showMessage("Simulación enviada al lector real (sin afectar caja)")
        } else {
            app.voiceEngine.previewVoice(settings.voiceProfileMode, settings.customTtsVoiceName)
            showMessage("Reproduciendo prueba de voz")
        }
    }

    fun recordManualCashSale(amountSolesInput: String, customerName: String, note: String) {
        val normalized = amountSolesInput.trim().replace(",", ".")
        val parsedDouble = normalized.toDoubleOrNull()
        val cents = parsedDouble?.let { Math.round(it * 100.0) } ?: 0L
        if (cents <= 0L) {
            showMessage("Ingresa un monto mayor a S/ 0.00")
            return
        }

        val current = settingsRepo.current
        viewModelScope.launch {
            if (current.usageMode == UsageMode.BUSINESS && current.deviceRole == DeviceRole.MULTICAJA) {
                val ok = app.lanSyncClient.sendManualSaleToPrincipal(
                    amountCents = cents,
                    senderName = customerName.ifBlank { "Venta ${current.deviceAlias}" },
                    note = note
                )
                showMessage(if (ok) "Venta enviada al equipo Principal" else "Sin conexión Wi-Fi con Principal")
            } else {
                val saved = paymentRepo.recordManualSale(
                    amountCents = cents,
                    customerName = customerName,
                    note = note,
                    deviceAlias = current.deviceAlias
                )
                if (saved != null) showMessage("Venta de ${saved.formattedAmount} registrada")
            }
        }
    }

    fun deletePayment(id: Long) {
        viewModelScope.launch { paymentRepo.deletePaymentById(id) }
    }

    fun clearAllPayments() {
        viewModelScope.launch {
            val all = paymentRepo.getAllPaymentsSnapshot()
            val savedSnapshot = app.localBackupManager.createPreClearSafetySnapshot(settingsRepo.current, all)
            paymentRepo.clearAllHistory()
            _autoBackups.value = app.localBackupManager.listAutoBackups()
            showMessage(
                if (savedSnapshot) "Historial limpiado (respaldo temporal guardado 7 días)"
                else "Historial limpiado"
            )
        }
    }

    fun createImmediateAutoBackup() {
        viewModelScope.launch {
            val all = paymentRepo.getAllPaymentsSnapshot()
            val created = app.localBackupManager.createDailyAutoBackupIfNeeded(
                settings = settingsRepo.current,
                payments = all,
                forceUpdateToday = true
            )
            _autoBackups.value = app.localBackupManager.listAutoBackups()
            showMessage(
                if (created) "Copia temporal actualizada en este teléfono"
                else "No hay movimientos reales para respaldar (o está activo Solo Alerta)"
            )
        }
    }

    fun exportBackupToUri(uri: Uri, password: String?) {
        viewModelScope.launch {
            val all = paymentRepo.getAllPaymentsSnapshot()
            val res = app.localBackupManager.exportToUri(uri, settingsRepo.current, all, password)
            res.onSuccess { count ->
                val protectedLabel = if (!password.isNullOrBlank()) " cifrada" else ""
                showMessage("Copia$protectedLabel guardada ($count cobros)")
            }.onFailure { err ->
                showMessage(err.message ?: "No se pudo guardar la copia")
            }
        }
    }

    fun readBackupPayloadFromUri(uri: Uri, onReady: (Result<String>) -> Unit) {
        viewModelScope.launch {
            onReady(app.localBackupManager.readRawFromUri(uri))
        }
    }

    fun restoreBackupPayload(
        rawPayload: String,
        password: String?,
        restoreSettings: Boolean,
        onNeedsPassword: () -> Unit,
        onError: (String) -> Unit,
        onSuccess: () -> Unit = {}
    ) {
        viewModelScope.launch {
            when (val decoded = BackupCodec.decode(rawPayload, password)) {
                BackupDecodeResult.NeedsPassword -> onNeedsPassword()
                is BackupDecodeResult.Invalid -> onError(decoded.reason)
                is BackupDecodeResult.Success -> {
                    val inserted = paymentRepo.restoreBackupPayments(decoded.backup.payments)
                    if (restoreSettings && decoded.backup.settings != null) {
                        val updated = settingsRepo.update { current ->
                            decoded.backup.settings.applyTo(current)
                        }
                        PaymentForegroundService.syncState(app, updated)
                        LexAlertsWidgetProvider.requestUpdate(app)
                    }
                    _autoBackups.value = app.localBackupManager.listAutoBackups()
                    showMessage("Restaurados $inserted cobros (${decoded.backup.payments.size} en la copia)")
                    onSuccess()
                }
            }
        }
    }

    fun restoreAutoBackup(fileName: String, restoreSettings: Boolean) {
        viewModelScope.launch {
            when (val decoded = app.localBackupManager.readAutoBackup(fileName)) {
                is BackupDecodeResult.Invalid -> showMessage(decoded.reason)
                BackupDecodeResult.NeedsPassword -> showMessage("La copia requiere contraseña")
                is BackupDecodeResult.Success -> {
                    val inserted = paymentRepo.restoreBackupPayments(decoded.backup.payments)
                    if (restoreSettings && decoded.backup.settings != null) {
                        val updated = settingsRepo.update { current ->
                            decoded.backup.settings.applyTo(current)
                        }
                        PaymentForegroundService.syncState(app, updated)
                        LexAlertsWidgetProvider.requestUpdate(app)
                    }
                    showMessage("Restaurados $inserted cobros desde copia temporal")
                }
            }
        }
    }

    fun generateLanPairingQr(role: DeviceRole) {
        if (role == DeviceRole.PRINCIPAL) return
        viewModelScope.launch {
            val current = settingsRepo.current
            if (current.usageMode == UsageMode.PERSONAL && role == DeviceRole.LEX_POS && !current.personalLexPosEnabled) {
                val updated = settingsRepo.update { it.copy(personalLexPosEnabled = true) }
                PaymentForegroundService.syncState(app, updated)
            }
            if (!app.lanSyncServer.isRunning.value) app.lanSyncServer.start()
            _activePairingQr.value = app.lanSyncServer.openPairingWindow(role)
        }
    }

    fun refreshLocalIpOnPairingQr() {
        _activePairingQr.value = app.lanSyncServer.getCurrentPairingPayload()
    }

    fun pairWithPrincipalManuallyOrQr(
        hostIp: String,
        port: Int,
        pin6: String,
        localAlias: String,
        onComplete: (Boolean, String) -> Unit
    ) {
        viewModelScope.launch {
            val result = app.lanSyncClient.pairWithPrincipal(hostIp, port, pin6, localAlias)
            result.onSuccess { creds ->
                val updated = settingsRepo.update {
                    it.copy(
                        usageMode = UsageMode.BUSINESS,
                        deviceAlias = localAlias.ifBlank { it.deviceAlias },
                        deviceRole = creds.role,
                        monitorEnabled = true,
                        pairedHostIp = creds.hostIp,
                        pairedHostPort = creds.port,
                        pairedDeviceId = creds.deviceId,
                        pairedSharedSecret = creds.sharedSecretHex,
                        pairedPrincipalAlias = creds.principalAlias
                    )
                }
                PaymentForegroundService.syncState(app, updated)
                LexAlertsWidgetProvider.requestUpdate(app)
                onComplete(true, "Vinculado a ${creds.principalAlias} (${creds.role.label})")
            }.onFailure { err ->
                onComplete(false, err.message ?: "No se pudo conectar con $hostIp:$port")
            }
        }
    }

    fun switchBackToPrincipal() {
        val updated = settingsRepo.update {
            it.copy(
                deviceRole = DeviceRole.PRINCIPAL,
                pairedHostIp = "",
                pairedDeviceId = "",
                pairedSharedSecret = "",
                pairedPrincipalAlias = ""
            )
        }
        app.lanSyncClient.stop()
        PaymentForegroundService.syncState(app, updated)
        LexAlertsWidgetProvider.requestUpdate(app)
        showMessage("Equipo restaurado a Principal")
    }

    fun revokePairedDevice(deviceId: String) {
        viewModelScope.launch {
            paymentRepo.revokePairedDevice(deviceId)
            app.lanSyncServer.disconnectClient(deviceId)
            showMessage("Acceso revocado")
        }
    }

    fun setPcVoiceMode(mode: PcVoiceMode) {
        settingsRepo.update { it.copy(pcVoiceMode = mode) }
        showMessage("Audio con LexPOS: ${mode.label}")
    }

    fun togglePersonalLexPosBridge(enabled: Boolean) {
        val updated = settingsRepo.update { it.copy(personalLexPosEnabled = enabled) }
        if (!enabled) {
            _activePairingQr.value = null
            app.lanSyncServer.stop()
        } else if (!app.lanSyncServer.isRunning.value && updated.monitorEnabled) {
            app.lanSyncServer.start()
        }
        PaymentForegroundService.syncState(app, updated)
        showMessage(if (enabled) "Puente Lex POS activado" else "Puente Lex POS desactivado")
    }

    fun sendBarcodeToLexPos(barcode: String): Int {
        val alias = settingsRepo.current.deviceAlias.ifBlank { "Celular" }
        return app.lanSyncServer.broadcastBarcode(barcode, alias)
    }

    fun getAllLocalIps(): List<String> =
        com.lexjunior.lexalerts.network.LanSyncServer.detectAllLocalIpv4s()

    private suspend fun paymentsForRange(range: DateRangeSelection): List<PaymentRecord> {
        val all = paymentRepo.getAllPaymentsSnapshot()
        val bounds = range.resolveBounds(ZoneId.systemDefault()) ?: return all
        return all.filter { it.receivedAtEpochMs >= bounds.first && it.receivedAtEpochMs < bounds.second }
    }

    fun exportClosureCsv(
        range: DateRangeSelection = DateRangeSelection(DateFilterPreset.TODAY),
        onShareIntentReady: (Intent) -> Unit
    ) {
        viewModelScope.launch {
            val payments = paymentsForRange(range)
            val suffix = LocalDate.now().format(DateTimeFormatter.BASIC_ISO_DATE)
            val file = withContext(Dispatchers.IO) {
                PdfClosureWriter.writeCsvToCache(app, payments, suffix)
            }
            val uri = FileProvider.getUriForFile(app, "${app.packageName}.fileprovider", file)
            val shareIntent = Intent(Intent.ACTION_SEND).apply {
                type = "text/csv"
                putExtra(Intent.EXTRA_STREAM, uri)
                putExtra(Intent.EXTRA_SUBJECT, "Reporte Lex Alerts (${range.displayLabel()})")
                addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            }
            onShareIntentReady(Intent.createChooser(shareIntent, "Compartir Excel/CSV"))
        }
    }

    fun exportClosurePdf(
        range: DateRangeSelection = DateRangeSelection(DateFilterPreset.TODAY),
        onShareIntentReady: (Intent) -> Unit
    ) {
        viewModelScope.launch {
            val settings = settingsRepo.current
            val payments = paymentsForRange(range)
            val dateLabel = if (range.preset == DateFilterPreset.TODAY) {
                LocalDate.now().format(DateTimeFormatter.ofPattern("dd 'de' MMMM yyyy", Locale("es", "PE")))
            } else {
                range.displayLabel()
            }
            val profileTitle = if (settings.usageMode == UsageMode.PERSONAL) "Personal" else settings.businessName
            val summary = DailyClosureExporter.buildSummary(profileTitle, dateLabel, payments)
            val suffix = LocalDate.now().format(DateTimeFormatter.BASIC_ISO_DATE)
            val file = withContext(Dispatchers.IO) {
                PdfClosureWriter.writePdfToCache(app, summary, payments, suffix)
            }
            val uri = FileProvider.getUriForFile(app, "${app.packageName}.fileprovider", file)
            val shareIntent = Intent(Intent.ACTION_SEND).apply {
                type = "application/pdf"
                putExtra(Intent.EXTRA_STREAM, uri)
                putExtra(Intent.EXTRA_SUBJECT, "Reporte PDF - Lex Alerts")
                addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            }
            onShareIntentReady(Intent.createChooser(shareIntent, "Compartir Reporte PDF"))
        }
    }

    fun shareClosureWhatsAppText(
        range: DateRangeSelection = DateRangeSelection(DateFilterPreset.TODAY),
        onShareIntentReady: (Intent) -> Unit
    ) {
        viewModelScope.launch {
            val settings = settingsRepo.current
            val payments = paymentsForRange(range)
            val dateLabel = if (range.preset == DateFilterPreset.TODAY) {
                LocalDate.now().format(DateTimeFormatter.ofPattern("dd/MM/yyyy", Locale("es", "PE")))
            } else {
                range.displayLabel()
            }
            val profileTitle = if (settings.usageMode == UsageMode.PERSONAL) "Personal" else settings.businessName
            val summary = DailyClosureExporter.buildSummary(profileTitle, dateLabel, payments)
            val text = DailyClosureExporter.toShareableText(summary, payments)
            val shareIntent = Intent(Intent.ACTION_SEND).apply {
                type = "text/plain"
                putExtra(Intent.EXTRA_TEXT, text)
            }
            onShareIntentReady(Intent.createChooser(shareIntent, "Compartir Resumen"))
        }
    }

    fun getLocalWifiIp(): String = LanSyncServer.detectLocalWifiIpv4() ?: "Sin Wi-Fi activo"

    private data class FilterCriteria(
        val walletFilter: String?,
        val dateRange: DateRangeSelection,
        val sortOrder: PaymentSortOrder,
        val query: String
    )

    private data class BaseSlice(
        val settings: AppSettings,
        val allPayments: List<PaymentRecord>,
        val filteredPayments: List<PaymentRecord>,
        val todayTuple: DailySummaryTuple,
        val criteria: FilterCriteria
    )

    private data class UiExtrasBundle(
        val voices: List<InstalledVoiceOption>,
        val headphones: Boolean,
        val backups: List<AutoBackupEntry>,
        val widgetPinned: Boolean
    )

    private data class TelemetryBundle(
        val health: SystemHealthSnapshot,
        val connectedClients: List<ConnectedLanClient>,
        val pairedDevices: List<PairedDeviceEntity>,
        val clientState: ClientConnectionState,
        val satelliteFeed: List<PaymentRecord>
    )
}
