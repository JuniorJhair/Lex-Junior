package com.lexjunior.lexalerts

import android.content.Intent
import android.graphics.Color as AndroidColor
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.union
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Assessment
import androidx.compose.material.icons.rounded.Devices
import androidx.compose.material.icons.rounded.Home
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarDefaults
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.rememberNavController
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.update.UpdateEvaluation
import com.lexjunior.lexalerts.service.SetupReminderNotifier
import com.lexjunior.lexalerts.ui.LexAlertsViewModel
import com.lexjunior.lexalerts.ui.components.ForcedUpdateBlockingScreen
import com.lexjunior.lexalerts.ui.components.VerifyPinDialog
import com.lexjunior.lexalerts.ui.screens.BusinessOperationsScreen
import com.lexjunior.lexalerts.ui.screens.DonationsScreen
import com.lexjunior.lexalerts.ui.screens.HomeScreen
import com.lexjunior.lexalerts.ui.screens.OnboardingScreen
import com.lexjunior.lexalerts.ui.screens.PersonalSummaryScreen
import com.lexjunior.lexalerts.ui.screens.PrivacyPolicyScreen
import com.lexjunior.lexalerts.ui.screens.SettingsScreen
import com.lexjunior.lexalerts.ui.screens.SettingsSection
import com.lexjunior.lexalerts.ui.theme.LexAlertsTheme
import com.lexjunior.lexalerts.ui.theme.LocalLexColors

object Routes {
    const val ONBOARDING = "onboarding"
    const val MAIN = "main"
    const val DONATIONS = "donations"
    const val PRIVACY = "privacy"
}

class MainActivity : ComponentActivity() {

