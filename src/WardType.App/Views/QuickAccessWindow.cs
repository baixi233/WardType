using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Avalonia.Controls.ApplicationLifetimes;
using WardType.App.Platform.Windows;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Platform;
using WardType.Core.Rules;

namespace WardType.App.Views;

/// <summary>
/// Floating Quick Access panel for finding and filling logins:
/// - Shows native target app icon, app name, window title, and UIPI / Browser smart hints.
/// - Unlocks inline with a Quick PIN or master password while retaining the captured target.
/// - Ranked candidates with localized source pills: 「本机记忆」「应用匹配」「标题匹配」「正则」「2FA」.
/// - Keyboard-first operation with configurable platform shortcuts and Enter/Escape.
/// </summary>
public sealed class QuickAccessWindow : Window
{
    private readonly AppController _controller;
    private readonly CapturedWindowTarget _target;
    private readonly CancellationTokenSource _fillCts = new();
    private bool _fillInFlight;

    private readonly Border _browserNoticeBadge;

    private readonly Border _lockedPane;
    private readonly TextBlock _unlockTitle;
    private readonly ComboBox _unlockAccountCombo;
    private readonly TextBox _unlockSecretBox;
    private readonly Button _unlockTogglePinBtn;
    private readonly Button _unlockBackToSearchBtn;
    private readonly Button _unlockSubmitBtn;
    private bool _unlockUsingPin;
    private bool _showingAdditionalUnlock;

    private readonly StackPanel _unlockedPane;
    private readonly Border _partialLockBanner;
    private readonly TextBlock _partialLockText;
    private readonly TextBox _searchBox;

    private sealed record UnlockAccountChoice(string Id, string Label);
    private readonly ListBox _candidatesList;
    private readonly TextBlock _emptyResultsText;
    private readonly ComboBox _presetCombo;
    private readonly CheckBox _rememberLocalCheck;
    private readonly Flyout _moreOptions;
    private readonly Button _bindWindowRuleBtn;
    private readonly Button _copyPasswordBtn;
    private readonly Button _fillPrimaryBtn;
    private readonly TextBlock _statusText;

    private List<RankedCandidate> _ranked = new();
    private readonly Avalonia.Threading.DispatcherTimer _searchDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private bool _submittingOrModal;
    private bool _isClosing;
    private DateTime _openedUtc = DateTime.UtcNow;

    internal event Action<Screen?, bool>? FillCompleted;

    /// <summary>Raised when auto-type aborted after typing had already started.</summary>
    internal event Action<Screen?, string>? FillFailed;

    /// <summary>Raised when the user requests opening the main window from the Quick Access header.</summary>
    internal event Action? OpenMainWindowRequested;

    public QuickAccessWindow(AppController controller, CapturedWindowTarget target)
    {
        _controller = controller;
        _target = target;
        _unlockUsingPin = controller.QuickUnlock.HasPinConfigured;
        var prefs = controller.Preferences;
        string copyKey = prefs.GetShortcutLabel(ShortcutIds.QuickCopyPassword);

        Title = I18n.Get("quick_access.wardtype_quick_access");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 716;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;

        PositionAboveTargetScreen();

        Bitmap? appBitmap = null;
        if (target.AppIconPng is { Length: > 0 } pngBytes)
        {
            try
            {
                using var ms = new MemoryStream(pngBytes, writable: false);
                appBitmap = new Bitmap(ms);
            }
            catch { }
        }
        if (appBitmap == null)
        {
            var extracted = Win32WindowPlatform.TryExtractExeIconBgra(target.Context.ExecutablePath);
            if (extracted is { } iconData)
                appBitmap = UiPalette.CreateBitmapFromBgra(iconData.Width, iconData.Height, iconData.BgraPixels);
        }

        Control appVisual = appBitmap != null
            ? new Image { Source = appBitmap, Width = 30, Height = 30 }
            : new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Background = UiPalette.AccentSoftBg,
                Child = UiIcons.Create(UiIcons.Bolt, 18, UiPalette.Accent)
            };

