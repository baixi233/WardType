using System.ComponentModel;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Vault;

namespace WardType.Core.CoreManagement;

public sealed record CoreRelease
{
    public required Version Version { get; init; }
    public required Uri Download { get; init; }
    public required string Digest { get; init; }
    public required long Size { get; init; }
    public required string PlatformLabel { get; init; }
    public bool FromMirror { get; init; }

    public string DisplayLabel =>
        string.Format(CultureInfo.InvariantCulture, "v{0}  ·  {1}  ·  {2:0.0} MiB",
            Version, PlatformLabel, Size / 1048576d);

    public override string ToString() => DisplayLabel;
}

public sealed record InstalledCore
{
    public required Version Version { get; init; }
    public required string FilePath { get; init; }

    public override string ToString() => $"Bitwarden CLI OSS v{Version}";
}

/// <summary>
/// Downloads, verifies, and manages official Bitwarden CLI OSS distributions from GitHub Releases:
/// - Selects the platform-appropriate archive (Windows x64, macOS x64/arm64, Linux x64/arm64).
/// - Supports optional HTTPS acceleration mirrors with automatic fallback to direct GitHub.
/// - Enforces strict byte-length limits and SHA-256 archive verification.
/// - Requires OS publisher signature checks for all Windows and macOS downloads.
/// </summary>
public static class CoreManager
{
    private const string ReleaseApi = "https://api.github.com/repos/bitwarden/clients/releases";
    private const string ReleaseDownloads = "https://github.com/bitwarden/clients/releases/download/";
    private const int MaxApiBytes = 24 * 1024 * 1024;
    private const int MaxArchiveBytes = 160 * 1024 * 1024;
    private const int MaxExecutableBytes = 384 * 1024 * 1024;
    private const int ReleasePageSize = 40;
    public const int ReleaseListLimit = 20;

