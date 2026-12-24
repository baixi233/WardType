using WardType.Core.Models;
using WardType.Core.Platform;

namespace WardType.Core.AutoType;

/// <summary>
/// Platform hooks required by <see cref="PacedAutoTypeRunner"/>. Each platform keeps its own key
/// structures (Win32 <c>SendInput</c> vs CoreGraphics <c>CGEvent</c>) and target verification rules,
/// while step ordering, pacing and interruption checks live in the shared runner.
/// </summary>
public interface IAutoTypeStepIo
{
    /// <summary>Localized error used when the global hotkey modifiers never get released.</summary>
    string ModifierStillDownMessage { get; }

    /// <summary>Throws when the captured target is no longer the active target; returns the live focus handle (0 = unknown).</summary>
    nint VerifyTarget(CapturedWindowTarget target, nint expectedControlFocus);

    bool AreHotkeyModifiersDown();

    bool IsConfirmKeyDown();

    bool IsMouseButtonDown();

    /// <summary>Aborts when the user presses Esc, forbidden modifiers, Back/Delete or clicks the mouse.</summary>
    void GuardUserInterruption(bool enabled, bool allowShift = false);

    Task TypeTextAsync(CapturedWindowTarget target, nint expectedControlFocus, string text, AutoTypeExecutionOptions options, CancellationToken token);

    void SendSpecialKey(CapturedWindowTarget target, nint expectedControlFocus, SpecialKey key, bool abortOnUserInput, CancellationToken token);

    /// <summary>Platform-specific post-check once the hotkey wait loop ended (macOS rejects a still-held Return).</summary>
    Task AfterHotkeyReleaseAsync(CapturedWindowTarget target, CancellationToken token);
}

/// <summary>
/// Shared Auto-Type step executor: waits for the hotkey modifiers to be released, then walks the steps
/// while re-verifying the target and the user-interruption guard before every keystroke and every
/// delay slice. Both platform injectors delegate here so the two implementations cannot drift apart
/// (a past fix to the abort guard only landed on one of them).
/// </summary>
public static class PacedAutoTypeRunner
{
    /// <summary>Number of 20ms polls used to wait for the hotkey modifiers to be released (32 ≈ 650ms).</summary>
    public const int HotkeyReleasePollCount = 32;

    /// <summary>Long delays are sliced so an Esc/click aborts within roughly this interval.</summary>
    public const int DelaySliceMs = 20;

    public static async Task RunAsync(
        CapturedWindowTarget target,
        IReadOnlyList<AutoTypeStep> steps,
        AutoTypeExecutionOptions options,
        IAutoTypeStepIo io,
        CancellationToken token)
    {
        // Double-clicking a picker item fires on the second press while the mouse button is still down.
        bool waitForMouseRelease = io.IsMouseButtonDown();
        for (int i = 0; i < HotkeyReleasePollCount; i++)
        {
            token.ThrowIfCancellationRequested();
            io.VerifyTarget(target, expectedControlFocus: nint.Zero);
            if (waitForMouseRelease && !io.IsMouseButtonDown())
                waitForMouseRelease = false;
            if (!io.AreHotkeyModifiersDown() && !io.IsConfirmKeyDown() && !waitForMouseRelease)
                break;
            await Task.Delay(DelaySliceMs, token);
        }

        if (io.AreHotkeyModifiersDown())
            throw new AutoTypeException(io.ModifierStillDownMessage);

        await io.AfterHotkeyReleaseAsync(target, token);

        nint currentExpectedFocus = target.FocusHandle;
        bool typingStarted = false;

        foreach (var step in steps)
        {
            token.ThrowIfCancellationRequested();
            io.GuardUserInterruption(options.AbortOnUserInput);
            io.VerifyTarget(target, currentExpectedFocus);
            // A leading {DELAY ...} is not typed input yet; only report typing once a real input step starts.
            if (step is not DelayAutoTypeStep && !typingStarted)
            {
                typingStarted = true;
                options.OnTypingStarted?.Invoke();
            }

            switch (step)
            {
                case TextAutoTypeStep textStep:
                    await io.TypeTextAsync(target, currentExpectedFocus, textStep.Value, options, token);
                    break;

                case KeyAutoTypeStep keyStep:
                    io.SendSpecialKey(target, currentExpectedFocus, keyStep.Key, options.AbortOnUserInput, token);
                    if (keyStep.Key is SpecialKey.Tab or SpecialKey.ShiftTab)
                    {
                        await DelayWithGuardAsync(target, options.TabDelayMs, options.AbortOnUserInput, io, token);
                        currentExpectedFocus = io.VerifyTarget(target, expectedControlFocus: nint.Zero);
                    }
                    break;

                case DelayAutoTypeStep delayStep:
                    await DelayWithGuardAsync(target, delayStep.Milliseconds, options.AbortOnUserInput, io, token);
                    break;
            }
        }
    }

    public static async Task DelayWithGuardAsync(
        CapturedWindowTarget target,
        int totalDelayMs,
        bool abortOnUserInput,
        IAutoTypeStepIo io,
        CancellationToken token)
    {
        int elapsed = 0;
        while (elapsed < totalDelayMs)
        {
            int slice = Math.Min(DelaySliceMs, totalDelayMs - elapsed);
            await Task.Delay(slice, token);
            io.GuardUserInterruption(abortOnUserInput);
            io.VerifyTarget(target, expectedControlFocus: nint.Zero);
            elapsed += slice;
        }
    }
}
