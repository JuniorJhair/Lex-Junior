using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
    private readonly ObservableCollection<DownloadEntry> _entriesCollection = new();
    private readonly ListCollectionView _entriesView;
    private readonly DispatcherTimer _throttleTimer;
    private long _lastRefreshTickUtcMs;
    private bool _refreshQueued;
    private string _lastAppliedQuery = string.Empty;
    private FilterMode _lastAppliedFilter = FilterMode.All;

    public event Action<string>? UrlRequested;

    public DownloadsWindow()
    {
        InitializeComponent();

        _entriesView = new ListCollectionView(_entriesCollection);
        _entriesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DownloadEntry.DayGroupHeader)));
        LstDownloads.ItemsSource = _entriesView;

        _throttleTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _throttleTimer.Tick += (_, _) =>
        {
            _throttleTimer.Stop();
            _refreshQueued = false;
            _lastRefreshTickUtcMs = Environment.TickCount64;
            RefreshDownloadsList(preserveScroll: true);
        };

        _isInitialized = true;
        UpdateThemeStyles(SettingsManager.Current?.Theme);
        RefreshDownloadsList(preserveScroll: false);

        DownloadManager.DownloadsChanged += OnDownloadsChanged;
        Loaded += (_, _) => RefreshDownloadsList(preserveScroll: true);
        Activated += (_, _) => RefreshDownloadsList(preserveScroll: true);
        Closed += (_, _) =>
        {
            _throttleTimer.Stop();
            DownloadManager.DownloadsChanged -= OnDownloadsChanged;
        };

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
        if (Dispatcher == null || Dispatcher.HasShutdownStarted) return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            long now = Environment.TickCount64;
            if (now - _lastRefreshTickUtcMs >= 180 && !_refreshQueued)
            {
                _lastRefreshTickUtcMs = now;
                RefreshDownloadsList(preserveScroll: true);
            }
            else if (!_refreshQueued)
            {
                _refreshQueued = true;
                _throttleTimer.Stop();
                _throttleTimer.Start();
            }
        });
    }

    internal static bool SequenceEqualsByReference(IReadOnlyList<DownloadEntry> current, IReadOnlyList<DownloadEntry> next)
    {
        if (current.Count != next.Count) return false;
        for (int i = 0; i < current.Count; i++)
        {
            if (!ReferenceEquals(current[i], next[i]))
                return false;
        }
        return true;
    }

    private void RefreshDownloadsList(bool preserveScroll = true)
    {
        if (!_isInitialized || LstDownloads == null) return;

        string query = TxtSearchDownloads?.Text ?? string.Empty;
        bool filterOrSearchChanged =
            !string.Equals(query, _lastAppliedQuery, StringComparison.Ordinal) ||
            _filterMode != _lastAppliedFilter;

        var all = DownloadManager.GetEntries(query);
        IEnumerable<DownloadEntry> filtered = _filterMode switch
        {
            FilterMode.Available => all.Where(e => !e.IsFileMissing),
            FilterMode.Missing => all.Where(e => e.IsFileMissing),
            _ => all
        };

        var items = filtered.ToList();

        // Actualizar únicamente la colección observable cuando cambian los elementos/orden.
        // Las actualizaciones de progreso se reflejan in-situ vía INotifyPropertyChanged sin tocar ItemsSource ni perder el scroll.
        if (!SequenceEqualsByReference(_entriesCollection, items))
        {
            var sv = (preserveScroll && !filterOrSearchChanged) ? FindVisualChild<ScrollViewer>(LstDownloads) : null;
            double savedOffset = sv?.VerticalOffset ?? 0.0;

            SyncCollectionMinimal(_entriesCollection, items);

            if (sv != null && savedOffset > 0.0)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    try { sv.ScrollToVerticalOffset(Math.Min(savedOffset, sv.ScrollableHeight)); } catch { }
                });
            }
        }

        _lastAppliedQuery = query;
        _lastAppliedFilter = _filterMode;

        int total = all.Count;
        int activeCount = all.Count(e => e.IsActive);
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
            if (total == 0)
            {
                TxtFooterSummary.Text = "Sin descargas registradas";
            }
            else if (activeCount > 0)
            {
                TxtFooterSummary.Text = $"{activeCount} activa(s) · {items.Count} mostradas · {total} totales · {missingCount} eliminado(s) o movido(s)";
            }
            else
            {
                TxtFooterSummary.Text = $"{items.Count} mostradas · {total} totales · {missingCount} eliminado(s) o movido(s)";
            }
        }
    }

    internal static void SyncCollectionMinimal(ObservableCollection<DownloadEntry> target, IReadOnlyList<DownloadEntry> desired)
    {
        var desiredSet = new HashSet<DownloadEntry>(desired);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(target[i]))
                target.RemoveAt(i);
        }

        for (int idx = 0; idx < desired.Count; idx++)
        {
            var item = desired[idx];
            if (idx < target.Count)
            {
                if (ReferenceEquals(target[idx], item)) continue;
                int existingIdx = target.IndexOf(item);
                if (existingIdx >= 0)
                    target.Move(existingIdx, idx);
                else
                    target.Insert(idx, item);
            }
            else
            {
                target.Add(item);
            }
        }
    }

    private void TxtSearchDownloads_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitialized) RefreshDownloadsList(preserveScroll: false);
    }

    private void FilterMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized) return;
        if (FilterAvailable?.IsChecked == true) _filterMode = FilterMode.Available;
        else if (FilterMissing?.IsChecked == true) _filterMode = FilterMode.Missing;
        else _filterMode = FilterMode.All;
        RefreshDownloadsList(preserveScroll: false);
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
        RefreshDownloadsList(preserveScroll: true);
    }

    private void BtnClearAll_Click(object sender, RoutedEventArgs e)
    {
        DownloadManager.ClearFinishedHistory();
        RefreshDownloadsList(preserveScroll: false);
    }

    private void BtnPauseItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry })
            entry.PauseAction?.Invoke();
    }

    private void BtnResumeItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry })
            entry.ResumeAction?.Invoke();
    }

    private void BtnCancelItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry })
            entry.CancelAction?.Invoke();
    }

    private void BtnRetryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry })
            entry.RetryAction?.Invoke();
    }

    private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DownloadEntry entry } && !string.IsNullOrWhiteSpace(entry.FilePath))
        {
            if (!File.Exists(entry.FilePath))
            {
                RefreshDownloadsList(preserveScroll: true);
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
                RefreshDownloadsList(preserveScroll: true);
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
            RefreshDownloadsList(preserveScroll: true);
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
