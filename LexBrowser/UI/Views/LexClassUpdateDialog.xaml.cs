using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LexBrowser.Core;

namespace LexBrowser.UI.Views;

public enum LexClassUpdateDialogMode
{
    UpdatesAvailable,
    UpToDate,
    OfflineOrError
}

public partial class LexClassUpdateDialog : Window
{
    private readonly LexClassUpdateDialogMode _mode;
    private readonly List<LexClassPendingWorldInfo> _pendingWorlds;
    private readonly List<(LexClassPendingWorldInfo Info, CheckBox Box)> _worldChecks = new();
    private readonly Func<string, IProgress<(int Percent, string Stage)>?, Task<(bool Ok, string Message)>> _installWorldAsync;
    private bool _isBusy;
    private bool _completedUpdate;

    public bool WorldsUpdated { get; private set; }

    public LexClassUpdateDialog(
        LexClassUpdateDialogMode mode,
        IReadOnlyList<LexClassPendingWorldInfo>? pendingWorlds = null,
        string? customMessage = null,
        Func<string, IProgress<(int Percent, string Stage)>?, Task<(bool Ok, string Message)>>? installOverride = null)
    {
        _mode = mode;
        _pendingWorlds = pendingWorlds?.ToList() ?? new List<LexClassPendingWorldInfo>();
        _installWorldAsync = installOverride ?? ((id, prog) => LexClassStudioService.InstallOrUpdateWorldAsync(id, prog));

        InitializeComponent();
        UpdateThemeStyles(SettingsManager.Current?.Theme);
        ConfigureView(customMessage);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_isBusy)
            {
                e.Handled = true;
                DialogResult = WorldsUpdated;
                Close();
            }
        };
    }

    public void UpdateThemeStyles(string? theme = null)
        => BrowserThemeManager.ApplyThemeToWindow(this, theme);

    private void ConfigureView(string? customMessage)
    {
        string displayVer = LexClassStudioService.GetEffectiveDisplayVersion();

        if (_mode == LexClassUpdateDialogMode.UpdatesAvailable && _pendingWorlds.Count > 0)
        {
            int updates = _pendingWorlds.Count(w => w.IsUpdate);
            int downloads = _pendingWorlds.Count - updates;
            string highestVer = _pendingWorlds
                .Select(w => w.RemoteVersion)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? displayVer;

            TxtHeadline.Text = _pendingWorlds.Count == 1
                ? $"¡Actualización lista para {FormatWorldDisplayName(_pendingWorlds[0].Id)}!"
                : $"¡{_pendingWorlds.Count} paquetes listos para Lex Class!";
            TxtSubtitle.Text = "Se descargará únicamente el contenido de estudio (sin reinstalar el navegador).";
            TxtStatusBadge.Text = $"v{displayVer} ➔ v{highestVer}";
            TxtIntegrityFoot.Text = "🔒 Paquete verificado con SHA-256 · Se guarda offline";

            WorldsScroll.Visibility = Visibility.Visible;
            PopulatePendingCards();

            BtnLater.Visibility = Visibility.Visible;
            BtnLater.Content = "Más tarde";
            BtnPrimaryAction.Content = updates > 0 && downloads == 0
                ? "🔄 Actualizar ahora"
                : (updates == 0 && downloads > 0 ? "⬇ Descargar e instalar" : "🔄 Instalar actualizaciones");
            BtnPrimaryAction.IsEnabled = true;
        }
        else if (_mode == LexClassUpdateDialogMode.UpToDate)
        {
            TxtHeadline.Text = "✅ Tu academia ya está al día";
            TxtSubtitle.Text = string.IsNullOrWhiteSpace(customMessage)
                ? $"Todos tus mundos de Lex Junior Class están sincronizados en su versión más reciente (v{displayVer})."
                : customMessage;
            TxtStatusBadge.Text = $"Al día · v{displayVer}";
            TxtStatusBadge.SetResourceReference(TextBlock.ForegroundProperty, "PanelSuccessBadgeFg");
            BadgeStatusPill.SetResourceReference(Border.BackgroundProperty, "PanelSuccessBadgeBg");
            BadgeStatusPill.SetResourceReference(Border.BorderBrushProperty, "PanelSuccessFg");

            WorldsScroll.Visibility = Visibility.Collapsed;
            BtnLater.Visibility = Visibility.Collapsed;
            BtnPrimaryAction.Content = "✓ Entendido";
        }
        else
        {
            TxtHeadline.Text = "📡 Modo local 100 % offline";
            TxtSubtitle.Text = string.IsNullOrWhiteSpace(customMessage)
                ? "No se encontró una versión más nueva publicada o estás sin conexión a internet. Todo tu contenido instalado sigue funcionando sin conexión."
                : customMessage;
            TxtStatusBadge.Text = "Offline local";
            TxtStatusBadge.SetResourceReference(TextBlock.ForegroundProperty, "PanelWarningBadgeFg");
            BadgeStatusPill.SetResourceReference(Border.BackgroundProperty, "PanelWarningBadgeBg");
            BadgeStatusPill.SetResourceReference(Border.BorderBrushProperty, "PanelWarningFg");

            WorldsScroll.Visibility = Visibility.Collapsed;
            BtnLater.Visibility = Visibility.Collapsed;
            BtnPrimaryAction.Content = "✓ Entendido";
        }
    }

    private void PopulatePendingCards()
    {
        WorldsContainer.Children.Clear();
        _worldChecks.Clear();

        foreach (var item in _pendingWorlds)
        {
            var card = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            card.SetResourceReference(Border.BackgroundProperty, "PanelCardInsetBg");
            card.SetResourceReference(Border.BorderBrushProperty, "PanelBorder");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                IsChecked = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 11, 0),
                Cursor = Cursors.Hand
            };
            if (TryFindResource("LexThemedCheckBox") is Style chkStyle)
            {
                cb.Style = chkStyle;
            }
            cb.Checked += (_, _) => UpdateInstallButtonEnabled();
            cb.Unchecked += (_, _) => UpdateInstallButtonEnabled();
            Grid.SetColumn(cb, 0);
            grid.Children.Add(cb);
            _worldChecks.Add((item, cb));

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            var titleBlock = new TextBlock
            {
                Text = $"{FormatWorldEmoji(item.Id)} {FormatWorldDisplayName(item.Id)}",
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "PanelTextStrong");
            titleRow.Children.Add(titleBlock);

            string verText = !string.IsNullOrWhiteSpace(item.LocalVersion)
                ? $"v{item.LocalVersion} ➔ v{item.RemoteVersion}"
                : $"v{item.RemoteVersion}";
            var verBadgeText = new TextBlock
            {
                Text = verText,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold
            };
            verBadgeText.SetResourceReference(TextBlock.ForegroundProperty, item.IsUpdate ? "PanelMissingBadgeFg" : "PanelInfoPillFg");
            var verBadge = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = verBadgeText
            };
            verBadge.SetResourceReference(Border.BackgroundProperty, item.IsUpdate ? "PanelMissingBadgeBg" : "PanelInfoPillBg");
            verBadge.SetResourceReference(Border.BorderBrushProperty, item.IsUpdate ? "PanelMissingCardBorder" : "PanelInfoPillBorder");
            titleRow.Children.Add(verBadge);
            textStack.Children.Add(titleRow);

            if (!string.IsNullOrWhiteSpace(item.Note))
            {
                var noteBlock = new TextBlock
                {
                    Text = item.Note,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                noteBlock.SetResourceReference(TextBlock.ForegroundProperty, "PanelTextBody");
                textStack.Children.Add(noteBlock);
            }

            Grid.SetColumn(textStack, 1);
            grid.Children.Add(textStack);

            if (!string.IsNullOrWhiteSpace(item.SizeLabel))
            {
                var sizeTxt = new TextBlock
                {
                    Text = item.SizeLabel,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                sizeTxt.SetResourceReference(TextBlock.ForegroundProperty, "PanelTextMuted");
                Grid.SetColumn(sizeTxt, 2);
                grid.Children.Add(sizeTxt);
            }

            card.Child = grid;
            WorldsContainer.Children.Add(card);
        }
    }

    private void UpdateInstallButtonEnabled()
    {
        if (_isBusy || _completedUpdate || _mode != LexClassUpdateDialogMode.UpdatesAvailable)
            return;
        BtnPrimaryAction.IsEnabled = _worldChecks.Any(x => x.Box.IsChecked == true);
    }

    private async void BtnPrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        if (_mode != LexClassUpdateDialogMode.UpdatesAvailable || _completedUpdate)
        {
            DialogResult = WorldsUpdated;
            Close();
            return;
        }

        var selected = _worldChecks.Where(x => x.Box.IsChecked == true).Select(x => x.Info).ToList();
        if (selected.Count == 0) return;

        _isBusy = true;
        BtnPrimaryAction.IsEnabled = false;
        BtnLater.IsEnabled = false;
        BtnClose.IsEnabled = false;
        foreach (var (_, box) in _worldChecks) box.IsEnabled = false;

        ProgressPanel.Visibility = Visibility.Visible;
        BarProgress.SetResourceReference(ProgressBar.ForegroundProperty, "PanelAccentBg");
        BarProgress.Value = 0;
        TxtProgressPercent.Text = "0%";
        TxtProgressStage.Text = "Conectando con GitHub Releases...";

        int total = selected.Count;
        string? lastError = null;
        int succeeded = 0;

        for (int i = 0; i < total; i++)
        {
            var world = selected[i];
            string displayName = FormatWorldDisplayName(world.Id);
            var progress = new Progress<(int Percent, string Stage)>(report =>
            {
                int overall = Math.Clamp((int)Math.Round(((i * 100.0) + report.Percent) / total), 0, 100);
                BarProgress.Value = overall;
                TxtProgressPercent.Text = $"{overall}%";
                TxtProgressStage.Text = string.IsNullOrWhiteSpace(report.Stage)
                    ? $"Actualizando {displayName}..."
                    : $"{displayName}: {report.Stage}";
            });

            var (ok, message) = await _installWorldAsync(world.Id, progress);
            if (ok)
            {
                succeeded++;
                WorldsUpdated = true;
            }
            else
            {
                lastError = message;
                break;
            }
        }

        _isBusy = false;
        BtnClose.IsEnabled = true;

        if (lastError == null && succeeded == total)
        {
            _completedUpdate = true;
            BarProgress.Value = 100;
            BarProgress.SetResourceReference(ProgressBar.ForegroundProperty, "PanelSuccessFg");
            TxtProgressPercent.Text = "100%";
            TxtProgressPercent.SetResourceReference(TextBlock.ForegroundProperty, "PanelSuccessFg");
            TxtProgressStage.Text = "✅ Paquete verificado con SHA-256 e instalado offline.";

            string newVer = LexClassStudioService.GetEffectiveDisplayVersion();
            TxtHeadline.Text = "🎉 ¡Lex Junior Class actualizado!";
            TxtSubtitle.Text = $"Tu academia ya tiene lo último en modo 100 % local (v{newVer}). Pulsa Continuar para aplicar los cambios.";
            TxtStatusBadge.Text = $"Listo · v{newVer}";
            TxtStatusBadge.SetResourceReference(TextBlock.ForegroundProperty, "PanelSuccessBadgeFg");
            BadgeStatusPill.SetResourceReference(Border.BackgroundProperty, "PanelSuccessBadgeBg");
            BadgeStatusPill.SetResourceReference(Border.BorderBrushProperty, "PanelSuccessFg");

            BtnLater.Visibility = Visibility.Collapsed;
            BtnPrimaryAction.Content = "✨ Continuar";
            BtnPrimaryAction.IsEnabled = true;
        }
        else
        {
            BarProgress.SetResourceReference(ProgressBar.ForegroundProperty, "PanelDangerFg");
            TxtProgressPercent.Text = "Error";
            TxtProgressPercent.SetResourceReference(TextBlock.ForegroundProperty, "PanelDangerFg");
            TxtProgressStage.Text = $"⚠️ {lastError ?? "No se pudo completar la actualización."}";

            foreach (var (_, box) in _worldChecks) box.IsEnabled = true;
            BtnLater.IsEnabled = true;
            BtnPrimaryAction.Content = "↻ Reintentar";
            BtnPrimaryAction.IsEnabled = true;
        }
    }

    internal static string FormatWorldDisplayName(string worldId) => worldId?.Trim().ToLowerInvariant() switch
    {
        "matematicas" => "Matemáticas",
        "idiomas" => "Idiomas (Inglés + LexBook)",
        "chino" => "Chino Mandarín",
        "quechua" => "Quechua",
        "ciencias_naturales" or "ciencias-naturales" => "Ciencias Naturales",
        "ciencias_sociales" or "ciencias-sociales" => "Ciencias Sociales",
        "comunicacion" => "Comunicación",
        "programacion" => "Programación",
        _ => string.IsNullOrWhiteSpace(worldId) ? "Mundo" : char.ToUpperInvariant(worldId[0]) + worldId[1..]
    };

    private static string FormatWorldEmoji(string worldId) => worldId?.Trim().ToLowerInvariant() switch
    {
        "matematicas" => "🪐",
        "idiomas" => "🌍",
        "comunicacion" => "📝",
        "programacion" => "💻",
        _ => "✨"
    };

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        DialogResult = WorldsUpdated;
        Close();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }
}
