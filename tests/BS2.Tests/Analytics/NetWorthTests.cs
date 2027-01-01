using BS2.Application.Abstractions;
using BS2.Application.Analytics;
using BS2.Domain.Entities;
using BS2.Domain.Enums;
using BS2.Infrastructure.Persistence;
using BS2.Tests.Transactions;
using Xunit;

namespace BS2.Tests.Analytics;

public class NetWorthTests
{
    private static DateOnly D(string date) => DateOnly.Parse(date);
    private static DatedAmount A(string date, decimal amount) => new(D(date), amount);

    private static readonly NetWorthSeries Series = new(
        [A("2026-03-10", 1000), A("2026-03-20", 900)],
        [A("2026-02-05", 200), A("2026-03-01", -50), A("2026-03-10", -10), A("2026-03-15", -75), A("2026-03-25", 30)]);

    [Theory]
    [InlineData("2026-01-31", 860)]  // before every transaction: 1000 - (200 - 50 - 10)
    [InlineData("2026-02-28", 1060)] // undoes -50 and -10
    [InlineData("2026-03-09", 1010)] // the first balance already includes its own day
    [InlineData("2026-03-10", 1000)]
    [InlineData("2026-03-16", 910)]  // between balances: -75 on the 15th, plus 6/10 of the unexplained -25
    [InlineData("2026-03-20", 900)]
    [InlineData("2026-03-31", 930)]
    public void ValueAt_uses_known_balances_and_fills_gaps_from_transactions(string day, decimal expected) =>
        Assert.Equal(expected, NetWorthCalculator.ValueAt(Series, D(day)));

    [Fact]
    public void Months_run_to_today_and_flag_estimates()
    {
        var months = NetWorthCalculator.Months([Series], D("2026-04-02"));

        Assert.Equal(
            [new("2026-02", 1060, true), new("2026-03", 930, false), new NetWorthMonthDto("2026-04", 930, false)],
            months);
    }

    [Fact]
    public void Months_between_distant_balances_are_estimated()
    {
        var savings = new NetWorthSeries([A("2026-01-01", 0), A("2026-03-31", 890), A("2026-04-30", 900)], []);

        Assert.Equal(
            [new("2026-01", 300, true), new("2026-02", 580, true), new("2026-03", 890, false), new("2026-04", 900, false), new NetWorthMonthDto("2026-05", 900, false)],
            NetWorthCalculator.Months([savings], D("2026-05-10")));
    }

    [Fact]
    public async Task Old_statement_fixes_the_history_before_it_and_keeps_later_imported_rows()
    {
        await using var db = TestDb.Create();
        var real = TestDb.SeedAccount(db, bank: "Argenta");
        var imported = TestDb.SeedAccount(db, bank: "Argenta");
        imported.BankConnection.Provider = BankProvider.Import;
        var card = TestDb.SeedAccount(db, bank: "Mastercard");
        card.BankConnection.Provider = BankProvider.Import;
        var wallet = TestDb.SeedAccount(db, bank: "PayPal");
        db.AccountBalances.AddRange(Balance(real, "2026-03-15", 1000), Balance(real, "2026-01-31", 500), Balance(wallet, "2026-03-15", 0));
        db.Transactions.AddRange(
            TestDb.Tx(real, -1, D("2026-03-14")), TestDb.Tx(imported, 200, D("2026-01-20")), TestDb.Tx(imported, 601, D("2026-02-10")),
            TestDb.Tx(card, -70, D("2026-02-20")), TestDb.Tx(wallet, -30, D("2026-02-21")));
        await db.SaveChangesAsync();

        var result = await Service(db).GetAsync();

        Assert.Equal([("2026-01", 500m), ("2026-02", 1001m), ("2026-03", 1000m)], result.Months.Select(m => (m.Month, m.Total)));
        Assert.Equal(300, NetWorthCalculator.ValueAt(new([A("2026-01-31", 500)], [A("2026-01-20", 200)]), D("2026-01-19")));
    }

