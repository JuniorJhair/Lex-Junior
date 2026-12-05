package com.lexjunior.lexalerts.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.VolumeOff
import androidx.compose.material.icons.automirrored.rounded.VolumeUp
import androidx.compose.material.icons.rounded.AccountBalanceWallet
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Assessment
import androidx.compose.material.icons.rounded.AttachMoney
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.Headphones
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.NotificationsOff
import androidx.compose.material.icons.rounded.PictureAsPdf
import androidx.compose.material.icons.rounded.PowerSettingsNew
import androidx.compose.material.icons.rounded.RecordVoiceOver
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.Snooze
import androidx.compose.material.icons.rounded.SwapVert
import androidx.compose.material.icons.rounded.SystemUpdate
import androidx.compose.material.icons.rounded.Visibility
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.material.icons.rounded.WarningAmber
import androidx.compose.material.icons.rounded.Widgets
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FloatingActionButton
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.lexjunior.lexalerts.data.preferences.PinVerifyResult
import com.lexjunior.lexalerts.domain.model.DateFilterPreset
import com.lexjunior.lexalerts.domain.model.DateRangeSelection
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.PaymentSortOrder
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.schedule.ScheduleEvaluator
import com.lexjunior.lexalerts.domain.update.UpdateEvaluation
import com.lexjunior.lexalerts.network.ClientConnectionState
import com.lexjunior.lexalerts.service.OEMStabilityHelper
import com.lexjunior.lexalerts.ui.DashboardUiState
import com.lexjunior.lexalerts.ui.components.DateRangeFilterButton
import com.lexjunior.lexalerts.ui.components.LexAlertsBrandLogo
import com.lexjunior.lexalerts.ui.components.LexCard
import com.lexjunior.lexalerts.ui.components.ManualSaleDialog
import com.lexjunior.lexalerts.ui.components.VerifyPinDialog
import com.lexjunior.lexalerts.ui.components.WalletAppIconBadge
import com.lexjunior.lexalerts.ui.theme.LocalLexColors
import com.lexjunior.lexalerts.update.UpdateInstallProgress
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

