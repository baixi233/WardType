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

/// <summary>Navigation rail: brand/status block, page buttons and the per-account switcher.</summary>
public sealed partial class MainWindow
{
    private Border BuildLeftRail(
        out TextBlock brandTagline,
        out Border stateDot,
        out TextBlock vaultTitle,
        out TextBlock vaultSub,
        out Button privilegeBadgeBtn,
        out TextBlock privilegeBadgeLabel,
        out Button vaultActionBtn,
        out TextBlock vaultActionLabel,
        out StackPanel railAccountsList,
        out Button navVault,
        out TextBlock navVaultLabel,
        out Button navCore,
        out TextBlock navCoreLabel,
        out Button navShortcuts,
        out TextBlock navShortcutsLabel,
        out Button navSettings,
        out TextBlock navSettingsLabel,
        out Button navAbout,
        out TextBlock navAboutLabel,
        out Label navAboutBadge,
        out Button navGenerator,
        out TextBlock navGeneratorLabel,
        out TextBlock bottomTitle,
        out TextBlock hotkeyLabel,
        out TextBlock changeHotkeyLabel)
    {
        var brandLogo = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = UiPalette.Accent,
            Child = UiIcons.Create(UiIcons.Shield, 19, Brushes.White)
        };

        var brandDragHost = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(6, OperatingSystem.IsMacOS() ? 22 : 6, 6, 14),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 11,
                Children =
                {
                    brandLogo,
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new TextBlock { Text = "WardType", FontSize = 16.5, FontWeight = FontWeight.Bold, Foreground = UiPalette.RailTextPrimary },
                            (brandTagline = new TextBlock { Text = I18n.Get("navigation.brand_tagline"), FontSize = 11, Foreground = UiPalette.RailTextMuted })
                        }
                    }
                }
            }
        };
        brandDragHost.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(brandDragHost).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        var brandRow = brandDragHost;

        stateDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = UiPalette.AmberText,
            VerticalAlignment = VerticalAlignment.Center
        };
        vaultTitle = new TextBlock { Text = I18n.Get("vault.status.locked"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = UiPalette.RailTextPrimary };
        vaultSub = new TextBlock { Text = I18n.Get("navigation.checking_status"), FontSize = 11, Foreground = UiPalette.RailTextMuted, TextTrimming = TextTrimming.CharacterEllipsis };
        vaultActionLabel = new TextBlock
        {
            Text = I18n.Get("navigation.connect_account"),
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        vaultActionBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 6),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = vaultActionLabel
        };
        UiControls.WithSemiTheme(vaultActionBtn, "SolidButton");
        vaultActionBtn.Classes.Add("Primary");
        vaultActionBtn.Click += async (_, _) => await PrimaryAccountOrUnlockActionAsync();

        privilegeBadgeLabel = new TextBlock
        {
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        privilegeBadgeBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(7, 2),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            IsVisible = false,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    UiIcons.Create(UiIcons.Shield, 11, UiPalette.AmberText),
                    privilegeBadgeLabel
                }
            }
        };
        privilegeBadgeBtn.Click += (_, _) => RequestMacAccessibility();

        railAccountsList = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 4, 0, 0),
            IsVisible = false
        };

        var statusCard = new Border
        {
            Background = UiPalette.RailCardBg,
            BorderBrush = UiPalette.RailBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            Margin = new Thickness(0, 0, 0, 14),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { stateDot, vaultTitle } },
                    privilegeBadgeBtn,
                    vaultSub,
                    vaultActionBtn,
                    railAccountsList
                }
            }
        };

        navVault = CreateRailNavButton(I18n.Get("navigation.vault"), UiIcons.Vault, () => SwitchPage(0), out navVaultLabel);
        navCore = CreateRailNavButton(I18n.Get("navigation.core_cli"), UiIcons.Cpu, () => SwitchPage(1), out navCoreLabel);
        navShortcuts = CreateRailNavButton(I18n.Get("shortcuts.shortcuts"), UiIcons.Keyboard, () => SwitchPage(2), out navShortcutsLabel);
        navSettings = CreateRailNavButton(I18n.Get("navigation.settings"), UiIcons.Settings, () => SwitchPage(3), out navSettingsLabel);
        // The tag only becomes visible with an update, which also sets its text to the version.
        navAboutBadge = UiControls.SemiTag(string.Empty, "Green", 10);
        navAboutBadge.IsVisible = false;
        navAbout = CreateRailNavButton(I18n.Get("updates.about_and_updates"), UiIcons.Info, () => SwitchPage(4), out navAboutLabel, navAboutBadge);
        navGenerator = CreateRailNavButton(I18n.Get("generator.password_generator"), UiIcons.Sparkles, () => OpenPasswordGenerator(), out navGeneratorLabel);

        bottomTitle = new TextBlock { Text = I18n.Get("navigation.global_auto_type"), FontSize = 11, Foreground = UiPalette.RailTextMuted };
        hotkeyLabel = new TextBlock
        {
            Text = _controller.Preferences.HotkeyLabel,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = UiPalette.RailTextPrimary
        };
        changeHotkeyLabel = new TextBlock
        {
            Text = I18n.Get("navigation.change_shortcut"),
            FontSize = 11.5
        };

        var changeHkBtn = new Button
        {
            Padding = new Thickness(0, 2),
            MinHeight = 20,
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = changeHotkeyLabel
        };
        UiControls.WithSemiTheme(changeHkBtn, "BorderlessButton");
        changeHkBtn.Classes.Add("Primary");
        changeHkBtn.Click += (_, _) => SwitchPage(2);

        var bottomCard = new Border
        {
            Background = UiPalette.RailCardBg,
            BorderBrush = UiPalette.RailBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    bottomTitle,
                    hotkeyLabel,
                    changeHkBtn
                }
            }
        };

        var railGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto")
        };
        Grid.SetRow(brandRow, 0);
        Grid.SetRow(statusCard, 1);
        var navStack = new StackPanel { Spacing = 4, Children = { navVault, navCore, navShortcuts, navSettings, navAbout, new Border { Height = 1, Background = UiPalette.RailBorder, Margin = new Thickness(6, 6) }, navGenerator } };
        Grid.SetRow(navStack, 2);
        Grid.SetRow(bottomCard, 3);
        railGrid.Children.Add(brandRow);
        railGrid.Children.Add(statusCard);
        railGrid.Children.Add(navStack);
        railGrid.Children.Add(bottomCard);

        return new Border
        {
            Background = UiPalette.RailBg,
            BorderBrush = UiPalette.RailBorder,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(14, 14),
            Child = railGrid
        };
    }

    private static bool HasInteractiveTopBarAncestor(Control? c)
    {
        while (c != null)
        {
            if (c is Button or RadioButton) return true;
            c = c.Parent as Control;
        }
        return false;
    }

    private void SyncQuickThemeRadios()
    {
        string mode = (_controller.Preferences.ThemeMode ?? "system").Trim().ToLowerInvariant();
        _suppressQuickThemeEvent = true;
        try
        {
            _themeLightRadio.IsChecked = mode == "light";
            _themeDarkRadio.IsChecked = mode == "dark";
            _themeSystemRadio.IsChecked = mode != "light" && mode != "dark";
        }
        finally
        {
            _suppressQuickThemeEvent = false;
        }
    }

    private void RefreshSettingsThemeCombo()
    {
        if (_themeCombo == null) return;
        _suppressThemeSelectionEvent = true;
        try
        {
            _themeCombo.SelectedIndex = _controller.Preferences.ThemeMode switch
            {
                "light" => 1,
                "dark" => 2,
                _ => 0
            };
        }
        finally
        {
            _suppressThemeSelectionEvent = false;
        }
    }

    private static Button CreateRailNavButton(string text, string iconData, Action onClick, out TextBlock labelControl, Control? trailingBadge = null)
    {
        var icon = UiIcons.Create(iconData, 16);
        labelControl = new TextBlock
        {
            Text = text,
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };

        Control content;
        if (trailingBadge != null)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,10,*,Auto") };
            grid.Children.Add(icon);
            Grid.SetColumn(labelControl, 2);
            grid.Children.Add(labelControl);
            Grid.SetColumn(trailingBadge, 3);
            grid.Children.Add(trailingBadge);
            content = grid;
        }
        else
        {
            content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { icon, labelControl }
            };
        }

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = content
        };
        UiControls.WithSemiTheme(btn, "BorderlessButton");
        btn.Classes.Add("Tertiary");
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void RefreshAccountFilterItems()
    {
        bool show = _controller.HasMultipleAccounts && _controller.IsUnlocked;
        _accountFilterCombo.IsVisible = show;
        if (!show)
        {
            _selectedAccountFilter = null;
            _accountFilterSignature = null;
            return;
        }

        string sig = $"{I18n.ActiveCode}|" + string.Join("|", _controller.UnlockedAccounts.Select(a => $"{a.Id}:{a.DisplayLabel}"));
        if (string.Equals(_accountFilterSignature, sig, StringComparison.Ordinal))
            return;
        _accountFilterSignature = sig;

        _suppressAccountFilterEvent = true;
        try
        {
            var items = new List<AccountFilterItem>
            {
                new(null, I18n.Get("accounts.all_vaults"))
            };
            foreach (var acc in _controller.UnlockedAccounts)
            {
                items.Add(new AccountFilterItem(acc.Id, acc.DisplayLabel));
            }
            _accountFilterCombo.ItemsSource = items;

            int idx = 0;
            if (_selectedAccountFilter != null)
            {
                idx = items.FindIndex(x => string.Equals(x.AccountId, _selectedAccountFilter, StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                {
                    _selectedAccountFilter = null;
                    idx = 0;
                }
            }
            _accountFilterCombo.SelectedIndex = idx;
        }
        finally
        {
            _suppressAccountFilterEvent = false;
        }
    }

    private void RefreshFolderFilterItems()
    {
        var sourceFolders = _selectedAccountFilter != null
            ? _controller.GetFoldersForAccount(_selectedAccountFilter)
            : _controller.Folders;
        bool prefixAccount = _selectedAccountFilter == null && _controller.UnlockedAccountCount > 1;
        var ordered = sourceFolders.OrderBy(x => x.AccountLabel, StringComparer.CurrentCultureIgnoreCase)
                                   .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                                   .ToList();
        string sig = $"{I18n.ActiveCode}|{_selectedAccountFilter}|{prefixAccount}|" +
                     string.Join("|", ordered.Select(f => $"{f.AccountId}:{f.Id}:{f.AccountLabel}:{f.Name}"));
        if (string.Equals(_folderFilterSignature, sig, StringComparison.Ordinal))
            return;
        _folderFilterSignature = sig;

        _suppressFolderFilterEvent = true;
        try
        {
            var items = new List<FolderFilterItem>
            {
                new(null, I18n.Get("vault.all_folders")),
                new(string.Empty, I18n.Get("vault.no_folder"))
            };
            foreach (var f in ordered)
            {
                string key = $"{f.AccountId}:{f.Id}";
                string label = prefixAccount && !string.IsNullOrEmpty(f.AccountLabel)
                    ? $"[{f.AccountLabel}] {f.Name}"
                    : f.Name;
                items.Add(new FolderFilterItem(key, label));
            }
            _folderFilterCombo.ItemsSource = items;

            int idx = 0;
            if (_selectedFolderFilter != null)
            {
                idx = items.FindIndex(x => string.Equals(x.FolderKey, _selectedFolderFilter, StringComparison.Ordinal));
                if (idx < 0)
                {
                    _selectedFolderFilter = null;
                    idx = 0;
                }
            }
            _folderFilterCombo.SelectedIndex = idx;
        }
        finally
        {
            _suppressFolderFilterEvent = false;
        }
    }

    private void RefreshRailAccountsList()
    {
        bool show = _controller.AccountProfiles.Count > 1 && !_controller.IsInitializing;
        _railAccountsList.IsVisible = show;
        if (!show)
        {
            _railAccountsList.Children.Clear();
            _railAccountsSignature = null;
            return;
        }

        string sig = $"{I18n.ActiveCode}|{_controller.IsProActive}|" + string.Join("|", _controller.AccountProfiles.Select(p =>
        {
            var s = _controller.FindAccount(p.Id);
            return $"{p.Id}:{p.GetDisplayLabel()}:{(s == null ? -1 : (int)s.Status)}:{s?.IsUnlocked == true}:{s?.IsBusy == true}";
        }));
        if (string.Equals(_railAccountsSignature, sig, StringComparison.Ordinal))
            return;
        _railAccountsSignature = sig;

        _railAccountsList.Children.Clear();

        foreach (var profile in _controller.AccountProfiles)
        {
            var session = _controller.FindAccount(profile.Id);
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                VerticalAlignment = VerticalAlignment.Center,
                Background = session == null ? UiPalette.InkMuted
                    : session.IsUnlocked ? UiPalette.EmeraldText
                    : session.Status == VaultStatus.SignedIn ? UiPalette.AmberText : UiPalette.DangerText
            };

            var nameText = new TextBlock
            {
                Text = profile.GetDisplayLabel(),
                FontSize = 11.5,
                Foreground = UiPalette.RailTextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,6,*,4,Auto") };
            Grid.SetColumn(dot, 0);
            Grid.SetColumn(nameText, 2);
            rowGrid.Children.Add(dot);
            rowGrid.Children.Add(nameText);
            Control railAction;
            if (session == null)
            {
                railAction = UiControls.SemiTag(AccountInactiveLabel(), "Grey", 10);
            }
            else
            {
                string actionLabel = session.IsUnlocked
                    ? I18n.Get("accounts.lock")
                    : session.Status == VaultStatus.SignedIn
                        ? I18n.Get("security.unlock")
                        : I18n.Get("accounts.sign_in");
                var miniBtn = new Button
                {
                    Content = new TextBlock { Text = actionLabel, FontSize = 10.5 },
                    Padding = new Thickness(6, 2),
                    MinHeight = 20,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    IsEnabled = !session.IsBusy
                };
                UiControls.WithSemiTheme(miniBtn, "BorderlessButton");
                miniBtn.Classes.Add(session.IsUnlocked ? "Tertiary" : "Primary");
                miniBtn.Click += async (_, _) =>
                {
                    if (session.IsUnlocked)
                        _controller.LockAccount(session.Id);
                    else if (session.Status == VaultStatus.SignedIn)
                        await OpenUnlockDialogAsync(session.Id);
                    else
                        await OpenAccountLoginFormAsync(session.Id, createNewAccount: false);
                };

                if (_controller.IsProActive)
                    railAction = miniBtn;
                else
                    railAction = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        Children = { UiControls.SemiTag(AccountInUseLabel(), "Blue", 10), miniBtn }
                    };
            }
            Grid.SetColumn(railAction, 4);
            rowGrid.Children.Add(railAction);
            _railAccountsList.Children.Add(rowGrid);
        }
    }
}
