using WardType.Core.AutoType;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Core.Security;
using Xunit;

namespace WardType.Tests;

[Collection("GlobalI18n")]
public sealed class CandidateRankerAndSecurityTests
{
    [Fact]
    public void Ranks_Candidates_By_LocalMemory_ExactApp_ExactTitle_Regex_Then_Unmatched()
    {
        I18n.Configure(I18n.ZhCnCode);
        var window = new WindowContext
        {
            Platform = DesktopPlatform.Windows,
            ExecutablePath = @"C:\Apps\FinanceClient\finance.exe",
            ExecutableName = "finance.exe",
            WindowTitle = "Finance Pro - 企业登录"
        };

        DesktopUriRule.TryParse("wardtype://win/finance.exe?field=exe", out var rExactExe);
        DesktopUriRule.TryParse("wardtype://win/Finance%20Pro%20-%20%E4%BC%81%E4%B8%9A%E7%99%BB%E5%BD%95?field=title", out var rExactTitle);
        DesktopUriRule.TryParse("wardtype://win/%5EFinance%20Pro.%2A?field=title&match=regex", out var rRegexTitle);
        DesktopUriRule.TryParse("wardtype://mac/com.finance.pro?field=bundle", out var rMacOnly);

        var entries = new[]
        {
            new LoginSummary { Id = "unmatched", Name = "Alpha Mail", Username = "a@test.com", DesktopRules = new[] { rMacOnly! } },
            new LoginSummary { Id = "regex-hit", Name = "Finance Regex", Username = "reg@test.com", DesktopRules = new[] { rRegexTitle! } },
            new LoginSummary { Id = "title-hit", Name = "Finance Title", Username = "title@test.com", DesktopRules = new[] { rExactTitle! } },
            new LoginSummary { Id = "exe-hit-b", Name = "Finance Exe B", Username = "b@test.com", DesktopRules = new[] { rExactExe! } },
            new LoginSummary { Id = "exe-hit-a", Name = "Finance Exe A", Username = "a@test.com", DesktopRules = new[] { rExactExe! } },
            new LoginSummary { Id = "pinned", Name = "Pinned Local Account", Username = "pin@test.com" }
        };

        var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Apps\FinanceClient\finance.exe"] = "pinned"
        };

        var ranked = CandidateRanker.RankAndFilter(entries, window, bindings, searchQuery: null);

        Assert.Equal("pinned", ranked[0].Entry.Id);
        Assert.Equal("本机记忆", ranked[0].PrimaryBadge);
        Assert.Null(ranked[0].SecondaryBadge);

        // Same-tier ExactAppIdentity candidates shown together in alphabetical order
        Assert.Equal("exe-hit-a", ranked[1].Entry.Id);
        Assert.Equal("应用匹配", ranked[1].PrimaryBadge);
        Assert.Equal("exe-hit-b", ranked[2].Entry.Id);
        Assert.Equal("应用匹配", ranked[2].PrimaryBadge);

        Assert.Equal("title-hit", ranked[3].Entry.Id);
        Assert.Equal("标题匹配", ranked[3].PrimaryBadge);
        Assert.Null(ranked[3].SecondaryBadge);

        Assert.Equal("regex-hit", ranked[4].Entry.Id);
        Assert.Equal("标题匹配", ranked[4].PrimaryBadge);
        Assert.Equal("正则", ranked[4].SecondaryBadge);

