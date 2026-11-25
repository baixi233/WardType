using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using WardType.App.Platform;
using WardType.App.Services;
using WardType.App.UI;
using WardType.App.Views;
using WardType.Core.Configuration;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(WardType.Tests.HeadlessTestAppBuilder))]

namespace WardType.Tests;

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<WardType.App.App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false
            });
}

public sealed class UiHeadlessRenderTests
{
    [AvaloniaFact]
    public async Task MainWindow_RuleEditor_And_QuickAccess_Render_Cleanly_Without_Errors()
    {
        string tempSettings = Path.Combine(Path.GetTempPath(), "vt-ui-prefs-" + Guid.NewGuid().ToString("N") + ".json");
        var prefs = Preferences.Load(tempSettings);
        Assert.True(prefs.HideQuickAccessOnBlur);
        prefs.HideQuickAccessOnBlur = false;
        prefs.Save(tempSettings);
        Assert.False(Preferences.Load(tempSettings).HideQuickAccessOnBlur);
        prefs.HideQuickAccessOnBlur = true;
        prefs.Save(tempSettings);
        var fakeVault = new InMemoryVault();
        await fakeVault.UnlockAsync("demo", CancellationToken.None);

        using var controller = new AppController(
            PlatformServices.CreateDefault(),
            fakeVault,
            prefs);

        await controller.UnlockWithMasterPasswordAsync("demo");

        long vBeforeSync = controller.VaultDataVersion;
        bool reloadedFired = false;
        controller.VaultDataReloaded += () => reloadedFired = true;
        await controller.SyncVaultAsync();
        Assert.True(controller.VaultDataVersion > vBeforeSync);
        Assert.True(reloadedFired);

        var mainWin = new MainWindow(controller);
        mainWin.Show();
        Dispatcher.UIThread.RunJobs();

        var frame = mainWin.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.True(frame!.PixelSize.Width >= 1000);

        string? previewDir = Environment.GetEnvironmentVariable("WARDTYPE_PREVIEW_DIR");
        if (!string.IsNullOrEmpty(previewDir))
        {
            Directory.CreateDirectory(previewDir);
            frame.Save(Path.Combine(previewDir, "preview-main-vault.png"));

            // Also render Settings page in ja-JP to visually verify long Japanese labels do not overflow
            WardType.Core.Localization.I18n.Configure(WardType.Core.Localization.I18n.JaJpCode, forceNotify: true);
            mainWin.SwitchPage(3);
            Dispatcher.UIThread.RunJobs();
            mainWin.CaptureRenderedFrame()?.Save(Path.Combine(previewDir, "preview-settings-ja.png"));
            WardType.Core.Localization.I18n.Configure(WardType.Core.Localization.I18n.ZhCnCode, forceNotify: true);
            mainWin.SwitchPage(0);
            Dispatcher.UIThread.RunJobs();
        }

        // Render RuleEditorDialog with pre-captured target window
        var sampleCtx = new WindowContext
        {
            Platform = DesktopPlatform.Windows,
            ExecutablePath = @"C:\Program Files\WeChat\WeChat.exe",
            ExecutableName = "WeChat.exe",
            WindowTitle = "微信登录"
        };
        var ruleDlg = new RuleEditorDialog(controller, sampleCtx);
        ruleDlg.Show();
        Dispatcher.UIThread.RunJobs();
        var ruleFrame = ruleDlg.CaptureRenderedFrame();
        Assert.NotNull(ruleFrame);
        if (!string.IsNullOrEmpty(previewDir))
            ruleFrame!.Save(Path.Combine(previewDir, "preview-rule-editor.png"));
        ruleDlg.Close();

        // Render QuickAccessWindow with ranked candidates
        var quickWin = new QuickAccessWindow(controller, new CapturedWindowTarget
        {
            WindowHandle = 1001,
            FocusHandle = 1002,
            Context = sampleCtx
        });
        quickWin.Show();
        Dispatcher.UIThread.RunJobs();
        var quickFrame = quickWin.CaptureRenderedFrame();
        Assert.NotNull(quickFrame);
        if (!string.IsNullOrEmpty(previewDir))
            quickFrame!.Save(Path.Combine(previewDir, "preview-quick-access.png"));
        quickWin.Close();

        // Verify official Semi.Avalonia ControlThemes & semantic tokens resolve in both Light & Dark
        var app = Application.Current!;
        foreach (var variant in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            foreach (string key in new[]
            {
                "SolidButton", "OutlineButton", "BorderlessButton",
                "CardBorder", "TagLabel", "ButtonRadioButton", "RadioButtonGroupBorder",
                "SemiColorPrimary", "SemiColorBackground0", "SemiColorBackground1",
                "SemiColorText0", "SemiColorBorder"
            })
            {
                Assert.True(app.TryFindResource(key, variant, out var res) && res != null,
                    $"Expected Semi.Avalonia resource '{key}' to resolve in {variant} theme.");
            }
        }

        // Render native AccountLoginDialog
        var loginDlg = new AccountLoginDialog(controller);
        loginDlg.Show();
        Dispatcher.UIThread.RunJobs();
        var loginFrame = loginDlg.CaptureRenderedFrame();
        Assert.NotNull(loginFrame);
        if (!string.IsNullOrEmpty(previewDir))
            loginFrame!.Save(Path.Combine(previewDir, "preview-login.png"));
        loginDlg.Close();

        // Render MainWindow & PasswordGeneratorDialog in Dark Mode + verify redacted diagnostics contain no secrets
        UiPalette.ApplyTheme("dark");
        Assert.True(UiPalette.IsDarkMode);
        Dispatcher.UIThread.RunJobs();
        var darkMainFrame = mainWin.CaptureRenderedFrame();
        Assert.NotNull(darkMainFrame);
        if (!string.IsNullOrEmpty(previewDir))
            darkMainFrame!.Save(Path.Combine(previewDir, "preview-main-dark.png"));

        var genDlg = new PasswordGeneratorDialog(controller);
        genDlg.Show();
        Dispatcher.UIThread.RunJobs();
        var genFrame = genDlg.CaptureRenderedFrame();
        Assert.NotNull(genFrame);
        if (!string.IsNullOrEmpty(previewDir))
            genFrame!.Save(Path.Combine(previewDir, "preview-generator-dark.png"));
        genDlg.Close();

        string diag = controller.BuildRedactedDiagnosticReport();
        Assert.Contains("WardType Redacted Diagnostics", diag);
        Assert.DoesNotContain("SuperSecretPassword", diag);
        Assert.DoesNotContain("product@company.com", diag);
        UiPalette.ApplyTheme("light");

        mainWin.RequestRealExit();
        if (File.Exists(tempSettings)) File.Delete(tempSettings);
    }

