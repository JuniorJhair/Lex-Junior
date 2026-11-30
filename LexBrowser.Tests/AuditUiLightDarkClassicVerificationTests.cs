using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LexBrowser.Core;
using LexBrowser.UI.Views;
using Xunit;

namespace LexBrowser.Tests;

[Collection("SettingsCollection")]
public sealed class AuditUiLightDarkClassicVerificationTests : IDisposable
{
    private readonly string _tempDir;

    public AuditUiLightDarkClassicVerificationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"lex_ui_verify_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        TestSettingsIsolation.ResetToIsolatedDefault();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private static double RelativeLuminance(Color c)
        => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    private static BitmapSource RenderVisualBitmap(Window win, FrameworkElement root, int width, int height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (win.Background != null && win.Background != Brushes.Transparent)
            {
                dc.DrawRectangle(win.Background, null, new Rect(0, 0, width, height));
            }
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        return rtb;
    }

    private static BitmapSource RenderElementBitmap(FrameworkElement root, Brush? backdrop, int width, int height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (backdrop != null && backdrop != Brushes.Transparent)
            {
                dc.DrawRectangle(backdrop, null, new Rect(0, 0, width, height));
            }
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        return rtb;
    }

    private static void SavePreview(string? previewDir, string fileName, BitmapSource bmp)
    {
        if (string.IsNullOrWhiteSpace(previewDir)) return;
        Directory.CreateDirectory(previewDir);
        string pngPath = Path.Combine(previewDir, fileName);
        using var fs = File.Create(pngPath);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        enc.Save(fs);
    }

