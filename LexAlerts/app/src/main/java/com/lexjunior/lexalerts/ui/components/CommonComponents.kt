package com.lexjunior.lexalerts.ui.components

import android.app.Activity
import android.content.Intent
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.AccountBalanceWallet
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.DateRange
import androidx.compose.material.icons.rounded.Fingerprint
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Payments
import androidx.compose.material.icons.rounded.Security
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.DatePickerDialog
import androidx.compose.material3.DateRangePicker
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberDateRangePickerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.core.graphics.drawable.toBitmap
import com.lexjunior.lexalerts.R
import com.lexjunior.lexalerts.data.preferences.PinVerifyResult
import com.lexjunior.lexalerts.domain.model.DateFilterPreset
import com.lexjunior.lexalerts.domain.model.DateRangeSelection
import com.lexjunior.lexalerts.domain.model.ThemeMode
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.security.PinCrypto
import com.lexjunior.lexalerts.service.DeviceAuthHelper
import com.lexjunior.lexalerts.ui.theme.LocalLexColors
import kotlinx.coroutines.delay
import java.time.Instant
import java.time.ZoneOffset
import java.util.concurrent.ConcurrentHashMap

/**
 * Insignia oficial de Lex Alerts alineada a la identidad visual de LexJunior.
 */
@Composable
fun LexAlertsBrandLogo(
    modifier: Modifier = Modifier,
    size: Dp = 40.dp
) {
    val lexColors = LocalLexColors.current
    val shape = RoundedCornerShape(11.dp)
    Box(
        modifier = modifier
            .size(size)
            .clip(shape)
            .border(1.dp, lexColors.cardBorder, shape),
        contentAlignment = Alignment.Center
    ) {
        Image(
            painter = painterResource(R.drawable.ic_launcher_background),
            contentDescription = null,
            contentScale = ContentScale.Crop,
            modifier = Modifier.fillMaxSize()
        )
        Image(
            painter = painterResource(R.drawable.ic_launcher_foreground),
            contentDescription = "Logo Lex Alerts",
            contentScale = ContentScale.Fit,
            modifier = Modifier
                .fillMaxSize()
                .graphicsLayer(scaleX = 1.48f, scaleY = 1.48f)
        )
    }
}

@Composable
fun LexCard(
    modifier: Modifier = Modifier,
    content: @Composable ColumnScope.() -> Unit
) {
    val lexColors = LocalLexColors.current
    Card(
        modifier = modifier.fillMaxWidth(),
        shape = RoundedCornerShape(18.dp),
        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
        border = BorderStroke(1.dp, lexColors.cardBorder),
        elevation = CardDefaults.cardElevation(defaultElevation = 0.dp)
    ) {
        Column(
            modifier = Modifier.padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
            content = content
        )
    }
}

