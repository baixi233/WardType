using System.IO;

namespace WardType.App.Services;

/// <summary>
/// Guarantees a single running instance per user data directory. An exclusively opened lock file in
/// the data directory works across Windows sessions (a Local\ mutex would let a second RDP/console
/// session run against the same settings, account vaults and Quick PIN) and on macOS/Linux.
/// </summary>
internal sealed class SingleInstanceLease : IDisposable
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(5);
    private readonly FileStream _stream;
    private bool _disposed;

    private SingleInstanceLease(FileStream stream) => _stream = stream;

    /// <summary>Returns null when another process already holds the lease.</summary>
    internal static SingleInstanceLease? TryAcquire(string lockDirectory, bool waitForExit)
    {
        string lockPath = Path.Combine(lockDirectory, "instance.lock");
        var wait = waitForExit ? DefaultWait : TimeSpan.Zero;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.CreateDirectory(lockDirectory);
                // FileShare.None is enforced with an advisory exclusive lock on Unix, so the second
                // process fails to open the file while the first still holds it. On Windows it is a
                // mandatory sharing lock that also spans sessions.
                var stream = new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);
                return new SingleInstanceLease(stream);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (stopwatch.Elapsed >= wait)
                {
                    DiagnosticsLog.Default.Info("instance", $"another process holds {lockPath} ({ex.GetType().Name})");
                    return null;
                }

                Thread.Sleep(100);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stream.Dispose(); } catch { }
        // The lock file itself stays: an abrupt exit would otherwise leave a stale file that a
        // pre-created-but-not-yet-locked instance could misread.
    }
}
