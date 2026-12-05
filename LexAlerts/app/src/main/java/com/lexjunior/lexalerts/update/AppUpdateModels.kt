package com.lexjunior.lexalerts.update

import com.lexjunior.lexalerts.domain.update.UpdateEvaluation

sealed class UpdateInstallProgress {
    data object Idle : UpdateInstallProgress()
    data object Checking : UpdateInstallProgress()
    data class Downloading(
        val percent: Int,
        val downloadedBytes: Long,
        val totalBytes: Long
    ) : UpdateInstallProgress()
    data object VerifyingIntegrity : UpdateInstallProgress()
    data class ReadyToInstall(
        val filePath: String,
        val sha256Short: String
    ) : UpdateInstallProgress()
    data class PermissionRequired(
        val filePath: String
    ) : UpdateInstallProgress()
    data class Error(
        val message: String
    ) : UpdateInstallProgress()
}

data class UpdateUiState(
    val supportsInAppUpdate: Boolean = false,
    val isChecking: Boolean = false,
    val evaluation: UpdateEvaluation = UpdateEvaluation.UpToDate,
    val lastCheckedEpochMs: Long = 0L,
    val lastCheckFailedMessage: String? = null,
    val installProgress: UpdateInstallProgress = UpdateInstallProgress.Idle,
    val bannerDismissedForVersion: Int = 0
)
