using System.Globalization;
using System.Text;
using System.Text.Json;
using WardType.App.Services;
using WardType.Core.Localization;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WardType.Tests;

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
    public void Auto_Mode_Detects_Common_System_Languages_And_Switches_Live()
    {
        try
        {
            I18n.ResetToBuiltInPacks();

            I18n.Configure(I18n.AutoCode, new CultureInfo("zh-CN"));
            Assert.Equal(I18n.ZhCnCode, I18n.ActiveCode);
            Assert.Equal("保管库", I18n.S("保管库", "Vault"));

            I18n.Configure(I18n.AutoCode, new CultureInfo("zh-TW"));
            Assert.Equal(I18n.ZhTwCode, I18n.ActiveCode);
            Assert.Equal("保管庫", I18n.S("保管库", "Vault"));

            I18n.Configure(I18n.AutoCode, new CultureInfo("en-US"));
            Assert.Equal(I18n.EnUsCode, I18n.ActiveCode);
            Assert.Equal("Vault", I18n.S("保管库", "Vault"));

            I18n.Configure(I18n.AutoCode, new CultureInfo("ja-JP"));
            Assert.Equal(I18n.JaJpCode, I18n.ActiveCode);
            Assert.Equal("保管庫 (Vault)", I18n.S("保管库", "Vault"));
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
            var exported = I18n.ExportDefaultLanguagePacks(tempLocalesDir, overwrite: true);
            Assert.Equal(4, exported.Count);
            Assert.True(File.Exists(Path.Combine(tempLocalesDir, "zh-CN.json")));
            Assert.True(File.Exists(Path.Combine(tempLocalesDir, "zh-TW.json")));
            Assert.True(File.Exists(Path.Combine(tempLocalesDir, "en-US.json")));
            Assert.True(File.Exists(Path.Combine(tempLocalesDir, "ja-JP.json")));
            foreach (string path in exported)
            {
                var pack = JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(path))!;
                Assert.Contains("默认填充模式", pack.Translations.Keys);
                Assert.Contains("获取可下载版本", pack.Translations.Keys);
                Assert.Contains("高级选项", pack.Translations.Keys);
                Assert.Contains("下载其他语言", pack.Translations.Keys);
                Assert.DoesNotContain("填充密码后自动发送 Enter 提交登录", pack.Translations.Keys);
            }
            var traditional = JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(Path.Combine(tempLocalesDir, "zh-TW.json")))!;
            Assert.Equal("儲存", traditional.Translations["保存"]);
            I18n.Configure(I18n.JaJpCode);
            Assert.Equal("GitHub ダウンロード経路：mirror", I18n.Format("GitHub 下载通道：{0}", "GitHub download route: {0}", "mirror"));
            Assert.Equal("安全にコピーしました（30 秒後にクリップボードを自動消去します）。",
                I18n.Format("已安全复制（{0} 秒后自动清空剪贴板）。", "Copied securely (clipboard clears in {0}s).", 30));

            // 2. Drop a standalone custom single-language pack (German: de-DE.json) into locales/
            string dePackPath = Path.Combine(tempLocalesDir, "de-DE.json");
            string deJson = """
            {
              "code": "de-DE",
              "name": "Deutsch (German)",
              "translations": {
                "保管库": "Tresor",
                "核心管理": "CLI-Verwaltung",
                "偏好设置": "Einstellungen",
                "{0} 条登录记录": "{0} Anmeldungen"
              }
            }
            """;
            File.WriteAllText(dePackPath, deJson, new UTF8Encoding(false));

            int loaded = I18n.LoadExternalLanguagePacks(tempLocalesDir, notify: false);
            Assert.Equal(5, loaded); // 4 exported defaults + 1 custom de-DE.json

            var options = I18n.GetSupportedOptions();
            Assert.Contains(options, o => o.Code == "de-DE" && o.NativeLabel.Contains("Deutsch"));

            // 3. Auto-detection matches external pack when OS culture is de-DE or de-AT
            I18n.Configure(I18n.AutoCode, new CultureInfo("de-AT"));
            Assert.Equal("de-DE", I18n.ActiveCode);
            Assert.Equal("Tresor", I18n.S("保管库", "Vault"));
            Assert.Equal("CLI-Verwaltung", I18n.S("核心管理", "Core CLI"));
            Assert.Equal("12 Anmeldungen", I18n.Format("{0} 条登录记录", "{0} logins", 12));

            // Untranslated keys in custom pack cleanly fall back to English (en-US)
            Assert.Equal("Ready", I18n.S("就绪", "Ready"));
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
                "保管库": "我的密码箱"
              }
            }
            """, new UTF8Encoding(false));

            // 2. Partial override of built-in en-US using English key directly ("Vault")
            File.WriteAllText(Path.Combine(tempLocalesDir, "en-US.json"), """
            {
              "code": "en-US",
              "translations": {
                "Vault": "My Secrets"
              }
            }
            """, new UTF8Encoding(false));

            // 3. Partial override of built-in ja-JP
            File.WriteAllText(Path.Combine(tempLocalesDir, "ja-JP.json"), """
            {
              "code": "ja-JP",
              "translations": {
                "保管库": "マイ金庫"
              }
            }
            """, new UTF8Encoding(false));

            int loaded = I18n.LoadExternalLanguagePacks(tempLocalesDir, notify: false);
            Assert.Equal(3, loaded);

            // Verify zh-CN override + fallback to built-in for untouched keys + preserved display name
            I18n.Configure(I18n.ZhCnCode);
            Assert.Equal("我的密码箱", I18n.S("保管库", "Vault"));
            Assert.Equal("核心管理", I18n.S("核心管理", "Core CLI"));
            var zhOpt = I18n.GetSupportedOptions().First(o => o.Code == I18n.ZhCnCode);
            Assert.Contains("简体中文", zhOpt.NativeLabel);

            // Verify en-US override via English key + built-in fallback
            I18n.Configure(I18n.EnUsCode);
            Assert.Equal("My Secrets", I18n.S("保管库", "Vault"));
            Assert.Equal("Core CLI", I18n.S("核心管理", "Core CLI"));

            // Verify ja-JP override + built-in fallback
            I18n.Configure(I18n.JaJpCode);
            Assert.Equal("マイ金庫", I18n.S("保管库", "Vault"));
            Assert.Equal("コア管理 (CLI)", I18n.S("核心管理", "Core CLI"));
        }
        finally
        {
            I18n.ResetToBuiltInPacks();
            I18n.Configure(I18n.ZhCnCode);
            if (Directory.Exists(tempLocalesDir))
                Directory.Delete(tempLocalesDir, recursive: true);
        }
    }
}
