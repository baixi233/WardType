using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Avalonia;
using WardType.App.Platform.Windows;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Updates;

namespace WardType.App;

/// <summary>
/// Application entry point enforcing single-instance execution per user session via a named mutex,
/// waking an already-running instance via Named Pipe when re-launched,
/// supporting optional persistent Windows elevation ("--no-elevate" overrides for standard-user restart),
/// and supporting silent tray startup ("--tray") as well as headless language pack export ("--export-locales").
/// </summary>
public static class Program
{
    private static readonly string MutexName = OperatingSystem.IsWindows()
        ? @"Local\WardType.Desktop"
        : "WardType.Desktop";
    private const string ActivationPipeName = "WardType.Desktop.Activate.v1";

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

        if (!TryAcquireSingleInstanceMutex(isRestarting, out var mutex))
        {
            // A second --tray launch (e.g. Run key plus a scheduled task) must not surface the
            // hidden window of the instance that is already running.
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
                ReleaseAndDisposeMutex(mutex);
                mutex = null;

                string? forwardedArgs = trayMode ? "--tray" : null;
                if (StartupAndElevationService.TryRestartElevated(out _, out _, forwardedArgs))
                {
                    return 0;
                }

                // UAC prompt was canceled or unavailable: gracefully fall back to running as standard user.
                if (!TryAcquireSingleInstanceMutex(waitForExit: true, out mutex))
                {
                    return 0;
                }
            }
            else
            {
                // Self-heal stale or duplicated auto-start entries on every standalone launch.
                StartupAndElevationService.SyncAutoStartRegistration(bootPrefs.AlwaysRunAsAdmin);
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
            ReleaseAndDisposeMutex(mutex);
        }
    }

    private static bool TryAcquireSingleInstanceMutex(bool waitForExit, out Mutex? acquiredMutex)
    {
        acquiredMutex = null;
        var sw = Stopwatch.StartNew();
        int maxWaitMs = waitForExit ? 5000 : 0;

        while (true)
        {
            Mutex? candidate = null;
            try
            {
                candidate = new Mutex(initiallyOwned: false, name: MutexName);
                int remainingMs = Math.Max(0, maxWaitMs - (int)sw.ElapsedMilliseconds);
                bool owned;
                try
                {
                    owned = candidate.WaitOne(waitForExit ? Math.Min(remainingMs, 250) : 0);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }

                if (owned)
                {
                    acquiredMutex = candidate;
                    return true;
                }

                candidate.Dispose();
                candidate = null;
            }
            catch (UnauthorizedAccessException)
            {
                // An elevated instance currently holds the named mutex; wait for it to exit when restarting.
                candidate?.Dispose();
                candidate = null;
            }

            if (!waitForExit || sw.ElapsedMilliseconds >= maxWaitMs)
                return false;

            Thread.Sleep(100);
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

    private static void ReleaseAndDisposeMutex(Mutex? mutex)
    {
        if (mutex == null) return;
        try { mutex.ReleaseMutex(); } catch { }
        try { mutex.Dispose(); } catch { }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void TrySignalExistingInstance(bool showWindow)
    {
        if (!showWindow) return;
        try
        {
            using var client = new NamedPipeClientStream(".", ActivationPipeName, PipeDirection.Out);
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
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        ActivationPipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    if (string.Equals(line, "SHOW", StringComparison.OrdinalIgnoreCase))
                    {
                        ActivateExistingWindowRequested?.Invoke();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(150, token).ConfigureAwait(false);
                }
            }
        }, token);
    }
}
