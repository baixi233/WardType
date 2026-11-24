using WardType.App.Platform.Windows;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Platform;
using WardType.Core.Rules;

namespace WardType.App.Platform;

/// <summary>
/// Dependency container wiring OS-specific platform services (Win32 on Windows, extensible stubs on macOS/Linux).
/// </summary>
public sealed class PlatformServices : IDisposable
{
    public required IWindowPlatform WindowPlatform { get; init; }
    public required IAutoTypeInjector AutoTypeInjector { get; init; }
    public required IGlobalHotkeyPlatform HotkeyService { get; init; }
    public required ISessionLockMonitor SessionMonitor { get; init; }
    public required ICoreSignatureVerifier? SignatureVerifier { get; init; }
    public required IBiometricConsentProvider BiometricConsent { get; init; }
    public Action<nint>? BindMainWindowHandle { get; init; }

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
                BiometricConsent = new WindowsHelloConsentProvider(),
                BindMainWindowHandle = hwnd =>
                {
                    winHook.AttachToWindow(hwnd);
                    winHook.Start();
                }
            };
        }

        // Cross-platform fallback shell for macOS / Linux (Phase 2/3 integration hooks)
        var noopHook = new NoOpHotkeyAndSessionService();
        return new PlatformServices
        {
            WindowPlatform = new FallbackWindowPlatform(),
            AutoTypeInjector = new FallbackAutoTypeInjector(),
            HotkeyService = noopHook,
            SessionMonitor = noopHook,
            SignatureVerifier = null,
            BiometricConsent = new NoOpBiometricConsentProvider()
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
        public bool RestoreTargetWindow(CapturedWindowTarget target, nint? pickerWindowHandle) => false;
    }

    private sealed class FallbackAutoTypeInjector : IAutoTypeInjector
    {
        public Task ExecuteAsync(CapturedWindowTarget target, IReadOnlyList<AutoTypeStep> steps, AutoTypeExecutionOptions options, CancellationToken token) =>
            Task.FromException(new WardType.Core.Models.AutoTypeException("当前桌面环境尚未启用键盘输入注入，可使用安全剪贴板复制。"));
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

    private sealed class NoOpBiometricConsentProvider : IBiometricConsentProvider
    {
        public bool IsSupported => false;
        public Task<bool> CheckAvailabilityAsync(CancellationToken token) => Task.FromResult(false);
        public Task<bool> RequestConsentAsync(string promptMessage, CancellationToken token) => Task.FromResult(false);
    }
}
