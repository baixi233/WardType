using WardType.Core.AutoType;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;

namespace WardType.App.Platform.MacOS;

/// <summary>
/// Native macOS Auto-Type keystroke injector built on CoreGraphics <c>CGEvent</c>:
/// - Verifies macOS Accessibility permission (<c>AXIsProcessTrusted</c>) before typing.
/// - Waits cleanly for global hotkey modifier keys (Ctrl/Option/Shift/Command) and Return to release.
/// - Re-verifies the frontmost target application PID before every step and every character.
/// - Live physical user-interruption abort guard: aborts immediately on Esc, Delete/Backspace,
///   mouse click, or physical modifier key press.
/// - Injects arbitrary Unicode characters via <c>CGEventKeyboardSetUnicodeString</c> with pacing.
/// </summary>
public sealed class MacOsAutoTypeInjector : IAutoTypeInjector
{
    private const ulong AnyModifierMask =
        MacOsInterop.kCGEventFlagMaskShift |
        MacOsInterop.kCGEventFlagMaskControl |
        MacOsInterop.kCGEventFlagMaskAlternate |
        MacOsInterop.kCGEventFlagMaskCommand;

    public async Task ExecuteAsync(
        CapturedWindowTarget target,
        IReadOnlyList<AutoTypeStep> steps,
        AutoTypeExecutionOptions options,
        CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS())
            throw new AutoTypeException(I18n.Get("auto_type.native_input_unavailable"));

        if (!MacOsWindowPlatform.IsAccessibilityTrusted(promptIfMissing: true))
        {
            throw new AutoTypeException(I18n.Get("macos.auto_type.permission_required"));
        }

        if (MacOsWindowPlatform.IsSecureInputActive())
        {
            throw new AutoTypeException(I18n.Get("permissions.macos_secure_event_input_active_e_g_system"));
        }

        // 1. Wait up to 650ms for user to release hotkey modifiers and Return
        for (int i = 0; i < 32; i++)
        {
            token.ThrowIfCancellationRequested();
            VerifyFrontmostTarget(target);
            if (!AreModifiersDown() && !IsConfirmKeyDown())
                break;
            await Task.Delay(20, token);
        }

        if (AreModifiersDown())
        {
            throw new AutoTypeException(I18n.Get("macos.modifier_keys_ctrl_option_shift_cmd_are_still"));
        }

        if (IsConfirmKeyDown())
            throw new AutoTypeException(I18n.Get("auto_type.aborted_on_keyboard_input"));

