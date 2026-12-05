using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using LexPOS.Core.Models;

namespace LexPOS.Core.Services.Sunat;

public static class SunatFoundationService
{
    public static bool IsValidRuc(string? ruc)
    {
        if (string.IsNullOrWhiteSpace(ruc)) return false;
        string clean = ruc.Trim();
        if (clean.Length != 11) return false;
        foreach (char c in clean)
        {
            if (c < '0' || c > '9') return false;
        }

        string prefix = clean[..2];
        if (prefix != "10" && prefix != "20" && prefix != "15" && prefix != "17")
            return false;

        int[] weights = { 5, 4, 3, 2, 7, 6, 5, 4, 3, 2 };
        int sum = 0;
        for (int i = 0; i < 10; i++)
        {
            sum += (clean[i] - '0') * weights[i];
        }
        int rem = 11 - (sum % 11);
        int expectedDigit = rem == 10 ? 0 : (rem == 11 ? 1 : rem);
        return (clean[10] - '0') == expectedDigit;
    }

    public static (string XmlUbl21, string DigestSha256Base64, string QrPayload) BuildUbl21Envelope(
        SunatSettings config,
        SaleReceiptRecord receipt,
        int igvPercent)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(receipt);

        string invoiceTypeCode = receipt.ReceiptType == ReceiptType.Factura ? "01" : "03";
        string issueDate = DateTimeOffset.FromUnixTimeMilliseconds(receipt.CreatedAtEpochMs)
            .ToLocalTime()
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string issueTime = DateTimeOffset.FromUnixTimeMilliseconds(receipt.CreatedAtEpochMs)
            .ToLocalTime()
            .ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string currency = receipt.BaseCurrency.ToString();

        string opGravadaStr = (receipt.SubtotalCents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        string igvStr = (receipt.TaxIgvCents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        string totalStr = (receipt.TotalCents / 100m).ToString("0.00", CultureInfo.InvariantCulture);

        string customerDocType = invoiceTypeCode == "01" ? "6" : (receipt.CustomerDocument.Length == 8 ? "1" : "0");
        string customerDocNum = string.IsNullOrWhiteSpace(receipt.CustomerDocument) ? "00000000" : receipt.CustomerDocument;

        XNamespace ns = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
        XNamespace cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
        XNamespace cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(ns + "Invoice",
                new XAttribute(XNamespace.Xmlns + "cac", cac.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "cbc", cbc.NamespaceName),
                new XElement(cbc + "UBLVersionID", "2.1"),
                new XElement(cbc + "CustomizationID", "2.0"),
                new XElement(cbc + "ID", receipt.DocumentNumber),
                new XElement(cbc + "IssueDate", issueDate),
                new XElement(cbc + "IssueTime", issueTime),
                new XElement(cbc + "InvoiceTypeCode",
                    new XAttribute("listID", "0101"),
                    invoiceTypeCode),
                new XElement(cbc + "DocumentCurrencyCode", currency),
                new XElement(cac + "AccountingSupplierParty",
                    new XElement(cac + "Party",
                        new XElement(cac + "PartyIdentification",
                            new XElement(cbc + "ID", new XAttribute("schemeID", "6"), config.Ruc)),
                        new XElement(cac + "PartyLegalEntity",
                            new XElement(cbc + "RegistrationName", string.IsNullOrWhiteSpace(config.LegalName) ? config.TradeName : config.LegalName)))),
                new XElement(cac + "AccountingCustomerParty",
                    new XElement(cac + "Party",
                        new XElement(cac + "PartyIdentification",
                            new XElement(cbc + "ID", new XAttribute("schemeID", customerDocType), customerDocNum)),
                        new XElement(cac + "PartyLegalEntity",
                            new XElement(cbc + "RegistrationName", receipt.CustomerName)))),
                new XElement(cac + "TaxTotal",
                    new XElement(cbc + "TaxAmount", new XAttribute("currencyID", currency), igvStr),
                    new XElement(cac + "TaxSubtotal",
                        new XElement(cbc + "TaxableAmount", new XAttribute("currencyID", currency), opGravadaStr),
                        new XElement(cbc + "TaxAmount", new XAttribute("currencyID", currency), igvStr),
                        new XElement(cac + "TaxCategory",
                            new XElement(cbc + "Percent", igvPercent),
                            new XElement(cac + "TaxScheme",
                                new XElement(cbc + "ID", "1000"),
                                new XElement(cbc + "Name", "IGV"))))),
                new XElement(cac + "LegalMonetaryTotal",
                    new XElement(cbc + "LineExtensionAmount", new XAttribute("currencyID", currency), opGravadaStr),
                    new XElement(cbc + "TaxInclusiveAmount", new XAttribute("currencyID", currency), totalStr),
                    new XElement(cbc + "PayableAmount", new XAttribute("currencyID", currency), totalStr))
            )
        );

        int lineIdx = 1;
        foreach (var line in receipt.Lines)
        {
            string lineTotal = (line.LineSubtotalCents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
            doc.Root!.Add(new XElement(cac + "InvoiceLine",
                new XElement(cbc + "ID", lineIdx++),
                new XElement(cbc + "InvoicedQuantity", new XAttribute("unitCode", "NIU"), line.RequestedCount),
                new XElement(cbc + "LineExtensionAmount", new XAttribute("currencyID", currency), lineTotal),
                new XElement(cac + "Item",
                    new XElement(cbc + "Description", $"{line.ProductName} ({line.PresentationLabel})")),
                new XElement(cac + "Price",
                    new XElement(cbc + "PriceAmount", new XAttribute("currencyID", currency),
                        (line.UnitPriceCents / 100m).ToString("0.00", CultureInfo.InvariantCulture)))));
        }

        string xmlText = doc.ToString(SaveOptions.DisableFormatting);
        byte[] hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(xmlText));
        string digestBase64 = Convert.ToBase64String(hashBytes);

        // Formato oficial QR SUNAT: RUC|TipoDoc|Serie|Correlativo|IGV|Total|Fecha|TipoDocCliente|NumDocCliente|Hash
        string[] parts = receipt.DocumentNumber.Split('-', 2);
        string series = parts.Length > 0 ? parts[0] : "B001";
        string corr = parts.Length > 1 ? parts[1] : "1";
        string qr = $"{config.Ruc}|{invoiceTypeCode}|{series}|{corr}|{igvStr}|{totalStr}|{issueDate}|{customerDocType}|{customerDocNum}|{digestBase64}|";

        return (xmlText, digestBase64, qr);
    }
}