@Composable
fun ThemePreviewGrid(
    selected: ThemeMode,
    onSelect: (ThemeMode) -> Unit,
    modifier: Modifier = Modifier
) {
    val lexColors = LocalLexColors.current
    Row(
        modifier = modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        ThemeMode.entries.forEach { mode ->
            val isSelected = selected == mode
            val (bg, card, accent, textTint) = when (mode) {
                ThemeMode.LEX_LIGHT -> listOf(Color(0xFFF6F7F9), Color.White, Color(0xFFEA580C), Color(0xFF111827))
                ThemeMode.LEX_DARK -> listOf(Color(0xFF0B0C10), Color(0xFF14161D), Color(0xFFF97316), Color(0xFFF3F4F6))
                ThemeMode.GRAPHITE -> listOf(Color(0xFF111317), Color(0xFF191C23), Color(0xFFD97706), Color(0xFFF1F5F9))
            }

            Surface(
                modifier = Modifier
                    .weight(1f)
                    .clip(RoundedCornerShape(16.dp))
                    .clickable { onSelect(mode) },
                shape = RoundedCornerShape(16.dp),
                color = MaterialTheme.colorScheme.surface,
                border = BorderStroke(
                    width = if (isSelected) 2.dp else 1.dp,
                    color = if (isSelected) MaterialTheme.colorScheme.primary else lexColors.cardBorder
                )
            ) {
                Column(
                    modifier = Modifier.padding(10.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    // Mini mockup visual realista del tema
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(74.dp)
                            .clip(RoundedCornerShape(10.dp))
                            .background(bg)
                            .border(1.dp, lexColors.cardBorder.copy(alpha = 0.6f), RoundedCornerShape(10.dp))
                            .padding(8.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(18.dp)
                                .clip(RoundedCornerShape(5.dp))
                                .background(accent)
                        )
                        Row(horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                            Box(
                                modifier = Modifier
                                    .weight(1f)
                                    .height(16.dp)
                                    .clip(RoundedCornerShape(4.dp))
                                    .background(card)
                            )
                            Box(
                                modifier = Modifier
                                    .weight(1f)
                                    .height(16.dp)
                                    .clip(RoundedCornerShape(4.dp))
                                    .background(card)
                            )
                        }
                        Box(
                            modifier = Modifier
                                .fillMaxWidth(0.7f)
                                .height(8.dp)
                                .clip(RoundedCornerShape(4.dp))
                                .background(textTint.copy(alpha = 0.2f))
                        )
                    }

                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text(
                            text = when (mode) {
                                ThemeMode.LEX_LIGHT -> "Claro"
                                ThemeMode.LEX_DARK -> "Oscuro"
                                ThemeMode.GRAPHITE -> "Grafito"
                            },
                            fontWeight = FontWeight.SemiBold,
                            style = MaterialTheme.typography.labelLarge
                        )
                        if (isSelected) {
                            Icon(
                                imageVector = Icons.Rounded.CheckCircle,
                                contentDescription = "Seleccionado",
                                tint = MaterialTheme.colorScheme.primary,
                                modifier = Modifier.size(16.dp)
                            )
                        } else {
                            Box(
                                modifier = Modifier
                                    .size(14.dp)
                                    .border(1.dp, lexColors.cardBorder, CircleShape)
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
fun ProminentDisclosureCard(modifier: Modifier = Modifier) {
    val lexColors = LocalLexColors.current
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, lexColors.cardBorder)
    ) {
        Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(
                    imageVector = Icons.Rounded.Security,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.primary
                )
                Spacer(Modifier.width(8.dp))
                Text(
                    text = "Declaración Clara de Privacidad",
                    style = MaterialTheme.typography.titleMedium
                )
            }
            Text(
                text = "Lex Alerts solicita Acceso a Notificaciones únicamente para leer el título, remitente y monto de confirmaciones de pago de las billeteras que tú elijas (ej. Yape, Plin, BBVA, Agora, Lemon Cash).",
                style = MaterialTheme.typography.bodyMedium
            )
            Text(
                text = "• Procesamiento 100% local en tu teléfono.\n" +
                    "• Cero nube, cero Firebase, cero anuncios.\n" +
                    "• Chats personales, códigos OTP y promociones son descartados sin guardarse.",
                style = MaterialTheme.typography.bodyMedium,
                color = lexColors.mutedText
            )
        }
    }
}

private enum class PinModalStage {
    ENTER_PIN,
    RECOVERY_METHODS,
    SET_NEW_PIN
}

@Composable
fun VerifyPinDialog(
    title: String = "Ingresa tu PIN",
    subtitle: String = "Protección de privacidad",
    securityQuestion: String = "",
    onDismiss: () -> Unit,
    onVerify: (String) -> PinVerifyResult,
    onVerifySecurityAnswer: (String) -> PinVerifyResult = { PinVerifyResult.Invalid(0) },
    onResetPinAfterRecovery: (String?) -> Boolean = { false },
    onSuccess: () -> Unit
) {
    val context = LocalContext.current
    val deviceSecure = remember { DeviceAuthHelper.isDeviceSecure(context) }
    val hasQuestion = securityQuestion.isNotBlank()

    var stage by remember { mutableStateOf(PinModalStage.ENTER_PIN) }
    var pin by remember { mutableStateOf("") }
    var recoveryAnswer by remember { mutableStateOf("") }
    var newPin by remember { mutableStateOf("") }
    var confirmPin by remember { mutableStateOf("") }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    var lockSecondsRemaining by remember { mutableLongStateOf(0L) }

    val deviceCredentialLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.StartActivityForResult()
    ) { result ->
        if (result.resultCode == Activity.RESULT_OK) {
            errorMsg = null
            stage = PinModalStage.SET_NEW_PIN
        } else {
            errorMsg = "Verificación del dispositivo cancelada."
        }
    }

    LaunchedEffect(lockSecondsRemaining) {
        if (lockSecondsRemaining > 0L) {
            delay(1_000L)
            lockSecondsRemaining = (lockSecondsRemaining - 1L).coerceAtLeast(0L)
        }
    }

    when (stage) {
        PinModalStage.ENTER_PIN -> {
            AlertDialog(
                onDismissRequest = onDismiss,
                icon = { Icon(Icons.Rounded.Lock, contentDescription = null) },
                title = { Text(title) },
                text = {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(subtitle, style = MaterialTheme.typography.bodyMedium)
                        OutlinedTextField(
                            value = pin,
                            onValueChange = { next ->
                                if (next.length <= 6 && next.all { it.isDigit() }) {
                                    pin = next
                                    errorMsg = null
                                }
                            },
                            label = { Text("PIN (4 a 6 dígitos)") },
                            visualTransformation = PasswordVisualTransformation(),
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                            singleLine = true,
                            isError = errorMsg != null,
                            modifier = Modifier.fillMaxWidth()
                        )
                        if (lockSecondsRemaining > 0L) {
                            Text(
                                text = "Bloqueado temporalmente por seguridad ($lockSecondsRemaining s).",
                                color = MaterialTheme.colorScheme.error,
                                style = MaterialTheme.typography.labelMedium
                            )
                        } else if (errorMsg != null) {
                            Text(
                                text = errorMsg!!,
                                color = MaterialTheme.colorScheme.error,
                                style = MaterialTheme.typography.labelMedium
                            )
                        }
                        if (deviceSecure || hasQuestion) {
                            TextButton(
                                onClick = {
                                    errorMsg = null
                                    stage = PinModalStage.RECOVERY_METHODS
                                },
                                modifier = Modifier.align(Alignment.End)
                            ) {
                                Text("¿Olvidaste tu PIN?")
                            }
                        }
                    }
                },
                confirmButton = {
                    Button(
                        onClick = {
                            when (val res = onVerify(pin)) {
                                PinVerifyResult.Success -> onSuccess()
                                is PinVerifyResult.Invalid -> {
                                    errorMsg = "PIN incorrecto. Te quedan ${res.attemptsRemainingBeforeLock} intentos."
                                }
                                is PinVerifyResult.LockedOut -> {
                                    lockSecondsRemaining = res.remainingSeconds
                                    errorMsg = null
                                }
                            }
                        },
                        enabled = pin.length >= 4 && lockSecondsRemaining <= 0L
                    ) {
                        Text("Desbloquear")
                    }
                },
                dismissButton = {
                    TextButton(onClick = onDismiss) { Text("Cancelar") }
                }
            )
        }

        PinModalStage.RECOVERY_METHODS -> {
            AlertDialog(
                onDismissRequest = onDismiss,
                icon = { Icon(Icons.Rounded.Security, contentDescription = null) },
                title = { Text("Recuperar PIN") },
                text = {
                    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        Text(
                            "Verifica tu identidad localmente para crear un PIN nuevo.",
                            style = MaterialTheme.typography.bodyMedium
                        )
                        if (deviceSecure) {
                            Button(
                                onClick = {
                                    errorMsg = null
                                    DeviceAuthHelper.authenticateOwner(
                                        context = context,
                                        title = "Verificar identidad",
                                        subtitle = "Confirma tu huella o bloqueo del teléfono para restablecer el PIN",
                                        onSuccess = { stage = PinModalStage.SET_NEW_PIN },
                                        onLaunchFallbackIntent = { intent -> deviceCredentialLauncher.launch(intent) },
                                        onError = { msg -> errorMsg = msg }
                                    )
                                },
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Icon(Icons.Rounded.Fingerprint, contentDescription = null)
                                Spacer(Modifier.width(8.dp))
                                Text("Usar huella / bloqueo del teléfono")
                            }
                        }
                        if (hasQuestion) {
                            Text(securityQuestion, fontWeight = FontWeight.SemiBold)
                            OutlinedTextField(
                                value = recoveryAnswer,
                                onValueChange = {
                                    recoveryAnswer = it
                                    errorMsg = null
                                },
                                label = { Text("Tu respuesta") },
                                singleLine = true,
                                modifier = Modifier.fillMaxWidth()
                            )
                            OutlinedButton(
                                onClick = {
                                    when (val res = onVerifySecurityAnswer(recoveryAnswer)) {
                                        PinVerifyResult.Success -> {
                                            errorMsg = null
                                            stage = PinModalStage.SET_NEW_PIN
                                        }
                                        is PinVerifyResult.Invalid -> {
                                            errorMsg = "Respuesta incorrecta. Intentos restantes: ${res.attemptsRemainingBeforeLock}."
                                        }
                                        is PinVerifyResult.LockedOut -> {
                                            lockSecondsRemaining = res.remainingSeconds
                                            errorMsg = "Bloqueado temporalmente (${res.remainingSeconds} s)."
                                        }
                                    }
                                },
                                enabled = recoveryAnswer.trim().length >= 3 && lockSecondsRemaining <= 0L,
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Text("Verificar respuesta")
                            }
                        }
                        if (errorMsg != null) {
                            Text(errorMsg!!, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.labelMedium)
                        }
                    }
                },
                confirmButton = {
                    TextButton(onClick = {
                        errorMsg = null
                        stage = PinModalStage.ENTER_PIN
                    }) {
                        Text("Volver")
                    }
                },
                dismissButton = {
                    TextButton(onClick = onDismiss) { Text("Cancelar") }
                }
            )
        }

        PinModalStage.SET_NEW_PIN -> {
            AlertDialog(
                onDismissRequest = onDismiss,
                title = { Text("Define un nuevo PIN") },
                text = {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text("Identidad confirmada. Ingresa tu nuevo PIN o desactívalo.", style = MaterialTheme.typography.bodyMedium)
                        OutlinedTextField(
                            value = newPin,
                            onValueChange = { if (it.length <= 6 && it.all(Char::isDigit)) newPin = it },
                            label = { Text("Nuevo PIN (4 a 6 dígitos)") },
                            visualTransformation = PasswordVisualTransformation(),
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                            singleLine = true,
                            modifier = Modifier.fillMaxWidth()
                        )
                        OutlinedTextField(
                            value = confirmPin,
                            onValueChange = { if (it.length <= 6 && it.all(Char::isDigit)) confirmPin = it },
                            label = { Text("Confirmar PIN") },
                            visualTransformation = PasswordVisualTransformation(),
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                            singleLine = true,
                            modifier = Modifier.fillMaxWidth()
                        )
                        if (errorMsg != null) {
                            Text(errorMsg!!, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.labelMedium)
                        }
                        OutlinedButton(
                            onClick = {
                                if (onResetPinAfterRecovery(null)) onSuccess()
                            },
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text("Desactivar PIN por ahora")
                        }
                    }
                },
                confirmButton = {
                    Button(onClick = {
                        when {
                            !PinCrypto.isValidPinFormat(newPin) -> errorMsg = "Usa entre 4 y 6 números"
                            newPin != confirmPin -> errorMsg = "Los códigos no coinciden"
                            onResetPinAfterRecovery(newPin) -> onSuccess()
                            else -> errorMsg = "No se pudo actualizar el PIN"
                        }
                    }) {
                        Text("Guardar PIN")
                    }
                },
                dismissButton = {
                    TextButton(onClick = onDismiss) { Text("Cancelar") }
                }
            )
        }
    }
}

