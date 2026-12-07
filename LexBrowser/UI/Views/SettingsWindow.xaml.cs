using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using LexBrowser.Core;
using LexBrowser.Core.AdBlock;
using LexBrowser.Core.Engine;
using LexBrowser.Core.Notifications;

namespace LexBrowser.UI.Views;

public partial class SettingsWindow : Window
{
    private static readonly SolidColorBrush BrushEmeraldFg = BrowserThemeManager.CreateFrozenBrush(0x34, 0xD3, 0x99);
    private static readonly SolidColorBrush BrushEmeraldBg = BrowserThemeManager.CreateFrozenBrush(0x06, 0x5F, 0x46);
    private static readonly SolidColorBrush BrushSecondaryFg = BrowserThemeManager.CreateFrozenBrush(0xA1, 0xA1, 0xAA);
    private static readonly SolidColorBrush BrushPrimaryIndigo = BrowserThemeManager.CreateFrozenBrush(0x4F, 0x46, 0xE5);
    private static readonly SolidColorBrush BrushSiteCardBg = BrowserThemeManager.CreateFrozenBrush(0x18, 0x18, 0x24);
    private static readonly SolidColorBrush BrushSiteCardBorder = BrowserThemeManager.CreateFrozenBrush(0x29, 0x29, 0x3C);
    private static readonly SolidColorBrush BrushSiteIconBg = BrowserThemeManager.CreateFrozenBrush(0x23, 0x23, 0x34);
    private static readonly SolidColorBrush BrushBadgeBlockBg = BrowserThemeManager.CreateFrozenBrush(0x3B, 0x16, 0x1B);
    private static readonly SolidColorBrush BrushBadgeBlockFg = BrowserThemeManager.CreateFrozenBrush(0xF8, 0x71, 0x71);
    private static readonly SolidColorBrush BrushBadgeAllowBg = BrowserThemeManager.CreateFrozenBrush(0x0E, 0x33, 0x21);
    private static readonly SolidColorBrush BrushBadgeSilentBg = BrowserThemeManager.CreateFrozenBrush(0x28, 0x20, 0x48);
    private static readonly SolidColorBrush BrushBadgeSilentFg = BrowserThemeManager.CreateFrozenBrush(0xA7, 0x8B, 0xFA);
    private static readonly SolidColorBrush BrushBadgeAskBg = BrowserThemeManager.CreateFrozenBrush(0x25, 0x25, 0x33);
    private static readonly SolidColorBrush BrushBadgeAskFg = BrowserThemeManager.CreateFrozenBrush(0xD4, 0xD4, 0xD8);
    private static readonly SolidColorBrush BrushDrawerBg = BrowserThemeManager.CreateFrozenBrush(0x14, 0x14, 0x1F);
    private static readonly SolidColorBrush BrushDrawerBorder = BrowserThemeManager.CreateFrozenBrush(0x31, 0x2E, 0x81);

    private Brush GetThemeBrush(string key, Brush fallback) =>
        BrowserThemeManager.GetThemeBrush(this, key, fallback);

    public event Action<string>? UrlSelected;
    public event Action<string>? ClipboardShieldActivated;

    private readonly CoreWebView2? _core;
    private bool _isInitializing = true;