    [Fact]
    public async Task Imported_rows_extend_history_without_changing_the_current_total()
    {
        await using var db = TestDb.Create();
        var real = TestDb.SeedAccount(db, bank: "Argenta");
        var imported = TestDb.SeedAccount(db, bank: "argenta");
        imported.BankConnection.Provider = BankProvider.Import;
        var card = TestDb.SeedAccount(db, bank: "Mastercard");
        card.BankConnection.Provider = BankProvider.Import;
        var noBalance = TestDb.SeedAccount(db, bank: "Edenred");
        noBalance.BankConnection.Provider = BankProvider.Edenred;
        var dollars = TestDb.SeedAccount(db, bank: "Revolut");
        dollars.Currency = "USD";
        var inactive = TestDb.SeedAccount(db, bank: "Old bank");
        inactive.IsActive = false;
        var foreign = TestDb.SeedAccount(db, TestDb.OtherUserId, "Argenta");
        db.AccountBalances.AddRange(
            Balance(real, "2026-03-10", 1000), Balance(dollars, "2026-03-10", 7), Balance(inactive, "2026-03-10", 50), Balance(foreign, "2026-03-10", 9999));
        db.Transactions.AddRange(
            TestDb.Tx(real, -100, D("2026-03-05")), TestDb.Tx(imported, 400, D("2026-02-10")), TestDb.Tx(imported, -40, D("2026-01-10")),
            TestDb.Tx(imported, -5, D("2026-03-12")), TestDb.Tx(noBalance, -12, D("2026-03-01")), TestDb.Tx(card, -30, D("2026-03-02")));
        await db.SaveChangesAsync();

        var result = await Service(db).GetAsync();

        Assert.Equal(1000, result.Total);
        Assert.Equal([("2026-01", 730m), ("2026-02", 1130m), ("2026-03", 1000m)], result.Months.Select(m => (m.Month, m.Total)));
        Assert.Equal([("Argenta", 1000m), ("Edenred", null), ("Revolut", 7m)], result.Accounts.Select(a => (a.BankName, a.Balance)));
    }

    [Fact]
    public async Task Transfers_to_and_from_a_linked_iban_move_the_manual_balance()
    {
        await using var db = TestDb.Create();
        var real = TestDb.SeedAccount(db, bank: "Argenta");
        var savings = TestDb.SeedAccount(db, bank: "Savings");
        savings.BankConnection.Provider = BankProvider.Manual;
        savings.LinkedIbans = "BE68539007547034,BE71096123456769";
        db.AccountBalances.AddRange(Balance(real, "2026-03-12", 1000), Balance(savings, "2026-02-10", 500));
        Transaction Transfer(decimal amount, string date, string? iban)
        {
            var tx = TestDb.Tx(real, amount, D(date));
            tx.CounterpartyIban = iban;
            return tx;
        }
        db.Transactions.AddRange(
            Transfer(-70, "2026-02-10", "BE71096123456769"), // the balance of that day already contains it
            Transfer(-200, "2026-02-20", "BE71 0961 2345 6769"), Transfer(50, "2026-03-05", "be68539007547034"),
            Transfer(-9, "2026-03-06", "BE43068999999501"), Transfer(-9, "2026-03-06", null));
        await db.SaveChangesAsync();

        var result = await Service(db).GetAsync();

        var account = result.Accounts.Single(a => a.IsManual);
        Assert.Equal((650m, D("2026-03-05")), (account.Balance, account.BalanceDate));
        Assert.Equal(1650, result.Total);
        Assert.Equal(1668, result.Months.Single(m => m.Month == "2026-02").Total); // 968 on the real account, 700 saved
    }

    [Fact]
    public async Task Real_estate_counts_from_its_first_value_and_is_split_off()
    {
        await using var db = TestDb.Create();
        var real = TestDb.SeedAccount(db, bank: "Argenta");
        var house = TestDb.SeedAccount(db, bank: "House");
        house.BankConnection.Provider = BankProvider.Manual;
        house.Kind = AssetKind.RealEstate;
        db.AccountBalances.AddRange(
            Balance(real, "2026-01-31", 300), Balance(real, "2026-02-28", 100), Balance(house, "2026-02-10", 1000), Balance(house, "2026-03-10", 1280));
        await db.SaveChangesAsync();

        var result = await Service(db).GetAsync();

        Assert.Equal([("2026-01", 300m, false), ("2026-02", 1280m, false), ("2026-03", 1380m, false)], result.Months.Select(m => (m.Month, m.Total, m.Estimated)));
        Assert.Equal([AssetKind.Cash, AssetKind.RealEstate], result.Kinds.Select(k => k.Kind));
        Assert.Equal([300m, 100m, 100m], result.Kinds[0].Values);
        Assert.Equal([0m, 1180m, 1280m], result.Kinds[1].Values);
    }

    private static NetWorthService Service(AppDbContext db) =>
        new(db, new StaticCurrentUser(TestDb.UserId), new FixedClock(new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc)));

    private static AccountBalance Balance(Account account, string date, decimal amount) =>
        new() { AccountId = account.Id, Date = D(date), Amount = amount };
}
