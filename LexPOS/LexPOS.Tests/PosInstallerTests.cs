using System;
using System.IO;
using System.Threading.Tasks;
using LexPOS.Core.Services;
using Microsoft.Win32;
using Xunit;

namespace LexPOS.Tests;

public sealed class PosInstallerTests : IDisposable
{
    private readonly string _rootTemp;
    private readonly string _testRegSubKey;
    private readonly PosInstallerPaths _paths;

    public PosInstallerTests()
    {
        _rootTemp = Path.Combine(Path.GetTempPath(), $"LexPosInstallerTest_{Guid.NewGuid():N}");
        _testRegSubKey = $@"Software\LexJuniorPOS_UnitTest_{Guid.NewGuid():N}";
        string installDir = Path.Combine(_rootTemp, "ProgramFiles");
        string dataDir = Path.Combine(_rootTemp, "Data");
        string startMenuDir = Path.Combine(_rootTemp, "StartMenu", "Lex Junior");
        string desktopDir = Path.Combine(_rootTemp, "Desktop");
        string taskbarDir = Path.Combine(_rootTemp, "Taskbar");

        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(Path.Combine(dataDir, "media"));
        Directory.CreateDirectory(Path.Combine(dataDir, "WebView2Data", "Cache"));
        Directory.CreateDirectory(startMenuDir);
        Directory.CreateDirectory(desktopDir);
        Directory.CreateDirectory(taskbarDir);

        _paths = new PosInstallerPaths(
            InstallDirectory: installDir,
            InstalledExePath: Path.Combine(installDir, "LexPOS.exe"),
            DataDirectory: dataDir,
            WebViewCacheDirectory: Path.Combine(dataDir, "WebView2Data"),
            DesktopShortcutPath: Path.Combine(desktopDir, "Lex Junior POS.lnk"),
            StartMenuDirectory: startMenuDir,
            StartMenuShortcutPath: Path.Combine(startMenuDir, "Lex Junior POS.lnk"),
            TaskbarPinnedDirectory: taskbarDir,
            UninstallRegistrySubKey: _testRegSubKey);
    }

