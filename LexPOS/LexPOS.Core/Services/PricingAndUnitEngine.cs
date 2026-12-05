using System;
using System.Globalization;
using LexPOS.Core.Models;

namespace LexPOS.Core.Services;

public static class PricingAndUnitEngine
{
    public const long MicrosScale = 1_000_000L;

    public static long DisplayUnitScale(MeasurementUnit unit) => unit switch
    {
        MeasurementUnit.Gram => 1000L,       // 1 kg = 1000 g
        MeasurementUnit.Milliliter => 1000L, // 1 L = 1000 ml
        MeasurementUnit.Meter => 100L,       // 1 m = 100 cm
        MeasurementUnit.Unit => 1L,
        _ => 1L
    };

    public static string DisplayUnitShortLabel(MeasurementUnit unit) => unit switch
    {
        MeasurementUnit.Gram => "kg",
        MeasurementUnit.Milliliter => "L",
        MeasurementUnit.Meter => "m",
        MeasurementUnit.Unit => "unid",
        _ => "unid"
    };

    public static string BaseUnitShortLabel(MeasurementUnit unit) => unit switch
    {
        MeasurementUnit.Gram => "g",
        MeasurementUnit.Milliliter => "ml",
        MeasurementUnit.Meter => "cm",
        MeasurementUnit.Unit => "u",
        _ => "u"
    };

    public static ComputedSaleLine ComputeSaleLine(
        ProductItem product,
        CartLineRequest request,
        ProductPresentation? selectedPresentation)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(request);

