using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using WardType.App.Platform;
using WardType.App.Services;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using Xunit;

namespace WardType.Tests;

[Collection("GlobalI18n")]
public sealed class AutoLockPolicyTests
{
    [Fact]
    public void PreferencesNormalizePreservesNeverLockAndResetsToDefault()
    {
        var prefs = new Preferences { AutoLockMinutes = Preferences.AutoLockNever };
        prefs.Normalize();
        Assert.Equal(Preferences.AutoLockNever, prefs.AutoLockMinutes);
        Assert.True(prefs.IsNeverLockEnabled);

        prefs.AutoLockMinutes = -5;
        prefs.Normalize();
        Assert.Equal(0, prefs.AutoLockMinutes);
        Assert.False(prefs.IsNeverLockEnabled);

        prefs.AutoLockMinutes = 500;
        prefs.Normalize();
        Assert.Equal(240, prefs.AutoLockMinutes);

        prefs.AutoLockMinutes = Preferences.AutoLockNever;
        prefs.ResetToDefaults(clearCliPath: false);
        Assert.Equal(15, prefs.AutoLockMinutes);
        Assert.False(prefs.IsNeverLockEnabled);
    }

    [AvaloniaFact]
    public async Task NeverLockSkipsOsSessionLockAndRestoresLockWhenDisabled()
    {
        var dataDir = Directory.CreateTempSubdirectory("wt-autolock-");
        try
        {
            string settingsPath = Path.Combine(dataDir.FullName, "settings.json");
            var prefs = Preferences.Load(settingsPath);
            prefs.Language = Core.Localization.I18n.ZhCnCode;
            var monitor = new FakeSessionMonitor();
            var vault = new FakeVault();

            using var controller = new AppController(
                CreatePlatform(monitor),
                vault,
                prefs,
                customDataDirectory: dataDir.FullName);

            Assert.True(await controller.UnlockWithMasterPasswordAsync("secret"));
            Assert.True(controller.IsUnlocked);

            Assert.True(controller.SetAutoLockPolicy(Preferences.AutoLockNever));
            Assert.False(controller.SetAutoLockPolicy(Preferences.AutoLockNever));
            Assert.True(controller.Preferences.IsNeverLockEnabled);
            Assert.Equal(Preferences.AutoLockNever, Preferences.Load(settingsPath).AutoLockMinutes);
            Assert.Contains($"AutoLockMinutes: {Preferences.AutoLockNever}", controller.BuildRedactedDiagnosticReport());

            // OS lock/sleep must not lock when Never Lock is active.
            monitor.Trigger();
            Dispatcher.UIThread.RunJobs();
            Assert.True(controller.IsUnlocked);

            // Manual lock still locks even when Never Lock is active.
            controller.LockVault();
            Assert.False(controller.IsUnlocked);

            // Re-unlock and switch back to "Only on system lock or sleep" (0): OS lock/sleep locks again.
            Assert.True(await controller.UnlockWithMasterPasswordAsync("secret"));
            Assert.True(controller.SetAutoLockPolicy(0));
            Assert.False(controller.Preferences.IsNeverLockEnabled);

            monitor.Trigger();
            Dispatcher.UIThread.RunJobs();
            Assert.False(controller.IsUnlocked);
        }
        finally
        {
            try { dataDir.Delete(recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task PointerActivityResetsInactivityWatch()
    {
        var dataDir = Directory.CreateTempSubdirectory("wt-activity-");
        try
        {
            var prefs = Preferences.Load(Path.Combine(dataDir.FullName, "settings.json"));
            prefs.Language = "en-US";
            using var controller = new AppController(
                CreatePlatform(new FakeSessionMonitor()), new FakeVault(), prefs,
                customDataDirectory: dataDir.FullName);
            var window = new WardType.App.Views.MainWindow(controller);
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(80);
                var before = controller.InactivityElapsed;
                Assert.True(before >= TimeSpan.FromMilliseconds(50), $"Expected elapsed inactivity, got {before}.");

                window.MouseDown(new Point(220, 220), MouseButton.Left);
                Dispatcher.UIThread.RunJobs();

                var after = controller.InactivityElapsed;
                Assert.True(after < before, $"Pointer input should reset inactivity (before={before}, after={after}).");
            }
            finally
            {
                window.RequestRealExit();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            try { dataDir.Delete(recursive: true); } catch { }
        }
    }

    private static PlatformServices CreatePlatform(ISessionLockMonitor sessionMonitor) => new()
    {
        WindowPlatform = new FakeWindowPlatform(),
        AutoTypeInjector = new FakeAutoTypeInjector(),
        HotkeyService = new FakeHotkeyService(),
        SessionMonitor = sessionMonitor,
        SignatureVerifier = null
    };

    private sealed class FakeSessionMonitor : ISessionLockMonitor
    {
        public event Action? SessionLockedOrSuspended;
        public void Trigger() => SessionLockedOrSuspended?.Invoke();
        public void Start() { }
        public void Dispose() { }
    }

    private sealed class FakeWindowPlatform : IWindowPlatform
    {
        public DesktopPlatform Platform => DesktopPlatform.Windows;
        public CapturedWindowTarget? CaptureForegroundTarget(ISet<nint>? ignoredWindows = null) => null;
        public InspectedWindowInfo? InspectWindowAtCursor(ISet<nint>? ignoredWindows = null) => null;
        public IReadOnlyList<InspectedWindowInfo> ListVisibleWindows(bool readTitles, CancellationToken token) => [];
        public ValueTask<bool> RestoreTargetWindowAsync(CapturedWindowTarget target, nint? pickerWindowHandle, CancellationToken token) =>
            ValueTask.FromResult(true);
    }

    private sealed class FakeAutoTypeInjector : IAutoTypeInjector
    {
        public Task ExecuteAsync(CapturedWindowTarget target, IReadOnlyList<AutoTypeStep> steps, AutoTypeExecutionOptions options, CancellationToken token) =>
            Task.CompletedTask;
    }

    private sealed class FakeHotkeyService : IGlobalHotkeyPlatform
    {
        public bool IsRegistered => true;
        public event Action? HotkeyPressed { add { } remove { } }
        public bool TryRegister(HotkeyModifiers modifiers, uint virtualKey) => true;
        public void Unregister() { }
        public void Dispose() { }
    }

    private sealed class FakeVault : IVault
    {
        public bool Unlocked { get; private set; }
        public void Lock() => Unlocked = false;
        public string? ExportSessionKey() => Unlocked ? "session_key" : null;
        public Task<VaultStatus> StatusAsync(CancellationToken token) => Task.FromResult(VaultStatus.SignedIn);
        public Task SetServerAsync(string server, CancellationToken token) => Task.CompletedTask;
        public Task SignInAsync(CancellationToken token) => Task.CompletedTask;
        public Task SignInAndUnlockWithPasswordAsync(string email, string masterPassword, string? totpCode, CancellationToken token)
        {
            Unlocked = true;
            return Task.CompletedTask;
        }
        public Task SignInAndUnlockWithApiKeyAsync(string clientId, string clientSecret, string masterPassword, CancellationToken token)
        {
            Unlocked = true;
            return Task.CompletedTask;
        }
        public Task UnlockAsync(string masterPassword, CancellationToken token)
        {
            Unlocked = true;
            return Task.CompletedTask;
        }
        public Task UnlockWithSessionAsync(string sessionKey, CancellationToken token)
        {
            Unlocked = true;
            return Task.CompletedTask;
        }
        public Task LogoutAsync(CancellationToken token)
        {
            Unlocked = false;
            return Task.CompletedTask;
        }
        public Task SyncAsync(CancellationToken token) => Task.CompletedTask;
        public Task<List<LoginSummary>> ListAsync(CancellationToken token) => Task.FromResult(new List<LoginSummary>());
        public Task<LoginDetails> GetLoginAsync(string id, CancellationToken token) =>
            Task.FromResult(new LoginDetails { Id = id, Name = "Entry" });
        public Task<string> GetTotpAsync(string id, CancellationToken token) => Task.FromResult("123456");
        public Task<LoginDetails> SaveAsync(string? id, LoginDetails details, string? expectedRevisionDate, CancellationToken token) =>
            Task.FromResult(details);
        public Task<LoginDetails> MutateDesktopRulesAsync(string id, IReadOnlyList<DesktopUriRule> rulesToAdd, IReadOnlyList<string> rawUrisToRemove, CancellationToken token) =>
            Task.FromResult(new LoginDetails { Id = id, Name = "Entry" });
        public Task TrashAsync(string id, CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
    }
}
