using System.Text.Json;
using BS2.Application.Abstractions;
using BS2.Application.Analytics;
using BS2.Application.Common;
using BS2.Domain.Entities;
using BS2.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BS2.Application.Investments;

/// <param name="Value">Null when the price source could not be reached; the scheduled sync tries again.</param>
public sealed record DegiroImportResult(int Trades, int New, decimal? Value);

/// <param name="Paid">What was paid minus what sales returned, costs included.</param>
public sealed record HoldingDto(string Name, string Isin, decimal Quantity, decimal Price, DateOnly PriceDate, decimal Value, decimal Paid);

/// <summary>
/// Keeps the Degiro account: the trades come from Degiro's Transactions.csv, the value is shares times the daily
/// price. Every refresh rebuilds all month-end balances, so a correction in the trades reaches the whole history.
/// </summary>
public sealed class InvestmentService(IAppDbContext db, IPriceProvider prices, IFieldEncryptor encryptor, IClock clock, ILogger<InvestmentService> logger)
{
    private const string Name = "Degiro";

    /// <summary>The price source may differ this much on average from what was paid on the same days.</summary>
    private const decimal MaxPriceDifference = 0.05m;

    /// <summary>What <see cref="Account.PortfolioJson"/> holds. <paramref name="Prices"/>: last known price per ISIN.</summary>
    private sealed record Portfolio(List<Trade> Trades, Dictionary<string, DatedAmount> Prices);

    public async Task<DegiroImportResult> ImportDegiroAsync(Guid userId, string? csv, CancellationToken ct = default)
    {
        List<Trade> trades;
        try
        {
            trades = DegiroTransactions.Parse(csv);
        }
        catch (ValidationException ex)
        {
            logger.LogWarning("Degiro file rejected: {Reason}", string.Join(' ', ex.Errors.SelectMany(e => e.Value)));
            throw;
        }
        if (trades.Count == 0) throw new ValidationException("csv", "The file has no trades.");

        var account = await EnsureAccountAsync(userId, ct);
        var known = Read(account);
        // An export can cover part of the history: it replaces its own period and leaves older and newer trades alone.
        var (from, to) = (trades.Min(t => t.Date), trades.Max(t => t.Date));
        var all = known.Trades.Where(t => t.Date < from || t.Date > to).Concat(trades).OrderBy(t => t.Date).ToList();
        account.PortfolioJson = JsonSerializer.Serialize(known with { Trades = all });
        account.BankConnection.LastSyncedAt = account.BankConnection.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);