    private var pendingRouteTarget by mutableStateOf<String?>(null)

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        pendingRouteTarget = intent.getStringExtra(SetupReminderNotifier.EXTRA_TARGET_ROUTE)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        pendingRouteTarget = intent?.getStringExtra(SetupReminderNotifier.EXTRA_TARGET_ROUTE)
        setContent {
            val viewModel: LexAlertsViewModel = viewModel()
            val state by viewModel.uiState.collectAsState()
            val bannerMessage by viewModel.statusBannerMessage.collectAsState()
            val activeQr by viewModel.activePairingQr.collectAsState()

            val navController = rememberNavController()
            val startDestination = if (state.settings.onboardingCompleted) Routes.MAIN else Routes.ONBOARDING
            var selectedTab by remember { mutableIntStateOf(0) }
            var settingsInitialSection by remember { mutableStateOf(SettingsSection.MENU) }
            var onboardingStepHint by remember { mutableIntStateOf(0) }
            var showPinForSettings by remember { mutableStateOf(false) }
            var pendingProtectedExport by remember { mutableStateOf<(() -> Unit)?>(null) }

            fun runProtectedExport(action: () -> Unit) {
                if (state.settings.requirePinForExports && state.settings.hasOwnerPin) {
                    pendingProtectedExport = action
                } else {
                    action()
                }
            }

            val lifecycleOwner = LocalLifecycleOwner.current
            DisposableEffect(lifecycleOwner) {
                val observer = LifecycleEventObserver { _, event ->
                    if (event == Lifecycle.Event.ON_RESUME) {
                        viewModel.refreshSystemHealth()
                    }
                }
                lifecycleOwner.lifecycle.addObserver(observer)
                onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
            }

            LaunchedEffect(pendingRouteTarget) {
                when (pendingRouteTarget) {
                    SetupReminderNotifier.ROUTE_ONBOARDING_SETUP -> {
                        val listenerOk = state.health?.notificationListenerGranted == true
                        onboardingStepHint = if (listenerOk) 2 else 1
                        navController.navigate(Routes.ONBOARDING) {
                            launchSingleTop = true
                        }
                        pendingRouteTarget = null
                    }
                    SetupReminderNotifier.ROUTE_SETTINGS_HEALTH -> {
                        settingsInitialSection = SettingsSection.HEALTH_OEM
                        selectedTab = 2
                        navController.navigate(Routes.MAIN) {
                            popUpTo(Routes.MAIN) { inclusive = false }
                            launchSingleTop = true
                        }
                        pendingRouteTarget = null
                    }
                }
            }

            LexAlertsTheme(themeMode = state.settings.themeMode) {
                val isDarkTheme = LocalLexColors.current.isDarkSurface
                DisposableEffect(isDarkTheme) {
                    enableEdgeToEdge(
                        statusBarStyle = if (isDarkTheme) {
                            SystemBarStyle.dark(AndroidColor.TRANSPARENT)
                        } else {
                            SystemBarStyle.light(AndroidColor.TRANSPARENT, AndroidColor.TRANSPARENT)
                        },
                        navigationBarStyle = if (isDarkTheme) {
                            SystemBarStyle.dark(AndroidColor.TRANSPARENT)
                        } else {
                            SystemBarStyle.light(
                                AndroidColor.TRANSPARENT,
                                AndroidColor.argb(0x80, 0x1B, 0x1B, 0x1B)
                            )
                        }
                    )
                    onDispose {}
                }

                val forcedUpdate = if (state.updateState.supportsInAppUpdate) {
                    state.updateState.evaluation as? UpdateEvaluation.ForcedUpdateRequired
                } else {
                    null
                }

                if (forcedUpdate != null) {
                    ForcedUpdateBlockingScreen(
                        forcedUpdate = forcedUpdate,
                        updateState = state.updateState,
                        onCheckAgain = { viewModel.checkForUpdates(manual = true) },
                        onDownloadAndInstall = {
                            viewModel.downloadAndInstallUpdate { intent ->
                                runCatching { startActivity(intent) }
                            }
                        },
                        onInstallReadyApk = { filePath ->
                            viewModel.installReadyApk(filePath) { intent ->
                                runCatching { startActivity(intent) }
                            }
                        },
                        onOpenUnknownSourcesSettings = {
                            viewModel.openUnknownSourcesPermission { intent ->
                                runCatching { startActivity(intent) }
                            }
                        }
                    )
                } else {
                    NavHost(
                        navController = navController,
                        startDestination = startDestination
                    ) {
                    composable(Routes.ONBOARDING) {
                        OnboardingScreen(
                            state = state,
                            onSelectUsageMode = viewModel::setUsageMode,
                            onToggleHeadphonesOnly = viewModel::toggleHeadphonesOnly,
                            onToggleEphemeralOnly = viewModel::toggleEphemeralAlertOnly,
                            onAcceptDisclosure = viewModel::acceptDisclosureAndStartOnboarding,
                            onSaveBusinessName = viewModel::setBusinessAndAlias,
                            onRefreshHealth = viewModel::refreshSystemHealth,
                            onTestVoice = viewModel::testVoiceAnnouncement,
                            onFinish = {
                                onboardingStepHint = 0
                                viewModel.completeOnboarding()
                                if (navController.previousBackStackEntry != null) {
                                    navController.popBackStack()
                                } else {
                                    navController.navigate(Routes.MAIN) {
                                        popUpTo(Routes.ONBOARDING) { inclusive = true }
                                    }
                                }
                            },
                            onOpenLanPairingInstead = {
                                onboardingStepHint = 0
                                viewModel.setUsageMode(UsageMode.BUSINESS)
                                viewModel.completeOnboarding()
                                selectedTab = 1
                                if (navController.previousBackStackEntry != null) {
                                    navController.popBackStack()
                                } else {
                                    navController.navigate(Routes.MAIN) {
                                        popUpTo(Routes.ONBOARDING) { inclusive = true }
                                    }
                                }
                            },
                            initialStep = onboardingStepHint,
                            allowCancel = state.settings.onboardingCompleted,
                            onCancel = {
                                onboardingStepHint = 0
                                navController.popBackStack()
                            }
                        )
                    }

                    composable(Routes.MAIN) {
                        val isPersonal = state.settings.usageMode == UsageMode.PERSONAL
                        val isSatellite = !isPersonal && state.settings.deviceRole == DeviceRole.SATELLITE

                        MainTabScaffold(
                            selectedTab = selectedTab,
                            isPersonal = isPersonal,
                            showBottomBar = !isSatellite,
                            onSelectTab = { nextTab ->
                                if (nextTab == 2 &&
                                    state.settings.requirePinForSettings &&
                                    state.settings.hasOwnerPin
                                ) {
                                    showPinForSettings = true
                                } else {
                                    if (nextTab == 1) {
                                        viewModel.refreshLocalIpOnPairingQr()
                                    }
                                    selectedTab = nextTab
                                }
                            }
                        ) { modifier ->
                            Box(modifier = modifier) {
                                when (selectedTab) {
                                    0 -> HomeScreen(
                                        state = state,
                                        bannerMessage = bannerMessage,
                                        onClearBanner = viewModel::clearBanner,
                                        onToggleMonitor = viewModel::toggleMonitor,
                                        onFinishForToday = viewModel::finishMonitorForToday,
                                        onToggleVoice = viewModel::toggleVoice,
                                        onToggleTempMuteOneHour = viewModel::toggleTempMuteOneHour,
                                        onToggleHeadphonesOnly = viewModel::toggleHeadphonesOnly,
                                        onToggleHideTotals = viewModel::toggleHideTotals,
                                        onVerifyPin = viewModel::verifyPinWithThrottle,
                                        onVerifySecurityAnswer = viewModel::verifySecurityAnswerWithThrottle,
                                        onResetPinAfterRecovery = viewModel::resetPinAfterRecovery,
                                        onSelectWalletFilter = viewModel::setWalletFilter,
                                        onSelectDateRange = viewModel::setDateRange,
                                        onSelectSortOrder = viewModel::setSortOrder,
                                        onSearchChange = viewModel::setSearchQuery,
                                        onTestVoice = viewModel::testVoiceAnnouncement,
                                        onSaveManualSale = viewModel::recordManualCashSale,
                                        onDeletePayment = viewModel::deletePayment,
                                        onExportPdf = {
                                            runProtectedExport {
                                                viewModel.exportClosurePdf { intent -> startActivity(intent) }
                                            }
                                        },
                                        onPinWidget = viewModel::requestPinWidgetFromUi,
                                        onDismissWidgetBanner = viewModel::dismissWidgetBanner,
                                        onOpenSummary = {
                                            if (!isPersonal) viewModel.refreshLocalIpOnPairingQr()
                                            selectedTab = 1
                                        },
                                        onSwitchBackToPrincipal = viewModel::switchBackToPrincipal,
                                        onOpenModeSettings = {
                                            settingsInitialSection = SettingsSection.PROFILE_MODE
                                            selectedTab = 2
                                        },
                                        onDownloadAndInstallUpdate = {
                                            viewModel.downloadAndInstallUpdate { intent ->
                                                runCatching { startActivity(intent) }
                                            }
                                        },
                                        onInstallReadyApk = { filePath ->
                                            viewModel.installReadyApk(filePath) { intent ->
                                                runCatching { startActivity(intent) }
                                            }
                                        },
                                        onOpenUnknownSourcesSettings = {
                                            viewModel.openUnknownSourcesPermission { intent ->
                                                runCatching { startActivity(intent) }
                                            }
                                        },
                                        onDismissUpdateBanner = viewModel::dismissUpdateBanner
                                    )

                                    1 -> if (isPersonal) {
                                        PersonalSummaryScreen(
                                            state = state,
                                            activePairingQr = activeQr,
                                            allLocalIps = viewModel.getAllLocalIps(),
                                            onExportPdf = { range ->
                                                runProtectedExport {
                                                    viewModel.exportClosurePdf(range) { intent -> startActivity(intent) }
                                                }
                                            },
                                            onExportCsv = { range ->
                                                runProtectedExport {
                                                    viewModel.exportClosureCsv(range) { intent -> startActivity(intent) }
                                                }
                                            },
                                            onShareWhatsApp = { range ->
                                                runProtectedExport {
                                                    viewModel.shareClosureWhatsAppText(range) { intent -> startActivity(intent) }
                                                }
                                            },
                                            onTogglePersonalLexPos = viewModel::togglePersonalLexPosBridge,
                                            onGenerateLexPosQr = { viewModel.generateLanPairingQr(com.lexjunior.lexalerts.domain.model.DeviceRole.LEX_POS) },
                                            onSetPcVoiceMode = viewModel::setPcVoiceMode,
                                            onSendBarcodeToPc = viewModel::sendBarcodeToLexPos,
                                            onRevokeDevice = viewModel::revokePairedDevice
                                        )
                                    } else {
                                        BusinessOperationsScreen(
                                            state = state,
                                            activePairingQr = activeQr,
                                            localIp = viewModel.getLocalWifiIp(),
                                            allLocalIps = viewModel.getAllLocalIps(),
                                            onExportPdf = { range ->
                                                runProtectedExport {
                                                    viewModel.exportClosurePdf(range) { intent -> startActivity(intent) }
                                                }
                                            },
                                            onExportCsv = { range ->
                                                runProtectedExport {
                                                    viewModel.exportClosureCsv(range) { intent -> startActivity(intent) }
                                                }
                                            },
                                            onShareWhatsApp = { range ->
                                                runProtectedExport {
                                                    viewModel.shareClosureWhatsAppText(range) { intent -> startActivity(intent) }
                                                }
                                            },
                                            onGenerateQr = viewModel::generateLanPairingQr,
                                            onSetPcVoiceMode = viewModel::setPcVoiceMode,
                                            onSendBarcodeToPc = viewModel::sendBarcodeToLexPos,
                                            onPairWithPrincipal = viewModel::pairWithPrincipalManuallyOrQr,
                                            onSwitchBackToPrincipal = viewModel::switchBackToPrincipal,
                                            onRevokeDevice = viewModel::revokePairedDevice
                                        )
                                    }

                                    else -> SettingsScreen(
                                        state = state,
                                        initialSection = settingsInitialSection,
                                        onConsumeInitialSection = { settingsInitialSection = SettingsSection.MENU },
                                        onSetUsageMode = viewModel::setUsageMode,
                                        onSaveBusinessAndAlias = viewModel::setBusinessAndAlias,
                                        onToggleWallet = viewModel::toggleWalletEnabled,
                                        onToggleVoice = viewModel::toggleVoice,
                                        onToggleChime = viewModel::toggleChime,
                                        onSetVoiceProfile = viewModel::setVoiceProfile,
                                        onPreviewVoice = viewModel::previewSpecificVoice,
                                        onSetVoiceStyle = viewModel::setVoiceStyle,
                                        onToggleAnnounceYapeSecurityCode = viewModel::toggleAnnounceYapeSecurityCode,
                                        onSetSpeechRate = viewModel::setSpeechRate,
                                        onToggleSmartVolume = viewModel::toggleSmartVolume,
                                        onSetVoiceBoostLevel = viewModel::setVoiceBoostLevel,
                                        onToggleProtectHeadphonesFromBoost = viewModel::toggleProtectHeadphonesFromBoost,
                                        onToggleClearMarketChime = viewModel::toggleClearMarketChime,
                                        onToggleHeadphonesOnly = viewModel::toggleHeadphonesOnly,
                                        onToggleEphemeralOnly = viewModel::toggleEphemeralAlertOnly,
                                        onTestVoice = viewModel::testVoiceAnnouncement,
                                        onToggleHideTotals = viewModel::toggleHideTotals,
                                        onSavePin = { pin, q, a -> viewModel.saveOwnerPin(pin, q, a) },
                                        onRemovePin = viewModel::removeOwnerPin,
                                        onTogglePinForSettings = viewModel::togglePinForSettings,
                                        onTogglePinForExports = viewModel::togglePinForExports,
                                        onToggleAutoDismiss = viewModel::toggleAutoDismiss,
                                        onUpdateSchedule = viewModel::updateSchedule,
                                        onToggleScheduleDay = viewModel::toggleScheduleDay,
                                        onSetRetention = viewModel::setRetention,
                                        onSetTheme = viewModel::setThemeMode,
                                        onExportCsv = {
                                            runProtectedExport {
                                                viewModel.exportClosureCsv { intent -> startActivity(intent) }
                                            }
                                        },
                                        onExportPdf = {
                                            runProtectedExport {
                                                viewModel.exportClosurePdf { intent -> startActivity(intent) }
                                            }
                                        },
                                        onShareWhatsApp = {
                                            runProtectedExport {
                                                viewModel.shareClosureWhatsAppText { intent -> startActivity(intent) }
                                            }
                                        },
                                        onCreateAutoBackupNow = viewModel::createImmediateAutoBackup,
                                        onRestoreAutoBackup = viewModel::restoreAutoBackup,
                                        onExportBackupUri = viewModel::exportBackupToUri,
                                        onReadBackupUri = viewModel::readBackupPayloadFromUri,
                                        onRestoreRawBackup = viewModel::restoreBackupPayload,
                                        onClearHistory = viewModel::clearAllPayments,
                                        onPinWidget = viewModel::requestPinWidgetFromUi,
                                        onRepeatOnboarding = { navController.navigate(Routes.ONBOARDING) },
                                        onOpenDonations = { navController.navigate(Routes.DONATIONS) },
                                        onOpenPrivacy = { navController.navigate(Routes.PRIVACY) },
                                        onCheckForUpdates = { viewModel.checkForUpdates(manual = true) },
                                        onDownloadAndInstallUpdate = {
                                            viewModel.downloadAndInstallUpdate { intent ->
                                                runCatching { startActivity(intent) }
                                            }
                                        },
                                        onInstallReadyApk = { filePath ->
                                            viewModel.installReadyApk(filePath) { intent ->
                                                runCatching { startActivity(intent) }
                                            }
                                        },
                                        onOpenUnknownSourcesSettings = {
                                            viewModel.openUnknownSourcesPermission { intent ->
                                                runCatching { startActivity(intent) }
                                            }
                                        }
                                    )
                                }
                            }
                        }

                        if (showPinForSettings) {
                            VerifyPinDialog(
                                title = "Ajustes Protegidos",
                                subtitle = "Ingresa tu PIN de privacidad para entrar a Ajustes.",
                                securityQuestion = state.settings.securityQuestion,
                                onDismiss = { showPinForSettings = false },
                                onVerify = viewModel::verifyPinWithThrottle,
                                onVerifySecurityAnswer = viewModel::verifySecurityAnswerWithThrottle,
                                onResetPinAfterRecovery = viewModel::resetPinAfterRecovery,
                                onSuccess = {
                                    showPinForSettings = false
                                    selectedTab = 2
                                }
                            )
                        }

                        if (pendingProtectedExport != null) {
                            VerifyPinDialog(
                                title = "Exportación Protegida",
                                subtitle = "Ingresa tu PIN de privacidad para exportar el reporte.",
                                securityQuestion = state.settings.securityQuestion,
                                onDismiss = { pendingProtectedExport = null },
                                onVerify = viewModel::verifyPinWithThrottle,
                                onVerifySecurityAnswer = viewModel::verifySecurityAnswerWithThrottle,
                                onResetPinAfterRecovery = viewModel::resetPinAfterRecovery,
                                onSuccess = {
                                    val action = pendingProtectedExport
                                    pendingProtectedExport = null
                                    action?.invoke()
                                }
                            )
                        }
                    }

                    composable(Routes.DONATIONS) {
                        DonationsScreen(
                            directDonationPhone = state.settings.directDonationPhone,
                            directDonationOwner = state.settings.directDonationOwner,
                            onBack = { navController.popBackStack() }
                        )
                    }

                    composable(Routes.PRIVACY) {
                        PrivacyPolicyScreen(onBack = { navController.popBackStack() })
                    }
                    }
                }
            }
        }
    }
}

