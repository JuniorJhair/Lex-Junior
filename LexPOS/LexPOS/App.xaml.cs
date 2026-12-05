using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using LexPOS.Core.Services;

namespace LexPOS;

public partial class App : Application
{
    public static string InstallDirectory => PosInstallerPaths.CreateDefault().InstallDirectory;
    public static string InstalledExePath => PosInstallerPaths.CreateDefault().InstalledExePath;

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            PosInstallerService.SetCurrentProcessExplicitAppUserModelID(PosInstallerService.AppUserModelId);
        }
        catch { }

        base.OnStartup(e);

        string[] args = e.Args ?? Array.Empty<string>();
        string? customDataDir = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                customDataDir = args[i + 1];
                break;
            }
        }

        if (PosInstallerService.ShouldRunAsUninstaller(args))
        {
            var uninstaller = new InstallWindow(isUninstallMode: true, customDataDirectory: customDataDir);
            MainWindow = uninstaller;
            uninstaller.Show();
            return;
        }

        if (PosInstallerService.ShouldRunAsInstaller(args))
        {
            if (PosInstallerService.ShouldRunAsSilentFlag(args))
            {
                try
                {
                    await PosInstallerService.InstallAsync(
                        createDesktopShortcut: true,
                        createStartMenuShortcut: true,
                        progress: null,
                        pathsOverride: PosInstallerPaths.CreateDefault(customDataDir),
                        extractIconAction: ExtractEmbeddedIconToDisk);
                    Shutdown(0);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        $"No se pudo completar la instalación de Lex Junior POS:\n{ex.Message}",
                        "Lex Junior POS",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    Shutdown(1);
                }
                return;
            }

            var installer = new InstallWindow(isUninstallMode: false, customDataDirectory: customDataDir);
            MainWindow = installer;
            installer.Show();
            return;
        }

        var main = new MainWindow(customDataDir);
        MainWindow = main;
        main.Show();
    }

    public static void ExtractEmbeddedIconToDisk(string targetIconPath)
    {
        try
        {
            var streamInfo = GetResourceStream(new Uri("pack://application:,,,/LexPOS;component/Assets/pos.ico"));
            if (streamInfo?.Stream != null)
            {
                string? dir = Path.GetDirectoryName(targetIconPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var s = streamInfo.Stream;
                using var fs = new FileStream(targetIconPath, FileMode.Create, FileAccess.Write);
                s.CopyTo(fs);
            }
        }
        catch { }
    }

    public static void LaunchInstalledPos()
    {
        try
        {
            if (File.Exists(InstalledExePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = InstalledExePath,
                    WorkingDirectory = InstallDirectory,
                    UseShellExecute = true
                });
            }
        }
        catch { }
    }
}
