using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LexBrowser.Core;

/// <summary>
/// Descubridor, lanzador e instalador bajo demanda de Lex Junior POS
/// (complemento opcional dentro de Lex Browser, también utilizable por separado).
/// </summary>
public static class LexPosLauncher
{
    private const string GitHubReleaseApiUrl = "https://api.github.com/repos/JuniorJhair/Lex-Junior/releases/tags/pos-v1.0";
    private const string DirectInstallerFallbackUrl = "https://github.com/JuniorJhair/Lex-Junior/releases/download/pos-v1.0/LexPosSetup.exe";

    public static string InstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "LexJuniorPOS");

    public static string InstalledExePath => Path.Combine(InstallDirectory, "LexPOS.exe");

    public static string? FindPosExecutable()
    {
        var candidates = new List<string>
        {
            InstalledExePath,
            Path.Combine(AppContext.BaseDirectory, "LexPOS.exe"),
            Path.Combine(AppContext.BaseDirectory, "LexPOS", "LexPOS.exe")
        };

        // Resolución en entorno de desarrollo o compilación local del repositorio
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6; i++)
        {
            candidates.Add(Path.Combine(dir, "LexPOS", "LexPOS", "bin", "Release", "net8.0-windows", "LexPOS.exe"));
            candidates.Add(Path.Combine(dir, "LexPOS", "LexPOS", "bin", "Debug", "net8.0-windows", "LexPOS.exe"));
            var parent = Directory.GetParent(dir);
            if (parent == null) break;
            dir = parent.FullName;
        }

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    public static bool IsPosInstalled() => FindPosExecutable() != null;

    public static bool TryLaunchPos()
    {
        string? exePath = FindPosExecutable();
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? InstallDirectory,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindLocalBundledSetupExe()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6; i++)
        {
            string candidate = Path.Combine(dir, "dist", "LexPosSetup.exe");
            if (File.Exists(candidate))
                return candidate;
            var parent = Directory.GetParent(dir);
            if (parent == null) break;
            dir = parent.FullName;
        }
        return null;
    }

    public static async Task<(bool Success, string? ErrorMessage)> DownloadAndInstallPosAsync(
        IProgress<(double? Percent, string Status)> progress,
        CancellationToken ct = default)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LexJuniorPosInstall");
        Directory.CreateDirectory(tempDir);
        string installerPath = Path.Combine(tempDir, "LexPosSetup.exe");

        try
        {
            string? localSetup = FindLocalBundledSetupExe();
            if (!string.IsNullOrWhiteSpace(localSetup) && File.Exists(localSetup))
            {
                progress.Report((75, "Instalador local encontrado, configurando Lex Junior POS..."));
                var localProc = Process.Start(new ProcessStartInfo
                {
                    FileName = localSetup,
                    Arguments = "--install --silent",
                    UseShellExecute = true
                });
                if (localProc != null)
                {
                    await localProc.WaitForExitAsync(ct).ConfigureAwait(false);
                }
                if (File.Exists(InstalledExePath))
                {
                    progress.Report((100, "¡Instalado! Abriendo Lex Junior POS..."));
                    TryLaunchPos();
                    return (true, null);
                }
            }

            progress.Report((null, "Buscando paquete oficial de Lex Junior POS..."));
            string downloadUrl = DirectInstallerFallbackUrl;
            string? expectedSha256 = null;

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LexJuniorBrowser/1.0 (+https://github.com/JuniorJhair/Lex-Junior)");

            try
            {
                using var metaResp = await http.GetAsync(GitHubReleaseApiUrl, ct).ConfigureAwait(false);
                if (metaResp.IsSuccessStatusCode)
                {
                    string json = await metaResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var asset in assets.EnumerateArray())
                        {
                            string? name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                            if (!string.IsNullOrEmpty(name) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                string? url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                                if (!string.IsNullOrEmpty(url)) downloadUrl = url;
                                break;
                            }
                        }
                    }

                    if (doc.RootElement.TryGetProperty("body", out var bodyEl))
                    {
                        string body = bodyEl.GetString() ?? "";
                        var m = Regex.Match(body, @"LexPosSetup\.exe[^\r\n]*?([a-fA-F0-9]{64})", RegexOptions.IgnoreCase);
                        if (m.Success) expectedSha256 = m.Groups[1].Value.ToLowerInvariant();
                    }
                }
            }
            catch
            {
                // Usar URL directa de respaldo si la API GitHub falla temporalmente
            }

            progress.Report((0, "Descargando LexPosSetup.exe..."));
            using (var resp = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    return (false, $"El instalador aún no está publicado en Releases ({(int)resp.StatusCode}). Puedes compilar o abrir LexPOS.exe directamente.");
                }

                long? total = resp.Content.Headers.ContentLength;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fs = new FileStream(installerPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                byte[] buffer = new byte[81920];
                long readTotal = 0;
                int n;
                while ((n = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    readTotal += n;
                    if (total.HasValue && total.Value > 0)
                    {
                        progress.Report((Math.Min(95.0, (double)readTotal * 95.0 / total.Value), "Descargando Lex Junior POS..."));
                    }
                }
            }

            if (!string.IsNullOrEmpty(expectedSha256))
            {
                progress.Report((96, "Verificando firma SHA-256..."));
                await using var verifyStream = File.OpenRead(installerPath);
                byte[] hash = await SHA256.HashDataAsync(verifyStream, ct).ConfigureAwait(false);
                string actual = Convert.ToHexString(hash).ToLowerInvariant();
                if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return (false, "Verificación SHA-256 fallida. Descarga cancelada por seguridad.");
                }
            }

            progress.Report((98, "Instalando complemento Lex Junior POS..."));
            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = "--install --silent",
                UseShellExecute = true
            });
            if (proc != null)
            {
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            }

            if (!File.Exists(InstalledExePath))
                return (false, "No se detectó LexPOS.exe después de ejecutar el instalador.");

            progress.Report((100, "¡Instalado! Abriendo Lex Junior POS..."));
            TryLaunchPos();
            return (true, null);
        }
        catch (OperationCanceledException)
        {
            return (false, "Instalación cancelada.");
        }
        catch (Exception ex)
        {
            return (false, $"No se pudo descargar o instalar: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(installerPath)) File.Delete(installerPath); } catch { }
        }
    }
}
