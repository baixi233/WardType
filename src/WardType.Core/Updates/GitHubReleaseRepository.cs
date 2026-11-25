using System.Reflection;
using System.Text.RegularExpressions;

namespace WardType.Core.Updates;

/// <summary>GitHub release URLs derived from a trusted repository selected at build time.</summary>
public sealed class GitHubReleaseRepository
{
    private const string WebOrigin = "https://github.com/";
    private const string ApiOrigin = "https://api.github.com/repos/";
    private static readonly Regex RepositoryName = new(
        @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z", RegexOptions.CultureInvariant);

    private GitHubReleaseRepository(string name)
    {
        RepositoryUrl = WebOrigin + name;
        ReleasesPageUrl = RepositoryUrl + "/releases";
        ReleasesApi = ApiOrigin + name + "/releases";
        ReleaseDownloads = ReleasesPageUrl + "/download/";
    }

    public string RepositoryUrl { get; }
    public string ReleasesPageUrl { get; }
    internal string ReleasesApi { get; }
    internal string ReleaseDownloads { get; }

    public static GitHubReleaseRepository? Parse(string? value)
    {
        string name = value?.Trim() ?? string.Empty;
        if (name.StartsWith(WebOrigin, StringComparison.OrdinalIgnoreCase))
            name = name[WebOrigin.Length..].TrimEnd('/');
        if (!RepositoryName.IsMatch(name) || name.EndsWith("/.", StringComparison.Ordinal) ||
            name.EndsWith("/..", StringComparison.Ordinal))
            return null;

        return new GitHubReleaseRepository(name);
    }

    internal static GitHubReleaseRepository? FromBuild(string key) =>
        Parse(typeof(GitHubReleaseRepository).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?.Value);

    internal bool AllowsDownload(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsoluteUri.StartsWith(ReleaseDownloads, StringComparison.OrdinalIgnoreCase);

    internal bool AllowsReleasePage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (string.Equals(uri.AbsoluteUri, ReleasesPageUrl, StringComparison.OrdinalIgnoreCase) ||
         uri.AbsoluteUri.StartsWith(ReleasesPageUrl + "/", StringComparison.OrdinalIgnoreCase));
}
