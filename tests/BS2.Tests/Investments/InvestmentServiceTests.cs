using BS2.Application.Abstractions;
using BS2.Application.Analytics;
using BS2.Application.Common;
using BS2.Application.Investments;
using BS2.Domain.Enums;
using BS2.Tests.Banking;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BS2.Tests.Investments;

public class InvestmentServiceTests
{
    private const string Header = "Datum,Tijd,Product,ISIN,Beurs,Uitvoeringsplaats,Aantal,Koers,,Lokale waarde,,Waarde EUR,Wisselkoers,AutoFX Kosten,Transactiekosten,Totaal EUR,Order ID\n";
    private const string Buy = "03-08-2026,09:04,WORLD ETF,IE0000000011,EAM,XAMS,10,\"100,0000\",EUR,\"-1000,00\",EUR,\"-1000,00\",\"0,0000\",\"0,00\",\"-3,00\",\"-1003,00\",a\n";
    private const string BuyInDollars = "01-09-2026,09:04,US ETF,US0000000022,NSY,XNYS,2,\"1.100,0000\",USD,\"-2.200,00\",USD,\"-2.000,00\",\"1,1000\",\"0,00\",,\"-2.000,00\",b\n";
    private const string Sell = "02-10-2026,11:00,WORLD ETF,IE0000000011,EAM,XAMS,-4,\"120,0000\",EUR,\"480,00\",EUR,\"480,00\",\"0,0000\",\"0,00\",\"-3,00\",\"477,00\",c\n";

    private readonly FakeClock _clock = new();
    private readonly FakeEncryptor _encryptor = new();
    private readonly FakePrices _prices = new();

    private static DateOnly D(string date) => DateOnly.Parse(date);
    private static DatedAmount P(string date, decimal price) => new(D(date), price);
    private InvestmentService Sut(IAppDbContext db) => new(db, _prices, _encryptor, _clock, NullLogger<InvestmentService>.Instance);

    [Fact]
    public async Task Trades_become_month_end_values_and_holdings()
    {
        await using var db = TestEnv.NewDb(_encryptor);
        _prices.Known["IE0000000011"] = [P("2026-08-03", 101), P("2026-08-31", 110), P("2026-09-29", 115), P("2026-10-02", 121), P("2026-10-04", 125)];

        var result = await Sut(db).ImportDegiroAsync(TestEnv.UserId, Header + Sell + BuyInDollars + Buy);

        // The dollar fund is unknown to the price source, so it keeps its trade price in EUR.
        Assert.Equal(new DegiroImportResult(3, 3, 6 * 125 + 2000), result);
        Assert.Equal(
            [(D("2026-08-31"), 1100m), (D("2026-09-30"), 1150m + 2000), (D("2026-10-04"), 2750m)],
            (await db.AccountBalances.OrderBy(b => b.Date).ToListAsync()).Select(b => (b.Date, b.Amount)));
        Assert.Equal(AssetKind.Investment, (await db.Accounts.SingleAsync()).Kind);
        Assert.Equal(
            [new("US ETF", "US0000000022", 2, 1000, D("2026-09-01"), 2000, 2000), new HoldingDto("WORLD ETF", "IE0000000011", 6, 125, D("2026-10-04"), 750, 526)],
            await Sut(db).ListHoldingsAsync(TestEnv.UserId));
        Assert.Empty(await Sut(db).ListHoldingsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Import_replaces_its_own_period_only_and_keeps_manual_balances()
    {
        await using var db = TestEnv.NewDb(_encryptor);
        _prices.Known["IE0000000011"] = [P("2026-08-03", 100), P("2026-10-02", 120)];
        await Sut(db).ImportDegiroAsync(TestEnv.UserId, Header + Buy);
        (await db.AccountBalances.SingleAsync(b => b.Date == D("2026-08-31"))).IsManual = true;
        await db.SaveChangesAsync();

        Assert.Equal(1, (await Sut(db).ImportDegiroAsync(TestEnv.UserId, Header + Sell)).New);
        Assert.Equal(0, (await Sut(db).ImportDegiroAsync(TestEnv.UserId, Header + Sell + Buy)).New);

        Assert.Equal(6, (await Sut(db).ListHoldingsAsync(TestEnv.UserId)).Single().Quantity);
        Assert.Single(db.Accounts);
        _prices.Known["IE0000000011"] = [P("2026-08-03", 102), P("2026-10-02", 121), P("2026-10-05", 130)];
        _clock.UtcNow = _clock.UtcNow.AddDays(1);
        await Sut(db).RefreshAllAsync(null);
        Assert.Equal(
            [(D("2026-08-31"), 1000m), (D("2026-09-30"), 1020m), (D("2026-10-05"), 780m)],
            (await db.AccountBalances.OrderBy(b => b.Date).ToListAsync()).Select(b => (b.Date, b.Amount)));
    }

    [Fact]
    public async Task Unreachable_or_wrong_prices_never_change_the_value()
    {
        await using var db = TestEnv.NewDb(_encryptor);
        _prices.Known["IE0000000011"] = [P("2026-08-03", 10)]; // another fund: far from the price that was paid
        Assert.Equal(1000, (await Sut(db).ImportDegiroAsync(TestEnv.UserId, Header + Buy)).Value);

        _prices.Error = new HttpRequestException("down");
        Assert.Null((await Sut(db).ImportDegiroAsync(TestEnv.UserId, Header + Buy)).Value);
        Assert.All(db.AccountBalances, b => Assert.Equal(1000, b.Amount));
    }

    [Fact]
    public void Older_layout_with_extra_currency_columns_reads_the_same()
    {
        const string older = "Datum,Tijd,Product,ISIN,Beurs,Uitvoeringsplaats,Aantal,Koers,,Lokale waarde,,Waarde,,Wisselkoers,Transactiekosten,,Totaal,,Order ID\n" +
            "03-08-2026,09:04,WORLD ETF,IE0000000011,EAM,XAMS,10,\"100,0000\",EUR,\"-1000,00\",EUR,\"-1000,00\",EUR,,\"-3,00\",EUR,\"-1003,00\",EUR,a\n";

        Assert.Equal(DegiroTransactions.Parse(Header + Buy), DegiroTransactions.Parse(older));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a,b,c\n")]
    [InlineData(Header)]
    [InlineData(Header + "x,09:04,WORLD ETF,IE0000000011,EAM,XAMS,1,1,EUR,1,EUR,1,0,0,,1,a\n")]
    public async Task Other_files_are_rejected(string csv)
    {
        await using var db = TestEnv.NewDb(_encryptor);
        await Assert.ThrowsAsync<ValidationException>(() => Sut(db).ImportDegiroAsync(TestEnv.UserId, csv));
        Assert.Empty(db.Accounts);
    }

    private sealed class FakePrices : IPriceProvider
    {
        public Dictionary<string, IReadOnlyList<DatedAmount>> Known { get; } = [];
        public Exception? Error { get; set; }

        public Task<IReadOnlyList<DatedAmount>?> GetDailyPricesAsync(string isin, DateOnly from, CancellationToken ct) =>
            Error is null ? Task.FromResult(Known.GetValueOrDefault(isin)) : throw Error;
    }
}
