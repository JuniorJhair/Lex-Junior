package com.lexjunior.lexalerts

import android.app.Application
import android.content.Context
import com.lexjunior.lexalerts.data.backup.LocalBackupManager
import com.lexjunior.lexalerts.data.local.LexAlertsDatabase
import com.lexjunior.lexalerts.data.preferences.SettingsRepository
import com.lexjunior.lexalerts.data.repository.PaymentRepository
import com.lexjunior.lexalerts.domain.model.DeviceRole
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.UsageMode
import com.lexjunior.lexalerts.domain.parser.PeruvianSpeechDictionary
import com.lexjunior.lexalerts.domain.update.AppUpdateChecker
import com.lexjunior.lexalerts.update.PlatformAppUpdater
import com.lexjunior.lexalerts.network.LanSyncClient
import com.lexjunior.lexalerts.network.LanSyncServer
import com.lexjunior.lexalerts.service.MonitorWatchdogWorker
import com.lexjunior.lexalerts.service.VoiceAnnouncementEngine
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

class LexAlertsApp : Application() {

    lateinit var database: LexAlertsDatabase
        private set

    lateinit var settingsRepository: SettingsRepository
        private set

    lateinit var paymentRepository: PaymentRepository
        private set

    lateinit var voiceEngine: VoiceAnnouncementEngine
        private set

    lateinit var lanSyncServer: LanSyncServer
        private set

    lateinit var lanSyncClient: LanSyncClient
        private set

    val appUpdateChecker: AppUpdateChecker by lazy { PlatformAppUpdater.createChecker(this) }

    val localBackupManager: LocalBackupManager by lazy { LocalBackupManager(this) }

    private val _satelliteEphemeralFeed = MutableStateFlow<List<PaymentRecord>>(emptyList())
    val satelliteEphemeralFeed: StateFlow<List<PaymentRecord>> = _satelliteEphemeralFeed.asStateFlow()

    override fun onCreate() {
        super.onCreate()
        PeruvianSpeechDictionary.initFromAssets(this)
        database = LexAlertsDatabase.getInstance(this)
        settingsRepository = SettingsRepository(this)
        paymentRepository = PaymentRepository(
            context = this,
            paymentDao = database.paymentDao(),
            pairedDeviceDao = database.pairedDeviceDao()
        )
        voiceEngine = VoiceAnnouncementEngine(this, settingsRepository)
        lanSyncServer = LanSyncServer(
            paymentRepository = paymentRepository,
            principalAliasProvider = { settingsRepository.current.deviceAlias }
        )
        lanSyncClient = LanSyncClient { incomingPayment, role ->
            val currentSettings = settingsRepository.current
            if (currentSettings.usageMode != UsageMode.BUSINESS ||
                !currentSettings.monitorEnabled ||
                PlatformAppUpdater.isForcedLockActive(this)
            ) {
                return@LanSyncClient
            }
            voiceEngine.enqueue(incomingPayment)
            if (role == DeviceRole.MULTICAJA) {
                paymentRepository.ingestPayment(incomingPayment)
            } else if (role == DeviceRole.SATELLITE) {
                _satelliteEphemeralFeed.value = (listOf(incomingPayment) + _satelliteEphemeralFeed.value).take(5)
            }
        }

        MonitorWatchdogWorker.schedulePeriodic(this)
    }

    override fun onTerminate() {
        lanSyncServer.closeAll()
        lanSyncClient.shutdown()
        voiceEngine.shutdown()
        super.onTerminate()
    }

    companion object {
        fun from(context: Context): LexAlertsApp =
            context.applicationContext as LexAlertsApp
    }
}
