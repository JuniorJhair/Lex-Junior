using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using LexBrowser.Core;
using LexBrowser.UI.Models;
using Microsoft.Web.WebView2.Wpf;

namespace LexBrowser.UI.Views;

public partial class FloatingPipWindow : Window
{
    // ── Pestaña actualmente "viviendo" en el PiP ──────────────────────────
    public BrowserTab? TargetTab { get; private set; }

    // Callback: el usuario pidió volver a la pestaña
    public Action<BrowserTab>? OnReturnToTabRequested { get; set; }

    // Callback: devuelve el WebView2 al BrowserContainer principal
    public Action<BrowserTab>? OnDetachWebView { get; set; }

    private bool _isAttaching = false;

    public FloatingPipWindow()
    {
        InitializeComponent();
        UpdateThemeStyles(SettingsManager.Current?.Theme);

        // Restaurar último tamaño guardado por el usuario
        double savedW = SettingsManager.Current?.FloatingPipWidth ?? 640;
        double savedH = SettingsManager.Current?.FloatingPipHeight ?? 390;
        if (savedW >= 200) Width = savedW;
        if (savedH >= 150) Height = savedH;

        Loaded += FloatingPipWindow_Loaded;
        Closing += FloatingPipWindow_Closing;
        SizeChanged += FloatingPipWindow_SizeChanged;
        PreviewKeyDown += FloatingPipWindow_PreviewKeyDown;
    }

