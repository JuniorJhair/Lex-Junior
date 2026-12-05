using System;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace LexPOS;

public partial class PrintPreviewWindow : Window
{
    private readonly string _html;
    private readonly string _userDataFolder;

    public PrintPreviewWindow(string html, string title, string userDataFolder)
    {
        InitializeComponent();
        _html = html;
        _userDataFolder = userDataFolder;
        TxtTitle.Text = title;
        Title = $"{title} — Lex Junior POS";
        var work = SystemParameters.WorkArea;
        if (work.Width > 0 && work.Height > 0)
        {
            Width = Math.Min(740, Math.Max(MinWidth, work.Width * 0.90));
            Height = Math.Min(780, Math.Max(MinHeight, work.Height * 0.88));
        }
        Loaded += PrintPreviewWindow_Loaded;
    }

    private async void PrintPreviewWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _userDataFolder);
            await PreviewWebView.EnsureCoreWebView2Async(env);
            PreviewWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            PreviewWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            PreviewWebView.NavigateToString(_html);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo cargar la vista previa:\n{ex.Message}", "Lex Junior POS", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnPrint_Click(object sender, RoutedEventArgs e)
    {
        PreviewWebView.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
