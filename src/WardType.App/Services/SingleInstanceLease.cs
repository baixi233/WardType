using System.IO;
using System.Threading;

namespace WardType.App.Services;

/// <summary>
/// Guarantees a single running instance per user: a named mutex on Windows and an exclusively opened
/// lock file everywhere else.
/// <para>
/// macOS needs this more than Windows does. LaunchServices normally reuses the running application, but
/// launching the bundle executable directly (or from two different paths) starts a second process, and
/// the app's own guard was the only thing standing between the user and two instances that each own a
/// <c>bw serve</c> child and therefore show diverging vault state.
/// </para>
/// </summary>
internal sealed class SingleInstanceLease : IDisposable
{
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(5);

    private readonly Mutex? _mutex;
    private readonly FileStream? _stream;
    private readonly string? _lockPath;
    private bool _disposed;

    private SingleInstanceLease(Mutex mutex) => _mutex = mutex;

    private SingleInstanceLease(FileStream stream, string lockPath)
    {
        _stream = stream;
        _lockPath = lockPath;
    }

    /// <summary>Returns null when another process already holds the lease.</summary>
    internal static SingleInstanceLease? TryAcquire(string mutexName, string lockDirectory, bool waitForExit)
    {
        return OperatingSystem.IsWindows()
            ? TryAcquireMutex(mutexName, waitForExit ? DefaultWait : TimeSpan.Zero)
            : TryAcquireLockFile(lockDirectory, waitForExit ? DefaultWait : TimeSpan.Zero);
    }

    private static SingleInstanceLease? TryAcquireMutex(string name, TimeSpan wait)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            Mutex? candidate = null;
            try
            {
                candidate = new Mutex(initiallyOwned: false, name: name);
                int remainingMs = Math.Max(0, (int)(wait - stopwatch.Elapsed).TotalMilliseconds);
                bool owned;
                try
                {
                    owned = candidate.WaitOne((int)Math.Min(remainingMs, 250));
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }

                if (owned) return new SingleInstanceLease(candidate);

                candidate.Dispose();
            }
            catch (UnauthorizedAccessException)
            {
                // An elevated instance holds the mutex; retry when this launch asked to wait for it.
                candidate?.Dispose();
                candidate = null;
            }

            if (stopwatch.Elapsed >= wait)
            {
                DiagnosticsLog.Default.Info("instance", "another process holds the single-instance mutex");
                return null;
            }

            Thread.Sleep(100);
        }
    }

    private static SingleInstanceLease? TryAcquireLockFile(string lockDirectory, TimeSpan wait)
    {
        string lockPath = Path.Combine(lockDirectory, "instance.lock");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.CreateDirectory(lockDirectory);
                // FileShare.None is enforced with an advisory exclusive lock on Unix, so the second
                // process fails to open the file while the first still holds it.
                var stream = new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);
                return new SingleInstanceLease(stream, lockPath);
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

        if (_mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            try { _mutex.Dispose(); } catch { }
        }

        if (_stream != null)
        {
            try { _stream.Dispose(); } catch { }
            // The lock file itself stays: an abrupt exit would otherwise leave a stale file that a
            // pre-created-but-not-yet-locked instance could misread.
            _ = _lockPath;
        }
    }
}
