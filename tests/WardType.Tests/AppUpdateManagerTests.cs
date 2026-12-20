using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Updates;
using Xunit;

namespace WardType.Tests;

[Collection("GlobalI18n")]
public sealed class AppUpdateManagerTests
{
    private static readonly GitHubReleaseRepository Repository = GitHubReleaseRepository.Parse("test-owner/wardtype-builds")!;

    [Theory]
    [InlineData(11_159_165L, "10.6 MB")]
    [InlineData(10_050_438L, "9.6 MB")]
    [InlineData(117_000_000L, "111.6 MB")]
    [InlineData(1L, "0.0 MB")]
    public void UpdateDownloadSizeUsesOneDecimalPlaceNotALiteralDigit(long bytes, string expected)
    {
        // "0.1" is a custom numeric pattern whose trailing "1" is a literal, so a 10.6 MB asset used
        // to be reported as "111 MB" in the update prompt.
        Assert.Equal(expected, WardType.App.Views.MainWindow.FormatUpdateAssetSize(bytes));
    }

    [Fact]
    public void AppAssemblyRecordsDistributionKindForUpdateAssetSelection()
    {
        // The updater used to guess self-contained vs portable from the exe size, but trimming can
        // shrink a standalone build below that guess and make it download the portable asset.
        var metadata = typeof(WardType.App.App).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "WardTypeSelfContained");