        Assert.Equal("unmatched", ranked[5].Entry.Id);
        Assert.Null(ranked[5].PrimaryBadge);
    }

    [Fact]
    public void Browser_Process_Never_Matches_Exe_Or_LocalBinding()
    {
        var browserCtx = new WindowContext
        {
            Platform = DesktopPlatform.Windows,
            ExecutablePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            ExecutableName = "chrome.exe",
            WindowTitle = "GitHub · Sign in - Google Chrome"
        };

        Assert.True(browserCtx.IsBrowser);

        DesktopUriRule.TryParse("wardtype://win/chrome.exe?field=exe", out var badBrowserRule);
        var entry = new LoginSummary
        {
            Id = "e1",
            Name = "Accidental Chrome Rule",
            DesktopRules = new[] { badBrowserRule! }
        };
        var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [browserCtx.ExecutablePath] = "e1"
        };

        var ranked = CandidateRanker.RankAndFilter(new[] { entry }, browserCtx, bindings, null);
        Assert.Single(ranked);
        Assert.Equal(MatchTier.Unmatched, ranked[0].Tier);
    }

    [Fact]
    public async Task AutoTypeSequence_Compiles_Custom_Tokens_And_Delays()
    {
        var steps = await AutoTypeSequence.CompileAsync(
            FillPreset.SmartSequence,
            "{USERNAME}{ENTER}{DELAY 250}{PASSWORD}{TAB}{TOTP}{ENTER}",
            autoSubmitByDefault: false,
            new ResolvedCredentials("alice", "s3cr3t!", _ => Task.FromResult("654321")),
            CancellationToken.None);

        Assert.Equal(7, steps.Count);
        Assert.Equal(new TextAutoTypeStep("alice", false), steps[0]);
        Assert.Equal(new KeyAutoTypeStep(SpecialKey.Enter), steps[1]);
        Assert.Equal(new DelayAutoTypeStep(250), steps[2]);
        Assert.Equal(new TextAutoTypeStep("s3cr3t!", true), steps[3]);
        Assert.Equal(new KeyAutoTypeStep(SpecialKey.Tab), steps[4]);
        Assert.Equal(new TextAutoTypeStep("654321", true) { IsTotp = true }, steps[5]);
        Assert.Equal(new KeyAutoTypeStep(SpecialKey.Enter), steps[6]);
    }

    [Fact]
    public async Task AutoTypeSequence_Resolves_Custom_Field_Token_And_Validates_Passphrase()
    {
        var customFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TenantCode"] = "ENT-8899"
        };
        var steps = await AutoTypeSequence.CompileAsync(
            FillPreset.SmartSequence,
            "{USERNAME}{TAB}{FIELD:tenantcode}{TAB}{PASSWORD}{ENTER}",
            autoSubmitByDefault: false,
            new ResolvedCredentials("alice", "s3cr3t!", _ => Task.FromResult("654321"), customFields),
            CancellationToken.None);

        Assert.Equal(6, steps.Count);
        Assert.Equal(new TextAutoTypeStep("ENT-8899", true), steps[2]);
        Assert.True(AutoTypeSequence.TemplateUsesToken("{USERNAME}{TAB}{TOTP}", "TOTP"));
        Assert.False(AutoTypeSequence.TemplateUsesToken("{USERNAME}{TAB}{PASSWORD}", "TOTP"));

        string phrase = PasswordGenerator.GeneratePassphrase(new PassphraseOptions(
            WordCount: 4,
            Separator: "-",
            Capitalize: true,
            IncludeNumber: true));
        string[] parts = phrase.Split('-');
        Assert.Equal(4, parts.Length);
        Assert.Contains(parts, p => p.Any(char.IsDigit));
    }

    [Fact]
    public void TotpGenerator_Computes_Rfc6238_And_OtpAuth_Correctly()
    {
        // RFC 6238 SHA1 test secret "12345678901234567890" -> Base32 "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"
        var testTime = DateTimeOffset.FromUnixTimeSeconds(59);
        Assert.True(TotpGenerator.TryCompute("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", testTime, out var snap));
        Assert.NotNull(snap);
        Assert.Equal("287082", snap!.Code);
        Assert.Equal(1, snap.RemainingSeconds);

        Assert.True(TotpGenerator.TryCompute(
            "otpauth://totp/Example:alice@google.com?secret=JBSWY3DPEHPK3PXP&issuer=Example&digits=6&period=30",
            DateTimeOffset.FromUnixTimeSeconds(1700000000),
            out var uriSnap));
        Assert.NotNull(uriSnap);
        Assert.Equal(6, uriSnap!.Code.Length);
    }

    [Fact]
    public void QuickUnlockStore_Wipes_Pin_After_Three_Failed_Attempts()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "wardtype-pin-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new QuickUnlockStore(tempDir);
            Assert.Throws<ArgumentException>(() => store.EnrollPin("中文1234", "session-secret-token-xyz"));
            Assert.Throws<ArgumentException>(() => store.EnrollPin("12 34", "session-secret-token-xyz"));
            Assert.Throws<ArgumentException>(() => store.EnrollPin("1234!", "session-secret-token-xyz"));
            store.EnrollPin("Ab12", "session-secret-token-xyz");
            Assert.Equal("session-secret-token-xyz", store.UnlockWithPin("Ab12"));
            store.EnrollPin("2580", "session-secret-token-xyz");
            Assert.True(store.HasPinConfigured);
            Assert.Equal("session-secret-token-xyz", store.UnlockWithPin("2580"));

            Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0001"));
            Assert.True(store.HasPinConfigured);
            Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0002"));
            Assert.True(store.HasPinConfigured);
            var limitError = Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0003"));
            Assert.Equal(I18n.Get("common.too_many_failed_pin_attempts_quick_pin_has"), limitError.Message);
            Assert.False(store.HasPinConfigured); // Wiped on 3rd failure!
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void QuickUnlockStore_Disables_Pin_When_It_Cannot_Delete_The_Envelope()
    {
        if (!OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory("wardtype-pin-locked-file-");
        string path = Path.Combine(directory.FullName, "quick-pin.bin");
        const string fakeSession = "test-session";
        try
        {
            var store = new QuickUnlockStore(directory.FullName);
            store.EnrollPin("2580", fakeSession);
            Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0001"));
            Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0002"));

            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var error = Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0003"));
                Assert.Equal(I18n.Get("common.quick_pin_disabled_cleanup_failed"), error.Message);
                Assert.True(File.Exists(path));
                Assert.False(store.HasActiveSessionPin);
                Assert.False(store.HasPinConfigured);

                var reopened = new QuickUnlockStore(directory.FullName);
                Assert.False(reopened.HasPinConfigured);
                Assert.Equal(error.Message, Assert.Throws<InvalidOperationException>(() => reopened.UnlockWithPin("2580")).Message);
            }

            Assert.True(store.TryClearPin());
            Assert.False(File.Exists(path));
            store.EnrollPin("3131", fakeSession);
            Assert.Equal(fakeSession, new QuickUnlockStore(directory.FullName).UnlockWithPin("3131"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Preferences_Persists_Managed_Core_As_Portable_Relative_Path()
    {
        string portableDirA = Path.Combine(Path.GetTempPath(), "vt-portable-A-" + Guid.NewGuid().ToString("N"));
        string portableDirB = Path.Combine(Path.GetTempPath(), "vt-portable-B-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(portableDirA);
        try
        {
            string settingsA = Path.Combine(portableDirA, "settings.json");
            string managedCliA = Path.Combine(portableDirA, "core", "v2026.10.0-abc123def456", "bw.exe");

            var prefs = new WardType.Core.Configuration.Preferences { Cli = managedCliA };
            prefs.Save(settingsA);

            // Raw JSON on disk should hold a portable relative path, not a hardcoded drive path!
            string rawJson = File.ReadAllText(settingsA);
            Assert.DoesNotContain(portableDirA.Replace("\\", "\\\\"), rawJson, StringComparison.OrdinalIgnoreCase);

            // Simulate user moving the entire portable folder to a new directory/drive
            Directory.Move(portableDirA, portableDirB);
            string settingsB = Path.Combine(portableDirB, "settings.json");
            var loadedAfterMove = WardType.Core.Configuration.Preferences.Load(settingsB);

            Assert.Equal(
                Path.Combine(portableDirB, "core", "v2026.10.0-abc123def456", "bw.exe"),
                loadedAfterMove.Cli);
        }
        finally
        {
            if (Directory.Exists(portableDirA)) Directory.Delete(portableDirA, true);
            if (Directory.Exists(portableDirB)) Directory.Delete(portableDirB, true);
        }
    }

    [Fact]
    public void SavedCredentialStore_Encrypts_And_RoundTrips_ApiKey_And_MasterPassword()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "vt-cred-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SavedCredentialStore(tempDir);
            Assert.False(store.HasSavedCredentials);

            store.Save(new SavedAccountCredentials
            {
                Mode = AccountLoginMode.ApiKey,
                Server = "https://vault.bitwarden.com",
                ClientId = "user.11111111-2222-3333-4444-555555555555",
                ClientSecret = "super_secret_api_key_token",
                MasterPassword = "MyStrongMasterPassword!2026"
            });

            Assert.True(store.HasSavedCredentials);
            string rawBytesAsText = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(tempDir, "credentials.bin")));
            Assert.DoesNotContain("MyStrongMasterPassword!2026", rawBytesAsText, StringComparison.Ordinal);
            Assert.DoesNotContain("super_secret_api_key_token", rawBytesAsText, StringComparison.Ordinal);

            var loaded = store.TryLoad();
            Assert.NotNull(loaded);
            Assert.Equal(AccountLoginMode.ApiKey, loaded!.Mode);
            Assert.Equal("user.11111111-2222-3333-4444-555555555555", loaded.ClientId);
            Assert.Equal("super_secret_api_key_token", loaded.ClientSecret);
            Assert.Equal("MyStrongMasterPassword!2026", loaded.MasterPassword);

            // Also verify identity-only persistence (empty MasterPassword, as used by ConnectAndUnlockWithFormAsync)
            store.Save(new SavedAccountCredentials
            {
                Mode = AccountLoginMode.Password,
                Server = "https://vault.example.com",
                Email = "alice@example.com",
                MasterPassword = string.Empty
            });
            var loadedIdentityOnly = store.TryLoad();
            Assert.NotNull(loadedIdentityOnly);
            Assert.Equal(AccountLoginMode.Password, loadedIdentityOnly!.Mode);
            Assert.Equal("https://vault.example.com", loadedIdentityOnly.Server);
            Assert.Equal("alice@example.com", loadedIdentityOnly.Email);
            Assert.Equal(string.Empty, loadedIdentityOnly.MasterPassword);

            Assert.True(store.TryClear());
            Assert.False(store.HasSavedCredentials);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void TotpGenerator_Handles_Malformed_Percent_Encoding_Safely()
    {
        Assert.False(TotpGenerator.TryCompute("otpauth://totp/Test?secret=%ZZINVALID", DateTimeOffset.UtcNow, out var snap));
        Assert.Null(snap);
    }

    [Fact]
    public void SavedCredentialStore_Rejects_Tampered_Ciphertext()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "vt-tamper-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SavedCredentialStore(tempDir);
            store.Save(new SavedAccountCredentials
            {
                Mode = AccountLoginMode.Password,
                Server = "https://vault.bitwarden.com",
                Email = "alice@example.com",
                MasterPassword = "VeryStrongPassword!2026"
            });

            string credPath = Path.Combine(tempDir, "credentials.bin");
            byte[] bytes = File.ReadAllBytes(credPath);
            bytes[^1] ^= 0xFF; // Flip last byte to simulate tampering
            File.WriteAllBytes(credPath, bytes);

            Assert.Null(store.TryLoad());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ShortcutCatalog_And_Preferences_Manage_Conflicts_Persistence_And_Reset()
    {
        // Every default shortcut must be valid and have zero intra-scope collisions
        var fresh = new WardType.Core.Configuration.Preferences();
        foreach (var def in WardType.Core.Configuration.ShortcutCatalog.All)
        {
            var binding = fresh.GetShortcut(def.Id);
            Assert.True(binding.IsValid, $"Default shortcut {def.Id} must be valid.");
            Assert.False(fresh.IsShortcutCustomized(def.Id));
            Assert.Null(fresh.FindConflictingShortcut(def.Id, binding.Modifiers, binding.VirtualKey));
        }

        var passwordShortcut = fresh.GetShortcut(WardType.Core.Configuration.ShortcutIds.QuickTypePassword);
        // The same combination conflicts within Quick Access but is available in the main window.
        var conflict = fresh.FindConflictingShortcut(
            WardType.Core.Configuration.ShortcutIds.QuickTypeUsername,
            passwordShortcut.Modifiers,
            passwordShortcut.VirtualKey);
        Assert.NotNull(conflict);
        Assert.Equal(WardType.Core.Configuration.ShortcutIds.QuickTypePassword, conflict!.Id);

        var crossScope = fresh.FindConflictingShortcut(
            WardType.Core.Configuration.ShortcutIds.MainSearch,
            passwordShortcut.Modifiers,
            passwordShortcut.VirtualKey);
        Assert.Null(crossScope);

        // Save & reload customized shortcut
        string tempDir = Path.Combine(Path.GetTempPath(), "vt-shortcuts-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            fresh.SetAppShortcut(
                WardType.Core.Configuration.ShortcutIds.QuickCopyPassword,
                WardType.Core.Configuration.HotkeyModifiers.Control | WardType.Core.Configuration.HotkeyModifiers.Alt,
                0x43); // Ctrl+Alt+C
            Assert.True(fresh.IsShortcutCustomized(WardType.Core.Configuration.ShortcutIds.QuickCopyPassword));
            Assert.True(fresh.HasAnyCustomizedShortcut());
            fresh.Save(settingsPath);

            var reloaded = WardType.Core.Configuration.Preferences.Load(settingsPath);
            var loadedBinding = reloaded.GetShortcut(WardType.Core.Configuration.ShortcutIds.QuickCopyPassword);
            Assert.Equal(WardType.Core.Configuration.HotkeyModifiers.Control | WardType.Core.Configuration.HotkeyModifiers.Alt, loadedBinding.Modifiers);
            Assert.Equal((uint)0x43, loadedBinding.VirtualKey);

            // Reset single shortcut back to default
            reloaded.ResetAppShortcut(WardType.Core.Configuration.ShortcutIds.QuickCopyPassword);
            Assert.False(reloaded.IsShortcutCustomized(WardType.Core.Configuration.ShortcutIds.QuickCopyPassword));
            Assert.False(reloaded.HasAnyCustomizedShortcut());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Preferences_ResetToDefaults_Restores_Settings_And_Respects_Cli_Flag()
    {
        var p = new WardType.Core.Configuration.Preferences
        {
            Cli = @"C:\Tools\WardTypeData\core\bw.exe",
            Language = "ja-JP",
            ThemeMode = "dark",
            Server = "https://vault.example.com",
            GitHubMirror = "https://proxy.example.com/",
            DefaultAutoTypeSequence = "{USERNAME}{ENTER}{DELAY 300}{PASSWORD}{ENTER}",
            HideQuickAccessOnBlur = false,
            DefaultFillPreset = FillPreset.FillAndSubmit,
            AutoSubmitEnter = true,
            AutoCheckUpdates = false,
            Delay = 250
        };
        p.Bindings[@"C:\App\Demo.exe"] = "entry-1";
        p.SetAppShortcut(WardType.Core.Configuration.ShortcutIds.QuickCopyPassword, WardType.Core.Configuration.HotkeyModifiers.Control | WardType.Core.Configuration.HotkeyModifiers.Alt, 0x43);

        p.ResetToDefaults(clearCliPath: false);
        Assert.Equal(@"C:\Tools\WardTypeData\core\bw.exe", p.Cli);
        Assert.Equal(WardType.Core.Localization.I18n.AutoCode, p.Language);
        Assert.Equal("system", p.ThemeMode);
        Assert.Equal("https://vault.bitwarden.com", p.Server);
        Assert.Equal(string.Empty, p.GitHubMirror);
        Assert.Equal(AutoTypeSequence.DefaultSequence, p.DefaultAutoTypeSequence);
        Assert.True(p.HideQuickAccessOnBlur);
        Assert.Equal(FillPreset.SmartSequence, p.EffectiveDefaultFillPreset);
        Assert.False(p.AutoSubmitEnter);
        Assert.True(p.AutoCheckUpdates);
        Assert.Equal(120, p.Delay);
        Assert.Empty(p.Bindings);
        Assert.False(p.HasAnyCustomizedShortcut());

        p.ResetToDefaults(clearCliPath: true);
        Assert.Null(p.Cli);
        Assert.False(p.AlwaysRunAsAdmin);
    }

    [Theory]
    [InlineData("""{"AutoSubmitEnter":true}""", FillPreset.FillAndSubmit)]
    [InlineData("""{"AutoSubmitEnter":false}""", FillPreset.SmartSequence)]
    [InlineData("""{"DefaultFillPreset":99,"AutoSubmitEnter":true}""", FillPreset.SmartSequence)]
    public void Preferences_Loads_And_Persists_Default_Fill_Mode(string json, FillPreset expected)
    {
        var directory = Directory.CreateTempSubdirectory("vt-fill-preset-");
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            File.WriteAllText(path, json);
            var preferences = WardType.Core.Configuration.Preferences.Load(path);
            Assert.Equal(expected, preferences.EffectiveDefaultFillPreset);
            preferences.DefaultFillPreset = FillPreset.TotpOnly;
            preferences.Save(path);
            var reloaded = WardType.Core.Configuration.Preferences.Load(path);
            Assert.Equal(FillPreset.TotpOnly, reloaded.EffectiveDefaultFillPreset);
            Assert.False(reloaded.AutoSubmitEnter);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void Preferences_AlwaysRunAsAdmin_Persists_And_Resets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "vt-admin-pref-" + Guid.NewGuid().ToString("N"));
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            var prefs = new WardType.Core.Configuration.Preferences { AlwaysRunAsAdmin = true };
            prefs.Save(settingsPath);

            var reloaded = WardType.Core.Configuration.Preferences.Load(settingsPath);
            Assert.True(reloaded.AlwaysRunAsAdmin);

            reloaded.ResetToDefaults(clearCliPath: false);
            Assert.False(reloaded.AlwaysRunAsAdmin);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task AutoTypeSequence_Honors_Global_Default_Template_Without_Duplicating_Enter()
    {
        var creds = new ResolvedCredentials("alice", "s3cr3t", _ => Task.FromResult("654321"));

        var steps = await AutoTypeSequence.CompileAsync(
            FillPreset.SmartSequence,
            customRuleSequence: null,
            autoSubmitByDefault: true,
            creds,
            CancellationToken.None,
            globalDefaultSequence: "{USERNAME}{ENTER}{PASSWORD}{ENTER}");

        // Should NOT duplicate trailing {ENTER} even when autoSubmitByDefault is true
        Assert.Equal(4, steps.Count);
        Assert.Equal(new TextAutoTypeStep("alice", false), steps[0]);
        Assert.Equal(new KeyAutoTypeStep(SpecialKey.Enter), steps[1]);
        Assert.Equal(new TextAutoTypeStep("s3cr3t", true), steps[2]);
        Assert.Equal(new KeyAutoTypeStep(SpecialKey.Enter), steps[3]);

        // Rule-specific custom sequence still overrides global default
        var ruleOverride = await AutoTypeSequence.CompileAsync(
            FillPreset.SmartSequence,
            customRuleSequence: "{PASSWORD}{ENTER}",
            autoSubmitByDefault: false,
            creds,
            CancellationToken.None,
            globalDefaultSequence: "{USERNAME}{ENTER}{PASSWORD}");
        Assert.Equal(2, ruleOverride.Count);
        Assert.Equal(new TextAutoTypeStep("s3cr3t", true), ruleOverride[0]);

        // Whitespace inside/around trailing { enter } still suppresses duplicate Enter
        var wsEnter = await AutoTypeSequence.CompileAsync(
            FillPreset.SmartSequence,
            customRuleSequence: "{USERNAME}{ tab }{PASSWORD}{ enter }",
            autoSubmitByDefault: true,
            creds,
            CancellationToken.None);
        Assert.Equal(4, wsEnter.Count);
        Assert.Equal(new KeyAutoTypeStep(SpecialKey.Enter), wsEnter[3]);

        var trailingSpaceEnter = await AutoTypeSequence.CompileAsync(
            FillPreset.FillAndSubmit,
            customRuleSequence: "{USERNAME}{ tab }{PASSWORD}{ enter } ",
            autoSubmitByDefault: true,
            creds,
            CancellationToken.None);
        Assert.Equal(5, trailingSpaceEnter.Count);
        Assert.Equal(new KeyAutoTypeStep(SpecialKey.Enter), Assert.Single(trailingSpaceEnter.OfType<KeyAutoTypeStep>(), k => k.Key == SpecialKey.Enter));
        Assert.Equal(new TextAutoTypeStep(" ", false), trailingSpaceEnter[4]);
    }

    [Fact]
    public void CandidateRanker_Uses_Highest_Tier_Rule_CustomSequence_Under_LocalMemory()
    {
        var window = new WindowContext
        {
            Platform = DesktopPlatform.Windows,
            ExecutablePath = @"C:\Apps\ERP\erp.exe",
            ExecutableName = "erp.exe",
            WindowTitle = "Portal"
        };

        DesktopUriRule.TryParse("wardtype://win/Portal?field=title&match=exact&seq=%7BUSERNAME%7D", out var titleRule);
        DesktopUriRule.TryParse("wardtype://win/erp.exe?field=exe&seq=%7BPASSWORD%7D%7BENTER%7D", out var exeRule);
        Assert.NotNull(titleRule);
        Assert.NotNull(exeRule);

        var entry = new LoginSummary
        {
            Id = "id-1",
            Name = "ERP",
            Username = "u",
            DesktopRules = new List<DesktopUriRule> { titleRule!, exeRule! }
        };

        // Even with LocalMemory giving max priority and lower-tier Title listed first, Exe rule's sequence wins
        var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Apps\ERP\erp.exe"] = entry.CompositeKey
        };
        var ranked = CandidateRanker.RankAndFilter(new[] { entry }, window, bindings, searchQuery: null);
        Assert.Single(ranked);
        Assert.Equal("{PASSWORD}{ENTER}", ranked[0].CustomSequence);
    }

    [Fact]
    public void TotpGenerator_Rejects_Unknown_Algorithm_And_Internal_Padding_And_Handles_Negative_Epoch()
    {
        Assert.False(TotpGenerator.TryCompute(
            "otpauth://totp/Acme:alice?secret=JBSWY3DPEHPK3PXP&algorithm=MD5",
            DateTimeOffset.UnixEpoch,
            out _));
        Assert.False(TotpGenerator.TryCompute("JBSW=3DPEHPK3PXP", DateTimeOffset.UnixEpoch, out _));

        Assert.True(TotpGenerator.TryCompute(
            "JBSWY3DPEHPK3PXP",
            DateTimeOffset.FromUnixTimeSeconds(-1),
            out var snap));
        Assert.NotNull(snap);
        Assert.Equal(6, snap!.Code.Length);
        Assert.InRange(snap.RemainingSeconds, 1, 30);
    }

    [Fact]
    public void QuickUnlockStore_Validates_Pin_And_Handles_Corrupt_Envelope_And_Count()
    {
        var dir = Directory.CreateTempSubdirectory("wt-qu-edge-");
        try
        {
            var store = new QuickUnlockStore(dir.FullName);
            Assert.Throws<ArgumentException>(() => store.EnrollPin("", "S1"));
            Assert.Throws<ArgumentException>(() => store.EnrollPin("   ", "S1"));

            store.EnrollPin("1234", "S1");
            Assert.Equal(1, store.EnrolledAccountCount);

            // Corrupt quick-pin.bin -> EnrolledAccountCount auto-clears and reports 0
            File.WriteAllText(Path.Combine(dir.FullName, "quick-pin.bin"), "{not-json");
            Assert.Equal(0, store.EnrolledAccountCount);
            Assert.False(store.HasPinConfigured);
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void Preferences_Does_Not_Mutate_Cli_On_Save_And_Preserves_Corrupt_Backup()
    {
        var dir = Directory.CreateTempSubdirectory("wt-pref-edge-");
        try
        {
            string settingsPath = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(settingsPath, "{corrupt-json");

            var loaded = WardType.Core.Configuration.Preferences.Load(settingsPath);
            Assert.NotNull(loaded);
            Assert.Contains(dir.GetFiles("settings.json.corrupt-*"), _ => true);

            string outsideCli = Path.Combine(dir.FullName, "external", "bw.exe");
            var prefs = new WardType.Core.Configuration.Preferences { Cli = outsideCli };
            prefs.Save(settingsPath);
            Assert.Equal(outsideCli, prefs.Cli);
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch { }
        }
    }
}
