using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LexPOS.Core.Services;

public sealed record PosInstallerPaths(
    string InstallDirectory,
    string InstalledExePath,
    string DataDirectory,
    string WebViewCacheDirectory,
    string DesktopShortcutPath,
    string StartMenuDirectory,
    string StartMenuShortcutPath,
    string TaskbarPinnedDirectory,
    string UninstallRegistrySubKey)
{
    public static PosInstallerPaths CreateDefault(string? customDataDirectory = null)
    {
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

        string installDir = Path.Combine(localApp, "Programs", "LexJuniorPOS");
        string dataDir = !string.IsNullOrWhiteSpace(customDataDirectory)
            ? Path.GetFullPath(customDataDirectory)
            : Path.Combine(localApp, "LexJuniorPOS");
        string startMenuDir = Path.Combine(programs, "Lex Junior");

        return new PosInstallerPaths(
            InstallDirectory: installDir,
            InstalledExePath: Path.Combine(installDir, "LexPOS.exe"),
            DataDirectory: dataDir,
            WebViewCacheDirectory: Path.Combine(dataDir, "WebView2Data"),
            DesktopShortcutPath: Path.Combine(desktop, "Lex Junior POS.lnk"),
            StartMenuDirectory: startMenuDir,
            StartMenuShortcutPath: Path.Combine(startMenuDir, "Lex Junior POS.lnk"),
            TaskbarPinnedDirectory: Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
            UninstallRegistrySubKey: @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LexJuniorPOS");
    }
}

public sealed record PosDatabaseInspection(
    bool DbExists,
    long DbSizeBytes,
    int MediaFilesCount,
    DateTimeOffset? LastModifiedUtc,
    string DataDirectory)
{
    public string FriendlySummary
    {
        get
        {
            if (!DbExists && MediaFilesCount == 0)
                return "No hay base de datos previa: iniciarás con un negocio limpio desde cero.";

            double kb = Math.Max(1.0, Math.Round(DbSizeBytes / 1024.0, 1));
            string datePart = LastModifiedUtc.HasValue
                ? $" · último uso {LastModifiedUtc.Value.ToLocalTime():dd/MM/yyyy HH:mm}"
                : string.Empty;
            string mediaPart = MediaFilesCount > 0
                ? $" y {MediaFilesCount} archivo(s) multimedia/logos"
                : string.Empty;
            return $"Base de datos existente detectada ({kb:0.#} KB{mediaPart}{datePart}). Tus productos, ventas y fiados se conservarán.";
        }
    }
}

public sealed record PosPrereqState(
    bool WebView2Ready,
    string WebView2Version,
    bool IsAlreadyInstalled,
    bool InstalledIsSameOrNewer,
    bool BinaryNeedsReplacement,
    string InstalledVersion,
    string CurrentVersion,
    PosDatabaseInspection Database)
{
    public string SummaryText
    {
        get
        {
            string wvLine = WebView2Ready
                ? $"✓ WebView2 Runtime v{WebView2Version} (listo, no se reinstala)"
                : "⬇ WebView2 Runtime no detectado (el instalador intentará configurarlo)";

            string appLine = !IsAlreadyInstalled
                ? $"⬇ Lex Junior POS v{CurrentVersion} se instalará limpio en tu perfil"
                : BinaryNeedsReplacement
                    ? $"↻ Lex Junior POS v{CurrentVersion} tiene una compilación nueva (se actualizará sin tocar tus datos)"
                    : InstalledIsSameOrNewer
                        ? $"✓ Lex Junior POS v{InstalledVersion} ya está instalado al día"
                        : $"↻ Actualizar Lex Junior POS (v{InstalledVersion} → v{CurrentVersion})";

            return $"{wvLine}\n{appLine}\n• {Database.FriendlySummary}";
        }
    }
}

public sealed record PosUninstallResult(
    bool DatabaseDeleted,
    bool DatabasePreserved,
    bool WebViewCacheRemoved,
    string DataDirectory,
    string InstallDirectory);

public static class PosInstallerService
{
    public const string AppUserModelId = "LexJunior.POS";
    public const string CurrentVersionFallback = "1.0.0";

    public static string CurrentVersionString
    {
        get
        {
            Version? v = Assembly.GetEntryAssembly()?.GetName().Version
                ?? typeof(PosInstallerService).Assembly.GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : CurrentVersionFallback;
        }
    }

    public static bool ShouldRunAsUninstaller(string[]? args)
    {
        if (args == null) return false;
        return args.Any(a =>
            string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase));
    }

    public static bool ShouldRunAsSilentFlag(string[]? args)
    {
        if (args == null) return false;
        return args.Any(a =>
            string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "-s", StringComparison.OrdinalIgnoreCase));
    }

    public static bool ShouldRunAsInstaller(string[]? args, string? processPathOverride = null)
    {
        if (ShouldRunAsUninstaller(args))
            return false;

        if (args != null)
        {
            foreach (string a in args)
            {
                if (string.Equals(a, "--install", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "/install", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--setup", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "/setup", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        string exePath = processPathOverride ?? Environment.ProcessPath ?? string.Empty;
        string exeName = Path.GetFileNameWithoutExtension(exePath);
        return exeName.Contains("Setup", StringComparison.OrdinalIgnoreCase) ||
               exeName.Contains("Installer", StringComparison.OrdinalIgnoreCase) ||
               exeName.Contains("Instalador", StringComparison.OrdinalIgnoreCase);
    }

    public static string? ResolveWebView2VersionFromRegistry()
    {
        const string clientGuid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        string[] subKeys =
        {
            $@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{clientGuid}",
            $@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{clientGuid}"
        };

        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                foreach (string subKey in subKeys)
                {
                    try
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                        using var key = baseKey.OpenSubKey(subKey);
                        string? pv = key?.GetValue("pv") as string;
                        if (!string.IsNullOrWhiteSpace(pv) && pv != "0.0.0.0")
                            return pv.Trim();
                    }
                    catch { }
                }
            }
        }

        return null;
    }

    public static PosDatabaseInspection InspectDatabase(PosInstallerPaths paths)
    {
        string dbPath = Path.Combine(paths.DataDirectory, "lexpos.db");
        string walPath = Path.Combine(paths.DataDirectory, "lexpos.db-wal");
        string mediaDir = Path.Combine(paths.DataDirectory, "media");

        bool exists = File.Exists(dbPath);
        long size = 0;
        DateTimeOffset? lastMod = null;
        if (exists)
        {
            try
            {
                var fi = new FileInfo(dbPath);
                size += fi.Length;
                lastMod = fi.LastWriteTimeUtc;
                if (File.Exists(walPath))
                    size += new FileInfo(walPath).Length;
            }
            catch { }
        }

        int mediaCount = 0;
        if (Directory.Exists(mediaDir))
        {
            try
            {
                mediaCount = Directory.EnumerateFiles(mediaDir).Count();
            }
            catch { }
        }

        return new PosDatabaseInspection(exists, size, mediaCount, lastMod, paths.DataDirectory);
    }

    public static PosPrereqState InspectPrerequisites(
        PosInstallerPaths? pathsOverride = null,
        string? webView2VersionDetected = null,
        string? currentSourceExeOverride = null)
    {
        var paths = pathsOverride ?? PosInstallerPaths.CreateDefault();
        string? wvRaw = !string.IsNullOrWhiteSpace(webView2VersionDetected)
            ? webView2VersionDetected
            : ResolveWebView2VersionFromRegistry();

        bool wvReady = !string.IsNullOrWhiteSpace(wvRaw);
        string wvText = string.IsNullOrWhiteSpace(wvRaw) ? "No encontrado" : wvRaw.Split(' ', '-')[0];

        string currentVerText = CurrentVersionString;
        Version.TryParse(currentVerText, out Version? currentVer);
        currentVer ??= new Version(1, 0, 0);

        bool installed = File.Exists(paths.InstalledExePath);
        string installedVerText = string.Empty;
        bool sameOrNewer = false;
        bool binaryDiffers = false;

        string sourceExe = !string.IsNullOrWhiteSpace(currentSourceExeOverride)
            ? currentSourceExeOverride
            : (Environment.ProcessPath ?? string.Empty);

        if (installed)
        {
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(paths.InstalledExePath);
                string raw = (fvi.FileVersion ?? fvi.ProductVersion ?? "1.0.0").Split('+')[0];
                if (Version.TryParse(raw, out Version? iv))
                {
                    var normInst = new Version(iv.Major, iv.Minor, Math.Max(0, iv.Build));
                    installedVerText = $"{normInst.Major}.{normInst.Minor}.{normInst.Build}";
                    if (normInst > currentVer)
                    {
                        sameOrNewer = true;
                    }
                    else if (normInst == currentVer)
                    {
                        bool differs = !string.IsNullOrWhiteSpace(sourceExe) &&
                                       File.Exists(sourceExe) &&
                                       !FilesHaveIdenticalSha256(sourceExe, paths.InstalledExePath);
                        if (differs)
                        {
                            sameOrNewer = false;
                            binaryDiffers = true;
                        }
                        else
                        {
                            sameOrNewer = true;
                        }
                    }
                }
            }
            catch { }
        }

        return new PosPrereqState(
            WebView2Ready: wvReady,
            WebView2Version: wvText,
            IsAlreadyInstalled: installed,
            InstalledIsSameOrNewer: sameOrNewer,
            BinaryNeedsReplacement: binaryDiffers,
            InstalledVersion: installedVerText,
            CurrentVersion: currentVerText,
            Database: InspectDatabase(paths));
    }

    public static bool FilesHaveIdenticalSha256(string pathA, string pathB)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB) ||
                !File.Exists(pathA) || !File.Exists(pathB))
                return false;

            if (string.Equals(Path.GetFullPath(pathA), Path.GetFullPath(pathB), StringComparison.OrdinalIgnoreCase))
                return true;

            if (new FileInfo(pathA).Length != new FileInfo(pathB).Length)
                return false;

            using var sha = SHA256.Create();
            using var fsA = File.OpenRead(pathA);
            byte[] hA = sha.ComputeHash(fsA);
            using var fsB = File.OpenRead(pathB);
            byte[] hB = sha.ComputeHash(fsB);
            return CryptographicOperations.FixedTimeEquals(hA, hB);
        }
        catch
        {
            return false;
        }
    }

    public static async Task InstallAsync(
        bool createDesktopShortcut,
        bool createStartMenuShortcut,
        IProgress<(int Percent, string Status)>? progress = null,
        PosInstallerPaths? pathsOverride = null,
        Action<string>? extractIconAction = null,
        string? webView2VersionOverride = null,
        CancellationToken ct = default)
    {
        var paths = pathsOverride ?? PosInstallerPaths.CreateDefault();
        var prereq = InspectPrerequisites(paths, webView2VersionOverride);

        if (!prereq.WebView2Ready)
        {
            progress?.Report((15, "Descargando Microsoft Edge WebView2 Runtime..."));
            await TryEnsureWebView2RuntimeAsync(ct).ConfigureAwait(false);
        }

        bool needsCopy = !prereq.IsAlreadyInstalled || !prereq.InstalledIsSameOrNewer || prereq.BinaryNeedsReplacement;
        if (needsCopy)
        {
            progress?.Report((30, "Cerrando instancias activas de Lex Junior POS..."));
            await Task.Run(StopOtherPosProcesses, ct).ConfigureAwait(false);

            progress?.Report((55, "Copiando archivos del sistema POS local..."));
            await Task.Run(() => CopyCurrentBuildToInstallDir(paths), ct).ConfigureAwait(false);
        }
        else
        {
            progress?.Report((55, $"Lex Junior POS v{prereq.InstalledVersion} ya está actualizado (manteniendo base de datos)."));
        }

        progress?.Report((75, "Configurando icono oficial y documentos..."));
        Directory.CreateDirectory(paths.InstallDirectory);
        string iconPath = Path.Combine(paths.InstallDirectory, "pos.ico");
        try { extractIconAction?.Invoke(iconPath); } catch { }

        progress?.Report((88, "Creando accesos directos y registrando en Windows..."));
        await Task.Run(() =>
        {
            if (createDesktopShortcut)
            {
                CreateWindowsShortcut(
                    paths.DesktopShortcutPath,
                    paths.InstalledExePath,
                    paths.InstallDirectory,
                    iconPath,
                    "Lex Junior POS — Punto de Venta, Caja e Inventario 100% Local");
            }

            if (createStartMenuShortcut)
            {
                Directory.CreateDirectory(paths.StartMenuDirectory);
                CreateWindowsShortcut(
                    paths.StartMenuShortcutPath,
                    paths.InstalledExePath,
                    paths.InstallDirectory,
                    iconPath,
                    "Lex Junior POS — Sistema Comercial 100% Local");
            }

            UpdatePinnedTaskbarShortcut(paths, iconPath);
            RegisterInWindowsAddRemovePrograms(paths, iconPath);
            RefreshShell();
        }, ct).ConfigureAwait(false);

        progress?.Report((100, "¡Instalación de Lex Junior POS completada con éxito!"));
    }

    public static async Task<PosUninstallResult> UninstallAsync(
        bool deleteDatabaseAndBusinessData,
        IProgress<(int Percent, string Status)>? progress = null,
        PosInstallerPaths? pathsOverride = null,
        bool scheduleSelfDeleteFolder = true)
    {
        var paths = pathsOverride ?? PosInstallerPaths.CreateDefault();

        progress?.Report((20, "Cerrando procesos activos de Lex Junior POS..."));
        await Task.Run(StopOtherPosProcesses).ConfigureAwait(false);

        progress?.Report((48, "Eliminando accesos directos y registro de Windows..."));
        await Task.Run(() =>
        {
            TryDeleteFile(paths.DesktopShortcutPath);
            TryDeleteFile(paths.StartMenuShortcutPath);
            try
            {
                if (Directory.Exists(paths.StartMenuDirectory) &&
                    !Directory.EnumerateFileSystemEntries(paths.StartMenuDirectory).Any())
                {
                    Directory.Delete(paths.StartMenuDirectory, recursive: false);
                }
            }
            catch { }

            DeletePinnedTaskbarShortcut(paths);
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(paths.UninstallRegistrySubKey, throwOnMissingSubKey: false);
            }
            catch { }
        }).ConfigureAwait(false);

        progress?.Report((72, "Limpiando caché temporal de WebView2..."));
        bool wvRemoved = await Task.Run(() => DeleteDirectoryBestEffort(paths.WebViewCacheDirectory)).ConfigureAwait(false);

        bool dbDeleted = false;
        if (deleteDatabaseAndBusinessData)
        {
            progress?.Report((86, "Eliminando base de datos SQLite, logos y respaldos locales..."));
            dbDeleted = await Task.Run(() => DeleteDirectoryBestEffort(paths.DataDirectory)).ConfigureAwait(false);
        }
        else
        {
            progress?.Report((86, "Conservando tu base de datos y configuraciones del negocio..."));
        }

        if (scheduleSelfDeleteFolder)
        {
            progress?.Report((95, "Programando limpieza de carpeta de programa..."));
            ScheduleSelfDeletionOfInstallDir(paths.InstallDirectory);
        }

        RefreshShell();
        progress?.Report((100, "Desinstalación completada."));

        bool dbPreserved = !deleteDatabaseAndBusinessData && Directory.Exists(paths.DataDirectory);
        return new PosUninstallResult(
            DatabaseDeleted: dbDeleted,
            DatabasePreserved: dbPreserved,
            WebViewCacheRemoved: wvRemoved,
            DataDirectory: paths.DataDirectory,
            InstallDirectory: paths.InstallDirectory);
    }

    private static void CopyCurrentBuildToInstallDir(PosInstallerPaths paths)
    {
        Directory.CreateDirectory(paths.InstallDirectory);
        string currentExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
            throw new InvalidOperationException("No se pudo localizar el ejecutable origen para instalar Lex Junior POS.");

        string currentDir = Path.GetDirectoryName(currentExe) ?? string.Empty;
        if (!string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(paths.InstalledExePath), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(currentExe, paths.InstalledExePath, overwrite: true);

            // Si es despliegue no single-file (contiene LexPOS.dll junto al exe), copiar también dependencias y Assets
            if (File.Exists(Path.Combine(currentDir, "LexPOS.dll")))
            {
                CopyDirectoryRecursive(currentDir, paths.InstallDirectory, excludeFileName: Path.GetFileName(currentExe));
            }
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir, string? excludeFileName = null)
    {
        Directory.CreateDirectory(targetDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string name = Path.GetFileName(file);
            if (!string.IsNullOrEmpty(excludeFileName) && string.Equals(name, excludeFileName, StringComparison.OrdinalIgnoreCase))
                continue;
            try { File.Copy(file, Path.Combine(targetDir, name), overwrite: true); } catch { }
        }
        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string subName = Path.GetFileName(subDir);
            CopyDirectoryRecursive(subDir, Path.Combine(targetDir, subName));
        }
    }

    public static void StopOtherPosProcesses()
    {
        int currentPid = Environment.ProcessId;
        foreach (Process proc in Process.GetProcessesByName("LexPOS"))
        {
            try
            {
                if (proc.Id != currentPid && !proc.HasExited)
                {
                    try
                    {
                        if (proc.MainWindowHandle != IntPtr.Zero)
                            proc.CloseMainWindow();
                    }
                    catch { }

                    bool exited = proc.WaitForExit(8000);
                    if (!exited && !proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(3000);
                    }
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static async Task TryEnsureWebView2RuntimeAsync(CancellationToken ct)
    {
        string tempSetup = Path.Combine(Path.GetTempPath(), $"MicrosoftEdgeWebview2Setup_POS_{Guid.NewGuid():N}.exe");
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(8) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LexJuniorPOS-Installer/1.0");
            using var resp = await client.GetAsync("https://go.microsoft.com/fwlink/p/?LinkId=2124703", ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using (var fs = File.Create(tempSetup))
            {
                await resp.Content.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            if (!VerifyAuthenticodeAndMicrosoftSigner(tempSetup))
                return;

            using var proc = Process.Start(new ProcessStartInfo(tempSetup, "/silent /install")
            {
                UseShellExecute = true
            });
            if (proc != null)
            {
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            }
        }
        catch
        {
            // No bloquear instalación offline; al abrir mostrará aviso amigable si falta WebView2
        }
        finally
        {
            TryDeleteFile(tempSetup);
        }
    }

    private static bool VerifyAuthenticodeAndMicrosoftSigner(string filePath)
    {
        try
        {
            if (!VerifyAuthenticodeSignature(filePath))
                return false;

            #pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(filePath));
            #pragma warning restore SYSLIB0057
            return cert.Subject.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void RegisterInWindowsAddRemovePrograms(PosInstallerPaths paths, string iconPath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(paths.UninstallRegistrySubKey);
            if (key == null) return;

            key.SetValue("DisplayName", "Lex Junior POS", RegistryValueKind.String);
            key.SetValue("DisplayVersion", CurrentVersionString, RegistryValueKind.String);
            key.SetValue("Publisher", "Lex Junior", RegistryValueKind.String);
            key.SetValue("DisplayIcon", File.Exists(iconPath) ? iconPath : paths.InstalledExePath, RegistryValueKind.String);
            key.SetValue("InstallLocation", paths.InstallDirectory, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{paths.InstalledExePath}\" --uninstall", RegistryValueKind.String);
            key.SetValue("URLInfoAbout", "https://lexjunior.pages.dev/#/lex-pos", RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

            if (File.Exists(paths.InstalledExePath))
            {
                int kb = (int)Math.Max(1024, new FileInfo(paths.InstalledExePath).Length / 1024L);
                key.SetValue("EstimatedSize", kb, RegistryValueKind.DWord);
            }
        }
        catch { }
    }

    private static void UpdatePinnedTaskbarShortcut(PosInstallerPaths paths, string iconPath)
    {
        try
        {
            if (!Directory.Exists(paths.TaskbarPinnedDirectory)) return;
            foreach (string file in Directory.GetFiles(paths.TaskbarPinnedDirectory, "*Lex Junior POS*.lnk"))
            {
                CreateWindowsShortcut(file, paths.InstalledExePath, paths.InstallDirectory, iconPath, "Lex Junior POS");
            }
        }
        catch { }
    }

    private static void DeletePinnedTaskbarShortcut(PosInstallerPaths paths)
    {
        try
        {
            if (!Directory.Exists(paths.TaskbarPinnedDirectory)) return;
            foreach (string file in Directory.GetFiles(paths.TaskbarPinnedDirectory, "*Lex Junior POS*.lnk"))
            {
                TryDeleteFile(file);
            }
        }
        catch { }
    }

    private static void ScheduleSelfDeletionOfInstallDir(string installDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir)) return;
            string currentExe = Environment.ProcessPath ?? string.Empty;
            string? currentDir = Path.GetDirectoryName(currentExe);
            bool runningInsideInstallDir = !string.IsNullOrWhiteSpace(currentDir) &&
                string.Equals(Path.GetFullPath(currentDir), Path.GetFullPath(installDir), StringComparison.OrdinalIgnoreCase);

            if (!runningInsideInstallDir)
            {
                DeleteDirectoryBestEffort(installDir);
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/C ping 127.0.0.1 -n 3 > nul & rmdir /S /Q \"{installDir}\"",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch { }
    }

    private static bool DeleteDirectoryBestEffort(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return false;

        try
        {
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static void RefreshShell()
    {
        try { SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST | SHCNF_FLUSH, IntPtr.Zero, IntPtr.Zero); } catch { }
    }

    internal static void CreateWindowsShortcut(
        string lnkPath,
        string targetExe,
        string workingDir,
        string iconPath,
        string description,
        string? arguments = null)
    {
        try
        {
            TryDeleteFile(lnkPath);

            var shellLink = (IShellLinkW)new CShellLink();
            shellLink.SetPath(targetExe);
            shellLink.SetWorkingDirectory(workingDir);
            shellLink.SetDescription(description);
            if (!string.IsNullOrWhiteSpace(arguments))
                shellLink.SetArguments(arguments);

            shellLink.SetIconLocation(File.Exists(iconPath) ? iconPath : targetExe, 0);

            try
            {
                var propertyStore = (IPropertyStore)shellLink;
                var pkey = new PROPERTYKEY(new Guid("{9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3}"), 5);
                var pv = new PROPVARIANT
                {
                    vt = 31,
                    pwszVal = Marshal.StringToCoTaskMemUni(AppUserModelId)
                };
                try
                {
                    propertyStore.SetValue(ref pkey, ref pv);
                    propertyStore.Commit();
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pv.pwszVal);
                }
            }
            catch { }

            var persistFile = (IPersistFile)shellLink;
            persistFile.Save(lnkPath, true);
        }
        catch
        {
            try
            {
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object? shell = Activator.CreateInstance(shellType);
                if (shell == null) return;
                object? shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                if (shortcut == null) return;
                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetExe });
                scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDir });
                scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
                if (!string.IsNullOrWhiteSpace(arguments))
                    scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { arguments });
                scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { File.Exists(iconPath) ? $"{iconPath},0" : $"{targetExe},0" });
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            catch { }
        }
    }

    [DllImport("shell32.dll", SetLastError = true)]
    public static extern void SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string appId);

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private const uint SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;
    private const uint SHCNF_FLUSH = 0x1000;

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, out IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PROPERTYKEY pkey);
        void GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        void SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        void Commit();
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder ppszFileName);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
        public PROPERTYKEY(Guid guid, uint id) { fmtid = guid; pid = id; }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pwszVal;
    }

    // ── WinVerifyTrust Authenticode check para WebView2 bootstrapper ─────────
    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, IntPtr pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    private static bool VerifyAuthenticodeSignature(string filePath)
    {
        IntPtr fileInfoPtr = IntPtr.Zero;
        IntPtr dataPtr = IntPtr.Zero;
        try
        {
            Guid actionGuid = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePath,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };
            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = fileInfoPtr,
                dwStateAction = 1, // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00000040 // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            dataPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_DATA>());
            Marshal.StructureToPtr(data, dataPtr, false);

            int result = WinVerifyTrust(IntPtr.Zero, actionGuid, dataPtr);

            data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            Marshal.StructureToPtr(data, dataPtr, false);
            WinVerifyTrust(IntPtr.Zero, actionGuid, dataPtr);

            return result == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
            if (dataPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(dataPtr);
        }
    }
}
