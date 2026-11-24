using System.Diagnostics;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;

namespace WardType.App.Platform.MacOS;

/// <summary>
/// Native macOS global shortcut &amp; session lock monitor:
/// - Registers system-wide shortcuts via Carbon HIToolbox (<c>RegisterEventHotKey</c>) on the Cocoa main event target
///   (works globally without requiring Input Monitoring permission and rolls back cleanly on key conflict).
/// - Monitors macOS screen lock (<c>CGSessionCopyCurrentDictionary</c> -> <c>CGSSessionScreenIsLocked</c>)
///   and system sleep/wake jumps to immediately auto-lock the vault.
/// </summary>
public sealed class MacOsHotkeyAndSessionService : IGlobalHotkeyPlatform, ISessionLockMonitor
{
    private const uint HotKeyIdValue = 1;

    private nint _eventHandlerRef;
    private nint _hotKeyRef;
    private MacOsInterop.EventHandlerProc? _handlerCallback; // Rooted to prevent GC collection!
    private HotkeyModifiers _currentModifiers;
    private uint _currentVk;
    private bool _hotkeyRegistered;

    private CancellationTokenSource? _monitorCts;
    private bool _disposed;

    public event Action? HotkeyPressed;
    public event Action? SessionLockedOrSuspended;

    public bool IsRegistered => _hotkeyRegistered;

    public void Start()
    {
        if (!OperatingSystem.IsMacOS() || _disposed || _monitorCts != null)
            return;

        EnsureEventHandlerInstalled();

        _monitorCts = new CancellationTokenSource();
        var token = _monitorCts.Token;
        _ = Task.Run(() => MonitorSessionLoopAsync(token), token);
    }

    public bool TryRegister(HotkeyModifiers modifiers, uint virtualKey)
    {
        if (!OperatingSystem.IsMacOS() || _disposed)
            return false;

        if (!MacKeyCodeMapper.TryMapHotkey(modifiers, virtualKey, out uint carbonMods, out ushort macKey))
            return false;

        if (!EnsureEventHandlerInstalled())
            return false;

        var previousMods = _currentModifiers;
        uint previousVk = _currentVk;
        bool hadPrevious = _hotkeyRegistered;

        UnregisterInternal();

        if (RegisterInternal(macKey, carbonMods))
        {
            _currentModifiers = modifiers;
            _currentVk = virtualKey;
            _hotkeyRegistered = true;
            return true;
        }

        // Rollback to previous working hotkey if the new combination is unavailable
        if (hadPrevious && MacKeyCodeMapper.TryMapHotkey(previousMods, previousVk, out uint prevCarbonMods, out ushort prevMacKey))
        {
            if (RegisterInternal(prevMacKey, prevCarbonMods))
            {
                _currentModifiers = previousMods;
                _currentVk = previousVk;
                _hotkeyRegistered = true;
            }
        }

        return false;
    }

    public void Unregister()
    {
        if (!OperatingSystem.IsMacOS()) return;
        UnregisterInternal();
    }

    private bool EnsureEventHandlerInstalled()
    {
        if (_eventHandlerRef != nint.Zero)
            return true;

        nint target = MacOsInterop.GetApplicationEventTarget();
        if (target == nint.Zero)
            return false;

        _handlerCallback = HandleCarbonHotKeyEvent;
        var spec = new MacOsInterop.EventTypeSpec
        {
            EventClass = MacOsInterop.kEventClassKeyboard,
            EventKind = MacOsInterop.kEventHotKeyPressed
        };

        int status = MacOsInterop.InstallEventHandler(
            target,
            _handlerCallback,
            1,
            ref spec,
            nint.Zero,
            out _eventHandlerRef);

        return status == 0 && _eventHandlerRef != nint.Zero;
    }

    private int HandleCarbonHotKeyEvent(nint nextHandler, nint theEvent, nint userData)
    {
        try
        {
            HotkeyPressed?.Invoke();
        }
        catch
        {
            // Never propagate managed exceptions across a native Carbon callback boundary.
        }
        return 0; // noErr
    }

    private bool RegisterInternal(ushort macKeyCode, uint carbonModifiers)
    {
        nint target = MacOsInterop.GetApplicationEventTarget();
        if (target == nint.Zero) return false;

        var hotKeyId = new MacOsInterop.EventHotKeyID
        {
            Signature = MacOsInterop.HotKeySignature,
            Id = HotKeyIdValue
        };

        int status = MacOsInterop.RegisterEventHotKey(
            macKeyCode,
            carbonModifiers,
            hotKeyId,
            target,
            0,
            out _hotKeyRef);

        if (status != 0)
        {
            _hotKeyRef = nint.Zero;
            return false;
        }

        return true;
    }

