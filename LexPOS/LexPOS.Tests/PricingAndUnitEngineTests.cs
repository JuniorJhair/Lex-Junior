using LexPOS.Core.Models;
using LexPOS.Core.Services;
using LexPOS.Core.Services.Sunat;
using Xunit;

namespace LexPOS.Tests;

public class PricingAndUnitEngineTests
{
    private static ProductItem CreateSugarProduct() => new(
        Id: 1,
        Sku: "AZU-001",
        Name: "Azúcar Rubia Granel",
        Category: "Abarrotes",
        BaseUnit: MeasurementUnit.Gram,
        StockBaseUnits: 50_000, // 50 kg
        MinStockBaseUnits: 5_000,
        AverageCostPerBaseUnitMicros: 2_200, // S/ 2.20 / kg
        BulkPricePerDisplayUnitCents: 300,   // S/ 3.00 / kg
        AllowBulkWeight: true,
        AllowSellByMoneyAmount: true,
        IsTaxExempt: false,
        IsActive: true,
        ImageRelativePath: null,
        Presentations: new[]
        {
            new ProductPresentation(10, 1, "1 Kg", 1000, 300, "7750001", true, true),
            new ProductPresentation(11, 1, "Saco 50 Kg", 50_000, 14_000, "7750050", false, false)
        },
        Batches: Array.Empty<ProductBatch>()
    );

    private static ProductItem CreatePillProduct() => new(
        Id: 2,
        Sku: "FAR-001",
        Name: "Paracetamol 500mg",
        Category: "Farmacia",
        BaseUnit: MeasurementUnit.Unit,
        StockBaseUnits: 300,
        MinStockBaseUnits: 20,
        AverageCostPerBaseUnitMicros: 150_000, // S/ 0.15 / pastilla
        BulkPricePerDisplayUnitCents: 50,
        AllowBulkWeight: false,
        AllowSellByMoneyAmount: false,
        IsTaxExempt: false,
        IsActive: true,
        ImageRelativePath: null,
        Presentations: new[]
        {
            new ProductPresentation(20, 2, "Pastilla (Unidad)", 1, 50, "FAR-U", true, false),
            new ProductPresentation(21, 2, "Blíster (10)", 10, 400, "FAR-B", false, false),
            new ProductPresentation(22, 2, "Caja (100)", 100, 3200, "FAR-C", false, false)
        },
        Batches: Array.Empty<ProductBatch>()
    );

    [Fact]
    public void PharmacyPresentations_DeductExactBaseUnitsAndApplyTieredPrice()
    {
        var med = CreatePillProduct();

        var single = PricingAndUnitEngine.ComputeSaleLine(med, new CartLineRequest(2, 20, SaleLineMode.Presentation, 3, 0), med.Presentations[0]);
        Assert.Equal(3, single.DeductedBaseUnits);
        Assert.Equal(150, single.LineSubtotalCents); // 3 * S/ 0.50 = S/ 1.50

        var blister = PricingAndUnitEngine.ComputeSaleLine(med, new CartLineRequest(2, 21, SaleLineMode.Presentation, 2, 0), med.Presentations[1]);
        Assert.Equal(20, blister.DeductedBaseUnits);
        Assert.Equal(800, blister.LineSubtotalCents); // 2 blisters = S/ 8.00 (vs S/ 10.00 suelto)

        var box = PricingAndUnitEngine.ComputeSaleLine(med, new CartLineRequest(2, 22, SaleLineMode.Presentation, 1, 0), med.Presentations[2]);
        Assert.Equal(100, box.DeductedBaseUnits);
        Assert.Equal(3200, box.LineSubtotalCents);
    }

    [Fact]
    public void MoneyAmountBulk_CalculatesExactGramsForFiftyCentsAndTwoEighty()
    {
        var sugar = CreateSugarProduct();

        // Cliente pide 50 céntimos de azúcar cuando el kilo cuesta S/ 3.00 -> 167 gramos
        var fiftyCents = PricingAndUnitEngine.ComputeSaleLine(sugar, new CartLineRequest(1, null, SaleLineMode.MoneyAmount, 0, 50), null);
        Assert.Equal(50, fiftyCents.LineSubtotalCents);
        Assert.Equal(167, fiftyCents.DeductedBaseUnits);

        // Cliente pide S/ 2.80 de azúcar cuando el kilo cuesta S/ 3.00 -> 933 gramos
        var twoEighty = PricingAndUnitEngine.ComputeSaleLine(sugar, new CartLineRequest(1, null, SaleLineMode.MoneyAmount, 0, 280), null);
        Assert.Equal(280, twoEighty.LineSubtotalCents);
        Assert.Equal(933, twoEighty.DeductedBaseUnits);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-50)]
    public void NegativeOrZeroQuantities_AlwaysThrow(long badQty)
    {
        var pill = CreatePillProduct();
        Assert.ThrowsAny<Exception>(() =>
            PricingAndUnitEngine.ComputeSaleLine(pill, new CartLineRequest(2, 20, SaleLineMode.Presentation, badQty, 0), pill.Presentations[0]));

        var sugar = CreateSugarProduct();
        Assert.ThrowsAny<Exception>(() =>
            PricingAndUnitEngine.ComputeSaleLine(sugar, new CartLineRequest(1, null, SaleLineMode.MoneyAmount, 0, badQty), null));
    }

    [Fact]
    public void UsdConversionAndIgvBreakdown_UseExactIntegerMath()
    {
        // 10 USD a S/ 3.75 = 3750 céntimos PEN (S/ 37.50)
        long penCents = PricingAndUnitEngine.ConvertPaymentToBaseCents(1000, CurrencyCode.USD, CurrencyCode.PEN, 3_750_000L);
        Assert.Equal(3750, penCents);

        // Total S/ 11.80 con IGV 18% incluido -> Op. Gravada S/ 10.00 + IGV S/ 1.80
        var (opGravada, igv) = PricingAndUnitEngine.ExtractTaxBreakdown(1180, true, 18);
        Assert.Equal(1000, opGravada);
        Assert.Equal(180, igv);
    }

    [Fact]
    public void SunatRucValidation_ChecksModulo11CheckDigit()
    {
        Assert.True(SunatFoundationService.IsValidRuc("20100070970")); // SUNAT RUC válido conocido
        Assert.False(SunatFoundationService.IsValidRuc("20100070971"));
        Assert.False(SunatFoundationService.IsValidRuc("99123456789"));
        Assert.False(SunatFoundationService.IsValidRuc("123"));
    }
}
