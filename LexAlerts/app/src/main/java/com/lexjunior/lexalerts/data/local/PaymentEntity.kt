package com.lexjunior.lexalerts.data.local

import androidx.room.Entity
import androidx.room.Index
import androidx.room.PrimaryKey
import com.lexjunior.lexalerts.domain.model.PaymentRecord
import com.lexjunior.lexalerts.domain.model.WalletProvider

@Entity(
    tableName = "payments",
    indices = [
        Index(value = ["receivedAtEpochMs"]),
        Index(value = ["walletId"]),
        Index(value = ["fingerprint"], unique = true)
    ]
)
data class PaymentEntity(
    @PrimaryKey(autoGenerate = true)
    val id: Long = 0L,
    val walletId: String,
    val amountCents: Long,
    val senderName: String,
    val sourcePackage: String,
    val deviceAlias: String,
    val receivedAtEpochMs: Long,
    val verifiedFromSystem: Boolean,
    val isManualEntry: Boolean,
    val note: String,
    val securityCode: String = "",
    val fingerprint: String,
    val rawPreview: String
) {
    fun toDomain(): PaymentRecord = PaymentRecord(
        id = id,
        wallet = WalletProvider.fromId(walletId),
        amountCents = amountCents,
        senderName = senderName,
        sourcePackage = sourcePackage,
        deviceAlias = deviceAlias,
        receivedAtEpochMs = receivedAtEpochMs,
        verifiedFromSystem = verifiedFromSystem,
        isManualEntry = isManualEntry,
        note = note,
        securityCode = securityCode,
        fingerprint = fingerprint,
        rawPreview = rawPreview
    )

    companion object {
        fun fromDomain(record: PaymentRecord): PaymentEntity = PaymentEntity(
            id = record.id,
            walletId = record.wallet.id,
            amountCents = record.amountCents,
            senderName = record.senderName,
            sourcePackage = record.sourcePackage,
            deviceAlias = record.deviceAlias,
            receivedAtEpochMs = record.receivedAtEpochMs,
            verifiedFromSystem = record.verifiedFromSystem,
            isManualEntry = record.isManualEntry,
            note = record.note,
            securityCode = record.securityCode,
            fingerprint = record.fingerprint,
            rawPreview = record.rawPreview
        )
    }
}
