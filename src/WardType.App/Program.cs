using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Avalonia;
using WardType.App.Platform.Windows;
using WardType.App.Services;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Updates;

namespace WardType.App;

/// <summary>
/// Application entry point enforcing single-instance execution per user session (named mutex on Windows,
/// an exclusive lock file elsewhere, because macOS happily starts the bundle executable twice),
/// waking an already-running instance via Named Pipe when re-launched,
/// supporting optional persistent Windows elevation ("--no-elevate" overrides for standard-user restart),
/// and supporting silent tray startup ("--tray") as well as headless language pack export ("--export-locales").
/// </summary>
public static class Program
{
    private static readonly string MutexName = OperatingSystem.IsWindows()
        ? @"Local\WardType.Desktop"
        : "WardType.Desktop";
    private static readonly string ActivationPipeName = BuildActivationPipeName();

    private static string BuildActivationPipeName()
    {
        string dataDir = Path.GetFullPath(Preferences.DataDirectory);
        string scope = OperatingSystem.IsWindows()
            ? $"{dataDir}\n{Process.GetCurrentProcess().SessionId}\n{Environment.UserName}"
            : $"{dataDir}\n{Environment.UserName}";
        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(scope));
        return "WardType.Desktop.Activate.v1." + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    public static event Action? ActivateExistingWindowRequested;

    /// <summary>
    /// Records anything that escapes the app: a crash, a faulted task nobody awaited, or a failed launch.
    /// Without this a tray app just disappears and the user has nothing to send in a bug report.
    /// </summary>
    private static void InstallCrashLogging()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Services.DiagnosticsLog.Default.Error(
                "appdomain-unhandled",
                e.ExceptionObject as Exception ?? new InvalidOperationException("Unknown unhandled exception"));

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Services.DiagnosticsLog.Default.Error("unobserved-task", e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>Returns the value that follows <paramref name="option"/>, or null when it is missing or another flag.</summary>
    internal static string? FindOptionValue(string[] args, string option)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], option, StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 >= args.Length) return null;

            string candidate = args[i + 1].Trim().Trim('"');
            return candidate.Length == 0 || candidate.StartsWith("--", StringComparison.Ordinal) ? null : candidate;
        }
        return null;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        InstallCrashLogging();

        if (args.Any(a => string.Equals(a, "--export-locales", StringComparison.OrdinalIgnoreCase)))
        {
            // "--export-locales [directory]" writes the built-in templates; without a directory the
            // portable WardTypeData/locales folder is used so the command stays usable from the tray.
            string? targetDirectory = FindOptionValue(args, "--export-locales");
            string localesDirectory = string.IsNullOrWhiteSpace(targetDirectory)
                ? Preferences.LocalesDirectory
                : Path.GetFullPath(targetDirectory);

            var exported = I18n.ExportDefaultLanguagePacks(localesDirectory);
            Console.WriteLine(exported.Count == 0
                ? $"[WardType] Language packs already present in {localesDirectory}"
                : $"[WardType] Exported {exported.Count} language pack(s) to {localesDirectory}");
            return 0;
        }

        bool isRestarting = args.Any(a => string.Equals(a, "--restarting", StringComparison.OrdinalIgnoreCase));
        bool noElevate = args.Any(a => string.Equals(a, "--no-elevate", StringComparison.OrdinalIgnoreCase));
        bool trayMode = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));

        var lease = SingleInstanceLease.TryAcquire(MutexName, Preferences.DataDirectory, waitForExit: isRestarting);
        if (lease == null)
        {
            // A second --tray launch (e.g. Run key plus a scheduled task) must not surface the
            // hidden window of the instance that is already running.
            DiagnosticsLog.Default.Info("instance", $"second launch detected (tray={trayMode}); signalling the running instance");
            TrySignalExistingInstance(showWindow: !trayMode);
            return 0;
        }

        // On Windows, if the user enabled "Always Launch as Administrator", elevate automatically
        // unless this launch explicitly requested standard user mode (--no-elevate).
        if (OperatingSystem.IsWindows() && Preferences.IsRunningStandaloneExecutable)
        {
            var bootPrefs = Preferences.Load();
            if (!noElevate && bootPrefs.AlwaysRunAsAdmin && !StartupAndElevationService.IsRunningAsAdministrator)
            {
                lease.Dispose();
                lease = null;

                string? forwardedArgs = trayMode ? "--tray" : null;
                if (StartupAndElevationService.TryRestartElevated(out _, out _, forwardedArgs))
                {
                    return 0;
                }

                // UAC prompt was canceled or unavailable: gracefully fall back to running as standard user.
                if (SingleInstanceLease.TryAcquire(MutexName, Preferences.DataDirectory, waitForExit: true) is not { } regained)
                {
                    return 0;
                }
                lease = regained;
            }
            else
            {
                // Self-heal stale or duplicated auto-start entries on every standalone launch.
                // schtasks can take seconds, so never let it delay the first window.
                _ = Task.Run(() => StartupAndElevationService.SyncAutoStartRegistration(bootPrefs.AlwaysRunAsAdmin));
            }
        }

        using var pipeCts = new CancellationTokenSource();
        StartActivationPipeListener(pipeCts.Token);

        try
        {
            App.StartInTrayMode = trayMode;
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            pipeCts.Cancel();
            lease?.Dispose();
        }
    }

    internal static void SignalWindowsUpdateReady(string[]? args)
    {
        if (!OperatingSystem.IsWindows() || args == null) return;
        const string prefix = "--update-ready=";
        string? signal = args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.Ordinal));
        if (signal == null || !Guid.TryParseExact(signal[prefix.Length..], "N", out Guid updateId)) return;

        try
        {
            string path = AppUpdateManager.WindowsUpdateReadyPath(Preferences.UpdatesDirectory, updateId);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            stream.Write(Encoding.ASCII.GetBytes(Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    private static void TrySignalExistingInstance(bool showWindow)
    {
        if (!showWindow) return;
        try
        {
            var options = OperatingSystem.IsWindows()
                ? PipeOptions.CurrentUserOnly
                : PipeOptions.None;
            using var client = new NamedPipeClientStream(".", ActivationPipeName, PipeDirection.Out, options);
            client.Connect(1200);
            byte[] payload = Encoding.UTF8.GetBytes("SHOW\n");
            client.Write(payload, 0, payload.Length);
            client.Flush();
        }
        catch
        {
            // Ignore if the existing process is currently exiting or running at a higher integrity level.
        }
    }

    private static void StartActivationPipeListener(CancellationToken token)
    {
        Task.Run(async () =>
        {
            var options = OperatingSystem.IsWindows()
                ? PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
                : PipeOptions.Asynchronous;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        ActivationPipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        options);

                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    readCts.CancelAfter(1200);
                    byte[] buffer = new byte[64];
                    int read = await server.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                    string line = Encoding.UTF8.GetString(buffer, 0, read).Trim();
                    if (string.Equals(line, "SHOW", StringComparison.OrdinalIgnoreCase))
                    {
                        ActivateExistingWindowRequested?.Invoke();
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    // Timed out reading from a stalled peer; recycle the server pipe immediately.
                }
                catch
                {
                    await Task.Delay(150, token).ConfigureAwait(false);
                }
            }
        }, token);
    }
}
