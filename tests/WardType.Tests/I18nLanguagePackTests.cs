using System.Globalization;
using System.Text;
using System.Text.Json;
using WardType.App.Services;
using WardType.Core.Localization;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WardType.Tests;

[Collection("GlobalI18n")]
public sealed class I18nLanguagePackTests
{
    [Theory]
    [InlineData("https://example.com", "https://example.com/locales")]
    [InlineData("https://example.com:443/pro/activate/", "https://example.com/locales")]
    [InlineData("https://example.com:8443/pro/request?campaign=test#form", "https://example.com:8443/locales")]
    [InlineData("", null)]
    [InlineData("http://example.com/request", null)]
    [InlineData("https://user@example.com/request", null)]
    public void LanguageDownloadPageUsesTheConfiguredHttpsSite(string configuredUrl, string? expected)
    {
        var requestPage = WardTypeSite.ParseRequestUrl(configuredUrl);
        Assert.Equal(expected, WardTypeSite.GetLocalesPage(requestPage)?.AbsoluteUri);
    }

    [Fact]
    public void Unknown_Keys_Return_The_Key_Without_Throwing()
    {
        // Get/Format must never throw for a key that is absent from both the active pack and the catalog.
        Assert.Equal("i18n.test.missing", I18n.Get("i18n.test.missing"));
        Assert.Equal("i18n.test.missing", I18n.Format("i18n.test.missing", "arg"));
    }

    [Fact]
    public void Auto_Mode_Detects_Common_System_Languages_And_Switches_Live()
    {
        try
        {
            I18n.ResetToBuiltInPacks();

            I18n.Configure(I18n.AutoCode, new CultureInfo("zh-CN"));
            Assert.Equal(I18n.ZhCnCode, I18n.ActiveCode);
            Assert.Equal("保管库", I18n.Get("navigation.vault"));

            I18n.Configure(I18n.AutoCode, new CultureInfo("zh-TW"));
            Assert.Equal(I18n.ZhTwCode, I18n.ActiveCode);
            Assert.Equal("保管庫", I18n.Get("navigation.vault"));

            I18n.Configure(I18n.AutoCode, new CultureInfo("en-US"));
            Assert.Equal(I18n.EnUsCode, I18n.ActiveCode);
            Assert.Equal("Vault", I18n.Get("navigation.vault"));

            I18n.Configure(I18n.AutoCode, new CultureInfo("ja-JP"));
            Assert.Equal(I18n.JaJpCode, I18n.ActiveCode);
            Assert.Equal("保管庫 (Vault)", I18n.Get("navigation.vault"));
        }
        finally
        {
            I18n.ResetToBuiltInPacks();
            I18n.Configure(I18n.ZhCnCode);
        }
    }

