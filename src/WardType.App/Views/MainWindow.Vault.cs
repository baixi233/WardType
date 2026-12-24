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

/// <summary>Vault workspace: master list, inspector, desktop-rule binding and entry actions.</summary>
public sealed partial class MainWindow
{

    private Grid BuildVaultMasterDetailPage()
    {
        // Left Column: Search + Toolbar + Entry List
        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,8,Auto")
        };
        _vaultToolbarBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _newEntryBtn, _syncVaultBtn } };
        Grid.SetColumn(_vaultToolbarBtns, 2);
        _vaultMasterHeaderTitle = new TextBlock
        {
            Text = I18n.Get("vault.logins"),
            FontSize = 16,
            FontWeight = FontWeight.Bold,
            Foreground = UiPalette.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center
        };
        toolbar.Children.Add(_vaultMasterHeaderTitle);
        toolbar.Children.Add(_vaultToolbarBtns);

        var segmentedTrack = UiControls.WithSemiTheme(new Border
        {
            Margin = new Thickness(0, 0, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { _filterAllBtn, _filterFavBtn, _filterRulesBtn }
            }
        }, "RadioButtonGroupBorder");

        _accountFilterCombo.HorizontalAlignment = HorizontalAlignment.Left;
        _accountFilterCombo.VerticalAlignment = VerticalAlignment.Center;
        _accountFilterCombo.Margin = new Thickness(0, 0, 8, 4);

        _folderFilterCombo.HorizontalAlignment = HorizontalAlignment.Left;
        _folderFilterCombo.VerticalAlignment = VerticalAlignment.Center;
        _folderFilterCombo.Margin = new Thickness(0, 0, 0, 4);

        var filterRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { segmentedTrack, _accountFilterCombo, _folderFilterCombo }
        };

        _entriesListBox.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<LoginSummary>(BuildMasterListRow);

        var masterGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,10,Auto,8,Auto,8,*")
        };
        Grid.SetRow(toolbar, 0);
        Grid.SetRow(_vaultSearchBox, 2);
        Grid.SetRow(filterRow, 4);
        var listLayer = new Grid { Children = { _entriesListBox, _listEmptyHint } };
        Grid.SetRow(listLayer, 6);
        masterGrid.Children.Add(toolbar);
        masterGrid.Children.Add(_vaultSearchBox);
        masterGrid.Children.Add(filterRow);
        masterGrid.Children.Add(listLayer);

        var masterPane = new Border
        {
            Background = UiPalette.ListPaneBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(16, 16, 14, 12),
            Child = masterGrid
        };

        // Wire Master Events
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            RefreshVaultMasterList();
        };
        _vaultSearchBox.TextChanged += (_, _) =>
        {
            // Re-filtering a 1000+ item vault on every keystroke stalls input; coalesce bursts.
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        };
        _filterAllBtn.IsCheckedChanged += (_, _) => { if (!_suppressFilterRadioEvent && _filterAllBtn.IsChecked == true) SetFilterCategory(0); };
        _filterFavBtn.IsCheckedChanged += (_, _) => { if (!_suppressFilterRadioEvent && _filterFavBtn.IsChecked == true) SetFilterCategory(1); };
        _filterRulesBtn.IsCheckedChanged += (_, _) => { if (!_suppressFilterRadioEvent && _filterRulesBtn.IsChecked == true) SetFilterCategory(2); };
        _accountFilterCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressAccountFilterEvent) return;
            _selectedAccountFilter = (_accountFilterCombo.SelectedItem as AccountFilterItem)?.AccountId;
            _selectedFolderFilter = null;
            RefreshFolderFilterItems();
            RefreshVaultMasterList();
        };
        _folderFilterCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressFolderFilterEvent) return;
            _selectedFolderFilter = (_folderFilterCombo.SelectedItem as FolderFilterItem)?.FolderKey;
            RefreshVaultMasterList();
        };
        SetFilterCategory(0);
        RefreshAccountFilterItems();
        RefreshFolderFilterItems();
        _newEntryBtn.Click += async (_, _) => await OpenEntryEditorAsync(existing: null);
        _syncVaultBtn.Click += async (_, _) => await _controller.SyncVaultAsync();
        _entriesListBox.SelectionChanged += async (_, _) =>
        {
            if (_suppressMasterSelectionEvent) return;
            await LoadSelectedEntryIntoInspectorAsync();
        };

        var split = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("356,*")
        };
        Grid.SetColumn(masterPane, 0);
        Grid.SetColumn(_inspectorHost, 1);
        split.Children.Add(masterPane);
        split.Children.Add(_inspectorHost);
        return split;
    }

    private Control BuildMasterListRow(LoginSummary? item, INameScope _)
    {
        if (item == null) return new Panel();

        var avatar = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = UiPalette.AvatarBrushFor(item.Name),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = item.Monogram,
                Foreground = Brushes.White,
                FontWeight = FontWeight.Bold,
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        string sub = !string.IsNullOrEmpty(item.Username) ? item.Username : item.PrimaryWebsiteHost;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        titleRow.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontWeight = FontWeight.SemiBold,
            FontSize = 13.5,
            Foreground = UiPalette.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 175
        });
        if (item.Favorite)
        {
            titleRow.Children.Add(UiIcons.Create(UiIcons.Star, 12, UiPalette.AmberText));
        }

        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            Children =
            {
                titleRow,
                new TextBlock
                {
                    Text = string.IsNullOrEmpty(sub) ? I18n.Get("vault.no_username") : sub,
                    FontSize = 12,
                    Foreground = UiPalette.InkMuted,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        };

        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (_controller.HasMultipleAccounts && !string.IsNullOrEmpty(item.AccountLabel))
        {
            badges.Children.Add(UiControls.SemiTag(item.AccountLabel, item.AccountBadgeColor, 10));
        }
        if (item.DesktopRules.Count > 0)
        {
            badges.Children.Add(UiControls.SemiTag(
                I18n.Format("vault.rules", item.DesktopRules.Count),
                "Green", 10.5));
        }
        if (item.HasTotp)
        {
            badges.Children.Add(UiControls.SemiTag("2FA", "Grey", 10.5));
        }

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto"),
            Margin = new Thickness(2, 3)
        };
        Grid.SetColumn(avatar, 0);
        Grid.SetColumn(textStack, 2);
        Grid.SetColumn(badges, 4);
        row.Children.Add(avatar);
        row.Children.Add(textStack);
        row.Children.Add(badges);
        return row;
    }

    private async Task LoadSelectedEntryIntoInspectorAsync(bool countsAsActivity = true)
    {
        if (!_controller.IsUnlocked)
        {
            _inspectedDetails = null;
            _inspectorLoadError = null;
            RenderInspectorPane();
            return;
        }

        var summary = _entriesListBox.SelectedItem as LoginSummary;
        if (summary == null)
        {
            _inspectedDetails = null;
            _inspectorLoadError = null;
            RenderInspectorPane();
            return;
        }

        _inspectorPasswordVisible = false;
        _inspectorLoadError = null;
        long targetVersion = _controller.VaultDataVersion;
        var details = await _controller.LoadLoginDetailsAsync(summary.AccountId, summary.Id, countsAsActivity);
        if ((_entriesListBox.SelectedItem as LoginSummary)?.CompositeKey != summary.CompositeKey)
            return;

        if (details != null)
        {
            _inspectedDetails = details;
            _inspectorLoadError = null;
            _inspectedDataVersion = targetVersion;
            RenderInspectorPane();
        }
        else
        {
            _inspectedDetails = null;
            _inspectedDataVersion = -1;
            _inspectorLoadError = string.IsNullOrWhiteSpace(_controller.LastStatusMessage)
                ? I18n.Get("vault.failed_to_load_entry")
                : _controller.LastStatusMessage;
            RenderInspectorPane();
            if (!string.IsNullOrWhiteSpace(_controller.LastStatusMessage))
                ShowTransientFooterNotice(_controller.LastStatusMessage, isError: true);
        }
    }

    private void RenderInspectorPane()
    {
        StopQuickRuleProbe();
        _inspectorHost.Children.Clear();
        _loadingStatusSubtitle = null;
        _liveTotpCodeText = null;
        _liveTotpCountdownText = null;
        _liveTotpProgressBar = null;
        _liveTotpCopyBtn = null;

        if (!_controller.IsUnlocked)
        {
            _inspectorHost.Children.Add(BuildGuidedStateCard());
            return;
        }

        if (_inspectedDetails == null)
        {
            if (_inspectorLoadError != null)
            {
                var retryBtn = UiControls.ActionButton(I18n.Get("common.retry"), UiIcons.Refresh, primary: true, padding: new Thickness(14, 7));
                retryBtn.HorizontalAlignment = HorizontalAlignment.Center;
                retryBtn.Click += async (_, _) => await LoadSelectedEntryIntoInspectorAsync();

                _inspectorHost.Children.Add(new Border
                {
                    Padding = new Thickness(36),
                    Child = new StackPanel
                    {
                        MaxWidth = 420,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Spacing = 12,
                        Children =
                        {
                            UiIcons.Create(UiIcons.Error, 34, UiPalette.DangerText),
                            new TextBlock
                            {
                                Text = I18n.Get("vault.failed_to_load_entry"),
                                FontSize = 16,
                                FontWeight = FontWeight.SemiBold,
                                Foreground = UiPalette.InkPrimary,
                                HorizontalAlignment = HorizontalAlignment.Center
                            },
                            new TextBlock
                            {
                                Text = _inspectorLoadError,
                                FontSize = 13,
                                Foreground = UiPalette.InkMuted,
                                TextAlignment = TextAlignment.Center,
                                TextWrapping = TextWrapping.Wrap
                            },
                            retryBtn
                        }
                    }
                });
                return;
            }

            _inspectorHost.Children.Add(new Border
            {
                Padding = new Thickness(36),
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Spacing = 10,
                    Children =
                    {
                        UiIcons.Create(UiIcons.Vault, 36, UiPalette.InkMuted),
                        new TextBlock
                        {
                            Text = _controller.Entries.Count == 0
                                ? I18n.Get("vault.vault_has_no_login_items_yet")
                                : I18n.Get("vault.select_item_on_left_view_details_or_configure"),
                            FontSize = 15,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = UiPalette.InkSecondary,
                            HorizontalAlignment = HorizontalAlignment.Center
                        }
                    }
                }
            });
            return;
        }

        var d = _inspectedDetails;
        var account = _controller.FindAccount(d.AccountId);
        if (account?.IsUnlocked != true) return;
        var lifetime = account.LifetimeToken;
        var summary = _entriesListBox.SelectedItem as LoginSummary;

        // 1. Entry Header
        var headerAvatar = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(12),
            Background = UiPalette.AvatarBrushFor(d.Name),
            Child = new TextBlock
            {
                Text = summary?.Monogram ?? "V",
                Foreground = Brushes.White,
                FontSize = 20,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var editBtn = UiControls.ActionButton(I18n.Get("entry.edit"), UiIcons.Edit);
        editBtn.Click += async (_, _) => await OpenEntryEditorAsync(d);

        var trashBtn = UiControls.ActionButton(
            I18n.Get("vault.move_to_trash"), UiIcons.Trash, danger: true, borderless: true);
        trashBtn.Click += async (_, _) =>
        {
            if (summary == null) return;
            if (!await ConfirmTrashEntryAsync(summary)) return;
            if (!await _controller.TrashEntryAsync(summary)) return;
            _inspectedDetails = null;
            RefreshVaultMasterList();
            RenderInspectorPane();
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,12,*,8,Auto,8,Auto")
        };
        Grid.SetColumn(headerAvatar, 0);
        var subtitleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (_controller.HasMultipleAccounts && _controller.FindAccount(d.AccountId) is { } ownerAcc)
        {
            subtitleRow.Children.Add(UiControls.SemiTag(ownerAcc.DisplayLabel, ownerAcc.BadgeColor, 11));
        }
        subtitleRow.Children.Add(new TextBlock
        {
            Text = !string.IsNullOrEmpty(summary?.PrimaryWebsiteHost)
                ? summary!.PrimaryWebsiteHost
                : I18n.Get("vault.desktop_and_web_login"),
            FontSize = 12.5,
            Foreground = UiPalette.InkMuted,
            VerticalAlignment = VerticalAlignment.Center
        });

        var titleInfo = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = d.Name, FontSize = 20, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary, TextTrimming = TextTrimming.CharacterEllipsis },
                subtitleRow
            }
        };
        Grid.SetColumn(titleInfo, 2);
        Grid.SetColumn(editBtn, 4);
        Grid.SetColumn(trashBtn, 6);
        headerGrid.Children.Add(headerAvatar);
        headerGrid.Children.Add(titleInfo);
        headerGrid.Children.Add(editBtn);
        headerGrid.Children.Add(trashBtn);

        // 2. Credentials Card (Username, Password, Live TOTP)
        var credRows = new StackPanel { Spacing = 12 };

        // Username row
        var copyUserBtn = UiControls.ActionButton(I18n.Get("vault.copy"), UiIcons.Copy, padding: new Thickness(10, 5));
        copyUserBtn.IsEnabled = !string.IsNullOrEmpty(d.Username);
        copyUserBtn.Click += async (_, _) =>
        {
            if (Clipboard != null) await Clipboard.SetTextAsync(d.Username);
            ShowTransientFooterNotice(I18n.Get("vault.username_copied"));
        };
        credRows.Children.Add(BuildFieldDisplayRow(
            I18n.Get("vault.username"),
            string.IsNullOrEmpty(d.Username) ? I18n.Get("vault.not_set") : d.Username,
            monospace: false,
            copyUserBtn));

        // Password row
        var pwdValueLabel = new SelectableTextBlock
        {
            Text = string.IsNullOrEmpty(d.Password) ? I18n.Get("vault.not_set") : (_inspectorPasswordVisible ? d.Password : "••••••••••••••••"),
            FontFamily = UiPalette.MonoFont,
            FontSize = 14,
            Foreground = UiPalette.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTip.SetTip(pwdValueLabel, _inspectorPasswordVisible && !string.IsNullOrEmpty(d.Password) ? d.Password : null);
        var togglePwdBtn = UiControls.ActionButton(_inspectorPasswordVisible ? I18n.Get("vault.hide") : I18n.Get("vault.show"), UiIcons.Eye, padding: new Thickness(10, 5));
        togglePwdBtn.IsEnabled = !string.IsNullOrEmpty(d.Password);
        togglePwdBtn.Click += (_, _) =>
        {
            _inspectorPasswordVisible = !_inspectorPasswordVisible;
            pwdValueLabel.Text = _inspectorPasswordVisible ? d.Password : "••••••••••••••••";
            ToolTip.SetTip(pwdValueLabel, _inspectorPasswordVisible && !string.IsNullOrEmpty(d.Password) ? d.Password : null);
            togglePwdBtn.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiIcons.Create(UiIcons.Eye, 14),
                    new TextBlock
                    {
                        Text = _inspectorPasswordVisible ? I18n.Get("vault.hide") : I18n.Get("vault.show"),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            };
        };
        var copyPwdBtn = UiControls.ActionButton(I18n.Get("vault.copy_securely"), UiIcons.Copy, padding: new Thickness(10, 5));
        copyPwdBtn.IsEnabled = !string.IsNullOrEmpty(d.Password);
        copyPwdBtn.Click += async (_, _) =>
        {
            if (!await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, d.Password, _controller.Preferences.ClipboardClearSeconds, lifetime))
                return;
            ShowTransientFooterNotice(I18n.Format(
                "vault.password_copied_clipboard_clears_s",
                _controller.Preferences.ClipboardClearSeconds));
        };
        credRows.Children.Add(BuildCustomFieldRow(I18n.Get("vault.password"), pwdValueLabel, togglePwdBtn, copyPwdBtn));

        // Live TOTP row
        if (!string.IsNullOrWhiteSpace(d.Totp))
        {
            bool totpValid = TotpGenerator.TryCompute(d.Totp, DateTimeOffset.UtcNow, out _);
            if (totpValid)
            {
                _liveTotpCodeText = new TextBlock
                {
                    Text = "--- ---",
                    FontFamily = UiPalette.MonoFont,
                    FontSize = 18,
                    FontWeight = FontWeight.Bold,
                    Foreground = UiPalette.Accent,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _liveTotpCountdownText = new TextBlock
                {
                    Text = "",
                    FontSize = 11.5,
                    Foreground = UiPalette.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _liveTotpProgressBar = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 30,
                    Value = 30,
                    Width = 90,
                    Height = 6,
                    VerticalAlignment = VerticalAlignment.Center
                };

                _liveTotpCopyBtn = UiControls.ActionButton(I18n.Get("vault.copy_code"), UiIcons.Copy, padding: new Thickness(10, 5));
                _liveTotpCopyBtn.Click += async (_, _) =>
                {
                    if (!lifetime.IsCancellationRequested &&
                        TotpGenerator.TryCompute(d.Totp, DateTimeOffset.UtcNow, out var snap) && snap != null &&
                        await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, snap.Code, _controller.Preferences.ClipboardClearSeconds, lifetime))
                    {
                        ShowTransientFooterNotice(I18n.Get("vault.totp_verification_code_copied"));
                    }
                };

                var totpLeft = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    Children = { _liveTotpCodeText, _liveTotpProgressBar, _liveTotpCountdownText }
                };
                credRows.Children.Add(BuildCustomFieldRow(I18n.Get("vault.verification_code_2fa_totp"), totpLeft, _liveTotpCopyBtn));
                UpdateLiveTotpDisplay();
            }
            else
            {
                var invalidTotpNotice = new TextBlock
                {
                    Text = I18n.Get("totp.invalid_key_edit_hint"),
                    FontSize = 13,
                    FontWeight = FontWeight.Medium,
                    Foreground = UiPalette.DangerText,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                credRows.Children.Add(BuildCustomFieldRow(I18n.Get("vault.verification_code_2fa_totp"), invalidTotpNotice));
            }
        }

        // 3. Desktop Auto-Type Rules Card (with direct Drag-to-Detect!)
        var dragQuickBtn = UiControls.ActionButton(I18n.Get("vault.drag_to_target_window"), UiIcons.Crosshair, primary: true, padding: new Thickness(10, 5));
        dragQuickBtn.Cursor = new Cursor(StandardCursorType.Cross);
        WireDirectInspectorDragToDetect(dragQuickBtn, d.AccountId, d.Id!);

        var manualRuleBtn = UiControls.ActionButton(I18n.Get("vault.add_rule"), UiIcons.Plus, padding: new Thickness(10, 5));
        manualRuleBtn.Click += async (_, _) => await OpenRuleEditorForEntryAsync(d.AccountId, d.Id!, initialWindow: null);

        var rulesItemsStack = new StackPanel { Spacing = 8 };
        if (d.DesktopRules.Count == 0)
        {
            rulesItemsStack.Children.Add(new Border
            {
                Background = UiPalette.SubtleSurfaceBg,
                BorderBrush = UiPalette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12),
                Child = new TextBlock
                {
                    Text = I18n.Get("vault.no_desktop_auto_type_rules_configured_yet_drag"),
                    FontSize = 12.5,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }
        else
        {
            foreach (var rule in d.DesktopRules)
            {
                var badgesRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                badgesRow.Children.Add(UiControls.SemiTag(
                    rule.Platform == DesktopPlatform.Windows ? "Windows" : (rule.Platform == DesktopPlatform.MacOS ? "macOS" : "Linux"),
                    "Grey", 11));
                badgesRow.Children.Add(UiControls.SemiTag(rule.FieldDisplayName, "Green", 11));
                badgesRow.Children.Add(rule.MatchKind == RuleMatchKind.Regex
                    ? UiControls.SemiTag(I18n.Get("vault.regex"), "Purple", 11)
                    : UiControls.SemiTag(I18n.Get("rules.exact_match"), "Grey", 11));

                var editRuleBtn = UiControls.ActionButton(I18n.Get("common.edit"), UiIcons.Edit, padding: new Thickness(10, 4));
                editRuleBtn.Click += async (_, _) => await OpenRuleEditorForEntryAsync(d.AccountId, d.Id!, initialWindow: null, existingRule: rule);

                var rmBtn = UiControls.ActionButton(I18n.Get("vault.remove"), danger: true, padding: new Thickness(10, 4));
                rmBtn.Click += async (_, _) =>
                {
                    bool confirmed = await ConfirmActionAsync(
                        windowTitle: I18n.Get("vault.confirm_remove_rule"),
                        heading: I18n.Get("vault.confirm_remove_rule"),
                        body: new TextBlock
                        {
                            Text = I18n.Format("vault.confirm_remove_rule_message", rule.Value),
                            FontSize = 13,
                            Foreground = UiPalette.InkSecondary,
                            TextWrapping = TextWrapping.Wrap
                        },
                        confirmText: I18n.Get("vault.remove"),
                        danger: true,
                        confirmIcon: UiIcons.Trash,
                        width: 420);
                    if (!confirmed) return;

                    var updated = await _controller.MutateDesktopRulesAsync(
                        d.AccountId,
                        d.Id!,
                        Array.Empty<DesktopUriRule>(),
                        new[] { rule.CanonicalUri, rule.RawUri });
                    if (updated != null)
                    {
                        _inspectedDetails = updated;
                        RefreshVaultMasterList();
                        RenderInspectorPane();
                    }
                };

                var ruleActions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { editRuleBtn, rmBtn }
                };

                var ruleInfo = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        badgesRow,
                        new TextBlock
                        {
                            Text = rule.Value,
                            FontSize = 13.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = UiPalette.InkPrimary,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                };
                if (!string.IsNullOrWhiteSpace(rule.CustomSequence))
                    badgesRow.Children.Add(UiControls.SemiTag(
                        I18n.Get("rules.custom_sequence_badge"), "Grey", 11));

                var ruleGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
                Grid.SetColumn(ruleInfo, 0);
                Grid.SetColumn(ruleActions, 2);
                ruleGrid.Children.Add(ruleInfo);
                ruleGrid.Children.Add(ruleActions);

                rulesItemsStack.Children.Add(new Border
                {
                    Background = UiPalette.SubtleSurfaceBg,
                    BorderBrush = UiPalette.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(12, 10),
                    Child = ruleGrid
                });
            }
        }

        var rulesTitleRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,8,Auto,8,Auto")
        };
        rulesTitleRow.Children.Add(new TextBlock
        {
            Text = I18n.Get("vault.desktop_auto_type_matching_rules"),
            FontSize = 14.5,
            FontWeight = FontWeight.Bold,
            Foreground = UiPalette.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(manualRuleBtn, 2);
        Grid.SetColumn(dragQuickBtn, 4);
        rulesTitleRow.Children.Add(manualRuleBtn);
        rulesTitleRow.Children.Add(dragQuickBtn);

        var rulesHeader = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                rulesTitleRow,
                new TextBlock
                {
                    Text = I18n.Get("vault.saved_as_never_match_bitwarden_so_browser_autofill"),
                    FontSize = 11.5,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };

        var rulesCard = UiControls.Card(new StackPanel { Spacing = 12, Children = { rulesHeader, rulesItemsStack } });

        // 4. Custom Fields Card (if any)
        var cardsChildren = new List<Control>
        {
            headerGrid,
            UiControls.Card(credRows),
            rulesCard
        };

        if (d.CustomFields.Count > 0)
        {
            var fieldsStack = new StackPanel { Spacing = 10 };
            fieldsStack.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    new TextBlock { Text = I18n.Get("vault.custom_fields"), FontSize = 14.5, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                    new TextBlock
                    {
                        [Grid.ColumnProperty] = 1,
                        Text = I18n.Get("vault.reference_custom_sequences_field_fieldname"),
                        FontSize = 11.5,
                        Foreground = UiPalette.InkMuted,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            });

            foreach (var cf in d.CustomFields)
            {
                bool isHidden = cf.Type == 1;
                bool fieldRevealed = !isHidden;
                var valText = new SelectableTextBlock
                {
                    Text = isHidden ? "••••••••••••" : cf.Value,
                    FontSize = 13.5,
                    Foreground = UiPalette.InkPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (isHidden)
                    valText.FontFamily = UiPalette.MonoFont;
                ToolTip.SetTip(valText, !isHidden && !string.IsNullOrEmpty(cf.Value) ? cf.Value : null);

                var copyFieldBtn = UiControls.ActionButton(I18n.Get("vault.copy"), UiIcons.Copy, padding: new Thickness(10, 4));
                copyFieldBtn.IsEnabled = !string.IsNullOrEmpty(cf.Value);
                copyFieldBtn.Click += async (_, _) =>
                {
                    if (!await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, cf.Value, _controller.Preferences.ClipboardClearSeconds, lifetime))
                        return;
                    ShowTransientFooterNotice(I18n.Format("vault.copied_field", cf.Name));
                };

                if (isHidden)
                {
                    var revFieldBtn = UiControls.ActionButton(I18n.Get("vault.show"), UiIcons.Eye, padding: new Thickness(10, 4));
                    revFieldBtn.Click += (_, _) =>
                    {
                        fieldRevealed = !fieldRevealed;
                        valText.Text = fieldRevealed ? cf.Value : "••••••••••••";
                        ToolTip.SetTip(valText, fieldRevealed && !string.IsNullOrEmpty(cf.Value) ? cf.Value : null);
                        revFieldBtn.Content = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Children =
                            {
                                UiIcons.Create(UiIcons.Eye, 14),
                                new TextBlock
                                {
                                    Text = fieldRevealed ? I18n.Get("vault.hide") : I18n.Get("vault.show"),
                                    VerticalAlignment = VerticalAlignment.Center
                                }
                            }
                        };
                    };
                    fieldsStack.Children.Add(BuildCustomFieldRow(cf.Name, valText, revFieldBtn, copyFieldBtn));
                }
                else
                {
                    fieldsStack.Children.Add(BuildCustomFieldRow(cf.Name, valText, copyFieldBtn));
                }
            }

            cardsChildren.Add(UiControls.Card(fieldsStack));
        }

        // 5. Websites & Notes Card (if any)
        var extraStack = new StackPanel { Spacing = 10 };
        string? resolvedFolderName = !string.IsNullOrWhiteSpace(summary?.FolderName)
            ? summary!.FolderName
            : (!string.IsNullOrEmpty(d.FolderId)
                ? _controller.GetFoldersForAccount(d.AccountId).FirstOrDefault(f => string.Equals(f.Id, d.FolderId, StringComparison.Ordinal))?.Name
                : null);
        if (!string.IsNullOrWhiteSpace(resolvedFolderName))
        {
            extraStack.Children.Add(UiControls.SectionLabel(I18n.Get("vault.folder")));
            extraStack.Children.Add(UiControls.Pill(resolvedFolderName!, UiPalette.BlueBg, UiPalette.BlueBorder, UiPalette.BlueText));
        }
        if (d.WebsiteUris.Count > 0)
        {
            extraStack.Children.Add(UiControls.SectionLabel(I18n.Get("vault.website_uris")));
            foreach (var w in d.WebsiteUris)
            {
                bool canOpen = Uri.TryCreate(w.Uri, UriKind.Absolute, out var parsedUri) &&
                               (parsedUri.Scheme == Uri.UriSchemeHttp || parsedUri.Scheme == Uri.UriSchemeHttps);

                var uriText = new SelectableTextBlock
                {
                    Text = w.Uri,
                    FontSize = 13,
                    Foreground = UiPalette.Accent,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                ToolTip.SetTip(uriText, w.Uri);

                var copyUriBtn = UiControls.ActionButton(I18n.Get("vault.copy"), UiIcons.Copy, padding: new Thickness(10, 4));
                copyUriBtn.IsEnabled = !string.IsNullOrEmpty(w.Uri);
                string uriValue = w.Uri;
                copyUriBtn.Click += async (_, _) =>
                {
                    if (Clipboard != null) await Clipboard.SetTextAsync(uriValue);
                    ShowTransientFooterNotice(I18n.Get("vault.uri_copied"));
                };

                var openUriBtn = UiControls.ActionButton(I18n.Get("vault.open_in_browser"), UiIcons.ExternalLink, padding: new Thickness(10, 4));
                openUriBtn.IsEnabled = canOpen;
                ToolTip.SetTip(openUriBtn, I18n.Get(canOpen ? "vault.open_in_browser_tip" : "about.blocked_opening_invalid_or_non_http_s_link"));
                openUriBtn.Click += (_, _) => OpenExternalUrl(uriValue);

                var uriActions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { copyUriBtn, openUriBtn }
                };

                var uriRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
                Grid.SetColumn(uriText, 0);
                Grid.SetColumn(uriActions, 2);
                uriRow.Children.Add(uriText);
                uriRow.Children.Add(uriActions);
                extraStack.Children.Add(uriRow);
            }
        }
        if (!string.IsNullOrWhiteSpace(d.Notes))
        {
            extraStack.Children.Add(UiControls.SectionLabel(I18n.Get("vault.secure_notes")));
            extraStack.Children.Add(new TextBlock
            {
                Text = d.Notes,
                FontSize = 13,
                Foreground = UiPalette.InkSecondary,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var inspectorStack = new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(24, 20, 24, 28)
        };
        foreach (var c in cardsChildren)
            inspectorStack.Children.Add(c);
        if (extraStack.Children.Count > 0)
            inspectorStack.Children.Add(UiControls.Card(extraStack));

        _inspectorHost.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = inspectorStack
        });
        SyncTotpTimer();
    }

    private void WireDirectInspectorDragToDetect(Button dragBtn, string accountId, string entryId)
    {
        dragBtn.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_quickRuleProbe != null || e.GetCurrentPoint(dragBtn).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            _quickRuleOutline.Clear();
            _quickRuleProbe = (e.Pointer, dragBtn);
            e.Pointer.Capture(dragBtn);
            SetFooterStatusDirect(I18n.Get("vault.capturing_window_drag_onto_target_desktop_window_release"));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        dragBtn.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_quickRuleProbe?.Pointer != e.Pointer) return;
            var ignored = new HashSet<nint>();
            if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) ignored.Add(h);
            var hit = _controller.Platform.WindowPlatform.InspectWindowAtCursor(ignored);
            _quickRuleOutline.Update(hit);
            if (hit != null)
            {
                string appIdentity = !string.IsNullOrEmpty(hit.Context.BundleId)
                    ? hit.Context.BundleId
                    : (!string.IsNullOrEmpty(hit.Context.ExecutableName) ? hit.Context.ExecutableName : hit.Context.AppName);
                SetFooterStatusDirect(I18n.Format(
                    "vault.target_release_to_preview_rule",
                    string.IsNullOrEmpty(appIdentity) ? I18n.Get("vault.unknown_app") : appIdentity,
                    string.IsNullOrEmpty(hit.Context.WindowTitle) ? I18n.Get("common.untitled") : hit.Context.WindowTitle));
            }
            else
            {
                SetFooterStatusDirect(I18n.Get("vault.capturing_window_drag_onto_target_desktop_window_release"));
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        dragBtn.AddHandler(PointerReleasedEvent, async (_, e) =>
        {
            if (_quickRuleProbe?.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            var ignored = new HashSet<nint>();
            if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) ignored.Add(h);
            var hit = _controller.Platform.WindowPlatform.InspectWindowAtCursor(ignored);
            StopQuickRuleProbe(hit);
            e.Handled = true;

            await OpenRuleEditorForEntryAsync(accountId, entryId, hit?.Context);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        dragBtn.PointerCaptureLost += (_, e) =>
        {
            if (_quickRuleProbe?.Pointer == e.Pointer) StopQuickRuleProbe();
        };
    }

    private void StopQuickRuleProbe(InspectedWindowInfo? capturedWindow = null)
    {
        if (_quickRuleProbe is not { } probe) return;
        _quickRuleProbe = null;
        if (probe.Pointer.Captured == probe.Source)
            probe.Pointer.Capture(null);
        _quickRuleOutline.ConfirmCapture(capturedWindow);
        SetFooterStatusDirect(_steadyFooterStatus);
    }

    private async Task OpenRuleEditorForEntryAsync(string accountId, string entryId, WindowContext? initialWindow, DesktopUriRule? existingRule = null)
    {
        var ignored = new HashSet<nint>();
        if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) ignored.Add(h);

        var dlg = new RuleEditorDialog(_controller, initialWindow, ignored, existingRule)
        {
            TargetOutline = _quickRuleOutline
        };
        try
        {
            var savedRule = await ShowTrackedDialogAsync<DesktopUriRule?>(dlg);
            if (savedRule != null)
            {
                if (existingRule != null &&
                    string.Equals(savedRule.CanonicalUri, existingRule.CanonicalUri, StringComparison.Ordinal))
                {
                    return;
                }

                string[] toRemove = existingRule != null
                    ? new[] { existingRule.CanonicalUri, existingRule.RawUri }
                    : Array.Empty<string>();

                var updated = await _controller.MutateDesktopRulesAsync(accountId, entryId, new[] { savedRule }, toRemove);
                if (updated != null)
                {
                    _inspectedDetails = updated;
                    // The controller updated the cached list in place, so the inspector must not
                    // re-fetch the item it already has.
                    _inspectedDataVersion = _controller.VaultDataVersion;
                    RefreshVaultMasterList(selectCompositeKey: LoginSummary.FormatCompositeKey(accountId, entryId));
                    RenderInspectorPane();
                }
            }
        }
        catch (Exception ex)
        {
            ShowTransientFooterNotice(ex.Message, isError: true);
        }
    }

    private Control BuildGuidedStateCard()
    {
        if (_controller.IsInitializing)
        {
            _loadingStatusSubtitle = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_controller.LastStatusMessage)
                    ? I18n.Get("settings.checking_cli_core_restoring_vault_session_wait")
                    : _controller.LastStatusMessage,
                FontSize = 13,
                Foreground = UiPalette.InkMuted,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };

            var loadingBar = new ProgressBar
            {
                IsIndeterminate = true,
                Width = 240,
                Height = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            };
            loadingBar.Classes.Add("Primary");

            var loadingStack = new StackPanel
            {
                MaxWidth = 420,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 14,
                Children =
                {
                    new Border
                    {
                        Width = 56,
                        Height = 56,
                        CornerRadius = new CornerRadius(16),
                        Background = UiPalette.AccentSoftBg,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Child = UiIcons.Create(UiIcons.Shield, 28, UiPalette.Accent)
                    },
                    new TextBlock
                    {
                        Text = I18n.Get("settings.loading_vault_data"),
                        FontSize = 19,
                        FontWeight = FontWeight.Bold,
                        Foreground = UiPalette.InkPrimary,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    _loadingStatusSubtitle,
                    loadingBar
                }
            };

            return new Border
            {
                Padding = new Thickness(32),
                Child = UiControls.Card(loadingStack, new Thickness(32, 28), radius: 16)
            };
        }

        bool noCore = string.IsNullOrEmpty(_controller.CliPath);
        bool signedIn = _controller.AccountStatus == VaultStatus.SignedIn;

        string title = noCore
            ? I18n.Get("onboarding.install_or_select_official_bitwarden_cli")
            : (signedIn
                ? I18n.Get("onboarding.vault_is_securely_locked")
                : I18n.Get("onboarding.connect_your_bitwarden_account"));

        string subtitle = noCore
            ? I18n.Get("onboarding.cli_about")
            : (signedIn
                ? I18n.Format(
                    "onboarding.once_unlocked_press_any_desktop_app_search_auto",
                    _controller.Preferences.HotkeyLabel)
                : I18n.Get("onboarding.supports_bitwarden_official_cloud_us_eu_self_hosted"));

        var primaryCta = UiControls.ActionButton(
            noCore
                ? I18n.Get("onboarding.open_core_cli_manager")
                : (signedIn
                    ? I18n.Get("onboarding.unlock_vault_now")
                    : I18n.Get("onboarding.connect_bitwarden")),
            noCore ? UiIcons.Cpu : (signedIn ? UiIcons.Unlock : UiIcons.Key),
            primary: true,
            padding: new Thickness(20, 10));
        primaryCta.HorizontalAlignment = HorizontalAlignment.Center;
        primaryCta.IsEnabled = !_controller.IsBusy;
        primaryCta.Click += async (_, _) => await PrimaryAccountOrUnlockActionAsync();

        var stack = new StackPanel
        {
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 14,
            Children =
            {
                new Border
                {
                    Width = 56,
                    Height = 56,
                    CornerRadius = new CornerRadius(16),
                    Background = UiPalette.AccentSoftBg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = UiIcons.Create(signedIn ? UiIcons.Lock : UiIcons.Shield, 28, UiPalette.Accent)
                },
                new TextBlock
                {
                    Text = title,
                    FontSize = 19,
                    FontWeight = FontWeight.Bold,
                    Foreground = UiPalette.InkPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                new TextBlock
                {
                    Text = subtitle,
                    FontSize = 13,
                    Foreground = UiPalette.InkMuted,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                },
                primaryCta
            }
        };

        return new Border
        {
            Padding = new Thickness(32),
            Child = UiControls.Card(stack, new Thickness(32, 28), radius: 16)
        };
    }


    private async Task PrimaryAccountOrUnlockActionAsync()
    {
        if (_controller.IsInitializing || _controller.IsBusy) return;

        if (_controller.IsUnlocked)
        {
            _controller.LockVault(I18n.Get("accounts.vault_locked_manually"));
            return;
        }

        if (string.IsNullOrEmpty(_controller.CliPath))
        {
            SwitchPage(1);
            return;
        }

        if (_controller.AccountStatus == VaultStatus.SignedIn)
        {
            await OpenUnlockDialogAsync(targetAccountId: null);
            return;
        }

        await OpenAccountLoginFormAsync(targetAccountId: null, createNewAccount: _controller.Accounts.Count == 0);
    }

    private async Task OpenUnlockDialogAsync(string? targetAccountId)
    {
        if (targetAccountId != null && _controller.FindAccount(targetAccountId) == null) return;
        var dlg = new UnlockDialog(_controller, targetAccountId);
        await ShowTrackedDialogAsync<bool>(dlg);
        RefreshSettingsControls();
    }

    private async Task OpenAccountLoginFormAsync(string? targetAccountId = null, bool createNewAccount = false)
    {
        if (createNewAccount && _controller.AccountProfiles.Count > 0 && !_controller.IsProActive)
        {
            if (await ShowParallelAccountsProPromptAsync())
            {
                SwitchPage(4);
                if (_aboutLicenseExpander is { } license)
                {
                    license.IsExpanded = true;
                    Dispatcher.UIThread.Post(() => license.BringIntoView());
                }
            }
            return;
        }
        if (targetAccountId != null && _controller.FindAccount(targetAccountId) == null) return;
        if (string.IsNullOrEmpty(_controller.CliPath))
        {
            SwitchPage(1);
            ShowTransientFooterNotice(I18n.Get("accounts.login.cli_required"), isError: true);
            return;
        }

        var loginDlg = new AccountLoginDialog(_controller, targetAccountId, createNewAccount);
        await ShowTrackedDialogAsync<bool>(loginDlg);
        RefreshSettingsControls();
    }

    private async Task OpenEntryEditorAsync(LoginDetails? existing)
    {
        if (existing?.Id is { } id)
        {
            var account = _controller.FindAccount(existing.AccountId);
            if (account?.IsUnlocked != true) return;
            var token = account.LifetimeToken;
            if (_inspectedDataVersion != _controller.VaultDataVersion)
                existing = await _controller.LoadLoginDetailsAsync(account.Id, id);
            if (existing == null || token.IsCancellationRequested) return;
        }

        var dlg = new EntryEditorDialog(_controller, existing, defaultAccountId: _selectedAccountFilter);
        var saved = await ShowTrackedDialogAsync<LoginDetails?>(dlg);
        if (saved != null && _controller.FindAccount(saved.AccountId)?.IsUnlocked == true)
        {
            _inspectedDetails = saved;
            _inspectedDataVersion = _controller.VaultDataVersion;
            RefreshVaultMasterList(selectCompositeKey: LoginSummary.FormatCompositeKey(saved.AccountId, saved.Id ?? string.Empty));
            RenderInspectorPane();
        }
    }

    private void OpenPasswordGenerator()
    {
        // Shown as a popover, not a modal dialog: clicking the main window (or any other window)
        // must dismiss it, and a disabled owner would swallow that click instead.
        if (_activeSensitiveDialog is PasswordGeneratorDialog { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }

        var dlg = new PasswordGeneratorDialog(_controller);
        _activeSensitiveDialog = dlg;
        dlg.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeSensitiveDialog, dlg))
                _activeSensitiveDialog = null;
        };
        dlg.Show(this);
        dlg.Activate();
    }

    private async Task<bool> ShowParallelAccountsProPromptAsync()
    {
        string title = I18n.Get("pro.parallel_accounts_require_wardtype_pro");
        var dialog = new Window
        {
            Title = title,
            Icon = UiPalette.CreateBrandWindowIcon(),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = UiPalette.CanvasBg
        };
        bool canOpenActivation = _controller.Edition.HasProActivationPage;
        var cancel = UiControls.ActionButton(canOpenActivation
            ? I18n.Get("pro.not_now")
            : I18n.Get("pro.close"));
        cancel.Click += (_, _) => dialog.Close(false);

        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel } };
        if (canOpenActivation)
        {
            var open = UiControls.ActionButton(I18n.Get("pro.view_license_and_machine_code"), primary: true);
            open.Click += (_, _) => dialog.Close(true);
            footer.Children.Add(open);
        }

        dialog.Content = UiControls.WrapImmersiveDialogChrome(
            dialog, title, subtitle: null,
            body: new TextBlock
            {
                Text = canOpenActivation
                    ? I18n.Get("pro.free_supports_one_vault_activate_pro_connect_multiple")
                    : I18n.Get("pro.standalone_free_build_use_release_includes_pro_request"),
                TextWrapping = TextWrapping.Wrap
            },
            footer: footer, onClose: () => dialog.Close(false));
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close(false);
        };
        return await ShowTrackedDialogAsync<bool>(dialog);
    }

    private async Task<bool> ConfirmTrashEntryAsync(LoginSummary summary) =>
        await ConfirmActionAsync(
            windowTitle: I18n.Get("vault.confirm_move_to_trash"),
            heading: I18n.Get("vault.confirm_move_to_trash"),
            body: new TextBlock
            {
                Text = I18n.Format("vault.are_sure_want_move_bitwarden_trash", summary.Name),
                FontSize = 13,
                Foreground = UiPalette.InkSecondary,
                TextWrapping = TextWrapping.Wrap
            },
            confirmText: I18n.Get("vault.move_to_trash"),
            danger: true,
            confirmIcon: UiIcons.Trash,
            width: 420);

    private static RadioButton CreateFilterRadio(string label, bool isChecked)
    {
        var rb = new RadioButton
        {
            Content = label,
            GroupName = "VaultFilter",
            IsChecked = isChecked,
            FontSize = 12,
            Padding = new Thickness(9, 4)
        };
        UiControls.WithSemiTheme(rb, "ButtonRadioButton");
        rb.Classes.Add("Small");
        return rb;
    }

    private void SetFilterCategory(int category)
    {
        _activeFilterCategory = category;
        _suppressFilterRadioEvent = true;
        try
        {
            _filterAllBtn.IsChecked = category == 0;
            _filterFavBtn.IsChecked = category == 1;
            _filterRulesBtn.IsChecked = category == 2;
        }
        finally
        {
            _suppressFilterRadioEvent = false;
        }
        RefreshVaultMasterList();
    }



    private void OnVaultLocked()
    {
        _quickRuleOutline.Clear();
        _inspectedDetails = null;
        _inspectorLoadError = null;
        _inspectedDataVersion = -1;
        _inspectorPasswordVisible = false;
        if (_activeSensitiveDialog?.IsVisible == true)
            _activeSensitiveDialog.Close();
        _quickAccess?.CloseActivePanel();
        _quickAccess?.CloseToast();
        _vaultSearchBox.Text = string.Empty;
        RefreshFolderFilterItems();
        RefreshVaultMasterList();
        RenderInspectorPane();
    }

    private void UpdateWindowTitle()
    {
        Title = StartupAndElevationService.IsRunningAsAdministrator
            ? I18n.Get("permissions.wardtype_admin")
            : "WardType";
    }

    private void RefreshPrivilegeIndicator()
    {
        if (_controller.Platform.CheckAccessibilityTrust is { } checkTrust)
        {
            UpdateMacAccessibility(checkTrust());
            return;
        }

        if (StartupAndElevationService.IsRunningAsAdministrator)
        {
            _railPrivilegeBadgeLabel.Text = I18n.Get("permissions.administrator");
            _railPrivilegeBadgeLabel.Foreground = UiPalette.AmberText;
            _railPrivilegeBadgeBtn.Background = UiPalette.AmberBg;
            _railPrivilegeBadgeBtn.BorderBrush = UiPalette.AmberBorder;
            _railPrivilegeBadgeBtn.Cursor = Cursor.Default;
            _railPrivilegeBadgeBtn.IsVisible = true;
            ToolTip.SetTip(_railPrivilegeBadgeBtn, I18n.Get("permissions.administrator_mode_description"));
            return;
        }

        _railPrivilegeBadgeBtn.IsVisible = false;
    }

    private void RequestMacAccessibility()
    {
        if (_controller.Platform.CheckAccessibilityTrust is not { } checkTrust) return;

        bool trusted = checkTrust();
        UpdateMacAccessibility(trusted);
        if (!trusted && _controller.Platform.OpenAccessibilitySettings?.Invoke() == true)
        {
            ShowTransientFooterNotice(I18n.Get("macos.accessibility_settings_opened"));
            _macAccessibilityRefreshDeadline = Environment.TickCount64 + 120_000;
            _macAccessibilityRefreshTimer?.Start();
        }
    }

    private void UpdateMacAccessibility(bool trusted)
    {
        bool justGranted = trusted && _macAccessibilityTrusted == false;
        _macAccessibilityTrusted = trusted;
        _railPrivilegeBadgeBtn.IsVisible = !trusted;
        // The Settings page owns these two controls and is built on demand, so they can still be absent.
        if (_macAccessibilitySettingsBtn != null) _macAccessibilitySettingsBtn.IsVisible = !trusted;
        if (_macAccessibilityStatus != null) _macAccessibilityStatus.IsVisible = trusted;

        if (trusted)
        {
            _macAccessibilityRefreshTimer?.Stop();
            if (justGranted)
                ShowTransientFooterNotice(I18n.Get("permissions.accessibility_ready"));
            return;
        }

        _railPrivilegeBadgeLabel.Text = I18n.Get("permissions.grant_accessibility");
        _railPrivilegeBadgeLabel.Foreground = UiPalette.DangerText;
        _railPrivilegeBadgeBtn.Background = UiPalette.DangerBg;
        _railPrivilegeBadgeBtn.BorderBrush = UiPalette.DangerBorder;
        ToolTip.SetTip(_railPrivilegeBadgeBtn, I18n.Get("macos.open_accessibility_hint"));
    }

    private void OnControllerStateChanged()
    {
        RefreshPrivilegeIndicator();
        bool initializing = _controller.IsInitializing;
        bool unlocked = _controller.IsUnlocked;
        bool signedIn = _controller.AccountStatus == VaultStatus.SignedIn;
        bool noCore = string.IsNullOrEmpty(_controller.CliPath);

        _vaultStateDot.Background = initializing
            ? UiPalette.Accent
            : (unlocked
                ? UiPalette.EmeraldText
                : (signedIn ? UiPalette.AmberText : UiPalette.DangerText));

        _railVaultTitle.Text = initializing
            ? I18n.Get("settings.loading_vault")
            : (unlocked
                ? (_controller.HasMultipleAccounts
                    ? (_controller.AreAllSignedInUnlocked
                        ? I18n.Format("accounts.vaults_unlocked", _controller.UnlockedAccountCount, Math.Max(1, _controller.SignedInAccountCount))
                        : I18n.Format("accounts.partially_unlocked", _controller.UnlockedAccountCount, Math.Max(1, _controller.SignedInAccountCount)))
                    : I18n.Get("navigation.vault_unlocked"))
                : (noCore
                    ? I18n.Get("navigation.cli_missing")
                    : (signedIn ? I18n.Get("navigation.vault_locked") : I18n.Get("navigation.not_signed_in"))));

        _railVaultSub.Text = initializing
            ? I18n.Get("settings.checking_cli_and_session")
            : (unlocked
                ? I18n.Format("vault.login_count", _controller.Entries.Count)
                : (noCore
                    ? I18n.Format("vault.download", BitwardenCliVault.CliExecutableName)
                    : (signedIn
                        ? I18n.Get("navigation.click_below_to_unlock")
                        : I18n.Get("navigation.bitwarden_vaultwarden"))));

        _railVaultActionLabel.Text = initializing
            ? I18n.Get("settings.loading")
            : (unlocked
                ? (_controller.HasMultipleAccounts ? I18n.Get("accounts.lock_all_vaults") : I18n.Get("navigation.lock_vault"))
                : (noCore
                    ? I18n.Get("navigation.setup_cli")
                    : (signedIn ? I18n.Get("navigation.unlock_vault") : I18n.Get("navigation.connect_account"))));
        _railVaultActionBtn.IsEnabled = !initializing && !_controller.IsBusy;
        RefreshRailAccountsList();

        _railHotkeyLabel.Text = _controller.HotkeyAvailable
            ? _controller.Preferences.HotkeyLabel
            : I18n.Format("navigation.conflict", _controller.Preferences.HotkeyLabel);

        _vaultSearchBox.IsEnabled = unlocked;
        _newEntryBtn.IsEnabled = unlocked && !_controller.IsBusy;
        _syncVaultBtn.IsEnabled = unlocked && !_controller.IsBusy;
        _entriesListBox.IsEnabled = unlocked;

        if (_inspectedDetails != null && _controller.FindAccount(_inspectedDetails.AccountId)?.IsUnlocked != true)
        {
            _inspectedDetails = null;
            _inspectedDataVersion = -1;
            _inspectorPasswordVisible = false;
        }

        RefreshAccountFilterItems();
        RefreshFolderFilterItems();
        RefreshVaultMasterList();
        if (!unlocked || _inspectedDetails == null)
            RenderInspectorPane();
        if (_activePageIndex == 1)
            RefreshCoreLists();
        if (_activePageIndex == 2)
            RefreshShortcutsPage();
        if (_activePageIndex == 3)
            RefreshSettingsControls();
    }

    private bool _suppressMasterSelectionEvent;
    private string _masterListSignature = string.Empty;

    private void RefreshVaultMasterList(string? selectCompositeKey = null, bool force = false)
    {
        string query = (_vaultSearchBox.Text ?? string.Empty).Trim();
        string signature = string.Join('\u001f',
            _controller.VaultDataVersion.ToString(CultureInfo.InvariantCulture),
            _controller.IsUnlocked ? "1" : "0",
            query,
            _selectedAccountFilter ?? string.Empty,
            _activeFilterCategory.ToString(CultureInfo.InvariantCulture),
            _selectedFolderFilter ?? string.Empty);

        // StateChanged fires for status and busy transitions that do not change the list at all.
        if (!force && string.Equals(signature, _masterListSignature, StringComparison.Ordinal))
            return;
        _masterListSignature = signature;

        if (!_controller.IsUnlocked)
        {
            _suppressMasterSelectionEvent = true;
            try { _entriesListBox.ItemsSource = Array.Empty<LoginSummary>(); }
            finally { _suppressMasterSelectionEvent = false; }

            _listEmptyHint.Text = _controller.IsInitializing
                ? I18n.Get("settings.loading_vault_data")
                : (string.IsNullOrEmpty(_controller.CliPath)
                    ? I18n.Get("vault.configure_bitwarden_cli_core_first")
                    : (_controller.AccountStatus == VaultStatus.SignedIn
                        ? I18n.Get("vault.unlock_vault_browse_search_logins")
                        : I18n.Get("vault.connect_account_sync_vault")));
            _listEmptyHint.IsVisible = true;
            return;
        }

        string targetKey = selectCompositeKey ?? (_entriesListBox.SelectedItem as LoginSummary)?.CompositeKey ?? string.Empty;
        string[] words = string.IsNullOrEmpty(query)
            ? Array.Empty<string>()
            : query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        var filtered = _controller.Entries
            .Where(e =>
            {
                if (_selectedAccountFilter != null && !string.Equals(e.AccountId, _selectedAccountFilter, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (_activeFilterCategory == 1 && !e.Favorite) return false;
                if (_activeFilterCategory == 2 && e.DesktopRules.Count == 0) return false;
                if (_selectedFolderFilter != null)
                {
                    if (_selectedFolderFilter.Length == 0 && !string.IsNullOrEmpty(e.FolderId)) return false;
                    if (_selectedFolderFilter.Length > 0)
                    {
                        string entryFolderKey = $"{e.AccountId}:{e.FolderId}";
                        if (!string.Equals(entryFolderKey, _selectedFolderFilter, StringComparison.Ordinal)) return false;
                    }
                }
                return words.All(w =>
                    e.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    e.Username.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    e.PrimaryWebsiteHost.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    e.FolderName.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    e.AccountLabel.Contains(w, StringComparison.OrdinalIgnoreCase));
            })
            .ToList();

        _suppressMasterSelectionEvent = true;
        try
        {
            _entriesListBox.ItemsSource = filtered;
            _listEmptyHint.IsVisible = filtered.Count == 0;
            _listEmptyHint.Text = _controller.Entries.Count == 0
                ? I18n.Get("vault.no_logins_yet_click_new_or_sync_above")
                : I18n.Get("vault.no_logins_match_your_search");

            if (filtered.Count > 0)
            {
                int idx = !string.IsNullOrEmpty(targetKey) ? filtered.FindIndex(x => x.CompositeKey == targetKey) : 0;
                _entriesListBox.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }
        finally
        {
            _suppressMasterSelectionEvent = false;
        }

        var currentSelected = _entriesListBox.SelectedItem as LoginSummary;
        if (currentSelected == null)
        {
            if (_inspectedDetails != null)
            {
                _inspectedDetails = null;
                RenderInspectorPane();
            }
        }
        else if (!string.Equals(_inspectedDetails?.Id, currentSelected.Id, StringComparison.Ordinal) ||
                 !string.Equals(_inspectedDetails?.AccountId, currentSelected.AccountId, StringComparison.OrdinalIgnoreCase) ||
                 _inspectedDataVersion != _controller.VaultDataVersion)
        {
            _ = LoadSelectedEntryIntoInspectorAsync(countsAsActivity: false);
        }
    }
}