@Composable
fun HomeScreen(
    state: DashboardUiState,
    bannerMessage: String?,
    onClearBanner: () -> Unit,
    onToggleMonitor: (Boolean) -> Unit,
    onFinishForToday: () -> Unit,
    onToggleVoice: (Boolean) -> Unit,
    onToggleTempMuteOneHour: () -> Unit,
    onToggleHeadphonesOnly: (Boolean) -> Unit,
    onToggleHideTotals: (Boolean) -> Unit,
    onVerifyPin: (String) -> PinVerifyResult,
    onVerifySecurityAnswer: (String) -> PinVerifyResult,
    onResetPinAfterRecovery: (String?) -> Boolean,
    onSelectWalletFilter: (String?) -> Unit,
    onSelectDateRange: (DateRangeSelection) -> Unit,
    onSelectSortOrder: (PaymentSortOrder) -> Unit,
    onSearchChange: (String) -> Unit,
    onTestVoice: () -> Unit,
    onSaveManualSale: (String, String, String) -> Unit,
    onDeletePayment: (Long) -> Unit,
    onExportPdf: () -> Unit,
    onPinWidget: () -> Unit,
    onDismissWidgetBanner: () -> Unit,
    onOpenSummary: () -> Unit,
    onSwitchBackToPrincipal: () -> Unit,
    onOpenModeSettings: () -> Unit,
    onDownloadAndInstallUpdate: () -> Unit,
    onInstallReadyApk: (String) -> Unit,
    onOpenUnknownSourcesSettings: () -> Unit,
    onDismissUpdateBanner: () -> Unit
) {
    val context = LocalContext.current
    val lexColors = LocalLexColors.current
    val snackbarHostState = remember { SnackbarHostState() }

    var showManualDialog by remember { mutableStateOf(false) }
    var showPinForTotals by remember { mutableStateOf(false) }
    var paymentToDelete by remember { mutableStateOf<PaymentRecord?>(null) }
    var selectedPaymentDetail by remember { mutableStateOf<PaymentRecord?>(null) }

    LaunchedEffect(bannerMessage) {
        if (!bannerMessage.isNullOrBlank()) {
            snackbarHostState.showSnackbar(bannerMessage)
            onClearBanner()
        }
    }

    val isPersonal = state.settings.usageMode == UsageMode.PERSONAL
    val isSatellite = !isPersonal && state.settings.deviceRole == DeviceRole.SATELLITE

    if (isSatellite) {
        SatelliteHudContent(
            state = state,
            snackbarHostState = snackbarHostState,
            onToggleMonitor = onToggleMonitor,
            onFinishForToday = onFinishForToday,
            onToggleVoice = onToggleVoice,
            onTestVoice = onTestVoice,
            onSwitchBackToPrincipal = onSwitchBackToPrincipal
        )
        return
    }

    Scaffold(
        snackbarHost = { SnackbarHost(snackbarHostState) },
        floatingActionButton = {
            if (!isPersonal) {
                FloatingActionButton(
                    onClick = { showManualDialog = true },
                    containerColor = MaterialTheme.colorScheme.primary,
                    contentColor = MaterialTheme.colorScheme.onPrimary,
                    shape = RoundedCornerShape(16.dp)
                ) {
                    Icon(Icons.Rounded.Add, contentDescription = "Registrar efectivo")
                }
            }
        }
    ) { padding ->
        LazyColumn(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .imePadding(),
            contentPadding = PaddingValues(horizontal = 16.dp, vertical = 14.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            item {
                TopHeaderBar(
                    state = state,
                    onModeBadgeClick = onOpenModeSettings
                )
            }

            item {
                MonitorHeroCard(
                    state = state,
                    isPersonal = isPersonal,
                    onToggleMonitor = onToggleMonitor,
                    onFinishForToday = onFinishForToday,
                    onToggleVoice = onToggleVoice,
                    onToggleTempMuteOneHour = onToggleTempMuteOneHour,
                    onToggleHeadphonesOnly = onToggleHeadphonesOnly,
                    onTestVoice = onTestVoice
                )
            }

            if ((isPersonal || state.settings.deviceRole == DeviceRole.PRINCIPAL) &&
                state.health?.notificationListenerGranted == false
            ) {
                item {
                    Surface(
                        color = lexColors.warningSoft,
                        shape = RoundedCornerShape(14.dp),
                        border = BorderStroke(1.dp, lexColors.warning.copy(alpha = 0.3f)),
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable { OEMStabilityHelper.openNotificationListenerSettings(context) }
                    ) {
                        Row(
                            modifier = Modifier.padding(14.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(Icons.Rounded.WarningAmber, contentDescription = null, tint = lexColors.warning)
                            Spacer(Modifier.width(10.dp))
                            Column(Modifier.weight(1f)) {
                                Text("Permiso de notificaciones pendiente", fontWeight = FontWeight.Bold)
                                Text(
                                    "Toca aquí para habilitar las alertas automáticas.",
                                    style = MaterialTheme.typography.bodyMedium,
                                    color = lexColors.mutedText
                                )
                            }
                        }
                    }
                }
            }

            if (state.updateState.supportsInAppUpdate) {
                val u = state.updateState
                val eval = u.evaluation
                val showUpdateBanner = when (eval) {
                    is UpdateEvaluation.ForcedUpdateRequired -> true
                    is UpdateEvaluation.OptionalUpdate ->
                        eval.latestVersionCode > u.bannerDismissedForVersion ||
                            u.installProgress !is UpdateInstallProgress.Idle
                    UpdateEvaluation.UpToDate -> false
                }
                if (showUpdateBanner) {
                    val versionLabel = when (eval) {
                        is UpdateEvaluation.OptionalUpdate -> eval.latestVersionName
                        is UpdateEvaluation.ForcedUpdateRequired -> eval.latestVersionName
                        UpdateEvaluation.UpToDate -> ""
                    }
                    val notes = when (eval) {
                        is UpdateEvaluation.OptionalUpdate -> eval.releaseNotes
                        is UpdateEvaluation.ForcedUpdateRequired -> eval.releaseNotes
                        UpdateEvaluation.UpToDate -> ""
                    }
                    val progress = u.installProgress
                    item {
                        Surface(
                            color = lexColors.emeraldSoft,
                            shape = RoundedCornerShape(14.dp),
                            border = BorderStroke(1.dp, lexColors.emerald.copy(alpha = 0.35f)),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Column(
                                modifier = Modifier.padding(14.dp),
                                verticalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Icon(
                                        imageVector = Icons.Rounded.SystemUpdate,
                                        contentDescription = null,
                                        tint = lexColors.emerald
                                    )
                                    Spacer(Modifier.width(10.dp))
                                    Column(Modifier.weight(1f)) {
                                        Text(
                                            text = "Actualización v$versionLabel disponible",
                                            fontWeight = FontWeight.Bold
                                        )
                                        if (notes.isNotBlank()) {
                                            Text(
                                                text = notes,
                                                style = MaterialTheme.typography.bodyMedium,
                                                color = lexColors.mutedText,
                                                maxLines = 3,
                                                overflow = TextOverflow.Ellipsis
                                            )
                                        }
                                    }
                                }
                                when (progress) {
                                    is UpdateInstallProgress.Downloading -> {
                                        LinearProgressIndicator(
                                            progress = { (progress.percent / 100f).coerceIn(0f, 1f) },
                                            modifier = Modifier.fillMaxWidth()
                                        )
                                        Text(
                                            text = "Descargando ${progress.percent}%...",
                                            style = MaterialTheme.typography.bodyMedium,
                                            color = lexColors.mutedText
                                        )
                                    }
                                    UpdateInstallProgress.VerifyingIntegrity -> {
                                        LinearProgressIndicator(modifier = Modifier.fillMaxWidth())
                                        Text(
                                            text = "Verificando SHA-256...",
                                            style = MaterialTheme.typography.bodyMedium,
                                            color = lexColors.mutedText
                                        )
                                    }
                                    else -> Unit
                                }
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    when (progress) {
                                        is UpdateInstallProgress.ReadyToInstall -> {
                                            Button(
                                                onClick = { onInstallReadyApk(progress.filePath) },
                                                shape = RoundedCornerShape(10.dp)
                                            ) { Text("Instalar ahora") }
                                        }
                                        is UpdateInstallProgress.PermissionRequired -> {
                                            Button(
                                                onClick = onOpenUnknownSourcesSettings,
                                                shape = RoundedCornerShape(10.dp)
                                            ) { Text("Activar permiso") }
                                        }
                                        else -> {
                                            Button(
                                                onClick = onDownloadAndInstallUpdate,
                                                enabled = progress !is UpdateInstallProgress.Downloading &&
                                                    progress !is UpdateInstallProgress.VerifyingIntegrity,
                                                shape = RoundedCornerShape(10.dp)
                                            ) { Text("Actualizar ahora") }
                                        }
                                    }
                                    if (eval is UpdateEvaluation.OptionalUpdate &&
                                        progress is UpdateInstallProgress.Idle
                                    ) {
                                        TextButton(onClick = onDismissUpdateBanner) {
                                            Text("Más tarde")
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (isPersonal && state.settings.ephemeralAlertOnly) {
                item {
                    LexCard {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(Icons.Rounded.NotificationsOff, contentDescription = null, tint = MaterialTheme.colorScheme.primary)
                            Spacer(Modifier.width(10.dp))
                            Column {
                                Text("Modo Solo Alerta Activo", fontWeight = FontWeight.SemiBold)
                                Text(
                                    "Los pagos se anuncian por voz al instante y no se guardan en este teléfono.",
                                    style = MaterialTheme.typography.bodyMedium,
                                    color = lexColors.mutedText
                                )
                            }
                        }
                    }
                }
                item { Spacer(Modifier.height(16.dp)) }
                return@LazyColumn
            }

            item {
                KpiRow(
                    state = state,
                    isPersonal = isPersonal,
                    onToggleEye = {
                        if (state.settings.hideTotals &&
                            state.settings.requirePinToRevealTotals &&
                            state.settings.hasOwnerPin
                        ) {
                            showPinForTotals = true
                        } else {
                            onToggleHideTotals(!state.settings.hideTotals)
                        }
                    },
                    onExportPdf = onExportPdf
                )
            }

            if (!state.hasPinnedWidget && !state.settings.widgetBannerDismissed && state.canPinWidget) {
                item {
                    WidgetPinPromoCard(
                        onPinWidget = onPinWidget,
                        onDismiss = onDismissWidgetBanner
                    )
                }
            }

            item {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column {
                            Text(
                                if (isPersonal) "Cobros Recibidos" else "Movimientos Recientes",
                                style = MaterialTheme.typography.titleMedium
                            )
                            Text(
                                "${state.filteredPayments.size} registros",
                                style = MaterialTheme.typography.labelMedium,
                                color = lexColors.mutedText
                            )
                        }
                        Surface(
                            color = lexColors.chipSelectedBg,
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier.clickable(onClick = onOpenSummary)
                        ) {
                            Row(
                                modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(4.dp)
                            ) {
                                Icon(
                                    imageVector = Icons.Rounded.Assessment,
                                    contentDescription = null,
                                    tint = lexColors.chipSelectedText,
                                    modifier = Modifier.size(15.dp)
                                )
                                Text(
                                    text = if (isPersonal) "Resumen" else "Cierre",
                                    style = MaterialTheme.typography.labelLarge,
                                    color = lexColors.chipSelectedText
                                )
                            }
                        }
                    }

                    CompactSearchBar(
                        query = state.searchQuery,
                        onQueryChange = onSearchChange
                    )

                    val filterWallets = remember(isPersonal) {
                        if (isPersonal) {
                            WalletProvider.monitorableWallets
                        } else {
                            WalletProvider.monitorableWallets + WalletProvider.MANUAL_CASH
                        }
                    }
                    CompactMovementFiltersRow(
                        selectedWalletId = state.selectedWalletFilter,
                        wallets = filterWallets,
                        onSelectWallet = onSelectWalletFilter,
                        dateRange = state.dateRange,
                        onSelectDateRange = onSelectDateRange,
                        sortOrder = state.sortOrder,
                        onSelectSortOrder = onSelectSortOrder
                    )
                }
            }

            if (state.filteredPayments.isEmpty()) {
                val hasActiveFilters = state.selectedWalletFilter != null ||
                    state.dateRange.preset != DateFilterPreset.ALL ||
                    state.searchQuery.isNotBlank()
                item {
                    LexCard {
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(vertical = 18.dp),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Surface(
                                shape = CircleShape,
                                color = lexColors.chipSelectedBg,
                                modifier = Modifier.size(52.dp)
                            ) {
                                Icon(
                                    Icons.Rounded.RecordVoiceOver,
                                    contentDescription = null,
                                    tint = MaterialTheme.colorScheme.primary,
                                    modifier = Modifier.padding(12.dp)
                                )
                            }
                            Text(
                                if (hasActiveFilters) "Sin resultados para este filtro" else "Sin movimientos registrados",
                                fontWeight = FontWeight.SemiBold
                            )
                            Text(
                                if (hasActiveFilters) {
                                    "Prueba cambiando la billetera, el rango de fechas o la búsqueda."
                                } else {
                                    "Cuando recibas un pago digital por Yape, Plin, Lemon Cash u otra billetera activa, sonará y aparecerá aquí."
                                },
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText
                            )
                            if (hasActiveFilters) {
                                OutlinedButton(
                                    onClick = {
                                        onSelectWalletFilter(null)
                                        onSelectDateRange(DateRangeSelection(DateFilterPreset.ALL))
                                        onSearchChange("")
                                    },
                                    shape = RoundedCornerShape(12.dp)
                                ) {
                                    Text("Limpiar filtros")
                                }
                            } else {
                                OutlinedButton(
                                    onClick = onTestVoice,
                                    shape = RoundedCornerShape(12.dp)
                                ) {
                                    Text("Simular Alerta de Prueba (sin sumar a caja)")
                                }
                            }
                        }
                    }
                }
                if (state.allPayments.isEmpty()) {
                    item {
                        LexCard {
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Text("Ejemplo visual de cómo verás un cobro", style = MaterialTheme.typography.labelLarge, color = lexColors.mutedText)
                                Surface(color = lexColors.chipSelectedBg, shape = RoundedCornerShape(6.dp)) {
                                    Text(
                                        "EJEMPLO",
                                        style = MaterialTheme.typography.labelMedium,
                                        color = lexColors.chipSelectedText,
                                        modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                                    )
                                }
                            }
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Column(Modifier.weight(1f)) {
                                    Text("Junior Pac", fontWeight = FontWeight.SemiBold)
                                    Text("Yape • Cód. 482 • No suma en caja", style = MaterialTheme.typography.bodyMedium, color = lexColors.mutedText)
                                }
                                Text("S/ 15.50", fontWeight = FontWeight.Bold, color = lexColors.mutedText)
                            }
                        }
                    }
                }
            } else {
                val zone = ZoneId.systemDefault()
                val grouped = state.filteredPayments.groupBy { payment ->
                    Instant.ofEpochMilli(payment.receivedAtEpochMs).atZone(zone).toLocalDate()
                }
                val today = LocalDate.now(zone)
                val yesterday = today.minusDays(1)
                val dayHeaderFormatter = DateTimeFormatter.ofPattern("EEEE, d 'de' MMMM", Locale("es", "PE"))

                grouped.forEach { (date, dayPayments) ->
                    val label = when (date) {
                        today -> "HOY"
                        yesterday -> "AYER"
                        else -> date.format(dayHeaderFormatter).uppercase(Locale("es", "PE"))
                    }
                    item(key = "hdr_$date") {
                        Text(
                            text = label,
                            style = MaterialTheme.typography.labelLarge,
                            color = lexColors.mutedText,
                            modifier = Modifier.padding(top = 4.dp)
                        )
                    }
                    items(items = dayPayments, key = { it.id }) { payment ->
                        PaymentRowCard(
                            payment = payment,
                            showDeviceAlias = !isPersonal,
                            onClick = { selectedPaymentDetail = payment },
                            onDeleteClick = { paymentToDelete = payment }
                        )
                    }
                }
            }

            item { Spacer(Modifier.height(72.dp)) }
        }
    }

    if (showManualDialog) {
        ManualSaleDialog(
            onDismiss = { showManualDialog = false },
            onSave = onSaveManualSale
        )
    }

    if (showPinForTotals) {
        VerifyPinDialog(
            title = "Ver Total Recibido",
            subtitle = "Ingresa tu PIN de privacidad para mostrar los montos.",
            securityQuestion = state.settings.securityQuestion,
            onDismiss = { showPinForTotals = false },
            onVerify = onVerifyPin,
            onVerifySecurityAnswer = onVerifySecurityAnswer,
            onResetPinAfterRecovery = onResetPinAfterRecovery,
            onSuccess = {
                showPinForTotals = false
                onToggleHideTotals(false)
            }
        )
    }

    if (paymentToDelete != null) {
        val target = paymentToDelete!!
        AlertDialog(
            onDismissRequest = { paymentToDelete = null },
            title = { Text("Eliminar registro") },
            text = { Text("¿Eliminar el movimiento de ${target.senderName} (${target.formattedAmount})?") },
            confirmButton = {
                Button(onClick = {
                    onDeletePayment(target.id)
                    paymentToDelete = null
                }) { Text("Eliminar") }
            },
            dismissButton = {
                TextButton(onClick = { paymentToDelete = null }) { Text("Cancelar") }
            }
        )
    }

    if (selectedPaymentDetail != null) {
        val detailItem = selectedPaymentDetail!!
        val timeFmt = remember { DateTimeFormatter.ofPattern("dd/MM/yyyy hh:mm:ss a", Locale("es", "PE")) }
        val fullTime = Instant.ofEpochMilli(detailItem.receivedAtEpochMs)
            .atZone(ZoneId.systemDefault())
            .format(timeFmt)
        AlertDialog(
            onDismissRequest = { selectedPaymentDetail = null },
            title = { Text("${detailItem.wallet.displayName} • ${detailItem.formattedAmount}") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Remitente: ${detailItem.senderName}", fontWeight = FontWeight.SemiBold)
                    if (detailItem.securityCode.isNotBlank()) {
                        Text(
                            "Código de seguridad: ${detailItem.securityCode}",
                            color = lexColors.emerald,
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                    Text("Fecha: $fullTime", color = lexColors.mutedText)
                    Text("Dispositivo: ${detailItem.deviceAlias}", color = lexColors.mutedText)
                    if (detailItem.note.isNotBlank()) {
                        Text("Nota: ${detailItem.note}", color = lexColors.mutedText)
                    }
                    if (detailItem.rawPreview.isNotBlank()) {
                        Surface(
                            color = MaterialTheme.colorScheme.surfaceVariant,
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text(
                                text = "Notificación detectada:\n${detailItem.rawPreview}",
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText,
                                modifier = Modifier.padding(10.dp)
                            )
                        }
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = { selectedPaymentDetail = null }) {
                    Text("Cerrar")
                }
            }
        )
    }
}

@Composable
private fun TopHeaderBar(
    state: DashboardUiState,
    onModeBadgeClick: () -> Unit
) {
    val lexColors = LocalLexColors.current
    val isPersonal = state.settings.usageMode == UsageMode.PERSONAL
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically
    ) {
        LexAlertsBrandLogo(size = 42.dp)
        Spacer(Modifier.width(10.dp))
        Column(Modifier.weight(1f)) {
            Text(
                text = "Lex Alerts",
                style = MaterialTheme.typography.titleLarge,
                maxLines = 1
            )
            val subtitle = when {
                isPersonal -> "Uso Personal • Por LexJunior"
                state.settings.deviceRole == DeviceRole.PRINCIPAL -> state.settings.businessName
                state.settings.deviceRole == DeviceRole.SATELLITE -> "Satélite • ${state.settings.deviceAlias}"
                else -> "Multicaja • ${state.settings.deviceAlias}"
            }
            Text(
                text = subtitle,
                style = MaterialTheme.typography.bodyMedium,
                color = lexColors.mutedText,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
        }

        Surface(
            color = lexColors.chipSelectedBg,
            shape = RoundedCornerShape(10.dp),
            modifier = Modifier.clickable(onClick = onModeBadgeClick)
        ) {
            Text(
                text = if (isPersonal) "Personal" else "Negocio",
                color = lexColors.chipSelectedText,
                style = MaterialTheme.typography.labelLarge,
                modifier = Modifier.padding(horizontal = 10.dp, vertical = 5.dp)
            )
        }
    }
}

@Composable
private fun MonitorHeroCard(
    state: DashboardUiState,
    isPersonal: Boolean,
    onToggleMonitor: (Boolean) -> Unit,
    onFinishForToday: () -> Unit,
    onToggleVoice: (Boolean) -> Unit,
    onToggleTempMuteOneHour: () -> Unit,
    onToggleHeadphonesOnly: (Boolean) -> Unit,
    onTestVoice: () -> Unit
) {
    val lexColors = LocalLexColors.current
    val tempMuted = state.settings.isVoiceTemporarilyMuted()
    var showTurnOffDialog by remember { mutableStateOf(false) }
    val nowMs = System.currentTimeMillis()
    val statusLine = when {
        !state.settings.monitorEnabled -> {
            if (state.settings.autoResumeAtEpochMs > nowMs) {
                "Finalizado por hoy • Reactiva ${ScheduleEvaluator.formatResumeTimeLabel(state.settings.autoResumeAtEpochMs, nowMs)}"
            } else {
                "Monitor apagado • Ahorrando batería"
            }
        }
        !state.isWithinSchedule -> "Fuera de horario (${ScheduleEvaluator.formatWindowLabel(state.settings.scheduleConfig)})"
        tempMuted -> "Voz silenciada temporalmente (1h)"
        isPersonal && state.settings.speakOnlyWithHeadphones && !state.headphonesConnected ->
            "Activo • Esperando audífonos o Bluetooth"
        !isPersonal && state.settings.deviceRole == DeviceRole.MULTICAJA -> {
            when (val cs = state.clientConnectionState) {
                is ClientConnectionState.Connected -> "Conectado a ${cs.principalAlias}"
                is ClientConnectionState.Connecting -> "Conectando por Wi-Fi..."
                is ClientConnectionState.Error -> cs.message
                is ClientConnectionState.Rejected -> cs.reason
                ClientConnectionState.Idle -> "Multicaja lista"
            }
        }
        else -> "Escucha activa en tiempo real"
    }

    Box(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(20.dp))
            .background(Brush.linearGradient(listOf(lexColors.heroStart, lexColors.heroEnd)))
            .padding(18.dp)
    ) {
        Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Surface(
                    shape = CircleShape,
                    color = Color.White.copy(alpha = 0.16f),
                    modifier = Modifier.size(38.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Shield,
                        contentDescription = null,
                        tint = Color.White,
                        modifier = Modifier.padding(8.dp)
                    )
                }
                Spacer(Modifier.width(10.dp))
                Column(Modifier.weight(1f)) {
                    Text(
                        text = if (isPersonal) "Monitor de Alertas" else "Monitor de Cobros",
                        color = Color.White,
                        fontWeight = FontWeight.Bold,
                        style = MaterialTheme.typography.titleMedium
                    )
                    Text(
                        text = statusLine,
                        color = Color.White.copy(alpha = 0.88f),
                        style = MaterialTheme.typography.bodyMedium
                    )
                }
                Switch(
                    checked = state.settings.monitorEnabled,
                    onCheckedChange = onToggleMonitor,
                    colors = SwitchDefaults.colors(
                        checkedThumbColor = lexColors.heroStart,
                        checkedTrackColor = Color.White,
                        uncheckedThumbColor = Color.White,
                        uncheckedTrackColor = Color.White.copy(alpha = 0.3f)
                    )
                )
            }

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                HeroPillButton(
                    icon = if (state.settings.voiceEnabled && !tempMuted) {
                        Icons.AutoMirrored.Rounded.VolumeUp
                    } else {
                        Icons.AutoMirrored.Rounded.VolumeOff
                    },
                    label = if (state.settings.voiceEnabled) "Voz ON" else "Silencio",
                    highlighted = state.settings.voiceEnabled && !tempMuted,
                    onClick = { onToggleVoice(!state.settings.voiceEnabled) }
                )

                if (isPersonal && state.settings.monitorEnabled) {
                    HeroPillButton(
                        icon = Icons.Rounded.Snooze,
                        label = if (tempMuted) "Reanudar" else "Silenciar 1h",
                        highlighted = tempMuted,
                        onClick = onToggleTempMuteOneHour
                    )
                    HeroPillButton(
                        icon = Icons.Rounded.Headphones,
                        label = if (state.settings.speakOnlyWithHeadphones) "Solo Audífonos" else "Altavoz",
                        highlighted = state.settings.speakOnlyWithHeadphones,
                        onClick = { onToggleHeadphonesOnly(!state.settings.speakOnlyWithHeadphones) }
                    )
                }

                if (state.settings.monitorEnabled) {
                    HeroPillButton(
                        icon = Icons.Rounded.PowerSettingsNew,
                        label = "Apagar",
                        highlighted = false,
                        onClick = { showTurnOffDialog = true }
                    )
                } else {
                    HeroPillButton(
                        icon = Icons.Rounded.PowerSettingsNew,
                        label = "Encender",
                        highlighted = true,
                        onClick = { onToggleMonitor(true) }
                    )
                }

                HeroPillButton(
                    icon = Icons.Rounded.RecordVoiceOver,
                    label = "Probar",
                    highlighted = false,
                    onClick = onTestVoice
                )
            }
        }
    }

    if (showTurnOffDialog) {
        val nextResumeMs = remember(state.settings.scheduleConfig) {
            ScheduleEvaluator.computeNextResumeEpochMs(state.settings.scheduleConfig)
        }
        val nextResumeLabel = remember(nextResumeMs) {
            ScheduleEvaluator.formatResumeTimeLabel(nextResumeMs)
        }
        AlertDialog(
            onDismissRequest = { showTurnOffDialog = false },
            title = { Text("¿Apagar o finalizar monitoreo?") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text(
                        "Quitará el aviso fijo de la barra de notificaciones y detendrá la escucha en segundo plano para ahorrar batería.",
                        style = MaterialTheme.typography.bodyMedium
                    )
                    Button(
                        onClick = {
                            showTurnOffDialog = false
                            onFinishForToday()
                        },
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text("Finalizar por hoy (reactiva $nextResumeLabel)")
                    }
                    OutlinedButton(
                        onClick = {
                            showTurnOffDialog = false
                            onToggleMonitor(false)
                        },
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text("Apagar hasta que lo encienda")
                    }
                }
            },
            confirmButton = {},
            dismissButton = {
                TextButton(onClick = { showTurnOffDialog = false }) {
                    Text("Cancelar")
                }
            }
        )
    }
}