        var elevateBtn = UiControls.ActionButton(
            I18n.Get("quick_access.restart_as_admin_to_autofill"),
            UiIcons.Shield,
            danger: true,
            padding: new Thickness(10, 4));
        elevateBtn.IsVisible = StartupAndElevationService.IsSupported && !StartupAndElevationService.IsRunningAsAdministrator;
        elevateBtn.Click += async (_, _) =>
        {
            if (App.CurrentWindow is MainWindow main && main.BlockExitForUnsavedEdits()) return;
            if (StartupAndElevationService.TryRestartElevated(out var err))
            {
                if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    await _controller.PrepareForExitAsync();
                    if (App.CurrentWindow is MainWindow mw) mw.RequestRealExit();
                    _controller.Dispose();
                    desktop.Shutdown();
                }
            }
            else if (!string.IsNullOrEmpty(err))
            {
                _controller.ReportStatus(err);
            }
        };

        var macAccessibilityBtn = UiControls.ActionButton(
            I18n.Get("macos.open_accessibility_settings"),
            UiIcons.Shield,
            danger: true,
            padding: new Thickness(10, 4));
        bool macNeedsAccessibility = controller.Platform.CheckAccessibilityTrust?.Invoke() == false;
        var elevatedAlertBanner = new Border
        {
            Background = UiPalette.DangerBg,
            BorderBrush = UiPalette.DangerBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7),
            IsVisible = target.Context.IsElevated || macNeedsAccessibility,
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,10,Auto"),
                Children =
                {
                    new TextBlock
                    {
                        Text = macNeedsAccessibility
                            ? I18n.Format("macos.quick_access_permission_required", copyKey)
                            : I18n.Format("quick_access.elevated_app_press_ctrl_shift_c_copy_or", copyKey),
                        Foreground = UiPalette.DangerText,
                        FontSize = 12,
                        FontWeight = FontWeight.Medium,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new Border
                    {
                        [Grid.ColumnProperty] = 2,
                        Child = macNeedsAccessibility ? macAccessibilityBtn : elevateBtn,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        macAccessibilityBtn.Click += (_, _) =>
        {
            if (controller.Platform.CheckAccessibilityTrust?.Invoke() == true)
            {
                elevatedAlertBanner.IsVisible = false;
                controller.ReportStatus(I18n.Get("permissions.accessibility_ready"));
            }
            else if (controller.Platform.OpenAccessibilitySettings?.Invoke() == true)
            {
                Close();
            }
        };

        _browserNoticeBadge = UiControls.Pill(
            I18n.Get("quick_access.browser_use_browser_extension_sites"),
            UiPalette.AmberBg, UiPalette.AmberBorder, UiPalette.AmberText, 11);
        _browserNoticeBadge.IsVisible = target.Context.IsBrowser;

        var openMainBtn = UiControls.Accessible(
            new Button
            {
                Content = UiIcons.Create(UiIcons.ExternalLink, 14),
                Width = 30,
                Height = 30,
                MinHeight = 30,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand)
            },
            I18n.Get("tray.open_wardtype"));
        UiControls.WithSemiTheme(openMainBtn, "BorderlessButton");
        openMainBtn.Classes.Add("Tertiary");
        ToolTip.SetTip(openMainBtn, I18n.Get("tray.open_wardtype"));
        openMainBtn.Click += (_, _) =>
        {
            if (_submittingOrModal || _isClosing) return;
            Close();
            OpenMainWindowRequested?.Invoke();
        };

        var closeBtn = UiControls.ActionButton("Esc", borderless: true, padding: new Thickness(8, 4));
        closeBtn.Click += (_, _) => Close();

        var targetHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto,6,Auto,4,Auto"),
            Children =
            {
                appVisual,
                new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{I18n.Get("quick_access.target_app")}: {target.DisplayApp}",
                            FontSize = 11.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = UiPalette.Accent
                        },
                        new TextBlock
                        {
                            Text = target.DisplayTitle,
                            FontSize = 13.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = UiPalette.InkPrimary,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        }
                    }
                }
            }
        };
        var badgesRight = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _browserNoticeBadge }
        };
        Grid.SetColumn((Control)targetHeader.Children[1], 2);
        Grid.SetColumn(badgesRight, 4);
        Grid.SetColumn(openMainBtn, 6);
        Grid.SetColumn(closeBtn, 8);
        targetHeader.Children.Add(badgesRight);
        targetHeader.Children.Add(openMainBtn);
        targetHeader.Children.Add(closeBtn);

        // --- Inline Locked Pane ---
        _unlockTitle = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 14, Foreground = UiPalette.InkPrimary };
        _unlockAccountCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 35,
            IsVisible = false,
            DisplayMemberBinding = new Avalonia.Data.Binding(nameof(UnlockAccountChoice.Label))
        };
        _unlockAccountCombo.SelectionChanged += (_, _) =>
        {
            if (!_unlockUsingPin) SyncInlineUnlockTitleForAccount();
        };

        _unlockSecretBox = UiControls.PasswordBox(I18n.Get("quick_access.enter_master_password_press_enter"), height: 38);
        _unlockTogglePinBtn = UiControls.ActionButton(I18n.Get("security.switch_to_master_password"));
        _unlockBackToSearchBtn = UiControls.ActionButton(I18n.Get("accounts.back_to_search"));
        _unlockBackToSearchBtn.IsVisible = false;
        _unlockSubmitBtn = UiControls.ActionButton(I18n.Get("security.unlock_and_continue"), UiIcons.Unlock, primary: true);

        _unlockTogglePinBtn.Click += (_, _) =>
        {
            _unlockUsingPin = !_unlockUsingPin;
            _unlockSecretBox.Text = string.Empty;
            SyncInlineUnlockLabels();
            _unlockSecretBox.Focus();
        };
        _unlockBackToSearchBtn.Click += (_, _) =>
        {
            _showingAdditionalUnlock = false;
            SyncFullViewState();
            _searchBox?.Focus();
        };
        _unlockSubmitBtn.Click += async (_, _) => await InlineSecretUnlockAsync();
        _unlockSecretBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await InlineSecretUnlockAsync();
            }
        };

        var unlockActions = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,8,Auto") };
        Grid.SetColumn(_unlockTogglePinBtn, 0);
        Grid.SetColumn(_unlockBackToSearchBtn, 2);
        Grid.SetColumn(_unlockSubmitBtn, 4);
        unlockActions.Children.Add(_unlockTogglePinBtn);
        unlockActions.Children.Add(_unlockBackToSearchBtn);
        unlockActions.Children.Add(_unlockSubmitBtn);

        _lockedPane = new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 10,
                Children = { _unlockTitle, _unlockAccountCombo, _unlockSecretBox, unlockActions }
            }
        };

        // --- Unlocked Search & Candidates Pane ---
        _partialLockText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.AmberText,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var unlockRemainingBtn = UiControls.ActionButton(I18n.Get("accounts.unlock_more"), UiIcons.Unlock, padding: new Thickness(10, 4));
        unlockRemainingBtn.Click += (_, _) =>
        {
            _showingAdditionalUnlock = true;
            _unlockUsingPin = false; // Master password by default for unlocking remaining locked vault
            SyncFullViewState();
            _unlockSecretBox.Focus();
        };
        var partialGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        partialGrid.Children.Add(_partialLockText);
        Grid.SetColumn(unlockRemainingBtn, 2);
        partialGrid.Children.Add(unlockRemainingBtn);
        _partialLockBanner = new Border
        {
            Background = UiPalette.AmberBg,
            BorderBrush = UiPalette.AmberBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6),
            IsVisible = false,
            Child = partialGrid
        };

        _searchBox = UiControls.SearchBox(I18n.Get("quick_access.search_name_username_or_website_domain"), height: 40);
        _searchBox.FontSize = 14;
        _searchBox.CornerRadius = new CornerRadius(10);

        _candidatesList = UiControls.Accessible(new ListBox
        {
            Height = 232,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        }, I18n.Get("a11y.matching_logins"));
        _candidatesList.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<RankedCandidate>(BuildCandidateRow);

        _emptyResultsText = new TextBlock
        {
            Text = I18n.Get("quick_access.no_matching_login_items_found"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiPalette.InkMuted,
            Margin = new Thickness(0, 40),
            IsVisible = false
        };

        var listContainer = new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Child = new Grid { Children = { _candidatesList, _emptyResultsText } }
        };

        string fillSubmitKey = prefs.GetShortcutLabel(ShortcutIds.QuickFillSubmit);
        string bindKey = prefs.GetShortcutLabel(ShortcutIds.QuickBindRule);

        _presetCombo = UiControls.CreateFillPresetCombo(prefs);
        _presetCombo.Width = 232;
        _presetCombo.Height = 34;
        _presetCombo.SelectedValue = prefs.EffectiveDefaultFillPreset;

        _rememberLocalCheck = new CheckBox
        {
            Content = I18n.Get("quick_access.remember_item_device_only"),
            IsEnabled = !target.Context.IsBrowser && !string.IsNullOrWhiteSpace(target.Context.ExecutablePath),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };

        _bindWindowRuleBtn = UiControls.ActionButton(
            I18n.Get("quick_access.bind_window_sync_rule"),
            UiIcons.Crosshair, padding: new Thickness(10, 6), borderless: true);
        _bindWindowRuleBtn.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(_bindWindowRuleBtn, I18n.Format(
            "quick_access.bind_current_window_as_synced_desktop_rule_item",
            bindKey));
        _moreOptions = new Flyout
        {
            Content = new StackPanel
            {
                Spacing = 6,
                Children = { _rememberLocalCheck, _bindWindowRuleBtn }
            }
        };
        _bindWindowRuleBtn.Click += async (_, _) =>
        {
            _moreOptions.Hide();
            await OpenBindRuleEditorAsync();
        };
        var moreBtn = UiControls.ActionButton(I18n.Get("quick_access.more"));
        moreBtn.Flyout = _moreOptions;

        _copyPasswordBtn = UiControls.ActionButton(I18n.Get("quick_access.copy_pass"), UiIcons.Copy, padding: new Thickness(10, 6));
        ToolTip.SetTip(_copyPasswordBtn, I18n.Format(
            "quick_access.copy_password_auto_clear_clipboard_after_s",
            prefs.ClipboardClearSeconds,
            copyKey));
        _copyPasswordBtn.Click += async (_, _) => await CopySelectedSecretAsync(copyPassword: true);

        _fillPrimaryBtn = UiControls.ActionButton(FillActionLabel(SelectedFillPreset), UiIcons.Bolt, primary: true, padding: new Thickness(15, 7));
        var fillLabel = (TextBlock)((StackPanel)_fillPrimaryBtn.Content!).Children[1];
        _presetCombo.SelectionChanged += (_, _) => fillLabel.Text = FillActionLabel(SelectedFillPreset);
        _fillPrimaryBtn.Click += async (_, _) => await TriggerSelectedFillAsync(SelectedFillPreset);

        var controlsRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,8,Auto,*,Auto,8,Auto"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_presetCombo, 0);
        Grid.SetColumn(moreBtn, 2);
        Grid.SetColumn(_copyPasswordBtn, 4);
        Grid.SetColumn(_fillPrimaryBtn, 6);
        controlsRow.Children.Add(_presetCombo);
        controlsRow.Children.Add(moreBtn);
        controlsRow.Children.Add(_copyPasswordBtn);
        controlsRow.Children.Add(_fillPrimaryBtn);

        var shortcutHintBar = new TextBlock
        {
            Text = I18n.Format(
                "quick_access.keyboard_hint", fillSubmitKey, Preferences.FormatHotkey(HotkeyModifiers.None, 0x0D)),
            FontSize = 11,
            Foreground = UiPalette.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _unlockedPane = new StackPanel
        {
            Spacing = 10,
            Children = { _partialLockBanner, _searchBox, listContainer, controlsRow, shortcutHintBar }
        };

        _statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.InkSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _statusText.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty)
                ToolTip.SetTip(_statusText, _statusText.Text);
        };

        var headerDragHost = new Border
        {
            Background = Brushes.Transparent,
            Child = targetHeader
        };
        headerDragHost.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(headerDragHost).Properties.IsLeftButtonPressed) return;
            for (var c = e.Source as Control; c != null; c = c.Parent as Control)
                if (c is Button) return;
            BeginMoveDrag(e);
        };

        Content = new Border
        {
            Background = UiPalette.CardBg,
            BorderBrush = UiPalette.BorderStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(18, 12, 18, 26),
            Padding = new Thickness(18, 16),
            BoxShadow = BoxShadows.Parse("0 14 32 0 #300F172A, 0 2 8 0 #140F172A"),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    headerDragHost,
                    elevatedAlertBanner,
                    new Border { Height = 1, Background = UiPalette.BorderSubtle },
                    _lockedPane,
                    _unlockedPane,
                    _statusText
                }
            }
        };

        _searchDebounceTimer.Tick += (_, _) => FlushPendingSearch();
        _searchBox.TextChanged += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            if (_controller.Entries.Count > 200)
                _searchDebounceTimer.Start();
            else
                RefreshCandidateList();
        };
        _candidatesList.SelectionChanged += (_, _) => UpdateActionButtonsState();
        _candidatesList.DoubleTapped += async (_, e) =>
        {
            if (FindCandidateFromSource(e.Source) == null) return;
            e.Handled = true;
            await HandleCandidateDoubleTappedAsync(e.Source);
        };

        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        UiControls.TrackActivity(this, _controller.TouchActivity);

        _controller.StatusMessageChanged += OnControllerStatus;
        _controller.StateChanged += SyncFullViewState;

        Closing += (_, _) => _isClosing = true;

        Closed += (_, _) =>
        {
            _isClosing = true;
            _searchDebounceTimer.Stop();
            _fillCts.Cancel();
            // Never dispose the token source under a fill that is still unwinding: it would turn a
            // normal cancellation into an ObjectDisposedException. The fill disposes it when it ends.
            if (!_fillInFlight) _fillCts.Dispose();
            _controller.StatusMessageChanged -= OnControllerStatus;
            _controller.StateChanged -= SyncFullViewState;
        };

        Deactivated += (_, _) =>
        {
            if (!_controller.Preferences.HideQuickAccessOnBlur) return;
            if (_submittingOrModal || _isClosing || _moreOptions.IsOpen || _presetCombo.IsDropDownOpen || _unlockAccountCombo.IsDropDownOpen) return;
            if ((DateTime.UtcNow - _openedUtc).TotalMilliseconds < 180) return;

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!IsActive && IsVisible && !_submittingOrModal && !_isClosing &&
                    !_moreOptions.IsOpen && !_presetCombo.IsDropDownOpen && !_unlockAccountCombo.IsDropDownOpen &&
                    _controller.Preferences.HideQuickAccessOnBlur)
                {
                    Close();
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
        };

        SyncFullViewState();
        Opened += (_, _) =>
        {
            _openedUtc = DateTime.UtcNow;
            FocusAppropriateInput();
        };
    }

    private void FlushPendingSearch()
    {
        if (!_searchDebounceTimer.IsEnabled) return;
        _searchDebounceTimer.Stop();
        if (!_isClosing)
            RefreshCandidateList();
    }

    private RankedCandidate? SelectedCandidate => _candidatesList.SelectedItem as RankedCandidate;

    private void PositionAboveTargetScreen()
    {
        var screens = Screens;
        if (screens == null) return;

        Screen? targetScreen = null;
        if (_target.Bounds is { Width: > 0, Height: > 0 } bounds)
        {
            targetScreen = screens.ScreenFromPoint(new PixelPoint(
                (int)Math.Round(bounds.X + bounds.Width / 2),
                (int)Math.Round(bounds.Y + bounds.Height / 2)));
        }

        var screen = targetScreen ?? screens.Primary;
        if (screen == null) return;
        Position = ComputePanelPosition(_target.Bounds, screen.WorkingArea, screen.Scaling, Width);
    }

    /// <summary>
    /// Places the panel on the captured window's display: horizontally centred over the target window
    /// (clamped to the display's working area) and at the usual vertical offset. Without target bounds
    /// the panel keeps the previous behaviour and is centred on the display.
    /// </summary>
    internal static PixelPoint ComputePanelPosition(DesktopWindowBounds? targetBounds, PixelRect workingArea, double scaling, double panelWidth)
    {
        double effectiveScaling = scaling > 0 ? scaling : 1.0;
        int pxWidth = (int)(panelWidth * effectiveScaling);
        int maxX = Math.Max(workingArea.X, workingArea.Right - pxWidth);

        int x = workingArea.X + Math.Max(0, (workingArea.Width - pxWidth) / 2);
        if (targetBounds is { Width: > 0 } bounds)
        {
            double centerX = bounds.X + bounds.Width / 2;
            x = (int)Math.Round(centerX - pxWidth / 2.0);
        }

        x = Math.Clamp(x, workingArea.X, maxX);
        int y = workingArea.Y + (int)(workingArea.Height * 0.18);
        return new PixelPoint(x, y);
    }

    private void FocusAppropriateInput()
    {
        if (_controller.IsUnlocked)
            _searchBox.Focus();
        else
            _unlockSecretBox.Focus();
    }

    private void OnControllerStatus(string msg) => _statusText.Text = msg;

    private void SyncFullViewState()
    {
        bool unlocked = _controller.IsUnlocked;
        if (!unlocked || _controller.LockedSignedInAccounts.Count == 0)
            _showingAdditionalUnlock = false;

        bool showLocked = !unlocked || _showingAdditionalUnlock;
        _lockedPane.IsVisible = showLocked;
        _unlockedPane.IsVisible = !showLocked;

        if (showLocked)
        {
            SyncInlineUnlockLabels();
            _statusText.Text = _controller.AccountStatus == WardType.Core.Models.VaultStatus.SignedIn
                ? I18n.Get("quick_access.vault_locked_unlock_continue_autofill")
                : I18n.Get("quick_access.connect_bitwarden_account_main_window_first");
        }
        else
        {
            var remainingLocked = _controller.LockedSignedInAccounts;
            _partialLockBanner.IsVisible = remainingLocked.Count > 0;
            if (remainingLocked.Count > 0)
            {
                string names = string.Join(" / ", remainingLocked.Select(a => a.DisplayLabel));
                _partialLockText.Text = I18n.Format("accounts.locked_vault_s", names);
            }

            RefreshCandidateList();
            _statusText.Text = _target.Context.IsElevated
                ? I18n.Format("quick_access.note_target_runs_as_administrator_use_ctrl_shift",
                    _controller.Preferences.GetShortcutLabel(ShortcutIds.QuickCopyPassword))
                : I18n.Get("quick_access.focus_target_hint");
        }
    }

    private void SyncInlineUnlockTitleForAccount()
    {
        if (_unlockAccountCombo.SelectedItem is UnlockAccountChoice choice && _controller.FindAccount(choice.Id) is { } acc)
        {
            _unlockTitle.Text = _controller.HasMultipleAccounts
                ? I18n.Format("accounts.unlock_with_master_password", acc.DisplayLabel)
                : I18n.Get("quick_access.unlock_with_master_password");
        }
    }

    private void SyncInlineUnlockLabels()
    {
        var locked = _controller.LockedSignedInAccounts;
        bool signedIn = _controller.AccountStatus == WardType.Core.Models.VaultStatus.SignedIn && locked.Count > 0;
        _unlockSecretBox.IsVisible = signedIn;
        _unlockSubmitBtn.IsVisible = signedIn;
        _unlockBackToSearchBtn.IsVisible = _showingAdditionalUnlock && _controller.IsUnlocked;

        if (!signedIn)
        {
            _unlockAccountCombo.IsVisible = false;
            _unlockTitle.Text = I18n.Get("settings.not_signed_in_to_bitwarden");
            _unlockTogglePinBtn.IsVisible = false;
            return;
        }

        string? prevAccId = (_unlockAccountCombo.SelectedItem as UnlockAccountChoice)?.Id;
        var choices = locked.Select(a => new UnlockAccountChoice(a.Id, $"{a.DisplayLabel}  ({a.Server})")).ToList();
        _unlockAccountCombo.ItemsSource = choices;
        int idx = prevAccId != null ? choices.FindIndex(c => string.Equals(c.Id, prevAccId, StringComparison.OrdinalIgnoreCase)) : 0;
        _unlockAccountCombo.SelectedIndex = idx >= 0 ? idx : 0;

        bool hasPin = _controller.QuickUnlock.HasPinConfigured;
        if (!hasPin) _unlockUsingPin = false;

        _unlockAccountCombo.IsVisible = !_unlockUsingPin && choices.Count > 1;

        if (_unlockUsingPin)
        {
            int pinCount = _controller.QuickUnlock.EnrolledAccountCount;
            _unlockTitle.Text = pinCount > 1
                ? I18n.Format("accounts.enter_quick_pin_unlock_vaults", pinCount)
                : I18n.Get("quick_access.unlock_with_quick_pin");
        }
        else
        {
            SyncInlineUnlockTitleForAccount();
        }

        _unlockSecretBox.Watermark = _unlockUsingPin
            ? I18n.Get("quick_access.enter_quick_pin_press_enter")
            : I18n.Get("quick_access.enter_master_password_press_enter");
        _unlockTogglePinBtn.IsVisible = hasPin;
        _unlockTogglePinBtn.Content = new TextBlock
        {
            Text = _unlockUsingPin
                ? I18n.Get("quick_access.use_master_password")
                : I18n.Get("quick_access.use_quick_pin")
        };
    }

    private void RefreshCandidateList()
    {
        string? priorKey = SelectedCandidate?.Entry.CompositeKey;
        _ranked = _controller.Edition.Rank(
            _controller.Entries,
            _target.Context,
            _controller.Preferences.Bindings,
            _searchBox.Text);

        _candidatesList.ItemsSource = _ranked;
        _emptyResultsText.IsVisible = _ranked.Count == 0;

        if (_ranked.Count > 0)
        {
            int idx = priorKey != null ? _ranked.FindIndex(x => x.Entry.CompositeKey == priorKey) : 0;
            _candidatesList.SelectedIndex = idx >= 0 ? idx : 0;
        }
        UpdateActionButtonsState();
    }

    private void UpdateActionButtonsState()
    {
        bool hasSelection = _controller.IsUnlocked && SelectedCandidate != null && !_controller.IsBusy;
        _fillPrimaryBtn.IsEnabled = hasSelection;
        _bindWindowRuleBtn.IsEnabled = hasSelection;
        _copyPasswordBtn.IsEnabled = hasSelection;
    }

    private Control BuildCandidateRow(RankedCandidate? item, INameScope _)
    {
        if (item == null) return new Panel();

        var avatar = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = UiPalette.AvatarBrushFor(item.Entry.Name),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = item.Entry.Monogram,
                Foreground = Brushes.White,
                FontWeight = FontWeight.Bold,
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        string subtitle = item.Entry.Username;
        if (!string.IsNullOrEmpty(item.Entry.PrimaryWebsiteHost))
        {
            subtitle = string.IsNullOrEmpty(subtitle)
                ? item.Entry.PrimaryWebsiteHost
                : $"{subtitle} ({item.Entry.PrimaryWebsiteHost})";
        }

        var textCol = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 1,
            Children =
            {
                new TextBlock
                {
                    Text = item.Entry.Name,
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 13.5,
                    Foreground = UiPalette.InkPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                new TextBlock
                {
                    Text = string.IsNullOrEmpty(subtitle) ? I18n.Get("vault.no_username") : subtitle,
                    FontSize = 12,
                    Foreground = UiPalette.InkMuted,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        };

        var badges = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (_controller.HasMultipleAccounts && !string.IsNullOrEmpty(item.Entry.AccountLabel))
        {
            badges.Children.Add(UiControls.SemiTag(item.Entry.AccountLabel, item.Entry.AccountBadgeColor, 10.5));
        }

        if (item.PrimaryBadge != null)
        {
            string semiColor = item.Tier switch
            {
                MatchTier.LocalMemory => "Amber",
                MatchTier.ExactWindowTitle or MatchTier.RegexWindowTitle => "Blue",
                _ => "Green"
            };
            badges.Children.Add(UiControls.SemiTag(item.PrimaryBadge, semiColor, 11));
        }

        if (item.SecondaryBadge != null)
        {
            badges.Children.Add(UiControls.SemiTag(item.SecondaryBadge, "Purple", 11));
        }

        if (item.Entry.HasTotp)
        {
            badges.Children.Add(UiControls.SemiTag("2FA", "Grey", 10.5));
        }

        var rowGrid = new Grid
        {
            Background = Brushes.Transparent,
            ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto"),
            Margin = new Thickness(4, 2)
        };
        Grid.SetColumn(avatar, 0);
        Grid.SetColumn(textCol, 2);
        Grid.SetColumn(badges, 4);
        rowGrid.Children.Add(avatar);
        rowGrid.Children.Add(textCol);
        rowGrid.Children.Add(badges);
        return rowGrid;
    }

    private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_submittingOrModal || _moreOptions.IsOpen || _presetCombo.IsDropDownOpen || _unlockAccountCombo.IsDropDownOpen) return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_showingAdditionalUnlock && _controller.IsUnlocked)
            {
                _showingAdditionalUnlock = false;
                SyncFullViewState();
                _searchBox.Focus();
                return;
            }
            Close();
            return;
        }

        if (!_controller.IsUnlocked || _showingAdditionalUnlock) return;

        FlushPendingSearch();

        if (e.Key == Key.Down && _ranked.Count > 0)
        {
            e.Handled = true;
            _candidatesList.SelectedIndex = Math.Min(_ranked.Count - 1, _candidatesList.SelectedIndex + 1);
            return;
        }

        if (e.Key == Key.Up && _ranked.Count > 0)
        {
            e.Handled = true;
            _candidatesList.SelectedIndex = Math.Max(0, _candidatesList.SelectedIndex - 1);
            return;
        }

        if (SelectedCandidate == null) return;

        var prefs = _controller.Preferences;

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.QuickFillSubmit), e))
        {
            e.Handled = true;
            await TriggerSelectedFillAsync(FillPreset.FillAndSubmit);
            return;
        }

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            var focused = FocusManager?.GetFocusedElement();
            if (focused is Button { Flyout: not null } button && ReferenceEquals(button.Flyout, _moreOptions))
            {
                e.Handled = true;
                _moreOptions.ShowAt(button);
                return;
            }
            if (focused is ComboBox || focused is Button && !ReferenceEquals(focused, _fillPrimaryBtn))
                return;

            e.Handled = true;
            await TriggerSelectedFillAsync(SelectedFillPreset);
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.QuickTypeUsername), e))
        {
            e.Handled = true;
            await TriggerSelectedFillAsync(FillPreset.UsernameOnly);
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.QuickTypePassword), e))
        {
            e.Handled = true;
            await TriggerSelectedFillAsync(FillPreset.PasswordOnly);
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.QuickTypeTotp), e))
        {
            e.Handled = true;
            await TriggerSelectedFillAsync(FillPreset.TotpOnly);
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.QuickCopyPassword), e))
        {
            e.Handled = true;
            await CopySelectedSecretAsync(copyPassword: true);
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.QuickBindRule), e))
        {
            e.Handled = true;
            await OpenBindRuleEditorAsync();
        }
    }

    private async Task InlineSecretUnlockAsync()
    {
        if (_submittingOrModal) return;
        string secret = _unlockSecretBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(secret)) return;

        _submittingOrModal = true;
        _unlockSecretBox.IsEnabled = false;
        _unlockSubmitBtn.IsEnabled = false;
        string? failureMessage = null;
        void CaptureStatus(string message) => failureMessage = message;
        _controller.StatusMessageChanged += CaptureStatus;
        try
        {
            string? selectedAccountId = (_unlockAccountCombo.SelectedItem as UnlockAccountChoice)?.Id;
            bool ok = _unlockUsingPin
                ? await _controller.UnlockWithPinAsync(secret)
                : await _controller.UnlockWithMasterPasswordAsync(secret, selectedAccountId);

            _unlockSecretBox.Text = string.Empty;
            if (ok && _controller.IsUnlocked)
            {
                _showingAdditionalUnlock = false;
                SyncFullViewState();
                _searchBox.Focus();
            }
            else
            {
                SyncInlineUnlockLabels();
                // StateChanged resets _statusText to the generic locked hint; put the real failure back.
                string error = string.IsNullOrWhiteSpace(failureMessage)
                    ? _controller.LastStatusMessage
                    : failureMessage!;
                if (!string.IsNullOrWhiteSpace(error))
                    _statusText.Text = error;
                _unlockSecretBox.Focus();
            }
        }
        finally
        {
            _controller.StatusMessageChanged -= CaptureStatus;
            _unlockSecretBox.IsEnabled = true;
            _unlockSubmitBtn.IsEnabled = true;
            _submittingOrModal = false;
        }
    }

    private FillPreset SelectedFillPreset => _presetCombo.SelectedValue is FillPreset preset
        ? preset
        : _controller.Preferences.EffectiveDefaultFillPreset;

    private static string FillActionLabel(FillPreset preset) => preset switch
    {
        FillPreset.FillAndSubmit => I18n.Get("quick_access.action.fill_and_submit"),
        FillPreset.UsernameOnly => I18n.Get("quick_access.action.fill_username"),
        FillPreset.PasswordOnly => I18n.Get("quick_access.action.fill_password"),
        FillPreset.TotpOnly => I18n.Get("quick_access.action.fill_code"),
        FillPreset.StandardSequence => I18n.Get("quick_access.action.standard_fill"),
        _ => I18n.Get("quick_access.action.smart_fill")
    };

    internal async Task HandleCandidateDoubleTappedAsync(object? source)
    {
        var clicked = FindCandidateFromSource(source);
        if (clicked == null || _submittingOrModal || _isClosing) return;

        FlushPendingSearch();
        int idx = _ranked.FindIndex(x => x.Entry.CompositeKey == clicked.Entry.CompositeKey);
        if (idx < 0) return;

        _candidatesList.SelectedIndex = idx;
        await TriggerSelectedFillAsync(SelectedFillPreset);
    }

    private static RankedCandidate? FindCandidateFromSource(object? source)
    {
        for (var visual = source as Visual; visual != null; visual = visual.GetVisualParent())
        {
            if (visual is ListBoxItem item)
                return item.DataContext as RankedCandidate;
        }
        return null;
    }

    private async Task TriggerSelectedFillAsync(FillPreset preset)
    {
        FlushPendingSearch();
        var selected = SelectedCandidate;
        if (selected == null || _submittingOrModal || _isClosing) return;
        _submittingOrModal = true;
        _fillInFlight = true;
        try
        {
            nint? myHwnd = TryGetPlatformHandle()?.Handle;
            bool remember = _rememberLocalCheck.IsChecked == true && _rememberLocalCheck.IsEnabled;

            Opacity = 0;
            var result = await _controller.PerformAutoTypeAsync(
                _target,
                selected,
                preset,
                remember,
                myHwnd,
                _fillCts.Token,
                Clipboard);

            if (_isClosing) return;

            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (result != AutoTypeResult.Failed)
            {
                Close();
                FillCompleted?.Invoke(screen, result == AutoTypeResult.TotpCopied);
                return;
            }

            // Failure before any keystroke (focus could not be restored) keeps the panel open for a
            // retry. Once typing has started, restoring the panel would leave the same entry selected
            // and pressing Enter again would retype the username into whatever field is focused, so
            // close and report the error instead.
            if (_controller.LastAutoTypeStartedTyping)
            {
                string error = _controller.LastStatusMessage;
                if (string.IsNullOrWhiteSpace(error))
                    error = I18n.Get("auto_type.aborted_on_focus_loss");
                Close();
                FillFailed?.Invoke(screen, error);
                return;
            }

            if (IsVisible)
            {
                _statusText.Text = _controller.LastStatusMessage;
                Opacity = 1;
                Activate();
            }
        }
        catch (OperationCanceledException)
        {
            // The panel was closed or the vault locked mid-fill; the cancellation is expected.
        }
        finally
        {
            _submittingOrModal = false;
            _fillInFlight = false;
            if (_isClosing)
            {
                _fillCts.Dispose();
            }
            else if (Opacity == 0 && IsVisible)
            {
                // A failed or aborted fill must never leave an invisible but focused panel behind.
                Opacity = 1;
            }
        }
    }

    private async Task CopySelectedSecretAsync(bool copyPassword)
    {
        if (_submittingOrModal || _isClosing) return;
        FlushPendingSearch();
        var selected = SelectedCandidate;
        if (selected == null) return;

        var account = _controller.FindAccount(selected.Entry.AccountId);
        if (account?.IsUnlocked != true) return;
        var token = account.LifetimeToken;

        _submittingOrModal = true;
        try
        {
            var details = await _controller.LoadLoginDetailsAsync(selected.Entry.AccountId, selected.Entry.Id);
            if (details == null || _isClosing || !IsVisible) return;

            string value = copyPassword ? details.Password : details.Username;
            if (string.IsNullOrEmpty(value))
            {
                _statusText.Text = copyPassword
                    ? I18n.Get("quick_access.no_password_saved_on_item")
                    : I18n.Get("quick_access.no_username_saved_on_item");
                return;
            }

            if (Clipboard == null)
            {
                _statusText.Text = I18n.Get("quick_access.system_clipboard_is_unavailable");
                return;
            }

            if (!await _controller.ClipboardGuard.CopyEphemeralAsync(
                Clipboard,
                value,
                _controller.Preferences.ClipboardClearSeconds,
                token) || _isClosing || !IsVisible)
                return;

            _statusText.Text = copyPassword
                ? I18n.Format("vault.password_copied_clipboard_clears_s", _controller.Preferences.ClipboardClearSeconds)
                : I18n.Format("quick_access.username_copied_auto_clears_s", _controller.Preferences.ClipboardClearSeconds);
        }
        finally
        {
            _submittingOrModal = false;
        }
    }

    private async Task OpenBindRuleEditorAsync()
    {
        FlushPendingSearch();
        var selected = SelectedCandidate;
        if (selected == null || _submittingOrModal || _isClosing) return;

        _submittingOrModal = true;
        Topmost = false;
        try
        {
            var handles = new HashSet<nint>();
            if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) handles.Add(h);

            var dlg = new RuleEditorDialog(_controller, initialWindow: _target.Context, parentWindowHandles: handles);
            var createdRule = await dlg.ShowDialog<DesktopUriRule?>(this);
            if (_isClosing || !IsVisible) return;
            if (createdRule != null)
            {
                await _controller.MutateDesktopRulesAsync(
                    selected.Entry.AccountId,
                    selected.Entry.Id,
                    new[] { createdRule },
                    Array.Empty<string>());
                if (_isClosing || !IsVisible) return;
                RefreshCandidateList();
                _statusText.Text = I18n.Format(
                    "quick_access.window_rule_bound_synced",
                    selected.Entry.Name);
            }
        }
        finally
        {
            _submittingOrModal = false;
            if (!_isClosing && IsVisible)
            {
                Topmost = true;
                _openedUtc = DateTime.UtcNow;
                Activate();
                _searchBox.Focus();
            }
        }
    }
}
