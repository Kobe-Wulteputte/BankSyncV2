using BS2.Application.Abstractions;
using BS2.Application.Common;
using BS2.Domain.Entities;
using BS2.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BS2.Application.Banking;

/// <summary>Balances entered by hand: old statements of a linked account, and accounts without a bank connection.</summary>
public sealed class ManualBalanceService(IAppDbContext db, ICurrentUser currentUser, IFieldEncryptor encryptor, IClock clock)
{
    private const int MaxLinkedIbans = 10;
    private const decimal MaxAmount = 1_000_000_000_000m;
    private static readonly DateOnly MinDate = new(1950, 1, 1);

    public async Task<AccountBalanceDto[]> ListAsync(Guid accountId, CancellationToken ct = default)
    {
        await FindAccountAsync(accountId, ct);
        return await db.AccountBalances.Where(b => b.AccountId == accountId)
            .OrderByDescending(b => b.Date)
            .Select(b => new AccountBalanceDto(b.Date, b.Amount, b.IsManual))
            .ToArrayAsync(ct);
    }

    public async Task SetAsync(Guid accountId, DateOnly date, decimal amount, CancellationToken ct = default)
    {
        await FindAccountAsync(accountId, ct);
        Validate("date", date);
        Validate(amount);

        var row = await db.AccountBalances.SingleOrDefaultAsync(b => b.AccountId == accountId && b.Date == date, ct);
        if (row is { IsManual: false }) throw new ConflictException("The bank already reported a balance for this date.");
        if (row is null)
        {
            row = new AccountBalance { AccountId = accountId, Date = date, IsManual = true };
            db.AccountBalances.Add(row);
        }
        row.Amount = decimal.Round(amount, 2);
        row.RecordedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(Guid accountId, DateOnly date, CancellationToken ct = default)
    {
        await FindAccountAsync(accountId, ct);
        var row = await db.AccountBalances.SingleOrDefaultAsync(b => b.AccountId == accountId && b.Date == date, ct)
                  ?? throw new NotFoundException("Balance not found.");
        if (!row.IsManual) throw new ConflictException("A balance reported by the bank cannot be deleted.");
        db.AccountBalances.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Links a manual account to its IBANs, so transfers on the user's other accounts move its balance.</summary>
    public async Task SetLinkedIbansAsync(Guid accountId, string[]? ibans, CancellationToken ct = default)
    {
        var account = await FindAccountAsync(accountId, ct);
        if (account.BankConnection.Provider != BankProvider.Manual) throw new ConflictException("Only accounts added by hand can be linked to an IBAN.");

        var linked = (ibans ?? []).Select(Iban.Normalize).Where(i => i.Length > 0).Distinct().ToArray();
        if (linked.Length > MaxLinkedIbans) throw new ValidationException("ibans", $"Use at most {MaxLinkedIbans} IBANs.");
        if (linked.FirstOrDefault(i => !Iban.IsValid(i)) is { } invalid) throw new ValidationException("ibans", $"{invalid} is not a valid IBAN.");

        // Both columns are encrypted, so this compares in memory. An IBAN on two accounts would count a transfer twice.
        var others = await db.Accounts.Where(a => a.UserId == currentUser.UserId && a.Id != accountId).Select(a => new { a.Identifier, a.LinkedIbans }).ToListAsync(ct);
        var taken = others.SelectMany(a => Iban.Split(a.LinkedIbans).Append(Iban.Normalize(a.Identifier))).ToHashSet();
        if (linked.FirstOrDefault(taken.Contains) is { } used) throw new ConflictException($"{used} already belongs to another account.");

        account.LinkedIbans = linked.Length == 0 ? null : string.Join(',', linked);
        account.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<AccountDto> CreateAccountAsync(CreateManualAccountRequest request, CancellationToken ct = default)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is 0 or > 128) throw new ValidationException("name", "Name is required, at most 128 characters.");
        var bankName = string.IsNullOrWhiteSpace(request.BankName) ? name : request.BankName.Trim();
        if (bankName.Length > 128) throw new ValidationException("bankName", "Bank name is at most 128 characters.");
        if (!Enum.IsDefined(request.Kind)) throw new ValidationException("kind", "Type must be Cash, RealEstate or Investment.");
        Validate("date", request.Date);
        Validate(request.Amount);
        if (request.OpenedOn is { } opened)
        {
            Validate("openedOn", opened);
            if (opened >= request.Date) throw new ValidationException("openedOn", "The opening date must be before the balance date.");
        }

        var userId = currentUser.UserId;
        var hash = encryptor.Hash($"manual:{bankName}:{name}".ToLowerInvariant());
        if (await db.Accounts.AnyAsync(a => a.UserId == userId && a.IdentifierHash == hash, ct))
            throw new ConflictException($"An account '{name}' at '{bankName}' already exists.");

        var now = clock.UtcNow;
        var connection = await db.BankConnections.SingleOrDefaultAsync(c => c.UserId == userId && c.Provider == BankProvider.Manual && c.BankName == bankName, ct);
        if (connection is null)
        {
            connection = new BankConnection
            {
                Id = Guid.NewGuid(), UserId = userId, Provider = BankProvider.Manual, BankName = bankName, Country = "BE",
                Status = ConnectionStatus.Active, CreatedAt = now, UpdatedAt = now
            };
            db.BankConnections.Add(connection);
        }
        var account = new Account
        {
            Id = Guid.NewGuid(), UserId = userId, BankConnectionId = connection.Id, BankConnection = connection,
            Identifier = name, IdentifierHash = hash, DisplayName = name, Currency = "EUR", Kind = request.Kind, CreatedAt = now, UpdatedAt = now
        };
        db.Accounts.Add(account);
        db.AccountBalances.Add(new AccountBalance { AccountId = account.Id, Date = request.Date, Amount = decimal.Round(request.Amount, 2), RecordedAt = now, IsManual = true });
        if (request.OpenedOn is { } openedOn)
            db.AccountBalances.Add(new AccountBalance { AccountId = account.Id, Date = openedOn, Amount = 0, RecordedAt = now, IsManual = true });
        await db.SaveChangesAsync(ct);
        return AccountService.ToDto(account, bankName, 0);
    }

    /// <summary>Removes a manual account with its balances. Accounts of a bank connection go through that connection.</summary>
    public async Task DeleteAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        var account = await FindAccountAsync(accountId, ct);
        if (account.BankConnection.Provider != BankProvider.Manual) throw new ConflictException("Only accounts added by hand can be deleted here.");
        if (await db.Transactions.AnyAsync(t => t.AccountId == accountId, ct)) throw new ConflictException("The account still has transactions.");

        db.AccountBalances.RemoveRange(await db.AccountBalances.Where(b => b.AccountId == accountId).ToListAsync(ct));
        db.Accounts.Remove(account);
        if (!await db.Accounts.AnyAsync(a => a.BankConnectionId == account.BankConnectionId && a.Id != accountId, ct))
            db.BankConnections.Remove(account.BankConnection);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Account> FindAccountAsync(Guid id, CancellationToken ct) =>
        await db.Accounts.Include(a => a.BankConnection).SingleOrDefaultAsync(a => a.Id == id && a.UserId == currentUser.UserId, ct)
        ?? throw new NotFoundException("Account not found.");

    private void Validate(string field, DateOnly date)
    {
        // One day of slack: the user's clock runs ahead of UTC.
        if (date < MinDate || date > clock.Today.AddDays(1)) throw new ValidationException(field, "The date must be between 1950 and today.");
    }

    private static void Validate(decimal amount)
    {
        if (Math.Abs(amount) >= MaxAmount) throw new ValidationException("amount", "The amount is too large.");
    }
}