    private sealed class InMemoryVault : IVault
    {
        private bool _unlocked;
        private readonly List<LoginDetails> _items = new();

        public InMemoryVault()
        {
            DesktopUriRule.TryParse("wardtype://win/WeChat.exe?field=exe", out var r1);
            DesktopUriRule.TryParse("wardtype://win/%5E%E5%BE%AE%E4%BF%A1.%2A?field=title&match=regex", out var r2);
            _items.Add(new LoginDetails
            {
                Id = "1",
                Name = "企业微信 / WeChat",
                Username = "product@company.com",
                Password = "SuperSecretPassword!2026",
                Totp = "JBSWY3DPEHPK3PXP",
                Favorite = true,
                FolderId = "f1",
                FolderName = "Work Apps",
                WebsiteUris = new List<VaultUriEntry> { new("https://work.weixin.qq.com", 0) },
                DesktopRules = new List<DesktopUriRule> { r1!, r2! },
                CustomFields = new List<CustomFieldEntry> { new("TenantCode", "CN-001", 0), new("PinCode", "8899", 1) },
                Notes = "内部办公主账号"
            });
            _items.Add(new LoginDetails
            {
                Id = "2",
                Name = "Steam Desktop",
                Username = "gamer_pro",
                Password = "SteamPass#99",
                Totp = "steam://JBSWY3DPEHPK3PXP"
            });
        }

        public bool Unlocked => _unlocked;
        public void Lock() => _unlocked = false;
        public string? ExportSessionKey() => _unlocked ? "mem_session" : null;
        public Task<VaultStatus> StatusAsync(CancellationToken token) => Task.FromResult(VaultStatus.SignedIn);
        public Task SetServerAsync(string server, CancellationToken token) => Task.CompletedTask;
        public Task SignInAsync(CancellationToken token) => Task.CompletedTask;
        public Task SignInAndUnlockWithPasswordAsync(string email, string masterPassword, string? totpCode, CancellationToken token) { _unlocked = true; return Task.CompletedTask; }
        public Task SignInAndUnlockWithApiKeyAsync(string clientId, string clientSecret, string masterPassword, CancellationToken token) { _unlocked = true; return Task.CompletedTask; }
        public Task UnlockAsync(string masterPassword, CancellationToken token) { _unlocked = true; return Task.CompletedTask; }
        public Task UnlockWithSessionAsync(string sessionKey, CancellationToken token) { _unlocked = true; return Task.CompletedTask; }
        public Task LogoutAsync(CancellationToken token) { _unlocked = false; return Task.CompletedTask; }
        public Task SyncAsync(CancellationToken token) => Task.CompletedTask;
        public Task<List<LoginSummary>> ListAsync(CancellationToken token) =>
            Task.FromResult(_items.Select(x => new LoginSummary
            {
                Id = x.Id!,
                Name = x.Name,
                Username = x.Username,
                HasPassword = true,
                HasTotp = !string.IsNullOrEmpty(x.Totp),
                Favorite = x.Favorite,
                WebsiteUris = x.WebsiteUris,
                DesktopRules = x.DesktopRules
            }).ToList());
        public Task<LoginDetails> GetLoginAsync(string id, CancellationToken token) =>
            Task.FromResult(_items.First(x => x.Id == id));
        public Task<string> GetTotpAsync(string id, CancellationToken token) => Task.FromResult("123456");
        public Task<LoginDetails> SaveAsync(string? id, LoginDetails details, string? expectedRevisionDate, CancellationToken token) =>
            Task.FromResult(details);
        public Task<LoginDetails> MutateDesktopRulesAsync(string id, IReadOnlyList<DesktopUriRule> rulesToAdd, IReadOnlyList<string> rawUrisToRemove, CancellationToken token) =>
            Task.FromResult(_items.First(x => x.Id == id));
        public Task TrashAsync(string id, CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
    }
}
