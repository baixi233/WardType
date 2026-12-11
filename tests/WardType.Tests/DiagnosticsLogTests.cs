using System.Text;
using WardType.App.Services;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// The crash log is the only trace a tray-only launch leaves behind, so its failure modes matter more
/// than its happy path: it must record, rotate, and never throw while the app is already in trouble.
/// </summary>
public sealed class DiagnosticsLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "wardtype-log-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Error_Writes_Type_Message_And_Stack_Trace_And_Tail_Returns_Them()
    {
        var log = new DiagnosticsLog(_directory);
        log.Error("ui-thread", new InvalidOperationException("layout failed", new FormatException("bad placeholder")));
        log.Info("startup", "mode=tray");

        string content = File.ReadAllText(log.CurrentFilePath);
        Assert.Contains("[ERROR] ui-thread", content, StringComparison.Ordinal);
        Assert.Contains("invalidoperationexception: layout failed", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[INFO] startup: mode=tray", content, StringComparison.Ordinal);

        string tail = log.Tail(2);
        Assert.Contains("startup", tail, StringComparison.Ordinal);
        Assert.DoesNotContain("ui-thread", tail, StringComparison.Ordinal);
    }

    [Fact]
    public void Daily_File_Rotates_Once_It_Exceeds_The_Size_Limit()
    {
        var log = new DiagnosticsLog(_directory);
        var payload = new string('x', 900);
        for (int i = 0; i < 2600; i++)
            log.Info("burst", payload);

        Assert.True(new FileInfo(log.CurrentFilePath).Length < 2 * 1024 * 1024);
        string[] rolled = Directory.GetFiles(_directory, "wardtype-*-*.log");
        Assert.NotEmpty(rolled);
    }

    [Fact]
    public void Write_Does_Not_Throw_When_The_Log_Path_Is_Blocked()
    {
        // A file where the directory should be makes every CreateDirectory/AppendAllText attempt fail.
        Directory.CreateDirectory(Path.GetDirectoryName(_directory)!);
        File.WriteAllText(_directory, "not a directory");

        var log = new DiagnosticsLog(_directory);
        log.Error("ui-thread", new InvalidOperationException("boom"));
        log.Info("startup", "mode=tray"); // must stay silent instead of crashing the app
    }

    [Fact]
    public void Default_Log_Lives_Under_The_Data_Directory()
    {
        Assert.StartsWith(
            WardType.Core.Configuration.Preferences.DataDirectory,
            DiagnosticsLog.Default.DirectoryPath,
            StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".log", DiagnosticsLog.Default.CurrentFilePath, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_directory)) File.Delete(_directory);
            else if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch (IOException) { }

        GC.KeepAlive(new StringBuilder());
    }
}
