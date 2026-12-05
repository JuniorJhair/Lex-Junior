using System.Globalization;
using System.Text;
using LexPOS.Core.Data;
using LexPOS.Core.Models;
using LexPOS.Core.Security;

namespace LexPOS.Core.Services.Excel;

public enum DuplicateConflictMode
{
    SkipExisting,
    UpdatePricesAndAddStock,
    UpdatePricesAndReplaceStock,
    UpdatePricesOnlyKeepStock
}

public sealed record ImportRowError(int RowNumber, string ProductHint, string ErrorMessage);

public sealed record ValidatedImportProduct(
    int SourceRowNumber,
    bool AlreadyExists,
    long? ExistingProductId,
    string Sku,
    string Name,
    string Category,
    MeasurementUnit BaseUnit,
    long StockBaseUnits,
    long MinStockBaseUnits,
    long AvgCostMicros,
    long BulkPriceCents,
    bool AllowBulkWeight,
    bool AllowSellByMoneyAmount,
    bool IsTaxExempt,
    List<ProductPresentation> Presentations,
    string? InitialBatchCode,
    string? InitialBatchExpiryIso
);

public sealed record ImportDryRunReport(
    int TotalDataRows,
    int ToCreateCount,
    int ToUpdateCount,
    int SkippedCount,
    IReadOnlyList<ImportRowError> Errors,
    IReadOnlyList<ValidatedImportProduct> PreviewItems,
    string? ErrorWorkbookBase64
);

public sealed record ImportExecutionResult(
    int CreatedCount,
    int UpdatedCount,
    int SkippedCount,
    int ErrorCount,
    bool CanUndoSnapshot
);

public sealed record ReorderSuggestionItem(
    long ProductId,
    string Sku,
    string ProductName,
    MeasurementUnit BaseUnit,
    long CurrentStockBaseUnits,
    long MinStockBaseUnits,
    long SuggestedOrderBaseUnits,
    string Reason,
    string? EarliestExpiryIso
);

public sealed record ReorderPlanSummary(
    IReadOnlyList<ReorderSuggestionItem> Items,
    string WhatsAppText,
    string WorkbookBase64,
    string SuggestedFileName
);

public static class CatalogMigrationService
{
    public static readonly IReadOnlyList<string> StandardTargetFields = new[]
    {
        "Sku", "Name", "Category", "BaseUnit", "Stock", "MinStock",
        "Cost", "BulkPricePerUnit", "AllowBulk", "AllowMoneyAmount", "IsTaxExempt",
        "Pres1Name", "Pres1Units", "Pres1Price", "Pres1Barcode",
        "Pres2Name", "Pres2Units", "Pres2Price", "Pres2Barcode",
        "Pres3Name", "Pres3Units", "Pres3Price", "Pres3Barcode",
        "BatchCode", "BatchExpiry"
    };

