using System.Collections.ObjectModel;
using System.Diagnostics;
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
    private AutoTypeToastWindow? _autoTypeToast;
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

    // Vault Master-Detail Controls
    private TextBlock _vaultMasterHeaderTitle = null!;
    private readonly TextBox _vaultSearchBox;
    private readonly DispatcherTimer _searchDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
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
    private readonly WindowTargetOutline _quickRuleOutline = new();
    private (IPointer Pointer, Button Source)? _quickRuleProbe;

    // Core Page Controls
    private TextBlock _coreActiveLabel = null!;
    private TextBlock _corePathLabel = null!;
    private TextBlock _coreSelectionError = null!;
    private TextBlock? _coreMirrorStatusText;
    private ComboBox _installedCoresCombo = null!;
    private Button _switchCoreBtn = null!;
    private ComboBox _remoteReleasesCombo = null!;
    private StackPanel _coreManagedVersions = null!;
    private Grid _coreFastModeRow = null!;
    private Border _coreLocalCard = null!;
    private StackPanel _coreReleasePicker = null!;
    private Button _fetchReleasesBtn = null!;
    private Button _installReleaseBtn = null!;
    private ProgressBar _coreProgressBar = null!;
    private Button _cancelCoreTransferBtn = null!;
    private CancellationTokenSource? _coreTransferCts;

    // Shortcuts Page Controls
    private readonly Dictionary<string, Button> _shortcutRecordButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _shortcutResetButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _shortcutRowFeedback = new(StringComparer.OrdinalIgnoreCase);
    private TextBlock? _activeShortcutRowFeedback;
    private Border? _globalHotkeyStatusPill;
    private TextBlock? _globalHotkeyStatusText;
    private Border? _shortcutsFeedbackBanner;
    private TextBlock? _shortcutsFeedbackText;
    private Button? _resetAllShortcutsBtn;
    private string? _recordingShortcutActionId;

    // Settings Page Controls
    private ComboBox _languageCombo = null!;
    private TextBlock _languagePackWarningText = null!;
    private Expander _languagePacksExpander = null!;
    private ComboBox _themeCombo = null!;
    private bool _suppressLanguageSelectionEvent;
    private bool _suppressThemeSelectionEvent;
    private TextBlock _pinStatusLabel = null!;
    private Button _setPinBtn = null!;
    private Button _clearPinBtn = null!;
    private StackPanel _settingsAccountsListPanel = null!;
    private Button _addAccountBtn = null!;
    private Button _connectFirstAccountBtn = null!;
    private ComboBox _autoLockCombo = null!;
    private ComboBox _autoSyncCombo = null!;
    private NumericUpDown _tabDelayInput = null!;
    private NumericUpDown _charIntervalInput = null!;
    private NumericUpDown _clipboardTtlInput = null!;
    private TextBox _defaultSequenceBox = null!;
    private ToggleSwitch _autoStartCheck = null!;
    private ToggleSwitch _hideQuickAccessOnBlurCheck = null!;
    private ComboBox _defaultFillPresetCombo = null!;
    private ToggleSwitch _copyTotpAfterFillCheck = null!;
    private ToggleSwitch _privateCliPipeCheck = null!;
    private TextBox _mirrorUrlBox = null!;
    private Button _resetAppBtn = null!;
    private Button _macAccessibilitySettingsBtn = null!;
    private TextBlock _macAccessibilityStatus = null!;
    private bool? _macAccessibilityTrusted;
    private readonly DispatcherTimer? _macAccessibilityRefreshTimer;
    private long _macAccessibilityRefreshDeadline;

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
        _vaultSearchBox = UiControls.SearchBox(I18n.Get("vault.search_name_username_or_domain"));
        _filterAllBtn = CreateFilterRadio(I18n.Get("vault.all"), isChecked: true);
        _filterFavBtn = CreateFilterRadio(I18n.Get("vault.favorites"), isChecked: false);
        _filterRulesBtn = CreateFilterRadio(I18n.Get("vault.with_rules"), isChecked: false);
        _accountFilterCombo = new ComboBox { Height = 28, MinWidth = 108, FontSize = 12, IsVisible = false };
        _accountFilterCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AccountFilterItem.Label));
        _folderFilterCombo = new ComboBox { Height = 28, MinWidth = 105, FontSize = 12 };
        _folderFilterCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(FolderFilterItem.Label));
        _newEntryBtn = UiControls.ActionButton(I18n.Get("vault.new"), UiIcons.Plus, primary: true, padding: new Thickness(12, 6));
        _syncVaultBtn = UiControls.ActionButton(I18n.Get("vault.sync"), UiIcons.Refresh, padding: new Thickness(12, 6));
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

        _steadyFooterStatus = I18n.Get("common.status.ready");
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
            Text = I18n.Get("navigation.vault"),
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

        _themeLightRadio = CreateThemeModeRadio(UiIcons.Sun, I18n.Get("settings.light_theme"), "light");
        _themeDarkRadio = CreateThemeModeRadio(UiIcons.Moon, I18n.Get("settings.dark_theme"), "dark");
        _themeSystemRadio = CreateThemeModeRadio(UiIcons.Monitor, I18n.Get("settings.follow_system"), "system");

        void OnQuickThemeChecked(string mode)
        {
            if (_suppressQuickThemeEvent) return;
            _controller.ChangeTheme(mode);
            RefreshSettingsThemeCombo();
            string modeLabel = mode switch
            {
                "light" => I18n.Get("security.light_mode"),
                "dark" => I18n.Get("security.dark_mode"),
                _ => I18n.Get("security.follow_system_theme")
            };
            ShowTransientFooterNotice(I18n.Format("settings.applied_theme_switched_to", modeLabel));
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

        if (_controller.Platform.CheckAccessibilityTrust != null)
        {
            Activated += (_, _) => RefreshPrivilegeIndicator();
            _macAccessibilityRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _macAccessibilityRefreshTimer.Tick += (_, _) =>
            {
                RefreshPrivilegeIndicator();
                if (Environment.TickCount64 >= _macAccessibilityRefreshDeadline)
                    _macAccessibilityRefreshTimer.Stop();
            };
        }

        Opened += InitializeOnFirstOpen;
        async void InitializeOnFirstOpen(object? sender, EventArgs e)
        {
            Opened -= InitializeOnFirstOpen;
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
            if (_controller.LanguagePackWarning is { } warning)
                ShowTransientFooterNotice(warning, isError: true);
            _ = _controller.TrySilentStartupUpdateCheckAsync();
        }

        Closing += (_, e) =>
        {
            StopQuickRuleProbe();
            _quickRuleOutline.Clear();
            if (!_allowRealClose && e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
            {
                e.Cancel = true;
                Hide();
            }
        };
        Closed += (_, _) => DetachAfterClose();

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
            return I18n.Format("vault.vault_unlocked_logins", _controller.Entries.Count);
        if (string.IsNullOrEmpty(_controller.CliPath))
            return I18n.Get("vault.welcome_open_core_cli_download_or_select_bw");
        if (_controller.AccountStatus == VaultStatus.SignedIn)
        {
            return _controller.QuickUnlock.HasPinConfigured
                ? I18n.Get("settings.account_connected_enter_quick_pin_or_master_password")
                : I18n.Get("settings.account_connected_enter_master_password_unlock");
        }
        return I18n.Get("onboarding.cli_ready");
    }

    public void RequestRealExit()
    {
        _allowRealClose = true;
        _activeQuickAccess?.Close();
        _activeSensitiveDialog?.Close();
        Close();
    }

    private void DetachAfterClose()
    {
        _appUpdateCts?.Cancel();
        _changelogCts?.Cancel();
        _coreTransferCts?.Cancel();
        _autoTypeToast?.Close();
        _controller.StateChanged -= OnControllerStateChanged;
        _controller.VaultLocked -= OnVaultLocked;
        _controller.QuickAccessRequested -= ShowOrActivateQuickAccess;
        _controller.StatusMessageChanged -= OnControllerStatusMessage;
        _controller.UpdateCheckChanged -= RefreshAboutPage;
        I18n.LanguageChanged -= OnLanguageChanged;
        _totpTimer.Stop();
        _footerToastTimer.Stop();
        _macAccessibilityRefreshTimer?.Stop();
    }

    public void ShowFromTray()
    {
        _activeQuickAccess?.Close();
        // Undo the silent tray-start presentation flags before the window becomes visible again.
        Opacity = 1;
        ShowInTaskbar = true;
        ShowActivated = true;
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
            _footerStatusText.Text = I18n.Get("rules.external_window_missing");
            return;
        }

        var picker = new QuickAccessWindow(_controller, target);
        _activeQuickAccess = picker;
        picker.FillCompleted += ShowAutoTypeToast;
        picker.Closed += (_, _) =>
        {
            if (_activeQuickAccess == picker)
                _activeQuickAccess = null;
        };
        picker.Show();
        picker.Activate();
    }

    private void ShowAutoTypeToast(Screen? screen, bool totpCopied)
    {
        if (_allowRealClose || !_controller.IsUnlocked) return;

        _autoTypeToast?.Close();
        var toast = new AutoTypeToastWindow(screen, totpCopied);
        _autoTypeToast = toast;
        toast.Closed += (_, _) => _autoTypeToast = null;
        toast.Show();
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
        navAboutBadge = UiControls.SemiTag("New", "Green", 10);
        navAboutBadge.IsVisible = false;
        navAbout = CreateRailNavButton(I18n.Get("updates.about_and_updates"), UiIcons.Info, () => SwitchPage(4), out navAboutLabel, navAboutBadge);
        navGenerator = CreateRailNavButton(I18n.Get("generator.password_generator"), UiIcons.Sparkles, async () => await OpenPasswordGeneratorAsync(), out navGeneratorLabel);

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
        var pwdValueLabel = new TextBlock
        {
            Text = string.IsNullOrEmpty(d.Password) ? I18n.Get("vault.not_set") : (_inspectorPasswordVisible ? d.Password : "••••••••••••••••"),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            FontSize = 14,
            Foreground = UiPalette.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var togglePwdBtn = UiControls.ActionButton(_inspectorPasswordVisible ? I18n.Get("vault.hide") : I18n.Get("vault.show"), UiIcons.Eye, padding: new Thickness(10, 5));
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
                var valText = new TextBlock
                {
                    Text = isHidden ? "••••••••••••" : cf.Value,
                    FontSize = 13.5,
                    Foreground = UiPalette.InkPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (isHidden)
                    valText.FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace");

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
    }

    private void WireDirectInspectorDragToDetect(Button dragBtn, string accountId, string entryId)
    {
        dragBtn.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_quickRuleProbe != null || e.GetCurrentPoint(dragBtn).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            _quickRuleOutline.Clear();
            _quickRuleProbe = (e.Pointer, dragBtn);
            e.Pointer.Capture(dragBtn);
            _footerStatusText.Text = I18n.Get("vault.capturing_window_drag_onto_target_desktop_window_release");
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
                _footerStatusText.Text = I18n.Format(
                    "vault.target_release_to_preview_rule",
                    string.IsNullOrEmpty(appIdentity) ? I18n.Get("vault.unknown_app") : appIdentity,
                    string.IsNullOrEmpty(hit.Context.WindowTitle) ? I18n.Get("common.untitled") : hit.Context.WindowTitle);
            }
            else
            {
                _footerStatusText.Text = I18n.Get("vault.capturing_window_drag_onto_target_desktop_window_release");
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
        _footerStatusText.Text = _steadyFooterStatus;
    }

    private async Task OpenRuleEditorForEntryAsync(string accountId, string entryId, WindowContext? initialWindow, DesktopUriRule? existingRule = null)
    {
        var ignored = new HashSet<nint>();
        if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) ignored.Add(h);

        var dlg = new RuleEditorDialog(_controller, initialWindow, ignored, existingRule)
        {
            TargetOutline = _quickRuleOutline
        };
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
                    // The controller updated the cached list in place, so the inspector must not
                    // re-fetch the item it already has.
                    _inspectedDataVersion = _controller.VaultDataVersion;
                    RefreshVaultMasterList(selectCompositeKey: LoginSummary.FormatCompositeKey(accountId, entryId));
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

        _installedCoresCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36 };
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

        _remoteReleasesCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36 };
        _fetchReleasesBtn = UiControls.ActionButton(
            I18n.Get("cli.find_available_versions"),
            UiIcons.Download, primary: true);
        _installReleaseBtn = UiControls.ActionButton(I18n.Get("cli.download_and_activate"), UiIcons.Bolt, primary: true);
        _coreProgressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, IsVisible = false };
        _cancelCoreTransferBtn = UiControls.ActionButton(I18n.Get("cli.cancel"), danger: true, padding: new Thickness(12, 5));
        _cancelCoreTransferBtn.IsVisible = false;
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
                            "cli.found_oss_releases",
                            visibleReleases.Count, CoreManager.ReleaseListLimit);
                    });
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
                _footerStatusText.Text = pct >= 100
                    ? I18n.Get("cli.download_complete_verifying_sha_256_publisher_signature")
                    : I18n.Format("cli.downloading_bitwarden_cli_v", release.Version, pct);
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
        _shortcutRowFeedback.Clear();
        _activeShortcutRowFeedback = null;
        _recordingShortcutActionId = null;

        _resetAllShortcutsBtn = UiControls.ActionButton(
            I18n.Get("shortcuts.reset_all_defaults"),
            UiIcons.Refresh,
            padding: new Thickness(12, 6));
        _resetAllShortcutsBtn.Click += (_, _) =>
        {
            _recordingShortcutActionId = null;
            bool ok = _controller.ResetAllShortcuts(out var warning);
            if (ok)
                SetShortcutsFeedback(I18n.Get("shortcuts.all_shortcuts_restored_to_defaults"), isError: false, isRecording: false);
            else
                SetShortcutsFeedback(warning ?? I18n.Get("shortcuts.default_global_shortcut_currently_occupied"), isError: true, isRecording: false);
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
                        new TextBlock { Text = I18n.Get("shortcuts.shortcut_manager"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("shortcuts.record_hint"),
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
                        new TextBlock { Text = I18n.Get("shortcuts.global_system_shortcut"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("shortcuts.global.description"),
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
                        Text = I18n.Get("shortcuts.fixed_navigation"),
                        FontSize = 11.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = UiPalette.InkSecondary,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0)
                    },
                    BuildFixedShortcutChip("Enter", I18n.Get("shortcuts.run_selected_fill_mode")),
                    BuildFixedShortcutChip("↑ / ↓", I18n.Get("shortcuts.select_item")),
                    BuildFixedShortcutChip("Esc", I18n.Get("shortcuts.close_abort"))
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
                        new TextBlock { Text = I18n.Get("shortcuts.quick_access_panel_shortcuts"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("shortcuts.active_while_quick_access_open_click_any_shortcut"),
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
                        new TextBlock { Text = I18n.Get("shortcuts.main_window_shortcuts"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("shortcuts.main_window.description"),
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
        ToolTip.SetTip(recordBtn, I18n.Get("shortcuts.click_to_record_shortcut"));
        recordBtn.Click += (_, _) =>
        {
            if (string.Equals(_recordingShortcutActionId, def.Id, StringComparison.OrdinalIgnoreCase))
            {
                _recordingShortcutActionId = null;
                ClearShortcutsFeedback();
            }
            else
            {
                _recordingShortcutActionId = def.Id;
                SetShortcutsFeedback(
                    I18n.Format("shortcuts.recording_hint", OperatingSystem.IsMacOS()
                        ? "⌃ / ⌥ / ⇧ / ⌘"
                        : "Ctrl / Alt / Shift / Win"),
                    isError: false,
                    isRecording: true,
                    actionId: def.Id);
            }
            RefreshShortcutsPage();
        };

        var resetBtn = UiControls.ActionButton(I18n.Get("shortcuts.reset"), padding: new Thickness(10, 6));
        resetBtn.Click += (_, _) =>
        {
            _recordingShortcutActionId = null;
            if (_controller.TryResetShortcut(def.Id, out var err))
            {
                SetShortcutsFeedback(
                    I18n.Format("shortcuts.restored_to_default", def.DisplayTitle, def.DefaultBinding.FormatLabel()),
                    isError: false,
                    isRecording: false,
                    actionId: def.Id);
            }
            else if (!string.IsNullOrEmpty(err))
            {
                SetShortcutsFeedback(err, isError: true, isRecording: false, actionId: def.Id);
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

        var feedback = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _shortcutRowFeedback[def.Id] = feedback;
        return new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(13, 10),
            Child = new StackPanel { Spacing = 7, Children = { grid, feedback } }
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

    private void ClearShortcutsFeedback()
    {
        if (_shortcutsFeedbackBanner != null)
            _shortcutsFeedbackBanner.IsVisible = false;
        if (_activeShortcutRowFeedback != null)
            _activeShortcutRowFeedback.IsVisible = false;
        _activeShortcutRowFeedback = null;
    }

    private void SetShortcutsFeedback(string message, bool isError, bool isRecording, string? actionId = null)
    {
        ClearShortcutsFeedback();
        if (actionId != null && _shortcutRowFeedback.TryGetValue(actionId, out var feedback))
        {
            feedback.Text = message;
            feedback.Foreground = isError ? UiPalette.DangerText : isRecording ? UiPalette.Accent : UiPalette.EmeraldText;
            feedback.IsVisible = true;
            _activeShortcutRowFeedback = feedback;
            feedback.BringIntoView();
            return;
        }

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
            _globalHotkeyStatusText.Text = ok ? I18n.Get("shortcuts.active") : I18n.Get("shortcuts.conflict");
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
                        ? I18n.Get("shortcuts.press_keys_esc_to_cancel")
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
        openLocalesDirBtn.Click += (_, _) =>
        {
            try
            {
                string dir = _controller.LocalesDirectory;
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

        _themeCombo = new ComboBox { Height = 36, HorizontalAlignment = HorizontalAlignment.Stretch };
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
            ToolTip.SetTip(downloadLanguagesBtn, localesPage.AbsoluteUri);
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
                ShowTransientFooterNotice(ex.Message, isError: true);
                return;
            }
            string label = _autoLockCombo.SelectedItem?.ToString() ?? string.Empty;
            ShowTransientFooterNotice(I18n.Format("settings.applied_auto_lock_policy_set", label));
        };

        _autoSyncCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 35 };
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

        _clipboardTtlInput = new NumericUpDown { Minimum = 5, Maximum = 300, Increment = 5, HorizontalAlignment = HorizontalAlignment.Stretch, FormatString = "0" };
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
        _tabDelayInput = new NumericUpDown { Minimum = 50, Maximum = 3000, Increment = 20, Width = 150, HorizontalAlignment = HorizontalAlignment.Left, FormatString = "0" };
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

        _charIntervalInput = new NumericUpDown { Minimum = 0, Maximum = 50, Increment = 1, Width = 150, HorizontalAlignment = HorizontalAlignment.Left, FormatString = "0" };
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
        _copyTotpAfterFillCheck = new ToggleSwitch();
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
        _mirrorUrlBox = new TextBox
        {
            Watermark = I18n.Get("cli.e_g_https_proxy_example_com_leave_blank"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _mirrorUrlBox.Classes.Add("clearButton");

        var elevateSelfBtn = UiControls.ActionButton(
            StartupAndElevationService.IsRunningAsAdministrator
                ? I18n.Get("permissions.restart_as_standard_user")
                : I18n.Get("security.restart_as_administrator_support_elevated_apps"),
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

    private void RefreshGitHubMirrorDisplays()
    {
        string mirror = _controller.Preferences.GitHubMirror ?? string.Empty;
        string display = string.IsNullOrEmpty(mirror)
            ? I18n.Get("cli.github_download_route_direct")
            : I18n.Format("cli.github_download_route", mirror);

        if (_coreMirrorStatusText != null)
            _coreMirrorStatusText.Text = display;
        if (_aboutMirrorStatusText != null)
            _aboutMirrorStatusText.Text = display;
        if (_mirrorUrlBox != null && !string.Equals(_mirrorUrlBox.Text, mirror, StringComparison.Ordinal))
            _mirrorUrlBox.Text = mirror;
    }

    private void OnLanguageChanged()
    {
        UpdateWindowTitle();

        // 1. Update Navigation Rail & Quick Theme Switcher ToolTips
        ToolTip.SetTip(_themeLightRadio, I18n.Get("settings.light_theme"));
        ToolTip.SetTip(_themeDarkRadio, I18n.Get("settings.dark_theme"));
        ToolTip.SetTip(_themeSystemRadio, I18n.Get("settings.follow_system"));
        _navVaultLabel.Text = I18n.Get("navigation.vault");
        _navCoreLabel.Text = I18n.Get("navigation.core_cli");
        _navShortcutsLabel.Text = I18n.Get("shortcuts.shortcuts");
        _navSettingsLabel.Text = I18n.Get("navigation.settings");
        _navAboutLabel.Text = I18n.Get("updates.about_and_updates");
        _navGeneratorLabel.Text = I18n.Get("generator.password_generator");
        _railBottomTitle.Text = I18n.Get("navigation.global_auto_type");
        _railChangeHotkeyLabel.Text = I18n.Get("navigation.change_shortcut");

        // 2. Update Top Bar Breadcrumb & Vault Master Toolbar & Filter Bar
        _topBarBreadcrumb.Text = _activePageIndex switch
        {
            1 => I18n.Get("navigation.core_cli"),
            2 => I18n.Get("shortcuts.shortcut_manager"),
            3 => I18n.Get("navigation.settings"),
            4 => I18n.Get("updates.about_and_updates"),
            _ => I18n.Get("navigation.vault")
        };
        _vaultMasterHeaderTitle.Text = I18n.Get("vault.logins");
        _vaultSearchBox.Watermark = I18n.Get("vault.search_name_username_or_domain");
        _filterAllBtn.Content = I18n.Get("vault.all");
        _filterFavBtn.Content = I18n.Get("vault.favorites");
        _filterRulesBtn.Content = I18n.Get("vault.with_rules");
        RefreshAccountFilterItems();
        RefreshFolderFilterItems();
        _newEntryBtn = UiControls.ActionButton(I18n.Get("vault.new"), UiIcons.Plus, primary: true, padding: new Thickness(12, 6));
        _newEntryBtn.Click += async (_, _) => await OpenEntryEditorAsync(existing: null);
        _syncVaultBtn = UiControls.ActionButton(I18n.Get("vault.sync"), UiIcons.Refresh, padding: new Thickness(12, 6));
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

        if (e.Key == Key.Escape && _quickRuleProbe != null)
        {
            e.Handled = true;
            StopQuickRuleProbe();
            return;
        }

        if (_recordingShortcutActionId is { } targetActionId)
        {
            e.Handled = true;
            if (e.Key == Key.Escape)
            {
                _recordingShortcutActionId = null;
                SetShortcutsFeedback(I18n.Get("shortcuts.shortcut_recording_canceled"),
                    isError: false, isRecording: false, actionId: targetActionId);
                RefreshShortcutsPage();
                return;
            }

            if (AvaloniaShortcutHelper.IsPureModifierKey(e.Key))
                return;

            if (!AvaloniaShortcutHelper.TryExtractShortcut(e, out var mods, out uint vk))
            {
                SetShortcutsFeedback(
                    I18n.Get("shortcuts.modifier_required"),
                    isError: true,
                    isRecording: true,
                    actionId: targetActionId);
                return;
            }

            _recordingShortcutActionId = null;
            string attemptedLabel = Preferences.FormatHotkey(mods, vk);
            bool updated = _controller.TryChangeShortcut(targetActionId, mods, vk, out var err);
            if (updated)
            {
                var def = ShortcutCatalog.Find(targetActionId);
                SetShortcutsFeedback(
                    I18n.Format("vault.updated_shortcut_to", def?.DisplayTitle ?? targetActionId, attemptedLabel),
                    isError: false,
                    isRecording: false,
                    actionId: targetActionId);
            }
            else
            {
                SetShortcutsFeedback(err ?? I18n.Get("vault.unable_to_update_shortcut"),
                    isError: true, isRecording: false, actionId: targetActionId);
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
                _controller.LockVault(I18n.Get("vault.vault_locked_via_keyboard_shortcut"));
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
            ClearShortcutsFeedback();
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
            1 => I18n.Get("navigation.core_cli"),
            2 => I18n.Get("shortcuts.shortcut_manager"),
            3 => I18n.Get("navigation.settings"),
            4 => I18n.Get("updates.about_and_updates"),
            _ => I18n.Get("navigation.vault")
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
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task<bool> ConfirmTrashEntryAsync(LoginSummary summary)
    {
        var dlg = new Window
        {
            Title = I18n.Get("vault.confirm_move_to_trash"),
            Icon = UiPalette.CreateBrandWindowIcon(),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = UiPalette.CanvasBg
        };

        var cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        cancelBtn.Click += (_, _) => dlg.Close(false);

        var confirmBtn = UiControls.ActionButton(
            I18n.Get("vault.move_to_trash"), UiIcons.Trash, primary: true, danger: true);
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
                Text = I18n.Format("vault.are_sure_want_move_bitwarden_trash", summary.Name),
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
        _suppressFolderFilterEvent = true;
        try
        {
            var items = new List<FolderFilterItem>
            {
                new(null, I18n.Get("vault.all_folders")),
                new(string.Empty, I18n.Get("vault.no_folder"))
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

    private void OnVaultLocked()
    {
        _quickRuleOutline.Clear();
        _inspectedDetails = null;
        _inspectedDataVersion = -1;
        _inspectorPasswordVisible = false;
        if (_activeSensitiveDialog?.IsVisible == true)
            _activeSensitiveDialog.Close();
        _activeQuickAccess?.Close();
        _autoTypeToast?.Close();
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
        _macAccessibilitySettingsBtn.IsVisible = !trusted;
        _macAccessibilityStatus.IsVisible = trusted;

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
