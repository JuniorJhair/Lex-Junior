using System;
using System.Collections.Generic;

namespace LexPOS.Core.Models;

public enum BusinessTemplate
{
    General,
    GroceryStore,   // Bodega / Minimarket (granel, venta por S/ monto, presentaciones, fiados)
    Pharmacy,       // Botica / Farmacia (unidad, blíster, caja, lotes y vencimiento)
    Restaurant,     // Cafetería / Restaurante (comandas y modificadores)
    HardwareStore   // Ferretería / Librería (metros, cajas, millar, proformas)
}

public enum AccessMode
{
    DirectNoUsers,          // Acceso directo sin contraseñas ni usuarios
    DirectWithMasterPin,    // Venta libre, pero exige PIN maestro para editar precios, anular o Ajustes
    MultiUserRoles          // Usuarios individuales con roles, sesiones y tablero por rol
}

public enum PosRole
{
    Admin,
    Supervisor,
    Cashier,
    Warehouse
}

[Flags]
public enum PosPermission : long
{
    None = 0,
    Sell = 1L << 0,
    SellByMoneyAmount = 1L << 1,
    ApplyDiscount = 1L << 2,
    EditCatalogPrices = 1L << 3,
    ManageProducts = 1L << 4,
    ManagePurchases = 1L << 5,
    VoidSale = 1L << 6,
    ViewProfitAndCosts = 1L << 7,
    ManageCashShift = 1L << 8,
    ManageCustomersCredit = 1L << 9,
    ManageUsers = 1L << 10,
    ManageStoreSettings = 1L << 11,
    ManagePrintingAndSunat = 1L << 12,
    ExportBackupsAndReports = 1L << 13,
    ViewAuditLog = 1L << 14,
    All = ~0L
}

public enum MeasurementUnit
{
    Unit,       // Unidades enteras (pastilla, botella, unidad)
    Gram,       // Gramos (base para ventas por kg / g / monto en soles)
    Milliliter, // Mililitros (litros / ml)
    Meter       // Metros (cable, soga, tela) -> milímetros o centímetros si aplica; aquí unidad entera base = 1 cm o 1 m
}

public enum SaleLineMode
{
    Presentation,   // Por presentación fija: Unidad (1), Blíster (10), Media docena (6), Docena (12), Caja (24)
    BulkWeight,     // Por peso o volumen directo (ej. 1.500 kg -> 1500 g)
    MoneyAmount     // Por monto en moneda base (ej. S/ 0.50 o S/ 2.80 de azúcar)
}

public enum PaymentMethod
{
    Cash,
    Yape,
    Plin,
    Card,
    BankTransfer,
    CreditFiado
}

public enum CurrencyCode
{
    PEN,
    USD
}

public enum ReceiptType
{
    NotaVenta,
    Boleta,
    Factura,
    Proforma,
    Comanda
}

public enum PrinterPaperWidth
{
    Thermal58mm,
    Thermal80mm,
    PageA4,
    PageA5
}

public enum SunatEnvironment
{
    Beta,
    Production
}

public enum SunatMode
{
    Disabled,
    DirectLocalCdt,
    ExternalOseApi
}

public sealed record FeatureFlagsConfig
{
    public bool EnableBulkAndWeight { get; init; } = true;
    public bool EnableSellByMoneyAmount { get; init; } = true;
    public bool EnableBatchesAndExpiry { get; init; } = false;
    public bool EnablePurchasesAndKardex { get; init; } = true;
    public bool EnableCreditFiados { get; init; } = true;
    public bool EnableUsdMultiCurrency { get; init; } = false;
    public bool EnableOnlineUsdRateLookup { get; init; } = true;
    public bool EnableThermalPrinting { get; init; } = true;
    public bool EnableSunatModule { get; init; } = false;
    public bool EnableAuditLog { get; init; } = true;
    public bool AllowNegativeStock { get; init; } = false;
}

