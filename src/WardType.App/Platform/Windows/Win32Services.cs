using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;

namespace WardType.App.Platform.Windows;

/// <summary>
/// Hosts a lightweight Win32 window subclass on the Avalonia main window HWND to receive:
/// - WM_HOTKEY (global shortcut trigger, live re-registration with automatic rollback on conflict)
/// - WM_WTSSESSION_CHANGE &amp; WM_POWERBROADCAST (auto-lock vault on Windows lock screen, user switch, or sleep)
/// </summary>
public sealed class Win32HotkeyAndSessionService : IGlobalHotkeyPlatform, ISessionLockMonitor
{
    private const int HotkeyId = 0x5654; // 'VT'
    private const uint MOD_NOREPEAT = 0x4000;
    private const int GWLP_WNDPROC = -4;

    private const uint WM_HOTKEY = 0x0312;
    private const uint WM_WTSSESSION_CHANGE = 0x02B1;
    private const uint WM_POWERBROADCAST = 0x0218;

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

    public void AttachToWindow(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == nint.Zero || _hwnd == hwnd)
            return;

        DetachWindow();
        _hwnd = hwnd;
        _wndProcDelegate = CustomWndProc;
        nint fnPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
        _originalWndProc = SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, fnPtr);
    }

    public void Start()
    {
        if (!OperatingSystem.IsWindows() || _hwnd == nint.Zero || _wtsRegistered)
            return;
        _wtsRegistered = WTSRegisterSessionNotification(_hwnd, 0);
    }

    public bool TryRegister(HotkeyModifiers modifiers, uint virtualKey)
    {
        if (!OperatingSystem.IsWindows() || _hwnd == nint.Zero)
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
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            HotkeyPressed?.Invoke();
            return nint.Zero;
        }

        if (msg == WM_WTSSESSION_CHANGE)
        {
            int code = wParam.ToInt32();
            // 7 = WTS_SESSION_LOCK, 2 = WTS_CONSOLE_DISCONNECT, 4 = WTS_REMOTE_DISCONNECT, 6 = WTS_SESSION_LOGOFF
            if (code is 7 or 2 or 4 or 6)
            {
                SessionLockedOrSuspended?.Invoke();
            }
        }
        else if (msg == WM_POWERBROADCAST && wParam.ToInt32() == 4) // PBT_APMSUSPEND
        {
            SessionLockedOrSuspended?.Invoke();
        }

        return _originalWndProc != nint.Zero
            ? CallWindowProcW(_originalWndProc, hWnd, msg, wParam, lParam)
            : nint.Zero;
    }

    private void DetachWindow()
    {
        if (_hwnd == nint.Zero) return;

        Unregister();
        if (_wtsRegistered)
        {
            WTSUnRegisterSessionNotification(_hwnd);
            _wtsRegistered = false;
        }

        if (_originalWndProc != nint.Zero)
        {
            SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, _originalWndProc);
            _originalWndProc = nint.Zero;
        }

        _hwnd = nint.Zero;
        _wndProcDelegate = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachWindow();
    }

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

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
        var psi = new ProcessStartInfo(psExe, $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.Environment["WARDTYPE_CORE_SIGNATURE_PATH"] = executablePath;
        psi.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");

        using var proc = Process.Start(psi)
            ?? throw new CoreException("无法启动 Windows 数字签名校验进程。");

        var sw = Stopwatch.StartNew();
        while (!proc.WaitForExit(150))
        {
            if (!token.IsCancellationRequested && sw.Elapsed < TimeSpan.FromSeconds(35))
                continue;

            try { proc.Kill(entireProcessTree: true); } catch { }
            token.ThrowIfCancellationRequested();
            throw new CoreException("验证 Bitwarden 数字签名超时，核心未安装。");
        }

        token.ThrowIfCancellationRequested();
        switch (proc.ExitCode)
        {
            case 0: return;
            case 2: throw new CoreException(I18n.S("Windows 未能验证 bw.exe 的 Authenticode 数字签名，核心已拒绝安装。", "Windows could not verify the Authenticode signature of bw.exe; installation refused."));
            case 3: throw new CoreException(I18n.S("bw.exe 的证书发布者与 Bitwarden Inc. 不符，核心已拒绝安装。", "bw.exe certificate publisher does not match Bitwarden Inc.; installation refused."));
            default: throw new CoreException(I18n.S("执行 Windows 数字签名检查失败，核心未安装。", "Windows Authenticode signature check failed; CLI was not installed."));
        }
    }
}

public sealed class WindowsHelloConsentProvider : IBiometricConsentProvider
{
    public bool IsSupported => OperatingSystem.IsWindows();

    private const string CheckScript = @"
$ErrorActionPreference = 'Stop'
try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $null = [Windows.Security.Credentials.UI.UserConsentVerifier, Windows.Security.Credentials.UI, ContentType=WindowsRuntime]
    $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
    $op = [Windows.Security.Credentials.UI.UserConsentVerifier]::CheckAvailabilityAsync()
    $task = $asTask.MakeGenericMethod([Windows.Security.Credentials.UI.UserConsentVerifierAvailability]).Invoke($null, @($op))
    $res = $task.GetAwaiter().GetResult()
    if ($res.ToString() -eq 'Available') { exit 0 } else { exit 2 }
} catch { exit 3 }";

    private const string PromptScript = @"
$ErrorActionPreference = 'Stop'
try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $null = [Windows.Security.Credentials.UI.UserConsentVerifier, Windows.Security.Credentials.UI, ContentType=WindowsRuntime]
    $asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
    $msg = $env:WARDTYPE_HELLO_PROMPT
    $op = [Windows.Security.Credentials.UI.UserConsentVerifier]::RequestVerificationAsync($msg)
    $task = $asTask.MakeGenericMethod([Windows.Security.Credentials.UI.UserConsentVerificationResult]).Invoke($null, @($op))
    $res = $task.GetAwaiter().GetResult()
    if ($res.ToString() -eq 'Verified') { exit 0 } else { exit 2 }
} catch { exit 3 }";

    public async Task<bool> CheckAvailabilityAsync(CancellationToken token)
    {
        if (!IsSupported) return false;
        int code = await RunPowerShellAsync(CheckScript, null, TimeSpan.FromSeconds(10), token);
        return code == 0;
    }

    public async Task<bool> RequestConsentAsync(string promptMessage, CancellationToken token)
    {
        if (!IsSupported) return false;
        int code = await RunPowerShellAsync(PromptScript, promptMessage, TimeSpan.FromSeconds(60), token);
        return code == 0;
    }

    private static async Task<int> RunPowerShellAsync(string script, string? prompt, TimeSpan timeout, CancellationToken token)
    {
        string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        if (!File.Exists(psExe)) return -1;

        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo(psExe, $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (prompt != null)
            psi.Environment["WARDTYPE_HELLO_PROMPT"] = prompt;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(timeout);

        using var proc = Process.Start(psi);
        if (proc == null) return -1;

        using var reg = cts.Token.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } });
        try
        {
            await proc.WaitForExitAsync(cts.Token);
            return proc.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}
