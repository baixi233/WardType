using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WardType.App.Platform;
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
    private string? _selectedChangelogTag;
    private string? _changelogMirror;
    private CancellationTokenSource? _changelogCts;
    private string? _changelogError;
    private CancellationTokenSource? _appUpdateCts;
    private string? _updateCheckError;
    private Expander? _aboutLicenseExpander;
    private Expander? _thirdPartyLicensesExpander;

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
        bool updateInProgress = _appUpdateCts != null;
        bool prevIndeterminate = _aboutUpdateProgressBar?.IsIndeterminate == true;
        double prevProgress = _aboutUpdateProgressBar?.Value ?? 0;
        bool licenseExpanded = _aboutLicenseExpander?.IsExpanded == true;
        bool thirdPartyExpanded = _thirdPartyLicensesExpander?.IsExpanded == true;

        var currentVer = AppUpdateManager.GetCurrentVersion();
        string rid = AppUpdateManager.GetCurrentRuntimeIdentifier();
        string distLabel = OperatingSystem.IsWindows()
            ? (AppUpdateManager.IsCurrentRuntimeSelfContained()
                ? I18n.Get("updates.standalone")
                : I18n.Get("updates.portable"))
            : I18n.Get("updates.desktop_app");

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
        var ridTag = UiControls.SemiTag(rid, "Grey", 11.5);
        ridTag.Margin = new Thickness(0, 0, 6, 0);
        var distTag = UiControls.SemiTag(distLabel, "Grey", 11.5);
        distTag.Margin = new Thickness(0, 0, 6, 0);
        var licTag = UiControls.SemiTag(_controller.Edition.LicenseLabel, "Grey", 11.5);
        versionTags.Children.Add(verTag);
        versionTags.Children.Add(ridTag);
        versionTags.Children.Add(distTag);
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
                    Text = I18n.Get("about.app_description"),
                    FontSize = 12.5,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        Grid.SetColumn(brandMeta, 2);
        brandHeader.Children.Add(brandMeta);

        _checkUpdateBtn = UiControls.ActionButton(I18n.Get("updates.check_for_updates"), UiIcons.Refresh, primary: true);
        _checkUpdateBtn.Margin = new Thickness(0, 0, 8, 6);
        _checkUpdateBtn.Click += async (_, _) => await CheckAppUpdatesInteractiveAsync();

        var repoBtn = UiControls.ActionButton(I18n.Get("updates.github_repo"), UiIcons.ExternalLink);
        repoBtn.IsVisible = AppUpdateManager.RepositoryUrl != null;
        repoBtn.Margin = new Thickness(0, 0, 8, 6);
        SetUrlToolTip(repoBtn, AppUpdateManager.RepositoryUrl);
        repoBtn.Click += (_, _) => OpenExternalUrl(AppUpdateManager.RepositoryUrl);

        var issuesBtn = UiControls.ActionButton(I18n.Get("updates.report_issue"), UiIcons.ExternalLink);
        issuesBtn.IsVisible = AppUpdateManager.IssuesPageUrl != null;
        issuesBtn.Margin = new Thickness(0, 0, 8, 6);
        SetUrlToolTip(issuesBtn, AppUpdateManager.IssuesPageUrl);
        issuesBtn.Click += (_, _) => OpenExternalUrl(AppUpdateManager.IssuesPageUrl);

        var supportLinks = new WrapPanel
        {
            IsVisible = AppUpdateManager.RepositoryUrl != null,
            Children = { repoBtn, issuesBtn }
        };

        _autoCheckUpdatesToggle = new ToggleSwitch { IsEnabled = AppUpdateManager.RepositoryUrl != null };
        _autoCheckUpdatesToggle.IsCheckedChanged += (_, _) =>
        {
            if (_suppressAutoCheckToggleEvent) return;
            bool desired = _autoCheckUpdatesToggle.IsChecked == true;
            bool previous = _controller.Preferences.AutoCheckUpdates;
            _controller.Preferences.AutoCheckUpdates = desired;
            if (!_controller.SavePreferences())
            {
                _controller.Preferences.AutoCheckUpdates = previous;
                RefreshAboutPage();
                return;
            }
            ShowTransientFooterNotice(desired
                ? I18n.Get("updates.enabled_silent_startup_update_checks_at_most_once")
                : I18n.Get("updates.disabled_automatic_update_checks_manual_check_only"));
        };

        var brandCard = UiControls.Card(brandHeader);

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
                ? I18n.Get("updates.download_and_update")
                : I18n.Get("updates.download_installer"),
            UiIcons.Download,
            primary: true);
        _downloadUpdateBtn.IsVisible = false;
        _downloadUpdateBtn.Margin = new Thickness(0, 0, 8, 4);
        _downloadUpdateBtn.Click += async (_, _) => await DownloadAndApplyAppUpdateAsync();

        _openReleasePageBtn = UiControls.ActionButton(I18n.Get("updates.open_release_page"), UiIcons.ExternalLink);
        _openReleasePageBtn.IsVisible = AppUpdateManager.ReleasesPageUrl != null;
        _openReleasePageBtn.Margin = new Thickness(0, 0, 8, 4);
        _openReleasePageBtn.Click += (_, _) =>
        {
            string? url = _controller.LatestUpdateCheck?.LatestRelease?.HtmlUrl ?? AppUpdateManager.ReleasesPageUrl;
            OpenExternalUrl(url);
        };

        _cancelUpdateBtn = UiControls.ActionButton(I18n.Get("cli.cancel"), danger: true, padding: new Thickness(12, 5));
        _cancelUpdateBtn.IsVisible = updateInProgress;
        _cancelUpdateBtn.Click += (_, _) => _appUpdateCts?.Cancel();

        _aboutUpdateProgressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 7,
            IsIndeterminate = updateInProgress && prevIndeterminate,
            Value = updateInProgress ? prevProgress : 0,
            IsVisible = updateInProgress,
            VerticalAlignment = VerticalAlignment.Center
        };
        _aboutUpdateProgressBar.Classes.Add("Primary");

        var updateActionWrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { _checkUpdateBtn, _downloadUpdateBtn, _openReleasePageBtn }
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
                new TextBlock { Text = I18n.Get("about.software_update"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                _aboutUpdateBanner,
                UiControls.SettingToggleRow(
                    I18n.Get("about.check_for_updates_on_startup"),
                    I18n.Get("about.startup_update_check_description"),
                    _autoCheckUpdatesToggle),
                aboutMirrorStrip
            }
        });

        // 3. Changelog Card
        _changelogVersionCombo = UiControls.Accessible(
            new ComboBox { MinWidth = 210, Height = 34 },
            I18n.Get("a11y.changelog_version"));
        _changelogVersionCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressChangelogComboEvent) return;
            if (_changelogVersionCombo.SelectedItem is AppReleaseInfo selected)
            {
                _selectedChangelogTag = selected.TagName;
                RenderChangelogRelease(selected);
            }
        };

        _changelogDateText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.InkMuted,
            VerticalAlignment = VerticalAlignment.Center
        };

        _changelogBodyPanel = new StackPanel { Spacing = 6 };
        _refreshChangelogBtn = UiControls.ActionButton(
            I18n.Get("updates.refresh_notes"), UiIcons.Refresh);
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
                new TextBlock { Text = I18n.Get("updates.release_notes_and_changelog"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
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

        var supportCard = BuildSectionCard(I18n.Get("about.support_and_licenses"),
            supportLinks, BuildThirdPartyLicenseLinks());
        var content = new StackPanel
        {
            MaxWidth = 840,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(28, 22, 28, 28),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = I18n.Get("updates.about_and_updates"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                brandCard,
                updateCard,
                changelogCard,
                supportCard
            }
        };

        _aboutLicenseExpander = _controller.Edition.BuildLicenseCard(_controller);
        if (_aboutLicenseExpander != null)
        {
            _aboutLicenseExpander.IsExpanded = licenseExpanded;
            content.Children.Insert(2, UiControls.Card(_aboutLicenseExpander, padding: new Thickness(12)));
        }
        if (_thirdPartyLicensesExpander != null)
            _thirdPartyLicensesExpander.IsExpanded = thirdPartyExpanded;
        viewer.Content = content;
        RefreshAboutPage();
    }

    private Expander BuildThirdPartyLicenseLinks()
    {
        (string Name, string Url)[] licenses =
        [
            ("Avalonia", "https://github.com/AvaloniaUI/Avalonia/blob/151d97a508a0cd6c4ee5f30e1a9fa954df1e6302/licence.md"),
            ("Semi.Avalonia", "https://github.com/irihitech/Semi.Avalonia/blob/1c69f53c3cc8f49d8974c8c3ddf17e60c2b3f464/LICENSE"),
            ("SkiaSharp / HarfBuzzSharp", "https://github.com/mono/SkiaSharp/blob/9699cdf046a989423a5e5eca68e7fd813486d81c/LICENSE.md"),
            ("ANGLE", "https://github.com/AvaloniaUI/angle/blob/26406952a84f41c4be1e762884cda61fd2e022a9/LICENSE"),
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
            SetUrlToolTip(link, url);
            link.Click += (_, _) => OpenExternalUrl(url);
            links.Children.Add(link);
        }

        var viewNoticesBtn = UiControls.ActionButton(
            I18n.Get("about.third_party_view_notices"), UiIcons.Info);
        viewNoticesBtn.HorizontalAlignment = HorizontalAlignment.Left;
        viewNoticesBtn.Margin = new Thickness(0, 2, 0, 0);
        viewNoticesBtn.Click += async (_, _) => await ShowTrackedDialogAsync<object?>(new ThirdPartyNoticesDialog(_controller.TouchActivity));

        _thirdPartyLicensesExpander = new Expander
        {
            Header = I18n.Get("pro.third_party_licenses"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 4,
                Children = { links, viewNoticesBtn }
            }
        };
        return _thirdPartyLicensesExpander;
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
        _downloadUpdateBtn.IsEnabled = _appUpdateCts == null;

        var check = _controller.LatestUpdateCheck;
        var currentVer = AppUpdateManager.GetCurrentVersion();
        // Keep the hover hint in step with whatever the button will actually open.
        SetUrlToolTip(_openReleasePageBtn, check?.LatestRelease?.HtmlUrl ?? AppUpdateManager.ReleasesPageUrl);

        if (_navAboutBadge != null)
        {
            bool hasNew = check?.HasUpdate == true;
            _navAboutBadge.IsVisible = hasNew;
            if (hasNew && check?.LatestRelease != null)
                _navAboutBadge.Content = $"v{check.LatestRelease.Version}";
        }

        if (check == null || _updateCheckError != null)
        {
            _aboutUpdateStatusTitle.Text = I18n.Format("updates.current_version_wardtype_v", currentVer);
            _aboutUpdateStatusDetail.Text = _updateCheckError ?? (AppUpdateManager.RepositoryUrl == null
                ? AppUpdateManager.RepositoryNotConfigured
                : _controller.Preferences.LastUpdateCheckUtc.HasValue
                ? I18n.Format(
                    "about.last_checked",
                    _controller.Preferences.LastUpdateCheckUtc.Value.ToLocalTime())
                : I18n.Get("updates.select_check_updates_look_latest_version_on_github"));
            _aboutUpdateBanner.Background = UiPalette.SubtleSurfaceBg;
            _aboutUpdateBanner.BorderBrush = UiPalette.BorderSubtle;
            _downloadUpdateBtn.IsVisible = false;
        }
        else if (check.HasUpdate && check.LatestRelease != null)
        {
            var latest = check.LatestRelease;
            _aboutUpdateStatusTitle.Text = I18n.Format(
                "updates.update_available_wardtype_v_current_v",
                latest.Version,
                currentVer);

            if (check.MatchedAsset != null)
            {
                string sizeStr = FormatUpdateAssetSize(check.MatchedAsset.SizeBytes);
                _aboutUpdateStatusDetail.Text = I18n.Format(
                    "updates.package_integrity_description",
                    check.MatchedAsset.FileName,
                    sizeStr);
                _downloadUpdateBtn.IsVisible = true;
            }
            else
            {
                _aboutUpdateStatusDetail.Text = I18n.Get("about.newer_release_found_but_no_matching_prebuilt_asset");
                _downloadUpdateBtn.IsVisible = false;
            }

            if (_controller.Edition.IsOutsideUpdatePeriod(latest.LicenseReleaseDate))
                _aboutUpdateStatusDetail.Text += "\n" + I18n.Get("pro.release_outside_pro_update_period_will_run_free");
            else if (_controller.IsProActive && !latest.LicenseReleaseDate.HasValue)
                _aboutUpdateStatusDetail.Text += "\n" + I18n.Get("pro.could_not_confirm_whether_release_covered_by_pro");

            _aboutUpdateBanner.Background = UiPalette.AccentSoftBg;
            _aboutUpdateBanner.BorderBrush = UiPalette.AccentSoftBorder;
        }
        else
        {
            _aboutUpdateStatusTitle.Text = check.LatestRelease != null
                ? I18n.Format("updates.youre_up_to_date_v", currentVer)
                : I18n.Format("updates.current_version_wardtype_v", currentVer);
            string route = check.FromMirror ? I18n.Get("cli.mirror") : I18n.Get("cli.direct_github");
            _aboutUpdateStatusDetail.Text = check.LatestRelease != null
                ? I18n.Format(
                    "about.verified_via_latest_published_release_v",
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
                _changelogError = ex is CoreException ? ex.Message : I18n.Get("updates.could_not_load_github_release_notes_select_refresh");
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

    private static string NoPublishedReleases() => I18n.Get("updates.no_versions_have_been_published_on_github_releases");

    private void RefreshChangelog()
    {
        var releases = _changelogReleases ?? Array.Empty<AppReleaseInfo>();
        // The requested tag wins over the combo: when the list is replaced the combo can still hold an
        // item from the previous list, and looking it up in the new one used to fall back to the newest
        // release instead of keeping what the caller asked for.
        var selectedTag = _selectedChangelogTag ?? (_changelogVersionCombo.SelectedItem as AppReleaseInfo)?.TagName;
        var selected = releases.FirstOrDefault(release => release.TagName == selectedTag) ?? releases.FirstOrDefault();
        if (selected != null)
            _selectedChangelogTag = selected.TagName;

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
                : I18n.Get("updates.loading_release_notes_from_github_releases"));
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
            ? I18n.Format("updates.published", release.PublishedAt.Value.ToLocalTime(), release.Title)
            : release.Title;

        _changelogBodyPanel.Children.Clear();
        string rawBody = string.IsNullOrWhiteSpace(release.Body)
            ? I18n.Get("about.no_detailed_release_notes_provided_version_open_release")
            : AppUpdateManager.SelectLocalizedReleaseNotes(release.Body, I18n.ActiveCode);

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

    internal string? SelectedChangelogTagForTest =>
        (_changelogVersionCombo.SelectedItem as AppReleaseInfo)?.TagName ?? _selectedChangelogTag;

    internal void SetChangelogReleasesForTest(IReadOnlyList<AppReleaseInfo> releases, string? selectedTag = null)
    {
        _changelogCts?.Cancel();
        _changelogCts = null;
        _changelogMirror = _controller.Preferences.GitHubMirror;
        _changelogReleases = releases;
        _changelogError = null;
        _selectedChangelogTag = selectedTag;
        RefreshChangelog();
    }

    internal IReadOnlyList<string> GetRenderedChangelogTextsForTest() =>
        _changelogBodyPanel.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(tb => tb.Text ?? string.Empty)
            .ToArray();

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
        if (BlockExitForUnsavedEdits()) return;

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
            SetFooterStatusDirect(pct >= 100
                ? I18n.Get("about.download_complete_verifying_sha_256_checksum")
                : I18n.Format("about.downloading_wardtype_v", check.LatestRelease.Version, pct));
        });

        try
        {
            string verifiedArchive = await AppUpdateManager.DownloadAndVerifyAsync(
                check.LatestRelease,
                check.MatchedAsset,
                _controller.Preferences.GitHubMirror,
                Preferences.UpdatesDirectory,
                progress,
                msg => Dispatcher.UIThread.Post(() => SetFooterStatusDirect(msg)),
                cts.Token);

            if (OperatingSystem.IsWindows() &&
                Preferences.IsRunningStandaloneExecutable &&
                !string.IsNullOrEmpty(Environment.ProcessPath) &&
                verifiedArchive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                // An editor opened during the download must not be discarded by the restart that
                // follows the update.
                if (BlockExitForUnsavedEdits()) return;
                string scriptPath = AppUpdateManager.StageWindowsSelfUpdateScript(
                    verifiedArchive,
                    Environment.ProcessPath,
                    Environment.ProcessId,
                    Preferences.UpdatesDirectory);

                SetFooterStatusDirect(I18n.Get("about.verified_applying_update_restarting_wardtype"));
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
                ShellLauncher.OpenPath(verifiedArchive);
                ShowTransientFooterNotice(I18n.Get("about.verified_opened_update_package_drag_wardtype_app_into"));
            }
            else
            {
                OpenLocalFolder(Preferences.UpdatesDirectory);
                ShowTransientFooterNotice(I18n.Format("about.update_downloaded_and_verified", verifiedArchive));
            }
        }
        catch (OperationCanceledException)
        {
            if (IsVisible)
                ShowTransientFooterNotice(I18n.Get("about.software_update_download_canceled"));
        }
        catch (Exception ex)
        {
            if (IsVisible)
                ShowTransientFooterNotice(I18n.Format("about.update_failed", ex.Message), isError: true);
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

    /// <summary>
    /// Surfaces the real destination on hover, the same way the license and language-pack links do,
    /// so a button that leaves the app is never a surprise.
    /// </summary>
    private static void SetUrlToolTip(Control control, string? url)
    {
        if (!string.IsNullOrWhiteSpace(url))
            ToolTip.SetTip(control, url);
    }

    /// <summary>
    /// Download size with one decimal place. "0.1" is not a one-decimal pattern: in a custom numeric
    /// format the trailing "1" is a literal character, so a 10.6 MB package was reported as "111 MB".
    /// Invariant culture keeps the separator stable for every interface language.
    /// </summary>
    internal static string FormatUpdateAssetSize(long sizeBytes) =>
        sizeBytes > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{sizeBytes / (1024.0 * 1024.0):0.0} MB")
            : I18n.Get("about.unknown_size");

    private void OpenExternalUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            ShowTransientFooterNotice(I18n.Get("about.blocked_opening_invalid_or_non_http_s_link"), isError: true);
            return;
        }

        try
        {
            ShellLauncher.OpenUrl(uri);
        }
        catch (Exception ex)
        {
            ShowTransientFooterNotice(ex.Message, isError: true);
        }
    }

    private void OpenLocalFolder(string directoryPath)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            ShellLauncher.OpenPath(directoryPath);
        }
        catch (Exception ex)
        {
            ShowTransientFooterNotice(ex.Message, isError: true);
        }
    }
}
