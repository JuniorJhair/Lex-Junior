package com.lexjunior.lexalerts.service

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioDeviceInfo
import android.media.AudioFocusRequest
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioTrack
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import android.speech.tts.Voice
import android.util.Log
import com.lexjunior.lexalerts.data.preferences.SettingsRepository
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.model.VoiceProfileMode
import com.lexjunior.lexalerts.domain.model.VoiceStyle
import com.lexjunior.lexalerts.domain.parser.SpeechFormatter
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import java.util.Locale
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import kotlin.math.PI
import kotlin.math.exp
import kotlin.math.roundToInt
import kotlin.math.sin

data class InstalledVoiceOption(
    val voiceName: String,
    val displayLabel: String,
    val localeTag: String,
    val isDefaultVoice: Boolean,
    val isOffline: Boolean
)

/**
 * Motor secuencial de voz y timbre para Lex Alerts:
 * - Mujer (Original) conserva exactamente la voz predeterminada del sistema sin alterarla.
 * - Soporta selección directa entre voces reales instaladas en el dispositivo y Modo Solo Audífonos.
 */
class VoiceAnnouncementEngine(
    private val context: Context,
    private val settingsRepository: SettingsRepository
) : TextToSpeech.OnInitListener {

    private data class QueuedSpeechItem(
        val phrase: String,
        val isManualTest: Boolean,
        val overrideProfileMode: VoiceProfileMode? = null,
        val overrideCustomVoiceName: String? = null
    )

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val queue = Channel<QueuedSpeechItem>(Channel.UNLIMITED)
    private val utteranceCallbacks = ConcurrentHashMap<String, CompletableDeferred<Unit>>()

    private val audioManager = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
    private val powerManager = context.getSystemService(Context.POWER_SERVICE) as PowerManager

    @Volatile
    private var tts: TextToSpeech? = null

    @Volatile
    private var ttsReady = false

    @Volatile
    private var originalDefaultVoice: Voice? = null

    private val _availableSpanishVoices = MutableStateFlow<List<InstalledVoiceOption>>(emptyList())
    val availableSpanishVoices: StateFlow<List<InstalledVoiceOption>> = _availableSpanishVoices.asStateFlow()

    private val chimePcmBytes: ByteArray by lazy { synthesizeChimePcm() }

    init {
        initTts()
        startWorkerLoop()
    }

    private fun initTts() {
        runCatching {
            tts = TextToSpeech(context.applicationContext, this).apply {
                setOnUtteranceProgressListener(object : UtteranceProgressListener() {
                    override fun onStart(utteranceId: String?) = Unit
                    override fun onDone(utteranceId: String?) {
                        if (utteranceId != null) utteranceCallbacks.remove(utteranceId)?.complete(Unit)
                    }

                    @Deprecated("Deprecated in Java")
                    override fun onError(utteranceId: String?) {
                        if (utteranceId != null) utteranceCallbacks.remove(utteranceId)?.complete(Unit)
                    }

                    override fun onError(utteranceId: String?, errorCode: Int) {
                        if (utteranceId != null) utteranceCallbacks.remove(utteranceId)?.complete(Unit)
                    }
                })
            }
        }.onFailure { Log.w(TAG, "TTS init failed", it) }
    }

    override fun onInit(status: Int) {
        if (status != TextToSpeech.SUCCESS) {
            ttsReady = false
            return
        }
        val engine = tts ?: return
        applyBestSpanishLocale(engine)
        // Guardamos la voz predeterminada exacta del teléfono antes de cualquier selección manual
        originalDefaultVoice = runCatching { engine.voice ?: engine.defaultVoice }.getOrNull()
        refreshInstalledVoices()
        ttsReady = true
    }

    fun refreshInstalledVoices() {
        val engine = tts ?: return
        val defaultName = originalDefaultVoice?.name.orEmpty()
        val spanishVoices = runCatching {
            engine.voices?.toList().orEmpty()
                .filter { it.locale?.language.equals("es", ignoreCase = true) }
        }.getOrDefault(emptyList())

        val sorted = spanishVoices.sortedWith(
            compareBy<Voice>(
                { it.name != defaultName },
                { it.isNetworkConnectionRequired },
                { it.locale?.country.orEmpty() },
                { it.name }
            )
        )

        var counter = 1
        val mapped = sorted.map { v ->
            val countryCode = v.locale?.country.orEmpty().uppercase(Locale.ROOT)
            val regionLabel = when (countryCode) {
                "PE" -> "Perú"
                "US" -> "Latinoamérica / EE.UU."
                "419" -> "Latinoamérica"
                "MX" -> "México"
                "ES" -> "España"
                "AR" -> "Argentina"
                "CO" -> "Colombia"
                else -> countryCode.ifBlank { "Español" }
            }
            val isDefault = v.name == defaultName
            val suffix = if (isDefault) "Original del sistema" else "Voz ${counter}"
            counter++
            InstalledVoiceOption(
                voiceName = v.name,
                displayLabel = "$regionLabel • $suffix",
                localeTag = v.name,
                isDefaultVoice = isDefault,
                isOffline = !v.isNetworkConnectionRequired
            )
        }
        _availableSpanishVoices.value = mapped
    }

    fun enqueue(payment: PaymentRecord) {
        val settings = settingsRepository.current
        if (!settings.voiceEnabled && !settings.chimeEnabled) return
        if (settings.isVoiceTemporarilyMuted()) return
        if (settings.usageMode == UsageMode.PERSONAL &&
            settings.speakOnlyWithHeadphones &&
            !isExternalAudioOutputConnected()
        ) {
            return
        }

        val phrase = SpeechFormatter.buildAnnouncementText(payment, settings)
        queue.trySend(QueuedSpeechItem(phrase = phrase, isManualTest = false))
    }

    fun previewVoice(
        profileMode: VoiceProfileMode,
        customVoiceName: String? = null
    ) {
        val settings = settingsRepository.current
        val codeClause = if (settings.voiceStyle == VoiceStyle.DETAILED && settings.announceYapeSecurityCode) {
            ", código 4 8 2"
        } else {
            ""
        }
        val sampleSender = SpeechFormatter.formatSenderForSpeech("Junior Pac")
        val sample = when {
            settings.voiceStyle == VoiceStyle.SHORT ->
                "Yape, 15 soles con 50 céntimos, de $sampleSender"
            settings.usageMode == UsageMode.BUSINESS &&
                settings.businessName.isNotBlank() &&
                settings.businessName != "Mi Negocio" ->
                "Pago recibido en ${settings.businessName}: 15 soles con 50 céntimos en Yape, de $sampleSender$codeClause."
            else ->
                "Recibiste 15 soles con 50 céntimos en Yape, de $sampleSender$codeClause."
        }
        queue.trySend(
            QueuedSpeechItem(
                phrase = sample,
                isManualTest = true,
                overrideProfileMode = profileMode,
                overrideCustomVoiceName = customVoiceName
            )
        )
    }

    private fun startWorkerLoop() {
        scope.launch {
            for (item in queue) {
                val settings = settingsRepository.current
                if (!item.isManualTest) {
                    if (!settings.voiceEnabled && !settings.chimeEnabled) continue
                    if (settings.isVoiceTemporarilyMuted()) continue
                    if (settings.usageMode == UsageMode.PERSONAL &&
                        settings.speakOnlyWithHeadphones &&
                        !isExternalAudioOutputConnected()
                    ) {
                        continue
                    }
                    // Espera breve para que el sonido nativo de Yape/Plin termine y no tape el inicio de la voz
                    delay(620L)
                }

                val wakeLock = runCatching {
                    powerManager.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "LexAlerts:VoiceLock")
                        .apply { acquire(15_000L) }
                }.getOrNull()

                val useMediaStream = isExternalAudioOutputConnected()
                val targetStream = if (useMediaStream) AudioManager.STREAM_MUSIC else AudioManager.STREAM_ALARM
                val usage = if (useMediaStream) AudioAttributes.USAGE_MEDIA else AudioAttributes.USAGE_ALARM

                var previousVolume: Int? = null
                val focusRequest = requestTransientAudioFocus(usage, targetStream)
                try {
                    if (settings.smartVolumeEnabled) {
                        previousVolume = boostStreamVolumeSafely(targetStream)
                    }

                    if (settings.chimeEnabled && !item.isManualTest) {
                        playChimePcm(usage)
                        delay(160L)
                    }

                    if (settings.voiceEnabled || item.isManualTest) {
                        val effectiveProfile = item.overrideProfileMode ?: settings.voiceProfileMode
                        val effectiveCustom = item.overrideCustomVoiceName ?: settings.customTtsVoiceName
                        speakAwait(
                            text = item.phrase,
                            speechRate = settings.speechRate,
                            profileMode = effectiveProfile,
                            customVoiceName = effectiveCustom,
                            streamType = targetStream,
                            usage = usage
                        )
                    }
                } catch (e: Exception) {
                    Log.w(TAG, "Error announcing payment", e)
                } finally {
                    abandonTransientAudioFocus(focusRequest)
                    if (previousVolume != null) {
                        restoreStreamVolumeSafely(targetStream, previousVolume)
                    }
                    runCatching {
                        if (wakeLock?.isHeld == true) wakeLock.release()
                    }
                }
            }
        }
    }

    private fun requestTransientAudioFocus(usage: Int, streamType: Int): AudioFocusRequest? {
        return runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                val attrs = AudioAttributes.Builder()
                    .setUsage(usage)
                    .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
                    .build()
                val req = AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN_TRANSIENT_MAY_DUCK)
                    .setAudioAttributes(attrs)
                    .setWillPauseWhenDucked(false)
                    .build()
                audioManager.requestAudioFocus(req)
                req
            } else {
                @Suppress("DEPRECATION")
                audioManager.requestAudioFocus(null, streamType, AudioManager.AUDIOFOCUS_GAIN_TRANSIENT_MAY_DUCK)
                null
            }
        }.getOrNull()
    }

    private fun abandonTransientAudioFocus(focusRequest: AudioFocusRequest?) {
        runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && focusRequest != null) {
                audioManager.abandonAudioFocusRequest(focusRequest)
            } else {
                @Suppress("DEPRECATION")
                audioManager.abandonAudioFocus(null)
            }
        }
    }

    fun isExternalAudioOutputConnected(): Boolean {
        val devices = runCatching {
            audioManager.getDevices(AudioManager.GET_DEVICES_OUTPUTS)
        }.getOrNull() ?: return false

        return devices.any { info ->
            when (info.type) {
                AudioDeviceInfo.TYPE_BLUETOOTH_A2DP,
                AudioDeviceInfo.TYPE_BLUETOOTH_SCO,
                AudioDeviceInfo.TYPE_BLE_HEADSET,
                AudioDeviceInfo.TYPE_BLE_SPEAKER,
                AudioDeviceInfo.TYPE_WIRED_HEADSET,
                AudioDeviceInfo.TYPE_WIRED_HEADPHONES,
                AudioDeviceInfo.TYPE_USB_HEADSET -> true
                else -> false
            }
        }
    }

    private fun boostStreamVolumeSafely(stream: Int): Int? {
        return try {
            val current = audioManager.getStreamVolume(stream)
            val max = audioManager.getStreamMaxVolume(stream).coerceAtLeast(1)
            val target = (max * 0.88f).roundToInt().coerceIn(current, max)
            if (target > current) {
                audioManager.setStreamVolume(stream, target, 0)
                current
            } else {
                null
            }
        } catch (_: SecurityException) {
            null
        }
    }

    private fun restoreStreamVolumeSafely(stream: Int, previous: Int) {
        try {
            audioManager.setStreamVolume(stream, previous, 0)
        } catch (_: SecurityException) {
            // Ignorar si modo No Molestar cambió durante la locución
        }
    }

    private suspend fun playChimePcm(usage: Int) {
        runCatching {
            val sampleRate = 22_050
            val attrs = AudioAttributes.Builder()
                .setUsage(usage)
                .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
                .build()
            val format = AudioFormat.Builder()
                .setSampleRate(sampleRate)
                .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                .build()

            val track = AudioTrack.Builder()
                .setAudioAttributes(attrs)
                .setAudioFormat(format)
                .setBufferSizeInBytes(chimePcmBytes.size)
                .setTransferMode(AudioTrack.MODE_STATIC)
                .build()

            try {
                track.write(chimePcmBytes, 0, chimePcmBytes.size)
                track.play()
                delay(320L)
            } finally {
                runCatching { track.stop() }
                track.release()
            }
        }
    }

    private suspend fun speakAwait(
        text: String,
        speechRate: Float,
        profileMode: VoiceProfileMode,
        customVoiceName: String,
        streamType: Int,
        usage: Int
    ) {
        val engine = tts ?: return
        if (!ttsReady) {
            repeat(10) {
                if (ttsReady) return@repeat
                delay(150L)
            }
        }
        if (!ttsReady) return

        val utteranceId = "lex_${UUID.randomUUID()}"
        val done = CompletableDeferred<Unit>()
        utteranceCallbacks[utteranceId] = done

        val attrs = AudioAttributes.Builder()
            .setUsage(usage)
            .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH)
            .build()
        engine.setAudioAttributes(attrs)
        engine.setSpeechRate(speechRate.coerceIn(0.6f, 1.6f))

        configureVoiceAndPitch(engine, profileMode, customVoiceName)

        val params = Bundle().apply {
            putInt(TextToSpeech.Engine.KEY_PARAM_STREAM, streamType)
            putString(TextToSpeech.Engine.KEY_PARAM_UTTERANCE_ID, utteranceId)
        }

        val queued = engine.speak(text, TextToSpeech.QUEUE_ADD, params, utteranceId)
        if (queued == TextToSpeech.SUCCESS) {
            withTimeoutOrNull(12_000L) {
                done.await()
            }
        }
        utteranceCallbacks.remove(utteranceId)
    }

    private fun configureVoiceAndPitch(
        engine: TextToSpeech,
        profileMode: VoiceProfileMode,
        customVoiceName: String
    ) {
        val allVoices = runCatching { engine.voices?.toList().orEmpty() }.getOrDefault(emptyList())
        val baseDefault = originalDefaultVoice

        when (profileMode) {
            VoiceProfileMode.ORIGINAL_FEMALE -> {
                if (baseDefault != null) {
                    runCatching { engine.voice = baseDefault }
                } else {
                    applyBestSpanishLocale(engine)
                }
                engine.setPitch(1.03f)
            }

            VoiceProfileMode.CUSTOM_SYSTEM -> {
                val chosen = allVoices.firstOrNull { it.name == customVoiceName } ?: baseDefault
                if (chosen != null) {
                    runCatching { engine.voice = chosen }
                }
                engine.setPitch(1.0f)
            }

            VoiceProfileMode.NATURAL_MALE -> {
                val descriptors = allVoices.map { v ->
                    VoiceDescriptor(
                        name = v.name,
                        language = v.locale?.language.orEmpty(),
                        country = v.locale?.country.orEmpty(),
                        isOffline = !v.isNetworkConnectionRequired,
                        features = v.features.orEmpty()
                    )
                }
                val maleIdx = VoiceSelector.pickExplicitMaleVoiceIndex(descriptors, baseDefault?.name)
                if (maleIdx != null) {
                    runCatching { engine.voice = allVoices[maleIdx] }
                    engine.setPitch(0.95f)
                } else {
                    if (baseDefault != null) {
                        runCatching { engine.voice = baseDefault }
                    }
                    engine.setPitch(0.84f)
                }
            }
        }
    }

    private fun applyBestSpanishLocale(engine: TextToSpeech) {
        val peruLocale = Locale("es", "PE")
        val esLocale = Locale("es", "ES")
        val resPe = engine.setLanguage(peruLocale)
        if (resPe == TextToSpeech.LANG_MISSING_DATA || resPe == TextToSpeech.LANG_NOT_SUPPORTED) {
            val resEs = engine.setLanguage(esLocale)
            if (resEs == TextToSpeech.LANG_MISSING_DATA || resEs == TextToSpeech.LANG_NOT_SUPPORTED) {
                engine.setLanguage(Locale.getDefault())
            }
        }
    }

    private fun synthesizeChimePcm(): ByteArray {
        val sampleRate = 22_050
        val totalSamples = (sampleRate * 0.28).toInt()
        val out = ByteArray(totalSamples * 2)
        for (i in 0 until totalSamples) {
            val t = i.toDouble() / sampleRate
            val note1 = if (t < 0.12) sin(2.0 * PI * 659.25 * t) * exp(-18.0 * t) else 0.0
            val note2 = if (t >= 0.07) {
                val t2 = t - 0.07
                sin(2.0 * PI * 987.77 * t2) * exp(-12.0 * t2)
            } else 0.0
            val sample = ((note1 * 0.45 + note2 * 0.55) * 20_000.0).roundToInt()
                .coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
            out[i * 2] = (sample and 0xFF).toByte()
            out[i * 2 + 1] = ((sample shr 8) and 0xFF).toByte()
        }
        return out
    }

    fun shutdown() {
        queue.close()
        scope.cancel()
        runCatching {
            tts?.stop()
            tts?.shutdown()
        }
        tts = null
    }

    internal data class VoiceDescriptor(
        val name: String,
        val language: String,
        val country: String,
        val isOffline: Boolean,
        val features: Set<String>
    )

    internal object VoiceSelector {
        private val MALE_WORD_REGEX = Regex("""(?i)(?:^|[^a-z])male(?:$|[^a-z])""")
        private val EXPLICIT_MALE_TAGS = listOf(
            "x-esd", "x-eef", "x-eed", "-esm", "-esg",
            "jorge", "diego", "enrique", "pablo", "carlos", "raul", "miguel", "antonio", "alonso"
        )

        fun isExplicitlyMale(v: VoiceDescriptor): Boolean {
            val joinedFeatures = v.features.joinToString(" ").lowercase(Locale.ROOT)
            val lowerName = v.name.lowercase(Locale.ROOT)
            return MALE_WORD_REGEX.containsMatchIn(lowerName) ||
                MALE_WORD_REGEX.containsMatchIn(joinedFeatures) ||
                EXPLICIT_MALE_TAGS.any { lowerName.contains(it) }
        }

        fun pickExplicitMaleVoiceIndex(
            voices: List<VoiceDescriptor>,
            defaultVoiceName: String?
        ): Int? {
            val spanishCandidates = voices.indices.filter { idx ->
                val v = voices[idx]
                v.language.equals("es", ignoreCase = true) &&
                    v.name != defaultVoiceName &&
                    isExplicitlyMale(v)
            }
            if (spanishCandidates.isEmpty()) return null
            return spanishCandidates.minByOrNull { idx ->
                val v = voices[idx]
                val offlineRank = if (v.isOffline) 0 else 1
                val regionRank = when (v.country.uppercase(Locale.ROOT)) {
                    "PE" -> 0
                    "US", "419", "MX", "CO" -> 1
                    "ES" -> 2
                    else -> 3
                }
                offlineRank * 10 + regionRank
            }
        }
    }

    private companion object {
        const val TAG = "LexAlertsVoice"
    }
}