        nint eventSource = MacOsInterop.CGEventSourceCreate(MacOsInterop.kCGEventSourceStatePrivate);
        try
        {
            foreach (var step in steps)
            {
                token.ThrowIfCancellationRequested();
                GuardUserInterruption(options.AbortOnUserInput);
                VerifyFrontmostTarget(target);

                switch (step)
                {
                    case TextAutoTypeStep textStep:
                        await TypeTextPacedAsync(eventSource, target, textStep.Value, options, token);
                        break;

                    case KeyAutoTypeStep keyStep:
                        SendSpecialKey(eventSource, target, keyStep.Key, options.AbortOnUserInput, token);
                        if (keyStep.Key is SpecialKey.Tab or SpecialKey.ShiftTab)
                        {
                            await WaitDelayWithGuardAsync(target, options.TabDelayMs, options.AbortOnUserInput, token);
                        }
                        break;

                    case DelayAutoTypeStep delayStep:
                        await WaitDelayWithGuardAsync(target, delayStep.Milliseconds, options.AbortOnUserInput, token);
                        break;
                }
            }
        }
        finally
        {
            if (eventSource != nint.Zero)
                MacOsInterop.CFRelease(eventSource);
        }
    }

    private static async Task TypeTextPacedAsync(
        nint eventSource,
        CapturedWindowTarget target,
        string text,
        AutoTypeExecutionOptions options,
        CancellationToken token)
    {
        int interval = Math.Clamp(options.KeyPressIntervalMs, 0, 50);
        ushort[] singleBuf = new ushort[1];
        ushort[] pairBuf = new ushort[2];

        try
        {
            for (int i = 0; i < text.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                GuardUserInterruption(options.AbortOnUserInput);
                VerifyFrontmostTarget(target);

                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    pairBuf[0] = text[i];
                    pairBuf[1] = text[i + 1];
                    PostUnicodeKey(eventSource, pairBuf);
                    i++;
                }
                else
                {
                    singleBuf[0] = text[i];
                    PostUnicodeKey(eventSource, singleBuf);
                }

                if (interval > 0 && i + 1 < text.Length)
                {
                    await Task.Delay(interval, token);
                }
            }
        }
        finally
        {
            Array.Clear(singleBuf, 0, singleBuf.Length);
            Array.Clear(pairBuf, 0, pairBuf.Length);
        }
    }

    private static void PostUnicodeKey(nint eventSource, ushort[] utf16Units)
    {
        nint keyDown = MacOsInterop.CGEventCreateKeyboardEvent(eventSource, 0, keyDown: true);
        nint keyUp = MacOsInterop.CGEventCreateKeyboardEvent(eventSource, 0, keyDown: false);
        try
        {
            if (keyDown == nint.Zero || keyUp == nint.Zero)
                throw new AutoTypeException(I18n.Get("macos.auto_type.keyboard_event_allocation_failed"));

            MacOsInterop.CGEventSetFlags(keyDown, 0);
            MacOsInterop.CGEventKeyboardSetUnicodeString(keyDown, (nuint)utf16Units.Length, utf16Units);
            MacOsInterop.CGEventPost(MacOsInterop.kCGHIDEventTap, keyDown);

            MacOsInterop.CGEventSetFlags(keyUp, 0);
            MacOsInterop.CGEventKeyboardSetUnicodeString(keyUp, (nuint)utf16Units.Length, utf16Units);
            MacOsInterop.CGEventPost(MacOsInterop.kCGHIDEventTap, keyUp);
        }
        finally
        {
            if (keyDown != nint.Zero) MacOsInterop.CFRelease(keyDown);
            if (keyUp != nint.Zero) MacOsInterop.CFRelease(keyUp);
        }
    }

    private static void SendSpecialKey(
        nint eventSource,
        CapturedWindowTarget target,
        SpecialKey specialKey,
        bool abortOnUserInput,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        GuardUserInterruption(abortOnUserInput, allowShift: specialKey == SpecialKey.ShiftTab);
        VerifyFrontmostTarget(target);

        (ushort keyCode, ulong flags) = specialKey switch
        {
            SpecialKey.Tab => (MacKeyCodeMapper.KeyTab, 0UL),
            SpecialKey.ShiftTab => (MacKeyCodeMapper.KeyTab, MacOsInterop.kCGEventFlagMaskShift),
            SpecialKey.Enter => (MacKeyCodeMapper.KeyReturn, 0UL),
            _ => ((ushort)0xFFFF, 0UL)
        };

        if (keyCode == 0xFFFF) return;

        nint keyDown = MacOsInterop.CGEventCreateKeyboardEvent(eventSource, keyCode, keyDown: true);
        nint keyUp = MacOsInterop.CGEventCreateKeyboardEvent(eventSource, keyCode, keyDown: false);
        try
        {
            if (keyDown == nint.Zero || keyUp == nint.Zero)
                throw new AutoTypeException(I18n.Get("macos.auto_type.special_key_post_failed"));

            MacOsInterop.CGEventSetFlags(keyDown, flags);
            MacOsInterop.CGEventPost(MacOsInterop.kCGHIDEventTap, keyDown);

            MacOsInterop.CGEventSetFlags(keyUp, flags);
            MacOsInterop.CGEventPost(MacOsInterop.kCGHIDEventTap, keyUp);
        }
        finally
        {
            if (keyDown != nint.Zero) MacOsInterop.CFRelease(keyDown);
            if (keyUp != nint.Zero) MacOsInterop.CFRelease(keyUp);
        }
    }

    private static async Task WaitDelayWithGuardAsync(
        CapturedWindowTarget target,
        int totalDelayMs,
        bool abortOnUserInput,
        CancellationToken token)
    {
        int elapsed = 0;
        while (elapsed < totalDelayMs)
        {
            int step = Math.Min(20, totalDelayMs - elapsed);
            await Task.Delay(step, token);
            GuardUserInterruption(abortOnUserInput);
            VerifyFrontmostTarget(target);
            elapsed += step;
        }
    }

    private static void VerifyFrontmostTarget(CapturedWindowTarget target)
    {
        if (!MacOsWindowPlatform.IsCapturedWindowFrontmost(target))
        {
            throw new AutoTypeException(I18n.Get("auto_type.aborted_on_focus_loss"));
        }
    }

    private static void GuardUserInterruption(bool enabled, bool allowShift = false)
    {
        if (!enabled) return;

        if (IsKeyDown(MacKeyCodeMapper.KeyEscape))
            throw new AutoTypeException(I18n.Get("macos.auto_type.esc_pressed_autofill_aborted"));

        if (MacOsInterop.CGEventSourceButtonState(MacOsInterop.kCGEventSourceStateHIDSystemState, MacOsInterop.kCGMouseButtonLeft) ||
            MacOsInterop.CGEventSourceButtonState(MacOsInterop.kCGEventSourceStateHIDSystemState, MacOsInterop.kCGMouseButtonRight) ||
            MacOsInterop.CGEventSourceButtonState(MacOsInterop.kCGEventSourceStateHIDSystemState, MacOsInterop.kCGMouseButtonCenter))
        {
            throw new AutoTypeException(I18n.Get("macos.auto_type.mouse_click_detected_autofill_aborted_safely"));
        }

        ulong flags = MacOsInterop.CGEventSourceFlagsState(MacOsInterop.kCGEventSourceStateHIDSystemState);
        ulong forbiddenMods = allowShift
            ? (AnyModifierMask & ~MacOsInterop.kCGEventFlagMaskShift)
            : AnyModifierMask;

        if ((flags & forbiddenMods) != 0 || IsKeyDown(MacKeyCodeMapper.KeyDelete))
        {
            throw new AutoTypeException(I18n.Get("auto_type.aborted_on_keyboard_input"));
        }
    }

    private static bool AreModifiersDown() =>
        (MacOsInterop.CGEventSourceFlagsState(MacOsInterop.kCGEventSourceStateHIDSystemState) & AnyModifierMask) != 0;

    private static bool IsKeyDown(ushort macKeyCode) =>
        MacOsInterop.CGEventSourceKeyState(MacOsInterop.kCGEventSourceStateHIDSystemState, macKeyCode);

    private static bool IsConfirmKeyDown() =>
        IsKeyDown(MacKeyCodeMapper.KeyReturn) || IsKeyDown(MacKeyCodeMapper.KeyKeypadEnter);
}
