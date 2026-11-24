using WardType.Core.AutoType;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Core.Security;
using Xunit;

namespace WardType.Tests;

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
        Assert.Equal(new TextAutoTypeStep("654321", false), steps[5]);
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
            store.EnrollPin("2580", "session-secret-token-xyz");
            Assert.True(store.HasPinConfigured);
            Assert.Equal("session-secret-token-xyz", store.UnlockWithPin("2580"));

            Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0001"));
            Assert.True(store.HasPinConfigured);
            Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0002"));
            Assert.True(store.HasPinConfigured);
            Assert.Throws<InvalidOperationException>(() => store.UnlockWithPin("0003"));
            Assert.False(store.HasPinConfigured); // Wiped on 3rd failure!
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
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

            store.Clear();
            Assert.False(store.HasSavedCredentials);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Preferences_MigrateLegacyPortableLayout_ConsolidatesAllDataAndFixesCliPath()
    {
        string legacyAppDir = Path.Combine(Path.GetTempPath(), "vt-migrate-app-" + Guid.NewGuid().ToString("N"));
        string dataDir = Path.Combine(legacyAppDir, "data");
        string relocatedDataDir = Path.Combine(Path.GetTempPath(), "vt-migrate-relocated-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(legacyAppDir);
        try
        {
            // 1. Fresh directory with no legacy files should NOT create an empty data/ folder.
            Assert.False(WardType.Core.Configuration.Preferences.MigrateLegacyPortableLayout(legacyAppDir, dataDir));
            Assert.False(Directory.Exists(dataDir));

            // 2. Populate legacy root-level layout (settings.json with absolute core path, credentials, pin, core, vault, locales)
            string legacyCoreExe = Path.Combine(legacyAppDir, "core", "v2026.11.0-abc123", "bw.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyCoreExe)!);
            File.WriteAllText(legacyCoreExe, "stub-bw");

            string legacyVaultData = Path.Combine(legacyAppDir, "vault", "data.json");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyVaultData)!);
            File.WriteAllText(legacyVaultData, "{\"encrypted\":true}");

            string legacyLocale = Path.Combine(legacyAppDir, "locales", "de-DE.json");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyLocale)!);
            File.WriteAllText(legacyLocale, "{\"code\":\"de-DE\",\"name\":\"Deutsch\",\"translations\":{}}");

            File.WriteAllText(Path.Combine(legacyAppDir, "credentials.bin"), "enc-creds");
            File.WriteAllText(Path.Combine(legacyAppDir, "quick-pin.bin"), "enc-pin");

            // Intentionally write an absolute path pointing at legacyAppDir\core\... to verify path rewrite during migration
            string legacySettingsJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                Cli = legacyCoreExe,
                Server = "https://vault.example.test"
            });
            File.WriteAllText(Path.Combine(legacyAppDir, "settings.json"), legacySettingsJson);

            // 3. Run one-time migration into unified data/ directory
            Assert.True(WardType.Core.Configuration.Preferences.MigrateLegacyPortableLayout(legacyAppDir, dataDir));

            Assert.True(File.Exists(Path.Combine(dataDir, "settings.json")));
            Assert.True(File.Exists(Path.Combine(dataDir, "credentials.bin")));
            Assert.True(File.Exists(Path.Combine(dataDir, "quick-pin.bin")));
            Assert.True(File.Exists(Path.Combine(dataDir, "core", "v2026.11.0-abc123", "bw.exe")));
            Assert.True(File.Exists(Path.Combine(dataDir, "vault", "data.json")));
            Assert.True(File.Exists(Path.Combine(dataDir, "locales", "de-DE.json")));

            // Old root paths should have been moved out cleanly
            Assert.False(File.Exists(Path.Combine(legacyAppDir, "settings.json")));
            Assert.False(File.Exists(Path.Combine(legacyAppDir, "credentials.bin")));
            Assert.False(Directory.Exists(Path.Combine(legacyAppDir, "core")));
            Assert.False(Directory.Exists(Path.Combine(legacyAppDir, "vault")));

            // Loaded settings should point to the migrated data\core\...\bw.exe and be stored as a relative path on disk
            var migratedPrefs = WardType.Core.Configuration.Preferences.Load(Path.Combine(dataDir, "settings.json"));
            Assert.Equal("https://vault.example.test", migratedPrefs.Server);
            Assert.Equal(Path.Combine(dataDir, "core", "v2026.11.0-abc123", "bw.exe"), migratedPrefs.Cli);
            string migratedRawJson = File.ReadAllText(Path.Combine(dataDir, "settings.json"));
            Assert.DoesNotContain(legacyAppDir.Replace("\\", "\\\\"), migratedRawJson, StringComparison.OrdinalIgnoreCase);

            // 4. Subsequent migration call is a clean idempotent no-op
            Assert.False(WardType.Core.Configuration.Preferences.MigrateLegacyPortableLayout(legacyAppDir, dataDir));

            // 5. Moving ONLY the data/ folder elsewhere keeps relative CLI resolution working
            Directory.Move(dataDir, relocatedDataDir);
            var afterMovePrefs = WardType.Core.Configuration.Preferences.Load(Path.Combine(relocatedDataDir, "settings.json"));
            Assert.Equal(Path.Combine(relocatedDataDir, "core", "v2026.11.0-abc123", "bw.exe"), afterMovePrefs.Cli);
        }
        finally
        {
            if (Directory.Exists(legacyAppDir)) Directory.Delete(legacyAppDir, true);
            if (Directory.Exists(relocatedDataDir)) Directory.Delete(relocatedDataDir, true);
        }
    }
}
