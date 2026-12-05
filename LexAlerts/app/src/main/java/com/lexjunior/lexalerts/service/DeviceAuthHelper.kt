package com.lexjunior.lexalerts.service

import android.app.Activity
import android.app.KeyguardManager
import android.content.Context
import android.content.ContextWrapper
import android.content.Intent
import android.hardware.biometrics.BiometricManager
import android.hardware.biometrics.BiometricPrompt
import android.os.Build
import android.os.CancellationSignal
import androidx.core.content.ContextCompat

/**
 * Autentica al propietario usando el bloqueo seguro nativo del teléfono (huella, rostro,
 * patrón o PIN del sistema) para restablecer un PIN olvidado sin depender de nube ni correos.
 */
object DeviceAuthHelper {

    fun isDeviceSecure(context: Context): Boolean {
        val km = context.getSystemService(Context.KEYGUARD_SERVICE) as? KeyguardManager ?: return false
        return km.isDeviceSecure
    }

    tailrec fun findActivity(context: Context): Activity? = when (context) {
        is Activity -> context
        is ContextWrapper -> findActivity(context.baseContext)
        else -> null
    }

    @Suppress("DEPRECATION")
    fun createConfirmCredentialIntent(
        context: Context,
        title: String,
        description: String
    ): Intent? {
        val km = context.getSystemService(Context.KEYGUARD_SERVICE) as? KeyguardManager ?: return null
        if (!km.isDeviceSecure) return null
        return km.createConfirmDeviceCredentialIntent(title, description)
    }

    fun authenticateOwner(
        context: Context,
        title: String,
        subtitle: String,
        onSuccess: () -> Unit,
        onLaunchFallbackIntent: (Intent) -> Unit,
        onError: (String) -> Unit
    ) {
        if (!isDeviceSecure(context)) {
            onError("Este dispositivo no tiene bloqueo de pantalla configurado.")
            return
        }

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bm = context.getSystemService(BiometricManager::class.java)
            val authenticators = BiometricManager.Authenticators.BIOMETRIC_STRONG or
                BiometricManager.Authenticators.BIOMETRIC_WEAK or
                BiometricManager.Authenticators.DEVICE_CREDENTIAL
            val canAuth = bm?.canAuthenticate(authenticators)
            val activity = findActivity(context)
            if (canAuth == BiometricManager.BIOMETRIC_SUCCESS && activity != null) {
                val executor = ContextCompat.getMainExecutor(context)
                val prompt = BiometricPrompt.Builder(activity)
                    .setTitle(title)
                    .setSubtitle(subtitle)
                    .setAllowedAuthenticators(authenticators)
                    .build()
                prompt.authenticate(
                    CancellationSignal(),
                    executor,
                    object : BiometricPrompt.AuthenticationCallback() {
                        override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult?) {
                            onSuccess()
                        }

                        override fun onAuthenticationError(errorCode: Int, errString: CharSequence?) {
                            if (errorCode != BiometricPrompt.BIOMETRIC_ERROR_USER_CANCELED &&
                                errorCode != BiometricPrompt.BIOMETRIC_ERROR_CANCELED
                            ) {
                                onError(errString?.toString()?.takeIf { it.isNotBlank() }
                                    ?: "No se pudo verificar el bloqueo del teléfono.")
                            }
                        }
                    }
                )
                return
            }
        }

        val fallbackIntent = createConfirmCredentialIntent(context, title, subtitle)
        if (fallbackIntent != null) {
            onLaunchFallbackIntent(fallbackIntent)
        } else {
            onError("No se encontró método de bloqueo compatible en este equipo.")
        }
    }
}
