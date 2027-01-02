namespace BS2.Domain.Enums;

/// <summary>
/// Drives the income/expense/savings split: the kind decides the side, not the sign of the amount.
/// Money received in an Expense category lowers the expenses. Transfers between own accounts never count.
/// </summary>
public enum CategoryKind
{
    Expense = 0,
    Income = 1,
    Transfer = 2
}

public enum ClassificationSource
{
    None = 0,
    Ai = 1,
    Manual = 2,
    Import = 3
}

public enum ClassificationTrigger
{
    Sync = 0,
    Manual = 1,
    Import = 2,
    Backfill = 3
}

public enum TransactionSource
{
    EnableBanking = 0,
    Edenred = 1,
    ExcelImport = 2,
    Manual = 3
}

public enum BankProvider
{
    EnableBanking = 0,
    Edenred = 1,
    Import = 2,

    /// <summary>No bank behind it: the user keeps the balances, e.g. a savings account.</summary>
    Manual = 3,

    /// <summary>Trades from Degiro's export, valued with daily prices.</summary>
    Degiro = 4
}

/// <summary>What an account holds; the net worth chart splits on it.</summary>
public enum AssetKind
{
    Cash = 0,
    RealEstate = 1,
    Investment = 2
}

public enum ConnectionStatus
{
    /// <summary>Configured but never authorized.</summary>
    NotAuthorized = 0,
    Active = 1,
    Expired = 2,
    Revoked = 3
}

public enum SyncStatus
{
    Running = 0,
    Succeeded = 1,
    PartiallySucceeded = 2,
    Failed = 3
}

public enum SyncTrigger
{
    Scheduled = 0,
    Manual = 1
}
