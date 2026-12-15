using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WardType.App.Services;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;

namespace WardType.App.Platform.Windows;

/// <summary>
/// Owns a dedicated hidden top-level host window that receives:
/// - WM_HOTKEY (global shortcut trigger, live re-registration with automatic rollback on conflict)
/// - WM_WTSSESSION_CHANGE &amp; WM_POWERBROADCAST (auto-lock vault on Windows lock screen, user switch, or sleep)
/// The window is never shown, keeps no taskbar entry and never activates, so hotkeys and session
/// locking no longer depend on the visible main window existing (or being subclassed).
/// </summary>
public sealed class Win32HotkeyAndSessionService : IGlobalHotkeyPlatform, ISessionLockMonitor
{
    private const int HotkeyId = 0x5654; // 'VT'
    private const uint MOD_NOREPEAT = 0x4000;
    private const int GWLP_WNDPROC = -4;

    private const uint WM_HOTKEY = 0x0312;
    private const uint WM_WTSSESSION_CHANGE = 0x02B1;
    private const uint WM_POWERBROADCAST = 0x0218;

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;

    private nint _hwnd;
    private nint _originalWndProc;
    private WndProcDelegate? _wndProcDelegate; // Keep rooted to prevent GC collection!
    private bool _hotkeyRegistered;
    private bool _wtsRegistered;
    private HotkeyModifiers _currentModifiers;
    private uint _currentVk;
    private bool _disposed;

    public event Action? HotkeyPressed;
    public event Action? SessionLockedOrSuspended;

    public bool IsRegistered => _hotkeyRegistered;

    /// <summary>The dedicated host window handle (0 until <see cref="Start"/> or a registration attempt).</summary>
    internal nint HostWindowHandle => _hwnd;

    /// <summary>
    /// Creates the hidden host window on first use and registers session notifications. Idempotent,
    /// so it can be called before the main window exists.
    /// </summary>
    public void Start()
    {
        if (!OperatingSystem.IsWindows()) return;
        EnsureHostWindow();
        if (_hwnd == nint.Zero || _wtsRegistered) return;
        _wtsRegistered = WTSRegisterSessionNotification(_hwnd, 0);
    }

    /// <summary>
    /// A hidden, top-level window is required: <c>HWND_MESSAGE</c> windows never receive the
    /// broadcast WM_WTSSESSION_CHANGE / WM_POWERBROADCAST notifications.
    /// </summary>
    private void EnsureHostWindow()
    {
        if (!OperatingSystem.IsWindows() || _hwnd != nint.Zero) return;

        nint host = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            "STATIC",
            "WardType.HotkeyHost",
            WS_POPUP,
            0, 0, 0, 0,
            nint.Zero,
            nint.Zero,
            GetModuleHandleW(nint.Zero),
            nint.Zero);
        if (host == nint.Zero) return;

