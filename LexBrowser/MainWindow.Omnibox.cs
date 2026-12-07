using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LexBrowser.Core;
using LexBrowser.Core.Engine;
using LexBrowser.Core.Notifications;
using LexBrowser.Core.Pdf;
using LexBrowser.UI.Models;
using Microsoft.Web.WebView2.Core;

namespace LexBrowser;

public partial class MainWindow
{
    private bool _isUpdatingOmniboxTextProgrammatically = false;
    private bool _suppressInlineAutocomplete = false;
    private bool _userNavigatedOmniboxSelection = false;
    private int _omniboxTextChangedDepth = 0;
    private readonly ObservableCollection<OmniboxSuggestionItem> _omniboxSuggestions = new();
    private int _selectedOmniboxIndex = 0;
    private CancellationTokenSource? _omniboxLiveSuggestCts;

    private static readonly SolidColorBrush BrushHttpsSecure = CreateFrozenBrush(0x10, 0xB9, 0x81);
    private static readonly SolidColorBrush BrushHttpWarning = CreateFrozenBrush(0xF5, 0x9E, 0x0B);

    private void InitializeOmniboxBehavior()
    {
        DataObject.AddPastingHandler(TxtUrl, TxtUrl_Pasting);

        var ctx = new ContextMenu();
        if (TryFindResource("TabContextMenu") is Style menuStyle)
            ctx.Style = menuStyle;

        var miUndo = new MenuItem { Command = ApplicationCommands.Undo, Header = "Deshacer" };
        var miCut = new MenuItem { Command = ApplicationCommands.Cut, Header = "Cortar" };
        var miCopy = new MenuItem { Command = ApplicationCommands.Copy, Header = "Copiar" };
        var miPaste = new MenuItem { Command = ApplicationCommands.Paste, Header = "Pegar" };
        var miPasteAndGo = new MenuItem { Header = "Pegar y buscar" };
        var miSelectAll = new MenuItem { Command = ApplicationCommands.SelectAll, Header = "Seleccionar todo" };

        if (TryFindResource("TabMenuItem") is Style itemStyle)
        {
            miUndo.Style = itemStyle;
            miCut.Style = itemStyle;
            miCopy.Style = itemStyle;
            miPaste.Style = itemStyle;
            miPasteAndGo.Style = itemStyle;
            miSelectAll.Style = itemStyle;
        }

        miPasteAndGo.Click += (_, _) =>
        {
            string clip = GetNormalizedClipboardOmniboxText();
            if (string.IsNullOrWhiteSpace(clip)) return;
            _omniboxLiveSuggestCts?.Cancel();
            PopupOmniboxSuggestions.IsOpen = false;
            NavigateOmniboxInput(clip);
        };

        var sep1 = new Separator();
        var sep2 = new Separator();
        if (TryFindResource("TabMenuSeparator") is Style sepStyle)
        {
            sep1.Style = sepStyle;
            sep2.Style = sepStyle;
        }

        ctx.Items.Add(miUndo);
        ctx.Items.Add(sep1);
        ctx.Items.Add(miCut);
        ctx.Items.Add(miCopy);
        ctx.Items.Add(miPaste);
        ctx.Items.Add(miPasteAndGo);
        ctx.Items.Add(sep2);
        ctx.Items.Add(miSelectAll);

        ctx.Opened += (_, _) =>
        {
            string clip = GetNormalizedClipboardOmniboxText();
            bool hasText = !string.IsNullOrEmpty(clip);
            miPasteAndGo.IsEnabled = hasText;
            if (!hasText)
            {
                miPasteAndGo.Header = "Pegar y buscar";
            }
            else if (OmniboxSuggestionService.LooksLikeUrlOrDomain(clip))
            {
                miPasteAndGo.Header = "Pegar e ir a la dirección";
            }
            else
            {
                string preview = clip.Length > 28 ? clip.Substring(0, 28) + "…" : clip;
                miPasteAndGo.Header = $"Pegar y buscar «{preview}»";
            }
        };

        TxtUrl.ContextMenu = ctx;
    }