    public static byte[] BuildStarterExcelTemplate(BusinessTemplate template)
    {
        var headers = new[]
        {
            "SKU", "Nombre*", "Categoria", "UnidadBase(Unit/Gram/Milliliter/Meter)",
            "StockActual", "StockMinimo", "CostoUnitario",
            "PrecioGranel(Kg/L/Unid)", "PermitirPeso(SI/NO)", "PermitirPorMontoS/(SI/NO)", "ExoneradoIGV(SI/NO)",
            "Pres1_Nombre*", "Pres1_Unidades*", "Pres1_PrecioS/*", "Pres1_CodigoBarras",
            "Pres2_Nombre", "Pres2_Unidades", "Pres2_PrecioS/", "Pres2_CodigoBarras",
            "Pres3_Nombre", "Pres3_Unidades", "Pres3_PrecioS/", "Pres3_CodigoBarras",
            "LoteInicial", "Vencimiento(YYYY-MM-DD)"
        };

        var rows = new List<IReadOnlyList<string>>();
        switch (template)
        {
            case BusinessTemplate.GroceryStore:
                rows.Add(new[] { "AZU-01", "Azúcar Rubia Granel", "Abarrotes", "Gram", "25000", "5000", "2.30", "3.00", "SI", "SI", "NO", "1 Kg", "1000", "3.00", "775000100001", "Medio Kilo", "500", "1.60", "", "Saco 50 Kg", "50000", "140.00", "", "", "" });
                rows.Add(new[] { "GAS-01", "Gaseosa 500 ml", "Bebidas", "Unit", "72", "12", "1.80", "2.50", "NO", "NO", "NO", "Unidad", "1", "2.50", "775000200001", "Media Docena (6)", "6", "13.50", "", "Docena (12)", "12", "25.00", "", "", "" });
                rows.Add(new[] { "ARR-01", "Arroz Extra Granel", "Abarrotes", "Gram", "30000", "5000", "3.10", "4.20", "SI", "SI", "SI", "1 Kg", "1000", "4.20", "775000300001", "Cuarto (250g)", "250", "1.10", "", "", "", "", "", "", "" });
                break;

            case BusinessTemplate.Pharmacy:
                rows.Add(new[] { "MED-01", "Paracetamol 500mg", "Analgésicos", "Unit", "200", "30", "0.15", "0.50", "NO", "NO", "NO", "Pastilla", "1", "0.50", "775900100001", "Blíster x10", "10", "4.00", "775900100010", "Caja x100", "100", "32.00", "775900100100", "L2026-A", "2027-08-30" });
                rows.Add(new[] { "MED-02", "Amoxicilina 500mg", "Antibióticos", "Unit", "120", "20", "0.35", "1.00", "NO", "NO", "NO", "Cápsula", "1", "1.00", "775900200001", "Blíster x10", "10", "8.50", "", "Caja x50", "50", "38.00", "", "L2026-B", "2027-03-15" });
                break;

            case BusinessTemplate.HardwareStore:
                rows.Add(new[] { "CAB-14", "Cable Eléctrico #14 AWG", "Electricidad", "Meter", "100", "15", "1.90", "3.00", "SI", "NO", "NO", "1 Metro", "1", "3.00", "775500100001", "Rollo x50m", "50", "130.00", "", "Rollo x100m", "100", "245.00", "", "", "" });
                rows.Add(new[] { "TOR-1", "Tornillo Drywall 1\"", "Fijaciones", "Unit", "1000", "100", "0.04", "0.10", "NO", "NO", "NO", "Unidad", "1", "0.10", "775500200001", "Ciento (100)", "100", "7.50", "", "Millar (1000)", "1000", "65.00", "", "", "" });
                break;

            case BusinessTemplate.Restaurant:
                rows.Add(new[] { "MEN-01", "Menú Ejecutivo del Día", "Comidas", "Unit", "50", "5", "7.00", "14.00", "NO", "NO", "NO", "Plato", "1", "14.00", "REST-001", "Promo 2 Platos", "2", "26.00", "", "", "", "", "", "", "" });
                rows.Add(new[] { "JUG-01", "Jugo Surtido Vaso 500ml", "Bebidas", "Unit", "40", "5", "2.50", "7.00", "NO", "NO", "NO", "Vaso", "1", "7.00", "REST-002", "Jarra 1L", "2", "12.50", "", "", "", "", "", "", "" });
                break;

            default:
                rows.Add(new[] { "GEN-01", "Producto Ejemplo 1", "General", "Unit", "25", "5", "5.00", "10.00", "NO", "NO", "NO", "Unidad", "1", "10.00", "775000000001", "Paquete x6", "6", "54.00", "", "Caja x12", "12", "102.00", "", "", "" });
                break;
        }

        var guideHeaders = new[] { "Campo", "Descripción / Reglas para importar sin errores" };
        var guideRows = new List<IReadOnlyList<string>>
        {
            new[] { "Nombre*", "Obligatorio. Nombre comercial o descripción del producto." },
            new[] { "UnidadBase", "Unit (piezas/botellas/pastillas), Gram (1000 = 1 kg), Milliliter (1000 = 1 L), Meter (metros)." },
            new[] { "StockActual", "En unidad base exacta: ej. 25000 si son 25 kg en Gram, o 72 si son 72 botellas en Unit." },
            new[] { "Presentaciones (Pres1..Pres3)", "Puedes cargar hasta 3 precios por producto (ej. Pastilla=1, Blíster=10, Caja=100; o Unidad=1, Media=6, Docena=12)." },
            new[] { "Códigos de barras", "Formato texto protegido automáticamente: Excel no los convertirá en 7.75E+12." },
            new[] { "Mapeo flexible", "Si ya tienes tu propio Excel con otros nombres de columna, el asistente de LexPOS te permite emparejarlas visualmente." }
        };

        return SimpleXlsxCodec.BuildWorkbook(new[]
        {
            new XlsxSheetData("Productos", headers, rows, NeutralizeFormulas: true),
            new XlsxSheetData("Instrucciones", guideHeaders, guideRows, NeutralizeFormulas: true)
        });
    }

