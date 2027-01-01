using BS2.Application.Abstractions;
using BS2.Application.Common;
using BS2.Domain.Entities;
using BS2.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BS2.Application.Analytics;

/// <param name="Balance">Null when no balance is known for the account yet.</param>
/// <param name="IsManual">The account was added by hand and has no bank behind it.</param>
public sealed record NetWorthAccountDto(
    Guid AccountId, string Name, string BankName, string Currency, AssetKind Kind, decimal? Balance, DateOnly? BalanceDate, bool IsManual, string[] LinkedIbans);

/// <param name="Values">One value per month, in the order of <see cref="NetWorthResult.Months"/>.</param>
public sealed record NetWorthKindDto(AssetKind Kind, decimal[] Values);

public sealed record NetWorthResult(decimal Total, NetWorthMonthDto[] Months, NetWorthKindDto[] Kinds, NetWorthAccountDto[] Accounts);

public sealed class NetWorthService(IAppDbContext db, ICurrentUser user, IClock clock)
{
    // ponytail: totals cover EUR accounts only; add exchange rates once another currency matters.
    private const string TotalCurrency = "EUR";

    public async Task<NetWorthResult> GetAsync(CancellationToken ct = default)
    {
        var accounts = await db.Accounts.Include(a => a.BankConnection)
            .Where(a => a.UserId == user.UserId && a.IsActive)
            .ToListAsync(ct);
        var balances = (await db.AccountBalances
                .Where(b => b.Account.UserId == user.UserId)
                .OrderBy(b => b.Date)
                .Select(b => new { b.AccountId, b.Date, b.Amount })
                .ToListAsync(ct))
            .ToLookup(b => b.AccountId, b => new DatedAmount(b.Date, b.Amount));
        var rows = await db.Transactions
            .Where(t => t.UserId == user.UserId && t.Currency == t.Account.Currency)
            .Select(t => new { t.AccountId, t.Date, t.Amount, t.Currency, t.CounterpartyIban })
            .ToListAsync(ct);
        var transactions = rows.ToLookup(t => t.AccountId, t => new DatedAmount(t.Date, t.Amount));

        var counted = accounts.Where(a => a.Currency == TotalCurrency && balances.Contains(a.Id)).ToList();
        var flows = AssignTransactions(accounts, counted, transactions, balances);
        var series = accounts.Where(a => balances.Contains(a.Id))
            .ToDictionary(a => a.Id, a => new NetWorthSeries(balances[a.Id].ToList(), flows[a.Id].Concat(LinkedTransfers(a)).ToList(), a.Kind != AssetKind.Cash));

        var today = clock.Today;
        var all = counted.Select(a => series[a.Id]).ToList();
        var monthEnds = NetWorthCalculator.MonthEnds(all, today);
        return new NetWorthResult(
            counted.Sum(a => NetWorthCalculator.ValueAt(series[a.Id], today)),
            NetWorthCalculator.Months(all, today),
            counted.GroupBy(a => a.Kind).OrderBy(g => g.Key)
                .Select(g => new NetWorthKindDto(g.Key, monthEnds.Select(day => g.Sum(a => NetWorthCalculator.ValueAt(series[a.Id], day))).ToArray()))
                .ToArray(),
            accounts
                .Where(a => a.BankConnection.Provider != BankProvider.Import)
                .OrderBy(a => a.Kind).ThenBy(a => a.BankConnection.BankName).ThenBy(a => a.DisplayName ?? a.Identifier)
                .Select(a => new NetWorthAccountDto(
                    a.Id, a.DisplayName ?? a.Identifier, a.BankConnection.BankName, a.Currency, a.Kind,
                    series.TryGetValue(a.Id, out var s) ? NetWorthCalculator.ValueAt(s, today) : null,
                    s is null ? null : LinkedTransfers(a).Select(t => t.Date).Append(s.Balances[^1].Date).Max(),
                    a.BankConnection.Provider == BankProvider.Manual, Iban.Split(a.LinkedIbans)))
                .ToArray());

        // A transfer to a linked account leaves the other account, so its sign flips. The first known balance
        // already contains everything before it.
        DatedAmount[] LinkedTransfers(Account a)
        {
            var ibans = Iban.Split(a.LinkedIbans);
            return ibans.Length == 0 ? [] : rows
                .Where(t => t.AccountId != a.Id && t.Currency == a.Currency && t.Date > balances[a.Id].First().Date && ibans.Contains(Iban.Normalize(t.CounterpartyIban)))
                .Select(t => new DatedAmount(t.Date, -t.Amount)).ToArray();
        }
    }

    /// <summary>
    /// Decides which account's history each transaction belongs to, usually its own. Two kinds move elsewhere:
    /// Excel rows, which sit on their own account although the money moved on the bank's real one, and cards or
    /// wallets that only pay out (Mastercard, PayPal). The main account settles those, and the workbook lists
    /// the purchases instead of the settlement. Nothing moves past the target's last known balance, which already
    /// contains whatever was settled by then.
    /// </summary>
    private static ILookup<Guid, DatedAmount> AssignTransactions(
        List<Account> accounts, List<Account> counted, ILookup<Guid, DatedAmount> transactions, ILookup<Guid, DatedAmount> balances)
    {
        // ponytail: the busiest account stands in for "the one imports belong to / cards are paid from";
        // make it a setting on the account if a second current account ever needs its own history.
        var perBank = accounts.ToLookup(a => a.BankConnection.BankName, a => transactions[a.Id].Count(), StringComparer.OrdinalIgnoreCase);
        var real = counted
            .Where(a => a.BankConnection.Provider is not (BankProvider.Import or BankProvider.Manual))
            .OrderByDescending(a => perBank[a.BankConnection.BankName].Sum()).ThenByDescending(a => transactions[a.Id].Count())
            .ToList();
        var main = real.FirstOrDefault();

        return accounts
            .SelectMany(a =>
            {
                var target = Target(a).Id;
                var until = target == a.Id ? DateOnly.MaxValue : balances[target].Last().Date;
                return transactions[a.Id].Select(t => (AccountId: t.Date <= until ? target : a.Id, t));
            })
            .ToLookup(x => x.AccountId, x => x.t);

        Account Target(Account a)
        {
            if (main is null || a.Currency != TotalCurrency || a.BankConnection.Provider is BankProvider.Manual or BankProvider.Edenred) return a;
            if (OnlyPaysOut(transactions[a.Id])) return main;
            return a.BankConnection.Provider == BankProvider.Import
                ? real.FirstOrDefault(r => string.Equals(r.BankConnection.BankName, a.BankConnection.BankName, StringComparison.OrdinalIgnoreCase)) ?? main
                : a;
        }
    }

    /// <summary>Income under 5% of spending, so an occasional refund does not count as a top-up.</summary>
    private static bool OnlyPaysOut(IEnumerable<DatedAmount> transactions)
    {
        var rows = transactions.ToList();
        return rows.Where(t => t.Amount > 0).Sum(t => t.Amount) * 20 < -rows.Where(t => t.Amount < 0).Sum(t => t.Amount);
    }
}
