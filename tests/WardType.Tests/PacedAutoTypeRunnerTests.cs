using WardType.Core.AutoType;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// The shared runner owns step ordering, pacing and the interruption guard for both platform
/// injectors; these tests lock that contract down so a fix cannot land on one platform only.
/// </summary>
public sealed class PacedAutoTypeRunnerTests
{
    [Fact]
    public async Task Guard_And_Target_Check_Run_Before_Every_Step()
    {
        var io = new RecordingIo();
        var steps = new AutoTypeStep[]
        {
            new TextAutoTypeStep("user", IsSensitive: false),
            new KeyAutoTypeStep(SpecialKey.Tab),
            new TextAutoTypeStep("pass", IsSensitive: false)
        };

        await PacedAutoTypeRunner.RunAsync(CreateTarget(), steps, new AutoTypeExecutionOptions(TabDelayMs: 0), io, CancellationToken.None);

        // Guard runs per step; verification runs in the hotkey wait, per step, and once after Tab.
        Assert.Equal(steps.Length, io.GuardCalls);
        Assert.Equal(1 + steps.Length + 1, io.VerifyCalls);
        Assert.Equal(
            ["text:user", "key:Tab", "text:pass"],
            io.Log.Where(entry => !entry.StartsWith("guard", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public async Task Focus_Expectation_Is_Dropped_Right_After_Tab_And_Relearnt()
    {
        var target = CreateTarget(focusHandle: 11);
        var io = new RecordingIo { LiveFocus = 22 };

        await PacedAutoTypeRunner.RunAsync(
            target,
            new AutoTypeStep[] { new KeyAutoTypeStep(SpecialKey.Tab), new TextAutoTypeStep("pw", IsSensitive: false) },
            new AutoTypeExecutionOptions(TabDelayMs: 0),
            io,
            CancellationToken.None);

        // hotkey wait, Tab step, post-Tab focus check (reads 22), then the text step checks expected 22.
        Assert.Equal([nint.Zero, 11, nint.Zero, 22], io.VerifyExpectations.ToArray());
    }

    [Fact]
    public async Task PostTab_Learned_Focus_Drift_Stops_Execution()
    {
        var target = CreateTarget(focusHandle: 11);
        var io = new RecordingIo { LiveFocusSequence = new Queue<nint>([11, 11, 22, 33]) };

        await Assert.ThrowsAsync<AutoTypeException>(() => PacedAutoTypeRunner.RunAsync(
            target,
            new AutoTypeStep[] { new KeyAutoTypeStep(SpecialKey.Tab), new TextAutoTypeStep("pw", IsSensitive: false) },
            new AutoTypeExecutionOptions(TabDelayMs: 0),
            io,
            CancellationToken.None));

        Assert.Contains("key:Tab", io.Log);
        Assert.DoesNotContain("text:pw", io.Log);
        Assert.Equal([nint.Zero, 11, nint.Zero, 22], io.VerifyExpectations.ToArray());
    }

    [Fact]
    public async Task Delays_Are_Sliced_So_User_Input_Aborts_Quickly()
    {
        var io = new RecordingIo();
        await PacedAutoTypeRunner.RunAsync(
            CreateTarget(),
            new AutoTypeStep[] { new DelayAutoTypeStep(100) },
            new AutoTypeExecutionOptions(),
            io,
            CancellationToken.None);

        // 100ms in 20ms slices: one guard+verify per slice plus the per-step pair.
        Assert.Equal(1 + 5, io.GuardCalls);
        Assert.Equal(1 + 1 + 5, io.VerifyCalls);
    }

    [Fact]
    public async Task User_Interruption_Aborts_The_Fill()
    {
        var io = new RecordingIo { AbortOnGuardCall = 2 };
        await Assert.ThrowsAsync<AutoTypeException>(() =>
            PacedAutoTypeRunner.RunAsync(
                CreateTarget(),
                new AutoTypeStep[]
                {
                    new TextAutoTypeStep("first", IsSensitive: false),
                    new TextAutoTypeStep("secret", IsSensitive: true)
                },
                new AutoTypeExecutionOptions(AbortOnUserInput: true),
                io,
                CancellationToken.None));

        Assert.Contains("text:first", io.Log);
        Assert.DoesNotContain("text:secret", io.Log);
    }

    [Fact]
    public async Task Held_Hotkey_Modifiers_Abort_After_The_Wait_Loop()
    {
        var io = new RecordingIo { ModifiersDown = true };
        var exception = await Assert.ThrowsAsync<AutoTypeException>(() =>
            PacedAutoTypeRunner.RunAsync(
                CreateTarget(),
                new AutoTypeStep[] { new TextAutoTypeStep("secret", IsSensitive: true) },
                new AutoTypeExecutionOptions(),
                io,
                CancellationToken.None));

        Assert.Equal("modifiers still held", exception.Message);
        Assert.Equal(PacedAutoTypeRunner.HotkeyReleasePollCount, io.VerifyCalls);
        Assert.Empty(io.Log);
    }

    [Fact]
    public async Task Mouse_Button_Down_At_Start_Waits_For_Release_Before_Typing()
    {
        var io = new RecordingIo { MouseDownChecksRemaining = 3 };
        await PacedAutoTypeRunner.RunAsync(
            CreateTarget(),
            new AutoTypeStep[] { new TextAutoTypeStep("user", IsSensitive: false) },
            new AutoTypeExecutionOptions(AbortOnUserInput: true),
            io,
            CancellationToken.None);

        // Wait loop: initial sample (true), poll 1 (true), poll 2 (true), poll 3 (false) + step 0 verify = 4.
        Assert.Contains("text:user", io.Log);
        Assert.Equal(4, io.VerifyCalls);
    }

    [Fact]
    public async Task Held_Mouse_Button_At_Start_Still_Aborts_Before_Typing()
    {
        var io = new RecordingIo { MouseDown = true };
        int started = 0;
        var exception = await Assert.ThrowsAsync<AutoTypeException>(() =>
            PacedAutoTypeRunner.RunAsync(
                CreateTarget(),
                new AutoTypeStep[] { new TextAutoTypeStep("secret", IsSensitive: true) },
                new AutoTypeExecutionOptions(AbortOnUserInput: true, OnTypingStarted: () => started++),
                io,
                CancellationToken.None));

        Assert.Equal("mouse button down", exception.Message);
        Assert.Equal(PacedAutoTypeRunner.HotkeyReleasePollCount, io.VerifyCalls);
        Assert.Equal(0, started);
        Assert.DoesNotContain("text:secret", io.Log);
    }

    [Fact]
    public async Task Leading_Delay_Does_Not_Report_Typing_Started_Before_Input_Begins()
    {
        var io = new RecordingIo();
        int started = 0;
        await PacedAutoTypeRunner.RunAsync(
            CreateTarget(),
            new AutoTypeStep[]
            {
                new DelayAutoTypeStep(30),
                new TextAutoTypeStep("user", IsSensitive: false)
            },
            new AutoTypeExecutionOptions(OnTypingStarted: () => started++),
            io,
            CancellationToken.None);

        Assert.Equal(1, started);
    }

    [Fact]
    public async Task Interrupt_During_Leading_Delay_Does_Not_Report_Typing_Started()
    {
        var io = new RecordingIo { AbortOnGuardCall = 2 };
        int started = 0;
        await Assert.ThrowsAsync<AutoTypeException>(() => PacedAutoTypeRunner.RunAsync(
            CreateTarget(),
            new AutoTypeStep[]
            {
                new DelayAutoTypeStep(80),
                new TextAutoTypeStep("user", IsSensitive: false)
            },
            new AutoTypeExecutionOptions(AbortOnUserInput: true, OnTypingStarted: () => started++),
            io,
            CancellationToken.None));

        Assert.Equal(0, started);
    }

    private static CapturedWindowTarget CreateTarget(nint focusHandle = 0) => new()
    {
        WindowHandle = 0x1234,
        FocusHandle = focusHandle,
        ThreadId = 7,
        ProcessId = 8,
        Context = new WindowContext { Platform = DesktopPlatform.Windows }
    };

    private sealed class RecordingIo : IAutoTypeStepIo
    {
        public List<string> Log { get; } = new();
        public List<nint> VerifyExpectations { get; } = new();
        public bool ModifiersDown { get; init; }
        public bool MouseDown { get; init; }
        public int MouseDownChecksRemaining { get; set; }
        public nint LiveFocus { get; init; }
        public Queue<nint>? LiveFocusSequence { get; init; }
        public int AbortOnGuardCall { get; init; } = -1;

        public int GuardCalls { get; private set; }
        public int VerifyCalls { get; private set; }

        public string ModifierStillDownMessage => "modifiers still held";

        public nint VerifyTarget(CapturedWindowTarget target, nint expectedControlFocus)
        {
            VerifyCalls++;
            VerifyExpectations.Add(expectedControlFocus);
            if (LiveFocusSequence != null && LiveFocusSequence.Count > 0)
            {
                nint next = LiveFocusSequence.Dequeue();
                if (expectedControlFocus != nint.Zero && expectedControlFocus != next)
                    throw new AutoTypeException("focus drifted after tab");
                return next;
            }
            return LiveFocus;
        }

        public bool AreHotkeyModifiersDown() => ModifiersDown;

        public bool IsConfirmKeyDown() => false;

        public bool IsMouseButtonDown()
        {
            if (MouseDown) return true;
            if (MouseDownChecksRemaining <= 0) return false;
            MouseDownChecksRemaining--;
            return true;
        }

        public void GuardUserInterruption(bool enabled, bool allowShift = false)
        {
            GuardCalls++;
            Log.Add(allowShift ? "guard:shift" : "guard");
            if (enabled && IsMouseButtonDown())
                throw new AutoTypeException("mouse button down");
            if (AbortOnGuardCall >= 0 && GuardCalls >= AbortOnGuardCall)
                throw new AutoTypeException("user interrupted");
        }

        public Task TypeTextAsync(CapturedWindowTarget target, nint expectedControlFocus, string text, AutoTypeExecutionOptions options, CancellationToken token)
        {
            Log.Add($"text:{text}");
            return Task.CompletedTask;
        }

        public void SendSpecialKey(CapturedWindowTarget target, nint expectedControlFocus, SpecialKey key, bool abortOnUserInput, CancellationToken token) =>
            Log.Add($"key:{key}");

        public Task AfterHotkeyReleaseAsync(CapturedWindowTarget target, CancellationToken token) => Task.CompletedTask;
    }
}