    [Fact]
    public void Exports_BuiltIn_SingleLanguage_Packs_And_Loads_Custom_External_Pack()
    {
        string tempLocalesDir = Path.Combine(Path.GetTempPath(), "vt-locales-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            I18n.ResetToBuiltInPacks();

            // 1. Export the 4 default built-in common single-language packs
            var exported = I18n.ExportDefaultLanguagePacks(tempLocalesDir);
            Assert.Equal(4, exported.Count);
            Assert.True(File.Exists(Path.Combine(tempLocalesDir, "zh-CN.json")));
            Assert.True(File.Exists(Path.Combine(tempLocalesDir, "zh-TW.json")));
            Assert.True(File.Exists(Path.Combine(tempLocalesDir, "en-US.json")));
            Assert.True(File.Exists(Path.Combine(tempLocalesDir, "ja-JP.json")));
            var english = JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(Path.Combine(tempLocalesDir, "en-US.json")))!;
            foreach (string path in exported)
            {
                var pack = JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(path))!;
                Assert.Equal(english.Translations.Keys.ToArray(), pack.Translations.Keys.ToArray());
                Assert.All(pack.Translations.Keys, key => Assert.Matches(@"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$", key));
                Assert.Contains("settings.auto_type.default_fill_mode", pack.Translations.Keys);
                Assert.Contains("cli.find_available_versions", pack.Translations.Keys);
                Assert.Contains("rules.advanced_options", pack.Translations.Keys);
                Assert.Contains("settings.language_packs.download_more", pack.Translations.Keys);
            }
            Assert.Equal("Password", english.Translations["vault.password"]);
            Assert.Equal("Password", english.Translations["generator.random_password"]);
            Assert.Equal("Password", english.Translations["entry.login_password"]);
            var traditional = JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(Path.Combine(tempLocalesDir, "zh-TW.json")))!;
            Assert.Equal("儲存", traditional.Translations["common.save"]);
            I18n.Configure(I18n.JaJpCode);
            Assert.Equal("GitHub ダウンロード経路：mirror", I18n.Format("cli.github_download_route", "mirror"));
            Assert.Equal("安全にコピーしました（30 秒後にクリップボードを自動消去します）。",
                I18n.Format("generator.copied_securely_clipboard_clears_s", 30));

            // 2. Drop a standalone custom single-language pack (German: de-DE.json) into locales/
            string dePackPath = Path.Combine(tempLocalesDir, "de-DE.json");
            string deJson = """
            {
              "code": "de-DE",
              "name": "Deutsch (German)",
              "translations": {
                "navigation.vault": "Tresor",
                "navigation.core_cli": "CLI-Verwaltung",
                "navigation.settings": "Einstellungen",
                "vault.login_count": "{0} Anmeldungen",
                "vault.password": "Tresorpasswort",
                "generator.random_password": "Zufallspasswort",
                "entry.login_password": "Anmeldepasswort"
              }
            }
            """;
            File.WriteAllText(dePackPath, deJson, new UTF8Encoding(false));

            var loaded = I18n.LoadExternalLanguagePacks(tempLocalesDir);
            Assert.Equal(5, loaded.LoadedCount); // 4 exported defaults + 1 custom de-DE.json
            Assert.Empty(loaded.InvalidFiles);

            var options = I18n.GetSupportedOptions();
            Assert.Contains(options, o => o.Code == "de-DE" && o.NativeLabel.Contains("Deutsch"));

            // 3. Auto-detection matches external pack when OS culture is de-DE or de-AT
            I18n.Configure(I18n.AutoCode, new CultureInfo("de-AT"));
            Assert.Equal("de-DE", I18n.ActiveCode);
            Assert.Equal("Tresor", I18n.Get("navigation.vault"));
            Assert.Equal("CLI-Verwaltung", I18n.Get("navigation.core_cli"));
            Assert.Equal("12 Anmeldungen", I18n.Format("vault.login_count", 12));
            Assert.Equal("Tresorpasswort", I18n.Get("vault.password"));
            Assert.Equal("Zufallspasswort", I18n.Get("generator.random_password"));
            Assert.Equal("Anmeldepasswort", I18n.Get("entry.login_password"));

            // Untranslated keys in custom pack cleanly fall back to English (en-US)
            Assert.Equal("Ready", I18n.Get("common.status.ready"));
        }
        finally
        {
            I18n.ResetToBuiltInPacks();
            I18n.Configure(I18n.ZhCnCode);
            if (Directory.Exists(tempLocalesDir))
                Directory.Delete(tempLocalesDir, recursive: true);
        }
    }

    [Fact]
    public void External_Locales_Files_Override_BuiltIn_Four_Languages_Partially_Or_Fully()
    {
        string tempLocalesDir = Path.Combine(Path.GetTempPath(), "vt-locales-override-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempLocalesDir);
        try
        {
            I18n.ResetToBuiltInPacks();

            // 1. Partial override of built-in zh-CN without specifying "name"
            File.WriteAllText(Path.Combine(tempLocalesDir, "zh-CN.json"), """
            {
              "code": "zh-CN",
              "translations": {
                "navigation.vault": "我的密码箱"
              }
            }
            """, new UTF8Encoding(false));

            // 2. Partial override of built-in en-US uses only known identifiers
            File.WriteAllText(Path.Combine(tempLocalesDir, "en-US.json"), """
            {
              "code": "en-US",
              "translations": {
                "navigation.vault": "My Secrets",
                "Password": "Unused English text key",
                "密码": "Unused Chinese text key"
              }
            }
            """, new UTF8Encoding(false));

            // 3. Partial override of built-in ja-JP
            File.WriteAllText(Path.Combine(tempLocalesDir, "ja-JP.json"), """
            {
              "code": "ja-JP",
              "translations": {
                "navigation.vault": "マイ金庫"
              }
            }
            """, new UTF8Encoding(false));

            var loaded = I18n.LoadExternalLanguagePacks(tempLocalesDir);
            Assert.Equal(3, loaded.LoadedCount);
            Assert.Empty(loaded.InvalidFiles);

            // Verify zh-CN override + fallback to built-in for untouched keys + preserved display name
            I18n.Configure(I18n.ZhCnCode);
            Assert.Equal("我的密码箱", I18n.Get("navigation.vault"));
            Assert.Equal("核心管理", I18n.Get("navigation.core_cli"));
            var zhOpt = I18n.GetSupportedOptions().First(o => o.Code == I18n.ZhCnCode);
            Assert.Contains("简体中文", zhOpt.NativeLabel);

            I18n.Configure(I18n.EnUsCode);
            Assert.Equal("My Secrets", I18n.Get("navigation.vault"));
            Assert.Equal("Core CLI", I18n.Get("navigation.core_cli"));
            Assert.Equal("Password", I18n.Get("vault.password"));
            Assert.Equal("Password", I18n.Get("generator.random_password"));
            Assert.Equal("Password", I18n.Get("entry.login_password"));
            var english = Assert.Single(I18n.GetRegisteredPacks(), pack => pack.Code == I18n.EnUsCode);
            Assert.DoesNotContain("Password", english.Translations.Keys);
            Assert.DoesNotContain("密码", english.Translations.Keys);

            // Verify ja-JP override + built-in fallback
            I18n.Configure(I18n.JaJpCode);
            Assert.Equal("マイ金庫", I18n.Get("navigation.vault"));
            Assert.Equal("コア管理 (CLI)", I18n.Get("navigation.core_cli"));
        }
        finally
        {
            I18n.ResetToBuiltInPacks();
            I18n.Configure(I18n.ZhCnCode);
            if (Directory.Exists(tempLocalesDir))
                Directory.Delete(tempLocalesDir, recursive: true);
        }
    }

    [Fact]
    public void Invalid_Packs_Are_Reported_And_Keep_The_Last_Usable_Active_Language()
    {
        var directory = Directory.CreateTempSubdirectory("vt-invalid-locales-");
        try
        {
            I18n.ResetToBuiltInPacks();
            string german = Path.Combine(directory.FullName, "de-DE.json");
            File.WriteAllText(german, """{"translations":{"navigation.vault":"Tresor"}}""");
            Assert.Equal(1, I18n.LoadExternalLanguagePacks(directory.FullName).LoadedCount);
            I18n.Configure("de-DE");

            File.WriteAllText(german, """{"translations":{"保管库":"Alt","navigation.vault":" "}}""");
            File.WriteAllText(Path.Combine(directory.FullName, "it-IT.json"), """{"translations":null}""");
            File.WriteAllText(Path.Combine(directory.FullName, "fr-FR.json"), """{"translations":{"navigation.vault":"Coffre"}}""");

            var loaded = I18n.LoadExternalLanguagePacks(directory.FullName);
            Assert.Equal(1, loaded.LoadedCount);
            Assert.Equal(new[] { "de-DE.json", "it-IT.json" }, loaded.InvalidFiles.ToArray());
            Assert.DoesNotContain(I18n.GetSupportedOptions(), option => option.Code == "it-IT");
            Assert.Contains(I18n.GetSupportedOptions(), option => option.Code == "fr-FR");
            Assert.Equal("de-DE", I18n.ActiveCode);
            Assert.Equal("de-DE", I18n.ConfiguredCode);
            Assert.Equal("Tresor", I18n.Get("navigation.vault"));

            File.WriteAllText(german, """{"translations":{"navigation.vault":"Datentresor"}}""");
            File.Delete(Path.Combine(directory.FullName, "it-IT.json"));
            Assert.Empty(I18n.LoadExternalLanguagePacks(directory.FullName).InvalidFiles);
            Assert.Equal("Datentresor", I18n.Get("navigation.vault"));
        }
        finally
        {
            I18n.ResetToBuiltInPacks();
            I18n.Configure(I18n.ZhCnCode);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Export_Writes_Only_Missing_Templates_And_Reports_New_Files()
    {
        var directory = Directory.CreateTempSubdirectory("vt-locale-export-");
        try
        {
            string english = Path.Combine(directory.FullName, "en-US.json");
            const string custom = """{"translations":{"navigation.vault":"My Secrets"}}""";
            File.WriteAllText(english, custom);
            Assert.Equal(3, I18n.ExportDefaultLanguagePacks(directory.FullName).Count);
            Assert.Equal(custom, File.ReadAllText(english));
            Assert.Empty(I18n.ExportDefaultLanguagePacks(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
