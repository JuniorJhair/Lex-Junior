package com.lexjunior.lexalerts.service

import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import androidx.core.app.NotificationCompat
import com.lexjunior.lexalerts.R
import com.lexjunior.lexalerts.domain.parser.WalletNotificationParser

object NotificationTestHelper {

    fun dispatchSystemTestNotification(context: Context): Boolean {
        return runCatching {
            val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            val channel = NotificationChannel(
                WalletNotificationParser.TEST_CHANNEL_ID,
                "Pruebas de Sonido y Voz",
                NotificationManager.IMPORTANCE_HIGH
            ).apply {
                description = "Simula un cobro local sin dinero real para probar altavoz y Bluetooth."
            }
            manager.createNotificationChannel(channel)

            val notification = NotificationCompat.Builder(context, WalletNotificationParser.TEST_CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_stat_lexalerts)
                .setContentTitle("Confirmación de Pago (Prueba)")
                .setContentText("Cliente de Prueba te envió un pago por S/ 15.50. El cód. de seguridad es: 482 (cobro simulado)")
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .build()

            manager.notify((System.currentTimeMillis() % 10_000).toInt() + 8000, notification)
            true
        }.getOrDefault(false)
    }
}
