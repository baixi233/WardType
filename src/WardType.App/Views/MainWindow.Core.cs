using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WardType.App.Platform;
using WardType.App.Platform.Windows;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.CoreManagement;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using WardType.Core.Security;
using WardType.Core.Vault;

namespace WardType.App.Views;

/// <summary>Core CLI manager workspace: release feed, mirror routing, download and installation.</summary>
public sealed partial class MainWindow
{

    private static Control BuildFieldDisplayRow(string label, string value, bool monospace, params Button[] actions)
    {
        var valText = new SelectableTextBlock
        {
            Text = value,
            FontSize = 14,
            Foreground = UiPalette.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (monospace)
            valText.FontFamily = UiPalette.MonoFont;
        ToolTip.SetTip(valText, string.IsNullOrEmpty(value) ? null : value);
        return BuildCustomFieldRow(label, valText, actions);
    }

    private static Control BuildCustomFieldRow(string label, Control valueControl, params Button[] actions)
    {
        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var b in actions) btnRow.Children.Add(b);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,Auto")
        };
        var left = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkMuted },
                valueControl
            }
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(btnRow, 2);
        grid.Children.Add(left);
        grid.Children.Add(btnRow);
        return grid;
    }

    /// <summary>
    /// Runs the 1s TOTP ticker only while a live code is visible; previously it ticked for the whole
    /// session and returned early on every tick.
    /// </summary>
    private void SyncTotpTimer()
    {
        bool needed = IsVisible &&
                      _liveTotpCodeText != null &&
                      !string.IsNullOrWhiteSpace(_inspectedDetails?.Totp);
        if (needed == _totpTimer.IsEnabled) return;
        if (needed) _totpTimer.Start();
        else _totpTimer.Stop();
    }

    private void UpdateLiveTotpDisplay()
    {
        if (_inspectedDetails == null || string.IsNullOrWhiteSpace(_inspectedDetails.Totp)) return;
        if (_liveTotpCodeText == null || _liveTotpCountdownText == null || _liveTotpProgressBar == null) return;

        if (TotpGenerator.TryCompute(_inspectedDetails.Totp, DateTimeOffset.UtcNow, out var snap) && snap != null)
        {
            string formatted = snap.Code.Length == 6
                ? $"{snap.Code.Substring(0, 3)} {snap.Code.Substring(3)}"
                : snap.Code;
            _liveTotpCodeText.Text = formatted;
            _liveTotpProgressBar.Maximum = snap.PeriodSeconds;
            _liveTotpProgressBar.Value = snap.RemainingSeconds;
            _liveTotpCountdownText.Text = $"{snap.RemainingSeconds}s";

            bool danger = snap.RemainingSeconds <= 5;
            bool warning = !danger && snap.RemainingSeconds <= 10;
            _liveTotpProgressBar.Classes.Set("Danger", danger);
            _liveTotpProgressBar.Classes.Set("Warning", warning);
            _liveTotpProgressBar.Classes.Set("Primary", !danger && !warning);
            _liveTotpCodeText.Foreground = danger ? UiPalette.DangerText : (warning ? UiPalette.AmberText : UiPalette.Accent);
        }
        else
        {
            _liveTotpCodeText.FontFamily = FontFamily.Default;
            _liveTotpCodeText.FontSize = 13;
            _liveTotpCodeText.FontWeight = FontWeight.Medium;
            _liveTotpCodeText.Foreground = UiPalette.DangerText;
            _liveTotpCodeText.Text = I18n.Get("totp.invalid_key_edit_hint");
            _liveTotpProgressBar.IsVisible = false;
            _liveTotpCountdownText.IsVisible = false;
            if (_liveTotpCopyBtn != null)
                _liveTotpCopyBtn.IsVisible = false;
        }
    }

    // =========================================================================
    // Page 2: Core Manager
    // =========================================================================
    private ScrollViewer BuildCoreManagerPage()
    {
        var viewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        PopulateCoreManagerPage(viewer);
        return viewer;
    }

    private void PopulateCoreManagerPage(ScrollViewer viewer)
    {
        bool transferInProgress = _coreTransferCts != null;
        bool prevIndeterminate = _coreProgressBar?.IsIndeterminate == true;
        double prevProgressValue = _coreProgressBar?.Value ?? 0;
        CoreRelease? prevSelectedRelease = _remoteReleasesCombo?.SelectedItem as CoreRelease;

        _coreActiveLabel = new TextBlock { FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary };
        _corePathLabel = new TextBlock { FontSize = 12, Foreground = UiPalette.InkMuted, TextTrimming = TextTrimming.CharacterEllipsis };
        _coreSelectionError = new TextBlock { Foreground = UiPalette.DangerText, TextWrapping = TextWrapping.Wrap, IsVisible = false };

        var browseBtn = UiControls.ActionButton(I18n.Format("cli.browse_local", BitwardenCliVault.CliExecutableName));
        browseBtn.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18n.Get("cli.select_official_bitwarden_cli_oss_executable"),
                AllowMultiple = false
            });
            if (files.Count == 1)
            {
                string? localPath = files[0].TryGetLocalPath();
                if (!string.IsNullOrEmpty(localPath))
                {
                    await _controller.RunExclusiveAsync(async _ =>
                    {
                        _coreSelectionError.IsVisible = false;
                        try
                        {
                            await _controller.ActivateCoreAsync(localPath!, expectedVersion: null);
                            RefreshCoreLists();
                        }
                        catch (CoreException ex)
                        {
                            _coreSelectionError.Text = ex.Message;
                            _coreSelectionError.IsVisible = true;
                        }
                    }, silentStatus: true);
                }
            }
        };

        _installedCoresCombo = UiControls.Accessible(
            new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36 },
            I18n.Get("a11y.installed_cli_version"));
        _switchCoreBtn = UiControls.ActionButton(I18n.Get("cli.activate_selected_version"));
        _switchCoreBtn.Click += async (_, _) =>
        {
            if (_installedCoresCombo.SelectedItem is InstalledCore core)
            {
                await _controller.RunExclusiveAsync(async _ =>
                {
                    await _controller.ActivateCoreAsync(core.FilePath, core.Version);
                    _coreSelectionError.IsVisible = false;
                    RefreshCoreLists();
                });
            }
        };

        var switchGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        Grid.SetColumn(_installedCoresCombo, 0);
        Grid.SetColumn(_switchCoreBtn, 2);
        switchGrid.Children.Add(_installedCoresCombo);
        switchGrid.Children.Add(_switchCoreBtn);

        _privateCliPipeCheck = new ToggleSwitch();
        _privateCliPipeCheck.IsCheckedChanged += (_, _) =>
        {
            if (!_suppressThemeSelectionEvent)
                _controller.SetPrivateCliMode(_privateCliPipeCheck.IsChecked == true);
        };
        _coreFastModeRow = UiControls.SettingToggleRow(
            I18n.Get("pro.vault_fast_mode"),
            I18n.Get("pro.reuse_bitwarden_cli_over_private_pipe_fall_back"),
            _privateCliPipeCheck);
        _coreManagedVersions = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                UiControls.SectionLabel(I18n.Get("cli.downloaded_versions")),
                switchGrid
            }
        };
        _coreLocalCard = BuildSectionCard(
            I18n.Get("cli.local_versions_and_performance"),
            _coreManagedVersions, _coreFastModeRow);

        var coreMirrorStrip = BuildGitHubMirrorChannelStrip(out _coreMirrorStatusText);

        _remoteReleasesCombo = UiControls.Accessible(
            new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36 },
            I18n.Get("a11y.available_cli_release"));
        _fetchReleasesBtn = UiControls.ActionButton(
            I18n.Get("cli.find_available_versions"),
            UiIcons.Download, primary: true);
        _installReleaseBtn = UiControls.ActionButton(I18n.Get("cli.download_and_activate"), UiIcons.Bolt, primary: true);
        _coreProgressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 8,
            IsIndeterminate = transferInProgress && prevIndeterminate,
            Value = transferInProgress ? prevProgressValue : 0,
            IsVisible = transferInProgress
        };
        _cancelCoreTransferBtn = UiControls.ActionButton(I18n.Get("cli.cancel"), danger: true, padding: new Thickness(12, 5));
        _cancelCoreTransferBtn.IsVisible = transferInProgress;
        _cancelCoreTransferBtn.Click += (_, _) => _coreTransferCts?.Cancel();

        _fetchReleasesBtn.Click += async (_, _) => await FetchRemoteReleasesAsync();
        _installReleaseBtn.Click += async (_, _) => await DownloadAndInstallCoreAsync();

        var releaseRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(_remoteReleasesCombo, 0);
        Grid.SetColumn(_installReleaseBtn, 2);
        releaseRow.Children.Add(_remoteReleasesCombo);
        releaseRow.Children.Add(_installReleaseBtn);
        _coreReleasePicker = new StackPanel
        {
            Spacing = 6,
            IsVisible = false,
            Children = { UiControls.SectionLabel(I18n.Get("cli.available_official_oss_releases")), releaseRow }
        };
        if (_cachedRemoteReleases is { Count: > 0 } cachedReleases)
        {
            _remoteReleasesCombo.ItemsSource = cachedReleases;
            int idx = prevSelectedRelease != null
                ? cachedReleases.ToList().FindIndex(r => r.Version == prevSelectedRelease.Version)
                : 0;
            _remoteReleasesCombo.SelectedIndex = idx >= 0 ? idx : 0;
            _coreReleasePicker.IsVisible = true;
        }
        _remoteReleasesCombo.SelectionChanged += (_, _) => RefreshCoreDownloadControls();

        _fetchReleasesBtn.Margin = new Thickness(0, 0, 8, 4);
        browseBtn.Margin = new Thickness(0, 0, 0, 4);
        var setupActions = new WrapPanel { Children = { _fetchReleasesBtn, browseBtn } };

        var progressRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        Grid.SetColumn(_coreProgressBar, 0);
        Grid.SetColumn(_cancelCoreTransferBtn, 2);
        progressRow.Children.Add(_coreProgressBar);
        progressRow.Children.Add(_cancelCoreTransferBtn);

        var setupCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel { Spacing = 4, Children = { _coreActiveLabel, _corePathLabel } },
                setupActions,
                _coreSelectionError,
                _coreReleasePicker,
                progressRow,
                coreMirrorStrip
            }
        });

        viewer.Content = new StackPanel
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
                        new TextBlock { Text = I18n.Get("cli.bitwarden_core_cli_manager"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("cli.manager_description"),
                            FontSize = 13,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                setupCard,
                _coreLocalCard
            }
        };
    }

    private void RefreshCoreLists()
    {
        // The page itself is built on demand; nothing to refresh until it exists.
        if (_corePage == null) return;

        bool hasActiveCore = !string.IsNullOrEmpty(_controller.CliPath);
        _coreActiveLabel.Text = !hasActiveCore
            ? I18n.Get("cli.set_up_bitwarden_cli")
            : (_controller.CoreVersion != null
                ? I18n.Format("cli.active_bitwarden_cli_v", _controller.CoreVersion)
                : I18n.Get("cli.active_bitwarden_cli"));
        _corePathLabel.Text = _controller.CliPath ?? I18n.Format(
            "cli.download_or_select_bitwarden_cli_oss_v_or",
            CoreManager.MinimumSupportedVersion);

        var installed = CoreManager.GetInstalled(Preferences.CoreDirectory);
        _coreManagedVersions.IsVisible = installed.Count > 0;
        _coreFastModeRow.IsVisible = hasActiveCore && OperatingSystem.IsWindows();
        _coreLocalCard.IsVisible = _coreManagedVersions.IsVisible || _coreFastModeRow.IsVisible;
        _suppressThemeSelectionEvent = true;
        try
        {
            _privateCliPipeCheck.IsChecked = _controller.Preferences.UsePrivateCliPipe;
        }
        finally
        {
            _suppressThemeSelectionEvent = false;
        }
        _installedCoresCombo.ItemsSource = installed;
        _installedCoresCombo.IsEnabled = installed.Count > 0;
        _switchCoreBtn.IsEnabled = installed.Count > 0;
        if (installed.Count > 0)
        {
            int idx = installed.FindIndex(x => string.Equals(x.FilePath, _controller.CliPath, StringComparison.OrdinalIgnoreCase));
            _installedCoresCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        RefreshCoreDownloadControls();
        RefreshGitHubMirrorDisplays();
    }

    private void RefreshCoreDownloadControls()
    {
        _coreReleasePicker.IsVisible = _remoteReleasesCombo.ItemCount > 0;
        _installReleaseBtn.IsEnabled = !_controller.IsBusy && _remoteReleasesCombo.SelectedItem is CoreRelease;
        _fetchReleasesBtn.IsEnabled = !_controller.IsBusy;
    }

    private async Task FetchRemoteReleasesAsync()
    {
        await _controller.RunExclusiveAsync(async token =>
        {
            string mirror = CoreManager.NormalizeMirror(_controller.Preferences.GitHubMirror);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            _coreTransferCts = cts;
            _coreProgressBar.IsIndeterminate = true;
            _coreProgressBar.IsVisible = true;
            _cancelCoreTransferBtn.IsVisible = true;

            try
            {
                var visibleReleases = new ObservableCollection<CoreRelease>();
                var list = await CoreManager.GetReleasesAsync(mirror, msg => SetFooterStatusDirect(msg), cts.Token,
                    pageCallback: page =>
                    {
                        foreach (var release in page)
                        {
                            int index = 0;
                            while (index < visibleReleases.Count && visibleReleases[index].Version > release.Version)
                                index++;
                            visibleReleases.Insert(index, release);
                        }
                        if (!ReferenceEquals(_remoteReleasesCombo.ItemsSource, visibleReleases))
                        {
                            _remoteReleasesCombo.ItemsSource = visibleReleases;
                            _remoteReleasesCombo.SelectedIndex = 0;
                        }
                        _cachedRemoteReleases = visibleReleases;
                        SetFooterStatusDirect(I18n.Format(
                            "cli.found_oss_releases",
                            visibleReleases.Count, CoreManager.ReleaseListLimit));
                    });
                _cachedRemoteReleases = list;
                _controller.ReportStatus(list.Count == CoreManager.ReleaseListLimit
                    ? I18n.Format("cli.loaded_oss_releases", list.Count)
                    : I18n.Format("cli.reached_end_release_list_found_eligible_oss_releases", list.Count));
            }
            finally
            {
                _coreTransferCts = null;
                _coreProgressBar.IsIndeterminate = false;
                _coreProgressBar.IsVisible = false;
                _cancelCoreTransferBtn.IsVisible = false;
            }
        });
    }

    private async Task DownloadAndInstallCoreAsync()
    {
        if (_remoteReleasesCombo.SelectedItem is not CoreRelease release) return;

        await _controller.RunExclusiveAsync(async token =>
        {
            string mirror = CoreManager.NormalizeMirror(_controller.Preferences.GitHubMirror);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            _coreTransferCts = cts;
            _coreProgressBar.IsIndeterminate = false;
            _coreProgressBar.Value = 0;
            _coreProgressBar.IsVisible = true;
            _cancelCoreTransferBtn.IsVisible = true;

            var progress = new Progress<int>(pct =>
            {
                _coreProgressBar.Value = pct;
                SetFooterStatusDirect(pct >= 100
                    ? I18n.Get("cli.download_complete_verifying_sha_256_publisher_signature")
                    : I18n.Format("cli.downloading_bitwarden_cli_v", release.Version, pct));
            });

            try
            {
                string exePath = await CoreManager.InstallAsync(
                    release,
                    mirror,
                    Preferences.CoreDirectory,
                    _controller.Platform.SignatureVerifier,
                    progress,
                    cts.Token);

                await _controller.ActivateCoreAsync(exePath, release.Version);
                _coreSelectionError.IsVisible = false;
                RefreshCoreLists();
            }
            finally
            {
                _coreTransferCts = null;
                _coreProgressBar.IsVisible = false;
                _cancelCoreTransferBtn.IsVisible = false;
            }
        });
    }
}
