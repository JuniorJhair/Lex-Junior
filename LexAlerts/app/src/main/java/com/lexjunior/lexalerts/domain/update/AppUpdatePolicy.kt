package com.lexjunior.lexalerts.domain.update

import com.lexjunior.lexalerts.BuildConfig

enum class InstallChannel {
    PLAY_STORE,
    DIRECT_WEB
}

data class RemoteUpdateManifest(
    val latestVersionCode: Int,
    val latestVersionName: String,
    val minRequiredVersionCode: Int,
    val forceUpdate: Boolean,
    val playStoreActive: Boolean,
    val playStoreUrl: String,
    val directUrl: String,
    val releaseNotes: String = ""
)

sealed class UpdateEvaluation {
    data object UpToDate : UpdateEvaluation()

    data class OptionalUpdate(
        val targetChannel: InstallChannel,
        val actionUrl: String,
        val latestVersionName: String,
        val releaseNotes: String
    ) : UpdateEvaluation()

    data class ForcedUpdateRequired(
        val targetChannel: InstallChannel,
        val actionUrl: String,
        val latestVersionName: String,
        val releaseNotes: String
    ) : UpdateEvaluation()
}

/**
 * Punto de extensión escalable para futuras actualizaciones opcionales u obligatorias.
 *
 * Estrategia futura sin base de datos:
 * - Edición Google Play (`BuildConfig.IS_PLAY_DISTRIBUTION == true`): usar Google Play
 *   In-App Updates (`AppUpdateType.IMMEDIATE`) como prioridad y nunca enlazar APKs externos.
 * - Edición Web (`direct`): leer un JSON estático en `lexjunior.pages.dev` con prioridad
 *   a Play Store si `playStoreActive == true` y respaldo al enlace web oficial.
 */
interface AppUpdateChecker {
    suspend fun checkForUpdates(): UpdateEvaluation
}

class DisabledAppUpdateChecker : AppUpdateChecker {
    override suspend fun checkForUpdates(): UpdateEvaluation = UpdateEvaluation.UpToDate
}

object AppUpdateEvaluator {

    fun evaluate(
        manifest: RemoteUpdateManifest,
        currentVersionCode: Int = BuildConfig.VERSION_CODE,
        isPlayDistribution: Boolean = BuildConfig.IS_PLAY_DISTRIBUTION
    ): UpdateEvaluation {
        val channel: InstallChannel
        val actionUrl: String

        when {
            isPlayDistribution -> {
                channel = InstallChannel.PLAY_STORE
                actionUrl = manifest.playStoreUrl
            }
            manifest.playStoreActive && manifest.playStoreUrl.isNotBlank() -> {
                channel = InstallChannel.PLAY_STORE
                actionUrl = manifest.playStoreUrl
            }
            else -> {
                channel = InstallChannel.DIRECT_WEB
                actionUrl = manifest.directUrl
            }
        }

        if (manifest.forceUpdate && currentVersionCode < manifest.minRequiredVersionCode) {
            return UpdateEvaluation.ForcedUpdateRequired(
                targetChannel = channel,
                actionUrl = actionUrl,
                latestVersionName = manifest.latestVersionName,
                releaseNotes = manifest.releaseNotes
            )
        }

        if (currentVersionCode < manifest.latestVersionCode) {
            return UpdateEvaluation.OptionalUpdate(
                targetChannel = channel,
                actionUrl = actionUrl,
                latestVersionName = manifest.latestVersionName,
                releaseNotes = manifest.releaseNotes
            )
        }

        return UpdateEvaluation.UpToDate
    }
}
