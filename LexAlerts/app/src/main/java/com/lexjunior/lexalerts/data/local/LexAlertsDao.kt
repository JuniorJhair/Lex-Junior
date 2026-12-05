package com.lexjunior.lexalerts.data.local

import androidx.room.Dao
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.Query
import kotlinx.coroutines.flow.Flow

data class DailySummaryTuple(
    val totalCents: Long,
    val paymentCount: Int
)

@Dao
interface PaymentDao {
    @Query("SELECT * FROM payments ORDER BY receivedAtEpochMs DESC")
    fun observeAllPayments(): Flow<List<PaymentEntity>>

    @Query(
        """
        SELECT COALESCE(SUM(amountCents), 0) AS totalCents,
               COUNT(*) AS paymentCount
        FROM payments
        WHERE receivedAtEpochMs >= :startOfDayMs
        """
    )
    fun observeDailySummary(startOfDayMs: Long): Flow<DailySummaryTuple>

    @Query("SELECT * FROM payments WHERE receivedAtEpochMs >= :startOfDayMs ORDER BY receivedAtEpochMs DESC LIMIT 1")
    suspend fun getLatestSince(startOfDayMs: Long): PaymentEntity?

    @Query(
        """
        SELECT COALESCE(SUM(amountCents), 0) AS totalCents,
               COUNT(*) AS paymentCount
        FROM payments
        WHERE receivedAtEpochMs >= :startOfDayMs
        """
    )
    suspend fun getDailySummarySnapshot(startOfDayMs: Long): DailySummaryTuple

    @Query("SELECT * FROM payments WHERE receivedAtEpochMs >= :fromMs ORDER BY receivedAtEpochMs DESC")
    suspend fun getPaymentsSince(fromMs: Long): List<PaymentEntity>

    @Query("SELECT * FROM payments ORDER BY receivedAtEpochMs DESC")
    suspend fun getAllPaymentsSnapshot(): List<PaymentEntity>

    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun insertIgnore(entity: PaymentEntity): Long

    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun insertIgnoreAll(entities: List<PaymentEntity>): List<Long>

    @Query("DELETE FROM payments WHERE receivedAtEpochMs < :cutoffEpochMs")
    suspend fun deleteOlderThan(cutoffEpochMs: Long): Int

    @Query("DELETE FROM payments WHERE id = :id")
    suspend fun deleteById(id: Long)

    @Query("DELETE FROM payments")
    suspend fun deleteAll()
}

@Dao
interface PairedDeviceDao {
    @Query("SELECT * FROM paired_devices WHERE revoked = 0 ORDER BY pairedAtEpochMs DESC")
    fun observeActiveDevices(): Flow<List<PairedDeviceEntity>>

    @Query("SELECT * FROM paired_devices WHERE deviceId = :deviceId AND revoked = 0 LIMIT 1")
    suspend fun findActiveById(deviceId: String): PairedDeviceEntity?

    @Insert(onConflict = OnConflictStrategy.REPLACE)
    suspend fun upsert(device: PairedDeviceEntity)

    @Query("UPDATE paired_devices SET lastSeenEpochMs = :seenAt WHERE deviceId = :deviceId")
    suspend fun touchLastSeen(deviceId: String, seenAt: Long)

    @Query("UPDATE paired_devices SET revoked = 1 WHERE deviceId = :deviceId")
    suspend fun revoke(deviceId: String)

    @Query("UPDATE paired_devices SET revoked = 1")
    suspend fun revokeAll()
}