    private static double ContrastRatio(Color a, Color b)
    {
        static double Linear(byte ch)
        {
            double s = ch / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        static double Lum(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        double l1 = Lum(a), l2 = Lum(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static Color SamplePixel(BitmapSource bmp, int x, int y)
    {
        var pixels = new byte[4];
        bmp.CopyPixels(new Int32Rect(x, y, 1, 1), pixels, 4, 0);
        return Color.FromArgb(pixels[3], pixels[2], pixels[1], pixels[0]);
    }

    [Fact]
    public void InstallerService_SameVersionDifferentHash_RequiresBinaryReplacement()
    {
        string builtExe = Path.Combine(
            Path.GetDirectoryName(typeof(InstallerService).Assembly.Location) ?? AppContext.BaseDirectory,
            "LexBrowser.exe");
        if (!File.Exists(builtExe))
            return;

        string sameBuild = Path.Combine(_tempDir, "same_LexBrowser.exe");
        File.Copy(builtExe, sameBuild, overwrite: true);

        var sameState = InstallerService.InspectBrowserPrerequisites(builtExe, sameBuild);
        Assert.True(sameState.BrowserInstalled);
        Assert.True(sameState.BrowserSameOrNewerVersion);
        Assert.False(sameState.BinaryNeedsReplacement);

        string diffBuild = Path.Combine(_tempDir, "old_LexBrowser.exe");
        byte[] bytes = File.ReadAllBytes(builtExe);
        Array.Resize(ref bytes, bytes.Length + 4);
        bytes[^4] = 0x4C;
        bytes[^3] = 0x45;
        bytes[^2] = 0x58;
        bytes[^1] = 0x21;
        File.WriteAllBytes(diffBuild, bytes);

        var diffState = InstallerService.InspectBrowserPrerequisites(builtExe, diffBuild);
        Assert.True(diffState.BrowserInstalled);
        Assert.False(diffState.BrowserSameOrNewerVersion);
        Assert.True(diffState.BinaryNeedsReplacement);
        Assert.Contains("nueva compilación", diffState.SummaryLine, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DownloadEntry_And_HistoryEntry_ExposeDateTimesDayGroupAndLiveMissingFlags()
    {
        string existingFile = Path.Combine(_tempDir, "manual.pdf");
        File.WriteAllBytes(existingFile, new byte[] { 0x25, 0x50, 0x44, 0x46 });

        string missingFile = Path.Combine(_tempDir, "ChromeSetup.exe");
        string storePath = Path.Combine(_tempDir, "downloads.json");
        var store = new DownloadStore(storePath);

        var okEntry = store.RegisterDownload("manual.pdf", existingFile, "https://example.org/manual.pdf", 2048, "Completado");
        var goneEntry = store.RegisterDownload("ChromeSetup.exe", missingFile, "https://dl.google.com/ChromeSetup.exe", 12_400_000, "Completado");

        var fetched = store.GetEntries();
        Assert.Equal(2, fetched.Count);

        var fetchedOk = fetched.Single(e => e.Id == okEntry.Id);
        var fetchedGone = fetched.Single(e => e.Id == goneEntry.Id);

        Assert.False(fetchedOk.IsFileMissing);
        Assert.True(fetchedOk.CanOpen);
        Assert.True(fetchedOk.CanShowInFolder);

        Assert.True(fetchedGone.IsFileMissing);
        Assert.False(fetchedGone.CanOpen);
        Assert.False(fetchedGone.CanShowInFolder);
        Assert.True(fetchedGone.HasSourceUrl);
        Assert.Contains("Eliminado", fetchedGone.StatusDisplay, StringComparison.Ordinal);
        Assert.Matches(@"\d{2}/\d{2}/\d{4} \d{2}:\d{2}", fetchedGone.DisplayDateTime);
        Assert.Contains("Hoy —", fetchedGone.DayGroupHeader, StringComparison.Ordinal);

        File.Delete(existingFile);
        var afterDelete = store.GetEntries().Single(e => e.Id == okEntry.Id);
        Assert.True(afterDelete.IsFileMissing);
        Assert.False(afterDelete.CanOpen);
        Assert.False(afterDelete.CanShowInFolder);

        var hist = new HistoryEntry
        {
            Title = "Correo Gmail",
            Url = "https://mail.google.com/mail/u/0/#inbox",
            Domain = "mail.google.com",
            VisitedAt = new DateTime(2026, 11, 29, 21, 14, 35)
        };
        Assert.Equal("21:14:35", hist.DisplayTime);
        Assert.Equal("29/11/2026", hist.DisplayDate);
        Assert.Equal("29/11/2026 21:14", hist.DisplayDateTime);
        Assert.False(string.IsNullOrWhiteSpace(hist.DayGroupHeader));
    }

    [Fact]
    public void AllSecondaryWindows_And_VisualPixels_AreLightInLightTheme_AndDarkInDarkClassic()
    {
        string? previewDir = Environment.GetEnvironmentVariable("LEX_RENDER_UI_PREVIEWS");
        if (!string.IsNullOrWhiteSpace(previewDir))
            Directory.CreateDirectory(previewDir);

        StaWpfTestHost.Run(() =>
        {
            SettingsManager.Current.Theme = BrowserThemeManager.Light;
            BrowserThemeManager.ApplyTheme(BrowserThemeManager.Light);

            var appRes = Application.Current.Resources;
            foreach (string key in new[] { "PanelPopupBg", "PanelCardBg", "PanelWindowBg", "PanelBookmarkHoverBg", "PanelToolTipBg" })
            {
                var b = Assert.IsType<SolidColorBrush>(appRes[key]);
                Assert.True(RelativeLuminance(b.Color) > 0.75, $"La clave '{key}' en tema Claro quedó oscura: {b.Color}");
            }
            foreach (string key in new[] { "PanelTextStrong", "PanelTextBody", "PanelToolTipFg" })
            {
                var b = Assert.IsType<SolidColorBrush>(appRes[key]);
                Assert.True(RelativeLuminance(b.Color) < 0.35, $"La clave de texto '{key}' en tema Claro quedó clara: {b.Color}");
            }

            var windowsToCheck = new List<(string Name, Func<Window> Factory, int W, int H)>
            {
                ("DownloadsWindow", () => new DownloadsWindow(), 960, 700),
                ("HistoryWindow", () => new HistoryWindow(core: null), 980, 720),
                ("SettingsWindow", () => new SettingsWindow(core: null), 960, 680),
                ("PasswordVaultWindow", () => new PasswordVaultWindow("Vault"), 900, 680),
                ("FloatingPipWindow", () => new FloatingPipWindow(), 600, 360),
                ("PinPromptDialog", () => new PinPromptDialog("Verificar tema claro"), 460, 440),
                ("InstallerWindow_Browser", () => new InstallerWindow(false, false, false), 560, 560),
                ("InstallerWindow_Uninstall", () => new InstallerWindow(true, false, false), 560, 520),
                ("InstallerWindow_LexClass", () => new InstallerWindow(false, true, false), 560, 455),
                ("LexClassUpdateDialog_Updates", () => new LexClassUpdateDialog(
                    LexClassUpdateDialogMode.UpdatesAvailable,
                    new[] { new LexClassPendingWorldInfo("matematicas", "2.8.6", "2.9.0", "Módulo actualizado", "2.0 MB", true) }), 560, 500),
                ("LexClassUpdateDialog_UpToDate", () => new LexClassUpdateDialog(LexClassUpdateDialogMode.UpToDate), 560, 340),
                ("LexClassComingSoonDialog", () => new LexClassComingSoonDialog(), 740, 560),
                ("LexPlayerSetupDialog", () => new LexPlayerSetupDialog(), 520, 400),
                ("ImportWizardWindow", () => new ImportWizardWindow(), 640, 540),
                ("SettingsRecoveryDialog", () => new SettingsRecoveryDialog("Aviso de prueba"), 540, 420),
                ("VersionDowngradeDialog", () => new VersionDowngradeDialog("2.8.6", "2.9.0"), 540, 420),
                ("PrivacyProfileSetupWindow", () => new PrivacyProfileSetupWindow(false, true, true), 780, 600),
                ("HistoryDisablePromptDialog", () => new HistoryDisablePromptDialog(), 500, 360),
                ("PasswordDisablePromptDialog", () => new PasswordDisablePromptDialog(), 500, 360),
                ("UpdatePromptDialog", () => new UpdatePromptDialog(new UpdateReleaseInfo("v2.9.0", new Version(2, 9, 0), "Notas de versión", "https://github.com/JuniorJhair/Lex-Junior/releases/download/v2.9.0/LexJuniorSetup.exe", "https://github.com/JuniorJhair/Lex-Junior/releases/tag/v2.9.0"), _ => { }), 560, 520)
            };

            foreach (var (name, factory, w, h) in windowsToCheck)
            {
                Window win = factory();
                try
                {
                    if (!win.AllowsTransparency)
                    {
                        var bg = Assert.IsType<SolidColorBrush>(win.Background);
                        Assert.True(RelativeLuminance(bg.Color) > 0.85, $"{name} Background quedó oscuro en tema Claro: {bg.Color}");
                    }

                    if (win.Content is FrameworkElement contentRoot)
                    {
                        var bmp = RenderVisualBitmap(win, contentRoot, w, h);
                        SavePreview(previewDir, $"{name}_Light.png", bmp);

                        (int sampleX, int sampleY) = name switch
                        {
                            "FloatingPipWindow" => (w / 2, 18),
                            "InstallerWindow_LexClass" => (180, 125),
                            "LexClassComingSoonDialog" => (w / 2, 118),
                            _ => (w / 2, h - 30)
                        };
                        Color sampled = SamplePixel(bmp, sampleX, sampleY);
                        if (name != "LexClassComingSoonDialog")
                        {
                            Assert.True(RelativeLuminance(sampled) > 0.65,
                                $"{name} pixel renderizado en tema Claro quedó oscuro ({sampled}, lum={RelativeLuminance(sampled):0.00})");
                        }
                    }

                    // Probar cambio en caliente hacia Classic y Dark y comprobar píxel oscuro
                    BrowserThemeManager.ApplyThemeToWindow(win, BrowserThemeManager.Classic);
                    BrowserThemeManager.ApplyThemeToWindow(win, BrowserThemeManager.Dark);
                    if (!win.AllowsTransparency)
                    {
                        var darkBg = Assert.IsType<SolidColorBrush>(win.Background);
                        Assert.True(RelativeLuminance(darkBg.Color) < 0.15, $"{name} Background en Oscuro no volvió a oscuro: {darkBg.Color}");
                    }
                    else if (win.Content is FrameworkElement darkRoot)
                    {
                        var darkBmp = RenderVisualBitmap(win, darkRoot, w, h);
                        (int darkX, int darkY) = name == "InstallerWindow_LexClass" ? (180, 125) : (w / 2, h - 30);
                        Color sampledDark = SamplePixel(darkBmp, darkX, darkY);
                        Assert.True(RelativeLuminance(sampledDark) < 0.25, $"{name} pixel en Oscuro quedó claro ({sampledDark})");
                    }
                }
                finally
                {
                    win.Close();
                }
            }
        });
    }

    [Fact]
    public void BrowserThemeManager_ClassicDarkLight_HaveDistinctExpectedAccents()
    {
        StaWpfTestHost.Run(() =>
        {
            var dict = new ResourceDictionary();
            BrowserThemeManager.ApplyThemePalette(dict, BrowserThemeManager.Classic);
            var classicAccent = Assert.IsType<SolidColorBrush>(dict["AccentColor"]);
            var classicOnAccent = Assert.IsType<SolidColorBrush>(dict["PanelOnAccentFg"]);
            Assert.Equal(Color.FromRgb(0xFF, 0x6B, 0x00), classicAccent.Color);
            Assert.Equal(Color.FromRgb(0x0A, 0x0A, 0x0C), classicOnAccent.Color);

            BrowserThemeManager.ApplyThemePalette(dict, BrowserThemeManager.Dark);
            var darkAccent = Assert.IsType<SolidColorBrush>(dict["AccentColor"]);
            var darkBg = Assert.IsType<SolidColorBrush>(dict["PanelPopupBg"]);
            Assert.Equal(Color.FromRgb(0x4F, 0x46, 0xE5), darkAccent.Color);
            Assert.True(RelativeLuminance(darkBg.Color) < 0.15);

            BrowserThemeManager.ApplyThemePalette(dict, BrowserThemeManager.Light);
            var lightAccent = Assert.IsType<SolidColorBrush>(dict["AccentColor"]);
            var lightBg = Assert.IsType<SolidColorBrush>(dict["PanelPopupBg"]);
            Assert.Equal(Color.FromRgb(0x25, 0x63, 0xEB), lightAccent.Color);
            Assert.True(RelativeLuminance(lightBg.Color) > 0.85);
        });
    }

    [Fact]
    public void MainWindow_Popups_Bookmarks_Downloads_And_History_AreThemedAndPopulatedCorrectly()
    {
        string? previewDir = Environment.GetEnvironmentVariable("LEX_RENDER_UI_PREVIEWS");

        StaWpfTestHost.Run(() =>
        {
            string dlPath = Path.Combine(_tempDir, "mw_downloads.json");
            string histPath = Path.Combine(_tempDir, "mw_history.json");
            string bmPath = Path.Combine(_tempDir, "mw_bookmarks.json");

            string existingPdf = Path.Combine(_tempDir, "The Man in the Iron Mask.pdf");
            File.WriteAllBytes(existingPdf, new byte[4096]);
            string missingExe = Path.Combine(_tempDir, "ChromeSetup.exe");

            DownloadManager.CustomDownloadsPath = dlPath;
            HistoryManager.CustomHistoryPath = histPath;
            BookmarkManager.CustomStoragePath = bmPath;

            try
            {
                SettingsManager.Current.EnableHistory = true;
                SettingsManager.Current.Theme = BrowserThemeManager.Light;
                BrowserThemeManager.ApplyTheme(BrowserThemeManager.Light);

                // Poblar descargas: 1 existente + 1 eliminado (para validar tachado + "Eliminado" + fecha/hora)
                var pdfDl = DownloadManager.RegisterDownload("The Man in the Iron Mask.pdf", existingPdf, "https://archive.org/The%20Man%20in%20the%20Iron%20Mask.pdf", 2_450_000, "Completado");
                var goneDl = DownloadManager.RegisterDownload("ChromeSetup.exe", missingExe, "https://dl.google.com/chrome/install/ChromeSetup.exe", 12_400_000, "Completado");
                Assert.False(pdfDl.IsFileMissing);
                Assert.True(pdfDl.CanShowInFolder);
                Assert.True(goneDl.IsFileMissing);
                Assert.False(goneDl.CanShowInFolder);

                // Poblar historial en 2 días distintos para comprobar agrupación por DayGroupHeader
                var now = DateTime.Now;
                HistoryManager.AddEntry("https://mail.google.com/mail/u/0/#inbox", "Recibidos - Gmail");
                HistoryManager.ImportEntries(new[]
                {
                    ("https://github.com/JuniorJhair/Lex-Junior", "Lex Junior Browser · GitHub", now.Date.AddDays(-2).AddHours(16).AddMinutes(22))
                });

                // Poblar marcadores aislados
                BookmarkManager.Bookmarks.Clear();
                BookmarkManager.Bookmarks.Add(new UI.Models.BookmarkItem { Title = "YouTube", Url = "https://www.youtube.com" });
                BookmarkManager.Bookmarks.Add(new UI.Models.BookmarkItem { Title = "Google", Url = "https://www.google.com" });
                BookmarkManager.Bookmarks.Add(new UI.Models.BookmarkItem { Title = "Gmail", Url = "https://mail.google.com/mail/u/0/#inbox" });

                // Poblar notificación en memoria para validar tarjetas del centro de notificaciones en tema Claro
                LexBrowser.Core.Notifications.NotificationManager.ClearHistory();
                LexBrowser.Core.Notifications.NotificationManager.AddHistoryEntryForTest(
                    new LexBrowser.Core.Notifications.NotificationItem
                    {
                        Title = "Nueva compilación lista",
                        Body = "Verificación visual del Centro de Notificaciones en tema Claro.",
                        Origin = "https://mail.google.com",
                        DisplayHost = "mail.google.com",
                        ReceivedAt = DateTime.UtcNow
                    });

                // Verificar contraste WCAG (>= 4.5:1) del hover de marcadores y ToolTip en los 3 temas
                foreach (string th in new[] { BrowserThemeManager.Light, BrowserThemeManager.Dark, BrowserThemeManager.Classic })
                {
                    var probe = new ResourceDictionary();
                    BrowserThemeManager.ApplyThemePalette(probe, th);
                    var hoverBg = Assert.IsType<SolidColorBrush>(probe["PanelBookmarkHoverBg"]).Color;
                    var textStrong = Assert.IsType<SolidColorBrush>(probe["PanelTextStrong"]).Color;
                    var ttBg = Assert.IsType<SolidColorBrush>(probe["PanelToolTipBg"]).Color;
                    var ttFg = Assert.IsType<SolidColorBrush>(probe["PanelToolTipFg"]).Color;
                    Assert.True(ContrastRatio(hoverBg, textStrong) >= 4.5,
                        $"Contraste insuficiente en BookmarkHover ({th}): {hoverBg} vs {textStrong}");
                    Assert.True(ContrastRatio(ttBg, ttFg) >= 4.5,
                        $"Contraste insuficiente en ToolTip ({th}): {ttBg} vs {ttFg}");
                }

                var mw = new MainWindow(null, null, false, false);
                try
                {
                    mw.UpdateThemeStyles(BrowserThemeManager.Light);
                    mw.RefreshDownloadsPopupUI();
                    mw.RenderNotificationCenterItems();

                    Assert.Equal(2, mw.ItemsDownloadsHistory.Items.Count);
                    var popupEntries = mw.ItemsDownloadsHistory.Items.Cast<DownloadEntry>().ToList();
                    var missingPopupEntry = popupEntries.Single(e => e.FileName == "ChromeSetup.exe");
                    Assert.True(missingPopupEntry.IsFileMissing);
                    Assert.False(missingPopupEntry.CanShowInFolder);
                    Assert.Contains("Eliminado", missingPopupEntry.StatusDisplay, StringComparison.OrdinalIgnoreCase);

                    // Comprobar ToolTip en DataTemplate de marcadores
                    var bkBorder = mw.BookmarksItemsControl.ItemTemplate.LoadContent() as Border;
                    Assert.NotNull(bkBorder);
                    Assert.IsType<ToolTip>(bkBorder!.ToolTip);

                    // Renderizar cabecera + barra de marcadores de MainWindow en tema Claro
                    if (mw.Content is FrameworkElement mwRoot)
                    {
                        var barBmp = RenderElementBitmap(mwRoot, mw.Background, 1280, 165);
                        SavePreview(previewDir, "MainWindow_HeaderAndBookmarks_Light.png", barBmp);
                        Color barSample = SamplePixel(barBmp, 1180, 145);
                        Assert.True(RelativeLuminance(barSample) > 0.75,
                            $"Barra de marcadores en Claro quedó oscura: {barSample} (lum={RelativeLuminance(barSample):0.00})");
                    }

                    // Renderizar y verificar todos los Popups críticos de MainWindow en Claro y Oscuro
                    var popups = new List<(string Name, FrameworkElement? Element, int W, int H, int SampleX, int SampleY)>
                    {
                        ("MainWindow_PopupDownloads", mw.BorderDownloadsPopup, 454, 430, 227, 415),
                        ("MainWindow_PopupMediaSniffer", mw.PopupMediaSniffer.Child as FrameworkElement, 420, 340, 210, 325),
                        ("MainWindow_PopupLexHub", mw.PopupLexHub.Child as FrameworkElement, 320, 290, 160, 275),
                        ("MainWindow_PopupShieldPanel", mw.PopupShieldPanel.Child as FrameworkElement, 360, 430, 180, 415),
                        ("MainWindow_PopupNotifications", mw.PopupNotifications.Child as FrameworkElement, 380, 320, 190, 305)
                    };

                    foreach (var (name, el, w, h, sx, sy) in popups)
                    {
                        Assert.NotNull(el);
                        var lightBmp = RenderElementBitmap(el!, null, w, h);
                        SavePreview(previewDir, $"{name}_Light.png", lightBmp);
                        Color pxLight = SamplePixel(lightBmp, sx, sy);
                        Assert.True(RelativeLuminance(pxLight) > 0.70,
                            $"{name} pixel en Claro quedó oscuro ({pxLight}, lum={RelativeLuminance(pxLight):0.00})");
                    }

                    // Cambiar MainWindow a Dark y comprobar que los popups oscurecen también
                    BrowserThemeManager.ApplyTheme(BrowserThemeManager.Dark);
                    foreach (var (name, el, w, h, sx, sy) in popups)
                    {
                        var darkBmp = RenderElementBitmap(el!, null, w, h);
                        Color pxDark = SamplePixel(darkBmp, sx, sy);
                        Assert.True(RelativeLuminance(pxDark) < 0.25,
                            $"{name} pixel en Oscuro quedó claro ({pxDark})");
                    }
                }
                finally
                {
                    mw.Close();
                }

                // Renderizar DownloadsWindow poblado en Claro y verificar tachado/eliminado/agrupación
                BrowserThemeManager.ApplyTheme(BrowserThemeManager.Light);
                var dlWin = new DownloadsWindow();
                try
                {
                    Assert.Equal(2, dlWin.LstDownloads.Items.Count);
                    Assert.NotNull(dlWin.LstDownloads.Items.Groups);
                    Assert.True(dlWin.LstDownloads.Items.Groups!.Count >= 1);
                    var dlBmp = RenderVisualBitmap(dlWin, (FrameworkElement)dlWin.Content, 960, 700);
                    SavePreview(previewDir, "DownloadsWindow_Populated_Light.png", dlBmp);
                    Color dlSample = SamplePixel(dlBmp, 480, 680);
                    Assert.True(RelativeLuminance(dlSample) > 0.75, $"DownloadsWindow poblada quedó oscura: {dlSample}");
                }
                finally
                {
                    dlWin.Close();
                }

                // Renderizar HistoryWindow poblado en Claro y verificar agrupación por día (DayGroupHeader) + fecha/hora
                var histWin = new HistoryWindow(core: null);
                try
                {
                    histWin.PopulateHistoryImmediate();
                    Assert.Equal(2, histWin.LstHistory.Items.Count);
                    Assert.NotNull(histWin.LstHistory.Items.Groups);
                    Assert.True(histWin.LstHistory.Items.Groups!.Count >= 2,
                        $"HistoryWindow esperaba >=2 grupos de día, obtuvo {histWin.LstHistory.Items.Groups.Count}");
                    var histBmp = RenderVisualBitmap(histWin, (FrameworkElement)histWin.Content, 980, 720);
                    SavePreview(previewDir, "HistoryWindow_Populated_Light.png", histBmp);
                    Color histSample = SamplePixel(histBmp, 490, 500);
                    Assert.True(RelativeLuminance(histSample) > 0.75, $"HistoryWindow poblada quedó oscura: {histSample}");
                }
                finally
                {
                    histWin.Close();
                }
            }
            finally
            {
                LexBrowser.Core.Notifications.NotificationManager.ClearHistory();
                TestSettingsIsolation.ResetToIsolatedDefault();
            }
        });
    }
}
