package com.lexjunior.lexalerts.data.repository

import android.content.Context
import com.lexjunior.lexalerts.data.local.DailySummaryTuple
import com.lexjunior.lexalerts.data.local.PairedDeviceDao
import com.lexjunior.lexalerts.data.local.PairedDeviceEntity
import com.lexjunior.lexalerts.data.local.PaymentDao
import com.lexjunior.lexalerts.data.local.PaymentEntity
import com.lexjunior.lexalerts.domain.model.HistoryRetention
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.WalletProvider
import com.lexjunior.lexalerts.domain.parser.PaymentDeduplicator
import com.lexjunior.lexalerts.domain.security.LanPairingCrypto
import com.lexjunior.lexalerts.widget.LexAlertsWidgetProvider
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.map
import java.time.LocalDate
import java.time.ZoneId

class PaymentRepository(
    private val context: Context,
    private val paymentDao: PaymentDao,
    private val pairedDeviceDao: PairedDeviceDao
) {
    private val deduplicator = PaymentDeduplicator()

    private val _newPayments = MutableSharedFlow<PaymentRecord>(extraBufferCapacity = 32)
    val newPayments: SharedFlow<PaymentRecord> = _newPayments.asSharedFlow()

    private val _simulatedAlerts = MutableSharedFlow<PaymentRecord>(extraBufferCapacity = 8)
    val simulatedAlerts: SharedFlow<PaymentRecord> = _simulatedAlerts.asSharedFlow()

    fun observeAllPayments(): Flow<List<PaymentRecord>> =
        paymentDao.observeAllPayments().map { list -> list.map { it.toDomain() } }

    fun observeTodaySummary(zoneId: ZoneId = ZoneId.systemDefault()): Flow<DailySummaryTuple> =
        paymentDao.observeDailySummary(startOfTodayMs(zoneId))

    fun observePairedDevices(): Flow<List<PairedDeviceEntity>> =
        pairedDeviceDao.observeActiveDevices()

    suspend fun getTodayPayments(zoneId: ZoneId = ZoneId.systemDefault()): List<PaymentRecord> =
        paymentDao.getPaymentsSince(startOfTodayMs(zoneId)).map { it.toDomain() }

    suspend fun getPaymentsSince(fromMs: Long): List<PaymentRecord> =
        paymentDao.getPaymentsSince(fromMs).map { it.toDomain() }

    suspend fun getTodaySnapshot(zoneId: ZoneId = ZoneId.systemDefault()): Pair<DailySummaryTuple, PaymentRecord?> {
        val start = startOfTodayMs(zoneId)
        val summary = paymentDao.getDailySummarySnapshot(start)
        val latest = paymentDao.getLatestSince(start)?.toDomain()
        return summary to latest
    }

    suspend fun getAllPaymentsSnapshot(): List<PaymentRecord> =
        paymentDao.getAllPaymentsSnapshot().map { it.toDomain() }

    fun emitSimulatedTestAlert(record: PaymentRecord): Boolean {
        if (!deduplicator.shouldAccept(record.fingerprint, record.receivedAtEpochMs)) {
            return false
        }
        return _simulatedAlerts.tryEmit(record)
    }

    suspend fun ingestPayment(
        record: PaymentRecord,
        persistToHistory: Boolean = true
    ): PaymentRecord? {
        val isSimulation = record.wallet == WalletProvider.TEST_SIMULATION ||
            (!record.verifiedFromSystem && !record.isManualEntry)
        if (isSimulation) {
            emitSimulatedTestAlert(record)
            return null
        }

        if (!deduplicator.shouldAccept(record.fingerprint, record.receivedAtEpochMs)) {
            return null
        }

        if (!persistToHistory) {
            _newPayments.tryEmit(record)
            return record
        }

        val insertedId = paymentDao.insertIgnore(PaymentEntity.fromDomain(record))
        if (insertedId == -1L) {
            return null
        }

        val saved = record.copy(id = insertedId)
        _newPayments.tryEmit(saved)
        LexAlertsWidgetProvider.requestUpdate(context)
        return saved
    }

    suspend fun restoreBackupPayments(records: List<PaymentRecord>): Int {
        val realEntities = records
            .filter { it.wallet != WalletProvider.TEST_SIMULATION && it.amountCents > 0L }
            .map { PaymentEntity.fromDomain(it.copy(id = 0L)) }
        if (realEntities.isEmpty()) return 0
        val rowIds = paymentDao.insertIgnoreAll(realEntities)
        val insertedCount = rowIds.count { it != -1L }
        if (insertedCount > 0) {
            LexAlertsWidgetProvider.requestUpdate(context)
        }
        return insertedCount
    }

    suspend fun recordManualSale(
        amountCents: Long,
        customerName: String,
        note: String,
        deviceAlias: String
    ): PaymentRecord? {
        if (amountCents <= 0L) return null
        val now = System.currentTimeMillis()
        val fingerprint = LanPairingCrypto.sha256Hex("manual|$now|$amountCents|$deviceAlias|$customerName")
        val record = PaymentRecord(
            wallet = WalletProvider.MANUAL_CASH,
            amountCents = amountCents,
            senderName = customerName.ifBlank { "Venta en Efectivo" },
            sourcePackage = context.packageName,
            deviceAlias = deviceAlias.ifBlank { "Principal" },
            receivedAtEpochMs = now,
            verifiedFromSystem = false,
            isManualEntry = true,
            note = note.trim(),
            fingerprint = fingerprint,
            rawPreview = "Registro manual"
        )
        return ingestPayment(record, persistToHistory = true)
    }

    suspend fun upsertPairedDevice(device: PairedDeviceEntity) {
        pairedDeviceDao.upsert(device)
    }

    suspend fun findActiveDevice(deviceId: String): PairedDeviceEntity? =
        pairedDeviceDao.findActiveById(deviceId)

    suspend fun touchPairedDevice(deviceId: String, seenAtMs: Long) {
        pairedDeviceDao.touchLastSeen(deviceId, seenAtMs)
    }

    suspend fun revokePairedDevice(deviceId: String) {
        pairedDeviceDao.revoke(deviceId)
    }

    suspend fun deletePaymentById(id: Long) {
        paymentDao.deleteById(id)
        LexAlertsWidgetProvider.requestUpdate(context)
    }

    suspend fun clearAllHistory() {
        paymentDao.deleteAll()
        deduplicator.clear()
        LexAlertsWidgetProvider.requestUpdate(context)
    }

    suspend fun applyRetention(retention: HistoryRetention, zoneId: ZoneId = ZoneId.systemDefault()): Int {
        val days = retention.days ?: return 0
        val cutoffMs = if (days <= 1) {
            startOfTodayMs(zoneId)
        } else {
            LocalDate.now(zoneId)
                .minusDays((days - 1).toLong())
                .atStartOfDay(zoneId)
                .toInstant()
                .toEpochMilli()
        }
        val deleted = paymentDao.deleteOlderThan(cutoffMs)
        if (deleted > 0) {
            LexAlertsWidgetProvider.requestUpdate(context)
        }
        return deleted
    }

    companion object {
        fun startOfTodayMs(zoneId: ZoneId = ZoneId.systemDefault()): Long =
            LocalDate.now(zoneId)
                .atStartOfDay(zoneId)
                .toInstant()
                .toEpochMilli()
    }
}