        var value = await RefreshAsync(account, ct);
        return new DegiroImportResult(trades.Count, all.Count - known.Trades.Count, value);
    }

    /// <summary>New prices for every user, or for one.</summary>
    public async Task RefreshAllAsync(Guid? userId, CancellationToken ct = default)
    {
        var accounts = await db.Accounts.Where(a => a.PortfolioJson != null && a.IsActive && (userId == null || a.UserId == userId)).ToListAsync(ct);
        foreach (var account in accounts) await RefreshAsync(account, ct);
    }

    public async Task<HoldingDto[]> ListHoldingsAsync(Guid userId, CancellationToken ct = default)
    {
        var accounts = await db.Accounts.Where(a => a.PortfolioJson != null && a.IsActive && a.UserId == userId).ToListAsync(ct);
        return accounts.Select(Read)
            .SelectMany(p => p.Trades.GroupBy(t => t.Isin).Select(g =>
            {
                var quantity = g.Sum(t => t.Quantity);
                var price = p.Prices.TryGetValue(g.Key, out var known) ? known : new DatedAmount(g.Last().Date, g.Last().Price);
                return new HoldingDto(g.Last().Name, g.Key, quantity, price.Amount, price.Date, decimal.Round(quantity * price.Amount, 2), -g.Sum(t => t.Total));
            }))
            .Where(h => h.Quantity != 0)
            .OrderByDescending(h => h.Value)
            .ToArray();
    }

    /// <summary>Returns the value today, or null when the price source failed and the stored balances were left alone.</summary>
    private async Task<decimal?> RefreshAsync(Account account, CancellationToken ct)
    {
        var portfolio = Read(account);
        var history = new Dictionary<string, IReadOnlyList<DatedAmount>>();
        try
        {
            foreach (var trades in portfolio.Trades.GroupBy(t => t.Isin))
                history[trades.Key] = Checked(trades.ToList(), await prices.GetDailyPricesAsync(trades.Key, trades.First().Date, ct));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not fetch prices; the investment value stays as it was.");
            return null;
        }

        var today = clock.Today;
        var days = NetWorthCalculator.MonthEnds([new NetWorthSeries([], portfolio.Trades.Select(t => new DatedAmount(t.Date, 0)).ToList())], today);
        var values = days.ToDictionary(day => day, day => portfolio.Trades.Where(t => t.Date <= day).GroupBy(t => t.Isin)
            .Sum(g => g.Sum(t => t.Quantity) is var quantity and not 0 ? quantity * PriceAt(history[g.Key], day).Amount : 0));

        var rows = await db.AccountBalances.Where(b => b.AccountId == account.Id).ToListAsync(ct);
        db.AccountBalances.RemoveRange(rows.Where(b => !b.IsManual && !values.ContainsKey(b.Date)));
        foreach (var (day, value) in values)
        {
            var row = rows.Find(b => b.Date == day);
            if (row is { IsManual: true }) continue;
            if (row is null) db.AccountBalances.Add(row = new AccountBalance { AccountId = account.Id, Date = day });
            row.Amount = decimal.Round(value, 2);
            row.RecordedAt = clock.UtcNow;
        }
        account.PortfolioJson = JsonSerializer.Serialize(portfolio with { Prices = history.ToDictionary(h => h.Key, h => h.Value[^1]) });
        await db.SaveChangesAsync(ct);
        return decimal.Round(values.GetValueOrDefault(today), 2);
    }

    /// <summary>
    /// The prices when they agree with what was paid, otherwise the trade prices themselves.
    /// ponytail: a share split also ends up here; adjust the older trades if a held fund ever splits.
    /// </summary>
    private IReadOnlyList<DatedAmount> Checked(List<Trade> trades, IReadOnlyList<DatedAmount>? found)
    {
        if (found is { Count: > 0 } && trades.Where(t => t.Price > 0).Select(t => Math.Abs(PriceAt(found, t.Date).Amount / t.Price - 1)).DefaultIfEmpty().Average() <= MaxPriceDifference) return found;
        logger.LogWarning("No usable price for {Isin}; using the price of its last trade.", trades[0].Isin);
        return trades.Select(t => new DatedAmount(t.Date, t.Price)).ToList();
    }

    private static DatedAmount PriceAt(IReadOnlyList<DatedAmount> history, DateOnly day)
    {
        var last = history[0];
        foreach (var price in history)
        {
            if (price.Date > day) break;
            last = price;
        }
        return last;
    }

    private static Portfolio Read(Account account) =>
        account.PortfolioJson is { } json ? JsonSerializer.Deserialize<Portfolio>(json)! : new Portfolio([], []);

    private async Task<Account> EnsureAccountAsync(Guid userId, CancellationToken ct)
    {
        var account = await db.Accounts.Include(a => a.BankConnection)
            .FirstOrDefaultAsync(a => a.UserId == userId && a.BankConnection.Provider == BankProvider.Degiro, ct);
        if (account is not null) return account;

        var now = clock.UtcNow;
        var connection = new BankConnection
        {
            Id = Guid.NewGuid(), UserId = userId, Provider = BankProvider.Degiro, BankName = Name, Country = "BE",
            Status = ConnectionStatus.Active, CreatedAt = now, UpdatedAt = now
        };
        account = new Account
        {
            Id = Guid.NewGuid(), UserId = userId, BankConnectionId = connection.Id, BankConnection = connection, Identifier = Name,
            IdentifierHash = encryptor.Hash("degiro:portfolio"), DisplayName = Name, Currency = "EUR", Kind = AssetKind.Investment, CreatedAt = now, UpdatedAt = now
        };
        db.BankConnections.Add(connection);
        db.Accounts.Add(account);
        return account;
    }
}