private val PRESET_SECURITY_QUESTIONS = listOf(
    "¿Nombre de tu primera mascota?",
    "¿En qué ciudad naciste?",
    "¿Nombre de tu primer colegio?",
    "¿Apodo de tu mejor amigo?"
)

@Composable
fun SetupPinDialog(
    hasExistingPin: Boolean,
    existingQuestion: String = "",
    onDismiss: () -> Unit,
    onSavePin: (pin: String, securityQuestion: String, securityAnswer: String) -> Unit,
    onRemovePin: () -> Unit
) {
    val context = LocalContext.current
    val deviceSecure = remember { DeviceAuthHelper.isDeviceSecure(context) }

    var newPin by remember { mutableStateOf("") }
    var confirmPin by remember { mutableStateOf("") }
    var selectedQuestion by remember {
        mutableStateOf(existingQuestion.ifBlank { PRESET_SECURITY_QUESTIONS.first() })
    }
    var customQuestionMode by remember {
        mutableStateOf(existingQuestion.isNotBlank() && existingQuestion !in PRESET_SECURITY_QUESTIONS)
    }
    var securityAnswer by remember { mutableStateOf("") }
    var errorMsg by remember { mutableStateOf<String?>(null) }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(if (hasExistingPin) "Cambiar PIN de Privacidad" else "Crear PIN de Privacidad") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    "Protege el monto total recibido (S/ ****), ajustes o exportaciones.",
                    style = MaterialTheme.typography.bodyMedium
                )
                OutlinedTextField(
                    value = newPin,
                    onValueChange = { if (it.length <= 6 && it.all { c -> c.isDigit() }) newPin = it },
                    label = { Text("Nuevo PIN (4 a 6 dígitos)") },
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                OutlinedTextField(
                    value = confirmPin,
                    onValueChange = { if (it.length <= 6 && it.all { c -> c.isDigit() }) confirmPin = it },
                    label = { Text("Confirmar PIN") },
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )

                Text(
                    text = if (deviceSecure) {
                        "Recuperación: huella/PIN del teléfono activo + pregunta de respaldo (opcional)"
                    } else {
                        "Pregunta de seguridad (obligatoria: tu teléfono no tiene bloqueo de pantalla)"
                    },
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.primary
                )

                Row(
                    modifier = Modifier.horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    PRESET_SECURITY_QUESTIONS.forEachIndexed { index, q ->
                        FilterChip(
                            selected = !customQuestionMode && selectedQuestion == q,
                            onClick = {
                                customQuestionMode = false
                                selectedQuestion = q
                            },
                            label = { Text("Pregunta ${index + 1}") }
                        )
                    }
                    FilterChip(
                        selected = customQuestionMode,
                        onClick = {
                            customQuestionMode = true
                            if (selectedQuestion in PRESET_SECURITY_QUESTIONS) selectedQuestion = ""
                        },
                        label = { Text("Propia") }
                    )
                }

                if (customQuestionMode) {
                    OutlinedTextField(
                        value = selectedQuestion,
                        onValueChange = { selectedQuestion = it },
                        label = { Text("Tu pregunta secreta") },
                        singleLine = true,
                        modifier = Modifier.fillMaxWidth()
                    )
                } else {
                    Text(selectedQuestion, style = MaterialTheme.typography.bodySmall, fontWeight = FontWeight.Medium)
                }

                OutlinedTextField(
                    value = securityAnswer,
                    onValueChange = { securityAnswer = it },
                    label = { Text(if (existingQuestion.isNotBlank()) "Nueva respuesta (dejar vacío para conservar)" else "Respuesta de seguridad") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )

                if (errorMsg != null) Text(errorMsg!!, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.labelMedium)
                if (hasExistingPin) {
                    OutlinedButton(
                        onClick = {
                            onRemovePin()
                            onDismiss()
                        },
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text("Desactivar PIN")
                    }
                }
            }
        },
        confirmButton = {
            Button(
                onClick = {
                    val cleanQ = selectedQuestion.trim()
                    val cleanA = securityAnswer.trim()
                    val needsQuestion = !deviceSecure && existingQuestion.isBlank()
                    when {
                        !PinCrypto.isValidPinFormat(newPin) -> errorMsg = "Usa entre 4 y 6 números"
                        newPin != confirmPin -> errorMsg = "Los códigos no coinciden"
                        needsQuestion && (cleanQ.isBlank() || !PinCrypto.isValidSecurityAnswer(cleanA)) ->
                            errorMsg = "Configura pregunta y respuesta (mín. 3 letras) para poder recuperar el PIN"
                        cleanA.isNotBlank() && (!PinCrypto.isValidSecurityAnswer(cleanA) || cleanQ.isBlank()) ->
                            errorMsg = "La pregunta y respuesta deben tener al menos 3 caracteres"
                        else -> {
                            onSavePin(newPin, if (cleanA.isNotBlank()) cleanQ else "", cleanA)
                            onDismiss()
                        }
                    }
                }
            ) {
                Text("Guardar PIN")
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("Cancelar") }
        }
    )
}

