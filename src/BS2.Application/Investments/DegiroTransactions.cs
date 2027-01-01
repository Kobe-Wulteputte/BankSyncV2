using System.Globalization;
using BS2.Application.Common;
using Microsoft.VisualBasic.FileIO;

namespace BS2.Application.Investments;

/// <param name="Quantity">Negative for a sale.</param>
/// <param name="Price">Per share, in EUR.</param>
/// <param name="Total">What the trade added to the cash account, in EUR with costs; negative for a purchase.</param>
public sealed record Trade(DateOnly Date, string Isin, string Name, decimal Quantity, decimal Price, decimal Total);

/// <summary>
/// Reads Degiro's Transactions.csv. The header is translated, so columns go by position. Files come with 17 to 19
/// columns: the older layout repeats the currency next to the last amounts. Everything up to the value in EUR is the same.
/// </summary>
public static class DegiroTransactions
{
    private const int Date = 0, Product = 2, Isin = 3, Quantity = 6, ValueEur = 11;

    public static List<Trade> Parse(string? csv)
    {
        using var parser = new TextFieldParser(new StringReader(csv ?? "")) { Delimiters = [","], HasFieldsEnclosedInQuotes = true };
        var trades = new List<Trade>();
        try
        {
            var header = parser.ReadFields() ?? [];
            if (header.Length is < 17 or > 19) throw Invalid($"Expected Degiro's Transactions.csv, got {header.Length} columns: {string.Join(',', header)}");
            while (parser.ReadFields() is { } f)
            {
                if (f.Length != header.Length) throw Invalid($"Line with {f.Length} columns instead of {header.Length}.");
                var quantity = Number(f[Quantity]);
                if (quantity == 0) continue;
                // The last amount before the order id. Costs are small, so a total far from the value means another layout.
                var (value, total) = (Number(f[ValueEur]), Number(f[..^1].Last(c => c.Any(char.IsAsciiDigit))));
                if (Math.Abs(total - value) > Math.Max(50, Math.Abs(value) / 10)) throw Invalid("Unknown layout: " + string.Join(',', header));
                trades.Add(new Trade(
                    DateOnly.ParseExact(f[Date], "dd-MM-yyyy", CultureInfo.InvariantCulture), f[Isin].Trim().ToUpperInvariant(), f[Product].Trim(),
                    quantity, Math.Abs(value / quantity), total));
            }
        }
        catch (Exception ex) when (ex is FormatException or MalformedLineException or OverflowException)
        {
            throw Invalid("The file could not be read: " + ex.Message);
        }
        return trades;
    }

    /// <summary>The last separator is the decimal one, so both "-5.978,87" and "-5,978.87" work.</summary>
    private static decimal Number(string value)
    {
        var point = value.LastIndexOfAny([',', '.']);
        var plain = point < 0 ? value : value[..point].Replace(".", "").Replace(",", "") + "." + value[(point + 1)..];
        return decimal.Parse(plain, NumberStyles.Number, CultureInfo.InvariantCulture);
    }

    private static ValidationException Invalid(string message) => new("csv", message);
}
