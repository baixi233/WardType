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

/// <summary>Settings workspace: language packs, auto-type tuning, account list and destructive confirmations.</summary>
public sealed partial class MainWindow
{

    // =========================================================================
    // Page 4: Settings, Language Packs & Quick Unlock
    // =========================================================================
    private ScrollViewer BuildSettingsPage()
    {
        var viewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        PopulateSettingsPage(viewer);
        return viewer;
    }

    private void PopulateSettingsPage(ScrollViewer viewer)
    {
        // 0. Interface Language & Single-Language Pack Card
        _languageCombo = UiControls.Accessible(new ComboBox
        {
            MinWidth = 180,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch
        }, I18n.Get("a11y.interface_language"));
        _languageCombo.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<LanguageOption>((opt, _) =>
            new TextBlock
            {
                Text = opt == null ? string.Empty : (opt.IsExternalPack ? $"{opt.NativeLabel} [{opt.Code}.json]" : opt.NativeLabel),
                VerticalAlignment = VerticalAlignment.Center
            });

        _languageCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressLanguageSelectionEvent) return;
            if (_languageCombo.SelectedItem is LanguageOption selected)
            {
                string chosenCode = selected.Code;
                _controller.ChangeLanguage(chosenCode);
                string displayLabel = I18n.GetSupportedOptions()
                    .FirstOrDefault(o => string.Equals(o.Code, chosenCode, StringComparison.OrdinalIgnoreCase))
                    ?.NativeLabel ?? selected.NativeLabel;
                ShowTransientFooterNotice(I18n.Format("settings.applied_interface_language_switched_to", displayLabel));
            }
        };

        var reloadLangBtn = UiControls.ActionButton(
            I18n.Get("settings.language_packs.reload"),
            UiIcons.Refresh);
        reloadLangBtn.Click += (_, _) =>
        {
            _controller.ReloadExternalLanguagePacks();
            RefreshSettingsControls();
            if (_controller.LanguagePackWarning is { } warning)
                ShowTransientFooterNotice(warning, isError: true);
        };

        var openLocalesDirBtn = UiControls.ActionButton(
            I18n.Get("settings.language_packs.open_folder"));
        ToolTip.SetTip(openLocalesDirBtn, _controller.LocalesDirectory);
        openLocalesDirBtn.Click += (_, _) =>
        {
            try
            {
                string dir = _controller.LocalesDirectory;
                Directory.CreateDirectory(dir);
                ShellLauncher.OpenPath(dir);
                ShowTransientFooterNotice(I18n.Format("settings.language_packs.opened_locales_folder", dir));
            }
            catch (Exception ex)
            {
                ShowTransientFooterNotice(I18n.Format("settings.language_packs.unable_to_open_folder", ex.Message), isError: true);
            }
        };

        var exportTemplatesBtn = UiControls.ActionButton(
            I18n.Get("settings.language_packs.export_templates"),
            padding: new Thickness(10, 4));
        exportTemplatesBtn.Click += (_, _) =>
        {
            try
            {
                _controller.ExportTemplateLanguagePacks();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowTransientFooterNotice(I18n.Format("settings.language_packs.export_failed", ex.Message), isError: true);
            }
        };

        _themeCombo = UiControls.Accessible(
            new ComboBox { Height = 36, HorizontalAlignment = HorizontalAlignment.Stretch },
            I18n.Get("a11y.interface_theme"));
        _themeCombo.Items.Add(I18n.Get("security.follow_system_theme"));
        _themeCombo.Items.Add(I18n.Get("security.light_mode"));
        _themeCombo.Items.Add(I18n.Get("security.dark_mode"));
        _themeCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent) return;
            string mode = _themeCombo.SelectedIndex switch
            {
                1 => "light",
                2 => "dark",
                _ => "system"
            };
            _controller.ChangeTheme(mode);
            SyncQuickThemeRadios();
            string label = _themeCombo.SelectedItem?.ToString() ?? mode;
            ShowTransientFooterNotice(I18n.Format("settings.applied_theme_switched_to", label));
        };

        _autoStartCheck = UiControls.Accessible(new ToggleSwitch
        {
            IsVisible = StartupAndElevationService.IsSupported
        }, I18n.Get("a11y.start_with_system"));
        _autoStartCheck.IsCheckedChanged += async (_, _) =>
        {
            if (!_autoStartCheck.IsVisible || _suppressThemeSelectionEvent) return;
            bool desired = _autoStartCheck.IsChecked == true;
            bool preferElevated = _controller.Preferences.AlwaysRunAsAdmin;

            // Toggling auto-start can spawn schtasks.exe and, for standard users, an elevation
            // prompt that waits for the user, so it must never run on the UI thread.
            _autoStartCheck.IsEnabled = false;
            bool applied;
            try
            {
                applied = await Task.Run(() => StartupAndElevationService.SetAutoStartEnabled(desired, preferElevated));
            }
            finally
            {
                _autoStartCheck.IsEnabled = true;
            }

            if (applied)
            {
                if (desired && preferElevated && StartupAndElevationService.IsRunningAsAdministrator)
                {
                    ShowTransientFooterNotice(I18n.Get("permissions.startup_elevated_enabled"));
                }
                else
                {
                    ShowTransientFooterNotice(desired
                        ? I18n.Get("security.enabled_windows_startup_minimized_tray")
                        : I18n.Get("security.disabled_windows_startup"));
                }
            }
            else
            {
                _suppressThemeSelectionEvent = true;
                try { _autoStartCheck.IsChecked = !desired; }
                finally { _suppressThemeSelectionEvent = false; }
                ShowTransientFooterNotice(I18n.Get("security.could_not_update_startup_entry_run_from_packaged"), isError: true);
            }
        };

        reloadLangBtn.Margin = new Thickness(0, 0, 8, 6);
        openLocalesDirBtn.Margin = new Thickness(0, 0, 8, 6);
        var languagePackActions = new WrapPanel { Children = { reloadLangBtn, openLocalesDirBtn } };
        _languagePackWarningText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };
        if (WardTypeSite.LocalesPage is { } localesPage)
        {
            var downloadLanguagesBtn = UiControls.ActionButton(
                I18n.Get("settings.language_packs.download_more"), UiIcons.ExternalLink);
            downloadLanguagesBtn.Margin = new Thickness(0, 0, 0, 6);
            SetUrlToolTip(downloadLanguagesBtn, localesPage.AbsoluteUri);
            downloadLanguagesBtn.Click += (_, _) => OpenExternalUrl(localesPage.AbsoluteUri);
            languagePackActions.Children.Add(downloadLanguagesBtn);
        }

        var startupRow = UiControls.SettingToggleRow(
            I18n.Get("settings.launch_at_windows_startup"),
            I18n.Get("settings.start_minimized_system_tray_automatically"),
            _autoStartCheck);
        startupRow.IsVisible = StartupAndElevationService.IsSupported;

        var appearanceRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("settings.interface_language")), _languageCombo } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("settings.theme")), _themeCombo } }
            }
        };
        Grid.SetColumn(appearanceRow.Children[1], 2);

        var guideHeaderGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        guideHeaderGrid.Children.Add(new TextBlock
        {
            Text = I18n.Get("settings.language_packs.guide_title"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = UiPalette.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(exportTemplatesBtn, 1);
        guideHeaderGrid.Children.Add(exportTemplatesBtn);

        var languageGuideBox = new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    guideHeaderGrid,
                    new TextBlock
                    {
                        Text = I18n.Get("settings.language_packs.guide_builtin"),
                        FontSize = 12,
                        Foreground = UiPalette.InkSecondary,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = I18n.Get("settings.language_packs.guide_install"),
                        FontSize = 12,
                        Foreground = UiPalette.InkSecondary,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = I18n.Get("settings.language_packs.guide_reload"),
                        FontSize = 12,
                        Foreground = UiPalette.InkSecondary,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = I18n.Format("settings.language_packs.locales_folder", _controller.LocalesDirectory),
                        FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
                        FontSize = 11.5,
                        Foreground = UiPalette.InkMuted,
                        Margin = new Thickness(0, 3, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            }
        };

        _languagePacksExpander = new Expander
        {
            Header = I18n.Get("settings.language_packs.title"),
            IsExpanded = _languagePacksExpander?.IsExpanded == true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 8,
                Children = { languagePackActions, _languagePackWarningText, languageGuideBox }
            }
        };
        var languageCard = BuildSectionCard(
            I18n.Get("settings.general"), appearanceRow, startupRow, _languagePacksExpander);

        // 1. Quick Unlock & Security Card
        _pinStatusLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary };
        _setPinBtn = UiControls.ActionButton(I18n.Get("security.set_change_quick_pin"), UiIcons.Key);
        _setPinBtn.Click += async (_, _) =>
        {
            if (!_controller.IsUnlocked)
            {
                ShowTransientFooterNotice(I18n.Get("security.unlock_vault_before_setting_quick_pin"), isError: true);
                return;
            }
            var dlg = new SetPinDialog(_controller.UnlockedAccountCount);
            _activeSensitiveDialog = dlg;
            try
            {
                bool ok = await dlg.ShowDialog<bool>(this);
                if (ok && !string.IsNullOrEmpty(dlg.ConfiguredPin))
                {
                    _controller.EnrollQuickPin(dlg.ConfiguredPin!);
                    RefreshSettingsControls();
                }
            }
            finally
            {
                _activeSensitiveDialog = null;
            }
        };

        _clearPinBtn = UiControls.ActionButton(I18n.Get("security.clear_pin"), danger: true);
        _clearPinBtn.Click += (_, _) =>
        {
            _controller.ClearQuickPin();
            ShowTransientFooterNotice(I18n.Get("security.cleared_local_quick_pin"));
            RefreshSettingsControls();
        };

        _autoLockCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 35 };
        _autoLockCombo.Items.Add(I18n.Get("security.auto_lock.after_1_minute_of_inactivity"));
        _autoLockCombo.Items.Add(I18n.Get("security.auto_lock.after_5_minutes_of_inactivity"));
        _autoLockCombo.Items.Add(I18n.Get("security.auto_lock.after_15_minutes_inactivity_recommended"));
        _autoLockCombo.Items.Add(I18n.Get("security.auto_lock.after_30_minutes_of_inactivity"));
        _autoLockCombo.Items.Add(I18n.Get("security.auto_lock.after_60_minutes_of_inactivity"));
        _autoLockCombo.Items.Add(I18n.Get("security.auto_lock.only_on_system_lock_or_sleep"));
        _autoLockCombo.Items.Add(I18n.Get("security.auto_lock.never"));
        _autoLockCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent || _autoLockCombo.SelectedIndex < 0) return;
            int minutes = _autoLockCombo.SelectedIndex switch
            {
                0 => 1,
                1 => 5,
                2 => 15,
                3 => 30,
                4 => 60,
                5 => 0,
                6 => Preferences.AutoLockNever,
                _ => 0
            };
            try
            {
                if (!_controller.SetAutoLockPolicy(minutes)) return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RefreshSettingsControls();
                ShowTransientFooterNotice(I18n.Get("settings.could_not_save_auto_lock_policy"), isError: true);
                return;
            }
            string label = _autoLockCombo.SelectedItem?.ToString() ?? string.Empty;
            ShowTransientFooterNotice(I18n.Format("settings.applied_auto_lock_policy_set", label));
        };

        _autoSyncCombo = UiControls.Accessible(
            new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 35 },
            I18n.Get("a11y.background_auto_sync"));
        _autoSyncCombo.Items.Add(I18n.Get("security.off_manual_sync_only"));
        _autoSyncCombo.Items.Add(I18n.Get("security.every_15_minutes"));
        _autoSyncCombo.Items.Add(I18n.Get("security.every_30_minutes"));
        _autoSyncCombo.Items.Add(I18n.Get("security.every_60_minutes"));
        _autoSyncCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent || !_controller.IsProActive || _autoSyncCombo.SelectedIndex < 0) return;
            int minutes = _autoSyncCombo.SelectedIndex switch
            {
                0 => 0,
                1 => 15,
                2 => 30,
                _ => 60
            };
            if (minutes == _controller.Preferences.AutoSyncMinutes) return;
            _controller.Preferences.AutoSyncMinutes = minutes;
            _controller.Preferences.Save();
            string label = _autoSyncCombo.SelectedItem?.ToString() ?? string.Empty;
            ShowTransientFooterNotice(I18n.Format("settings.applied_background_auto_sync_set", label));
        };

        _clipboardTtlInput = UiControls.Accessible(
            new NumericUpDown { Minimum = 5, Maximum = 300, Increment = 5, HorizontalAlignment = HorizontalAlignment.Stretch, FormatString = "0" },
            I18n.Get("a11y.clipboard_clear_after_seconds"));
        _clipboardTtlInput.ValueChanged += (_, e) =>
        {
            if (_suppressThemeSelectionEvent || !e.NewValue.HasValue) return;
            int val = Math.Clamp((int)Math.Round(e.NewValue.Value), 5, 300);
            if (val == _controller.Preferences.ClipboardClearSeconds) return;
            _controller.Preferences.ClipboardClearSeconds = val;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(I18n.Format("settings.applied_clipboard_auto_clear_set_s", val));
        };
        _clipboardTtlInput.LostFocus += (_, _) =>
        {
            if (!_clipboardTtlInput.Value.HasValue)
            {
                _suppressThemeSelectionEvent = true;
                try { _clipboardTtlInput.Value = _controller.Preferences.ClipboardClearSeconds; }
                finally { _suppressThemeSelectionEvent = false; }
            }
        };

        _settingsAccountsListPanel = new StackPanel { Spacing = 8 };
        _addAccountBtn = UiControls.ActionButton(I18n.Get("accounts.add_parallel_account"), UiIcons.Plus, padding: new Thickness(12, 5));
        _addAccountBtn.Click += async (_, _) => await OpenAccountLoginFormAsync(targetAccountId: null, createNewAccount: true);
        _connectFirstAccountBtn = UiControls.ActionButton(
            I18n.Get("pro.connect_account"), UiIcons.Key, padding: new Thickness(12, 5));
        _connectFirstAccountBtn.Click += async (_, _) => await OpenAccountLoginFormAsync(createNewAccount: true);

        var accountsHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        accountsHeader.Children.Add(new TextBlock
        {
            Text = I18n.Get("settings.accounts"),
            FontSize = 15,
            FontWeight = FontWeight.Bold,
            Foreground = UiPalette.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center
        });
        var accountButtons = new Grid { Children = { _addAccountBtn, _connectFirstAccountBtn } };
        Grid.SetColumn(accountButtons, 2);
        accountsHeader.Children.Add(accountButtons);

        var lockGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("security.auto_lock_policy")), _autoLockCombo } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("security.auto_lock.clear_clipboard_after_seconds")), _clipboardTtlInput } }
            }
        };
        Grid.SetColumn(lockGrid.Children[1], 2);

        static Grid BuildSettingActionRow(TextBlock statusLabel, params Control[] actionButtons)
        {
            statusLabel.TextWrapping = TextWrapping.Wrap;
            statusLabel.VerticalAlignment = VerticalAlignment.Center;

            var btnWrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            foreach (var btn in actionButtons)
            {
                btn.Margin = new Thickness(0, 2, 8, 2);
                btnWrap.Children.Add(btn);
            }

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,14,Auto")
            };
            Grid.SetColumn(statusLabel, 0);
            Grid.SetColumn(btnWrap, 2);
            row.Children.Add(statusLabel);
            row.Children.Add(btnWrap);
            return row;
        }

        var backgroundSync = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                UiControls.SectionLabel(I18n.Get("pro.background_auto_sync_pro")),
                _autoSyncCombo,
                new TextBlock
                {
                    Text = I18n.Get("settings.applies_to_all_unlocked_accounts"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = UiPalette.InkMuted
                }
            }
        };
        var accountsCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children = { accountsHeader, _settingsAccountsListPanel, backgroundSync }
        });
        var securityCard = BuildSectionCard(
            I18n.Get("settings.security_and_unlock"),
            BuildSettingActionRow(_pinStatusLabel, _setPinBtn, _clearPinBtn),
            lockGrid);

        // 3. Auto-Type & Server Card
        _tabDelayInput = UiControls.Accessible(
            new NumericUpDown { Minimum = 50, Maximum = 3000, Increment = 20, Width = 150, HorizontalAlignment = HorizontalAlignment.Left, FormatString = "0" },
            I18n.Get("a11y.tab_delay"));
        _tabDelayInput.ValueChanged += (_, e) =>
        {
            if (_suppressThemeSelectionEvent || !e.NewValue.HasValue) return;
            int val = Math.Clamp((int)Math.Round(e.NewValue.Value), 50, 3000);
            if (val == _controller.Preferences.Delay) return;
            _controller.Preferences.Delay = val;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(I18n.Format("settings.applied_delay_after_tab_set_ms", val));
        };
        _tabDelayInput.LostFocus += (_, _) =>
        {
            if (!_tabDelayInput.Value.HasValue)
            {
                _suppressThemeSelectionEvent = true;
                try { _tabDelayInput.Value = _controller.Preferences.Delay; }
                finally { _suppressThemeSelectionEvent = false; }
            }
        };

        _charIntervalInput = UiControls.Accessible(
            new NumericUpDown { Minimum = 0, Maximum = 50, Increment = 1, Width = 150, HorizontalAlignment = HorizontalAlignment.Left, FormatString = "0" },
            I18n.Get("a11y.key_interval"));
        _charIntervalInput.ValueChanged += (_, e) =>
        {
            if (_suppressThemeSelectionEvent || !e.NewValue.HasValue) return;
            int val = Math.Clamp((int)Math.Round(e.NewValue.Value), 0, 50);
            if (val == _controller.Preferences.KeyPressIntervalMs) return;
            _controller.Preferences.KeyPressIntervalMs = val;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(I18n.Format("settings.applied_per_character_interval_set_ms", val));
        };
        _charIntervalInput.LostFocus += (_, _) =>
        {
            if (!_charIntervalInput.Value.HasValue)
            {
                _suppressThemeSelectionEvent = true;
                try { _charIntervalInput.Value = _controller.Preferences.KeyPressIntervalMs; }
                finally { _suppressThemeSelectionEvent = false; }
            }
        };

        _defaultSequenceBox = UiControls.Accessible(new TextBox
        {
            Watermark = AutoTypeSequence.DefaultSequence,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.default_fill_sequence"));
        _defaultSequenceBox.Classes.Add("clearButton");
        _hideQuickAccessOnBlurCheck = UiControls.Accessible(new ToggleSwitch(), I18n.Get("a11y.hide_panel_on_blur"));
        _hideQuickAccessOnBlurCheck.IsCheckedChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent) return;
            _controller.Preferences.HideQuickAccessOnBlur = _hideQuickAccessOnBlurCheck.IsChecked == true;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(_controller.Preferences.HideQuickAccessOnBlur
                ? I18n.Get("settings.enabled_quick_access_auto_hides_when_unfocused")
                : I18n.Get("settings.auto_type.hide_on_blur_disabled"));
        };
        _defaultFillPresetCombo = UiControls.CreateFillPresetCombo();
        _defaultFillPresetCombo.Height = 36;
        _defaultFillPresetCombo.HorizontalAlignment = HorizontalAlignment.Stretch;
        _defaultFillPresetCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent || _defaultFillPresetCombo.SelectedValue is not FillPreset preset) return;
            var previous = _controller.Preferences.EffectiveDefaultFillPreset;
            if (preset == previous) return;

            try
            {
                _controller.SaveDefaultFillPreset(preset);
                ShowTransientFooterNotice(I18n.Get("settings.auto_type.default_fill_mode_saved"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _defaultFillPresetCombo.SelectedValue = previous;
                ShowTransientFooterNotice(I18n.Get("settings.auto_type.default_fill_mode_save_failed"),
                    isError: true);
            }
        };
        _copyTotpAfterFillCheck = UiControls.Accessible(new ToggleSwitch(), I18n.Get("a11y.copy_totp_after_fill"));
        _copyTotpAfterFillCheck.IsCheckedChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent) return;
            if (!_controller.IsProActive) return;
            _controller.Preferences.CopyTotpAfterAutofill = _copyTotpAfterFillCheck.IsChecked == true;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(_controller.Preferences.CopyTotpAfterAutofill
                ? I18n.Get("settings.auto_type.copy_totp_enabled")
                : I18n.Get("settings.disabled_do_not_copy_2fa_totp_code_after"));
        };
        _mirrorUrlBox = UiControls.Accessible(new TextBox
        {
            Watermark = I18n.Get("cli.e_g_https_proxy_example_com_leave_blank"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.github_mirror"));
        _mirrorUrlBox.Classes.Add("clearButton");

        var elevateSelfBtn = UiControls.ActionButton(
            StartupAndElevationService.IsRunningAsAdministrator
                ? I18n.Get("permissions.restart_as_standard_user")
                : I18n.Get("security.restart_as_administrator_support_elevated_apps"),
            UiIcons.Shield);
        elevateSelfBtn.IsVisible = StartupAndElevationService.IsSupported;
        elevateSelfBtn.Click += async (_, _) =>
        {
            if (BlockExitForUnsavedEdits()) return;
            if (StartupAndElevationService.IsRunningAsAdministrator)
            {
                bool prevAlwaysAdmin = _controller.Preferences.AlwaysRunAsAdmin;
                _controller.Preferences.AlwaysRunAsAdmin = false;
                _controller.Preferences.Save();
                await Task.Run(() => StartupAndElevationService.SyncAutoStartRegistration(preferElevated: false));

                if (StartupAndElevationService.TryRestartAsStandardUser(out var err))
                {
                    await _controller.PrepareForExitAsync();
                    RequestRealExit();
                    _controller.Dispose();
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                        desktop.Shutdown();
                }
                else
                {
                    _controller.Preferences.AlwaysRunAsAdmin = prevAlwaysAdmin;
                    _controller.Preferences.Save();
                    await Task.Run(() => StartupAndElevationService.SyncAutoStartRegistration(preferElevated: prevAlwaysAdmin));
                    ShowTransientFooterNotice(
                        err ?? I18n.Get("permissions.could_not_restart_as_standard_user_run_from"),
                        isError: true);
                }
            }
            else
            {
                bool prevAlwaysAdmin = _controller.Preferences.AlwaysRunAsAdmin;
                _controller.Preferences.AlwaysRunAsAdmin = true;
                _controller.Preferences.Save();

                if (StartupAndElevationService.TryRestartElevated(out var err, out bool cancelled))
                {
                    await _controller.PrepareForExitAsync();
                    RequestRealExit();
                    _controller.Dispose();
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                        desktop.Shutdown();
                }
                else
                {
                    _controller.Preferences.AlwaysRunAsAdmin = prevAlwaysAdmin;
                    _controller.Preferences.Save();
                    ShowTransientFooterNotice(
                        cancelled
                            ? I18n.Get("permissions.administrator_prompt_canceled")
                            : (err ?? I18n.Get("permissions.elevated_restart_unavailable")),
                        isError: true);
                }
            }
        };

        bool supportsMacAccessibility = _controller.Platform.CheckAccessibilityTrust != null;
        _macAccessibilitySettingsBtn = UiControls.ActionButton(
            I18n.Get("macos.grant_macos_accessibility_permission"), UiIcons.Shield);
        _macAccessibilitySettingsBtn.IsVisible = false;
        ToolTip.SetTip(_macAccessibilitySettingsBtn, I18n.Get("macos.open_accessibility_hint"));
        _macAccessibilitySettingsBtn.Click += (_, _) => RequestMacAccessibility();
        _macAccessibilityStatus = new TextBlock
        {
            Text = I18n.Get("macos.macos_accessibility_permission_granted"),
            Foreground = UiPalette.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };
        ToolTip.SetTip(_macAccessibilityStatus, I18n.Get("macos.accessibility_granted_hint"));

        var copyDiagBtn = UiControls.ActionButton(I18n.Get("security.copy_redacted_diagnostics"), UiIcons.Copy);
        copyDiagBtn.Click += async (_, _) =>
        {
            if (Clipboard != null)
            {
                await Clipboard.SetTextAsync(_controller.BuildRedactedDiagnosticReport());
                ShowTransientFooterNotice(I18n.Get("security.diagnostics_copied"));
            }
        };

        _resetAppBtn = UiControls.ActionButton(I18n.Get("settings.reset_app"), danger: true);
        _resetAppBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _resetAppBtn.Margin = new Thickness(0, 4, 0, 0);
        _resetAppBtn.Click += async (_, _) => await ConfirmResetApplicationAsync();

        var timingGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,16,*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("settings.auto_type.delay_after_tab_key_ms")), _tabDelayInput } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("settings.auto_type.per_character_interval_ms")), _charIntervalInput } }
            }
        };
        Grid.SetColumn((Control)timingGrid.Children[1], 2);

        elevateSelfBtn.Margin = new Thickness(0, 0, 8, 6);
        _macAccessibilitySettingsBtn.Margin = new Thickness(0, 0, 8, 6);
        var permissionActions = new WrapPanel { Children = { elevateSelfBtn, _macAccessibilitySettingsBtn, _macAccessibilityStatus } };
        permissionActions.IsVisible = elevateSelfBtn.IsVisible || supportsMacAccessibility;

        var openDataFolderBtn = UiControls.ActionButton(I18n.Get("settings.open_data_folder"));
        openDataFolderBtn.Click += (_, _) => OpenLocalFolder(Preferences.DataDirectory);
        ToolTip.SetTip(openDataFolderBtn, Preferences.DataDirectory);
        openDataFolderBtn.Margin = new Thickness(0, 0, 8, 6);
        copyDiagBtn.Margin = new Thickness(0, 0, 8, 6);
        var maintenanceActions = new WrapPanel { Children = { openDataFolderBtn, copyDiagBtn } };

        void CommitMirrorUrl()
        {
            string current = _controller.Preferences.GitHubMirror ?? string.Empty;
            string norm;
            try
            {
                norm = CoreManager.NormalizeMirror(_mirrorUrlBox.Text);
            }
            catch (CoreException ex)
            {
                _mirrorUrlBox.Text = current;
                ShowTransientFooterNotice(ex.Message, isError: true);
                return;
            }

            if (string.Equals(norm, current, StringComparison.Ordinal))
            {
                _mirrorUrlBox.Text = norm;
                return;
            }

            _controller.Preferences.GitHubMirror = norm;
            _controller.Preferences.Save();
            RefreshGitHubMirrorDisplays();
            ShowTransientFooterNotice(string.IsNullOrEmpty(norm)
                ? I18n.Get("cli.configured_for_direct_github_connection")
                : I18n.Format("updates.saved_global_mirror_prefix", norm));
        }
        _mirrorUrlBox.LostFocus += (_, _) => CommitMirrorUrl();
        _mirrorUrlBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitMirrorUrl();
                e.Handled = true;
            }
        };

        var resetDefaultSeqBtn = UiControls.ActionButton(I18n.Get("settings.restore_default"));
        void CommitDefaultSequence(string? rawSeq, bool forceNotify = false)
        {
            if (!_controller.IsProActive)
            {
                if (forceNotify)
                    ShowTransientFooterNotice(AppEdition.ProRequired);
                return;
            }
            string current = _controller.Preferences.GetEffectiveDefaultAutoTypeSequence();
            string candidate = string.IsNullOrWhiteSpace(rawSeq)
                ? AutoTypeSequence.DefaultSequence
                : rawSeq.Trim();
            if (!forceNotify && string.Equals(candidate, current, StringComparison.Ordinal))
            {
                _defaultSequenceBox.Text = current;
                return;
            }
            if (!AutoTypeSequence.TryValidateTemplate(candidate, out var seqErr))
            {
                _defaultSequenceBox.Text = current;
                ShowTransientFooterNotice(seqErr ?? I18n.Get("settings.auto_type.invalid_auto_type_sequence"), isError: true);
                return;
            }
            _controller.Preferences.DefaultAutoTypeSequence = candidate;
            _controller.Preferences.Save();
            _defaultSequenceBox.Text = candidate;
            ShowTransientFooterNotice(I18n.Format("settings.applied_global_default_sequence_updated", candidate));
        }
        resetDefaultSeqBtn.Click += (_, _) => CommitDefaultSequence(AutoTypeSequence.DefaultSequence, forceNotify: true);
        _defaultSequenceBox.LostFocus += (_, _) => CommitDefaultSequence(_defaultSequenceBox.Text);
        _defaultSequenceBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitDefaultSequence(_defaultSequenceBox.Text);
                e.Handled = true;
            }
        };

        var defaultSeqRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(_defaultSequenceBox, 0);
        Grid.SetColumn(resetDefaultSeqBtn, 2);
        defaultSeqRow.Children.Add(_defaultSequenceBox);
        defaultSeqRow.Children.Add(resetDefaultSeqBtn);

        var advancedAutoType = new Expander
        {
            Header = I18n.Get("settings.typing_timing_and_default_sequence"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    timingGrid,
                    new StackPanel
                    {
                        Children =
                        {
                            UiControls.SectionLabel(I18n.Get("pro.global_default_keystroke_sequence_pro_used_when_rule")),
                            defaultSeqRow
                        }
                    }
                }
            }
        };
        var behaviorCard = BuildSectionCard(
                I18n.Get("settings.auto_type"),
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        UiControls.SectionLabel(I18n.Get("settings.auto_type.default_fill_mode")),
                        _defaultFillPresetCombo,
                        new TextBlock
                        {
                            Text = I18n.Get("settings.auto_type.default_fill_mode_description"),
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                UiControls.SettingToggleRow(
                    I18n.Get("settings.auto_hide_quick_access_on_blur"),
                    I18n.Get("settings.auto_type.hide_on_blur_description"),
                    _hideQuickAccessOnBlurCheck),
                UiControls.SettingToggleRow(
                    I18n.Get("pro.copy_totp_after_autofill_pro"),
                    I18n.Get("settings.auto_type.copy_totp_description"),
                    _copyTotpAfterFillCheck),
                permissionActions,
                advancedAutoType);
        var maintenanceCard = BuildSectionCard(
                I18n.Get("settings.network_and_maintenance"),
                new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        UiControls.SectionLabel(I18n.Get("settings.github_mirror_prefix")),
                        _mirrorUrlBox,
                        new TextBlock
                        {
                            Text = I18n.Get("settings.mirror_description"),
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                maintenanceActions,
                new Border { Height = 1, Background = UiPalette.BorderSubtle },
                _resetAppBtn);

        viewer.Content = new StackPanel
        {
            MaxWidth = 840,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(28, 22, 28, 28),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = I18n.Get("navigation.settings"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                languageCard,
                accountsCard,
                securityCard,
                behaviorCard,
                maintenanceCard
            }
        };
    }

    private static Border BuildSectionCard(string title, params Control[] controls)
    {
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary });
        content.Children.AddRange(controls);
        return UiControls.Card(content);
    }

    private void RefreshSettingsControls()
    {
        // The page itself is built on demand; nothing to refresh until it exists.
        if (_settingsPage == null) return;

        var p = _controller.Preferences;
        _languagePackWarningText.Text = _controller.LanguagePackWarning;
        _languagePackWarningText.IsVisible = _languagePackWarningText.Text != null;

        // Populate Language Selector
        var options = I18n.GetSupportedOptions();
        _suppressLanguageSelectionEvent = true;
        try
        {
            _languageCombo.ItemsSource = options;
            string wantedCode = I18n.NormalizeCode(p.Language);
            int langIdx = 0;
            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].Code, wantedCode, StringComparison.OrdinalIgnoreCase))
                {
                    langIdx = i;
                    break;
                }
            }
            _languageCombo.SelectedIndex = langIdx;
        }
        finally
        {
            _suppressLanguageSelectionEvent = false;
        }

        bool signedIn = _controller.AccountStatus == VaultStatus.SignedIn;
        RefreshSettingsAccountsList();
        _connectFirstAccountBtn.IsVisible = !_controller.IsProActive && _controller.AccountProfiles.Count == 0;
        _addAccountBtn.IsVisible = !_connectFirstAccountBtn.IsVisible;
        _connectFirstAccountBtn.IsEnabled = _addAccountBtn.IsEnabled = !_controller.IsBusy && !_controller.IsInitializing;

        bool hasPin = _controller.QuickUnlock.HasPinConfigured;
        int enrolledCount = _controller.QuickUnlock.EnrolledAccountCount;
        if (!signedIn)
        {
            _pinStatusLabel.Text = I18n.Get("settings.quick_pin_auto_lock_sign_enable");
        }
        else if (hasPin)
        {
            _pinStatusLabel.Text = _controller.HasMultipleAccounts
                ? I18n.Format("accounts.quick_pin_enabled_vault_s_bound_parallel_unlock", enrolledCount)
                : I18n.Get("security.quick_pin_enabled");
        }
        else
        {
            _pinStatusLabel.Text = _controller.HasMultipleAccounts
                ? I18n.Get("accounts.quick_pin_not_set_unlock_each_vault_its")
                : I18n.Get("settings.quick_pin_not_set_master_password_required_unlock");
        }
        _setPinBtn.IsEnabled = signedIn && _controller.IsUnlocked;
        _clearPinBtn.IsVisible = signedIn && hasPin;
        _autoLockCombo.IsEnabled = signedIn;

        _suppressThemeSelectionEvent = true;
        try
        {
            _autoLockCombo.SelectedIndex = p.AutoLockMinutes switch
            {
                Preferences.AutoLockNever => 6,
                0 => 5,
                <= 1 => 0,
                <= 5 => 1,
                <= 15 => 2,
                <= 30 => 3,
                _ => 4
            };

            _autoSyncCombo.IsEnabled = _controller.IsProActive;
            _autoSyncCombo.SelectedIndex = (_controller.IsProActive ? p.AutoSyncMinutes : 0) switch
            {
                0 => 0,
                <= 15 => 1,
                <= 30 => 2,
                _ => 3
            };

            _themeCombo.SelectedIndex = p.ThemeMode switch
            {
                "light" => 1,
                "dark" => 2,
                _ => 0
            };
            _autoStartCheck.IsChecked = StartupAndElevationService.IsAutoStartEnabled();
            _hideQuickAccessOnBlurCheck.IsChecked = p.HideQuickAccessOnBlur;
            _defaultFillPresetCombo.SelectedValue = p.EffectiveDefaultFillPreset;
            _copyTotpAfterFillCheck.IsEnabled = _controller.IsProActive;
            _copyTotpAfterFillCheck.IsChecked = _controller.IsProActive && p.CopyTotpAfterAutofill;
            // Lives on the Core page, which is built on demand too.
            if (_privateCliPipeCheck != null) _privateCliPipeCheck.IsChecked = p.UsePrivateCliPipe;
            _clipboardTtlInput.Value = p.ClipboardClearSeconds;
            _tabDelayInput.Value = p.Delay;
            _charIntervalInput.Value = p.KeyPressIntervalMs;
        }
        finally
        {
            _suppressThemeSelectionEvent = false;
        }

        _defaultSequenceBox.IsReadOnly = !_controller.IsProActive;
        _defaultSequenceBox.Text = _controller.Edition.DefaultSequence(p);
        _mirrorUrlBox.Text = p.GitHubMirror;
        _resetAppBtn.IsEnabled = !_controller.IsBusy;
        RefreshGitHubMirrorDisplays();
    }

    private void RefreshSettingsAccountsList()
    {
        if (_settingsAccountsListPanel == null) return;
        _settingsAccountsListPanel.Children.Clear();

        if (_controller.AccountProfiles.Count == 0)
        {
            _settingsAccountsListPanel.Children.Add(new Border
            {
                Background = UiPalette.SubtleSurfaceBg,
                BorderBrush = UiPalette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(14, 12),
                Child = new TextBlock
                {
                    Text = I18n.Get("pro.connect_bitwarden_or_vaultwarden_account_get_started"),
                    FontSize = 12.5,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                }
            });
            return;
        }

        bool canManage = !_controller.IsBusy && !_controller.IsInitializing;
        foreach (var profile in _controller.AccountProfiles)
        {
            var session = _controller.FindAccount(profile.Id);
            bool isSignedIn = session?.Status == VaultStatus.SignedIn;
            bool hasSavedCreds = session?.SavedCredentials.HasSavedCredentials == true;
            var loadedCred = hasSavedCreds ? session?.SavedCredentials.TryLoad() : null;

            var titleRow = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var aliasTag = UiControls.SemiTag(profile.GetDisplayLabel(), profile.BadgeColor, 11.5);
            aliasTag.Margin = new Thickness(0, 0, 6, 2);
            titleRow.Children.Add(aliasTag);

            void AddTag(string text, string color)
            {
                var tag = UiControls.SemiTag(text, color, 11);
                tag.Margin = new Thickness(0, 0, 6, 2);
                titleRow.Children.Add(tag);
            }

            if (session == null)
                AddTag(AccountInactiveLabel(), "Grey");
            else
            {
                if (!_controller.IsProActive)
                    AddTag(AccountInUseLabel(), "Blue");
                if (session.IsUnlocked)
                    AddTag(I18n.Format("accounts.unlocked", session.Entries.Count), "Green");
                else if (isSignedIn)
                    AddTag(I18n.Get("accounts.status.locked"), "Amber");
                else
                    AddTag(I18n.Get("accounts.signed_out"), "Grey");
            }

            string detailLine = loadedCred != null
                ? $"{profile.Server}  ·  {loadedCred.DisplayIdentity}"
                : profile.Server;

            var infoCol = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    titleRow,
                    new TextBlock
                    {
                        Text = detailLine,
                        FontSize = 12,
                        Foreground = UiPalette.InkMuted,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            };
            if (!string.IsNullOrWhiteSpace(session?.LastError))
            {
                infoCol.Children.Add(new TextBlock
                {
                    Text = session.LastError,
                    FontSize = 11.5,
                    Foreground = UiPalette.DangerText,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var actionsWrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            void AddAct(Button b)
            {
                b.Margin = new Thickness(0, 2, 6, 2);
                actionsWrap.Children.Add(b);
            }

            if (session != null && !isSignedIn)
            {
                var connectBtn = UiControls.ActionButton(I18n.Get("accounts.connect"), UiIcons.Key, primary: !_controller.HasMultipleAccounts, padding: new Thickness(10, 4));
                connectBtn.IsEnabled = !session.IsBusy;
                connectBtn.Click += async (_, _) => await OpenAccountLoginFormAsync(session.Id, createNewAccount: false);
                AddAct(connectBtn);
            }
            else if (session != null && !session.IsUnlocked)
            {
                var unlockBtn = UiControls.ActionButton(I18n.Get("accounts.unlock"), UiIcons.Unlock, primary: true, padding: new Thickness(10, 4));
                unlockBtn.IsEnabled = !session.IsBusy;
                unlockBtn.Click += async (_, _) => await OpenUnlockDialogAsync(session.Id);
                AddAct(unlockBtn);
            }
            else if (session != null)
            {
                var syncBtn = UiControls.ActionButton(I18n.Get("vault.sync"), UiIcons.Refresh, padding: new Thickness(10, 4));
                syncBtn.IsEnabled = !session.IsBusy;
                syncBtn.Click += async (_, _) => await _controller.SyncAccountAsync(session.Id);
                AddAct(syncBtn);

                var lockBtn = UiControls.ActionButton(I18n.Get("accounts.lock"), UiIcons.Lock, padding: new Thickness(10, 4));
                lockBtn.IsEnabled = !session.IsBusy;
                lockBtn.Click += (_, _) => _controller.LockAccount(session.Id);
                AddAct(lockBtn);
            }

            if (session != null)
            {
                var editProfileBtn = UiControls.ActionButton(I18n.Get("common.edit"), UiIcons.Edit, padding: new Thickness(10, 4));
                editProfileBtn.IsEnabled = !session.IsBusy;
                editProfileBtn.Click += async (_, _) =>
                {
                    var dlg = new AccountProfileEditDialog(_controller, session);
                    _activeSensitiveDialog = dlg;
                    try
                    {
                        if (await dlg.ShowDialog<bool>(this))
                        {
                            ShowTransientFooterNotice(I18n.Format("accounts.updated_vault_profile", session.DisplayLabel));
                            RefreshSettingsControls();
                        }
                    }
                    finally
                    {
                        if (ReferenceEquals(_activeSensitiveDialog, dlg))
                            _activeSensitiveDialog = null;
                    }
                };
                AddAct(editProfileBtn);
            }

            if (session == null || isSignedIn || hasSavedCreds)
            {
                var signOutBtn = UiControls.ActionButton(I18n.Get("settings.sign_out"), danger: true, padding: new Thickness(10, 4));
                signOutBtn.IsEnabled = canManage;
                signOutBtn.Click += async (_, _) => await ConfirmLogoutAsync(profile);
                AddAct(signOutBtn);
            }

            var removeBtn = UiControls.ActionButton(I18n.Get("vault.remove"), danger: true, padding: new Thickness(10, 4));
            removeBtn.IsEnabled = canManage;
            removeBtn.Click += async (_, _) => await ConfirmRemoveAccountAsync(profile);
            AddAct(removeBtn);

            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,Auto") };
            Grid.SetColumn(infoCol, 0);
            Grid.SetColumn(actionsWrap, 2);
            rowGrid.Children.Add(infoCol);
            rowGrid.Children.Add(actionsWrap);

            _settingsAccountsListPanel.Children.Add(new Border
            {
                Background = UiPalette.SubtleSurfaceBg,
                BorderBrush = UiPalette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 10),
                Child = rowGrid
            });
        }
    }

    private static string AccountInUseLabel() => I18n.Get("pro.in_use");

    private static string AccountInactiveLabel() => I18n.Get("pro.inactive");

    private async Task ConfirmLogoutAsync(AccountProfile profile)
    {
        var cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        var confirmBtn = UiControls.ActionButton(I18n.Get("settings.sign_out"), danger: true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, confirmBtn }
        };

        var dlg = new Window
        {
            Title = I18n.Get("settings.confirm_sign_out"),
            Icon = UiPalette.CreateBrandWindowIcon(),
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = UiPalette.CanvasBg
        };

        bool multipleProfiles = _controller.AccountProfiles.Count > 1;
        string desc = multipleProfiles
            ? I18n.Format(
                "accounts.signing_out_clears_its_local_vault_cache_saved",
                profile.GetDisplayLabel())
            : I18n.Get("settings.signing_out_logs_out_bitwarden_session_clears_local");

        var body = UiControls.Card(new TextBlock
        {
            Text = desc,
            FontSize = 13,
            Foreground = UiPalette.InkSecondary,
            TextWrapping = TextWrapping.Wrap
        });

        dlg.Content = UiControls.WrapImmersiveDialogChrome(
            dlg,
            multipleProfiles
                ? I18n.Format("accounts.sign_out_of", profile.GetDisplayLabel())
                : I18n.Get("settings.sign_out_of_bitwarden"),
            subtitle: null,
            body: body,
            footer: footer,
            onClose: () => dlg.Close(false));

        cancelBtn.Click += (_, _) => dlg.Close(false);
        confirmBtn.Click += (_, _) => dlg.Close(true);
        dlg.KeyDown += (_, e) => { if (e.Key == Key.Escape) { dlg.Close(false); e.Handled = true; } };

        bool confirmed;
        _activeSensitiveDialog = dlg;
        try
        {
            confirmed = await dlg.ShowDialog<bool>(this);
        }
        finally
        {
            if (ReferenceEquals(_activeSensitiveDialog, dlg))
                _activeSensitiveDialog = null;
        }

        if (confirmed)
        {
            await _controller.LogoutAccountAsync(profile.Id);
            RefreshSettingsControls();
        }
    }

    private async Task ConfirmRemoveAccountAsync(AccountProfile profile)
    {
        var cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        var confirmBtn = UiControls.ActionButton(I18n.Get("accounts.confirm_remove_vault"), danger: true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, confirmBtn }
        };

        var dlg = new Window
        {
            Title = I18n.Get("accounts.remove_vault"),
            Icon = UiPalette.CreateBrandWindowIcon(),
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = UiPalette.CanvasBg
        };

        var body = UiControls.Card(new TextBlock
        {
            Text = I18n.Format(
                "accounts.remove_vault_signs_out_account_deletes_its_isolated",
                profile.GetDisplayLabel(),
                profile.Server),
            FontSize = 13,
            Foreground = UiPalette.InkSecondary,
            TextWrapping = TextWrapping.Wrap
        });

        dlg.Content = UiControls.WrapImmersiveDialogChrome(
            dlg,
            I18n.Format("accounts.remove", profile.GetDisplayLabel()),
            subtitle: null,
            body: body,
            footer: footer,
            onClose: () => dlg.Close(false));

        cancelBtn.Click += (_, _) => dlg.Close(false);
        confirmBtn.Click += (_, _) => dlg.Close(true);
        dlg.KeyDown += (_, e) => { if (e.Key == Key.Escape) { dlg.Close(false); e.Handled = true; } };

        bool confirmed;
        _activeSensitiveDialog = dlg;
        try
        {
            confirmed = await dlg.ShowDialog<bool>(this);
        }
        finally
        {
            if (ReferenceEquals(_activeSensitiveDialog, dlg))
                _activeSensitiveDialog = null;
        }

        if (confirmed)
        {
            await _controller.RemoveAccountAsync(profile.Id);
            RefreshSettingsControls();
        }
    }

    private async Task ConfirmResetApplicationAsync()
    {
        var deleteCoreCheck = new CheckBox
        {
            Content = I18n.Get("settings.also_delete_downloaded_bitwarden_cli_cores_core"),
            IsChecked = false,
            FontSize = 12.5
        };

        var cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        var confirmBtn = UiControls.ActionButton(I18n.Get("settings.reset_app"), danger: true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, confirmBtn }
        };

        var dlg = new Window
        {
            Title = I18n.Get("settings.confirm_app_reset"),
            Icon = UiPalette.CreateBrandWindowIcon(),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = UiPalette.CanvasBg
        };

        var body = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = I18n.Get("settings.resetting_app_signs_out_bitwarden_account_wipes_local"),
                    FontSize = 13,
                    Foreground = UiPalette.InkSecondary,
                    TextWrapping = TextWrapping.Wrap
                },
                deleteCoreCheck
            }
        });

        dlg.Content = UiControls.WrapImmersiveDialogChrome(
            dlg,
            I18n.Get("settings.reset_wardtype_to_defaults"),
            subtitle: null,
            body: body,
            footer: footer,
            onClose: () => dlg.Close(false));

        cancelBtn.Click += (_, _) => dlg.Close(false);
        confirmBtn.Click += (_, _) => dlg.Close(true);
        dlg.KeyDown += (_, e) => { if (e.Key == Key.Escape) { dlg.Close(false); e.Handled = true; } };

        bool confirmed;
        _activeSensitiveDialog = dlg;
        try
        {
            confirmed = await dlg.ShowDialog<bool>(this);
        }
        finally
        {
            if (ReferenceEquals(_activeSensitiveDialog, dlg))
                _activeSensitiveDialog = null;
        }

        if (confirmed)
        {
            bool deleteCores = deleteCoreCheck.IsChecked == true;
            await _controller.ResetApplicationAsync(deleteCores);
            SyncQuickThemeRadios();
            RefreshCoreLists();
            RefreshShortcutsPage();
            RefreshSettingsControls();
            RefreshAboutPage();
        }
    }

    private Border BuildGitHubMirrorChannelStrip(out TextBlock statusText)
    {
        statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };

        var configBtn = UiControls.ActionButton(
            I18n.Get("cli.open_mirror_settings"),
            padding: new Thickness(10, 5));
        configBtn.Click += (_, _) =>
        {
            SwitchPage(3);
            Dispatcher.UIThread.Post(() =>
            {
                _mirrorUrlBox.Focus();
                _mirrorUrlBox.BringIntoView();
            });
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,Auto")
        };
        Grid.SetColumn(statusText, 0);
        Grid.SetColumn(configBtn, 2);
        grid.Children.Add(statusText);
        grid.Children.Add(configBtn);

        return new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            Child = grid
        };
    }
}