    public void Dispose()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(_testRegSubKey, throwOnMissingSubKey: false); } catch { }
        try { if (Directory.Exists(_rootTemp)) Directory.Delete(_rootTemp, recursive: true); } catch { }
    }

    [Fact]
    public void ModeDetection_HandlesSetupUninstallerAndInstalledApp()
    {
        Assert.True(PosInstallerService.ShouldRunAsInstaller(Array.Empty<string>(), @"C:\Downloads\LexPosSetup.exe"));
        Assert.True(PosInstallerService.ShouldRunAsInstaller(new[] { "--install", "--silent" }, @"C:\Apps\LexPOS.exe"));
        Assert.False(PosInstallerService.ShouldRunAsInstaller(Array.Empty<string>(), @"C:\Users\u\AppData\Local\Programs\LexJuniorPOS\LexPOS.exe"));
        Assert.False(PosInstallerService.ShouldRunAsInstaller(new[] { "--uninstall" }, @"C:\Downloads\LexPosSetup.exe"));

        Assert.True(PosInstallerService.ShouldRunAsUninstaller(new[] { "--uninstall" }));
        Assert.True(PosInstallerService.ShouldRunAsUninstaller(new[] { "/uninstall" }));
        Assert.False(PosInstallerService.ShouldRunAsUninstaller(new[] { "--install" }));

        Assert.True(PosInstallerService.ShouldRunAsSilentFlag(new[] { "--install", "--silent" }));
        Assert.True(PosInstallerService.ShouldRunAsSilentFlag(new[] { "/S" }));
    }

    [Fact]
    public void InspectDatabase_ReportsExistingDbAndMedia()
    {
        var emptyCheck = PosInstallerService.InspectDatabase(_paths);
        Assert.False(emptyCheck.DbExists);
        Assert.Contains("cero", emptyCheck.FriendlySummary, StringComparison.OrdinalIgnoreCase);

        File.WriteAllBytes(Path.Combine(_paths.DataDirectory, "lexpos.db"), new byte[4096]);
        File.WriteAllBytes(Path.Combine(_paths.DataDirectory, "media", "logo.png"), new byte[512]);

        var populated = PosInstallerService.InspectDatabase(_paths);
        Assert.True(populated.DbExists);
        Assert.Equal(4096, populated.DbSizeBytes);
        Assert.Equal(1, populated.MediaFilesCount);
        Assert.Contains("conservarán", populated.FriendlySummary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Uninstall_WhenKeepDatabaseSelected_CleansAppShortcutsCacheRegistryButPreservesDb()
    {
        File.WriteAllBytes(_paths.InstalledExePath, new byte[] { 1, 2, 3 });
        File.WriteAllText(_paths.DesktopShortcutPath, "lnk");
        File.WriteAllText(_paths.StartMenuShortcutPath, "lnk");
        File.WriteAllText(Path.Combine(_paths.TaskbarPinnedDirectory, "Lex Junior POS.lnk"), "lnk");
        File.WriteAllBytes(Path.Combine(_paths.DataDirectory, "lexpos.db"), new byte[] { 9, 8, 7, 6 });
        File.WriteAllBytes(Path.Combine(_paths.DataDirectory, "media", "logo.png"), new byte[] { 5, 4 });
        File.WriteAllText(Path.Combine(_paths.WebViewCacheDirectory, "Cache", "data.bin"), "cache");
        PosInstallerService.RegisterInWindowsAddRemovePrograms(_paths, _paths.InstalledExePath);

        PosUninstallResult res = await PosInstallerService.UninstallAsync(
            deleteDatabaseAndBusinessData: false,
            progress: null,
            pathsOverride: _paths,
            scheduleSelfDeleteFolder: true);

        Assert.False(res.DatabaseDeleted);
        Assert.True(res.DatabasePreserved);
        Assert.True(res.WebViewCacheRemoved);
        Assert.False(File.Exists(_paths.DesktopShortcutPath));
        Assert.False(File.Exists(_paths.StartMenuShortcutPath));
        Assert.False(File.Exists(Path.Combine(_paths.TaskbarPinnedDirectory, "Lex Junior POS.lnk")));
        Assert.False(Directory.Exists(_paths.WebViewCacheDirectory));
        Assert.False(Directory.Exists(_paths.InstallDirectory));
        Assert.True(File.Exists(Path.Combine(_paths.DataDirectory, "lexpos.db")));
        Assert.True(File.Exists(Path.Combine(_paths.DataDirectory, "media", "logo.png")));

        using var regKey = Registry.CurrentUser.OpenSubKey(_testRegSubKey);
        Assert.Null(regKey);
    }

    [Fact]
    public async Task Uninstall_WhenDeleteDatabaseSelected_WipesEverythingClean()
    {
        File.WriteAllBytes(_paths.InstalledExePath, new byte[] { 1, 2, 3 });
        File.WriteAllText(_paths.DesktopShortcutPath, "lnk");
        File.WriteAllBytes(Path.Combine(_paths.DataDirectory, "lexpos.db"), new byte[] { 9, 8, 7, 6 });
        File.WriteAllBytes(Path.Combine(_paths.DataDirectory, "media", "logo.png"), new byte[] { 5, 4 });
        PosInstallerService.RegisterInWindowsAddRemovePrograms(_paths, _paths.InstalledExePath);

        PosUninstallResult res = await PosInstallerService.UninstallAsync(
            deleteDatabaseAndBusinessData: true,
            progress: null,
            pathsOverride: _paths,
            scheduleSelfDeleteFolder: true);

        Assert.True(res.DatabaseDeleted);
        Assert.False(res.DatabasePreserved);
        Assert.False(Directory.Exists(_paths.DataDirectory));
        Assert.False(Directory.Exists(_paths.InstallDirectory));
        Assert.False(File.Exists(_paths.DesktopShortcutPath));
        using var regKey = Registry.CurrentUser.OpenSubKey(_testRegSubKey);
        Assert.Null(regKey);
    }
}
