namespace BS2.Application.Analytics;

public readonly record struct DatedAmount(DateOnly Date, decimal Amount);

/// <param name="Balances">Known balances, oldest first. Never empty.</param>
/// <param name="ZeroBefore">Worth nothing before the first known balance, e.g. a house before it was bought.</param>
public sealed record NetWorthSeries(IReadOnlyList<DatedAmount> Balances, IReadOnlyList<DatedAmount> Transactions, bool ZeroBefore = false);

/// <param name="Estimated">True when at least one account had no known balance around that point.</param>
public sealed record NetWorthMonthDto(string Month, decimal Total, bool Estimated);

public static class NetWorthCalculator
{
    /// <summary>Known balances further apart than this leave the days in between estimated.</summary>
    private const int MaxGapDays = 45;

    /// <summary>
    /// Value at the end of <paramref name="day"/>: the last known balance plus the transactions after it.
    /// What the transactions do not explain between two known balances is spread evenly over the days between them.
    /// Before the first known balance it walks back from that one, undoing the transactions in between.
    /// </summary>
    public static decimal ValueAt(NetWorthSeries series, DateOnly day)
    {
        var first = series.Balances[0];
        if (day < first.Date)
            return series.ZeroBefore ? 0 : first.Amount - series.Transactions.Where(t => t.Date > day && t.Date <= first.Date).Sum(t => t.Amount);

        var known = series.Balances.Last(b => b.Date <= day);
        var value = known.Amount + Flow(known.Date, day);
        if (Next(series, day) is not { } next) return value;

        var unexplained = next.Amount - known.Amount - Flow(known.Date, next.Date);
        return Math.Round(value + unexplained * (day.DayNumber - known.Date.DayNumber) / (next.Date.DayNumber - known.Date.DayNumber), 2);

        decimal Flow(DateOnly after, DateOnly until) => series.Transactions.Where(t => t.Date > after && t.Date <= until).Sum(t => t.Amount);
    }

    private static bool IsEstimated(NetWorthSeries series, DateOnly day)
    {
        if (day < series.Balances[0].Date) return !series.ZeroBefore;
        var known = series.Balances.Last(b => b.Date <= day);
        return known.Date != day && Next(series, day) is { } next && next.Date.DayNumber - known.Date.DayNumber > MaxGapDays;
    }

    private static DatedAmount? Next(NetWorthSeries series, DateOnly day) =>
        series.Balances.Where(b => b.Date > day).Select(b => (DatedAmount?)b).FirstOrDefault();

    /// <summary>Every month end from the oldest data point on; the last one is <paramref name="today"/>.</summary>
    public static DateOnly[] MonthEnds(IReadOnlyCollection<NetWorthSeries> series, DateOnly today)
    {
        if (series.Count == 0) return [];

        var start = series.SelectMany(s => s.Balances.Concat(s.Transactions)).Min(x => x.Date);
        var days = new List<DateOnly>();
        for (var m = new DateOnly(start.Year, start.Month, 1); m <= today; m = m.AddMonths(1))
        {
            var monthEnd = m.AddMonths(1).AddDays(-1);
            days.Add(monthEnd < today ? monthEnd : today);
        }
        return days.ToArray();
    }

    /// <summary>Totals at every month end.</summary>
    public static NetWorthMonthDto[] Months(IReadOnlyCollection<NetWorthSeries> series, DateOnly today) =>
        MonthEnds(series, today)
            .Select(day => new NetWorthMonthDto(AnalyticsCalculator.MonthKey(day), series.Sum(s => ValueAt(s, day)), series.Any(s => IsEstimated(s, day))))
            .ToArray();
}
