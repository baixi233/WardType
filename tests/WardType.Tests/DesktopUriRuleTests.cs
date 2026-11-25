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
        Assert.Contains("%3F", uri);
        Assert.Contains("%23", uri);
        Assert.Contains("seq={USERNAME}{TAB}{PASSWORD}{ENTER}", uri);
        Assert.True(DesktopUriRule.TryParse(uri, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal(trickyTitle, parsed!.Value);
        Assert.Equal(DesktopRuleField.Title, parsed.Field);
        Assert.Equal("{USERNAME}{TAB}{PASSWORD}{ENTER}", parsed.CustomSequence);
    }

    [Fact]
    public void BuildUri_Uses_Readable_Minimal_Escaping_And_RoundTrips_All_Delimiters()
    {
        // CJK titles, regex characters, and Auto-Type sequences remain readable in Bitwarden/Vaultwarden Web Vault
        string cjkUri = DesktopUriRule.BuildUri(DesktopPlatform.Windows, "财务系统登录", DesktopRuleField.Title);
        Assert.Equal("wardtype://win/财务系统登录?field=title", cjkUri);
        Assert.True(DesktopUriRule.TryParse(cjkUri, out var parsedCjk));
        Assert.Equal("财务系统登录", parsedCjk!.Value);

        string regexUri = DesktopUriRule.BuildUri(DesktopPlatform.Windows, "^Finance.*", DesktopRuleField.Title, RuleMatchKind.Regex);
        Assert.Equal("wardtype://win/^Finance.*?field=title&match=regex", regexUri);
        Assert.True(DesktopUriRule.TryParse(regexUri, out var parsedRegex));
        Assert.Equal("^Finance.*", parsedRegex!.Value);
        Assert.Equal(RuleMatchKind.Regex, parsedRegex.MatchKind);

        // Edge whitespace, '%', and sequence '&'/'#'/'%' still round-trip losslessly
        string edgeUri = DesktopUriRule.BuildUri(
            DesktopPlatform.Windows,
            " 100% Ready? #1/2 ",
            DesktopRuleField.Title,
            RuleMatchKind.Exact,
            "{USERNAME}{TAB}{FIELD:企业编码}{TAB}A&B#1%2{ENTER}");
        Assert.True(DesktopUriRule.TryParse(edgeUri, out var parsedEdge));
        Assert.Equal(" 100% Ready? #1/2 ", parsedEdge!.Value);
        Assert.Equal("{USERNAME}{TAB}{FIELD:企业编码}{TAB}A&B#1%2{ENTER}", parsedEdge.CustomSequence);

        // Legacy fully percent-encoded CJK URIs continue to parse identically
        Assert.True(DesktopUriRule.TryParse("wardtype://win/%E8%B4%A2%E5%8A%A1%E7%B3%BB%E7%BB%9F%E7%99%BB%E5%BD%95?field=title", out var legacyCjk));
        Assert.Equal("财务系统登录", legacyCjk!.Value);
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
