using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using LexBrowser.Core;

namespace LexBrowser.UI.Views;

public partial class LexPosSetupDialog : Window
{
    private CancellationTokenSource? _cts;
    private bool _isBusy;

    public LexPosSetupDialog()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            BrowserThemeManager.ApplyThemeToWindow(this);
            UpdateThemeStyles(BrowserThemeManager.CurrentTheme);
        };
    }

    public void UpdateThemeStyles(string theme)
    {
        bool isDark = BrowserThemeManager.NormalizeTheme(theme) != BrowserThemeManager.Light;
        Background = new SolidColorBrush(isDark ? Color.FromRgb(15, 23, 42) : Color.FromRgb(248, 250, 252));
        Foreground = new SolidColorBrush(isDark ? Color.FromRgb(248, 250, 252) : Color.FromRgb(15, 23, 42));
        InfoCard.Background = new SolidColorBrush(isDark ? Color.FromRgb(30, 41, 59) : Colors.White);
        InfoCard.BorderBrush = new SolidColorBrush(isDark ? Color.FromRgb(51, 65, 85) : Color.FromRgb(203, 213, 225));
        TxtSubtitle.Foreground = new SolidColorBrush(isDark ? Color.FromRgb(148, 163, 184) : Color.FromRgb(71, 85, 105));
        TxtBullets.Foreground = new SolidColorBrush(isDark ? Color.FromRgb(226, 232, 240) : Color.FromRgb(30, 41, 59));
    }

    private async void BtnAction_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        if (LexPosLauncher.TryLaunchPos())
        {
            DialogResult = true;
            Close();
            return;
        }

        _isBusy = true;
        BtnAction.IsEnabled = false;
        BtnCancel.Content = "Cancelar";
        InstallProgress.Visibility = Visibility.Visible;
        InstallProgress.IsIndeterminate = true;
        _cts = new CancellationTokenSource();

        var progress = new Progress<(double? Percent, string Status)>(p =>
        {
            TxtStatus.Text = p.Status;
            if (p.Percent.HasValue)
            {
                InstallProgress.IsIndeterminate = false;
                InstallProgress.Value = p.Percent.Value;
            }
            else
            {
                InstallProgress.IsIndeterminate = true;
            }
        });

        var (ok, err) = await LexPosLauncher.DownloadAndInstallPosAsync(progress, _cts.Token);
        _isBusy = false;
        BtnAction.IsEnabled = true;
        BtnCancel.Content = "Cerrar";

        if (ok)
        {
            DialogResult = true;
            Close();
        }
        else
        {
            InstallProgress.Visibility = Visibility.Collapsed;
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            TxtStatus.Text = err ?? "No se pudo instalar en este momento.";
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            _cts?.Cancel();
            return;
        }
        DialogResult = false;
        Close();
    }
}
