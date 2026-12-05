package com.lexjunior.lexalerts.ui.screens

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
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
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Computer
import androidx.compose.material.icons.rounded.Devices
import androidx.compose.material.icons.rounded.PictureAsPdf
import androidx.compose.material.icons.rounded.QrCode2
import androidx.compose.material.icons.rounded.QrCodeScanner
import androidx.compose.material.icons.rounded.Share
import androidx.compose.material.icons.rounded.TableChart
import androidx.compose.material.icons.rounded.Wifi
import androidx.compose.material3.Button
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.lexjunior.lexalerts.domain.model.DateFilterPreset
import com.lexjunior.lexalerts.domain.model.DateRangeSelection
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.PcVoiceMode
import com.lexjunior.lexalerts.network.ClientConnectionState
import com.lexjunior.lexalerts.network.LanSyncProtocol
import com.lexjunior.lexalerts.network.PairingQrPayload
import com.lexjunior.lexalerts.network.QrCodeHelper
import com.lexjunior.lexalerts.ui.DashboardUiState
import com.lexjunior.lexalerts.ui.components.DateRangeFilterButton
import com.lexjunior.lexalerts.ui.components.LexCard
import com.lexjunior.lexalerts.ui.components.WalletAppIconBadge
import com.lexjunior.lexalerts.ui.theme.LocalLexColors
import java.time.ZoneId
import java.util.concurrent.Executors

/**
 * Pestaña 2 en Modo Personal: Resumen de cobros y exportación rápida.
 */
