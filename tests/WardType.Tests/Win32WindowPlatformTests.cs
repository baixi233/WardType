using WardType.App.Platform.Windows;
using WardType.Core.Platform;
using WardType.Core.Rules;
using Xunit;

namespace WardType.Tests;

public sealed class Win32WindowPlatformTests
{
    private const nint RootHwnd = 0x1000;
    private const nint OtherRootHwnd = 0x9000;
    private const nint PickerHwnd = 0x2000;
    private const nint OriginalFocusHwnd = 0x1002;
    private const nint ResetFocusHwnd = 0x1001;
    private const uint TargetThreadId = 200;
    private const uint TargetProcessId = 300;
    private const uint CurrentThreadId = 100;
    private const uint CurrentProcessId = 10;

    [Fact]
    public async Task RestoreTargetWindowCoreAsync_RestoresChildControlFocus_WhenActivationResetsFocus()
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd);

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.True(restored);
        Assert.Equal(RootHwnd, harness.ForegroundWindow);
        Assert.Equal(OriginalFocusHwnd, harness.FocusedControl);
        Assert.Equal(
            [
                $"SetForeground:{RootHwnd}",
                $"Flush:{RootHwnd}",
                "Delay:35",
                $"Flush:{OriginalFocusHwnd}",
                "EnsureQueue",
                $"Attach:{CurrentThreadId}->{TargetThreadId}:True",
                $"SetFocus:{OriginalFocusHwnd}",
                $"Attach:{CurrentThreadId}->{TargetThreadId}:False",
                $"Flush:{OriginalFocusHwnd}"
            ],
            harness.Trace);
    }

    [Fact]
    public async Task RestoreTargetWindowCoreAsync_SkipsAttachAndSetFocus_WhenTargetAlreadyRestoresOriginalControl()
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: OriginalFocusHwnd);

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.True(restored);
        Assert.Equal(RootHwnd, harness.ForegroundWindow);
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("Attach:", StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("SetFocus:", StringComparison.Ordinal));
        Assert.Contains("Delay:35", harness.Trace);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x1000)]
    public async Task RestoreTargetWindowCoreAsync_SkipsControlFocusRestoration_ForSingleSurfaceTargets(long focusHandleValue)
    {
        nint focusHandle = (nint)focusHandleValue;
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd);

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(focusHandle),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.True(restored);
        Assert.Equal(RootHwnd, harness.ForegroundWindow);
        Assert.Equal([$"SetForeground:{RootHwnd}"], harness.Trace);
    }

    [Fact]
    public void IsDirectoryAdminProtected_Rejects_UserWritable_Temp_And_Accepts_SystemDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;

        var tempDir = Directory.CreateTempSubdirectory("wt-acl-check-");
        try
        {
            Assert.False(StartupAndElevationService.IsDirectoryAdminProtected(tempDir.FullName));
            Assert.True(StartupAndElevationService.IsDirectoryAdminProtected(Environment.SystemDirectory));
            Assert.False(StartupAndElevationService.IsDirectoryAdminProtected(null));
        }
        finally
        {
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RestoreTargetWindowCoreAsync_RestoresChildControl_WhenRootWindowAlreadyForeground()
    {
        var harness = new RestoreHarness(initialForeground: RootHwnd, initialFocus: ResetFocusHwnd);

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.True(restored);
        Assert.Equal(OriginalFocusHwnd, harness.FocusedControl);
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("SetForeground:", StringComparison.Ordinal));
        Assert.DoesNotContain("Delay:35", harness.Trace);
        Assert.Equal(
            [
                $"Flush:{OriginalFocusHwnd}",
                "EnsureQueue",
                $"Attach:{CurrentThreadId}->{TargetThreadId}:True",
                $"SetFocus:{OriginalFocusHwnd}",
                $"Attach:{CurrentThreadId}->{TargetThreadId}:False",
                $"Flush:{OriginalFocusHwnd}"
            ],
            harness.Trace);
    }

    [Fact]
    public async Task RestoreTargetWindowCoreAsync_RetriesAndPairsAttachDetach_WhenFirstFocusAttemptIsOverridden()
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd);
        int setFocusCalls = 0;
        harness.OnSetFocus = hwnd =>
        {
            setFocusCalls++;
            // First SetFocus gets overridden back to ResetFocusHwnd; second succeeds.
            return setFocusCalls == 1 ? ResetFocusHwnd : hwnd;
        };

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.True(restored);
        Assert.Equal(2, setFocusCalls);
        Assert.Equal(OriginalFocusHwnd, harness.FocusedControl);
        Assert.Contains("Delay:20", harness.Trace);
        Assert.Equal(2, harness.Trace.Count(x => x == $"Attach:{CurrentThreadId}->{TargetThreadId}:True"));
        Assert.Equal(2, harness.Trace.Count(x => x == $"Attach:{CurrentThreadId}->{TargetThreadId}:False"));
    }

    [Theory]
    [InlineData("destroyed")]
    [InlineData("hidden")]
    [InlineData("disabled_control")]
    [InlineData("disabled_root")]
    [InlineData("different_root")]
    [InlineData("own_pid")]
    public async Task RestoreTargetWindowCoreAsync_LeavesForegroundAndSkipsSetFocus_WhenChildControlIsInvalid(string invalidKind)
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd);
        switch (invalidKind)
        {
            case "destroyed":
                harness.ChildIsWindow = false;
                break;
            case "hidden":
                harness.ChildIsVisible = false;
                break;
            case "disabled_control":
                harness.ChildIsEnabled = false;
                break;
            case "disabled_root":
                harness.RootIsEnabled = false;
                break;
            case "different_root":
                harness.ChildRootAncestor = OtherRootHwnd;
                break;
            case "own_pid":
                harness.ChildProcessId = CurrentProcessId;
                break;
        }

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.True(restored);
        Assert.Equal(RootHwnd, harness.ForegroundWindow);
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("Attach:", StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("SetFocus:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestoreTargetWindowCoreAsync_DoesNotSetFocusOrDetach_WhenAttachThreadInputFails()
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd)
        {
            AttachResult = false
        };

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.True(restored);
        Assert.Equal(RootHwnd, harness.ForegroundWindow);
        Assert.Equal([$"Attach:{CurrentThreadId}->{TargetThreadId}:True"], harness.Trace.Where(x => x.StartsWith("Attach:", StringComparison.Ordinal)));
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("SetFocus:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestoreTargetWindowCoreAsync_DetachesAndSkipsSetFocus_WhenForegroundLostRightAfterAttach()
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd);
        harness.OnAttach = attach =>
        {
            if (attach)
                harness.ForegroundWindow = OtherRootHwnd;
            return true;
        };

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.False(restored);
        Assert.Contains($"Attach:{CurrentThreadId}->{TargetThreadId}:True", harness.Trace);
        Assert.Contains($"Attach:{CurrentThreadId}->{TargetThreadId}:False", harness.Trace);
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("SetFocus:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestoreTargetWindowCoreAsync_AlwaysDetachesThreadInput_WhenSetFocusThrows()
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd)
        {
            OnSetFocus = _ => throw new InvalidOperationException("Simulated SetFocus error")
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Win32WindowPlatform.RestoreTargetWindowCoreAsync(
                CreateTarget(OriginalFocusHwnd),
                harness.BuildOps(),
                CancellationToken.None));

        Assert.Equal(
            [
                $"Attach:{CurrentThreadId}->{TargetThreadId}:True",
                $"Attach:{CurrentThreadId}->{TargetThreadId}:False"
            ],
            harness.Trace.Where(x => x.StartsWith("Attach:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RestoreTargetWindowCoreAsync_SkipsAttachAndSetFocus_WhenChildThreadIsUnresponsive()
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd)
        {
            FlushChildResult = false
        };

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.True(restored);
        Assert.Equal(RootHwnd, harness.ForegroundWindow);
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("Attach:", StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("SetFocus:", StringComparison.Ordinal));
    }

    [Fact]
    public void IsProcessElevatedCore_FailsClosed_When_Token_Or_Query_Fails()
    {
        // Null/zero process token must fail closed (true)
        Assert.True(Win32WindowPlatform.IsProcessElevatedCore(
            42,
            _ => new nint(100),
            _ => nint.Zero,
            _ => false,
            _ => { }));

        // Query failure (null) must also fail closed (true)
        Assert.True(Win32WindowPlatform.IsProcessElevatedCore(
            42,
            _ => new nint(100),
            _ => new nint(200),
            _ => null,
            _ => { }));

        // Only explicit TokenIsElevated == 0 returns false
        Assert.False(Win32WindowPlatform.IsProcessElevatedCore(
            42,
            _ => new nint(100),
            _ => new nint(200),
            _ => false,
            _ => { }));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task RestoreTargetWindowCoreAsync_ReturnsFalseAndSkipsChildFocus_WhenRootProcessMismatchOrForegroundFails(
        bool sameWindowProcess,
        bool setForegroundResult)
    {
        var harness = new RestoreHarness(initialForeground: PickerHwnd, initialFocus: ResetFocusHwnd)
        {
            SameWindowProcess = sameWindowProcess,
            SetForegroundResult = setForegroundResult
        };

        bool restored = await Win32WindowPlatform.RestoreTargetWindowCoreAsync(
            CreateTarget(OriginalFocusHwnd),
            harness.BuildOps(),
            CancellationToken.None);

        Assert.False(restored);
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("Attach:", StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Trace, x => x.StartsWith("SetFocus:", StringComparison.Ordinal));
    }

    private static CapturedWindowTarget CreateTarget(nint focusHandle) => new()
    {
        WindowHandle = RootHwnd,
        FocusHandle = focusHandle,
        ThreadId = TargetThreadId,
        ProcessId = TargetProcessId,
        Context = new WindowContext
        {
            Platform = DesktopPlatform.Windows,
            ExecutableName = "demo.exe",
            AppName = "Demo",
            WindowTitle = "Demo Login"
        }
    };

    private sealed class RestoreHarness
    {
        public RestoreHarness(nint initialForeground, nint initialFocus)
        {
            ForegroundWindow = initialForeground;
            FocusedControl = initialFocus;
        }

        public List<string> Trace { get; } = [];
        public nint ForegroundWindow { get; set; }
        public nint FocusedControl { get; set; }
        public bool SameWindowProcess { get; set; } = true;
        public bool RootIsIconic { get; set; }
        public bool SetForegroundResult { get; set; } = true;
        public bool FlushRootResult { get; set; } = true;
        public bool FlushChildResult { get; set; } = true;
        public bool RootIsEnabled { get; set; } = true;
        public bool ChildIsWindow { get; set; } = true;
        public bool ChildIsVisible { get; set; } = true;
        public bool ChildIsEnabled { get; set; } = true;
        public nint ChildRootAncestor { get; set; } = RootHwnd;
        public uint ChildThreadId { get; set; } = TargetThreadId;
        public uint ChildProcessId { get; set; } = TargetProcessId;
        public bool AttachResult { get; set; } = true;
        public Func<bool, bool>? OnAttach { get; set; }
        public Func<nint, nint>? OnSetFocus { get; set; }

        public Win32WindowPlatform.RestoreFocusOps BuildOps() => new(
            IsSameWindowProcess: (hwnd, tid, pid) =>
                SameWindowProcess && hwnd == RootHwnd && tid == TargetThreadId && pid == TargetProcessId,
            GetForegroundWindow: () => ForegroundWindow,
            IsIconic: _ => RootIsIconic,
            RestoreIconicWindow: hwnd =>
            {
                Trace.Add($"RestoreIconic:{hwnd}");
                return true;
            },
            SetForegroundWindow: hwnd =>
            {
                Trace.Add($"SetForeground:{hwnd}");
                if (SetForegroundResult)
                    ForegroundWindow = hwnd;
                return SetForegroundResult;
            },
            FlushWindowMessages: hwnd =>
            {
                Trace.Add($"Flush:{hwnd}");
                return hwnd == RootHwnd ? FlushRootResult : FlushChildResult;
            },
            GetFocusedControl: (_, _) => FocusedControl,
            IsWindow: hwnd => hwnd == RootHwnd || (hwnd == OriginalFocusHwnd && ChildIsWindow),
            IsWindowVisible: hwnd => hwnd == RootHwnd || (hwnd == OriginalFocusHwnd && ChildIsVisible),
            IsWindowEnabled: hwnd => hwnd == RootHwnd ? RootIsEnabled : hwnd == OriginalFocusHwnd && ChildIsEnabled,
            GetRootAncestor: hwnd => hwnd == OriginalFocusHwnd ? ChildRootAncestor : hwnd,
            GetWindowThreadProcessId: hwnd =>
                hwnd == OriginalFocusHwnd ? (ChildThreadId, ChildProcessId) : (TargetThreadId, TargetProcessId),
            GetCurrentProcessId: () => CurrentProcessId,
            GetCurrentThreadId: () => CurrentThreadId,
            EnsureThreadMessageQueue: () =>
            {
                Trace.Add("EnsureQueue");
                return true;
            },
            AttachThreadInput: (fromTid, toTid, attach) =>
            {
                Trace.Add($"Attach:{fromTid}->{toTid}:{attach}");
                if (OnAttach != null)
                    return OnAttach(attach);
                return attach ? AttachResult : true;
            },
            SetFocus: hwnd =>
            {
                Trace.Add($"SetFocus:{hwnd}");
                nint previous = FocusedControl;
                FocusedControl = OnSetFocus != null ? OnSetFocus(hwnd) : hwnd;
                return previous;
            },
            DelayAsync: (ms, _) =>
            {
                Trace.Add($"Delay:{ms}");
                return Task.CompletedTask;
            });
    }
}
