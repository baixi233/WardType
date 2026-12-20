using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Headless.XUnit;
using WardType.App.Services;
using WardType.Core.Configuration;
using WardType.Core.CoreManagement;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using WardType.Core.Vault;
using Xunit;

namespace WardType.Tests;

[Collection("GlobalI18n")]
public sealed class VaultConcurrencyAndCoreTests
{
    [Fact]
    public async Task CoreManager_Lists_Minimum_And_Blocks_Older_Download_Before_Connecting()
    {
        var oldest = new Version(2025, 9, 0);
        var older = new Version(2025, 8, 0);
        var feed = new JsonArray();
        foreach (var version in new[] { older, oldest })
        {
            string tag = $"cli-v{version}";
            string name = $"bw-oss-windows-{version}.zip";
            feed.Add(new JsonObject
            {
                ["tag_name"] = tag,
                ["draft"] = false,
                ["prerelease"] = false,
                ["assets"] = new JsonArray(new JsonObject
                {
                    ["name"] = name,
                    ["browser_download_url"] = $"https://github.com/bitwarden/clients/releases/download/{tag}/{name}",
                    ["digest"] = $"sha256:{new string('0', 64)}",
                    ["size"] = 1024
                })
            });
        }

        var accepted = Assert.Single(CoreManager.ParseReleases(feed.ToJsonString(), "windows"));
        Assert.Equal(oldest, accepted.Version);

        using var client = new HttpClient(new StubHttpMessageHandler(_ => throw new InvalidOperationException("Unexpected HTTP request.")));
        string root = Path.Combine(Path.GetTempPath(), "vt-old-core-" + Guid.NewGuid().ToString("N"));
        var error = await Assert.ThrowsAsync<CoreException>(() => CoreManager.InstallAsync(
            accepted with { Version = older }, null, root, null, null, CancellationToken.None, client));
        Assert.Contains(older.ToString(), error.Message);
        Assert.Contains(oldest.ToString(), error.Message);
        Assert.False(Directory.Exists(root));
    }

