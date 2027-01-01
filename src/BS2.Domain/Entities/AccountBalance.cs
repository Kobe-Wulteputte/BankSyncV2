namespace BS2.Domain.Entities;

/// <summary>
/// Closing value of an account on one day, in the account's currency. Written by the
/// sync, or by hand for old statements and accounts without a bank connection.
/// </summary>
public class AccountBalance
{
    public Guid AccountId { get; set; }
    public Account Account { get; set; } = null!;
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public DateTime RecordedAt { get; set; }

    /// <summary>Entered by the user; false when the bank reported it.</summary>
    public bool IsManual { get; set; }
}