@Composable
private fun HeroPillButton(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    label: String,
    highlighted: Boolean,
    onClick: () -> Unit
) {
    Surface(
        color = if (highlighted) Color.White else Color.White.copy(alpha = 0.16f),
        shape = RoundedCornerShape(10.dp),
        modifier = Modifier.clickable(onClick = onClick)
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Icon(
                imageVector = icon,
                contentDescription = null,
                tint = if (highlighted) Color(0xFF9A3412) else Color.White,
                modifier = Modifier.size(16.dp)
            )
            Spacer(Modifier.width(5.dp))
            Text(
                text = label,
                color = if (highlighted) Color(0xFF9A3412) else Color.White,
                style = MaterialTheme.typography.labelLarge,
                maxLines = 1
            )
        }
    }
}

@Composable
private fun KpiRow(
    state: DashboardUiState,
    isPersonal: Boolean,
    onToggleEye: () -> Unit,
    onExportPdf: () -> Unit
) {
    val lexColors = LocalLexColors.current
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        Surface(
            color = MaterialTheme.colorScheme.surface,
            border = BorderStroke(1.dp, lexColors.cardBorder),
            shape = RoundedCornerShape(18.dp),
            modifier = Modifier.weight(1.3f)
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.AttachMoney,
                            contentDescription = null,
                            tint = lexColors.emerald,
                            modifier = Modifier.size(16.dp)
                        )
                        Text(
                            if (isPersonal) "RECIBIDO HOY" else "VENTA HOY",
                            style = MaterialTheme.typography.labelLarge,
                            color = lexColors.mutedText
                        )
                    }
                    Icon(
                        imageVector = if (state.settings.hideTotals) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility,
                        contentDescription = "Mostrar u ocultar",
                        tint = lexColors.emerald,
                        modifier = Modifier
                            .size(20.dp)
                            .clickable(onClick = onToggleEye)
                    )
                }
                Text(
                    text = if (state.settings.hideTotals) "S/ ****" else PaymentRecord.formatSoles(state.todayTotalCents),
                    style = MaterialTheme.typography.headlineMedium,
                    fontWeight = FontWeight.Bold
                )
            }
        }

        Surface(
            color = MaterialTheme.colorScheme.surface,
            border = BorderStroke(1.dp, lexColors.cardBorder),
            shape = RoundedCornerShape(18.dp),
            modifier = Modifier.weight(1f)
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.CheckCircle,
                            contentDescription = null,
                            tint = MaterialTheme.colorScheme.primary,
                            modifier = Modifier.size(15.dp)
                        )
                        Text(
                            if (isPersonal) "7 DÍAS" else "PAGOS HOY",
                            style = MaterialTheme.typography.labelLarge,
                            color = lexColors.mutedText
                        )
                    }
                    if (!isPersonal) {
                        Icon(
                            imageVector = Icons.Rounded.PictureAsPdf,
                            contentDescription = "Exportar PDF",
                            tint = MaterialTheme.colorScheme.primary,
                            modifier = Modifier
                                .size(20.dp)
                                .clickable(onClick = onExportPdf)
                        )
                    }
                }
                Text(
                    text = if (isPersonal) {
                        if (state.settings.hideTotals) "${state.weekPaymentCount} pagos"
                        else PaymentRecord.formatSoles(state.weekTotalCents)
                    } else {
                        state.todayPaymentCount.toString()
                    },
                    style = if (isPersonal) MaterialTheme.typography.titleLarge else MaterialTheme.typography.headlineMedium,
                    fontWeight = FontWeight.Bold
                )
            }
        }
    }
}

