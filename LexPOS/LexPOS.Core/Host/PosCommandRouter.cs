using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LexPOS.Core.Data;
using LexPOS.Core.Models;
using LexPOS.Core.Security;
using LexPOS.Core.Services;
using LexPOS.Core.Services.Excel;
using LexPOS.Core.Services.LexAlerts;
using LexPOS.Core.Services.Printing;
using LexPOS.Core.Services.Sunat;

namespace LexPOS.Core.Host;

public sealed record PosBridgeRequest(
    string BridgeToken,
    string Action,
    JsonElement Payload
);

public sealed record PosBridgeResponse(
    bool Ok,
    int StatusCode,
    string? Error,
    object? Data
);

/// <summary>
/// Despachador único de comandos entre la UI WebView2 (o tests) y la base SQLite autoritativa.
/// Valida token de sesión de ventana, autenticación, RBAC, modo de acceso y reglas de negocio.
/// </summary>
public sealed class PosCommandRouter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PosDatabase _db;
    private readonly PosAuthService _auth;
    private readonly ExchangeRateService _fx;
    private readonly LexAlertsLanService _alerts;

    public PosCommandRouter(PosDatabase db, PosAuthService auth, ExchangeRateService fx, LexAlertsLanService? alerts = null)
    {
        _db = db;
        _auth = auth;
        _fx = fx;
        _alerts = alerts ?? new LexAlertsLanService(db);
    }

    public static JsonSerializerOptions SerializerOptions => JsonOpts;

    public async Task<PosBridgeResponse> HandleAsync(string rawJson, CancellationToken ct = default)
    {
        PosBridgeRequest? req;
        try
        {
            req = JsonSerializer.Deserialize<PosBridgeRequest>(rawJson, JsonOpts);
        }
        catch
        {
            return Fail(400, "Solicitud JSON malformada.");
        }

        if (req == null || string.IsNullOrWhiteSpace(req.Action))
            return Fail(400, "Acción no especificada.");

        if (!_auth.ValidateBridgeToken(req.BridgeToken))
            return Fail(401, "401 Token de puente inválido o expirado.");

        try
        {
            return req.Action switch
            {
                "getBootstrap" => Success(await BuildBootstrapAsync(ct).ConfigureAwait(false)),
                "completeOnboarding" => await HandleCompleteOnboardingAsync(req.Payload, ct).ConfigureAwait(false),
                "login" => HandleLogin(req.Payload),
                "logout" => HandleLogout(),
                "unlockPin" => HandleUnlockPin(req.Payload),
                "lockPin" => HandleLockPin(),
                "navigateRoute" => HandleNavigateRoute(req.Payload),
                "refreshExchangeRate" => HandleRefreshRateAsync(ct).Result,

                "listProducts" => HandleListProducts(req.Payload),
                "upsertProduct" => HandleUpsertProduct(req.Payload),
                "uploadImage" => HandleUploadImage(req.Payload),

                "previewLine" => HandlePreviewLine(req.Payload),
                "checkout" => HandleCheckout(req.Payload),
                "listRecentSales" => HandleListRecentSales(req.Payload),
                "getReceipt" => HandleGetReceipt(req.Payload),
                "voidSale" => HandleVoidSale(req.Payload),
                "printReceipt" => HandlePrintReceipt(req.Payload),

                "recordPurchase" => HandleRecordPurchase(req.Payload),
                "listPurchases" => HandleListPurchases(req.Payload),
                "listKardex" => HandleListKardex(req.Payload),

                "getOpenShift" => HandleGetOpenShift(),
                "openShift" => HandleOpenShift(req.Payload),
                "cashMovement" => HandleCashMovement(req.Payload),
                "closeShift" => HandleCloseShift(req.Payload),
                "listShifts" => HandleListShifts(req.Payload),

                "listCreditCustomers" => HandleListCreditCustomers(),
                "createCreditCustomer" => HandleCreateCreditCustomer(req.Payload),
                "recordCreditPayment" => HandleRecordCreditPayment(req.Payload),

                "listCoupons" => HandleListCoupons(),
                "createCoupon" => HandleCreateCoupon(req.Payload),
                "toggleCoupon" => HandleToggleCoupon(req.Payload),

                "getSalesReport" => HandleGetSalesReport(req.Payload),
                "exportSalesCsv" => HandleExportSalesCsv(req.Payload),

                "saveStoreSettings" => HandleSaveStoreSettings(req.Payload),
                "listUsers" => HandleListUsers(),
                "createUser" => HandleCreateUser(req.Payload),
                "updateUser" => HandleUpdateUser(req.Payload),
                "getAuditLog" => HandleGetAuditLog(req.Payload),

                "getSunatConfig" => HandleGetSunatConfig(),
                "saveSunatConfig" => HandleSaveSunatConfig(req.Payload),
                "listSunatQueue" => HandleListSunatQueue(req.Payload),
                "updateSunatStatus" => HandleUpdateSunatStatus(req.Payload),

                "exportBackup" => HandleExportBackup(req.Payload),
                "restoreBackup" => HandleRestoreBackup(req.Payload),

                // Excel nativo & migración profesional
                "downloadExcelTemplate" => HandleDownloadExcelTemplate(req.Payload),
                "exportExcelWorkbook" => HandleExportExcelWorkbook(),
                "previewExcelImport" => HandlePreviewExcelImport(req.Payload),
                "executeExcelImport" => HandleExecuteExcelImport(req.Payload),
                "undoLastExcelImport" => HandleUndoLastExcelImport(),
                "getReorderPlan" => HandleGetReorderPlan(),

                // Lex Alerts (Android <-> Windows LAN, voz y arqueo)
                "getLexAlertsState" => HandleGetLexAlertsState(),
                "discoverLexAlertsHosts" => await HandleDiscoverLexAlertsHostsAsync(ct).ConfigureAwait(false),
                "pairLexAlerts" => await HandlePairLexAlertsAsync(req.Payload, ct).ConfigureAwait(false),
                "unpairLexAlerts" => HandleUnpairLexAlerts(),
                "setLexAlertsPrefs" => HandleSetLexAlertsPrefs(req.Payload),
                "listIncomingAlerts" => HandleListIncomingAlerts(req.Payload),
                "actionIncomingAlert" => HandleActionIncomingAlert(req.Payload),
                "getShiftLexAlertsComparison" => HandleGetShiftLexAlertsComparison(req.Payload),
                "testPcVoice" => HandleTestPcVoice(),

                _ => Fail(404, $"Acción desconocida: {req.Action}")
            };
        }
        catch (UnauthorizedAccessException ex)
        {
            return Fail(403, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Fail(400, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(409, ex.Message);
        }
        catch (Exception ex)
        {
            return Fail(500, $"Error interno seguro: {ex.Message}");
        }
    }

    private async Task<object> BuildBootstrapAsync(CancellationToken ct)
    {
        var settings = _db.GetStoreSettings();
        var session = _auth.GetSessionState();
        var fx = settings.OnboardingCompleted
            ? await _fx.RefreshStatusAsync(ct).ConfigureAwait(false)
            : _db.GetStoredExchangeRate();

        string? logoDataUri = LoadMediaDataUri(settings.LogoRelativePath);
        var printers = EscPosRawPrinter.ListInstalledPrinters();

        return new
        {
            settings,
            session,
            exchangeRate = fx,
            logoDataUri,
            printers,
            usersCount = _db.GetUsersCount(),
            openShift = session.IsAuthenticated ? _db.GetOpenCashShift() : null,
            lexAlerts = _alerts.GetLiveState(),
            hasUndoImportSnapshot = _db.HasPreImportAutoSnapshot(),
            unassignedAlertsCount = session.IsAuthenticated ? _db.ListIncomingAlerts("Unassigned", 100).Count : 0
        };
    }

    private sealed record OnboardingInput(
        StoreSettings Settings,
        string? MasterPin,
        string? AdminUsername,
        string? AdminDisplayName,
        string? AdminPassword,
        bool SeedStarterCatalog
    );

    private async Task<PosBridgeResponse> HandleCompleteOnboardingAsync(JsonElement payload, CancellationToken ct)
    {
        var current = _db.GetStoreSettings();
        if (current.OnboardingCompleted)
        {
            var authCheck = _auth.Authorize(PosPermission.ManageStoreSettings);
            if (!authCheck.Allowed)
                return Fail(authCheck.StatusCode, authCheck.Reason ?? "403 Prohibido: ya existe una configuración activa.");
        }

        var input = Deserialize<OnboardingInput>(payload);
        var newSettings = input.Settings with { OnboardingCompleted = true };

        if (newSettings.AccessMode == AccessMode.DirectWithMasterPin)
        {
            if (string.IsNullOrWhiteSpace(input.MasterPin) || input.MasterPin.Trim().Length < 4)
                return Fail(400, "El PIN maestro debe tener al menos 4 caracteres.");
        }

        if (newSettings.AccessMode == AccessMode.MultiUserRoles)
        {
            if (string.IsNullOrWhiteSpace(input.AdminUsername) || string.IsNullOrWhiteSpace(input.AdminPassword) || input.AdminPassword.Length < 4)
                return Fail(400, "En modo multi-usuario debes crear un administrador con contraseña de al menos 4 caracteres.");
        }

        _db.SaveStoreSettings(
            newSettings,
            newSettings.AccessMode == AccessMode.DirectWithMasterPin ? input.MasterPin!.Trim() : null,
            newSettings.AccessMode == AccessMode.DirectNoUsers
        );

        if (newSettings.AccessMode == AccessMode.MultiUserRoles)
        {
            if (_db.GetUsersCount() == 0)
            {
                _db.CreateUser(
                    input.AdminUsername!,
                    string.IsNullOrWhiteSpace(input.AdminDisplayName) ? input.AdminUsername! : input.AdminDisplayName!,
                    PosRole.Admin,
                    input.AdminPassword!,
                    "setup",
                    PosRole.Admin
                );
            }
            _auth.RefreshAutoSession();
            _auth.LoginUser(input.AdminUsername!, input.AdminPassword!);
        }
        else
        {
            _auth.RefreshAutoSession();
        }

        if (input.SeedStarterCatalog)
        {
            var sess = _auth.GetSessionState();
            _db.SeedStarterCatalogForTemplate(newSettings.Template, string.IsNullOrWhiteSpace(sess.Username) ? "admin" : sess.Username);
        }

        return Success(await BuildBootstrapAsync(ct).ConfigureAwait(false));
    }

    private sealed record LoginInput(string Username, string Password);

    private PosBridgeResponse HandleLogin(JsonElement payload)
    {
        var input = Deserialize<LoginInput>(payload);
        var (ok, err) = _auth.LoginUser(input.Username, input.Password);
        if (!ok) return Fail(401, err ?? "Credenciales inválidas.");
        return Success(new { session = _auth.GetSessionState(), openShift = _db.GetOpenCashShift() });
    }

    private PosBridgeResponse HandleLogout()
    {
        _auth.Logout();
        return Success(new { session = _auth.GetSessionState() });
    }

    private sealed record PinInput(string Pin, int Minutes = 5);

    private PosBridgeResponse HandleUnlockPin(JsonElement payload)
    {
        var input = Deserialize<PinInput>(payload);
        var (ok, err) = _auth.UnlockWithMasterPin(input.Pin, input.Minutes);
        if (!ok) return Fail(403, err ?? "PIN maestro inválido.");
        return Success(new { session = _auth.GetSessionState() });
    }

    private PosBridgeResponse HandleLockPin()
    {
        _auth.DropMasterPinElevation();
        return Success(new { session = _auth.GetSessionState() });
    }

    private sealed record RouteInput(string Route);

    private PosBridgeResponse HandleNavigateRoute(JsonElement payload)
    {
        var input = Deserialize<RouteInput>(payload);
        string cleanRoute = (input.Route ?? "").Trim().ToLowerInvariant();
        if (!cleanRoute.StartsWith('/')) cleanRoute = "/" + cleanRoute;

        PosPermission? needed = cleanRoute switch
        {
            "/admin" or "/settings" or "/config" => PosPermission.ManageStoreSettings,
            "/users" => PosPermission.ManageUsers,
            "/sunat" => PosPermission.ManagePrintingAndSunat,
            "/backup" => PosPermission.ExportBackupsAndReports,
            "/audit" => PosPermission.ViewAuditLog,
            "/reports" => PosPermission.ExportBackupsAndReports,
            "/purchases" or "/kardex" => PosPermission.ManagePurchases,
            "/products" or "/catalog" => PosPermission.ManageProducts,
            "/fiados" or "/credit" => PosPermission.ManageCustomersCredit,
            "/cash" or "/shifts" => PosPermission.ManageCashShift,
            "/pos" or "/alerts" or "/" => PosPermission.Sell,
            _ => PosPermission.ManageStoreSettings
        };

        var check = _auth.Authorize(needed.Value);
        if (!check.Allowed)
            return Fail(check.StatusCode, check.Reason ?? "403 Acceso denegado a esta sección.");

        return Success(new { route = cleanRoute, allowed = true, session = _auth.GetSessionState() });
    }

    private async Task<PosBridgeResponse> HandleRefreshRateAsync(CancellationToken ct)
    {
        var fx = await _fx.RefreshStatusAsync(ct).ConfigureAwait(false);
        return Success(fx);
    }

    private sealed record SearchProductsInput(string? Query, bool IncludeInactive = false);

    private PosBridgeResponse HandleListProducts(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed)
        {
            var prodCheck = _auth.Authorize(PosPermission.ManageProducts);
            if (!prodCheck.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Acceso denegado.");
        }

        var input = payload.ValueKind == JsonValueKind.Undefined || payload.ValueKind == JsonValueKind.Null
            ? new SearchProductsInput(null, false)
            : Deserialize<SearchProductsInput>(payload);

        var sess = _auth.GetSessionState();
        bool canSeeCost = RoleMatrixHelper.HasPermission(sess.Role, PosPermission.ViewProfitAndCosts);
        var list = _db.ListProducts(input.Query, input.IncludeInactive)
            .Select(p => canSeeCost ? p : p with { AverageCostPerBaseUnitMicros = 0 })
            .ToList();

        return Success(list);
    }

    private sealed record UpsertProductInput(
        long? ProductId,
        string Sku,
        string Name,
        string Category,
        MeasurementUnit BaseUnit,
        long InitialStockBaseUnits,
        long MinStockBaseUnits,
        long AverageCostPerBaseUnitMicros,
        long BulkPricePerDisplayUnitCents,
        bool AllowBulkWeight,
        bool AllowSellByMoneyAmount,
        bool IsTaxExempt,
        string? ImageRelativePath,
        List<ProductPresentation> Presentations,
        bool IsActive = true,
        string? MasterPinOverride = null
    );

    private PosBridgeResponse HandleUpsertProduct(JsonElement payload)
    {
        var input = Deserialize<UpsertProductInput>(payload);
        var check = _auth.Authorize(PosPermission.ManageProducts, input.MasterPinOverride);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Permiso requerido.");

        if (input.ProductId.HasValue && input.ProductId.Value > 0)
        {
            var priceCheck = _auth.Authorize(PosPermission.EditCatalogPrices, input.MasterPinOverride);
            if (!priceCheck.Allowed) return Fail(priceCheck.StatusCode, priceCheck.Reason ?? "403 Permiso de edición de precios requerido.");
        }

        var sess = _auth.GetSessionState();
        ProductItem savedProduct = _db.UpsertProduct(
            input.ProductId,
            input.Sku,
            input.Name,
            input.Category,
            input.BaseUnit,
            input.InitialStockBaseUnits,
            input.MinStockBaseUnits,
            input.AverageCostPerBaseUnitMicros,
            input.BulkPricePerDisplayUnitCents,
            input.AllowBulkWeight,
            input.AllowSellByMoneyAmount,
            input.IsTaxExempt,
            input.ImageRelativePath,
            input.Presentations,
            sess.Username,
            sess.Role,
            input.IsActive
        );
        return Success(savedProduct);
    }

    private sealed record UploadImageInput(string Target, string FileName, string Base64Data);

    private PosBridgeResponse HandleUploadImage(JsonElement payload)
    {
        var input = Deserialize<UploadImageInput>(payload);
        if (input.Target == "logo")
        {
            var current = _db.GetStoreSettings();
            if (current.OnboardingCompleted)
            {
                var check = _auth.Authorize(PosPermission.ManageStoreSettings);
                if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Permiso requerido.");
            }
        }
        else
        {
            var check = _auth.Authorize(PosPermission.ManageProducts);
            if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Permiso requerido.");
        }

        byte[] raw = Convert.FromBase64String(input.Base64Data);
        var imgRes = ImageUploadValidator.SaveValidatedImageAsCleanPng(input.FileName, raw, _db.MediaDirectory);
        if (!imgRes.Success || string.IsNullOrWhiteSpace(imgRes.RelativePath))
            return Fail(400, imgRes.Error ?? "Archivo de imagen rechazado por seguridad.");

        string relPath = imgRes.RelativePath;
        if (input.Target == "logo")
        {
            var s = _db.GetStoreSettings() with { LogoRelativePath = relPath };
            _db.SaveStoreSettings(s);
        }

        return Success(new { relativePath = relPath, dataUri = LoadMediaDataUri(relPath) });
    }

    private PosBridgeResponse HandlePreviewLine(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");

        var lineReq = Deserialize<CartLineRequest>(payload);
        var product = _db.ListProducts(null, false).FirstOrDefault(p => p.Id == lineReq.ProductId)
            ?? throw new InvalidOperationException("Producto no encontrado o inactivo.");

        ProductPresentation? pres = null;
        if (lineReq.Mode == SaleLineMode.Presentation)
        {
            pres = lineReq.PresentationId.HasValue
                ? product.Presentations.FirstOrDefault(x => x.Id == lineReq.PresentationId.Value)
                : product.Presentations.FirstOrDefault(x => x.IsDefault) ?? product.Presentations.FirstOrDefault();
            if (pres == null) throw new InvalidOperationException("Presentación no encontrada.");
        }

        var settings = _db.GetStoreSettings();
        var computed = PricingAndUnitEngine.ComputeSaleLine(product, lineReq, pres);
        if (!RoleMatrixHelper.HasPermission(_auth.GetSessionState().Role, PosPermission.ViewProfitAndCosts))
        {
            computed = computed with { EstimatedCostCents = 0 };
        }
        return Success(computed);
    }

    private PosBridgeResponse HandleCheckout(JsonElement payload)
    {
        var req = Deserialize<CheckoutRequest>(payload);
        var sellCheck = _auth.Authorize(PosPermission.Sell, req.MasterPinOverride);
        if (!sellCheck.Allowed) return Fail(sellCheck.StatusCode, sellCheck.Reason ?? "403");

        var settings = _db.GetStoreSettings();
        if (req.Lines.Any(l => l.Mode == SaleLineMode.MoneyAmount))
        {
            if (!settings.Features.EnableSellByMoneyAmount)
                return Fail(403, "La venta por monto en dinero está deshabilitada en la configuración.");
            var amtCheck = _auth.Authorize(PosPermission.SellByMoneyAmount, req.MasterPinOverride);
            if (!amtCheck.Allowed) return Fail(amtCheck.StatusCode, amtCheck.Reason ?? "403");
        }

        if (req.Lines.Any(l => l.Mode == SaleLineMode.BulkWeight) && !settings.Features.EnableBulkAndWeight)
            return Fail(403, "La venta a granel / por peso está deshabilitada en la configuración.");

        if (req.ManualDiscountCents > 0)
        {
            var discCheck = _auth.Authorize(PosPermission.ApplyDiscount, req.MasterPinOverride);
            if (!discCheck.Allowed) return Fail(discCheck.StatusCode, discCheck.Reason ?? "403 Descuento manual requiere autorización o PIN maestro.");
        }

        if (req.Payments.Any(p => p.Currency != settings.BaseCurrency) && !settings.Features.EnableUsdMultiCurrency)
            return Fail(403, "El cobro en dólares (USD) está desactivado en la configuración.");

        if (req.Payments.Any(p => p.Method == PaymentMethod.CreditFiado) && !settings.Features.EnableCreditFiados)
            return Fail(403, "Las ventas al fiado / crédito están desactivadas.");

        var sess = _auth.GetSessionState();
        var receipt = _db.ProcessCheckout(req, sess.Username, sess.DisplayName, sess.Role);
        var sanitizedReceipt = RedactReceiptCostsIfUnauthorized(receipt, sess.Role);
        string html = ReceiptFormatter.BuildPrintableHtml(settings, sanitizedReceipt, req.PaperWidth);

        return Success(new { receipt = sanitizedReceipt, printableHtml = html });
    }

    private sealed record LimitInput(int Limit = 50);

    private PosBridgeResponse HandleListRecentSales(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");

        int limit = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 50;
        var sess = _auth.GetSessionState();
        var list = _db.ListRecentSales(limit)
            .Select(r => RedactReceiptCostsIfUnauthorized(r, sess.Role))
            .ToList();
        return Success(list);
    }

    private sealed record ReceiptRequestInput(long SaleId, PrinterPaperWidth PaperWidth = PrinterPaperWidth.Thermal80mm);

    private PosBridgeResponse HandleGetReceipt(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");

        var input = Deserialize<ReceiptRequestInput>(payload);
        var r = _db.GetSaleReceiptById(input.SaleId) ?? throw new InvalidOperationException("Comprobante no encontrado.");
        var sess = _auth.GetSessionState();
        var sanitized = RedactReceiptCostsIfUnauthorized(r, sess.Role);
        var settings = _db.GetStoreSettings();

        return Success(new
        {
            receipt = sanitized,
            plainTicket = ReceiptFormatter.BuildPlainTicketText(settings, sanitized, input.PaperWidth),
            printableHtml = ReceiptFormatter.BuildPrintableHtml(settings, sanitized, input.PaperWidth)
        });
    }

    private sealed record VoidSaleInput(long SaleId, string Reason, string? MasterPinOverride = null);

    private PosBridgeResponse HandleVoidSale(JsonElement payload)
    {
        var input = Deserialize<VoidSaleInput>(payload);
        var check = _auth.Authorize(PosPermission.VoidSale, input.MasterPinOverride);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Anulación requiere autorización o PIN maestro.");

        var sess = _auth.GetSessionState();
        _db.VoidSale(input.SaleId, input.Reason, sess.Username, sess.Role);
        return Success(new { voidedSaleId = input.SaleId });
    }

    private sealed record PrintReceiptInput(long SaleId, PrinterPaperWidth PaperWidth, string? PrinterName, bool RawEscPos = true);

    private PosBridgeResponse HandlePrintReceipt(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");

        var input = Deserialize<PrintReceiptInput>(payload);
        var receipt = _db.GetSaleReceiptById(input.SaleId) ?? throw new InvalidOperationException("Venta no encontrada.");
        var settings = _db.GetStoreSettings();
        string html = ReceiptFormatter.BuildPrintableHtml(settings, RedactReceiptCostsIfUnauthorized(receipt, _auth.GetSessionState().Role), input.PaperWidth);

        if (input.RawEscPos && input.PaperWidth is PrinterPaperWidth.Thermal58mm or PrinterPaperWidth.Thermal80mm)
        {
            string targetPrinter = string.IsNullOrWhiteSpace(input.PrinterName) ? settings.DefaultPrinterName : input.PrinterName;
            if (!string.IsNullOrWhiteSpace(targetPrinter))
            {
                byte[] esc = ReceiptFormatter.BuildEscPosPayload(settings, receipt, input.PaperWidth);
                var (ok, err) = EscPosRawPrinter.SendRawBytes(targetPrinter, esc, $"LexPOS {receipt.DocumentNumber}");
                if (!ok) return Fail(500, err ?? "No se pudo imprimir por ticketera RAW.");
                return Success(new { printedRaw = true, printerName = targetPrinter, printableHtml = html });
            }
        }

        return Success(new { printedRaw = false, printableHtml = html });
    }

    private PosBridgeResponse HandleRecordPurchase(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManagePurchases);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");

        var req = Deserialize<PurchaseRequest>(payload);
        var sess = _auth.GetSessionState();
        long pid = _db.RecordPurchase(req, sess.Username, sess.Role);
        return Success(new { purchaseId = pid });
    }

    private PosBridgeResponse HandleListPurchases(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManagePurchases);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        int limit = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 100;
        return Success(_db.ListPurchases(limit));
    }

    private sealed record KardexQueryInput(long? ProductId = null, int Limit = 200);

    private PosBridgeResponse HandleListKardex(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManagePurchases);
        if (!check.Allowed)
        {
            var prodCheck = _auth.Authorize(PosPermission.ManageProducts);
            if (!prodCheck.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        }
        var input = payload.ValueKind == JsonValueKind.Undefined || payload.ValueKind == JsonValueKind.Null
            ? new KardexQueryInput()
            : Deserialize<KardexQueryInput>(payload);
        bool canCost = RoleMatrixHelper.HasPermission(_auth.GetSessionState().Role, PosPermission.ViewProfitAndCosts);
        var rows = _db.ListKardexMovements(input.ProductId, input.Limit)
            .Select(k => canCost ? k : k with { UnitCostMicros = 0 })
            .ToList();
        return Success(rows);
    }

    private PosBridgeResponse HandleGetOpenShift()
    {
        var check = _auth.Authorize(PosPermission.ManageCashShift);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        return Success(_db.GetOpenCashShift());
    }

    private sealed record OpenShiftInput(long OpeningPenCents, long OpeningUsdCents);

    private PosBridgeResponse HandleOpenShift(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageCashShift);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<OpenShiftInput>(payload);
        var sess = _auth.GetSessionState();
        return Success(_db.OpenCashShift(input.OpeningPenCents, input.OpeningUsdCents, sess.Username, sess.DisplayName, sess.Role));
    }

    private sealed record CashMovementInput(bool IsCashIn, long AmountCents, string Reason);

    private PosBridgeResponse HandleCashMovement(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageCashShift);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<CashMovementInput>(payload);
        var sess = _auth.GetSessionState();
        return Success(_db.RecordCashDrawerMovement(input.IsCashIn, input.AmountCents, input.Reason, sess.Username, sess.Role));
    }

    private sealed record CloseShiftInput(long CountedPenCents, long CountedUsdCents);

    private PosBridgeResponse HandleCloseShift(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageCashShift);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<CloseShiftInput>(payload);
        var sess = _auth.GetSessionState();
        return Success(_db.CloseOpenCashShift(input.CountedPenCents, input.CountedUsdCents, sess.Username, sess.Role));
    }

    private PosBridgeResponse HandleListShifts(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageCashShift);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        int limit = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 50;
        return Success(_db.ListCashShifts(limit));
    }

    private PosBridgeResponse HandleListCreditCustomers()
    {
        var check = _auth.Authorize(PosPermission.ManageCustomersCredit);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        return Success(_db.ListCreditCustomers());
    }

    private sealed record CreditCustomerInput(string Name, string Document, string Phone);

    private PosBridgeResponse HandleCreateCreditCustomer(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageCustomersCredit);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<CreditCustomerInput>(payload);
        return Success(_db.CreateOrUpdateCreditCustomer(input.Name, input.Document, input.Phone));
    }

    private sealed record CreditPaymentInput(long CustomerId, long AmountCents, string Note);

    private PosBridgeResponse HandleRecordCreditPayment(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageCustomersCredit);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<CreditPaymentInput>(payload);
        var sess = _auth.GetSessionState();
        long newBal = _db.RecordCustomerCreditPayment(input.CustomerId, input.AmountCents, input.Note, sess.Username, sess.Role);
        return Success(new { balanceCents = newBal });
    }

    private PosBridgeResponse HandleListCoupons()
    {
        var check = _auth.Authorize(PosPermission.ApplyDiscount);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        return Success(_db.ListCoupons());
    }

    private sealed record CreateCouponInput(string Code, string Description, int PercentBps, long FixedCents, int MaxUses);

    private PosBridgeResponse HandleCreateCoupon(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ApplyDiscount);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<CreateCouponInput>(payload);
        var sess = _auth.GetSessionState();
        _db.CreateCoupon(input.Code, input.Description, input.PercentBps, input.FixedCents, input.MaxUses, sess.Username, sess.Role);
        return Success(new { created = input.Code.ToUpperInvariant() });
    }

    private sealed record ToggleCouponInput(long CouponId, bool IsActive);

    private PosBridgeResponse HandleToggleCoupon(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ApplyDiscount);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<ToggleCouponInput>(payload);
        var sess = _auth.GetSessionState();
        _db.ToggleCouponActive(input.CouponId, input.IsActive, sess.Username, sess.Role);
        return Success(new { input.CouponId, input.IsActive });
    }

    private sealed record DateRangeInput(long FromMs, long ToMs);

    private PosBridgeResponse HandleGetSalesReport(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ExportBackupsAndReports);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<DateRangeInput>(payload);
        bool canProfit = RoleMatrixHelper.HasPermission(_auth.GetSessionState().Role, PosPermission.ViewProfitAndCosts);
        return Success(_db.GetSalesReport(input.FromMs, input.ToMs, canProfit));
    }

    private PosBridgeResponse HandleExportSalesCsv(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ExportBackupsAndReports);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<DateRangeInput>(payload);
        return Success(new { csv = _db.ExportSalesCsv(input.FromMs, input.ToMs) });
    }

    private sealed record SaveSettingsInput(StoreSettings Settings, string? NewMasterPin = null, bool ClearMasterPin = false, string? MasterPinOverride = null);

    private PosBridgeResponse HandleSaveStoreSettings(JsonElement payload)
    {
        var input = Deserialize<SaveSettingsInput>(payload);
        var check = _auth.Authorize(PosPermission.ManageStoreSettings, input.MasterPinOverride);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");

        if (input.Settings.AccessMode == AccessMode.MultiUserRoles && _db.GetUsersCount() == 0)
            return Fail(400, "Crea primero al menos un usuario Administrador antes de activar el modo multi-usuario.");

        _db.SaveStoreSettings(input.Settings with { OnboardingCompleted = true }, input.NewMasterPin, input.ClearMasterPin);
        _auth.RefreshAutoSession();
        return Success(new { settings = _db.GetStoreSettings(), session = _auth.GetSessionState() });
    }

    private PosBridgeResponse HandleListUsers()
    {
        var check = _auth.Authorize(PosPermission.ManageUsers);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Solo el Administrador puede gestionar usuarios.");
        return Success(_db.ListUsers());
    }

    private sealed record CreateUserInput(string Username, string DisplayName, PosRole Role, string Password);

    private PosBridgeResponse HandleCreateUser(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageUsers);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Solo el Administrador puede crear usuarios.");
        var input = Deserialize<CreateUserInput>(payload);
        var sess = _auth.GetSessionState();
        return Success(_db.CreateUser(input.Username, input.DisplayName, input.Role, input.Password, sess.Username, sess.Role));
    }

    private sealed record UpdateUserInput(long UserId, PosRole Role, bool IsActive, string? NewPassword = null);

    private PosBridgeResponse HandleUpdateUser(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageUsers);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Solo el Administrador puede editar roles de usuarios.");
        var input = Deserialize<UpdateUserInput>(payload);
        var sess = _auth.GetSessionState();
        _db.UpdateUserRoleAndStatus(input.UserId, input.Role, input.IsActive, input.NewPassword, sess.Username, sess.Role);
        return Success(new { updatedUserId = input.UserId });
    }

    private PosBridgeResponse HandleGetAuditLog(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ViewAuditLog);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        int limit = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 100;
        return Success(_db.GetAuditLogs(limit));
    }

    private PosBridgeResponse HandleGetSunatConfig()
    {
        var check = _auth.Authorize(PosPermission.ManagePrintingAndSunat);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        return Success(_db.GetSunatSettings());
    }

    private sealed record SaveSunatInput(SunatSettings Settings, string? NewSolPassword, string? NewPfxPassword, string? NewExternalToken);

    private PosBridgeResponse HandleSaveSunatConfig(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManagePrintingAndSunat);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<SaveSunatInput>(payload);
        if (input.Settings.Mode != SunatMode.Disabled && !SunatFoundationService.IsValidRuc(input.Settings.Ruc))
            return Fail(400, "El RUC ingresado no cumple el dígito verificador SUNAT (módulo 11).");

        var sess = _auth.GetSessionState();
        _db.SaveSunatSettings(input.Settings, input.NewSolPassword, input.NewPfxPassword, input.NewExternalToken, sess.Username, sess.Role);
        return Success(_db.GetSunatSettings());
    }

    private PosBridgeResponse HandleListSunatQueue(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManagePrintingAndSunat);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        int limit = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 100;
        return Success(_db.ListSunatQueue(limit));
    }

    private sealed record UpdateSunatStatusInput(long SaleId, string Status, string? LastError = null);

    private PosBridgeResponse HandleUpdateSunatStatus(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManagePrintingAndSunat);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<UpdateSunatStatusInput>(payload);
        var sess = _auth.GetSessionState();
        _db.UpdateSunatQueueStatus(input.SaleId, input.Status, input.LastError, sess.Username, sess.Role);
        return Success(new { input.SaleId, input.Status });
    }

    private sealed record BackupPasswordInput(string Password, string? BackupBase64 = null);

    private PosBridgeResponse HandleExportBackup(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ExportBackupsAndReports);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<BackupPasswordInput>(payload);
        var sess = _auth.GetSessionState();
        byte[] encrypted = _db.ExportEncryptedBackup(input.Password, sess.Username, sess.Role);
        return Success(new { base64 = Convert.ToBase64String(encrypted), suggestedFileName = $"LexPOS_Backup_{DateTime.Now:yyyyMMdd_HHmm}.lexbak" });
    }

    private PosBridgeResponse HandleRestoreBackup(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageStoreSettings);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403 Solo un Administrador puede restaurar la base de datos.");
        var input = Deserialize<BackupPasswordInput>(payload);
        if (string.IsNullOrWhiteSpace(input.BackupBase64))
            return Fail(400, "No se recibió el archivo de respaldo.");
        byte[] bytes = Convert.FromBase64String(input.BackupBase64);
        var sess = _auth.GetSessionState();
        _db.RestoreEncryptedBackup(bytes, input.Password, sess.Username, sess.Role);
        _auth.RefreshAutoSession();
        return Success(new { restored = true, settings = _db.GetStoreSettings(), session = _auth.GetSessionState() });
    }

    // ==================== EXCEL NATIVO & MIGRACIÓN ====================
    private sealed record TemplateInput(BusinessTemplate? Template = null);

    private PosBridgeResponse HandleDownloadExcelTemplate(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageProducts);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var settings = _db.GetStoreSettings();
        BusinessTemplate tpl = settings.Template;
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("template", out var tEl) && tEl.ValueKind == JsonValueKind.String)
        {
            if (Enum.TryParse<BusinessTemplate>(tEl.GetString(), true, out var parsed)) tpl = parsed;
        }
        byte[] wb = CatalogMigrationService.BuildStarterExcelTemplate(tpl);
        return Success(new
        {
            base64 = Convert.ToBase64String(wb),
            suggestedFileName = $"Plantilla_LexPOS_{tpl}.xlsx"
        });
    }

    private PosBridgeResponse HandleExportExcelWorkbook()
    {
        var check = _auth.Authorize(PosPermission.ExportBackupsAndReports);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        bool includeCost = RoleMatrixHelper.HasPermission(_auth.GetSessionState().Role, PosPermission.ViewProfitAndCosts);
        byte[] wb = CatalogMigrationService.ExportFullBusinessWorkbook(_db, includeCost);
        return Success(new
        {
            base64 = Convert.ToBase64String(wb),
            suggestedFileName = $"LexPOS_BaseCompleta_{DateTime.Now:yyyyMMdd_HHmm}.xlsx"
        });
    }

    private sealed record ExcelImportInput(
        string FileName,
        string Base64Data,
        Dictionary<string, int>? ColumnMap = null,
        DuplicateConflictMode ConflictMode = DuplicateConflictMode.UpdatePricesAndAddStock
    );

    private PosBridgeResponse HandlePreviewExcelImport(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageProducts);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");

        var input = Deserialize<ExcelImportInput>(payload);
        byte[] raw = Convert.FromBase64String(input.Base64Data);
        var table = SimpleXlsxCodec.ParseSpreadsheet(input.FileName, raw);
        var map = (input.ColumnMap != null && input.ColumnMap.Count > 0)
            ? input.ColumnMap
            : CatalogMigrationService.SuggestColumnMapping(table.Headers);

        var (dryRun, _) = CatalogMigrationService.AnalyzeImport(_db, table, map, input.ConflictMode);
        return Success(new
        {
            headers = table.Headers,
            sampleRows = table.Rows.Take(5).ToList(),
            targetFields = CatalogMigrationService.StandardTargetFields,
            suggestedMap = map,
            dryRun
        });
    }

    private PosBridgeResponse HandleExecuteExcelImport(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageProducts);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var priceCheck = _auth.Authorize(PosPermission.EditCatalogPrices);
        if (!priceCheck.Allowed) return Fail(priceCheck.StatusCode, priceCheck.Reason ?? "403");

        var input = Deserialize<ExcelImportInput>(payload);
        byte[] raw = Convert.FromBase64String(input.Base64Data);
        var table = SimpleXlsxCodec.ParseSpreadsheet(input.FileName, raw);
        var map = (input.ColumnMap != null && input.ColumnMap.Count > 0)
            ? input.ColumnMap
            : CatalogMigrationService.SuggestColumnMapping(table.Headers);

        var sess = _auth.GetSessionState();
        var result = CatalogMigrationService.ExecuteImport(_db, table, map, input.ConflictMode, sess.Username, sess.Role);
        return Success(result);
    }

    private PosBridgeResponse HandleUndoLastExcelImport()
    {
        var check = _auth.Authorize(PosPermission.ManageProducts);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var priceCheck = _auth.Authorize(PosPermission.EditCatalogPrices);
        if (!priceCheck.Allowed) return Fail(priceCheck.StatusCode, priceCheck.Reason ?? "403");

        var sess = _auth.GetSessionState();
        _db.RestorePreImportAutoSnapshot(sess.Username, sess.Role);
        return Success(new { restored = true });
    }

    private PosBridgeResponse HandleGetReorderPlan()
    {
        var check = _auth.Authorize(PosPermission.ManagePurchases);
        if (!check.Allowed)
        {
            var prodCheck = _auth.Authorize(PosPermission.ManageProducts);
            if (!prodCheck.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        }
        return Success(CatalogMigrationService.BuildLowStockAndExpiryReorderPlan(_db));
    }

    // ==================== LEX ALERTS LAN BRIDGE & ARQUEO ====================
    private PosBridgeResponse HandleGetLexAlertsState()
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        return Success(_alerts.GetLiveState());
    }

    private async Task<PosBridgeResponse> HandleDiscoverLexAlertsHostsAsync(CancellationToken ct)
    {
        var check = _auth.Authorize(PosPermission.ManageCashShift);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var list = await _alerts.DiscoverHostsAsync(1500, ct).ConfigureAwait(false);
        return Success(list);
    }

    private sealed record PairLexAlertsInput(string? HostIpOrQrUri, int Port, string Pin6, string PcAlias);

    private async Task<PosBridgeResponse> HandlePairLexAlertsAsync(JsonElement payload, CancellationToken ct)
    {
        var check = _auth.Authorize(PosPermission.ManageStoreSettings);
        if (!check.Allowed)
        {
            var cashCheck = _auth.Authorize(PosPermission.ManageCashShift);
            if (!cashCheck.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        }
        var input = Deserialize<PairLexAlertsInput>(payload);
        var state = await _alerts.PairAsync(input.HostIpOrQrUri, input.Port, input.Pin6, input.PcAlias, ct).ConfigureAwait(false);
        return Success(state);
    }

    private PosBridgeResponse HandleUnpairLexAlerts()
    {
        var check = _auth.Authorize(PosPermission.ManageStoreSettings);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        _alerts.Stop();
        var sess = _auth.GetSessionState();
        _db.ClearLexAlertsPairing(sess.Username, sess.Role);
        return Success(_alerts.GetLiveState());
    }

    private sealed record LexAlertsPrefsInput(
        bool SpeakOnPc,
        bool AutoMatchCheckout,
        string? PcVoiceName = null,
        int? PcVoiceRate = null,
        int? PcVoiceVolume = null,
        bool? PcVoiceChime = null,
        string? PcVoiceStyle = null,
        bool? PcVoiceCode = null);

    private PosBridgeResponse HandleSetLexAlertsPrefs(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageCashShift);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<LexAlertsPrefsInput>(payload);
        _db.UpdateLexAlertsPreferences(
            input.SpeakOnPc,
            input.AutoMatchCheckout,
            input.PcVoiceName,
            input.PcVoiceRate,
            input.PcVoiceVolume,
            input.PcVoiceChime,
            input.PcVoiceStyle,
            input.PcVoiceCode);
        return Success(_alerts.GetLiveState());
    }

    private sealed record ListAlertsInput(string? StatusFilter = null, int Limit = 80);

    private PosBridgeResponse HandleListIncomingAlerts(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = payload.ValueKind == JsonValueKind.Object ? Deserialize<ListAlertsInput>(payload) : new ListAlertsInput();
        return Success(_db.ListIncomingAlerts(input.StatusFilter, input.Limit));
    }

    private sealed record ActionAlertInput(long AlertId, string ActionStatus, long? FiadoCustomerId = null, string? Note = null);

    private PosBridgeResponse HandleActionIncomingAlert(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<ActionAlertInput>(payload);
        if (input.ActionStatus == "AppliedToFiado")
        {
            var creditCheck = _auth.Authorize(PosPermission.ManageCustomersCredit);
            if (!creditCheck.Allowed) return Fail(creditCheck.StatusCode, creditCheck.Reason ?? "403");
        }
        var sess = _auth.GetSessionState();
        return Success(_db.UpdateIncomingAlertAction(input.AlertId, input.ActionStatus, input.FiadoCustomerId, input.Note, sess.Username, sess.Role));
    }

    private sealed record ShiftCompareInput(long ShiftId);

    private PosBridgeResponse HandleGetShiftLexAlertsComparison(JsonElement payload)
    {
        var check = _auth.Authorize(PosPermission.ManageCashShift);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var input = Deserialize<ShiftCompareInput>(payload);
        return Success(_db.GetShiftLexAlertsComparison(input.ShiftId));
    }

    private PosBridgeResponse HandleTestPcVoice()
    {
        var check = _auth.Authorize(PosPermission.Sell);
        if (!check.Allowed) return Fail(check.StatusCode, check.Reason ?? "403");
        var cfg = _db.GetLexAlertsConfig();
        LexAlertsLanService.SpeakPaymentSafe("yape", 1550, "Junior Jhair", "482", cfg);
        return Success(new { spoken = true, voiceStatus = LexPosVoiceEngine.LastVoiceStatus });
    }

    private static SaleReceiptRecord RedactReceiptCostsIfUnauthorized(SaleReceiptRecord r, PosRole role)
    {
        if (RoleMatrixHelper.HasPermission(role, PosPermission.ViewProfitAndCosts))
            return r;
        var cleanLines = r.Lines.Select(l => l with { EstimatedCostCents = 0 }).ToList();
        return r with { Lines = cleanLines };
    }

    private string? LoadMediaDataUri(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        string safeFile = Path.GetFileName(relativePath);
        string full = Path.Combine(_db.MediaDirectory, safeFile);
        if (!File.Exists(full)) return null;
        byte[] bytes = File.ReadAllBytes(full);
        return "data:image/png;base64," + Convert.ToBase64String(bytes);
    }

    private static T Deserialize<T>(JsonElement el)
    {
        if (el.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            throw new ArgumentException("Faltan parámetros en la solicitud.");
        return el.Deserialize<T>(JsonOpts) ?? throw new ArgumentException("Parámetros inválidos.");
    }

    private static PosBridgeResponse Success(object? data) => new(true, 200, null, data);
    private static PosBridgeResponse Fail(int code, string error) => new(false, code, error, null);
}
