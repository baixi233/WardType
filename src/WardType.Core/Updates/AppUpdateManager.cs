using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WardType.Core.CoreManagement;
using WardType.Core.Localization;
using WardType.Core.Models;

namespace WardType.Core.Updates;

public sealed record AppUpdateAsset(
    string FileName,
    string DownloadUrl,
    long SizeBytes,
    string? Sha256Digest);

public sealed record AppReleaseInfo(
    string TagName,
    Version Version,
    string Title,
    string Body,
    string HtmlUrl,
    DateTimeOffset? PublishedAt,
    bool IsPrerelease,
    bool FromMirror,
    IReadOnlyList<AppUpdateAsset> Assets,
    AppUpdateAsset? Sha256SumsAsset)
{
    public DateOnly? LicenseReleaseDate { get; init; }

    public string DisplayLabel => PublishedAt.HasValue
        ? $"v{Version}  ·  {PublishedAt.Value.ToLocalTime():yyyy-MM-dd}"
        : $"v{Version}";

    public override string ToString() => DisplayLabel;
}

public sealed record AppUpdateCheckResult(
    Version CurrentVersion,
    IReadOnlyList<AppReleaseInfo> Releases,
    AppReleaseInfo? LatestRelease,
    AppUpdateAsset? MatchedAsset,
    bool HasUpdate,
    bool FromMirror);

/// <summary>
/// Zero-telemetry WardType self-updater backed by GitHub Releases API:
/// - Fetches release metadata and digests from GitHub and verifies mirrored package downloads.
/// - Matches the running OS, CPU architecture, and Portable vs Standalone distribution.
/// - Enforces byte-size and SHA-256 verification (GitHub Release asset digest or SHA256SUMS.txt).
/// - Stages safe self-replacement with rollback backup on Windows and opens verified DMG/archive on macOS.
/// </summary>
public static class AppUpdateManager
{
    private static readonly GitHubReleaseRepository? BuildRepository = GitHubReleaseRepository.FromBuild("UpdateRepository");
    public static string? RepositoryUrl => BuildRepository?.RepositoryUrl;
    public static string? ReleasesPageUrl => BuildRepository?.ReleasesPageUrl;
    public static string? IssuesPageUrl => BuildRepository == null ? null : BuildRepository.RepositoryUrl + "/issues";
    public static string RepositoryNotConfigured => I18n.Get("pro.build_has_no_github_release_source_configured_wardtype");
    private const string ReleaseDateAssetName = "wardtype-release-date.txt";
    private const long MaxApiBytes = 24L * 1024 * 1024;
    private const long MaxArchiveBytes = 250L * 1024 * 1024;
    private const long MaxUpdateNoticeBytes = 32L * 1024 * 1024;
    private const long StandaloneExeThresholdBytes = 40L * 1024 * 1024;
    private const string SelfContainedMarkerKey = "WardTypeSelfContained";

