using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using WardType.App.UI;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Updates;

namespace WardType.App.Views;

public sealed partial class MainWindow
{
    // About & Updates Page Controls
    private ToggleSwitch _autoCheckUpdatesToggle = null!;
    private bool _suppressAutoCheckToggleEvent;
    private Button _checkUpdateBtn = null!;
    private TextBlock? _aboutMirrorStatusText;
    private TextBlock _aboutUpdateStatusTitle = null!;
    private TextBlock _aboutUpdateStatusDetail = null!;
    private Border _aboutUpdateBanner = null!;
    private Button _downloadUpdateBtn = null!;
    private Button _openReleasePageBtn = null!;
    private Button _cancelUpdateBtn = null!;
    private ProgressBar _aboutUpdateProgressBar = null!;
    private ComboBox _changelogVersionCombo = null!;
    private Button _refreshChangelogBtn = null!;
    private TextBlock _changelogDateText = null!;
    private StackPanel _changelogBodyPanel = null!;
    private bool _suppressChangelogComboEvent;
    private IReadOnlyList<AppReleaseInfo>? _changelogReleases;
    private string? _changelogMirror;
    private CancellationTokenSource? _changelogCts;
    private string? _changelogError;
    private CancellationTokenSource? _appUpdateCts;
    private string? _updateCheckError;

    private ScrollViewer BuildAboutPage()
    {
        var viewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        PopulateAboutPage(viewer);
        return viewer;
    }

    private void PopulateAboutPage(ScrollViewer viewer)
    {
        var currentVer = AppUpdateManager.GetCurrentVersion();
        string rid = AppUpdateManager.GetCurrentRuntimeIdentifier();
        string distLabel = OperatingSystem.IsWindows()
            ? (AppUpdateManager.IsCurrentRuntimeSelfContained()
                ? I18n.S("独立版", "Standalone")
                : I18n.S("便携版", "Portable"))
            : I18n.S("桌面应用", "Desktop App");

        // 1. Brand & Environment Card
        var logoBadge = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(14),
            Background = UiPalette.Accent,
            VerticalAlignment = VerticalAlignment.Center,
            Child = UiIcons.Create(UiIcons.Shield, 28, Brushes.White)
        };

        var versionTags = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var verTag = UiControls.SemiTag($"v{currentVer}", "Blue", 11.5);
        verTag.Margin = new Thickness(0, 0, 6, 0);
        var ridTag = UiControls.SemiTag($"{rid} · {distLabel}", "Grey", 11.5);
        ridTag.Margin = new Thickness(0, 0, 6, 0);
        var licTag = UiControls.SemiTag(_controller.Edition.LicenseLabel, "Grey", 11.5);
        versionTags.Children.Add(verTag);
        versionTags.Children.Add(ridTag);
        versionTags.Children.Add(licTag);

