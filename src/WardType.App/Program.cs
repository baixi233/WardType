using System.IO.Pipes;
using System.Text;
using Avalonia;
using WardType.Core.Configuration;
using WardType.Core.Localization;

namespace WardType.App;

/// <summary>
/// Application entry point enforcing single-instance execution per user session via a named mutex,
/// waking an already-running instance via Named Pipe when re-launched,
/// and supporting silent tray startup ("--tray") as well as headless language pack export ("--export-locales").
/// </summary>
public static class Program
{
    private static readonly string MutexName = OperatingSystem.IsWindows()
        ? @"Local\WardType.Desktop"
        : "WardType.Desktop";
    private const string ActivationPipeName = "WardType.Desktop.Activate.v1";

    public static event Action? ActivateExistingWindowRequested;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--export-locales", StringComparison.OrdinalIgnoreCase)))
        {
            I18n.ExportDefaultLanguagePacks(Preferences.LocalesDirectory, overwrite: true);
            return 0;
        }

        bool isRestarting = args.Any(a => string.Equals(a, "--restarting", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(initiallyOwned: false, name: MutexName);
        bool ownsInstance;
        try
        {
            ownsInstance = mutex.WaitOne(isRestarting ? 5000 : 0);
        }
        catch (AbandonedMutexException)
        {
            ownsInstance = true;
        }

        if (!ownsInstance)
        {
            TrySignalExistingInstance();
            return 0;
        }

        using var pipeCts = new CancellationTokenSource();
        StartActivationPipeListener(pipeCts.Token);

        try
        {
            App.StartInTrayMode = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            pipeCts.Cancel();
            mutex.ReleaseMutex();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void TrySignalExistingInstance()
    {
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
            // Ignore if the existing process is currently exiting.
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