@Composable
fun PersonalSummaryScreen(
    state: DashboardUiState,
    activePairingQr: PairingQrPayload? = null,
    allLocalIps: List<String> = emptyList(),
    onExportPdf: (DateRangeSelection) -> Unit,
    onExportCsv: (DateRangeSelection) -> Unit,
    onShareWhatsApp: (DateRangeSelection) -> Unit,
    onTogglePersonalLexPos: (Boolean) -> Unit = {},
    onGenerateLexPosQr: () -> Unit = {},
    onSetPcVoiceMode: (PcVoiceMode) -> Unit = {},
    onSendBarcodeToPc: (String) -> Int = { 0 },
    onRevokeDevice: (String) -> Unit = {}
) {
    val context = LocalContext.current
    val lexColors = LocalLexColors.current
    var showBarcodeToPcScanner by remember { mutableStateOf(false) }
    var lastBarcodeSent by remember { mutableStateOf("") }
    var selectedRange by remember { mutableStateOf(DateRangeSelection(DateFilterPreset.ALL)) }

    val barcodeCameraLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission()
    ) { granted ->
        if (granted) showBarcodeToPcScanner = true
    }
    val periodPayments = remember(state.allPayments, selectedRange) {
        val bounds = selectedRange.resolveBounds(ZoneId.systemDefault())
        if (bounds == null) {
            state.allPayments
        } else {
            state.allPayments.filter { it.receivedAtEpochMs >= bounds.first && it.receivedAtEpochMs < bounds.second }
        }
    }
    val periodTotalCents = remember(periodPayments) { periodPayments.sumOf { it.amountCents } }
    val groupedByWallet = remember(periodPayments) {
        periodPayments.groupBy { it.wallet }
            .mapValues { (_, list) -> list.size to list.sumOf { it.amountCents } }
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(16.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)
    ) {
        item {
            Text("Resumen de Cobros", style = MaterialTheme.typography.headlineMedium)
        }

        item {
            DateRangeFilterButton(
                selection = selectedRange,
                onSelect = { selectedRange = it }
            )
        }

        item {
            LexCard {
                Text("Balance Recibido", style = MaterialTheme.typography.titleMedium)
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    Column(Modifier.weight(1f)) {
                        Text("HOY", style = MaterialTheme.typography.labelLarge, color = lexColors.mutedText)
                        Text(
                            if (state.settings.hideTotals) "S/ ****" else PaymentRecord.formatSoles(state.todayTotalCents),
                            style = MaterialTheme.typography.titleLarge,
                            fontWeight = FontWeight.Bold
                        )
                        Text("${state.todayPaymentCount} pagos", color = lexColors.mutedText)
                    }
                    Column(Modifier.weight(1f)) {
                        Text(
                            selectedRange.displayLabel().uppercase(),
                            style = MaterialTheme.typography.labelLarge,
                            color = lexColors.mutedText,
                            maxLines = 1
                        )
                        Text(
                            if (state.settings.hideTotals) "S/ ****" else PaymentRecord.formatSoles(periodTotalCents),
                            style = MaterialTheme.typography.titleLarge,
                            fontWeight = FontWeight.Bold,
                            color = MaterialTheme.colorScheme.primary
                        )
                        Text("${periodPayments.size} pagos", color = lexColors.mutedText)
                    }
                }
            }
        }

        item {
            LexCard {
                Text("Desglose por Billetera", style = MaterialTheme.typography.titleMedium)
                if (groupedByWallet.isEmpty()) {
                    Text("No hay movimientos en este rango de fechas.", color = lexColors.mutedText)
                } else {
                    groupedByWallet.forEach { (wallet, stats) ->
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(10.dp)
                            ) {
                                WalletAppIconBadge(wallet = wallet, size = 28.dp)
                                Text("${wallet.displayName} (${stats.first})")
                            }
                            Text(
                                if (state.settings.hideTotals) "S/ ****" else PaymentRecord.formatSoles(stats.second),
                                fontWeight = FontWeight.Bold,
                                color = Color(wallet.accentHex)
                            )
                        }
                    }
                }
            }
        }

        item {
            LexCard {
                Text("Exportar o Respaldar (${selectedRange.displayLabel()})", style = MaterialTheme.typography.titleMedium)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                    OutlinedButton(
                        onClick = { onExportPdf(selectedRange) },
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.weight(1f)
                    ) {
                        Icon(Icons.Rounded.PictureAsPdf, contentDescription = null)
                        Spacer(Modifier.width(6.dp))
                        Text("PDF")
                    }
                    OutlinedButton(
                        onClick = { onExportCsv(selectedRange) },
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.weight(1f)
                    ) {
                        Icon(Icons.Rounded.TableChart, contentDescription = null)
                        Spacer(Modifier.width(6.dp))
                        Text("Excel/CSV")
                    }
                }
                OutlinedButton(
                    onClick = { onShareWhatsApp(selectedRange) },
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
            val lexPosDevices = state.pairedDevices.filter { it.role == DeviceRole.LEX_POS }
            LexCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Column(Modifier.weight(1f)) {
                        Text("Conectar con Lex POS (PC)", style = MaterialTheme.typography.titleMedium)
                        Text(
                            "Opcional: envía tus cobros en vivo por Wi-Fi o USB a tu laptop sin cambiar de modo.",
                            style = MaterialTheme.typography.bodySmall,
                            color = lexColors.mutedText
                        )
                    }
                    Switch(
                        checked = state.settings.personalLexPosEnabled,
                        onCheckedChange = onTogglePersonalLexPos
                    )
                }

                if (state.settings.personalLexPosEnabled || lexPosDevices.isNotEmpty()) {
                    if (state.settings.ephemeralAlertOnly) {
                        Text(
                            "Modo efímero activo: se envían avisos en tiempo real mientras la PC esté conectada.",
                            style = MaterialTheme.typography.bodySmall,
                            color = lexColors.mutedText
                        )
                    }
                    Button(
                        onClick = onGenerateLexPosQr,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Icon(Icons.Rounded.Computer, contentDescription = null)
                        Spacer(Modifier.width(8.dp))
                        Text("Generar PIN / QR para Lex POS")
                    }
                    if (activePairingQr != null && activePairingQr.role == DeviceRole.LEX_POS) {
                        PairingQrCardContent(activePairingQr = activePairingQr, allLocalIps = allLocalIps)
                    }
                    lexPosDevices.forEach { dev ->
                        val online = state.connectedLanClients.any { it.deviceId == dev.deviceId }
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Column(Modifier.weight(1f)) {
                                Text(dev.alias, fontWeight = FontWeight.Bold)
                                Text(
                                    if (online) "En línea ahora" else "Vinculada • En espera",
                                    color = if (online) lexColors.emerald else lexColors.mutedText,
                                    style = MaterialTheme.typography.bodySmall
                                )
                            }
                            TextButton(onClick = { onRevokeDevice(dev.deviceId) }) {
                                Text("Revocar", color = MaterialTheme.colorScheme.error)
                            }
                        }
                    }
                }
            }
        }

        if (state.settings.personalLexPosEnabled && state.pairedDevices.any { it.role == DeviceRole.LEX_POS }) {
            item {
                LexPosPcControlCard(
                    state = state,
                    lastBarcodeSent = lastBarcodeSent,
                    onSetPcVoiceMode = onSetPcVoiceMode,
                    onOpenBarcodeScanner = {
                        val granted = ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
                            PackageManager.PERMISSION_GRANTED
                        if (granted) showBarcodeToPcScanner = true
                        else barcodeCameraLauncher.launch(Manifest.permission.CAMERA)
                    }
                )
            }
        }

        item { Spacer(Modifier.height(24.dp)) }
    }

    if (showBarcodeToPcScanner) {
        BarcodeToPcScannerDialog(
            onDismiss = { showBarcodeToPcScanner = false },
            onBarcodeDetected = { code ->
                lastBarcodeSent = code
                onSendBarcodeToPc(code)
            }
        )
    }
}