        Assert.NotNull(metadata);
        Assert.True(bool.TryParse(metadata!.Value, out _), "WardTypeSelfContained must be a boolean.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReleaseRequestsReportAnInaccessibleOfficialRepository(bool checkingForUpdates)
    {
        static Task<string> Fetch(string url, CancellationToken _) =>
            Task.FromException<string>(new HttpRequestException("Repository not found.", null, HttpStatusCode.NotFound));

        var error = await Assert.ThrowsAsync<CoreException>(() => checkingForUpdates
            ? (Task)AppUpdateManager.CheckForUpdatesAsync(new Version(1, 0, 0), null, CancellationToken.None, Fetch, Repository)
            : AppUpdateManager.FetchChangelogAsync(null, CancellationToken.None, Fetch, Repository));
        Assert.Contains("404", error.Message);
        Assert.IsType<HttpRequestException>(error.InnerException);
    }

    [Fact]
    public void RepositoryConfigurationAcceptsAGitHubRepositoryAndRestrictsAssetsToIt()
    {
        var source = GitHubReleaseRepository.Parse("https://github.com/example-team/releases-app/");
        Assert.NotNull(source);
        Assert.Equal("https://api.github.com/repos/example-team/releases-app/releases", source.ReleasesApi);
        Assert.True(source.AllowsDownload("https://github.com/example-team/releases-app/releases/download/v1/custom.zip"));
        Assert.False(source.AllowsDownload("https://github.com/example-team/other-app/releases/download/v1/custom.zip"));
        Assert.Null(GitHubReleaseRepository.Parse("https://github.com.evil.test/example-team/releases-app"));
        Assert.Null(GitHubReleaseRepository.Parse("https://github.com/example-team/releases-app/releases"));
        Assert.Null(GitHubReleaseRepository.Parse("example-team/.."));
        Assert.Null(GitHubReleaseRepository.Parse(null));
    }

    [Fact]
    public void Parses_Releases_Matches_Platform_Assets_And_Detects_Newer_Version()
    {
        const string shaWinPort = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string shaWinStand = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        const string shaMacDmg = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

        string feed = $$"""
        [
          {
            "tag_name": "v1.2.0",
            "name": "WardType v1.2.0",
            "draft": false,
            "prerelease": false,
            "published_at": "2026-12-01T08:00:00Z",
            "html_url": "https://github.com/test-owner/wardtype-builds/releases/tag/v1.2.0",
            "body": "### What's New\n- Added About & Updates page\n- Improved Semi.Avalonia polish",
            "assets": [
              {
                "name": "WardType-v1.2.0-win-x64-portable.zip",
                "browser_download_url": "https://github.com/test-owner/wardtype-builds/releases/download/v1.2.0/WardType-v1.2.0-win-x64-portable.zip",
                "size": 10600000,
                "digest": "sha256:{{shaWinPort}}"
              },
              {
                "name": "WardType-v1.2.0-win-x64-standalone.zip",
                "browser_download_url": "https://github.com/test-owner/wardtype-builds/releases/download/v1.2.0/WardType-v1.2.0-win-x64-standalone.zip",
                "size": 52000000,
                "digest": "sha256:{{shaWinStand}}"
              },
              {
                "name": "WardType-v1.2.0-macos-arm64.dmg",
                "browser_download_url": "https://github.com/test-owner/wardtype-builds/releases/download/v1.2.0/WardType-v1.2.0-macos-arm64.dmg",
                "size": 48000000,
                "digest": "sha256:{{shaMacDmg}}"
              },
              {
                "name": "SHA256SUMS.txt",
                "browser_download_url": "https://github.com/test-owner/wardtype-builds/releases/download/v1.2.0/SHA256SUMS.txt",
                "size": 512
              }
            ]
          },
          {
            "tag_name": "v1.0.0",
            "name": "WardType v1.0.0",
            "draft": false,
            "prerelease": false,
            "body": "Initial release",
            "assets": []
          }
        ]
        """;

        var releases = AppUpdateManager.ParseReleasesJson(feed, fromMirror: false, Repository);
        Assert.Equal(2, releases.Count);
        Assert.Equal(new Version(1, 2, 0), releases[0].Version);
        Assert.NotNull(releases[0].Sha256SumsAsset);

        var winPort = AppUpdateManager.SelectBestAsset(releases[0], "win-x64", preferStandalone: false);
        Assert.Equal("WardType-v1.2.0-win-x64-portable.zip", winPort?.FileName);
        Assert.Equal(shaWinPort, winPort?.Sha256Digest);

        var winStand = AppUpdateManager.SelectBestAsset(releases[0], "win-x64", preferStandalone: true);
        Assert.Equal("WardType-v1.2.0-win-x64-standalone.zip", winStand?.FileName);

        var macDmg = AppUpdateManager.SelectBestAsset(releases[0], "macos-arm64", preferStandalone: true);
        Assert.Equal("WardType-v1.2.0-macos-arm64.dmg", macDmg?.FileName);
    }

    [Theory]
    [InlineData("arm64", "x64", true)]
    [InlineData("x64", "arm64", false)]
    public void MacAssetSelectionMatchesArchitectureAndPrefersDmg(string arch, string otherArch, bool includeDmg)
    {
        string rid = $"macos-{arch}";
        var assets = new List<AppUpdateAsset>
        {
            new($"WardType-v1.2.0-macos-{otherArch}.dmg", "", 0, null),
            new($"WardType-v1.2.0-osx-{arch}.dmg", "", 0, null)
        };
        var release = new AppReleaseInfo("v1.2.0", new Version(1, 2, 0), "", "", "", null, false, false, assets, null);
        Assert.Null(AppUpdateManager.SelectBestAsset(release, rid, preferStandalone: true));

        assets.Add(new($"WardType-v1.2.0-{rid}.zip", "", 0, null));
        if (includeDmg)
            assets.Add(new($"WardType-v1.2.0-{rid}.dmg", "", 0, null));

        var selected = AppUpdateManager.SelectBestAsset(release, rid, preferStandalone: true);

        Assert.Equal($"WardType-v1.2.0-{rid}.{(includeDmg ? "dmg" : "zip")}", selected?.FileName);
    }

    [Fact]
    public async Task CheckForUpdates_Reads_Release_Metadata_And_License_Date_From_GitHub()
    {
        var requestedUrls = new List<string>();
        string minimalFeed = """
        [
          {
            "tag_name": "v2.0.0",
            "name": "WardType v2.0.0",
            "draft": false,
            "prerelease": false,
            "body": "- Big update",
            "published_at": "2026-11-27T01:00:00Z",
            "assets": [
              {
                "name": "wardtype-release-date.txt",
                "browser_download_url": "https://github.com/test-owner/wardtype-builds/releases/download/v2.0.0/wardtype-release-date.txt"
              }
            ]
          }
        ]
        """;

        var res = await AppUpdateManager.CheckForUpdatesAsync(
            new Version(1, 0, 0),
            onStatus: null,
            CancellationToken.None,
            customFeedFetcher: (url, _) =>
            {
                requestedUrls.Add(url);
                return Task.FromResult(url.EndsWith("/wardtype-release-date.txt", StringComparison.Ordinal)
                    ? "2026-11-26\n"
                    : minimalFeed);
            }, repository: Repository);

        Assert.Equal(2, requestedUrls.Count);
        Assert.StartsWith("https://api.github.com/repos/test-owner/wardtype-builds/releases?", requestedUrls[0]);
        Assert.StartsWith("https://github.com/test-owner/wardtype-builds/releases/download/", requestedUrls[1]);
        Assert.True(res.HasUpdate);
        Assert.False(res.FromMirror);
        Assert.Equal(new Version(2, 0, 0), res.LatestRelease?.Version);
        Assert.Equal(new DateOnly(2026, 11, 26), res.LatestRelease?.LicenseReleaseDate);
    }

    [Theory]
    [InlineData("available")]
    [InlineData("unreachable")]
    [InlineData("invalid-json")]
    [InlineData("empty")]
    public async Task FetchChangelog_UsesMirrorThenFallsBackToOfficialFeed(string mirrorState)
    {
        const string mirror = "https://proxy.example.test/";
        const string feed = """[{"tag_name":"v2.0.0","body":"## Published notes"}]""";
        var requestedUrls = new List<string>();
        var result = await AppUpdateManager.FetchChangelogAsync(mirror, CancellationToken.None, (url, _) =>
        {
            requestedUrls.Add(url);
            if (!url.StartsWith(mirror, StringComparison.Ordinal)) return Task.FromResult(feed);
            return mirrorState switch
            {
                "unreachable" => Task.FromException<string>(new HttpRequestException("Mirror unavailable")),
                "invalid-json" => Task.FromResult("""{"message":"Unavailable"}"""),
                "empty" => Task.FromResult("[]"),
                _ => Task.FromResult(feed)
            };
        }, repository: Repository);

        var release = Assert.Single(result);
        Assert.Equal("## Published notes", release.Body);
        Assert.Equal(mirrorState == "available", release.FromMirror);
        Assert.StartsWith(mirror + "https://api.github.com/repos/test-owner/wardtype-builds/releases?", requestedUrls[0]);
        if (release.FromMirror)
            Assert.Single(requestedUrls);
        else
        {
            Assert.Equal(2, requestedUrls.Count);
            Assert.StartsWith("https://api.github.com/repos/test-owner/wardtype-builds/releases?", requestedUrls[1]);
        }
    }

    [Fact]
    public async Task FetchChangelog_ReportsUnavailableFeedInsteadOfInventingReleaseNotes()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => AppUpdateManager.FetchChangelogAsync(
            "https://proxy.example.test/", CancellationToken.None,
            (_, _) => Task.FromException<string>(new HttpRequestException("Offline")), Repository));
        Assert.Empty(await AppUpdateManager.FetchChangelogAsync(null, CancellationToken.None, (_, _) => Task.FromResult("[]"), Repository));
    }

    [Fact]
    public async Task DownloadRejectsUntrustedMetadataOrMissingOfficialDigest()
    {
        var asset = new AppUpdateAsset("WardType-v2.0.0-win-x64.zip",
            "https://github.com/test-owner/wardtype-builds/releases/download/v2.0.0/WardType-v2.0.0-win-x64.zip", 12, null);
        var release = new AppReleaseInfo("v2.0.0", new Version(2, 0, 0), "Test release", "",
            Repository.ReleasesPageUrl, null, false, false, new[] { asset }, null);
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        await Assert.ThrowsAsync<CoreException>(() => AppUpdateManager.DownloadAndVerifyAsync(
            release, asset, null, dir, null, null, CancellationToken.None, Repository));
        await Assert.ThrowsAsync<CoreException>(() => AppUpdateManager.DownloadAndVerifyAsync(
            release with { FromMirror = true }, asset with { Sha256Digest = new string('a', 64) },
            null, dir, null, null, CancellationToken.None, Repository));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task VerifyDownloadedArchive_Enforces_Size_And_Sha256_And_Parses_Sums()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "wt-upd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string zipPath = Path.Combine(tempDir, "WardType-v1.1.0-win-x64-portable.zip");
            using (var fs = File.Create(zipPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var (name, contents) in new[]
                {
                    ("WardType.exe", "MZ-fake-wardtype-binary"),
                    ("LICENSE", "new personal use license"),
                    ("LICENSE-COMMERCIAL", "new commercial license")
                })
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(contents);
                }
            }

            byte[] bytes = File.ReadAllBytes(zipPath);
            string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

            var sums = AppUpdateManager.ParseSha256Sums($"{sha}  WardType-v1.1.0-win-x64-portable.zip\n");
            Assert.Equal(sha, sums["WardType-v1.1.0-win-x64-portable.zip"]);

            // Valid archive passes
            AppUpdateManager.VerifyDownloadedArchive(zipPath, bytes.Length, sha);

            // Tampered digest fails
            Assert.Throws<CoreException>(() => AppUpdateManager.VerifyDownloadedArchive(zipPath, bytes.Length, new string('0', 64)));
            Assert.Throws<CoreException>(() => AppUpdateManager.VerifyDownloadedArchive(zipPath, bytes.Length, null));

            // Wrong size fails
            Assert.Throws<CoreException>(() => AppUpdateManager.VerifyDownloadedArchive(zipPath, bytes.Length + 10, sha));

            // Exercise rollback when an MZ-prefixed replacement fails to start.
            if (OperatingSystem.IsWindows())
            {
                string unicodeDir = Path.Combine(tempDir, "测试%100'[]");
                Directory.CreateDirectory(unicodeDir);
                string fakeExe = Path.Combine(unicodeDir, "WardType.exe");
                File.WriteAllBytes(fakeExe, Encoding.ASCII.GetBytes("MZ-old"));
                string license = Path.Combine(unicodeDir, "LICENSE");
                File.WriteAllText(license, "previous project license");
                string scriptPath = AppUpdateManager.StageWindowsSelfUpdateScript(zipPath, fakeExe, int.MaxValue, unicodeDir);
                string scriptText = File.ReadAllText(scriptPath);
                string expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("MZ-fake-wardtype-binary"))).ToLowerInvariant();
                Assert.Contains($"$expectedStagedHash = '{expectedHash}'", scriptText, StringComparison.Ordinal);
                using var updater = AppUpdateManager.LaunchWindowsUpdaterScript(scriptPath);
                await updater.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Equal(1, updater.ExitCode);
                Assert.Equal("MZ-old", File.ReadAllText(fakeExe));
                Assert.False(File.Exists(scriptPath));
                Assert.True(File.Exists(zipPath));
                Assert.Equal("previous project license", File.ReadAllText(license));
                Assert.False(File.Exists(Path.Combine(unicodeDir, "LICENSE-COMMERCIAL")));
                Assert.Empty(Directory.GetDirectories(unicodeDir));
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ParseReleasesJson_Rejects_Untrusted_Urls_And_PathTraversal_Filenames()
    {
        const string hostileJson = """
        [
          {
            "tag_name": "v2.5.0",
            "name": "Malicious Mirror Injection",
            "html_url": "file:///C:/Windows/System32/calc.exe",
            "draft": false,
            "prerelease": false,
            "assets": [
              {
                "name": "..\\..\\evil-win-x64-portable.zip",
                "browser_download_url": "https://github.com/test-owner/wardtype-builds/releases/download/v2.5.0/evil.zip",
                "size": 100
              },
              {
                "name": "WardType-v2.5.0-win-x64-portable.zip",
                "browser_download_url": "https://evil.attacker.com/WardType-v2.5.0-win-x64-portable.zip",
                "size": 100
              },
              {
                "name": "WardType-v2.5.0-win-x64-standalone.zip",
                "browser_download_url": "https://github.com/test-owner/wardtype-builds/releases/download/v2.5.0/WardType-v2.5.0-win-x64-standalone.zip",
                "size": 200
              }
            ]
          }
        ]
        """;

        var releases = AppUpdateManager.ParseReleasesJson(hostileJson, fromMirror: true, Repository);
        Assert.Single(releases);
        Assert.Equal(Repository.ReleasesPageUrl, releases[0].HtmlUrl);
        Assert.Single(releases[0].Assets);
        Assert.Equal("WardType-v2.5.0-win-x64-standalone.zip", releases[0].Assets[0].FileName);
    }

    [Theory]
    [InlineData("zh-CN", true)]
    [InlineData("zh-TW", true)]
    [InlineData("zh-HK", true)]
    [InlineData("zh", true)]
    [InlineData("en-US", false)]
    [InlineData("ja-JP", false)]
    [InlineData("de-DE", false)]
    public void SelectLocalizedReleaseNotes_Picks_Matching_Language_And_Strips_Wrapper_Heading(
        string languageCode, bool expectChinese)
    {
        const string bilingualNotes = """
            ## English

            ### ✨ New Features
            - Added custom Auto-Type delay tokens.

            ---

            ## 简体中文

            ### ✨ 新增功能
            - 新增自定义自动输入延时标记。
            """;

        string selected = AppUpdateManager.SelectLocalizedReleaseNotes(bilingualNotes, languageCode);

        if (expectChinese)
        {
            Assert.Equal("### ✨ 新增功能\n- 新增自定义自动输入延时标记。", selected);
            Assert.DoesNotContain("简体中文", selected);
            Assert.DoesNotContain("English", selected);
            Assert.DoesNotContain("---", selected);
        }
        else
        {
            Assert.Equal("### ✨ New Features\n- Added custom Auto-Type delay tokens.", selected);
            Assert.DoesNotContain("English", selected);
            Assert.DoesNotContain("简体中文", selected);
            Assert.DoesNotContain("---", selected);
        }
    }

    [Fact]
    public void SelectLocalizedReleaseNotes_Supports_Reversed_Order_Chinese_Heading_And_Preserves_Other_Sections()
    {
        const string notes =
            "## 中文\r\n\r\n### 🐛 问题修复\r\n- 修复焦点恢复。\r\n\r\n---\r\n\r\n## English\r\n\r\n### 🐛 Bug Fixes\r\n- Fixed focus restoration.\r\n\r\n## Full Changelog\r\nhttps://example.test/compare\r\n";

        string zhResult = AppUpdateManager.SelectLocalizedReleaseNotes(notes, "zh-TW");
        Assert.Equal("### 🐛 问题修复\n- 修复焦点恢复。\n\n## Full Changelog\nhttps://example.test/compare", zhResult);

        string enResult = AppUpdateManager.SelectLocalizedReleaseNotes(notes, "en-US");
        Assert.Equal("### 🐛 Bug Fixes\n- Fixed focus restoration.\n\n## Full Changelog\nhttps://example.test/compare", enResult);
    }

    [Fact]
    public void SelectLocalizedReleaseNotes_Falls_Back_To_Full_Body_When_Not_Cleanly_Bilingual()
    {
        const string conventionalOnly = """
            ### ✨ Features
            - **autotype**: support custom delay tokens (`1111111`)
            """;
        Assert.Equal(conventionalOnly, AppUpdateManager.SelectLocalizedReleaseNotes(conventionalOnly, "zh-CN"));

        const string englishOnly = """
            ## English

            ### ✨ New Features
            - Single-language notes only.
            """;
        Assert.Equal(englishOnly, AppUpdateManager.SelectLocalizedReleaseNotes(englishOnly, "zh-CN"));

        const string chineseOnly = """
            ## 简体中文

            ### ✨ 新增功能
            - 仅含中文日志。
            """;
        Assert.Equal(chineseOnly, AppUpdateManager.SelectLocalizedReleaseNotes(chineseOnly, "en-US"));

        const string emptyChineseSection = """
            ## English

            ### ✨ New Features
            - Added feature.

            ---

            ## 简体中文

            ---
            """;
        Assert.Equal(emptyChineseSection, AppUpdateManager.SelectLocalizedReleaseNotes(emptyChineseSection, "zh-CN"));

        const string duplicateEnglishSection = """
            ## English

            - First block.

            ## English

            - Second block.

            ## 简体中文

            - 中文说明。
            """;
        Assert.Equal(duplicateEnglishSection, AppUpdateManager.SelectLocalizedReleaseNotes(duplicateEnglishSection, "en-US"));

        const string fencedHeadingsOnly = """
            ### Summary
            - Example template:

            ```markdown
            ## English
            - Example English

            ## 简体中文
            - 中文示例
            ```
            """;
        Assert.Equal(fencedHeadingsOnly, AppUpdateManager.SelectLocalizedReleaseNotes(fencedHeadingsOnly, "zh-CN"));

        Assert.Equal(string.Empty, AppUpdateManager.SelectLocalizedReleaseNotes(null, "zh-CN"));
        Assert.Equal("   ", AppUpdateManager.SelectLocalizedReleaseNotes("   ", "zh-CN"));
    }

    [Fact]
    public void SelectLocalizedReleaseNotes_Uses_Active_I18n_Locale_When_Language_Omitted()
    {
        const string bilingualNotes = """
            ## English

            - English release summary.

            ---

            ## 简体中文

            - 中文更新摘要。
            """;

        string previousCode = I18n.ConfiguredCode;
        try
        {
            I18n.Configure(I18n.ZhCnCode);
            Assert.Equal("- 中文更新摘要。", AppUpdateManager.SelectLocalizedReleaseNotes(bilingualNotes));

            I18n.Configure(I18n.ZhTwCode);
            Assert.Equal("- 中文更新摘要。", AppUpdateManager.SelectLocalizedReleaseNotes(bilingualNotes));

            I18n.Configure(I18n.JaJpCode);
            Assert.Equal("- English release summary.", AppUpdateManager.SelectLocalizedReleaseNotes(bilingualNotes));

            I18n.Configure(I18n.EnUsCode);
            Assert.Equal("- English release summary.", AppUpdateManager.SelectLocalizedReleaseNotes(bilingualNotes));
        }
        finally
        {
            I18n.Configure(previousCode, forceNotify: true);
        }
    }

    [Fact]
    public async Task FetchStringAndDownload_Rejects_HttpDowngradeRedirect_And_OversizedPayload()
    {
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("/downgrade", StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("http://insecure.example.com/payload");
                return redirect;
            }
            if (req.RequestUri.AbsoluteUri.EndsWith("/huge-api", StringComparison.Ordinal))
            {
                var huge = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("ok", Encoding.UTF8)
                };
                huge.Content.Headers.ContentLength = 30L * 1024 * 1024;
                return huge;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[256])
            };
        });
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            AppUpdateManager.FetchStringAsync("https://api.github.com/downgrade", client, CancellationToken.None));

        await Assert.ThrowsAsync<CoreException>(() =>
            AppUpdateManager.FetchStringAsync("https://api.github.com/huge-api", client, CancellationToken.None));

        var dir = Directory.CreateTempSubdirectory("wt-upd-net-");
        try
        {
            string dst = Path.Combine(dir.FullName, "pkg.zip");
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                AppUpdateManager.DownloadFileCoreAsync("https://github.com/downgrade", dst, 100, null, client, CancellationToken.None));

            await Assert.ThrowsAsync<CoreException>(() =>
                AppUpdateManager.DownloadFileCoreAsync("https://github.com/exact", dst, 100, null, client, CancellationToken.None));
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CheckForUpdates_Ignores_CoreException_When_ReleaseDateAsset_Fails()
    {
        string feed = """
        [
          {
            "tag_name": "v9.9.9",
            "html_url": "https://github.com/test-owner/wardtype-builds/releases/tag/v9.9.9",
            "body": "## English\n\n- Notes\n\n## 简体中文\n\n- 说明\n",
            "assets": [
              {
                "name": "wardtype-release-date.txt",
                "browser_download_url": "https://github.com/test-owner/wardtype-builds/releases/download/v9.9.9/wardtype-release-date.txt"
              }
            ]
          }
        ]
        """;

        var result = await AppUpdateManager.CheckForUpdatesAsync(
            new Version(1, 0, 0),
            onStatus: null,
            CancellationToken.None,
            customFeedFetcher: (url, _) => url.EndsWith("wardtype-release-date.txt", StringComparison.Ordinal)
                ? Task.FromException<string>(new CoreException("date asset failed"))
                : Task.FromResult(feed),
            repository: Repository);

        Assert.True(result.HasUpdate);
        Assert.Equal(new Version(9, 9, 9), result.LatestRelease?.Version);
        Assert.Null(result.LatestRelease?.LicenseReleaseDate);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
