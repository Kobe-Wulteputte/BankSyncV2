using System.Text.Json;
using System.Text.RegularExpressions;
using BS2.Application.Abstractions;
using BS2.Application.Analytics;
using Microsoft.Extensions.DependencyInjection;

namespace BS2.Infrastructure.Prices;

/// <summary>
/// Yahoo Finance's public chart data: free and without a key, but unofficial. Only the ISIN and ticker are sent.
/// Any listing of the fund will do, because foreign prices are converted to EUR with the rate of the same day.
/// </summary>
public sealed partial class YahooPriceProvider(HttpClient http) : IPriceProvider
{
    public async Task<IReadOnlyList<DatedAmount>?> GetDailyPricesAsync(string isin, DateOnly from, CancellationToken ct)
    {
        if (!IsinPattern().IsMatch(isin)) return null;

        using var search = await GetAsync($"v1/finance/search?q={isin}&quotesCount=5&newsCount=0", ct);
        var symbol = search.RootElement.GetProperty("quotes").EnumerateArray()
            .Select(q => q.TryGetProperty("symbol", out var s) ? s.GetString() : null).FirstOrDefault(s => s is not null);
        if (symbol is null) return null;

        var (currency, closes) = await ChartAsync(symbol, from, ct);
        if (currency == "EUR" || closes.Count == 0) return closes;

        // London quotes some funds in pence.
        var scale = currency == "GBp" ? 0.01m : 1m;
        var (_, rates) = await ChartAsync(currency.ToUpperInvariant() + "EUR=X", from, ct);
        if (rates.Count == 0) return null;
        return closes.Select(c => c with { Amount = c.Amount * scale * (rates.LastOrDefault(r => r.Date <= c.Date) is { Amount: > 0 } rate ? rate : rates[0]).Amount }).ToList();
    }

    private async Task<(string Currency, List<DatedAmount> Closes)> ChartAsync(string symbol, DateOnly from, CancellationToken ct)
    {
        // A few days earlier, so the first day has a price even after a weekend or holiday.
        var start = new DateTimeOffset(from.AddDays(-10), TimeOnly.MinValue, TimeSpan.Zero).ToUnixTimeSeconds();
        var end = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();
        using var json = await GetAsync($"v8/finance/chart/{Uri.EscapeDataString(symbol)}?period1={start}&period2={end}&interval=1d", ct);

        var result = json.RootElement.GetProperty("chart").GetProperty("result")[0];
        var meta = result.GetProperty("meta");
        var closes = new List<DatedAmount>();
        if (result.TryGetProperty("timestamp", out var times))
        {
            var offset = meta.GetProperty("gmtoffset").GetInt64();
            var values = result.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close");
            for (var i = 0; i < times.GetArrayLength(); i++)
            {
                // Days without trading come as null.
                if (values[i].ValueKind != JsonValueKind.Number) continue;
                var day = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(times[i].GetInt64() + offset).UtcDateTime);
                closes.Add(new DatedAmount(day, decimal.Round((decimal)values[i].GetDouble(), 6)));
            }
        }
        return (meta.GetProperty("currency").GetString()!, closes);
    }

    private async Task<JsonDocument> GetAsync(string url, CancellationToken ct)
    {
        await using var stream = await http.GetStreamAsync(url, ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    [GeneratedRegex("^[A-Z]{2}[A-Z0-9]{9}[0-9]$")]
    private static partial Regex IsinPattern();
}

public static class PricesServiceCollectionExtensions
{
    public static IServiceCollection AddPrices(this IServiceCollection services)
    {
        services.AddHttpClient<IPriceProvider, YahooPriceProvider>(client =>
        {
            client.BaseAddress = new Uri("https://query1.finance.yahoo.com/");
            client.Timeout = TimeSpan.FromSeconds(20);
            // Without a browser-like agent Yahoo answers 429.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        });
        return services;
    }
}
