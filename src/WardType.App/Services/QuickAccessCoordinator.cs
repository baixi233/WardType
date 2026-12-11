using Avalonia.Platform;
using WardType.App.Views;
using WardType.Core.Localization;

namespace WardType.App.Services;

/// <summary>
/// Owns the Quick Access panel and its fill toast. It is created together with the controller so the
/// global hotkey works even when the main window has never been created (silent tray startup), and the
/// main window only contributes the pieces the panel needs: its handle (to ignore when capturing the
/// foreground window) and whether a sensitive dialog currently owns the screen.
/// </summary>
public sealed class QuickAccessCoordinator : IDisposable
{
    private readonly AppController _controller;
    private readonly Func<nint> _mainWindowHandle;
    private readonly Func<bool> _isSensitiveDialogOpen;

    private QuickAccessWindow? _activePanel;
    private AutoTypeToastWindow? _activeToast;
    private bool _disposed;

    public QuickAccessCoordinator(
        AppController controller,
        Func<nint> mainWindowHandle,
        Func<bool> isSensitiveDialogOpen)
    {
        _controller = controller;
        _mainWindowHandle = mainWindowHandle;
        _isSensitiveDialogOpen = isSensitiveDialogOpen;
        _controller.QuickAccessRequested += ShowOrActivate;
    }

    /// <summary>Raised when the panel cannot open because the foreground window is not a valid target.</summary>
    public event Action<string>? NoticeRequested;

    /// <summary>Set while the app is shutting down so no toast appears during exit.</summary>
    public bool IsShuttingDown { get; set; }

    public bool HasActivePanel => _activePanel != null;

    public void ShowOrActivate()
    {
        if (_controller.IsBusy) return;
        if (_isSensitiveDialogOpen()) return;

        if (_activePanel != null)
        {
            _activePanel.Activate();
            return;
        }

        var ignored = new HashSet<nint>();
        nint mainWindowHandle = _mainWindowHandle();
        if (mainWindowHandle != nint.Zero)
            ignored.Add(mainWindowHandle);

        var target = _controller.Platform.WindowPlatform.CaptureForegroundTarget(ignored);
        if (target == null)
        {
            NoticeRequested?.Invoke(I18n.Get("rules.external_window_missing"));
            return;
        }

        var panel = new QuickAccessWindow(_controller, target);
        _activePanel = panel;
        panel.FillCompleted += ShowFillToast;
        panel.Closed += (_, _) =>
        {
            if (_activePanel == panel)
                _activePanel = null;
        };
        panel.Show();
        panel.Activate();
    }

    public void CloseActivePanel()
    {
        var panel = _activePanel;
        _activePanel = null;
        panel?.Close();
    }

    public void CloseToast()
    {
        var toast = _activeToast;
        _activeToast = null;
        toast?.Close();
    }

    private void ShowFillToast(Screen? screen, bool totpCopied)
    {
        if (IsShuttingDown || !_controller.IsUnlocked) return;

        CloseToast();
        var toast = new AutoTypeToastWindow(screen, totpCopied);
        _activeToast = toast;
        toast.Closed += (_, _) =>
        {
            if (_activeToast == toast)
                _activeToast = null;
        };
        toast.Show();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _controller.QuickAccessRequested -= ShowOrActivate;
        CloseActivePanel();
        CloseToast();
    }
}
