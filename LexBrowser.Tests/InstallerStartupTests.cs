using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Xml.Linq;
using LexBrowser.Core;
using Xunit;

namespace LexBrowser.Tests;

[Collection("SettingsCollection")]
public sealed class InstallerStartupTests : IDisposable
{
    private readonly string _tempDir;

    public InstallerStartupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"lex_installer_startup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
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
        => StaWpfTestHost.Run(action);

    [Fact]
    public void AllXamlResourceDictionaries_HaveNoDuplicateKeys_AndThemeLoadsInWpf()
    {
        string repoRoot = FindRepoRoot();
        string[] xamlRoots =
        [
            Path.Combine(repoRoot, "LexBrowser"),
            Path.Combine(repoRoot, "Lex Junior Player")
        ];

        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace wpfNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        var duplicateErrors = new List<string>();
        foreach (string root in xamlRoots.Where(Directory.Exists))
        {
            var files = Directory.GetFiles(root, "*.xaml", SearchOption.AllDirectories)
                .Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) &&
                            !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase));

            foreach (string file in files)
            {
                var doc = XDocument.Load(file);
                foreach (var dictEl in doc.Descendants(wpfNs + "ResourceDictionary"))
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var child in dictEl.Elements())
                    {
                        string? key = child.Attribute(xNs + "Key")?.Value;
                        if (!string.IsNullOrWhiteSpace(key) && !seen.Add(key))
                        {
                            duplicateErrors.Add($"{Path.GetRelativePath(repoRoot, file)} tiene x:Key duplicado '{key}'");
                        }
                    }
                }
            }
        }

        Assert.True(duplicateErrors.Count == 0, string.Join(Environment.NewLine, duplicateErrors));

        RunOnSta(() =>
        {
            var loadedTheme = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/LexBrowser;component/UI/Styles/Theme.xaml", UriKind.Absolute)
            };
            Assert.True(loadedTheme.Contains("LexThemedScrollBar"));
            Assert.True(loadedTheme.Contains("LexPrimaryButton"));
            Assert.True(loadedTheme.Contains("LexSecondaryButton"));
            Assert.True(loadedTheme.Contains("LexThemedCheckBox"));

            foreach (string theme in new[] { BrowserThemeManager.Dark, BrowserThemeManager.Light, BrowserThemeManager.Classic })
            {
                BrowserThemeManager.ApplyThemePalette(loadedTheme, theme);
            }
        });
    }

    [Fact]
    public void TryReadSavedThemeReadOnly_ReadsWithoutCreatingFiles_AndHandlesCorruption()
    {
        string missingDir = Path.Combine(_tempDir, "never_created");
        string missingFile = Path.Combine(missingDir, "settings.json");

        Assert.Equal(BrowserThemeManager.Dark, BrowserThemeManager.TryReadSavedThemeReadOnly(missingFile));
        Assert.False(Directory.Exists(missingDir));
        Assert.False(File.Exists(missingFile));

        string validFile = Path.Combine(_tempDir, "settings_valid.json");
        File.WriteAllText(validFile, "{\"Theme\":\"Light\"}");
        Assert.Equal(BrowserThemeManager.Light, BrowserThemeManager.TryReadSavedThemeReadOnly(validFile));

        File.WriteAllText(validFile, "{\"theme\":\"Classic\"}");
        Assert.Equal(BrowserThemeManager.Classic, BrowserThemeManager.TryReadSavedThemeReadOnly(validFile));

        string corruptFile = Path.Combine(_tempDir, "settings_corrupt.json");
        File.WriteAllText(corruptFile, "{invalid json!!!");
        Assert.Equal(BrowserThemeManager.Dark, BrowserThemeManager.TryReadSavedThemeReadOnly(corruptFile));
    }

    [Fact]
    public void InstallerService_ModeFlags_MatchExpectedLaunchModes()
    {
        Assert.True(InstallerService.ShouldRunAsInstaller(["--install"]));
        Assert.True(InstallerService.ShouldRunAsInstaller(["/install"]));
        Assert.True(InstallerService.ShouldRunAsUninstaller(["--uninstall"]));
        Assert.True(InstallerService.ShouldRunAsUninstaller(["/uninstall"]));
        Assert.True(InstallerService.ShouldRunAsLexClassInstaller(["--install-lexclass"]));
        Assert.True(InstallerService.ShouldRunAsLexClassInstaller(["/install-lexclass"]));
        Assert.True(InstallerService.ShouldRunAsLexClassLauncher(["--lexclass"]));
        Assert.True(InstallerService.ShouldRunAsLexClassLauncher(["/lexclass"]));
    }

    [Fact]
    public void LexBrowserExecutable_AllInstallerModes_OpenRealWindowHandle()
    {
        string exePath = ResolveBuiltLexBrowserExe();
        Assert.True(File.Exists(exePath), $"No se encontró ejecutable compilado en {exePath}");

        var cases = new (string Flag, string ExpectedTitle)[]
        {
            ("--install", "Instalador de Lex Junior Browser"),
            ("--uninstall", "Desinstalar Lex Junior Browser"),
            ("--install-lexclass", "Instalador de Lex Junior Class")
        };

        foreach (var (flag, expectedTitle) in cases)
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = flag,
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? _tempDir,
                    UseShellExecute = false
                }
            };

            Assert.True(proc.Start(), $"No se pudo iniciar {exePath} {flag}");
            try
            {
                var sw = Stopwatch.StartNew();
                bool openedWindow = false;
                while (sw.Elapsed < TimeSpan.FromSeconds(10))
                {
                    proc.Refresh();
                    if (proc.HasExited)
                    {
                        Assert.Fail($"{Path.GetFileName(exePath)} {flag} terminó prematuramente con ExitCode={proc.ExitCode}.");
                    }

                    if (proc.MainWindowHandle != IntPtr.Zero &&
                        string.Equals(proc.MainWindowTitle, expectedTitle, StringComparison.Ordinal))
                    {
                        openedWindow = true;
                        break;
                    }

                    Thread.Sleep(150);
                }

                Assert.True(openedWindow,
                    $"No apareció la ventana '{expectedTitle}' para {flag}. Handle={proc.MainWindowHandle}, Title='{proc.MainWindowTitle}'");
            }
            finally
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(3000);
                    }
                }
                catch { }
            }
        }
    }

    private static string ResolveBuiltLexBrowserExe()
    {
        string candidateInBase = Path.Combine(AppContext.BaseDirectory, "LexBrowser.exe");
        if (File.Exists(candidateInBase))
            return candidateInBase;

        string repoRoot = FindRepoRoot();
        string config = AppContext.BaseDirectory.Contains("\\Debug\\", StringComparison.OrdinalIgnoreCase)
            ? "Debug"
            : "Release";
        return Path.Combine(repoRoot, "LexBrowser", "bin", config, "net8.0-windows", "LexBrowser.exe");
    }
}
