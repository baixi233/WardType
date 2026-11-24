using System.Diagnostics;
using Microsoft.Win32;
using WardType.Core.Configuration;

namespace WardType.App.Platform.Windows;

/// <summary>
/// Manages optional Windows user-level auto-start (HKCU\...\Run with --tray)
/// and on-demand UAC elevation when users need to Auto-Type into elevated windows.
/// </summary>
public static class StartupAndElevationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WardType";

    public static bool IsSupported => OperatingSystem.IsWindows();

    public static bool IsRunningAsAdministrator
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                var principal = new System.Security.Principal.WindowsPrincipal(identity);
                return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool IsAutoStartEnabled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(ValueName) is not string val || string.IsNullOrWhiteSpace(val))
                return false;

            string? currentExe = ResolveExecutableLaunchPath();
            if (string.IsNullOrEmpty(currentExe))
                return true;

            // Verify the registered startup entry matches the current portable location
            string expectedPrefix = $"\"{currentExe}\"";
            return val.Trim().StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutoStartEnabled(bool enabled)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return false;

            if (enabled)
            {
                string? exePath = ResolveExecutableLaunchPath();
                if (string.IsNullOrEmpty(exePath)) return false;
                key.SetValue(ValueName, $"\"{exePath}\" --tray", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRestartElevated(out string? error)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "Elevation is only supported on Windows.";
            return false;
        }

        string? exePath = ResolveExecutableLaunchPath();
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
        {
            error = "Cannot locate WardType executable path.";
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(exePath)
            {
                Arguments = "--restarting",
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Preferences.DataDirectory
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string? ResolveExecutableLaunchPath()
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(processPath)) return null;
        string name = Path.GetFileNameWithoutExtension(processPath);
        if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("testhost", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return processPath;
    }
}
