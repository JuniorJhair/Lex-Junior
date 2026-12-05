# Lex Alerts — Guía de Compilación y Google Play Store

## 1. Arquitectura Limpia y Cumplimiento de Políticas
`Lex Alerts` (familia **LexJunior**) está programada desde cero en Kotlin + Jetpack Compose + Material 3:
- **Sin `QUERY_ALL_PACKAGES`**: usa bloque `<queries>` explícito para las billeteras peruanas soportadas (Yape, Plin Interbank, BBVA, BBVA Empresas, Scotiabank, BCP, Agora y Lemon Cash).
- **Sin `READ_SMS` / `RECEIVE_SMS`**: lectura exclusivamente mediante `NotificationListenerService` tras aceptación en pantalla de Declaración Destacada.
- **Sin `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS`**: dirige al usuario a la configuración estándar de batería (`ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS`) y ajustes de inicio automático del fabricante.
- **Cero Firebase / Cero Nube / Cero Analíticas**: 100% procesamiento local en SQLite y Wi-Fi local (HMAC-SHA256) opcional en Modo Negocio.

## 2. Variantes (Flavors)
- **`play`** (`bundlePlayRelease` / `assemblePlayRelease`): para **Google Play Console**. Cumple la Política de Pagos de Google Play (sin botones externos Yape dentro del binario Play).
- **`direct`** (`assembleDirectRelease` / `assembleDirectDebug`): para descarga oficial en web. Incluye guía rápida *"Permitir ajustes restringidos"* de Android 13+ y sección opcional de apoyo voluntario.

## 3. Declaraciones en Google Play Console
1. **Servicio en Primer Plano (`specialUse`)**:
   - **Descripción funcional**: *"Monitor de alertas de pago en tiempo real: anuncia por voz (TTS) confirmaciones de cobro de billeteras digitales elegidas por el usuario y sincroniza alertas dentro de la red Wi-Fi local en modo Negocio."*
   - **Impacto si se difiere**: *"El usuario o cajero perdería el aviso sonoro instantáneo al recibir dinero y tendría que revisar manualmente cada transacción."*
   - **Video demostrativo**: Graba un video breve (< 30s) mostrando cómo activar **Monitor de Alertas/Cobros** y presionar **Probar**.
2. **Data Safety**: *"No recopila ni comparte datos de usuarios con terceros"*.

## 4. Upload Keystore antes de subir `.aab`
```bash
keytool -genkey -v -keystore lexalerts-upload.jks -keyalg RSA -keysize 2048 -validity 10000 -alias lexalerts
```
Crea `LexAlerts/keystore.properties` (ignorado en `.gitignore`) y ejecuta:
```bash
./gradlew :app:bundlePlayRelease
```
Salida: `app/build/outputs/bundle/playRelease/app-play-release.aab`.
