package com.lexjunior.lexalerts.ui.components

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.SystemUpdate
import androidx.compose.material.icons.rounded.VerifiedUser
import androidx.compose.material.icons.rounded.WarningAmber
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.lexjunior.lexalerts.BuildConfig
import com.lexjunior.lexalerts.domain.update.UpdateEvaluation
import com.lexjunior.lexalerts.ui.theme.LocalLexColors
import com.lexjunior.lexalerts.update.UpdateInstallProgress
import com.lexjunior.lexalerts.update.UpdateUiState

@Composable
fun ForcedUpdateBlockingScreen(
    forcedUpdate: UpdateEvaluation.ForcedUpdateRequired,
    updateState: UpdateUiState,
    onCheckAgain: () -> Unit,
    onDownloadAndInstall: () -> Unit,
    onInstallReadyApk: (String) -> Unit,
    onOpenUnknownSourcesSettings: () -> Unit
) {
    // Bloquea el botón Atrás para impedir usar la app sin actualizar
    BackHandler(enabled = true) {}

    val lexColors = LocalLexColors.current
    val progress = updateState.installProgress

    Surface(
        modifier = Modifier.fillMaxSize(),
        color = MaterialTheme.colorScheme.background
    ) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .navigationBarsPadding()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 24.dp, vertical = 28.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.Center
        ) {
            LexAlertsBrandLogo(size = 76.dp)
            Spacer(Modifier.height(16.dp))

            Surface(
                color = lexColors.warningSoft,
                shape = RoundedCornerShape(99.dp),
                border = BorderStroke(1.dp, lexColors.warning.copy(alpha = 0.45f))
            ) {
                Row(
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 6.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.WarningAmber,
                        contentDescription = null,
                        tint = lexColors.warning,
                        modifier = Modifier.size(16.dp)
                    )
                    Text(
                        text = "ACTUALIZACIÓN OBLIGATORIA",
                        style = MaterialTheme.typography.labelLarge,
                        color = lexColors.warning,
                        fontWeight = FontWeight.Bold
                    )
                }
            }

            Spacer(Modifier.height(14.dp))
            Text(
                text = "Actualiza Lex Alerts a v${forcedUpdate.latestVersionName}",
                style = MaterialTheme.typography.headlineSmall,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center
            )
            Spacer(Modifier.height(8.dp))
            Text(
                text = "Tu versión actual (v${BuildConfig.VERSION_NAME}) requiere actualizar para seguir anunciando cobros y funcionando con normalidad.",
                style = MaterialTheme.typography.bodyLarge,
                color = lexColors.mutedText,
                textAlign = TextAlign.Center
            )

            Spacer(Modifier.height(18.dp))
            Surface(
                color = MaterialTheme.colorScheme.surface,
                shape = RoundedCornerShape(16.dp),
                border = BorderStroke(1.dp, lexColors.cardBorder),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(
                    modifier = Modifier.padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.SystemUpdate,
                            contentDescription = null,
                            tint = MaterialTheme.colorScheme.primary
                        )
                        Text(
                            text = "Versión v${BuildConfig.VERSION_NAME} → v${forcedUpdate.latestVersionName}",
                            style = MaterialTheme.typography.titleMedium,
                            fontWeight = FontWeight.SemiBold
                        )
                    }

                    if (forcedUpdate.releaseNotes.isNotBlank()) {
                        Text(
                            text = forcedUpdate.releaseNotes,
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
                                text = "Descargando actualización: ${progress.percent}% ($downloadedMb$totalMb)",
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.mutedText
                            )
                        }
                        UpdateInstallProgress.VerifyingIntegrity -> {
                            LinearProgressIndicator(modifier = Modifier.fillMaxWidth())
                            Text(
                                text = "Verificando firma SHA-256 y preparando respaldo local...",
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
                                        text = "APK verificado con SHA-256. Tu historial ya quedó respaldado.",
                                        style = MaterialTheme.typography.bodyMedium,
                                        color = lexColors.emerald
                                    )
                                }
                            }
                        }
                        is UpdateInstallProgress.PermissionRequired -> {
                            Text(
                                text = "Activa 'Permitir instalar desde esta fuente' y luego regresa para finalizar.",
                                style = MaterialTheme.typography.bodyMedium,
                                color = lexColors.warning
                            )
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

                    if (updateState.lastCheckFailedMessage != null && progress !is UpdateInstallProgress.Error) {
                        Text(
                            text = updateState.lastCheckFailedMessage,
                            style = MaterialTheme.typography.bodyMedium,
                            color = MaterialTheme.colorScheme.error
                        )
                    }
                }
            }

            Spacer(Modifier.height(20.dp))

            when (progress) {
                is UpdateInstallProgress.ReadyToInstall -> {
                    Button(
                        onClick = { onInstallReadyApk(progress.filePath) },
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(52.dp)
                    ) {
                        Text("Instalar actualización ahora", fontWeight = FontWeight.Bold)
                    }
                }
                is UpdateInstallProgress.PermissionRequired -> {
                    Button(
                        onClick = onOpenUnknownSourcesSettings,
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(52.dp)
                    ) {
                        Text("Activar permiso e instalar", fontWeight = FontWeight.Bold)
                    }
                }
                else -> {
                    Button(
                        onClick = onDownloadAndInstall,
                        enabled = progress !is UpdateInstallProgress.Downloading &&
                            progress !is UpdateInstallProgress.VerifyingIntegrity,
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(52.dp)
                    ) {
                        if (progress is UpdateInstallProgress.Downloading ||
                            progress is UpdateInstallProgress.VerifyingIntegrity
                        ) {
                            CircularProgressIndicator(
                                modifier = Modifier.size(20.dp),
                                strokeWidth = 2.dp,
                                color = MaterialTheme.colorScheme.onPrimary
                            )
                            Spacer(Modifier.size(10.dp))
                            Text("Preparando actualización...", fontWeight = FontWeight.Bold)
                        } else {
                            Text("Actualizar ahora", fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }

            Spacer(Modifier.height(10.dp))
            TextButton(
                onClick = onCheckAgain,
                enabled = !updateState.isChecking &&
                    progress !is UpdateInstallProgress.Downloading &&
                    progress !is UpdateInstallProgress.VerifyingIntegrity
            ) {
                Text(if (updateState.isChecking) "Verificando estado..." else "Comprobar estado nuevamente")
            }
        }
    }
}