public sealed record StoreSettings
{
    public bool OnboardingCompleted { get; init; } = false;
    public BusinessTemplate Template { get; init; } = BusinessTemplate.General;
    public AccessMode AccessMode { get; init; } = AccessMode.DirectNoUsers;
    public string BusinessName { get; init; } = "Mi Negocio";
    public string TradeName { get; init; } = string.Empty;
    public string RucOrDni { get; init; } = string.Empty;
    public string Address { get; init; } = string.Empty;
    public string Phone { get; init; } = string.Empty;
    public string FooterNote { get; init; } = "¡Gracias por su compra!";
    public string? LogoRelativePath { get; init; }
    public CurrencyCode BaseCurrency { get; init; } = CurrencyCode.PEN;
    public long ManualUsdRateMicros { get; init; } = 3_750_000L; // 3.75 PEN por 1 USD
    public bool UseManualUsdRateOnly { get; init; } = false;
    public bool EnableTaxIgvBreakdown { get; init; } = false;
    public int IgvPercent { get; init; } = 18;
    public ReceiptType DefaultReceiptType { get; init; } = ReceiptType.NotaVenta;
    public PrinterPaperWidth DefaultPaperWidth { get; init; } = PrinterPaperWidth.Thermal80mm;
    public string DefaultPrinterName { get; init; } = string.Empty;
    public bool OpenCashDrawerOnCashSale { get; init; } = false;
    public bool AutoCutPaper { get; init; } = true;
    public FeatureFlagsConfig Features { get; init; } = new();
    public bool HasMasterPin { get; init; } = false;
}

public sealed record PosUserSummary(
    long Id,
    string Username,
    string DisplayName,
    PosRole Role,
    bool IsActive,
    bool MustChangePassword,
    int FailedAttempts,
    long LockedUntilEpochMs,
    long CreatedAtEpochMs);

public sealed record AuthenticatedSession(
    string SessionId,
    long? UserId,
    string Username,
    string DisplayName,
    PosRole Role,
    PosPermission Permissions,
    AccessMode AccessMode,
    bool MasterPinUnlockedForSensitiveActions,
    long CreatedAtEpochMs);

public sealed record ProductPresentation(
    long Id,
    long ProductId,
    string Name,              // Ej: "Unidad", "Media Docena", "Docena", "Blíster", "Caja"
    long UnitsPerPresentation,// Ej: 1, 6, 12, 10, 100 (en unidad base; para granel 1000g = 1 Kg)
    long PriceCents,          // Precio oficial en céntimos de moneda base
    string? Barcode,
    bool IsDefault,
    bool AllowFractional);

public sealed record ProductBatch(
    long Id,
    long ProductId,
    string BatchCode,
    long QuantityBaseUnits,
    string? ExpiryDateIso,    // YYYY-MM-DD
    long CreatedAtEpochMs);

public sealed record ProductItem(
    long Id,
    string Sku,
    string Name,
    string Category,
    MeasurementUnit BaseUnit,
    long StockBaseUnits,
    long MinStockBaseUnits,
    long AverageCostPerBaseUnitMicros, // Costo promedio por 1 unidad base o por 1 kg/unidad en micros para precisión
    long BulkPricePerDisplayUnitCents, // Precio por 1 kg (1000g), 1 L (1000ml) o 1 unidad si vende por peso/monto
    bool AllowBulkWeight,
    bool AllowSellByMoneyAmount,
    bool IsTaxExempt,
    bool IsActive,
    string? ImageRelativePath,
    IReadOnlyList<ProductPresentation> Presentations,
    IReadOnlyList<ProductBatch> Batches);

public sealed record CartLineRequest(
    long ProductId,
    long? PresentationId,
    SaleLineMode Mode,
    long QuantityOrBaseUnits, // En Presentation: número de presentaciones (>0). En BulkWeight: base units (ej gramos >0). En MoneyAmount: ignorado.
    long RequestedAmountCents // En MoneyAmount: importe pedido en céntimos (ej 50 = S/ 0.50, 280 = S/ 2.80)
);

public sealed record PaymentLineRequest(
    PaymentMethod Method,
    CurrencyCode Currency,
    long TenderedCents,
    long? LinkedAlertId = null
);

public sealed record CheckoutRequest(
    string IdempotencyKey,
    ReceiptType ReceiptType,
    PrinterPaperWidth PaperWidth,
    string? CustomerName,
    string? CustomerDocument,
    long? CustomerCreditId,
    string? CouponCode,
    long ManualDiscountCents,
    string? MasterPinOverride,
    IReadOnlyList<CartLineRequest> Lines,
    IReadOnlyList<PaymentLineRequest> Payments
);

public sealed record ComputedSaleLine(
    long ProductId,
    string ProductName,
    long? PresentationId,
    string PresentationLabel,
    SaleLineMode Mode,
    long UnitsPerPresentation,
    long RequestedCount,
    long DeductedBaseUnits,
    long UnitPriceCents,
    long LineSubtotalCents,
    long EstimatedCostCents);