        return request.Mode switch
        {
            SaleLineMode.Presentation => ComputePresentationLine(product, request, selectedPresentation),
            SaleLineMode.BulkWeight => ComputeBulkWeightLine(product, request),
            SaleLineMode.MoneyAmount => ComputeMoneyAmountLine(product, request),
            _ => throw new InvalidOperationException("Modo de venta no soportado.")
        };
    }

    private static ComputedSaleLine ComputePresentationLine(
        ProductItem product,
        CartLineRequest request,
        ProductPresentation? presentation)
    {
        if (presentation == null || presentation.ProductId != product.Id)
            throw new InvalidOperationException("La presentación seleccionada no pertenece al producto.");

        if (request.QuantityOrBaseUnits <= 0 || request.QuantityOrBaseUnits > 100_000L)
            throw new ArgumentOutOfRangeException(nameof(request.QuantityOrBaseUnits), "La cantidad debe ser mayor a 0.");

        if (presentation.UnitsPerPresentation <= 0 || presentation.PriceCents < 0)
            throw new InvalidOperationException("Configuración inválida en la presentación.");

        long deductedBase = checked(request.QuantityOrBaseUnits * presentation.UnitsPerPresentation);
        long subtotalCents = checked(request.QuantityOrBaseUnits * presentation.PriceCents);
        long costCents = ComputeEstimatedCostCents(deductedBase, product.AverageCostPerBaseUnitMicros);

        return new ComputedSaleLine(
            ProductId: product.Id,
            ProductName: product.Name,
            PresentationId: presentation.Id,
            PresentationLabel: presentation.Name,
            Mode: SaleLineMode.Presentation,
            UnitsPerPresentation: presentation.UnitsPerPresentation,
            RequestedCount: request.QuantityOrBaseUnits,
            DeductedBaseUnits: deductedBase,
            UnitPriceCents: presentation.PriceCents,
            LineSubtotalCents: subtotalCents,
            EstimatedCostCents: costCents);
    }

    private static ComputedSaleLine ComputeBulkWeightLine(ProductItem product, CartLineRequest request)
    {
        if (!product.AllowBulkWeight)
            throw new InvalidOperationException($"El producto '{product.Name}' no admite venta por peso/medida.");

        if (request.QuantityOrBaseUnits <= 0 || request.QuantityOrBaseUnits > 10_000_000L)
            throw new ArgumentOutOfRangeException(nameof(request.QuantityOrBaseUnits), "La cantidad en unidad base debe ser mayor a 0.");

        long scale = DisplayUnitScale(product.BaseUnit);
        long unitPriceCents = product.BulkPricePerDisplayUnitCents;
        if (unitPriceCents <= 0)
            throw new InvalidOperationException($"El producto '{product.Name}' no tiene precio por {DisplayUnitShortLabel(product.BaseUnit)}.");

        decimal exactCents = (decimal)request.QuantityOrBaseUnits * unitPriceCents / scale;
        long subtotalCents = Math.Max(1L, checked((long)Math.Round(exactCents, 0, MidpointRounding.AwayFromZero)));
        long costCents = ComputeEstimatedCostCents(request.QuantityOrBaseUnits, product.AverageCostPerBaseUnitMicros);

        return new ComputedSaleLine(
            ProductId: product.Id,
            ProductName: product.Name,
            PresentationId: null,
            PresentationLabel: FormatBaseQuantity(request.QuantityOrBaseUnits, product.BaseUnit),
            Mode: SaleLineMode.BulkWeight,
            UnitsPerPresentation: 1L,
            RequestedCount: request.QuantityOrBaseUnits,
            DeductedBaseUnits: request.QuantityOrBaseUnits,
            UnitPriceCents: unitPriceCents,
            LineSubtotalCents: subtotalCents,
            EstimatedCostCents: costCents);
    }

    private static ComputedSaleLine ComputeMoneyAmountLine(ProductItem product, CartLineRequest request)
    {
        if (!product.AllowSellByMoneyAmount)
            throw new InvalidOperationException($"El producto '{product.Name}' no admite venta por monto (ej. S/ 0.50).");

        // Permite desde S/ 0.10 en adelante (10 céntimos) o incluso desde 1 céntimo en monto libre válido > 0
        if (request.RequestedAmountCents <= 0 || request.RequestedAmountCents > 50_000_000L)
            throw new ArgumentOutOfRangeException(nameof(request.RequestedAmountCents), "El monto pedido debe ser mayor a 0.");

        long unitPriceCents = product.BulkPricePerDisplayUnitCents;
        if (unitPriceCents <= 0)
            throw new InvalidOperationException($"El producto '{product.Name}' no tiene precio por {DisplayUnitShortLabel(product.BaseUnit)}.");

        long scale = DisplayUnitScale(product.BaseUnit);
        decimal exactBaseUnits = (decimal)request.RequestedAmountCents * scale / unitPriceCents;
        long deductedBaseUnits = Math.Max(1L, checked((long)Math.Round(exactBaseUnits, 0, MidpointRounding.AwayFromZero)));
        long costCents = ComputeEstimatedCostCents(deductedBaseUnits, product.AverageCostPerBaseUnitMicros);
        string qtyText = FormatBaseQuantity(deductedBaseUnits, product.BaseUnit);

        return new ComputedSaleLine(
            ProductId: product.Id,
            ProductName: product.Name,
            PresentationId: null,
            PresentationLabel: $"{qtyText} (por monto)",
            Mode: SaleLineMode.MoneyAmount,
            UnitsPerPresentation: 1L,
            RequestedCount: deductedBaseUnits,
            DeductedBaseUnits: deductedBaseUnits,
            UnitPriceCents: unitPriceCents,
            LineSubtotalCents: request.RequestedAmountCents,
            EstimatedCostCents: costCents);
    }

    public static long ComputeEstimatedCostCents(long baseUnits, long averageCostPerBaseUnitMicros)
    {
        if (baseUnits <= 0 || averageCostPerBaseUnitMicros <= 0)
            return 0L;

        decimal exact = (decimal)baseUnits * averageCostPerBaseUnitMicros / MicrosScale;
        return checked((long)Math.Round(exact, 0, MidpointRounding.AwayFromZero));
    }

    public static long ConvertPaymentToBaseCents(
        long tenderedCents,
        CurrencyCode tenderedCurrency,
        CurrencyCode baseCurrency,
        long usdRateInPenMicros)
    {
        if (tenderedCents <= 0 || tenderedCents > 100_000_000L)
            throw new ArgumentOutOfRangeException(nameof(tenderedCents), "El monto entregado debe ser mayor a 0.");

        if (tenderedCurrency == baseCurrency)
            return tenderedCents;

        if (usdRateInPenMicros < 500_000L || usdRateInPenMicros > 50_000_000L)
            throw new InvalidOperationException("Tipo de cambio USD inválido.");

        decimal rate = (decimal)usdRateInPenMicros / MicrosScale;
        decimal converted = (baseCurrency == CurrencyCode.PEN && tenderedCurrency == CurrencyCode.USD)
            ? tenderedCents * rate
            : tenderedCents / rate;

        return checked((long)Math.Round(converted, 0, MidpointRounding.AwayFromZero));
    }

    public static (long SubtotalSinIgvCents, long IgvCents) ExtractTaxBreakdown(
        long totalAfterDiscountCents,
        bool enableIgvBreakdown,
        int igvPercent)
    {
        if (!enableIgvBreakdown || igvPercent <= 0 || totalAfterDiscountCents <= 0)
            return (totalAfterDiscountCents, 0L);

        decimal factor = 1m + (igvPercent / 100m);
        long baseGravada = checked((long)Math.Round(totalAfterDiscountCents / factor, 0, MidpointRounding.AwayFromZero));
        long igv = totalAfterDiscountCents - baseGravada;
        return (baseGravada, igv);
    }

    public static string CurrencySymbol(CurrencyCode code) => code switch
    {
        CurrencyCode.PEN => "S/",
        CurrencyCode.USD => "$",
        _ => "S/"
    };

    public static string FormatMoney(long cents, CurrencyCode code = CurrencyCode.PEN)
    {
        decimal val = cents / 100m;
        return $"{CurrencySymbol(code)} {val.ToString("0.00", CultureInfo.InvariantCulture)}";
    }

    public static string FormatBaseQuantity(long baseUnits, MeasurementUnit unit)
    {
        long scale = DisplayUnitScale(unit);
        if (unit == MeasurementUnit.Unit || scale <= 1L)
            return $"{baseUnits} u";

        if (baseUnits < scale)
            return $"{baseUnits} {BaseUnitShortLabel(unit)}";

        decimal displayVal = (decimal)baseUnits / scale;
        return $"{displayVal.ToString("0.###", CultureInfo.InvariantCulture)} {DisplayUnitShortLabel(unit)}";
    }
}