    public SettingsWindow(CoreWebView2? core = null)
    {
        _core = core;
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !GlobalScrollBehavior.HasAnyOpenComboBox())
            {
                e.Handled = true;
                Close();
            }
        };
        PrivacySettingsOptionsPanel.ShowEngineRestartTags = true;
        PrivacySettingsOptionsPanel.ShowManualUpdateCheckButton = true;
        PrivacySettingsOptionsPanel.ValuesChanged += PrivacySettingsOptionsPanel_ValuesChanged;
        UpdateThemeStyles(SettingsManager.Current?.Theme);

        Loaded += (_, _) =>
        {
            if (CardBrowserImport != null && Owner is MainWindow mw && mw.IsPrivateImportRestricted)
            {
                CardBrowserImport.Visibility = Visibility.Collapsed;
            }
        };

        var ver = typeof(SettingsWindow).Assembly.GetName().Version;
        if (TxtSettingsVersionBadge != null && ver != null)
        {
            TxtSettingsVersionBadge.Text = $"⚡ Lex Junior v{ver.Major}.{ver.Minor}.{ver.Build}";
        }
        if (TxtAboutProductTitle != null && ver != null)
        {
            TxtAboutProductTitle.Text = $"Lex Junior Browser v{ver.Major}.{ver.Minor}.{ver.Build} · Junior Pacherrez · LexShield Core";
        }

        LoadCurrentSettings();
        _isInitializing = false;
        Activated += (s, e) => UpdateDefaultBrowserUI();
        Closed += (_, _) => SettingsManager.FlushDeferredSave();
    }

    private void LoadCurrentSettings()
    {
        var s = SettingsManager.Current;
        if (CmbBrowserTheme != null) SetComboByTag(CmbBrowserTheme, BrowserThemeManager.NormalizeTheme(s.Theme));
        ChkFloatingPage.IsChecked = s.ShowFloatingPageButton;
        ChkAutoVideoPip.IsChecked = s.EnableAutoVideoPip;
        ChkBookmarksBar.IsChecked = s.ShowBookmarksBar;
        ChkAdBlocker.IsChecked = s.EnableAdBlocker;
        ChkVideoPlayerDefuser.IsChecked = s.EnableVideoPlayerDefuser;
        ChkImaSdkStub.IsChecked = s.EnableImaSdkStub;
        ChkCosmeticShield.IsChecked = s.EnableCosmeticShield;
        if (ChkYouTubeAdBlock != null) ChkYouTubeAdBlock.IsChecked = s.EnableYouTubeAdBlock;
        ChkSubframeWebShield.IsChecked = s.EnableWebShieldInSubframes;
        if (ChkDiagnosticMode != null) ChkDiagnosticMode.IsChecked = ShieldLogger.DiagnosticMode;
        UpdateAdBlockerSubTogglesEnabledState();
        ChkRestoreSession.IsChecked = s.RestorePreviousSession;
        ChkEnableHistory.IsChecked = s.EnableHistory;
        if (ChkAskWhereToSaveDownloads != null) ChkAskWhereToSaveDownloads.IsChecked = s.AskWhereToSaveDownloads;
        if (ChkPreventSleepDuringDownloads != null) ChkPreventSleepDuringDownloads.IsChecked = s.PreventSleepDuringDownloads;
        if (ChkEnableResumableDownloads != null) ChkEnableResumableDownloads.IsChecked = s.EnableResumableDownloads;
        UpdateDownloadDirectoryLabel();
        if (ChkEnableSearchSuggestions != null) ChkEnableSearchSuggestions.IsChecked = s.EnableSearchSuggestions;
        UpdateRecoverySaveWarningBanner();
        UpdatePrivacyProfileUI();
        if (CmbTabSuspensionMinutes != null) SetComboByTag(CmbTabSuspensionMinutes, s.TabSuspensionMinutes.ToString());
        if (ChkSuspendPinnedTabs != null) ChkSuspendPinnedTabs.IsChecked = s.SuspendPinnedTabs;
        if (ChkCookieBannerHiding != null) ChkCookieBannerHiding.IsChecked = s.EnableCookieBannerHiding;
        if (ChkEnableReadAloud != null) ChkEnableReadAloud.IsChecked = s.EnableReadAloud;
        if (CmbReadAloudRate != null) SetComboByTag(CmbReadAloudRate, Math.Clamp(s.ReadAloudRate, -5, 5).ToString());
        if (CmbReadAloudVoice != null)
        {
            while (CmbReadAloudVoice.Items.Count > 1)
                CmbReadAloudVoice.Items.RemoveAt(CmbReadAloudVoice.Items.Count - 1);

            foreach (var (voiceName, displayLabel) in ReadAloudService.GetAvailableVoices())
            {
                CmbReadAloudVoice.Items.Add(new ComboBoxItem
                {
                    Content = displayLabel,
                    Tag = voiceName
                });
            }

            SetComboByTag(CmbReadAloudVoice, s.ReadAloudVoiceName ?? string.Empty);
            if (CmbReadAloudVoice.SelectedIndex < 0 && CmbReadAloudVoice.Items.Count > 0)
            {
                CmbReadAloudVoice.SelectedIndex = 0;
            }
        }

        TxtSettingsHistoryStorage.Text = $"Espacio ocupado: {HistoryManager.GetHistoryFileSizeFormatted()}";
        UpdateVaultSummaryLabel();

        TxtCustomSearchUrl.Text = s.CustomSearchUrl;

        switch (s.DefaultSearchEngine)
        {
            case "DuckDuckGo": RbDuckDuckGo.IsChecked = true; break;
            case "Bing": RbBing.IsChecked = true; break;
            case "Brave": RbBrave.IsChecked = true; break;
            case "Custom": RbCustom.IsChecked = true; break;
            default: RbGoogle.IsChecked = true; break;
        }

        switch (s.NotificationGlobalPolicy)
        {
            case "BlockAll": RbPolicyBlockAll.IsChecked = true; break;
            case "SilentAll": RbPolicySilentAll.IsChecked = true; break;
            default: RbPolicyAsk.IsChecked = true; break;
        }

        ChkDiscardOlder24h.IsChecked = s.NotificationDiscardOlderThan24Hours;
        ChkDndFullscreen.IsChecked = s.NotificationDndOnFullscreen;

        SetComboByTag(CmbGlobalDailyLimit, s.NotificationGlobalDailyLimit.ToString());
        SetComboByTag(CmbDefaultSiteLimit, s.NotificationDefaultSiteDailyLimit.ToString());

        UpdateDefaultBrowserUI();
        RefreshNotificationSitesList();
        if (TxtThirdPartyNotices != null && string.IsNullOrEmpty(TxtThirdPartyNotices.Text))
        {
            TxtThirdPartyNotices.Text = LoadThirdPartyNoticesText();
        }
    }

    public void OpenToSection(string section)
    {
        if (section.Equals("Telemetry", StringComparison.OrdinalIgnoreCase) ||
            section.Equals("Privacy", StringComparison.OrdinalIgnoreCase) ||
            section.Equals("PrivacySecurity", StringComparison.OrdinalIgnoreCase))
        {
            TabTelemetry.IsChecked = true;
        }
        else if (section.Equals("Licenses", StringComparison.OrdinalIgnoreCase) ||
                 section.Equals("About", StringComparison.OrdinalIgnoreCase))
        {
            if (TabAboutLicenses != null) TabAboutLicenses.IsChecked = true;
        }
        else if (section.Equals("Bookmarks", StringComparison.OrdinalIgnoreCase))
        {
            TabBookmarks.IsChecked = true;
        }
        else if (section.Equals("Notifications", StringComparison.OrdinalIgnoreCase))
        {
            TabNotifications.IsChecked = true;
        }
        else if (section.Equals("Search", StringComparison.OrdinalIgnoreCase))
        {
            TabSearch.IsChecked = true;
        }
        else
        {
            TabGeneral.IsChecked = true;
        }
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelGeneral == null || PanelSearch == null || PanelBookmarks == null || PanelTelemetry == null || PanelNotifications == null) return;

        PanelGeneral.Visibility = (TabGeneral.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        PanelSearch.Visibility = (TabSearch.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        PanelBookmarks.Visibility = (TabBookmarks.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        PanelNotifications.Visibility = (TabNotifications.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        PanelTelemetry.Visibility = (TabTelemetry.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        if (PanelAboutLicenses != null)
        {
            PanelAboutLicenses.Visibility = (TabAboutLicenses?.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        }

        if (TabNotifications.IsChecked == true)
        {
            RefreshNotificationSitesList();
        }
        else if (TabAboutLicenses?.IsChecked == true && TxtThirdPartyNotices != null && string.IsNullOrEmpty(TxtThirdPartyNotices.Text))
        {
            TxtThirdPartyNotices.Text = LoadThirdPartyNoticesText();
        }
    }

    internal static string? ResolveThirdPartyNoticesPath()
    {
        var roots = new System.Collections.Generic.List<string>();
        string? processDir = System.IO.Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(processDir))
            roots.Add(processDir);
        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
            roots.Add(AppContext.BaseDirectory);

        foreach (string root in roots)
        {
            string direct = System.IO.Path.Combine(root, "THIRD_PARTY_NOTICES.txt");
            if (System.IO.File.Exists(direct))
                return direct;

            var dir = new System.IO.DirectoryInfo(root);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            {
                string candidate = System.IO.Path.Combine(dir.FullName, "THIRD_PARTY_NOTICES.txt");
                if (System.IO.File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    internal static string LoadThirdPartyNoticesText()
    {
        try
        {
            string? path = ResolveThirdPartyNoticesPath();
            if (!string.IsNullOrEmpty(path))
                return System.IO.File.ReadAllText(path, System.Text.Encoding.UTF8);
        }
        catch { }

        try
        {
            using System.IO.Stream? stream = typeof(SettingsWindow).Assembly.GetManifestResourceStream("THIRD_PARTY_NOTICES.txt");
            if (stream != null)
            {
                using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8);
                return reader.ReadToEnd();
            }
        }
        catch { }

        return "Lex Junior Browser · Junior Pacherrez\r\nArchivo THIRD_PARTY_NOTICES.txt no disponible.";
    }

    internal static string? EnsurePhysicalNoticesFilePath(string? preferredDir = null)
    {
        string? existing = ResolveThirdPartyNoticesPath();
        if (!string.IsNullOrEmpty(existing))
            return existing;

        string text = LoadThirdPartyNoticesText();
        string[] candidateDirs = preferredDir != null
            ? new[] { preferredDir }
            : new[]
            {
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LexBrowser"),
                System.IO.Path.GetTempPath()
            };

        foreach (string dir in candidateDirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                System.IO.Directory.CreateDirectory(dir);
                string outPath = System.IO.Path.Combine(dir, "THIRD_PARTY_NOTICES.txt");
                System.IO.File.WriteAllText(outPath, text, new System.Text.UTF8Encoding(false));
                return outPath;
            }
            catch { }
        }
        return null;
    }

    private void BtnOpenNoticesFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = EnsurePhysicalNoticesFilePath();
            if (!string.IsNullOrEmpty(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            else
            {
                MessageBox.Show("No se pudo abrir THIRD_PARTY_NOTICES.txt.",
                    "Licencias y créditos", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo abrir el archivo de licencias: {ex.Message}",
                "Licencias y créditos", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal static string? EnsurePhysicalLicenseFilePath(string? preferredDir = null)
    {
        foreach (string dirCandidate in new[]
        {
            AppContext.BaseDirectory,
            InstallerService.InstallDir,
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LexBrowser")
        })
        {
            if (string.IsNullOrWhiteSpace(dirCandidate)) continue;
            string existing = System.IO.Path.Combine(dirCandidate, "LICENSE");
            if (System.IO.File.Exists(existing)) return existing;
        }

        string content = string.Empty;
        try
        {
            using System.IO.Stream? stream = typeof(SettingsWindow).Assembly.GetManifestResourceStream("LICENSE");
            if (stream != null)
            {
                using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8);
                content = reader.ReadToEnd();
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(content)) return null;

        string targetDir = preferredDir ?? InstallerService.InstallDir;
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            targetDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LexBrowser");
        }
        try
        {
            System.IO.Directory.CreateDirectory(targetDir);
            string outPath = System.IO.Path.Combine(targetDir, "LICENSE");
            System.IO.File.WriteAllText(outPath, content, new System.Text.UTF8Encoding(false));
            return outPath;
        }
        catch
        {
            return null;
        }
    }

    private void BtnOpenLicenseFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = EnsurePhysicalLicenseFilePath();
            if (!string.IsNullOrEmpty(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            else
            {
                MessageBox.Show("No se pudo localizar el archivo LICENSE (GNU GPL v3.0).",
                    "Licencia GPL-3.0", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo abrir el archivo LICENSE: {ex.Message}",
                "Licencia GPL-3.0", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UpdateAdBlockerSubTogglesEnabledState()
    {
        bool masterEnabled = ChkAdBlocker.IsChecked == true;
        if (PanelAdBlockSubModules != null)
        {
            // Atenuar visualmente cuando el maestro está desactivado, sin deshabilitar los controles hijos
            PanelAdBlockSubModules.IsEnabled = true;
            PanelAdBlockSubModules.Opacity = masterEnabled ? 1.0 : 0.55;
        }
        if (ChkVideoPlayerDefuser != null)
        {
            ChkVideoPlayerDefuser.IsEnabled = true;
            ChkVideoPlayerDefuser.Opacity = masterEnabled ? 1.0 : 0.55;
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        // Si el usuario activa un submódulo individual cuando el Escudo Maestro estaba apagado, reactivamos el maestro
        if (!ReferenceEquals(sender, ChkAdBlocker) &&
            sender is System.Windows.Controls.CheckBox toggled &&
            toggled.IsChecked == true &&
            ChkAdBlocker != null &&
            ChkAdBlocker.IsChecked != true &&
            PanelAdBlockSubModules != null &&
            PanelAdBlockSubModules.IsAncestorOf(toggled))
        {
            ChkAdBlocker.IsChecked = true;
        }

        var s = SettingsManager.Current;
        s.Shield ??= new LexBrowser.Core.AdBlock.ShieldSettings();
        s.Shield.Modules ??= new LexBrowser.Core.AdBlock.ShieldModulesConfig();
        s.Shield.Adapters ??= new LexBrowser.Core.AdBlock.ShieldAdaptersConfig();
        s.ShowFloatingPageButton = ChkFloatingPage.IsChecked == true;
        s.EnableAutoVideoPip = ChkAutoVideoPip.IsChecked == true;
        s.ShowBookmarksBar = ChkBookmarksBar.IsChecked == true;
        s.EnableAdBlocker = ChkAdBlocker?.IsChecked == true;
        s.EnableVideoPlayerDefuser = ChkVideoPlayerDefuser.IsChecked == true;
        s.EnableImaSdkStub = ChkImaSdkStub.IsChecked == true;
        s.EnableCosmeticShield = ChkCosmeticShield.IsChecked == true;
        if (ChkYouTubeAdBlock != null)
        {
            s.EnableYouTubeAdBlock = ChkYouTubeAdBlock.IsChecked == true;
            s.Shield.Adapters.YouTube = s.EnableYouTubeAdBlock;
        }
        s.EnableWebShieldInSubframes = ChkSubframeWebShield.IsChecked == true;
        if (ChkDiagnosticMode != null)
        {
            bool diag = ChkDiagnosticMode.IsChecked == true;
            ShieldLogger.DiagnosticMode = diag;
            s.Shield.DiagnosticMode = diag;
        }
        UpdateAdBlockerSubTogglesEnabledState();

        // Sincronizar módulos globales de LexShield
        s.Shield.Modules.Cosmetic = s.EnableCosmeticShield;
        s.Shield.Modules.Stubs = s.EnableImaSdkStub;
        s.Shield.Modules.VideoDefuser = s.EnableVideoPlayerDefuser;
        s.Shield.Modules.Subframes = s.EnableWebShieldInSubframes;

        s.RestorePreviousSession = ChkRestoreSession.IsChecked == true;
        if (ChkAskWhereToSaveDownloads != null) s.AskWhereToSaveDownloads = ChkAskWhereToSaveDownloads.IsChecked == true;
        if (ChkPreventSleepDuringDownloads != null) s.PreventSleepDuringDownloads = ChkPreventSleepDuringDownloads.IsChecked == true;
        if (ChkEnableResumableDownloads != null) s.EnableResumableDownloads = ChkEnableResumableDownloads.IsChecked == true;
        DownloadPowerAssertionCoordinator.Instance.Update(DownloadManager.GetActiveSummary().InProgressCount, s.PreventSleepDuringDownloads);
        s.NotificationDiscardOlderThan24Hours = ChkDiscardOlder24h.IsChecked == true;
        s.NotificationDndOnFullscreen = ChkDndFullscreen.IsChecked == true;
        if (ChkEnableSearchSuggestions != null) s.EnableSearchSuggestions = ChkEnableSearchSuggestions.IsChecked == true;
        if (ChkSuspendPinnedTabs != null) s.SuspendPinnedTabs = ChkSuspendPinnedTabs.IsChecked == true;
        if (ChkCookieBannerHiding != null) s.EnableCookieBannerHiding = ChkCookieBannerHiding.IsChecked == true;
        if (ChkEnableReadAloud != null) s.EnableReadAloud = ChkEnableReadAloud.IsChecked == true;

        bool wantsHistory = ChkEnableHistory.IsChecked == true;
        if (!wantsHistory && s.EnableHistory)
        {
            int total = HistoryManager.GetTotalCount();
            if (total > 0)
            {
                var dialog = new HistoryDisablePromptDialog { Owner = this };
                bool? dialogResult = dialog.ShowDialog();

                if (dialogResult == true)
                {
                    if (dialog.Result == HistoryDisableChoice.DeleteAndDisable)
                    {
                        HistoryManager.ClearAll();
                        s.EnableHistory = false;
                    }
                    else if (dialog.Result == HistoryDisableChoice.KeepAndDisable)
                    {
                        s.EnableHistory = false;
                    }
                }
                else
                {
                    ChkEnableHistory.IsChecked = true;
                    return;
                }
            }
            else
            {
                s.EnableHistory = false;
            }
        }
        else
        {
            s.EnableHistory = wantsHistory;
        }

        SaveSettingsExplicitly();
        TxtSettingsHistoryStorage.Text = $"Espacio ocupado: {HistoryManager.GetHistoryFileSizeFormatted()}";

        _isInitializing = true;
        try
        {
            UpdatePrivacyProfileUI();
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private void UpdateDownloadDirectoryLabel()
    {
        if (TxtDefaultDownloadFolder == null) return;
        string dir = SettingsManager.GetEffectiveDownloadDirectory();
        TxtDefaultDownloadFolder.Text = dir;
        TxtDefaultDownloadFolder.ToolTip = dir;
    }

    private void BtnPickDownloadFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Seleccionar carpeta de descargas",
            InitialDirectory = SettingsManager.GetEffectiveDownloadDirectory()
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            SettingsManager.Current.DefaultDownloadDirectory = dialog.FolderName;
            UpdateDownloadDirectoryLabel();
            SaveSettingsExplicitly();
        }
    }

    private void BtnResetDownloadFolder_Click(object sender, RoutedEventArgs e)
    {
        SettingsManager.Current.DefaultDownloadDirectory = "";
        UpdateDownloadDirectoryLabel();
        SaveSettingsExplicitly();
    }

    private void UpdateRecoverySaveWarningBanner()
    {
        if (BorderSettingsSavesSuspended == null) return;

        if (!SettingsManager.AutoSavesSuspended)
        {
            BorderSettingsSavesSuspended.Visibility = Visibility.Collapsed;
            return;
        }

        BorderSettingsSavesSuspended.Visibility = Visibility.Visible;
        if (SettingsManager.DowngradeDetected)
        {
            if (TxtSettingsSavesSuspendedDetail != null)
            {
                TxtSettingsSavesSuspendedDetail.Text = SettingsManager.DowngradeWarningMessage ??
                    $"Este perfil requiere Lex Junior v{SettingsManager.DetectedNewerProfileVersion} o superior; los guardados permanecen bloqueados.";
            }
            if (BtnSettingsContinueRecovered != null)
            {
                BtnSettingsContinueRecovered.Visibility = Visibility.Collapsed;
            }
            return;
        }

        bool canResolve = !SettingsManager.HadUnreadableSettingsFile ||
                          !string.IsNullOrEmpty(SettingsManager.CorruptSettingsBackupPath) ||
                          !System.IO.File.Exists(SettingsManager.SettingsPath);

        if (TxtSettingsSavesSuspendedDetail != null)
        {
            TxtSettingsSavesSuspendedDetail.Text = canResolve
                ? (!string.IsNullOrEmpty(SettingsManager.CorruptSettingsBackupPath)
                    ? $"Copia original conservada en: {SettingsManager.CorruptSettingsBackupPath}. Mientras no pulses «Continuar con lo recuperado», los cambios no se guardarán en disco."
                    : "El guardado automático está pausado tras recuperar la configuración. Pulsa «Continuar con lo recuperado» para volver a guardar cambios.")
                : "No se pudo leer ni respaldar settings.json porque está bloqueado en disco. El guardado automático seguirá pausado para no sobrescribirlo.";
        }

        if (BtnSettingsContinueRecovered != null)
        {
            BtnSettingsContinueRecovered.Visibility = canResolve ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void BtnSettingsContinueRecovered_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsManager.ResolveRecoveryAndAllowSaves())
        {
            SettingsManager.Save();
            UpdateRecoverySaveWarningBanner();
            UpdatePrivacyProfileUI();
        }
        else
        {
            MessageBox.Show(
                "No se pudo crear una copia de respaldo del archivo settings.json original; el guardado seguirá pausado para evitar sobrescribirlo.",
                "Recuperación de configuración — Lex Junior",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void SaveSettingsExplicitly()
    {
        SettingsManager.Save();
        UpdateRecoverySaveWarningBanner();
    }

    private void UpdatePrivacyProfileUI()
    {
        var s = SettingsManager.Current;
        var currentValues = PrivacyProfiles.FromSettings(s);
        string activeKey = PrivacyProfiles.ResolveActiveProfile(currentValues);

        PrivacySettingsOptionsPanel?.LoadValues(currentValues, s.DefaultSearchEngine);

        if (TxtSettingsActiveProfileBadge != null)
        {
            TxtSettingsActiveProfileBadge.Text = $"Perfil activo: {PrivacyProfiles.GetProfileDisplayName(activeKey)}";
        }

        if (CardSettingsProfileA != null) CardSettingsProfileA.IsChecked = activeKey == PrivacyProfiles.ProfileKeyA;
        if (CardSettingsProfileB != null) CardSettingsProfileB.IsChecked = activeKey == PrivacyProfiles.ProfileKeyB;
        if (CardSettingsProfileC != null) CardSettingsProfileC.IsChecked = activeKey == PrivacyProfiles.ProfileKeyC;

        if (BorderSettingsRestartRequired != null)
        {
            BorderSettingsRestartRequired.Visibility = BrowserEngine.RequiresRestartForCurrentSettings()
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void PrivacySettingsOptionsPanel_ValuesChanged(object? sender, PrivacyProfileValues updated)
    {
        if (_isInitializing) return;

        var s = SettingsManager.Current;
        var previous = PrivacyProfiles.FromSettings(s);

        bool enabledAnyFaviconLayer =
            (!previous.EnableLinkFaviconDownload && updated.EnableLinkFaviconDownload) ||
            (!previous.EnableDirectFaviconIco && updated.EnableDirectFaviconIco) ||
            (!previous.EnableExternalFaviconService && updated.EnableExternalFaviconService);

        PrivacyProfiles.ApplyValuesToSettings(s, updated);
        if (enabledAnyFaviconLayer)
        {
            FaviconService.ClearCache();
        }

        _isInitializing = true;
        try
        {
            if (ChkEnableSearchSuggestions != null)
                ChkEnableSearchSuggestions.IsChecked = updated.EnableSearchSuggestions;

            UpdatePrivacyProfileUI();
        }
        finally
        {
            _isInitializing = false;
        }

        SaveSettingsExplicitly();

        if (enabledAnyFaviconLayer)
        {
            foreach (var bk in BookmarkManager.Bookmarks)
            {
                bk.RefreshFaviconFromProfileState();
            }
        }
    }

    private void SettingsProfileCard_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        string targetKey = sender == CardSettingsProfileA ? PrivacyProfiles.ProfileKeyA
            : sender == CardSettingsProfileC ? PrivacyProfiles.ProfileKeyC
            : PrivacyProfiles.ProfileKeyB;

        var current = PrivacyProfiles.FromSettings(SettingsManager.Current);
        var target = PrivacyProfiles.GetValuesForProfileKey(targetKey);
        var changes = PrivacyProfiles.DescribeChangesBetween(current, target);

        if (changes.Count > 0)
        {
            var confirm = MessageBox.Show(
                $"¿Aplicar {PrivacyProfiles.GetProfileDisplayName(targetKey)}?\n\n" +
                "Cambios que se aplicarán:\n" +
                string.Join("\n", changes) +
                "\n\nTus marcadores, historial, contraseñas, tema y buscador no se modifican.",
                "Cambiar perfil de privacidad — Lex Junior",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
            {
                _isInitializing = true;
                try { UpdatePrivacyProfileUI(); }
                finally { _isInitializing = false; }
                return;
            }
        }

        PrivacyProfiles.ApplyPredefinedProfile(SettingsManager.Current, targetKey);
        FaviconService.ClearCache();

        _isInitializing = true;
        try
        {
            if (ChkEnableSearchSuggestions != null)
                ChkEnableSearchSuggestions.IsChecked = SettingsManager.Current.EnableSearchSuggestions;

            UpdatePrivacyProfileUI();
        }
        finally
        {
            _isInitializing = false;
        }

        SaveSettingsExplicitly();

        foreach (var bk in BookmarkManager.Bookmarks)
        {
            bk.RefreshFaviconFromProfileState();
        }
    }

    private void BtnOpenProfileComparison_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new PrivacyProfileSetupWindow(
                isFreshInstall: false,
                isEnvironmentAlreadyCreated: BrowserEngine.IsEnvironmentCreated,
                isReopenedManually: true)
            {
                Owner = this
            };
            dlg.ShowDialog();

            _isInitializing = true;
            try
            {
                if (ChkEnableSearchSuggestions != null)
                    ChkEnableSearchSuggestions.IsChecked = SettingsManager.Current.EnableSearchSuggestions;

                UpdateRecoverySaveWarningBanner();
                UpdatePrivacyProfileUI();
            }
            finally
            {
                _isInitializing = false;
            }

            if (dlg.SettingsWereChanged)
            {
                foreach (var bk in BookmarkManager.Bookmarks)
                {
                    bk.RefreshFaviconFromProfileState();
                }
            }
        }
        catch { }
    }

    private void BtnSettingsRestartNow_Click(object sender, RoutedEventArgs e)
    {
        App.RestartBrowserSafely();
    }

    private void BtnOpenHistoryFromSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var historyWin = new HistoryWindow(_core)
            {
                Owner = this
            };
            historyWin.UrlSelected += url => UrlSelected?.Invoke(url);
        historyWin.ShowDialog();
        if (ChkEnableHistory != null)
        {
            bool prevInit = _isInitializing;
            _isInitializing = true;
            ChkEnableHistory.IsChecked = SettingsManager.Current.EnableHistory;
            _isInitializing = prevInit;
        }
            TxtSettingsHistoryStorage.Text = $"Espacio ocupado: {HistoryManager.GetHistoryFileSizeFormatted()}";
        }
        catch { }
    }

    private void BtnOpenDownloadsFromSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var win = new DownloadsWindow { Owner = this };
            win.UrlRequested += url => UrlSelected?.Invoke(url);
            win.ShowDialog();
        }
        catch { }
    }

    private void UpdateVaultSummaryLabel()
    {
        if (TxtSettingsVaultSummary == null) return;
        int pwdCount = PasswordManager.Store.GetTotalCount();
        string lockLabel = PasswordManager.IsVaultLockedByRecovery
            ? "Protegida tras recuperación (requiere restablecimiento)"
            : (PasswordManager.HasMasterPasswordConfigured() ? "Con PIN activo" : "Sin PIN");
        TxtSettingsVaultSummary.Text = $"Contraseñas guardadas: {pwdCount} · Estado: {lockLabel}";
    }

    private void BtnOpenVaultFromSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PasswordManager.IsVaultLockedByRecovery)
            {
                if (!PasswordVaultWindow.TryResolveVaultRecoveryLockPrompt(this))
                    return;

                UpdateRecoverySaveWarningBanner();
                UpdateVaultSummaryLabel();
            }

            if (PasswordManager.ShouldRequireUnlockForVaultAction())
            {
                var pinPrompt = new PinPromptDialog("Confirma tu PIN para abrir la Bóveda de Contraseñas") { Owner = this };
                if (pinPrompt.ShowDialog() != true) return;
            }

            var vaultWin = new PasswordVaultWindow { Owner = this };
            vaultWin.ClipboardShieldActivated += secret => ClipboardShieldActivated?.Invoke(secret);
            vaultWin.NavigateRequested += url => UrlSelected?.Invoke(url);
            vaultWin.ShowDialog();

            UpdateVaultSummaryLabel();
        }
        catch { }
    }

    private void SaveSearch_Click(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;

        var s = SettingsManager.Current;
        if (RbDuckDuckGo.IsChecked == true) s.DefaultSearchEngine = "DuckDuckGo";
        else if (RbBing.IsChecked == true) s.DefaultSearchEngine = "Bing";
        else if (RbBrave.IsChecked == true) s.DefaultSearchEngine = "Brave";
        else if (RbCustom.IsChecked == true) s.DefaultSearchEngine = "Custom";
        else s.DefaultSearchEngine = "Google";

        SaveSettingsExplicitly();

        _isInitializing = true;
        try
        {
            UpdatePrivacyProfileUI();
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private void TxtCustomSearchUrl_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;

        SettingsManager.Current.CustomSearchUrl = TxtCustomSearchUrl.Text.Trim();
        SettingsManager.SaveDeferred(600, notify: true);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void UpdateDefaultBrowserUI()
    {
        try
        {
            bool isDefault = InstallerService.IsDefaultBrowser();
            if (isDefault)
            {
                if (!SettingsManager.Current.WasPreviouslyDefaultBrowser || !SettingsManager.Current.UserDecidedDefaultBrowser)
                {
                    SettingsManager.Current.WasPreviouslyDefaultBrowser = true;
                    SettingsManager.Current.UserDecidedDefaultBrowser = true;
                    SettingsManager.Save();
                }

                TxtDefaultBrowserStatus.Text = "🎉 ¡Gracias por preferirnos como tu navegador predeterminado en Windows!";
                TxtDefaultBrowserStatus.Foreground = GetThemeBrush("PanelSuccessFg", BrushEmeraldFg);
                BtnSetDefaultBrowser.Content = "✓ Ya es predeterminado";
                BtnSetDefaultBrowser.Background = GetThemeBrush("DefaultBtnDoneBg", BrushEmeraldBg);
                BtnSetDefaultBrowser.Foreground = GetThemeBrush("DefaultBtnDoneFg", BrushEmeraldFg);
                BtnSetDefaultBrowser.BorderBrush = GetThemeBrush("DefaultBtnDoneBorder", BrushEmeraldFg);
                BtnSetDefaultBrowser.BorderThickness = new Thickness(1);
                BtnSetDefaultBrowser.IsEnabled = false;
            }
            else
            {
                if (SettingsManager.Current.WasPreviouslyDefaultBrowser)
                {
                    SettingsManager.Current.WasPreviouslyDefaultBrowser = false;
                    SettingsManager.Save();
                }

                TxtDefaultBrowserStatus.Text = "Haz de Lex Junior tu navegador principal para abrir enlaces externos.";
                TxtDefaultBrowserStatus.Foreground = GetThemeBrush("PanelTextMuted", BrushSecondaryFg);
                BtnSetDefaultBrowser.Content = "🌐 Establecer como predeterminado";
                BtnSetDefaultBrowser.Background = GetThemeBrush("PanelAccentBg", BrushPrimaryIndigo);
                BtnSetDefaultBrowser.Foreground = GetThemeBrush("PanelOnAccentFg", Brushes.White);
                BtnSetDefaultBrowser.BorderBrush = Brushes.Transparent;
                BtnSetDefaultBrowser.BorderThickness = new Thickness(0);
                BtnSetDefaultBrowser.IsEnabled = true;
            }
        }
        catch { }
    }

    private async void BtnSetDefaultBrowser_Click(object sender, RoutedEventArgs e)
    {
        InstallerService.OpenWindowsDefaultAppsSettings();
        UpdateDefaultBrowserUI();

        for (int i = 0; i < 5; i++)
        {
            await Task.Delay(1000);
            if (!IsLoaded) break;
            if (InstallerService.IsDefaultBrowser())
            {
                UpdateDefaultBrowserUI();
                break;
            }
        }
    }

    #region Métodos de Notificaciones Web (Nivel Senior, sin solapamientos)

    private void SetComboByTag(ComboBox combo, string tagValue)
    {
        if (combo == null) return;
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tagValue, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                break;
            }
        }
    }

    private void PolicyRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        var s = SettingsManager.Current;
        if (RbPolicyBlockAll.IsChecked == true) s.NotificationGlobalPolicy = "BlockAll";
        else if (RbPolicySilentAll.IsChecked == true) s.NotificationGlobalPolicy = "SilentAll";
        else s.NotificationGlobalPolicy = "Ask";

        SaveSettingsExplicitly();
    }

    private void Limits_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        var s = SettingsManager.Current;

        if (CmbGlobalDailyLimit?.SelectedItem is ComboBoxItem itemGlobal && int.TryParse(itemGlobal.Tag?.ToString(), out int globalLimit))
        {
            s.NotificationGlobalDailyLimit = globalLimit;
        }

        if (CmbDefaultSiteLimit?.SelectedItem is ComboBoxItem itemSite && int.TryParse(itemSite.Tag?.ToString(), out int siteLimit))
        {
            s.NotificationDefaultSiteDailyLimit = siteLimit;
        }

        SaveSettingsExplicitly();
    }

    private void GeneralCombos_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        var s = SettingsManager.Current;

        if (CmbTabSuspensionMinutes?.SelectedItem is ComboBoxItem suspItem &&
            int.TryParse(suspItem.Tag?.ToString(), out int suspMins))
        {
            s.TabSuspensionMinutes = Math.Max(0, suspMins);
        }

        if (CmbReadAloudRate?.SelectedItem is ComboBoxItem rateItem &&
            int.TryParse(rateItem.Tag?.ToString(), out int rate))
        {
            s.ReadAloudRate = Math.Clamp(rate, -5, 5);
        }

        if (CmbReadAloudVoice?.SelectedItem is ComboBoxItem voiceItem)
        {
            s.ReadAloudVoiceName = voiceItem.Tag?.ToString() ?? string.Empty;
        }

        SaveSettingsExplicitly();
    }

    private void BtnOpenImportWizard_Click(object sender, RoutedEventArgs e)
    {
        if (Owner is MainWindow mw && mw.IsPrivateImportRestricted)
        {
            MessageBox.Show(
                "La importación de datos no está disponible en Modo Invitado ni en navegación Incógnito.",
                "Modo privado",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var wizard = new ImportWizardWindow
        {
            Owner = this
        };
        wizard.ShowDialog();
    }

    private void FilterSites_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isInitializing) RefreshNotificationSitesList();
    }

    private void TxtSearchSite_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitializing) RefreshNotificationSitesList();
    }

    private void BtnResetAllSites_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "¿Estás seguro de que deseas restablecer todos los permisos de notificaciones?\n\nTodos los sitios volverán a su estado neutral (Preguntar).",
            "Restablecer permisos de sitios",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
        {
            NotificationPermissionManager.ResetAllSites();
            RefreshNotificationSitesList();
        }
    }

    private void RefreshNotificationSitesList()
    {
        if (PanelSitesContainer == null) return;

        var allSites = NotificationPermissionManager.GetAllSites();
        int totalSites = allSites.Count;
        int blockedCount = allSites.Count(s => s.Mode == SiteNotificationMode.Block);
        int allowedCount = allSites.Count(s => s.Mode == SiteNotificationMode.Allow);
        int silentCount = allSites.Count(s => s.Mode == SiteNotificationMode.Silent);

        if (FilterAll != null) FilterAll.Content = $"Todos ({totalSites})";
        if (FilterBlocked != null) FilterBlocked.Content = $"Bloqueados ({blockedCount})";
        if (FilterAllowed != null) FilterAllowed.Content = $"Permitidos ({allowedCount})";
        if (FilterSilent != null) FilterSilent.Content = $"Silenciosos ({silentCount})";

        if (TxtNotificationSitesSummary != null)
        {
            TxtNotificationSitesSummary.Text = $"Sitios registrados: {totalSites} · Bloqueados: {blockedCount} · Permitidos: {allowedCount} · Silenciosos: {silentCount}";
        }

        IEnumerable<SiteNotificationEntry> filtered = allSites;
        if (FilterBlocked?.IsChecked == true)
        {
            filtered = filtered.Where(s => s.Mode == SiteNotificationMode.Block);
        }
        else if (FilterAllowed?.IsChecked == true)
        {
            filtered = filtered.Where(s => s.Mode == SiteNotificationMode.Allow);
        }
        else if (FilterSilent?.IsChecked == true)
        {
            filtered = filtered.Where(s => s.Mode == SiteNotificationMode.Silent);
        }

        string query = TxtSearchSite?.Text?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(s => s.Origin.ToLowerInvariant().Contains(query));
        }

        var list = filtered.OrderByDescending(s => s.CreatedAt).ToList();
        PanelSitesContainer.Children.Clear();

        if (list.Count == 0)
        {
            TxtNoSitesMessage.Visibility = Visibility.Visible;
            return;
        }

        TxtNoSitesMessage.Visibility = Visibility.Collapsed;

        foreach (var entry in list)
        {
            var rowCard = CreateSiteRowCard(entry);
            PanelSitesContainer.Children.Add(rowCard);
        }
    }

    private FrameworkElement CreateSiteRowCard(SiteNotificationEntry entry)
    {
        var container = new Border
        {
            Background = GetThemeBrush("PanelSiteCardBg", BrushSiteCardBg),
            BorderBrush = GetThemeBrush("PanelSiteCardBorder", BrushSiteCardBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var rootStack = new StackPanel();

        var mainGrid = new Grid();
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string host = "sitio";
        try { host = new Uri(entry.Origin).Host; } catch { host = entry.Origin; }

        var iconBorder = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(6),
            Background = GetThemeBrush("PanelSiteIconBg", BrushSiteIconBg),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        var iconImg = new Image
        {
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconTxt = new TextBlock
        {
            Text = "🔔",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        try
        {
            var fav = FaviconService.GetCachedFavicon(host);
            if (fav != null)
            {
                iconImg.Source = fav;
                iconBorder.Child = iconImg;
            }
            else
            {
                iconBorder.Child = iconTxt;
            }
        }
        catch { iconBorder.Child = iconTxt; }
        Grid.SetColumn(iconBorder, 0);
        mainGrid.Children.Add(iconBorder);

        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };

        var strongFg = GetThemeBrush("PanelTextStrong", Brushes.White);
        var mutedFg = GetThemeBrush("PanelTextMuted", BrushSecondaryFg);

        var titleBlock = new TextBlock
        {
            Text = host,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5,
            Foreground = strongFg,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        infoStack.Children.Add(titleBlock);

        var detailsStack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };

        string badgeText;
        Brush badgeBg;
        Brush badgeFg;
        switch (entry.Mode)
        {
            case SiteNotificationMode.Block:
                badgeText = "🚫 Bloqueado";
                badgeBg = GetThemeBrush("PanelBadgeBlockBg", BrushBadgeBlockBg);
                badgeFg = GetThemeBrush("PanelBadgeBlockFg", BrushBadgeBlockFg);
                break;
            case SiteNotificationMode.Allow:
                badgeText = "✅ Permitido";
                badgeBg = GetThemeBrush("PanelBadgeAllowBg", BrushBadgeAllowBg);
                badgeFg = GetThemeBrush("PanelBadgeAllowFg", BrushEmeraldFg);
                break;
            case SiteNotificationMode.Silent:
                badgeText = "🔕 Silencioso";
                badgeBg = GetThemeBrush("PanelBadgeSilentBg", BrushBadgeSilentBg);
                badgeFg = GetThemeBrush("PanelBadgeSilentFg", BrushBadgeSilentFg);
                break;
            default:
                badgeText = "❓ Preguntar";
                badgeBg = GetThemeBrush("PanelBadgeAskBg", BrushBadgeAskBg);
                badgeFg = GetThemeBrush("PanelBadgeAskFg", BrushBadgeAskFg);
                break;
        }

        var badgeBorder = new Border
        {
            Background = badgeBg,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(0, 0, 8, 0),
            Child = new TextBlock
            {
                Text = badgeText,
                Foreground = badgeFg,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            }
        };
        detailsStack.Children.Add(badgeBorder);

        string quotaText = entry.DailyLimit > 0 ? $"Cuota: {entry.DailyLimit}/día" : "Cuota: Predeterminada";
        detailsStack.Children.Add(new TextBlock
        {
            Text = quotaText,
            Foreground = mutedFg,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });

        detailsStack.Children.Add(new TextBlock
        {
            Text = $"Agregado: {entry.CreatedAt.ToLocalTime():dd/MM/yyyy}",
            Foreground = mutedFg,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        });

        infoStack.Children.Add(detailsStack);
        Grid.SetColumn(infoStack, 1);
        mainGrid.Children.Add(infoStack);

        var actionButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var customDrawer = new Border
        {
            Background = GetThemeBrush("PanelDrawerBg", BrushDrawerBg),
            BorderBrush = GetThemeBrush("PanelDrawerBorder", BrushDrawerBorder),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed
        };

        if (entry.Mode == SiteNotificationMode.Block)
        {
            var btnUnblock = new Button
            {
                Content = "Quitar bloqueo",
                Style = (Style)FindResource("LexGhostButton"),
                FontSize = 11,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                ToolTip = "Eliminar de la lista de bloqueo (volver a preguntar en próximas visitas)"
            };
            btnUnblock.Click += (s, e) =>
            {
                NotificationPermissionManager.RemoveSite(entry.Origin);
                RefreshNotificationSitesList();
            };
            actionButtons.Children.Add(btnUnblock);

            var btnUnblockAndAllow = new Button
            {
                Content = "Desbloquear y Permitir",
                Style = (Style)FindResource("LexPrimaryButton"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Padding = new Thickness(12, 5, 12, 5),
                Cursor = Cursors.Hand,
                ToolTip = "Habilitar notificaciones para este sitio"
            };
            btnUnblockAndAllow.Click += (s, e) =>
            {
                customDrawer.Visibility = customDrawer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            };
            actionButtons.Children.Add(btnUnblockAndAllow);
        }
        else
        {
            var btnCustomize = new Button
            {
                Content = "⚙️ Reglas",
                Style = (Style)FindResource("LexGhostButton"),
                FontSize = 11,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 4, 0),
                Cursor = Cursors.Hand,
                ToolTip = "Ajustar cuota diaria y modo de este sitio"
            };
            btnCustomize.Click += (s, e) =>
            {
                customDrawer.Visibility = customDrawer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            };
            actionButtons.Children.Add(btnCustomize);

            var btnBlock = new Button
            {
                Content = "🚫",
                Style = (Style)FindResource("LexGhostButton"),
                FontSize = 11,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 4, 0),
                Cursor = Cursors.Hand,
                ToolTip = "Bloquear notificaciones de este sitio"
            };
            btnBlock.Click += (s, e) =>
            {
                NotificationPermissionManager.SetSiteMode(entry.Origin, SiteNotificationMode.Block, isIncognito: false);
                RefreshNotificationSitesList();
            };
            actionButtons.Children.Add(btnBlock);

            var btnRemove = new Button
            {
                Content = "✕",
                Style = (Style)FindResource("LexGhostButton"),
                FontSize = 11,
                Padding = new Thickness(6, 4, 6, 4),
                Cursor = Cursors.Hand,
                ToolTip = "Restablecer a neutro (Preguntar)"
            };
            btnRemove.Click += (s, e) =>
            {
                NotificationPermissionManager.RemoveSite(entry.Origin);
                RefreshNotificationSitesList();
            };
            actionButtons.Children.Add(btnRemove);
        }

        Grid.SetColumn(actionButtons, 2);
        mainGrid.Children.Add(actionButtons);
        rootStack.Children.Add(mainGrid);

        var drawerStack = new StackPanel();

        var promptGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        promptGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        promptGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var promptText = new TextBlock
        {
            Text = $"¿Cómo deseas configurar las notificaciones para {host}?",
            Foreground = strongFg,
            FontWeight = FontWeights.SemiBold,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(promptText, 0);
        promptGrid.Children.Add(promptText);

        var btnCloseDrawer = new Button
        {
            Content = "✕",
            Style = (Style)FindResource("LexGhostButton"),
            FontSize = 11,
            Padding = new Thickness(4, 2, 4, 2),
            Cursor = Cursors.Hand
        };
        btnCloseDrawer.Click += (s, e) => customDrawer.Visibility = Visibility.Collapsed;
        Grid.SetColumn(btnCloseDrawer, 1);
        promptGrid.Children.Add(btnCloseDrawer);
        drawerStack.Children.Add(promptGrid);

        var optionsGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        optionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        optionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var col1Stack = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        col1Stack.Children.Add(new TextBlock
        {
            Text = "Límite diario de este sitio:",
            FontSize = 11,
            Foreground = mutedFg,
            Margin = new Thickness(0, 0, 0, 3)
        });

        var cmbSiteLimit = new ComboBox
        {
            Height = 28,
            FontSize = 11
        };
        cmbSiteLimit.Items.Add(new ComboBoxItem { Content = "Predeterminado (Global)", Tag = "0" });
        cmbSiteLimit.Items.Add(new ComboBoxItem { Content = "Máx 1 al día", Tag = "1" });
        cmbSiteLimit.Items.Add(new ComboBoxItem { Content = "Máx 2 al día", Tag = "2" });
        cmbSiteLimit.Items.Add(new ComboBoxItem { Content = "Máx 3 al día", Tag = "3" });
        cmbSiteLimit.Items.Add(new ComboBoxItem { Content = "Máx 5 al día", Tag = "5" });
        cmbSiteLimit.Items.Add(new ComboBoxItem { Content = "Máx 10 al día", Tag = "10" });
        SetComboByTag(cmbSiteLimit, entry.DailyLimit.ToString());
        col1Stack.Children.Add(cmbSiteLimit);
        Grid.SetColumn(col1Stack, 0);
        optionsGrid.Children.Add(col1Stack);

        var col2Stack = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
        col2Stack.Children.Add(new TextBlock
        {
            Text = "Modo de entrega:",
            FontSize = 11,
            Foreground = mutedFg,
            Margin = new Thickness(0, 0, 0, 3)
        });

        var cmbSiteMode = new ComboBox
        {
            Height = 28,
            FontSize = 11
        };
        cmbSiteMode.Items.Add(new ComboBoxItem { Content = "Aviso emergente (Toast)", Tag = "Allow" });
        cmbSiteMode.Items.Add(new ComboBoxItem { Content = "Solo silencioso (Centro)", Tag = "Silent" });
        string currentModeTag = entry.Mode == SiteNotificationMode.Silent ? "Silent" : "Allow";
        SetComboByTag(cmbSiteMode, currentModeTag);
        col2Stack.Children.Add(cmbSiteMode);
        Grid.SetColumn(col2Stack, 1);
        optionsGrid.Children.Add(col2Stack);

        drawerStack.Children.Add(optionsGrid);

        var drawerButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        var btnApplyDefault = new Button
        {
            Content = "Usar estándar",
            Style = (Style)FindResource("LexGhostButton"),
            FontSize = 11,
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand
        };
        btnApplyDefault.Click += (s, e) =>
        {
            NotificationPermissionManager.UpdateSiteCustomization(entry.Origin, 0, SiteNotificationMode.Allow, soundEnabled: true, isIncognito: false);
            RefreshNotificationSitesList();
        };
        drawerButtons.Children.Add(btnApplyDefault);

        var btnSaveCustom = new Button
        {
            Content = "Guardar reglas",
            Style = (Style)FindResource("LexPrimaryButton"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 11,
            Padding = new Thickness(10, 4, 10, 4),
            Cursor = Cursors.Hand
        };
        btnSaveCustom.Click += (s, e) =>
        {
            int siteLimit = 0;
            if (cmbSiteLimit.SelectedItem is ComboBoxItem limitItem && int.TryParse(limitItem.Tag?.ToString(), out int parsedLimit))
            {
                siteLimit = parsedLimit;
            }

            SiteNotificationMode targetMode = SiteNotificationMode.Allow;
            if (cmbSiteMode.SelectedItem is ComboBoxItem modeItem && string.Equals(modeItem.Tag?.ToString(), "Silent", StringComparison.OrdinalIgnoreCase))
            {
                targetMode = SiteNotificationMode.Silent;
            }

            NotificationPermissionManager.UpdateSiteCustomization(entry.Origin, siteLimit, targetMode, soundEnabled: true, isIncognito: false);
            RefreshNotificationSitesList();
        };
        drawerButtons.Children.Add(btnSaveCustom);

        drawerStack.Children.Add(drawerButtons);
        customDrawer.Child = drawerStack;
        rootStack.Children.Add(customDrawer);

        container.Child = rootStack;
        return container;
    }

    #endregion

    private void CmbBrowserTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbBrowserTheme?.SelectedItem is ComboBoxItem item && item.Tag is string themeTag)
        {
            SettingsManager.Current.Theme = themeTag;
            SettingsManager.Save();
            BrowserThemeManager.ApplyTheme(themeTag);
        }
    }

    public void UpdateThemeStyles(string? theme = null)
    {
        BrowserThemeManager.ApplyThemeToWindow(this, theme);
        if (!_isInitializing)
        {
            UpdateDefaultBrowserUI();
            RefreshNotificationSitesList();
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void ScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        GlobalScrollBehavior.HandleSmoothScrollViewerMouseWheel(sender, e, 28.0);
    }
}
