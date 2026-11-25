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
            throw new AutoTypeException(I18n.S("当前平台暂未启用原生键盘输入注入。", "Native keyboard injection is not enabled on this platform."));

        if (!MacOsWindowPlatform.IsAccessibilityTrusted(promptIfMissing: true))
        {
            throw new AutoTypeException(I18n.S(
                "macOS 尚未授予 WardType「辅助功能」权限，无法模拟按键。请前往「系统设置 → 隐私与安全性 → 辅助功能」勾选 WardType，或暂时使用安全复制密码。",
                "macOS Accessibility permission is required to simulate keystrokes. Enable WardType in System Settings → Privacy & Security → Accessibility, or use ephemeral Copy Password."));
        }

        if (MacOsWindowPlatform.IsSecureInputActive())
        {
            throw new AutoTypeException(I18n.S(
                "检测到当前处于 macOS 安全输入模式（Secure Input，常见于系统密码框或开启安全键盘输入的终端），系统已屏蔽模拟按键，请使用安全复制粘贴。",
                "macOS Secure Event Input is active (e.g., system password prompt or Terminal Secure Keyboard Entry), which blocks simulated keystrokes. Use ephemeral Copy Password instead."));
        }

        // 1. Wait up to 650ms for user to release hotkey modifiers and Return
        for (int i = 0; i < 32; i++)
        {
            token.ThrowIfCancellationRequested();
            VerifyFrontmostTarget(target);
            if (!AreModifiersDown() && !IsKeyDown(MacKeyCodeMapper.KeyReturn))
                break;
            await Task.Delay(20, token);
        }

        if (AreModifiersDown())
        {
            throw new AutoTypeException(I18n.S(
                "检测到修饰键（Ctrl/Option/Shift/Cmd）仍处于按下状态，已安全中止填充。",
                "Modifier keys (Ctrl/Option/Shift/Cmd) are still held down; autofill aborted safely."));
        }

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
                throw new AutoTypeException(I18n.S("macOS 无法创建键盘输入事件，已停止填充。", "macOS failed to allocate a keyboard event; autofill stopped."));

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
                throw new AutoTypeException(I18n.S("macOS 无法发送功能键事件，已停止填充。", "macOS failed to post special key event; autofill stopped."));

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
        if (!MacOsWindowPlatform.IsFrontmostProcess(target.ProcessId))
        {
            throw new AutoTypeException(I18n.S(
                "目标窗口焦点已切换，已立即中止自动输入以保护密码。",
                "Target window lost focus; auto-type aborted immediately to protect credentials."));
        }
    }

    private static void GuardUserInterruption(bool enabled, bool allowShift = false)
    {
        if (!enabled) return;

        if (IsKeyDown(MacKeyCodeMapper.KeyEscape))
            throw new AutoTypeException(I18n.S("检测到按下 Esc，已中止填充。", "Esc pressed; autofill aborted."));

        if (MacOsInterop.CGEventSourceButtonState(MacOsInterop.kCGEventSourceStateHIDSystemState, MacOsInterop.kCGMouseButtonLeft) ||
            MacOsInterop.CGEventSourceButtonState(MacOsInterop.kCGEventSourceStateHIDSystemState, MacOsInterop.kCGMouseButtonRight) ||
            MacOsInterop.CGEventSourceButtonState(MacOsInterop.kCGEventSourceStateHIDSystemState, MacOsInterop.kCGMouseButtonCenter))
        {
            throw new AutoTypeException(I18n.S("检测到鼠标点击，已安全中止填充。", "Mouse click detected; autofill aborted safely."));
        }

        ulong flags = MacOsInterop.CGEventSourceFlagsState(MacOsInterop.kCGEventSourceStateHIDSystemState);
        ulong forbiddenMods = allowShift
            ? (AnyModifierMask & ~MacOsInterop.kCGEventFlagMaskShift)
            : AnyModifierMask;

        if ((flags & forbiddenMods) != 0 || IsKeyDown(MacKeyCodeMapper.KeyDelete))
        {
            throw new AutoTypeException(I18n.S("检测到物理按键干预，已安全中止填充。", "Physical keyboard input detected; autofill aborted safely."));
        }
    }

    private static bool AreModifiersDown() =>
        (MacOsInterop.CGEventSourceFlagsState(MacOsInterop.kCGEventSourceStateHIDSystemState) & AnyModifierMask) != 0;

    private static bool IsKeyDown(ushort macKeyCode) =>
        MacOsInterop.CGEventSourceKeyState(MacOsInterop.kCGEventSourceStateHIDSystemState, macKeyCode);
}
