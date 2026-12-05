using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LexPOS.Core.Data;
using LexPOS.Core.Models;

namespace LexPOS.Core.Services;

public sealed class ExchangeRateService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private readonly PosDatabase _db;

    public ExchangeRateService(PosDatabase db)
    {
        _db = db;
    }

    public async Task<ExchangeRateState> RefreshStatusAsync(CancellationToken ct = default)
    {
        var settings = _db.GetStoreSettings();
        var stored = _db.GetStoredExchangeRate();

        if (settings.UseManualUsdRateOnly)
        {
            return stored with
            {
                BuyRateMicros = settings.ManualUsdRateMicros,
                SellRateMicros = settings.ManualUsdRateMicros,
                SourceLabel = "Operando 100% Local (Tasa fija de tienda)",
                IsOnlineLive = false
            };
        }

        if (!settings.Features.EnableOnlineUsdRateLookup)
        {
            return stored with
            {
                SourceLabel = "Operando 100% Local",
                IsOnlineLive = false
            };
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://open.er-api.com/v6/latest/USD");
            req.Headers.TryAddWithoutValidation("User-Agent", "LexJuniorPOS/1.0");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (TryParseUsdToPenRateMicros(json, out long midRateMicros))
                {
                    long buyMicros = midRateMicros - 10_000L;  // spread comercial suave de referencia -0.01
                    long sellMicros = midRateMicros + 10_000L; // +0.01
                    _db.SaveExchangeRate(buyMicros, sellMicros, "API Pública USD/PEN");
                    var updated = _db.GetStoredExchangeRate();
                    return updated with { IsOnlineLive = true };
                }
            }
        }
        catch
        {
            // Falla de red silenciosa: el sistema opera 100% local sin interrumpir ventas.
        }

        return stored with
        {
            SourceLabel = "Operando 100% Local (Sin conexión)",
            IsOnlineLive = false
        };
    }

    public static bool TryParseUsdToPenRateMicros(string json, out long rateMicros)
    {
        rateMicros = 0;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("rates", out var rates))
                return false;

            if (!rates.TryGetProperty("PEN", out var penProp) ||
                penProp.ValueKind != JsonValueKind.Number)
            {
                return false;
            }

            decimal penVal = penProp.GetDecimal();
            if (penVal < 1.0m || penVal > 15.0m)
                return false;

            rateMicros = checked((long)Math.Round(penVal * PricingAndUnitEngine.MicrosScale, 0, MidpointRounding.AwayFromZero));
            return true;
        }
        catch
        {
            return false;
        }
    }
}