        var brandHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,16,*")
        };
        brandHeader.Children.Add(logoBadge);
        var brandMeta = new StackPanel
        {
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock { Text = "WardType", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary, VerticalAlignment = VerticalAlignment.Center },
                        versionTags
                    }
                },
                new TextBlock
                {
                    Text = I18n.S(
                        "面向 Bitwarden 与 Vaultwarden 的轻量桌面客户端，支持 Auto-Type 快捷填充、端到端加密同步，不收集遥测数据。",
                        "Lightweight desktop client for Bitwarden and Vaultwarden with Auto-Type, end-to-end encrypted sync, and zero telemetry."),
                    FontSize = 12.5,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        Grid.SetColumn(brandMeta, 2);
        brandHeader.Children.Add(brandMeta);

        _checkUpdateBtn = UiControls.ActionButton(I18n.S("检查更新", "Check for Updates"), UiIcons.Refresh, primary: true);
        _checkUpdateBtn.Margin = new Thickness(0, 0, 8, 6);
        _checkUpdateBtn.Click += async (_, _) => await CheckAppUpdatesInteractiveAsync();

        var repoBtn = UiControls.ActionButton(I18n.S("GitHub 仓库", "GitHub Repo"), UiIcons.ExternalLink);
        repoBtn.IsVisible = AppUpdateManager.RepositoryUrl != null;
        repoBtn.Margin = new Thickness(0, 0, 8, 6);
        repoBtn.Click += (_, _) => OpenExternalUrl(AppUpdateManager.RepositoryUrl);

        var issuesBtn = UiControls.ActionButton(I18n.S("反馈问题", "Report Issue"), UiIcons.ExternalLink);
        issuesBtn.IsVisible = AppUpdateManager.IssuesPageUrl != null;
        issuesBtn.Margin = new Thickness(0, 0, 8, 6);
        issuesBtn.Click += (_, _) => OpenExternalUrl(AppUpdateManager.IssuesPageUrl);

        var openDataDirBtn = UiControls.ActionButton(I18n.S("打开数据目录", "Open Data Folder"));
        openDataDirBtn.Margin = new Thickness(0, 0, 8, 6);
        openDataDirBtn.Click += (_, _) => OpenLocalFolder(Preferences.DataDirectory);

        var copyDiagBtn = UiControls.ActionButton(I18n.S("复制脱敏诊断报告", "Copy Diagnostics"), UiIcons.Copy);
        copyDiagBtn.Margin = new Thickness(0, 0, 8, 6);
        copyDiagBtn.Click += async (_, _) =>
        {
            if (Clipboard != null)
            {
                await Clipboard.SetTextAsync(_controller.BuildRedactedDiagnosticReport());
                ShowTransientFooterNotice(I18n.S("已复制脱敏诊断报告到剪贴板（不含任何密码、邮箱或网址）。", "Redacted diagnostic report copied to clipboard (no secrets, emails, or URLs)."));
            }
        };

        var quickLinksWrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _checkUpdateBtn, repoBtn, issuesBtn, openDataDirBtn, copyDiagBtn }
        };

        _autoCheckUpdatesToggle = new ToggleSwitch { IsEnabled = AppUpdateManager.RepositoryUrl != null };
        _autoCheckUpdatesToggle.IsCheckedChanged += (_, _) =>
        {
            if (_suppressAutoCheckToggleEvent) return;
            _controller.Preferences.AutoCheckUpdates = _autoCheckUpdatesToggle.IsChecked == true;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(_controller.Preferences.AutoCheckUpdates
                ? I18n.S("已开启启动时静默检查更新（每 24 小时最多一次）。", "Enabled silent startup update checks (at most once per 24h).")
                : I18n.S("已关闭自动检查更新，仅在手动点击时检查。", "Disabled automatic update checks (manual check only)."));
        };

        string displayDataDir = Preferences.DataDirectory.StartsWith(Preferences.AppDirectory, StringComparison.OrdinalIgnoreCase)
            ? $".{Path.DirectorySeparatorChar}{Preferences.DataFolderName}"
            : Preferences.DataDirectory;
        var dataDirText = new TextBlock
        {
            Text = I18n.Format("便携数据目录：{0}", "Portable Data Directory: {0}", displayDataDir),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            FontSize = 11.5,
            Foreground = UiPalette.InkMuted,
            TextWrapping = TextWrapping.Wrap
        };
        ToolTip.SetTip(dataDirText, Preferences.DataDirectory);

        var brandCard = UiControls.Card(new StackPanel
        {
            Spacing = 14,
            Children =
            {
                brandHeader,
                quickLinksWrap,
                new Border { Height = 1, Background = UiPalette.BorderSubtle },
                UiControls.SettingToggleRow(
                    I18n.S("启动时静默检查更新", "Check for Updates Silently on Startup"),
                    I18n.S("每 24 小时最多直连 GitHub 查询一次公开发行记录，发现新版时在侧栏提示", "Checks official GitHub releases at most once every 24 hours and shows new versions in the sidebar"),
                    _autoCheckUpdatesToggle),
                dataDirText
            }
        });

        // 2. Software Update & Safe Download Card
        _aboutUpdateStatusTitle = new TextBlock
        {
            FontSize = 14.5,
            FontWeight = FontWeight.Bold,
            Foreground = UiPalette.InkPrimary
        };
        _aboutUpdateStatusDetail = new TextBlock
        {
            FontSize = 12.5,
            Foreground = UiPalette.InkSecondary,
            TextWrapping = TextWrapping.Wrap
        };

        _downloadUpdateBtn = UiControls.ActionButton(
            OperatingSystem.IsWindows()
                ? I18n.S("下载并自动更新", "Download & Update")
                : I18n.S("下载并打开安装包", "Download Installer"),
            UiIcons.Download,
            primary: true);
        _downloadUpdateBtn.IsVisible = false;
        _downloadUpdateBtn.Margin = new Thickness(0, 0, 8, 4);
        _downloadUpdateBtn.Click += async (_, _) => await DownloadAndApplyAppUpdateAsync();

        _openReleasePageBtn = UiControls.ActionButton(I18n.S("打开发布页", "Open Release Page"), UiIcons.ExternalLink);
        _openReleasePageBtn.IsVisible = AppUpdateManager.ReleasesPageUrl != null;
        _openReleasePageBtn.Margin = new Thickness(0, 0, 8, 4);
        _openReleasePageBtn.Click += (_, _) =>
        {
            string? url = _controller.LatestUpdateCheck?.LatestRelease?.HtmlUrl ?? AppUpdateManager.ReleasesPageUrl;
            OpenExternalUrl(url);
        };

        _cancelUpdateBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"), danger: true, padding: new Thickness(12, 5));
        _cancelUpdateBtn.IsVisible = false;
        _cancelUpdateBtn.Click += (_, _) => _appUpdateCts?.Cancel();

        _aboutUpdateProgressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 7,
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center
        };
        _aboutUpdateProgressBar.Classes.Add("Primary");

        var updateActionWrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _downloadUpdateBtn, _openReleasePageBtn }
        };

        var updateProgressGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        Grid.SetColumn(_aboutUpdateProgressBar, 0);
        Grid.SetColumn(_cancelUpdateBtn, 2);
        updateProgressGrid.Children.Add(_aboutUpdateProgressBar);
        updateProgressGrid.Children.Add(_cancelUpdateBtn);

        _aboutUpdateBanner = new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    _aboutUpdateStatusTitle,
                    _aboutUpdateStatusDetail,
                    updateActionWrap,
                    updateProgressGrid
                }
            }
        };

        var aboutMirrorStrip = BuildGitHubMirrorChannelStrip(out _aboutMirrorStatusText);

        var updateCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = I18n.S("软件更新（SHA-256 完整性校验）", "Software Update (SHA-256 Verified)"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new TextBlock
                {
                    Text = I18n.S(
                        "直接从 GitHub 获取发行信息和 SHA-256 摘要。镜像可加速安装包下载，安装前始终核对官方摘要。",
                        "Release information and SHA-256 checksums come directly from GitHub. Mirrors can speed up package downloads, which are always checked against the official checksum."),
                    FontSize = 12,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                },
                aboutMirrorStrip,
                _aboutUpdateBanner
            }
        });

        // 3. Changelog Card
        _changelogVersionCombo = new ComboBox { MinWidth = 210, Height = 34 };
        _changelogVersionCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressChangelogComboEvent) return;
            if (_changelogVersionCombo.SelectedItem is AppReleaseInfo selected)
                RenderChangelogRelease(selected);
        };

        _changelogDateText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.InkMuted,
            VerticalAlignment = VerticalAlignment.Center
        };

        _changelogBodyPanel = new StackPanel { Spacing = 6 };
        _refreshChangelogBtn = UiControls.ActionButton(
            I18n.S("刷新日志", "Refresh Notes", "重新整理日誌", "更新履歴を再取得"), UiIcons.Refresh);
        _refreshChangelogBtn.Click += async (_, _) => await LoadChangelogAsync(force: true);
        if (AppUpdateManager.RepositoryUrl == null)
        {
            foreach (var control in new Control[] { _checkUpdateBtn, _refreshChangelogBtn, _autoCheckUpdatesToggle })
            {
                ToolTip.SetTip(control, AppUpdateManager.RepositoryNotConfigured);
                ToolTip.SetShowOnDisabled(control, true);
            }
        }

        var changelogHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,Auto")
        };
        changelogHeader.Children.Add(new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = I18n.S("更新日志 (Changelog)", "Release Notes & Changelog"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                _changelogDateText
            }
        });
        var changelogActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { _changelogVersionCombo, _refreshChangelogBtn }
        };
        Grid.SetColumn(changelogActions, 2);
        changelogHeader.Children.Add(changelogActions);

        var changelogCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                changelogHeader,
                new Border { Height = 1, Background = UiPalette.BorderSubtle },
                _changelogBodyPanel
            }
        });

        var content = new StackPanel
        {
            MaxWidth = 840,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(28, 22, 28, 28),
            Spacing = 18,
            Children =
            {
                new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = I18n.S("关于与更新", "About & Updates"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.S(
                                "查看当前版本信息、检查并安全安装 WardType 新版本，以及浏览各版本更新日志。",
                                "Inspect build details, verify and install WardType updates securely, and browse release notes."),
                            FontSize = 13,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                brandCard,
                updateCard,
                BuildThirdPartyLicenseCard(),
                changelogCard
            }
        };

        if (_controller.Edition.BuildLicenseCard(_controller) is { } licenseCard)
            content.Children.Insert(2, licenseCard);
        viewer.Content = content;
        RefreshAboutPage();
    }

    private Border BuildThirdPartyLicenseCard()
    {
        (string Name, string Url)[] licenses =
        [
            ("Avalonia", "https://github.com/AvaloniaUI/Avalonia/blob/151d97a508a0cd6c4ee5f30e1a9fa954df1e6302/licence.md"),
            ("Semi.Avalonia", "https://github.com/irihitech/Semi.Avalonia/blob/1c69f53c3cc8f49d8974c8c3ddf17e60c2b3f464/LICENSE"),
            ("SkiaSharp / HarfBuzzSharp", "https://github.com/mono/SkiaSharp/blob/9699cdf046a989423a5e5eca68e7fd813486d81c/LICENSE.md"),
            ("ANGLE", "https://github.com/AvaloniaUI/angle/blob/26406952a84f41c4be1e762884cda61fd2e022a9/LICENSE"),
            ("Inter", "https://github.com/rsms/inter/blob/0a5106e0b/LICENSE.txt"),
            ("MicroCom.Runtime", "https://github.com/kekekeks/MicroCom/blob/cd2fa3c89525fbe7b46bd13f9ec8c77bd829e815/LICENSE"),
            ("Tmds.DBus.Protocol", "https://github.com/tmds/Tmds.DBus/blob/8cb04f66c330b64244e996ff68f685f27f7381a0/COPYING"),
            ("System.Security.Cryptography.ProtectedData", "https://github.com/dotnet/runtime/blob/5535e31a712343a63f5d7d796cd874e563e5ac14/LICENSE.TXT"),
            (".NET Runtime", "https://github.com/dotnet/runtime/blob/release/10.0/LICENSE.TXT"),
            (".NET App Host", "https://dotnet.microsoft.com/en-us/dotnet_library_license.htm")
        ];

        var links = new WrapPanel();
        foreach (var (name, url) in licenses)
        {
            var link = UiControls.ActionButton(name, UiIcons.ExternalLink);
            link.Margin = new Thickness(0, 0, 8, 6);
            ToolTip.SetTip(link, url);
            link.Click += (_, _) => OpenExternalUrl(url);
            links.Children.Add(link);
        }

        return UiControls.Card(new Expander
        {
            Header = I18n.S("第三方许可", "Third-Party Licenses", "第三方授權", "サードパーティライセンス"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = links
        });
    }

    private void RefreshAboutPage()
    {
        if (_autoCheckUpdatesToggle == null) return;

        _suppressAutoCheckToggleEvent = true;
        try
        {
            _autoCheckUpdatesToggle.IsChecked = _controller.Preferences.AutoCheckUpdates;
        }
        finally
        {
            _suppressAutoCheckToggleEvent = false;
        }

        RefreshGitHubMirrorDisplays();
        _checkUpdateBtn.IsEnabled = AppUpdateManager.RepositoryUrl != null && _appUpdateCts == null;

        var check = _controller.LatestUpdateCheck;
        var currentVer = AppUpdateManager.GetCurrentVersion();

        if (_navAboutBadge != null)
        {
            bool hasNew = check?.HasUpdate == true;
            _navAboutBadge.IsVisible = hasNew;
            if (hasNew && check?.LatestRelease != null)
                _navAboutBadge.Content = $"v{check.LatestRelease.Version}";
        }

        if (check == null || _updateCheckError != null)
        {
            _aboutUpdateStatusTitle.Text = I18n.Format("当前版本：WardType v{0}", "Current Version: WardType v{0}", currentVer);
            _aboutUpdateStatusDetail.Text = _updateCheckError ?? (AppUpdateManager.RepositoryUrl == null
                ? AppUpdateManager.RepositoryNotConfigured
                : _controller.Preferences.LastUpdateCheckUtc.HasValue
                ? I18n.Format(
                    "上次检查时间：{0:yyyy-MM-dd HH:mm}。",
                    "Last checked: {0:yyyy-MM-dd HH:mm}.",
                    _controller.Preferences.LastUpdateCheckUtc.Value.ToLocalTime())
                : I18n.S(
                    "点击「检查更新」以查询 GitHub Releases 上的最新版。",
                    "Select 'Check for Updates' to look for the latest version on GitHub Releases.",
                    "點擊「檢查更新」以查詢 GitHub Releases 上的最新版。",
                    "「更新を確認」を押して GitHub Releases の最新版を確認してください。"));
            _aboutUpdateBanner.Background = UiPalette.SubtleSurfaceBg;
            _aboutUpdateBanner.BorderBrush = UiPalette.BorderSubtle;
            _downloadUpdateBtn.IsVisible = false;
        }
        else if (check.HasUpdate && check.LatestRelease != null)
        {
            var latest = check.LatestRelease;
            _aboutUpdateStatusTitle.Text = I18n.Format(
                "发现新版本：WardType v{0}（当前 v{1}）",
                "Update Available: WardType v{0} (current v{1})",
                latest.Version,
                currentVer);

            if (check.MatchedAsset != null)
            {
                double mb = check.MatchedAsset.SizeBytes > 0 ? check.MatchedAsset.SizeBytes / (1024.0 * 1024.0) : 0;
                string sizeStr = mb > 0 ? $"{mb:0.1} MB" : I18n.S("未知大小", "Unknown size");
                _aboutUpdateStatusDetail.Text = I18n.Format(
                    "已自动匹配当前平台安装包：{0}（{1}）。下载后将自动核验 SHA-256 摘要。",
                    "Matched package for this platform: {0} ({1}). SHA-256 integrity is verified before installation.",
                    check.MatchedAsset.FileName,
                    sizeStr);
                _downloadUpdateBtn.IsVisible = true;
            }
            else
            {
                _aboutUpdateStatusDetail.Text = I18n.S(
                    "检测到新版本，但未匹配到当前架构的预构建包，请点击「打开发布页」手动选择下载。",
                    "A newer release was found, but no matching prebuilt asset for this architecture was detected. Open the Release page to download manually.");
                _downloadUpdateBtn.IsVisible = false;
            }

            if (_controller.Edition.IsOutsideUpdatePeriod(latest.LicenseReleaseDate))
                _aboutUpdateStatusDetail.Text += "\n" + I18n.S(
                    "此版本超出当前 Pro 更新期，升级后将以 Free 模式运行。",
                    "This release is outside your Pro update period and will run in Free mode.",
                    "此版本超出目前 Pro 更新期，升級後將以 Free 模式執行。",
                    "このリリースは Pro の更新期間外のため、更新後は Free モードで動作します。");
            else if (_controller.IsProActive && !latest.LicenseReleaseDate.HasValue)
                _aboutUpdateStatusDetail.Text += "\n" + I18n.S(
                    "无法确认新版本是否在当前 Pro 更新期内。",
                    "Could not confirm whether this release is covered by your Pro license.",
                    "無法確認新版是否在目前 Pro 更新期內。",
                    "このリリースが現在の Pro 更新期間内か確認できません。");

            _aboutUpdateBanner.Background = UiPalette.AccentSoftBg;
            _aboutUpdateBanner.BorderBrush = UiPalette.AccentSoftBorder;
        }
        else
        {
            _aboutUpdateStatusTitle.Text = check.LatestRelease != null
                ? I18n.Format("当前已是最新版本（v{0}）", "You're Up to Date (v{0})", currentVer)
                : I18n.Format("当前版本：WardType v{0}", "Current Version: WardType v{0}", currentVer);
            string route = check.FromMirror ? I18n.S("加速通道", "Mirror") : I18n.S("GitHub 直连", "Direct GitHub");
            _aboutUpdateStatusDetail.Text = check.LatestRelease != null
                ? I18n.Format(
                    "已通过{0}核对 GitHub Releases，云端最新稳定版为 v{1}。",
                    "Verified via {0}; latest published release is v{1}.",
                    route,
                    check.LatestRelease.Version)
                : NoPublishedReleases();
            _aboutUpdateBanner.Background = UiPalette.EmeraldBg;
            _aboutUpdateBanner.BorderBrush = UiPalette.EmeraldBorder;
            _downloadUpdateBtn.IsVisible = false;
        }

        RefreshChangelog();
    }

    private async Task LoadChangelogAsync(bool force = false)
    {
        if (AppUpdateManager.RepositoryUrl == null) return;
        string mirror = _controller.Preferences.GitHubMirror;
        if (string.Equals(_changelogMirror, mirror, StringComparison.Ordinal) &&
            (_changelogCts != null || (!force && _changelogReleases != null)))
            return;

        _changelogCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _changelogCts = cts;
        _changelogMirror = mirror;
        _changelogError = null;
        _changelogReleases = null;
        RefreshChangelog();
        try
        {
            var releases = await AppUpdateManager.FetchChangelogAsync(mirror, cts.Token);
            if (!cts.IsCancellationRequested)
                _changelogReleases = releases;
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
                _changelogError = ex is CoreException ? ex.Message : I18n.S(
                    "暂时无法获取 GitHub 更新日志，请点击「刷新日志」重试。", "Could not load GitHub release notes. Select 'Refresh Notes' to try again.",
                    "暫時無法取得 GitHub 更新日誌，請點擊「重新整理日誌」重試。", "GitHub の更新履歴を取得できませんでした。「更新履歴を再取得」を押して再試行してください。");
        }
        finally
        {
            if (ReferenceEquals(_changelogCts, cts))
            {
                _changelogCts = null;
                if (!cts.IsCancellationRequested)
                    RefreshChangelog();
            }
        }
    }

    private static string NoPublishedReleases() => I18n.S(
        "GitHub Releases 暂无已发布的版本。", "No versions have been published on GitHub Releases yet.",
        "GitHub Releases 暫無已發行的版本。", "GitHub Releases に公開済みのバージョンはまだありません。");

    private void RefreshChangelog()
    {
        var releases = _changelogReleases ?? Array.Empty<AppReleaseInfo>();
        var selectedTag = (_changelogVersionCombo.SelectedItem as AppReleaseInfo)?.TagName;
        var selected = releases.FirstOrDefault(release => release.TagName == selectedTag) ?? releases.FirstOrDefault();

        _suppressChangelogComboEvent = true;
        try
        {
            _changelogVersionCombo.IsVisible = releases.Count > 0;
            _changelogVersionCombo.ItemsSource = releases;
            _changelogVersionCombo.SelectedItem = selected;
        }
        finally
        {
            _suppressChangelogComboEvent = false;
        }

        _refreshChangelogBtn.IsEnabled = AppUpdateManager.RepositoryUrl != null && _changelogCts == null;
        if (selected != null)
        {
            RenderChangelogRelease(selected);
            return;
        }

        _changelogDateText.Text = string.Empty;
        _changelogBodyPanel.Children.Clear();
        string placeholder = AppUpdateManager.RepositoryUrl == null
            ? AppUpdateManager.RepositoryNotConfigured
            : _changelogError ?? (_changelogReleases != null
                ? NoPublishedReleases()
                : I18n.S("正在从 GitHub Releases 获取更新日志…", "Loading release notes from GitHub Releases…",
                    "正在從 GitHub Releases 取得更新日誌…", "GitHub Releases から更新履歴を取得しています…"));
        _changelogBodyPanel.Children.Add(new TextBlock
        {
            Text = placeholder,
            TextWrapping = TextWrapping.Wrap,
            Foreground = UiPalette.InkMuted
        });
    }

    private void RenderChangelogRelease(AppReleaseInfo release)
    {
        _changelogDateText.Text = release.PublishedAt.HasValue
            ? I18n.Format("发布于 {0:yyyy-MM-dd}  ·  {1}", "Published {0:yyyy-MM-dd}  ·  {1}", release.PublishedAt.Value.ToLocalTime(), release.Title)
            : release.Title;

        _changelogBodyPanel.Children.Clear();
        string rawBody = string.IsNullOrWhiteSpace(release.Body)
            ? I18n.S("该版本未填写详细更新日志，可点击上方「打开发布页」查看完整提交记录。", "No detailed release notes provided for this version. Open the Release page to view commits.")
            : release.Body;

        foreach (string rawLine in rawBody.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line == "---") continue;

            if (line.StartsWith("### ", StringComparison.Ordinal) || line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("# ", StringComparison.Ordinal))
            {
                string heading = CleanMarkdownInline(line.TrimStart('#', ' '));
                _changelogBodyPanel.Children.Add(new TextBlock
                {
                    Text = heading,
                    FontSize = 13.5,
                    FontWeight = FontWeight.Bold,
                    Foreground = UiPalette.InkPrimary,
                    Margin = new Thickness(0, _changelogBodyPanel.Children.Count > 0 ? 6 : 0, 0, 2),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                string itemText = CleanMarkdownInline(line.Substring(2).Trim());
                var bulletRow = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,8,*"),
                    Margin = new Thickness(4, 1, 0, 1)
                };
                bulletRow.Children.Add(new Border
                {
                    Width = 5,
                    Height = 5,
                    CornerRadius = new CornerRadius(3),
                    Background = UiPalette.Accent,
                    Margin = new Thickness(0, 7, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                });
                var tb = new TextBlock
                {
                    Text = itemText,
                    FontSize = 12.5,
                    Foreground = UiPalette.InkSecondary,
                    TextWrapping = TextWrapping.Wrap
                };
                Grid.SetColumn(tb, 2);
                bulletRow.Children.Add(tb);
                _changelogBodyPanel.Children.Add(bulletRow);
            }
            else
            {
                _changelogBodyPanel.Children.Add(new TextBlock
                {
                    Text = CleanMarkdownInline(line),
                    FontSize = 12.5,
                    Foreground = UiPalette.InkSecondary,
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }
    }

    private static string CleanMarkdownInline(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string cleaned = Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
        cleaned = cleaned.Replace("**", string.Empty).Replace("__", string.Empty);
        return cleaned;
    }

    private async Task CheckAppUpdatesInteractiveAsync()
    {
        if (_appUpdateCts != null || AppUpdateManager.RepositoryUrl == null) return;

        _checkUpdateBtn.IsEnabled = false;
        _aboutUpdateProgressBar.IsIndeterminate = true;
        _aboutUpdateProgressBar.IsVisible = true;
        _cancelUpdateBtn.IsVisible = true;

        using var cts = new CancellationTokenSource();
        _appUpdateCts = cts;
        try
        {
            var result = await _controller.CheckForAppUpdatesAsync(silent: false, cts.Token);
            if (!cts.IsCancellationRequested)
                _updateCheckError = result == null ? _controller.LastStatusMessage : null;
            RefreshAboutPage();
        }
        finally
        {
            _appUpdateCts = null;
            _checkUpdateBtn.IsEnabled = true;
            _aboutUpdateProgressBar.IsIndeterminate = false;
            _aboutUpdateProgressBar.IsVisible = false;
            _cancelUpdateBtn.IsVisible = false;
        }
    }

    private async Task DownloadAndApplyAppUpdateAsync()
    {
        var check = _controller.LatestUpdateCheck;
        if (check?.LatestRelease == null || check.MatchedAsset == null || _appUpdateCts != null)
            return;

        _checkUpdateBtn.IsEnabled = false;
        _downloadUpdateBtn.IsEnabled = false;
        _aboutUpdateProgressBar.IsIndeterminate = false;
        _aboutUpdateProgressBar.Value = 0;
        _aboutUpdateProgressBar.IsVisible = true;
        _cancelUpdateBtn.IsVisible = true;

        using var cts = new CancellationTokenSource();
        _appUpdateCts = cts;
        var progress = new Progress<int>(pct =>
        {
            _aboutUpdateProgressBar.Value = pct;
            _footerStatusText.Text = pct >= 100
                ? I18n.S("下载完成，正在核验 SHA-256 摘要…", "Download complete. Verifying SHA-256 checksum…")
                : I18n.Format("正在下载 WardType v{0} · {1}%", "Downloading WardType v{0} · {1}%", check.LatestRelease.Version, pct);
        });

        try
        {
            string verifiedArchive = await AppUpdateManager.DownloadAndVerifyAsync(
                check.LatestRelease,
                check.MatchedAsset,
                _controller.Preferences.GitHubMirror,
                Preferences.UpdatesDirectory,
                progress,
                msg => Dispatcher.UIThread.Post(() => _footerStatusText.Text = msg),
                cts.Token);

            if (OperatingSystem.IsWindows() &&
                Preferences.IsRunningStandaloneExecutable &&
                !string.IsNullOrEmpty(Environment.ProcessPath) &&
                verifiedArchive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string scriptPath = AppUpdateManager.StageWindowsSelfUpdateScript(
                    verifiedArchive,
                    Environment.ProcessPath,
                    Environment.ProcessId,
                    Preferences.UpdatesDirectory);

                _footerStatusText.Text = I18n.S("校验通过，正在自动替换并重启 WardType…", "Verified! Applying update and restarting WardType…");
                using var updater = AppUpdateManager.LaunchWindowsUpdaterScript(scriptPath);
                await _controller.PrepareForExitAsync();
                RequestRealExit();
                _controller.Dispose();
                if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown();
                return;
            }

            if (OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo("/usr/bin/open", $"\"{verifiedArchive}\"") { UseShellExecute = false });
                _footerStatusText.Text = I18n.S("校验通过并已打开安装包，请将新版 WardType.app 拖入应用程序目录。", "Verified and opened update package. Drag WardType.app into Applications.");
            }
            else
            {
                OpenLocalFolder(Preferences.UpdatesDirectory);
                _footerStatusText.Text = I18n.Format("更新包已下载并校验通过：{0}", "Update downloaded and verified: {0}", verifiedArchive);
            }
        }
        catch (OperationCanceledException)
        {
            _footerStatusText.Text = I18n.S("已取消软件更新下载。", "Software update download canceled.");
        }
        catch (Exception ex)
        {
            _footerStatusText.Text = I18n.Format("更新失败：{0}", "Update failed: {0}", ex.Message);
        }
        finally
        {
            _appUpdateCts = null;
            _checkUpdateBtn.IsEnabled = true;
            _downloadUpdateBtn.IsEnabled = true;
            _aboutUpdateProgressBar.IsVisible = false;
            _cancelUpdateBtn.IsVisible = false;
        }
    }

    private void OpenExternalUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            _footerStatusText.Text = I18n.S("已阻止打开无效或非 HTTP(S) 链接。", "Blocked opening an invalid or non-HTTP(S) link.");
            return;
        }

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
                psi.ArgumentList.Add(uri.AbsoluteUri);
                Process.Start(psi);
            }
            else
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            _footerStatusText.Text = ex.Message;
        }
    }

    private void OpenLocalFolder(string directoryPath)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
                psi.ArgumentList.Add(directoryPath);
                Process.Start(psi);
            }
            else
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = directoryPath,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            _footerStatusText.Text = ex.Message;
        }
    }
}
