using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Rules;

namespace WardType.Core.Platform;

/// <summary>
/// Immutable snapshot of the foreground application window and input focus captured at the moment
/// the user triggers the global Auto-Type shortcut.
/// </summary>
public sealed record CapturedWindowTarget
{
    public nint WindowHandle { get; init; }
    public nint FocusHandle { get; init; }
    public uint ThreadId { get; init; }
    public uint ProcessId { get; init; }
    public required WindowContext Context { get; init; }
    public byte[]? AppIconPng { get; init; }

    /// <summary>
    /// Visible bounds of the captured window in screen coordinates (physical pixels on Windows,
    /// points on macOS). Used to place the Quick Access panel on the same display as the target.
    /// </summary>
    public DesktopWindowBounds? Bounds { get; init; }

    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(Context.WindowTitle)
            ? Context.WindowTitle
            : (!string.IsNullOrWhiteSpace(Context.AppName) ? Context.AppName : Context.ExecutableName);

    public string DisplayApp =>
        !string.IsNullOrWhiteSpace(Context.ExecutableName)
            ? Context.ExecutableName
            : (!string.IsNullOrWhiteSpace(Context.BundleId) ? Context.BundleId : Context.AppName);
}

/// <summary>
/// Window metadata read from an arbitrary desktop window under the cursor during Drag-to-Detect probing
/// (does not require the target window to hold input focus).
/// </summary>
public sealed record InspectedWindowInfo
{
    public nint WindowHandle { get; init; }
    public uint ProcessId { get; init; }
    public required WindowContext Context { get; init; }
    public string? UnreadableFieldReason { get; init; }
    public DesktopWindowBounds? Bounds { get; init; }
}

/// <summary>
/// Screen coordinates with the origin at the primary display's top-left corner.
/// Windows uses physical pixels and macOS uses points.
/// </summary>
public readonly record struct DesktopWindowBounds(double X, double Y, double Width, double Height);

/// <summary>
/// Runtime timing and safety parameters governing keystroke simulation.
/// </summary>
public sealed record AutoTypeExecutionOptions(
    int TabDelayMs = 120,
    int KeyPressIntervalMs = 4,
    bool AbortOnUserInput = true,
    Action? OnTypingStarted = null);

/// <summary>
/// OS-specific window inspection, target capture, and foreground focus restoration contract.
/// </summary>
public interface IWindowPlatform
{
    DesktopPlatform Platform { get; }
    CapturedWindowTarget? CaptureForegroundTarget(ISet<nint>? ignoredWindows = null);
    InspectedWindowInfo? InspectWindowAtCursor(ISet<nint>? ignoredWindows = null);
    IReadOnlyList<InspectedWindowInfo> ListVisibleWindows(bool readTitles, CancellationToken token);
    ValueTask<bool> RestoreTargetWindowAsync(CapturedWindowTarget target, nint? pickerWindowHandle, CancellationToken token);
}

/// <summary>
/// OS-specific simulated keyboard input engine with focus verification and user-interruption guards.
/// </summary>
public interface IAutoTypeInjector
{
    Task ExecuteAsync(
        CapturedWindowTarget target,
        IReadOnlyList<AutoTypeStep> steps,
        AutoTypeExecutionOptions options,
        CancellationToken token);
}

/// <summary>
/// OS-specific system-wide hotkey registration service supporting live key rebinding and conflict rollback.
/// </summary>
public interface IGlobalHotkeyPlatform : IDisposable
{
    event Action? HotkeyPressed;
    bool IsRegistered { get; }
    bool TryRegister(HotkeyModifiers modifiers, uint virtualKey);
    void Unregister();
}

/// <summary>
/// Monitors OS session lock, user switch, and power suspend events to trigger immediate vault auto-locking.
/// </summary>
public interface ISessionLockMonitor : IDisposable
{
    event Action? SessionLockedOrSuspended;
    void Start();
}

/// <summary>
/// Verifies the OS digital code signature of downloaded Bitwarden CLI binaries (e.g. Windows Authenticode).
/// </summary>
public interface ICoreSignatureVerifier
{
    void VerifyPublisher(string executablePath, CancellationToken token);
}