@Composable
private fun CompactSearchBar(
    query: String,
    onQueryChange: (String) -> Unit
) {
    val lexColors = LocalLexColors.current
    Surface(
        color = MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, lexColors.cardBorder),
        shape = RoundedCornerShape(14.dp),
        modifier = Modifier
            .fillMaxWidth()
            .height(46.dp)
    ) {
        Row(
            modifier = Modifier
                .fillMaxSize()
                .padding(horizontal = 12.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Icon(
                Icons.Rounded.Search,
                contentDescription = null,
                tint = lexColors.mutedText,
                modifier = Modifier.size(20.dp)
            )
            Spacer(Modifier.width(8.dp))
            Box(Modifier.weight(1f), contentAlignment = Alignment.CenterStart) {
                if (query.isEmpty()) {
                    Text(
                        text = "Buscar por nombre, billetera o monto",
                        color = lexColors.mutedText,
                        style = MaterialTheme.typography.bodyMedium,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
                BasicTextField(
                    value = query,
                    onValueChange = onQueryChange,
                    singleLine = true,
                    textStyle = MaterialTheme.typography.bodyMedium.copy(
                        color = MaterialTheme.colorScheme.onSurface
                    ),
                    cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
                    modifier = Modifier.fillMaxWidth()
                )
            }
            if (query.isNotEmpty()) {
                Icon(
                    Icons.Rounded.Close,
                    contentDescription = "Limpiar búsqueda",
                    tint = lexColors.mutedText,
                    modifier = Modifier
                        .size(18.dp)
                        .clickable { onQueryChange("") }
                )
            }
        }
    }
}

@Composable
private fun PaymentRowCard(
    payment: PaymentRecord,
    showDeviceAlias: Boolean,
    onClick: () -> Unit,
    onDeleteClick: () -> Unit
) {
    val lexColors = LocalLexColors.current
    val timeFormatter = remember { DateTimeFormatter.ofPattern("hh:mm a", Locale("es", "PE")) }
    val timeLabel = Instant.ofEpochMilli(payment.receivedAtEpochMs)
        .atZone(ZoneId.systemDefault())
        .format(timeFormatter)
    val accentColor = Color(payment.wallet.accentHex)

    Surface(
        color = MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, lexColors.cardBorder),
        shape = RoundedCornerShape(16.dp),
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick)
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            WalletAppIconBadge(
                wallet = payment.wallet,
                sourcePackage = payment.sourcePackage,
                size = 42.dp
            )

            Spacer(Modifier.width(12.dp))

            Column(Modifier.weight(1f)) {
                Text(
                    text = payment.senderName,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
                Row(verticalAlignment = Alignment.CenterVertically) {
                    val detail = buildString {
                        append(payment.wallet.displayName)
                        append(" • ")
                        append(timeLabel)
                        if (payment.securityCode.isNotBlank()) {
                            append(" • Cód. ")
                            append(payment.securityCode)
                        }
                        if (showDeviceAlias && payment.deviceAlias.isNotBlank()) {
                            append(" • ")
                            append(payment.deviceAlias)
                        }
                    }
                    Text(
                        text = detail,
                        style = MaterialTheme.typography.bodyMedium,
                        color = lexColors.mutedText,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false)
                    )
                    if (payment.verifiedFromSystem) {
                        Spacer(Modifier.width(5.dp))
                        Icon(
                            imageVector = Icons.Rounded.CheckCircle,
                            contentDescription = "Verificado",
                            tint = lexColors.emerald,
                            modifier = Modifier.size(14.dp)
                        )
                    }
                }
                if (payment.note.isNotBlank()) {
                    Text(
                        text = payment.note,
                        style = MaterialTheme.typography.bodyMedium,
                        color = lexColors.mutedText,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
            }

            Spacer(Modifier.width(8.dp))

            Column(horizontalAlignment = Alignment.End) {
                Text(
                    text = payment.formattedAmount,
                    color = accentColor,
                    fontWeight = FontWeight.Bold,
                    style = MaterialTheme.typography.titleMedium
                )
                Icon(
                    imageVector = Icons.Rounded.DeleteOutline,
                    contentDescription = "Eliminar",
                    tint = lexColors.mutedText.copy(alpha = 0.65f),
                    modifier = Modifier
                        .size(18.dp)
                        .clickable(onClick = onDeleteClick)
                )
            }
        }
    }
}

@Composable
private fun SatelliteHudContent(
    state: DashboardUiState,
    snackbarHostState: SnackbarHostState,
    onToggleMonitor: (Boolean) -> Unit,
    onFinishForToday: () -> Unit,
    onToggleVoice: (Boolean) -> Unit,
    onTestVoice: () -> Unit,
    onSwitchBackToPrincipal: () -> Unit
) {
    val lexColors = LocalLexColors.current
    Scaffold(snackbarHost = { SnackbarHost(snackbarHostState) }) { padding ->
        LazyColumn(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding),
            contentPadding = PaddingValues(16.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            item {
                TopHeaderBar(state = state, onModeBadgeClick = {})
            }
            item {
                MonitorHeroCard(
                    state = state,
                    isPersonal = false,
                    onToggleMonitor = onToggleMonitor,
                    onFinishForToday = onFinishForToday,
                    onToggleVoice = onToggleVoice,
                    onToggleTempMuteOneHour = {},
                    onToggleHeadphonesOnly = {},
                    onTestVoice = onTestVoice
                )
            }
            item {
                LexCard {
                    Text("Modo Satélite (Solo Altavoz)", style = MaterialTheme.typography.titleMedium)
                    val statusText = when (val cs = state.clientConnectionState) {
                        is ClientConnectionState.Connected -> "Conectado en vivo a ${cs.principalAlias}"
                        is ClientConnectionState.Connecting -> "Conectando por Wi-Fi local..."
                        is ClientConnectionState.Rejected -> cs.reason
                        is ClientConnectionState.Error -> cs.message
                        ClientConnectionState.Idle -> "En espera"
                    }
                    Text(statusText, color = lexColors.emerald, fontWeight = FontWeight.Medium)
                    Text(
                        "Los totales del día, reportes y configuración permanecen protegidos en este teléfono.",
                        style = MaterialTheme.typography.bodyMedium,
                        color = lexColors.mutedText
                    )
                }
            }
            item {
                Text("Últimos anuncios recibidos", style = MaterialTheme.typography.titleMedium)
            }
            if (state.satelliteEphemeralFeed.isEmpty()) {
                item {
                    Text(
                        "Esperando cobros del teléfono Principal...",
                        color = lexColors.mutedText
                    )
                }
            } else {
                items(state.satelliteEphemeralFeed) { item ->
                    LexCard {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Row(
                                modifier = Modifier.weight(1f),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(10.dp)
                            ) {
                                WalletAppIconBadge(
                                    wallet = item.wallet,
                                    sourcePackage = item.sourcePackage,
                                    size = 38.dp
                                )
                                Column {
                                    Text(item.senderName, fontWeight = FontWeight.SemiBold)
                                    Text(item.wallet.displayName, color = lexColors.mutedText)
                                }
                            }
                            Text(item.formattedAmount, fontWeight = FontWeight.Bold, color = lexColors.emerald)
                        }
                    }
                }
            }
            item {
                OutlinedButton(
                    onClick = onSwitchBackToPrincipal,
                    shape = RoundedCornerShape(14.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text("Desvincular y volver a Principal")
                }
            }
        }
    }
}

@Composable
private fun WidgetPinPromoCard(
    onPinWidget: () -> Unit,
    onDismiss: () -> Unit
) {
    val lexColors = LocalLexColors.current
    Surface(
        color = MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, lexColors.cardBorder),
        shape = RoundedCornerShape(18.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Surface(
                color = lexColors.chipSelectedBg,
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.size(40.dp)
            ) {
                Box(contentAlignment = Alignment.Center) {
                    Icon(
                        imageVector = Icons.Rounded.Widgets,
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.primary,
                        modifier = Modifier.size(22.dp)
                    )
                }
            }
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    text = "Widget en pantalla",
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
                Text(
                    text = "Mira tus cobros al instante",
                    style = MaterialTheme.typography.bodyMedium,
                    color = lexColors.mutedText,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
            Spacer(Modifier.width(8.dp))
            Surface(
                color = lexColors.chipSelectedBg,
                shape = RoundedCornerShape(10.dp),
                modifier = Modifier
                    .clip(RoundedCornerShape(10.dp))
                    .clickable(onClick = onPinWidget)
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 7.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(4.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Add,
                        contentDescription = null,
                        tint = lexColors.chipSelectedText,
                        modifier = Modifier.size(16.dp)
                    )
                    Text(
                        text = "Añadir",
                        color = lexColors.chipSelectedText,
                        style = MaterialTheme.typography.labelLarge,
                        maxLines = 1,
                        softWrap = false
                    )
                }
            }
            Spacer(Modifier.width(6.dp))
            Icon(
                imageVector = Icons.Rounded.Close,
                contentDescription = "Ocultar tarjeta de widget",
                tint = lexColors.mutedText,
                modifier = Modifier
                    .size(22.dp)
                    .clickable(onClick = onDismiss)
            )
        }
    }
}

