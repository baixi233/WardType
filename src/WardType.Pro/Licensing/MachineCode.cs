using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WardType.Pro.Licensing;

internal static class MachineCode
{
    private const string Prefix = "WTM1-";
    private static readonly object CacheLock = new();
    private static string? _cachedLocal;
    internal static string? Local
    {
        get
        {
            lock (CacheLock)
            {
                if (!string.IsNullOrEmpty(_cachedLocal))
                    return _cachedLocal;
                string? value = GetCurrent();
                if (!string.IsNullOrEmpty(value))
                    _cachedLocal = value;
                return _cachedLocal;
            }
        }
    }

    internal static bool IsValid(string code) =>
        code.Length == Prefix.Length + 32 && code.StartsWith(Prefix, StringComparison.Ordinal) &&
        code.Skip(Prefix.Length).All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    internal static string? FromSystemId(string platform, string? value)
    {
        if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
            return null;

        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes($"WardType/Pro/MachineCode/1/{platform}/{id:N}"));
        return Prefix + Convert.ToHexString(digest.AsSpan(0, 16));
    }

    private static string? GetCurrent()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return FromSystemId("windows", ReadWindowsId());
            if (OperatingSystem.IsMacOS())
                return FromSystemId("macos", ReadMacId());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadWindowsId()
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        return key?.GetValue("MachineGuid") as string;
    }

    private static string? ReadMacId()
    {
        var options = new ProcessStartInfo("/usr/sbin/ioreg")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "-rd1", "-c", "IOPlatformExpertDevice", "-k", "IOPlatformUUID" }
        };
        using var process = Process.Start(options);
        if (process == null) return null;

        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(3000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Process already exited before termination.
            }
            return null;
        }
        return process.ExitCode == 0
            ? Regex.Match(output.GetAwaiter().GetResult(), "\"IOPlatformUUID\"\\s*=\\s*\"([0-9A-Fa-f-]+)\"").Groups[1].Value
            : null;
    }
}
