using Avalonia;

namespace WardType.App;

/// <summary>
/// Application entry point enforcing single-instance execution per user session via a named mutex
/// and supporting silent tray startup ("--tray").
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: false, name: @"Local\WardType.Desktop");
        bool ownsInstance;
        try
        {
            ownsInstance = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsInstance = true;
        }

        if (!ownsInstance)
            return 0;

        try
        {
            App.StartInTrayMode = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
