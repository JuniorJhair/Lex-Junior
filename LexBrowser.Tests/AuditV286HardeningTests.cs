using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Xml.Linq;
using LexBrowser.Core;
using LexBrowser.Core.AdBlock;
using LexBrowser.Core.Notifications;
using LexBrowser.Core.Pdf;
using LexBrowser.Core.Tv;
using Xunit;

namespace LexBrowser.Tests;

[Collection("SettingsCollection")]
public sealed class AuditV286HardeningTests : IDisposable
{
    private readonly string _tempDir;

    public AuditV286HardeningTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"lex_v286_audit_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        NotificationManager.ClearHistory();
        TestSettingsIsolation.ResetToIsolatedDefault();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LexBrowser.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("No se encontró LexBrowser.slnx desde AppContext.BaseDirectory.");
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                try
                {
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
                catch { }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured != null)
            ExceptionDispatchInfo.Capture(captured).Throw();
    }

    [Fact]
    public void AllSecondaryAndDialogXamlDynamicResources_ExistInAllThreeThemes()
    {
        string repoRoot = FindRepoRoot();
        string lexBrowserDir = Path.Combine(repoRoot, "LexBrowser");
        string themeXamlPath = Path.Combine(lexBrowserDir, "UI", "Styles", "Theme.xaml");
        Assert.True(File.Exists(themeXamlPath), $"Falta {themeXamlPath}");

        var xamlFiles = Directory.GetFiles(lexBrowserDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.NotEmpty(xamlFiles);

        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var themeDoc = XDocument.Load(themeXamlPath);
        var definedStaticKeys = themeDoc.Descendants()
            .Select(el => el.Attribute(xNs + "Key")?.Value)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);

        var referencedThemeKeys = new HashSet<string>(StringComparer.Ordinal);
        var dynRegex = new Regex(@"\{DynamicResource\s+([A-Za-z0-9_]+)\}", RegexOptions.Compiled);
        foreach (string file in xamlFiles)
        {
            string xaml = File.ReadAllText(file);
            foreach (Match m in dynRegex.Matches(xaml))
            {
                string key = m.Groups[1].Value;
                if (key.StartsWith("Panel", StringComparison.Ordinal) ||
                    key.StartsWith("Brush", StringComparison.Ordinal) ||
                    key is "BgDark" or "SurfaceDark" or "SurfaceLighter" or "BorderDark" or "TextLight" or "TextMuted"
                        or "AccentColor" or "AccentHover" or "TabInactiveBg" or "TabHoverBg"
                        or "BookmarksBarBg" or "BookmarkItemBg" or "UtilityBtnBg" or "CaretColor" or "WindowCtrlHoverBg")
                {
                    referencedThemeKeys.Add(key);
                }
            }
        }

        Assert.NotEmpty(referencedThemeKeys);

        RunOnSta(() =>
        {
            foreach (string theme in new[] { BrowserThemeManager.Dark, BrowserThemeManager.Light, BrowserThemeManager.Classic })
            {
                var dict = new ResourceDictionary();
                BrowserThemeManager.ApplyThemePalette(dict, theme);

                foreach (string key in referencedThemeKeys)
                {
                    bool inPalette = dict.Contains(key) && dict[key] != null;
                    bool inThemeXaml = definedStaticKeys.Contains(key);
                    Assert.True(inPalette || inThemeXaml, $"La clave '{{DynamicResource {key}}}' no existe para el tema '{theme}'.");
                }

                var onAccent = dict["PanelOnAccentFg"] as System.Windows.Media.SolidColorBrush;
                Assert.NotNull(onAccent);
                if (theme == BrowserThemeManager.Classic)
                {
                    Assert.Equal(System.Windows.Media.Color.FromRgb(0x0A, 0x0A, 0x0C), onAccent!.Color);
                }
            }
        });

        string toastXaml = File.ReadAllText(Path.Combine(lexBrowserDir, "UI", "Views", "NotificationToastWindow.xaml"));
        Assert.Contains("SizeToContent=\"Height\"", toastXaml, StringComparison.Ordinal);

        string settingsXaml = File.ReadAllText(Path.Combine(lexBrowserDir, "UI", "Views", "SettingsWindow.xaml"));
        Assert.Contains("BtnOpenLicenseFile", settingsXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordVaultStore_DeferLoad_AndInjectedScript_DoNotExposeCredentialsPrematurely()
    {
        string vaultPath = Path.Combine(_tempDir, "vault.dat");
        var writer = new PasswordVaultStore(vaultPath, deferLoad: false);
        writer.SaveOrUpdateCredential("https://cuenta.ejemplo.com/login", "usuario_demo", "ClaveSecreta#99");

        var deferred = new PasswordVaultStore(vaultPath, deferLoad: true);
        FieldInfo? isLoadedField = typeof(PasswordVaultStore).GetField("_isLoaded", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(isLoadedField);
        Assert.False((bool)isLoadedField!.GetValue(deferred)!);

        // Solo tras una consulta explícita descifra el archivo en memoria
        Assert.Equal(1, deferred.GetTotalCount());
        Assert.True((bool)isLoadedField.GetValue(deferred)!);

        string injected = PasswordManager.BuildInjectedPasswordScript("token_seguro_abc");
        Assert.DoesNotContain("window.__lexApplyAutofill =", injected, StringComparison.Ordinal);
        Assert.Contains("writable: false", injected, StringComparison.Ordinal);
        Assert.Contains("configurable: false", injected, StringComparison.Ordinal);
        Assert.Contains("token_seguro_abc", injected, StringComparison.Ordinal);

        string safeAutofill = PasswordManager.BuildSafeAutofillScript("u", "p", false);
        Assert.Contains("d.writable || d.configurable", safeAutofill, StringComparison.Ordinal);

        long bootId1 = PasswordManager.GetCurrentWindowsBootId();
        long bootId2 = PasswordManager.GetCurrentWindowsBootId();
        Assert.True(bootId1 > 0);
        Assert.Equal(bootId1, bootId2);
    }

    [Fact]
    public void MediaExtractorAndLexPlayerLauncher_PreserveTlsAndSha256Invariants()
    {
        string repoRoot = FindRepoRoot();
        string extractorCode = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "Core", "MediaExtractorService.cs"));
        Assert.DoesNotContain("RemoteCertificateValidationCallback = (_, _, _, _) => true", extractorCode, StringComparison.Ordinal);
        Assert.DoesNotContain("DangerousAcceptAnyServerCertificateValidator", extractorCode, StringComparison.Ordinal);
        Assert.Contains(".part", extractorCode, StringComparison.Ordinal);
        Assert.Contains("downloaded < totalSize", extractorCode, StringComparison.Ordinal);

        string launcherCode = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "Core", "LexPlayerLauncher.cs"));
        Assert.Contains("IsTrustedGitHubReleaseDownloadUrl", launcherCode, StringComparison.Ordinal);
        Assert.Contains("ParseAssetSha256Digest", launcherCode, StringComparison.Ordinal);
        Assert.Contains("VerifyDownloadedInstallerAsync", launcherCode, StringComparison.Ordinal);
    }

    [Fact]
    public void TvXtreamService_NeverBorrowsCredsAcrossDistinctConnections_AndRedactsLogUrls()
    {
        var store = new TvXtreamStore(_tempDir);
        store.AddOrUpdateConnection(new TvXtreamConnection
        {
            Id = "conn_nocreds",
            Name = "Servidor Sin Clave",
            ServerUrl = "https://servidor-a.ejemplo.invalid",
            SaveCredentials = false
        }, "", "");

        store.AddOrUpdateConnection(new TvXtreamConnection
        {
            Id = "conn_withcreds",
            Name = "Servidor Con Clave",
            ServerUrl = "https://servidor-b.ejemplo.invalid",
            SaveCredentials = true
        }, "usuarioB", "claveB_secret");

        var res = TvXtreamService.ResolveUpstreamStreamCandidates(
            store,
            "https://tv.lex.local/api/xtream/live?conn=conn_nocreds&id=42");

        Assert.False(res.Success);
        Assert.DoesNotContain(res.Candidates, c => c.Contains("usuarioB", StringComparison.Ordinal) || c.Contains("claveB_secret", StringComparison.Ordinal));

        string redacted = TvDiagLog.RedactUrl("https://host.ejemplo.invalid/iptv/live/aliceUser/secretPass99/abc_hd-01.ts?token=tok77");
        Assert.DoesNotContain("aliceUser", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("secretPass99", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("tok77", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void TvJellyfinService_ValidatesUrlsAndStoresApiKeyProtectedWithDpapi()
    {
        Assert.True(TvJellyfinService.TryValidateServerUrl("http://192.168.1.50:8096/", out Uri? lanUri));
        Assert.NotNull(lanUri);
        Assert.False(TvJellyfinService.TryValidateServerUrl("file:///C:/Windows/win.ini", out _));
        Assert.False(TvJellyfinService.TryValidateServerUrl("ftp://jellyfin.local", out _));
        Assert.False(TvJellyfinService.TryValidateServerUrl("https://user:pass@jellyfin.ejemplo.invalid", out _));
        Assert.False(TvJellyfinService.TryValidateServerUrl("https://tv.lex.local/test", out _));

        string jfDir = Path.Combine(_tempDir, "jf");
        const string plainKey = "jf_secret_api_key_998877";
        TvJellyfinService.SaveProtectedConfig(jfDir, "http://192.168.1.50:8096/", plainKey, "user_01");

        string diskJson = File.ReadAllText(Path.Combine(jfDir, "jellyfin_config.json"));
        Assert.DoesNotContain(plainKey, diskJson, StringComparison.Ordinal);

        TvJellyfinConfig? loaded = TvJellyfinService.LoadProtectedConfig(jfDir);
        Assert.NotNull(loaded);
        Assert.Equal("http://192.168.1.50:8096", loaded!.ServerUrl);
        Assert.Equal(plainKey, loaded.ApiKey);
        Assert.Equal("user_01", loaded.UserId);
    }

    [Fact]
    public void PdfStudioService_ServesStrictCspAndViewerPreservesLinksAndEdits()
    {
        string repoRoot = FindRepoRoot();
        string serviceCode = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "Core", "Pdf", "PdfStudioService.cs"));
        Assert.Contains("frame-ancestors 'none'", serviceCode, StringComparison.Ordinal);
        Assert.Contains("X-Frame-Options: DENY", serviceCode, StringComparison.Ordinal);

        string viewerHtml = File.ReadAllText(Path.Combine(repoRoot, "LexBrowser", "Assets", "pdf", "viewer.html"));
        Assert.Contains("pdf-link-layer", viewerHtml, StringComparison.Ordinal);
        Assert.Contains("pdf-link-annotation", viewerHtml, StringComparison.Ordinal);
        Assert.Contains("e.origin !== window.location.origin", viewerHtml, StringComparison.Ordinal);
        Assert.Contains("captureEditsSnapshot", viewerHtml, StringComparison.Ordinal);
        Assert.Contains("sanitizeWinAnsiText", viewerHtml, StringComparison.Ordinal);
        Assert.Contains("undoStack", viewerHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void LegalLicensesSubprojectNoticesAndWebsiteClaims_AreCompleteAndConsistent()
    {
        string repoRoot = FindRepoRoot();
        string licensePath = Path.Combine(repoRoot, "LICENSE");
        Assert.True(File.Exists(licensePath), "Falta archivo LICENSE en la raíz.");
        string licenseText = File.ReadAllText(licensePath);
        Assert.Contains("GNU GENERAL PUBLIC LICENSE", licenseText, StringComparison.Ordinal);
        Assert.Contains("Version 3, 29 June 2007", licenseText, StringComparison.Ordinal);

        string noticesPath = Path.Combine(repoRoot, "THIRD_PARTY_NOTICES.txt");
        string noticesText = File.ReadAllText(noticesPath);
        Assert.Contains("GNU GENERAL PUBLIC LICENSE", noticesText, StringComparison.Ordinal);
        Assert.Contains("Mozilla Public License, version 2.0", noticesText, StringComparison.Ordinal);
        Assert.Contains("CC BY-SA 3.0", noticesText, StringComparison.Ordinal);
        Assert.Contains("Apache License", noticesText, StringComparison.Ordinal);
        Assert.Contains("BSD 3-CLAUSE LICENSE", noticesText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("The MIT License (MIT)", noticesText, StringComparison.Ordinal);
        Assert.Contains("Antlr3.Runtime", noticesText, StringComparison.Ordinal);
        Assert.Contains("StringTemplate4", noticesText, StringComparison.Ordinal);
        Assert.Contains("pako", noticesText, StringComparison.Ordinal);
        Assert.Contains("mpegts.js", noticesText, StringComparison.Ordinal);
        Assert.Contains("uAssets", noticesText, StringComparison.Ordinal);
        Assert.Contains("https://github.com/JuniorJhair/Lex-Junior", noticesText, StringComparison.Ordinal);

        Assert.True(File.Exists(Path.Combine(repoRoot, "LexBrowser", "Assets", "tv", "vendor", "mpegts.js.LICENSE.txt")));
        Assert.True(File.Exists(Path.Combine(repoRoot, "Lex Junior Player", "THIRD_PARTY_NOTICES.txt")));
        Assert.True(File.Exists(Path.Combine(repoRoot, "LexStickers", "THIRD_PARTY_NOTICES.txt")));

        string webHtml = File.ReadAllText(Path.Combine(repoRoot, "website", "index.html"));
        string webJs = File.ReadAllText(Path.Combine(repoRoot, "website", "script.js"));
        string ps1 = File.ReadAllText(Path.Combine(repoRoot, "publish-release.ps1"));

        Assert.Contains("Sin telemetría propia", webHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("0 Telemetría", webHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cero telemetría", webHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Detección anti-phishing local", webHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("favicons (DuckDuckGo)", webHtml, StringComparison.Ordinal);

        Assert.Contains("Sin telemetría propia", webJs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0 Telemetría", webJs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cero Telemetría", webJs, StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain("0 telemetria", ps1, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0 telemetría", ps1, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void P2Hardening_SitePolicy_HistoryStore_NotificationManager_Mp4Remuxer_Hold()
    {
        // 1. SitePolicy no lanza UriFormatException con query malformada (%ZZ)
        var malformed = new Uri("https://example.com/news?utm_source=abc&bad=%ZZ&%ZZ=2&keep=1");
        bool stripped = SitePolicy.TryStripTrackingParameters(malformed, out string cleaned);
        Assert.True(stripped);
        Assert.DoesNotContain("utm_source", cleaned, StringComparison.Ordinal);
        Assert.Contains("keep=1", cleaned, StringComparison.Ordinal);

        // 2. HistoryStore excluye URLs internas de Lex Class (class.lex.local)
        string histFile = Path.Combine(_tempDir, "hist.json");
        using (var hist = new HistoryStore(histFile, () => true, () => DateTime.UtcNow, TimeSpan.FromMinutes(10), 100))
        {
            hist.AddEntry("https://class.lex.local/index.html#universo", "Lex Class");
            hist.AddEntry("https://tv.lex.local/vod.html", "Lex Media");
            hist.AddEntry("https://ejemplo.org/art", "Artículo");
            Assert.Equal(1, hist.GetTotalCount());
            Assert.Equal("https://ejemplo.org/art", hist.GetEntries()[0].Url);
        }

        // 3. NotificationManager mantiene _unreadCount sincronizado
        NotificationManager.ClearHistory();
        Assert.Equal(0, NotificationManager.GetUnreadCount());
        NotificationManager.MarkAllAsRead();
        Assert.Equal(0, NotificationManager.GetUnreadCount());

        // 4. Mp4Remuxer rechaza cajas fMP4 corruptas/truncadas con InvalidDataException controlada
        string badV = Path.Combine(_tempDir, "bad_v.mp4");
        string badA = Path.Combine(_tempDir, "bad_a.mp4");
        string outMp4 = Path.Combine(_tempDir, "out.mp4");
        File.WriteAllBytes(badV, new byte[] { 0, 0, 0, 16, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m' });
        File.WriteAllBytes(badA, new byte[] { 0, 0, 0, 16, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m' });
        Assert.Throws<InvalidDataException>(() => Mp4Remuxer.Mux(badV, badA, outMp4));
    }
}
