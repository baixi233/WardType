using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Controls.ApplicationLifetimes;
using WardType.App.Platform.MacOS;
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
/// - Full keyboard-first operation: Enter, Ctrl+Enter, Ctrl+U, Ctrl+P, Ctrl+T, Ctrl+Shift+C, Ctrl+B, Esc.
/// </summary>
public sealed class QuickAccessWindow : Window
{
    private readonly AppController _controller;
    private readonly CapturedWindowTarget _target;
    private readonly CancellationTokenSource _fillCts = new();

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
    private bool _submittingOrModal;
    private bool _isClosing;
    private DateTime _openedUtc = DateTime.UtcNow;

    public QuickAccessWindow(AppController controller, CapturedWindowTarget target)
    {
        _controller = controller;
        _target = target;
        _unlockUsingPin = controller.QuickUnlock.HasPinConfigured;

        Title = I18n.S("WardType 快捷填充", "WardType Quick Access");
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
            I18n.S("以管理员身份重启以支持填充", "Restart as Admin to Autofill"),
            UiIcons.Shield,
            danger: true,
            padding: new Thickness(10, 4));
        elevateBtn.IsVisible = StartupAndElevationService.IsSupported && !StartupAndElevationService.IsRunningAsAdministrator;
        elevateBtn.Click += async (_, _) =>
        {
            if (StartupAndElevationService.TryRestartElevated(out var err))
            {
                if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    await _controller.PrepareForExitAsync();
                    if (desktop.MainWindow is MainWindow mw) mw.RequestRealExit();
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
            I18n.S("前往辅助功能授权", "Grant Accessibility"),
            UiIcons.Shield,
            danger: true,
            padding: new Thickness(10, 4));
        macAccessibilityBtn.Click += (_, _) =>
        {
            MacOsWindowPlatform.OpenAccessibilitySettings();
            Close();
        };

        bool macNeedsAccessibility = OperatingSystem.IsMacOS() && !MacOsWindowPlatform.IsAccessibilityTrusted();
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
                            ? I18n.S("未授予 macOS「辅助功能」权限 · 授权后即可读取窗口标题并自动填充，或按 Ctrl+Shift+C 安全复制", "macOS Accessibility Permission Required · Grant access for Auto-Type & window titles, or press Ctrl+Shift+C to copy")
                            : I18n.S("管理员窗口 · 建议按 Ctrl+Shift+C 安全复制，或提权后自动填充", "Elevated App · Press Ctrl+Shift+C to Copy, or Restart as Admin"),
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

        _browserNoticeBadge = UiControls.Pill(
            I18n.S("浏览器 · 网页推荐用官方扩展", "Browser · Use Browser Extension for Sites"),
            UiPalette.AmberBg, UiPalette.AmberBorder, UiPalette.AmberText, 11);
        _browserNoticeBadge.IsVisible = target.Context.IsBrowser;

        var closeBtn = UiControls.ActionButton("Esc", borderless: true, padding: new Thickness(8, 4));
        closeBtn.Click += (_, _) => Close();

        var targetHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto,6,Auto"),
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
                            Text = $"{I18n.S("目标应用", "Target App")}  ·  {target.DisplayApp}",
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
        Grid.SetColumn(closeBtn, 6);
        targetHeader.Children.Add(badgesRight);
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

        _unlockSecretBox = UiControls.PasswordBox(I18n.S("输入主密码按 Enter…", "Enter Master Password and press Enter…"), height: 38);
        _unlockTogglePinBtn = UiControls.ActionButton(I18n.S("切换主密码", "Master Password"));
        _unlockBackToSearchBtn = UiControls.ActionButton(I18n.S("返回检索", "Back to Search"));
        _unlockBackToSearchBtn.IsVisible = false;
        _unlockSubmitBtn = UiControls.ActionButton(I18n.S("解锁并继续", "Unlock"), UiIcons.Unlock, primary: true);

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
        var unlockRemainingBtn = UiControls.ActionButton(I18n.S("解锁更多", "Unlock More"), UiIcons.Unlock, padding: new Thickness(10, 4));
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

        _searchBox = UiControls.SearchBox(I18n.S("搜索名称、用户名或网站域名…", "Search name, username, or website domain…"), height: 40);
        _searchBox.FontSize = 14;
        _searchBox.CornerRadius = new CornerRadius(10);

        _candidatesList = new ListBox
        {
            Height = 232,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        _candidatesList.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<RankedCandidate>(BuildCandidateRow);

        _emptyResultsText = new TextBlock
        {
            Text = I18n.S("没有匹配的登录条目。", "No matching login items found."),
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

        var prefs = controller.Preferences;
        string fillSubmitKey = prefs.GetShortcutLabel(ShortcutIds.QuickFillSubmit);
        string userKey = prefs.GetShortcutLabel(ShortcutIds.QuickTypeUsername);
        string passKey = prefs.GetShortcutLabel(ShortcutIds.QuickTypePassword);
        string totpKey = prefs.GetShortcutLabel(ShortcutIds.QuickTypeTotp);
        string copyKey = prefs.GetShortcutLabel(ShortcutIds.QuickCopyPassword);
        string bindKey = prefs.GetShortcutLabel(ShortcutIds.QuickBindRule);

        _presetCombo = new ComboBox { Width = 192, Height = 34 };
        _presetCombo.Items.Add(I18n.S("智能填充（用户 → 密码）", "Smart Fill (User → Pass)"));
        _presetCombo.Items.Add(I18n.S("填充并登录（附 Enter）", "Fill & Submit (Enter)"));
        _presetCombo.Items.Add(I18n.Format("只填用户名 ({0})", "Username Only ({0})", userKey));
        _presetCombo.Items.Add(I18n.Format("只填密码 ({0})", "Password Only ({0})", passKey));
        _presetCombo.Items.Add(I18n.Format("只填验证码 ({0})", "TOTP Only ({0})", totpKey));
        _presetCombo.Items.Add(I18n.S("基础填充（用户 → 密码）", "Standard Fill (User → Pass)",
            "基本填寫（使用者 → 密碼）", "標準入力（ユーザー名 → パスワード）"));
        _presetCombo.SelectedIndex = prefs.AutoSubmitEnter ? 1 : 0;

        _rememberLocalCheck = new CheckBox
        {
            Content = I18n.S("记住此条目（仅本机）", "Remember This Item (This Device Only)",
                "記住此項目（僅本機）", "この項目を記憶（この端末のみ）"),
            IsEnabled = !target.Context.IsBrowser && !string.IsNullOrWhiteSpace(target.Context.ExecutablePath),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };

        _bindWindowRuleBtn = UiControls.ActionButton(
            I18n.S("关联窗口（同步规则）", "Bind Window (Sync Rule)", "關聯視窗（同步規則）", "ウィンドウに関連付け（同期）"),
            UiIcons.Crosshair, padding: new Thickness(10, 6), borderless: true);
        _bindWindowRuleBtn.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(_bindWindowRuleBtn, I18n.Format(
            "把当前捕获的窗口添加为该条目的同步桌面规则 ({0})",
            "Bind current window as a synced desktop rule for this item ({0})",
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
        var moreBtn = UiControls.ActionButton(I18n.S("更多", "More", "更多", "その他"));
        moreBtn.Flyout = _moreOptions;

        _copyPasswordBtn = UiControls.ActionButton(I18n.S("复制密码", "Copy Pass"), UiIcons.Copy, padding: new Thickness(10, 6));
        ToolTip.SetTip(_copyPasswordBtn, I18n.Format(
            "复制密码并在 {0} 秒后自动清空剪贴板 ({1})",
            "Copy password and auto-clear clipboard after {0}s ({1})",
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
                "Enter 执行所选模式  ·  ↑↓ 切换条目  ·  {0} 填充并提交",
                "Enter runs the selected mode  ·  ↑↓ selects an item  ·  {0} fills and submits", fillSubmitKey),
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

        _searchBox.TextChanged += (_, _) => RefreshCandidateList();
        _candidatesList.SelectionChanged += (_, _) => UpdateActionButtonsState();
        _candidatesList.DoubleTapped += async (_, _) =>
        {
            if (SelectedCandidate != null)
                await TriggerSelectedFillAsync(SelectedFillPreset);
        };

        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        _controller.StatusMessageChanged += OnControllerStatus;
        _controller.StateChanged += SyncFullViewState;

        Closing += (_, _) => _isClosing = true;

        Closed += (_, _) =>
        {
            _isClosing = true;
            _fillCts.Cancel();
            _fillCts.Dispose();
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

    private RankedCandidate? SelectedCandidate => _candidatesList.SelectedItem as RankedCandidate;

    private void PositionAboveTargetScreen()
    {
        var screen = Screens.Primary;
        if (screen != null)
        {
            var area = screen.WorkingArea;
            double scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
            int pxWidth = (int)(Width * scaling);
            int x = area.X + Math.Max(0, (area.Width - pxWidth) / 2);
            int y = area.Y + (int)(area.Height * 0.18);
            Position = new PixelPoint(x, y);
        }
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
                ? I18n.S("保管库当前已锁定，验证后将直接返回此填充面板。", "Vault is locked. Unlock to continue autofill.")
                : I18n.S("请先在 WardType 主窗口连接 Bitwarden 账号。", "Connect your Bitwarden account in the main window first.");
        }
        else
        {
            var remainingLocked = _controller.LockedSignedInAccounts;
            _partialLockBanner.IsVisible = remainingLocked.Count > 0;
            if (remainingLocked.Count > 0)
            {
                string names = string.Join(" / ", remainingLocked.Select(a => a.DisplayLabel));
                _partialLockText.Text = I18n.Format("仍有未解锁保管库：{0}", "Locked vault(s): {0}", names);
            }

            RefreshCandidateList();
            _statusText.Text = _target.Context.IsElevated
                ? I18n.S("提示：目标窗口为管理员权限，建议使用 Ctrl+Shift+C 安全复制密码。", "Note: Target runs as Administrator. Use Ctrl+Shift+C to copy password.")
                : I18n.S("请确认目标输入框已有光标，按 Enter 执行自动输入。", "Ensure target input field is focused, then press Enter to autofill.");
        }
    }

    private void SyncInlineUnlockTitleForAccount()
    {
        if (_unlockAccountCombo.SelectedItem is UnlockAccountChoice choice && _controller.FindAccount(choice.Id) is { } acc)
        {
            _unlockTitle.Text = _controller.HasMultipleAccounts
                ? I18n.Format("输入「{0}」主密码解锁", "Unlock '{0}' with Master Password", acc.DisplayLabel)
                : I18n.S("输入 Bitwarden 主密码解锁", "Unlock with Master Password");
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
            _unlockTitle.Text = I18n.S("尚未登录 Bitwarden 账号", "Not Signed In to Bitwarden");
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
                ? I18n.Format("输入快捷 PIN 并行解锁（{0} 个保管库）", "Enter Quick PIN to Unlock {0} Vaults", pinCount)
                : I18n.S("输入快捷 PIN 解锁", "Unlock with Quick PIN");
        }
        else
        {
            SyncInlineUnlockTitleForAccount();
        }

        _unlockSecretBox.Watermark = _unlockUsingPin
            ? I18n.S("输入快捷 PIN 按 Enter…", "Enter Quick PIN and press Enter…")
            : I18n.S("输入主密码按 Enter…", "Enter Master Password and press Enter…");
        _unlockTogglePinBtn.IsVisible = hasPin;
        _unlockTogglePinBtn.Content = new TextBlock
        {
            Text = _unlockUsingPin
                ? I18n.S("改用主密码", "Master Password")
                : I18n.S("改用快捷 PIN", "Use Quick PIN")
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
                : $"{subtitle}  ·  {item.Entry.PrimaryWebsiteHost}";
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
                    Text = string.IsNullOrEmpty(subtitle) ? I18n.S("（无用户名）", "(No username)") : subtitle,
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
                _unlockSecretBox.Focus();
            }
        }
        finally
        {
            _unlockSecretBox.IsEnabled = true;
            _unlockSubmitBtn.IsEnabled = true;
            _submittingOrModal = false;
        }
    }

    private FillPreset SelectedFillPreset => (FillPreset)Math.Max(_presetCombo.SelectedIndex, 0);

    private static string FillActionLabel(FillPreset preset) => preset switch
    {
        FillPreset.FillAndSubmit => I18n.S("填充并登录 ↵", "Fill & Submit ↵", "填寫並登入 ↵", "入力して送信 ↵"),
        FillPreset.UsernameOnly => I18n.S("只填用户名 ↵", "Fill Username ↵", "只填使用者名稱 ↵", "ユーザー名のみ入力 ↵"),
        FillPreset.PasswordOnly => I18n.S("只填密码 ↵", "Fill Password ↵", "只填密碼 ↵", "パスワードのみ入力 ↵"),
        FillPreset.TotpOnly => I18n.S("只填验证码 ↵", "Fill Code ↵", "只填驗證碼 ↵", "認証コードのみ入力 ↵"),
        FillPreset.StandardSequence => I18n.S("基础填充 ↵", "Standard Fill ↵", "基本填寫 ↵", "標準入力 ↵"),
        _ => I18n.S("智能填充 ↵", "Smart Fill ↵", "智慧填寫 ↵", "スマート入力 ↵")
    };

    private async Task TriggerSelectedFillAsync(FillPreset preset)
    {
        var selected = SelectedCandidate;
        if (selected == null || _submittingOrModal) return;
        _submittingOrModal = true;
        try
        {
            nint? myHwnd = TryGetPlatformHandle()?.Handle;
            bool remember = _rememberLocalCheck.IsChecked == true && _rememberLocalCheck.IsEnabled;

            Opacity = 0;
            bool ok = await _controller.PerformAutoTypeAsync(
                _target,
                selected,
                preset,
                remember,
                myHwnd,
                _fillCts.Token,
                Clipboard);

            if (ok)
            {
                Close();
                return;
            }

            if (IsVisible)
            {
                _statusText.Text = _controller.LastStatusMessage;
                Opacity = 1;
                Activate();
            }
        }
        finally
        {
            _submittingOrModal = false;
        }
    }

    private async Task CopySelectedSecretAsync(bool copyPassword)
    {
        var selected = SelectedCandidate;
        if (selected == null) return;

        var account = _controller.FindAccount(selected.Entry.AccountId);
        if (account?.IsUnlocked != true) return;
        var token = account.LifetimeToken;
        var details = await _controller.LoadLoginDetailsAsync(selected.Entry.AccountId, selected.Entry.Id);
        if (details == null) return;

        string value = copyPassword ? details.Password : details.Username;
        if (string.IsNullOrEmpty(value))
        {
            _statusText.Text = copyPassword
                ? I18n.S("该条目没有保存密码。", "No password saved on this item.")
                : I18n.S("该条目没有保存用户名。", "No username saved on this item.");
            return;
        }

        if (Clipboard == null)
        {
            _statusText.Text = I18n.S("当前环境无法访问系统剪贴板。", "System clipboard is unavailable.");
            return;
        }

        if (!await _controller.ClipboardGuard.CopyEphemeralAsync(
            Clipboard,
            value,
            _controller.Preferences.ClipboardClearSeconds,
            token))
            return;

        _statusText.Text = copyPassword
            ? I18n.Format("已复制密码（{0} 秒后自动清空剪贴板）。", "Password copied (auto-clears in {0}s).", _controller.Preferences.ClipboardClearSeconds)
            : I18n.Format("已复制用户名（{0} 秒后自动清空剪贴板）。", "Username copied (auto-clears in {0}s).", _controller.Preferences.ClipboardClearSeconds);
    }

    private async Task OpenBindRuleEditorAsync()
    {
        var selected = SelectedCandidate;
        if (selected == null || _submittingOrModal) return;

        _submittingOrModal = true;
        Topmost = false;
        try
        {
            var handles = new HashSet<nint>();
            if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) handles.Add(h);

            var dlg = new RuleEditorDialog(_controller, initialWindow: _target.Context, parentWindowHandles: handles);
            var createdRule = await dlg.ShowDialog<DesktopUriRule?>(this);
            if (createdRule != null)
            {
                await _controller.MutateDesktopRulesAsync(
                    selected.Entry.AccountId,
                    selected.Entry.Id,
                    new[] { createdRule },
                    Array.Empty<string>());
                RefreshCandidateList();
                _statusText.Text = I18n.Format(
                    "已为「{0}」绑定当前窗口规则并同步。",
                    "Window rule bound to '{0}' and synced.",
                    selected.Entry.Name);
            }
        }
        finally
        {
            Topmost = true;
            _openedUtc = DateTime.UtcNow;
            Activate();
            _submittingOrModal = false;
            _searchBox.Focus();
        }
    }
}
