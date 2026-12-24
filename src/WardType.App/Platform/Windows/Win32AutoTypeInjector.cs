using System.Runtime.InteropServices;
using WardType.Core.AutoType;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;

namespace WardType.App.Platform.Windows;

/// <summary>
/// Windows keyboard input injector used by Auto-Type:
/// - Waits cleanly for global hotkey modifier keys (Ctrl/Alt/Shift/Win) to release before typing.
/// - Re-verifies foreground window &amp; focus handle before every step.
/// - Supports BOTH multi-HWND classic Win32 forms AND modern single-HWND surfaces (Electron/WPF/Qt/Avalonia) on Tab!
/// - Paced character injection (prevents dropped characters in Qt/Java/Remote Desktop/game launchers).
/// - Live user-interruption guard: aborts immediately if user presses Esc, holds modifiers, or clicks mouse mid-fill!
/// </summary>
public sealed class Win32AutoTypeInjector : IAutoTypeInjector, IAutoTypeStepIo
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    private const ushort VK_BACK = 0x08;
    private const ushort VK_TAB = 0x09;
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_SHIFT = 0x10;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_MENU = 0x12; // Alt
    private const ushort VK_ESCAPE = 0x1B;
    private const ushort VK_DELETE = 0x2E;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_RWIN = 0x5C;
    private const int VK_LBUTTON = 0x01;
    private const int VK_RBUTTON = 0x02;
    private const int VK_MBUTTON = 0x04;

    private static readonly int InputStructSize = Marshal.SizeOf<INPUT>();

    public async Task ExecuteAsync(
        CapturedWindowTarget target,
        IReadOnlyList<AutoTypeStep> steps,
        AutoTypeExecutionOptions options,
        CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            throw new AutoTypeException(I18n.Get("auto_type.native_input_unavailable"));

        if (target.Context.IsElevated)
        {
            throw new AutoTypeException(I18n.Get("windows.auto_type.elevated_target"));
        }

        // Step ordering, pacing and the interruption guard live in the shared runner.
        await PacedAutoTypeRunner.RunAsync(target, steps, options, this, token);
    }

    string IAutoTypeStepIo.ModifierStillDownMessage =>
        I18n.Get("windows.auto_type.modifier_keys_ctrl_alt_shift_win_are_still");

    bool IAutoTypeStepIo.AreHotkeyModifiersDown() => AreModifiersDown();

    bool IAutoTypeStepIo.IsConfirmKeyDown() => IsKeyDown(VK_RETURN);

    bool IAutoTypeStepIo.IsMouseButtonDown() => AreMouseButtonsDown();

    Task IAutoTypeStepIo.AfterHotkeyReleaseAsync(CapturedWindowTarget target, CancellationToken token)
    {
        if (IsKeyDown(VK_RETURN))
            throw new AutoTypeException(I18n.Get("auto_type.aborted_on_keyboard_input"));
        return Task.CompletedTask;
    }

    async Task IAutoTypeStepIo.TypeTextAsync(
        CapturedWindowTarget target,
        nint expectedFocus,
        string text,
        AutoTypeExecutionOptions options,
        CancellationToken token)
    {
        int interval = Math.Clamp(options.KeyPressIntervalMs, 0, 50);

        if (interval == 0 && text.Length <= 16)
        {
            var batch = new INPUT[text.Length * 2];
            try
            {
                int pos = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        batch[pos++] = CreateUnicodeInput(text[i], keyUp: false);
                        batch[pos++] = CreateUnicodeInput(text[i + 1], keyUp: false);
                        batch[pos++] = CreateUnicodeInput(text[i], keyUp: true);
                        batch[pos++] = CreateUnicodeInput(text[i + 1], keyUp: true);
                        i++;
                    }
                    else
                    {
                        batch[pos++] = CreateUnicodeInput(text[i], keyUp: false);
                        batch[pos++] = CreateUnicodeInput(text[i], keyUp: true);
                    }
                }
                DispatchInputs(target, expectedFocus, batch, options.AbortOnUserInput, token);
            }
            finally
            {
                Array.Clear(batch, 0, batch.Length);
            }
            return;
        }

        // Paced per-character injection for maximum compatibility & instant mid-word user-abort response
        var pair = new INPUT[2];
        var surrogatePair = new INPUT[4];
        try
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    surrogatePair[0] = CreateUnicodeInput(text[i], keyUp: false);
                    surrogatePair[1] = CreateUnicodeInput(text[i + 1], keyUp: false);
                    surrogatePair[2] = CreateUnicodeInput(text[i], keyUp: true);
                    surrogatePair[3] = CreateUnicodeInput(text[i + 1], keyUp: true);
                    DispatchInputs(target, expectedFocus, surrogatePair, options.AbortOnUserInput, token);
                    i++;
                }
                else
                {
                    pair[0] = CreateUnicodeInput(text[i], keyUp: false);
                    pair[1] = CreateUnicodeInput(text[i], keyUp: true);
                    DispatchInputs(target, expectedFocus, pair, options.AbortOnUserInput, token);
                }

                if (interval > 0 && i + 1 < text.Length)
                {
                    await Task.Delay(interval, token);
                }
            }
        }
        finally
        {
            Array.Clear(pair, 0, pair.Length);
            Array.Clear(surrogatePair, 0, surrogatePair.Length);
        }
    }

    void IAutoTypeStepIo.SendSpecialKey(
        CapturedWindowTarget target,
        nint expectedFocus,
        SpecialKey specialKey,
        bool abortOnUserInput,
        CancellationToken token)
    {
        INPUT[] sequence = specialKey switch
        {
            SpecialKey.Tab => new[]
            {
                CreateVkInput(VK_TAB, keyUp: false),
                CreateVkInput(VK_TAB, keyUp: true)
            },
            SpecialKey.ShiftTab => new[]
            {
                CreateVkInput(VK_SHIFT, keyUp: false),
                CreateVkInput(VK_TAB, keyUp: false),
                CreateVkInput(VK_TAB, keyUp: true),
                CreateVkInput(VK_SHIFT, keyUp: true)
            },
            SpecialKey.Enter => new[]
            {
                CreateVkInput(VK_RETURN, keyUp: false),
                CreateVkInput(VK_RETURN, keyUp: true)
            },
            _ => Array.Empty<INPUT>()
        };

        if (sequence.Length > 0)
            DispatchInputs(target, expectedFocus, sequence, abortOnUserInput, token, allowShiftDuringDispatch: specialKey == SpecialKey.ShiftTab);
    }

    private void DispatchInputs(
        CapturedWindowTarget target,
        nint expectedFocus,
        INPUT[] inputs,
        bool abortOnUserInput,
        CancellationToken token,
        bool allowShiftDuringDispatch = false)
    {
        token.ThrowIfCancellationRequested();
        ((IAutoTypeStepIo)this).GuardUserInterruption(abortOnUserInput, allowShiftDuringDispatch);
        ((IAutoTypeStepIo)this).VerifyTarget(target, expectedFocus);

        uint sent = SendInput((uint)inputs.Length, inputs, InputStructSize);
        if (sent != (uint)inputs.Length)
        {
            throw new AutoTypeException(I18n.Get("windows.auto_type.blocked_input"));
        }
    }

    nint IAutoTypeStepIo.VerifyTarget(CapturedWindowTarget target, nint expectedControlFocus)
    {
        if (!Win32WindowPlatform.IsSameWindowProcess(target.WindowHandle, target.ThreadId, target.ProcessId) ||
            GetForegroundWindow() != target.WindowHandle)
        {
            throw new AutoTypeException(I18n.Get("auto_type.aborted_on_focus_loss"));
        }

        nint focus = Win32WindowPlatform.GetFocusedControl(target.ThreadId, target.WindowHandle);
        if (focus == nint.Zero)
            focus = target.WindowHandle;

        if (expectedControlFocus != nint.Zero &&
            expectedControlFocus != target.WindowHandle &&
            focus != target.WindowHandle &&
            focus != expectedControlFocus)
        {
            throw new AutoTypeException(I18n.Get("windows.auto_type.focus_changed_before_typing"));
        }

        return focus;
    }

    void IAutoTypeStepIo.GuardUserInterruption(bool enabled, bool allowShift)
    {
        if (!enabled) return;

        if (IsKeyDown(VK_ESCAPE))
            throw new AutoTypeException(I18n.Get("auto_type.esc_pressed"));

        if (AreMouseButtonsDown())
            throw new AutoTypeException(I18n.Get("auto_type.mouse_click_detected"));

        if (IsKeyDown(VK_CONTROL) || IsKeyDown(VK_MENU) || IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN) ||
            (!allowShift && IsKeyDown(VK_SHIFT)) || IsKeyDown(VK_BACK) || IsKeyDown(VK_DELETE))
        {
            throw new AutoTypeException(I18n.Get("auto_type.aborted_on_keyboard_input"));
        }
    }

    private static bool AreModifiersDown() =>
        IsKeyDown(VK_SHIFT) || IsKeyDown(VK_CONTROL) || IsKeyDown(VK_MENU) || IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);

    private static bool AreMouseButtonsDown() =>
        IsKeyDown(VK_LBUTTON) || IsKeyDown(VK_RBUTTON) || IsKeyDown(VK_MBUTTON);

    private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static INPUT CreateUnicodeInput(char ch, bool keyUp) => new()
    {
        Type = INPUT_KEYBOARD,
        Union = new INPUTUNION
        {
            ki = new KEYBDINPUT
            {
                wVk = 0,
                wScan = ch,
                dwFlags = keyUp ? (KEYEVENTF_UNICODE | KEYEVENTF_KEYUP) : KEYEVENTF_UNICODE
            }
        }
    };

    private static INPUT CreateVkInput(ushort vk, bool keyUp) => new()
    {
        Type = INPUT_KEYBOARD,
        Union = new INPUTUNION
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = keyUp ? KEYEVENTF_KEYUP : 0
            }
        }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public INPUTUNION Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern uint SendInput(uint cInputs, INPUT[] pInputs, int cbSize);
}
