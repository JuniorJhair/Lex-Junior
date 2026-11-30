using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using LexBrowser.Core;

namespace LexBrowser.UI.Views;

public partial class DownloadsWindow : Window
{
    private enum FilterMode
    {
        All,
        Available,
        Missing
    }

    private FilterMode _filterMode = FilterMode.All;
    private bool _isInitialized = false;

    public event Action<string>? UrlRequested;

    public DownloadsWindow()
    {
        InitializeComponent();
        _isInitialized = true;
        UpdateThemeStyles(SettingsManager.Current?.Theme);
        RefreshDownloadsList();

        DownloadManager.DownloadsChanged += OnDownloadsChanged;
        Loaded += (_, _) => RefreshDownloadsList();
        Activated += (_, _) => RefreshDownloadsList();
        Closed += (_, _) => DownloadManager.DownloadsChanged -= OnDownloadsChanged;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        StateChanged += (_, _) =>
        {
            Padding = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        };
    }

    public void UpdateThemeStyles(string? theme = null)
        => BrowserThemeManager.ApplyThemeToWindow(this, theme);

    private void OnDownloadsChanged()
    {
        Dispatcher.BeginInvoke(RefreshDownloadsList);
    }

    private void RefreshDownloadsList()
    {
        if (!_isInitialized || LstDownloads == null) return;

        string query = TxtSearchDownloads?.Text ?? string.Empty;
        var all = DownloadManager.GetEntries(query);

        IEnumerable<DownloadEntry> filtered = _filterMode switch
        {
            FilterMode.Available => all.Where(e => !e.IsFileMissing),
            FilterMode.Missing => all.Where(e => e.IsFileMissing),
            _ => all
        };

        var items = filtered.ToList();
        var view = new ListCollectionView(items);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DownloadEntry.DayGroupHeader)));
        LstDownloads.ItemsSource = view;

        int total = all.Count;
        int missingCount = all.Count(e => e.IsFileMissing);
        int finishedCount = all.Count(e => !e.IsActive);

        if (BtnRemoveMissing != null)
        {
            BtnRemoveMissing.IsEnabled = missingCount > 0;
            BtnRemoveMissing.Content = missingCount > 0
                ? $"🧹 Quitar eliminados ({missingCount})"
                : "🧹 Quitar eliminados";
        }

        if (BtnClearAll != null)
        {
            BtnClearAll.IsEnabled = finishedCount > 0;
        }

        if (TxtEmptyState != null)
        {
            TxtEmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        if (TxtFooterSummary != null)
        {
            TxtFooterSummary.Text = total == 0
                ? "Sin descargas registradas"
                : $"{items.Count} mostradas · {total} totales · {missingCount} eliminado(s) o movido(s)";
        }
    }

    private void TxtSearchDownloads_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitialized) RefreshDownloadsList();
    }

    private void FilterMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized) return;
        if (FilterAvailable?.IsChecked == true) _filterMode = FilterMode.Available;
        else if (FilterMissing?.IsChecked == true) _filterMode = FilterMode.Missing;
        else _filterMode = FilterMode.All;
        RefreshDownloadsList();
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = SettingsManager.GetEffectiveDownloadDirectory();
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
        catch { }
    }

    private void BtnRemoveMissing_Click(object sender, RoutedEventArgs e)
    {
        DownloadManager.RemoveMissingCompletedEntries();
        RefreshDownloadsList();
    }

    private void BtnClearAll_Click(object sender, RoutedEventArgs e)
    {
        DownloadManager.ClearFinishedHistory();
        RefreshDownloadsList();
    }

    private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry } && !string.IsNullOrWhiteSpace(entry.FilePath))
        {
            if (!File.Exists(entry.FilePath))
            {
                RefreshDownloadsList();
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo { FileName = entry.FilePath, UseShellExecute = true });
            }
            catch { }
        }
    }

    private void BtnShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry } && !string.IsNullOrWhiteSpace(entry.FilePath))
        {
            if (!File.Exists(entry.FilePath))
            {
                RefreshDownloadsList();
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{entry.FilePath}\"",
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    private void BtnOpenOrigin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry } && entry.HasSourceUrl)
        {
            UrlRequested?.Invoke(entry.Url);
        }
    }

    private void SourceUrl_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry } && entry.HasSourceUrl)
        {
            UrlRequested?.Invoke(entry.Url);
        }
    }

    private void BtnRemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry })
        {
            if (entry.IsActive) entry.CancelAction?.Invoke();
            DownloadManager.DeleteEntry(entry.Id);
            RefreshDownloadsList();
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void LstDownloads_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var sv = FindVisualChild<ScrollViewer>(LstDownloads);
        if (sv != null)
        {
            GlobalScrollBehavior.HandleSmoothScrollViewerMouseWheel(sv, e, 28.0);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent == null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            var d = FindVisualChild<T>(child);
            if (d != null) return d;
        }
        return null;
    }
}
