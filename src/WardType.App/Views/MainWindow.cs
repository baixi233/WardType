using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WardType.App.Platform.MacOS;
using WardType.App.Platform.Windows;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.CoreManagement;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Core.Security;
using WardType.Core.Vault;

namespace WardType.App.Views;

/// <summary>
/// Primary desktop shell with a navigation rail and three workspaces:
/// 1. Master-Detail Vault Browser (instant search, live 30s TOTP indicator, direct Drag-to-Detect rule binding)
/// 2. Official Bitwarden CLI Core Manager (GitHub release feed, HTTPS mirror routing, SHA-256 &amp; Authenticode check)
/// 3. Preferences &amp; Security (single-language pack i18n switcher, interactive hotkey recorder, Quick PIN / Windows Hello enrollment, Auto-Type tuning)
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly AppController _controller;
    private readonly DispatcherTimer _totpTimer;
    private QuickAccessWindow? _activeQuickAccess;
    private Window? _activeSensitiveDialog;
    private bool _allowRealClose;

    // Navigation & Rail
    private readonly Border _vaultStateDot;
    private readonly TextBlock _railVaultTitle;
    private readonly TextBlock _railVaultSub;
    private readonly Button _railPrivilegeBadgeBtn;
    private readonly TextBlock _railPrivilegeBadgeLabel;
    private readonly Button _railVaultActionBtn;
    private readonly TextBlock _railVaultActionLabel;
    private readonly StackPanel _railAccountsList;
    private readonly Button _navVaultBtn;
    private readonly TextBlock _navVaultLabel;
    private readonly Button _navCoreBtn;
    private readonly TextBlock _navCoreLabel;
    private readonly Button _navShortcutsBtn;
    private readonly TextBlock _navShortcutsLabel;
    private readonly Button _navSettingsBtn;
    private readonly TextBlock _navSettingsLabel;
    private readonly Button _navAboutBtn;
    private readonly TextBlock _navAboutLabel;
    private readonly Label _navAboutBadge;
    private readonly Button _navGeneratorBtn;
    private readonly TextBlock _navGeneratorLabel;
    private readonly TextBlock _railBottomTitle;
    private readonly TextBlock _railHotkeyLabel;
    private readonly TextBlock _railChangeHotkeyLabel;
    private int _activePageIndex; // 0=Vault, 1=Core, 2=Shortcuts, 3=Settings, 4=About

    // Pages & Integrated Title Bar
    private readonly Grid _vaultPage;
    private readonly ScrollViewer _corePage;
    private readonly ScrollViewer _shortcutsPage;
    private readonly ScrollViewer _settingsPage;
    private readonly ScrollViewer _aboutPage;
    private readonly TextBlock _topBarBreadcrumb;
    private readonly RadioButton _themeLightRadio;
    private readonly RadioButton _themeDarkRadio;
    private readonly RadioButton _themeSystemRadio;
    private bool _suppressQuickThemeEvent;
    private readonly PathIcon _winMaxIcon;
    private readonly Border _footerStatusDot;
    private readonly TextBlock _footerStatusText;
    private readonly DispatcherTimer _footerToastTimer;
    private string _steadyFooterStatus = string.Empty;
    private bool _isSavingServerUrl;

    // Vault Master-Detail Controls
    private TextBlock _vaultMasterHeaderTitle = null!;
    private readonly TextBox _vaultSearchBox;
    private readonly RadioButton _filterAllBtn;
    private readonly RadioButton _filterFavBtn;
    private readonly RadioButton _filterRulesBtn;
    private readonly ComboBox _accountFilterCombo;
    private readonly ComboBox _folderFilterCombo;
    private int _activeFilterCategory; // 0=All, 1=Favorites, 2=WithRules
    private bool _suppressFilterRadioEvent;
    private string? _selectedAccountFilter; // null=All accounts, id=specific account
    private bool _suppressAccountFilterEvent;
    private string? _selectedFolderFilter; // null=All folders, ""=No folder, "accId:folderId"=specific folder
    private bool _suppressFolderFilterEvent;
    private Button _newEntryBtn;
    private Button _syncVaultBtn;
    private StackPanel _vaultToolbarBtns = null!;
    private readonly ListBox _entriesListBox;
    private readonly TextBlock _listEmptyHint;
    private readonly Panel _inspectorHost;

    private sealed record AccountFilterItem(string? AccountId, string Label);
    private sealed record FolderFilterItem(string? FolderKey, string Label);

    // Live Inspector State
    private LoginDetails? _inspectedDetails;
    private long _inspectedDataVersion = -1;
    private bool _inspectorPasswordVisible;
    private TextBlock? _loadingStatusSubtitle;
    private TextBlock? _liveTotpCodeText;
    private TextBlock? _liveTotpCountdownText;
    private ProgressBar? _liveTotpProgressBar;
    private Button? _liveTotpCopyBtn;
    private bool _isDraggingQuickRuleProbe;

    // Core Page Controls
    private TextBlock _coreActiveLabel = null!;
    private TextBlock _corePathLabel = null!;
    private TextBlock _coreSelectionError = null!;
    private TextBlock? _coreMirrorStatusText;
    private ComboBox _installedCoresCombo = null!;
    private Button _switchCoreBtn = null!;
    private ComboBox _remoteReleasesCombo = null!;
    private Button _fetchReleasesBtn = null!;
    private Button _installReleaseBtn = null!;
    private ProgressBar _coreProgressBar = null!;
    private Button _cancelCoreTransferBtn = null!;
    private CancellationTokenSource? _coreTransferCts;

    // Shortcuts Page Controls
    private readonly Dictionary<string, Button> _shortcutRecordButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _shortcutResetButtons = new(StringComparer.OrdinalIgnoreCase);
    private Border? _globalHotkeyStatusPill;
    private TextBlock? _globalHotkeyStatusText;
    private Border? _shortcutsFeedbackBanner;
    private TextBlock? _shortcutsFeedbackText;
    private Button? _resetAllShortcutsBtn;
    private string? _recordingShortcutActionId;

    // Settings Page Controls
    private ComboBox _languageCombo = null!;
    private ComboBox _themeCombo = null!;
    private bool _suppressLanguageSelectionEvent;
    private bool _suppressThemeSelectionEvent;
    private TextBlock _pinStatusLabel = null!;
    private Button _setPinBtn = null!;
    private Button _clearPinBtn = null!;
    private StackPanel _settingsAccountsListPanel = null!;
    private Button _addAccountBtn = null!;
    private Button _connectFirstAccountBtn = null!;
    private StackPanel _singleServerUrlSection = null!;
    private ComboBox _autoLockCombo = null!;
    private ComboBox _autoSyncCombo = null!;
    private NumericUpDown _tabDelayInput = null!;
    private NumericUpDown _charIntervalInput = null!;
    private NumericUpDown _clipboardTtlInput = null!;
    private TextBox _defaultSequenceBox = null!;
    private ToggleSwitch _autoStartCheck = null!;
    private ToggleSwitch _hideQuickAccessOnBlurCheck = null!;
    private ToggleSwitch _autoSubmitCheck = null!;
    private ToggleSwitch _copyTotpAfterFillCheck = null!;
    private ToggleSwitch _privateCliPipeCheck = null!;
    private TextBox _serverUrlBox = null!;
    private TextBox _mirrorUrlBox = null!;
    private Button _resetAppBtn = null!;

    public MainWindow(AppController controller)
    {
        _controller = controller;

        UpdateWindowTitle();
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 1180;
        Height = 720;
        MinWidth = 960;
        MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiPalette.CanvasBg;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaChromeHints = OperatingSystem.IsMacOS()
            ? Avalonia.Platform.ExtendClientAreaChromeHints.PreferSystemChrome
            : Avalonia.Platform.ExtendClientAreaChromeHints.NoChrome;
        ExtendClientAreaTitleBarHeightHint = 38;

        // Build Left Dark-Slate Rail
        var rail = BuildLeftRail(
            out _vaultStateDot,
            out _railVaultTitle,
            out _railVaultSub,
            out _railPrivilegeBadgeBtn,
            out _railPrivilegeBadgeLabel,
            out _railVaultActionBtn,
            out _railVaultActionLabel,
            out _railAccountsList,
            out _navVaultBtn,
            out _navVaultLabel,
            out _navCoreBtn,
            out _navCoreLabel,
            out _navShortcutsBtn,
            out _navShortcutsLabel,
            out _navSettingsBtn,
            out _navSettingsLabel,
            out _navAboutBtn,
            out _navAboutLabel,
            out _navAboutBadge,
            out _navGeneratorBtn,
            out _navGeneratorLabel,
            out _railBottomTitle,
            out _railHotkeyLabel,
            out _railChangeHotkeyLabel);

        // Build 4 Main Pages
        _vaultSearchBox = UiControls.SearchBox(I18n.S("搜索名称、用户名或域名…", "Search name, username, or domain…"));
        _filterAllBtn = CreateFilterRadio(I18n.S("全部", "All"), isChecked: true);
        _filterFavBtn = CreateFilterRadio(I18n.S("★ 收藏", "★ Favorites"), isChecked: false);
        _filterRulesBtn = CreateFilterRadio(I18n.S("已绑规则", "With Rules"), isChecked: false);
        _accountFilterCombo = new ComboBox { Height = 28, MinWidth = 108, FontSize = 12, IsVisible = false };
        _accountFilterCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AccountFilterItem.Label));
        _folderFilterCombo = new ComboBox { Height = 28, MinWidth = 105, FontSize = 12 };
        _folderFilterCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(FolderFilterItem.Label));
        _newEntryBtn = UiControls.ActionButton(I18n.S("新建", "New"), UiIcons.Plus, primary: true, padding: new Thickness(12, 6));
        _syncVaultBtn = UiControls.ActionButton(I18n.S("同步", "Sync"), UiIcons.Refresh, padding: new Thickness(12, 6));
        _entriesListBox = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        _listEmptyHint = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Foreground = UiPalette.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24)
        };
        _inspectorHost = new Panel();

        _vaultPage = BuildVaultMasterDetailPage();
        _corePage = BuildCoreManagerPage();
        _shortcutsPage = BuildShortcutsPage();
        _settingsPage = BuildSettingsPage();
        _aboutPage = BuildAboutPage();

        _steadyFooterStatus = I18n.S("就绪", "Ready");
        _footerStatusDot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = UiPalette.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        _footerStatusText = new TextBlock
        {
            Text = _steadyFooterStatus,
            FontSize = 11.5,
            Foreground = UiPalette.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _footerToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _footerToastTimer.Tick += (_, _) =>
        {
            _footerToastTimer.Stop();
            _footerStatusDot.Background = UiPalette.Accent;
            _footerStatusText.Text = _steadyFooterStatus;
        };

        var footerBar = new Border
        {
            Background = UiPalette.CardBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 7),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    _footerStatusDot,
                    _footerStatusText
                }
            }
        };

        // Integrated title and window drag bar.
        _topBarBreadcrumb = new TextBlock
        {
            Text = I18n.S("保管库", "Vault"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = UiPalette.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(18, 0, 0, 0),
            IsHitTestVisible = false
        };

        static Button CreateCaptionButton(Control icon, bool danger = false)
        {
            var b = new Button
            {
                Content = icon,
                Width = 42,
                Height = 34,
                MinHeight = 34,
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            UiControls.WithSemiTheme(b, "BorderlessButton");
            b.Classes.Add(danger ? "Danger" : "Tertiary");
            return b;
        }

        var winMinBtn = CreateCaptionButton(UiIcons.Create(UiIcons.WinMin, 12));
        winMinBtn.Click += (_, _) => WindowState = WindowState.Minimized;

        _winMaxIcon = UiIcons.Create(UiIcons.WinMax, 11.5);
        var winMaxBtn = CreateCaptionButton(_winMaxIcon);
        winMaxBtn.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        var winCloseBtn = CreateCaptionButton(UiIcons.Create(UiIcons.WinClose, 12), danger: true);
        winCloseBtn.Click += (_, _) => Close();

        var captionButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            IsVisible = !OperatingSystem.IsMacOS(),
            Children = { winMinBtn, winMaxBtn, winCloseBtn }
        };

        static RadioButton CreateThemeModeRadio(string iconData, string tip, string mode)
        {
            var rb = new RadioButton
            {
                Content = UiIcons.Create(iconData, 13),
                GroupName = "TopBarThemeMode",
                Padding = new Thickness(7, 3),
                MinHeight = 24,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            UiControls.WithSemiTheme(rb, "ButtonRadioButton");
            rb.Classes.Add("Small");
            ToolTip.SetTip(rb, tip);
            rb.Tag = mode;
            return rb;
        }

        _themeLightRadio = CreateThemeModeRadio(UiIcons.Sun, I18n.S("亮色模式", "Light Theme"), "light");
        _themeDarkRadio = CreateThemeModeRadio(UiIcons.Moon, I18n.S("暗色模式", "Dark Theme"), "dark");
        _themeSystemRadio = CreateThemeModeRadio(UiIcons.Monitor, I18n.S("跟随系统", "Follow System"), "system");

        void OnQuickThemeChecked(string mode)
        {
            if (_suppressQuickThemeEvent) return;
            _controller.ChangeTheme(mode);
            RefreshSettingsThemeCombo();
            string modeLabel = mode switch
            {
                "light" => I18n.S("浅色模式 (Light)", "Light Mode"),
                "dark" => I18n.S("深色模式 (Dark)", "Dark Mode"),
                _ => I18n.S("跟随系统主题", "Follow System Theme")
            };
            ShowTransientFooterNotice(I18n.Format("已生效：界面主题已切换为「{0}」。", "Applied: Theme switched to '{0}'.", modeLabel));
        }
        _themeLightRadio.IsCheckedChanged += (_, _) => { if (_themeLightRadio.IsChecked == true) OnQuickThemeChecked("light"); };
        _themeDarkRadio.IsCheckedChanged += (_, _) => { if (_themeDarkRadio.IsChecked == true) OnQuickThemeChecked("dark"); };
        _themeSystemRadio.IsCheckedChanged += (_, _) => { if (_themeSystemRadio.IsChecked == true) OnQuickThemeChecked("system"); };

        var quickThemeSwitcher = UiControls.WithSemiTheme(new Border
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, OperatingSystem.IsMacOS() ? 14 : 8, 0),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { _themeLightRadio, _themeDarkRadio, _themeSystemRadio }
            }
        }, "RadioButtonGroupBorder");

        var topRightControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { quickThemeSwitcher }
        };
        if (!OperatingSystem.IsMacOS())
        {
            topRightControls.Children.Add(new Border
            {
                Width = 1,
                Height = 16,
                Background = UiPalette.BorderSubtle,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            topRightControls.Children.Add(captionButtons);
        }

        var topChromeGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Background = Brushes.Transparent
        };
        topChromeGrid.Children.Add(_topBarBreadcrumb);
        Grid.SetColumn(topRightControls, 1);
        topChromeGrid.Children.Add(topRightControls);

        topChromeGrid.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(topChromeGrid).Properties.IsLeftButtonPressed) return;
            if (e.Source is Control src && HasInteractiveTopBarAncestor(src)) return;
            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            }
            else
            {
                BeginMoveDrag(e);
            }
        };

        var topChromeBar = new Border
        {
            Height = 36,
            Background = UiPalette.CardBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topChromeGrid
        };

        var rightWorkspace = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };
        Grid.SetRow(topChromeBar, 0);
        var pagesHost = new Panel { Children = { _vaultPage, _corePage, _shortcutsPage, _settingsPage, _aboutPage } };
        Grid.SetRow(pagesHost, 1);
        Grid.SetRow(footerBar, 2);
        rightWorkspace.Children.Add(topChromeBar);
        rightWorkspace.Children.Add(pagesHost);
        rightWorkspace.Children.Add(footerBar);

        var rootLayout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("232,*")
        };
        Grid.SetColumn(rail, 0);
        Grid.SetColumn(rightWorkspace, 1);
        rootLayout.Children.Add(rail);
        rootLayout.Children.Add(rightWorkspace);

        Content = rootLayout;

        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                bool isMax = WindowState == WindowState.Maximized;
                _winMaxIcon.Data = StreamGeometry.Parse(isMax ? UiIcons.WinRestore : UiIcons.WinMax);
                Padding = isMax && !OperatingSystem.IsMacOS() ? OffScreenMargin : new Thickness(0);
            }
        };

        // Wire events
        _controller.StateChanged += OnControllerStateChanged;
        _controller.StatusMessageChanged += OnControllerStatusMessage;
        _controller.VaultLocked += OnVaultLocked;
        _controller.UpdateCheckChanged += RefreshAboutPage;
        _controller.QuickAccessRequested += ShowOrActivateQuickAccess;
        I18n.LanguageChanged += OnLanguageChanged;

        _totpTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _totpTimer.Tick += (_, _) => UpdateLiveTotpDisplay();
        _totpTimer.Start();

        AddHandler(KeyDownEvent, OnWindowPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        Opened += async (_, _) =>
        {
            if (TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != nint.Zero)
            {
                _controller.AttachMainWindowHandle(hwnd);
            }
            RefreshPrivilegeIndicator();
        SwitchPage(0);
            RefreshCoreLists();
            RefreshShortcutsPage();
            RefreshSettingsControls();
            await _controller.InitializeStatusAsync();
            _ = _controller.TrySilentStartupUpdateCheckAsync();
        };

        Closing += (_, e) =>
        {
            if (!_allowRealClose)
            {
                e.Cancel = true;
                Hide();
            }
        };

        RefreshPrivilegeIndicator();
        SyncQuickThemeRadios();
        SwitchPage(0);
        OnControllerStateChanged();
    }

    private void OnControllerStatusMessage(string msg)
    {
        _steadyFooterStatus = msg;
        _footerToastTimer.Stop();
        _footerStatusDot.Background = UiPalette.Accent;
        _footerStatusText.Text = msg;
        if (_loadingStatusSubtitle != null)
            _loadingStatusSubtitle.Text = msg;
    }

    private void ShowTransientFooterNotice(string message, bool isError = false)
    {
        _footerToastTimer.Stop();
        _footerStatusDot.Background = isError ? UiPalette.DangerText : UiPalette.EmeraldText;
        _footerStatusText.Text = message;
        _footerToastTimer.Start();
    }

    private string BuildSteadyFooterStatus()
    {
        if (_controller.IsUnlocked)
            return I18n.Format("保管库已解锁（共 {0} 条登录记录）。", "Vault unlocked ({0} logins).", _controller.Entries.Count);
        if (string.IsNullOrEmpty(_controller.CliPath))
            return I18n.S("首次使用：请前往「核心管理」一键下载或选择本地 bw.exe。", "Welcome! Open 'Core CLI' to download or select bw.exe.");
        if (_controller.AccountStatus == VaultStatus.SignedIn)
        {
            return _controller.QuickUnlock.HasPinConfigured
                ? I18n.S("账号已连接，请输入快捷 PIN 或主密码解锁保管库。", "Account connected. Enter Quick PIN or Master Password to unlock.")
                : I18n.S("账号已连接，请输入主密码解锁保管库。", "Account connected. Enter your Master Password to unlock.");
        }
        return I18n.S("核心就绪。请点击「连接账号」登录 Bitwarden / Vaultwarden。", "CLI ready. Click 'Connect Account' to sign in to Bitwarden / Vaultwarden.");
    }

    public void RequestRealExit()
    {
        _allowRealClose = true;
        _appUpdateCts?.Cancel();
        _changelogCts?.Cancel();
        _coreTransferCts?.Cancel();
        _controller.StateChanged -= OnControllerStateChanged;
        _controller.VaultLocked -= OnVaultLocked;
        _controller.QuickAccessRequested -= ShowOrActivateQuickAccess;
        _controller.StatusMessageChanged -= OnControllerStatusMessage;
        _controller.UpdateCheckChanged -= RefreshAboutPage;
        I18n.LanguageChanged -= OnLanguageChanged;
        _totpTimer.Stop();
        _footerToastTimer.Stop();
        _activeQuickAccess?.Close();
        _activeSensitiveDialog?.Close();
        Close();
    }

    public void ShowFromTray()
    {
        _activeQuickAccess?.Close();
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    public void ShowOrActivateQuickAccess()
    {
        if (_controller.IsBusy) return;
        if (_activeSensitiveDialog is { IsVisible: true }) return;

        if (_activeQuickAccess != null)
        {
            _activeQuickAccess.Activate();
            return;
        }

        var ignored = new HashSet<nint>();
        if (TryGetPlatformHandle()?.Handle is { } mainHwnd && mainHwnd != nint.Zero)
            ignored.Add(mainHwnd);

        var target = _controller.Platform.WindowPlatform.CaptureForegroundTarget(ignored);
        if (target == null)
        {
            _footerStatusText.Text = I18n.S(
                "未检测到可填充的外部目标窗口（请先激活要输入的软件窗口再按快捷键）。",
                "No external target window detected. Focus the target application window before pressing the shortcut.");
            return;
        }

        var picker = new QuickAccessWindow(_controller, target);
        _activeQuickAccess = picker;
        picker.Closed += (_, _) =>
        {
            if (_activeQuickAccess == picker)
                _activeQuickAccess = null;
        };
        picker.Show();
        picker.Activate();
    }

    private Border BuildLeftRail(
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
                            new TextBlock { Text = "Desktop Auto-Type", FontSize = 11, Foreground = UiPalette.RailTextMuted }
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
        vaultTitle = new TextBlock { Text = I18n.S("未解锁", "Locked"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = UiPalette.RailTextPrimary };
        vaultSub = new TextBlock { Text = I18n.S("正在检查状态…", "Checking status…"), FontSize = 11, Foreground = UiPalette.RailTextMuted, TextTrimming = TextTrimming.CharacterEllipsis };
        vaultActionLabel = new TextBlock
        {
            Text = I18n.S("连接账号", "Connect Account"),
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
        privilegeBadgeBtn.Click += (_, _) =>
        {
            if (OperatingSystem.IsMacOS() && !MacOsWindowPlatform.IsAccessibilityTrusted())
            {
                if (MacOsWindowPlatform.OpenAccessibilitySettings())
                {
                    _footerStatusText.Text = I18n.S(
                        "已打开「系统设置 → 隐私与安全性 → 辅助功能」，勾选 WardType 后立即生效。",
                        "Opened System Settings → Privacy & Security → Accessibility; enable WardType to activate Auto-Type.");
                }
            }
        };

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

        navVault = CreateRailNavButton(I18n.S("保管库", "Vault"), UiIcons.Vault, () => SwitchPage(0), out navVaultLabel);
        navCore = CreateRailNavButton(I18n.S("核心管理", "Core CLI"), UiIcons.Cpu, () => SwitchPage(1), out navCoreLabel);
        navShortcuts = CreateRailNavButton(I18n.S("快捷键", "Shortcuts"), UiIcons.Keyboard, () => SwitchPage(2), out navShortcutsLabel);
        navSettings = CreateRailNavButton(I18n.S("偏好设置", "Settings"), UiIcons.Settings, () => SwitchPage(3), out navSettingsLabel);
        navAboutBadge = UiControls.SemiTag("New", "Green", 10);
        navAboutBadge.IsVisible = false;
        navAbout = CreateRailNavButton(I18n.S("关于与更新", "About & Updates"), UiIcons.Info, () => SwitchPage(4), out navAboutLabel, navAboutBadge);
        navGenerator = CreateRailNavButton(I18n.S("密码生成器", "Password Generator"), UiIcons.Sparkles, async () => await OpenPasswordGeneratorAsync(), out navGeneratorLabel);

        bottomTitle = new TextBlock { Text = I18n.S("全局快捷填充", "Global Auto-Type"), FontSize = 11, Foreground = UiPalette.RailTextMuted };
        hotkeyLabel = new TextBlock
        {
            Text = _controller.Preferences.HotkeyLabel,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = UiPalette.RailTextPrimary
        };
        changeHotkeyLabel = new TextBlock
        {
            Text = I18n.S("修改快捷键 →", "Change shortcut →"),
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
            Text = I18n.S("登录条目", "Logins"),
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
        _vaultSearchBox.TextChanged += (_, _) => RefreshVaultMasterList();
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
                    Text = string.IsNullOrEmpty(sub) ? I18n.S("（无用户名）", "(No username)") : sub,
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
                I18n.Format("{0} 规则", "{0} rules", item.DesktopRules.Count),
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
            RenderInspectorPane();
            return;
        }

        var summary = _entriesListBox.SelectedItem as LoginSummary;
        if (summary == null)
        {
            _inspectedDetails = null;
            RenderInspectorPane();
            return;
        }

        _inspectorPasswordVisible = false;
        long targetVersion = _controller.VaultDataVersion;
        var details = await _controller.LoadLoginDetailsAsync(summary.AccountId, summary.Id, countsAsActivity);
        if (details != null && (_entriesListBox.SelectedItem as LoginSummary)?.CompositeKey == summary.CompositeKey)
        {
            _inspectedDetails = details;
            _inspectedDataVersion = targetVersion;
            RenderInspectorPane();
        }
    }

    private void RenderInspectorPane()
    {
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
                                ? I18n.S("保管库中还没有登录条目", "Your vault has no login items yet")
                                : I18n.S("在左侧选择一条记录查看详情或配置桌面规则", "Select an item on the left to view details or configure desktop rules"),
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

        var editBtn = UiControls.ActionButton(I18n.S("编辑条目", "Edit"), UiIcons.Edit);
        editBtn.Click += async (_, _) => await OpenEntryEditorAsync(d);

        var trashBtn = UiControls.ActionButton(I18n.S("回收站", "Trash"), UiIcons.Trash, danger: true);
        trashBtn.Click += async (_, _) =>
        {
            if (summary == null) return;
            if (!await ConfirmTrashEntryAsync(summary)) return;
            await _controller.TrashEntryAsync(summary);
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
                : I18n.S("桌面与通用登录凭据", "Desktop & Web Login"),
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
        var copyUserBtn = UiControls.ActionButton(I18n.S("复制", "Copy"), UiIcons.Copy, padding: new Thickness(10, 5));
        copyUserBtn.IsEnabled = !string.IsNullOrEmpty(d.Username);
        copyUserBtn.Click += async (_, _) =>
        {
            if (Clipboard != null) await Clipboard.SetTextAsync(d.Username);
            ShowTransientFooterNotice(I18n.S("已复制用户名。", "Username copied."));
        };
        credRows.Children.Add(BuildFieldDisplayRow(
            I18n.S("用户名", "Username"),
            string.IsNullOrEmpty(d.Username) ? I18n.S("（未设置）", "(Not set)") : d.Username,
            monospace: false,
            copyUserBtn));

        // Password row
        var pwdValueLabel = new TextBlock
        {
            Text = string.IsNullOrEmpty(d.Password) ? I18n.S("（未设置）", "(Not set)") : (_inspectorPasswordVisible ? d.Password : "••••••••••••••••"),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            FontSize = 14,
            Foreground = UiPalette.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var togglePwdBtn = UiControls.ActionButton(_inspectorPasswordVisible ? I18n.S("隐藏", "Hide") : I18n.S("显示", "Show"), UiIcons.Eye, padding: new Thickness(10, 5));
        togglePwdBtn.IsEnabled = !string.IsNullOrEmpty(d.Password);
        togglePwdBtn.Click += (_, _) =>
        {
            _inspectorPasswordVisible = !_inspectorPasswordVisible;
            pwdValueLabel.Text = _inspectorPasswordVisible ? d.Password : "••••••••••••••••";
            togglePwdBtn.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiIcons.Create(UiIcons.Eye, 14),
                    new TextBlock
                    {
                        Text = _inspectorPasswordVisible ? I18n.S("隐藏", "Hide") : I18n.S("显示", "Show"),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            };
        };
        var copyPwdBtn = UiControls.ActionButton(I18n.S("安全复制", "Copy Securely"), UiIcons.Copy, padding: new Thickness(10, 5));
        copyPwdBtn.IsEnabled = !string.IsNullOrEmpty(d.Password);
        copyPwdBtn.Click += async (_, _) =>
        {
            if (!await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, d.Password, _controller.Preferences.ClipboardClearSeconds, lifetime))
                return;
            ShowTransientFooterNotice(I18n.Format(
                "已复制密码（{0} 秒后自动清空剪贴板）。",
                "Password copied (clipboard clears in {0}s).",
                _controller.Preferences.ClipboardClearSeconds));
        };
        credRows.Children.Add(BuildCustomFieldRow(I18n.S("密码", "Password"), pwdValueLabel, togglePwdBtn, copyPwdBtn));

        // Live TOTP row
        if (!string.IsNullOrWhiteSpace(d.Totp))
        {
            bool totpValid = TotpGenerator.TryCompute(d.Totp, DateTimeOffset.UtcNow, out _);
            if (totpValid)
            {
                _liveTotpCodeText = new TextBlock
                {
                    Text = "--- ---",
                    FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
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

                _liveTotpCopyBtn = UiControls.ActionButton(I18n.S("复制验证码", "Copy Code"), UiIcons.Copy, padding: new Thickness(10, 5));
                _liveTotpCopyBtn.Click += async (_, _) =>
                {
                    if (!lifetime.IsCancellationRequested &&
                        TotpGenerator.TryCompute(d.Totp, DateTimeOffset.UtcNow, out var snap) && snap != null &&
                        await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, snap.Code, _controller.Preferences.ClipboardClearSeconds, lifetime))
                    {
                        ShowTransientFooterNotice(I18n.S("已复制动态验证码 (TOTP)。", "TOTP verification code copied."));
                    }
                };

                var totpLeft = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    Children = { _liveTotpCodeText, _liveTotpProgressBar, _liveTotpCountdownText }
                };
                credRows.Children.Add(BuildCustomFieldRow(I18n.S("动态验证码 (2FA / TOTP)", "Verification Code (2FA / TOTP)"), totpLeft, _liveTotpCopyBtn));
                UpdateLiveTotpDisplay();
            }
            else
            {
                var invalidTotpNotice = new TextBlock
                {
                    Text = I18n.S(
                        "验证码密钥格式无效，无法解析生成动态码（请点击右上角「编辑条目」修正）",
                        "Invalid authenticator key format; unable to generate code (click Edit to fix)"),
                    FontSize = 13,
                    FontWeight = FontWeight.Medium,
                    Foreground = UiPalette.DangerText,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                };
                credRows.Children.Add(BuildCustomFieldRow(I18n.S("动态验证码 (2FA / TOTP)", "Verification Code (2FA / TOTP)"), invalidTotpNotice));
            }
        }

        // 3. Desktop Auto-Type Rules Card (with direct Drag-to-Detect!)
        var dragQuickBtn = UiControls.ActionButton(I18n.S("按住拖到目标窗口", "Drag to Target Window"), UiIcons.Crosshair, primary: true, padding: new Thickness(10, 5));
        dragQuickBtn.Cursor = new Cursor(StandardCursorType.Cross);
        WireDirectInspectorDragToDetect(dragQuickBtn, d.AccountId, d.Id!);

        var manualRuleBtn = UiControls.ActionButton(I18n.S("手动添加…", "Add Rule…"), UiIcons.Plus, padding: new Thickness(10, 5));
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
                    Text = I18n.S(
                        "尚未配置桌面匹配规则。按住右上角「按住拖到目标窗口」拖向软件界面即可一键完成绑定，规则自动跨设备加密同步。",
                        "No desktop Auto-Type rules configured yet. Drag 'Drag to Target Window' onto any desktop app to bind it and sync across devices."),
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
                if (rule.MatchKind == RuleMatchKind.Regex)
                    badgesRow.Children.Add(UiControls.SemiTag(I18n.S("正则", "Regex"), "Purple", 11));

                var editRuleBtn = UiControls.ActionButton(I18n.S("编辑", "Edit"), UiIcons.Edit, padding: new Thickness(10, 4));
                editRuleBtn.Click += async (_, _) => await OpenRuleEditorForEntryAsync(d.AccountId, d.Id!, initialWindow: null, existingRule: rule);

                var rmBtn = UiControls.ActionButton(I18n.S("移除", "Remove"), danger: true, padding: new Thickness(10, 4));
                rmBtn.Click += async (_, _) =>
                {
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
                        },
                        new TextBlock
                        {
                            Text = string.IsNullOrEmpty(rule.CustomSequence)
                                ? rule.CanonicalUri
                                : $"{rule.CanonicalUri}   ·   {I18n.Format("专属序列：{0}", "Sequence: {0}", rule.CustomSequence)}",
                            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
                            FontSize = 11,
                            Foreground = UiPalette.InkMuted,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        }
                    }
                };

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
            Text = I18n.S("桌面 Auto-Type 匹配规则", "Desktop Auto-Type Matching Rules"),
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
                    Text = I18n.S("在 Bitwarden 中设为「永不匹配」，不影响网页扩展填充", "Saved as 'Never match' in Bitwarden so browser autofill is unaffected"),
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
                    new TextBlock { Text = I18n.S("自定义字段 (Custom Fields)", "Custom Fields"), FontSize = 14.5, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                    new TextBlock
                    {
                        [Grid.ColumnProperty] = 1,
                        Text = I18n.S("可在规则序列中使用 {FIELD:字段名} 自动输入", "Reference in custom sequences with {FIELD:FieldName}"),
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
                var valText = new TextBlock
                {
                    Text = isHidden ? "••••••••••••" : cf.Value,
                    FontSize = 13.5,
                    Foreground = UiPalette.InkPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (isHidden)
                    valText.FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace");

                var copyFieldBtn = UiControls.ActionButton(I18n.S("复制", "Copy"), UiIcons.Copy, padding: new Thickness(10, 4));
                copyFieldBtn.IsEnabled = !string.IsNullOrEmpty(cf.Value);
                copyFieldBtn.Click += async (_, _) =>
                {
                    if (!await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, cf.Value, _controller.Preferences.ClipboardClearSeconds, lifetime))
                        return;
                    ShowTransientFooterNotice(I18n.Format("已复制字段「{0}」。", "Copied field '{0}'.", cf.Name));
                };

                if (isHidden)
                {
                    var revFieldBtn = UiControls.ActionButton(I18n.S("显示", "Show"), UiIcons.Eye, padding: new Thickness(10, 4));
                    revFieldBtn.Click += (_, _) =>
                    {
                        fieldRevealed = !fieldRevealed;
                        valText.Text = fieldRevealed ? cf.Value : "••••••••••••";
                        revFieldBtn.Content = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Children =
                            {
                                UiIcons.Create(UiIcons.Eye, 14),
                                new TextBlock
                                {
                                    Text = fieldRevealed ? I18n.S("隐藏", "Hide") : I18n.S("显示", "Show"),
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
            extraStack.Children.Add(UiControls.SectionLabel(I18n.S("所属文件夹", "Folder")));
            extraStack.Children.Add(UiControls.Pill(resolvedFolderName!, UiPalette.BlueBg, UiPalette.BlueBorder, UiPalette.BlueText));
        }
        if (d.WebsiteUris.Count > 0)
        {
            extraStack.Children.Add(UiControls.SectionLabel(I18n.S("关联网站 URI", "Website URIs")));
            foreach (var w in d.WebsiteUris)
            {
                extraStack.Children.Add(new TextBlock
                {
                    Text = w.Uri,
                    FontSize = 13,
                    Foreground = UiPalette.Accent,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
        }
        if (!string.IsNullOrWhiteSpace(d.Notes))
        {
            extraStack.Children.Add(UiControls.SectionLabel(I18n.S("安全备注", "Secure Notes")));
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
    }

    private void WireDirectInspectorDragToDetect(Button dragBtn, string accountId, string entryId)
    {
        dragBtn.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(dragBtn).Properties.IsLeftButtonPressed) return;
            _isDraggingQuickRuleProbe = true;
            e.Pointer.Capture(dragBtn);
            _footerStatusText.Text = I18n.S("正在捕获窗口：按住鼠标拖到目标桌面软件窗口上松开…", "Capturing window: drag onto the target desktop window and release…");
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        dragBtn.AddHandler(PointerMovedEvent, (_, _) =>
        {
            if (!_isDraggingQuickRuleProbe) return;
            var ignored = new HashSet<nint>();
            if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) ignored.Add(h);
            var hit = _controller.Platform.WindowPlatform.InspectWindowAtCursor(ignored);
            if (hit != null)
            {
                string appIdentity = !string.IsNullOrEmpty(hit.Context.BundleId)
                    ? hit.Context.BundleId
                    : (!string.IsNullOrEmpty(hit.Context.ExecutableName) ? hit.Context.ExecutableName : hit.Context.AppName);
                _footerStatusText.Text = I18n.Format(
                    "瞄准窗口：{0}  ·  {1}（松开鼠标打开规则预览）",
                    "Target: {0}  ·  {1} (release to preview rule)",
                    string.IsNullOrEmpty(appIdentity) ? I18n.S("未知应用", "Unknown App") : appIdentity,
                    string.IsNullOrEmpty(hit.Context.WindowTitle) ? I18n.S("无标题", "Untitled") : hit.Context.WindowTitle);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        dragBtn.AddHandler(PointerReleasedEvent, async (_, e) =>
        {
            if (!_isDraggingQuickRuleProbe) return;
            _isDraggingQuickRuleProbe = false;
            e.Pointer.Capture(null);
            e.Handled = true;

            var ignored = new HashSet<nint>();
            if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) ignored.Add(h);
            var hit = _controller.Platform.WindowPlatform.InspectWindowAtCursor(ignored);
            await OpenRuleEditorForEntryAsync(accountId, entryId, hit?.Context);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        dragBtn.AddHandler(PointerCaptureLostEvent, (_, _) =>
        {
            _isDraggingQuickRuleProbe = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private async Task OpenRuleEditorForEntryAsync(string accountId, string entryId, WindowContext? initialWindow, DesktopUriRule? existingRule = null)
    {
        var ignored = new HashSet<nint>();
        if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) ignored.Add(h);

        var dlg = new RuleEditorDialog(_controller, initialWindow, ignored, existingRule);
        _activeSensitiveDialog = dlg;
        try
        {
            var savedRule = await dlg.ShowDialog<DesktopUriRule?>(this);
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
                    RefreshVaultMasterList();
                    RenderInspectorPane();
                }
            }
        }
        finally
        {
            _activeSensitiveDialog = null;
        }
    }

    private Control BuildGuidedStateCard()
    {
        if (_controller.IsInitializing)
        {
            _loadingStatusSubtitle = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_controller.LastStatusMessage)
                    ? I18n.S("正在检测核心并加载本地保管库会话，请稍候…", "Checking CLI core and restoring vault session, please wait…")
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
                        Text = I18n.S("正在加载保管库数据…", "Loading Vault Data…"),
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
            ? I18n.S("安装或选择 Bitwarden 官方 CLI 核心", "Install or Select Official Bitwarden CLI")
            : (signedIn
                ? I18n.S("保管库已安全锁定", "Vault is Securely Locked")
                : I18n.S("连接你的 Bitwarden 账号", "Connect Your Bitwarden Account"));

        string subtitle = noCore
            ? I18n.S(
                "WardType 通过官方 Bitwarden CLI 完成端到端加密同步，支持加速镜像一键下载并校验数字签名。",
                "WardType uses the official Bitwarden CLI for end-to-end encrypted sync, with one-click download, SHA-256 verification, and Authenticode signature checks.")
            : (signedIn
                ? I18n.Format(
                    "解锁后可使用 {0} 在任意桌面软件中秒级搜索并自动输入账号密码。",
                    "Once unlocked, press {0} in any desktop app to search and Auto-Type credentials in milliseconds.",
                    _controller.Preferences.HotkeyLabel)
                : I18n.S(
                    "支持 Bitwarden 官方云（US / EU）及自建 Vaultwarden 服务器。",
                    "Supports Bitwarden Official Cloud (US / EU) and self-hosted Vaultwarden servers."));

        var primaryCta = UiControls.ActionButton(
            noCore
                ? I18n.S("前往核心管理", "Open Core CLI Manager")
                : (signedIn
                    ? I18n.S("立即解锁保管库", "Unlock Vault Now")
                    : I18n.S("登录 Bitwarden 账号", "Connect Bitwarden Account")),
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

    private static Control BuildFieldDisplayRow(string label, string value, bool monospace, params Button[] actions)
    {
        var valText = new TextBlock
        {
            Text = value,
            FontSize = 14,
            Foreground = UiPalette.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (monospace)
            valText.FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace");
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
            _liveTotpCodeText.Text = I18n.S(
                "验证码密钥格式无效，无法解析生成动态码（请点击右上角「编辑条目」修正）",
                "Invalid authenticator key format; unable to generate code (click Edit to fix)");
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
        _coreActiveLabel = new TextBlock { FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary };
        _corePathLabel = new TextBlock { FontSize = 12, Foreground = UiPalette.InkMuted, TextTrimming = TextTrimming.CharacterEllipsis };
        _coreSelectionError = new TextBlock { Foreground = UiPalette.DangerText, TextWrapping = TextWrapping.Wrap, IsVisible = false };

        var browseBtn = UiControls.ActionButton(I18n.Format("选择本地 {0}…", "Browse local {0}…", BitwardenCliVault.CliExecutableName));
        browseBtn.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18n.S("选择官方 Bitwarden CLI OSS 可执行文件", "Select Official Bitwarden CLI OSS Executable"),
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

        _installedCoresCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36 };
        _switchCoreBtn = UiControls.ActionButton(I18n.S("切换启用该版本", "Activate Selected Version"));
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

        var installedCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        new StackPanel { Spacing = 3, Children = { _coreActiveLabel, _corePathLabel } },
                        new Border { Child = browseBtn, HorizontalAlignment = HorizontalAlignment.Right }
                    }
                },
                _coreSelectionError,
                UiControls.SectionLabel(I18n.S("本机已下载管理的核心版本", "Managed Local CLI Versions")),
                switchGrid
            }
        });
        Grid.SetColumn((Control)((Grid)((StackPanel)installedCard.Child!).Children[0]).Children[1], 1);

        // GitHub Download & Mirror Channel Strip (managed globally in Settings or via quick modal)
        var coreMirrorStrip = BuildGitHubMirrorChannelStrip(out _coreMirrorStatusText);

        _remoteReleasesCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36 };
        _fetchReleasesBtn = UiControls.ActionButton(I18n.S("获取版本列表", "Fetch Releases"), UiIcons.Refresh);
        _installReleaseBtn = UiControls.ActionButton(I18n.S("下载并启用", "Download & Activate"), UiIcons.Bolt, primary: true);
        _coreProgressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, IsVisible = false };
        _cancelCoreTransferBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"), danger: true, padding: new Thickness(12, 5));
        _cancelCoreTransferBtn.IsVisible = false;
        _cancelCoreTransferBtn.Click += (_, _) => _coreTransferCts?.Cancel();

        _fetchReleasesBtn.Click += async (_, _) => await FetchRemoteReleasesAsync();
        _installReleaseBtn.Click += async (_, _) => await DownloadAndInstallCoreAsync();

        var releaseRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto,8,Auto") };
        Grid.SetColumn(_remoteReleasesCombo, 0);
        Grid.SetColumn(_fetchReleasesBtn, 2);
        Grid.SetColumn(_installReleaseBtn, 4);
        releaseRow.Children.Add(_remoteReleasesCombo);
        releaseRow.Children.Add(_fetchReleasesBtn);
        releaseRow.Children.Add(_installReleaseBtn);

        var progressRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        Grid.SetColumn(_coreProgressBar, 0);
        Grid.SetColumn(_cancelCoreTransferBtn, 2);
        progressRow.Children.Add(_coreProgressBar);
        progressRow.Children.Add(_cancelCoreTransferBtn);

        var downloadCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = I18n.S("从 GitHub Releases 在线下载核心", "Download Official CLI from GitHub Releases"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new TextBlock
                {
                    Text = I18n.S(
                        "安装前强制校验 ZIP 大小与 SHA-256 摘要；通过加速站获取元数据时，额外调用系统签名校验（Windows Authenticode / macOS codesign）核验 Bitwarden Inc. 官方发布者。",
                        "Verifies ZIP size and SHA-256 digest before installation; when metadata comes via a mirror, also enforces OS code signature verification (Windows Authenticode / macOS codesign) for Bitwarden Inc."),
                    FontSize = 12,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                },
                coreMirrorStrip,
                UiControls.SectionLabel(I18n.S("可下载的官方 OSS 稳定版", "Available Official OSS Releases")),
                releaseRow,
                progressRow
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
                        new TextBlock { Text = I18n.S("Bitwarden 核心管理", "Bitwarden Core CLI Manager"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.S(
                                "下载、校验与切换驱动保管库加密同步的官方 Bitwarden CLI。",
                                "Download, verify, and switch the official Bitwarden CLI powering encrypted vault sync."),
                            FontSize = 13,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                installedCard,
                downloadCard
            }
        };
    }

    private void RefreshCoreLists()
    {
        _coreActiveLabel.Text = string.IsNullOrEmpty(_controller.CliPath)
            ? I18n.S("尚未配置 Bitwarden CLI 核心", "Bitwarden CLI Not Configured")
            : (_controller.CoreVersion != null
                ? I18n.Format("当前启用  ·  Bitwarden CLI v{0}", "Active  ·  Bitwarden CLI v{0}", _controller.CoreVersion)
                : I18n.S("当前启用  ·  Bitwarden CLI", "Active  ·  Bitwarden CLI"));
        _corePathLabel.Text = _controller.CliPath ?? I18n.Format(
            "请下载或选择 Bitwarden CLI OSS v{0} 或更新版本。",
            "Download or select Bitwarden CLI OSS v{0} or newer.",
            CoreManager.MinimumSupportedVersion);

        var installed = CoreManager.GetInstalled(Preferences.CoreDirectory);
        _installedCoresCombo.ItemsSource = installed;
        _installedCoresCombo.IsEnabled = installed.Count > 0;
        _switchCoreBtn.IsEnabled = installed.Count > 0;
        if (installed.Count > 0)
        {
            int idx = installed.FindIndex(x => string.Equals(x.FilePath, _controller.CliPath, StringComparison.OrdinalIgnoreCase));
            _installedCoresCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        _installReleaseBtn.IsEnabled = !_controller.IsBusy && _remoteReleasesCombo.SelectedItem is CoreRelease;
        RefreshGitHubMirrorDisplays();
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
                var list = await CoreManager.GetReleasesAsync(mirror, msg => _footerStatusText.Text = msg, cts.Token,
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
                        _footerStatusText.Text = I18n.Format(
                            "已找到 {0}/{1} 个 OSS 版本。", "Found {0}/{1} OSS releases.",
                            visibleReleases.Count, CoreManager.ReleaseListLimit);
                    });
                _controller.ReportStatus(list.Count == CoreManager.ReleaseListLimit
                    ? I18n.Format("已加载 {0} 个 OSS 版本。", "Loaded {0} OSS releases.", list.Count)
                    : I18n.Format("已查完发布记录，共找到 {0} 个符合条件的 OSS 版本。",
                        "Reached the end of the release list and found {0} eligible OSS releases.", list.Count));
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
                _footerStatusText.Text = pct >= 100
                    ? I18n.S("下载完成，正在执行 SHA-256 与发布者签名核验…", "Download complete. Verifying SHA-256 and publisher signature…")
                    : I18n.Format("正在下载 Bitwarden CLI v{0} · {1}%", "Downloading Bitwarden CLI v{0} · {1}%", release.Version, pct);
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

    // =========================================================================
    // Page 3: Centralized Shortcut Manager (Global / Quick Access / Main Window)
    // =========================================================================
    private ScrollViewer BuildShortcutsPage()
    {
        var viewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        PopulateShortcutsPage(viewer);
        return viewer;
    }

    private void PopulateShortcutsPage(ScrollViewer viewer)
    {
        _shortcutRecordButtons.Clear();
        _shortcutResetButtons.Clear();
        _recordingShortcutActionId = null;

        _resetAllShortcutsBtn = UiControls.ActionButton(
            I18n.S("全部恢复默认", "Reset All Defaults"),
            UiIcons.Refresh,
            padding: new Thickness(12, 6));
        _resetAllShortcutsBtn.Click += (_, _) =>
        {
            _recordingShortcutActionId = null;
            bool ok = _controller.ResetAllShortcuts(out var warning);
            if (ok)
                SetShortcutsFeedback(I18n.S("所有快捷键已恢复为默认组合。", "All shortcuts restored to defaults."), isError: false, isRecording: false);
            else
                SetShortcutsFeedback(warning ?? I18n.S("部分全局快捷键被其他软件占用。", "Default global shortcut is currently occupied."), isError: true, isRecording: false);
            RefreshShortcutsPage();
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,Auto"),
            Children =
            {
                new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = I18n.S("快捷键管理", "Shortcut Manager"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.S(
                                "集中查看、自定义与重置全局唤起、快捷填充面板与主窗口的全部快捷键；支持冲突自动检测。",
                                "View, customize, and reset all Global, Quick Access, and Main Window shortcuts in one place with automatic conflict checks."),
                            FontSize = 13,
                            Foreground = UiPalette.InkMuted,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                }
            }
        };
        Grid.SetColumn(_resetAllShortcutsBtn, 2);
        _resetAllShortcutsBtn.VerticalAlignment = VerticalAlignment.Center;
        headerGrid.Children.Add(_resetAllShortcutsBtn);

        _shortcutsFeedbackText = new TextBlock
        {
            FontSize = 12.5,
            Foreground = UiPalette.Accent,
            TextWrapping = TextWrapping.Wrap
        };
        _shortcutsFeedbackBanner = new Border
        {
            Background = UiPalette.AccentSoftBg,
            BorderBrush = UiPalette.AccentSoftBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 9),
            IsVisible = false,
            Child = _shortcutsFeedbackText
        };

        // Card 1: Global System Shortcut
        _globalHotkeyStatusText = new TextBlock { FontSize = 11, FontWeight = FontWeight.SemiBold };
        _globalHotkeyStatusPill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _globalHotkeyStatusText
        };

        var globalRows = new StackPanel { Spacing = 8 };
        foreach (var def in ShortcutCatalog.GetByScope(ShortcutScope.Global))
            globalRows.Children.Add(BuildShortcutRow(def, _globalHotkeyStatusPill));

        var globalCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = I18n.S("全局系统快捷键", "Global System Shortcut"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.S("在任意桌面软件前台按下均可唤起，与其他软件冲突时会自动保留原热键。", "Active system-wide across all apps; automatically rolls back if occupied by another app."),
                            FontSize = 12,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                globalRows
            }
        });

        // Card 2: Quick Access Panel Shortcuts
        var quickRows = new StackPanel { Spacing = 8 };
        foreach (var def in ShortcutCatalog.GetByScope(ShortcutScope.QuickAccess))
            quickRows.Children.Add(BuildShortcutRow(def));

        var fixedKeysStrip = new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            Child = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock
                    {
                        Text = I18n.S("固定导航键：", "Fixed navigation: "),
                        FontSize = 11.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = UiPalette.InkSecondary,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0)
                    },
                    BuildFixedShortcutChip("Enter", I18n.S("智能填充", "Smart Fill")),
                    BuildFixedShortcutChip("↑ / ↓", I18n.S("切换候选", "Select Item")),
                    BuildFixedShortcutChip("Esc", I18n.S("关闭 / 中止填充", "Close / Abort"))
                }
            }
        };

        var quickCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = I18n.S("快捷填充面板快捷键", "Quick Access Panel Shortcuts"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.S("在 Spotlight 快捷填充面板打开时生效，点击右侧按键块即可直接录制修改。", "Active while Quick Access is open. Click any shortcut badge on the right to record a new key combo."),
                            FontSize = 12,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                quickRows,
                fixedKeysStrip
            }
        });

        // Card 3: Main Window Productivity Shortcuts
        var mainRows = new StackPanel { Spacing = 8 };
        foreach (var def in ShortcutCatalog.GetByScope(ShortcutScope.MainWindow))
            mainRows.Children.Add(BuildShortcutRow(def));

        var mainCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = I18n.S("主窗口效率快捷键", "Main Window Shortcuts"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.S("在 WardType 主界面聚焦时生效，加快搜索、新建、同步与锁定操作。", "Active while the WardType main window is focused for faster search, sync, and locking."),
                            FontSize = 12,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                mainRows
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
                headerGrid,
                _shortcutsFeedbackBanner,
                globalCard,
                quickCard,
                mainCard
            }
        };

        RefreshShortcutsPage();
    }

    private Border BuildShortcutRow(ShortcutDefinition def, Control? statusBadge = null)
    {
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = def.DisplayTitle,
                    FontSize = 13.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = UiPalette.InkPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
        if (statusBadge != null)
            titleRow.Children.Add(statusBadge);

        var infoStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                titleRow,
                new TextBlock
                {
                    Text = def.DisplayDescription,
                    FontSize = 11.5,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };

        var recordBtn = UiControls.ActionButton(
            _controller.Preferences.GetShortcutLabel(def.Id),
            padding: new Thickness(12, 6));
        recordBtn.MinWidth = 178;
        recordBtn.Click += (_, _) =>
        {
            if (string.Equals(_recordingShortcutActionId, def.Id, StringComparison.OrdinalIgnoreCase))
            {
                _recordingShortcutActionId = null;
                if (_shortcutsFeedbackBanner != null) _shortcutsFeedbackBanner.IsVisible = false;
            }
            else
            {
                _recordingShortcutActionId = def.Id;
                SetShortcutsFeedback(
                    I18n.Format(
                        "正在录制「{0}」：请直接按下新组合键（支持 Ctrl / Alt / Shift / Win + 字母、数字、空格、回车或功能键；按 Esc 取消）。",
                        "Recording '{0}': press a new key combination now (Ctrl / Alt / Shift / Win + key; press Esc to cancel).",
                        def.DisplayTitle),
                    isError: false,
                    isRecording: true);
            }
            RefreshShortcutsPage();
        };

        var resetBtn = UiControls.ActionButton(I18n.S("重置", "Reset"), padding: new Thickness(10, 6));
        resetBtn.Click += (_, _) =>
        {
            _recordingShortcutActionId = null;
            if (_controller.TryResetShortcut(def.Id, out var err))
            {
                SetShortcutsFeedback(
                    I18n.Format("已将「{0}」恢复默认快捷键 {1}。", "Restored '{0}' to default ({1}).", def.DisplayTitle, def.DefaultBinding.FormatLabel()),
                    isError: false,
                    isRecording: false);
            }
            else if (!string.IsNullOrEmpty(err))
            {
                SetShortcutsFeedback(err, isError: true, isRecording: false);
            }
            RefreshShortcutsPage();
        };

        _shortcutRecordButtons[def.Id] = recordBtn;
        _shortcutResetButtons[def.Id] = resetBtn;

        var actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { recordBtn, resetBtn }
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,Auto") };
        Grid.SetColumn(infoStack, 0);
        Grid.SetColumn(actionsPanel, 2);
        grid.Children.Add(infoStack);
        grid.Children.Add(actionsPanel);

        return new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(13, 10),
            Child = grid
        };
    }

    private static Control BuildFixedShortcutChip(string keycap, string actionLabel) =>
        new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                UiControls.Pill(keycap, UiPalette.CardBg, UiPalette.BorderStrong, UiPalette.InkPrimary, 11),
                new TextBlock { Text = actionLabel, FontSize = 11.5, Foreground = UiPalette.InkMuted, VerticalAlignment = VerticalAlignment.Center }
            }
        };

    private void SetShortcutsFeedback(string message, bool isError, bool isRecording)
    {
        if (_shortcutsFeedbackBanner == null || _shortcutsFeedbackText == null) return;
        _shortcutsFeedbackText.Text = message;
        if (isError)
        {
            _shortcutsFeedbackBanner.Background = UiPalette.DangerBg;
            _shortcutsFeedbackBanner.BorderBrush = UiPalette.DangerBorder;
            _shortcutsFeedbackText.Foreground = UiPalette.DangerText;
        }
        else if (isRecording)
        {
            _shortcutsFeedbackBanner.Background = UiPalette.AccentSoftBg;
            _shortcutsFeedbackBanner.BorderBrush = UiPalette.AccentSoftBorder;
            _shortcutsFeedbackText.Foreground = UiPalette.Accent;
        }
        else
        {
            _shortcutsFeedbackBanner.Background = UiPalette.EmeraldBg;
            _shortcutsFeedbackBanner.BorderBrush = UiPalette.EmeraldBorder;
            _shortcutsFeedbackText.Foreground = UiPalette.EmeraldText;
        }
        _shortcutsFeedbackBanner.IsVisible = true;
    }

    private void RefreshShortcutsPage()
    {
        var p = _controller.Preferences;
        if (_globalHotkeyStatusPill != null && _globalHotkeyStatusText != null)
        {
            bool ok = _controller.HotkeyAvailable;
            _globalHotkeyStatusText.Text = ok ? I18n.S("已生效", "Active") : I18n.S("被占用", "Conflict");
            _globalHotkeyStatusText.Foreground = ok ? UiPalette.EmeraldText : UiPalette.DangerText;
            _globalHotkeyStatusPill.Background = ok ? UiPalette.EmeraldBg : UiPalette.DangerBg;
            _globalHotkeyStatusPill.BorderBrush = ok ? UiPalette.EmeraldBorder : UiPalette.DangerBorder;
        }

        foreach (var def in ShortcutCatalog.All)
        {
            bool isRecordingThis = string.Equals(_recordingShortcutActionId, def.Id, StringComparison.OrdinalIgnoreCase);
            bool customized = p.IsShortcutCustomized(def.Id);

            if (_shortcutRecordButtons.TryGetValue(def.Id, out var btn))
            {
                string label = p.GetShortcutLabel(def.Id);
                bool conflict = def.Scope == ShortcutScope.Global && !_controller.HotkeyAvailable;
                btn.BorderBrush = isRecordingThis ? UiPalette.Accent : (conflict ? UiPalette.DangerBorder : UiPalette.BorderStrong);
                btn.Content = new TextBlock
                {
                    Text = isRecordingThis
                        ? I18n.S("按下新组合键 (Esc 取消)…", "Press keys (Esc to cancel)…")
                        : label,
                    FontFamily = isRecordingThis ? FontFamily.Default : new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12.5,
                    Foreground = isRecordingThis ? UiPalette.Accent : (conflict ? UiPalette.DangerText : UiPalette.InkPrimary),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
            }

            if (_shortcutResetButtons.TryGetValue(def.Id, out var resetBtn))
            {
                resetBtn.IsEnabled = customized;
                resetBtn.Opacity = customized ? 1.0 : 0.45;
            }
        }

        if (_resetAllShortcutsBtn != null)
        {
            bool anyCustom = p.HasAnyCustomizedShortcut();
            _resetAllShortcutsBtn.IsEnabled = anyCustom;
        }
    }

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
        _languageCombo = new ComboBox
        {
            MinWidth = 180,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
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
                ShowTransientFooterNotice(I18n.Format("已生效：界面语言已切换为「{0}」。", "Applied: Interface language switched to '{0}'.", displayLabel));
            }
        };

        var reloadLangBtn = UiControls.ActionButton(
            I18n.S("刷新语言包", "Reload Packs"),
            UiIcons.Refresh);
        reloadLangBtn.Click += (_, _) =>
        {
            _controller.ReloadExternalLanguagePacks();
            RefreshSettingsControls();
        };

        var openLocalesDirBtn = UiControls.ActionButton(
            I18n.S("打开语言包目录", "Open Locales Folder"));
        openLocalesDirBtn.Click += (_, _) =>
        {
            try
            {
                string dir = Preferences.LocalesDirectory;
                Directory.CreateDirectory(dir);
                if (OperatingSystem.IsMacOS())
                {
                    var psi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
                    psi.ArgumentList.Add(dir);
                    Process.Start(psi);
                }
                else if (OperatingSystem.IsLinux())
                {
                    var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                    psi.ArgumentList.Add(dir);
                    Process.Start(psi);
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = dir,
                        UseShellExecute = true
                    });
                }
                ShowTransientFooterNotice(I18n.Format("已打开语言包目录：{0}", "Opened locales folder: {0}", dir));
            }
            catch (Exception ex)
            {
                ShowTransientFooterNotice(I18n.Format("无法打开目录：{0}", "Unable to open folder: {0}", ex.Message), isError: true);
            }
        };

        var exportTemplatesBtn = UiControls.ActionButton(
            I18n.S("导出参考模板", "Export Templates"),
            padding: new Thickness(10, 4));
        exportTemplatesBtn.Click += (_, _) =>
        {
            _controller.ExportTemplateLanguagePacks();
            RefreshSettingsControls();
        };

        _themeCombo = new ComboBox { Height = 36, HorizontalAlignment = HorizontalAlignment.Stretch };
        _themeCombo.Items.Add(I18n.S("跟随系统主题", "Follow System Theme"));
        _themeCombo.Items.Add(I18n.S("浅色模式 (Light)", "Light Mode"));
        _themeCombo.Items.Add(I18n.S("深色模式 (Dark)", "Dark Mode"));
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
            ShowTransientFooterNotice(I18n.Format("已生效：界面主题已切换为「{0}」。", "Applied: Theme switched to '{0}'.", label));
        };

        _autoStartCheck = new ToggleSwitch
        {
            IsVisible = StartupAndElevationService.IsSupported
        };
        _autoStartCheck.IsCheckedChanged += (_, _) =>
        {
            if (!_autoStartCheck.IsVisible || _suppressThemeSelectionEvent) return;
            bool desired = _autoStartCheck.IsChecked == true;
            bool preferElevated = _controller.Preferences.AlwaysRunAsAdmin;
            if (StartupAndElevationService.SetAutoStartEnabled(desired, preferElevated))
            {
                if (desired && preferElevated && StartupAndElevationService.IsRunningAsAdministrator)
                {
                    ShowTransientFooterNotice(I18n.S(
                        "已开启 Windows 开机自启（管理员模式，静默最小化至系统托盘）。",
                        "Enabled Windows startup (Administrator mode, minimized to tray)."));
                }
                else
                {
                    ShowTransientFooterNotice(desired
                        ? I18n.S("已开启 Windows 开机自启（最小化至系统托盘）。", "Enabled Windows startup (minimized to tray).")
                        : I18n.S("已关闭 Windows 开机自启。", "Disabled Windows startup."));
                }
            }
            else
            {
                _suppressThemeSelectionEvent = true;
                try { _autoStartCheck.IsChecked = !desired; }
                finally { _suppressThemeSelectionEvent = false; }
                ShowTransientFooterNotice(I18n.S("无法修改开机自启设置（请通过打包后的 WardType.exe 运行）。", "Could not update startup entry (run from packaged WardType.exe)."), isError: true);
            }
        };

        var langRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto,8,Auto") };
        Grid.SetColumn(_languageCombo, 0);
        Grid.SetColumn(reloadLangBtn, 2);
        Grid.SetColumn(openLocalesDirBtn, 4);
        langRow.Children.Add(_languageCombo);
        langRow.Children.Add(reloadLangBtn);
        langRow.Children.Add(openLocalesDirBtn);

        var startupRow = UiControls.SettingToggleRow(
            I18n.S("开机自动启动", "Launch at Windows Startup"),
            I18n.S("登录系统后静默最小化到系统托盘，不打扰桌面", "Start minimized to the system tray automatically"),
            _autoStartCheck);
        startupRow.IsVisible = StartupAndElevationService.IsSupported;

        var themeRow = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("界面主题 (Dark / Light)", "Appearance Theme (Dark / Light)")), _themeCombo } },
                startupRow
            }
        };

        var guideHeaderGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        guideHeaderGrid.Children.Add(new TextBlock
        {
            Text = I18n.S("如何加载或扩展单语言包", "How to Load or Add Custom Single-Language Packs"),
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
                        Text = I18n.S(
                            "1. 程序已内置简中 / 繁中 / 英文 / 日文 4 套常用语言，默认不会在硬盘生成 WardTypeData/locales/ 目录。",
                            "1. Four common languages (zh-CN, zh-TW, en-US, ja-JP) are built directly into WardType; no WardTypeData/locales/ folder is created until needed."),
                        FontSize = 12,
                        Foreground = UiPalette.InkSecondary,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = I18n.S(
                            "2. 如需扩展其他语言，点击「打开语言包目录」（自动创建目录）或手动新建 WardTypeData/locales/，放入单语言 .json 文件（推荐 BCP-47 命名如 ko-KR.json、de-DE.json，含 code、name、translations 字段；如需参考结构可点右上角「导出参考模板」）。",
                            "2. To add another language, click 'Open Locales Folder' (creates the folder on demand) or create WardTypeData/locales/ manually, and drop a standalone .json pack inside (BCP-47 names like ko-KR.json / de-DE.json recommended, with 'code', 'name', 'translations'; click 'Export Templates' if you want a sample)."),
                        FontSize = 12,
                        Foreground = UiPalette.InkSecondary,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = I18n.S(
                            "3. 点击「刷新语言包」（或重启软件），新语言会自动出现在上方下拉菜单中，选中即可实时生效；未翻译词条自动回退英文。",
                            "3. Click 'Reload Packs' (or restart WardType). The new language appears in the selector above and switches live; untranslated entries fall back to English."),
                        FontSize = 12,
                        Foreground = UiPalette.InkSecondary,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = I18n.Format("语言包目录：{0}", "Locales folder: {0}", Preferences.LocalesDirectory),
                        FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
                        FontSize = 11.5,
                        Foreground = UiPalette.InkMuted,
                        Margin = new Thickness(0, 3, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            }
        };

        var languageCard = UiControls.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = I18n.S("界面语言与单语言包扩展 (i18n)", "Interface Language & Single-Language Packs (i18n)"),
                    FontSize = 15,
                    FontWeight = FontWeight.Bold,
                    Foreground = UiPalette.InkPrimary
                },
                new TextBlock
                {
                    Text = I18n.S(
                        "默认自动跟随系统语言。支持将独立的单语言 JSON 包放入 WardTypeData/locales/ 目录扩展更多语言。",
                        "Defaults to your OS language. Drop standalone single-language JSON files into the WardTypeData/locales/ folder to add or customize languages."),
                    FontSize = 12,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                },
                langRow,
                themeRow,
                languageGuideBox
            }
        });

        // 1. Quick Unlock & Security Card
        _pinStatusLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary };
        _setPinBtn = UiControls.ActionButton(I18n.S("设置 / 修改快捷 PIN", "Set / Change Quick PIN"), UiIcons.Key);
        _setPinBtn.Click += async (_, _) =>
        {
            if (!_controller.IsUnlocked)
            {
                ShowTransientFooterNotice(I18n.S("请先解锁保管库，再设置本地快捷 PIN。", "Please unlock the vault before setting a Quick PIN."), isError: true);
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

        _clearPinBtn = UiControls.ActionButton(I18n.S("清除 PIN", "Clear PIN"), danger: true);
        _clearPinBtn.Click += (_, _) =>
        {
            _controller.ClearQuickPin();
            ShowTransientFooterNotice(I18n.S("已清除本地快捷 PIN。", "Cleared local Quick PIN."));
            RefreshSettingsControls();
        };

        _autoLockCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 35 };
        _autoLockCombo.Items.Add(I18n.S("1 分钟闲置后锁定", "After 1 minute of inactivity"));
        _autoLockCombo.Items.Add(I18n.S("5 分钟闲置后锁定", "After 5 minutes of inactivity"));
        _autoLockCombo.Items.Add(I18n.S("15 分钟闲置后锁定（推荐）", "After 15 minutes of inactivity (Recommended)"));
        _autoLockCombo.Items.Add(I18n.S("30 分钟闲置后锁定", "After 30 minutes of inactivity"));
        _autoLockCombo.Items.Add(I18n.S("60 分钟闲置后锁定", "After 60 minutes of inactivity"));
        _autoLockCombo.Items.Add(I18n.S("仅在系统锁屏或睡眠时锁定", "Only on system lock or sleep"));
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
                _ => 0
            };
            if (minutes == _controller.Preferences.AutoLockMinutes) return;
            _controller.Preferences.AutoLockMinutes = minutes;
            _controller.Preferences.Save();
            string label = _autoLockCombo.SelectedItem?.ToString() ?? string.Empty;
            ShowTransientFooterNotice(I18n.Format("已生效：自动锁定策略已设为「{0}」。", "Applied: Auto-lock policy set to '{0}'.", label));
        };

        _autoSyncCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 35 };
        _autoSyncCombo.Items.Add(I18n.S("关闭自动同步（仅手动）", "Off (Manual Sync Only)"));
        _autoSyncCombo.Items.Add(I18n.S("每 15 分钟自动同步", "Every 15 minutes"));
        _autoSyncCombo.Items.Add(I18n.S("每 30 分钟自动同步", "Every 30 minutes"));
        _autoSyncCombo.Items.Add(I18n.S("每 60 分钟自动同步", "Every 60 minutes"));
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
            ShowTransientFooterNotice(I18n.Format("已生效：后台定时自动同步已设为「{0}」。", "Applied: Background auto-sync set to '{0}'.", label));
        };

        _clipboardTtlInput = new NumericUpDown { Minimum = 5, Maximum = 300, Increment = 5, HorizontalAlignment = HorizontalAlignment.Stretch, FormatString = "0" };
        _clipboardTtlInput.ValueChanged += (_, e) =>
        {
            if (_suppressThemeSelectionEvent || !e.NewValue.HasValue) return;
            int val = Math.Clamp((int)Math.Round(e.NewValue.Value), 5, 300);
            if (val == _controller.Preferences.ClipboardClearSeconds) return;
            _controller.Preferences.ClipboardClearSeconds = val;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(I18n.Format("已生效：剪贴板密码自动清空已设为 {0} 秒。", "Applied: Clipboard auto-clear set to {0}s.", val));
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
        _addAccountBtn = UiControls.ActionButton(I18n.S("添加并行账号…", "Add Parallel Account…"), UiIcons.Plus, padding: new Thickness(12, 5));
        _addAccountBtn.Click += async (_, _) => await OpenAccountLoginFormAsync(targetAccountId: null, createNewAccount: true);
        _connectFirstAccountBtn = UiControls.ActionButton(
            I18n.S("连接账号…", "Connect Account…", "連線帳號…", "アカウントに接続…"), UiIcons.Key, padding: new Thickness(12, 5));
        _connectFirstAccountBtn.Click += async (_, _) => await OpenAccountLoginFormAsync(createNewAccount: true);

        var accountsHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        accountsHeader.Children.Add(new TextBlock
        {
            Text = I18n.S("账号凭据、快捷解锁与安全防护", "Account Credentials, Quick Unlock & Security"),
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
            ColumnDefinitions = new ColumnDefinitions("1.35*,12,1*,12,0.7*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("自动锁定策略", "Auto-Lock Policy")), _autoLockCombo } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("后台定时自动同步 · Pro", "Background Auto-Sync · Pro", "背景定時自動同步 · Pro", "バックグラウンド自動同期 · Pro")), _autoSyncCombo } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("剪贴板密码自动清空（秒）", "Clear Clipboard After (seconds)")), _clipboardTtlInput } }
            }
        };
        Grid.SetColumn((Control)lockGrid.Children[1], 2);
        Grid.SetColumn((Control)lockGrid.Children[2], 4);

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

        var securityCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                accountsHeader,
                _settingsAccountsListPanel,
                new Border { Height = 1, Background = UiPalette.BorderSubtle },
                BuildSettingActionRow(_pinStatusLabel, _setPinBtn, _clearPinBtn),
                lockGrid
            }
        });

        // 3. Auto-Type & Server Card
        _tabDelayInput = new NumericUpDown { Minimum = 50, Maximum = 3000, Increment = 20, Width = 150, HorizontalAlignment = HorizontalAlignment.Left, FormatString = "0" };
        _tabDelayInput.ValueChanged += (_, e) =>
        {
            if (_suppressThemeSelectionEvent || !e.NewValue.HasValue) return;
            int val = Math.Clamp((int)Math.Round(e.NewValue.Value), 50, 3000);
            if (val == _controller.Preferences.Delay) return;
            _controller.Preferences.Delay = val;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(I18n.Format("已生效：Tab 切换输入框后等待已设为 {0} 毫秒。", "Applied: Delay after Tab set to {0} ms.", val));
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

        _charIntervalInput = new NumericUpDown { Minimum = 0, Maximum = 50, Increment = 1, Width = 150, HorizontalAlignment = HorizontalAlignment.Left, FormatString = "0" };
        _charIntervalInput.ValueChanged += (_, e) =>
        {
            if (_suppressThemeSelectionEvent || !e.NewValue.HasValue) return;
            int val = Math.Clamp((int)Math.Round(e.NewValue.Value), 0, 50);
            if (val == _controller.Preferences.KeyPressIntervalMs) return;
            _controller.Preferences.KeyPressIntervalMs = val;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(I18n.Format("已生效：单字符输入间隔已设为 {0} 毫秒。", "Applied: Per-character interval set to {0} ms.", val));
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

        _defaultSequenceBox = new TextBox
        {
            Watermark = AutoTypeSequence.DefaultSequence,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _defaultSequenceBox.Classes.Add("clearButton");
        _hideQuickAccessOnBlurCheck = new ToggleSwitch();
        _hideQuickAccessOnBlurCheck.IsCheckedChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent) return;
            _controller.Preferences.HideQuickAccessOnBlur = _hideQuickAccessOnBlurCheck.IsChecked == true;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(_controller.Preferences.HideQuickAccessOnBlur
                ? I18n.S("已开启：快捷填充面板失焦时自动隐藏。", "Enabled: Quick Access auto-hides when unfocused.")
                : I18n.S("已关闭：快捷填充面板失焦后保持显示（按 Esc 关闭）。", "Disabled: Quick Access stays visible until dismissed with Esc."));
        };
        _autoSubmitCheck = new ToggleSwitch();
        _autoSubmitCheck.IsCheckedChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent) return;
            _controller.Preferences.AutoSubmitEnter = _autoSubmitCheck.IsChecked == true;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(_controller.Preferences.AutoSubmitEnter
                ? I18n.S("已开启：填充密码后自动发送 Enter 提交登录。", "Enabled: Auto-submit with Enter after typing password.")
                : I18n.S("已关闭：填充密码后不再自动发送 Enter。", "Disabled: Do not press Enter automatically after typing password."));
        };
        _copyTotpAfterFillCheck = new ToggleSwitch();
        _copyTotpAfterFillCheck.IsCheckedChanged += (_, _) =>
        {
            if (_suppressThemeSelectionEvent) return;
            if (!_controller.IsProActive) return;
            _controller.Preferences.CopyTotpAfterAutofill = _copyTotpAfterFillCheck.IsChecked == true;
            _controller.Preferences.Save();
            ShowTransientFooterNotice(_controller.Preferences.CopyTotpAfterAutofill
                ? I18n.S("已开启：自动填充后接力复制 2FA 验证码 (TOTP)。", "Enabled: Copy 2FA TOTP code automatically after autofill.")
                : I18n.S("已关闭：自动填充后不再自动复制 2FA 验证码。", "Disabled: Do not copy 2FA TOTP code after autofill."));
        };
        _privateCliPipeCheck = new ToggleSwitch();
        _privateCliPipeCheck.IsCheckedChanged += (_, _) =>
        {
            if (!_suppressThemeSelectionEvent)
                _controller.SetPrivateCliMode(_privateCliPipeCheck.IsChecked == true);
        };
        _serverUrlBox = new TextBox { Watermark = "https://vault.bitwarden.com", Height = 36, CornerRadius = new CornerRadius(8) };
        _mirrorUrlBox = new TextBox
        {
            Watermark = I18n.S(
                "例如 https://proxy.example.com/ （留空则直连 GitHub，查询失败自动回退直连）",
                "e.g. https://proxy.example.com/ (leave blank for direct GitHub; auto-falls back on error)"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _mirrorUrlBox.Classes.Add("clearButton");

        var elevateSelfBtn = UiControls.ActionButton(
            StartupAndElevationService.IsRunningAsAdministrator
                ? I18n.S("切换为普通权限重启", "Restart as Standard User")
                : I18n.S("以管理员身份重启（支持管理员权限软件填充）", "Restart as Administrator (Support Elevated Apps)"),
            UiIcons.Shield);
        elevateSelfBtn.IsVisible = StartupAndElevationService.IsSupported;
        elevateSelfBtn.Click += async (_, _) =>
        {
            if (StartupAndElevationService.IsRunningAsAdministrator)
            {
                bool prevAlwaysAdmin = _controller.Preferences.AlwaysRunAsAdmin;
                _controller.Preferences.AlwaysRunAsAdmin = false;
                _controller.Preferences.Save();
                StartupAndElevationService.SyncAutoStartRegistration(preferElevated: false);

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
                    StartupAndElevationService.SyncAutoStartRegistration(preferElevated: prevAlwaysAdmin);
                    ShowTransientFooterNotice(
                        err ?? I18n.S("无法以普通权限重启（请通过打包后的 WardType.exe 运行）。", "Could not restart as standard user (run from packaged WardType.exe)."),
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
                            ? I18n.S("已取消管理员授权。", "Administrator prompt canceled.")
                            : (err ?? I18n.S("无法以管理员身份重启（请通过打包后的 WardType.exe 运行）。", "Could not restart as Administrator (run from packaged WardType.exe).")),
                        isError: true);
                }
            }
        };

        var macAccessibilityBtn = UiControls.ActionButton(
            OperatingSystem.IsMacOS() && MacOsWindowPlatform.IsAccessibilityTrusted()
                ? I18n.S("已授予 macOS 辅助功能权限", "macOS Accessibility Permission Granted")
                : I18n.S("授权 macOS 辅助功能（启用自动填充）", "Grant macOS Accessibility Permission"),
            UiIcons.Shield);
        macAccessibilityBtn.IsVisible = OperatingSystem.IsMacOS();
        macAccessibilityBtn.IsEnabled = OperatingSystem.IsMacOS() && !MacOsWindowPlatform.IsAccessibilityTrusted();
        macAccessibilityBtn.Click += (_, _) =>
        {
            if (MacOsWindowPlatform.OpenAccessibilitySettings())
            {
                ShowTransientFooterNotice(I18n.S(
                    "已打开「系统设置 → 隐私与安全性 → 辅助功能」，勾选 WardType 后立即生效。",
                    "Opened System Settings → Privacy & Security → Accessibility; enable WardType to activate Auto-Type."));
            }
        };

        var copyDiagBtn = UiControls.ActionButton(I18n.S("复制脱敏诊断报告", "Copy Redacted Diagnostics"), UiIcons.Copy);
        copyDiagBtn.Click += async (_, _) =>
        {
            if (Clipboard != null)
            {
                await Clipboard.SetTextAsync(_controller.BuildRedactedDiagnosticReport());
                ShowTransientFooterNotice(I18n.S("已复制脱敏诊断报告到剪贴板（不含任何密码、邮箱或网址）。", "Redacted diagnostic report copied to clipboard (no secrets, emails, or URLs)."));
            }
        };

        _resetAppBtn = UiControls.ActionButton(I18n.S("重置应用", "Reset App"), danger: true);
        _resetAppBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _resetAppBtn.Margin = new Thickness(0, 4, 0, 0);
        _resetAppBtn.Click += async (_, _) => await ConfirmResetApplicationAsync();

        var timingGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,16,*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("Tab 切换输入框后等待（毫秒）", "Delay After Tab Key (ms)")), _tabDelayInput } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("单字符输入间隔（毫秒，防丢字）", "Per-Character Interval (ms)")), _charIntervalInput } }
            }
        };
        Grid.SetColumn((Control)timingGrid.Children[1], 2);

        elevateSelfBtn.Margin = new Thickness(0, 0, 8, 6);
        macAccessibilityBtn.Margin = new Thickness(0, 0, 8, 6);
        copyDiagBtn.Margin = new Thickness(0, 0, 8, 6);
        var utilityRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { elevateSelfBtn, macAccessibilityBtn, copyDiagBtn }
        };

        async Task CommitServerUrlAsync()
        {
            if (_isSavingServerUrl) return;
            var primary = _controller.PrimaryAccount;
            if (primary == null) return;
            var p = _controller.Preferences;
            string candidate = (_serverUrlBox.Text ?? string.Empty).Trim().TrimEnd('/');
            if (string.Equals(primary.Server, candidate, StringComparison.OrdinalIgnoreCase))
            {
                _serverUrlBox.Text = primary.Server;
                return;
            }

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsedUri) ||
                parsedUri.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(parsedUri.UserInfo) ||
                !string.IsNullOrEmpty(parsedUri.Query) ||
                !string.IsNullOrEmpty(parsedUri.Fragment))
            {
                _serverUrlBox.Text = primary.Server;
                ShowTransientFooterNotice(
                    I18n.S("请输入有效的 HTTPS 服务器地址，例如 https://vault.bitwarden.com 。", "Please enter a valid HTTPS server URL, e.g. https://vault.bitwarden.com."),
                    isError: true);
                return;
            }

            if (primary.Status == VaultStatus.SignedIn)
            {
                _serverUrlBox.Text = primary.Server;
                ShowTransientFooterNotice(
                    I18n.S("请先在上方点击「退出登录」，再切换服务器地址。", "Please click 'Sign Out' above before changing the server URL."),
                    isError: true);
                return;
            }

            _isSavingServerUrl = true;
            try
            {
                _controller.UpdateAccountProfile(primary.Id, primary.Profile.Label, primary.BadgeColor, candidate);
                _serverUrlBox.Text = candidate;
                _controller.RebuildVaultForSettings();
                if (!string.IsNullOrEmpty(_controller.CliPath))
                    await _controller.InitializeStatusAsync();
                ShowTransientFooterNotice(I18n.Format("已生效：Bitwarden 服务器地址已更新为 {0}", "Applied: Bitwarden server URL updated to {0}", candidate));
            }
            catch (VaultException ex)
            {
                _serverUrlBox.Text = primary.Server;
                ShowTransientFooterNotice(ex.Message, isError: true);
            }
            finally
            {
                _isSavingServerUrl = false;
            }
        }
        _serverUrlBox.LostFocus += async (_, _) => await CommitServerUrlAsync();
        _serverUrlBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await CommitServerUrlAsync();
            }
        };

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
                ? I18n.S("已设为直连 GitHub。", "Configured for direct GitHub connection.")
                : I18n.Format("已保存全局加速前缀：{0}", "Saved global mirror prefix: {0}", norm));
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

        var resetDefaultSeqBtn = UiControls.ActionButton(I18n.S("恢复默认", "Reset"));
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
                ShowTransientFooterNotice(seqErr ?? I18n.S("无效的自动填充序列。", "Invalid Auto-Type sequence."), isError: true);
                return;
            }
            _controller.Preferences.DefaultAutoTypeSequence = candidate;
            _controller.Preferences.Save();
            _defaultSequenceBox.Text = candidate;
            ShowTransientFooterNotice(I18n.Format("已生效：全局默认按键序列已更新为 {0}", "Applied: Global default sequence updated to {0}", candidate));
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

        _singleServerUrlSection = new StackPanel
        {
            Children =
            {
                UiControls.SectionLabel(I18n.S("Bitwarden 服务器地址（官方云 US / EU 或自建 Vaultwarden HTTPS 地址）", "Bitwarden Server URL (Official US / EU Cloud or self-hosted Vaultwarden HTTPS URL)")),
                _serverUrlBox
            }
        };

        var behaviorCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = I18n.S("Auto-Type 行为、服务器与网络", "Auto-Type Behavior, Server & Network"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                timingGrid,
                new StackPanel
                {
                    Children =
                    {
                        UiControls.SectionLabel(I18n.S("全局默认按键序列 · Pro（规则未指定专属序列时生效）", "Global Default Keystroke Sequence · Pro (used when a rule has no custom sequence)", "全域預設按鍵序列 · Pro（規則未指定專屬序列時生效）", "既定のキーシーケンス · Pro（ルールにシーケンスがない場合に使用）")),
                        defaultSeqRow
                    }
                },
                new Border { Height = 1, Background = UiPalette.BorderSubtle },
                UiControls.SettingToggleRow(
                    I18n.S("快捷填充面板失焦时自动隐藏", "Auto-Hide Quick Access on Blur"),
                    I18n.S("点击面板外部或切换到其他窗口时自动关闭悬浮填充面板", "Automatically dismiss the floating Quick Access panel when clicking outside or switching windows"),
                    _hideQuickAccessOnBlurCheck),
                UiControls.SettingToggleRow(
                    I18n.S("填充密码后自动发送 Enter 提交登录", "Auto-Submit with Enter"),
                    I18n.S("默认在自动输入密码完毕后紧接按下回车键", "Automatically press Enter after typing password by default"),
                    _autoSubmitCheck),
                UiControls.SettingToggleRow(
                    I18n.S("自动填充后复制验证码 · Pro", "Copy TOTP After Autofill · Pro", "自動填寫後複製驗證碼 · Pro", "自動入力後に TOTP をコピー · Pro"),
                    I18n.S("若登录条目包含两步验证，填充后自动安全复制动态码", "Automatically copy live TOTP code to clipboard for 2FA entries"),
                    _copyTotpAfterFillCheck),
                new Border { Height = 1, Background = UiPalette.BorderSubtle },
                new StackPanel
                {
                    IsVisible = OperatingSystem.IsWindows(),
                    Children =
                    {
                        UiControls.SettingToggleRow(
                            I18n.S("保管库极速模式", "Vault Fast Mode", "保管庫極速模式", "保管庫の高速モード"),
                            I18n.S("用专用管道复用 Bitwarden CLI。不支持时按次调用。",
                                "Reuse Bitwarden CLI over a private pipe. Fall back to individual commands when unavailable.",
                                "使用專用管道重複使用 Bitwarden CLI。不支援時按次呼叫。",
                                "専用パイプで Bitwarden CLI を再利用します。利用できない場合はコマンドごとに実行します。"),
                            _privateCliPipeCheck)
                    }
                },
                _singleServerUrlSection,
                new StackPanel
                {
                    Children =
                    {
                        UiControls.SectionLabel(I18n.S("GitHub HTTPS 加速前缀（可选，全局应用于核心下载与软件更新）", "GitHub HTTPS Mirror Prefix (Optional, shared by Core CLI & App Updates)")),
                        _mirrorUrlBox
                    }
                },
                utilityRow,
                _resetAppBtn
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
                        new TextBlock { Text = I18n.S("偏好设置", "Settings"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.S(
                                "修改选项立即生效，输入框失焦或按回车自动保存；支持自定义语言包、快捷 PIN、输入节奏及服务器地址。",
                                "Selectors and switches apply immediately; text fields save on blur or Enter. Configure languages, Quick PIN, Auto-Type timing, and server URL."),
                            FontSize = 13,
                            Foreground = UiPalette.InkMuted,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                },
                languageCard,
                securityCard,
                behaviorCard
            }
        };
    }

    private void RefreshSettingsControls()
    {
        var p = _controller.Preferences;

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
        _singleServerUrlSection.IsVisible = _controller.Accounts.Count == 1;

        bool hasPin = _controller.QuickUnlock.HasPinConfigured;
        int enrolledCount = _controller.QuickUnlock.EnrolledAccountCount;
        if (!signedIn)
        {
            _pinStatusLabel.Text = I18n.S("快捷 PIN 与自动锁定：请先登录 Bitwarden 账号", "Quick PIN & Auto-Lock: Sign in to enable");
        }
        else if (hasPin)
        {
            _pinStatusLabel.Text = _controller.HasMultipleAccounts
                ? I18n.Format("快捷 PIN：已启用（已绑定 {0} 个保管库，输一次即可并行解锁；新增库后可重新设置 PIN 以纳入）", "Quick PIN: Enabled ({0} vault(s) bound for parallel unlock; re-set PIN after unlocking additional vaults)", enrolledCount)
                : I18n.S("快捷 PIN：已启用", "Quick PIN: Enabled");
        }
        else
        {
            _pinStatusLabel.Text = _controller.HasMultipleAccounts
                ? I18n.S("快捷 PIN：未设置（未设 PIN 时需按各自保管库的主密码分别解锁；设置 PIN 后可一键并行全解）", "Quick PIN: Not set (unlock each vault with its own Master Password, or set one PIN to unlock all in parallel)")
                : I18n.S("快捷 PIN：未设置（解锁时输入服务端主密码）", "Quick PIN: Not set (Master Password required to unlock)");
        }
        _setPinBtn.IsEnabled = signedIn && _controller.IsUnlocked;
        _clearPinBtn.IsVisible = signedIn && hasPin;
        _autoLockCombo.IsEnabled = signedIn;

        _suppressThemeSelectionEvent = true;
        try
        {
            _autoLockCombo.SelectedIndex = p.AutoLockMinutes switch
            {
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
            _autoSubmitCheck.IsChecked = p.AutoSubmitEnter;
            _copyTotpAfterFillCheck.IsEnabled = _controller.IsProActive;
            _copyTotpAfterFillCheck.IsChecked = _controller.IsProActive && p.CopyTotpAfterAutofill;
            _privateCliPipeCheck.IsChecked = p.UsePrivateCliPipe;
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
        _serverUrlBox.Text = p.Server;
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
                    Text = I18n.S("请先连接一个 Bitwarden 或 Vaultwarden 账号。", "Connect a Bitwarden or Vaultwarden account to get started.",
                        "請先連線至 Bitwarden 或 Vaultwarden 帳號。", "最初に Bitwarden または Vaultwarden のアカウントに接続してください。"),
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
                    AddTag(I18n.Format("已解锁 · {0} 条", "Unlocked · {0}", session.Entries.Count), "Green");
                else if (isSignedIn)
                    AddTag(I18n.S("已锁定", "Locked"), "Amber");
                else
                    AddTag(I18n.S("未登录", "Signed Out"), "Grey");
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
                var connectBtn = UiControls.ActionButton(I18n.S("连接登录…", "Connect…"), UiIcons.Key, primary: !_controller.HasMultipleAccounts, padding: new Thickness(10, 4));
                connectBtn.IsEnabled = !session.IsBusy;
                connectBtn.Click += async (_, _) => await OpenAccountLoginFormAsync(session.Id, createNewAccount: false);
                AddAct(connectBtn);
            }
            else if (session != null && !session.IsUnlocked)
            {
                var unlockBtn = UiControls.ActionButton(I18n.S("解锁…", "Unlock…"), UiIcons.Unlock, primary: true, padding: new Thickness(10, 4));
                unlockBtn.IsEnabled = !session.IsBusy;
                unlockBtn.Click += async (_, _) => await OpenUnlockDialogAsync(session.Id);
                AddAct(unlockBtn);
            }
            else if (session != null)
            {
                var syncBtn = UiControls.ActionButton(I18n.S("同步", "Sync"), UiIcons.Refresh, padding: new Thickness(10, 4));
                syncBtn.IsEnabled = !session.IsBusy;
                syncBtn.Click += async (_, _) => await _controller.SyncAccountAsync(session.Id);
                AddAct(syncBtn);

                var lockBtn = UiControls.ActionButton(I18n.S("锁定", "Lock"), UiIcons.Lock, padding: new Thickness(10, 4));
                lockBtn.IsEnabled = !session.IsBusy;
                lockBtn.Click += (_, _) => _controller.LockAccount(session.Id);
                AddAct(lockBtn);
            }

            if (session != null)
            {
                var editProfileBtn = UiControls.ActionButton(I18n.S("编辑", "Edit"), UiIcons.Edit, padding: new Thickness(10, 4));
                editProfileBtn.IsEnabled = !session.IsBusy;
                editProfileBtn.Click += async (_, _) =>
                {
                    var dlg = new AccountProfileEditDialog(_controller, session);
                    _activeSensitiveDialog = dlg;
                    try
                    {
                        if (await dlg.ShowDialog<bool>(this))
                        {
                            ShowTransientFooterNotice(I18n.Format("已更新保管库「{0}」信息。", "Updated vault '{0}' profile.", session.DisplayLabel));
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
                var signOutBtn = UiControls.ActionButton(I18n.S("退出登录", "Sign Out"), danger: true, padding: new Thickness(10, 4));
                signOutBtn.IsEnabled = canManage;
                signOutBtn.Click += async (_, _) => await ConfirmLogoutAsync(profile);
                AddAct(signOutBtn);
            }

            var removeBtn = UiControls.ActionButton(I18n.S("移除", "Remove"), danger: true, padding: new Thickness(10, 4));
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

    private static string AccountInUseLabel() => I18n.S("使用中", "In Use", "使用中", "使用中");

    private static string AccountInactiveLabel() => I18n.S("未启用", "Inactive", "未啟用", "無効");

    private async Task ConfirmLogoutAsync(AccountProfile profile)
    {
        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        var confirmBtn = UiControls.ActionButton(I18n.S("确认退出登录", "Sign Out"), danger: true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, confirmBtn }
        };

        var dlg = new Window
        {
            Title = I18n.S("确认退出登录", "Confirm Sign Out"),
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
                "退出「{0}」会清除该账号的本地保管库缓存、已保存的登录信息与本机窗口记忆，并保留账号配置。",
                "Signing out of '{0}' clears its local vault cache, saved login, and local window bindings. Its profile stays on the list.",
                profile.GetDisplayLabel())
            : I18n.S(
                "退出登录后将注销当前 Bitwarden 会话，并清除本机保管库缓存、已保存的登录信息、快捷 PIN 与本机窗口记忆；语言、主题、快捷键及已下载的 CLI 核心会保留。",
                "Signing out logs out your Bitwarden session and clears local vault cache, saved login info, Quick PIN, and local window bindings. Language, theme, shortcuts, and downloaded CLI core are preserved.");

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
                ? I18n.Format("退出「{0}」", "Sign Out of '{0}'", profile.GetDisplayLabel())
                : I18n.S("退出 Bitwarden 账号", "Sign Out of Bitwarden"),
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
        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        var confirmBtn = UiControls.ActionButton(I18n.S("确认移除", "Remove Vault"), danger: true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, confirmBtn }
        };

        var dlg = new Window
        {
            Title = I18n.S("移除保管库", "Remove Vault"),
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
                "确认移除保管库「{0}」（{1}）？将退出该账号并删除其本机独立缓存目录，不会删除远端服务器上的任何数据。",
                "Remove vault '{0}' ({1})? This signs out the account and deletes its isolated local cache folder without affecting any remote server data.",
                profile.GetDisplayLabel(),
                profile.Server),
            FontSize = 13,
            Foreground = UiPalette.InkSecondary,
            TextWrapping = TextWrapping.Wrap
        });

        dlg.Content = UiControls.WrapImmersiveDialogChrome(
            dlg,
            I18n.Format("移除「{0}」", "Remove '{0}'", profile.GetDisplayLabel()),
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
            Content = I18n.S("同时删除已下载的 Bitwarden CLI 核心（core/）", "Also delete downloaded Bitwarden CLI cores (core/)"),
            IsChecked = false,
            FontSize = 12.5
        };

        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        var confirmBtn = UiControls.ActionButton(I18n.S("确认重置应用", "Reset App"), danger: true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, confirmBtn }
        };

        var dlg = new Window
        {
            Title = I18n.S("确认重置应用", "Confirm App Reset"),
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
                    Text = I18n.S(
                        "重置应用将退出当前 Bitwarden 账号，清除本机缓存、快捷 PIN 与已保存凭据，并将语言、主题、全部快捷键、服务器地址、GitHub 加速前缀及开机自启恢复为出厂默认状态。",
                        "Resetting the app signs out your Bitwarden account, wipes local cache, Quick PIN, and saved credentials, and restores language, theme, shortcuts, server URL, GitHub mirror, and auto-start to factory defaults."),
                    FontSize = 13,
                    Foreground = UiPalette.InkSecondary,
                    TextWrapping = TextWrapping.Wrap
                },
                deleteCoreCheck
            }
        });

        dlg.Content = UiControls.WrapImmersiveDialogChrome(
            dlg,
            I18n.S("重置 WardType 到出厂默认", "Reset WardType to Defaults"),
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
            I18n.S("配置加速…", "Configure Mirror…"),
            padding: new Thickness(10, 5));
        configBtn.Click += async (_, _) => await OpenGitHubMirrorDialogAsync();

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

    private void RefreshGitHubMirrorDisplays()
    {
        string mirror = _controller.Preferences.GitHubMirror ?? string.Empty;
        string display = string.IsNullOrEmpty(mirror)
            ? I18n.S("GitHub 通道：直连 GitHub（网络受限时可点击右侧配置加速前缀）", "GitHub Route: Direct GitHub (click Configure Mirror if needed)")
            : I18n.Format("GitHub 通道：{0}（失败自动回退直连）", "GitHub Route: {0} (auto-falls back to direct)", mirror);

        if (_coreMirrorStatusText != null)
            _coreMirrorStatusText.Text = display;
        if (_aboutMirrorStatusText != null)
            _aboutMirrorStatusText.Text = display;
        if (_mirrorUrlBox != null && !string.Equals(_mirrorUrlBox.Text, mirror, StringComparison.Ordinal))
            _mirrorUrlBox.Text = mirror;
    }

    private async Task OpenGitHubMirrorDialogAsync()
    {
        var inputBox = new TextBox
        {
            Text = _controller.Preferences.GitHubMirror,
            Watermark = I18n.S(
                "例如 https://proxy.example.com/ （留空则直连 GitHub）",
                "e.g. https://proxy.example.com/ (leave blank for direct GitHub)"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        inputBox.Classes.Add("clearButton");

        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.DangerText,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var resetDirectBtn = UiControls.ActionButton(I18n.S("恢复直连", "Use Direct"));
        UiControls.WithSemiTheme(resetDirectBtn, "BorderlessButton");
        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        var saveBtn = UiControls.ActionButton(I18n.S("保存", "Save"), primary: true);

        var footerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,8,Auto") };
        Grid.SetColumn(resetDirectBtn, 0);
        Grid.SetColumn(cancelBtn, 2);
        Grid.SetColumn(saveBtn, 4);
        footerGrid.Children.Add(resetDirectBtn);
        footerGrid.Children.Add(cancelBtn);
        footerGrid.Children.Add(saveBtn);

        var dlg = new Window
        {
            Title = I18n.S("配置 GitHub HTTPS 加速前缀", "Configure GitHub HTTPS Mirror"),
            Icon = UiPalette.CreateBrandWindowIcon(),
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = UiPalette.CanvasBg
        };

        var mirrorBody = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                inputBox,
                errorText
            }
        });

        dlg.Content = UiControls.WrapImmersiveDialogChrome(
            dlg,
            I18n.S("配置 GitHub HTTPS 加速前缀", "Configure GitHub HTTPS Mirror"),
            I18n.S(
                "全局同步应用于「核心管理」与「关于与更新」（等同于偏好设置中的同名配置）。留空则直连 GitHub；若加速节点超时或不可用，系统会自动回退直连。",
                "Shared globally by both Core CLI and About & Updates (synced with Settings). Leave blank for direct GitHub; failed mirror requests automatically fall back to direct."),
            body: mirrorBody,
            footer: footerGrid,
            onClose: () => dlg.Close());

        void ApplyAndClose(string? rawValue)
        {
            try
            {
                string norm = CoreManager.NormalizeMirror(rawValue);
                _controller.Preferences.GitHubMirror = norm;
                _controller.Preferences.Save();
                RefreshGitHubMirrorDisplays();
                if (_activePageIndex == 4)
                    _ = LoadChangelogAsync();
                ShowTransientFooterNotice(string.IsNullOrEmpty(norm)
                    ? I18n.S("已设为直连 GitHub。", "Configured for direct GitHub connection.")
                    : I18n.Format("已保存全局加速前缀：{0}", "Saved global mirror prefix: {0}", norm));
                dlg.Close();
            }
            catch (CoreException ex)
            {
                errorText.Text = ex.Message;
                errorText.IsVisible = true;
            }
        }

        resetDirectBtn.Click += (_, _) => ApplyAndClose(string.Empty);
        cancelBtn.Click += (_, _) => dlg.Close();
        saveBtn.Click += (_, _) => ApplyAndClose(inputBox.Text);
        dlg.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; }
            else if (e.Key == Key.Enter) { ApplyAndClose(inputBox.Text); e.Handled = true; }
        };
        dlg.Opened += (_, _) =>
        {
            inputBox.Focus();
            inputBox.SelectAll();
        };

        _activeSensitiveDialog = dlg;
        try
        {
            await dlg.ShowDialog(this);
        }
        finally
        {
            if (ReferenceEquals(_activeSensitiveDialog, dlg))
                _activeSensitiveDialog = null;
        }
    }

    private void OnLanguageChanged()
    {
        UpdateWindowTitle();

        // 1. Update Navigation Rail & Quick Theme Switcher ToolTips
        ToolTip.SetTip(_themeLightRadio, I18n.S("亮色模式", "Light Theme"));
        ToolTip.SetTip(_themeDarkRadio, I18n.S("暗色模式", "Dark Theme"));
        ToolTip.SetTip(_themeSystemRadio, I18n.S("跟随系统", "Follow System"));
        _navVaultLabel.Text = I18n.S("保管库", "Vault");
        _navCoreLabel.Text = I18n.S("核心管理", "Core CLI");
        _navShortcutsLabel.Text = I18n.S("快捷键", "Shortcuts");
        _navSettingsLabel.Text = I18n.S("偏好设置", "Settings");
        _navAboutLabel.Text = I18n.S("关于与更新", "About & Updates");
        _navGeneratorLabel.Text = I18n.S("密码生成器", "Password Generator");
        _railBottomTitle.Text = I18n.S("全局快捷填充", "Global Auto-Type");
        _railChangeHotkeyLabel.Text = I18n.S("修改快捷键 →", "Change shortcut →");

        // 2. Update Top Bar Breadcrumb & Vault Master Toolbar & Filter Bar
        _topBarBreadcrumb.Text = _activePageIndex switch
        {
            1 => I18n.S("核心管理", "Core CLI"),
            2 => I18n.S("快捷键管理", "Shortcut Manager"),
            3 => I18n.S("偏好设置", "Settings"),
            4 => I18n.S("关于与更新", "About & Updates"),
            _ => I18n.S("保管库", "Vault")
        };
        _vaultMasterHeaderTitle.Text = I18n.S("登录条目", "Logins");
        _vaultSearchBox.Watermark = I18n.S("搜索名称、用户名或域名…", "Search name, username, or domain…");
        _filterAllBtn.Content = I18n.S("全部", "All");
        _filterFavBtn.Content = I18n.S("★ 收藏", "★ Favorites");
        _filterRulesBtn.Content = I18n.S("已绑规则", "With Rules");
        RefreshAccountFilterItems();
        RefreshFolderFilterItems();
        _newEntryBtn = UiControls.ActionButton(I18n.S("新建", "New"), UiIcons.Plus, primary: true, padding: new Thickness(12, 6));
        _newEntryBtn.Click += async (_, _) => await OpenEntryEditorAsync(existing: null);
        _syncVaultBtn = UiControls.ActionButton(I18n.S("同步", "Sync"), UiIcons.Refresh, padding: new Thickness(12, 6));
        _syncVaultBtn.Click += async (_, _) => await _controller.SyncVaultAsync();
        _vaultToolbarBtns.Children.Clear();
        _vaultToolbarBtns.Children.Add(_newEntryBtn);
        _vaultToolbarBtns.Children.Add(_syncVaultBtn);

        // Force master ListBox item templates to re-render badges
        _entriesListBox.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<LoginSummary>(BuildMasterListRow);

        // 3. Re-populate Core Manager, Shortcuts, Settings & About pages
        PopulateCoreManagerPage(_corePage);
        PopulateShortcutsPage(_shortcutsPage);
        PopulateSettingsPage(_settingsPage);
        PopulateAboutPage(_aboutPage);

        // 4. Refresh live state across all panes
        _steadyFooterStatus = BuildSteadyFooterStatus();
        if (!_footerToastTimer.IsEnabled)
        {
            _footerStatusDot.Background = UiPalette.Accent;
            _footerStatusText.Text = _steadyFooterStatus;
        }
        OnControllerStateChanged();
        RenderInspectorPane();
        RefreshCoreLists();
        RefreshShortcutsPage();
        RefreshSettingsControls();
    }

    // =========================================================================
    // Hotkey Recording, Navigation & Lifecycle Sync
    // =========================================================================
    private async void OnWindowPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        _controller.TouchActivity();

        if (!string.IsNullOrEmpty(_recordingShortcutActionId))
        {
            e.Handled = true;
            if (e.Key == Key.Escape)
            {
                _recordingShortcutActionId = null;
                SetShortcutsFeedback(I18n.S("已取消录制快捷键。", "Shortcut recording canceled."), isError: false, isRecording: false);
                RefreshShortcutsPage();
                return;
            }

            if (AvaloniaShortcutHelper.IsPureModifierKey(e.Key))
                return;

            if (!AvaloniaShortcutHelper.TryExtractShortcut(e, out var mods, out uint vk))
            {
                SetShortcutsFeedback(
                    I18n.S(
                        "请至少按住一个修饰键（Ctrl / Alt / Shift / Win）并搭配普通按键。",
                        "Please hold at least one modifier key (Ctrl / Alt / Shift / Win) with a regular key."),
                    isError: true,
                    isRecording: false);
                return;
            }

            string targetActionId = _recordingShortcutActionId!;
            _recordingShortcutActionId = null;
            string attemptedLabel = Preferences.FormatHotkey(mods, vk);
            bool updated = _controller.TryChangeShortcut(targetActionId, mods, vk, out var err);
            if (updated)
            {
                var def = ShortcutCatalog.Find(targetActionId);
                SetShortcutsFeedback(
                    I18n.Format("已将「{0}」快捷键更新为 {1}。", "Updated '{0}' shortcut to {1}.", def?.DisplayTitle ?? targetActionId, attemptedLabel),
                    isError: false,
                    isRecording: false);
            }
            else
            {
                SetShortcutsFeedback(err ?? I18n.S("无法更新快捷键。", "Unable to update shortcut."), isError: true, isRecording: false);
            }
            RefreshShortcutsPage();
            return;
        }

        // Main Window customizable shortcuts (ignored while a modal dialog is open)
        if (_activeSensitiveDialog is { IsVisible: true })
            return;

        var prefs = _controller.Preferences;
        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.MainSearch), e))
        {
            e.Handled = true;
            RefreshPrivilegeIndicator();
        SwitchPage(0);
            if (_controller.IsUnlocked)
            {
                _vaultSearchBox.Focus();
                _vaultSearchBox.SelectAll();
            }
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.MainNewEntry), e))
        {
            if (_controller.IsUnlocked && !_controller.IsBusy)
            {
                e.Handled = true;
                await OpenEntryEditorAsync(existing: null);
            }
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.MainSyncVault), e))
        {
            if (_controller.IsUnlocked && !_controller.IsBusy)
            {
                e.Handled = true;
                await _controller.SyncVaultAsync();
            }
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.MainLockVault), e))
        {
            if (_controller.AccountStatus == VaultStatus.SignedIn && _controller.IsUnlocked)
            {
                e.Handled = true;
                _controller.LockVault(I18n.S("已通过快捷键锁定保管库。", "Vault locked via keyboard shortcut."));
            }
            return;
        }

        if (AvaloniaShortcutHelper.Matches(prefs.GetShortcut(ShortcutIds.MainPasswordGenerator), e))
        {
            e.Handled = true;
            await OpenPasswordGeneratorAsync();
        }
    }

    public void SwitchPage(int index)
    {
        if (_activePageIndex != index && _recordingShortcutActionId != null)
        {
            _recordingShortcutActionId = null;
            if (_shortcutsFeedbackBanner != null) _shortcutsFeedbackBanner.IsVisible = false;
        }

        _activePageIndex = index;
        _vaultPage.IsVisible = index == 0;
        _corePage.IsVisible = index == 1;
        _shortcutsPage.IsVisible = index == 2;
        _settingsPage.IsVisible = index == 3;
        _aboutPage.IsVisible = index == 4;

        static void SetRailNavActive(Button btn, TextBlock label, bool active)
        {
            if (active)
            {
                btn.ClearValue(StyledElement.ThemeProperty);
            }
            else
            {
                UiControls.WithSemiTheme(btn, "BorderlessButton");
            }
            btn.Classes.Set("Primary", active);
            btn.Classes.Set("Tertiary", !active);
            label.FontWeight = active ? FontWeight.SemiBold : FontWeight.Medium;
        }

        SetRailNavActive(_navVaultBtn, _navVaultLabel, index == 0);
        SetRailNavActive(_navCoreBtn, _navCoreLabel, index == 1);
        SetRailNavActive(_navShortcutsBtn, _navShortcutsLabel, index == 2);
        SetRailNavActive(_navSettingsBtn, _navSettingsLabel, index == 3);
        SetRailNavActive(_navAboutBtn, _navAboutLabel, index == 4);

        _topBarBreadcrumb.Text = index switch
        {
            1 => I18n.S("核心管理", "Core CLI"),
            2 => I18n.S("快捷键管理", "Shortcut Manager"),
            3 => I18n.S("偏好设置", "Settings"),
            4 => I18n.S("关于与更新", "About & Updates"),
            _ => I18n.S("保管库", "Vault")
        };

        if (index == 1) RefreshCoreLists();
        if (index == 2) RefreshShortcutsPage();
        if (index == 3) RefreshSettingsControls();
        if (index == 4)
        {
            RefreshAboutPage();
            _ = LoadChangelogAsync();
        }
    }

    private async Task PrimaryAccountOrUnlockActionAsync()
    {
        if (_controller.IsInitializing || _controller.IsBusy) return;

        if (_controller.IsUnlocked)
        {
            _controller.LockVault(I18n.S("已手动锁定保管库。", "Vault locked manually."));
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
        _activeSensitiveDialog = dlg;
        try
        {
            await dlg.ShowDialog<bool>(this);
            RefreshSettingsControls();
        }
        finally
        {
            if (ReferenceEquals(_activeSensitiveDialog, dlg))
                _activeSensitiveDialog = null;
        }
    }

    private async Task OpenAccountLoginFormAsync(string? targetAccountId = null, bool createNewAccount = false)
    {
        if (createNewAccount && _controller.AccountProfiles.Count > 0 && !_controller.IsProActive)
        {
            if (await ShowParallelAccountsProPromptAsync())
                SwitchPage(4);
            return;
        }
        if (targetAccountId != null && _controller.FindAccount(targetAccountId) == null) return;
        if (string.IsNullOrEmpty(_controller.CliPath))
        {
            SwitchPage(1);
            ShowTransientFooterNotice(I18n.S("请先下载或选择官方 Bitwarden CLI 核心，再填写连接凭据。", "Please download or select the official Bitwarden CLI before connecting your account."), isError: true);
            return;
        }

        var loginDlg = new AccountLoginDialog(_controller, targetAccountId, createNewAccount);
        _activeSensitiveDialog = loginDlg;
        try
        {
            await loginDlg.ShowDialog<bool>(this);
            RefreshSettingsControls();
        }
        finally
        {
            if (ReferenceEquals(_activeSensitiveDialog, loginDlg))
                _activeSensitiveDialog = null;
        }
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
        _activeSensitiveDialog = dlg;
        try
        {
            var saved = await dlg.ShowDialog<LoginDetails?>(this);
            if (saved != null && _controller.FindAccount(saved.AccountId)?.IsUnlocked == true)
            {
                _inspectedDetails = saved;
                _inspectedDataVersion = _controller.VaultDataVersion;
                RefreshVaultMasterList(selectCompositeKey: LoginSummary.FormatCompositeKey(saved.AccountId, saved.Id ?? string.Empty));
                RenderInspectorPane();
            }
        }
        finally
        {
            if (ReferenceEquals(_activeSensitiveDialog, dlg))
                _activeSensitiveDialog = null;
        }
    }

    private async Task OpenPasswordGeneratorAsync()
    {
        var dlg = new PasswordGeneratorDialog(_controller);
        _activeSensitiveDialog = dlg;
        try
        {
            await dlg.ShowDialog(this);
        }
        finally
        {
            _activeSensitiveDialog = null;
        }
    }

    private async Task<bool> ShowParallelAccountsProPromptAsync()
    {
        string title = I18n.S("并行账号需要 WardType Pro", "Parallel Accounts Require WardType Pro",
            "並行帳號需要 WardType Pro", "複数アカウントには WardType Pro が必要です");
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
            ? I18n.S("暂不", "Not Now", "暫不", "後で")
            : I18n.S("关闭", "Close", "關閉", "閉じる"));
        cancel.Click += (_, _) => dialog.Close(false);

        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel } };
        if (canOpenActivation)
        {
            var open = UiControls.ActionButton(I18n.S("查看授权与机器码", "View License & Machine Code",
                "查看授權與機器碼", "ライセンスとマシンコードを表示"), primary: true);
            open.Click += (_, _) => dialog.Close(true);
            footer.Children.Add(open);
        }

        dialog.Content = UiControls.WrapImmersiveDialogChrome(
            dialog, title, subtitle: null,
            body: new TextBlock
            {
                Text = canOpenActivation
                    ? I18n.S("Free 支持一个保管库。激活 Pro 后，可同时连接多个账号并跨库搜索。",
                        "Free supports one vault. Activate Pro to connect multiple accounts and search across vaults.",
                        "Free 支援一個保管庫。啟用 Pro 後，可同時連線多個帳號並跨保管庫搜尋。",
                        "Free では保管庫を1つ利用できます。Pro を有効にすると、複数のアカウントに接続して保管庫を横断検索できます。")
                    : I18n.S("当前是独立 Free 构建。请使用包含 Pro 的发行版来申请和激活授权。",
                        "This is the standalone Free build. Use a release that includes Pro to request and activate a license.",
                        "目前是獨立 Free 組建。請使用包含 Pro 的發行版申請並啟用授權。",
                        "これは単独の Free ビルドです。ライセンスの申請と有効化には Pro を含むリリースを使用してください。"),
                TextWrapping = TextWrapping.Wrap
            },
            footer: footer, onClose: () => dialog.Close(false));
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close(false);
        };
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task<bool> ConfirmTrashEntryAsync(LoginSummary summary)
    {
        var dlg = new Window
        {
            Title = I18n.S("确认移至回收站", "Move to Trash?"),
            Icon = UiPalette.CreateBrandWindowIcon(),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = UiPalette.CanvasBg
        };

        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        cancelBtn.Click += (_, _) => dlg.Close(false);

        var confirmBtn = UiControls.ActionButton(I18n.S("回收站", "Trash"), UiIcons.Trash, primary: true, danger: true);
        confirmBtn.Click += (_, _) => dlg.Close(true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, confirmBtn }
        };

        dlg.Content = UiControls.WrapImmersiveDialogChrome(
            dlg,
            dlg.Title,
            subtitle: null,
            body: new TextBlock
            {
                Text = I18n.Format("确定要将「{0}」移至 Bitwarden 回收站吗？", "Are you sure you want to move '{0}' to the Bitwarden trash?", summary.Name),
                FontSize = 13,
                Foreground = UiPalette.InkSecondary,
                TextWrapping = TextWrapping.Wrap
            },
            footer: footer,
            onClose: () => dlg.Close(false));
        dlg.KeyDown += (_, e) => { if (e.Key == Key.Escape) dlg.Close(false); };

        _activeSensitiveDialog = dlg;
        try
        {
            return await dlg.ShowDialog<bool>(this);
        }
        finally
        {
            _activeSensitiveDialog = null;
        }
    }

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

    private void RefreshAccountFilterItems()
    {
        bool show = _controller.HasMultipleAccounts && _controller.IsUnlocked;
        _accountFilterCombo.IsVisible = show;
        if (!show)
        {
            _selectedAccountFilter = null;
            return;
        }

        _suppressAccountFilterEvent = true;
        try
        {
            var items = new List<AccountFilterItem>
            {
                new(null, I18n.S("全部保管库", "All Vaults"))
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
        _suppressFolderFilterEvent = true;
        try
        {
            var items = new List<FolderFilterItem>
            {
                new(null, I18n.S("全部文件夹", "All Folders")),
                new(string.Empty, I18n.S("未分类", "No Folder"))
            };
            var sourceFolders = _selectedAccountFilter != null
                ? _controller.GetFoldersForAccount(_selectedAccountFilter)
                : _controller.Folders;
            bool prefixAccount = _selectedAccountFilter == null && _controller.UnlockedAccountCount > 1;
            foreach (var f in sourceFolders.OrderBy(x => x.AccountLabel, StringComparer.CurrentCultureIgnoreCase)
                                           .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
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
        _railAccountsList.Children.Clear();
        bool show = _controller.AccountProfiles.Count > 1 && !_controller.IsInitializing;
        _railAccountsList.IsVisible = show;
        if (!show) return;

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
                    ? I18n.S("锁定", "Lock")
                    : session.Status == VaultStatus.SignedIn
                        ? I18n.S("解锁", "Unlock")
                        : I18n.S("登录", "Sign In");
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

    private void OnVaultLocked()
    {
        _inspectedDetails = null;
        _inspectedDataVersion = -1;
        _inspectorPasswordVisible = false;
        if (_activeSensitiveDialog?.IsVisible == true)
            _activeSensitiveDialog.Close();
        _activeQuickAccess?.Close();
        _vaultSearchBox.Text = string.Empty;
        RefreshFolderFilterItems();
        RefreshVaultMasterList();
        RenderInspectorPane();
    }

    private void UpdateWindowTitle()
    {
        Title = StartupAndElevationService.IsRunningAsAdministrator
            ? I18n.S("WardType (管理员)", "WardType (Admin)")
            : "WardType";
    }

    private void RefreshPrivilegeIndicator()
    {
        if (StartupAndElevationService.IsRunningAsAdministrator)
        {
            _railPrivilegeBadgeLabel.Text = I18n.S("管理员模式", "Administrator");
            _railPrivilegeBadgeLabel.Foreground = UiPalette.AmberText;
            _railPrivilegeBadgeBtn.Background = UiPalette.AmberBg;
            _railPrivilegeBadgeBtn.BorderBrush = UiPalette.AmberBorder;
            _railPrivilegeBadgeBtn.Cursor = Cursor.Default;
            _railPrivilegeBadgeBtn.IsVisible = true;
            ToolTip.SetTip(_railPrivilegeBadgeBtn, I18n.S(
                "当前以 Windows 管理员权限运行，可直接向管理员权限软件自动填充（可在偏好设置中切换为普通权限重启）。",
                "Running as Windows Administrator; Auto-Type into elevated windows is enabled (switch back to standard privileges in Settings)."));
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            bool trusted = MacOsWindowPlatform.IsAccessibilityTrusted();
            _railPrivilegeBadgeLabel.Text = trusted
                ? I18n.S("辅助功能已授权", "Accessibility Ready")
                : I18n.S("点击授权辅助功能", "Grant Accessibility");
            _railPrivilegeBadgeLabel.Foreground = trusted ? UiPalette.EmeraldText : UiPalette.DangerText;
            _railPrivilegeBadgeBtn.Background = trusted ? UiPalette.EmeraldBg : UiPalette.DangerBg;
            _railPrivilegeBadgeBtn.BorderBrush = trusted ? UiPalette.EmeraldBorder : UiPalette.DangerBorder;
            _railPrivilegeBadgeBtn.Cursor = trusted ? Cursor.Default : new Cursor(StandardCursorType.Hand);
            _railPrivilegeBadgeBtn.IsVisible = true;
            ToolTip.SetTip(_railPrivilegeBadgeBtn, trusted
                ? I18n.S("已授予 macOS 辅助功能权限，可读取窗口标题并自动填充。", "macOS Accessibility permission is granted for window titles and Auto-Type.")
                : I18n.S("点击打开「系统设置 → 隐私与安全性 → 辅助功能」授权 WardType。", "Click to open System Settings → Privacy & Security → Accessibility."));
            return;
        }

        _railPrivilegeBadgeBtn.IsVisible = false;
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
            ? I18n.S("正在加载数据…", "Loading Vault…")
            : (unlocked
                ? (_controller.HasMultipleAccounts
                    ? (_controller.AreAllSignedInUnlocked
                        ? I18n.Format("保管库已解锁 ({0}/{1})", "Vaults Unlocked ({0}/{1})", _controller.UnlockedAccountCount, Math.Max(1, _controller.SignedInAccountCount))
                        : I18n.Format("部分已解锁 ({0}/{1})", "Partially Unlocked ({0}/{1})", _controller.UnlockedAccountCount, Math.Max(1, _controller.SignedInAccountCount)))
                    : I18n.S("保管库已解锁", "Vault Unlocked"))
                : (noCore
                    ? I18n.S("未配置核心", "CLI Missing")
                    : (signedIn ? I18n.S("保管库已锁定", "Vault Locked") : I18n.S("尚未登录账号", "Not Signed In"))));

        _railVaultSub.Text = initializing
            ? I18n.S("正在检测核心与加密会话", "Checking CLI & session")
            : (unlocked
                ? I18n.Format("{0} 条登录记录", "{0} logins", _controller.Entries.Count)
                : (noCore
                    ? I18n.Format("需要下载 {0}", "Download {0}", BitwardenCliVault.CliExecutableName)
                    : (signedIn
                        ? I18n.S("点击下方按钮解锁", "Click below to unlock")
                        : I18n.S("连接官方或自建服务", "Bitwarden / Vaultwarden"))));

        _railVaultActionLabel.Text = initializing
            ? I18n.S("加载中…", "Loading…")
            : (unlocked
                ? (_controller.HasMultipleAccounts ? I18n.S("锁定全部保管库", "Lock All Vaults") : I18n.S("锁定保管库", "Lock Vault"))
                : (noCore
                    ? I18n.S("配置核心", "Setup CLI")
                    : (signedIn ? I18n.S("解锁保管库", "Unlock Vault") : I18n.S("连接账号", "Connect Account"))));
        _railVaultActionBtn.IsEnabled = !initializing && !_controller.IsBusy;
        RefreshRailAccountsList();

        _railHotkeyLabel.Text = _controller.HotkeyAvailable
            ? _controller.Preferences.HotkeyLabel
            : I18n.Format("{0} (冲突)", "{0} (Conflict)", _controller.Preferences.HotkeyLabel);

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

    private void RefreshVaultMasterList(string? selectCompositeKey = null)
    {
        if (!_controller.IsUnlocked)
        {
            _suppressMasterSelectionEvent = true;
            try { _entriesListBox.ItemsSource = Array.Empty<LoginSummary>(); }
            finally { _suppressMasterSelectionEvent = false; }

            _listEmptyHint.Text = _controller.IsInitializing
                ? I18n.S("正在加载保管库数据…", "Loading vault data…")
                : (string.IsNullOrEmpty(_controller.CliPath)
                    ? I18n.S("请先配置 Bitwarden CLI 核心。", "Please configure the Bitwarden CLI core first.")
                    : (_controller.AccountStatus == VaultStatus.SignedIn
                        ? I18n.S("解锁后即可浏览和搜索条目。", "Unlock the vault to browse and search logins.")
                        : I18n.S("登录账号后即可同步保管库。", "Connect your account to sync the vault.")));
            _listEmptyHint.IsVisible = true;
            return;
        }

        string targetKey = selectCompositeKey ?? (_entriesListBox.SelectedItem as LoginSummary)?.CompositeKey ?? string.Empty;
        string query = (_vaultSearchBox.Text ?? string.Empty).Trim();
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
                    e.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
                    e.Username.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
                    e.PrimaryWebsiteHost.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
                    e.FolderName.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
                    e.AccountLabel.Contains(w, StringComparison.CurrentCultureIgnoreCase));
            })
            .ToList();

        _suppressMasterSelectionEvent = true;
        try
        {
            _entriesListBox.ItemsSource = filtered;
            _listEmptyHint.IsVisible = filtered.Count == 0;
            _listEmptyHint.Text = _controller.Entries.Count == 0
                ? I18n.S("还没有登录记录，点击右上角「新建」或「同步」。", "No logins yet. Click 'New' or 'Sync' above.")
                : I18n.S("没有符合搜索关键词的条目。", "No logins match your search.");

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
