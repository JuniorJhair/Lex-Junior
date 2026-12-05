package com.lexjunior.lexalerts.domain.update

import com.lexjunior.lexalerts.BuildConfig
import java.net.URI
import java.security.MessageDigest
import java.util.Locale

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
    val releaseNotes: String = "",
    val apkDownloadUrl: String = "",
    val backupApkDownloadUrl: String = "",
    val sha256: String = "",
    val fileSizeBytes: Long = 0L
)

sealed class UpdateEvaluation {
    data object UpToDate : UpdateEvaluation()

    data class OptionalUpdate(
        val targetChannel: InstallChannel,
        val actionUrl: String,
        val latestVersionName: String,
        val releaseNotes: String,
        val latestVersionCode: Int = 0,
        val apkDownloadUrl: String = "",
        val backupApkDownloadUrl: String = "",
        val sha256: String = "",
        val fileSizeBytes: Long = 0L
    ) : UpdateEvaluation()

    data class ForcedUpdateRequired(
        val targetChannel: InstallChannel,
        val actionUrl: String,
        val latestVersionName: String,
        val releaseNotes: String,
        val latestVersionCode: Int = 0,
        val apkDownloadUrl: String = "",
        val backupApkDownloadUrl: String = "",
        val sha256: String = "",
        val fileSizeBytes: Long = 0L
    ) : UpdateEvaluation()
}

