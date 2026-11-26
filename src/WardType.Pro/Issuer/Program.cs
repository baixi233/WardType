using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using WardType.Pro.Licensing;

try
{
    if (args is ["validate-build"])
    {
        if (OfflineLicenseVerifier.FromBuild() != null)
            return 0;

        Console.Error.WriteLine("Expected a valid WardType P-256 public key and UTC release date.");
        return 1;
    }

    if (args is ["public-key", var privatePem])
    {
        using var signer = ReadSigningKey(privatePem);
        Console.WriteLine(Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()));
        return 0;
    }

    if (args is ["issue", var signingPem, var machineCode, var updatesDate, var outputPath])
    {
        var now = DateTimeOffset.UtcNow;
        machineCode = machineCode.Trim().ToUpperInvariant();
        if (!MachineCode.IsValid(machineCode) ||
            !DateOnly.TryParseExact(updatesDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var updatesUntil) ||
            updatesUntil < DateOnly.FromDateTime(now.UtcDateTime))
        {
            Console.Error.WriteLine("Enter a WTM1 machine code and a current or future UTC update date (yyyy-MM-dd).");
            return 1;
        }

        using var signer = ReadSigningKey(signingPem);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            licenseId = Guid.NewGuid().ToString("N"),
            tier = "pro",
            issuedAt = now,
            updatesUntil,
            machineCode
        });
        byte[] signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        using var stream = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream);
        writer.Write($"WT1.{Encode(payload)}.{Encode(signature)}");
        return 0;
    }

    Console.Error.WriteLine("Usage: public-key <private.pem> | issue <private.pem> <machine-code> <yyyy-MM-dd> <output.lic>");
    return 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or CryptographicException)
{
    Console.Error.WriteLine("Could not open the P-256 private key or write a new license file.");
    return 1;
}

static ECDsa ReadSigningKey(string path)
{
    var signer = ECDsa.Create();
    try
    {
        signer.ImportFromPem(File.ReadAllText(path));
        if (signer.ExportParameters(true).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
            throw new CryptographicException();
        return signer;
    }
    catch
    {
        signer.Dispose();
        throw;
    }
}

static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