    private void UnregisterInternal()
    {
        if (_hotKeyRef != nint.Zero)
        {
            MacOsInterop.UnregisterEventHotKey(_hotKeyRef);
            _hotKeyRef = nint.Zero;
        }
        _hotkeyRegistered = false;
    }

    private async Task MonitorSessionLoopAsync(CancellationToken token)
    {
        bool wasLocked = IsScreenLocked();
        DateTimeOffset lastUtc = DateTimeOffset.UtcNow;

        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1500, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
                bool sleepJumpDetected = (nowUtc - lastUtc) > TimeSpan.FromSeconds(12);
                lastUtc = nowUtc;

                bool lockedNow = IsScreenLocked();
                if ((lockedNow && !wasLocked) || sleepJumpDetected)
                {
                    SessionLockedOrSuspended?.Invoke();
                }
                wasLocked = lockedNow;
            }
            catch
            {
                // Keep monitoring resilient across transient CoreGraphics calls.
            }
        }
    }

    private static bool IsScreenLocked()
    {
        nint dict = MacOsInterop.CGSessionCopyCurrentDictionary();
        if (dict == nint.Zero) return false;
        try
        {
            return MacOsInterop.TryReadCfBool(dict, "CGSSessionScreenIsLocked", out bool locked) && locked;
        }
        finally
        {
            MacOsInterop.CFRelease(dict);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _monitorCts?.Cancel();
            _monitorCts?.Dispose();
        }
        catch { }
        _monitorCts = null;

        if (OperatingSystem.IsMacOS())
        {
            UnregisterInternal();
            if (_eventHandlerRef != nint.Zero)
            {
                MacOsInterop.RemoveEventHandler(_eventHandlerRef);
                _eventHandlerRef = nint.Zero;
            }
        }

        _handlerCallback = null;
    }
}

/// <summary>
/// Verifies official Bitwarden CLI binaries on macOS using Apple's <c>/usr/bin/codesign</c>
/// when metadata/archives are fetched via a third-party HTTPS mirror.
/// </summary>
public sealed class MacOsCodeSignVerifier : ICoreSignatureVerifier
{
    public void VerifyPublisher(string executablePath, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS()) return;
        token.ThrowIfCancellationRequested();

        RunCodesign(new[] { "--verify", "--deep", "--strict", executablePath }, token, out int verifyExit, out string verifyErr);
        if (verifyExit != 0)
        {
            throw new CoreException(I18n.S(
                "macOS codesign 未能验证 bw 的代码签名，核心已拒绝安装。",
                "macOS codesign could not verify the signature of bw; installation refused."));
        }

        RunCodesign(new[] { "-dvv", executablePath }, token, out int infoExit, out string infoErr);
        if (infoExit != 0 || !HasValidBitwardenAuthority(infoErr))
        {
            throw new CoreException(I18n.S(
                "bw 的 macOS 代码签名发布者与 Bitwarden Inc. 不符，核心已拒绝安装。",
                "bw macOS code signing authority does not match Bitwarden Inc.; installation refused."));
        }
    }

    /// <summary>
    /// Parses <c>codesign -dvv</c> output and verifies the leaf signing authority belongs to Bitwarden Inc.
    /// </summary>
    public static bool HasValidBitwardenAuthority(string codesignOutput)
    {
        if (string.IsNullOrWhiteSpace(codesignOutput))
            return false;

        foreach (string rawLine in codesignOutput.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("Authority=", StringComparison.Ordinal))
                continue;

            string authority = line.Substring("Authority=".Length).Trim();
            if (authority.Contains("Bitwarden Inc", StringComparison.OrdinalIgnoreCase) ||
                authority.Contains("Bitwarden, Inc", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Only inspect the first (leaf) Authority= entry so intermediate/root CAs cannot spoof it
            return false;
        }

        return false;
    }

    private static void RunCodesign(string[] args, CancellationToken token, out int exitCode, out string combinedOutput)
    {
        var psi = new ProcessStartInfo("/usr/bin/codesign")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)
            ?? throw new CoreException(I18n.S("无法启动 macOS codesign 校验进程。", "Unable to launch macOS codesign verifier."));

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(token);
        var stderrTask = proc.StandardError.ReadToEndAsync(token);

        var sw = Stopwatch.StartNew();
        while (!proc.WaitForExit(100))
        {
            if (!token.IsCancellationRequested && sw.Elapsed < TimeSpan.FromSeconds(25))
                continue;

            try { proc.Kill(entireProcessTree: true); } catch { }
            token.ThrowIfCancellationRequested();
            throw new CoreException(I18n.S("验证 Bitwarden macOS 数字签名超时，核心未安装。", "macOS Bitwarden signature check timed out; CLI was not installed."));
        }

        token.ThrowIfCancellationRequested();
        exitCode = proc.ExitCode;
        combinedOutput = stdoutTask.GetAwaiter().GetResult() + "\n" + stderrTask.GetAwaiter().GetResult();
    }
}