    [AvaloniaFact]
    public async Task CoreActivation_Rejects_Old_Cli_On_Startup_And_Manual_Selection()
    {
        if (!OperatingSystem.IsWindows()) return;

        string root = Directory.CreateTempSubdirectory("vt-core-version-").FullName;
        try
        {
            string oldCli = await CompileFakeBitwardenCliAsync(Directory.CreateDirectory(Path.Combine(root, "old")).FullName, "2025.8.0");
            string supportedCli = await CompileFakeBitwardenCliAsync(Directory.CreateDirectory(Path.Combine(root, "supported")).FullName, "2025.9.0");
            string commercialCli = await CompileFakeBitwardenCliAsync(Directory.CreateDirectory(Path.Combine(root, "bit")).FullName,
                "2025.9.0", commercial: true);
            static WardType.App.Platform.PlatformServices CreateUnsignedTestPlatform()
            {
                var defaults = WardType.App.Platform.PlatformServices.CreateDefault();
                return new WardType.App.Platform.PlatformServices
                {
                    WindowPlatform = defaults.WindowPlatform,
                    AutoTypeInjector = defaults.AutoTypeInjector,
                    HotkeyService = defaults.HotkeyService,
                    SessionMonitor = defaults.SessionMonitor,
                    SignatureVerifier = null
                };
            }

            var prefs = new Preferences { Cli = oldCli, Accounts = new() { new AccountProfile { Id = AccountProfile.DefaultAccountId } } };
            using var controller = new AppController(CreateUnsignedTestPlatform(), customPreferences: prefs, customDataDirectory: root);
            Assert.Null(controller.CliPath);

            await controller.InitializeStatusAsync();
            Assert.Null(controller.CliPath);
            Assert.Contains("2025.8.0", controller.LastStatusMessage);
            Assert.Contains("2025.9.0", controller.LastStatusMessage);
            Assert.False(Directory.Exists(Preferences.GetAccountVaultDirectory(AccountProfile.DefaultAccountId, root)));

            await controller.ActivateCoreAsync(supportedCli, expectedVersion: null);
            Assert.Equal(new Version(2025, 9, 0), controller.CoreVersion);

            var error = await Assert.ThrowsAsync<CoreException>(() => controller.ActivateCoreAsync(oldCli, expectedVersion: null));
            Assert.Contains("2025.8.0", error.Message);
            Assert.Contains("2025.9.0", error.Message);
            var editionError = await Assert.ThrowsAsync<CoreException>(() => controller.ActivateCoreAsync(commercialCli, expectedVersion: null));
            Assert.Contains("OSS", editionError.Message);
            Assert.Equal(supportedCli, controller.CliPath);
            Assert.Equal(supportedCli, Preferences.Load(Path.Combine(root, "settings.json")).Cli);

            File.Copy(oldCli, Path.Combine(root, BitwardenCliVault.CliExecutableName));
            string managedRoot = Path.Combine(root, "core");
            string mislabeled = Directory.CreateDirectory(Path.Combine(managedRoot, "v2025.10.0-oss-0123456789ab")).FullName;
            string compatible = Directory.CreateDirectory(Path.Combine(managedRoot, "v2025.9.0-oss-0123456789ab")).FullName;
            string managedCommercial = Directory.CreateDirectory(Path.Combine(managedRoot, "v2025.11.0-bit-0123456789ab")).FullName;
            File.Copy(commercialCli, Path.Combine(managedCommercial, BitwardenCliVault.CliExecutableName));
            File.Copy(supportedCli, Path.Combine(mislabeled, BitwardenCliVault.CliExecutableName));
            string compatibleCli = Path.Combine(compatible, BitwardenCliVault.CliExecutableName);
            File.Copy(supportedCli, compatibleCli);
            using var discovered = new AppController(CreateUnsignedTestPlatform(), customPreferences: new Preferences(), customDataDirectory: root);
            await discovered.InitializeStatusAsync();
            Assert.Equal(compatibleCli, discovered.CliPath);
            Assert.Equal(new Version(2025, 9, 0), discovered.CoreVersion);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CoreManager_Parses_Release_Feed_And_Verifies_Archive_Hash_And_Size()
    {
        I18n.Configure(I18n.ZhCnCode);
        string tempRoot = Path.Combine(Path.GetTempPath(), "vt-core-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string zipPath = Path.Combine(tempRoot, "bw-windows-2026.10.0.zip");
            using (var fs = File.Create(zipPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry(BitwardenCliVault.CliExecutableName);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write("mock-bw-binary-payload");
            }

            byte[] zipBytes = File.ReadAllBytes(zipPath);
            string sha256 = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();

            string feedJson = $$"""
            [
              {
                "tag_name": "cli-v2026.11.0",
                "draft": false,
                "prerelease": false,
                "assets": [
                  {
                    "name": "bw-bit-windows-2026.11.0.zip",
                    "browser_download_url": "https://github.com/bitwarden/clients/releases/download/cli-v2026.11.0/bw-bit-windows-2026.11.0.zip",
                    "digest": "sha256:{{sha256}}",
                    "size": {{zipBytes.Length}}
                  },
                  {
                    "name": "bw-oss-windows-2026.11.0.zip",
                    "browser_download_url": "https://github.com/example-owner/clients/releases/download/cli-v2026.11.0/bw-oss-windows-2026.11.0.zip",
                    "digest": "sha256:{{sha256}}",
                    "size": {{zipBytes.Length}}
                  },
                  {
                    "name": "bw-oss-windows-2026.11.0.zip",
                    "browser_download_url": "https://github.com/bitwarden/clients/releases/download/cli-v2026.11.0/bw-oss-windows-2026.11.0.zip",
                    "digest": "sha256:{{sha256}}",
                    "size": {{zipBytes.Length}}
                  }
                ]
              },
              {
                "tag_name": "cli-v2026.10.0",
                "draft": false,
                "prerelease": false,
                "assets": [
                  {
                    "name": "bw-windows-2026.10.0.zip",
                    "browser_download_url": "https://github.com/bitwarden/clients/releases/download/cli-v2026.10.0/bw-windows-2026.10.0.zip",
                    "digest": "sha256:{{sha256}}",
                    "size": {{zipBytes.Length}}
                  }
                ]
              }
            ]
            """;

            var releases = CoreManager.ParseReleases(feedJson, "windows", null, "Windows x64");
            var oss = Assert.Single(releases);
            Assert.Equal(new Version(2026, 11, 0), oss.Version);
            Assert.Equal("https://github.com/bitwarden/clients/releases/download/cli-v2026.11.0/bw-oss-windows-2026.11.0.zip",
                oss.Download.AbsoluteUri);

            string exePath = CoreManager.ExtractAndVerifyArchive(
                zipPath,
                releases[0],
                verifySignature: false,
                signatureVerifier: null,
                CancellationToken.None);

            Assert.True(File.Exists(exePath));
            Assert.Equal(BitwardenCliVault.CliExecutableName, Path.GetFileName(exePath));

            // Tampered digest must be rejected!
            var wrongDigestRelease = releases[0] with { Digest = new string('0', 64) };
            Assert.Throws<CoreException>(() => CoreManager.ExtractAndVerifyArchive(
                zipPath,
                wrongDigestRelease,
                verifySignature: false,
                signatureVerifier: null,
                CancellationToken.None));
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CoreManager_Mirror_Query_Falls_Back_To_Official_When_Mirror_Fails(bool malformedFeed)
    {
        I18n.Configure(I18n.ZhCnCode);
        const string validSha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string osToken = CoreManager.GetPlatformPackageSpec().OsToken;
        string officialJson = $$"""
        [
          {
            "tag_name": "cli-v2026.11.0",
            "draft": false,
            "prerelease": false,
            "assets": [
              {
                "name": "bw-oss-{{osToken}}-2026.11.0.zip",
                "browser_download_url": "https://github.com/bitwarden/clients/releases/download/cli-v2026.11.0/bw-oss-{{osToken}}-2026.11.0.zip",
                "digest": "sha256:{{validSha}}",
                "size": 1024
              }
            ]
          }
        ]
        """;

        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.Host == "mirror.example.com")
                return malformedFeed
                    ? new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""[{"tag_name": {"unexpected": true}}]""")
                    }
                    : new HttpResponseMessage(HttpStatusCode.BadGateway);

            Assert.StartsWith("https://api.github.com/repos/bitwarden/clients/releases?", req.RequestUri.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(officialJson, Encoding.UTF8, "application/json")
            };
        });

        using var client = new HttpClient(handler);
        var logs = new List<string>();
        var list = await CoreManager.GetReleasesAsync("https://mirror.example.com/", logs.Add, CancellationToken.None, client);

        Assert.Single(list);
        Assert.False(list[0].FromMirror);
        Assert.Contains(logs, m => m.Contains("回退"));
    }

    [Fact]
    public async Task CoreManager_Mirror_Partial_Results_Are_Discarded_On_Fallback()
    {
        const string validSha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string osToken = CoreManager.GetPlatformPackageSpec().OsToken;
        string ReleaseJson(string version) => $$"""
        [
          {
            "tag_name": "cli-v{{version}}",
            "draft": false,
            "prerelease": false,
            "assets": [
              {
                "name": "bw-oss-{{osToken}}-{{version}}.zip",
                "browser_download_url": "https://github.com/bitwarden/clients/releases/download/cli-v{{version}}/bw-oss-{{osToken}}-{{version}}.zip",
                "digest": "sha256:{{validSha}}",
                "size": 1024
              }
            ]
          }
        ]
        """;

        var delivered = new List<IReadOnlyList<CoreRelease>>();
        var handler = new StubHttpMessageHandler(req =>
        {
            string body = req.RequestUri!.Host == "mirror.example.com"
                ? ReleaseJson("2099.1.0")
                : ReleaseJson("2026.11.0");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        });

        using var client = new HttpClient(handler);
        var list = await CoreManager.GetReleasesAsync("https://mirror.example.com/", null, CancellationToken.None, client, delivered.Add);

        var only = Assert.Single(list);
        Assert.Equal(new Version(2026, 11, 0), only.Version);
        Assert.False(only.FromMirror);
        var deliveredVersions = delivered.SelectMany(p => p).Select(r => r.Version).ToList();
        Assert.Equal(new[] { new Version(2026, 11, 0) }, deliveredVersions);
    }

    [Fact]
    public async Task CoreManager_PagingStopsAtMaxReleasePages()
    {
        I18n.Configure(I18n.ZhCnCode);
        int requested = 0;
        using var client = new HttpClient(new StubHttpMessageHandler(request =>
        {
            int page = ++requested;
            var body = $$"""[{"tag_name":"unstable-{{page}}"}]""";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation("Link",
                $"<https://api.github.com/repos/bitwarden/clients/releases?per_page=40&page={page + 1}>; rel=\"next\"");
            return response;
        }));

        await Assert.ThrowsAsync<CoreException>(() =>
            CoreManager.GetReleasesAsync(null, null, CancellationToken.None, client));
        Assert.Equal(CoreManager.MaxReleasePages, requested);
    }

    [Fact]
    public async Task CoreManager_Streams_Nonempty_Pages_And_Stops_At_Twenty_Unique_Oss_Releases()
    {
        string os = CoreManager.GetPlatformPackageSpec().OsToken;
        JsonObject BuildRelease(int patch, string kind = "oss")
        {
            string version = $"2026.11.{patch}";
            string tag = kind == "desktop" ? $"desktop-v{version}" : $"cli-v{version}";
            string file = $"bw-{kind}-{os}-{version}.zip";
            return new JsonObject
            {
                ["tag_name"] = tag,
                ["draft"] = false,
                ["prerelease"] = false,
                ["assets"] = new JsonArray(new JsonObject
                {
                    ["name"] = file,
                    ["browser_download_url"] = $"https://github.com/bitwarden/clients/releases/download/{tag}/{file}",
                    ["digest"] = $"sha256:{new string('a', 64)}",
                    ["size"] = 1024
                })
            };
        }

        var delivered = new List<IReadOnlyList<CoreRelease>>();
        int requested = 0;
        using var client = new HttpClient(new StubHttpMessageHandler(request =>
        {
            int page = ++requested;
            Assert.EndsWith($"&page={page}", request.RequestUri!.Query);
            JsonArray releases;
            switch (page)
            {
                case 1:
                    releases = new JsonArray(BuildRelease(39), BuildRelease(38), BuildRelease(37),
                        BuildRelease(40, "bit"), BuildRelease(40, "desktop"));
                    break;
                case 2:
                    Assert.Equal(3, Assert.Single(delivered).Count);
                    releases = new JsonArray(BuildRelease(36, "bit"), BuildRelease(36, "desktop"));
                    break;
                case 3:
                    Assert.Single(delivered);
                    releases = new JsonArray(Enumerable.Range(10, 28).Reverse().Select(patch => BuildRelease(patch)).ToArray());
                    break;
                default:
                    throw new InvalidOperationException("The query already found twenty eligible releases.");
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releases.ToJsonString()) };
            response.Headers.TryAddWithoutValidation("Link",
                $"<https://api.github.com/repos/bitwarden/clients/releases?per_page=40&page={page + 1}>; rel=\"next\"");
            return response;
        }));

        var result = await CoreManager.GetReleasesAsync(null, null, CancellationToken.None, client, delivered.Add);
        Assert.Equal(3, requested);
        Assert.Equal(new[] { 3, 17 }, delivered.Select(page => page.Count));
        Assert.Equal(20, result.Select(release => release.Version).Distinct().Count());
        Assert.Equal(new Version(2026, 11, 39), result[0].Version);
        Assert.Equal(new Version(2026, 11, 20), result[^1].Version);
    }

    [Fact]
    public async Task CoreManager_Verifies_Staged_Cli_And_Retries_A_Corrupt_Mirror_Download()
    {
        if (!OperatingSystem.IsWindows()) return;

        static byte[] ArchiveCli(string path)
        {
            using var buffer = new MemoryStream();
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
                archive.CreateEntryFromFile(path, BitwardenCliVault.CliExecutableName);
            return buffer.ToArray();
        }

        string root = Directory.CreateTempSubdirectory("vt-core-install-").FullName;
        string coreDirectory = Path.Combine(root, "core");
        try
        {
            var release = new CoreRelease
            {
                Version = new Version(2025, 9, 0),
                Download = new Uri("https://github.com/bitwarden/clients/releases/download/cli-v2025.9.0/bw-oss-windows-2025.9.0.zip"),
                Digest = string.Empty,
                Size = 0,
                PlatformLabel = "Windows x64"
            };
            var verifiedExecutables = new List<string>();
            var signatureVerifier = new StubSignatureVerifier(verifiedExecutables.Add);
            byte[] oldArchive = ArchiveCli(await CompileFakeBitwardenCliAsync(
                Directory.CreateDirectory(Path.Combine(root, "old")).FullName, "2025.8.0"));
            using (var client = new HttpClient(new StubHttpMessageHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(oldArchive) })))
            {
                var mismatch = release with { Digest = Convert.ToHexString(SHA256.HashData(oldArchive)).ToLowerInvariant(), Size = oldArchive.Length };
                await Assert.ThrowsAsync<CoreException>(() => CoreManager.InstallAsync(mismatch,
                    null, coreDirectory, signatureVerifier, null, CancellationToken.None, client));
                Assert.Single(verifiedExecutables);
                Assert.Empty(Directory.EnumerateFileSystemEntries(coreDirectory));
            }

            verifiedExecutables.Clear();
            byte[] valid = ArchiveCli(await CompileFakeBitwardenCliAsync(
                Directory.CreateDirectory(Path.Combine(root, "valid")).FullName, "2025.9.0"));
            release = release with { Digest = Convert.ToHexString(SHA256.HashData(valid)).ToLowerInvariant(), Size = valid.Length };
            var fetchedHosts = new List<string>();
            byte[] corrupt = (byte[])valid.Clone();
            corrupt[0] ^= 1;
            using var retryClient = new HttpClient(new StubHttpMessageHandler(request =>
            {
                string host = request.RequestUri!.Host;
                fetchedHosts.Add(host);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(host == "mirror.example.com" ? corrupt : valid)
                };
            }));
            string installed = await CoreManager.InstallAsync(release, "https://mirror.example.com/",
                coreDirectory, signatureVerifier, null, CancellationToken.None, retryClient);
            Assert.Equal(new[] { "mirror.example.com", "github.com" }, fetchedHosts);
            Assert.Equal(BitwardenCliVault.CliExecutableName, Path.GetFileName(Assert.Single(verifiedExecutables)));
            Assert.Equal(installed, Assert.Single(CoreManager.GetInstalled(coreDirectory)).FilePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, new[] { "github.com" })]
    [InlineData("https://mirror.example.com/", new[] { "mirror.example.com", "github.com" })]
    public async Task CoreManager_Rejects_Unverified_Download_Before_Running_Cli(string? mirror, string[] expectedHosts)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;

        var platform = CoreManager.GetPlatformPackageSpec();
        var version = CoreManager.MinimumSupportedVersion;
        byte[] archiveBytes;
        using (var buffer = new MemoryStream())
        {
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = archive.CreateEntry(platform.ExecutableName).Open())
                entry.Write("Untrusted test CLI"u8);
            archiveBytes = buffer.ToArray();
        }

        var release = new CoreRelease
        {
            Version = version,
            Download = new Uri(
                $"https://github.com/bitwarden/clients/releases/download/cli-v{version}/bw-oss-{platform.OsToken}-{version}.zip"),
            Digest = Convert.ToHexString(SHA256.HashData(archiveBytes)).ToLowerInvariant(),
            Size = archiveBytes.Length,
            PlatformLabel = platform.PlatformLabel
        };
        var fetchedHosts = new List<string>();
        using var client = new HttpClient(new StubHttpMessageHandler(request =>
        {
            fetchedHosts.Add(request.RequestUri!.Host);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archiveBytes) };
        }));
        var rejection = new CoreException("Test signature rejected.");
        int signatureChecks = 0;
        var verifier = new StubSignatureVerifier(_ =>
        {
            signatureChecks++;
            throw rejection;
        });

        string root = Directory.CreateTempSubdirectory("vt-core-signature-").FullName;
        string coreDirectory = Path.Combine(root, "core");
        try
        {
            var missingVerifier = await Assert.ThrowsAsync<CoreException>(() => CoreManager.InstallAsync(
                release, mirror, coreDirectory, null, null, CancellationToken.None, client));
            Assert.Equal(I18n.Get("cli.signature_verifier_unavailable"), missingVerifier.Message);
            Assert.Empty(fetchedHosts);

            var rejected = await Assert.ThrowsAsync<CoreException>(() => CoreManager.InstallAsync(
                release, mirror, coreDirectory, verifier, null, CancellationToken.None, client));
            Assert.Same(rejection, rejected);
            Assert.Equal(expectedHosts, fetchedHosts);
            Assert.Equal(expectedHosts.Length, signatureChecks);
            Assert.Empty(Directory.EnumerateFileSystemEntries(coreDirectory));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DualDevice_Sync_Merges_Desktop_Rules_Onto_Latest_Password_And_Detects_FullEdit_Conflict()
    {
        // Simulates the exact dual-device acceptance scenario in WardType-Desktop-Plan.docx:
        // Device A updates password & adds custom field on cloud; Device B holds older local cache,
        // adds a desktop rule -> sync pulls Device A's latest item, merges rule with match=5, preserves new password & website URIs!
        string workDir = Path.Combine(Path.GetTempPath(), "vt-dual-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            string fakeCli = await CompileFakeBitwardenCliAsync(workDir);
            string localCacheFile = Path.Combine(workDir, "local_item.json");
            string cloudServerFile = Path.Combine(workDir, "cloud_item.json");

            var v1Item = new JsonObject
            {
                ["id"] = "item-100",
                ["type"] = 1,
                ["name"] = "Corporate ERP",
                ["favorite"] = true,
                ["revisionDate"] = "2026-11-24T06:00:00.000Z",
                ["fields"] = new JsonArray
                {
                    new JsonObject { ["name"] = "Dept", ["value"] = "Finance", ["type"] = 0 }
                },
                ["login"] = new JsonObject
                {
                    ["username"] = "corp_user",
                    ["password"] = "old-password-v1",
                    ["totp"] = "JBSWY3DPEHPK3PXP",
                    ["uris"] = new JsonArray
                    {
                        new JsonObject { ["uri"] = "https://erp.example.com/login", ["match"] = 1 }
                    }
                }
            };

            // Device B initially has v1 in local cache
            File.WriteAllText(localCacheFile, v1Item.ToJsonString());

            // Meanwhile Device A updates password in official client (v2 on cloud server)
            var v2Cloud = JsonNode.Parse(v1Item.ToJsonString())!.AsObject();
            v2Cloud["revisionDate"] = "2026-11-24T07:00:00.000Z";
            v2Cloud["login"]!["password"] = "new-cloud-password-from-device-A";
            File.WriteAllText(cloudServerFile, v2Cloud.ToJsonString());

            using var vault = new BitwardenCliVault(fakeCli, workDir);
            await vault.UnlockAsync("master-pass", CancellationToken.None);

            DesktopUriRule.TryParse("wardtype://win/erp-client.exe?field=exe", out var newRule);
            string syncFailure = Path.Combine(workDir, "fail-sync");
            File.WriteAllText(syncFailure, "");
            var ruleError = await Assert.ThrowsAsync<VaultException>(() =>
                vault.MutateDesktopRulesAsync("item-100", new[] { newRule! }, Array.Empty<string>(), CancellationToken.None));
            var saveError = await Assert.ThrowsAsync<VaultException>(() =>
                vault.SaveAsync("item-100", new LoginDetails { Name = "Stale edit" },
                    expectedRevisionDate: "2026-11-24T06:00:00.000Z", CancellationToken.None));
            Assert.Equal(I18n.Get("vault.sync_required_before_write"), ruleError.Message);
            Assert.Equal(ruleError.Message, saveError.Message);
            Assert.Equal(v1Item.ToJsonString(), File.ReadAllText(localCacheFile));
            Assert.Equal(v2Cloud.ToJsonString(), File.ReadAllText(cloudServerFile));
            File.Delete(syncFailure);

            var merged = await vault.MutateDesktopRulesAsync("item-100", new[] { newRule! }, Array.Empty<string>(), CancellationToken.None);

            Assert.Equal("new-cloud-password-from-device-A", merged.Password);
            Assert.Single(merged.WebsiteUris);
            Assert.Equal("https://erp.example.com/login", merged.WebsiteUris[0].Uri);
            Assert.Equal(1, merged.WebsiteUris[0].Match); // Original match mode preserved!
            Assert.Single(merged.CustomFields);
            Assert.Equal("Finance", merged.CustomFields[0].Value);
            Assert.Single(merged.DesktopRules);
            Assert.Equal("erp-client.exe", merged.DesktopRules[0].Value);

            // Verify raw persisted JSON uses Bitwarden Never match = 5 for wardtype:// URI
            var rawSaved = JsonNode.Parse(File.ReadAllText(cloudServerFile))!.AsObject();
            var savedUris = rawSaved["login"]!["uris"]!.AsArray();
            Assert.Equal(2, savedUris.Count);
            Assert.Equal(5, savedUris[1]!["match"]!.GetValue<int>());

            // 2. If Device B tries a full credential SaveAsync based on an outdated revisionDate, it MUST stop & throw ConcurrencyConflictException!
            await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
                vault.SaveAsync("item-100", merged, expectedRevisionDate: "2026-11-24T06:00:00.000Z", CancellationToken.None));
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { }
        }
    }

    /// <summary>
    /// Guards the fast save path: a full sync right before every write costs seconds on large
    /// vaults, so it is skipped while the last sync is fresh, and a genuine concurrent edit is
    /// retried once after a forced sync instead of failing the save.
    /// </summary>
    [Fact]
    public async Task MutateDesktopRules_Skips_Redundant_Sync_And_Retries_On_Concurrency_Conflict()
    {
        if (!OperatingSystem.IsWindows()) return; // the fake bw.exe compiler helper is Windows-only

        string workDir = Path.Combine(Path.GetTempPath(), "vt-save-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            string fakeCli = await CompileFakeBitwardenCliAsync(workDir);
            var item = new JsonObject
            {
                ["id"] = "item-100",
                ["type"] = 1,
                ["name"] = "Corporate ERP",
                ["revisionDate"] = "2026-11-24T06:00:00.000Z",
                ["login"] = new JsonObject
                {
                    ["username"] = "corp_user",
                    ["password"] = "old-password-v1",
                    ["uris"] = new JsonArray()
                }
            };
            File.WriteAllText(Path.Combine(workDir, "local_item.json"), item.ToJsonString());
            File.WriteAllText(Path.Combine(workDir, "cloud_item.json"), item.ToJsonString());

            using var vault = new BitwardenCliVault(fakeCli, workDir);
            await vault.UnlockAsync("master-pass", CancellationToken.None);

            DesktopUriRule.TryParse("wardtype://win/erp-client.exe?field=exe", out var firstRule);
            DesktopUriRule.TryParse("wardtype://win/erp-client-2.exe?field=exe", out var secondRule);

            // No recent sync yet: the first write must sync before editing.
            await vault.MutateDesktopRulesAsync("item-100", new[] { firstRule! }, Array.Empty<string>(), CancellationToken.None);
            Assert.Equal(1, CountSyncs(workDir));

            // Inside the freshness window the write must not pay for another full sync.
            await vault.MutateDesktopRulesAsync("item-100", new[] { secondRule! }, Array.Empty<string>(), CancellationToken.None);
            Assert.Equal(1, CountSyncs(workDir));
            Assert.Equal(2, ReadCloudRulesCount(workDir));

            // A concurrent edit from another device is merged after one forced sync, not rejected.
            File.WriteAllText(Path.Combine(workDir, "fail-edit-once"), string.Empty);
            var merged = await vault.MutateDesktopRulesAsync("item-100",
                Array.Empty<DesktopUriRule>(), new[] { firstRule!.CanonicalUri }, CancellationToken.None);
            Assert.Equal(2, CountSyncs(workDir));
            Assert.Single(merged.DesktopRules);
            Assert.Equal(secondRule!.Value, merged.DesktopRules[0].Value);
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { }
        }
    }

    [Fact]
    public async Task BitwardenCliVault_ListPopulatesDetailsCacheForInstantInspection()
    {
        if (!OperatingSystem.IsWindows()) return;

        string workDir = Path.Combine(Path.GetTempPath(), "wt-list-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            string fakeCli = await CompileFakeBitwardenCliAsync(workDir);
            string itemJson = """
                {
                  "id": "item-cache-1",
                  "type": 1,
                  "name": "Example Account",
                  "notes": "Vault note",
                  "revisionDate": "2026-12-01T00:00:00.000Z",
                  "login": {
                    "username": "alice@example.com",
                    "password": "s3cr3t-password",
                    "totp": "JBSWY3DPEHPK3PXP",
                    "uris": [{ "uri": "https://example.com", "match": 0 }]
                  }
                }
                """;
            await File.WriteAllTextAsync(Path.Combine(workDir, "local_item.json"), itemJson);
            await File.WriteAllTextAsync(Path.Combine(workDir, "cloud_item.json"), itemJson);

            using var vault = new BitwardenCliVault(fakeCli, workDir, usePrivatePipe: false);
            await vault.UnlockAsync("master", CancellationToken.None);

            var list = await vault.ListAsync(CancellationToken.None);
            Assert.Single(list);

            var first = await vault.GetLoginAsync("item-cache-1", CancellationToken.None);
            Assert.Equal("s3cr3t-password", first.Password);
            Assert.Equal("Vault note", first.Notes);
            first.Password = "mutated-by-caller";

            var second = await vault.GetLoginAsync("item-cache-1", CancellationToken.None);
            Assert.Equal("s3cr3t-password", second.Password);
            Assert.Equal(0, CountGetItems(workDir));

            // Sync invalidates the in-memory details cache until the next ListAsync refresh.
            await vault.SyncAsync(CancellationToken.None);
            var afterSync = await vault.GetLoginAsync("item-cache-1", CancellationToken.None);
            Assert.Equal("s3cr3t-password", afterSync.Password);
            Assert.Equal(1, CountGetItems(workDir));
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { }
        }
    }

    private static int CountGetItems(string workDir)
    {
        string log = Path.Combine(workDir, "get_item_log.txt");
        return File.Exists(log) ? File.ReadAllLines(log).Length : 0;
    }

    private static int CountSyncs(string workDir)
    {
        string log = Path.Combine(workDir, "sync_log.txt");
        return File.Exists(log) ? File.ReadAllLines(log).Length : 0;
    }

    private static int ReadCloudRulesCount(string workDir)
    {
        var cloud = JsonNode.Parse(File.ReadAllText(Path.Combine(workDir, "cloud_item.json")))!.AsObject();
        var uris = cloud["login"]!["uris"]!.AsArray();
        return uris.Count(u => u?["uri"]?.GetValue<string>().StartsWith(DesktopUriRule.SchemePrefix, StringComparison.Ordinal) == true);
    }

    private static async Task<string> CompileFakeBitwardenCliAsync(string workDir,
        string reportedVersion = "2026.10.0", bool commercial = false)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Fake bw.exe compiler helper is configured for Windows test host.");

        // Build a tiny standalone mock bw.exe using system csc.exe so BitwardenCliVault tests real process & stdin/env pipes!
        string srcPath = Path.Combine(workDir, "FakeBw.cs");
        string exePath = Path.Combine(workDir, "bw.exe");
        string code = $$"""
        using System;
        using System.IO;
        using System.Text;

        class Program
        {
            static int Main(string[] args)
            {
                Console.OutputEncoding = Encoding.UTF8;
                string dir = Environment.GetEnvironmentVariable("BITWARDENCLI_APPDATA_DIR") ?? ".";
                string localFile = Path.Combine(dir, "local_item.json");
                string cloudFile = Path.Combine(dir, "cloud_item.json");

                if (args.Length == 0) return 1;
                string cmd = args[0];
                if (cmd == "--version") { Console.WriteLine("{{reportedVersion}}"); return 0; }
                if (cmd == "--help")
                {
                    Console.WriteLine("  serve [options]  Start a RESTful API webserver.");
                    if ({{(commercial ? "true" : "false")}})
                        Console.WriteLine("  device-approval [options]  Manage device approvals.");
                    return 0;
                }
                if (cmd == "status") { Console.WriteLine("{\"status\":\"unlocked\"}"); return 0; }
                if (cmd == "unlock")
                {
                    string pw = Environment.GetEnvironmentVariable("WARDTYPE_UNLOCK_PASSWORD");
                    if (string.IsNullOrEmpty(pw)) return 1;
                    Console.WriteLine("mock_session_key_123456");
                    return 0;
                }
                if (cmd == "sync")
                {
                    if (File.Exists(Path.Combine(dir, "fail-sync")))
                    {
                        Console.Error.WriteLine("Simulated sync failure.");
                        return 1;
                    }
                    File.AppendAllText(Path.Combine(dir, "sync_log.txt"), "sync\n");
                    if (File.Exists(cloudFile)) File.Copy(cloudFile, localFile, true);
                    Console.WriteLine("Syncing complete.");
                    return 0;
                }
                if (cmd == "list")
                {
                    string item = File.ReadAllText(localFile, Encoding.UTF8);
                    Console.WriteLine("[" + item + "]");
                    return 0;
                }
                if (cmd == "get" && args.Length >= 3 && args[1] == "item")
                {
                    File.AppendAllText(Path.Combine(dir, "get_item_log.txt"), args[2] + "\n");
                    Console.WriteLine(File.ReadAllText(localFile, Encoding.UTF8));
                    return 0;
                }
                if (cmd == "edit" && args.Length >= 3 && args[1] == "item")
                {
                    // Simulate a concurrent edit from another device exactly once.
                    string conflictOnce = Path.Combine(dir, "fail-edit-once");
                    if (File.Exists(conflictOnce))
                    {
                        File.Delete(conflictOnce);
                        Console.Error.WriteLine("The item is out of date.");
                        return 1;
                    }
                    string b64 = Console.In.ReadToEnd().Trim();
                    string json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                    // Update revisionDate on server write
                    File.WriteAllText(cloudFile, json, Encoding.UTF8);
                    File.WriteAllText(localFile, json, Encoding.UTF8);
                    Console.WriteLine(json);
                    return 0;
                }
                return 1;
            }
        }
        """;

        await File.WriteAllTextAsync(srcPath, code, Encoding.UTF8);
        string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        var psi = new System.Diagnostics.ProcessStartInfo(csc, $"/nologo /out:\"{exePath}\" \"{srcPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        await proc.WaitForExitAsync();
        Assert.Equal(0, proc.ExitCode);
        return exePath;
    }

    [Fact]
    public async Task BitwardenCliVault_UsePrivatePipe_Serves_List_And_Get_And_FallsBack_On_Failure()
    {
        if (!OperatingSystem.IsWindows()) return;

        var workDir = Directory.CreateTempSubdirectory("wt-private-pipe-");
        try
        {
            File.WriteAllText(Path.Combine(workDir.FullName, "local_item.json"), """
                {"id":"pipe-item","type":1,"name":"Pipe Test","revisionDate":"2026-11-01T00:00:00.000Z","login":{"username":"pipe-user","password":"pipe-pass","totp":"","uris":[]}}
                """, Encoding.UTF8);

            string srcPath = Path.Combine(workDir.FullName, "FakePipeBw.cs");
            string exePath = Path.Combine(workDir.FullName, "bw.exe");
            string code = """
            using System;
            using System.IO;
            using System.Runtime.InteropServices;
            using System.Text;
            using Microsoft.Win32.SafeHandles;

            class Program
            {
                [DllImport("kernel32.dll")]
                private static extern IntPtr GetStdHandle(int nStdHandle);

                static int Main(string[] args)
                {
                    Console.OutputEncoding = Encoding.UTF8;
                    string dir = Environment.GetEnvironmentVariable("BITWARDENCLI_APPDATA_DIR") ?? ".";
                    string localFile = Path.Combine(dir, "local_item.json");
                    if (args.Length == 0) return 1;
                    string cmd = args[0];
                    if (cmd == "--version") { Console.WriteLine("2026.10.0"); return 0; }
                    if (cmd == "unlock") { Console.WriteLine("mock_session_pipe"); return 0; }
                    if (cmd == "status") { Console.WriteLine("{\"status\":\"unlocked\"}"); return 0; }
                    if (cmd == "list")
                    {
                        string kind = args.Length >= 2 ? args[1] : "";
                        Console.WriteLine(kind == "folders" ? "[]" : "[" + File.ReadAllText(localFile, Encoding.UTF8) + "]");
                        return 0;
                    }
                    if (cmd == "sync")
                    {
                        Console.WriteLine("Syncing complete.");
                        return 0;
                    }
                    if (cmd == "get" && args.Length >= 3 && args[1] == "item")
                    {
                        File.AppendAllText(Path.Combine(dir, "get_item_log.txt"), args[2] + "\n");
                        Console.WriteLine(File.ReadAllText(localFile, Encoding.UTF8));
                        return 0;
                    }
                    if (cmd == "serve")
                    {
                        var handle = new SafeFileHandle(GetStdHandle(-10), ownsHandle: false);
                        using (var pipe = new FileStream(handle, FileAccess.ReadWrite, 4096, isAsync: false))
                        {
                            while (true)
                            {
                                string reqLine = ReadHttpRequestLine(pipe);
                                if (reqLine == null) return 0;
                                if (File.Exists(Path.Combine(dir, "fail-serve"))) return 0;
                                string[] parts = reqLine.Split(' ');
                                string target = parts.Length >= 2 ? parts[1] : "/";
                                string body;
                                if (target == "/status")
                                {
                                    body = "{\"success\":true,\"data\":{\"status\":\"unlocked\"}}";
                                }
                                else if (target == "/list/object/folders")
                                {
                                    body = "{\"success\":true,\"data\":{\"data\":[]}}";
                                }
                                else if (target == "/list/object/items")
                                {
                                    File.AppendAllText(Path.Combine(dir, "serve_log.txt"), "list\n");
                                    body = "{\"success\":true,\"data\":{\"data\":[" + File.ReadAllText(localFile, Encoding.UTF8) + "]}}";
                                }
                                else if (target.StartsWith("/object/item/", StringComparison.Ordinal))
                                {
                                    File.AppendAllText(Path.Combine(dir, "serve_log.txt"), target + "\n");
                                    body = "{\"success\":true,\"data\":" + File.ReadAllText(localFile, Encoding.UTF8) + "}";
                                }
                                else
                                {
                                    body = "{\"success\":false}";
                                }
                                byte[] json = Encoding.UTF8.GetBytes(body);
                                byte[] header = Encoding.ASCII.GetBytes(
                                    "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " +
                                    json.Length + "\r\n\r\n");
                                pipe.Write(header, 0, header.Length);
                                pipe.Write(json, 0, json.Length);
                                pipe.Flush();
                            }
                        }
                    }
                    return 1;
                }

                static string ReadHttpRequestLine(Stream stream)
                {
                    var ms = new MemoryStream();
                    int match = 0;
                    while (true)
                    {
                        int b = stream.ReadByte();
                        if (b < 0) return null;
                        ms.WriteByte((byte)b);
                        if ((match == 0 && b == '\r') || (match == 1 && b == '\n') ||
                            (match == 2 && b == '\r') || (match == 3 && b == '\n'))
                        {
                            match++;
                            if (match == 4) break;
                        }
                        else
                        {
                            match = b == '\r' ? 1 : 0;
                        }
                    }
                    string raw = Encoding.ASCII.GetString(ms.ToArray());
                    int eol = raw.IndexOf("\r\n", StringComparison.Ordinal);
                    return eol > 0 ? raw.Substring(0, eol) : raw;
                }
            }
            """;
            await File.WriteAllTextAsync(srcPath, code, Encoding.UTF8);
            string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
            var psi = new System.Diagnostics.ProcessStartInfo(csc, $"/nologo /out:\"{exePath}\" \"{srcPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var proc = System.Diagnostics.Process.Start(psi)!)
            {
                await proc.WaitForExitAsync();
                Assert.Equal(0, proc.ExitCode);
            }

            using var vault = new BitwardenCliVault(exePath, workDir.FullName, usePrivatePipe: true);
            await vault.UnlockAsync("pw", CancellationToken.None);

            var details = await vault.GetLoginAsync("pipe-item", CancellationToken.None);
            Assert.Equal("pipe-pass", details.Password);
            var items = await vault.ListAsync(CancellationToken.None);
            Assert.Single(items);

            string serveLog = File.ReadAllText(Path.Combine(workDir.FullName, "serve_log.txt"));
            Assert.Contains("list", serveLog);
            Assert.Contains("/object/item/pipe-item", serveLog);
            Assert.False(File.Exists(Path.Combine(workDir.FullName, "get_item_log.txt")));

            // Trigger pipe failure on sync (clearing item cache) and verify fallback to one-shot CLI succeeds.
            File.WriteAllText(Path.Combine(workDir.FullName, "fail-serve"), "1");
            await vault.SyncAsync(CancellationToken.None);
            var fallback = await vault.GetLoginAsync("pipe-item", CancellationToken.None);
            Assert.Equal("pipe-pass", fallback.Password);
            Assert.True(File.Exists(Path.Combine(workDir.FullName, "get_item_log.txt")));
        }
        finally
        {
            try { workDir.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ValidateExecutableVersionAsync_Verifies_Signature_Before_Running_Executable()
    {
        var workDir = Directory.CreateTempSubdirectory("wt-cli-sig-precheck-");
        try
        {
            string fakePath = Path.Combine(workDir.FullName, BitwardenCliVault.CliExecutableName);
            await File.WriteAllTextAsync(fakePath, "not-a-real-binary");
            var verifier = new StubSignatureVerifier(_ => throw new CoreException("publisher rejected"));

            var ex = await Assert.ThrowsAsync<CoreException>(() =>
                CoreManager.ValidateExecutableVersionAsync(fakePath, expectedVersion: null, CancellationToken.None, verifier));

            Assert.Equal("publisher rejected", ex.Message);
        }
        finally
        {
            try { workDir.Delete(recursive: true); } catch { }
        }
    }

    private sealed class StubSignatureVerifier(Action<string> verify) : ICoreSignatureVerifier
    {
        public void VerifyPublisher(string executablePath, CancellationToken token) => verify(executablePath);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