public sealed record ComputedSalePayment(
    PaymentMethod Method,
    CurrencyCode Currency,
    long TenderedCents,
    long ExchangeRateMicros,
    long EquivalentBaseCents,
    long AppliedBaseCents,
    long ChangeBaseCents,
    bool VerifiedByLexAlerts = false,
    string? VerificationRef = null);

public sealed record SaleReceiptRecord(
    long SaleId,
    string DocumentNumber,
    ReceiptType ReceiptType,
    CurrencyCode BaseCurrency,
    long SubtotalCents,
    long DiscountCents,
    long TaxIgvCents,
    long TotalCents,
    long ChangeBaseCents,
    long BalanceCreditCents,
    string CustomerName,
    string CustomerDocument,
    string CashierDisplayName,
    bool IsVoided,
    long CreatedAtEpochMs,
    IReadOnlyList<ComputedSaleLine> Lines,
    IReadOnlyList<ComputedSalePayment> Payments,
    string? SunatHash,
    string? SunatQrPayload,
    string? SunatStatus);

public sealed record ExchangeRateState(
    CurrencyCode BaseCurrency,
    CurrencyCode QuoteCurrency,
    long BuyRateMicros,
    long SellRateMicros,
    string SourceLabel,
    bool IsOnlineLive,
    long UpdatedAtEpochMs);

public sealed record CashShiftSummary(
    long ShiftId,
    string CashierName,
    bool IsOpen,
    long OpenedAtEpochMs,
    long? ClosedAtEpochMs,
    long OpeningCashPenCents,
    long OpeningCashUsdCents,
    long CashPenSalesNetCents,
    long CashUsdSalesCents,
    long YapeCents,
    long PlinCents,
    long CardAndTransferCents,
    long CreditFiadoCents,
    long ManualCashInPenCents,
    long ManualCashOutPenCents,
    long ExpectedDrawerPenCents,
    long ExpectedDrawerUsdCents,
    int SalesCount);

public sealed record PurchaseLineRequest(
    long ProductId,
    long QuantityBaseUnits,
    long TotalLineCostCents,
    string? BatchCode,
    string? ExpiryDateIso);

public sealed record PurchaseRequest(
    string SupplierName,
    string SupplierDocument,
    string InvoiceReference,
    IReadOnlyList<PurchaseLineRequest> Lines);

public sealed record CustomerCreditSummary(
    long Id,
    string Name,
    string Document,
    string Phone,
    long BalanceCents,
    long UpdatedAtEpochMs);

public sealed record AuditEntry(
    long Id,
    long TimestampEpochMs,
    string ActorUsername,
    PosRole ActorRole,
    string Action,
    string ResourceType,
    string ResourceId,
    string Details,
    string IntegrityChainHash);

public sealed record SunatSettings(
    SunatMode Mode,
    SunatEnvironment Environment,
    string Ruc,
    string LegalName,
    string TradeName,
    string Ubigeo,
    string Address,
    string BoletaSeries,
    int NextBoletaCorrelative,
    string FacturaSeries,
    int NextFacturaCorrelative,
    string SolSecondaryUser,
    bool HasSolPasswordSaved,
    string? CertificatePfxPath,
    bool HasCertificatePasswordSaved,
    string? ExternalApiEndpoint,
    bool HasExternalApiTokenSaved);

public sealed record RoleMatrixHelper
{
    public static bool HasPermission(PosRole role, PosPermission permission)
        => (PermissionsFor(role) & permission) == permission;

    public static PosPermission PermissionsFor(PosRole role) => role switch
    {
        PosRole.Admin => PosPermission.All,
        PosRole.Supervisor =>
            PosPermission.Sell |
            PosPermission.SellByMoneyAmount |
            PosPermission.ApplyDiscount |
            PosPermission.EditCatalogPrices |
            PosPermission.ManageProducts |
            PosPermission.ManagePurchases |
            PosPermission.VoidSale |
            PosPermission.ManageCashShift |
            PosPermission.ManageCustomersCredit |
            PosPermission.ExportBackupsAndReports |
            PosPermission.ViewAuditLog,
        PosRole.Cashier =>
            PosPermission.Sell |
            PosPermission.SellByMoneyAmount |
            PosPermission.ManageCustomersCredit |
            PosPermission.ManageCashShift,
        PosRole.Warehouse =>
            PosPermission.ManageProducts |
            PosPermission.ManagePurchases |
            PosPermission.ExportBackupsAndReports,
        _ => PosPermission.None
    };
}
