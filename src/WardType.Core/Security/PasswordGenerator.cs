using System.Security.Cryptography;

namespace WardType.Core.Security;

/// <summary>
/// Configuration parameters for cryptographic random password generation.
/// </summary>
public sealed record PasswordGeneratorOptions(
    int Length = 20,
    bool Uppercase = true,
    bool Lowercase = true,
    bool Digits = true,
    bool Symbols = true,
    bool AvoidAmbiguous = true);

/// <summary>
/// Cryptographically secure password generator backed by <see cref="RandomNumberGenerator"/>.
/// Guarantees inclusion of every enabled character class followed by an unbiased Fisher-Yates shuffle.
/// </summary>
public static class PasswordGenerator
{
    private const string UpperAll = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string UpperSafe = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string LowerAll = "abcdefghijklmnopqrstuvwxyz";
    private const string LowerSafe = "abcdefghijkmnopqrstuvwxyz";
    private const string DigitsAll = "0123456789";
    private const string DigitsSafe = "23456789";
    private const string SymbolsSet = "!@#$%^&*-_=+?~";

    public static string Generate(PasswordGeneratorOptions? options = null)
    {
        options ??= new PasswordGeneratorOptions();
        int length = Math.Clamp(options.Length, 8, 64);

        var pools = new List<string>(4);
        if (options.Uppercase) pools.Add(options.AvoidAmbiguous ? UpperSafe : UpperAll);
        if (options.Lowercase) pools.Add(options.AvoidAmbiguous ? LowerSafe : LowerAll);
        if (options.Digits) pools.Add(options.AvoidAmbiguous ? DigitsSafe : DigitsAll);
        if (options.Symbols) pools.Add(SymbolsSet);

        if (pools.Count == 0)
            pools.Add(LowerSafe + DigitsSafe);

        string combined = string.Concat(pools);
        var chars = new char[length];
        int pos = 0;

        // Guarantee at least one character from each enabled character class.
        foreach (var pool in pools)
        {
            if (pos >= length) break;
            chars[pos++] = pool[RandomNumberGenerator.GetInt32(pool.Length)];
        }

        while (pos < length)
        {
            chars[pos++] = combined[RandomNumberGenerator.GetInt32(combined.Length)];
        }

        // Fisher-Yates cryptographic shuffle.
        for (int i = chars.Length - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }
}