/**
 * Pestaña 2 en Modo Negocio: Cierre diario de caja + Sincronización Satélite/Multicaja Wi-Fi.
 */
@Composable
fun BusinessOperationsScreen(
    state: DashboardUiState,
    activePairingQr: PairingQrPayload?,
    localIp: String,
    allLocalIps: List<String> = listOf(localIp),
    onExportPdf: (DateRangeSelection) -> Unit,
    onExportCsv: (DateRangeSelection) -> Unit,
    onShareWhatsApp: (DateRangeSelection) -> Unit,
    onGenerateQr: (DeviceRole) -> Unit,
    onSetPcVoiceMode: (PcVoiceMode) -> Unit,
    onSendBarcodeToPc: (String) -> Int,
    onPairWithPrincipal: (ip: String, port: Int, pin: String, alias: String, onDone: (Boolean, String) -> Unit) -> Unit,
    onSwitchBackToPrincipal: () -> Unit,
    onRevokeDevice: (String) -> Unit
) {
    val context = LocalContext.current
    val lexColors = LocalLexColors.current

    var selectedRange by remember { mutableStateOf(DateRangeSelection(DateFilterPreset.TODAY)) }
    val periodPayments = remember(state.allPayments, selectedRange) {
        val bounds = selectedRange.resolveBounds(ZoneId.systemDefault())
        if (bounds == null) {
            state.allPayments
        } else {
            state.allPayments.filter { it.receivedAtEpochMs >= bounds.first && it.receivedAtEpochMs < bounds.second }
        }
    }
    val periodTotalCents = remember(periodPayments) { periodPayments.sumOf { it.amountCents } }

    var manualIp by remember { mutableStateOf("") }
    var manualPort by remember { mutableStateOf(LanSyncProtocol.DEFAULT_PORT.toString()) }
    var manualPin by remember { mutableStateOf("") }
    var localAlias by remember(state.settings.deviceAlias) {
        mutableStateOf(if (state.settings.deviceAlias == "Principal") "Caja 2" else state.settings.deviceAlias)
    }
    var pairFeedback by remember { mutableStateOf<Pair<Boolean, String>?>(null) }
    var pairingBusy by remember { mutableStateOf(false) }
    var showQrScanner by remember { mutableStateOf(false) }
    var showBarcodeToPcScanner by remember { mutableStateOf(false) }
    var lastBarcodeSent by remember { mutableStateOf("") }

    val cameraPermissionLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission()
    ) { granted ->
        if (granted) showQrScanner = true
        else pairFeedback = false to "Permiso de cámara denegado. Usa IP y PIN manual."
    }

    val barcodeCameraLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission()
    ) { granted ->
        if (granted) showBarcodeToPcScanner = true
        else pairFeedback = false to "Permiso de cámara necesario para usar el celular como escáner."
    }

    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .imePadding(),
        contentPadding = PaddingValues(16.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)
    ) {
        item {
            Text("Cierre y Equipos Wi-Fi", style = MaterialTheme.typography.headlineMedium)
        }

        item {
            LexCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column {
                        Text("Cierre de Caja", style = MaterialTheme.typography.titleMedium)
                        Text(
                            "${periodPayments.size} cobros • ${selectedRange.displayLabel()}",
                            style = MaterialTheme.typography.bodyMedium,
                            color = lexColors.mutedText
                        )
                    }
                    Text(
                        if (state.settings.hideTotals) "S/ ****" else PaymentRecord.formatSoles(periodTotalCents),
                        fontWeight = FontWeight.Bold,
                        color = MaterialTheme.colorScheme.primary
                    )
                }
                DateRangeFilterButton(
                    selection = selectedRange,
                    onSelect = { selectedRange = it }
                )
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                    OutlinedButton(onClick = { onExportPdf(selectedRange) }, shape = RoundedCornerShape(12.dp), modifier = Modifier.weight(1f)) {
                        Icon(Icons.Rounded.PictureAsPdf, contentDescription = null)
                        Spacer(Modifier.width(6.dp))
                        Text("PDF")
                    }
                    OutlinedButton(onClick = { onExportCsv(selectedRange) }, shape = RoundedCornerShape(12.dp), modifier = Modifier.weight(1f)) {
                        Icon(Icons.Rounded.TableChart, contentDescription = null)
                        Spacer(Modifier.width(6.dp))
                        Text("Excel/CSV")
                    }
                }
                OutlinedButton(
                    onClick = { onShareWhatsApp(selectedRange) },
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Icon(Icons.Rounded.Share, contentDescription = null)
                    Spacer(Modifier.width(8.dp))
                    Text("Enviar Resumen por WhatsApp")
                }
            }
        }

        item {
            LexCard {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Rounded.Wifi, contentDescription = null, tint = lexColors.emerald)
                    Spacer(Modifier.width(8.dp))
                    Text("Satélite y Multicaja sin Nube", style = MaterialTheme.typography.titleMedium)
                }
                Text(
                    "Conecta teléfonos secundarios en la misma red Wi-Fi del local para anunciar cobros en otro mostrador.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = lexColors.mutedText
                )
                Text(
                    "Rol actual: ${state.settings.deviceRole.label} • IP(s): ${allLocalIps.joinToString(", ")}",
                    fontWeight = FontWeight.SemiBold
                )
            }
        }

        if (state.settings.deviceRole != DeviceRole.PRINCIPAL) {
            item {
                LexCard {
                    Text("Conectado a: ${state.settings.pairedPrincipalAlias}", fontWeight = FontWeight.Bold)
                    val connLabel = when (val cs = state.clientConnectionState) {
                        is ClientConnectionState.Connected -> "En línea con ${cs.principalAlias}"
                        is ClientConnectionState.Connecting -> "Conectando..."
                        is ClientConnectionState.Error -> cs.message
                        is ClientConnectionState.Rejected -> cs.reason
                        ClientConnectionState.Idle -> "Inactivo"
                    }
                    Text(connLabel, color = lexColors.emerald)
                    OutlinedButton(
                        onClick = onSwitchBackToPrincipal,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text("Desvincular y volver a Principal")
                    }
                }
            }
        } else {
            item {
                LexCard {
                    Text("Vincular Equipo o PC (Lex POS)", style = MaterialTheme.typography.titleMedium)
                    Button(
                        onClick = { onGenerateQr(DeviceRole.LEX_POS) },
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Icon(Icons.Rounded.Computer, contentDescription = null)
                        Spacer(Modifier.width(8.dp))
                        Text("Conectar PC / Laptop (Lex Junior POS)")
                    }
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        OutlinedButton(
                            onClick = { onGenerateQr(DeviceRole.SATELLITE) },
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(1f)
                        ) {
                            Icon(Icons.Rounded.QrCode2, contentDescription = null)
                            Spacer(Modifier.width(6.dp))
                            Text("QR Satélite")
                        }
                        OutlinedButton(
                            onClick = { onGenerateQr(DeviceRole.MULTICAJA) },
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(1f)
                        ) {
                            Icon(Icons.Rounded.Devices, contentDescription = null)
                            Spacer(Modifier.width(6.dp))
                            Text("QR Multicaja")
                        }
                    }

                    if (activePairingQr != null) {
                        PairingQrCardContent(activePairingQr = activePairingQr, allLocalIps = allLocalIps)
                    }
                }
            }

            val hasLexPosDevice = state.pairedDevices.any { it.role == DeviceRole.LEX_POS }
            if (hasLexPosDevice) {
                item {
                    LexPosPcControlCard(
                        state = state,
                        lastBarcodeSent = lastBarcodeSent,
                        onSetPcVoiceMode = onSetPcVoiceMode,
                        onOpenBarcodeScanner = {
                            val granted = ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
                                PackageManager.PERMISSION_GRANTED
                            if (granted) showBarcodeToPcScanner = true
                            else barcodeCameraLauncher.launch(Manifest.permission.CAMERA)
                        }
                    )
                }
            }

            if (state.pairedDevices.isNotEmpty()) {
                items(state.pairedDevices, key = { it.deviceId }) { dev ->
                    val online = state.connectedLanClients.any { it.deviceId == dev.deviceId }
                    LexCard {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Column(Modifier.weight(1f)) {
                                Text(dev.alias, fontWeight = FontWeight.Bold)
                                Text(
                                    "${dev.role.label} • ${if (online) "En línea" else "En espera"}",
                                    color = if (online) lexColors.emerald else lexColors.mutedText
                                )
                            }
                            TextButton(onClick = { onRevokeDevice(dev.deviceId) }) {
                                Text("Revocar", color = MaterialTheme.colorScheme.error)
                            }
                        }
                    }
                }
            }
        }

        item {
            LexCard {
                Text("Conectar este teléfono como Satélite / Multicaja", style = MaterialTheme.typography.titleMedium)
                OutlinedTextField(
                    value = localAlias,
                    onValueChange = { localAlias = it },
                    label = { Text("Nombre de este teléfono (ej. Parlante Barra)") },
                    singleLine = true,
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                )

                Button(
                    onClick = {
                        val granted = ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
                            PackageManager.PERMISSION_GRANTED
                        if (granted) showQrScanner = true
                        else cameraPermissionLauncher.launch(Manifest.permission.CAMERA)
                    },
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Icon(Icons.Rounded.QrCodeScanner, contentDescription = null)
                    Spacer(Modifier.width(8.dp))
                    Text("Escanear QR del Principal")
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedTextField(
                        value = manualIp,
                        onValueChange = { manualIp = it },
                        label = { Text("IP Principal") },
                        placeholder = { Text("192.168.1.20") },
                        singleLine = true,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.weight(1.6f)
                    )
                    OutlinedTextField(
                        value = manualPort,
                        onValueChange = { if (it.all { c -> c.isDigit() }) manualPort = it },
                        label = { Text("Puerto") },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        singleLine = true,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.weight(1f)
                    )
                }

                OutlinedTextField(
                    value = manualPin,
                    onValueChange = { if (it.length <= 6 && it.all { c -> c.isDigit() }) manualPin = it },
                    label = { Text("PIN de 6 dígitos") },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                    singleLine = true,
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                )

                OutlinedButton(
                    onClick = {
                        val portInt = manualPort.toIntOrNull() ?: LanSyncProtocol.DEFAULT_PORT
                        pairingBusy = true
                        onPairWithPrincipal(manualIp, portInt, manualPin, localAlias) { ok, msg ->
                            pairingBusy = false
                            pairFeedback = ok to msg
                        }
                    },
                    enabled = !pairingBusy && manualIp.isNotBlank() && manualPin.length == 6,
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text(if (pairingBusy) "Conectando..." else "Vincular Manualmente")
                }

                pairFeedback?.let { (ok, msg) ->
                    Text(
                        text = msg,
                        color = if (ok) lexColors.emerald else MaterialTheme.colorScheme.error,
                        fontWeight = FontWeight.SemiBold
                    )
                }
            }
        }

        item { Spacer(Modifier.height(24.dp)) }
    }

    if (showQrScanner) {
        QrScannerDialog(
            onDismiss = { showQrScanner = false },
            onQrDetected = { rawQr ->
                val parsed = PairingQrPayload.parse(rawQr)
                if (parsed != null) {
                    showQrScanner = false
                    pairingBusy = true
                    onPairWithPrincipal(parsed.hostIp, parsed.port, parsed.pin6, localAlias) { ok, msg ->
                        pairingBusy = false
                        pairFeedback = ok to msg
                    }
                }
            }
        )
    }

    if (showBarcodeToPcScanner) {
        BarcodeToPcScannerDialog(
            onDismiss = { showBarcodeToPcScanner = false },
            onBarcodeDetected = { code ->
                lastBarcodeSent = code
                onSendBarcodeToPc(code)
            }
        )
    }
}

