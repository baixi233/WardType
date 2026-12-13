using Xunit;

namespace WardType.Tests;

/// <summary>
/// <c>packaging/THIRD-PARTY-NOTICES.txt</c> is the single source for the notices embedded into
/// <c>WardType.exe</c>, so its presence and content is the only machine-checkable part of the
/// license obligation.
/// </summary>
public class PackagingNoticesTests
{
    [Fact]
    public void ThirdPartyNoticesFileExistsAndCoversBundledComponents()
    {
        string repoRoot = FindRepoRoot();
        string noticesPath = Path.Combine(repoRoot, "packaging", "THIRD-PARTY-NOTICES.txt");

        var file = new FileInfo(noticesPath);
        Assert.True(file.Exists, $"Missing third-party notices file at {noticesPath}");
        Assert.True(file.Length > 5_000, $"Notices file looks truncated ({file.Length} bytes).");

        string text = File.ReadAllText(noticesPath);
        Assert.Contains("MIT License", text, StringComparison.Ordinal);
        Assert.Contains("BSD-3-Clause", text, StringComparison.Ordinal);
        foreach (string component in new[] { "Avalonia", "Semi.Avalonia", "SkiaSharp", "ANGLE" })
            Assert.Contains(component, text, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedNoticesResourceMatchesPackagingFile()
    {
        using var stream = typeof(WardType.App.Views.ThirdPartyNoticesDialog).Assembly
            .GetManifestResourceStream(WardType.App.Views.ThirdPartyNoticesDialog.NoticesResourceName);
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream!);
        string embedded = reader.ReadToEnd().Replace("\r\n", "\n");
        string onDisk = File.ReadAllText(Path.Combine(FindRepoRoot(), "packaging", "THIRD-PARTY-NOTICES.txt"))
            .Replace("\r\n", "\n");

        Assert.Equal(onDisk, embedded);
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "WardType.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
