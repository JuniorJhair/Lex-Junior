using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using LexJuniorPlayer.Models;
using LexJuniorPlayer.Services;
using Microsoft.Win32;

namespace LexJuniorPlayer;

public sealed class PrereqRowViewModel
{
    public PrerequisiteCheckItem Model { get; }
    public string Name => Model.Name;
    public string Summary => Model.Summary;
    public string SizeHint => Model.SizeHint;
    public string VersionLine => $"Actual: {Model.InstalledVersion} · Mínimo: {Model.RequiredVersion}";

    public string BadgeText { get; }
    public Brush BadgeBg { get; }
    public Brush BadgeBorder { get; }
    public Brush BadgeFg { get; }

    public PrereqRowViewModel(PrerequisiteCheckItem item)
    {
        Model = item;
        (BadgeText, BadgeBg, BadgeBorder, BadgeFg) = item.Status switch
        {
            PrereqStatus.Ready => (
                "✓ AL DÍA",
                CreateBrush(16, 42, 32),
                CreateBrush(16, 185, 129),
                CreateBrush(110, 231, 183)),
            PrereqStatus.Outdated => (
                "↻ ACTUALIZAR",
                CreateBrush(48, 28, 12),
                CreateBrush(245, 158, 11),
                CreateBrush(253, 211, 77)),
            PrereqStatus.Missing => (
                "⬇ FALTA",
                CreateBrush(15, 32, 56),
                CreateBrush(56, 189, 248),
                CreateBrush(125, 211, 252)),
            _ => (
                "⚠ REVISAR",
                CreateBrush(45, 30, 12),
                CreateBrush(245, 158, 11),
                CreateBrush(252, 211, 77))
        };
    }

    private static SolidColorBrush CreateBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}

public partial class SetupWizardWindow : Window
{
    private readonly bool _isInstallerMode;
    private readonly bool _isUninstallMode;
    private readonly bool _shutdownOnFinish;
    private readonly AppLibraryStore _store = new();
    private EngineSettings _settings;
    private PrerequisiteReport? _report;
    private CancellationTokenSource? _cts;
    private bool _isWorking;

    public bool ChangesApplied { get; private set; }

    public SetupWizardWindow(
        bool isInstallerMode = true,
        bool isUninstallMode = false,
        bool shutdownOnFinish = true)
    {
        InitializeComponent();
        _isInstallerMode = isInstallerMode;
        _isUninstallMode = isUninstallMode;
        _shutdownOnFinish = shutdownOnFinish;
        _settings = _store.LoadSettings();

        if (_isUninstallMode)
        {
            Title = "Desinstalar Lex Junior Player";
            HeaderTitleText.Text = "Desinstalar Lex Junior Player";
            InstallOptionsPanel.Visibility = Visibility.Collapsed;
            UninstallOptionsPanel.Visibility = Visibility.Visible;
            BrowseSdkBtn.IsEnabled = false;
            RescanBtn.IsEnabled = false;
            PrimaryActionBtn.Content = "Desinstalar ahora";
            PrimaryActionBtn.Style = (Style)FindResource("DangerBtn");
            StatusText.Text = "Confirma si deseas desinstalar el lanzador.";
            PrereqItemsControl.Visibility = Visibility.Collapsed;
        }
        else if (!_isInstallerMode)
        {
            Title = "Verificador de Requisitos · Lex Junior Player";
            HeaderTitleText.Text = "Requisitos del Motor Android Limpio";
            LaunchAfterCheck.Visibility = Visibility.Collapsed;
            CloseBtn.Content = "Cerrar";
        }

        Loaded += async (_, _) =>
        {
            if (!_isUninstallMode)
            {
                await RefreshReportAsync();
            }
        };
        Closing += (_, _) => _cts?.Cancel();
    }

