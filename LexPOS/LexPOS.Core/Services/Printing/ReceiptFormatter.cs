using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using LexPOS.Core.Models;
using LexPOS.Core.Security;

namespace LexPOS.Core.Services.Printing;

public static class ReceiptFormatter
{
    public static int ColumnsForPaper(PrinterPaperWidth width) => width switch
    {
        PrinterPaperWidth.Thermal58mm => 32,
        PrinterPaperWidth.Thermal80mm => 48,
        _ => 48
    };

    public static string BuildPlainTicketText(StoreSettings store, SaleReceiptRecord receipt, PrinterPaperWidth width)
    {
        int cols = ColumnsForPaper(width);
        var sb = new StringBuilder();
        string divider = new string('-', cols);

        string biz = TextSanitizer.SanitizeThermalLine(store.BusinessName, cols);
        if (!string.IsNullOrWhiteSpace(biz)) sb.AppendLine(Center(biz, cols));
        if (!string.IsNullOrWhiteSpace(store.RucOrDni))
            sb.AppendLine(Center($"RUC/DNI: {TextSanitizer.SanitizeThermalLine(store.RucOrDni, 20)}", cols));
        if (!string.IsNullOrWhiteSpace(store.Address))
            sb.AppendLine(Center(TextSanitizer.SanitizeThermalLine(store.Address, cols), cols));
        if (!string.IsNullOrWhiteSpace(store.Phone))
            sb.AppendLine(Center($"Tel: {TextSanitizer.SanitizeThermalLine(store.Phone, 24)}", cols));

        sb.AppendLine(divider);
        string docTitle = receipt.ReceiptType switch
        {
            ReceiptType.Factura => "FACTURA ELECTRÓNICA",
            ReceiptType.Boleta => "BOLETA DE VENTA ELECTRÓNICA",
            ReceiptType.Proforma => "PROFORMA / COTIZACIÓN",
            ReceiptType.Comanda => "COMANDA DE COCINA",
            _ => "NOTA DE VENTA"
        };
        sb.AppendLine(Center(docTitle, cols));
        sb.AppendLine(Center(receipt.DocumentNumber, cols));
        if (receipt.IsVoided) sb.AppendLine(Center("*** ANULADA ***", cols));
        sb.AppendLine(divider);

        string dateStr = DateTimeOffset.FromUnixTimeMilliseconds(receipt.CreatedAtEpochMs)
            .ToLocalTime()
            .ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        sb.AppendLine($"Fecha: {dateStr}");
        sb.AppendLine($"Cliente: {TextSanitizer.SanitizeThermalLine(receipt.CustomerName, cols - 9)}");
        if (!string.IsNullOrWhiteSpace(receipt.CustomerDocument))
            sb.AppendLine($"Doc.: {TextSanitizer.SanitizeThermalLine(receipt.CustomerDocument, 20)}");
        sb.AppendLine($"Cajero: {TextSanitizer.SanitizeThermalLine(receipt.CashierDisplayName, cols - 8)}");
        sb.AppendLine(divider);

        foreach (var line in receipt.Lines)
        {
            string title = TextSanitizer.SanitizeThermalLine(line.ProductName, cols);
            sb.AppendLine(title);
            string left = $"  {line.RequestedCount} x {TextSanitizer.SanitizeThermalLine(line.PresentationLabel, 18)}";
            if (line.Mode != SaleLineMode.Presentation)
                left = $"  {TextSanitizer.SanitizeThermalLine(line.PresentationLabel, 24)}";
            string right = PricingAndUnitEngine.FormatMoney(line.LineSubtotalCents, receipt.BaseCurrency);
            sb.AppendLine(TwoColumns(left, right, cols));
        }

        sb.AppendLine(divider);
        if (receipt.DiscountCents > 0)
            sb.AppendLine(TwoColumns("Descuento:", "-" + PricingAndUnitEngine.FormatMoney(receipt.DiscountCents, receipt.BaseCurrency), cols));
        if (receipt.TaxIgvCents > 0)
        {
            sb.AppendLine(TwoColumns("Op. Gravada:", PricingAndUnitEngine.FormatMoney(receipt.SubtotalCents, receipt.BaseCurrency), cols));
            sb.AppendLine(TwoColumns("IGV (18%):", PricingAndUnitEngine.FormatMoney(receipt.TaxIgvCents, receipt.BaseCurrency), cols));
        }
        sb.AppendLine(TwoColumns("TOTAL:", PricingAndUnitEngine.FormatMoney(receipt.TotalCents, receipt.BaseCurrency), cols));
        sb.AppendLine(divider);

        foreach (var p in receipt.Payments)
        {
            string mLabel = p.Method switch
            {
                PaymentMethod.Cash => $"Efectivo ({p.Currency})",
                PaymentMethod.CreditFiado => "Fiado / Crédito",
                _ => $"{p.Method} ({p.Currency})"
            };
            string pAmount = PricingAndUnitEngine.FormatMoney(p.TenderedCents, p.Currency);
            sb.AppendLine(TwoColumns(mLabel, pAmount, cols));
            if (p.Currency != receipt.BaseCurrency)
            {
                decimal rate = (decimal)p.ExchangeRateMicros / PricingAndUnitEngine.MicrosScale;
                sb.AppendLine($"  Equiv. {PricingAndUnitEngine.FormatMoney(p.EquivalentBaseCents, receipt.BaseCurrency)} (TC {rate:0.00})");
            }
        }
        if (receipt.ChangeBaseCents > 0)
            sb.AppendLine(TwoColumns("Vuelto:", PricingAndUnitEngine.FormatMoney(receipt.ChangeBaseCents, receipt.BaseCurrency), cols));

        if (!string.IsNullOrWhiteSpace(receipt.SunatQrPayload))
        {
            sb.AppendLine(divider);
            sb.AppendLine(Center("Representación impresa SUNAT", cols));
            if (!string.IsNullOrWhiteSpace(receipt.SunatHash))
                sb.AppendLine($"Hash: {receipt.SunatHash[..Math.Min(24, receipt.SunatHash.Length)]}");
        }

        if (!string.IsNullOrWhiteSpace(store.FooterNote))
        {
            sb.AppendLine(divider);
            sb.AppendLine(Center(TextSanitizer.SanitizeThermalLine(store.FooterNote, cols), cols));
        }

        sb.AppendLine();
        sb.AppendLine();
        return sb.ToString();
    }

