package com.lexjunior.lexalerts.update

import android.content.Context
import android.content.Intent
import com.lexjunior.lexalerts.domain.update.AppUpdateChecker
import com.lexjunior.lexalerts.domain.update.DisabledAppUpdateChecker
import com.lexjunior.lexalerts.domain.update.UpdateEvaluation

object PlatformAppUpdater {
    const val supportsInAppUpdate: Boolean = false

    fun createChecker(context: Context? = null): AppUpdateChecker = DisabledAppUpdateChecker()

    fun isForcedLockActive(context: Context): Boolean = false

    fun loadCachedForcedUpdate(context: Context): UpdateEvaluation.ForcedUpdateRequired? = null

    suspend fun checkManually(context: Context): Result<UpdateEvaluation> =
        Result.success(UpdateEvaluation.UpToDate)

    suspend fun checkInBackgroundIfDue(context: Context): UpdateEvaluation =
        UpdateEvaluation.UpToDate

    fun canInstallPackages(context: Context): Boolean = false

    suspend fun downloadVerifiedApk(
        context: Context,
        apkUrl: String,
        backupApkUrl: String = "",
        expectedSha256: String,
        targetVersionCode: Int,
        targetVersionName: String,
        onProgress: (UpdateInstallProgress) -> Unit
    ): UpdateInstallProgress {
        val error = UpdateInstallProgress.Error("Las actualizaciones de esta edición se gestionan por Google Play.")
        onProgress(error)
        return error
    }

    fun createInstallIntent(context: Context, filePath: String): Intent? = null

    fun createUnknownSourcesIntent(context: Context): Intent? = null
}