        _hwnd = host;
        _wndProcDelegate = CustomWndProc;
        nint fnPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
        _originalWndProc = SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, fnPtr);
    }

    public bool TryRegister(HotkeyModifiers modifiers, uint virtualKey)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        EnsureHostWindow();
        if (_hwnd == nint.Zero)
            return false;

        if (modifiers == HotkeyModifiers.None || virtualKey == 0)
            return false;

        var previousMods = _currentModifiers;
        uint previousVk = _currentVk;
        bool hadPrevious = _hotkeyRegistered;

        if (_hotkeyRegistered)
        {
            UnregisterHotKey(_hwnd, HotkeyId);
            _hotkeyRegistered = false;
        }

        if (RegisterHotKey(_hwnd, HotkeyId, (uint)modifiers | MOD_NOREPEAT, virtualKey))
        {
            _hotkeyRegistered = true;
            _currentModifiers = modifiers;
            _currentVk = virtualKey;
            return true;
        }

        // Rollback to previous working hotkey if the new combination is occupied!
        if (hadPrevious && previousMods != HotkeyModifiers.None && previousVk != 0)
        {
            if (RegisterHotKey(_hwnd, HotkeyId, (uint)previousMods | MOD_NOREPEAT, previousVk))
            {
                _hotkeyRegistered = true;
                _currentModifiers = previousMods;
                _currentVk = previousVk;
            }
        }

        return false;
    }

    public void Unregister()
    {
        if (!OperatingSystem.IsWindows() || _hwnd == nint.Zero || !_hotkeyRegistered)
            return;

        UnregisterHotKey(_hwnd, HotkeyId);
        _hotkeyRegistered = false;
    }

    private nint CustomWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (msg == WM_HOTKEY && wParam.ToInt64() == HotkeyId)
            {
                HotkeyPressed?.Invoke();
                return nint.Zero;
            }

            if (msg == WM_WTSSESSION_CHANGE)
            {
                long code = wParam.ToInt64();
                // 7 = WTS_SESSION_LOCK, 2 = WTS_CONSOLE_DISCONNECT, 4 = WTS_REMOTE_DISCONNECT, 6 = WTS_SESSION_LOGOFF
                if (code is 7 or 2 or 4 or 6)
                {
                    SessionLockedOrSuspended?.Invoke();
                }
            }
            else if (msg == WM_POWERBROADCAST && wParam.ToInt64() == 4) // PBT_APMSUSPEND
            {
                SessionLockedOrSuspended?.Invoke();
            }
        }
        catch (Exception ex)
        {
            // Never propagate managed exceptions across a native Win32 callback boundary.
            DiagnosticsLog.Default.Error("win32-wndproc", ex);
        }

        return _originalWndProc != nint.Zero
            ? CallWindowProcW(_originalWndProc, hWnd, msg, wParam, lParam)
            : nint.Zero;
    }

    private void DestroyHostWindow()
    {
        if (_hwnd == nint.Zero) return;

        Unregister();
        if (_wtsRegistered)
        {
            WTSUnRegisterSessionNotification(_hwnd);
            _wtsRegistered = false;
        }

        nint host = _hwnd;
        nint originalWndProc = _originalWndProc;
        _hwnd = nint.Zero;
        _originalWndProc = nint.Zero;
        if (originalWndProc != nint.Zero)
            SetWindowLongPtrW(host, GWLP_WNDPROC, originalWndProc);
        DestroyWindow(host);
        // Clear the delegate reference only after DestroyWindow returns so synchronous teardown messages stay rooted.
        _wndProcDelegate = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DestroyHostWindow();
    }

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int width, int height, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW")] private static extern nint GetModuleHandleW(nint lpModuleName);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hWnd, int id);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] private static extern nint CallWindowProcW(nint lpPrevWndFunc, nint hWnd, uint Msg, nint wParam, nint lParam);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(nint hWnd, uint dwFlags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(nint hWnd);
}

public sealed class Win32AuthenticodeVerifier : ICoreSignatureVerifier
{
    private const string VerifyScript = @"
$ErrorActionPreference = 'Stop'
try {
    $signature = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $env:WARDTYPE_CORE_SIGNATURE_PATH
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate) { exit 2 }
    $publisher = $signature.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    if ($publisher -notin @('Bitwarden Inc.', 'Bitwarden Inc', 'Bitwarden, Inc.')) { exit 3 }
    exit 0
} catch { exit 4 }";

    public void VerifyPublisher(string executablePath, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return;
        token.ThrowIfCancellationRequested();

        string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(VerifyScript));
        var psi = new ProcessStartInfo(psExe, $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.Environment["WARDTYPE_CORE_SIGNATURE_PATH"] = executablePath;
        psi.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");

        using var proc = Process.Start(psi)
            ?? throw new CoreException(I18n.Get("windows.could_not_start_signature_check_process"));

        var sw = Stopwatch.StartNew();
        while (!proc.WaitForExit(150))
        {
            if (!token.IsCancellationRequested && sw.Elapsed < TimeSpan.FromSeconds(35))
                continue;

            try { proc.Kill(entireProcessTree: true); } catch { }
            token.ThrowIfCancellationRequested();
            throw new CoreException(I18n.Get("windows.signature_check_timed_out_core_not_installed"));
        }

        token.ThrowIfCancellationRequested();
        switch (proc.ExitCode)
        {
            case 0: return;
            case 2: throw new CoreException(I18n.Get("windows.windows_could_not_verify_authenticode_signature_bw_exe"));
            case 3: throw new CoreException(I18n.Get("windows.bw_exe_certificate_publisher_does_not_match_bitwarden"));
            default: throw new CoreException(I18n.Get("windows.cli_signing_verification_failed"));
        }
    }
}