    public static byte[] BuildEscPosPayload(StoreSettings store, SaleReceiptRecord receipt, PrinterPaperWidth width)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc = Encoding.GetEncoding(850); // CP850 para acentos/ñ en ticketeras ESC/POS
        var bytes = new List<byte>
        {
            0x1B, 0x40, // ESC @ Inicializar impresora
            0x1B, 0x74, 0x02 // ESC t 2 Codepage CP850
        };

        string ticketText = BuildPlainTicketText(store, receipt, width);
        bytes.AddRange(enc.GetBytes(ticketText));

        if (store.OpenCashDrawerOnCashSale)
        {
            // ESC p m t1 t2 -> pulso apertura gaveta RJ11
            bytes.AddRange(new byte[] { 0x1B, 0x70, 0x00, 0x19, 0xFA });
        }

        if (store.AutoCutPaper)
        {
            // GS V 66 0 -> feed + corte parcial
            bytes.AddRange(new byte[] { 0x1D, 0x56, 0x42, 0x00 });
        }

        return bytes.ToArray();
    }

    public static string BuildPrintableHtml(StoreSettings store, SaleReceiptRecord receipt, PrinterPaperWidth paperWidth)
    {
        string pageCss = paperWidth switch
        {
            PrinterPaperWidth.Thermal58mm => "width: 58mm; font-size: 11px;",
            PrinterPaperWidth.Thermal80mm => "width: 80mm; font-size: 12px;",
            PrinterPaperWidth.PageA5 => "width: 148mm; font-size: 13px; padding: 14px;",
            _ => "width: 195mm; font-size: 14px; padding: 20px;"
        };

        var rows = new StringBuilder();
        foreach (var l in receipt.Lines)
        {
            rows.AppendLine($"""
                <tr>
                  <td>{TextSanitizer.EscapeHtml(l.ProductName)}<br/><small>{TextSanitizer.EscapeHtml(l.PresentationLabel)}</small></td>
                  <td style="text-align:center;">{l.RequestedCount}</td>
                  <td style="text-align:right;">{TextSanitizer.EscapeHtml(PricingAndUnitEngine.FormatMoney(l.LineSubtotalCents, receipt.BaseCurrency))}</td>
                </tr>
                """);
        }

        string voidTag = receipt.IsVoided ? "<div class='void-banner'>COMPROBANTE ANULADO</div>" : "";
        string dateStr = DateTimeOffset.FromUnixTimeMilliseconds(receipt.CreatedAtEpochMs)
            .ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

        return $$"""
            <!DOCTYPE html>
            <html lang="es">
            <head>
              <meta charset="utf-8" />
              <title>{{TextSanitizer.EscapeHtml(receipt.DocumentNumber)}}</title>
              <style>
                body { font-family: 'Consolas', 'Segoe UI', sans-serif; color: #111827; margin: 0 auto; {{pageCss}} }
                .hdr { text-align: center; border-bottom: 1px dashed #6B7280; padding-bottom: 8px; margin-bottom: 8px; }
                .hdr h2 { margin: 0 0 4px; font-size: 1.15em; }
                .void-banner { background: #FEE2E2; color: #991B1B; text-align: center; font-weight: 800; padding: 4px; margin: 6px 0; }
                table { width: 100%; border-collapse: collapse; margin: 8px 0; }
                th, td { padding: 4px 2px; border-bottom: 1px dotted #D1D5DB; vertical-align: top; }
                th { text-align: left; font-size: 0.9em; color: #374151; }
                .totals { border-top: 1px dashed #6B7280; padding-top: 6px; margin-top: 6px; }
                .tot-row { display: flex; justify-content: space-between; margin: 2px 0; }
                .tot-main { font-weight: 800; font-size: 1.15em; }
                .ftr { text-align: center; margin-top: 12px; border-top: 1px dashed #6B7280; padding-top: 8px; font-size: 0.9em; color: #4B5563; }
                @media print { .no-print { display: none; } }
              </style>
            </head>
            <body>
              <div class="hdr">
                <h2>{{TextSanitizer.EscapeHtml(store.BusinessName)}}</h2>
                {{(string.IsNullOrWhiteSpace(store.RucOrDni) ? "" : $"<div>RUC/DNI: {TextSanitizer.EscapeHtml(store.RucOrDni)}</div>")}}
                {{(string.IsNullOrWhiteSpace(store.Address) ? "" : $"<div>{TextSanitizer.EscapeHtml(store.Address)}</div>")}}
                <div><strong>{{TextSanitizer.EscapeHtml(receipt.ReceiptType.ToString())}} • {{TextSanitizer.EscapeHtml(receipt.DocumentNumber)}}</strong></div>
              </div>
              {{voidTag}}
              <div><strong>Fecha:</strong> {{TextSanitizer.EscapeHtml(dateStr)}}</div>
              <div><strong>Cliente:</strong> {{TextSanitizer.EscapeHtml(receipt.CustomerName)}}</div>
              {{(string.IsNullOrWhiteSpace(receipt.CustomerDocument) ? "" : $"<div><strong>Doc:</strong> {TextSanitizer.EscapeHtml(receipt.CustomerDocument)}</div>")}}
              <div><strong>Cajero:</strong> {{TextSanitizer.EscapeHtml(receipt.CashierDisplayName)}}</div>
              <table>
                <thead><tr><th>Producto</th><th style="text-align:center;">Cant.</th><th style="text-align:right;">Total</th></tr></thead>
                <tbody>{{rows}}</tbody>
              </table>
              <div class="totals">
                {{(receipt.DiscountCents > 0 ? $"<div class='tot-row'><span>Descuento</span><span>-{TextSanitizer.EscapeHtml(PricingAndUnitEngine.FormatMoney(receipt.DiscountCents, receipt.BaseCurrency))}</span></div>" : "")}}
                {{(receipt.TaxIgvCents > 0 ? $"<div class='tot-row'><span>Op. Gravada</span><span>{TextSanitizer.EscapeHtml(PricingAndUnitEngine.FormatMoney(receipt.SubtotalCents, receipt.BaseCurrency))}</span></div><div class='tot-row'><span>IGV</span><span>{TextSanitizer.EscapeHtml(PricingAndUnitEngine.FormatMoney(receipt.TaxIgvCents, receipt.BaseCurrency))}</span></div>" : "")}}
                <div class="tot-row tot-main"><span>TOTAL</span><span>{{TextSanitizer.EscapeHtml(PricingAndUnitEngine.FormatMoney(receipt.TotalCents, receipt.BaseCurrency))}}</span></div>
                {{(receipt.ChangeBaseCents > 0 ? $"<div class='tot-row'><span>Vuelto</span><span>{TextSanitizer.EscapeHtml(PricingAndUnitEngine.FormatMoney(receipt.ChangeBaseCents, receipt.BaseCurrency))}</span></div>" : "")}}
              </div>
              <div class="ftr">
                {{(string.IsNullOrWhiteSpace(receipt.SunatQrPayload) ? "" : $"<div style='word-break:break-all;font-size:0.75em;margin-bottom:6px;'>QR SUNAT: {TextSanitizer.EscapeHtml(receipt.SunatQrPayload)}</div>")}}
                <div>{{TextSanitizer.EscapeHtml(store.FooterNote)}}</div>
              </div>
            </body>
            </html>
            """;
    }

    private static string Center(string text, int cols)
    {
        if (text.Length >= cols) return text[..cols];
        int pad = (cols - text.Length) / 2;
        return new string(' ', pad) + text;
    }

    private static string TwoColumns(string left, string right, int cols)
    {
        int space = cols - left.Length - right.Length;
        if (space < 1)
        {
            int maxLeft = Math.Max(4, cols - right.Length - 1);
            left = left.Length > maxLeft ? left[..maxLeft] : left;
            space = Math.Max(1, cols - left.Length - right.Length);
        }
        return left + new string(' ', space) + right;
    }
}