    private static readonly Regex StableTag = new(@"\Acli-v([0-9]+\.[0-9]+\.[0-9]+)\z", RegexOptions.CultureInvariant);
    private static readonly Regex AssetDigest = new(@"\Asha256:([0-9a-fA-F]{64})\z", RegexOptions.CultureInvariant);
    private static readonly Regex CoreFolder = new(@"\Av([0-9]+\.[0-9]+\.[0-9]+)-oss-[0-9a-f]{12}\z", RegexOptions.CultureInvariant);
    private static readonly Regex DeviceApprovalCommand = new(@"^[ \t]+device-approval(?:[ \t]|\r?$)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex ServeCommand = new(@"^[ \t]+serve(?:[ \t]|\r?$)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    public static Version MinimumSupportedVersion { get; } = new(2025, 9, 0);

    public static void EnsureSupportedVersion(Version version)
    {
        if (version < MinimumSupportedVersion)
            throw new CoreException(I18n.Format(
                "cli.bitwarden_cli_v_too_old_select_or_download",
                version, MinimumSupportedVersion));
    }

    public static async Task<Version> ValidateExecutableVersionAsync(
        string executablePath, Version? expectedVersion, CancellationToken token)
    {
        if (expectedVersion != null) EnsureSupportedVersion(expectedVersion);

        string probeDirectory = Path.Combine(Path.GetTempPath(), "wardtype-cli-probe-" + Guid.NewGuid().ToString("N"));
        using var probe = new BitwardenCliVault(executablePath, probeDirectory);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        Version? version = null;
        try
        {
            version = await probe.GetVersionAsync(deadline.Token);
            EnsureSupportedVersion(version);
            if (expectedVersion != null && version != expectedVersion)
                throw new CoreException(I18n.Format(
                    "cli.bitwarden_cli_reported_v_expected_v_file_rejected",
                    version, expectedVersion));

            string help = await probe.GetHelpAsync(deadline.Token);
            if (DeviceApprovalCommand.IsMatch(help) || !ServeCommand.IsMatch(help))
                throw new CoreException(OssRequiredMessage());
            return version;
        }
        catch (Exception ex) when (version == null && ex is CoreException ||
            ex is VaultException or Win32Exception or IOException or UnauthorizedAccessException ||
            ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new CoreException(version != null ? OssRequiredMessage() : I18n.Format(
                "cli.unable_read_bitwarden_cli_version_select_or_download",
                MinimumSupportedVersion), ex);
        }
        finally
        {
            try { Directory.Delete(probeDirectory, recursive: true); } catch { }
        }
    }

    private static string OssRequiredMessage() => I18n.Get("cli.select_or_download_official_bitwarden_cli_oss_build");

    public static (string OsToken, string? FallbackOsToken, string ExecutableName, string PlatformLabel) GetPlatformPackageSpec()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return ("windows", null, "bw.exe", "Windows x64");
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? ("macos-arm64", "macos", "bw", "macOS ARM64")
                : ("macos", null, "bw", "macOS x64");
        }
        return RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? ("linux-arm64", "linux", "bw", "Linux ARM64")
            : ("linux", null, "bw", "Linux x64");
    }

    public static List<InstalledCore> GetInstalled(string rootDirectory)
    {
        var found = new List<InstalledCore>();
        if (!Directory.Exists(rootDirectory)) return found;

        string exeName = GetPlatformPackageSpec().ExecutableName;
        foreach (var dir in new DirectoryInfo(rootDirectory).EnumerateDirectories())
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var match = CoreFolder.Match(dir.Name);
            string exePath = Path.Combine(dir.FullName, exeName);
            if (match.Success && Version.TryParse(match.Groups[1].Value, out var ver) &&
                ver >= MinimumSupportedVersion && File.Exists(exePath))
            {
                found.Add(new InstalledCore { Version = ver, FilePath = exePath });
            }
        }

        return found
            .OrderByDescending(x => x.Version)
            .ToList();
    }

    public static async Task<List<CoreRelease>> GetReleasesAsync(
        string? mirror,
        Action<string>? statusCallback,
        CancellationToken token,
        HttpClient? customClient = null,
        Action<IReadOnlyList<CoreRelease>>? pageCallback = null)
    {
        bool ownsClient = customClient == null;
        var client = customClient ?? CreateHttpClient();
        try
        {
            client.MaxResponseContentBufferSize = MaxApiBytes;
            var results = new List<CoreRelease>(ReleaseListLimit);
            var versions = new HashSet<Version>();
            CoreException? mirrorError = null;
            string normalizedMirror = NormalizeMirror(mirror);

            async Task FetchPagesAsync(bool mirrored)
            {
                var seenPages = new HashSet<string>(StringComparer.Ordinal);
                for (int pageNumber = 1; results.Count < ReleaseListLimit; pageNumber++)
                {
                    var official = new Uri($"{ReleaseApi}?per_page={ReleasePageSize}&page={pageNumber}");
                    Uri url = mirrored ? BuildMirrorUri(normalizedMirror, official) : official;
                    var (page, hasNext, fingerprint) = await ReadReleasePageAsync(client, url, mirrored, token);
                    if (!seenPages.Add(fingerprint))
                        throw new CoreException(I18n.Get("cli.release_api_returned_repeated_page"));

                    var added = new List<CoreRelease>();
                    foreach (var release in page)
                    {
                        if (!versions.Add(release.Version)) continue;
                        results.Add(release);
                        added.Add(release);
                        if (results.Count == ReleaseListLimit) break;
                    }
                    if (added.Count > 0) pageCallback?.Invoke(added);
                    if (!hasNext) break;
                }
            }

            if (!string.IsNullOrEmpty(normalizedMirror))
            {
                statusCallback?.Invoke(I18n.Get("cli.querying_cli_releases_via_github_mirror"));
                try
                {
                    await FetchPagesAsync(mirrored: true);
                    if (results.Count == ReleaseListLimit) return results.OrderByDescending(r => r.Version).ToList();
                }
                catch (CoreException ex)
                {
                    mirrorError = ex;
                }
            }

            token.ThrowIfCancellationRequested();
            statusCallback?.Invoke(string.IsNullOrEmpty(normalizedMirror)
                ? I18n.Get("cli.querying_cli_releases_directly_from_github")
                : I18n.Get("cli.mirror_did_not_return_all_requested_releases_falling"));

            try
            {
                await FetchPagesAsync(mirrored: false);
                if (results.Count == 0)
                    throw new CoreException(I18n.Format(
                        "cli.no_stable_bitwarden_cli_oss_v_or_newer",
                        MinimumSupportedVersion));
                return results.OrderByDescending(r => r.Version).ToList();
            }
            catch (CoreException ex)
            {
                if (mirrorError == null)
                    throw new CoreException(I18n.Format("cli.direct_github_query_failed", ex.Message));
                throw new CoreException(I18n.Format(
                    "cli.mirror_failed_fallback_direct_connection_also_failed",
                    mirrorError.Message,
                    ex.Message));
            }
        }
        finally
        {
            if (ownsClient) client.Dispose();
        }
    }

    public static List<CoreRelease> ParseReleases(
        string json,
        string? osTokenOverride = null,
        string? fallbackOsTokenOverride = null,
        string? labelOverride = null) =>
        ParseReleaseArray(ParseReleaseJson(json), osTokenOverride, fallbackOsTokenOverride, labelOverride);

    private static JsonArray ParseReleaseJson(string json)
    {
        JsonArray? array;
        try
        {
            array = JsonNode.Parse(json) as JsonArray;
        }
        catch (JsonException)
        {
            throw new CoreException(I18n.Get("cli.response_not_valid_github_release_json"));
        }

        if (array == null)
            throw new CoreException(I18n.Get("cli.could_not_read_github_release_list"));
        return array;
    }

    private static List<CoreRelease> ParseReleaseArray(
        JsonArray array, string? osTokenOverride = null, string? fallbackOsTokenOverride = null, string? labelOverride = null)
    {
        var spec = GetPlatformPackageSpec();
        string osToken = osTokenOverride ?? spec.OsToken;
        string? fallbackOs = osTokenOverride != null ? fallbackOsTokenOverride : spec.FallbackOsToken;
        string label = labelOverride ?? spec.PlatformLabel;

        var results = new List<CoreRelease>();
        foreach (var node in array)
        {
            if (node is not JsonObject item) continue;
            string tag = ReadString(item["tag_name"]) ?? string.Empty;
            var match = StableTag.Match(tag);
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var version) ||
                version < MinimumSupportedVersion) continue;
            if (!IsFalse(item["draft"]) || !IsFalse(item["prerelease"])) continue;

            if (item["assets"] is not JsonArray assets) continue;
            string verToken = match.Groups[1].Value;

            var ossRelease = TryMatchReleaseAsset(assets, tag, version, label, OssAssetNames(osToken, fallbackOs, verToken));
            if (ossRelease != null)
                results.Add(ossRelease);
        }

        return results.OrderByDescending(r => r.Version).ToList();
    }

    private static IEnumerable<string> OssAssetNames(string platform, string? fallback, string version)
    {
        yield return $"bw-oss-{platform}-{version}.zip";
        if (!string.IsNullOrEmpty(fallback))
            yield return $"bw-oss-{fallback}-{version}.zip";
    }

    private static CoreRelease? TryMatchReleaseAsset(
        JsonArray assets,
        string tag,
        Version version,
        string platformLabel,
        IEnumerable<string> candidateNames)
    {
        foreach (string expectedName in candidateNames)
        {
            string expectedUrl = $"{ReleaseDownloads}{tag}/{expectedName}";
            foreach (var assetNode in assets)
            {
                if (assetNode is not JsonObject asset) continue;
                string? assetName = ReadString(asset["name"]);
                if (!string.Equals(assetName, expectedName, StringComparison.Ordinal))
                    continue;

                string? downloadUrl = ReadString(asset["browser_download_url"]);
                if (!string.Equals(downloadUrl, expectedUrl, StringComparison.Ordinal))
                    continue;

                string digestRaw = ReadString(asset["digest"]) ?? string.Empty;
                var digestMatch = AssetDigest.Match(digestRaw);
                long size = asset["size"] is JsonValue sizeVal && sizeVal.TryGetValue<long>(out long parsedSize) ? parsedSize : 0;
                if (!digestMatch.Success || size <= 0 || size > MaxArchiveBytes)
                    continue;

                return new CoreRelease
                {
                    Version = version,
                    Download = new Uri(expectedUrl),
                    Digest = digestMatch.Groups[1].Value.ToLowerInvariant(),
                    Size = size,
                    PlatformLabel = platformLabel
                };
            }
        }

        return null;
    }

    private static string? ReadString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool IsFalse(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out bool result) && !result;

    public static string NormalizeMirror(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string trimmed = text.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            !IsSafeHttps(uri) ||
            uri.Query.Length != 0 ||
            uri.Fragment.Length != 0)
        {
            throw new CoreException(I18n.Get("cli.enter_valid_https_mirror_prefix_e_g_https"));
        }
        return uri.AbsoluteUri.TrimEnd('/') + "/";
    }

    public static Uri BuildMirrorUri(string? mirror, Uri official) =>
        string.IsNullOrWhiteSpace(mirror) ? official : new Uri(NormalizeMirror(mirror) + official.AbsoluteUri);

    public static async Task<string> InstallAsync(
        CoreRelease release,
        string? mirror,
        string coreDirectory,
        ICoreSignatureVerifier? signatureVerifier,
        IProgress<int>? progress,
        CancellationToken token,
        HttpClient? customClient = null)
    {
        EnsureSupportedVersion(release.Version);
        var platform = GetPlatformPackageSpec();
        if (!release.Download.IsAbsoluteUri || !OssAssetNames(platform.OsToken, platform.FallbackOsToken, release.Version.ToString())
            .Any(name => string.Equals(release.Download.AbsoluteUri,
                $"{ReleaseDownloads}cli-v{release.Version}/{name}", StringComparison.Ordinal)))
            throw new CoreException(OssRequiredMessage());

        bool requirePlatformSignature = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        if (requirePlatformSignature && signatureVerifier == null)
            throw new CoreException(I18n.Get("cli.signature_verifier_unavailable"));

        Directory.CreateDirectory(coreDirectory);
        string stageDir = Path.Combine(coreDirectory, ".download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stageDir);

        bool ownsClient = customClient == null;
        var client = customClient ?? CreateHttpClient();
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(12));

            async Task<string> StageAsync(Uri url, string route, bool verifySignature)
            {
                string attemptDirectory = Directory.CreateDirectory(Path.Combine(stageDir, route)).FullName;
                string archivePath = Path.Combine(attemptDirectory, "bw.zip");
                await DownloadArchiveAsync(client, url, archivePath, release.Size, progress, deadline.Token);
                string executable = await Task.Run(
                    () => ExtractAndVerifyArchive(archivePath, release, verifySignature, signatureVerifier, deadline.Token),
                    deadline.Token);
                await ValidateExecutableVersionAsync(executable, release.Version, deadline.Token);
                return executable;
            }

            string? stagedExe = null;
            if (!string.IsNullOrWhiteSpace(mirror))
            {
                try
                {
                    stagedExe = await StageAsync(BuildMirrorUri(mirror, release.Download), "mirror", verifySignature: true);
                }
                catch (Exception ex) when (!deadline.IsCancellationRequested &&
                    ex is (CoreException or HttpRequestException or IOException or InvalidDataException or OperationCanceledException))
                {
                    // Retry interrupted downloads and failed verification from the official release URL.
                }
            }

            stagedExe ??= await StageAsync(release.Download, "direct",
                verifySignature: requirePlatformSignature || release.FromMirror);
            deadline.Token.ThrowIfCancellationRequested();
            return PublishVerifiedExecutable(stagedExe, release, coreDirectory);
        }
        finally
        {
            if (ownsClient) client.Dispose();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    Directory.Delete(stageDir, recursive: true);
                    break;
                }
                catch (DirectoryNotFoundException) { break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 3) await Task.Delay(80).ConfigureAwait(false);
                }
            }
        }
    }

    internal static string ExtractAndVerifyArchive(
        string archivePath,
        CoreRelease release,
        bool verifySignature,
        ICoreSignatureVerifier? signatureVerifier,
        CancellationToken token)
    {
        string computedHex;
        using (var input = File.OpenRead(archivePath))
        {
            byte[] hash = SHA256.HashData(input);
            computedHex = Convert.ToHexString(hash).ToLowerInvariant();
        }

        if (!string.Equals(computedHex, release.Digest, StringComparison.Ordinal))
            throw new CoreException(I18n.Get("cli.cli_archive_sha_256_mismatch_installation_refused"));

        string exeName = GetPlatformPackageSpec().ExecutableName;
        string stagingPayload = Path.Combine(Path.GetDirectoryName(archivePath)!, "payload");
        Directory.CreateDirectory(stagingPayload);
        string stagedExe = Path.Combine(stagingPayload, exeName);

        using (var zipStream = File.OpenRead(archivePath))
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Read))
        {
            var matches = zip.Entries
                .Where(e => string.Equals(Path.GetFileName(e.FullName), exeName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matches.Count != 1 || matches[0].Length <= 0 || matches[0].Length > MaxExecutableBytes)
                throw new CoreException(I18n.Format("cli.valid_executable_not_found_archive", exeName));

            using var entryStream = matches[0].Open();
            using var outStream = new FileStream(stagedExe, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            entryStream.CopyTo(outStream);
        }

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                File.SetUnixFileMode(
                    stagedExe,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            }
            catch { }
        }

        token.ThrowIfCancellationRequested();
        if (verifySignature && signatureVerifier != null)
        {
            signatureVerifier.VerifyPublisher(stagedExe, token);
        }

        token.ThrowIfCancellationRequested();
        return stagedExe;
    }

    private static string PublishVerifiedExecutable(string stagedExe, CoreRelease release, string coreDirectory)
    {
        string location = Path.Combine(coreDirectory, $"v{release.Version}-oss-{release.Digest[..12]}");
        string exeName = Path.GetFileName(stagedExe);
        string finalExe = Path.Combine(location, exeName);
        if (!Directory.Exists(location))
        {
            Directory.Move(Path.GetDirectoryName(stagedExe)!, location);
        }
        else
        {
            File.Move(stagedExe, finalExe, overwrite: true);
        }

        return finalExe;
    }

    private static async Task<(List<CoreRelease> Releases, bool HasNext, string Fingerprint)> ReadReleasePageAsync(
        HttpClient client,
        Uri uri,
        bool mirrored,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(14));

        try
        {
            Uri current = uri;
            for (int hop = 0; hop < 5; hop++)
            {
                using var resp = await client.GetAsync(current, deadline.Token);
                int status = (int)resp.StatusCode;
                if (status is >= 300 and < 400)
                {
                    var next = resp.Headers.Location;
                    if (next == null || !Uri.TryCreate(current, next, out var resolved) || !IsSafeHttps(resolved))
                        throw new CoreException(I18n.Get("cli.release_api_returned_unsafe_redirect_url"));
                    current = resolved;
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                    throw new CoreException($"HTTP {status}");

                var array = ParseReleaseJson(await resp.Content.ReadAsStringAsync(deadline.Token));
                var parsed = ParseReleaseArray(array);
                bool hasNext = resp.Headers.TryGetValues("Link", out var links)
                    ? links.Any(link => link.Contains("rel=\"next\"", StringComparison.OrdinalIgnoreCase))
                    : array.Count >= ReleasePageSize;
                string fingerprint = string.Join('\n', array.OfType<JsonObject>().Select(item => ReadString(item["tag_name"])));
                return (parsed.Select(r => r with { FromMirror = mirrored }).ToList(), hasNext, fingerprint);
            }

            throw new CoreException(I18n.Get("cli.too_many_redirects_while_querying_releases"));
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new CoreException(I18n.Get("cli.request_timed_out"));
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            throw new CoreException(deadline.IsCancellationRequested ? I18n.Get("cli.request_timed_out") : I18n.Get("cli.network_connection_failed"));
        }
    }

    private static async Task DownloadArchiveAsync(
        HttpClient client,
        Uri uri,
        string archivePath,
        long expectedSize,
        IProgress<int>? progress,
        CancellationToken token)
    {
        Uri current = uri;
        HttpResponseMessage? response = null;
        try
        {
            for (int hop = 0; hop < 6; hop++)
            {
                var candidate = await client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, token);
                int code = (int)candidate.StatusCode;
                if (code is >= 300 and < 400)
                {
                    var next = candidate.Headers.Location;
                    candidate.Dispose();
                    if (next == null || !Uri.TryCreate(current, next, out var resolved) || !IsSafeHttps(resolved))
                        throw new CoreException(I18n.Get("cli.download_url_returned_invalid_https_redirect"));
                    current = resolved;
                    continue;
                }

                if (!candidate.IsSuccessStatusCode)
                {
                    candidate.Dispose();
                    throw new CoreException(I18n.Format("cli.download_server_returned_http", code));
                }

                response = candidate;
                break;
            }

            if (response == null)
                throw new CoreException(I18n.Get("cli.too_many_redirects_while_downloading_archive"));

            await using var netStream = await response.Content.ReadAsStreamAsync(token);
            await using var fileStream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int lastPercent = -1;
            int read;

            while ((read = await netStream.ReadAsync(buffer, token)) > 0)
            {
                totalRead += read;
                if (totalRead > expectedSize)
                    throw new CoreException(I18n.Get("cli.download_size_exceeded"));

                await fileStream.WriteAsync(buffer.AsMemory(0, read), token);
                int pct = (int)(totalRead * 100L / expectedSize);
                if (pct != lastPercent)
                {
                    lastPercent = pct;
                    progress?.Report(pct);
                }
            }

            if (totalRead != expectedSize)
                throw new CoreException(I18n.Get("cli.incomplete_download_byte_count_does_not_match_release"));
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler);
        var ver = Updates.AppUpdateManager.GetCurrentVersion();
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WardType/{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}");
        return client;
    }

    private static bool IsSafeHttps(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);
}
