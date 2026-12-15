using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace WardType.Core.Security;

/// <summary>
/// Cross-platform OS-scoped secret byte protection:
/// - Windows: DPAPI (<see cref="ProtectedData"/> with <see cref="DataProtectionScope.CurrentUser"/> and purpose entropy).
/// - macOS / Linux: Machine + OS-user bound AES-256-GCM envelope using HKDF-SHA256 derived from the OS hardware/machine UUID
///   (macOS <c>IOPlatformUUID</c> via <c>ioreg</c>, Linux <c>/etc/machine-id</c>), current user identity, and purpose entropy,
///   paired with strict owner-only (<c>0600</c>) file permissions.
/// </summary>
internal static class OsSecretProtection
{
    private static readonly byte[] UnixMagicHeader = "VTP1"u8.ToArray();
    private static readonly byte[] UnixHkdfInfo = "WardType.UnixLocalWrap.v1"u8.ToArray();
    private static readonly Lazy<string> CachedMachineSeed = new(ReadUnixMachineSeed);

    public static byte[] Protect(byte[] plain, byte[] purposeEntropy)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProtectedData.Protect(plain, purposeEntropy, DataProtectionScope.CurrentUser);
        }

        byte[] key = DeriveUnixMachineUserKey(purposeEntropy);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plain, cipher, tag, associatedData: purposeEntropy);

            byte[] output = new byte[UnixMagicHeader.Length + nonce.Length + tag.Length + cipher.Length];
            Buffer.BlockCopy(UnixMagicHeader, 0, output, 0, UnixMagicHeader.Length);
            Buffer.BlockCopy(nonce, 0, output, UnixMagicHeader.Length, nonce.Length);
            Buffer.BlockCopy(tag, 0, output, UnixMagicHeader.Length + nonce.Length, tag.Length);
            Buffer.BlockCopy(cipher, 0, output, UnixMagicHeader.Length + nonce.Length + tag.Length, cipher.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] Unprotect(byte[] protectedBytes, byte[] purposeEntropy)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProtectedData.Unprotect(protectedBytes, purposeEntropy, DataProtectionScope.CurrentUser);
        }

        int minLen = UnixMagicHeader.Length + 12 + 16;
        if (protectedBytes.Length < minLen ||
            !protectedBytes.AsSpan(0, UnixMagicHeader.Length).SequenceEqual(UnixMagicHeader))
        {
            throw new CryptographicException("Invalid or corrupted local protected secret envelope.");
        }

        ReadOnlySpan<byte> nonce = protectedBytes.AsSpan(UnixMagicHeader.Length, 12);
        ReadOnlySpan<byte> tag = protectedBytes.AsSpan(UnixMagicHeader.Length + 12, 16);
        ReadOnlySpan<byte> cipher = protectedBytes.AsSpan(UnixMagicHeader.Length + 12 + 16);

        byte[] key = DeriveUnixMachineUserKey(purposeEntropy);
        byte[] plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain, associatedData: purposeEntropy);
            return plain;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plain);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static void WriteRestrictedBytesAtomic(string targetPath, byte[] data)
    {
        string dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, $".{Path.GetFileName(targetPath)}-{Guid.NewGuid():N}.tmp");
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                };
                using var fs = new FileStream(tmp, options);
                fs.Write(data, 0, data.Length);
                fs.Flush(flushToDisk: true);
            }
            else
            {
                File.WriteAllBytes(tmp, data);
            }

            File.Move(tmp, targetPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private static byte[] DeriveUnixMachineUserKey(byte[] purposeEntropy)
    {
        string seed = $"{CachedMachineSeed.Value}|{Environment.UserName}|{Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}";
        byte[] ikm = Encoding.UTF8.GetBytes(seed);
        try
        {
            return HKDF.DeriveKey(
                HashAlgorithmName.SHA256,
                ikm,
                outputLength: 32,
                salt: purposeEntropy,
                info: UnixHkdfInfo);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ikm);
        }
    }

    private static string ReadUnixMachineSeed()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                using var proc = Process.Start(new ProcessStartInfo("/usr/sbin/ioreg")
                {
                    ArgumentList = { "-rd1", "-c", "IOPlatformExpertDevice", "-k", "IOPlatformUUID" },
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                });
                if (proc != null)
                {
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    if (!proc.WaitForExit(3000))
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                    else if (proc.ExitCode == 0)
                    {
                        string stdout = stdoutTask.GetAwaiter().GetResult();
                        foreach (string line in stdout.Split('\n'))
                        {
                            if (!line.Contains("IOPlatformUUID", StringComparison.Ordinal)) continue;
                            int lastQuote = line.LastIndexOf('"');
                            int prevQuote = lastQuote > 0 ? line.LastIndexOf('"', lastQuote - 1) : -1;
                            if (prevQuote >= 0 && lastQuote > prevQuote + 1)
                                return line.Substring(prevQuote + 1, lastQuote - prevQuote - 1);
                        }
                    }
                }
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                foreach (string candidate in new[] { "/etc/machine-id", "/var/lib/dbus/machine-id" })
                {
                    if (File.Exists(candidate))
                    {
                        string id = File.ReadAllText(candidate).Trim();
                        if (!string.IsNullOrEmpty(id))
                            return id;
                    }
                }
            }
        }
        catch
        {
            // Fall back to host + OS architecture identity below.
        }

        return $"{Environment.MachineName}:{RuntimeInformation.OSArchitecture}";
    }
}
