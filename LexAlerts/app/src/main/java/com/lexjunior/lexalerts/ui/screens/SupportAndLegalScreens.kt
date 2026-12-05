package com.lexjunior.lexalerts.ui.screens

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.automirrored.rounded.OpenInNew
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.Favorite
import androidx.compose.material.icons.rounded.QrCode2
import androidx.compose.material.icons.rounded.Share
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.Star
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import com.lexjunior.lexalerts.BuildConfig
import com.lexjunior.lexalerts.domain.model.AppSettings
import com.lexjunior.lexalerts.network.QrCodeHelper
import com.lexjunior.lexalerts.ui.components.LexAlertsBrandLogo
import com.lexjunior.lexalerts.ui.components.LexCard
import com.lexjunior.lexalerts.ui.theme.LocalLexColors
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DonationsScreen(
    directDonationPhone: String,
    directDonationOwner: String,
    onBack: () -> Unit
) {
    val context = LocalContext.current
    val lexColors = LocalLexColors.current
    val snackbar = remember { SnackbarHostState() }
    val scope = rememberCoroutineScope()
    val yapeQrBitmap = remember {
        if (!BuildConfig.IS_PLAY_DISTRIBUTION) {
            QrCodeHelper.generateQrBitmap(AppSettings.OFFICIAL_YAPE_QR_PAYLOAD, 560)?.asImageBitmap()
        } else {
            null
        }
    }

    Scaffold(
        contentWindowInsets = WindowInsets.systemBars.union(WindowInsets.displayCutout),
        topBar = {
            TopAppBar(
                title = { Text("Apoyar a Lex Alerts") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Rounded.ArrowBack, contentDescription = "Volver")
                    }
                },
                windowInsets = TopAppBarDefaults.windowInsets.union(
                    WindowInsets.displayCutout.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Top)
                ),
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainerLow
                )
            )
        },
        snackbarHost = { SnackbarHost(snackbar) }
    ) { padding ->
        LazyColumn(
            modifier = Modifier.fillMaxSize().padding(padding),
            contentPadding = PaddingValues(16.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            item {
                LexCard {
                    Column(
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(10.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        LexAlertsBrandLogo(size = 56.dp)
                        Text("100% Gratis Para Todos", style = MaterialTheme.typography.titleLarge)
                        Text(
                            "Lex Alerts pertenece a la familia LexJunior. Todas sus funciones (Modo Personal, Modo Negocio, voces, horario, PIN, PDF/CSV y Satélite/Multicaja) son completamente gratuitas y sin anuncios.",
                            style = MaterialTheme.typography.bodyMedium,
                            color = lexColors.mutedText
                        )
                    }
                }
            }

            if (BuildConfig.IS_PLAY_DISTRIBUTION) {
                item {
                    LexCard {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(Icons.Rounded.Star, contentDescription = null, tint = lexColors.warning)
                            Spacer(Modifier.width(8.dp))
                            Text("Apóyanos en Google Play", style = MaterialTheme.typography.titleMedium)
                        }
                        Text(
                            "Tu calificación de 5 estrellas y recomendación ayudan a que más emprendedores y usuarios conozcan Lex Alerts.",
                            style = MaterialTheme.typography.bodyMedium
                        )
                        Button(
                            onClick = {
                                val playIntent = Intent(
                                    Intent.ACTION_VIEW,
                                    Uri.parse("market://details?id=${context.packageName}")
                                ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                val webIntent = Intent(
                                    Intent.ACTION_VIEW,
                                    Uri.parse("https://play.google.com/store/apps/details?id=${context.packageName}")
                                ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                runCatching { context.startActivity(playIntent) }
                                    .onFailure { runCatching { context.startActivity(webIntent) } }
                            },
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Icon(Icons.Rounded.Star, contentDescription = null)
                            Spacer(Modifier.width(8.dp))
                            Text("Calificar en Play Store")
                        }
                    }
                }
            } else {
                val phoneToShow = directDonationPhone.ifBlank { AppSettings.DEFAULT_DONATION_PHONE }
                val ownerToShow = directDonationOwner.ifBlank { AppSettings.DEFAULT_DONATION_OWNER }

                item {
                    LexCard {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(Icons.Rounded.Favorite, contentDescription = null, tint = MaterialTheme.colorScheme.primary)
                            Spacer(Modifier.width(8.dp))
                            Text("Aporte Voluntario por Yape (Opcional)", style = MaterialTheme.typography.titleMedium)
                        }
                        Text(
                            "Las donaciones son 100% voluntarias para apoyar el desarrollo de LexJunior. Todas las funciones de Lex Alerts son gratuitas.",
                            style = MaterialTheme.typography.bodyMedium,
                            color = lexColors.mutedText
                        )

                        if (yapeQrBitmap != null) {
                            Column(
                                horizontalAlignment = Alignment.CenterHorizontally,
                                verticalArrangement = Arrangement.spacedBy(8.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Surface(
                                    color = Color.White,
                                    shape = RoundedCornerShape(18.dp),
                                    border = BorderStroke(1.dp, lexColors.cardBorder)
                                ) {
                                    Box(
                                        modifier = Modifier
                                            .background(Color.White)
                                            .padding(14.dp)
                                    ) {
                                        Image(
                                            bitmap = yapeQrBitmap,
                                            contentDescription = "QR oficial Yape de apoyo",
                                            modifier = Modifier.size(200.dp)
                                        )
                                    }
                                }
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                                ) {
                                    Icon(
                                        Icons.Rounded.QrCode2,
                                        contentDescription = null,
                                        tint = MaterialTheme.colorScheme.primary,
                                        modifier = Modifier.size(16.dp)
                                    )
                                    Text(
                                        text = "Escanea este QR en Yape o compártelo para abrirlo desde galería",
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = lexColors.mutedText
                                    )
                                }
                            }
                        }

                        Surface(
                            color = MaterialTheme.colorScheme.surfaceVariant,
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Row(
                                modifier = Modifier.padding(12.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.SpaceBetween
                            ) {
                                Column(Modifier.weight(1f)) {
                                    Text("Yape • $ownerToShow", fontWeight = FontWeight.Bold)
                                    Text(phoneToShow)
                                }
                                IconButton(onClick = {
                                    val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                                    cm.setPrimaryClip(ClipData.newPlainText("Lex Alerts Yape", phoneToShow))
                                    scope.launch { snackbar.showSnackbar("Número copiado: $phoneToShow") }
                                }) {
                                    Icon(Icons.Rounded.ContentCopy, contentDescription = "Copiar número")
                                }
                            }
                        }

                        Row(
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Button(
                                onClick = {
                                    val file = QrCodeHelper.saveQrPngToCache(context, AppSettings.OFFICIAL_YAPE_QR_PAYLOAD)
                                    if (file != null) {
                                        val uri = FileProvider.getUriForFile(
                                            context,
                                            "${context.packageName}.fileprovider",
                                            file
                                        )
                                        val share = Intent(Intent.ACTION_SEND).apply {
                                            type = "image/png"
                                            putExtra(Intent.EXTRA_STREAM, uri)
                                            putExtra(Intent.EXTRA_TEXT, "Apoyo voluntario Lex Alerts • Yape $phoneToShow ($ownerToShow)")
                                            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                                        }
                                        runCatching { context.startActivity(Intent.createChooser(share, "Compartir QR Yape")) }
                                    }
                                },
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.weight(1f)
                            ) {
                                Icon(Icons.Rounded.Share, contentDescription = null)
                                Spacer(Modifier.width(6.dp))
                                Text("Compartir QR")
                            }
                            OutlinedButton(
                                onClick = {
                                    val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                                    cm.setPrimaryClip(ClipData.newPlainText("Lex Alerts Yape", phoneToShow))
                                    scope.launch { snackbar.showSnackbar("Número copiado") }
                                },
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.weight(1f)
                            ) {
                                Icon(Icons.Rounded.ContentCopy, contentDescription = null)
                                Spacer(Modifier.width(6.dp))
                                Text("Copiar N°")
                            }
                        }

                        OutlinedButton(
                            onClick = {
                                runCatching {
                                    context.startActivity(
                                        Intent(Intent.ACTION_VIEW, Uri.parse("https://lexjunior.pages.dev"))
                                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                                    )
                                }
                            },
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Icon(Icons.AutoMirrored.Rounded.OpenInNew, contentDescription = null)
                            Spacer(Modifier.width(8.dp))
                            Text("Visitar Web Oficial de LexJunior")
                        }
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PrivacyPolicyScreen(onBack: () -> Unit) {
    val lexColors = LocalLexColors.current
    Scaffold(
        contentWindowInsets = WindowInsets.systemBars.union(WindowInsets.displayCutout),
        topBar = {
            TopAppBar(
                title = { Text("Privacidad y Uso Local") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Rounded.ArrowBack, contentDescription = "Volver")
                    }
                },
                windowInsets = TopAppBarDefaults.windowInsets.union(
                    WindowInsets.displayCutout.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Top)
                ),
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = MaterialTheme.colorScheme.background,
                    scrolledContainerColor = MaterialTheme.colorScheme.surfaceContainerLow
                )
            )
        }
    ) { padding ->
        LazyColumn(
            modifier = Modifier.fillMaxSize().padding(padding),
            contentPadding = PaddingValues(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            item {
                PolicyBlock(
                    title = "1. Lectura Local de Notificaciones",
                    body = "Lex Alerts usa NotificationListenerService únicamente tras tu permiso explícito. Solo procesa notificaciones originadas en las billeteras seleccionadas y descarta promociones, transferencias salientes, códigos OTP y chats personales."
                )
            }
            item {
                PolicyBlock(
                    title = "2. Cero Nube y Cero Firebase",
                    body = "Los registros de cobros y ajustes permanecen exclusivamente en la memoria interna de tu equipo (SQLite). No existen servidores propios, Firebase ni analíticas externas."
                )
            }
            item {
                PolicyBlock(
                    title = "3. Red Wi-Fi Local Cifrada (Modo Negocio)",
                    body = "En Modo Negocio, la sincronización entre Principal, Satélite y Multicaja se limita a tu propia red Wi-Fi mediante sesiones cifradas (AES-256-GCM) y autenticadas (HMAC-SHA256 + protección anti-reenvío)."
                )
            }
            item {
                PolicyBlock(
                    title = "4. Control Total, PIN y Respaldos Locales",
                    body = "En Modo Personal puedes activar 'Solo Alerta' para evitar guardar historial. Si configuras un PIN, se protege con PBKDF2, límite anti-fuerza bruta y recuperación local mediante bloqueo del teléfono o pregunta de seguridad. Las copias temporales de 7 días y archivos .lexbackup viven únicamente en tu dispositivo."
                )
            }
            item {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Rounded.Shield, contentDescription = null, tint = lexColors.emerald)
                    Spacer(Modifier.width(8.dp))
                    Text("Familia de software LexJunior.", color = lexColors.mutedText)
                }
            }
        }
    }
}

@Composable
private fun PolicyBlock(title: String, body: String) {
    LexCard {
        Text(title, style = MaterialTheme.typography.titleMedium)
        Text(body, style = MaterialTheme.typography.bodyMedium)
    }
}
