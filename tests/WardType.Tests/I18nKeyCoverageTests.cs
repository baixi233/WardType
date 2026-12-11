using System.Text.RegularExpressions;
using WardType.Core.Localization;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// Guards every literal <c>I18n.Get</c>/<c>I18n.Format</c> call site in the app: a misspelled key would
/// otherwise silently render the raw key (or English) in any language. Keys built at runtime (for example
/// from ShortcutRegistry ids) are not literals and are intentionally out of scope.
/// </summary>
[Collection("GlobalI18n")]
public sealed class I18nKeyCoverageTests
{
    private static readonly Regex KeyCall = new(
        "I18n\\.(?:Get|Format)\\(\\s*\"(?<key>[^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void Every_Literal_I18n_Key_Exists_In_The_BuiltIn_Catalog()
    {
        var known = new HashSet<string>(I18n.BuiltInKeys, StringComparer.Ordinal);
        Assert.NotEmpty(known);

        var missing = new List<string>();
        foreach (var file in EnumerateSourceFiles())
        {
            string text = File.ReadAllText(file);
            foreach (Match match in KeyCall.Matches(text))
            {
                string key = match.Groups["key"].Value;
                if (!known.Contains(key))
                    missing.Add($"{Path.GetFileName(file)}: {key}");
            }
        }

        Assert.True(missing.Count == 0,
            "Literal I18n keys missing from the built-in catalog:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    private static IEnumerable<string> EnumerateSourceFiles()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "WardType.Core")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        string srcRoot = Path.Combine(dir!.FullName, "src");
        return Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                           !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }
}
