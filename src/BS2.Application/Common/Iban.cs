namespace BS2.Application.Common;

public static class Iban
{
    /// <summary>Strips spaces and punctuation and uppercases, so formatting cannot cause a silent mismatch.</summary>
    public static string Normalize(string? iban) =>
        new string((iban ?? "").Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();

    /// <summary>The comma-separated list stored on an account.</summary>
    public static string[] Split(string? ibans) => (ibans ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Length and check digits (ISO 7064 mod 97) of a normalized IBAN.</summary>
    public static bool IsValid(string iban) =>
        iban.Length is >= 15 and <= 34 && char.IsAsciiLetter(iban[0]) && char.IsAsciiLetter(iban[1]) && Mod97(iban[4..] + iban[..4]) == 1;

    /// <summary>IBAN of a Belgian account number (12 digits, the last two a check number), or null when it is not one.</summary>
    public static string? FromBelgianNumber(string? number)
    {
        if (number is not { Length: 12 } || !number.All(char.IsAsciiDigit)) return null;
        var check = Mod97(number[..10]);
        if ((check == 0 ? 97 : check) != int.Parse(number[10..])) return null;
        return $"BE{98 - Mod97(number + "BE00"):00}{number}";
    }

    /// <summary>Letters count as two digits: A = 10 … Z = 35.</summary>
    private static int Mod97(string value) =>
        value.Aggregate(0, (rest, c) => char.IsAsciiDigit(c) ? (rest * 10 + (c - '0')) % 97 : (rest * 100 + (c - 'A' + 10)) % 97);

    /// <summary>Last four characters only, for logs: the identifier column is encrypted, the log is not.</summary>
    public static string Mask(string? identifier) =>
        identifier is { Length: > 4 } ? $"…{identifier[^4..]}" : "…";
}
