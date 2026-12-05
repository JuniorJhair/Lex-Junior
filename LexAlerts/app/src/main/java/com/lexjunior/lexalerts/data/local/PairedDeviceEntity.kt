package com.lexjunior.lexalerts.data.local

import androidx.room.Entity
import androidx.room.PrimaryKey
import com.lexjunior.lexalerts.domain.model.DeviceRole

@Entity(tableName = "paired_devices")
data class PairedDeviceEntity(
    @PrimaryKey
    val deviceId: String,
    val alias: String,
    val roleId: String,
    val sharedSecretHex: String,
    val pairedAtEpochMs: Long,
    val lastSeenEpochMs: Long,
    val revoked: Boolean = false
) {
    val role: DeviceRole
        get() = DeviceRole.fromId(roleId)
}
