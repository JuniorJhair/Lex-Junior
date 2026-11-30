using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LexBrowser.Core;
using LexBrowser.Core.AdBlock;
using LexBrowser.UI;
using LexBrowser.UI.Models;
using LexBrowser.UI.Views;

namespace LexBrowser;

public partial class MainWindow
{
    private bool _isGuestSession = false;
    private readonly List<BrowserTab> _stashedOwnerTabs = new();
    private BrowserTab? _stashedOwnerActiveTab;

    public bool IsGuestSessionWindow => _isGuestSession;
    internal bool IsPrivateImportRestricted => _isGuestSession || (_activeTab?.IsIncognito == true);

    private string _pendingSaveOriginUrl = string.Empty;
    private DispatcherTimer? _promptPeekTimer;
    private DispatcherTimer? _clipboardShieldTimer;
    private string _lastCopiedSecretPassword = string.Empty;
    private string? _lastRejectedOverlayCandidate;
    private bool _isVerifyingOverlayPin = false;
    private bool _isPrivacyOnboardingOpen = false;

    /// <summary>Indica si la pantalla de bloqueo por PIN o la ventana modal inicial de perfiles están activas.</summary>
    public bool IsLocked => (BrowserLockOverlay != null && BrowserLockOverlay.Visibility == Visibility.Visible) || _isPrivacyOnboardingOpen || SettingsManager.DowngradeDetected;

    public bool IsBrowserLockOverlayActive() => IsLocked;

