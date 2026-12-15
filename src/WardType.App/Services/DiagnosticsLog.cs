using System.Globalization;
using System.IO;
using System.Text;
using WardType.Core.Configuration;

namespace WardType.App.Services;

/// <summary>
/// Minimal, dependency free rolling log for the few failures that would otherwise leave no trace: an
/// unhandled exception in the UI thread or a background task, a failed startup step, and the startup/exit
/// breadcrumbs around them. Nothing from the vault is ever passed in here, so a log line holds a message,
/// a context tag, and a stack trace only.
/// </summary>
public sealed class DiagnosticsLog
{
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxRetainedDays = 7;
    private const int MaxLineLength = 4000;

    private readonly object _gate = new();
    private readonly string _directory;
    private DateTime _lastPruneDate = DateTime.MinValue;

    public DiagnosticsLog(string? directory = null)
    {
        _directory = directory ?? Path.Combine(Preferences.DataDirectory, "logs");
    }

    public string DirectoryPath => _directory;

    public static DiagnosticsLog Default { get; } = new();

    /// <summary>Absolute path of the file the current day writes to; exposed so the diagnostic report can quote it.</summary>
    public string CurrentFilePath => Path.Combine(_directory, $"wardtype-{Today()}.log");

    private static string Today() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void Info(string context, string message) => Write("INFO", context, message, null);

    public void Error(string context, Exception exception) =>
        Write("ERROR", context, exception.Message, exception);

    public void Error(string context, string message, Exception? exception = null) =>
        Write("ERROR", context, message, exception);

    private void Write(string level, string context, string message, Exception? exception)
    {
        var line = new StringBuilder(256);
        line.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        line.Append(" [").Append(level).Append("] ").Append(context).Append(": ").Append(message);

        if (exception != null)
        {
            line.AppendLine().Append(exception.GetType().FullName).Append(": ").Append(exception.Message);
            if (!string.IsNullOrEmpty(exception.StackTrace))
                line.AppendLine().Append(exception.StackTrace);
        }

        string text = line.ToString();
        if (text.Length > MaxLineLength) text = text[..MaxLineLength] + "…";

        try
        {
            lock (_gate)
            {
                System.IO.Directory.CreateDirectory(_directory);
                string path = CurrentFilePath;
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxFileBytes)
                    File.Move(path, Path.Combine(_directory, $"wardtype-{Today()}-{DateTime.Now:HHmmss}.log"), overwrite: true);

                File.AppendAllText(path, text + Environment.NewLine, new UTF8Encoding(false));
                PruneOldFilesIfNeeded();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
            System.Diagnostics.Debug.WriteLine($"Diagnostics log write failed: {ex.Message}");
        }
    }

    private void PruneOldFilesIfNeeded()
    {
        DateTime today = DateTime.Today;
        if (_lastPruneDate == today) return;
        _lastPruneDate = today;

        try
        {
            foreach (string file in System.IO.Directory.EnumerateFiles(_directory, "wardtype-*.log"))
            {
                if (File.GetLastWriteTime(file) >= today.AddDays(-MaxRetainedDays)) continue;
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Diagnostics log prune failed: {ex.Message}");
        }
    }

    /// <summary>Last <paramref name="lines"/> lines of the most recent log file, used by the diagnostic report.</summary>
    public string Tail(int lines = 40)
    {
        if (lines <= 0) return string.Empty;
        try
        {
            string? newest = System.IO.Directory.Exists(_directory)
                ? System.IO.Directory.EnumerateFiles(_directory, "wardtype-*.log")
                    .OrderByDescending(File.GetLastWriteTime)
                    .FirstOrDefault()
                : null;
            if (newest == null) return string.Empty;

            var kept = new Queue<string>(lines);
            using var stream = new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } line)
            {
                if (kept.Count == lines) kept.Dequeue();
                kept.Enqueue(line);
            }
            return string.Join(Environment.NewLine, kept);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"<log unreadable: {ex.Message}>";
        }
    }
}
