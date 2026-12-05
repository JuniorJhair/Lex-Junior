using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LexPOS.Core.Data;
using LexPOS.Core.Host;
using LexPOS.Core.Models;
using LexPOS.Core.Security;
using LexPOS.Core.Services;
using LexPOS.Core.Services.Printing;
using Xunit;

namespace LexPOS.Tests;

public sealed class PosSecurityAndWorkflowTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PosDatabase _db;
    private readonly PosAuthService _auth;
    private readonly ExchangeRateService _fx;
    private readonly PosCommandRouter _router;

    public PosSecurityAndWorkflowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"lexpos_test_{Guid.NewGuid():N}");
        _db = new PosDatabase(_tempDir);
        _auth = new PosAuthService(_db);
        _fx = new ExchangeRateService(_db);
        _router = new PosCommandRouter(_db, _auth, _fx);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private Task<PosBridgeResponse> CallAsync(string action, object? payload = null, string? overrideToken = null)
    {
        string raw = JsonSerializer.Serialize(new
        {
            bridgeToken = overrideToken ?? _auth.BridgeToken,
            action,
            payload = payload ?? new { }
        }, PosCommandRouter.SerializerOptions);
        return _router.HandleAsync(raw);
    }

    private async Task SetupMultiUserStoreAsync()
    {
        var resp = await CallAsync("completeOnboarding", new
        {
            settings = new StoreSettings
            {
                BusinessName = "Bodega Segura SAC",
                Template = BusinessTemplate.GroceryStore,
                AccessMode = AccessMode.MultiUserRoles,
                UseManualUsdRateOnly = true,
                ManualUsdRateMicros = 3_750_000L,
                Features = new FeatureFlagsConfig
                {
                    EnableBulkAndWeight = true,
                    EnableSellByMoneyAmount = true,
                    EnableUsdMultiCurrency = true,
                    EnableOnlineUsdRateLookup = false,
                    EnableSunatModule = true,
                    EnableCreditFiados = true
                }
            },
            adminUsername = "admin",
            adminDisplayName = "Dueño Admin",
            adminPassword = "AdminPassword!2026",
            seedStarterCatalog = true
        });
        Assert.True(resp.Ok, resp.Error);
    }

    [Fact]
    public async Task InvalidBridgeToken_IsRejectedWith401()
    {
        var resp = await CallAsync("getBootstrap", null, "token-falso-de-atacante");
        Assert.False(resp.Ok);
        Assert.Equal(401, resp.StatusCode);
    }

    [Fact]
    public async Task CashierCannotAccessAdminRoute_OrEditPrices_OrSeeProfitCosts()
    {
        await SetupMultiUserStoreAsync();

        // Admin crea usuario Cajero
        var createRes = await CallAsync("createUser", new
        {
            username = "cajero1",
            displayName = "Cajero Turno Tarde",
            role = "Cashier",
            password = "CajaPassword!1"
        });
        Assert.True(createRes.Ok, createRes.Error);

        // Cambio de sesión a Cajero
        await CallAsync("logout");
        var loginRes = await CallAsync("login", new { username = "cajero1", password = "CajaPassword!1" });
        Assert.True(loginRes.Ok);

        // Intento de entrar a /admin, /users o /sunat -> 403
        foreach (string restricted in new[] { "/admin", "/users", "/sunat", "/reports", "/settings" })
        {
            var nav = await CallAsync("navigateRoute", new { route = restricted });
            Assert.False(nav.Ok);
            Assert.Equal(403, nav.StatusCode);
        }

        // Lista de productos NO debe exponer averageCostPerBaseUnitMicros al cajero
        var prodsResp = await CallAsync("listProducts", new { query = (string?)null, includeInactive = false });
        Assert.True(prodsResp.Ok);
        var prods = Assert.IsAssignableFrom<List<ProductItem>>(prodsResp.Data);
        Assert.NotEmpty(prods);
        Assert.All(prods, p => Assert.Equal(0L, p.AverageCostPerBaseUnitMicros));

        // Cajero intentando modificar precio -> 403
        var first = prods[0];
        var editResp = await CallAsync("upsertProduct", new
        {
            productId = first.Id,
            sku = first.Sku,
            name = first.Name,
            category = first.Category,
            baseUnit = first.BaseUnit,
            initialStockBaseUnits = 0,
            minStockBaseUnits = first.MinStockBaseUnits,
            averageCostPerBaseUnitMicros = 0,
            bulkPricePerDisplayUnitCents = 1, // Intento de rebajar precio a S/ 0.01
            allowBulkWeight = first.AllowBulkWeight,
            allowSellByMoneyAmount = first.AllowSellByMoneyAmount,
            isTaxExempt = first.IsTaxExempt,
            imageRelativePath = (string?)null,
            presentations = first.Presentations,
            isActive = true
        });
        Assert.False(editResp.Ok);
        Assert.Equal(403, editResp.StatusCode);

        // Escalación de privilegios por cajero bloqueada (403)
        var escResp = await CallAsync("updateUser", new { userId = 2, role = "Admin", isActive = true });
        Assert.False(escResp.Ok);
        Assert.Equal(403, escResp.StatusCode);
    }

    [Fact]
    public async Task Checkout_BlocksUnderpayment_DoubleCoupon_And_RespectsIdempotency()
    {
        await SetupMultiUserStoreAsync();
        await CallAsync("openShift", new { openingPenCents = 10_000, openingUsdCents = 1_000 });
        await CallAsync("createCoupon", new { code = "UNSOLOUSO", description = "Test 50%", percentBps = 5000, fixedCents = 0, maxUses = 1 });

        var products = _db.ListProducts(null, false);
        var prod = products[0];
        var pres = prod.Presentations[0];

        // 1) Pago falso / insuficiente rechazado
        var underpay = await CallAsync("checkout", new
        {
            idempotencyKey = "IDEMP-UNDER-1",
            receiptType = "NotaVenta",
            paperWidth = "Thermal80mm",
            customerName = "Cliente",
            customerDocument = "",
            customerCreditId = (long?)null,
            couponCode = (string?)null,
            manualDiscountCents = 0,
            lines = new[] { new { productId = prod.Id, presentationId = pres.Id, mode = "Presentation", quantityOrBaseUnits = 2, requestedAmountCents = 0 } },
            payments = new[] { new { method = "Cash", currency = "PEN", tenderedCents = 10 } }
        });
        Assert.False(underpay.Ok);

        long stockBefore = _db.ListProducts(null, false).First(p => p.Id == prod.Id).StockBaseUnits;

        // 1b) Pago digital (Yape) superior al saldo pendiente debe ser rechazado (no da vuelto por Yape)
        var overpayYape = await CallAsync("checkout", new
        {
            idempotencyKey = "IDEMP-OVER-YAPE",
            receiptType = "NotaVenta",
            paperWidth = "Thermal80mm",
            customerName = "Cliente",
            customerDocument = "",
            customerCreditId = (long?)null,
            couponCode = (string?)null,
            manualDiscountCents = 0,
            lines = new[] { new { productId = prod.Id, presentationId = pres.Id, mode = "Presentation", quantityOrBaseUnits = 1, requestedAmountCents = 0 } },
            payments = new[] { new { method = "Yape", currency = "PEN", tenderedCents = pres.PriceCents + 500 } }
        });
        Assert.False(overpayYape.Ok);

        // 2) Compra válida de 4 unidades con cupón 50% (UNSOLOUSO) y pago mixto: Yape S/ 2.00 + Efectivo USD $2.00
        long expectedNetCents = (pres.PriceCents * 4) / 2;
        long yapePart = Math.Min(200L, expectedNetCents);
        var okSale = await CallAsync("checkout", new
        {
            idempotencyKey = "IDEMP-OK-1",
            receiptType = "NotaVenta",
            paperWidth = "Thermal80mm",
            customerName = "María",
            customerDocument = "12345678",
            customerCreditId = (long?)null,
            couponCode = "UNSOLOUSO",
            manualDiscountCents = 0,
            lines = new[] { new { productId = prod.Id, presentationId = pres.Id, mode = "Presentation", quantityOrBaseUnits = 4, requestedAmountCents = 0 } },
            payments = new[]
            {
                new { method = "Yape", currency = "PEN", tenderedCents = yapePart },
                new { method = "Cash", currency = "USD", tenderedCents = 200L } // US$ 2.00 = S/ 7.50 -> cubre saldo y da vuelto PEN
            }
        });
        Assert.True(okSale.Ok, okSale.Error);

        long stockAfterFirst = _db.ListProducts(null, false).First(p => p.Id == prod.Id).StockBaseUnits;
        Assert.Equal(stockBefore - pres.UnitsPerPresentation * 4, stockAfterFirst);

        // 3) Replay idempotente con la MISMA clave NO descuenta stock otra vez
        var replaySale = await CallAsync("checkout", new
        {
            idempotencyKey = "IDEMP-OK-1",
            receiptType = "NotaVenta",
            paperWidth = "Thermal80mm",
            customerName = "María",
            customerDocument = "12345678",
            customerCreditId = (long?)null,
            couponCode = "UNSOLOUSO",
            manualDiscountCents = 0,
            lines = new[] { new { productId = prod.Id, presentationId = pres.Id, mode = "Presentation", quantityOrBaseUnits = 2, requestedAmountCents = 0 } },
            payments = new[] { new { method = "Yape", currency = "PEN", tenderedCents = 10000 } }
        });
        Assert.True(replaySale.Ok);
        long stockAfterReplay = _db.ListProducts(null, false).First(p => p.Id == prod.Id).StockBaseUnits;
        Assert.Equal(stockAfterFirst, stockAfterReplay);

        // 4) Reutilizar el MISMO cupón con NUEVO checkout (distinta idempotencyKey) falla
        var reuseCoupon = await CallAsync("checkout", new
        {
            idempotencyKey = "IDEMP-REUSE-COUPON",
            receiptType = "NotaVenta",
            paperWidth = "Thermal80mm",
            customerName = "Atacante",
            customerDocument = "",
            customerCreditId = (long?)null,
            couponCode = "UNSOLOUSO",
            manualDiscountCents = 0,
            lines = new[] { new { productId = prod.Id, presentationId = pres.Id, mode = "Presentation", quantityOrBaseUnits = 1, requestedAmountCents = 0 } },
            payments = new[] { new { method = "Cash", currency = "PEN", tenderedCents = pres.PriceCents } }
        });
        Assert.False(reuseCoupon.Ok);
    }

    [Fact]
    public async Task BruteForceLogin_LocksAfterFiveFailedAttempts()
    {
        await SetupMultiUserStoreAsync();
        await CallAsync("logout");

        for (int i = 0; i < 5; i++)
        {
            var fail = await CallAsync("login", new { username = "admin", password = "wrong-password" });
            Assert.False(fail.Ok);
        }

        // Aunque ahora mande la contraseña correcta, debe seguir bloqueado
        var blocked = await CallAsync("login", new { username = "admin", password = "AdminPassword!2026" });
        Assert.False(blocked.Ok);
        Assert.Contains("bloqueada", blocked.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImageUploadValidator_BlocksPhpPayloadAndSanitizesValidPng()
    {
        byte[] phpFake = System.Text.Encoding.UTF8.GetBytes("<?php system($_GET['c']); ?>");
        var bad1 = ImageUploadValidator.SaveValidatedImageAsCleanPng("shell.php", phpFake, _db.MediaDirectory);
        Assert.False(bad1.Success);

        var bad2 = ImageUploadValidator.SaveValidatedImageAsCleanPng("disguised.png", phpFake, _db.MediaDirectory);
        Assert.False(bad2.Success);

        // Crear un PNG real de 4x4 px con WPF BitmapSource
        var bmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[4 * 4 * 4], 4 * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);

        var good = ImageUploadValidator.SaveValidatedImageAsCleanPng("mi_logo.png", ms.ToArray(), _db.MediaDirectory);
        Assert.True(good.Success, good.Error);
        Assert.True(File.Exists(Path.Combine(_db.MediaDirectory, good.RelativePath!)));
    }

    [Fact]
    public void Sanitizers_BlockCsvInjection_HtmlXss_And_ThermalEscPosInjection()
    {
        Assert.Equal("\"'=CMD('calc')\"", TextSanitizer.EscapeCsvCell("=CMD('calc')"));
        Assert.Contains("&lt;script&gt;", TextSanitizer.EscapeHtml("<script>alert(1)</script>"));
        Assert.DoesNotContain('\x1B', TextSanitizer.SanitizeThermalLine("Prod\x1B@Hack"));
    }

    [Fact]
    public void EncryptedBackup_RestoresDataAndRejectsWrongPassword()
    {
        _db.CreateOrUpdateCreditCustomer("Cliente Backup", "44556677", "999111222");
        byte[] encrypted = _db.ExportEncryptedBackup("MiClaveSegura123", "admin", PosRole.Admin);

        // Crear nueva BD vacía y verificar que rechaza contraseña incorrecta
        string restoreDir = Path.Combine(Path.GetTempPath(), $"lexpos_restore_{Guid.NewGuid():N}");
        try
        {
            var db2 = new PosDatabase(restoreDir);
            Assert.Throws<UnauthorizedAccessException>(() =>
                db2.RestoreEncryptedBackup(encrypted, "ClaveEquivocada", "admin", PosRole.Admin));

            db2.RestoreEncryptedBackup(encrypted, "MiClaveSegura123", "admin", PosRole.Admin);
            var customers = db2.ListCreditCustomers();
            Assert.Contains(customers, c => c.Name == "Cliente Backup");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(restoreDir))
            {
                try { Directory.Delete(restoreDir, true); } catch { }
            }
        }
    }

    [Fact]
    public async Task ExchangeRateAndThermal58mmFormatting_WorkOfflineAndOnlineCleanly()
    {
        Assert.True(ExchangeRateService.TryParseUsdToPenRateMicros("""{"result":"success","rates":{"PEN":3.78}}""", out long parsed));
        Assert.Equal(3_780_000L, parsed);

        var s = _db.GetStoreSettings() with { UseManualUsdRateOnly = false, Features = new FeatureFlagsConfig { EnableOnlineUsdRateLookup = false } };
        _db.SaveStoreSettings(s);
        var state = await _fx.RefreshStatusAsync();
        Assert.False(state.IsOnlineLive);
        Assert.Contains("100% Local", state.SourceLabel);

        var receipt = new SaleReceiptRecord(
            1, "NV01-000001", ReceiptType.NotaVenta, CurrencyCode.PEN,
            1000, 0, 0, 1000, 0, 0, "Juan", "12345678", "Admin", false,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            new[] { new ComputedSaleLine(1, "Azúcar Rubia", null, "S/ 0.50 (~167 g)", SaleLineMode.MoneyAmount, 1, 1, 167, 50, 50, 35) },
            new[] { new ComputedSalePayment(PaymentMethod.Cash, CurrencyCode.PEN, 50, 1_000_000, 50, 50, 0) },
            null, null, null
        );
        byte[] esc = ReceiptFormatter.BuildEscPosPayload(s, receipt, PrinterPaperWidth.Thermal58mm);
        Assert.True(esc.Length > 40);
        Assert.Equal(0x1B, esc[0]); // ESC @
    }
}
