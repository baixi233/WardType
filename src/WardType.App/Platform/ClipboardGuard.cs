using Avalonia.Input.Platform;

namespace WardType.App.Platform;

/// <summary>
/// Copies sensitive secrets (passwords / TOTP) to the system clipboard and automatically clears
/// them after the configured TTL if the clipboard still holds the same secret.
/// </summary>
public sealed class ClipboardGuard : IDisposable
{
    private CancellationTokenSource? _clearCts;
    private string? _lastCopiedSecret;

    public async Task CopyEphemeralAsync(IClipboard? clipboard, string text, int clearAfterSeconds)
    {
        if (clipboard == null || string.IsNullOrEmpty(text))
            return;

        CancelPendingClear();
        _lastCopiedSecret = text;
        await clipboard.SetTextAsync(text);

        if (clearAfterSeconds <= 0)
            return;

        var cts = new CancellationTokenSource();
        CancellationToken token = cts.Token;
        _clearCts = cts;
        string snapshot = text;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(clearAfterSeconds), token);
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (token.IsCancellationRequested) return;
                    try
                    {
                        string? current = await clipboard.GetTextAsync();
                        if (!token.IsCancellationRequested && string.Equals(current, snapshot, StringComparison.Ordinal))
                        {
                            await clipboard.SetTextAsync(string.Empty);
                        }
                    }
                    catch { }
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    public async Task ScrubImmediatelyAsync(IClipboard? clipboard)
    {
        string? tracked = _lastCopiedSecret;
        CancelPendingClear();
        if (clipboard == null || string.IsNullOrEmpty(tracked))
            return;

        try
        {
            string? current = await clipboard.GetTextAsync();
            if (string.Equals(current, tracked, StringComparison.Ordinal))
            {
                await clipboard.SetTextAsync(string.Empty);
            }
        }
        catch { }
    }

    private void CancelPendingClear()
    {
        _lastCopiedSecret = null;
        var prior = _clearCts;
        _clearCts = null;
        if (prior != null)
        {
            prior.Cancel();
            prior.Dispose();
        }
    }

    public void Dispose() => CancelPendingClear();
}