@Composable
private fun PairingQrCardContent(
    activePairingQr: PairingQrPayload,
    allLocalIps: List<String>
) {
    val lexColors = LocalLexColors.current
    val qrBitmap = remember(activePairingQr) {
        QrCodeHelper.generateQrBitmap(activePairingQr.toUriString(), 520)
    }
    Column(modifier = Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
        Surface(
            color = Color.White,
            border = BorderStroke(1.dp, lexColors.cardBorder),
            shape = RoundedCornerShape(16.dp)
        ) {
            Column(
                modifier = Modifier.padding(14.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                if (qrBitmap != null) {
                    Image(
                        bitmap = qrBitmap.asImageBitmap(),
                        contentDescription = "QR de vinculación Lex Alerts",
                        modifier = Modifier.size(190.dp)
                    )
                }
                Text("Modo: ${activePairingQr.role.label}", color = Color.Black, fontWeight = FontWeight.Bold)
                Text(
                    "Código PIN: ${activePairingQr.pin6}",
                    color = Color(0xFFEA580C),
                    style = MaterialTheme.typography.titleLarge,
                    fontWeight = FontWeight.ExtraBold
                )
                Text(
                    "IP(s): ${(allLocalIps.ifEmpty { listOf(activePairingQr.hostIp) }).joinToString(" / ")} : ${activePairingQr.port}",
                    color = Color(0xFF1F2937),
                    fontWeight = FontWeight.SemiBold
                )
            }
        }
    }
}

@Composable
private fun LexPosPcControlCard(
    state: DashboardUiState,
    lastBarcodeSent: String,
    onSetPcVoiceMode: (PcVoiceMode) -> Unit,
    onOpenBarcodeScanner: () -> Unit
) {
    val lexColors = LocalLexColors.current
    val pcOnline = state.connectedLanClients.any { it.role == DeviceRole.LEX_POS }
    LexCard {
        Text("Voz y Escáner con Lex POS (PC)", style = MaterialTheme.typography.titleMedium)
        Text(
            if (pcOnline) "PC LexPOS conectada en vivo." else "PC vinculada (esperando conexión desde LexPOS).",
            color = if (pcOnline) lexColors.emerald else lexColors.mutedText,
            fontWeight = FontWeight.SemiBold
        )
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            PcVoiceMode.entries.forEach { mode ->
                FilterChip(
                    selected = state.settings.pcVoiceMode == mode,
                    onClick = { onSetPcVoiceMode(mode) },
                    label = { Text(mode.label, maxLines = 1) },
                    modifier = Modifier.weight(1f)
                )
            }
        }
        Text(
            state.settings.pcVoiceMode.subtitle,
            style = MaterialTheme.typography.bodySmall,
            color = lexColors.mutedText
        )
        OutlinedButton(
            onClick = onOpenBarcodeScanner,
            enabled = pcOnline,
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Icon(Icons.Rounded.QrCodeScanner, contentDescription = null)
            Spacer(Modifier.width(8.dp))
            Text(if (pcOnline) "Escanear código de barras para PC" else "Abre LexPOS en tu PC para escanear")
        }
        if (lastBarcodeSent.isNotBlank()) {
            Text("Último código enviado a PC: $lastBarcodeSent", color = lexColors.emerald, fontWeight = FontWeight.SemiBold)
        }
    }
}

