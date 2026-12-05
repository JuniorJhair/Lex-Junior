param(
    [Parameter(Mandatory = $false)]
    [string]$ReleaseNotes = "Incluye billetera Bim Perú, refuerzo de volumen Turbo Mercado con protección auditiva y actualizaciones directas desde la app.",

    [switch]$ForceUpdate,

    [Parameter(Mandatory = $false)]
    [int]$MinRequiredVersionCode = 0,

    [switch]$PlayStoreActive,

    [switch]$PublishToGitHub,

    [switch]$SkipGradleBuild
)

$ErrorActionPreference = "Stop"

$alertsRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $alertsRoot
$gradleFile = Join-Path $alertsRoot "app\build.gradle.kts"
$gradleRaw = [System.IO.File]::ReadAllText($gradleFile, [System.Text.Encoding]::UTF8)

if ($gradleRaw -notmatch "versionCode\s*=\s*(\d+)") {
    throw "No se pudo leer versionCode en $gradleFile"
}
$versionCode = [int]$Matches[1]

if ($gradleRaw -notmatch 'versionName\s*=\s*"([^"]+)"') {
    throw "No se pudo leer versionName en $gradleFile"
}
$versionName = $Matches[1]

if ($MinRequiredVersionCode -le 0) {
    $MinRequiredVersionCode = if ($ForceUpdate) { $versionCode } else { 1 }
}

if (-not $SkipGradleBuild) {
    Write-Host "1. Ejecutando pruebas y compilando LexAlerts Direct Release v$versionName (código $versionCode)..." -ForegroundColor Cyan
    $env:JAVA_HOME = "C:\Program Files\Java\jdk-17"
    Push-Location $alertsRoot
    try {
        & .\gradlew.bat :app:testDirectDebugUnitTest :app:testPlayDebugUnitTest :app:assembleDirectRelease :app:assemblePlayRelease --offline --no-daemon
        if ($LASTEXITCODE -ne 0) {
            throw "Gradle falló con código $LASTEXITCODE"
        }
    } finally {
        Pop-Location
    }
}

$apkSource = Join-Path $alertsRoot "app\build\outputs\apk\direct\release\app-direct-release.apk"
if (!(Test-Path -LiteralPath $apkSource)) {
    throw "No se encontró el APK Direct Release en $apkSource"
}

$downloadsDir = Join-Path $repoRoot "website\downloads"
$updatesDir = Join-Path $repoRoot "website\updates"
New-Item -ItemType Directory -Path $downloadsDir -Force | Out-Null
New-Item -ItemType Directory -Path $updatesDir -Force | Out-Null

$apkFileName = "LexAlerts-v$versionName.apk"
$apkTarget = Join-Path $downloadsDir $apkFileName
Copy-Item -LiteralPath $apkSource -Destination $apkTarget -Force

$sha256 = (Get-FileHash -LiteralPath $apkTarget -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeBytes = (Get-Item -LiteralPath $apkTarget).Length
$sizeMbText = [System.String]::Format([System.Globalization.CultureInfo]::InvariantCulture, "{0:0.0}", ($sizeBytes / 1MB))

$backupUrl = "https://raw.githubusercontent.com/JuniorJhair/Lex-Junior/master/website/downloads/$apkFileName"
$releaseTag = "alerts-v$versionName"
if ($PublishToGitHub) {
    $ghExe = "C:\Program Files\GitHub CLI\gh.exe"
    if (!(Test-Path $ghExe)) { $ghExe = "gh" }
    Write-Host "2. Publicando APK en GitHub Release $releaseTag (JuniorJhair/Lex-Junior)..." -ForegroundColor Cyan
    $ErrorActionPreference = "Continue"
    & $ghExe release view $releaseTag --repo JuniorJhair/Lex-Junior 2>$null | Out-Null
    $exists = ($LASTEXITCODE -eq 0)
    $ErrorActionPreference = "Stop"
    if ($exists) {
        & $ghExe release upload $releaseTag $apkTarget --clobber --repo JuniorJhair/Lex-Junior
    } else {
        & $ghExe release create $releaseTag $apkTarget --latest=false --title "Lex Alerts v$versionName (Android APK)" --notes $ReleaseNotes --repo JuniorJhair/Lex-Junior
    }
    $backupUrl = "https://github.com/JuniorJhair/Lex-Junior/releases/download/$releaseTag/$apkFileName"
}

$manifestObj = [ordered]@{
    schemaVersion = 1
    latestVersionCode = $versionCode
    latestVersionName = $versionName
    minRequiredVersionCode = $MinRequiredVersionCode
    forceUpdate = [bool]$ForceUpdate
    playStoreActive = [bool]$PlayStoreActive
    playStoreUrl = "https://play.google.com/store/apps/details?id=com.lexjunior.lexalerts"
    directUrl = "./#lex-alerts"
    apkDownloadUrl = "./downloads/$apkFileName"
    backupApkDownloadUrl = $backupUrl
    sha256 = $sha256
    fileSizeBytes = $sizeBytes
    releaseNotes = $ReleaseNotes
}

$manifestJson = ($manifestObj | ConvertTo-Json -Depth 4) + [Environment]::NewLine
$manifestPath = Join-Path $updatesDir "lexalerts.json"
[System.IO.File]::WriteAllText($manifestPath, $manifestJson, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[OK] Publicación web + GitHub OTA lista:" -ForegroundColor Green
Write-Host "  APK       : $apkTarget ($sizeBytes bytes / $sizeMbText MB)" -ForegroundColor White
Write-Host "  Respaldo  : $backupUrl" -ForegroundColor White
Write-Host "  SHA-256   : $sha256" -ForegroundColor White
Write-Host "  Manifiesto: $manifestPath" -ForegroundColor White
Write-Host "  Obligatoria: $ForceUpdate (minRequiredVersionCode=$MinRequiredVersionCode)" -ForegroundColor White