    public static Dictionary<string, int> SuggestColumnMapping(IReadOnlyList<string> headers)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var synonyms = new Dictionary<string, string[]>
        {
            ["Sku"] = new[] { "sku", "codigo", "cod", "code", "id_interno" },
            ["Name"] = new[] { "nombre", "producto", "articulo", "descripcion", "name", "item" },
            ["Category"] = new[] { "categoria", "rubro", "linea", "familia", "category" },
            ["BaseUnit"] = new[] { "unidadbase", "unidad base", "medida", "baseunit", "unit" },
            ["Stock"] = new[] { "stockactual", "stock", "existencia", "cantidad", "qty" },
            ["MinStock"] = new[] { "stockminimo", "minstock", "minimo" },
            ["Cost"] = new[] { "costounitario", "costo", "compra", "cost" },
            ["BulkPricePerUnit"] = new[] { "preciogranel", "preciokg", "precio_granel", "bulkprice" },
            ["AllowBulk"] = new[] { "permitirpeso", "granel", "peso", "allowbulk" },
            ["AllowMoneyAmount"] = new[] { "permitirpormonto", "pormonto", "montolibre", "allowmoney" },
            ["IsTaxExempt"] = new[] { "exonerado", "inafecto", "igv" },
            ["Pres1Name"] = new[] { "pres1_nombre", "presentacion", "pres1", "empaque" },
            ["Pres1Units"] = new[] { "pres1_unidades", "factor1", "unid1" },
            ["Pres1Price"] = new[] { "pres1_precio", "precio", "pventa", "p_venta", "price", "pvp" },
            ["Pres1Barcode"] = new[] { "pres1_codigo", "codigobarras", "barcode", "ean", "codigo de barras" },
            ["Pres2Name"] = new[] { "pres2_nombre", "presentacion2" },
            ["Pres2Units"] = new[] { "pres2_unidades", "factor2" },
            ["Pres2Price"] = new[] { "pres2_precio", "precio2", "mayorista" },
            ["Pres2Barcode"] = new[] { "pres2_codigo", "barcode2" },
            ["Pres3Name"] = new[] { "pres3_nombre", "presentacion3" },
            ["Pres3Units"] = new[] { "pres3_unidades", "factor3" },
            ["Pres3Price"] = new[] { "pres3_precio", "precio3" },
            ["Pres3Barcode"] = new[] { "pres3_codigo", "barcode3" },
            ["BatchCode"] = new[] { "lote", "loteinicial", "batch" },
            ["BatchExpiry"] = new[] { "vencimiento", "caducidad", "expiry" }
        };

