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
            _ = MacOsInterop.UnregisterEventHotKey(_hotKeyRef);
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
                _ = MacOsInterop.RemoveEventHandler(_eventHandlerRef);
                _eventHandlerRef = nint.Zero;
            }
        }

        _handlerCallback = null;
    }
}

/// <summary>
/// Verifies downloaded Bitwarden CLI binaries on macOS using Apple's <c>/usr/bin/codesign</c>.
/// </summary>
public sealed class MacOsCodeSignVerifier : ICoreSignatureVerifier
{
    public const string BitwardenTeamIdentifier = "LTZ2PFU5D6";
    private const string BitwardenDesignatedRequirement =
        "anchor apple generic and certificate leaf[subject.OU] = \"" + BitwardenTeamIdentifier + "\"";

    public void VerifyPublisher(string executablePath, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS()) return;
        token.ThrowIfCancellationRequested();

        RunCodesign(
            new[] { "--verify", "--deep", "--strict", "-R=" + BitwardenDesignatedRequirement, executablePath },
            token,
            out int verifyExit,
            out _);
        if (verifyExit != 0)
        {
            throw new CoreException(I18n.Get("macos.cli_signing_verification_failed"));
        }

        RunCodesign(new[] { "-dvv", executablePath }, token, out int infoExit, out string infoErr);
        if (infoExit != 0 || !HasValidBitwardenAuthority(infoErr, requireTeamIdentifier: true))
        {
            throw new CoreException(I18n.Get("macos.bw_macos_code_signing_authority_does_not_match"));
        }
    }

    /// <summary>
    /// Parses <c>codesign -dvv</c> output and verifies the leaf signing authority and Team ID belong to Bitwarden Inc.
    /// </summary>
    public static bool HasValidBitwardenAuthority(string codesignOutput, bool requireTeamIdentifier = false)
    {
        if (string.IsNullOrWhiteSpace(codesignOutput))
            return false;

        bool validLeafAuthority = false;
        bool sawLeafAuthority = false;
        bool sawTeamId = false;
        bool validTeamId = false;

        foreach (string rawLine in codesignOutput.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!sawLeafAuthority && line.StartsWith("Authority=", StringComparison.Ordinal))
            {
                sawLeafAuthority = true;
                string authority = line.Substring("Authority=".Length).Trim();
                // Inspect only the first (leaf) Authority= entry so intermediate/root CAs cannot spoof it.
                validLeafAuthority =
                    string.Equals(authority, $"Developer ID Application: Bitwarden Inc. ({BitwardenTeamIdentifier})", StringComparison.Ordinal) ||
                    string.Equals(authority, $"Developer ID Application: Bitwarden, Inc. ({BitwardenTeamIdentifier})", StringComparison.Ordinal);
                continue;
            }

            if (line.StartsWith("TeamIdentifier=", StringComparison.Ordinal))
            {
                sawTeamId = true;
                string teamId = line.Substring("TeamIdentifier=".Length).Trim();
                validTeamId = string.Equals(teamId, BitwardenTeamIdentifier, StringComparison.Ordinal);
            }
        }

        if (!validLeafAuthority)
            return false;
        if (requireTeamIdentifier)
            return validTeamId;
        return !sawTeamId || validTeamId;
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
            ?? throw new CoreException(I18n.Get("macos.unable_launch_macos_codesign_verifier"));

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(token);
        var stderrTask = proc.StandardError.ReadToEndAsync(token);

        var sw = Stopwatch.StartNew();
        while (!proc.WaitForExit(100))
        {
            if (!token.IsCancellationRequested && sw.Elapsed < TimeSpan.FromSeconds(25))
                continue;

            try { proc.Kill(entireProcessTree: true); } catch { }
            token.ThrowIfCancellationRequested();
            throw new CoreException(I18n.Get("macos.macos_bitwarden_signature_check_timed_out_cli_not"));
        }

        token.ThrowIfCancellationRequested();
        exitCode = proc.ExitCode;
        combinedOutput = stdoutTask.GetAwaiter().GetResult() + "\n" + stderrTask.GetAwaiter().GetResult();
    }
}