    private async Task RefreshReportAsync()
    {
        if (_isWorking) return;
        PrimaryActionBtn.IsEnabled = false;
        StatusText.Text = "Detectando componentes ya instalados en tu equipo...";
        InstallProgress.IsIndeterminate = true;

        try
        {
            _report = await PrerequisiteService.CheckAllAsync(
                _settings.CustomSdkPath,
                _settings.SelectedSystemImageRelPath,
                includeAppBinaryCheck: _isInstallerMode);

            SdkPathText.Text = _report.DetectedSdkRoot;
            PrereqItemsControl.ItemsSource = _report.Items.Select(i => new PrereqRowViewModel(i)).ToList();

            int missingCount = _report.Items.Count(i => i.CanAutoInstall && i.Status == PrereqStatus.Missing);
            int outdatedCount = _report.Items.Count(i => i.CanAutoInstall && i.Status == PrereqStatus.Outdated);
            int readyCount = _report.Items.Count(i => i.Status == PrereqStatus.Ready);

            if (missingCount > 0 && outdatedCount > 0)
            {
                StatusText.Text = $"Faltan {missingCount} componente(s) y {outdatedCount} está(n) desactualizado(s). Los {readyCount} al día NO se reinstalarán.";
                PrimaryActionBtn.Content = "⬇ Instalar faltantes y actualizar";
            }
            else if (missingCount > 0)
            {
                StatusText.Text = $"Faltan {missingCount} componente(s). Todo lo que ya tienes al día ({readyCount}) se conserva sin reinstalar.";
                PrimaryActionBtn.Content = "⬇ Descargar e instalar faltantes";
            }
            else if (outdatedCount > 0)
            {
                StatusText.Text = $"Se detectaron {outdatedCount} componente(s) desactualizado(s) necesarios para un buen funcionamiento.";
                PrimaryActionBtn.Content = "↻ Actualizar desactualizados";
            }
            else
            {
                StatusText.Text = _report.HasAccelerationWarning
                    ? "SDK listo. Revisa el aviso de aceleración por hardware (WHPX/AEHD)."
                    : "✅ Todos los requisitos están instalados y actualizados. No hace falta reinstalar nada.";
                PrimaryActionBtn.Content = _isInstallerMode ? "✓ Aplicar accesos y continuar" : "✓ Todo listo";
            }

            if (SdkLicensePanel != null)
            {
                SdkLicensePanel.Visibility = RequiresSdkLicenseConsent ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"No se pudieron verificar todos los requisitos: {ex.Message}";
        }
        finally
        {
            InstallProgress.IsIndeterminate = false;
            InstallProgress.Value = 0;
            UpdatePrimaryActionConsentState();
        }
    }

    private bool RequiresSdkLicenseConsent =>
        !_isUninstallMode && _report?.HasMissingOrOutdatedAutoInstallable == true;

    private void UpdatePrimaryActionConsentState()
    {
        if (_isWorking) return;
        bool allowed = !RequiresSdkLicenseConsent || AcceptSdkLicenseCheck?.IsChecked == true;
        PrimaryActionBtn.IsEnabled = allowed;
        PrimaryActionBtn.ToolTip = allowed
            ? null
            : "Marca la casilla de aceptación de la licencia del Android SDK para iniciar la descarga.";
    }

    private void AcceptSdkLicenseCheck_Changed(object sender, RoutedEventArgs e) =>
        UpdatePrimaryActionConsentState();

    private async void ViewSdkLicenseBtn_Click(object sender, RoutedEventArgs e)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("ANDROID SOFTWARE DEVELOPMENT KIT (SDK) — AVISOS Y LICENCIA OFICIAL");
        sb.AppendLine("Origen oficial de descarga: https://dl.google.com/android/repository/");
        sb.AppendLine("Términos oficiales de Google: https://developer.android.com/studio/terms");
        sb.AppendLine(new string('=', 72));
        sb.AppendLine();

        try
        {
            var pkgPaths = _report?.Items
                .Where(i => i.CanAutoInstall && !string.IsNullOrWhiteSpace(i.SdkPackagePath))
                .Select(i => i.SdkPackagePath!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray() ?? Array.Empty<string>();

            if (pkgPaths.Length > 0)
            {
                var archives = await PrerequisiteService.FetchRemoteArchivesAsync(pkgPaths);
                var seenLicenses = new HashSet<string>(StringComparer.Ordinal);
                foreach (var arc in archives.Values)
                {
                    if (string.IsNullOrWhiteSpace(arc.LicenseText)) continue;
                    if (!seenLicenses.Add(arc.LicenseText.Trim())) continue;
                    sb.AppendLine($"[Paquete: {arc.DisplayName} ({arc.PackagePath})]");
                    sb.AppendLine(arc.LicenseText.Trim());
                    sb.AppendLine();
                    sb.AppendLine(new string('-', 72));
                    sb.AppendLine();
                }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"No se pudo descargar el texto en vivo desde Google Repository ({ex.Message}).");
            sb.AppendLine("Consulta https://developer.android.com/studio/terms antes de continuar.");
            sb.AppendLine();
        }

        try
        {
            using var stream = typeof(SetupWizardWindow).Assembly.GetManifestResourceStream("THIRD_PARTY_NOTICES.txt");
            if (stream != null)
            {
                using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8);
                sb.AppendLine(reader.ReadToEnd());
            }
        }
        catch { }

        var viewer = new Window
        {
            Title = "Licencia del Android SDK y Avisos de Terceros",
            Owner = this,
            Width = 660,
            Height = 520,
            MinWidth = 520,
            MinHeight = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#0B1120")),
            Foreground = System.Windows.Media.Brushes.White
        };

        var rootGrid = new System.Windows.Controls.Grid { Margin = new Thickness(16) };
        rootGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });

        var box = new System.Windows.Controls.TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 11.5,
            Padding = new Thickness(10),
            Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#0F172A")),
            Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#E2E8F0")),
            BorderBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1E293B")),
            Text = sb.ToString()
        };
        System.Windows.Controls.Grid.SetRow(box, 0);
        rootGrid.Children.Add(box);

        var actions = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var closeBtn = new System.Windows.Controls.Button { Content = "Cerrar", Style = (Style)FindResource("SecondaryBtn"), Margin = new Thickness(0, 0, 10, 0) };
        closeBtn.Click += (_, _) => viewer.Close();
        var acceptBtn = new System.Windows.Controls.Button { Content = "✓ Aceptar licencia", Style = (Style)FindResource("PrimaryBtn") };
        acceptBtn.Click += (_, _) =>
        {
            if (AcceptSdkLicenseCheck != null) AcceptSdkLicenseCheck.IsChecked = true;
            viewer.Close();
        };
        actions.Children.Add(closeBtn);
        actions.Children.Add(acceptBtn);
        System.Windows.Controls.Grid.SetRow(actions, 1);
        rootGrid.Children.Add(actions);

        viewer.Content = rootGrid;
        viewer.ShowDialog();
    }

    private async void BrowseSdkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isWorking) return;
        var dlg = new OpenFolderDialog
        {
            Title = "Seleccionar carpeta de Android SDK",
            InitialDirectory = Directory.Exists(_settings.CustomSdkPath)
                ? _settings.CustomSdkPath
                : SdkLocator.GetRecommendedInstallSdkRoot(_settings.CustomSdkPath)
        };
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _settings.CustomSdkPath = dlg.FolderName;
            _store.SaveSettings(_settings);
            await RefreshReportAsync();
        }
    }

    private async void RescanBtn_Click(object sender, RoutedEventArgs e)
    {
        await RefreshReportAsync();
    }

    private async void PrimaryActionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isWorking) return;

        if (_isUninstallMode)
        {
            _isWorking = true;
            PrimaryActionBtn.IsEnabled = false;
            CloseBtn.IsEnabled = false;
            StatusText.Text = "Desinstalando Lex Junior Player...";
            InstallProgress.IsIndeterminate = true;
            try
            {
                await PlayerInstallerService.UninstallAsync(DeleteDataCheck.IsChecked == true);
                MessageBox.Show(
                    "Lex Junior Player fue desinstalado correctamente. Tu Android SDK compartido no fue borrado.",
                    "Desinstalación completada",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                if (_shutdownOnFinish) Application.Current.Shutdown();
                else Close();
            }
            catch (Exception ex)
            {
                _isWorking = false;
                PrimaryActionBtn.IsEnabled = true;
                CloseBtn.IsEnabled = true;
                InstallProgress.IsIndeterminate = false;
                MessageBox.Show(ex.Message, "Error al desinstalar", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return;
        }

        if (_report == null)
        {
            await RefreshReportAsync();
            if (_report == null) return;
        }

        // If user is only running the prereq checker (not installer) and nothing is missing/outdated, just finish cleanly
        if (!_isInstallerMode && !_report.HasMissingOrOutdatedAutoInstallable)
        {
            if (DesktopShortcutCheck.IsChecked == true)
            {
                ShortcutHelper.TryCreateDesktopShortcut(PlayerInstallerService.EnsureIconOnDisk(), out _);
            }
            DialogResult = true;
            Close();
            return;
        }

        if (RequiresSdkLicenseConsent && AcceptSdkLicenseCheck?.IsChecked != true)
        {
            MessageBox.Show(
                "Debes leer y aceptar los términos de la licencia del Android SDK de Google LLC antes de descargar los componentes.",
                "Licencia del Android SDK requerida",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _isWorking = true;
        _cts = new CancellationTokenSource();
        PrimaryActionBtn.IsEnabled = false;
        BrowseSdkBtn.IsEnabled = false;
        RescanBtn.IsEnabled = false;
        CloseBtn.Content = "Cancelar";
        InstallProgress.IsIndeterminate = false;
        InstallProgress.Value = 2;

        try
        {
            await PlayerInstallerService.InstallMissingOrOutdatedAsync(
                _report,
                createDesktopShortcut: DesktopShortcutCheck.IsChecked == true,
                createStartMenuShortcut: StartMenuShortcutCheck.IsChecked == true,
                includeAppBinary: _isInstallerMode,
                forceReinstallBinary: false,
                reportProgress: (pct, msg) => Dispatcher.Invoke(() =>
                {
                    InstallProgress.Value = pct;
                    StatusText.Text = msg;
                }),
                ct: _cts.Token);

            ChangesApplied = true;
            _isWorking = false;
            CloseBtn.Content = "Cerrar";
            BrowseSdkBtn.IsEnabled = true;
            RescanBtn.IsEnabled = true;

            await RefreshReportAsync();

            if (_isInstallerMode && LaunchAfterCheck.IsChecked == true &&
                File.Exists(PrerequisiteService.DefaultInstalledExePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = PrerequisiteService.DefaultInstalledExePath,
                        WorkingDirectory = PrerequisiteService.DefaultAppInstallDir,
                        UseShellExecute = true
                    });
                }
                catch { }
            }

            if (_shutdownOnFinish)
            {
                Application.Current.Shutdown();
            }
            else if (!_report.HasMissingOrOutdatedAutoInstallable)
            {
                DialogResult = true;
                Close();
            }
        }
        catch (OperationCanceledException)
        {
            _isWorking = false;
            CloseBtn.Content = "Cerrar";
            BrowseSdkBtn.IsEnabled = true;
            RescanBtn.IsEnabled = true;
            PrimaryActionBtn.IsEnabled = true;
            StatusText.Text = "Operación cancelada por el usuario.";
            InstallProgress.Value = 0;
        }
        catch (Exception ex)
        {
            _isWorking = false;
            CloseBtn.Content = "Cerrar";
            BrowseSdkBtn.IsEnabled = true;
            RescanBtn.IsEnabled = true;
            PrimaryActionBtn.IsEnabled = true;
            StatusText.Text = $"Error: {ex.Message}";
            InstallProgress.Value = 0;
            MessageBox.Show(
                $"No se pudieron instalar todos los requisitos:\n{ex.Message}",
                "Error en requisitos",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isWorking)
        {
            _cts?.Cancel();
            return;
        }
        Close();
    }
}
