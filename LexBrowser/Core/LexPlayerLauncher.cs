using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LexBrowser.Core;

public static class LexPlayerLauncher
{
    public const string PlayerReleaseTag = "player-v1.1";

    public const string PlayerSetupDownloadUrl =
        $"https://github.com/{UpdateManager.GitHubOwner}/{UpdateManager.GitHubRepo}/releases/download/{PlayerReleaseTag}/LexJuniorPlayerSetup.exe";

    public static string InstalledPlayerDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LexJuniorPlayer");

    public static string InstalledPlayerExePath =>
        Path.Combine(InstalledPlayerDir, "LexJuniorPlayer.exe");

    public static string? FindInstalledPlayerExe()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            InstalledPlayerExePath,
            Path.Combine(baseDir, "LexJuniorPlayer.exe"),
            Path.Combine(baseDir, "LexJuniorPlayer", "LexJuniorPlayer.exe")
        };

        // Workspace / dev layout fallbacks
        try
        {
            var probe = baseDir;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(probe); i++)
            {
                candidates.Add(Path.Combine(probe, "Lex Junior Player", "LexJuniorPlayer", "LexJuniorPlayer", "bin", "Release", "net8.0-windows", "LexJuniorPlayer.exe"));
                candidates.Add(Path.Combine(probe, "Lex Junior Player", "LexJuniorPlayer", "App", "LexJuniorPlayer.exe"));
                candidates.Add(Path.Combine(probe, "LexJuniorPlayer", "App", "LexJuniorPlayer.exe"));
                probe = Path.GetDirectoryName(probe);
            }
        }
        catch { }

        foreach (var path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                return path;
        }

        return null;
    }

    public static string? FindLocalPlayerSetupExe()
    {
        var baseDir = AppContext.BaseDirectory;
        var updatesDir = Path.Combine(InstallerService.UserDataDir, "Updates", "LexJuniorPlayerSetup.exe");
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "LexJuniorPlayerSetup.exe"),
            updatesDir
        };

        try
        {
            var probe = baseDir;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(probe); i++)
            {
                candidates.Add(Path.Combine(probe, "dist", "LexJuniorPlayerSetup.exe"));
                probe = Path.GetDirectoryName(probe);
            }
        }
        catch { }

        foreach (var path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                return path;
        }

        return null;
    }

    public static bool IsPlayerInstalled() => FindInstalledPlayerExe() != null;

    public static bool TryLaunchInstalledPlayer(out string? error)
    {
        error = null;
        var exe = FindInstalledPlayerExe();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            error = "Lex Junior Player no está instalado todavía.";
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? InstalledPlayerDir,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryLaunchLocalSetup(out string? setupPath)
    {
        setupPath = FindLocalPlayerSetupExe();
        if (string.IsNullOrWhiteSpace(setupPath) || !File.Exists(setupPath))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = setupPath,
                Arguments = "--install",
                WorkingDirectory = Path.GetDirectoryName(setupPath) ?? InstalledPlayerDir,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<string> DownloadSetupInstallerAsync(
        IProgress<(int Percent, string Status)> progress,
        CancellationToken ct = default)
    {
        var updatesDir = Path.Combine(InstallerService.UserDataDir, "Updates");
        Directory.CreateDirectory(updatesDir);
        var finalPath = Path.Combine(updatesDir, "LexJuniorPlayerSetup.exe");
        var partPath = Path.Combine(updatesDir, $"LexJuniorPlayerSetup_{Guid.NewGuid():N}.part");

        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LexJuniorBrowser-PlayerFetch/1.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");

        progress.Report((3, "Verificando integridad oficial en GitHub Releases..."));
        string tagApi = $"https://api.github.com/repos/{UpdateManager.GitHubOwner}/{UpdateManager.GitHubRepo}/releases/tags/{Uri.EscapeDataString(PlayerReleaseTag)}";
        string downloadUrl = PlayerSetupDownloadUrl;
        string? expectedSha256 = null;
        long expectedSize = 0;

        using (var metaResp = await client.GetAsync(tagApi, HttpCompletionOption.ResponseContentRead, ct))
        {
            metaResp.EnsureSuccessStatusCode();
            string metaJson = await metaResp.Content.ReadAsStringAsync(ct);
            using var doc = System.Text.Json.JsonDocument.Parse(metaJson);
            if (doc.RootElement.TryGetProperty("assets", out var assetsProp) &&
                assetsProp.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out var nProp) ? (nProp.GetString() ?? "") : "";
                    if (!string.Equals(assetName.Trim(), "LexJuniorPlayerSetup.exe", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string? bUrl = asset.TryGetProperty("browser_download_url", out var bProp) ? bProp.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(bUrl))
                        downloadUrl = bUrl;
                    expectedSha256 = asset.TryGetProperty("digest", out var dProp)
                        ? UpdateManager.ParseAssetSha256Digest(dProp.GetString())
                        : null;
                    if (asset.TryGetProperty("size", out var sProp) && sProp.TryGetInt64(out long sVal) && sVal > 0)
                        expectedSize = sVal;
                    break;
                }
            }
        }

        if (!UpdateManager.IsTrustedGitHubReleaseDownloadUrl(downloadUrl) || string.IsNullOrEmpty(expectedSha256))
        {
            throw new InvalidOperationException("No se pudo obtener el digest SHA-256 oficial de LexJuniorPlayerSetup.exe desde GitHub.");
        }

        try
        {
            progress.Report((5, "Conectando con el lanzamiento oficial en GitHub..."));
            using var resp = await client.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength ?? expectedSize;
            await using (var net = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fs = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buf = new byte[65536];
                long received = 0;
                int read;
                while ((read = await net.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, read), ct);
                    received += read;
                    if (total > 0)
                    {
                        int pct = 5 + (int)Math.Clamp(received * 88.0 / total, 0, 88);
                        progress.Report((pct, $"Descargando LexJuniorPlayerSetup.exe: {received / (1024.0 * 1024.0):F1} / {total / (1024.0 * 1024.0):F1} MB..."));
                    }
                }
                await fs.FlushAsync(ct);
            }

            progress.Report((95, "Verificando firma SHA-256 del instalador descargado..."));
            bool hashOk = await UpdateManager.VerifyDownloadedInstallerAsync(partPath, expectedSha256, expectedSize);
            if (!hashOk)
            {
                throw new InvalidOperationException("El instalador descargado de Lex Junior Player no superó la verificación SHA-256.");
            }

            File.Move(partPath, finalPath, overwrite: true);
            partPath = string.Empty;

            progress.Report((100, "Instalador verificado y descargado. Abriendo asistente inteligente..."));
            return finalPath;
        }
        finally
        {
            try
            {
                if (!string.IsNullOrEmpty(partPath) && File.Exists(partPath))
                    File.Delete(partPath);
            }
            catch { }
        }
    }
}
