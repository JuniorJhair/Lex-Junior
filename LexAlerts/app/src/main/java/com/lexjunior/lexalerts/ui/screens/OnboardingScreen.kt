package com.lexjunior.lexalerts.ui.screens

import android.Manifest
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.BatteryChargingFull
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.Headphones
import androidx.compose.material.icons.rounded.NotificationsActive
import androidx.compose.material.icons.rounded.Person
import androidx.compose.material.icons.rounded.RecordVoiceOver
import androidx.compose.material.icons.rounded.RocketLaunch
import androidx.compose.material.icons.rounded.SettingsApplications
import androidx.compose.material.icons.rounded.Storefront
import androidx.compose.material.icons.rounded.WarningAmber
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.service.DeviceManufacturer
import com.lexjunior.lexalerts.service.OEMStabilityHelper
import com.lexjunior.lexalerts.ui.DashboardUiState
import com.lexjunior.lexalerts.ui.components.LexAlertsBrandLogo
import com.lexjunior.lexalerts.ui.components.LexCard
import com.lexjunior.lexalerts.ui.components.ProminentDisclosureCard
import com.lexjunior.lexalerts.ui.theme.LocalLexColors

@Composable
fun OnboardingScreen(
    state: DashboardUiState,
    onSelectUsageMode: (UsageMode) -> Unit,
    onToggleHeadphonesOnly: (Boolean) -> Unit,
    onToggleEphemeralOnly: (Boolean) -> Unit,
    onAcceptDisclosure: () -> Unit,
    onSaveBusinessName: (String, String) -> Unit,
    onRefreshHealth: () -> Unit,
    onTestVoice: () -> Unit,
    onFinish: () -> Unit,
    onOpenLanPairingInstead: () -> Unit,
    initialStep: Int = 0,
    allowCancel: Boolean = false,
    onCancel: () -> Unit = {}
) {
    val context = LocalContext.current
    val lexColors = LocalLexColors.current
    val lifecycleOwner = LocalLifecycleOwner.current

    var step by remember(initialStep) { mutableIntStateOf(initialStep.coerceIn(0, 3)) }
    var businessName by remember(state.settings.businessName) {
        mutableStateOf(if (state.settings.businessName == "Mi Negocio") "" else state.settings.businessName)
    }

    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) onRefreshHealth()
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    val notificationPermissionLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission()
    ) {
        onRefreshHealth()
    }

    val health = state.health
    val selectedMode = state.settings.usageMode

    Scaffold(
        contentWindowInsets = WindowInsets.systemBars.union(WindowInsets.displayCutout)
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .consumeWindowInsets(padding)
                .imePadding()
                .padding(20.dp)
                .verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(16.dp)
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.fillMaxWidth()
            ) {
                LexAlertsBrandLogo(size = 46.dp)
                Spacer(Modifier.width(12.dp))
                Column(Modifier.weight(1f)) {
                    Text("Lex Alerts", style = MaterialTheme.typography.headlineMedium)
                    Text(
                        "Familia LexJunior • 100% Gratis y Local",
                        style = MaterialTheme.typography.bodyMedium,
                        color = lexColors.mutedText
                    )
                }
                if (allowCancel) {
                    TextButton(onClick = onCancel) {
                        Text("Volver")
                    }
                }
            }

            LinearProgressIndicator(
                progress = { (step + 1) / 4f },
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(8.dp))
            )

            when (step) {
                0 -> {
                    Text("¿Cómo usarás Lex Alerts?", style = MaterialTheme.typography.titleLarge)
                    Text(
                        "Escucha al instante tus pagos de Yape, Plin, BBVA, BCP, Scotiabank, Sip/Agora, Lemon Cash e Izipay. Sin suscripciones ni nube.",
                        style = MaterialTheme.typography.bodyMedium,
                        color = lexColors.mutedText
                    )

                    ModeChoiceCard(
                        selected = selectedMode == UsageMode.BUSINESS,
                        icon = Icons.Rounded.Storefront,
                        title = "Modo Negocio",
                        description = "Para bodegas, restaurantes y comercios. Incluye ventas del día, registro de efectivo, cierres PDF/Excel, PIN y Satélite/Multicaja Wi-Fi.",
                        onClick = { onSelectUsageMode(UsageMode.BUSINESS) }
                    )

                    ModeChoiceCard(
                        selected = selectedMode == UsageMode.PERSONAL,
                        icon = Icons.Rounded.Person,
                        title = "Modo Personal",
                        description = "Notificador limpio para uso diario. Avisa tus pagos sin opciones de caja, con modo solo audífonos e historial simple opcional.",
                        onClick = { onSelectUsageMode(UsageMode.PERSONAL) }
                    )

                    if (selectedMode == UsageMode.BUSINESS) {
                        OutlinedTextField(
                            value = businessName,
                            onValueChange = { businessName = it },
                            label = { Text("Nombre de tu negocio (opcional)") },
                            placeholder = { Text("Ej. Chocodetalles") },
                            singleLine = true,
                            shape = RoundedCornerShape(14.dp),
                            modifier = Modifier.fillMaxWidth()
                        )
                    } else {
                        LexCard {
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Icon(Icons.Rounded.Headphones, contentDescription = null, tint = MaterialTheme.colorScheme.primary)
                                Spacer(Modifier.width(10.dp))
                                Column(Modifier.weight(1f)) {
                                    Text("Hablar solo con audífonos", fontWeight = FontWeight.SemiBold)
                                    Text(
                                        "Evita que suene en la calle si no tienes auriculares o Bluetooth",
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = lexColors.mutedText
                                    )
                                }
                                Switch(
                                    checked = state.settings.speakOnlyWithHeadphones,
                                    onCheckedChange = onToggleHeadphonesOnly
                                )
                            }

                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Column(Modifier.weight(1f)) {
                                    Text("Solo Alerta (sin guardar historial)", fontWeight = FontWeight.SemiBold)
                                    Text(
                                        "Solo lee el pago en voz alta sin almacenarlo en la lista",
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = lexColors.mutedText
                                    )
                                }
                                Switch(
                                    checked = state.settings.ephemeralAlertOnly,
                                    onCheckedChange = onToggleEphemeralOnly
                                )
                            }
                        }
                    }

                    Button(
                        onClick = {
                            if (selectedMode == UsageMode.BUSINESS && businessName.isNotBlank()) {
                                onSaveBusinessName(businessName, state.settings.deviceAlias)
                            }
                            step = 1
                        },
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(50.dp)
                    ) {
                        Text("Continuar")
                    }

                    if (selectedMode == UsageMode.BUSINESS) {
                        TextButton(
                            onClick = onOpenLanPairingInstead,
                            modifier = Modifier.align(Alignment.CenterHorizontally)
                        ) {
                            Text("Conectar como Satélite / Caja Secundaria")
                        }
                    }
                }

                1 -> {
                    Text("1. Acceso a Notificaciones", style = MaterialTheme.typography.titleLarge)
                    ProminentDisclosureCard()

                    val postOk = health?.postNotificationsGranted == true
                    val listenerOk = health?.notificationListenerGranted == true

                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                        StatusTile(
                            title = "Avisos del Sistema",
                            subtitle = if (postOk) "Permitidos" else "Necesarios para avisarte y mantener el monitor activo",
                            ok = postOk
                        )
                        if (!postOk) {
                            OutlinedButton(
                                onClick = {
                                    notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                                },
                                shape = RoundedCornerShape(14.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Text("Permitir Avisos de Android")
                            }
                        }
                    }

                    StatusTile(
                        title = "Lector de Notificaciones",
                        subtitle = if (listenerOk) "Activado correctamente" else "Pendiente de activar",
                        ok = listenerOk
                    )

                    Button(
                        onClick = {
                            onAcceptDisclosure()
                            OEMStabilityHelper.openNotificationListenerSettings(context)
                        },
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(50.dp)
                    ) {
                        Icon(Icons.Rounded.NotificationsActive, contentDescription = null)
                        Spacer(Modifier.width(8.dp))
                        Text(if (listenerOk) "Revisar permiso" else "Aceptar y Activar Permiso")
                    }

                    if (!listenerOk && Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                        Surface(
                            color = lexColors.warningSoft,
                            shape = RoundedCornerShape(16.dp),
                            border = BorderStroke(1.dp, lexColors.warning.copy(alpha = 0.3f)),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Column(
                                modifier = Modifier.padding(14.dp),
                                verticalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                Text(
                                    "¿Aparece 'Ajuste restringido' en Android 13+?",
                                    fontWeight = FontWeight.Bold,
                                    color = lexColors.warning
                                )
                                Text(
                                    "1) Toca 'Abrir Info de App' -> 2) Pulsa los 3 puntos (⋮) arriba a la derecha -> 3) 'Permitir ajustes restringidos' -> 4) Regresa y activa Lex Alerts.",
                                    style = MaterialTheme.typography.bodyMedium
                                )
                                OutlinedButton(
                                    onClick = { OEMStabilityHelper.openAppDetailsForRestrictedSettings(context) },
                                    shape = RoundedCornerShape(12.dp)
                                ) {
                                    Icon(Icons.Rounded.SettingsApplications, contentDescription = null)
                                    Spacer(Modifier.width(6.dp))
                                    Text("Abrir Info de App")
                                }
                            }
                        }
                    }

                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                        OutlinedButton(
                            onClick = { step = 0 },
                            shape = RoundedCornerShape(14.dp),
                            modifier = Modifier.weight(1f)
                        ) { Text("Atrás") }
                        Button(
                            onClick = { step = 2 },
                            shape = RoundedCornerShape(14.dp),
                            modifier = Modifier.weight(1f)
                        ) { Text("Siguiente") }
                    }
                }

                2 -> {
                    Text("2. Estabilidad Anti-Cierre", style = MaterialTheme.typography.titleLarge)
                    Text(
                        "Evita que el ahorro de batería cierre Lex Alerts después de algunas horas:",
                        style = MaterialTheme.typography.bodyMedium,
                        color = lexColors.mutedText
                    )

                    val postOk = health?.postNotificationsGranted == true
                    val batteryOk = health?.ignoringBatteryOptimizations == true

                    StatusTile(
                        title = "Notificaciones del Sistema",
                        subtitle = if (postOk) "Permitidas" else "Requeridas para monitor y pruebas",
                        ok = postOk
                    )

                    if (!postOk && Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                        OutlinedButton(
                            onClick = {
                                notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                            },
                            shape = RoundedCornerShape(14.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text("Permitir Notificaciones")
                        }
                    }

                    StatusTile(
                        title = "Ahorro de Batería",
                        subtitle = if (batteryOk) "Sin restricciones" else "Recomendado: seleccionar Sin restricciones",
                        ok = batteryOk
                    )

                    if (!batteryOk && health?.manufacturer == DeviceManufacturer.XIAOMI_MIUI) {
                        Text(
                            text = "En Xiaomi/Redmi elige 'Sin restricciones'. Si se abre Información de la app, entra a Ahorro de batería → Sin restricciones.",
                            style = MaterialTheme.typography.bodyMedium,
                            color = lexColors.mutedText
                        )
                    }

                    Button(
                        onClick = { OEMStabilityHelper.openBatteryOptimizationSettings(context) },
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(50.dp)
                    ) {
                        Icon(Icons.Rounded.BatteryChargingFull, contentDescription = null)
                        Spacer(Modifier.width(8.dp))
                        Text("Configurar Batería")
                    }

                    val mfg = health?.manufacturer ?: DeviceManufacturer.STANDARD
                    if (mfg == DeviceManufacturer.XIAOMI_MIUI ||
                        mfg == DeviceManufacturer.OPPO_REALME ||
                        mfg == DeviceManufacturer.HUAWEI ||
                        mfg == DeviceManufacturer.VIVO
                    ) {
                        LexCard {
                            Text(
                                "Inicio Automático (${mfg.name.substringBefore('_')})",
                                fontWeight = FontWeight.Bold
                            )
                            Text(
                                "Activa el inicio automático para que siga atento tras reiniciar el celular.",
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText
                            )
                            OutlinedButton(
                                onClick = { OEMStabilityHelper.openOemAutostartSettings(context) },
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Text("Abrir Inicio Automático")
                            }
                        }
                    }

                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                        OutlinedButton(
                            onClick = { step = 1 },
                            shape = RoundedCornerShape(14.dp),
                            modifier = Modifier.weight(1f)
                        ) { Text("Atrás") }
                        Button(
                            onClick = { step = 3 },
                            shape = RoundedCornerShape(14.dp),
                            modifier = Modifier.weight(1f)
                        ) { Text("Siguiente") }
                    }
                }

                else -> {
                    Text("3. Prueba de Voz y Timbre", style = MaterialTheme.typography.titleLarge)
                    Text(
                        "Haz una simulación rápida para comprobar el sonido y lector sin sumar montos reales a tu caja (puedes ajustar voces luego en Ajustes).",
                        style = MaterialTheme.typography.bodyMedium,
                        color = lexColors.mutedText
                    )

                    Button(
                        onClick = onTestVoice,
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(50.dp)
                    ) {
                        Icon(Icons.Rounded.RecordVoiceOver, contentDescription = null)
                        Spacer(Modifier.width(8.dp))
                        Text("Probar Voz Ahora")
                    }

                    Spacer(Modifier.height(4.dp))

                    Button(
                        onClick = onFinish,
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(52.dp)
                    ) {
                        Icon(Icons.Rounded.RocketLaunch, contentDescription = null)
                        Spacer(Modifier.width(8.dp))
                        Text(if (selectedMode == UsageMode.PERSONAL) "Empezar a Usar Lex Alerts" else "Ir a Mi Negocio")
                    }

                    TextButton(
                        onClick = { step = 2 },
                        modifier = Modifier.align(Alignment.CenterHorizontally)
                    ) {
                        Text("Atrás")
                    }
                }
            }
        }
    }
}