@Composable
fun ManualSaleDialog(
    onDismiss: () -> Unit,
    onSave: (amount: String, customer: String, note: String) -> Unit
) {
    var amount by remember { mutableStateOf("") }
    var customer by remember { mutableStateOf("") }
    var note by remember { mutableStateOf("") }

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Registrar Venta en Efectivo") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(
                    value = amount,
                    onValueChange = { input ->
                        amount = input.filter { it.isDigit() || it == '.' || it == ',' }
                    },
                    label = { Text("Monto en Soles (ej. 25.50)") },
                    prefix = { Text("S/ ") },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal),
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                OutlinedTextField(
                    value = customer,
                    onValueChange = { customer = it },
                    label = { Text("Cliente o descripción (opcional)") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                OutlinedTextField(
                    value = note,
                    onValueChange = { note = it },
                    label = { Text("Nota breve (opcional)") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth()
                )
                Spacer(Modifier.height(2.dp))
            }
        },
        confirmButton = {
            Button(
                onClick = {
                    onSave(amount, customer, note)
                    onDismiss()
                },
                enabled = (amount.replace(',', '.').toDoubleOrNull() ?: 0.0) > 0.0
            ) {
                Text("Guardar")
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("Cancelar") }
        }
    )
}

private class CachedAppIcon(val bitmap: ImageBitmap?)