        for (int idx = 0; idx < headers.Count; idx++)
        {
            string norm = NormalizeHeader(headers[idx]);
            if (string.IsNullOrEmpty(norm)) continue;

            foreach (var (target, keys) in synonyms)
            {
                if (map.ContainsKey(target)) continue;
                if (keys.Any(k => norm == k || norm.StartsWith(k, StringComparison.Ordinal) || norm.Contains(k, StringComparison.Ordinal)))
                {
                    map[target] = idx;
                    break;
                }
            }
        }
        return map;
    }

    public static (ImportDryRunReport Report, List<ValidatedImportProduct> AllValidated) AnalyzeImport(
        PosDatabase db,
        ParsedSpreadsheetTable table,
        IReadOnlyDictionary<string, int> columnMap,
        DuplicateConflictMode conflictMode)
    {
        var existingProducts = db.ListProducts(null, includeInactive: true);
        var bySku = new Dictionary<string, ProductItem>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, ProductItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in existingProducts)
        {
            if (!string.IsNullOrWhiteSpace(p.Sku)) bySku.TryAdd(p.Sku.Trim(), p);
            byName.TryAdd(p.Name.Trim(), p);
        }

        var errors = new List<ImportRowError>();
        var validated = new List<ValidatedImportProduct>();
        int toCreate = 0, toUpdate = 0, skipped = 0;

        for (int i = 0; i < table.Rows.Count; i++)
        {
            int excelRow = i + 2;
            var row = table.Rows[i];

            string GetCell(string field)
            {
                if (!columnMap.TryGetValue(field, out int colIdx) || colIdx < 0 || colIdx >= row.Count)
                    return string.Empty;
                return TextSanitizer.SanitizeSingleLine(row[colIdx], 200);
            }

            string rawName = GetCell("Name");
            if (string.IsNullOrWhiteSpace(rawName))
            {
                if (row.All(string.IsNullOrWhiteSpace)) continue;
                errors.Add(new ImportRowError(excelRow, "(Vacío)", "Falta el nombre del producto."));
                continue;
            }

            string sku = GetCell("Sku");
            string category = GetCell("Category");
            if (string.IsNullOrWhiteSpace(category)) category = "General";

            if (!TryParseMeasurementUnit(GetCell("BaseUnit"), out var baseUnit))
            {
                errors.Add(new ImportRowError(excelRow, rawName, $"UnidadBase inválida '{GetCell("BaseUnit")}'. Usa Unit, Gram, Milliliter o Meter."));
                continue;
            }

            long stock = ParseWholeNonNegative(GetCell("Stock"), out bool stockOk);
            if (!stockOk)
            {
                errors.Add(new ImportRowError(excelRow, rawName, $"Stock inválido '{GetCell("Stock")}'. Debe ser un número >= 0."));
                continue;
            }

            long minStock = ParseWholeNonNegative(GetCell("MinStock"), out bool minOk);
            if (!minOk) minStock = 0;

            long costCents = ParseMoneyCents(GetCell("Cost"), out bool costOk);
            if (!costOk) costCents = 0;
            long avgCostMicros = checked(costCents * 10_000L); // costCents -> micros por base unit si Unit; simple uniforme * 10_000 = 1/100 céntimo -> * 10_000 = cents * (1_000_000 / 100)

            long bulkPriceCents = ParseMoneyCents(GetCell("BulkPricePerUnit"), out bool bulkOk);
            bool allowBulk = ParseBool(GetCell("AllowBulk"));
            bool allowMoneyAmt = ParseBool(GetCell("AllowMoneyAmount"));
            bool taxExempt = ParseBool(GetCell("IsTaxExempt"));

            var presentations = new List<ProductPresentation>();
            string p1Name = GetCell("Pres1Name");
            if (string.IsNullOrWhiteSpace(p1Name)) p1Name = baseUnit == MeasurementUnit.Gram ? "1 Kg" : "Unidad";
            long p1Units = Math.Max(1L, ParsePositiveOrDefault(GetCell("Pres1Units"), baseUnit is MeasurementUnit.Gram or MeasurementUnit.Milliliter ? 1000L : 1L));
            long p1Price = ParseMoneyCents(GetCell("Pres1Price"), out bool p1PriceOk);
            if (!p1PriceOk) p1Price = bulkPriceCents;
            if (p1Price < 0)
            {
                errors.Add(new ImportRowError(excelRow, rawName, "Precio principal inválido o negativo."));
                continue;
            }
            string p1Bc = GetCell("Pres1Barcode");
            presentations.Add(new ProductPresentation(0, 0, p1Name, p1Units, p1Price, string.IsNullOrWhiteSpace(p1Bc) ? null : p1Bc, true, allowBulk));

            if (bulkPriceCents <= 0) bulkPriceCents = p1Price;

            TryAddOptionalPres(presentations, GetCell("Pres2Name"), GetCell("Pres2Units"), GetCell("Pres2Price"), GetCell("Pres2Barcode"));
            TryAddOptionalPres(presentations, GetCell("Pres3Name"), GetCell("Pres3Units"), GetCell("Pres3Price"), GetCell("Pres3Barcode"));

            string batchCode = GetCell("BatchCode");
            string batchExp = GetCell("BatchExpiry");
            if (!string.IsNullOrWhiteSpace(batchExp) && !DateOnly.TryParseExact(batchExp, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                errors.Add(new ImportRowError(excelRow, rawName, $"Fecha de vencimiento '{batchExp}' inválida. Usa formato YYYY-MM-DD."));
                continue;
            }

            ProductItem? existing = null;
            if (!string.IsNullOrWhiteSpace(sku) && bySku.TryGetValue(sku, out var matchBySku)) existing = matchBySku;
            else if (byName.TryGetValue(rawName, out var matchByName)) existing = matchByName;

            if (existing != null)
            {
                if (conflictMode == DuplicateConflictMode.SkipExisting)
                {
                    skipped++;
                    continue;
                }
                toUpdate++;
            }
            else
            {
                toCreate++;
            }

            validated.Add(new ValidatedImportProduct(
                excelRow,
                existing != null,
                existing?.Id,
                sku,
                rawName,
                category,
                baseUnit,
                stock,
                minStock,
                avgCostMicros,
                bulkPriceCents,
                allowBulk,
                allowMoneyAmt,
                taxExempt,
                presentations,
                string.IsNullOrWhiteSpace(batchCode) ? null : batchCode,
                string.IsNullOrWhiteSpace(batchExp) ? null : batchExp
            ));
        }

        string? errorWorkbookB64 = null;
        if (errors.Count > 0)
        {
            byte[] errBytes = SimpleXlsxCodec.BuildWorkbook(new[]
            {
                new XlsxSheetData(
                    "Filas_Con_Observaciones",
                    new[] { "FilaExcel", "Producto", "Motivo" },
                    errors.Select(e => (IReadOnlyList<string>)new[] { e.RowNumber.ToString(), e.ProductHint, e.ErrorMessage }).ToList()
                )
            });
            errorWorkbookB64 = Convert.ToBase64String(errBytes);
        }

        var report = new ImportDryRunReport(
            table.Rows.Count,
            toCreate,
            toUpdate,
            skipped,
            errors,
            validated.Take(60).ToList(),
            errorWorkbookB64
        );
        return (report, validated);
    }

    public static ImportExecutionResult ExecuteImport(
        PosDatabase db,
        ParsedSpreadsheetTable table,
        IReadOnlyDictionary<string, int> columnMap,
        DuplicateConflictMode conflictMode,
        string actorUsername,
        PosRole actorRole)
    {
        var (dryRun, validated) = AnalyzeImport(db, table, columnMap, conflictMode);
        if (validated.Count == 0)
        {
            return new ImportExecutionResult(0, 0, dryRun.SkippedCount, dryRun.Errors.Count, db.HasPreImportAutoSnapshot());
        }

        db.SavePreImportAutoSnapshot(actorUsername, actorRole);

        int created = 0, updated = 0;
        var existingAll = db.ListProducts(null, includeInactive: true).ToDictionary(p => p.Id);

        foreach (var item in validated)
        {
            var saved = db.UpsertProduct(
                item.ExistingProductId,
                item.Sku,
                item.Name,
                item.Category,
                item.BaseUnit,
                item.ExistingProductId.HasValue ? 0L : item.StockBaseUnits,
                item.MinStockBaseUnits,
                item.AvgCostMicros,
                item.BulkPriceCents,
                item.AllowBulkWeight,
                item.AllowSellByMoneyAmount,
                item.IsTaxExempt,
                null,
                item.Presentations,
                actorUsername,
                actorRole,
                true
            );

            if (item.AlreadyExists && item.ExistingProductId.HasValue)
            {
                updated++;
                long? nextStock = null;
                if (conflictMode == DuplicateConflictMode.UpdatePricesAndAddStock && existingAll.TryGetValue(item.ExistingProductId.Value, out var prev))
                {
                    nextStock = checked(prev.StockBaseUnits + item.StockBaseUnits);
                }
                else if (conflictMode == DuplicateConflictMode.UpdatePricesAndReplaceStock)
                {
                    nextStock = item.StockBaseUnits;
                }
                db.AdjustStockAndBatchFromMigration(
                    saved.Id,
                    nextStock,
                    "Migración Excel",
                    item.InitialBatchCode,
                    item.StockBaseUnits,
                    item.InitialBatchExpiryIso,
                    actorUsername,
                    actorRole
                );
            }
            else
            {
                created++;
                if (!string.IsNullOrWhiteSpace(item.InitialBatchCode) && item.StockBaseUnits > 0)
                {
                    db.AdjustStockAndBatchFromMigration(
                        saved.Id,
                        null,
                        "Migración Excel Lote",
                        item.InitialBatchCode,
                        item.StockBaseUnits,
                        item.InitialBatchExpiryIso,
                        actorUsername,
                        actorRole
                    );
                }
            }
        }

        return new ImportExecutionResult(created, updated, dryRun.SkippedCount, dryRun.Errors.Count, true);
    }

    public static byte[] ExportFullBusinessWorkbook(PosDatabase db, bool includeCostsAndProfit)
    {
        var products = db.ListProducts(null, includeInactive: true);
        var prodRows = new List<IReadOnlyList<string>>();
        var batchRows = new List<IReadOnlyList<string>>();

        foreach (var p in products)
        {
            var p1 = p.Presentations.ElementAtOrDefault(0);
            var p2 = p.Presentations.ElementAtOrDefault(1);
            var p3 = p.Presentations.ElementAtOrDefault(2);
            prodRows.Add(new[]
            {
                p.Sku,
                p.Name,
                p.Category,
                p.BaseUnit.ToString(),
                p.StockBaseUnits.ToString(CultureInfo.InvariantCulture),
                p.MinStockBaseUnits.ToString(CultureInfo.InvariantCulture),
                includeCostsAndProfit ? ((decimal)p.AverageCostPerBaseUnitMicros / 1_000_000m).ToString("0.00", CultureInfo.InvariantCulture) : "0.00",
                (p.BulkPricePerDisplayUnitCents / 100m).ToString("0.00", CultureInfo.InvariantCulture),
                p.AllowBulkWeight ? "SI" : "NO",
                p.AllowSellByMoneyAmount ? "SI" : "NO",
                p.IsTaxExempt ? "SI" : "NO",
                p1?.Name ?? "", p1?.UnitsPerPresentation.ToString(CultureInfo.InvariantCulture) ?? "", p1 != null ? (p1.PriceCents / 100m).ToString("0.00", CultureInfo.InvariantCulture) : "", p1?.Barcode ?? "",
                p2?.Name ?? "", p2?.UnitsPerPresentation.ToString(CultureInfo.InvariantCulture) ?? "", p2 != null ? (p2.PriceCents / 100m).ToString("0.00", CultureInfo.InvariantCulture) : "", p2?.Barcode ?? "",
                p3?.Name ?? "", p3?.UnitsPerPresentation.ToString(CultureInfo.InvariantCulture) ?? "", p3 != null ? (p3.PriceCents / 100m).ToString("0.00", CultureInfo.InvariantCulture) : "", p3?.Barcode ?? "",
                p.Batches.FirstOrDefault()?.BatchCode ?? "",
                p.Batches.FirstOrDefault()?.ExpiryDateIso ?? ""
            });

            foreach (var b in p.Batches)
            {
                batchRows.Add(new[]
                {
                    p.Sku, p.Name, b.BatchCode, b.QuantityBaseUnits.ToString(CultureInfo.InvariantCulture), b.ExpiryDateIso ?? ""
                });
            }
        }

        var prodHeaders = new[]
        {
            "SKU", "Nombre*", "Categoria", "UnidadBase(Unit/Gram/Milliliter/Meter)",
            "StockActual", "StockMinimo", "CostoUnitario",
            "PrecioGranel(Kg/L/Unid)", "PermitirPeso(SI/NO)", "PermitirPorMontoS/(SI/NO)", "ExoneradoIGV(SI/NO)",
            "Pres1_Nombre*", "Pres1_Unidades*", "Pres1_PrecioS/*", "Pres1_CodigoBarras",
            "Pres2_Nombre", "Pres2_Unidades", "Pres2_PrecioS/", "Pres2_CodigoBarras",
            "Pres3_Nombre", "Pres3_Unidades", "Pres3_PrecioS/", "Pres3_CodigoBarras",
            "LoteInicial", "Vencimiento(YYYY-MM-DD)"
        };

        var creditCustomers = db.ListCreditCustomers()
            .Select(c => (IReadOnlyList<string>)new[]
            {
                c.Name, c.Document, c.Phone, (c.BalanceCents / 100m).ToString("0.00", CultureInfo.InvariantCulture)
            }).ToList();

        var sales = db.ListRecentSales(500)
            .Select(s => (IReadOnlyList<string>)new[]
            {
                s.DocumentNumber,
                DateTimeOffset.FromUnixTimeMilliseconds(s.CreatedAtEpochMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                s.ReceiptType.ToString(),
                s.CustomerName,
                s.CustomerDocument,
                s.CashierDisplayName,
                (s.TotalCents / 100m).ToString("0.00", CultureInfo.InvariantCulture),
                s.IsVoided ? "ANULADA" : "VALIDA"
            }).ToList();

        var sheets = new List<XlsxSheetData>
        {
            new("Productos_y_Presentaciones", prodHeaders, prodRows),
            new("Clientes_Fiados", new[] { "Cliente", "Documento", "Telefono", "Saldo_S/" }, creditCustomers),
            new("Historial_Ventas", new[] { "Comprobante", "Fecha", "Tipo", "Cliente", "Doc", "Cajero", "Total_S/", "Estado" }, sales),
            new("Lotes_y_Vencimientos", new[] { "SKU", "Producto", "Lote", "StockBase", "Vencimiento" }, batchRows)
        };

        if (includeCostsAndProfit)
        {
            var kardex = db.ListKardexMovements(null, 500)
                .Select(k => (IReadOnlyList<string>)new[]
                {
                    DateTimeOffset.FromUnixTimeMilliseconds(k.CreatedAtMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    k.ProductName, k.MovementType,
                    k.DeltaBaseUnits.ToString(CultureInfo.InvariantCulture),
                    k.BalanceAfterBaseUnits.ToString(CultureInfo.InvariantCulture),
                    k.Reference, k.ActorUsername
                }).ToList();
            sheets.Add(new XlsxSheetData("Kardex_Movimientos", new[] { "Fecha", "Producto", "Tipo", "Delta", "Saldo", "Referencia", "Usuario" }, kardex));
        }

        return SimpleXlsxCodec.BuildWorkbook(sheets);
    }

    public static ReorderPlanSummary BuildLowStockAndExpiryReorderPlan(PosDatabase db)
    {
        var products = db.ListProducts(null, includeInactive: false);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var cutoff = today.AddDays(30);
        var suggestions = new List<ReorderSuggestionItem>();

        foreach (var p in products)
        {
            bool lowStock = p.StockBaseUnits <= p.MinStockBaseUnits;
            string? soonExpiry = null;
            foreach (var b in p.Batches)
            {
                if (!string.IsNullOrWhiteSpace(b.ExpiryDateIso) &&
                    DateOnly.TryParseExact(b.ExpiryDateIso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) &&
                    d <= cutoff)
                {
                    soonExpiry = b.ExpiryDateIso;
                    break;
                }
            }

            if (!lowStock && soonExpiry == null) continue;

            long target = Math.Max(p.MinStockBaseUnits * 2, p.BaseUnit is MeasurementUnit.Gram or MeasurementUnit.Milliliter ? 10_000 : 20);
            long suggested = Math.Max(1L, target - p.StockBaseUnits);
            string reason = lowStock && soonExpiry != null
                ? $"Stock bajo + lote vence {soonExpiry}"
                : (lowStock ? "Debajo del mínimo" : $"Lote próximo a vencer ({soonExpiry})");

            suggestions.Add(new ReorderSuggestionItem(
                p.Id, p.Sku, p.Name, p.BaseUnit, p.StockBaseUnits, p.MinStockBaseUnits, suggested, reason, soonExpiry
            ));
        }

        var settings = db.GetStoreSettings();
        var sb = new StringBuilder();
        sb.AppendLine($"*PEDIDO SUGERIDO - {settings.BusinessName}*");
        sb.AppendLine($"Fecha: {DateTime.Now:dd/MM/yyyy HH:mm}");
        sb.AppendLine();
        if (suggestions.Count == 0)
        {
            sb.AppendLine("Todo tu inventario está por encima del stock mínimo y sin vencimientos próximos a 30 días.");
        }
        else
        {
            foreach (var s in suggestions)
            {
                sb.AppendLine($"• {s.ProductName} ({s.Sku}): Pedir {PricingAndUnitEngine.FormatBaseQuantity(s.SuggestedOrderBaseUnits, s.BaseUnit)} — [{s.Reason}]");
            }
        }

        byte[] wb = SimpleXlsxCodec.BuildWorkbook(new[]
        {
            new XlsxSheetData(
                "Pedido_Proveedor",
                new[] { "SKU", "Producto", "Unidad", "StockActual", "StockMinimo", "CantidadSugerida", "Motivo" },
                suggestions.Select(s => (IReadOnlyList<string>)new[]
                {
                    s.Sku, s.ProductName, s.BaseUnit.ToString(),
                    PricingAndUnitEngine.FormatBaseQuantity(s.CurrentStockBaseUnits, s.BaseUnit),
                    PricingAndUnitEngine.FormatBaseQuantity(s.MinStockBaseUnits, s.BaseUnit),
                    PricingAndUnitEngine.FormatBaseQuantity(s.SuggestedOrderBaseUnits, s.BaseUnit),
                    s.Reason
                }).ToList()
            )
        });

        return new ReorderPlanSummary(
            suggestions,
            sb.ToString(),
            Convert.ToBase64String(wb),
            $"Pedido_Proveedor_{DateTime.Now:yyyyMMdd}.xlsx"
        );
    }

    private static void TryAddOptionalPres(List<ProductPresentation> list, string name, string unitsRaw, string priceRaw, string bc)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(priceRaw)) return;
        long units = Math.Max(1L, ParsePositiveOrDefault(unitsRaw, 1L));
        long price = ParseMoneyCents(priceRaw, out bool ok);
        if (!ok || price < 0) return;
        list.Add(new ProductPresentation(0, 0, name, units, price, string.IsNullOrWhiteSpace(bc) ? null : bc, false, false));
    }

    private static string NormalizeHeader(string h)
    {
        if (string.IsNullOrWhiteSpace(h)) return "";
        return h.Trim().ToLowerInvariant()
            .Replace("á", "a").Replace("é", "e").Replace("í", "i").Replace("ó", "o").Replace("ú", "u").Replace("ñ", "n")
            .Replace("*", "");
    }

    private static bool TryParseMeasurementUnit(string raw, out MeasurementUnit unit)
    {
        if (string.IsNullOrWhiteSpace(raw)) { unit = MeasurementUnit.Unit; return true; }
        string v = raw.Trim().ToLowerInvariant();
        unit = v switch
        {
            "unit" or "unidad" or "u" or "pza" => MeasurementUnit.Unit,
            "gram" or "gramo" or "gramos" or "g" or "gr" => MeasurementUnit.Gram,
            "milliliter" or "ml" or "mililitro" => MeasurementUnit.Milliliter,
            "meter" or "metro" or "metros" or "m" => MeasurementUnit.Meter,
            _ => (MeasurementUnit)(-1)
        };
        return Enum.IsDefined(unit);
    }

    private static long ParseWholeNonNegative(string raw, out bool ok)
    {
        if (string.IsNullOrWhiteSpace(raw)) { ok = true; return 0; }
        if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) && v >= 0) { ok = true; return v; }
        if (decimal.TryParse(raw.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d) && d >= 0)
        {
            ok = true;
            return (long)Math.Round(d, 0, MidpointRounding.AwayFromZero);
        }
        ok = false;
        return 0;
    }

    private static long ParsePositiveOrDefault(string raw, long def)
    {
        long val = ParseWholeNonNegative(raw, out bool ok);
        return ok && val > 0 ? val : def;
    }

    private static long ParseMoneyCents(string raw, out bool ok)
    {
        if (string.IsNullOrWhiteSpace(raw)) { ok = true; return 0; }
        string clean = raw.Trim().Replace("S/", "", StringComparison.OrdinalIgnoreCase).Replace("$", "").Trim().Replace(',', '.');
        if (decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d) && d >= 0 && d <= 10_000_000m)
        {
            ok = true;
            return (long)Math.Round(d * 100m, 0, MidpointRounding.AwayFromZero);
        }
        ok = false;
        return -1;
    }

    private static bool ParseBool(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string v = raw.Trim().ToLowerInvariant();
        return v is "si" or "sí" or "1" or "true" or "yes" or "s" or "y";
    }
}
