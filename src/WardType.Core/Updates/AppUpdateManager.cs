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
    public static string RepositoryNotConfigured => I18n.S(
        "此构建未配置 WardType 的 GitHub 发布源。", "This build has no GitHub release source configured for WardType.",
        "此組建未設定 WardType 的 GitHub 發行來源。", "このビルドには WardType の GitHub リリース元が設定されていません。");
    private const string ReleaseDateAssetName = "wardtype-release-date.txt";
    private const long MaxArchiveBytes = 250L * 1024 * 1024;
    private const long MaxUpdateNoticeBytes = 32L * 1024 * 1024;
    private const long StandaloneExeThresholdBytes = 40L * 1024 * 1024;

    private static readonly Regex VersionRegex = new(@"^v?(?<maj>\d+)\.(?<min>\d+)(?:\.(?<pat>\d+))?", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Sha256HexRegex = new(@"^[0-9a-f]{64}$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex NoticePathSegmentRegex = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z", RegexOptions.Compiled);

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        })
        {
            Timeout = TimeSpan.FromMinutes(8)
        };
        var ver = GetCurrentVersion();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WardType", $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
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

        int maj = int.Parse(m.Groups["maj"].Value);
        int min = int.Parse(m.Groups["min"].Value);
        int pat = m.Groups["pat"].Success ? int.Parse(m.Groups["pat"].Value) : 0;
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
        onStatus?.Invoke(I18n.S("正在从官方 GitHub 检查 WardType 更新…", "Checking for WardType updates on GitHub…"));
        var releases = await FetchReleaseFeedAsync(repository.ReleasesApi + "?per_page=15", fromMirror: false,
            fetcher, repository, token).ConfigureAwait(false);
        var latest = releases.FirstOrDefault();
        if (latest is { } release && release.Version > currentVersion &&
            release.Assets.FirstOrDefault(a => string.Equals(a.FileName, ReleaseDateAssetName, StringComparison.Ordinal)) is { } dateAsset)
        {
            try
            {
                string dateText = await fetcher(dateAsset.DownloadUrl, token).ConfigureAwait(false);
                if ((dateAsset.Sha256Digest == null || string.Equals(dateAsset.Sha256Digest,
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dateText))), StringComparison.OrdinalIgnoreCase)) &&
                    DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    releases[0] = latest = release with { LicenseReleaseDate = date };
            }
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
            throw new CoreException(I18n.S(
                "GitHub 发布源无法访问（404）。请确认仓库地址正确且对公众开放。",
                "GitHub Releases is unavailable (404). Check that the repository address is correct and publicly accessible.",
                "GitHub 發行來源無法存取（404）。請確認儲存庫網址正確並已公開。",
                "GitHub リリースにアクセスできません（404）。リポジトリの URL が正しく、公開されていることを確認してください。"), ex);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new CoreException(I18n.S(
                "获取 GitHub 发布信息超时，请重试。", "Loading GitHub release information timed out. Please try again.",
                "取得 GitHub 發行資訊逾時，請再試。", "GitHub リリース情報の取得がタイムアウトしました。もう一度お試しください。"), ex);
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
            throw new CoreException(I18n.S("更新包文件名非法，已取消下载。", "Invalid update asset filename; download refused."));
        if (release.FromMirror || !repository.AllowsDownload(asset.DownloadUrl))
            throw new CoreException(I18n.S("更新包下载地址不在官方 GitHub Release 白名单内，已拒绝下载。", "Update download URL is outside the official GitHub Releases allowlist; download refused."));
        if (asset.SizeBytes > MaxArchiveBytes)
            throw new CoreException(I18n.S("更新包体积超出安全上限，已取消下载。", "Update package exceeds safety size limit."));

        string normalizedMirror = string.IsNullOrWhiteSpace(mirrorPrefix)
            ? string.Empty
            : CoreManager.NormalizeMirror(mirrorPrefix);

        // Resolve expected SHA-256 digest (prefer GitHub API digest; fall back to SHA256SUMS.txt)
        string? expectedSha256 = asset.Sha256Digest;
        if (string.IsNullOrEmpty(expectedSha256) && release.Sha256SumsAsset is { } sumsAsset &&
            repository.AllowsDownload(sumsAsset.DownloadUrl))
        {
            onStatus?.Invoke(I18n.S("正在获取发布校验文件 SHA256SUMS.txt…", "Fetching SHA256SUMS.txt…"));
            string sumsText = await FetchStringAsync(sumsAsset.DownloadUrl, token).ConfigureAwait(false);
            var sumsMap = ParseSha256Sums(sumsText);
            sumsMap.TryGetValue(asset.FileName, out expectedSha256);
        }

        if (string.IsNullOrEmpty(expectedSha256) || !Sha256HexRegex.IsMatch(expectedSha256))
        {
            throw new CoreException(I18n.S(
                "未找到该更新包的官方 SHA-256 摘要，已取消更新。",
                "No official SHA-256 digest is available for this update. Installation was canceled."));
        }

        Directory.CreateDirectory(updatesDirectory);
        string stagingDir = Path.Combine(updatesDirectory, "staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        string archivePath = Path.Combine(stagingDir, asset.FileName);

        try
        {
            onStatus?.Invoke(I18n.Format("正在下载 WardType v{0}…", "Downloading WardType v{0}…", release.Version));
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
            throw new CoreException(I18n.S("更新包文件不存在。", "Downloaded update file does not exist."));

        var fi = new FileInfo(archivePath);
        if (fi.Length <= 0 || fi.Length > MaxArchiveBytes)
            throw new CoreException(I18n.S("更新包大小异常，已拒绝安装。", "Update package size is invalid."));

        if (expectedSize > 0 && fi.Length != expectedSize)
            throw new CoreException(I18n.S("更新包字节大小与发布清单不一致，已拒绝安装。", "Downloaded file size does not match release metadata."));

        if (string.IsNullOrEmpty(expectedSha256) || !Sha256HexRegex.IsMatch(expectedSha256))
            throw new CoreException(I18n.S("缺少有效的 SHA-256 摘要。", "A valid SHA-256 digest is required."));

        using var fs = File.OpenRead(archivePath);
        string actual = Convert.ToHexString(SHA256.HashData(fs));
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new CoreException(I18n.S("更新包 SHA-256 摘要校验失败，文件可能已损坏或被篡改，已拒绝安装。", "SHA-256 digest verification failed. Installation aborted."));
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

        string script = $$"""
$ErrorActionPreference = 'Stop'
$target = {{PowerShellPathLiteral(currentExePath)}}
$staged = {{PowerShellPathLiteral(stagedExe)}}
$backup = {{PowerShellPathLiteral(backupExe)}}
$rejected = {{PowerShellPathLiteral(rejectedExe)}}
$archive = {{PowerShellPathLiteral(verifiedZipPath)}}
$ready = {{PowerShellPathLiteral(readyPath)}}
$scriptFile = {{PowerShellPathLiteral(scriptPath)}}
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

function Move-SupportItem([string] $name, [string] $source, [string] $destination) {
    if ($name -eq 'ThirdPartyNotices') {
        [IO.Directory]::Move($source, $destination)
    } else {
        [IO.File]::Move($source, $destination)
    }
}

try {
    $previous = Get-Process -Id {{currentPid.ToString(CultureInfo.InvariantCulture)}} -ErrorAction SilentlyContinue
    if ($previous -and -not $previous.WaitForExit(60000)) { throw 'WardType did not exit.' }
    $previousExited = $true

    [IO.File]::Replace($staged, $target, $backup)
    $replaced = $true

    foreach ($name in @('LICENSE', 'LICENSE-COMMERCIAL', 'ThirdPartyNotices')) {
        $incoming = Join-Path $supportIncoming $name
        if (-not (Test-Path -LiteralPath $incoming)) { continue }

        $destination = Join-Path $installDirectory $name
        if (Test-Path -LiteralPath $destination) {
            $existing = Get-Item -LiteralPath $destination -Force
            if ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Cannot replace a linked package item: $name"
            }
            [void][IO.Directory]::CreateDirectory($supportBackup)
            Move-SupportItem $name $destination (Join-Path $supportBackup $name)
            $savedSupport.Add($name)
        }
        Move-SupportItem $name $incoming $destination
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
        Move-SupportItem $name (Join-Path $installDirectory $name) (Join-Path $supportIncoming $name)
    }
    foreach ($name in $savedSupport) {
        Move-SupportItem $name (Join-Path $supportBackup $name) (Join-Path $installDirectory $name)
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
            using var zip = ZipFile.OpenRead(verifiedZipPath);
            var entry = zip.Entries.FirstOrDefault(e =>
                string.Equals(Path.GetFileName(e.FullName), "WardType.exe", StringComparison.OrdinalIgnoreCase));
            if (entry == null || entry.Length <= 0 || entry.Length > MaxArchiveBytes)
                throw new CoreException(I18n.S("更新压缩包内未找到有效的 WardType.exe。", "Valid WardType.exe was not found inside the update archive."));

            using (var src = entry.Open())
            {
                if (src.ReadByte() != 'M' || src.ReadByte() != 'Z')
                    throw new CoreException(I18n.S("解压出的 WardType.exe 文件头无效，已取消替换。", "Extracted WardType.exe has an invalid PE header."));
                using var dst = new FileStream(stagedExe, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                dst.Write("MZ"u8);
                src.CopyTo(dst);
            }
            StageWindowsUpdateNotices(zip, entry, stagedSupportDirectory);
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
                !relativePath.Equals("LICENSE-COMMERCIAL", StringComparison.OrdinalIgnoreCase) &&
                !relativePath.StartsWith("ThirdPartyNotices/", StringComparison.OrdinalIgnoreCase))
                continue;

            if (entry.Length > remainingBytes || relativePath.Split('/').Any(segment =>
                    !NoticePathSegmentRegex.IsMatch(segment) || segment.EndsWith('.')))
                throw new CoreException(I18n.S("更新包中的许可文件无效。", "The update package contains invalid license files."));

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
        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the WardType updater.");
    }

    private static string ApplyMirror(string mirrorPrefix, string officialUrl)
        => string.IsNullOrEmpty(mirrorPrefix) ? officialUrl : mirrorPrefix + officialUrl;

    private static async Task<string> FetchStringAsync(string url, CancellationToken token)
    {
        using var resp = await Http.GetAsync(url, token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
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
            onStatus?.Invoke(I18n.S("下载完成，正在核验 SHA-256 完整性…", "Download complete. Verifying SHA-256 integrity…"));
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
                onStatus?.Invoke(I18n.S("镜像下载失败，正在自动回退直连 GitHub 下载…", "Mirror download failed; falling back to direct GitHub…"));
                if (File.Exists(destinationPath)) try { File.Delete(destinationPath); } catch { }
            }
        }

        await DownloadAndCheckAsync(officialUrl).ConfigureAwait(false);
    }

    private static async Task DownloadFileCoreAsync(
        string url,
        string destinationPath,
        long expectedSize,
        IProgress<int>? progress,
        CancellationToken token)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        long total = resp.Content.Headers.ContentLength ?? expectedSize;
        if (total > MaxArchiveBytes)
            throw new CoreException(I18n.S("更新包体积超出安全上限。", "Update package exceeds safety size limit."));

        await using var netStream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long downloaded = 0;
        int lastPct = -1;

        while (true)
        {
            int read = await netStream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) break;

            downloaded += read;
            if (downloaded > MaxArchiveBytes)
                throw new CoreException(I18n.S("更新包体积超出安全上限。", "Update package exceeds safety size limit."));

            await fileStream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);

            if (total > 0)
            {
                int pct = (int)Math.Clamp((downloaded * 100L) / total, 0, 100);
                if (pct != lastPct)
                {
                    lastPct = pct;
                    progress?.Report(pct);
                }
            }
        }

        progress?.Report(100);
    }
}
