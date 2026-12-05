package com.lexjunior.lexalerts.service

import android.Manifest
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat

enum class DeviceManufacturer {
    XIAOMI_MIUI,
    SAMSUNG,
    OPPO_REALME,
    HUAWEI,
    VIVO,
    MOTOROLA,
    STANDARD
}

data class SystemHealthSnapshot(
    val notificationListenerGranted: Boolean,
    val postNotificationsGranted: Boolean,
    val ignoringBatteryOptimizations: Boolean,
    val manufacturer: DeviceManufacturer,
    val androidVersionLabel: String
)

object OEMStabilityHelper {

    fun inspect(context: Context): SystemHealthSnapshot {
        val listenerGranted = isNotificationListenerEnabled(context)
        val postGranted = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) ==
                PackageManager.PERMISSION_GRANTED
        } else {
            NotificationManagerCompat.from(context).areNotificationsEnabled()
        }
        val pm = context.getSystemService(Context.POWER_SERVICE) as PowerManager
        val batteryUnrestricted = pm.isIgnoringBatteryOptimizations(context.packageName)

        return SystemHealthSnapshot(
            notificationListenerGranted = listenerGranted,
            postNotificationsGranted = postGranted,
            ignoringBatteryOptimizations = batteryUnrestricted,
            manufacturer = detectManufacturer(),
            androidVersionLabel = "Android ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})"
        )
    }

    fun isNotificationListenerEnabled(context: Context): Boolean {
        val enabledPackages = NotificationManagerCompat.getEnabledListenerPackages(context)
        return enabledPackages.contains(context.packageName)
    }

    fun detectManufacturer(): DeviceManufacturer {
        val brand = "${Build.MANUFACTURER} ${Build.BRAND}".lowercase()
        return when {
            listOf("xiaomi", "redmi", "poco").any { brand.contains(it) } -> DeviceManufacturer.XIAOMI_MIUI
            brand.contains("samsung") -> DeviceManufacturer.SAMSUNG
            listOf("oppo", "realme", "oneplus").any { brand.contains(it) } -> DeviceManufacturer.OPPO_REALME
            listOf("huawei", "honor").any { brand.contains(it) } -> DeviceManufacturer.HUAWEI
            brand.contains("vivo") -> DeviceManufacturer.VIVO
            brand.contains("motorola") -> DeviceManufacturer.MOTOROLA
            else -> DeviceManufacturer.STANDARD
        }
    }

    fun openNotificationListenerSettings(context: Context) {
        val intent = Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        launchSafely(context, intent)
    }

    fun openAppDetailsForRestrictedSettings(context: Context) {
        val intent = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
            data = Uri.fromParts("package", context.packageName, null)
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        launchSafely(context, intent)
    }

    fun openBatteryOptimizationSettings(context: Context) {
        if (detectManufacturer() == DeviceManufacturer.XIAOMI_MIUI) {
            val miuiDirect = Intent().apply {
                component = ComponentName(
                    "com.miui.powerkeeper",
                    "com.miui.powerkeeper.ui.HiddenAppsConfigActivity"
                )
                putExtra("package_name", context.packageName)
                putExtra("package_label", "Lex Alerts")
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            if (launchSafely(context, miuiDirect)) return

            // En HyperOS/Android 13+ abrir la ficha directa de Lex Alerts evita buscar entre todas las apps
            val appDetails = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
                data = Uri.fromParts("package", context.packageName, null)
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            if (launchSafely(context, appDetails)) return
        }

        val appDetails = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
            data = Uri.fromParts("package", context.packageName, null)
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        if (launchSafely(context, appDetails)) return

        val generalBattery = Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        launchSafely(context, generalBattery)
    }

    fun openOemAutostartSettings(context: Context): Boolean {
        val intents = listOf(
            Intent().setComponent(
                ComponentName("com.miui.securitycenter", "com.miui.permcenter.autostart.AutoStartManagementActivity")
            ),
            Intent().setComponent(
                ComponentName("com.coloros.safecenter", "com.coloros.safecenter.permission.startup.StartupAppListActivity")
            ),
            Intent().setComponent(
                ComponentName("com.oplus.safecenter", "com.oplus.safecenter.permission.startup.StartupAppListActivity")
            ),
            Intent().setComponent(
                ComponentName("com.iqoo.secure", "com.iqoo.secure.ui.phoneoptimize.AddWhiteListActivity")
            ),
            Intent().setComponent(
                ComponentName("com.huawei.systemmanager", "com.huawei.systemmanager.startupmgr.ui.StartupNormalAppListActivity")
            )
        )

        for (candidate in intents) {
            candidate.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            if (launchSafely(context, candidate)) {
                return true
            }
        }
        openAppDetailsForRestrictedSettings(context)
        return false
    }

    fun requestListenerRebindIfPermitted(context: Context) {
        if (!isNotificationListenerEnabled(context)) return
        runCatching {
            val component = ComponentName(context, PaymentMonitorNotificationListener::class.java)
            android.service.notification.NotificationListenerService.requestRebind(component)
        }
    }

    private fun launchSafely(context: Context, intent: Intent): Boolean {
        return try {
            if (intent.resolveActivity(context.packageManager) != null) {
                context.startActivity(intent)
                true
            } else {
                false
            }
        } catch (_: Exception) {
            false
        }
    }
}