@Composable
private fun BarcodeToPcScannerDialog(
    onDismiss: () -> Unit,
    onBarcodeDetected: (String) -> Unit
) {
    val lifecycleOwner = LocalLifecycleOwner.current
    val analyzerExecutor = remember { Executors.newSingleThreadExecutor() }
    var lastCode by remember { mutableStateOf("") }
    var lastSentMs by remember { mutableStateOf(0L) }

    DisposableEffect(Unit) {
        onDispose { analyzerExecutor.shutdown() }
    }

    Dialog(onDismissRequest = onDismiss) {
        Surface(
            shape = RoundedCornerShape(20.dp),
            color = Color.Black,
            modifier = Modifier
                .fillMaxWidth()
                .height(430.dp)
        ) {
            Box(Modifier.fillMaxSize()) {
                AndroidView(
                    factory = { ctx ->
                        val previewView = PreviewView(ctx)
                        val cameraProviderFuture = ProcessCameraProvider.getInstance(ctx)
                        cameraProviderFuture.addListener({
                            val cameraProvider = cameraProviderFuture.get()
                            val preview = Preview.Builder().build().apply {
                                surfaceProvider = previewView.surfaceProvider
                            }
                            val analysis = ImageAnalysis.Builder()
                                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                                .build()
                                .apply {
                                    setAnalyzer(analyzerExecutor) { image ->
                                        try {
                                            val decoded = QrCodeHelper.decodeAnyBarcodeFromImageProxy(image)
                                            if (!decoded.isNullOrBlank()) {
                                                val now = System.currentTimeMillis()
                                                if (decoded != lastCode || (now - lastSentMs) > 2_000L) {
                                                    lastCode = decoded
                                                    lastSentMs = now
                                                    previewView.post { onBarcodeDetected(decoded) }
                                                }
                                            }
                                        } finally {
                                            image.close()
                                        }
                                    }
                                }

                            runCatching {
                                cameraProvider.unbindAll()
                                cameraProvider.bindToLifecycle(
                                    lifecycleOwner,
                                    CameraSelector.DEFAULT_BACK_CAMERA,
                                    preview,
                                    analysis
                                )
                            }
                        }, ContextCompat.getMainExecutor(ctx))
                        previewView
                    },
                    modifier = Modifier.fillMaxSize()
                )

                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(Color.Black.copy(alpha = 0.6f))
                        .padding(12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Column(Modifier.weight(1f)) {
                        Text("Escáner continuo hacia LexPOS", color = Color.White, fontWeight = FontWeight.Bold)
                        if (lastCode.isNotBlank()) {
                            Text("Enviado: $lastCode", color = Color(0xFF34D399), fontWeight = FontWeight.SemiBold)
                        }
                    }
                    IconButton(onClick = onDismiss) {
                        Icon(Icons.Rounded.Close, contentDescription = "Cerrar", tint = Color.White)
                    }
                }
            }
        }
    }
}

