using BS2.Application.Analytics;

namespace BS2.Application.Abstractions;

public interface IPriceProvider
{
    /// <summary>
    /// Daily closing prices in EUR from a few days before <paramref name="from"/> until now, oldest first.
    /// Null when the source does not know the ISIN; throws when the source cannot be reached.
    /// </summary>
    Task<IReadOnlyList<DatedAmount>?> GetDailyPricesAsync(string isin, DateOnly from, CancellationToken ct);
}
