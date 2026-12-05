using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LexPOS.Core.Services;
using Microsoft.Web.WebView2.Core;

namespace LexPOS;

public partial class InstallWindow : Window
{
    private readonly bool _isUninstallMode;
    private readonly PosInstallerPaths _paths;
    private bool _isWorking;

    public InstallWindow(bool isUninstallMode = false, string? customDataDirectory = null)
    {
        InitializeComponent();
        _isUninstallMode = isUninstallMode;
        _paths = PosInstallerPaths.CreateDefault(customDataDirectory);

        TxtVersionBadge.Text = $"v{PosInstallerService.CurrentVersionString}";
        TxtInstallPath.Text = _paths.InstallDirectory;
        TxtDataPath.Text = _paths.DataDirectory;

        Loaded += (_, _) => ClampToWorkArea();

        if (_isUninstallMode)
        {
            ConfigureUninstallModeUi();
        }
        else
        {
            ConfigureInstallModeUi();
        }
    }

    private void ClampToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        if (work.Height > 0 && ActualHeight > work.Height * 0.92)
        {
            MaxHeight = Math.Max(420, work.Height * 0.92);
        }
        Left = work.Left + Math.Max(0, (work.Width - ActualWidth) / 2.0);
        Top = work.Top + Math.Max(0, (work.Height - ActualHeight) / 2.0);
    }

    private void ConfigureInstallModeUi()
    {
        string? wvDetected = TryDetectWebView2Version();
        PosPrereqState prereq = PosInstallerService.InspectPrerequisites(_paths, wvDetected);
        TxtPrereqSummary.Text = prereq.SummaryText;

        if (prereq.IsAlreadyInstalled && prereq.BinaryNeedsReplacement)
        {
            BtnPrimary.Content = $"🔄 Actualizar compilación v{prereq.CurrentVersion}";
        }
        else if (prereq.IsAlreadyInstalled && !prereq.InstalledIsSameOrNewer)
        {
            BtnPrimary.Content = $"🔄 Actualizar a v{prereq.CurrentVersion}";
        }
        else if (prereq.IsAlreadyInstalled && prereq.InstalledIsSameOrNewer)
        {
            BtnPrimary.Content = "✓ Ya instalado — Actualizar accesos";
        }
    }

    private void ConfigureUninstallModeUi()
    {
        Title = "Desinstalar Lex Junior POS";
        TxtHeaderTitle.Text = "DESINSTALAR LEX POS";
        TxtSubtitle.Text = "Eliminación limpia con control total sobre la base de datos de tu negocio";
        VersionBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x12, 0x19));
        VersionBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        TxtVersionBadge.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
        TxtVersionBadge.Text = "DESINSTALAR";
        LogoBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));

        PosDatabaseInspection dbInfo = PosInstallerService.InspectDatabase(_paths);
        TxtUninstallDbSummary.Text = $"Ruta de datos: {_paths.DataDirectory}\n{dbInfo.FriendlySummary}";

        PanelInstallMode.Visibility = Visibility.Collapsed;
        PanelUninstallMode.Visibility = Visibility.Visible;
        ProgressBarMain.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        BtnPrimary.Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        BtnPrimary.Content = "🗑️ Desinstalar Lex Junior POS";
        UpdateUninstallChoiceHighlight();
    }

    private static string? TryDetectWebView2Version()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch
        {
            return null;
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void CardKeepDb_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isWorking) return;
        OptKeepDb.IsChecked = true;
    }

    private void CardDeleteDb_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isWorking) return;
        OptDeleteDb.IsChecked = true;
    }

    private void UninstallChoice_Changed(object sender, RoutedEventArgs e) => UpdateUninstallChoiceHighlight();

    private void UpdateUninstallChoiceHighlight()
    {
        if (!IsLoaded && BannerKeepWarning == null) return;
        bool deleteDb = OptDeleteDb?.IsChecked == true;
        if (CardKeepDb != null)
        {
            CardKeepDb.BorderBrush = new SolidColorBrush(deleteDb
                ? Color.FromRgb(0x33, 0x41, 0x55)
                : Color.FromRgb(0x10, 0xB9, 0x81));
            CardKeepDb.Background = new SolidColorBrush(deleteDb
                ? Color.FromRgb(0x11, 0x18, 0x27)
                : Color.FromRgb(0x11, 0x22, 0x1B));
        }
        if (CardDeleteDb != null)
        {
            CardDeleteDb.BorderBrush = new SolidColorBrush(deleteDb
                ? Color.FromRgb(0xEF, 0x44, 0x44)
                : Color.FromRgb(0x33, 0x41, 0x55));
            CardDeleteDb.Background = new SolidColorBrush(deleteDb
                ? Color.FromRgb(0x2A, 0x12, 0x15)
                : Color.FromRgb(0x18, 0x15, 0x1E));
        }
        if (TxtChoiceNotice != null && BannerKeepWarning != null)
        {
            if (deleteDb)
            {
                BannerKeepWarning.Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x13, 0x16));
                BannerKeepWarning.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                TxtChoiceNotice.Foreground = new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA));
                TxtChoiceNotice.Text = "⚠ Atención: Se borrará TODO por completo (lexpos.db, ventas, productos, fiados, logos y caché). Al reinstalar empezarás desde cero.";
            }
            else
            {
                BannerKeepWarning.Background = new SolidColorBrush(Color.FromRgb(0x13, 0x20, 0x35));
                BannerKeepWarning.BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
                TxtChoiceNotice.Foreground = new SolidColorBrush(Color.FromRgb(0xBA, 0xE6, 0xFD));
                TxtChoiceNotice.Text = "ℹ Aviso: El programa se desinstalará, pero tu base de datos NO se borrará. Si vuelves a instalar Lex Junior POS más adelante, continuarás con todo lo que hiciste.";
            }
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isWorking) return;
        Application.Current.Shutdown(0);
    }

    private async void BtnPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_isWorking) return;

        if (_isUninstallMode)
        {
            bool deleteDb = OptDeleteDb.IsChecked == true;
            if (deleteDb)
            {
                MessageBoxResult confirm = MessageBox.Show(
                    "¿Estás 100% seguro de que quieres ELIMINAR la base de datos de Lex Junior POS?\n\n" +
                    $"Se borrarán permanentemente tus productos, ventas, fiados, comprobantes y logos en:\n{_paths.DataDirectory}\n\n" +
                    "Esta acción NO se puede deshacer.\n\n" +
                    "• Pulsa SÍ para eliminar todo y dejar el equipo 100% limpio.\n" +
                    "• Pulsa NO para cancelar.",
                    "Confirmar eliminación de base de datos",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);

                if (confirm != MessageBoxResult.Yes)
                    return;
            }

            _isWorking = true;
            BtnPrimary.IsEnabled = false;
            BtnCancel.IsEnabled = false;

            var progress = new Progress<(int Percent, string Status)>(p =>
            {
                ProgressBarMain.Value = p.Percent;
                TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD));
                TxtStatus.Text = p.Status;
            });

            try
            {
                PosUninstallResult result = await PosInstallerService.UninstallAsync(
                    deleteDatabaseAndBusinessData: deleteDb,
                    progress: progress,
                    pathsOverride: _paths,
                    scheduleSelfDeleteFolder: true);

                if (result.DatabaseDeleted)
                {
                    MessageBox.Show(
                        "Lex Junior POS, sus accesos directos, cachés de WebView2 y toda tu base de datos local fueron eliminados por completo.\n\nTu equipo quedó 100% limpio.",
                        "Desinstalación completa",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    string extra = result.DatabasePreserved
                        ? $"\n\n📁 Tu base de datos se conservó intacta en:\n{result.DataDirectory}\n\nSi vuelves a instalar Lex Junior POS, recuperarás todo lo que hiciste.\n\n¿Deseas abrir la carpeta donde quedaron tus datos?"
                        : "\n\nTu equipo quedó limpio sin residuos de programa.";

                    MessageBoxResult openFolder = MessageBox.Show(
                        "Lex Junior POS se desinstaló correctamente (se eliminaron programa, accesos directos, caché WebView2 y registro de Windows)." + extra,
                        "Desinstalación completada (Datos conservados)",
                        result.DatabasePreserved ? MessageBoxButton.YesNo : MessageBoxButton.OK,
                        MessageBoxImage.Information,
                        MessageBoxResult.No);

                    if (openFolder == MessageBoxResult.Yes && Directory.Exists(result.DataDirectory))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo("explorer.exe", result.DataDirectory) { UseShellExecute = true });
                        }
                        catch { }
                    }
                }

                Application.Current.Shutdown(0);
            }
            catch (Exception ex)
            {
                _isWorking = false;
                BtnPrimary.IsEnabled = true;
                BtnCancel.IsEnabled = true;
                TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                TxtStatus.Text = "Error al desinstalar: " + ex.Message;
            }
            return;
        }

        // Modo Instalación / Actualización
        _isWorking = true;
        BtnPrimary.IsEnabled = false;
        BtnCancel.IsEnabled = false;
        bool desktop = ChkDesktopShortcut.IsChecked == true;
        bool startMenu = ChkStartMenuShortcut.IsChecked == true;
        bool launch = ChkLaunchAfter.IsChecked == true;

        var installProgress = new Progress<(int Percent, string Status)>(p =>
        {
            ProgressBarMain.Value = p.Percent;
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            TxtStatus.Text = p.Status;
        });

        try
        {
            await PosInstallerService.InstallAsync(
                createDesktopShortcut: desktop,
                createStartMenuShortcut: startMenu,
                progress: installProgress,
                pathsOverride: _paths,
                extractIconAction: App.ExtractEmbeddedIconToDisk,
                webView2VersionOverride: TryDetectWebView2Version());

            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            TxtStatus.Text = "¡Instalación completada! Registrado en Aplicaciones de Windows.";

            if (launch)
            {
                App.LaunchInstalledPos();
            }
            await Task.Delay(350);
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            _isWorking = false;
            BtnPrimary.IsEnabled = true;
            BtnCancel.IsEnabled = true;
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            TxtStatus.Text = "Error durante la instalación: " + ex.Message;
        }
    }
}
