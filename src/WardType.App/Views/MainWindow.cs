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
    private readonly QuickAccessCoordinator? _quickAccess;
    private Window? _activeSensitiveDialog;
    private bool _allowRealClose;

    // Navigation & Rail
    private readonly TextBlock _railBrandTagline;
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
    // Pages 1..4 are built on demand: the vault is the only workspace a fresh window needs, and building
    // all four up front cost ~180ms of the first open (plus their layout) before anything was on screen.
    private ScrollViewer? _corePage;
    private ScrollViewer? _shortcutsPage;
    private ScrollViewer? _settingsPage;
    private ScrollViewer? _aboutPage;
    private readonly Panel _pagesHost = new();
    private readonly TextBlock _topBarBreadcrumb;
    private readonly RadioButton _themeLightRadio;
    private readonly RadioButton _themeDarkRadio;
    private readonly RadioButton _themeSystemRadio;
    private bool _suppressQuickThemeEvent;
    private readonly PathIcon _winMaxIcon;
    private readonly Button _winMinBtn;
    private readonly Button _winMaxBtn;
    private readonly Button _winCloseBtn;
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
    private string? _accountFilterSignature;
    private string? _folderFilterSignature;
    private string? _railAccountsSignature;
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
    private string? _inspectorLoadError;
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
    private IReadOnlyList<CoreRelease>? _cachedRemoteReleases;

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

    public MainWindow(AppController controller, QuickAccessCoordinator? quickAccess = null)
    {
        _controller = controller;
        _quickAccess = quickAccess;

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
            out _railBrandTagline,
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
        _accountFilterCombo = UiControls.Accessible(
            new ComboBox { Height = 28, MinWidth = 108, FontSize = 12, IsVisible = false },
            I18n.Get("vault.account_filter"));
        _accountFilterCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AccountFilterItem.Label));
        _folderFilterCombo = UiControls.Accessible(
            new ComboBox { Height = 28, MinWidth = 105, FontSize = 12 },
            I18n.Get("vault.folder"));
        _folderFilterCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(FolderFilterItem.Label));
        _newEntryBtn = UiControls.ActionButton(I18n.Get("vault.new"), UiIcons.Plus, primary: true, padding: new Thickness(12, 6));
        _syncVaultBtn = UiControls.ActionButton(I18n.Get("vault.sync"), UiIcons.Refresh, padding: new Thickness(12, 6));
        _entriesListBox = UiControls.Accessible(
            new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            },
            I18n.Get("vault.logins"));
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
        _pagesHost.Children.Add(_vaultPage);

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
        ToolTip.SetTip(_footerStatusText, _steadyFooterStatus);
        _footerStatusText.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty)
                ToolTip.SetTip(_footerStatusText, _footerStatusText.Text);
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

        _winMinBtn = CreateCaptionButton(UiIcons.Create(UiIcons.WinMin, 12));
        _winMinBtn.Click += (_, _) => WindowState = WindowState.Minimized;

        _winMaxIcon = UiIcons.Create(UiIcons.WinMax, 11.5);
        _winMaxBtn = CreateCaptionButton(_winMaxIcon);
        _winMaxBtn.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        _winCloseBtn = CreateCaptionButton(UiIcons.Create(UiIcons.WinClose, 12), danger: true);
        _winCloseBtn.Click += (_, _) => Close();
        SyncCaptionButtonLabels();

        var captionButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            IsVisible = !OperatingSystem.IsMacOS(),
            Children = { _winMinBtn, _winMaxBtn, _winCloseBtn }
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
            UiControls.Accessible(rb, tip);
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
            if (!_controller.ChangeTheme(mode))
            {
                SyncQuickThemeRadios();
                RefreshSettingsThemeCombo();
                return;
            }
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
        Grid.SetRow(_pagesHost, 1);
        Grid.SetRow(footerBar, 2);
        rightWorkspace.Children.Add(topChromeBar);
        rightWorkspace.Children.Add(_pagesHost);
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
                SyncCaptionButtonLabels();
                Padding = isMax && !OperatingSystem.IsMacOS() ? OffScreenMargin : new Thickness(0);
            }
        };

        // Wire events
        _controller.StateChanged += OnControllerStateChanged;
        _controller.StatusMessageChanged += OnControllerStatusMessage;
        _controller.VaultLocked += OnVaultLocked;
        _controller.UpdateCheckChanged += RefreshAboutPage;
        I18n.LanguageChanged += OnLanguageChanged;

        // Only runs while a TOTP code is actually on screen (see SyncTotpTimer).
        _totpTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _totpTimer.Tick += (_, _) => UpdateLiveTotpDisplay();

        AddHandler(KeyDownEvent, OnWindowPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        UiControls.TrackActivity(this, _controller.TouchActivity);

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
            RefreshPrivilegeIndicator();
            SwitchPage(0);
            RefreshCoreLists();
            RefreshShortcutsPage();
            RefreshSettingsControls();
            await _controller.EnsureStartupInitializedAsync();
            if (_controller.LanguagePackWarning is { } warning)
                ShowTransientFooterNotice(warning, isError: true);
            Dispatcher.UIThread.Post(WarmLazyPages, DispatcherPriority.ApplicationIdle);
        }

        Closing += (_, e) =>
        {
            StopQuickRuleProbe();
            _quickRuleOutline.Clear();
            if (!_allowRealClose && e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown))
            {
                e.Cancel = true;
                _inspectorPasswordVisible = false;
                RenderInspectorPane();
                Hide();
                SyncTotpTimer();
            }
        };
        Closed += (_, _) => DetachAfterClose();

        RefreshPrivilegeIndicator();
        SyncQuickThemeRadios();
        SwitchPage(0);
        OnControllerStateChanged();
    }

    private void SyncCaptionButtonLabels()
    {
        string minLabel = I18n.Get("a11y.minimize_window");
        string maxLabel = WindowState == WindowState.Maximized
            ? I18n.Get("a11y.restore_window")
            : I18n.Get("a11y.maximize_window");
        string closeLabel = I18n.Get("a11y.close_window");

        UiControls.Accessible(_winMinBtn, minLabel);
        ToolTip.SetTip(_winMinBtn, minLabel);
        UiControls.Accessible(_winMaxBtn, maxLabel);
        ToolTip.SetTip(_winMaxBtn, maxLabel);
        UiControls.Accessible(_winCloseBtn, closeLabel);
        ToolTip.SetTip(_winCloseBtn, closeLabel);
    }

    private void OnControllerStatusMessage(string msg)
    {
        _steadyFooterStatus = msg;
        SetFooterStatusDirect(msg);
        if (_loadingStatusSubtitle != null)
            _loadingStatusSubtitle.Text = msg;
    }

    private void SetFooterStatusDirect(string message)
    {
        _footerToastTimer.Stop();
        _footerStatusDot.Background = UiPalette.Accent;
        _footerStatusText.Text = message;
    }

    /// <summary>Shows feedback that originated outside the vault page (tray action, refused hotkey).</summary>
    internal void ShowTrayNotice(string message, bool isError) => ShowTransientFooterNotice(message, isError);

    private void ShowTransientFooterNotice(string message, bool isError = false)
    {
        _footerToastTimer.Stop();
        _footerStatusDot.Background = isError ? UiPalette.DangerText : UiPalette.EmeraldText;
        _footerStatusText.Text = message;
        _footerToastTimer.Start();
    }

    /// <summary>Exposes the active footer text for automated UI checks.</summary>
    internal string FooterStatusTextForTest => _footerStatusText.Text ?? string.Empty;

    /// <summary>Exposes whether inspector password reveal is active for automated UI checks.</summary>
    internal bool IsInspectorPasswordVisibleForTest => _inspectorPasswordVisible;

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

    /// <summary>
    /// Quitting, restarting with different privileges and applying an update all end the process, so
    /// none of them may silently discard typed vault edits. Returns true when the caller must abort;
    /// the editor is brought back into view with the reason shown inside it, because the modal
    /// editor covers the shell and any notice on the shell would stay hidden behind it.
    /// </summary>
    internal bool BlockExitForUnsavedEdits()
    {
        if (_activeSensitiveDialog is not EntryEditorDialog { HasUnsavedEdits: true } editor) return false;

        ShowFromTray();
        editor.ShowBlockingNotice(I18n.Get("vault.unsaved_changes_before_exit"));
        editor.Activate();
        return true;
    }

    public void RequestRealExit()
    {
        _allowRealClose = true;
        if (_quickAccess != null) _quickAccess.IsShuttingDown = true;
        _quickAccess?.CloseActivePanel();
        _activeSensitiveDialog?.Close();
        Close();
    }

    private void DetachAfterClose()
    {
        _appUpdateCts?.Cancel();
        _changelogCts?.Cancel();
        _coreTransferCts?.Cancel();
        _quickAccess?.CloseToast();
        _controller.StateChanged -= OnControllerStateChanged;
        _controller.VaultLocked -= OnVaultLocked;
        _controller.StatusMessageChanged -= OnControllerStatusMessage;
        _controller.UpdateCheckChanged -= RefreshAboutPage;
        I18n.LanguageChanged -= OnLanguageChanged;
        _searchDebounceTimer.Stop();
        _totpTimer.Stop();
        _footerToastTimer.Stop();
        _macAccessibilityRefreshTimer?.Stop();
    }

    public void ShowFromTray()
    {
        _quickAccess?.CloseActivePanel();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        if (!IsVisible) Show();
        SyncTotpTimer();
        Activate();
    }

    /// <summary>True while a sensitive dialog owns the screen, so the global hotkey stays inert.</summary>
    internal bool HasVisibleSensitiveDialog => _activeSensitiveDialog is { IsVisible: true };

    internal async Task<T> ShowTrackedDialogAsync<T>(Window dialog)
    {
        _activeSensitiveDialog = dialog;
        try
        {
            return await dialog.ShowDialog<T>(this);
        }
        finally
        {
            if (ReferenceEquals(_activeSensitiveDialog, dialog))
                _activeSensitiveDialog = null;
        }
    }

    private async Task<bool> ConfirmActionAsync(
        string windowTitle,
        string heading,
        Control body,
        string confirmText,
        bool danger = true,
        string? confirmIcon = null,
        double width = 460)
    {
        var dlg = new Window
        {
            Title = windowTitle,
            Icon = UiPalette.CreateBrandWindowIcon(),
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = UiPalette.CanvasBg
        };

        var cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        cancelBtn.Click += (_, _) => dlg.Close(false);

        var confirmBtn = UiControls.ActionButton(confirmText, confirmIcon, primary: true, danger: danger);
        confirmBtn.Click += (_, _) => dlg.Close(true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, confirmBtn }
        };

        dlg.Content = UiControls.WrapImmersiveDialogChrome(
            dlg, heading, subtitle: null, body: body, footer: footer, onClose: () => dlg.Close(false));
        dlg.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dlg.Close(false);
        };

        return await ShowTrackedDialogAsync<bool>(dlg);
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
        _railBrandTagline.Text = I18n.Get("navigation.brand_tagline");
        SyncCaptionButtonLabels();
        static void SetNamedTip(Control control, string label)
        {
            UiControls.Accessible(control, label);
            ToolTip.SetTip(control, label);
        }
        SetNamedTip(_themeLightRadio, I18n.Get("settings.light_theme"));
        SetNamedTip(_themeDarkRadio, I18n.Get("settings.dark_theme"));
        SetNamedTip(_themeSystemRadio, I18n.Get("settings.follow_system"));
        _navVaultLabel.Text = I18n.Get("navigation.vault");
        _navCoreLabel.Text = I18n.Get("navigation.core_cli");
        _navShortcutsLabel.Text = I18n.Get("shortcuts.shortcuts");
        _navSettingsLabel.Text = I18n.Get("navigation.settings");
        _navAboutLabel.Text = I18n.Get("updates.about_and_updates");
        _navGeneratorLabel.Text = I18n.Get("generator.password_generator");
        _railBottomTitle.Text = I18n.Get("navigation.global_auto_type");
        _railChangeHotkeyLabel.Text = I18n.Get("navigation.change_shortcut");
        _accountFilterSignature = null;
        _folderFilterSignature = null;
        _railAccountsSignature = null;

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
        if (_corePage != null) PopulateCoreManagerPage(_corePage);
        if (_shortcutsPage != null) PopulateShortcutsPage(_shortcutsPage);
        if (_settingsPage != null) PopulateSettingsPage(_settingsPage);
        if (_aboutPage != null) PopulateAboutPage(_aboutPage);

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
        if (e.Key == Key.Escape && _quickRuleProbe != null)
        {
            e.Handled = true;
            StopQuickRuleProbe();
            return;
        }

        // The generator is a separate, non-modal window: if it did not take the keyboard focus (macOS
        // can leave it behind the shell), Escape still has to dismiss it from here.
        if (e.Key == Key.Escape && _activeSensitiveDialog is PasswordGeneratorDialog openGenerator)
        {
            e.Handled = true;
            openGenerator.Close();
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
            OpenPasswordGenerator();
        }
    }

    /// <summary>Returns the page, building and populating it once on first use.</summary>
    private ScrollViewer PageFor(int index)
    {
        switch (index)
        {
            case 1:
                if (_corePage == null) _corePage = AddLazyPage(BuildCoreManagerPage(), PopulateCoreManagerPage);
                return _corePage;
            case 2:
                if (_shortcutsPage == null) _shortcutsPage = AddLazyPage(BuildShortcutsPage(), PopulateShortcutsPage);
                return _shortcutsPage;
            case 3:
                if (_settingsPage == null) _settingsPage = AddLazyPage(BuildSettingsPage(), PopulateSettingsPage);
                return _settingsPage;
            default:
                if (_aboutPage == null) _aboutPage = AddLazyPage(BuildAboutPage(), PopulateAboutPage);
                return _aboutPage;
        }
    }

    private ScrollViewer? BuiltPage(int index) => index switch
    {
        1 => _corePage,
        2 => _shortcutsPage,
        3 => _settingsPage,
        _ => _aboutPage
    };

    private ScrollViewer AddLazyPage(ScrollViewer page, Action<ScrollViewer> populate)
    {
        page.IsVisible = false;
        _pagesHost.Children.Add(page);
        populate(page);
        return page;
    }

    /// <summary>
    /// Builds the remaining workspaces once the window is on screen and idle, so opening never waits for
    /// them while navigation still lands on a fully populated page.
    /// </summary>
    private void WarmLazyPages()
    {
        for (int index = 1; index <= 4; index++)
            PageFor(index);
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
        if (index > 0) PageFor(index).IsVisible = true;
        for (int other = 1; other <= 4; other++)
        {
            if (other == index) continue;
            if (BuiltPage(other) is { } page) page.IsVisible = false;
        }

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
}