    private void SetLockOverlayVisible(bool visible)
    {
        if (BrowserLockOverlay != null)
        {
            BrowserLockOverlay.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
        if (TabStripContainer != null)
        {
            TabStripContainer.IsHitTestVisible = !visible;
        }
    }

    public void OpenDevToolsForActiveTab()
    {
        if (IsLocked) return;
        try
        {
            var core = _activeTab?.WebView?.CoreWebView2;
            if (core != null)
            {
                core.Settings.AreDevToolsEnabled = true;
                core.OpenDevToolsWindow();
            }
        }
        catch { }
    }

    public void CopyOrExportShieldLog(bool onlyActiveTab = false)
    {
        if (IsLocked) return;
        if (_isGuestSession)
        {
            _ = ExecuteWithOwnerUnlockAsync(
                "Desbloquea con tu PIN para exportar el registro de seguridad",
                owner =>
                {
                    owner.CopyOrExportShieldLog(onlyActiveTab);
                    return Task.CompletedTask;
                });
            return;
        }

        try
        {
            string? tabFilter = (onlyActiveTab && _activeTab != null) ? $"Tab:{_activeTab.TabId} " : null;
            var s = SettingsManager.Current;
            bool shieldDataLoaded = LexBrowser.Core.AdBlock.ShieldCore.LexShieldData.TryGetDefault() != null;
            LexBrowser.Core.AdBlock.EffectiveSitePolicy? activePolicy = _activeTab != null
                ? LexBrowser.Core.AdBlock.SitePolicy.Resolve(_activeTab.CurrentUri, _activeTab.TemporaryCompatMode)
                : (LexBrowser.Core.AdBlock.EffectiveSitePolicy?)null;
            bool isPrivateTab = _activeTab != null && (_activeTab.IsIncognito || _activeTab.IsGuest);
            string activeTabMeta = _activeTab != null
                ? (isPrivateTab
                    ? $" | ActiveTab=Private | CompatMode={_activeTab.TemporaryCompatMode}"
                    : $" | ActiveTabUrl={_activeTab.CurrentUri} | CompatMode={_activeTab.TemporaryCompatMode}")
                : "";
            string header =
                $"Engine={LexBrowser.Core.AdBlock.ShieldRouter.GetConfiguredEngineName()} | ShieldDataLoaded={shieldDataLoaded} | " +
                $"AdBlocker={s.EnableAdBlocker} | Cosmetic={s.EnableCosmeticShield} | SubframesGlobal={s.EnableWebShieldInSubframes} | " +
                $"DiagnosticMode={ShieldLogger.DiagnosticMode}" +
                activeTabMeta +
                LexBrowser.Core.AdBlock.ShieldModuleRegistry.BuildDiagnosticHeaderSummary(activePolicy, s) +
                Environment.NewLine;
            string dump = header + ShieldLogger.DumpLog(tabFilter);
            int count = ShieldLogger.Count;

            try
            {
                Clipboard.SetDataObject(dump, true);
            }
            catch { }

            string? logPath = WriteShieldLogExport(dump);

            string scopeLabel = onlyActiveTab ? "de esta pestaña" : $"({count} eventos)";
            ShowToast($"🛡️ Shield Log {scopeLabel} guardado en Logs", "Abrir Log 📄", () =>
            {
                try
                {
                    if (!string.IsNullOrEmpty(logPath) && File.Exists(logPath))
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(logPath) { UseShellExecute = true });
                    }
                }
                catch { }
            });
        }
        catch (Exception ex)
        {
            ShowToast($"Error al exportar Shield Log: {ex.Message}");
        }
    }

    private void BtnPasswordVault_Click(object sender, RoutedEventArgs e)
    {
        OpenPasswordVault();
    }

    public void OpenPasswordVault(string initialSection = "Vault")
    {
        if (IsLocked) return;
        if (_isGuestSession)
        {
            _ = ExecuteWithOwnerUnlockAsync(
                "Desbloquea con tu PIN de propietario para acceder a la Bóveda de Contraseñas",
                owner =>
                {
                    owner.OpenPasswordVault(initialSection);
                    return Task.CompletedTask;
                });
            return;
        }
        else if (PasswordManager.IsVaultLockedByRecovery)
        {
            if (!PasswordVaultWindow.TryResolveVaultRecoveryLockPrompt(this))
                return;

            ShowToast("🔓 Bóveda restablecida de forma segura tras recuperación.");
        }
        else if (PasswordManager.ShouldRequireUnlockForVaultAction())
        {
            WindowInputFocusHelper.ReclaimWin32KeyboardFocus(this);
            var pinDialog = new PinPromptDialog("Confirma tu PIN para abrir la Bóveda de Contraseñas") { Owner = this };
            if (pinDialog.ShowDialog() != true)
                return;
        }

        var vaultWin = new PasswordVaultWindow(initialSection)
        {
            Owner = this
        };
        vaultWin.NavigateRequested += async (targetUrl) =>
        {
            if (IsSafeHttpUrl(targetUrl))
            {
                if (_activeTab?.WebView?.CoreWebView2 != null && _activeTab.IsNewTab)
                {
                    _activeTab.WebView.CoreWebView2.Navigate(targetUrl);
                }
                else
                {
                    await AddNewTabAsync(targetUrl, isIncognito: _isGuestSession);
                }
            }
        };
        vaultWin.ClipboardShieldActivated += ActivateClipboardShield;
        vaultWin.ShowDialog();
        ApplySettings();
    }

    internal static DataObject BuildProtectedClipboardDataObject(string secretPassword)
    {
        var dataObject = new DataObject();
        dataObject.SetText(secretPassword);
        // Formatos nativos Windows 10/11 (4-byte DWORD little-endian en IStream) para excluir de Win+V y nube
        dataObject.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(BitConverter.GetBytes(1), writable: false));
        dataObject.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0), writable: false));
        dataObject.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0), writable: false));
        return dataObject;
    }

    public void ActivateClipboardShield(string secretPassword)
    {
        if (string.IsNullOrEmpty(secretPassword)) return;
        try
        {
            Clipboard.SetDataObject(BuildProtectedClipboardDataObject(secretPassword), false);

            _lastCopiedSecretPassword = secretPassword;

            if (_clipboardShieldTimer == null)
            {
                _clipboardShieldTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                _clipboardShieldTimer.Tick += (_, _) =>
                {
                    _clipboardShieldTimer.Stop();
                    try
                    {
                        if (!string.IsNullOrEmpty(_lastCopiedSecretPassword) &&
                            Clipboard.ContainsText() &&
                            Clipboard.GetText() == _lastCopiedSecretPassword)
                        {
                            Clipboard.Clear();
                            ShowToast("🛡️ Escudo de Portapapeles: la contraseña copiada se limpió automáticamente (20s).");
                        }
                    }
                    catch { }
                    _lastCopiedSecretPassword = string.Empty;
                };
            }

            _clipboardShieldTimer.Stop();
            _clipboardShieldTimer.Start();
            ShowToast("📋 Contraseña copiada — 🛡️ Escudo activo: se borrará sola del portapapeles en 20s.");
        }
        catch { }
    }

    private void PromptSaveOrUpdatePassword(string url, string username, string password)
    {
        if (_isGuestSession || IsLocked || !SettingsManager.Current.EnablePasswordManager)
            return;

        string baseDomain = PasswordVaultStore.ExtractBaseDomain(url);
        if (string.IsNullOrEmpty(baseDomain) || PasswordManager.Store.IsDomainExcluded(baseDomain))
            return;

        var existing = PasswordManager.Store.FindExistingCredential(url, username);
        if (existing != null && existing.Password == password)
        {
            return;
        }

        _pendingSaveOriginUrl = url;
        TxtSavePwdPromptTitle.Text = existing != null
            ? $"¿Actualizar contraseña para {baseDomain}?"
            : $"¿Guardar contraseña para {baseDomain}?";

        TxtSavePwdDomainSubtitle.Text = $"Se asociará al dominio '{baseDomain}' y funcionará en todas sus rutas.";
        TxtPromptSaveUsername.Text = username;
        PwdPromptSavePassword.Password = password;
        TxtPromptSavePasswordPlain.Text = string.Empty;
        TxtPromptSavePasswordPlain.Visibility = Visibility.Collapsed;
        PwdPromptSavePassword.Visibility = Visibility.Visible;
        BtnPromptPeekPassword.Content = "👁️";

        SavePasswordBanner.Visibility = Visibility.Visible;
        if (PopupSavePassword != null) PopupSavePassword.IsOpen = true;
    }

    private void HideSavePasswordBanner()
    {
        _promptPeekTimer?.Stop();
        SavePasswordBanner.Visibility = Visibility.Collapsed;
        if (PopupSavePassword != null) PopupSavePassword.IsOpen = false;
        PwdPromptSavePassword.Password = string.Empty;
        TxtPromptSavePasswordPlain.Text = string.Empty;
        _pendingSaveOriginUrl = string.Empty;
    }

    private void BtnPromptPeekPassword_Click(object sender, RoutedEventArgs e)
    {
        if (TxtPromptSavePasswordPlain.Visibility == Visibility.Visible)
        {
            _promptPeekTimer?.Stop();
            PwdPromptSavePassword.Password = TxtPromptSavePasswordPlain.Text;
            TxtPromptSavePasswordPlain.Text = string.Empty;
            TxtPromptSavePasswordPlain.Visibility = Visibility.Collapsed;
            PwdPromptSavePassword.Visibility = Visibility.Visible;
            BtnPromptPeekPassword.Content = "👁️";
            return;
        }

        TxtPromptSavePasswordPlain.Text = PwdPromptSavePassword.Password;
        PwdPromptSavePassword.Visibility = Visibility.Collapsed;
        TxtPromptSavePasswordPlain.Visibility = Visibility.Visible;
        BtnPromptPeekPassword.Content = "🙈 5s";

        if (_promptPeekTimer == null)
        {
            _promptPeekTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _promptPeekTimer.Tick += (_, _) =>
            {
                _promptPeekTimer.Stop();
                if (TxtPromptSavePasswordPlain.Visibility == Visibility.Visible)
                {
                    PwdPromptSavePassword.Password = TxtPromptSavePasswordPlain.Text;
                    TxtPromptSavePasswordPlain.Text = string.Empty;
                    TxtPromptSavePasswordPlain.Visibility = Visibility.Collapsed;
                    PwdPromptSavePassword.Visibility = Visibility.Visible;
                    BtnPromptPeekPassword.Content = "👁️";
                }
            };
        }

        _promptPeekTimer.Stop();
        _promptPeekTimer.Start();
    }

    private void BtnConfirmSavePassword_Click(object sender, RoutedEventArgs e)
    {
        string pwd = TxtPromptSavePasswordPlain.Visibility == Visibility.Visible
            ? TxtPromptSavePasswordPlain.Text
            : PwdPromptSavePassword.Password;

        string user = TxtPromptSaveUsername.Text.Trim();
        string domain = PasswordVaultStore.ExtractBaseDomain(_pendingSaveOriginUrl);

        if (!string.IsNullOrEmpty(domain) && !string.IsNullOrEmpty(pwd))
        {
            PasswordManager.Store.SaveOrUpdateCredential(_pendingSaveOriginUrl, user, pwd);
            ShowToast($"🔑 Contraseña guardada para {domain} (disponible en tu Bóveda 🔑).");
        }

        HideSavePasswordBanner();
    }

    private void BtnDismissSavePassword_Click(object sender, RoutedEventArgs e)
    {
        HideSavePasswordBanner();
    }

    private void BtnNeverSaveForDomain_Click(object sender, RoutedEventArgs e)
    {
        string domain = PasswordVaultStore.ExtractBaseDomain(_pendingSaveOriginUrl);
        if (!string.IsNullOrEmpty(domain))
        {
            PasswordManager.Store.AddExcludedDomain(domain);
            ShowToast($"🚫 No se volverá a preguntar en {domain} (puedes revertirlo en la Bóveda 🔑).");
        }

        HideSavePasswordBanner();
    }

    private BrowserTab? _autofillPickerTab;
    private string? _autofillPickerSourceUrl;

    /// <summary>
    /// Autocompletado seguro bajo demanda: solo se ejecuta cuando el usuario enfoca un campo de login en una página HTTPS/localhost
    /// verificada contra el origen real de la pestaña, inyectando los valores mediante ExecuteScriptAsync (sin PostWebMessageAsJson).
    /// </summary>
    private async Task HandleAutofillRequestAsync(BrowserTab tab, string messageSourceUrl, Rect? inputCssRect = null)
    {
        try
        {
            if (tab?.WebView?.CoreWebView2 == null || tab.IsDisposed || tab.IsIncognito || _isGuestSession || IsLocked || PasswordManager.IsVaultLockedByRecovery)
                return;

            if (_activeTab != tab || !SettingsManager.Current.EnablePasswordManager)
                return;

            string mainUrl = tab.WebView.CoreWebView2.Source ?? tab.CurrentUri?.AbsoluteUri ?? tab.Url;
            if (string.IsNullOrWhiteSpace(mainUrl) || string.IsNullOrWhiteSpace(messageSourceUrl))
                return;

            // Verificar que el origen real entregado por WebView2 (e.Source) coincida exactamente con la pestaña principal
            if (!IsSecureOriginForPasswordMessage(messageSourceUrl, tab.CurrentUri ?? (Uri.TryCreate(mainUrl, UriKind.Absolute, out var u) ? u : null)))
                return;

            var matches = PasswordManager.Store.GetAutofillCredentialsForUrl(messageSourceUrl);
            if (matches.Count == 0)
            {
                if (PopupAutofillPicker != null) PopupAutofillPicker.IsOpen = false;
                return;
            }

            if (matches.Count == 1)
            {
                if (PopupAutofillPicker != null) PopupAutofillPicker.IsOpen = false;
                var primary = matches[0];
                string script = PasswordManager.BuildSafeAutofillScript(primary.Username, primary.Password);
                await tab.WebView.CoreWebView2.ExecuteScriptAsync(script);
                return;
            }

            // 2 o más cuentas guardadas: mostrar selector interactivo para que el usuario elija cuál usar
            ShowAutofillAccountPicker(tab, messageSourceUrl, matches, inputCssRect);
        }
        catch { }
    }

    private void ShowAutofillAccountPicker(
        BrowserTab tab,
        string sourceUrl,
        IReadOnlyList<SavedCredential> matches,
        Rect? inputCssRect)
    {
        if (PopupAutofillPicker == null || ItemsAutofillAccounts == null || BrowserContainer == null)
            return;

        _autofillPickerTab = tab;
        _autofillPickerSourceUrl = sourceUrl;

        string domain = PasswordVaultStore.ExtractBaseDomain(sourceUrl);
        if (TxtAutofillPickerDomain != null)
            TxtAutofillPickerDomain.Text = string.IsNullOrWhiteSpace(domain) ? sourceUrl : $"{domain} ({matches.Count} cuentas)";

        ItemsAutofillAccounts.ItemsSource = matches;

        double hostW = BrowserContainer.ActualWidth > 0 ? BrowserContainer.ActualWidth : 800;
        double hostH = BrowserContainer.ActualHeight > 0 ? BrowserContainer.ActualHeight : 500;
        double zoom = 1.0;
        try
        {
            if (tab.WebView != null && tab.WebView.ZoomFactor > 0)
                zoom = tab.WebView.ZoomFactor;
        }
        catch { }

        double x;
        double y;
        if (inputCssRect.HasValue)
        {
            x = inputCssRect.Value.Left * zoom;
            y = (inputCssRect.Value.Bottom * zoom) + 4;
            x = Math.Clamp(x, 8, Math.Max(8, hostW - 322));
            y = Math.Clamp(y, 8, Math.Max(8, hostH - 220));
        }
        else
        {
            x = Math.Max(12, hostW - 326);
            y = 12;
        }

        PopupAutofillPicker.HorizontalOffset = x;
        PopupAutofillPicker.VerticalOffset = y;
        PopupAutofillPicker.IsOpen = true;
    }

    private async void BtnPickAutofillAccount_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PopupAutofillPicker != null) PopupAutofillPicker.IsOpen = false;
            if (sender is not Button btn || btn.Tag is not SavedCredential picked)
                return;

            var tab = _autofillPickerTab ?? _activeTab;
            string? sourceUrl = _autofillPickerSourceUrl;
            _autofillPickerTab = null;
            _autofillPickerSourceUrl = null;

            if (tab == null || tab.IsDisposed || tab.WebView?.CoreWebView2 == null || _activeTab != tab)
                return;
            if (tab.IsIncognito || _isGuestSession || IsLocked || PasswordManager.IsVaultLockedByRecovery)
                return;

            string mainUrl = tab.WebView.CoreWebView2.Source ?? tab.CurrentUri?.AbsoluteUri ?? tab.Url;
            Uri? expectedUri = tab.CurrentUri ?? (Uri.TryCreate(mainUrl, UriKind.Absolute, out var cu) ? cu : null);
            string effectiveSource = !string.IsNullOrWhiteSpace(sourceUrl) ? sourceUrl : mainUrl;
            if (!IsSecureOriginForPasswordMessage(effectiveSource, expectedUri))
                return;

            string password = PasswordManager.Store.GetPasswordById(picked.Id) ?? picked.Password;
            if (string.IsNullOrEmpty(password))
                return;

            try { tab.WebView.Focus(); } catch { }
            string script = PasswordManager.BuildSafeAutofillScript(picked.Username, password, forceReplace: true);
            await tab.WebView.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch { }
    }

    private void BtnCloseAutofillPicker_Click(object sender, RoutedEventArgs e)
    {
        if (PopupAutofillPicker != null) PopupAutofillPicker.IsOpen = false;
        _autofillPickerTab = null;
        _autofillPickerSourceUrl = null;
    }

    private void BtnOpenVaultFromAutofillPicker_Click(object sender, RoutedEventArgs e)
    {
        if (PopupAutofillPicker != null) PopupAutofillPicker.IsOpen = false;
        OpenPasswordVault();
    }

    // ─────────────────────────────────────────────────────────────────────
    // PANTALLA DE BLOQUEO AL INICIAR, CONFIGURACIÓN INICIAL Y MODO INVITADO
    // ─────────────────────────────────────────────────────────────────────
    private void ShowFirstTimeSecuritySetupOverlay()
    {
        LockOverlayFirstTimeSetupPanel.Visibility = Visibility.Visible;
        LockOverlayPinPanel.Visibility = Visibility.Collapsed;
        LockOverlayRecoveryPanel.Visibility = Visibility.Collapsed;
        TxtFirstSetupError.Visibility = Visibility.Collapsed;
        PwdFirstSetupPin.Password = string.Empty;
        SetLockOverlayVisible(true);

        WindowInputFocusHelper.ScheduleInputFocus(this, PwdFirstSetupPin);
    }

    private async void BtnFirstSetupSavePin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string pin = PwdFirstSetupPin.Password;
            if (string.IsNullOrWhiteSpace(pin))
            {
                TxtFirstSetupError.Text = "⚠️ Escribe un PIN o contraseña (ej. 6 dígitos o letras) o pulsa abajo 'No me gustaría usar contraseña'.";
                TxtFirstSetupError.Visibility = Visibility.Visible;
                PwdFirstSetupPin.Focus();
                return;
            }

            string mode = "SmartSession";
            if (CmbFirstSetupLockMode.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
            {
                mode = tag;
            }

            string question = TxtFirstSetupQuestion.Text.Trim();
            string answer = TxtFirstSetupAnswer.Text.Trim();

            string recoveryCode = PasswordManager.ConfigureMasterPassword(pin, mode, question, answer);

            MessageBox.Show(
                this,
                $"¡Tu PIN/contraseña ha quedado activado con éxito!\n\n" +
                $"• Código de Recuperación de Emergencia: {recoveryCode}\n" +
                $"(Guárdalo o recuérdalo junto con tu respuesta secreta por si algún día olvidas tu PIN; así podrás recuperar el acceso sin perder tus contraseñas guardadas).",
                "Protección Activada — Lex Junior",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            await CompleteOverlayUnlockAsync();
            ShowToast("🔒 Protección con PIN activada. Puedes cambiar tus opciones cuando quieras en el botón 🔑.");
        }
        catch (Exception ex)
        {
            CrashLogger.Log("BtnFirstSetupSavePin_Click", ex);
            TxtFirstSetupError.Text = $"⚠️ No se pudo guardar la configuración de PIN: {ex.Message}";
            TxtFirstSetupError.Visibility = Visibility.Visible;
        }
    }

    private async void BtnFirstSetupSkipNoPassword_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SettingsManager.Current.BrowserLockMode = "None";
            SettingsManager.Current.HasCompletedInitialSecuritySetup = true;
            try { File.WriteAllText(SettingsManager.SecuritySetupMarkerPath, "1"); } catch { }
            SettingsManager.Save();

            await CompleteOverlayUnlockAsync();
            ShowToast("🔓 Configurado sin contraseña al abrir. Puedes activarla cuando quieras desde el botón 🔑.");
        }
        catch (Exception ex)
        {
            CrashLogger.Log("BtnFirstSetupSkipNoPassword_Click", ex);
            ShowToast("⚠️ Ocurrió un error al finalizar la configuración inicial.");
        }
    }

    private void ShowOverlayPinFailure()
    {
        TimeSpan wait = PasswordManager.GetPinLockoutRemaining();
        TxtOverlayPinError.Text = wait > TimeSpan.Zero
            ? $"⏳ Demasiados intentos. Espera {PasswordManager.FormatLockoutWait(wait)} para volver a intentar."
            : "❌ PIN o contraseña incorrecta. Inténtalo de nuevo o entra como Invitado.";
        TxtOverlayPinError.Visibility = Visibility.Visible;
        PwdOverlayPinInput.SelectAll();
        _ = WindowInputFocusHelper.FocusInputControl(this, PwdOverlayPinInput, activateWindow: false);
    }

    private void EnsureActiveLockOverlayInputFocus()
    {
        if (BrowserLockOverlay == null || BrowserLockOverlay.Visibility != Visibility.Visible)
            return;

        if (WindowInputFocusHelper.ShouldRedirectFocusToOverlayPin(
            isWindowClosing: _isWindowClosing,
            isOverlayVisible: true,
            isPinPanelVisible: LockOverlayPinPanel.Visibility == Visibility.Visible,
            isPinPanelKeyboardFocusWithin: LockOverlayPinPanel.IsKeyboardFocusWithin,
            isPinInputKeyboardFocused: PwdOverlayPinInput.IsKeyboardFocused))
        {
            WindowInputFocusHelper.ScheduleInputFocus(this, PwdOverlayPinInput);
        }
        else if (WindowInputFocusHelper.ShouldRedirectFocusToOverlayPin(
            isWindowClosing: _isWindowClosing,
            isOverlayVisible: true,
            isPinPanelVisible: LockOverlayFirstTimeSetupPanel.Visibility == Visibility.Visible,
            isPinPanelKeyboardFocusWithin: LockOverlayFirstTimeSetupPanel.IsKeyboardFocusWithin,
            isPinInputKeyboardFocused: PwdFirstSetupPin.IsKeyboardFocused))
        {
            WindowInputFocusHelper.ScheduleInputFocus(this, PwdFirstSetupPin);
        }
    }

    private void ShowBrowserLockOverlay()
    {
        var s = SettingsManager.Current;
        TxtLockOverlayModeSubtitle.Text = s.BrowserLockMode == "SmartSession"
            ? "Modo Inteligente activo (Sesión de Windows nueva o reanudada)"
            : "Protección siempre activa al abrir el navegador";

        LockOverlayFirstTimeSetupPanel.Visibility = Visibility.Collapsed;
        LockOverlayRecoveryPanel.Visibility = Visibility.Collapsed;
        LockOverlayPinPanel.Visibility = Visibility.Visible;
        TxtOverlayPinError.Visibility = Visibility.Collapsed;
        PwdOverlayPinInput.Password = string.Empty;
        _lastRejectedOverlayCandidate = null;
        SetLockOverlayVisible(true);

        if (PasswordManager.IsPinLockedOut)
        {
            ShowOverlayPinFailure();
        }

        WindowInputFocusHelper.ScheduleInputFocus(this, PwdOverlayPinInput);
    }

    private async Task CompleteOverlayUnlockAsync()
    {
        try
        {
            _lastRejectedOverlayCandidate = null;
            PasswordManager.MarkSessionUnlocked();
            _ = Task.Run(() => { try { _ = PasswordManager.Store.GetTotalCount(); } catch { } });
            _isGuestSession = false;
            SetLockOverlayVisible(false);

            await EnsurePrivacyOnboardingCompletedBeforeTabsAsync();
            ReleaseFaviconGateAndRefreshBookmarks();
            ApplySettings();

            if (Tabs.Count == 0)
            {
                if (_startInIncognito)
                {
                    string? incUrl = _initialUrl;
                    _initialUrl = null;
                    await AddNewTabAsync(incUrl, isIncognito: true, bypassLockCheck: true);
                }
                else
                {
                    await RestoreOrInitializeSessionTabsAsync();
                }
            }

            StartPostOnboardingBackgroundTasks();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Unlock] Error en CompleteOverlayUnlockAsync: {ex.Message}");
        }
    }

    private async void PwdOverlayPinInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isVerifyingOverlayPin) return;
        TxtOverlayPinError.Visibility = Visibility.Collapsed;
        string current = PwdOverlayPinInput.Password;
        int expectedLen = SettingsManager.Current.MasterPasswordLength;

        if (expectedLen > 0 && current.Length == expectedLen)
        {
            if (PasswordManager.IsPinLockedOut)
            {
                ShowOverlayPinFailure();
                return;
            }

            if (current == _lastRejectedOverlayCandidate)
                return;

            _isVerifyingOverlayPin = true;
            try
            {
                if (await PasswordManager.VerifyMasterPasswordAsync(current))
                {
                    await CompleteOverlayUnlockAsync();
                }
                else
                {
                    _lastRejectedOverlayCandidate = current;
                    ShowOverlayPinFailure();
                }
            }
            finally
            {
                _isVerifyingOverlayPin = false;
            }
        }
    }

    private void PwdOverlayPinInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            BtnOverlayUnlock_Click(sender, e);
        }
    }

    private async void BtnOverlayUnlock_Click(object sender, RoutedEventArgs e)
    {
        if (_isVerifyingOverlayPin) return;
        string candidate = PwdOverlayPinInput.Password;

        if (PasswordManager.IsPinLockedOut)
        {
            ShowOverlayPinFailure();
            return;
        }

        if (candidate == _lastRejectedOverlayCandidate)
        {
            ShowOverlayPinFailure();
            return;
        }

        _isVerifyingOverlayPin = true;
        try
        {
            if (await PasswordManager.VerifyMasterPasswordAsync(candidate))
            {
                await CompleteOverlayUnlockAsync();
            }
            else
            {
                _lastRejectedOverlayCandidate = candidate;
                ShowOverlayPinFailure();
            }
        }
        finally
        {
            _isVerifyingOverlayPin = false;
        }
    }

    private async void BtnEnterGuestMode_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await EnterGuestModeAsync();
        }
        catch (Exception ex)
        {
            CrashLogger.Log("BtnEnterGuestMode_Click", ex);
            ShowToast("⚠️ No se pudo abrir el Modo Invitado.");
        }
    }

    public async Task EnterGuestModeAsync()
    {
        string? launchUrl = !string.IsNullOrWhiteSpace(_initialUrl) ? _initialUrl : null;
        _initialUrl = null;

        // Si esta ventana ya es la ventana dedicada de Invitado, simplemente asegurar que tenga una pestaña activa
        if (_isGuestSession)
        {
            if (Tabs.Count == 0 || !string.IsNullOrWhiteSpace(launchUrl))
            {
                await AddNewTabAsync(launchUrl, isIncognito: true, bypassLockCheck: true);
            }
            return;
        }

        // Auditoría LexShield Parte 2 (Sección 9): Abrir el Modo Invitado en una ventana MainWindow dedicada
        // sin mutar ni vaciar la ventana del propietario.
        var existingGuestWin = Application.Current?.Windows.OfType<MainWindow>()
            .FirstOrDefault(w => w != this && w._isGuestSession && w.IsLoaded);

        if (existingGuestWin != null)
        {
            if (existingGuestWin.WindowState == WindowState.Minimized)
                existingGuestWin.WindowState = WindowState.Normal;
            existingGuestWin.Activate();
            existingGuestWin.Focus();
            if (!string.IsNullOrWhiteSpace(launchUrl))
            {
                await existingGuestWin.AddNewTabAsync(launchUrl, isIncognito: true, bypassLockCheck: true);
            }
            return;
        }

        var guestWin = new MainWindow(initialUrl: launchUrl, initialTab: null, startInIncognito: true, startInGuest: true);
        guestWin.Show();
        guestWin.Activate();
        guestWin.Focus();
    }

    private async void BtnUnlockFromGuest_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await UnlockFromGuestToOwnerAsync();
        }
        catch (Exception ex)
        {
            CrashLogger.Log("BtnUnlockFromGuest_Click", ex);
        }
    }

    private void DisposeGuestTabsAndRestoreStashedOwnerTabs()
    {
        foreach (var t in Tabs.ToList())
        {
            t.IsDisposed = true;
            try { t.WebView?.CoreWebView2?.Stop(); } catch { }
            if (t.WebView != null && BrowserContainer.Children.Contains(t.WebView))
            {
                BrowserContainer.Children.Remove(t.WebView);
            }
            try { t.WebView?.Dispose(); } catch { }
        }
        Tabs.Clear();
        _activeTab = null;

        if (_stashedOwnerTabs.Count > 0)
        {
            foreach (var ownerTab in _stashedOwnerTabs)
            {
                if (!ownerTab.IsDisposed)
                {
                    Tabs.Add(ownerTab);
                    if (ownerTab.WebView != null && !BrowserContainer.Children.Contains(ownerTab.WebView))
                    {
                        ownerTab.WebView.Visibility = Visibility.Collapsed;
                        BrowserContainer.Children.Add(ownerTab.WebView);
                    }
                }
            }
            var target = (_stashedOwnerActiveTab != null && Tabs.Contains(_stashedOwnerActiveTab))
                ? _stashedOwnerActiveTab
                : Tabs.FirstOrDefault();
            _stashedOwnerTabs.Clear();
            _stashedOwnerActiveTab = null;

            if (target != null)
            {
                SelectTab(target, force: true);
            }
        }
    }

    private async Task<MainWindow?> UnlockFromGuestToOwnerAsync(string? promptReason = null)
    {
        string dialogMessage = string.IsNullOrWhiteSpace(promptReason)
            ? "Ingresa tu PIN de propietario para salir del Modo Invitado y volver a tu cuenta personal"
            : promptReason;

        WindowInputFocusHelper.ReclaimWin32KeyboardFocus(this);
        var pinDialog = new PinPromptDialog(dialogMessage) { Owner = this };
        if (pinDialog.ShowDialog() == true)
        {
            PasswordManager.MarkSessionUnlocked();

            var ownerWin = Application.Current?.Windows.OfType<MainWindow>()
                .FirstOrDefault(w => w != this && !w._isGuestSession);

            if (ownerWin != null)
            {
                if (ownerWin.IsLocked)
                {
                    await ownerWin.CompleteOverlayUnlockAsync();
                }
                if (ownerWin.WindowState == WindowState.Minimized)
                {
                    ownerWin.WindowState = WindowState.Normal;
                }
                ownerWin.Activate();
                ownerWin.Focus();
                ownerWin.ShowToast("🔓 Sesión de propietario desbloqueada.");
                Close();
                return ownerWin;
            }

            if (_stashedOwnerTabs.Count > 0)
            {
                _isGuestSession = false;
                ApplySettings();
                DisposeGuestTabsAndRestoreStashedOwnerTabs();
                if (Tabs.Count == 0)
                {
                    await RestoreOrInitializeSessionTabsAsync();
                }
                ShowToast("🔓 Sesión de propietario desbloqueada: tus pestañas, marcadores y contraseñas han sido restaurados.");
                return this;
            }

            var newOwnerWin = new MainWindow();
            if (Application.Current != null)
            {
                Application.Current.MainWindow = newOwnerWin;
            }
            newOwnerWin.Show();
            newOwnerWin.Activate();
            newOwnerWin.Focus();
            Close();
            return newOwnerWin;
        }
        return null;
    }

    private async Task ExecuteWithOwnerUnlockAsync(string reason, Func<MainWindow, Task> pendingAction)
    {
        try
        {
            MainWindow? targetWindow = await UnlockFromGuestToOwnerAsync(reason);
            if (targetWindow == null || targetWindow._isWindowClosing)
                return;

            await RunAfterOwnerWindowReadyAsync(targetWindow, () => pendingAction(targetWindow));
        }
        catch (Exception ex)
        {
            CrashLogger.Log("ExecuteWithOwnerUnlockAsync", ex, reason);
        }
    }

    private static Task RunAfterOwnerWindowReadyAsync(MainWindow targetWindow, Func<Task> action)
    {
        if (targetWindow.IsLoaded)
        {
            return targetWindow.Dispatcher.InvokeAsync(async () =>
            {
                try { await action(); }
                catch (Exception ex) { CrashLogger.Log("RunAfterOwnerWindowReadyAsync", ex); }
            }, DispatcherPriority.ApplicationIdle).Task.Unwrap();
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RoutedEventHandler? onLoaded = null;
        onLoaded = async (_, _) =>
        {
            targetWindow.Loaded -= onLoaded;
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                CrashLogger.Log("RunAfterOwnerWindowReadyAsync.Loaded", ex);
                tcs.TrySetException(ex);
            }
        };
        targetWindow.Loaded += onLoaded;
        return tcs.Task;
    }

    private void BtnOverlayShowRecovery_Click(object sender, RoutedEventArgs e)
    {
        var s = SettingsManager.Current;
        TxtOverlayRecoveryQuestion.Text = string.IsNullOrWhiteSpace(s.SecurityQuestion)
            ? "Ingresa tu Código de Recuperación de Emergencia (ej. LEX-XXXX-XXXX) para conservar tus contraseñas:"
            : $"Pregunta secreta: \"{s.SecurityQuestion}\" (o ingresa tu Código de Recuperación {s.RecoveryCodeHint}):";

        TxtOverlayRecoveryError.Visibility = Visibility.Collapsed;
        TxtOverlayRecoveryAnswer.Text = string.Empty;
        PwdOverlayNewPin.Password = string.Empty;
        LockOverlayPinPanel.Visibility = Visibility.Collapsed;
        LockOverlayRecoveryPanel.Visibility = Visibility.Visible;
        WindowInputFocusHelper.ScheduleInputFocus(this, TxtOverlayRecoveryAnswer, activateWindow: false);
    }

    private void BtnOverlayBackToPin_Click(object sender, RoutedEventArgs e)
    {
        LockOverlayRecoveryPanel.Visibility = Visibility.Collapsed;
        LockOverlayPinPanel.Visibility = Visibility.Visible;
        WindowInputFocusHelper.ScheduleInputFocus(this, PwdOverlayPinInput, activateWindow: false);
    }

    private async void BtnOverlayApplyRecovery_Click(object sender, RoutedEventArgs e)
    {
        if (_isVerifyingOverlayPin) return;
        string answer = TxtOverlayRecoveryAnswer.Text;
        string newPin = PwdOverlayNewPin.Password;

        _isVerifyingOverlayPin = true;
        try
        {
            var result = await PasswordManager.TryRecoverAndResetPinAsync(answer, newPin);
            if (!result.Success || string.IsNullOrEmpty(result.NewRecoveryCode))
            {
                TxtOverlayRecoveryError.Text = result.ErrorMessage;
                TxtOverlayRecoveryError.Visibility = Visibility.Visible;
                return;
            }

            _lastRejectedOverlayCandidate = null;
            MessageBox.Show(
                this,
                PasswordManager.BuildPinRecoveredMessage(result.NewRecoveryCode),
                "Acceso Recuperado — Lex Junior",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            await CompleteOverlayUnlockAsync();
            ShowToast("✅ ¡PIN actualizado y nuevo código de recuperación generado!");
        }
        catch (Exception ex)
        {
            CrashLogger.Log("BtnOverlayApplyRecovery_Click", ex);
        }
        finally
        {
            _isVerifyingOverlayPin = false;
        }
    }

    private async void BtnOverlayEmergencyReset_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var confirm = MessageBox.Show(
                this,
                "⚠️ CONFIRMACIÓN DE RESTABLECIMIENTO DE EMERGENCIA\n\n" +
                "¿Qué ocurrirá ahora mismo?\n" +
                "• SE ELIMINÁN: Únicamente las contraseñas guardadas en la bóveda (por seguridad para que nadie ajeno vea tus cuentas).\n" +
                "• SE CONSERVARÁN INTACTOS: Tus marcadores, páginas ancladas, historial, descargas y configuración del navegador.\n" +
                "• El bloqueo por PIN se desactivará para que puedas usar tu navegador.\n\n" +
                "¿Deseas continuar?",
                "Restablecer acceso — Lex Junior",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm == MessageBoxResult.Yes)
            {
                PasswordManager.EmergencyResetLockAndClearVault();
                await CompleteOverlayUnlockAsync();
                ShowToast("🔓 Acceso restablecido (se vació solo la bóveda de contraseñas; tus marcadores y ajustes siguen intactos).");
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("BtnOverlayEmergencyReset_Click", ex);
            ShowToast("⚠️ Ocurrió un error al restablecer el acceso.");
        }
    }

    internal static string? WriteShieldLogExport(string content, string? preferredAppDir = null)
    {
        var candidateBaseDirs = new System.Collections.Generic.List<string>();
        if (!string.IsNullOrWhiteSpace(preferredAppDir))
        {
            candidateBaseDirs.Add(preferredAppDir);
        }
        else
        {
            string? processDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(processDir))
                candidateBaseDirs.Add(processDir);
            if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
                candidateBaseDirs.Add(AppContext.BaseDirectory);

            string localAppDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LexBrowser");
            if (!string.IsNullOrWhiteSpace(localAppDataDir))
                candidateBaseDirs.Add(localAppDataDir);
        }

        foreach (string baseDir in candidateBaseDirs)
        {
            try
            {
                string logsDir = Path.Combine(baseDir, "Logs");
                Directory.CreateDirectory(logsDir);
                string logPath = Path.Combine(logsDir, "LexJunior_ShieldLog.txt");
                File.WriteAllText(logPath, content, new System.Text.UTF8Encoding(false));
                return logPath;
            }
            catch { }
        }

        return null;
    }
}
