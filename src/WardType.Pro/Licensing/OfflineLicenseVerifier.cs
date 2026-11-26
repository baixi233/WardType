using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace WardType.Pro.Licensing;

internal enum LicenseStatus { Inactive, Valid, UpdatesExpired, Invalid, Unconfigured, StorageError, WrongMachine, MachineUnavailable }

internal sealed record LicenseResult(LicenseStatus Status, DateOnly? UpdatesUntil = null, string? MaskedEmail = null);

internal sealed class OfflineLicenseVerifier(byte[] publicKey, DateOnly releaseDate, Func<string?>? getMachineCode = null)
{
    internal const int MaxKeyLength = 8192;

    internal static OfflineLicenseVerifier? FromBuild()
    {
        var metadata = typeof(OfflineLicenseVerifier).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        string? key = metadata.FirstOrDefault(a => a.Key == "ProPublicKey")?.Value;
        string? date = metadata.FirstOrDefault(a => a.Key == "ReleaseDateUtc")?.Value;
        if (string.IsNullOrWhiteSpace(key) ||
            !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var release))
            return null;

        try
        {
            byte[] keyBytes = Convert.FromBase64String(key);
            using var verifier = ECDsa.Create();
            return ImportP256Key(verifier, keyBytes) ? new(keyBytes, release) : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    internal LicenseResult Verify(string key)
    {
        var invalid = new LicenseResult(LicenseStatus.Invalid);
        if (key.Length > MaxKeyLength)
            return invalid;

        var parts = key.Split('.');
        if (parts.Length != 3 || parts[0] != "WT1")
            return invalid;

        try
        {
            byte[] payload = DecodeBase64Url(parts[1]);
            byte[] signature = DecodeBase64Url(parts[2]);
            using var verifier = ECDsa.Create();
            if (signature.Length != 64 || !ImportP256Key(verifier, publicKey) ||
                !verifier.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return invalid;

            var license = JsonSerializer.Deserialize<LicensePayload>(payload, PayloadOptions);
            if (license is null || license.Version != 1 || license.Tier != "pro" ||
                string.IsNullOrWhiteSpace(license.LicenseId) || !license.IssuedAt.HasValue ||
                !license.UpdatesUntil.HasValue ||
                license.UpdatesUntil.Value < DateOnly.FromDateTime(license.IssuedAt.Value.UtcDateTime))
                return invalid;

            if (license.MachineCode is { } boundCode)
            {
                if (!MachineCode.IsValid(boundCode))
                    return invalid;
                string? localCode = getMachineCode == null ? MachineCode.Local : getMachineCode();
                if (localCode == null)
                    return new(LicenseStatus.MachineUnavailable);
                if (!string.Equals(boundCode, localCode, StringComparison.Ordinal))
                    return new(LicenseStatus.WrongMachine);
            }

            var status = releaseDate <= license.UpdatesUntil.Value ? LicenseStatus.Valid : LicenseStatus.UpdatesExpired;
            return new LicenseResult(status, license.UpdatesUntil, MaskEmail(license.Email));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException)
        {
            return invalid;
        }
    }

    private static bool ImportP256Key(ECDsa verifier, byte[] key)
    {
        verifier.ImportSubjectPublicKeyInfo(key, out int bytesRead);
        return bytesRead == key.Length &&
            verifier.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value;
    }

    private static byte[] DecodeBase64Url(string value)
    {
        if (value.Length == 0 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new FormatException();

        string base64 = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '='));
    }

    private static string? MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return null;

        int at = email.IndexOf('@');
        return at > 0 && at + 1 < email.Length ? $"{email[0]}***@{email[at + 1]}***" : null;
    }

    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false
    };

    private sealed record LicensePayload(
        int Version, string? LicenseId, string? Email, string? Tier, DateTimeOffset? IssuedAt, DateOnly? UpdatesUntil, string? MachineCode);
}
