using Avalonia.Input;
using Avalonia.Input.Platform;

namespace WardType.App.Platform;

/// <summary>
/// Copies sensitive secrets (passwords / TOTP) to the system clipboard and automatically clears
/// them after the configured TTL if the clipboard still holds the same secret.
/// </summary>
public sealed class ClipboardGuard : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _clearCts;
    private (IClipboard Clipboard, string Secret)? _lastCopy;
    private bool _stopping;

    public async Task<bool> CopyEphemeralAsync(
        IClipboard? clipboard, string text, int clearAfterSeconds, CancellationToken token = default)
    {
        if (clipboard == null || string.IsNullOrEmpty(text) || token.IsCancellationRequested)
            return false;

        await _gate.WaitAsync(token);
        try
        {
            if (_stopping || token.IsCancellationRequested) return false;
            if (OperatingSystem.IsWindows())
            {
                var data = new DataObject();
                data.Set(DataFormats.Text, text);
                data.Set("ExcludeClipboardContentFromMonitorProcessing", new byte[4]);
                data.Set("CanIncludeInClipboardHistory", new byte[4]);
                data.Set("CanUploadToCloudClipboard", new byte[4]);
                await clipboard.SetDataObjectAsync(data);
            }
            else if (OperatingSystem.IsMacOS() &&
                     string.Equals(clipboard.GetType().Assembly.GetName().Name, "Avalonia.Native", StringComparison.Ordinal) &&
                     MacOS.MacOsInterop.TryCopyConcealedText(text))
            {
                // Written directly with org.nspasteboard.ConcealedType / TransientType.
            }
            else
            {
                await clipboard.SetTextAsync(text);
            }
            CancelPendingClear();
            _lastCopy = (clipboard, text);
            if (_stopping || token.IsCancellationRequested)
            {
                await ScrubTrackedCopyAsync();
                return false;
            }
            if (clearAfterSeconds > 0)
            {
                _clearCts = new CancellationTokenSource();
                _ = ClearAfterDelayAsync(clearAfterSeconds, _clearCts.Token);
            }
            return true;
        }
        finally { _gate.Release(); }
    }

    private async Task ClearAfterDelayAsync(int seconds, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), token);
            await ScrubAsync(token);
        }
        catch (OperationCanceledException) { }
    }

    public Task ScrubImmediatelyAsync() => ScrubAsync(CancellationToken.None);

    public Task ClearForShutdownAsync()
    {
        _stopping = true;
        return ScrubImmediatelyAsync();
    }

    private async Task ScrubAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try { await ScrubTrackedCopyAsync(); }
        finally { _gate.Release(); }
    }

    private async Task ScrubTrackedCopyAsync()
    {
        try
        {
            if (_lastCopy is not { } tracked) return;
            string? current = await tracked.Clipboard.GetTextAsync();
            if (string.Equals(current, tracked.Secret, StringComparison.Ordinal))
                await tracked.Clipboard.ClearAsync();
            _lastCopy = null;
            CancelPendingClear();
        }
        catch
        {
            // Keep the captured clipboard so a later lock or exit can retry.
        }
    }

    private void CancelPendingClear()
    {
        var prior = Interlocked.Exchange(ref _clearCts, null);
        if (prior != null)
        {
            prior.Cancel();
            prior.Dispose();
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _lastCopy = null;
        CancelPendingClear();
    }
}