    private static string GetNormalizedClipboardOmniboxText()
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                return OmniboxInputResolver.NormalizePastedAddressBarText(Clipboard.GetText());
            }
        }
        catch { }
        return string.Empty;
    }

    private void TxtUrl_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        string? raw = null;
        if (e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true))
            raw = e.SourceDataObject.GetData(DataFormats.UnicodeText, true) as string;
        else if (e.SourceDataObject.GetDataPresent(DataFormats.Text, true))
            raw = e.SourceDataObject.GetData(DataFormats.Text, true) as string;

        if (raw == null) return;

        // Evitar que TextBox de una sola línea recorte al primer salto de línea (\r/\n)
        string normalized = OmniboxInputResolver.NormalizePastedAddressBarText(raw);
        e.CancelCommand();
        e.Handled = true;

        _suppressInlineAutocomplete = true;
        _userNavigatedOmniboxSelection = false;

        string current = TxtUrl.Text ?? string.Empty;
        int start = Math.Clamp(TxtUrl.SelectionStart, 0, current.Length);
        int len = Math.Clamp(TxtUrl.SelectionLength, 0, current.Length - start);

        string updated = string.Concat(current.AsSpan(0, start), normalized, current.AsSpan(start + len));
        int newCaret = start + normalized.Length;

        _isUpdatingOmniboxTextProgrammatically = true;
        try
        {
            TxtUrl.Text = updated;
            TxtUrl.SelectionStart = Math.Min(newCaret, TxtUrl.Text.Length);
            TxtUrl.SelectionLength = 0;
        }
        finally
        {
            _isUpdatingOmniboxTextProgrammatically = false;
        }

        string query = updated.Trim();
        if (string.IsNullOrEmpty(query))
        {
            _omniboxLiveSuggestCts?.Cancel();
            PopupOmniboxSuggestions.IsOpen = false;
            return;
        }

        if (TxtUrl.IsKeyboardFocusWithin)
        {
            bool isPrivate = _isGuestSession || (_activeTab?.IsIncognito == true);
            var localHistory = isPrivate ? Array.Empty<HistoryEntry>() : HistoryManager.GetRecentSnapshot(2500);
            var localBookmarks = isPrivate ? (IReadOnlyList<BookmarkItem>)Array.Empty<BookmarkItem>() : BookmarkManager.Bookmarks.ToArray();
            _ = RefreshOmniboxSuggestionsAsync(query, localHistory, localBookmarks, skipInitialDebounce: true);
        }
    }

    private void BadgeGoogleOmnibox_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TxtUrl.Focus();
        TxtUrl.SelectAll();
    }

    private void TxtUrl_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!TxtUrl.IsKeyboardFocusWithin)
        {
            TxtUrl.Focus();
            TxtUrl.SelectAll();
            if (e.ChangedButton == MouseButton.Left)
            {
                e.Handled = true;
            }
        }
    }

    private void TxtUrl_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _userNavigatedOmniboxSelection = false;
        UpdateSecurityIndicatorUI();
        string current = TxtUrl.Text.Trim();
        if (!string.IsNullOrEmpty(current) &&
            !current.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !current.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            bool isPrivate = _isGuestSession || (_activeTab?.IsIncognito == true);
            var localHistory = isPrivate ? Array.Empty<HistoryEntry>() : HistoryManager.GetRecentSnapshot(2500);
            var localBookmarks = isPrivate ? (IReadOnlyList<BookmarkItem>)Array.Empty<BookmarkItem>() : BookmarkManager.Bookmarks.ToArray();
            _ = RefreshOmniboxSuggestionsAsync(current, localHistory, localBookmarks, skipInitialDebounce: true);
        }
    }

    private void TxtUrl_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _omniboxLiveSuggestCts?.Cancel();
        PopupOmniboxSuggestions.IsOpen = false;
        UpdateSecurityIndicatorUI();
    }

    private void TxtUrl_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingOmniboxTextProgrammatically || !TxtUrl.IsKeyboardFocusWithin || _omniboxTextChangedDepth > 0)
            return;

        _omniboxTextChangedDepth++;
        try
        {
            _userNavigatedOmniboxSelection = false;
            string rawText = TxtUrl.Text;
            if (rawText.IndexOfAny(new[] { '\r', '\n', '\t' }) >= 0)
            {
                string collapsed = OmniboxInputResolver.NormalizePastedAddressBarText(rawText);
                _isUpdatingOmniboxTextProgrammatically = true;
                try
                {
                    TxtUrl.Text = collapsed;
                    TxtUrl.SelectionStart = collapsed.Length;
                    TxtUrl.SelectionLength = 0;
                }
                finally
                {
                    _isUpdatingOmniboxTextProgrammatically = false;
                }
                rawText = collapsed;
            }

            string query = rawText.Trim();
            if (string.IsNullOrEmpty(query))
            {
                _omniboxLiveSuggestCts?.Cancel();
                PopupOmniboxSuggestions.IsOpen = false;
                return;
            }

            bool isPrivate = _isGuestSession || (_activeTab?.IsIncognito == true);
            var localHistory = isPrivate
                ? Array.Empty<HistoryEntry>()
                : HistoryManager.GetRecentSnapshot(2500);
            var localBookmarks = isPrivate
                ? (IReadOnlyList<BookmarkItem>)Array.Empty<BookmarkItem>()
                : BookmarkManager.Bookmarks.ToArray();

            // Verificar que el cambio sea estrictamente una sola tecla al final del texto antes de autocompletar en línea.
            bool isForwardAppendAtEnd = false;
            if (e.Changes.Count == 1)
            {
                var change = e.Changes.First();
                isForwardAppendAtEnd = change.AddedLength == 1 &&
                                       change.RemovedLength == 0 &&
                                       (change.Offset + change.AddedLength == rawText.Length);
            }

            if (!_suppressInlineAutocomplete && isForwardAppendAtEnd && TxtUrl.SelectionLength == 0 && !rawText.EndsWith(' '))
            {
                string? match = OmniboxSuggestionService.GetInlineAutocompleteMatch(rawText, localHistory, localBookmarks);
                if (!string.IsNullOrEmpty(match) &&
                    match.StartsWith(rawText, StringComparison.OrdinalIgnoreCase) &&
                    match.Length > rawText.Length)
                {
                    int userLen = rawText.Length;
                    string predicted = rawText + match.Substring(userLen);

                    _isUpdatingOmniboxTextProgrammatically = true;
                    TxtUrl.Text = predicted;
                    TxtUrl.SelectionStart = userLen;
                    TxtUrl.SelectionLength = predicted.Length - userLen;
                    _isUpdatingOmniboxTextProgrammatically = false;
                }
            }
            _suppressInlineAutocomplete = false;

            _ = RefreshOmniboxSuggestionsAsync(query, localHistory, localBookmarks, skipInitialDebounce: false);
        }
        finally
        {
            _omniboxTextChangedDepth--;
        }
    }

    private async Task RefreshOmniboxSuggestionsAsync(
        string query,
        IReadOnlyList<HistoryEntry>? localHistory = null,
        IReadOnlyList<BookmarkItem>? localBookmarks = null,
        bool skipInitialDebounce = false)
    {
        _omniboxLiveSuggestCts?.Cancel();
        var cts = new CancellationTokenSource();
        _omniboxLiveSuggestCts = cts;
        var token = cts.Token;

        // Debounce inicial de 60 ms para escritura continua: si el usuario escribe seguido, no saturamos la UI
        if (!skipInitialDebounce)
        {
            try
            {
                await Task.Delay(60, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        if (token.IsCancellationRequested || !TxtUrl.IsKeyboardFocusWithin) return;

        string engineName = SettingsManager.Current.DefaultSearchEngine;
        bool isPrivate = _isGuestSession || (_activeTab?.IsIncognito == true);

        localHistory ??= isPrivate
            ? Array.Empty<HistoryEntry>()
            : HistoryManager.GetRecentSnapshot(2500);
        localBookmarks ??= isPrivate
            ? (IReadOnlyList<BookmarkItem>)Array.Empty<BookmarkItem>()
            : BookmarkManager.Bookmarks.ToArray();

        try
        {
            // 1. Construir sugerencias locales fuera del hilo UI usando los campos precalculados de HistoryEntry
            var initialList = await Task.Run(() => OmniboxSuggestionService.BuildSuggestions(
                query,
                localHistory,
                localBookmarks,
                liveGoogleSuggestions: null,
                searchEngineName: engineName,
                cancellationToken: token), token);

            if (token.IsCancellationRequested || !TxtUrl.IsKeyboardFocusWithin || _userNavigatedOmniboxSelection) return;
            ApplyOmniboxSuggestionsToPopup(initialList);

            // 2. Debounce de 100 ms y consulta al motor de búsqueda configurado (respetando privacidad e incógnito)
            if (isPrivate || !SettingsManager.Current.EnableSearchSuggestions)
                return;

            await Task.Delay(100, token);
            if (token.IsCancellationRequested || !TxtUrl.IsKeyboardFocusWithin || _userNavigatedOmniboxSelection) return;

            var liveSuggestions = await OmniboxSuggestionService.FetchSearchSuggestionsAsync(query, engineName, token);
            if (token.IsCancellationRequested || !TxtUrl.IsKeyboardFocusWithin || liveSuggestions.Count == 0 || _userNavigatedOmniboxSelection)
                return;

            var combinedList = await Task.Run(() => OmniboxSuggestionService.BuildSuggestions(
                query,
                localHistory,
                localBookmarks,
                liveGoogleSuggestions: liveSuggestions,
                searchEngineName: engineName,
                cancellationToken: token), token);

            if (token.IsCancellationRequested || !TxtUrl.IsKeyboardFocusWithin || _userNavigatedOmniboxSelection) return;
            ApplyOmniboxSuggestionsToPopup(combinedList);
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void ApplyOmniboxSuggestionsToPopup(List<OmniboxSuggestionItem> items)
    {
        if (items == null || items.Count == 0)
        {
            _omniboxSuggestions.Clear();
            PopupOmniboxSuggestions.IsOpen = false;
            return;
        }

        // Actualización in-situ para reutilizar los contenedores visuales de WPF y evitar destrucción masiva del árbol visual
        int targetCount = items.Count;
        for (int i = 0; i < targetCount; i++)
        {
            items[i].IsSelected = (i == 0);
            if (i < _omniboxSuggestions.Count)
            {
                _omniboxSuggestions[i] = items[i];
            }
            else
            {
                _omniboxSuggestions.Add(items[i]);
            }
        }

        while (_omniboxSuggestions.Count > targetCount)
        {
            _omniboxSuggestions.RemoveAt(_omniboxSuggestions.Count - 1);
        }

        _selectedOmniboxIndex = 0;
        PopupOmniboxSuggestions.IsOpen = _omniboxSuggestions.Count > 0 && TxtUrl.IsKeyboardFocusWithin;
    }

    private void TxtUrl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back || e.Key == Key.Delete)
        {
            _suppressInlineAutocomplete = true;

            if (TxtUrl.SelectionLength > 0 && TxtUrl.SelectionStart + TxtUrl.SelectionLength == TxtUrl.Text.Length)
            {
                e.Handled = true;
                int start = TxtUrl.SelectionStart;
                _isUpdatingOmniboxTextProgrammatically = true;
                TxtUrl.Text = TxtUrl.Text.Substring(0, start);
                TxtUrl.SelectionStart = start;
                TxtUrl.SelectionLength = 0;
                _isUpdatingOmniboxTextProgrammatically = false;
                _ = RefreshOmniboxSuggestionsAsync(TxtUrl.Text.Trim());
                return;
            }
        }
        else if (e.Key == Key.Right || e.Key == Key.Tab || e.Key == Key.End)
        {
            if (TxtUrl.SelectionLength > 0 && TxtUrl.SelectionStart + TxtUrl.SelectionLength == TxtUrl.Text.Length)
            {
                e.Handled = true;
                TxtUrl.SelectionStart = TxtUrl.Text.Length;
                TxtUrl.SelectionLength = 0;
                return;
            }
        }
        else if (e.Key == Key.Escape)
        {
            if (TxtUrl.SelectionLength > 0 && TxtUrl.SelectionStart + TxtUrl.SelectionLength == TxtUrl.Text.Length)
            {
                e.Handled = true;
                int start = TxtUrl.SelectionStart;
                _isUpdatingOmniboxTextProgrammatically = true;
                TxtUrl.Text = TxtUrl.Text.Substring(0, start);
                TxtUrl.SelectionStart = start;
                TxtUrl.SelectionLength = 0;
                _isUpdatingOmniboxTextProgrammatically = false;
                PopupOmniboxSuggestions.IsOpen = false;
                return;
            }
            if (PopupOmniboxSuggestions.IsOpen)
            {
                e.Handled = true;
                PopupOmniboxSuggestions.IsOpen = false;
                return;
            }
            string currentUrl = _activeTab?.Url ?? "";
            if (!string.Equals(TxtUrl.Text, currentUrl, StringComparison.Ordinal))
            {
                e.Handled = true;
                _isUpdatingOmniboxTextProgrammatically = true;
                TxtUrl.Text = currentUrl;
                TxtUrl.SelectAll();
                _isUpdatingOmniboxTextProgrammatically = false;
                return;
            }
        }
        else
        {
            _suppressInlineAutocomplete = false;
        }

        if (!PopupOmniboxSuggestions.IsOpen || _omniboxSuggestions.Count == 0)
        {
            return;
        }

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            MoveOmniboxSelection(+1);
        }
        else if (e.Key == Key.Up)
        {
            e.Handled = true;
            MoveOmniboxSelection(-1);
        }
    }

    private void MoveOmniboxSelection(int delta)
    {
        if (_omniboxSuggestions.Count == 0) return;

        _userNavigatedOmniboxSelection = true;
        _selectedOmniboxIndex = (_selectedOmniboxIndex + delta + _omniboxSuggestions.Count) % _omniboxSuggestions.Count;
        for (int i = 0; i < _omniboxSuggestions.Count; i++)
        {
            _omniboxSuggestions[i].IsSelected = (i == _selectedOmniboxIndex);
        }

        var selected = _omniboxSuggestions[_selectedOmniboxIndex];
        _isUpdatingOmniboxTextProgrammatically = true;
        TxtUrl.Text = selected.TargetInputOrUrl;
        TxtUrl.CaretIndex = TxtUrl.Text.Length;
        _isUpdatingOmniboxTextProgrammatically = false;
    }

    private void OmniboxSuggestionRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Si el clic se originó sobre el botón ✕ de eliminar sugerencia, no navegar
        if (e.OriginalSource is DependencyObject dep && FindVisualParent<Button>(dep) != null)
        {
            return;
        }

        if (sender is FrameworkElement fe && fe.DataContext is OmniboxSuggestionItem item)
        {
            e.Handled = true;
            PopupOmniboxSuggestions.IsOpen = false;
            NavigateOmniboxInput(item.TargetInputOrUrl);
        }
    }

    private void BtnDeleteOmniboxSuggestion_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button btn && btn.Tag is OmniboxSuggestionItem item && !string.IsNullOrEmpty(item.HistoryEntryId))
        {
            e.Handled = true;
            HistoryManager.DeleteEntry(item.HistoryEntryId);
            _omniboxSuggestions.Remove(item);
            if (_omniboxSuggestions.Count == 0)
            {
                PopupOmniboxSuggestions.IsOpen = false;
            }
        }
    }

    private void TxtUrl_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _activeTab?.WebView == null) return;

        e.Handled = true;
        _omniboxLiveSuggestCts?.Cancel();

        string input = TxtUrl.Text.Trim();
        if (PopupOmniboxSuggestions.IsOpen &&
            _selectedOmniboxIndex > 0 &&
            _selectedOmniboxIndex < _omniboxSuggestions.Count)
        {
            input = _omniboxSuggestions[_selectedOmniboxIndex].TargetInputOrUrl.Trim();
        }

        PopupOmniboxSuggestions.IsOpen = false;
        NavigateOmniboxInput(input);
    }

    private void NavigateOmniboxInput(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return;

        string trimmedCmd = OmniboxInputResolver.NormalizePastedAddressBarText(input).Trim();
        if (trimmedCmd.Equals("lex://downloads", StringComparison.OrdinalIgnoreCase) ||
            trimmedCmd.Equals("lex:downloads", StringComparison.OrdinalIgnoreCase))
        {
            OpenDownloadsWindow();
            return;
        }
        if (trimmedCmd.Equals("lex://history", StringComparison.OrdinalIgnoreCase) ||
            trimmedCmd.Equals("lex:history", StringComparison.OrdinalIgnoreCase))
        {
            OpenHistory();
            return;
        }
        if (trimmedCmd.Equals("lex://settings", StringComparison.OrdinalIgnoreCase) ||
            trimmedCmd.Equals("lex:settings", StringComparison.OrdinalIgnoreCase))
        {
            OpenSettings("General");
            return;
        }
        if (trimmedCmd.Equals("lex://vault", StringComparison.OrdinalIgnoreCase) ||
            trimmedCmd.Equals("lex:vault", StringComparison.OrdinalIgnoreCase) ||
            trimmedCmd.Equals("lex://passwords", StringComparison.OrdinalIgnoreCase))
        {
            BtnPasswordVault_Click(this, new RoutedEventArgs());
            return;
        }

        if (_activeTab?.WebView == null) return;

        string targetUrl = OmniboxInputResolver.ResolveNavigationTarget(input);
        if (string.IsNullOrWhiteSpace(targetUrl)) return;

        _isUpdatingOmniboxTextProgrammatically = true;
        TxtUrl.Text = targetUrl;
        _isUpdatingOmniboxTextProgrammatically = false;

        string finalNavUrl = PdfStudioService.IsPdfTarget(targetUrl)
            ? PdfStudioService.GetViewerUrl(targetUrl)
            : targetUrl;

        if (_activeTab.WebView.CoreWebView2 != null)
        {
            ResumeTab(_activeTab);
            _activeTab.WebView.CoreWebView2.Navigate(finalNavUrl);
            _activeTab.WebView.Focus();
        }
        else
        {
            _activeTab.Url = finalNavUrl;
            _activeTab.IsNewTab = false;
            _activeTab.IsLazyLoaded = false;
            _ = EnsureDeferredTabInitializedAndNavigateAsync(_activeTab);
        }
    }

    internal static bool ShouldShowOpenPdfEditorPill(string? activeTabUrl, bool isNewTab)
    {
        if (isNewTab || string.IsNullOrWhiteSpace(activeTabUrl))
            return false;

        return !PdfStudioService.IsInternalViewerPage(activeTabUrl) &&
               PdfStudioService.IsPdfTarget(activeTabUrl);
    }

    private void PillPdfEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab == null || _activeTab.IsDisposed || _activeTab.WebView?.CoreWebView2 == null)
            return;

        string? targetUrl = _activeTab.CurrentUri?.AbsoluteUri ?? _activeTab.Url;
        if (string.IsNullOrWhiteSpace(targetUrl) || !PdfStudioService.IsPdfTarget(targetUrl))
            return;

        string viewerUrl = PdfStudioService.GetViewerUrl(targetUrl);
        _activeTab.WebView.CoreWebView2.Navigate(viewerUrl);
    }

    private void UpdateSecurityIndicatorUI()
    {
        if (TxtSecurityIcon == null || BadgeGoogleOmnibox == null) return;
        string url = _activeTab?.Url ?? "";
        bool isTypingOrNewTab = _activeTab == null || _activeTab.IsNewTab || string.IsNullOrWhiteSpace(url) || (TxtUrl != null && TxtUrl.IsKeyboardFocusWithin);

        if (PillPdfEditor != null)
        {
            PillPdfEditor.Visibility = ShouldShowOpenPdfEditorPill(url, _activeTab?.IsNewTab ?? true)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        if (isTypingOrNewTab)
        {
            BadgeGoogleOmnibox.Visibility = Visibility.Visible;
            TxtSecurityIcon.Visibility = Visibility.Collapsed;
        }
        else if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            BadgeGoogleOmnibox.Visibility = Visibility.Collapsed;
            TxtSecurityIcon.Visibility = Visibility.Visible;
            TxtSecurityIcon.Text = "🔒";
            TxtSecurityIcon.Foreground = BrushHttpsSecure;
            TxtSecurityIcon.ToolTip = "Conexión cifrada segura (HTTPS)";
        }
        else if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            BadgeGoogleOmnibox.Visibility = Visibility.Collapsed;
            TxtSecurityIcon.Visibility = Visibility.Visible;
            TxtSecurityIcon.Text = "📄";
            TxtSecurityIcon.Foreground = Core.BrowserThemeManager.GetThemeBrush(this, "PanelTextMuted", BrushHttpsSecure);
            TxtSecurityIcon.ToolTip = "Archivo local";
        }
        else
        {
            BadgeGoogleOmnibox.Visibility = Visibility.Collapsed;
            TxtSecurityIcon.Visibility = Visibility.Visible;
            TxtSecurityIcon.Text = "⚠️";
            TxtSecurityIcon.Foreground = BrushHttpWarning;
            TxtSecurityIcon.ToolTip = "Conexión no cifrada (HTTP)";
        }
    }

    private void UpdateNavigationButtons()
    {
        if (_activeTab?.WebView?.CoreWebView2 != null)
        {
            BtnBack.IsEnabled = _activeTab.WebView.CoreWebView2.CanGoBack;
            BtnForward.IsEnabled = _activeTab.WebView.CoreWebView2.CanGoForward;
        }
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.WebView?.CoreWebView2?.CanGoBack == true)
            _activeTab.WebView.CoreWebView2.GoBack();
    }

    private void BtnForward_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.WebView?.CoreWebView2?.CanGoForward == true)
            _activeTab.WebView.CoreWebView2.GoForward();
    }

    private void BtnBack_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (BtnBack.IsEnabled)
            _ = ShowNavigationHistoryMenuAsync(BtnBack, forward: false);
    }

    private void BtnForward_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (BtnForward.IsEnabled)
            _ = ShowNavigationHistoryMenuAsync(BtnForward, forward: true);
    }

    private async Task ShowNavigationHistoryMenuAsync(FrameworkElement anchor, bool forward)
    {
        var tab = _activeTab;
        var core = tab?.WebView?.CoreWebView2;
        if (tab == null || tab.IsDisposed || core == null || IsLocked)
            return;

        if ((forward && !core.CanGoForward) || (!forward && !core.CanGoBack))
            return;

        string? json;
        try
        {
            json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
        }
        catch
        {
            return;
        }

        if (_isWindowClosing || tab.IsDisposed || _activeTab != tab || tab.WebView?.CoreWebView2 != core)
            return;

        var items = NavigationHistoryMenuBuilder.ParseDevToolsHistoryJson(json, forward, maxItems: 20);
        if (items.Count == 0)
            return;

        CloseOpenToolbarPopups();

        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MaxWidth = 360
        };
        if (TryFindResource("LexThemedContextMenu") is Style ctxStyle)
            menu.Style = ctxStyle;

        var itemStyle = TryFindResource("LexThemedMenuItem") as Style;
        var titleBrush = Core.BrowserThemeManager.GetThemeBrush(this, "PanelTextStrong", Brushes.White);
        var hostBrush = Core.BrowserThemeManager.GetThemeBrush(this, "PanelTextSubtle", Brushes.Gray);

        foreach (var entry in items)
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical };
            stack.Children.Add(new TextBlock
            {
                Text = entry.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = titleBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 310
            });
            stack.Children.Add(new TextBlock
            {
                Text = entry.HostDisplay,
                FontSize = 10.5,
                Foreground = hostBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 310,
                Margin = new Thickness(0, 1, 0, 0)
            });

            var mi = new MenuItem
            {
                Header = stack,
                ToolTip = string.IsNullOrWhiteSpace(entry.Url) || entry.Url.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase)
                    ? entry.Title
                    : entry.Url
            };
            if (itemStyle != null) mi.Style = itemStyle;

            var captured = entry;
            mi.Click += async (_, _) =>
            {
                if (_isWindowClosing || tab.IsDisposed || tab.WebView?.CoreWebView2 != core) return;
                try
                {
                    string paramJson = System.Text.Json.JsonSerializer.Serialize(new { entryId = captured.EntryId });
                    await core.CallDevToolsProtocolMethodAsync("Page.navigateToHistoryEntry", paramJson);
                }
                catch
                {
                    try
                    {
                        for (int s = 0; s < captured.StepDelta; s++)
                        {
                            if (forward)
                            {
                                if (core.CanGoForward) core.GoForward();
                            }
                            else
                            {
                                if (core.CanGoBack) core.GoBack();
                            }
                        }
                    }
                    catch { }
                }
            };

            menu.Items.Add(mi);
        }

        menu.IsOpen = true;
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab != null)
        {
            RecordUserReloadAndCheckCompat(_activeTab);
            _activeTab.WebView?.CoreWebView2?.Reload();
        }
    }

    private void BtnHome_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.WebView?.CoreWebView2 != null)
        {
            CloseOpenToolbarPopups();
            _activeTab.WebView.CoreWebView2.Stop();
            _activeTab.IsNewTab = true;
            _activeTab.Url = "";
            _activeTab.Title = _activeTab.IsGuest ? "Modo Invitado" : (_activeTab.IsIncognito ? "Nueva pestaña incógnito" : "Nueva pestaña");
            _activeTab.PendingNotificationRequest = null;
            _isUpdatingOmniboxTextProgrammatically = true;
            TxtUrl.Text = "";
            _isUpdatingOmniboxTextProgrammatically = false;
            _activeTab.WebView.NavigateToString(NewTabPage.GetHtml(_activeTab.IsIncognito, isGuest: _activeTab.IsGuest));
            UpdateSecurityIndicatorUI();
            UpdateShieldBadgeText();
            UpdateVolumeBoosterUI();
            UpdateMediaSnifferUI();
            if (PillTranslateIndicator != null) PillTranslateIndicator.Visibility = Visibility.Collapsed;
            if (PillNotificationPermission != null) PillNotificationPermission.Visibility = Visibility.Collapsed;
            UpdateNavigationButtons();
        }
    }

    #region Site Permissions & Security Info

    private bool _isUpdatingSitePermissionsUI;

    private async void BtnSecurityInfo_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        await ToggleSitePermissionsPopupAsync();
    }

    private void BtnCloseSitePermissions_Click(object sender, RoutedEventArgs e)
    {
        if (PopupSitePermissions != null)
            PopupSitePermissions.IsOpen = false;
    }

    private async Task ToggleSitePermissionsPopupAsync()
    {
        if (PopupSitePermissions == null) return;
        if (PopupSitePermissions.IsOpen)
        {
            PopupSitePermissions.IsOpen = false;
            return;
        }

        var uri = _activeTab?.CurrentUri;
        if (uri == null || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        string host = uri.Host;
        if (TxtSitePermHost != null) TxtSitePermHost.Text = host;

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            if (TxtSitePermSecurityBadge != null) TxtSitePermSecurityBadge.Text = "🔒";
            if (TxtSitePermStatus != null)
            {
                TxtSitePermStatus.Text = "La conexión es segura";
                TxtSitePermStatus.Foreground = BrushHttpsSecure;
            }
        }
        else
        {
            if (TxtSitePermSecurityBadge != null) TxtSitePermSecurityBadge.Text = "⚠️";
            if (TxtSitePermStatus != null)
            {
                TxtSitePermStatus.Text = "La conexión no es segura";
                TxtSitePermStatus.Foreground = BrushHttpWarning;
            }
        }

        _isUpdatingSitePermissionsUI = true;
        try
        {
            var core = _activeTab?.WebView?.CoreWebView2;
            if (core != null)
            {
                var nonDefault = await core.Profile.GetNonDefaultPermissionSettingsAsync();

                var micState = ResolvePermissionState(nonDefault, CoreWebView2PermissionKind.Microphone, uri);
                SetComboPermissionState(CmbPermMicrophone, micState);

                var camState = ResolvePermissionState(nonDefault, CoreWebView2PermissionKind.Camera, uri);
                SetComboPermissionState(CmbPermCamera, camState);

                var notifState = ResolvePermissionState(nonDefault, CoreWebView2PermissionKind.Notifications, uri);
                SetComboPermissionState(CmbPermNotifications, notifState);
            }
        }
        catch { }
        finally
        {
            _isUpdatingSitePermissionsUI = false;
        }

        if (TxtSitePermHint != null) TxtSitePermHint.Visibility = Visibility.Collapsed;
        PopupSitePermissions.IsOpen = true;
    }

    private static bool OriginMatchesUri(string? origin, Uri uri)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var o)) return false;
        return string.Equals(o.Scheme, uri.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(o.Host, uri.Host, StringComparison.OrdinalIgnoreCase)
            && o.Port == uri.Port;
    }

    private static CoreWebView2PermissionState ResolvePermissionState(
        IReadOnlyList<CoreWebView2PermissionSetting>? settings,
        CoreWebView2PermissionKind kind,
        Uri uri)
    {
        if (settings == null || settings.Count == 0) return CoreWebView2PermissionState.Default;

        var matches = settings
            .Where(s => s.PermissionKind == kind && OriginMatchesUri(s.PermissionOrigin, uri))
            .ToList();

        if (matches.Count == 0) return CoreWebView2PermissionState.Default;
        if (matches.Any(s => s.PermissionState == CoreWebView2PermissionState.Deny)) return CoreWebView2PermissionState.Deny;
        if (matches.Any(s => s.PermissionState == CoreWebView2PermissionState.Allow)) return CoreWebView2PermissionState.Allow;
        return CoreWebView2PermissionState.Default;
    }

    private static void SetComboPermissionState(ComboBox? cmb, CoreWebView2PermissionState state)
    {
        if (cmb == null) return;
        string tag = state switch
        {
            CoreWebView2PermissionState.Allow => "Allow",
            CoreWebView2PermissionState.Deny => "Deny",
            _ => "Default"
        };
        foreach (ComboBoxItem item in cmb.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                cmb.SelectedItem = item;
                return;
            }
        }
        if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
    }

    private static CoreWebView2PermissionState ParsePermissionState(string? tag) => tag switch
    {
        "Allow" => CoreWebView2PermissionState.Allow,
        "Deny" => CoreWebView2PermissionState.Deny,
        _ => CoreWebView2PermissionState.Default
    };

    private static async Task SafeSetPermissionStateAsync(CoreWebView2 core, CoreWebView2PermissionKind kind, Uri uri, CoreWebView2PermissionState state)
    {
        if (core?.Profile == null) return;
        string originStandard = $"{uri.Scheme}://{uri.Host}";
        try
        {
            await core.Profile.SetPermissionStateAsync(kind, originStandard, state);
        }
        catch { }

        string originAuth = $"{uri.Scheme}://{uri.Authority}";
        if (!string.Equals(originStandard, originAuth, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await core.Profile.SetPermissionStateAsync(kind, originAuth, state);
            }
            catch { }
        }

        if (string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await core.Profile.SetPermissionStateAsync(kind, $"https://{uri.Host}:443", state);
            }
            catch { }
        }

        try
        {
            var existing = await core.Profile.GetNonDefaultPermissionSettingsAsync();
            foreach (var s in existing)
            {
                if (s.PermissionKind == kind && OriginMatchesUri(s.PermissionOrigin, uri))
                {
                    try { await core.Profile.SetPermissionStateAsync(kind, s.PermissionOrigin, state); } catch { }
                }
            }
        }
        catch { }
    }

    private async void CmbPerm_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSitePermissionsUI) return;
        var uri = _activeTab?.CurrentUri;
        var core = _activeTab?.WebView?.CoreWebView2;
        if (uri == null || core == null) return;

        try
        {
            if (sender == CmbPermMicrophone && CmbPermMicrophone.SelectedItem is ComboBoxItem itemMic)
            {
                var state = ParsePermissionState(itemMic.Tag?.ToString());
                await SafeSetPermissionStateAsync(core, CoreWebView2PermissionKind.Microphone, uri, state);
            }
            else if (sender == CmbPermCamera && CmbPermCamera.SelectedItem is ComboBoxItem itemCam)
            {
                var state = ParsePermissionState(itemCam.Tag?.ToString());
                await SafeSetPermissionStateAsync(core, CoreWebView2PermissionKind.Camera, uri, state);
            }
            else if (sender == CmbPermNotifications && CmbPermNotifications.SelectedItem is ComboBoxItem itemNotif)
            {
                var state = ParsePermissionState(itemNotif.Tag?.ToString());
                await SafeSetPermissionStateAsync(core, CoreWebView2PermissionKind.Notifications, uri, state);
                string origin = $"{uri.Scheme}://{uri.Authority}";
                if (state == CoreWebView2PermissionState.Allow)
                    NotificationPermissionManager.SetSiteMode(origin, SiteNotificationMode.Allow, _activeTab?.IsIncognito ?? false);
                else if (state == CoreWebView2PermissionState.Deny)
                    NotificationPermissionManager.SetSiteMode(origin, SiteNotificationMode.Block, _activeTab?.IsIncognito ?? false);
                else
                    NotificationPermissionManager.SetSiteMode(origin, SiteNotificationMode.Ask, _activeTab?.IsIncognito ?? false);
            }

            if (TxtSitePermHint != null)
            {
                TxtSitePermHint.Text = "Permiso actualizado. Recarga la página para aplicar.";
                TxtSitePermHint.Visibility = Visibility.Visible;
            }
        }
        catch { }
    }

    private async void BtnResetSitePermissions_Click(object sender, RoutedEventArgs e)
    {
        var uri = _activeTab?.CurrentUri;
        var core = _activeTab?.WebView?.CoreWebView2;
        if (uri == null || core == null) return;

        try
        {
            await SafeSetPermissionStateAsync(core, CoreWebView2PermissionKind.Microphone, uri, CoreWebView2PermissionState.Default);
            await SafeSetPermissionStateAsync(core, CoreWebView2PermissionKind.Camera, uri, CoreWebView2PermissionState.Default);
            await SafeSetPermissionStateAsync(core, CoreWebView2PermissionKind.Notifications, uri, CoreWebView2PermissionState.Default);

            string origin = $"{uri.Scheme}://{uri.Authority}";
            NotificationPermissionManager.SetSiteMode(origin, SiteNotificationMode.Ask, _activeTab?.IsIncognito ?? false);

            _isUpdatingSitePermissionsUI = true;
            try
            {
                SetComboPermissionState(CmbPermMicrophone, CoreWebView2PermissionState.Default);
                SetComboPermissionState(CmbPermCamera, CoreWebView2PermissionState.Default);
                SetComboPermissionState(CmbPermNotifications, CoreWebView2PermissionState.Default);
            }
            finally
            {
                _isUpdatingSitePermissionsUI = false;
            }

            if (TxtSitePermHint != null)
            {
                TxtSitePermHint.Text = "Permisos restablecidos a 'Preguntar'. Recarga la página.";
                TxtSitePermHint.Visibility = Visibility.Visible;
            }
        }
        catch { }
    }

    #endregion
}
