using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using WardType.App.Platform;
using WardType.Core.AutoType;
using WardType.Core.Platform;
using WardType.Core.Rules;
using WardType.App.Services;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// Background events have to reach the toast channel, otherwise a locked or mis-registered app is
/// silent whenever the shell is not on screen.
/// </summary>
[Collection("GlobalI18n")]
public sealed class AppNoticeWiringTests
{
    [AvaloniaFact]
    public async Task SystemLockReportsAnInfoNotice()
    {
        var dataDir = Directory.CreateTempSubdirectory("wt-notice-lock-");
        var monitor = new FakeSessionMonitor();
        var sink = new RecordingSink();
        try
        {
            using var controller = new AppController(
                CreatePlatform(monitor, hotkeyAvailable: true),
                new FakeVault(),
                new Preferences(),
                customDataDirectory: dataDir.FullName,
                notices: sink);

            Assert.True(await controller.UnlockWithMasterPasswordAsync("secret"));

            monitor.Trigger();
            Dispatcher.UIThread.RunJobs();

            Assert.False(controller.IsUnlocked);
            Assert.Contains(sink.Notices, notice =>
                notice.Level == NoticeLevel.Info &&
                notice.Message == I18n.Get("vault.system_locked_or_suspended_vault_locked_automatically"));
        }
        finally
        {
            try { dataDir.Delete(recursive: true); } catch (IOException) { }
        }
    }


    [AvaloniaFact]
    public async Task FailedSilentSyncReportsOneWarningUntilItSucceeds()
    {
        var dataDir = Directory.CreateTempSubdirectory("wt-notice-sync-");
        var sink = new RecordingSink();
        try
        {
            var vault = new FailingSyncVault(failuresBeforeSuccess: 2);
            using var controller = new AppController(
                CreatePlatform(new FakeSessionMonitor(), hotkeyAvailable: true),
                vault,
                new Preferences(),
                customDataDirectory: dataDir.FullName,
                notices: sink);

            Assert.True(await controller.UnlockWithMasterPasswordAsync("secret"));

            await controller.TrySilentBackgroundSyncAsync();
            await controller.TrySilentBackgroundSyncAsync();
            await controller.TrySilentBackgroundSyncAsync();
            Dispatcher.UIThread.RunJobs();

            // Two failures produce a single warning; the successful third sync re-arms it.
            Assert.Single(sink.Notices, notice => notice.Level == NoticeLevel.Warning);
        }
        finally
        {
            try { dataDir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void OccupiedGlobalHotkeyReportsAWarningInsteadOfFailingSilently()
    {
        var dataDir = Directory.CreateTempSubdirectory("wt-notice-hotkey-");
        var sink = new RecordingSink();
        try
        {
            using var controller = new AppController(
                CreatePlatform(new FakeSessionMonitor(), hotkeyAvailable: false),
                new FakeVault(),
                new Preferences(),
                customDataDirectory: dataDir.FullName,
                notices: sink);

            controller.AttachMainWindowHandle(nint.Zero);
            Dispatcher.UIThread.RunJobs();

            Assert.False(controller.HotkeyAvailable);
            Assert.Contains(sink.Notices, notice =>
                notice.Level == NoticeLevel.Warning &&
                notice.Message == I18n.Get("shortcuts.default_global_shortcut_currently_occupied"));
        }
        finally
        {
            try { dataDir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private sealed record RecordedNotice(string Message, NoticeLevel Level);

    private sealed class RecordingSink : INoticeSink
    {
        public List<RecordedNotice> Notices { get; } = new();

        public void Show(string message, NoticeLevel level) => Notices.Add(new RecordedNotice(message, level));

        public void ShowWhenUnattended(string message, NoticeLevel level) => Show(message, level);
    }

    private static PlatformServices CreatePlatform(ISessionLockMonitor monitor, bool hotkeyAvailable) => new()
    {
        WindowPlatform = new FakeWindowPlatform(),
        AutoTypeInjector = new FakeAutoTypeInjector(),
        HotkeyService = new FakeHotkeyService(hotkeyAvailable),
        SessionMonitor = monitor,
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



    private sealed class FailingSyncVault : IVault
    {
        private readonly int _failuresBeforeSuccess;
        private int _attempts;

        public FailingSyncVault(int failuresBeforeSuccess) => _failuresBeforeSuccess = failuresBeforeSuccess;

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
        public Task SyncAsync(CancellationToken token)
        {
            if (Interlocked.Increment(ref _attempts) <= _failuresBeforeSuccess)
                throw new InvalidOperationException("sync failed");
            return Task.CompletedTask;
        }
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

    private sealed class FakeHotkeyService : IGlobalHotkeyPlatform
    {
        private readonly bool _available;

        public FakeHotkeyService(bool available) => _available = available;

        public bool IsRegistered => _available;
        public event Action? HotkeyPressed { add { } remove { } }
        public bool TryRegister(HotkeyModifiers modifiers, uint virtualKey) => _available;
        public void Unregister() { }
        public void Dispose() { }
    }
}
