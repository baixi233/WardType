using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace WardType.Core.Security;

public sealed record TotpSnapshot(string Code, int RemainingSeconds, int PeriodSeconds);

/// <summary>
/// Pure C# RFC 6238 / RFC 4226 / Steam Guard TOTP generator for instant live UI countdowns.
/// </summary>
public static class TotpGenerator
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string SteamAlphabet = "23456789BCDFGHJKMNPQRTVWXY";

    public static bool TryCompute(string? rawTotpConfig, DateTimeOffset now, out TotpSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(rawTotpConfig))
            return false;

        string trimmed = rawTotpConfig.Trim();
        bool isSteam = false;
        int digits = 6;
        int period = 30;
        string algorithm = "SHA1";
        string secretBase32;

        if (trimmed.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
        {
            isSteam = true;
            digits = 5;
            secretBase32 = trimmed.Substring("steam://".Length).Trim();
        }
        else if (trimmed.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
                return false;

            if (!string.Equals(uri.Host, "totp", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Host, "steam", StringComparison.OrdinalIgnoreCase))
                return false;

            if (string.Equals(uri.Host, "steam", StringComparison.OrdinalIgnoreCase))
            {
                isSteam = true;
                digits = 5;
            }

            string? extractedSecret = null;
            string query = uri.Query.TrimStart('?');
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k;
                string v;
                try
                {
                    k = Uri.UnescapeDataString(part.Substring(0, eq)).Trim().ToLowerInvariant();
                    v = Uri.UnescapeDataString(part.Substring(eq + 1)).Trim();
                }
                catch (UriFormatException)
                {
                    return false;
                }
                switch (k)
                {
                    case "secret":
                        extractedSecret = v;
                        break;
                    case "digits":
                        if (int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int d) && d >= 5 && d <= 10)
                            digits = d;
                        break;
                    case "period":
                        if (int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p >= 10 && p <= 120)
                            period = p;
                        break;
                    case "algorithm":
                        algorithm = v.ToUpperInvariant();
                        break;
                    case "issuer":
                        if (string.Equals(v, "Steam", StringComparison.OrdinalIgnoreCase))
                        {
                            isSteam = true;
                            digits = 5;
                        }
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(extractedSecret))
                return false;
            secretBase32 = extractedSecret!;
        }
        else
        {
            secretBase32 = trimmed;
        }

        if (!TryDecodeBase32(secretBase32, out var keyBytes) || keyBytes.Length == 0)
            return false;

        long unixSeconds = now.ToUnixTimeSeconds();
        long counter = unixSeconds >= 0 ? unixSeconds / period : (unixSeconds - period + 1) / period;
        int modSec = (int)(((unixSeconds % period) + period) % period);
        int remaining = period - modSec;

        Span<byte> counterBytes = stackalloc byte[8];
        for (int i = 7; i >= 0; i--)
        {
            counterBytes[i] = (byte)(counter & 0xff);
            counter >>= 8;
        }

        byte[]? hash;
        try
        {
            hash = algorithm switch
            {
                "SHA1" => HMACSHA1.HashData(keyBytes, counterBytes),
                "SHA256" => HMACSHA256.HashData(keyBytes, counterBytes),
                "SHA512" => HMACSHA512.HashData(keyBytes, counterBytes),
                _ => null
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
        if (hash == null) return false;

        int offset = hash[hash.Length - 1] & 0x0f;
        int binaryCode =
            ((hash[offset] & 0x7f) << 24) |
            ((hash[offset + 1] & 0xff) << 16) |
            ((hash[offset + 2] & 0xff) << 8) |
            (hash[offset + 3] & 0xff);

        string code;
        if (isSteam)
        {
            var chars = new char[5];
            int temp = binaryCode;
            for (int i = 0; i < 5; i++)
            {
                chars[i] = SteamAlphabet[temp % SteamAlphabet.Length];
                temp /= SteamAlphabet.Length;
            }
            code = new string(chars);
        }
        else
        {
            long mod = 1;
            for (int i = 0; i < digits; i++) mod *= 10;
            code = (binaryCode % mod).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        }

        snapshot = new TotpSnapshot(code, remaining, period);
        return true;
    }

    private static bool TryDecodeBase32(string input, out byte[] bytes)
    {
        var cleaned = new StringBuilder(input.Length);
        bool sawPadding = false;
        foreach (char ch in input)
        {
            if (ch == ' ' || ch == '-') continue;
            if (ch == '=')
            {
                sawPadding = true;
                continue;
            }
            if (sawPadding)
            {
                bytes = Array.Empty<byte>();
                return false;
            }
            cleaned.Append(char.ToUpperInvariant(ch));
        }

        if (cleaned.Length == 0)
        {
            bytes = Array.Empty<byte>();
            return false;
        }

        var output = new List<byte>((cleaned.Length * 5) / 8);
        int buffer = 0;
        int bitsLeft = 0;

        for (int i = 0; i < cleaned.Length; i++)
        {
            int val = Base32Alphabet.IndexOf(cleaned[i]);
            if (val < 0)
            {
                bytes = Array.Empty<byte>();
                return false;
            }
            buffer = (buffer << 5) | val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                output.Add((byte)((buffer >> bitsLeft) & 0xff));
            }
        }

        bytes = output.ToArray();
        return true;
    }
}
