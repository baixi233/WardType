using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using WardType.App.Views;

namespace WardType.App.Services;

/// <summary>Anything that can show a toast; injected so core logic stays testable without windows.</summary>
public interface INoticeSink
{
    void Show(string message, NoticeLevel level);

    /// <summary>Shows the notice only when the user is not already looking at the shell.</summary>
    void ShowWhenUnattended(string message, NoticeLevel level);
}

public enum NoticeLevel
{
    Success,
    Info,
    Warning,
    Error
}

/// <summary>
/// Single owner of the transient notification window. Every app surface that has to report something
/// while the shell may be hidden (tray switches, background events, hotkey failures) goes through here,
/// so only one toast exists at a time and its look, duration and dismissal stay consistent.
/// </summary>
public sealed class NoticeCenter : INoticeSink
{
    public static NoticeCenter Default { get; } = new() { Enabled = false };

    /// <summary>
    /// Off by default so headless tests and non-UI callers cannot pop windows; the app turns it on
    /// once its own lifetime exists.
    /// </summary>
    public bool Enabled { get; set; } = true;

    public void Show(string message, NoticeLevel level) => Show(message, level, null);

    void INoticeSink.ShowWhenUnattended(string message, NoticeLevel level) => ShowWhenUnattended(message, level);

    private static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(3);

    private NoticeToastWindow? _active;
    private string? _activeMessage;
    private DateTime _activeShownUtc = DateTime.MinValue;
    private bool _shuttingDown;

    /// <summary>The current toast, exposed for diagnostics and tests.</summary>
    internal NoticeToastWindow? ActiveToast => _active;

    /// <summary>Supplies the screen the toast should appear on when the caller does not pass one.</summary>
    internal Func<Screen?>? ScreenProvider { get; set; }

    /// <summary>Reports whether a visible, focused shell already shows the app state. Overridable in tests.</summary>
    internal Func<bool>? ShellActiveProvider { get; set; }

    /// <summary>Stops further toasts and closes the current one; called while the app is exiting.</summary>
    public void SetShuttingDown()
    {
        _shuttingDown = true;
        Dismiss();
    }

    /// <summary>Closes the visible toast, if any.</summary>
    public void Dismiss()
    {
        var toast = _active;
        _active = null;
        _activeMessage = null;
        if (toast == null) return;
        if (Dispatcher.UIThread.CheckAccess()) toast.Close();
        else Dispatcher.UIThread.Post(toast.Close);
    }

    public void Show(string message, NoticeLevel level = NoticeLevel.Info, Screen? screen = null)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(message)) return;
        if (_shuttingDown) return;

        if (Dispatcher.UIThread.CheckAccess())
            ShowOnUiThread(message, level, screen);
        else
            Dispatcher.UIThread.Post(() => ShowOnUiThread(message, level, screen));
    }

    /// <summary>
    /// Only shows the notice when the user is not already looking at the shell: state changes such as
    /// "vault locked" are visible there, so a toast on top of an active window would just be noise.
    /// </summary>
    public void ShowWhenUnattended(string message, NoticeLevel level = NoticeLevel.Info)
    {
        if (!Enabled) return;
        if (Dispatcher.UIThread.CheckAccess())
        {
            if (!IsShellActive()) Show(message, level);
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsShellActive()) Show(message, level);
        });
    }

    private bool IsShellActive()
    {
        if (ShellActiveProvider != null)
        {
            try { return ShellActiveProvider(); }
            catch { return false; }
        }

        var window = App.CurrentWindow;
        return window is { IsVisible: true, IsActive: true };
    }

    private void ShowOnUiThread(string message, NoticeLevel level, Screen? screen)
    {
        if (_shuttingDown) return;

        // A repeated message right after the previous one is the same event; keep the visible toast
        // instead of flashing a replacement.
        if (_active != null &&
            string.Equals(_activeMessage, message, StringComparison.Ordinal) &&
            DateTime.UtcNow - _activeShownUtc < DuplicateWindow)
            return;

        // Warnings and errors belong in the diagnostics log too: the toast is invisible to screen
        // readers that cannot reach a non-focusable window, and support needs a trace of what
        // the app reported.
        if (level is NoticeLevel.Warning or NoticeLevel.Error)
            DiagnosticsLog.Default.Info("notice", $"{level}: {message}");

        Dismiss();

        screen ??= ResolveScreen();
        var toast = new NoticeToastWindow(screen, message, level, DurationFor(level));
        _active = toast;
        _activeMessage = message;
        _activeShownUtc = DateTime.UtcNow;
        toast.Closed += (_, _) =>
        {
            if (ReferenceEquals(_active, toast))
            {
                _active = null;
                _activeMessage = null;
            }
        };
        toast.Show();
    }

    private Screen? ResolveScreen()
    {
        if (ScreenProvider != null)
        {
            try { return ScreenProvider(); }
            catch { return null; }
        }

        // The shell's screen is the one the user is looking at; the panel can also own the focus.
        var window = App.CurrentWindow;
        if (window is { IsVisible: true }) return window.Screens.ScreenFromWindow(window);
        return null;
    }

    private static TimeSpan DurationFor(NoticeLevel level) => level switch
    {
        NoticeLevel.Success => TimeSpan.FromSeconds(2.5),
        NoticeLevel.Info => TimeSpan.FromSeconds(3),
        NoticeLevel.Warning => TimeSpan.FromSeconds(4),
        _ => TimeSpan.FromSeconds(5.5)
    };
}
