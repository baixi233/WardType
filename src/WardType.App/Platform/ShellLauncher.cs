using System.Diagnostics;

namespace WardType.App.Platform;

/// <summary>
/// Opens local files/folders and http(s) links through the OS handler in one place.
/// The started process is disposed so repeated clicks do not leak handles, and macOS uses
/// <c>/usr/bin/open</c> because <see cref="ProcessStartInfo.UseShellExecute"/> cannot target folders.
/// On platforms without a dedicated branch the shell launcher is used as-is.
/// </summary>
public static class ShellLauncher
{
    public static void OpenPath(string path) => Launch(path);

    public static void OpenUrl(Uri uri) => Launch(uri.AbsoluteUri);

    private static void Launch(string target)
    {
        var startInfo = OperatingSystem.IsMacOS()
            ? new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false, ArgumentList = { target } }
            : new ProcessStartInfo(target) { UseShellExecute = true };

        using var process = Process.Start(startInfo);
    }
}