    private void FloatingPipWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || TargetTab == null || TargetTab.IsDisposed)
            return;

        if (TargetTab.OwnerWindow is MainWindow owner)
        {
            Key actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (owner.HandleBrowserShortcutKey(
                    actualKey,
                    Keyboard.Modifiers,
                    TargetTab.WebView?.CoreWebView2,
                    e.IsRepeat,
                    deferWindowMutations: true))
            {
                e.Handled = true;
            }
        }
    }

    public void UpdateThemeStyles(string? theme = null)
        => BrowserThemeManager.ApplyThemeToWindow(this, theme);

    private void FloatingPipWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isAttaching || !IsVisible) return;
        if (WindowState == WindowState.Normal && Width >= 200 && Height >= 150)
        {
            bool isVertical = TargetTab != null && !string.IsNullOrEmpty(TargetTab.Url) && TargetTab.Url.Contains("/shorts/");
            if (!isVertical)
            {
                SettingsManager.Current.FloatingPipWidth = Width;
                SettingsManager.Current.FloatingPipHeight = Height;
                SettingsManager.Save(notify: false);
            }
        }
    }

    private void FloatingPipWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // Posicionar en esquina inferior derecha
        var workArea = WindowScreenHelper.GetWorkAreaForWindow(this);
        Left = workArea.Right - Width - 24;
        Top = workArea.Bottom - Height - 24;
    }

    private void FloatingPipWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Nunca cerrar la ventana; pausar el video y ocultarla para reusar
        e.Cancel = true;
        SendJsCommand("pause");
        HideAndDetach();
    }

    // ─────────────────────────────────────────────────────────────────────
    // ATTACH: Mueve el WebView2 de la pestaña a la ventana de Página Flotante
    // ─────────────────────────────────────────────────────────────────────
    public void AttachTab(BrowserTab tab)
    {
        _isAttaching = true;
        try
        {
            // Si ya hay otra pestaña, primero devolvemos su WebView
            if (TargetTab != null && TargetTab != tab)
            {
                DetachCurrentWebView();
            }

            TargetTab = tab;

            // Quitar el WebView2 de su padre actual (BrowserContainer)
            var webView = tab.WebView;
            if (webView.Parent is Panel oldParent)
            {
                oldParent.Children.Remove(webView);
            }

            // Insertar el WebView2 real dentro del VideoContainer de la ventana flotante
            // Quitar el WebView del contenedor anterior si tuviera alguno, preservando VideoPlaceholder
            for (int i = VideoContainer.Children.Count - 1; i >= 0; i--)
            {
                if (VideoContainer.Children[i] is WebView2)
                {
                    VideoContainer.Children.RemoveAt(i);
                }
            }
            VideoPlaceholder.Visibility = Visibility.Collapsed;
            VideoContainer.Children.Add(webView);

            // Ajustar dimensiones iniciales según sea video vertical (Shorts) o estándar (conservando el último tamaño elegido por el usuario)
            var workArea = WindowScreenHelper.GetWorkAreaForWindow(this);
            bool isVertical = !string.IsNullOrEmpty(tab.Url) && tab.Url.Contains("/shorts/");
            if (isVertical)
            {
                double w = 420;
                double h = Math.Min(740, workArea.Height - 40);
                Width = w;
                Height = h;
                Left = workArea.Right - w - 24;
                Top = workArea.Bottom - h - 24;
            }
            else
            {
                double w = SettingsManager.Current.FloatingPipWidth >= 200 ? SettingsManager.Current.FloatingPipWidth : 640;
                double h = SettingsManager.Current.FloatingPipHeight >= 150 ? SettingsManager.Current.FloatingPipHeight : 390;
                w = Math.Min(w, workArea.Width - 40);
                h = Math.Min(h, workArea.Height - 40);

                Width = w;
                Height = h;
                Left = Math.Max(workArea.Left, workArea.Right - w - 24);
                Top = Math.Max(workArea.Top, workArea.Bottom - h - 24);
            }

            TxtPipBadge.Text = "🗖 Página Flotante";
            string displayTitle = !string.IsNullOrWhiteSpace(tab.MediaTitle) ? tab.MediaTitle : tab.Title;
            UpdateMediaControls(displayTitle, tab.MediaCurrentTime, tab.MediaDuration, tab.MediaIsPlaying);
        }
        finally
        {
            _isAttaching = false;
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // DETACH: Devuelve el WebView2 al llamador (MainWindow lo reinserta)
    // ─────────────────────────────────────────────────────────────────────
    public void DetachCurrentWebView()
    {
        if (TargetTab == null) return;
        var tab = TargetTab;
        TargetTab = null;

        // Quitar el WebView del VideoContainer preservando VideoPlaceholder
        for (int i = VideoContainer.Children.Count - 1; i >= 0; i--)
        {
            if (VideoContainer.Children[i] is WebView2)
            {
                VideoContainer.Children.RemoveAt(i);
            }
        }
        VideoPlaceholder.Visibility = Visibility.Visible;

        // Notificar a MainWindow para que lo reinserte
        OnDetachWebView?.Invoke(tab);
    }

    public void HideAndDetach()
    {
        DetachCurrentWebView();
        Hide();
    }

    // ─────────────────────────────────────────────────────────────────────
    // Actualizar el título superior de la Página Flotante
    // ─────────────────────────────────────────────────────────────────────
    public void UpdateMediaControls(string title, double currentTime, double duration, bool isPlaying)
    {
        Dispatcher.Invoke(() =>
        {
            if (!string.IsNullOrWhiteSpace(title))
            {
                TxtHeaderTitle.Text = title;
            }
        });
    }

    // ─────────────────────────────────────────────────────────────────────
    // EVENTOS DE UI
    // ─────────────────────────────────────────────────────────────────────

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Solo mover si el clic está en la barra de título u área no interactiva y el botón sigue presionado
        if (e.Source is not Button && e.Source is not Slider && e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            BtnMaximize_Click(sender, e);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;

    private void StartWindowResize(int direction)
    {
        try
        {
            ReleaseCapture();
            var helper = new WindowInteropHelper(this);
            SendMessage(helper.Handle, WM_NCLBUTTONDOWN, (IntPtr)direction, IntPtr.Zero);
        }
        catch { }
    }

    private void ResizeTop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTTOP);
    }

    private void ResizeBottom_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTBOTTOM);
    }

    private void ResizeLeft_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTLEFT);
    }

    private void ResizeRight_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTRIGHT);
    }

    private void ResizeTopLeft_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTTOPLEFT);
    }

    private void ResizeTopRight_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTTOPRIGHT);
    }

    private void ResizeBottomLeft_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTBOTTOMLEFT);
    }

    private void ResizeBottomRight_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTBOTTOMRIGHT);
    }

    private void ResizeCorner_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) StartWindowResize(HTBOTTOMRIGHT);
    }

    private void BtnMaximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
            TxtMaximize.Text = "🗖";
        }
        else
        {
            WindowState = WindowState.Maximized;
            TxtMaximize.Text = "🗗";
        }
    }

    private void BtnSizePresets_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void PresetSize_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.Tag is string tag)
        {
            if (tag == "fullscreen")
            {
                WindowState = WindowState.Maximized;
                TxtMaximize.Text = "🗗";
                return;
            }

            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
                TxtMaximize.Text = "🗖";
            }

            var parts = tag.Split('x');
            if (parts.Length == 2 && double.TryParse(parts[0], out double w) && double.TryParse(parts[1], out double h))
            {
                Width = w;
                Height = h;

                // Mantener dentro del área visible de la pantalla
                var workArea = WindowScreenHelper.GetWorkAreaForWindow(this);
                if (Left + Width > workArea.Right) Left = Math.Max(workArea.Left, workArea.Right - Width - 10);
                if (Top + Height > workArea.Bottom) Top = Math.Max(workArea.Top, workArea.Bottom - Height - 10);
            }
        }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e)
    {
        // Minimizar solo la ventana flotante a la barra de tareas; el video sigue corriendo y NO se cambia de pestaña
        WindowState = WindowState.Minimized;
    }

    private void BtnReturnToTab_Click(object sender, RoutedEventArgs e)
    {
        if (TargetTab != null)
        {
            var tab = TargetTab;
            OnReturnToTabRequested?.Invoke(tab);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        // Al pulsar 'X': se pausa el video y se cierra la ventana flotante, SIN llevar al usuario a la pestaña
        SendJsCommand("pause");
        HideAndDetach();
    }

    // ─────────────────────────────────────────────────────────────────────
    // Enviar comandos JS al WebView2 de la pestaña
    // ─────────────────────────────────────────────────────────────────────
    private void SendJsCommand(string action)
    {
        try
        {
            if (TargetTab?.WebView?.CoreWebView2 == null) return;
            string json = JsonSerializer.Serialize(new { action });
            TargetTab.WebView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch
        {
            // Error silencioso si el WebView fue desechado
        }
    }
}
