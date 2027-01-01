using BS2.Application.Abstractions;
using BS2.Application.Banking;
using BS2.Application.Common;
using BS2.Domain.Entities;
using BS2.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BS2.Tests.Banking;

public class ManualBalanceServiceTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeEncryptor _encryptor = new();
    private static DateOnly D(string date) => DateOnly.Parse(date);

    private ManualBalanceService Sut(IAppDbContext db, Guid? userId = null) =>
        new(db, new StaticCurrentUser(userId ?? TestEnv.UserId), _encryptor, _clock);

    [Fact]
    public async Task Manual_account_can_be_created_updated_and_deleted()
    {
        await using var db = TestEnv.NewDb(_encryptor);
        var sut = Sut(db);

        var account = await sut.CreateAccountAsync(new(" Spaarrekening ", "Argenta", D("2026-10-01"), 2500, D("2020-01-01")));
        await sut.CreateAccountAsync(new("Second", "Argenta", D("2026-10-01"), 1, null, AssetKind.RealEstate));
        await sut.SetAsync(account.Id, D("2026-10-04"), 2600.005m);
        await sut.SetAsync(account.Id, D("2026-10-04"), 2700);

        Assert.Equal([(D("2026-10-04"), 2700m), (D("2026-10-01"), 2500m), (D("2020-01-01"), 0m)], (await sut.ListAsync(account.Id)).Select(b => (b.Date, b.Amount)));
        Assert.Single(db.BankConnections);
        await Assert.ThrowsAsync<ConflictException>(() => sut.CreateAccountAsync(new("spaarrekening", "argenta", D("2026-10-01"), 1, null)));

        await sut.DeleteAccountAsync(account.Id);
        Assert.Equal(("Second", AssetKind.RealEstate), ((await db.Accounts.SingleAsync()).DisplayName, (await db.Accounts.SingleAsync()).Kind));
        Assert.Single(db.AccountBalances);
        Assert.Single(db.BankConnections);
    }

    [Fact]
    public async Task Linked_ibans_are_normalized_validated_and_unique()
    {
        await using var db = TestEnv.NewDb(_encryptor);
        var connection = TestEnv.NewConnection(_clock);
        var bank = TestEnv.NewAccount(connection, "BE68539007547034", "acc-1", _encryptor, _clock);
        db.AddRange(connection, bank);
        await db.SaveChangesAsync();
        var sut = Sut(db);
        var savings = (await sut.CreateAccountAsync(new("Savings", null, D("2026-10-01"), 1, null))).Id;
        var other = (await sut.CreateAccountAsync(new("Other", null, D("2026-10-01"), 1, null))).Id;

        await sut.SetLinkedIbansAsync(savings, ["be71 0961 2345 6769", "BE71096123456769", " "]);
        Assert.Equal("BE71096123456769", (await db.Accounts.SingleAsync(a => a.Id == savings)).LinkedIbans);

        await Assert.ThrowsAsync<ValidationException>(() => sut.SetLinkedIbansAsync(savings, ["BE72096123456769"]));
        await Assert.ThrowsAsync<ConflictException>(() => sut.SetLinkedIbansAsync(other, ["BE71096123456769"]));
        await Assert.ThrowsAsync<ConflictException>(() => sut.SetLinkedIbansAsync(other, ["BE68539007547034"]));
        await Assert.ThrowsAsync<ConflictException>(() => sut.SetLinkedIbansAsync(bank.Id, ["BE71096123456769"]));

        await sut.SetLinkedIbansAsync(savings, null);
        Assert.Null((await db.Accounts.SingleAsync(a => a.Id == savings)).LinkedIbans);
    }

    [Fact]
    public async Task Bank_reported_balances_and_linked_accounts_are_protected()
    {
        await using var db = TestEnv.NewDb(_encryptor);
        var connection = TestEnv.NewConnection(_clock);
        var account = TestEnv.NewAccount(connection, "BE68539007547034", "acc-1", _encryptor, _clock);
        db.AddRange(connection, account, new AccountBalance { AccountId = account.Id, Date = D("2026-10-01"), Amount = 10 });
        await db.SaveChangesAsync();
        var sut = Sut(db);

        await Assert.ThrowsAsync<ConflictException>(() => sut.SetAsync(account.Id, D("2026-10-01"), 1));
        await Assert.ThrowsAsync<ConflictException>(() => sut.DeleteAsync(account.Id, D("2026-10-01")));
        await Assert.ThrowsAsync<ConflictException>(() => sut.DeleteAccountAsync(account.Id));
        await Assert.ThrowsAsync<ValidationException>(() => sut.SetAsync(account.Id, D("2026-10-06"), 1));
        await Assert.ThrowsAsync<ValidationException>(() => sut.CreateAccountAsync(new("", null, D("2026-10-01"), 1, null)));
        await Assert.ThrowsAsync<ValidationException>(() => sut.CreateAccountAsync(new("House", null, D("2026-10-01"), 1, null, (AssetKind)9)));
        await Assert.ThrowsAsync<NotFoundException>(() => Sut(db, Guid.NewGuid()).SetAsync(account.Id, D("2020-01-01"), 1));
        await Assert.ThrowsAsync<NotFoundException>(() => Sut(db, Guid.NewGuid()).ListAsync(account.Id));
        Assert.Equal(10, (await db.AccountBalances.SingleAsync()).Amount);
    }
}
