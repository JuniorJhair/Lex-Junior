using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LexPOS.Core.Data;
using LexPOS.Core.Host;
using LexPOS.Core.Models;
using LexPOS.Core.Security;
using LexPOS.Core.Services;
using LexPOS.Core.Services.Excel;
using LexPOS.Core.Services.LexAlerts;
using Xunit;

namespace LexPOS.Tests;

public sealed class ExcelAndLexAlertsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PosDatabase _db;
    private readonly PosAuthService _auth;
    private readonly ExchangeRateService _fx;
    private readonly LexAlertsLanService _alerts;
    private readonly PosCommandRouter _router;

    public ExcelAndLexAlertsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"lexpos_xl_la_{Guid.NewGuid():N}");
        _db = new PosDatabase(_tempDir);
        _auth = new PosAuthService(_db);
        _fx = new ExchangeRateService(_db);
        _alerts = new LexAlertsLanService(_db);
        _router = new PosCommandRouter(_db, _auth, _fx, _alerts);

        _db.SaveStoreSettings(new StoreSettings
        {
            OnboardingCompleted = true,
            BusinessName = "Farmacia y Bodega Test",
            Template = BusinessTemplate.Pharmacy,
            AccessMode = AccessMode.DirectNoUsers,
            Features = new FeatureFlagsConfig { EnableBatchesAndExpiry = true, EnableCreditFiados = true }
        });
        _auth.RefreshAutoSession();
    }

    public void Dispose()
    {
        _alerts.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void NativeXlsx_RoundTripPreservesLongBarcodesAndBlocksFormulaInjection()
    {
        byte[] templateBytes = CatalogMigrationService.BuildStarterExcelTemplate(BusinessTemplate.Pharmacy);
        var parsed = SimpleXlsxCodec.ParseSpreadsheet("Plantilla_Pharmacy.xlsx", templateBytes);

        Assert.True(parsed.Headers.Count >= 20);
        Assert.Equal(2, parsed.Rows.Count);
        Assert.Equal("Paracetamol 500mg", parsed.Rows[0][1]);
        // Preserva código de barras exacto como texto sin notación científica
        Assert.Equal("775900100001", parsed.Rows[0][14]);

        // Neutralización anti-fórmula al exportar hojas personalizadas
        byte[] formulaWb = SimpleXlsxCodec.BuildWorkbook(new[]
        {
            new XlsxSheetData("Prueba", new[] { "Col1" }, new[] { (IReadOnlyList<string>)new[] { "=CMD|' /C calc'!A0" } })
        });
        var parsedFormula = SimpleXlsxCodec.ParseSpreadsheet("test.xlsx", formulaWb);
        Assert.StartsWith("'", parsedFormula.Rows[0][0]);
    }

    [Fact]
    public void XlsxReader_RejectsXxeDtdPayload()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string content)
            {
                var e = zip.CreateEntry(path);
                using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
                sw.Write(content);
            }
            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"></Types>");
            Add("xl/worksheets/sheet1.xml", """<?xml version="1.0"?><!DOCTYPE foo [<!ENTITY xxe SYSTEM "file:///c:/windows/win.ini">]><worksheet><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>&xxe;</t></is></c></row></sheetData></worksheet>""");
        }

        Assert.ThrowsAny<Exception>(() => SimpleXlsxCodec.ParseXlsx(ms.ToArray()));
    }

    [Fact]
    public void SmartMigration_MapsCustomHeaders_DryRunsErrors_ImportsAndUndoesCleanly()
    {
        // CSV simulando un sistema externo con encabezados distintos y 1 fila inválida
        string csv = "CODIGO,ARTICULO,CANTIDAD,P_VENTA,VENCIMIENTO\nSKU-A,Ibuprofeno 400mg,80,1.50,2027-06-01\nSKU-B,,10,2.00,2027-01-01\n";
        var table = SimpleXlsxCodec.ParseSpreadsheet("externo.csv", Encoding.UTF8.GetBytes(csv));
        var map = CatalogMigrationService.SuggestColumnMapping(table.Headers);

        var (dryRun, _) = CatalogMigrationService.AnalyzeImport(_db, table, map, DuplicateConflictMode.UpdatePricesAndAddStock);
        Assert.Equal(2, dryRun.TotalDataRows);
        Assert.Equal(1, dryRun.ToCreateCount);
        Assert.Single(dryRun.Errors);
        Assert.NotNull(dryRun.ErrorWorkbookBase64);

        var exec = CatalogMigrationService.ExecuteImport(_db, table, map, DuplicateConflictMode.UpdatePricesAndAddStock, "admin", PosRole.Admin);
        Assert.Equal(1, exec.CreatedCount);
        Assert.True(exec.CanUndoSnapshot);

        Assert.Contains(_db.ListProducts(null, true), p => p.Name == "Ibuprofeno 400mg");

        // Deshacer última importación con 1 clic
        _db.RestorePreImportAutoSnapshot("admin", PosRole.Admin);
        Assert.DoesNotContain(_db.ListProducts(null, true), p => p.Name == "Ibuprofeno 400mg");
    }

    [Fact]
    public void ReorderPlan_DetectsLowStockAndSoonExpiringBatches()
    {
        var p = _db.UpsertProduct(
            null, "MED-LOW", "Amoxicilina Pediátrica", "Farmacia", MeasurementUnit.Unit,
            3, 15, 500_000, 1200, false, false, false, null,
            new[] { new ProductPresentation(0, 0, "Frasco", 1, 1200, null, true, false) },
            "admin", PosRole.Admin);
        string soonIso = DateOnly.FromDateTime(DateTime.Now.AddDays(10)).ToString("yyyy-MM-dd");
        _db.AdjustStockAndBatchFromMigration(p.Id, null, "Test Batch", "LOTE-VENCE", 3, soonIso, "admin", PosRole.Admin);

        var plan = CatalogMigrationService.BuildLowStockAndExpiryReorderPlan(_db);
        Assert.Contains(plan.Items, x => x.ProductId == p.Id && x.Reason.Contains("vence", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Amoxicilina Pediátrica", plan.WhatsAppText);
        Assert.False(string.IsNullOrEmpty(plan.WorkbookBase64));
    }

    [Fact]
    public async Task LexAlertsProtocol_Pairs_ReceivesEncryptedPayment_PreventsDoubleUse_AndComparesShift()
    {
        const string pin6 = "582914";
        const string sharedSecret = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string deviceId = "dev_test_01";

        // Levantar servidor TCP mock efímero que replica exactamente LanSyncServer.kt de Android
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            // Conexión 1: Emparejamiento PAIR_REQ -> PAIR_OK
            using (var c1 = await listener.AcceptTcpClientAsync())
            using (var sr1 = new StreamReader(c1.GetStream(), Encoding.UTF8))
            using (var sw1 = new StreamWriter(c1.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
            {
                string? reqLine = await sr1.ReadLineAsync();
                var reqMap = LexAlertsWireCodec.DecodeMap(reqLine!);
                Assert.Equal(LexAlertsProtocolCodec.TypePairReq, reqMap["type"]);
                string cnonce = reqMap["cnonce"];
                byte[] pinKey = LexAlertsProtocolCodec.DeriveKey256("lexalerts-pair", pin6, cnonce);
                string plainReq = LexAlertsProtocolCodec.DecryptAesGcm(pinKey, reqMap["enc"], LexAlertsProtocolCodec.TypePairReq)!;
                var innerReq = LexAlertsWireCodec.DecodeMap(plainReq);
                Assert.Equal($"PAIR_V2|{cnonce}", innerReq["proof"]);

                string okInner = LexAlertsWireCodec.EncodeMap(new Dictionary<string, string>
                {
                    ["deviceId"] = deviceId,
                    ["sharedSecret"] = sharedSecret,
                    ["role"] = "lexpos",
                    ["principalAlias"] = "Celular Principal"
                });
                string okFrame = LexAlertsWireCodec.EncodeMap(new Dictionary<string, string>
                {
                    ["type"] = LexAlertsProtocolCodec.TypePairOk,
                    ["enc"] = LexAlertsProtocolCodec.EncryptAesGcm(pinKey, okInner, LexAlertsProtocolCodec.TypePairOk)
                });
                await sw1.WriteLineAsync(okFrame);
            }

            // Conexión 2: Sesión persistente AUTH_REQ -> AUTH_OK + SYNC_SINCE + PAYMENT + BARCODE
            using (var c2 = await listener.AcceptTcpClientAsync())
            using (var sr2 = new StreamReader(c2.GetStream(), Encoding.UTF8))
            using (var sw2 = new StreamWriter(c2.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
            {
                string? authLine = await sr2.ReadLineAsync();
                var authMap = LexAlertsWireCodec.DecodeMap(authLine!);
                Assert.True(LexAlertsProtocolCodec.VerifySignedFrame(authMap, sharedSecret));

                string authOk = LexAlertsProtocolCodec.BuildSealedSessionFrame(
                    LexAlertsProtocolCodec.TypeAuthOk,
                    sharedSecret,
                    new Dictionary<string, string> { ["role"] = "lexpos", ["principalAlias"] = "Celular Principal" });
                await sw2.WriteLineAsync(authOk);

                string? syncLine = await sr2.ReadLineAsync();
                var syncMap = LexAlertsWireCodec.DecodeMap(syncLine!);
                Assert.Equal(LexAlertsProtocolCodec.TypeSyncSince, syncMap["type"]);

                string payFrame = LexAlertsProtocolCodec.BuildSealedSessionFrame(
                    LexAlertsProtocolCodec.TypePayment,
                    sharedSecret,
                    new Dictionary<string, string>
                    {
                        ["walletId"] = "yape",
                        ["amountCents"] = "2500",
                        ["senderName"] = "Carlos Mendoza",
                        ["deviceAlias"] = "Celular Principal",
                        ["receivedAtEpochMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
                        ["securityCode"] = "741",
                        ["fingerprint"] = "yape|fp|test|2500|741"
                    });
                await sw2.WriteLineAsync(payFrame);

                string bcFrame = LexAlertsProtocolCodec.BuildSealedSessionFrame(
                    LexAlertsProtocolCodec.TypeBarcode,
                    sharedSecret,
                    new Dictionary<string, string>
                    {
                        ["barcode"] = "7759990001112",
                        ["sourceAlias"] = "Celular Principal"
                    });
                await sw2.WriteLineAsync(bcFrame);
                await Task.Delay(500);
            }
        });

        string? receivedBarcode = null;
        var alertSignal = new TaskCompletionSource<IncomingWalletAlert>();
        _alerts.OnPaymentAlertReceived += al => alertSignal.TrySetResult(al);
        _alerts.OnBarcodeScannedFromPhone += (bc, _) => receivedBarcode = bc;

        // Desactivar voz SAPI en test automatizado
        var st = await _alerts.PairAsync("127.0.0.1", port, pin6, "PC Caja Test");
        _db.UpdateLexAlertsPreferences(speakOnPc: false, autoMatchCheckout: true);
        Assert.True(st.IsPaired);

        var receivedAlert = await alertSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await serverTask;
        listener.Stop();

        Assert.Equal(2500L, receivedAlert.AmountCents);
        Assert.Equal("Carlos Mendoza", receivedAlert.SenderName);
        Assert.Equal("7759990001112", receivedBarcode);

        // Abrir turno + crear producto S/ 25.00 + cobrar vinculando la alerta
        var shift = _db.OpenCashShift(0, 0, "admin", "Dueño", PosRole.Admin);
        var prod = _db.UpsertProduct(null, "P-25", "Combo S/ 25", "General", MeasurementUnit.Unit,
            10, 1, 1_500_000, 2500, false, false, false, null,
            new[] { new ProductPresentation(0, 0, "Unidad", 1, 2500, null, true, false) },
            "admin", PosRole.Admin);

        var receipt = _db.ProcessCheckout(new CheckoutRequest(
            "IDEMP-LA-1", ReceiptType.NotaVenta, PrinterPaperWidth.Thermal80mm,
            "Carlos Mendoza", "", null, null, 0, null,
            new[] { new CartLineRequest(prod.Id, prod.Presentations[0].Id, SaleLineMode.Presentation, 1, 0) },
            new[] { new PaymentLineRequest(PaymentMethod.Yape, CurrencyCode.PEN, 2500, receivedAlert.Id) }
        ), "admin", "Dueño", PosRole.Admin);

        Assert.True(receipt.Payments[0].VerifiedByLexAlerts);

        // Intentar reutilizar la MISMA alerta Yape en una 2da venta DEBE fallar
        Assert.Throws<InvalidOperationException>(() => _db.ProcessCheckout(new CheckoutRequest(
            "IDEMP-LA-2", ReceiptType.NotaVenta, PrinterPaperWidth.Thermal80mm,
            "Atacante", "", null, null, 0, null,
            new[] { new CartLineRequest(prod.Id, prod.Presentations[0].Id, SaleLineMode.Presentation, 1, 0) },
            new[] { new PaymentLineRequest(PaymentMethod.Yape, CurrencyCode.PEN, 2500, receivedAlert.Id) }
        ), "admin", "Dueño", PosRole.Admin));

        // También hacemos una venta declarada manual Yape S/ 25.00 para comprobar el arqueo comparado
        _db.ProcessCheckout(new CheckoutRequest(
            "IDEMP-LA-3", ReceiptType.NotaVenta, PrinterPaperWidth.Thermal80mm,
            "Manual", "", null, null, 0, null,
            new[] { new CartLineRequest(prod.Id, prod.Presentations[0].Id, SaleLineMode.Presentation, 1, 0) },
            new[] { new PaymentLineRequest(PaymentMethod.Yape, CurrencyCode.PEN, 2500, null) }
        ), "admin", "Dueño", PosRole.Admin);

        var cmp = _db.GetShiftLexAlertsComparison(shift.ShiftId);
        Assert.Equal(2500L, cmp.TotalVerifiedPosDigitalCents);
        Assert.Equal(2500L, cmp.TotalUnverifiedPosDigitalCents);
        Assert.Equal(0, cmp.UnassignedAlertsCount);
    }
}
