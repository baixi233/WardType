using WardType.App.Platform.MacOS;
using WardType.App.Platform.Windows;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Platform;
using WardType.Core.Rules;

namespace WardType.App.Platform;

/// <summary>
/// Dependency container wiring OS-specific platform services (Win32 on Windows, Cocoa/AX/CGEvent/Carbon on macOS,
/// extensible fallback on Linux).
/// </summary>
public sealed class PlatformServices : IDisposable
{
    public required IWindowPlatform WindowPlatform { get; init; }
    public required IAutoTypeInjector AutoTypeInjector { get; init; }
    public required IGlobalHotkeyPlatform HotkeyService { get; init; }
    public required ISessionLockMonitor SessionMonitor { get; init; }
    public required ICoreSignatureVerifier? SignatureVerifier { get; init; }
    public Action<nint>? BindMainWindowHandle { get; init; }
    internal Func<bool>? CheckAccessibilityTrust { get; init; }
    internal Func<bool>? OpenAccessibilitySettings { get; init; }

    public static PlatformServices CreateDefault()
    {
        if (OperatingSystem.IsWindows())
        {
            var winHook = new Win32HotkeyAndSessionService();
            return new PlatformServices
            {
                WindowPlatform = new Win32WindowPlatform(),
                AutoTypeInjector = new Win32AutoTypeInjector(),
                HotkeyService = winHook,
                SessionMonitor = winHook,
                SignatureVerifier = new Win32AuthenticodeVerifier(),
                // Hotkeys and session/power notifications live on the service's own hidden host
                // window, so this only makes sure it exists; a main window handle is not needed.
                BindMainWindowHandle = _ => winHook.Start()
            };
        }

        if (OperatingSystem.IsMacOS())
        {
            var macHook = new MacOsHotkeyAndSessionService();
            return new PlatformServices
            {
                WindowPlatform = new MacOsWindowPlatform(),
                AutoTypeInjector = new MacOsAutoTypeInjector(),
                HotkeyService = macHook,
                SessionMonitor = macHook,
                SignatureVerifier = new MacOsCodeSignVerifier(),
                BindMainWindowHandle = _ => macHook.Start(),
                CheckAccessibilityTrust = () => MacOsWindowPlatform.IsAccessibilityTrusted(),
                OpenAccessibilitySettings = MacOsWindowPlatform.OpenAccessibilitySettings
            };
        }

        // Cross-platform fallback shell for Linux (Phase 3 integration hooks)
        var noopHook = new NoOpHotkeyAndSessionService();
        return new PlatformServices
        {
            WindowPlatform = new FallbackWindowPlatform(),
            AutoTypeInjector = new FallbackAutoTypeInjector(),
            HotkeyService = noopHook,
            SessionMonitor = noopHook,
            SignatureVerifier = null
        };
    }

    public void Dispose()
    {
        HotkeyService.Dispose();
        SessionMonitor.Dispose();
    }

    private sealed class FallbackWindowPlatform : IWindowPlatform
    {
        public DesktopPlatform Platform => DesktopPlatformExtensions.Current;
        public CapturedWindowTarget? CaptureForegroundTarget(ISet<nint>? ignoredWindows = null) => null;
        public InspectedWindowInfo? InspectWindowAtCursor(ISet<nint>? ignoredWindows = null) => null;
        public IReadOnlyList<InspectedWindowInfo> ListVisibleWindows(bool readTitles, CancellationToken token) => [];
        public ValueTask<bool> RestoreTargetWindowAsync(CapturedWindowTarget target, nint? pickerWindowHandle, CancellationToken token) =>
            ValueTask.FromResult(false);
    }

    private sealed class FallbackAutoTypeInjector : IAutoTypeInjector
    {
        public Task ExecuteAsync(CapturedWindowTarget target, IReadOnlyList<AutoTypeStep> steps, AutoTypeExecutionOptions options, CancellationToken token) =>
            Task.FromException(new WardType.Core.Models.AutoTypeException(I18n.Get("auto_type.desktop_input_not_enabled_use_clipboard")));
    }

    private sealed class NoOpHotkeyAndSessionService : IGlobalHotkeyPlatform, ISessionLockMonitor
    {
        public event Action? HotkeyPressed { add { } remove { } }
        public event Action? SessionLockedOrSuspended { add { } remove { } }
        public bool IsRegistered => false;
        public bool TryRegister(HotkeyModifiers modifiers, uint virtualKey) => false;
        public void Unregister() { }
        public void Start() { }
        public void Dispose() { }
    }
}
