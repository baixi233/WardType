using System.Diagnostics;
using WardType.Core.Rules;
using Xunit;

namespace WardType.Tests;

public sealed class DesktopUriRuleTests
{
    [Fact]
    public void Parses_Plan_Examples_And_Legacy_Shorthand_Accurately()
    {
        Assert.True(DesktopUriRule.TryParse("wardtype://win/example-client.exe", out var winExe));
        Assert.NotNull(winExe);
        Assert.Equal(DesktopPlatform.Windows, winExe!.Platform);
        Assert.Equal("example-client.exe", winExe.Value);
        Assert.Equal(DesktopRuleField.Unspecified, winExe.Field);
        Assert.Equal(RuleMatchKind.Exact, winExe.MatchKind);

        Assert.True(DesktopUriRule.TryParse("wardtype://mac/com.example.client", out var macBundle));
        Assert.NotNull(macBundle);
        Assert.Equal(DesktopPlatform.MacOS, macBundle!.Platform);
        Assert.Equal("com.example.client", macBundle.Value);

        Assert.True(DesktopUriRule.TryParse("wardtype://win/财务系统登录", out var cjkTitle));
        Assert.NotNull(cjkTitle);
        Assert.Equal("财务系统登录", cjkTitle!.Value);

        Assert.True(DesktopUriRule.TryParse("wardtype://win/%5EFinance.%2A?field=title&match=regex", out var regexRule));
        Assert.NotNull(regexRule);
        Assert.Equal(DesktopPlatform.Windows, regexRule!.Platform);
        Assert.Equal("^Finance.*", regexRule.Value);
        Assert.Equal(DesktopRuleField.Title, regexRule.Field);
        Assert.Equal(RuleMatchKind.Regex, regexRule.MatchKind);
    }

    [Fact]
    public void Preserves_Encoded_Slashes_Spaces_And_Special_Chars_Without_Uri_Path_Corruption()
    {
        const string trickyTitle = "PR #42 / Review ? Stage=Prod & Admin";
        string uri = DesktopUriRule.BuildUri(
            DesktopPlatform.Windows,
            trickyTitle,
            DesktopRuleField.Title,
            RuleMatchKind.Exact,
            "{USERNAME}{TAB}{PASSWORD}{ENTER}");

        Assert.Contains("%2F", uri);
        Assert.True(DesktopUriRule.TryParse(uri, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal(trickyTitle, parsed!.Value);
        Assert.Equal(DesktopRuleField.Title, parsed.Field);
        Assert.Equal("{USERNAME}{TAB}{PASSWORD}{ENTER}", parsed.CustomSequence);
    }

    [Theory]
    [InlineData("wardtype://win/%5EFinance.%2A?match=regex")] // Missing explicit field for regex!
    [InlineData("wardtype://win/[unclosed-regex?field=title&match=regex")] // Invalid regex syntax!
    [InlineData("wardtype://win/com.foo.bar?field=bundle")] // Unsupported field on Windows!
    [InlineData("https://example.com/login")] // Standard website URI, not wardtype://
    [InlineData("wardtype://unknown/app.exe")]
    [InlineData("wardtype://win/")]
    public void Rejects_Invalid_Or_Unsupported_Rules(string raw)
    {
        Assert.False(DesktopUriRule.TryParse(raw, out _));
    }

    [Fact]
    public void Catastrophic_Backtracking_Regex_Times_Out_Safely_And_Skips()
    {
        const string evilPattern = "^(a+)+$";
        string maliciousInput = new string('a', 40) + "!";

        var sw = Stopwatch.StartNew();
        bool matched = DesktopUriRule.EvaluateText(maliciousInput, evilPattern, RuleMatchKind.Regex, ignoreCase: false);
        sw.Stop();

        Assert.False(matched);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Regex timeout took too long: {sw.Elapsed}");
    }
}