@Composable
private fun QrScannerDialog(
    onDismiss: () -> Unit,
    onQrDetected: (String) -> Unit
) {
    val lifecycleOwner = LocalLifecycleOwner.current
    val analyzerExecutor = remember { Executors.newSingleThreadExecutor() }
    var handled by remember { mutableStateOf(false) }

    DisposableEffect(Unit) {
        onDispose { analyzerExecutor.shutdown() }
    }

    Dialog(onDismissRequest = onDismiss) {
        Surface(
            shape = RoundedCornerShape(20.dp),
            color = Color.Black,
            modifier = Modifier
                .fillMaxWidth()
                .height(420.dp)
        ) {
            Box(Modifier.fillMaxSize()) {
                AndroidView(
                    factory = { ctx ->
                        val previewView = PreviewView(ctx)
                        val cameraProviderFuture = ProcessCameraProvider.getInstance(ctx)
                        cameraProviderFuture.addListener({
                            val cameraProvider = cameraProviderFuture.get()
                            val preview = Preview.Builder().build().apply {
                                surfaceProvider = previewView.surfaceProvider
                            }
                            val analysis = ImageAnalysis.Builder()
                                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                                .build()
                                .apply {
                                    setAnalyzer(analyzerExecutor) { image ->
                                        try {
                                            if (!handled) {
                                                val decoded = QrCodeHelper.decodeQrFromImageProxy(image)
                                                if (!decoded.isNullOrBlank() &&
                                                    (decoded.startsWith("lexalerts://") || decoded.startsWith("lexcaja://"))
                                                ) {
                                                    handled = true
                                                    previewView.post { onQrDetected(decoded) }
                                                }
                                            }
                                        } finally {
                                            image.close()
                                        }
                                    }
                                }

                            runCatching {
                                cameraProvider.unbindAll()
                                cameraProvider.bindToLifecycle(
                                    lifecycleOwner,
                                    CameraSelector.DEFAULT_BACK_CAMERA,
                                    preview,
                                    analysis
                                )
                            }
                        }, ContextCompat.getMainExecutor(ctx))
                        previewView
                    },
                    modifier = Modifier.fillMaxSize()
                )

                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(Color.Black.copy(alpha = 0.55f))
                        .padding(12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Text("Apunta al QR del Principal", color = Color.White, fontWeight = FontWeight.Bold)
                    IconButton(onClick = onDismiss) {
                        Icon(Icons.Rounded.Close, contentDescription = "Cerrar", tint = Color.White)
                    }
                }
            }
        }
    }
}