@Composable
private fun CompactMovementFiltersRow(
    selectedWalletId: String?,
    wallets: List<WalletProvider>,
    onSelectWallet: (String?) -> Unit,
    dateRange: DateRangeSelection,
    onSelectDateRange: (DateRangeSelection) -> Unit,
    sortOrder: PaymentSortOrder,
    onSelectSortOrder: (PaymentSortOrder) -> Unit
) {
    val lexColors = LocalLexColors.current
    var walletMenuOpen by remember { mutableStateOf(false) }
    var sortMenuOpen by remember { mutableStateOf(false) }
    val selectedWallet = wallets.firstOrNull { it.id == selectedWalletId }

    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        // ComboBox Billetera
        Box(modifier = Modifier.weight(1f)) {
            val active = selectedWallet != null
            Surface(
                color = if (active) lexColors.chipSelectedBg else MaterialTheme.colorScheme.surface,
                border = BorderStroke(
                    1.dp,
                    if (active) MaterialTheme.colorScheme.primary else lexColors.cardBorder
                ),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .height(38.dp)
                    .clickable { walletMenuOpen = true }
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    if (selectedWallet != null) {
                        WalletAppIconBadge(wallet = selectedWallet, size = 18.dp)
                    } else {
                        Icon(
                            imageVector = Icons.Rounded.AccountBalanceWallet,
                            contentDescription = null,
                            tint = lexColors.mutedText,
                            modifier = Modifier.size(16.dp)
                        )
                    }
                    Text(
                        text = selectedWallet?.shortBadge ?: "Todas",
                        style = MaterialTheme.typography.labelLarge,
                        color = if (active) lexColors.chipSelectedText else MaterialTheme.colorScheme.onSurface,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f)
                    )
                    Icon(
                        imageVector = Icons.Rounded.KeyboardArrowDown,
                        contentDescription = null,
                        tint = if (active) lexColors.chipSelectedText else lexColors.mutedText,
                        modifier = Modifier.size(16.dp)
                    )
                }
            }

            DropdownMenu(
                expanded = walletMenuOpen,
                onDismissRequest = { walletMenuOpen = false }
            ) {
                DropdownMenuItem(
                    text = {
                        Text(
                            "Todas las billeteras",
                            fontWeight = if (selectedWalletId == null) FontWeight.Bold else FontWeight.Normal
                        )
                    },
                    onClick = {
                        walletMenuOpen = false
                        onSelectWallet(null)
                    }
                )
                wallets.forEach { wallet ->
                    DropdownMenuItem(
                        leadingIcon = {
                            WalletAppIconBadge(wallet = wallet, size = 24.dp)
                        },
                        text = {
                            Text(
                                wallet.displayName,
                                fontWeight = if (selectedWalletId == wallet.id) FontWeight.Bold else FontWeight.Normal
                            )
                        },
                        onClick = {
                            walletMenuOpen = false
                            onSelectWallet(wallet.id)
                        }
                    )
                }
            }
        }

        // ComboBox Fechas
        DateRangeFilterButton(
            selection = dateRange,
            onSelect = onSelectDateRange,
            compactAllLabel = true,
            modifier = Modifier.weight(1f)
        )

        // Selector de Orden
        Box {
            val sortActive = sortOrder != PaymentSortOrder.NEWEST
            Surface(
                color = if (sortActive) lexColors.chipSelectedBg else MaterialTheme.colorScheme.surface,
                border = BorderStroke(
                    1.dp,
                    if (sortActive) MaterialTheme.colorScheme.primary else lexColors.cardBorder
                ),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier
                    .height(38.dp)
                    .clickable { sortMenuOpen = true }
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(4.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.SwapVert,
                        contentDescription = "Ordenar",
                        tint = if (sortActive) lexColors.chipSelectedText else MaterialTheme.colorScheme.onSurface,
                        modifier = Modifier.size(17.dp)
                    )
                    Text(
                        text = when (sortOrder) {
                            PaymentSortOrder.NEWEST -> "Orden"
                            PaymentSortOrder.OLDEST -> "Antiguos"
                            PaymentSortOrder.HIGHEST_AMOUNT -> "Mayor"
                            PaymentSortOrder.LOWEST_AMOUNT -> "Menor"
                        },
                        style = MaterialTheme.typography.labelLarge,
                        color = if (sortActive) lexColors.chipSelectedText else MaterialTheme.colorScheme.onSurface,
                        maxLines = 1
                    )
                }
            }

            DropdownMenu(
                expanded = sortMenuOpen,
                onDismissRequest = { sortMenuOpen = false }
            ) {
                PaymentSortOrder.entries.forEach { order ->
                    DropdownMenuItem(
                        text = {
                            Text(
                                text = order.label,
                                fontWeight = if (sortOrder == order) FontWeight.Bold else FontWeight.Normal,
                                color = if (sortOrder == order) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface
                            )
                        },
                        onClick = {
                            sortMenuOpen = false
                            onSelectSortOrder(order)
                        }
                    )
                }
            }
        }
    }
}