@Composable
private fun ModeChoiceCard(
    selected: Boolean,
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    title: String,
    description: String,
    onClick: () -> Unit
) {
    val lexColors = LocalLexColors.current
    Surface(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(18.dp))
            .clickable(onClick = onClick),
        shape = RoundedCornerShape(18.dp),
        color = if (selected) lexColors.chipSelectedBg.copy(alpha = 0.55f) else MaterialTheme.colorScheme.surface,
        border = BorderStroke(
            width = if (selected) 2.dp else 1.dp,
            color = if (selected) MaterialTheme.colorScheme.primary else lexColors.cardBorder
        )
    ) {
        Row(
            modifier = Modifier.padding(16.dp),
            verticalAlignment = Alignment.Top
        ) {
            Surface(
                shape = RoundedCornerShape(12.dp),
                color = if (selected) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.surfaceVariant,
                modifier = Modifier.size(42.dp)
            ) {
                Icon(
                    imageVector = icon,
                    contentDescription = null,
                    tint = if (selected) MaterialTheme.colorScheme.onPrimary else lexColors.mutedText,
                    modifier = Modifier.padding(9.dp)
                )
            }
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(title, style = MaterialTheme.typography.titleMedium)
                    if (selected) {
                        Icon(
                            Icons.Rounded.CheckCircle,
                            contentDescription = "Seleccionado",
                            tint = MaterialTheme.colorScheme.primary,
                            modifier = Modifier.size(18.dp)
                        )
                    }
                }
                Text(description, style = MaterialTheme.typography.bodyMedium, color = lexColors.mutedText)
            }
        }
    }
}

@Composable
private fun StatusTile(title: String, subtitle: String, ok: Boolean) {
    val lexColors = LocalLexColors.current
    Surface(
        shape = RoundedCornerShape(14.dp),
        color = MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, if (ok) lexColors.emerald.copy(alpha = 0.4f) else lexColors.cardBorder),
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(
            modifier = Modifier.padding(14.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Icon(
                imageVector = if (ok) Icons.Rounded.CheckCircle else Icons.Rounded.WarningAmber,
                contentDescription = null,
                tint = if (ok) lexColors.emerald else lexColors.warning,
                modifier = Modifier.size(22.dp)
            )
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                Text(title, fontWeight = FontWeight.SemiBold)
                Text(subtitle, style = MaterialTheme.typography.bodyMedium, color = lexColors.mutedText)
            }
            Surface(
                color = if (ok) lexColors.emeraldSoft else lexColors.warningSoft,
                shape = RoundedCornerShape(8.dp)
            ) {
                Text(
                    text = if (ok) "Listo" else "Falta",
                    color = if (ok) lexColors.emerald else lexColors.warning,
                    style = MaterialTheme.typography.labelLarge,
                    modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
                )
            }
        }
    }
}