private val walletIconCache = ConcurrentHashMap<String, CachedAppIcon>()

/**
 * Obtiene dinámicamente desde Android PackageManager el ícono real de la billetera
 * instalada en el teléfono (sin incrustar logos con derechos de marca dentro del APK).
 */
@Composable
fun WalletAppIconBadge(
    wallet: WalletProvider,
    sourcePackage: String = "",
    size: Dp = 42.dp,
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val accentColor = Color(wallet.accentHex)
    val iconBitmap = remember(wallet, sourcePackage) {
        val candidates = buildList {
            if (sourcePackage.isNotBlank() && sourcePackage != context.packageName) add(sourcePackage)
            addAll(wallet.packageNames)
        }.distinct()
        var found: ImageBitmap? = null
        for (pkg in candidates) {
            val cached = walletIconCache[pkg]
            if (cached != null) {
                if (cached.bitmap != null) {
                    found = cached.bitmap
                    break
                }
                continue
            }
            val loaded = runCatching {
                val drawable = context.packageManager.getApplicationIcon(pkg)
                drawable.toBitmap(width = 96, height = 96).asImageBitmap()
            }.getOrNull()
            walletIconCache[pkg] = CachedAppIcon(loaded)
            if (loaded != null) {
                found = loaded
                break
            }
        }
        found
    }

    val shape = RoundedCornerShape(12.dp)
    if (iconBitmap != null) {
        Image(
            bitmap = iconBitmap,
            contentDescription = wallet.displayName,
            contentScale = ContentScale.Crop,
            modifier = modifier
                .size(size)
                .clip(shape)
        )
    } else {
        Surface(
            color = accentColor.copy(alpha = 0.14f),
            shape = shape,
            modifier = modifier.size(size)
        ) {
            Box(contentAlignment = Alignment.Center) {
                Icon(
                    imageVector = if (wallet == WalletProvider.MANUAL_CASH) {
                        Icons.Rounded.Payments
                    } else {
                        Icons.Rounded.AccountBalanceWallet
                    },
                    contentDescription = wallet.displayName,
                    tint = accentColor,
                    modifier = Modifier.size(size * 0.5f)
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DateRangeFilterButton(
    selection: DateRangeSelection,
    onSelect: (DateRangeSelection) -> Unit,
    modifier: Modifier = Modifier,
    compactAllLabel: Boolean = false
) {
    val lexColors = LocalLexColors.current
    var expanded by remember { mutableStateOf(false) }
    var showCustomPicker by remember { mutableStateOf(false) }

    val isActive = selection.preset != DateFilterPreset.ALL
    Box(modifier = modifier) {
        Surface(
            color = if (isActive) lexColors.chipSelectedBg else MaterialTheme.colorScheme.surface,
            border = BorderStroke(
                1.dp,
                if (isActive) MaterialTheme.colorScheme.primary else lexColors.cardBorder
            ),
            shape = RoundedCornerShape(12.dp),
            modifier = Modifier
                .fillMaxWidth()
                .height(38.dp)
                .clickable { expanded = true }
        ) {
            Row(
                modifier = Modifier.padding(horizontal = 10.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(5.dp)
            ) {
                Icon(
                    imageVector = Icons.Rounded.DateRange,
                    contentDescription = null,
                    tint = if (isActive) lexColors.chipSelectedText else lexColors.mutedText,
                    modifier = Modifier.size(16.dp)
                )
                Text(
                    text = selection.displayLabel(compactAll = compactAllLabel),
                    style = MaterialTheme.typography.labelLarge,
                    color = if (isActive) lexColors.chipSelectedText else MaterialTheme.colorScheme.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f)
                )
                Icon(
                    imageVector = Icons.Rounded.KeyboardArrowDown,
                    contentDescription = null,
                    tint = if (isActive) lexColors.chipSelectedText else lexColors.mutedText,
                    modifier = Modifier.size(16.dp)
                )
            }
        }

        DropdownMenu(
            expanded = expanded,
            onDismissRequest = { expanded = false }
        ) {
            DateFilterPreset.entries.forEach { preset ->
                DropdownMenuItem(
                    text = {
                        Text(
                            text = preset.label,
                            fontWeight = if (selection.preset == preset) FontWeight.Bold else FontWeight.Normal,
                            color = if (selection.preset == preset) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface
                        )
                    },
                    onClick = {
                        expanded = false
                        if (preset == DateFilterPreset.CUSTOM) {
                            showCustomPicker = true
                        } else {
                            onSelect(DateRangeSelection(preset = preset))
                        }
                    }
                )
            }
        }
    }

    if (showCustomPicker) {
        val pickerState = rememberDateRangePickerState()
        DatePickerDialog(
            onDismissRequest = { showCustomPicker = false },
            confirmButton = {
                TextButton(
                    onClick = {
                        val startMs = pickerState.selectedStartDateMillis
                        val endMs = pickerState.selectedEndDateMillis ?: startMs
                        if (startMs != null && endMs != null) {
                            val startDate = Instant.ofEpochMilli(startMs).atZone(ZoneOffset.UTC).toLocalDate()
                            val endDate = Instant.ofEpochMilli(endMs).atZone(ZoneOffset.UTC).toLocalDate()
                            onSelect(
                                DateRangeSelection(
                                    preset = DateFilterPreset.CUSTOM,
                                    customStartDate = startDate,
                                    customEndDate = endDate
                                )
                            )
                        }
                        showCustomPicker = false
                    },
                    enabled = pickerState.selectedStartDateMillis != null
                ) {
                    Text("Aplicar")
                }
            },
            dismissButton = {
                TextButton(onClick = { showCustomPicker = false }) {
                    Text("Cancelar")
                }
            }
        ) {
            DateRangePicker(
                state = pickerState,
                title = {
                    Text(
                        text = "Selecciona rango de fechas",
                        modifier = Modifier.padding(start = 16.dp, top = 16.dp)
                    )
                },
                modifier = Modifier.weight(1f, fill = false)
            )
        }
    }
}