/**
 * Punto de extensión para actualizaciones opcionales u obligatorias:
 * - Edición Google Play (`BuildConfig.IS_PLAY_DISTRIBUTION == true`): nunca incluye código ni permisos
 *   de instalación externa ni `REQUEST_INSTALL_PACKAGES`.
 * - Edición Web (`direct`): lee `lexjunior.pages.dev/updates/lexalerts.json`, verifica SHA-256
 *   y permite actualizar el APK desde dentro de la app (o migrar a Play Store si se activa).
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
                actionUrl = RemoteUpdateManifestParser.resolveUrl(manifest.directUrl)
            }
        }

        val resolvedApkUrl = if (channel == InstallChannel.DIRECT_WEB) {
            RemoteUpdateManifestParser.resolveUrl(manifest.apkDownloadUrl)
        } else {
            ""
        }
        val resolvedBackupApkUrl = if (channel == InstallChannel.DIRECT_WEB) {
            RemoteUpdateManifestParser.resolveUrl(manifest.backupApkDownloadUrl)
        } else {
            ""
        }

        if (manifest.forceUpdate && currentVersionCode < manifest.minRequiredVersionCode) {
            return UpdateEvaluation.ForcedUpdateRequired(
                targetChannel = channel,
                actionUrl = actionUrl,
                latestVersionName = manifest.latestVersionName,
                releaseNotes = manifest.releaseNotes,
                latestVersionCode = manifest.latestVersionCode,
                apkDownloadUrl = resolvedApkUrl,
                backupApkDownloadUrl = resolvedBackupApkUrl,
                sha256 = manifest.sha256.lowercase(Locale.ROOT),
                fileSizeBytes = manifest.fileSizeBytes.coerceAtLeast(0L)
            )
        }

        if (currentVersionCode < manifest.latestVersionCode) {
            return UpdateEvaluation.OptionalUpdate(
                targetChannel = channel,
                actionUrl = actionUrl,
                latestVersionName = manifest.latestVersionName,
                releaseNotes = manifest.releaseNotes,
                latestVersionCode = manifest.latestVersionCode,
                apkDownloadUrl = resolvedApkUrl,
                backupApkDownloadUrl = resolvedBackupApkUrl,
                sha256 = manifest.sha256.lowercase(Locale.ROOT),
                fileSizeBytes = manifest.fileSizeBytes.coerceAtLeast(0L)
            )
        }

        return UpdateEvaluation.UpToDate
    }
}

object RemoteUpdateManifestParser {
    const val DIRECT_MANIFEST_URL = "https://lexjunior.pages.dev/updates/lexalerts.json"
    const val GITHUB_RAW_MANIFEST_URL =
        "https://raw.githubusercontent.com/JuniorJhair/Lex-Junior/master/website/updates/lexalerts.json"
    const val DIRECT_SITE_BASE_URL = "https://lexjunior.pages.dev"

    private val ALLOWED_HOSTS = setOf(
        "lexjunior.pages.dev",
        "play.google.com",
        "github.com",
        "raw.githubusercontent.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    )

    fun pickStrongerManifest(
        primary: RemoteUpdateManifest?,
        fallback: RemoteUpdateManifest?
    ): RemoteUpdateManifest? {
        if (primary == null) return fallback
        if (fallback == null) return primary
        return when {
            fallback.latestVersionCode > primary.latestVersionCode -> fallback
            primary.latestVersionCode > fallback.latestVersionCode -> primary
            fallback.forceUpdate && !primary.forceUpdate -> fallback
            fallback.minRequiredVersionCode > primary.minRequiredVersionCode -> fallback
            else -> primary
        }
    }

    private val SHA256_HEX_REGEX = Regex("^[0-9a-f]{64}$")

    fun resolveUrl(url: String, baseUrl: String = DIRECT_SITE_BASE_URL): String {
        val trimmed = url.trim()
        if (trimmed.isEmpty()) return ""
        return when {
            trimmed.startsWith("https://", ignoreCase = true) -> trimmed
            trimmed.startsWith("http://", ignoreCase = true) -> trimmed
            trimmed.startsWith("./") -> "${baseUrl.trimEnd('/')}/${trimmed.removePrefix("./")}"
            trimmed.startsWith("/") -> "${baseUrl.trimEnd('/')}$trimmed"
            else -> "${baseUrl.trimEnd('/')}/$trimmed"
        }
    }

    fun isAllowedUpdateUrl(url: String): Boolean {
        val trimmed = url.trim()
        if (!trimmed.startsWith("https://", ignoreCase = true)) return false
        return runCatching {
            val host = URI(trimmed).host?.lowercase(Locale.ROOT).orEmpty()
            host in ALLOWED_HOSTS
        }.getOrDefault(false)
    }

    fun computeSha256Hex(bytes: ByteArray): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(bytes)
        return digest.joinToString("") { "%02x".format(it) }
    }

    fun isValidSha256Match(actualHex: String, expectedHex: String): Boolean {
        val normActual = actualHex.trim().lowercase(Locale.ROOT)
        val normExpected = expectedHex.trim().lowercase(Locale.ROOT)
        if (!SHA256_HEX_REGEX.matches(normActual) || !SHA256_HEX_REGEX.matches(normExpected)) {
            return false
        }
        return normActual == normExpected
    }

    fun parseJson(raw: String): RemoteUpdateManifest? {
        val fields = parseFlatJsonObject(raw) ?: return null
        val versionCode = fields["latestVersionCode"]?.toIntOrNull() ?: return null
        val versionName = fields["latestVersionName"]?.takeIf { it.isNotBlank() } ?: return null
        if (versionCode <= 0) return null

        val minRequired = fields["minRequiredVersionCode"]?.toIntOrNull() ?: 1
        val forceUpdate = fields["forceUpdate"]?.toBooleanStrictOrNull() ?: false
        val playActive = fields["playStoreActive"]?.toBooleanStrictOrNull() ?: false
        val playUrl = fields["playStoreUrl"].orEmpty()
        val directUrl = fields["directUrl"].orEmpty()
        val apkUrl = fields["apkDownloadUrl"].orEmpty()
        val backupApkUrl = fields["backupApkDownloadUrl"].orEmpty()
        val sha256 = fields["sha256"].orEmpty().trim().lowercase(Locale.ROOT)
        val fileSizeBytes = fields["fileSizeBytes"]?.toLongOrNull()?.coerceAtLeast(0L) ?: 0L
        val releaseNotes = fields["releaseNotes"].orEmpty()

        return RemoteUpdateManifest(
            latestVersionCode = versionCode,
            latestVersionName = versionName,
            minRequiredVersionCode = minRequired,
            forceUpdate = forceUpdate,
            playStoreActive = playActive,
            playStoreUrl = playUrl,
            directUrl = directUrl,
            releaseNotes = releaseNotes,
            apkDownloadUrl = apkUrl,
            backupApkDownloadUrl = backupApkUrl,
            sha256 = sha256,
            fileSizeBytes = fileSizeBytes
        )
    }

    private fun parseFlatJsonObject(raw: String): Map<String, String>? {
        val s = raw.trim()
        if (!s.startsWith("{") || !s.endsWith("}")) return null
        val result = linkedMapOf<String, String>()
        var i = 1
        val n = s.length - 1

        fun skipWs() {
            while (i < n && s[i].isWhitespace()) i++
        }

        fun readJsonString(): String? {
            if (i >= n || s[i] != '"') return null
            i++
            val sb = StringBuilder()
            while (i < n) {
                val c = s[i++]
                when (c) {
                    '"' -> return sb.toString()
                    '\\' -> {
                        if (i >= n) return null
                        when (val esc = s[i++]) {
                            '"' -> sb.append('"')
                            '\\' -> sb.append('\\')
                            '/' -> sb.append('/')
                            'b' -> sb.append('\b')
                            'f' -> sb.append('\u000C')
                            'n' -> sb.append('\n')
                            'r' -> sb.append('\r')
                            't' -> sb.append('\t')
                            'u' -> {
                                if (i + 4 > n) return null
                                val code = s.substring(i, i + 4).toIntOrNull(16) ?: return null
                                sb.append(code.toChar())
                                i += 4
                            }
                            else -> sb.append(esc)
                        }
                    }
                    else -> sb.append(c)
                }
            }
            return null
        }

        fun skipNestedValue() {
            var depth = 0
            var inStr = false
            while (i < n) {
                val c = s[i++]
                if (inStr) {
                    if (c == '\\' && i < n) {
                        i++
                    } else if (c == '"') {
                        inStr = false
                    }
                } else {
                    when (c) {
                        '"' -> inStr = true
                        '{', '[' -> depth++
                        '}', ']' -> {
                            depth--
                            if (depth <= 0) return
                        }
                    }
                }
            }
        }

        while (i < n) {
            skipWs()
            if (i >= n) break
            if (s[i] == ',') {
                i++
                continue
            }
            val key = readJsonString() ?: return null
            skipWs()
            if (i >= n || s[i] != ':') return null
            i++
            skipWs()
            if (i >= n) return null
            when (s[i]) {
                '"' -> {
                    val v = readJsonString() ?: return null
                    result[key] = v
                }
                '{', '[' -> skipNestedValue()
                else -> {
                    val start = i
                    while (i < n && s[i] != ',' && s[i] != '}' && !s[i].isWhitespace()) i++
                    val token = s.substring(start, i)
                    if (!token.equals("null", ignoreCase = true)) {
                        result[key] = token
                    }
                }
            }
        }
        return result
    }
}