@Composable
private fun MainTabScaffold(
    selectedTab: Int,
    isPersonal: Boolean,
    showBottomBar: Boolean,
    onSelectTab: (Int) -> Unit,
    content: @Composable (Modifier) -> Unit
) {
    val lexColors = LocalLexColors.current
    val navColors = NavigationBarItemDefaults.colors(
        selectedIconColor = MaterialTheme.colorScheme.primary,
        selectedTextColor = MaterialTheme.colorScheme.primary,
        indicatorColor = lexColors.chipSelectedBg,
        unselectedIconColor = lexColors.mutedText,
        unselectedTextColor = lexColors.mutedText
    )

    Scaffold(
        contentWindowInsets = WindowInsets.systemBars.union(WindowInsets.displayCutout),
        bottomBar = {
            if (showBottomBar) {
                NavigationBar(
                    containerColor = MaterialTheme.colorScheme.surface,
                    windowInsets = NavigationBarDefaults.windowInsets.union(
                        WindowInsets.displayCutout.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom)
                    )
                ) {
                    NavigationBarItem(
                        selected = selectedTab == 0,
                        onClick = { onSelectTab(0) },
                        icon = { Icon(Icons.Rounded.Home, contentDescription = null) },
                        label = { Text("Inicio") },
                        colors = navColors
                    )
                    NavigationBarItem(
                        selected = selectedTab == 1,
                        onClick = { onSelectTab(1) },
                        icon = {
                            Icon(
                                if (isPersonal) Icons.Rounded.Assessment else Icons.Rounded.Devices,
                                contentDescription = null
                            )
                        },
                        label = { Text(if (isPersonal) "Resumen" else "Cierre y Wi-Fi") },
                        colors = navColors
                    )
                    NavigationBarItem(
                        selected = selectedTab == 2,
                        onClick = { onSelectTab(2) },
                        icon = { Icon(Icons.Rounded.Settings, contentDescription = null) },
                        label = { Text("Ajustes") },
                        colors = navColors
                    )
                }
            }
        }
    ) { padding ->
        content(
            Modifier
                .fillMaxSize()
                .padding(padding)
                .consumeWindowInsets(padding)
        )
    }
}