    private static readonly Regex VersionRegex = new(@"^v?(?<maj>\d+)\.(?<min>\d+)(?:\.(?<pat>\d+))?", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Sha256HexRegex = new(@"^[0-9a-f]{64}$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex NoticePathSegmentRegex = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z", RegexOptions.Compiled);
    private static readonly Regex Level2HeadingRegex = new(@"^##(?!#)\s+(?<title>.+?)(?:\s+#+)?\s*$", RegexOptions.Compiled);
    private static readonly Regex EnglishSectionTitleRegex = new(@"^English(?:\s*\([^)]*\))?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ChineseSectionTitleRegex = new(@"^(?:简体中文|繁體中文|繁体中文|中文)(?:\s*\([^)]*\))?$", RegexOptions.Compiled);
    private static readonly Regex HorizontalRuleRegex = new(@"^([-*_])(?:\s*\1){2,}$", RegexOptions.Compiled);

    private static readonly HttpClient Http = GitHubHttpsClient.CreateClient(
        timeout: TimeSpan.FromMinutes(8),
        acceptGitHubJson: true);

    private enum ReleaseNoteSectionKind
    {
        Other,
        English,
        Chinese
    }

    private sealed record ReleaseNoteSection(
        ReleaseNoteSectionKind Kind,
        string HeadingLine,
        List<string> BodyLines);

    /// <summary>
    /// Selects only the Chinese or English section of bilingual GitHub release notes
    /// based on the active UI language, stripping the outer language heading while
    /// preserving any extra non-language sections. Falls back to the full release body
    /// whenever clean bilingual sections are not present.
    /// </summary>
    public static string SelectLocalizedReleaseNotes(string? releaseBody, string? languageCode = null)
    {
        if (string.IsNullOrWhiteSpace(releaseBody))
            return releaseBody ?? string.Empty;

        string code = string.IsNullOrWhiteSpace(languageCode) ? I18n.ActiveCode : languageCode.Trim();
        bool preferChinese = code.Equals("zh", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("zh-", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("zh_", StringComparison.OrdinalIgnoreCase);

        string normalized = releaseBody.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');

        var preamble = new List<string>();
        var sections = new List<ReleaseNoteSection>();
        ReleaseNoteSection? currentSection = null;

        bool inFence = false;
        char activeFenceChar = '\0';
        int activeFenceLength = 0;

        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (UpdateFenceState(trimmed, ref inFence, ref activeFenceChar, ref activeFenceLength))
            {
                AppendReleaseNoteLine(currentSection, preamble, line);
                continue;
            }

            if (!inFence)
            {
                var headingMatch = Level2HeadingRegex.Match(trimmed);
                if (headingMatch.Success)
                {
                    string title = headingMatch.Groups["title"].Value.Trim();
                    var kind = ClassifyReleaseNoteSection(title);
                    currentSection = new ReleaseNoteSection(kind, line, new List<string>());
                    sections.Add(currentSection);
                    continue;
                }
            }

            AppendReleaseNoteLine(currentSection, preamble, line);
        }

        ReleaseNoteSection? englishSection = null;
        ReleaseNoteSection? chineseSection = null;
        int englishCount = 0;
        int chineseCount = 0;

        foreach (var section in sections)
        {
            if (section.Kind == ReleaseNoteSectionKind.English)
            {
                englishSection = section;
                englishCount++;
            }
            else if (section.Kind == ReleaseNoteSectionKind.Chinese)
            {
                chineseSection = section;
                chineseCount++;
            }
        }

        if (englishCount != 1 || chineseCount != 1 || englishSection == null || chineseSection == null)
            return releaseBody;

        var trimmedEnglish = TrimOuterBlankAndRuleLines(englishSection.BodyLines);
        var trimmedChinese = TrimOuterBlankAndRuleLines(chineseSection.BodyLines);
        if (trimmedEnglish.Count == 0 || trimmedChinese.Count == 0)
            return releaseBody;

        var blocks = new List<string>();
        var trimmedPreamble = TrimOuterBlankAndRuleLines(preamble);
        if (trimmedPreamble.Count > 0)
            blocks.Add(string.Join("\n", trimmedPreamble));

        ReleaseNoteSectionKind targetKind = preferChinese
            ? ReleaseNoteSectionKind.Chinese
            : ReleaseNoteSectionKind.English;

        foreach (var section in sections)
        {
            if (section.Kind == targetKind)
            {
                var body = section.Kind == ReleaseNoteSectionKind.Chinese ? trimmedChinese : trimmedEnglish;
                blocks.Add(string.Join("\n", body));
            }
            else if (section.Kind == ReleaseNoteSectionKind.Other)
            {
                var body = TrimOuterBlankAndRuleLines(section.BodyLines);
                blocks.Add(body.Count > 0
                    ? section.HeadingLine + "\n" + string.Join("\n", body)
                    : section.HeadingLine);
            }
        }

        return blocks.Count > 0 ? string.Join("\n\n", blocks) : releaseBody;
    }

    private static bool UpdateFenceState(string trimmedLine, ref bool inFence, ref char activeFenceChar, ref int activeFenceLength)
    {
        if (trimmedLine.Length < 3)
            return false;

        char first = trimmedLine[0];
        if (first != '`' && first != '~')
            return false;

        int runLength = 0;
        while (runLength < trimmedLine.Length && trimmedLine[runLength] == first)
            runLength++;

        if (runLength < 3)
            return false;

        if (!inFence)
        {
            if (first == '`' && trimmedLine.AsSpan(runLength).Contains('`'))
                return false;

            inFence = true;
            activeFenceChar = first;
            activeFenceLength = runLength;
            return true;
        }

        if (first == activeFenceChar && runLength >= activeFenceLength && trimmedLine.AsSpan(runLength).IsWhiteSpace())
        {
            inFence = false;
            activeFenceChar = '\0';
            activeFenceLength = 0;
            return true;
        }

        return false;
    }

    private static void AppendReleaseNoteLine(ReleaseNoteSection? currentSection, List<string> preamble, string line)
    {
        if (currentSection != null)
            currentSection.BodyLines.Add(line);
        else
            preamble.Add(line);
    }

    private static ReleaseNoteSectionKind ClassifyReleaseNoteSection(string title)
    {
        if (EnglishSectionTitleRegex.IsMatch(title))
            return ReleaseNoteSectionKind.English;
        if (ChineseSectionTitleRegex.IsMatch(title))
            return ReleaseNoteSectionKind.Chinese;
        return ReleaseNoteSectionKind.Other;
    }

    private static List<string> TrimOuterBlankAndRuleLines(List<string> lines)
    {
        int start = 0;
        int end = lines.Count - 1;

        while (start <= end && IsBlankOrHorizontalRule(lines[start]))
            start++;
        while (end >= start && IsBlankOrHorizontalRule(lines[end]))
            end--;

        return start <= end ? lines.GetRange(start, end - start + 1) : new List<string>();
    }

    private static bool IsBlankOrHorizontalRule(string line)
    {
        string trimmed = line.Trim();
        return trimmed.Length == 0 || HorizontalRuleRegex.IsMatch(trimmed);
    }

    public static bool IsSafeAssetFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (fileName.Contains("..", StringComparison.Ordinal) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;
        return string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal);
    }

    public static Version GetCurrentVersion()
    {
        var asm = typeof(AppUpdateManager).Assembly;
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer) && TryParseSemVer(infoVer, out var parsedInfo))
            return parsedInfo;

