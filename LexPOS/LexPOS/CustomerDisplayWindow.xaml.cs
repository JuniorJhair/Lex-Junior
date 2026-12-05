using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace LexPOS;

public sealed record CustomerDisplayLineItem(string Title, string Subtitle, string Amount);

public partial class CustomerDisplayWindow : Window
{
    public CustomerDisplayWindow()
    {
        InitializeComponent();
        var work = SystemParameters.WorkArea;
        if (work.Width > 0 && work.Height > 0)
        {
            Width = Math.Min(780, Math.Max(MinWidth, work.Width * 0.72));
            Height = Math.Min(640, Math.Max(MinHeight, work.Height * 0.78));
        }
    }

    public void UpdateView(
        string businessName,
        string statusText,
        bool isVerifiedSuccess,
        bool isPracticeMode,
        string totalText,
        IReadOnlyList<CustomerDisplayLineItem> items)
    {
        TxtBusinessName.Text = string.IsNullOrWhiteSpace(businessName) ? "Mi Negocio" : businessName;
        TxtBadgeText.Text = string.IsNullOrWhiteSpace(statusText) ? "En espera" : statusText;
        TxtTotalBig.Text = string.IsNullOrWhiteSpace(totalText) ? "S/ 0.00" : totalText;
        TxtPracticeBanner.Visibility = isPracticeMode ? Visibility.Visible : Visibility.Collapsed;

        if (isVerifiedSuccess)
        {
            StatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            StatusBadge.Background = new SolidColorBrush(Color.FromArgb(40, 16, 185, 129));
            TxtBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183));
            TxtSubStatus.Text = "¡Gracias por su compra!";
            TxtFooterHint.Text = "PAGO COMPLETADO";
        }
        else
        {
            StatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            StatusBadge.Background = new SolidColorBrush(Color.FromRgb(26, 37, 61));
            TxtBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252));
            TxtSubStatus.Text = items.Count > 0 ? "Detalle de tu compra" : "Bienvenido • Atento en caja";
            TxtFooterHint.Text = "TOTAL A PAGAR";
        }

        LinesList.ItemsSource = items;
    }
}
