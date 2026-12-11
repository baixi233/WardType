using WardType.App;
using WardType.App.Platform;
using WardType.App.Services;
using WardType.Core.Configuration;
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Core.Vault;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// Pins the two things that made tray-only startup confusing: the startup check must be the same task no
/// matter how many callers race for it, and the PowerShell style option parser must not swallow the next
/// flag as a directory name.
/// </summary>
[Collection("GlobalI18n")]
public sealed class StartupAndCliArgumentTests
{
    [Fact]
    public async Task Startup_Initialization_Returns_The_Same_Task_For_Every_Caller()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-startup-");
        try
        {
            using var controller = new AppController(CreatePlatform(), new EmptyVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);

            // Both the tray-only shell and the first window open ask for the check at nearly the same time.
            var first = controller.EnsureStartupInitializedAsync();
            var second = controller.EnsureStartupInitializedAsync();
            Assert.Same(first, second);

            await first;
            Assert.Same(first, controller.EnsureStartupInitializedAsync());
            Assert.False(controller.IsBusy);
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData(new[] { "--export-locales", @"C:\temp\packs" }, @"C:\temp\packs")]
    [InlineData(new[] { "--export-locales", "\"C:\\temp\\packs\"" }, @"C:\temp\packs")]
    [InlineData(new[] { "--export-locales" }, null)]
    [InlineData(new[] { "--export-locales", "--tray" }, null)]
    [InlineData(new[] { "--tray", "--export-locales" }, null)]
    [InlineData(new string[0], null)]
    public void Export_Locales_Option_Value_Is_Parsed_Without_Eating_The_Next_Flag(string[] args, string? expected)
    {
        Assert.Equal(expected, Program.FindOptionValue(args, "--export-locales"));
    }

    private static PlatformServices CreatePlatform()
    {
        var defaults = PlatformServices.CreateDefault();
        return new PlatformServices
        {
            WindowPlatform = defaults.WindowPlatform,
            AutoTypeInjector = defaults.AutoTypeInjector,
            HotkeyService = defaults.HotkeyService,
            SessionMonitor = defaults.SessionMonitor,
            SignatureVerifier = defaults.SignatureVerifier
        };
    }

    private class EmptyVault : IVault
    {
        public bool Unlocked => true;
        public void Lock() { }
        public string? ExportSessionKey() => "session_key";
        public Task<VaultStatus> StatusAsync(CancellationToken token) => Task.FromResult(VaultStatus.SignedIn);
        public Task SetServerAsync(string server, CancellationToken token) => Task.CompletedTask;
        public Task SignInAsync(CancellationToken token) => Task.CompletedTask;
        public Task SignInAndUnlockWithPasswordAsync(string email, string masterPassword, string? totpCode, CancellationToken token) => Task.CompletedTask;
        public Task SignInAndUnlockWithApiKeyAsync(string clientId, string clientSecret, string masterPassword, CancellationToken token) => Task.CompletedTask;
        public Task UnlockAsync(string masterPassword, CancellationToken token) => Task.CompletedTask;
        public Task UnlockWithSessionAsync(string sessionKey, CancellationToken token) => Task.CompletedTask;
        public Task LogoutAsync(CancellationToken token) => Task.CompletedTask;
        public Task SyncAsync(CancellationToken token) => Task.CompletedTask;
        public Task<List<LoginSummary>> ListAsync(CancellationToken token) => Task.FromResult(new List<LoginSummary>());
        public Task<LoginDetails> GetLoginAsync(string id, CancellationToken token) => Task.FromResult(new LoginDetails { Id = id, Name = "Entry" });
        public Task<string> GetTotpAsync(string id, CancellationToken token) => Task.FromResult("123456");
        public Task<LoginDetails> SaveAsync(string? id, LoginDetails details, string? expectedRevisionDate, CancellationToken token) => Task.FromResult(details);
        public Task<LoginDetails> MutateDesktopRulesAsync(string id, IReadOnlyList<DesktopUriRule> rulesToAdd, IReadOnlyList<string> rawUrisToRemove, CancellationToken token)
            => Task.FromResult(new LoginDetails { Id = id, Name = "Entry" });
        public Task TrashAsync(string id, CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
    }
}