        var v = asm.GetName().Version;
        return v != null
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build))
            : new Version(1, 0, 0);
    }

    public static string GetCurrentRuntimeIdentifier()
    {
        string arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => "x64"
        };

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return $"win-{arch}";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return $"macos-{arch}";
        return $"linux-{arch}";
    }

    public static bool IsCurrentRuntimeSelfContained()
    {
        // Trimming can push a standalone executable below any fixed size guess, so the build records
        // the distribution kind in assembly metadata. The size check stays as a fallback for builds
        // published before the marker existed (and for plain local builds, where it is empty).
        string? marker = Assembly.GetEntryAssembly()?
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, SelfContainedMarkerKey, StringComparison.Ordinal))?
            .Value;
        if (bool.TryParse(marker, out bool fromBuild))
            return fromBuild;

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return true;

        try
        {
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath) && File.Exists(processPath))
            {
                var fi = new FileInfo(processPath);
                if (fi.Length >= StandaloneExeThresholdBytes)
                    return true;
            }
        }
        catch { }

        return false;
    }

    public static bool TryParseSemVer(string? tagOrVersion, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tagOrVersion))
            return false;

        var m = VersionRegex.Match(tagOrVersion.Trim());
        if (!m.Success) return false;

        int maj = int.Parse(m.Groups["maj"].Value, CultureInfo.InvariantCulture);
        int min = int.Parse(m.Groups["min"].Value, CultureInfo.InvariantCulture);
        int pat = m.Groups["pat"].Success ? int.Parse(m.Groups["pat"].Value, CultureInfo.InvariantCulture) : 0;
        version = new Version(maj, min, pat);
        return true;
    }

    public static List<AppReleaseInfo> ParseReleasesJson(
        string json, bool fromMirror, GitHubReleaseRepository? repository = null)
    {
        repository ??= BuildRepository ?? throw new CoreException(RepositoryNotConfigured);
        var results = new List<AppReleaseInfo>();
        var root = JsonNode.Parse(json) as JsonArray ?? throw new JsonException("Expected a GitHub Releases array.");

        foreach (var node in root)
        {
            if (node is not JsonObject rel) continue;
            if (rel["draft"]?.GetValue<bool>() == true) continue;

            bool isPrerelease = rel["prerelease"]?.GetValue<bool>() == true;
            string tag = rel["tag_name"]?.GetValue<string>() ?? string.Empty;
            if (!TryParseSemVer(tag, out var ver)) continue;

            string title = rel["name"]?.GetValue<string>() ?? tag;
            if (string.IsNullOrWhiteSpace(title)) title = tag;
            string body = rel["body"]?.GetValue<string>() ?? string.Empty;
            string rawHtmlUrl = rel["html_url"]?.GetValue<string>() ?? string.Empty;
            string htmlUrl = repository.AllowsReleasePage(rawHtmlUrl) ? rawHtmlUrl : repository.ReleasesPageUrl;

            DateTimeOffset? publishedAt = null;
            string? pubStr = rel["published_at"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(pubStr) && DateTimeOffset.TryParse(pubStr, out var dto))
                publishedAt = dto;

            var assets = new List<AppUpdateAsset>();
            AppUpdateAsset? sumsAsset = null;

            if (rel["assets"] is JsonArray assetsArr)
            {
                foreach (var aNode in assetsArr)
                {
                    if (aNode is not JsonObject aObj) continue;
                    string name = aObj["name"]?.GetValue<string>() ?? string.Empty;
                    string url = aObj["browser_download_url"]?.GetValue<string>() ?? string.Empty;
                    if (!IsSafeAssetFileName(name) || !repository.AllowsDownload(url)) continue;

                    long size = 0;
                    if (aObj["size"] is JsonValue sv && sv.TryGetValue<long>(out long sz))
                        size = sz;

                    string? digest = null;
                    string rawDigest = aObj["digest"]?.GetValue<string>() ?? string.Empty;
                    if (rawDigest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    {
                        string hex = rawDigest.Substring(7).Trim().ToLowerInvariant();
                        if (Sha256HexRegex.IsMatch(hex))
                            digest = hex;
                    }

                    var asset = new AppUpdateAsset(name, url, size, digest);
                    if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        sumsAsset = asset;
                    }
                    else
                    {
                        assets.Add(asset);
                    }
                }
            }

            results.Add(new AppReleaseInfo(
                TagName: tag,
                Version: ver,
                Title: title,
                Body: body,
                HtmlUrl: htmlUrl,
                PublishedAt: publishedAt,
                IsPrerelease: isPrerelease,
                FromMirror: fromMirror,
                Assets: assets,
                Sha256SumsAsset: sumsAsset));
        }

        // Prefer stable releases; keep prereleases only if no stable release exists.
        var stable = results.Where(r => !r.IsPrerelease).OrderByDescending(r => r.Version).ToList();
        return stable.Count > 0 ? stable : results.OrderByDescending(r => r.Version).ToList();
    }

    public static AppUpdateAsset? SelectBestAsset(AppReleaseInfo release, string rid, bool preferStandalone)
    {
        if (release.Assets.Count == 0) return null;

        bool isWin = rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase);
        bool isMac = rid.StartsWith("macos-", StringComparison.OrdinalIgnoreCase);

        if (isWin)
        {
            string primarySuffix = preferStandalone ? $"-{rid}-standalone.zip" : $"-{rid}-portable.zip";
            string fallbackSuffix = preferStandalone ? $"-{rid}-portable.zip" : $"-{rid}-standalone.zip";

            return release.Assets.FirstOrDefault(a => a.FileName.EndsWith(primarySuffix, StringComparison.OrdinalIgnoreCase))
                ?? release.Assets.FirstOrDefault(a => a.FileName.EndsWith($"-{rid}.zip", StringComparison.OrdinalIgnoreCase))
                ?? release.Assets.FirstOrDefault(a => a.FileName.EndsWith(fallbackSuffix, StringComparison.OrdinalIgnoreCase));
        }

        if (isMac)
        {
            return release.Assets.FirstOrDefault(a => a.FileName.EndsWith($"-{rid}.dmg", StringComparison.OrdinalIgnoreCase))
                ?? release.Assets.FirstOrDefault(a => a.FileName.EndsWith($"-{rid}.zip", StringComparison.OrdinalIgnoreCase));
        }

        return release.Assets.FirstOrDefault(a =>
            a.FileName.Contains(rid, StringComparison.OrdinalIgnoreCase) &&
            (a.FileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
             a.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)));
    }

    public static Dictionary<string, string> ParseSha256Sums(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return map;

        foreach (string rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length < 66) continue;
            int sep = line.IndexOfAny(new[] { ' ', '\t' });
            if (sep != 64) continue;

            string hash = line.Substring(0, 64).ToLowerInvariant();
            if (!Sha256HexRegex.IsMatch(hash)) continue;

            string file = line.Substring(sep).Trim().TrimStart('*');
            if (!string.IsNullOrWhiteSpace(file))
            {
                map[Path.GetFileName(file)] = hash;
            }
        }
        return map;
    }

    public static async Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        Version currentVersion,
        Action<string>? onStatus,
        CancellationToken token,
        Func<string, CancellationToken, Task<string>>? customFeedFetcher = null,
        GitHubReleaseRepository? repository = null)
    {
        repository ??= BuildRepository ?? throw new CoreException(RepositoryNotConfigured);
        Func<string, CancellationToken, Task<string>> fetcher = customFeedFetcher ?? FetchStringAsync;
        onStatus?.Invoke(I18n.Get("updates.checking_wardtype_updates_on_github"));
        var releases = await FetchReleaseFeedAsync(repository.ReleasesApi + "?per_page=15", fromMirror: false,
            fetcher, repository, token).ConfigureAwait(false);
        var latest = releases.FirstOrDefault();
        if (latest is { } release && release.Version > currentVersion &&
            release.Assets.FirstOrDefault(a => string.Equals(a.FileName, ReleaseDateAssetName, StringComparison.Ordinal)) is { } dateAsset)
        {
            using var dateCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            dateCts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                string dateText = await fetcher(dateAsset.DownloadUrl, dateCts.Token).ConfigureAwait(false);
                if ((dateAsset.Sha256Digest == null || string.Equals(dateAsset.Sha256Digest,
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dateText))), StringComparison.OrdinalIgnoreCase)) &&
                    DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    releases[0] = latest = release with { LicenseReleaseDate = date };
            }
            catch (CoreException) { }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
        string rid = GetCurrentRuntimeIdentifier();
        bool preferStandalone = IsCurrentRuntimeSelfContained();
        var asset = latest != null ? SelectBestAsset(latest, rid, preferStandalone) : null;
        bool hasUpdate = latest != null && latest.Version > currentVersion;

        return new AppUpdateCheckResult(currentVersion, releases, latest, asset, hasUpdate, FromMirror: false);
    }

    public static async Task<IReadOnlyList<AppReleaseInfo>> FetchChangelogAsync(
        string? mirrorPrefix,
        CancellationToken token,
        Func<string, CancellationToken, Task<string>>? customFeedFetcher = null,
        GitHubReleaseRepository? repository = null)
    {
        repository ??= BuildRepository ?? throw new CoreException(RepositoryNotConfigured);
        var fetcher = customFeedFetcher ?? FetchStringAsync;
        string officialUrl = repository.ReleasesApi + "?per_page=15";
        if (!string.IsNullOrWhiteSpace(mirrorPrefix))
        {
            try
            {
                string mirrorUrl = ApplyMirror(CoreManager.NormalizeMirror(mirrorPrefix), officialUrl);
                var mirrored = await FetchReleaseFeedAsync(mirrorUrl, fromMirror: true, fetcher, repository, token).ConfigureAwait(false);
                if (mirrored.Count > 0) return mirrored;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && (ex is HttpRequestException or
                IOException or OperationCanceledException or JsonException or InvalidOperationException or
                FormatException or OverflowException or CoreException))
            {
                // Release notes can fall back to GitHub when a mirror is unavailable or returns an invalid feed.
            }
        }

        token.ThrowIfCancellationRequested();
        return await FetchReleaseFeedAsync(officialUrl, fromMirror: false, fetcher, repository, token).ConfigureAwait(false);
    }

    private static async Task<List<AppReleaseInfo>> FetchReleaseFeedAsync(
        string url, bool fromMirror, Func<string, CancellationToken, Task<string>> fetcher,
        GitHubReleaseRepository repository, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            string json = await fetcher(url, timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            return ParseReleasesJson(json, fromMirror, repository);
        }
        catch (HttpRequestException ex) when (!fromMirror && ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new CoreException(I18n.Get("updates.repository_not_found"), ex);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new CoreException(I18n.Get("pro.loading_github_release_information_timed_out_try_again"), ex);
        }
    }

    public static async Task<string> DownloadAndVerifyAsync(
        AppReleaseInfo release,
        AppUpdateAsset asset,
        string? mirrorPrefix,
        string updatesDirectory,
        IProgress<int>? progress,
        Action<string>? onStatus,
        CancellationToken token,
        GitHubReleaseRepository? repository = null)
    {
        repository ??= BuildRepository ?? throw new CoreException(RepositoryNotConfigured);
        if (!IsSafeAssetFileName(asset.FileName))
            throw new CoreException(I18n.Get("updates.invalid_update_asset_filename_download_refused"));
        if (release.FromMirror || !repository.AllowsDownload(asset.DownloadUrl))
            throw new CoreException(I18n.Get("updates.download_url_not_allowed"));
        if (asset.SizeBytes > MaxArchiveBytes)
            throw new CoreException(I18n.Get("updates.download_canceled_package_too_large"));

        string normalizedMirror = string.IsNullOrWhiteSpace(mirrorPrefix)
            ? string.Empty
            : CoreManager.NormalizeMirror(mirrorPrefix);

        // Resolve expected SHA-256 digest (prefer GitHub API digest; fall back to SHA256SUMS.txt)
        string? expectedSha256 = asset.Sha256Digest;
        if (string.IsNullOrEmpty(expectedSha256) && release.Sha256SumsAsset is { } sumsAsset &&
            repository.AllowsDownload(sumsAsset.DownloadUrl))
        {
            onStatus?.Invoke(I18n.Get("updates.fetching_sha256sums_txt"));
            string sumsText = await FetchStringAsync(sumsAsset.DownloadUrl, token).ConfigureAwait(false);
            var sumsMap = ParseSha256Sums(sumsText);
            sumsMap.TryGetValue(asset.FileName, out expectedSha256);
        }

        if (string.IsNullOrEmpty(expectedSha256) || !Sha256HexRegex.IsMatch(expectedSha256))
        {
            throw new CoreException(I18n.Get("updates.official_digest_missing"));
        }

        Directory.CreateDirectory(updatesDirectory);
        string stagingDir = Path.Combine(updatesDirectory, "staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        string archivePath = Path.Combine(stagingDir, asset.FileName);

        try
        {
            onStatus?.Invoke(I18n.Format("updates.downloading_wardtype_v", release.Version));
            await DownloadVerifiedFileWithMirrorFallbackAsync(
                asset.DownloadUrl,
                normalizedMirror,
                archivePath,
                asset.SizeBytes,
                expectedSha256,
                progress,
                onStatus,
                token).ConfigureAwait(false);

            string finalArchive = Path.Combine(updatesDirectory, asset.FileName);
            File.Move(archivePath, finalArchive, overwrite: true);
            return finalArchive;
        }
        finally
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
        }
    }

    public static void VerifyDownloadedArchive(string archivePath, long expectedSize, string? expectedSha256)
    {
        if (!File.Exists(archivePath))
            throw new CoreException(I18n.Get("updates.downloaded_update_file_does_not_exist"));

        var fi = new FileInfo(archivePath);
        if (fi.Length <= 0 || fi.Length > MaxArchiveBytes)
            throw new CoreException(I18n.Get("updates.update_package_size_is_invalid"));

        if (expectedSize > 0 && fi.Length != expectedSize)
            throw new CoreException(I18n.Get("updates.downloaded_file_size_does_not_match_release_metadata"));

        if (string.IsNullOrEmpty(expectedSha256) || !Sha256HexRegex.IsMatch(expectedSha256))
            throw new CoreException(I18n.Get("updates.valid_sha_256_digest_required"));

        using var fs = File.OpenRead(archivePath);
        string actual = Convert.ToHexString(SHA256.HashData(fs));
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new CoreException(I18n.Get("updates.digest_mismatch"));
    }

    /// <summary>
    /// Stages the verified Windows executable and license files, with rollback until the replacement starts.
    /// </summary>
    public static string StageWindowsSelfUpdateScript(string verifiedZipPath, string currentExePath, int currentPid, string updatesDirectory)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            throw new PlatformNotSupportedException("Windows self-update staging is only supported on Windows.");

        currentExePath = Path.GetFullPath(currentExePath);
        verifiedZipPath = Path.GetFullPath(verifiedZipPath);
        updatesDirectory = Path.GetFullPath(updatesDirectory);
        Directory.CreateDirectory(updatesDirectory);
        Guid updateId = Guid.NewGuid();
        string stagedExe = currentExePath + $".{updateId:N}.new.exe";
        string backupExe = currentExePath + $".{updateId:N}.bak";
        string rejectedExe = stagedExe + ".failed";
        string supportDirectory = currentExePath + $".{updateId:N}.package";
        string stagedSupportDirectory = Path.Combine(supportDirectory, "incoming");
        string scriptPath = Path.Combine(updatesDirectory, $"apply-update-{updateId:N}.ps1");
        string readyPath = WindowsUpdateReadyPath(updatesDirectory, updateId);

        string stagedSha256;
        try
        {
            using var zip = ZipFile.OpenRead(verifiedZipPath);
            var entry = zip.Entries.FirstOrDefault(e =>
                string.Equals(Path.GetFileName(e.FullName), "WardType.exe", StringComparison.OrdinalIgnoreCase));
            if (entry == null || entry.Length <= 0 || entry.Length > MaxArchiveBytes)
                throw new CoreException(I18n.Get("updates.valid_wardtype_exe_not_found_inside_update_archive"));

            using (var src = entry.Open())
            {
                if (src.ReadByte() != 'M' || src.ReadByte() != 'Z')
                    throw new CoreException(I18n.Get("updates.extracted_wardtype_exe_has_invalid_pe_header"));
                using var dst = new FileStream(stagedExe, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                dst.Write("MZ"u8);
                GitHubHttpsClient.CopyBounded(
                    src,
                    dst,
                    MaxArchiveBytes - 2,
                    () => new CoreException(I18n.Get("updates.package_too_large")));
            }
            using (var verifyStream = File.OpenRead(stagedExe))
                stagedSha256 = Convert.ToHexString(SHA256.HashData(verifyStream)).ToLowerInvariant();
            StageWindowsUpdateNotices(zip, entry, stagedSupportDirectory);
        }
        catch
        {
            try { File.Delete(stagedExe); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(supportDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { File.Delete(scriptPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }

        string script = $$"""
$ErrorActionPreference = 'Stop'
$target = {{PowerShellPathLiteral(currentExePath)}}
$staged = {{PowerShellPathLiteral(stagedExe)}}
$backup = {{PowerShellPathLiteral(backupExe)}}
$rejected = {{PowerShellPathLiteral(rejectedExe)}}
$archive = {{PowerShellPathLiteral(verifiedZipPath)}}
$ready = {{PowerShellPathLiteral(readyPath)}}
$scriptFile = {{PowerShellPathLiteral(scriptPath)}}
$expectedStagedHash = '{{stagedSha256}}'
$supportRoot = {{PowerShellPathLiteral(supportDirectory)}}
$supportIncoming = Join-Path $supportRoot 'incoming'
$supportBackup = Join-Path $supportRoot 'backup'
$installDirectory = [IO.Path]::GetDirectoryName($target)
$installedSupport = [Collections.Generic.List[string]]::new()
$savedSupport = [Collections.Generic.List[string]]::new()
$keepSupportBackup = $false
$previousExited = $false
$replaced = $false
$replacement = $null

function Start-WardType([string] $arguments) {
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $target
    $start.Arguments = $arguments
    $start.WorkingDirectory = [IO.Path]::GetDirectoryName($target)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    return [Diagnostics.Process]::Start($start)
}

try {
    $previous = Get-Process -Id {{currentPid.ToString(CultureInfo.InvariantCulture)}} -ErrorAction SilentlyContinue
    if ($previous -and -not $previous.WaitForExit(60000)) { throw 'WardType did not exit.' }
    $previousExited = $true

    $hashStream = [IO.File]::OpenRead($staged)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            $actualStagedHash = ([BitConverter]::ToString($sha.ComputeHash($hashStream))).Replace('-', '').ToLowerInvariant()
        } finally {
            $sha.Dispose()
        }
    } finally {
        $hashStream.Dispose()
    }
    if ($actualStagedHash -ne $expectedStagedHash) { throw 'Staged WardType executable integrity check failed.' }

    [IO.File]::Replace($staged, $target, $backup)
    $replaced = $true

    foreach ($name in @('LICENSE', 'LICENSE-COMMERCIAL')) {
        $incoming = Join-Path $supportIncoming $name
        if (-not (Test-Path -LiteralPath $incoming)) { continue }

        $destination = Join-Path $installDirectory $name
        if (Test-Path -LiteralPath $destination) {
            $existing = Get-Item -LiteralPath $destination -Force
            if ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Cannot replace a linked package item: $name"
            }
            [void][IO.Directory]::CreateDirectory($supportBackup)
            [IO.File]::Move($destination, (Join-Path $supportBackup $name))
            $savedSupport.Add($name)
        }
        [IO.File]::Move($incoming, $destination)
        $installedSupport.Add($name)
    }

    $replacement = Start-WardType '--restarting --no-elevate --update-ready={{updateId:N}}'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 45 -and -not $replacement.HasExited) {
        if ((Get-Content -LiteralPath $ready -ErrorAction SilentlyContinue) -eq $replacement.Id.ToString()) {
            Remove-Item -LiteralPath $backup, $archive -Force -ErrorAction SilentlyContinue
            exit 0
        }
        Start-Sleep -Milliseconds 200
    }
    throw 'The updated WardType did not signal readiness.'
}
catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    $keepSupportBackup = $true
    if ($replacement -and -not $replacement.HasExited) {
        $replacement.Kill()
        if (-not $replacement.WaitForExit(10000)) { throw 'The updated WardType could not be stopped.' }
    }
    if ($replaced) {
        [IO.File]::Replace($backup, $target, $rejected)
    }
    foreach ($name in $installedSupport) {
        [IO.File]::Move((Join-Path $installDirectory $name), (Join-Path $supportIncoming $name))
    }
    foreach ($name in $savedSupport) {
        [IO.File]::Move((Join-Path $supportBackup $name), (Join-Path $installDirectory $name))
    }
    $keepSupportBackup = $false
    if ($previousExited -and [IO.File]::Exists($target)) {
        $oldApp = Start-WardType '--restarting --no-elevate'
        $oldApp.Dispose()
    }
    exit 1
}
finally {
    if ($replacement) { $replacement.Dispose() }
    Remove-Item -LiteralPath $ready, $staged, $rejected, $scriptFile -Force -ErrorAction SilentlyContinue
    if (-not $keepSupportBackup -and [IO.Directory]::Exists($supportRoot)) {
        try { [IO.Directory]::Delete($supportRoot, $true) } catch { }
    }
}
""";

        try
        {
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return scriptPath;
        }
        catch
        {
            try { File.Delete(stagedExe); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(supportDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { File.Delete(scriptPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void StageWindowsUpdateNotices(ZipArchive zip, ZipArchiveEntry executable, string stagingDirectory)
    {
        string executablePath = executable.FullName.Replace('\\', '/');
        string prefix = executablePath[..(executablePath.LastIndexOf('/') + 1)];
        long remainingBytes = MaxUpdateNoticeBytes;

        foreach (var entry in zip.Entries)
        {
            string path = entry.FullName.Replace('\\', '/');
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || path.EndsWith('/'))
                continue;
            string relativePath = path[prefix.Length..];
            if (!relativePath.Equals("LICENSE", StringComparison.OrdinalIgnoreCase) &&
                !relativePath.Equals("LICENSE-COMMERCIAL", StringComparison.OrdinalIgnoreCase))
                continue;

            if (entry.Length > remainingBytes || relativePath.Split('/').Any(segment =>
                    !NoticePathSegmentRegex.IsMatch(segment) || segment.EndsWith('.')))
                throw new CoreException(I18n.Get("updates.update_package_contains_invalid_license_files"));

            remainingBytes -= entry.Length;
            string destination = Path.Combine(stagingDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: false);
        }
    }

    public static string WindowsUpdateReadyPath(string updatesDirectory, Guid updateId) =>
        Path.Combine(updatesDirectory, $"wardtype-update-{updateId:N}.ready");

    private static string PowerShellPathLiteral(string path) =>
        $"[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.Unicode.GetBytes(path))}'))";

    public static Process LaunchWindowsUpdaterScript(string scriptPath)
    {
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var psi = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // Windows PowerShell's -File treats brackets in the script's directory as wildcard syntax.
        string invocation = $"& ([scriptblock]::Create([IO.File]::ReadAllText({PowerShellPathLiteral(Path.GetFullPath(scriptPath))})))";
        string encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(invocation));
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encodedCommand })
            psi.ArgumentList.Add(arg);
        return Process.Start(psi) ?? throw new InvalidOperationException(I18n.Get("updates.could_not_launch_updater"));
    }

    private static string ApplyMirror(string mirrorPrefix, string officialUrl)
        => string.IsNullOrEmpty(mirrorPrefix) ? officialUrl : mirrorPrefix + officialUrl;

    private static Task<string> FetchStringAsync(string url, CancellationToken token) =>
        FetchStringAsync(url, Http, token);

    internal static async Task<string> FetchStringAsync(string url, HttpClient? client, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new CoreException(I18n.Get("updates.download_url_not_allowed"));

        using var resp = await GitHubHttpsClient.SendWithValidatedRedirectsAsync(
            client ?? Http,
            uri,
            maxHops: 5,
            HttpCompletionOption.ResponseHeadersRead,
            () => new HttpRequestException("Update API endpoint returned an unsafe or non-HTTPS redirect."),
            code => new HttpRequestException($"Response status code does not indicate success: {code}.", null, (System.Net.HttpStatusCode)code),
            () => new HttpRequestException("Update API endpoint exceeded the redirect limit."),
            token).ConfigureAwait(false);

        return await GitHubHttpsClient.ReadLimitedTextAsync(
            resp,
            MaxApiBytes,
            () => new CoreException(I18n.Get("updates.package_too_large")),
            token).ConfigureAwait(false);
    }

    private static async Task DownloadVerifiedFileWithMirrorFallbackAsync(
        string officialUrl,
        string mirrorPrefix,
        string destinationPath,
        long expectedSize,
        string expectedSha256,
        IProgress<int>? progress,
        Action<string>? onStatus,
        CancellationToken token)
    {
        async Task DownloadAndCheckAsync(string url)
        {
            await DownloadFileCoreAsync(url, destinationPath, expectedSize, progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            onStatus?.Invoke(I18n.Get("updates.download_complete_verifying_sha_256_integrity"));
            VerifyDownloadedArchive(destinationPath, expectedSize, expectedSha256);
        }

        if (!string.IsNullOrEmpty(mirrorPrefix))
        {
            try
            {
                await DownloadAndCheckAsync(ApplyMirror(mirrorPrefix, officialUrl)).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch
            {
                onStatus?.Invoke(I18n.Get("updates.mirror_download_failed_falling_back_direct_github"));
                if (File.Exists(destinationPath)) try { File.Delete(destinationPath); } catch { }
            }
        }

        await DownloadAndCheckAsync(officialUrl).ConfigureAwait(false);
    }

    private static Task DownloadFileCoreAsync(
        string url,
        string destinationPath,
        long expectedSize,
        IProgress<int>? progress,
        CancellationToken token) =>
        DownloadFileCoreAsync(url, destinationPath, expectedSize, progress, Http, token);

    internal static async Task DownloadFileCoreAsync(
        string url,
        string destinationPath,
        long expectedSize,
        IProgress<int>? progress,
        HttpClient? client,
        CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new CoreException(I18n.Get("updates.download_url_not_allowed"));

        using var resp = await GitHubHttpsClient.SendWithValidatedRedirectsAsync(
            client ?? Http,
            uri,
            maxHops: 6,
            HttpCompletionOption.ResponseHeadersRead,
            () => new HttpRequestException("Update download endpoint returned an unsafe or non-HTTPS redirect."),
            code => new HttpRequestException($"Response status code does not indicate success: {code}.", null, (System.Net.HttpStatusCode)code),
            () => new HttpRequestException("Update download endpoint exceeded the redirect limit."),
            token).ConfigureAwait(false);

        await GitHubHttpsClient.DownloadToFileAsync(
            resp,
            destinationPath,
            FileMode.Create,
            expectedSize,
            MaxArchiveBytes,
            () => new CoreException(I18n.Get("updates.package_too_large")),
            () => new CoreException(I18n.Get("updates.downloaded_file_size_does_not_match_release_metadata")),
            progress,
            token).ConfigureAwait(false);
    }
}
