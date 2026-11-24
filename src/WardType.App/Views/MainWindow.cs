using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.Configuration;
using WardType.Core.CoreManagement;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Core.Security;
using WardType.Core.Vault;

namespace WardType.App.Views;

/// <summary>
/// Primary desktop shell featuring a navigation rail and three workspaces:
/// 1. Master-Detail Vault Browser (instant search, live 30s TOTP indicator, direct Drag-to-Detect rule binding)
/// 2. Official Bitwarden CLI Core Manager (GitHub release feed, HTTPS mirror routing, SHA-256 &amp; Authenticode check)
/// 3. Preferences &amp; Security (single-language pack i18n switcher, interactive hotkey recorder, Quick PIN / Windows Hello enrollment, Auto-Type tuning)
/// </summary>
public sealed class MainWindow : Window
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
    private readonly Button _railVaultActionBtn;
    private readonly TextBlock _railVaultActionLabel;
    private readonly Button _navVaultBtn;
    private readonly TextBlock _navVaultLabel;
    private readonly Button _navCoreBtn;
    private readonly TextBlock _navCoreLabel;
    private readonly Button _navSettingsBtn;
    private readonly TextBlock _navSettingsLabel;
    private readonly TextBlock _railBottomTitle;
    private readonly TextBlock _railHotkeyLabel;
    private readonly TextBlock _railChangeHotkeyLabel;
    private int _activePageIndex; // 0=Vault, 1=Core, 2=Settings

    // Pages
    private readonly Grid _vaultPage;
    private readonly ScrollViewer _corePage;
    private readonly ScrollViewer _settingsPage;
    private readonly TextBlock _footerStatusText;

    // Vault Master-Detail Controls
    private TextBlock _vaultMasterHeaderTitle = null!;
    private readonly TextBox _vaultSearchBox;
    private Button _newEntryBtn;
    private Button _syncVaultBtn;
    private StackPanel _vaultToolbarBtns = null!;
    private readonly ListBox _entriesListBox;
    private readonly TextBlock _listEmptyHint;
    private readonly Panel _inspectorHost;

    // Live Inspector State
    private LoginDetails? _inspectedDetails;
    private bool _inspectorPasswordVisible;
    private TextBlock? _liveTotpCodeText;
    private TextBlock? _liveTotpCountdownText;
    private ProgressBar? _liveTotpProgressBar;
    private bool _isDraggingQuickRuleProbe;

    // Core Page Controls
    private TextBlock _coreActiveLabel = null!;
    private TextBlock _corePathLabel = null!;
    private ComboBox _installedCoresCombo = null!;
    private Button _switchCoreBtn = null!;
    private ComboBox _remoteReleasesCombo = null!;
    private Button _fetchReleasesBtn = null!;
    private Button _installReleaseBtn = null!;
    private TextBox _mirrorUrlBox = null!;
    private ProgressBar _coreProgressBar = null!;
    private Button _cancelCoreTransferBtn = null!;
    private CancellationTokenSource? _coreTransferCts;

    // Settings Page Controls
    private ComboBox _languageCombo = null!;
    private bool _suppressLanguageSelectionEvent;
    private Button _recordHotkeyBtn = null!;
    private TextBlock _hotkeyFeedbackText = null!;
    private bool _recordingHotkey;
    private TextBlock _pinStatusLabel = null!;
    private Button _clearPinBtn = null!;
    private TextBlock _helloStatusLabel = null!;
    private Button _toggleHelloBtn = null!;
    private TextBlock _savedCredStatusLabel = null!;
    private Button _clearSavedCredBtn = null!;
    private ComboBox _autoLockCombo = null!;
    private NumericUpDown _tabDelayInput = null!;
    private NumericUpDown _charIntervalInput = null!;
    private NumericUpDown _clipboardTtlInput = null!;
    private CheckBox _autoSubmitCheck = null!;
    private TextBox _serverUrlBox = null!;
    private Button _logoutAccountBtn = null!;

    public MainWindow(AppController controller)
    {
        _controller = controller;

        Title = "WardType";
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 1150;
        Height = 700;
        MinWidth = 940;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiPalette.CanvasBg;

        // Build Left Dark-Slate Rail
        var rail = BuildLeftRail(
            out _vaultStateDot,
            out _railVaultTitle,
            out _railVaultSub,
            out _railVaultActionBtn,
            out _railVaultActionLabel,
            out _navVaultBtn,
            out _navVaultLabel,
            out _navCoreBtn,
            out _navCoreLabel,
            out _navSettingsBtn,
            out _navSettingsLabel,
            out _railBottomTitle,
            out _railHotkeyLabel,
            out _railChangeHotkeyLabel);

        // Build 3 Main Pages
        _vaultSearchBox = new TextBox
        {
            Watermark = I18n.S("搜索名称、用户名或域名…", "Search name, username, or domain…"),
            Height = 36,
            CornerRadius = new CornerRadius(8),
            VerticalContentAlignment = VerticalAlignment.Center
        };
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
        _settingsPage = BuildSettingsPage();

        _footerStatusText = new TextBlock
        {
            Text = I18n.S("就绪", "Ready"),
            FontSize = 12,
            Foreground = UiPalette.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var footerBar = new Border
        {
            Background = UiPalette.CardBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 8),
            Child = _footerStatusText
        };

        var rightWorkspace = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children =
            {
                new Panel { Children = { _vaultPage, _corePage, _settingsPage } }
            }
        };
        Grid.SetRow(footerBar, 1);
        rightWorkspace.Children.Add(footerBar);

        var rootLayout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("220,*")
        };
        Grid.SetColumn(rail, 0);
        Grid.SetColumn(rightWorkspace, 1);
        rootLayout.Children.Add(rail);
        rootLayout.Children.Add(rightWorkspace);

        Content = rootLayout;

        // Wire events
        _controller.StateChanged += OnControllerStateChanged;
        _controller.StatusMessageChanged += msg => _footerStatusText.Text = msg;
        _controller.VaultLocked += OnVaultLocked;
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
            SwitchPage(0);
            RefreshCoreLists();
            RefreshSettingsControls();
            await _controller.InitializeStatusAsync();
        };

        Closing += (_, e) =>
        {
            if (!_allowRealClose)
            {
                e.Cancel = true;
                Hide();
            }
        };

        SwitchPage(0);
    }

    public void RequestRealExit()
    {
        _allowRealClose = true;
        I18n.LanguageChanged -= OnLanguageChanged;
        _totpTimer.Stop();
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
        out Button vaultActionBtn,
        out TextBlock vaultActionLabel,
        out Button navVault,
        out TextBlock navVaultLabel,
        out Button navCore,
        out TextBlock navCoreLabel,
        out Button navSettings,
        out TextBlock navSettingsLabel,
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

        var brandRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(6, 4, 6, 14),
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
        };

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
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        vaultActionBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = UiPalette.Accent,
            Foreground = Brushes.White,
            BorderBrush = UiPalette.Accent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 6),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = vaultActionLabel
        };
        vaultActionBtn.Classes.Add("primary");
        vaultActionBtn.Click += async (_, _) => await PrimaryAccountOrUnlockActionAsync();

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
                    vaultSub,
                    vaultActionBtn
                }
            }
        };

        navVault = CreateRailNavButton(I18n.S("保管库", "Vault"), UiIcons.Vault, () => SwitchPage(0), out navVaultLabel);
        navCore = CreateRailNavButton(I18n.S("核心管理", "Core CLI"), UiIcons.Cpu, () => SwitchPage(1), out navCoreLabel);
        navSettings = CreateRailNavButton(I18n.S("偏好设置", "Settings"), UiIcons.Settings, () => SwitchPage(2), out navSettingsLabel);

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
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#60A5FA"))
        };

        var changeHkBtn = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 2),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = changeHotkeyLabel
        };
        changeHkBtn.Classes.Add("rail-link");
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
        var navStack = new StackPanel { Spacing = 4, Children = { navVault, navCore, navSettings } };
        Grid.SetRow(navStack, 2);
        Grid.SetRow(bottomCard, 3);
        railGrid.Children.Add(brandRow);
        railGrid.Children.Add(statusCard);
        railGrid.Children.Add(navStack);
        railGrid.Children.Add(bottomCard);

        return new Border
        {
            Background = UiPalette.RailBg,
            Padding = new Thickness(14, 16),
            Child = railGrid
        };
    }

    private static Button CreateRailNavButton(string text, string iconData, Action onClick, out TextBlock labelControl)
    {
        var icon = UiIcons.Create(iconData, 16, Brushes.White);
        labelControl = new TextBlock
        {
            Text = text,
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        };

        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children = { icon, labelControl }
            }
        };
        btn.Classes.Add("rail-nav");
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

        _entriesListBox.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<LoginSummary>(BuildMasterListRow);

        var masterGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,10,Auto,10,*")
        };
        Grid.SetRow(toolbar, 0);
        Grid.SetRow(_vaultSearchBox, 2);
        var listLayer = new Grid { Children = { _entriesListBox, _listEmptyHint } };
        Grid.SetRow(listLayer, 4);
        masterGrid.Children.Add(toolbar);
        masterGrid.Children.Add(_vaultSearchBox);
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
        _newEntryBtn.Click += async (_, _) => await OpenEntryEditorAsync(existing: null);
        _syncVaultBtn.Click += async (_, _) => await _controller.SyncVaultAsync();
        _entriesListBox.SelectionChanged += async (_, _) =>
        {
            if (_suppressMasterSelectionEvent) return;
            await LoadSelectedEntryIntoInspectorAsync();
        };

        var split = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("340,*")
        };
        Grid.SetColumn(masterPane, 0);
        Grid.SetColumn(_inspectorHost, 1);
        split.Children.Add(masterPane);
        split.Children.Add(_inspectorHost);
        return split;
    }

    private static Control BuildMasterListRow(LoginSummary? item, INameScope _)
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
        if (item.DesktopRules.Count > 0)
        {
            badges.Children.Add(UiControls.Pill(
                I18n.Format("{0} 规则", "{0} rules", item.DesktopRules.Count),
                UiPalette.EmeraldBg, UiPalette.EmeraldBorder, UiPalette.EmeraldText, 10.5));
        }
        if (item.HasTotp)
        {
            badges.Children.Add(UiControls.Pill("2FA", UiPalette.SubtleSurfaceBg, UiPalette.BorderStrong, UiPalette.InkSecondary, 10.5));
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

    private async Task LoadSelectedEntryIntoInspectorAsync()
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
        var details = await _controller.LoadLoginDetailsAsync(summary.Id);
        if (details != null && (_entriesListBox.SelectedItem as LoginSummary)?.Id == summary.Id)
        {
            _inspectedDetails = details;
            RenderInspectorPane();
        }
    }

    private void RenderInspectorPane()
    {
        _inspectorHost.Children.Clear();
        _liveTotpCodeText = null;
        _liveTotpCountdownText = null;
        _liveTotpProgressBar = null;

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
        var titleInfo = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = d.Name, FontSize = 20, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock
                {
                    Text = !string.IsNullOrEmpty(summary?.PrimaryWebsiteHost)
                        ? summary!.PrimaryWebsiteHost
                        : I18n.S("桌面与通用登录凭据", "Desktop & Web Login"),
                    FontSize = 12.5,
                    Foreground = UiPalette.InkMuted
                }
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
            _footerStatusText.Text = I18n.S("已复制用户名。", "Username copied.");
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
            togglePwdBtn.Content = new TextBlock { Text = _inspectorPasswordVisible ? I18n.S("隐藏", "Hide") : I18n.S("显示", "Show"), Foreground = UiPalette.InkPrimary };
        };
        var copyPwdBtn = UiControls.ActionButton(I18n.S("安全复制", "Copy Securely"), UiIcons.Copy, padding: new Thickness(10, 5));
        copyPwdBtn.IsEnabled = !string.IsNullOrEmpty(d.Password);
        copyPwdBtn.Click += async (_, _) =>
        {
            await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, d.Password, _controller.Preferences.ClipboardClearSeconds);
            _footerStatusText.Text = I18n.Format(
                "已复制密码（{0} 秒后自动清空剪贴板）。",
                "Password copied (clipboard clears in {0}s).",
                _controller.Preferences.ClipboardClearSeconds);
        };
        credRows.Children.Add(BuildCustomFieldRow(I18n.S("密码", "Password"), pwdValueLabel, togglePwdBtn, copyPwdBtn));

        // Live TOTP row
        if (!string.IsNullOrWhiteSpace(d.Totp))
        {
            _liveTotpCodeText = new TextBlock
            {
                Text = "--- ---",
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
                FontSize = 18,
                FontWeight = FontWeight.Bold,
                Foreground = UiPalette.Accent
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

            var copyTotpBtn = UiControls.ActionButton(I18n.S("复制验证码", "Copy Code"), UiIcons.Copy, padding: new Thickness(10, 5));
            copyTotpBtn.Click += async (_, _) =>
            {
                if (TotpGenerator.TryCompute(d.Totp, DateTimeOffset.UtcNow, out var snap) && snap != null)
                {
                    await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, snap.Code, _controller.Preferences.ClipboardClearSeconds);
                    _footerStatusText.Text = I18n.S("已复制动态验证码 (TOTP)。", "TOTP verification code copied.");
                }
            };

            var totpLeft = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children = { _liveTotpCodeText, _liveTotpProgressBar, _liveTotpCountdownText }
            };
            credRows.Children.Add(BuildCustomFieldRow(I18n.S("动态验证码 (2FA / TOTP)", "Verification Code (2FA / TOTP)"), totpLeft, copyTotpBtn));
            UpdateLiveTotpDisplay();
        }

        // 3. Desktop Auto-Type Rules Card (with direct Drag-to-Detect!)
        var dragQuickBtn = UiControls.ActionButton(I18n.S("按住拖到目标窗口", "Drag to Target Window"), UiIcons.Crosshair, primary: true, padding: new Thickness(12, 6));
        dragQuickBtn.Cursor = new Cursor(StandardCursorType.Cross);
        WireDirectInspectorDragToDetect(dragQuickBtn, d.Id!);

        var manualRuleBtn = UiControls.ActionButton(I18n.S("手动添加…", "Add Rule…"), UiIcons.Plus, padding: new Thickness(12, 6));
        manualRuleBtn.Click += async (_, _) => await OpenRuleEditorForEntryAsync(d.Id!, initialWindow: null);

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
                badgesRow.Children.Add(UiControls.Pill(
                    rule.Platform == DesktopPlatform.Windows ? "Windows" : (rule.Platform == DesktopPlatform.MacOS ? "macOS" : "Linux"),
                    UiPalette.SubtleSurfaceBg, UiPalette.BorderStrong, UiPalette.InkSecondary, 11));
                badgesRow.Children.Add(UiControls.Pill(
                    rule.FieldDisplayName,
                    UiPalette.EmeraldBg, UiPalette.EmeraldBorder, UiPalette.EmeraldText, 11));
                if (rule.MatchKind == RuleMatchKind.Regex)
                    badgesRow.Children.Add(UiControls.Pill(I18n.S("正则", "Regex"), UiPalette.PurpleBg, UiPalette.PurpleBorder, UiPalette.PurpleText, 11));

                var rmBtn = UiControls.ActionButton(I18n.S("移除", "Remove"), danger: true, padding: new Thickness(10, 4));
                rmBtn.Click += async (_, _) =>
                {
                    var updated = await _controller.MutateDesktopRulesAsync(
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
                Grid.SetColumn(rmBtn, 2);
                rmBtn.VerticalAlignment = VerticalAlignment.Center;
                ruleGrid.Children.Add(ruleInfo);
                ruleGrid.Children.Add(rmBtn);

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

        var rulesHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,8,Auto,8,Auto")
        };
        rulesHeader.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = I18n.S("桌面 Auto-Type 匹配规则", "Desktop Auto-Type Matching Rules"), FontSize = 14.5, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new TextBlock
                {
                    Text = I18n.S("在 Bitwarden 中设为「永不匹配」，不影响网页扩展填充", "Saved as 'Never match' in Bitwarden so browser autofill is unaffected"),
                    FontSize = 11.5,
                    Foreground = UiPalette.InkMuted,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        });
        Grid.SetColumn(manualRuleBtn, 2);
        Grid.SetColumn(dragQuickBtn, 4);
        rulesHeader.Children.Add(manualRuleBtn);
        rulesHeader.Children.Add(dragQuickBtn);

        var rulesCard = UiControls.Card(new StackPanel { Spacing = 12, Children = { rulesHeader, rulesItemsStack } });

        // 4. Websites & Notes Card (if any)
        var extraStack = new StackPanel { Spacing = 10 };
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
            Children =
            {
                headerGrid,
                UiControls.Card(credRows),
                rulesCard
            }
        };
        if (extraStack.Children.Count > 0)
            inspectorStack.Children.Add(UiControls.Card(extraStack));

        _inspectorHost.Children.Add(new ScrollViewer
        {
            Padding = new Thickness(24, 20),
            Content = inspectorStack
        });
    }

    private void WireDirectInspectorDragToDetect(Button dragBtn, string entryId)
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
                _footerStatusText.Text = I18n.Format(
                    "瞄准窗口：{0}  ·  {1}（松开鼠标打开规则预览）",
                    "Target: {0}  ·  {1} (release to preview rule)",
                    hit.Context.ExecutableName,
                    hit.Context.WindowTitle);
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
            await OpenRuleEditorForEntryAsync(entryId, hit?.Context);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private async Task OpenRuleEditorForEntryAsync(string entryId, WindowContext? initialWindow)
    {
        var ignored = new HashSet<nint>();
        if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) ignored.Add(h);

        var dlg = new RuleEditorDialog(_controller, initialWindow, ignored);
        _activeSensitiveDialog = dlg;
        try
        {
            var created = await dlg.ShowDialog<DesktopUriRule?>(this);
            if (created != null)
            {
                var updated = await _controller.MutateDesktopRulesAsync(entryId, new[] { created }, Array.Empty<string>());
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
        }
        else
        {
            _liveTotpCodeText.Text = I18n.S("通过 CLI 动态生成", "Generated via CLI");
            _liveTotpCountdownText.Text = "";
        }
    }

    // =========================================================================
    // Page 2: Core Manager
    // =========================================================================
    private ScrollViewer BuildCoreManagerPage()
    {
        var viewer = new ScrollViewer
        {
            Padding = new Thickness(28, 22)
        };
        PopulateCoreManagerPage(viewer);
        return viewer;
    }

    private void PopulateCoreManagerPage(ScrollViewer viewer)
    {
        _coreActiveLabel = new TextBlock { FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary };
        _corePathLabel = new TextBlock { FontSize = 12, Foreground = UiPalette.InkMuted, TextTrimming = TextTrimming.CharacterEllipsis };

        var browseBtn = UiControls.ActionButton(I18n.Format("选择本地 {0}…", "Browse local {0}…", BitwardenCliVault.CliExecutableName));
        browseBtn.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = I18n.S("选择官方 Bitwarden CLI 可执行文件", "Select Official Bitwarden CLI Executable"),
                AllowMultiple = false
            });
            if (files.Count == 1)
            {
                string? localPath = files[0].TryGetLocalPath();
                if (!string.IsNullOrEmpty(localPath))
                {
                    await _controller.RunExclusiveAsync(async _ =>
                    {
                        await _controller.ActivateCoreAsync(localPath!, expectedVersion: null);
                        RefreshCoreLists();
                    });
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
                UiControls.SectionLabel(I18n.S("本机已下载管理的核心版本", "Managed Local CLI Versions")),
                switchGrid
            }
        });
        Grid.SetColumn((Control)((Grid)((StackPanel)installedCard.Child!).Children[0]).Children[1], 1);

        // GitHub Download & Mirror Card
        _mirrorUrlBox = new TextBox
        {
            Text = _controller.Preferences.GitHubMirror,
            Watermark = I18n.S(
                "例如 https://proxy.example.com/ （留空则直连 GitHub，查询失败自动回退直连）",
                "e.g. https://proxy.example.com/ (leave blank for direct GitHub; auto-falls back on error)"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        var saveMirrorBtn = UiControls.ActionButton(I18n.S("保存前缀", "Save Mirror"));
        saveMirrorBtn.Click += (_, _) =>
        {
            try
            {
                string norm = CoreManager.NormalizeMirror(_mirrorUrlBox.Text);
                _controller.Preferences.GitHubMirror = norm;
                _controller.Preferences.Save();
                _mirrorUrlBox.Text = norm;
                _footerStatusText.Text = string.IsNullOrEmpty(norm)
                    ? I18n.S("已设为直连 GitHub。", "Configured for direct GitHub connection.")
                    : I18n.Format("已保存加速前缀：{0}", "Saved mirror prefix: {0}", norm);
            }
            catch (CoreException ex)
            {
                _footerStatusText.Text = ex.Message;
            }
        };

        var mirrorGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        Grid.SetColumn(_mirrorUrlBox, 0);
        Grid.SetColumn(saveMirrorBtn, 2);
        mirrorGrid.Children.Add(_mirrorUrlBox);
        mirrorGrid.Children.Add(saveMirrorBtn);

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
                        "安装前强制校验 ZIP 大小与 SHA-256 摘要；通过加速站获取元数据时，额外使用 Windows Authenticode 验证 Bitwarden Inc. 官方数字签名。",
                        "Verifies ZIP size and SHA-256 digest before installation; when metadata comes via a mirror, also enforces Windows Authenticode signature verification for Bitwarden Inc."),
                    FontSize = 12,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                },
                UiControls.SectionLabel(I18n.S("GitHub HTTPS 加速前缀（可选）", "GitHub HTTPS Mirror Prefix (Optional)")),
                mirrorGrid,
                UiControls.SectionLabel(I18n.S("可下载的官方 CLI 稳定版本", "Available Official Stable CLI Releases")),
                releaseRow,
                progressRow
            }
        });

        viewer.Content = new StackPanel
        {
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Left,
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
        _corePathLabel.Text = _controller.CliPath ?? I18n.S(
            "请在下方在线下载，或手动指定已安装的本地 bw 可执行文件。",
            "Download a release below or browse to an existing local bw executable.");

        var installed = CoreManager.GetInstalled(Preferences.CoreDirectory);
        _installedCoresCombo.ItemsSource = installed;
        _installedCoresCombo.IsEnabled = installed.Count > 0;
        _switchCoreBtn.IsEnabled = installed.Count > 0;
        if (installed.Count > 0)
        {
            int idx = installed.FindIndex(x => string.Equals(x.FilePath, _controller.CliPath, StringComparison.OrdinalIgnoreCase));
            _installedCoresCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        _installReleaseBtn.IsEnabled = _remoteReleasesCombo.SelectedItem is CoreRelease;
    }

    private async Task FetchRemoteReleasesAsync()
    {
        await _controller.RunExclusiveAsync(async token =>
        {
            string mirror = CoreManager.NormalizeMirror(_mirrorUrlBox.Text);
            _controller.Preferences.GitHubMirror = mirror;
            _controller.Preferences.Save();
            _mirrorUrlBox.Text = mirror;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            _coreTransferCts = cts;
            _coreProgressBar.IsIndeterminate = true;
            _coreProgressBar.IsVisible = true;
            _cancelCoreTransferBtn.IsVisible = true;

            try
            {
                var list = await CoreManager.GetReleasesAsync(mirror, msg => _footerStatusText.Text = msg, cts.Token);
                _remoteReleasesCombo.ItemsSource = list;
                if (list.Count > 0) _remoteReleasesCombo.SelectedIndex = 0;
                _installReleaseBtn.IsEnabled = list.Count > 0;
                string route = list.Count > 0 && list[0].FromMirror
                    ? I18n.S("加速通道", "Mirror")
                    : I18n.S("GitHub 直连", "Direct GitHub");
                _footerStatusText.Text = I18n.Format(
                    "{0}查询成功，共找到 {1} 个稳定版本。",
                    "Fetched {1} stable releases via {0}.",
                    route,
                    list.Count);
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
            string mirror = CoreManager.NormalizeMirror(_mirrorUrlBox.Text);
            _controller.Preferences.GitHubMirror = mirror;
            _controller.Preferences.Save();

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
    // Page 3: Settings, Language Packs, Hotkey Recorder & Quick Unlock
    // =========================================================================
    private ScrollViewer BuildSettingsPage()
    {
        var viewer = new ScrollViewer
        {
            Padding = new Thickness(28, 22)
        };
        PopulateSettingsPage(viewer);
        return viewer;
    }

    private void PopulateSettingsPage(ScrollViewer viewer)
    {
        // 0. Interface Language & Single-Language Pack Card
        _languageCombo = new ComboBox
        {
            MinWidth = 280,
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
                _controller.ChangeLanguage(selected.Code);
            }
        };

        var exportReloadLangBtn = UiControls.ActionButton(
            I18n.S("导出 / 刷新语言包", "Export / Reload Packs"),
            UiIcons.Refresh);
        exportReloadLangBtn.Click += (_, _) =>
        {
            _controller.ExportAndReloadLanguagePacks();
            RefreshSettingsControls();
        };

        var openLocalesDirBtn = UiControls.ActionButton(
            I18n.S("打开语言包目录", "Open Locales Folder"));
        openLocalesDirBtn.Click += (_, _) =>
        {
            try
            {
                string dir = Preferences.LocalesDirectory;
                I18n.ExportDefaultLanguagePacks(dir, overwrite: false);
                Process.Start(new ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
                _footerStatusText.Text = I18n.Format("已打开语言包目录：{0}", "Opened locales folder: {0}", dir);
            }
            catch (Exception ex)
            {
                _footerStatusText.Text = I18n.Format("无法打开目录：{0}", "Unable to open folder: {0}", ex.Message);
            }
        };

        var langRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto,8,Auto") };
        Grid.SetColumn(_languageCombo, 0);
        Grid.SetColumn(exportReloadLangBtn, 2);
        Grid.SetColumn(openLocalesDirBtn, 4);
        langRow.Children.Add(_languageCombo);
        langRow.Children.Add(exportReloadLangBtn);
        langRow.Children.Add(openLocalesDirBtn);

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
                    new TextBlock
                    {
                        Text = I18n.S("如何加载或扩展单语言包", "How to Load or Add Custom Single-Language Packs"),
                        FontSize = 12.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = UiPalette.InkPrimary
                    },
                    new TextBlock
                    {
                        Text = I18n.S(
                            "1. 点击「打开语言包目录」查看内置的 4 套语言包模板（zh-CN.json / zh-TW.json / en-US.json / ja-JP.json）。",
                            "1. Click 'Open Locales Folder' to inspect the 4 default pack templates (zh-CN.json / zh-TW.json / en-US.json / ja-JP.json)."),
                        FontSize = 12,
                        Foreground = UiPalette.InkSecondary,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = I18n.S(
                            "2. 将新的单语言 .json 文件直接放入 locales/ 根目录（推荐按 BCP-47 命名，如 ko-KR.json、de-DE.json、fr-FR.json），包含 code、name、translations 字段（未填 code 时自动使用文件名）。",
                            "2. Drop a standalone .json pack directly into the locales/ root folder (BCP-47 names recommended, e.g. ko-KR.json, de-DE.json, fr-FR.json) with 'code', 'name', and 'translations' fields (defaults to filename if 'code' is omitted)."),
                        FontSize = 12,
                        Foreground = UiPalette.InkSecondary,
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = I18n.S(
                            "3. 点击「导出 / 刷新语言包」（或重启软件），新语言包会自动出现在上方下拉菜单中，选中即可实时生效；未翻译词条自动回退英文。",
                            "3. Click 'Export / Reload Packs' (or restart WardType). The new language appears in the selector above and switches live; untranslated entries fall back to English."),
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
                        "默认自动跟随系统语言。支持将独立的单语言 JSON 包放入 locales/ 目录扩展更多语言。",
                        "Defaults to your OS language. Drop standalone single-language JSON files into the locales/ folder to add or customize languages."),
                    FontSize = 12,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                },
                langRow,
                languageGuideBox
            }
        });

        // 1. Global Hotkey Recorder Card
        _recordHotkeyBtn = UiControls.ActionButton(_controller.Preferences.HotkeyLabel, UiIcons.Bolt);
        _recordHotkeyBtn.MinWidth = 220;
        _recordHotkeyBtn.Click += (_, _) =>
        {
            _recordingHotkey = !_recordingHotkey;
            if (_recordingHotkey)
            {
                _recordHotkeyBtn.Content = new TextBlock
                {
                    Text = I18n.S("请直接按下新组合键（Esc 取消）…", "Press new key combination now (Esc to cancel)…"),
                    Foreground = UiPalette.Accent,
                    FontWeight = FontWeight.SemiBold
                };
                _hotkeyFeedbackText.Text = I18n.S(
                    "支持 Ctrl / Alt / Shift / Win 搭配任意字母、数字、空格或功能键。",
                    "Hold Ctrl / Alt / Shift / Win with any letter, number, Space, or function key.");
            }
            else
            {
                RefreshSettingsControls();
            }
        };

        var resetHotkeyBtn = UiControls.ActionButton(I18n.S("恢复默认 (Ctrl + Alt + Space)", "Reset Default (Ctrl + Alt + Space)"));
        resetHotkeyBtn.Click += (_, _) =>
        {
            _recordingHotkey = false;
            bool ok = _controller.TryChangeGlobalHotkey(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20);
            _hotkeyFeedbackText.Text = ok
                ? I18n.S("已恢复默认全局快捷键。", "Restored default global shortcut.")
                : I18n.S("Ctrl + Alt + Space 当前被其他软件占用。", "Ctrl + Alt + Space is currently used by another application.");
            RefreshSettingsControls();
        };

        _hotkeyFeedbackText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.InkMuted,
            TextWrapping = TextWrapping.Wrap
        };

        var hotkeyCard = UiControls.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = I18n.S("全局快捷填充热键", "Global Auto-Type Shortcut"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _recordHotkeyBtn, resetHotkeyBtn } },
                _hotkeyFeedbackText
            }
        });

        // 2. Quick Unlock & Security Card
        _pinStatusLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary };
        var setPinBtn = UiControls.ActionButton(I18n.S("设置 / 修改快捷 PIN", "Set / Change Quick PIN"), UiIcons.Key);
        setPinBtn.Click += async (_, _) =>
        {
            if (!_controller.IsUnlocked)
            {
                _footerStatusText.Text = I18n.S("请先解锁保管库，再设置本地快捷 PIN。", "Please unlock the vault before setting a Quick PIN.");
                return;
            }
            var dlg = new SetPinDialog();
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
            _controller.QuickUnlock.ClearPin();
            _footerStatusText.Text = I18n.S("已清除本地快捷 PIN。", "Cleared local Quick PIN.");
            RefreshSettingsControls();
        };

        _helloStatusLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary };
        _toggleHelloBtn = UiControls.ActionButton(I18n.S("开启 Windows Hello", "Enable Windows Hello"));
        _toggleHelloBtn.IsVisible = _controller.Platform.BiometricConsent.IsSupported;
        _toggleHelloBtn.Click += async (_, _) =>
        {
            if (_controller.QuickUnlock.HasBiometricConfigured)
            {
                _controller.QuickUnlock.ClearBiometric();
                _footerStatusText.Text = I18n.S("已关闭 Windows Hello 快捷解锁。", "Disabled Windows Hello Quick Unlock.");
            }
            else
            {
                if (!_controller.IsUnlocked)
                {
                    _footerStatusText.Text = I18n.S("请先解锁保管库，再开启 Windows Hello 快捷解锁。", "Please unlock the vault before enabling Windows Hello.");
                    return;
                }
                await _controller.EnrollBiometricAsync();
            }
            RefreshSettingsControls();
        };

        _autoLockCombo = new ComboBox { Width = 240, Height = 35 };
        _autoLockCombo.Items.Add(I18n.S("1 分钟闲置后锁定", "After 1 minute of inactivity"));
        _autoLockCombo.Items.Add(I18n.S("5 分钟闲置后锁定", "After 5 minutes of inactivity"));
        _autoLockCombo.Items.Add(I18n.S("15 分钟闲置后锁定（推荐）", "After 15 minutes of inactivity (Recommended)"));
        _autoLockCombo.Items.Add(I18n.S("30 分钟闲置后锁定", "After 30 minutes of inactivity"));
        _autoLockCombo.Items.Add(I18n.S("60 分钟闲置后锁定", "After 60 minutes of inactivity"));
        _autoLockCombo.Items.Add(I18n.S("仅在系统锁屏或睡眠时锁定", "Only on system lock or sleep"));

        _clipboardTtlInput = new NumericUpDown { Minimum = 5, Maximum = 300, Increment = 5, Width = 150, FormatString = "0" };

        _savedCredStatusLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary };
        var editCredFormBtn = UiControls.ActionButton(I18n.S("配置 / 更新账号凭据…", "Configure / Update Account…"), UiIcons.Key);
        editCredFormBtn.Click += async (_, _) => await OpenAccountLoginFormAsync();
        _clearSavedCredBtn = UiControls.ActionButton(I18n.S("清除本机凭据", "Clear Saved Credentials"), danger: true);
        _clearSavedCredBtn.Click += (_, _) =>
        {
            _controller.SavedCredentials.Clear();
            _footerStatusText.Text = I18n.S("已清除本机加密保存的登录凭据。", "Cleared locally encrypted login credentials.");
            RefreshSettingsControls();
        };

        var lockGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,16,*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("自动锁定策略", "Auto-Lock Policy")), _autoLockCombo } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("剪贴板密码自动清空（秒）", "Clear Clipboard After (seconds)")), _clipboardTtlInput } }
            }
        };
        Grid.SetColumn((Control)lockGrid.Children[1], 2);

        var securityCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = I18n.S("账号凭据、快捷解锁与安全防护", "Account Credentials, Quick Unlock & Security"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _savedCredStatusLabel, editCredFormBtn, _clearSavedCredBtn } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _pinStatusLabel, setPinBtn, _clearPinBtn } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _helloStatusLabel, _toggleHelloBtn } },
                lockGrid
            }
        });

        // 3. Auto-Type & Server Card
        _tabDelayInput = new NumericUpDown { Minimum = 50, Maximum = 3000, Increment = 20, Width = 150, FormatString = "0" };
        _charIntervalInput = new NumericUpDown { Minimum = 0, Maximum = 50, Increment = 1, Width = 150, FormatString = "0" };
        _autoSubmitCheck = new CheckBox { Content = I18n.S("默认在填充密码后自动发送 Enter 键提交登录", "Automatically press Enter after typing password by default") };
        _serverUrlBox = new TextBox { Watermark = "https://vault.bitwarden.com", Height = 36, CornerRadius = new CornerRadius(8) };

        var savePrefsBtn = UiControls.ActionButton(I18n.S("保存全部偏好设置", "Save All Settings"), UiIcons.Vault, primary: true);
        savePrefsBtn.Click += async (_, _) => await SaveSettingsPageAsync();

        _logoutAccountBtn = UiControls.ActionButton(I18n.S("退出当前 Bitwarden 账号", "Sign Out of Bitwarden Account"), danger: true);
        _logoutAccountBtn.Click += async (_, _) => await _controller.LogoutAsync();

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

        var behaviorCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = I18n.S("Auto-Type 行为与服务器", "Auto-Type Behavior & Server"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                timingGrid,
                _autoSubmitCheck,
                new StackPanel
                {
                    Children =
                    {
                        UiControls.SectionLabel(I18n.S("Bitwarden 服务器地址（官方云 US / EU 或自建 Vaultwarden HTTPS 地址）", "Bitwarden Server URL (Official US / EU Cloud or self-hosted Vaultwarden HTTPS URL)")),
                        _serverUrlBox
                    }
                },
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    Margin = new Thickness(0, 4, 0, 0),
                    Children = { _logoutAccountBtn, savePrefsBtn }
                }
            }
        });
        Grid.SetColumn(savePrefsBtn, 2);

        viewer.Content = new StackPanel
        {
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Left,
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
                                "自定义全局快捷键、界面语言包、Windows Hello / PIN 快捷解锁、输入节奏及服务器地址。",
                                "Configure interface language packs, global shortcut, Windows Hello / PIN Quick Unlock, Auto-Type timing, and server URL."),
                            FontSize = 13,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                languageCard,
                hotkeyCard,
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

        _recordHotkeyBtn.Content = new TextBlock
        {
            Text = _controller.HotkeyAvailable
                ? I18n.Format("当前热键：{0}（点击更换）", "Active shortcut: {0} (Click to change)", p.HotkeyLabel)
                : I18n.Format("{0}（被占用，点击更换）", "{0} (Occupied, click to change)", p.HotkeyLabel),
            Foreground = _controller.HotkeyAvailable ? UiPalette.InkPrimary : UiPalette.DangerText,
            FontWeight = FontWeight.SemiBold
        };

        bool hasSavedCreds = _controller.SavedCredentials.HasSavedCredentials;
        var loadedCred = hasSavedCreds ? _controller.SavedCredentials.TryLoad() : null;
        _savedCredStatusLabel.Text = loadedCred != null
            ? I18n.Format("本机加密凭据：已保存（{0}）", "Saved Credentials: Encrypted ({0})", loadedCred.DisplayIdentity)
            : I18n.S("本机加密凭据：未保存", "Saved Credentials: Not saved");
        _clearSavedCredBtn.IsVisible = hasSavedCreds;

        bool hasPin = _controller.QuickUnlock.HasPinConfigured;
        _pinStatusLabel.Text = hasPin
            ? I18n.S("快捷 PIN：已启用", "Quick PIN: Enabled")
            : I18n.S("快捷 PIN：未设置", "Quick PIN: Not set");
        _clearPinBtn.IsVisible = hasPin;

        bool hasBio = _controller.QuickUnlock.HasBiometricConfigured;
        _helloStatusLabel.Text = hasBio
            ? I18n.S("Windows Hello：已开启", "Windows Hello: Enabled")
            : I18n.S("Windows Hello：未开启", "Windows Hello: Disabled");
        _toggleHelloBtn.Content = new TextBlock
        {
            Text = hasBio
                ? I18n.S("关闭 Windows Hello", "Disable Windows Hello")
                : I18n.S("开启 Windows Hello", "Enable Windows Hello"),
            Foreground = UiPalette.InkPrimary
        };

        _autoLockCombo.SelectedIndex = p.AutoLockMinutes switch
        {
            0 => 5,
            <= 1 => 0,
            <= 5 => 1,
            <= 15 => 2,
            <= 30 => 3,
            _ => 4
        };

        _clipboardTtlInput.Value = p.ClipboardClearSeconds;
        _tabDelayInput.Value = p.Delay;
        _charIntervalInput.Value = p.KeyPressIntervalMs;
        _autoSubmitCheck.IsChecked = p.AutoSubmitEnter;
        _serverUrlBox.Text = p.Server;
        _logoutAccountBtn.IsEnabled = _controller.AccountStatus == VaultStatus.SignedIn && !_controller.IsBusy;
    }

    private async Task SaveSettingsPageAsync()
    {
        string serverCandidate = (_serverUrlBox.Text ?? string.Empty).Trim().TrimEnd('/');
        if (!Uri.TryCreate(serverCandidate, UriKind.Absolute, out var parsedUri) ||
            parsedUri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(parsedUri.UserInfo) ||
            !string.IsNullOrEmpty(parsedUri.Query) ||
            !string.IsNullOrEmpty(parsedUri.Fragment))
        {
            _footerStatusText.Text = I18n.S("请输入有效的 HTTPS 服务器地址，例如 https://vault.bitwarden.com 。", "Please enter a valid HTTPS server URL, e.g. https://vault.bitwarden.com.");
            return;
        }

        var p = _controller.Preferences;
        bool serverChanged = !string.Equals(p.Server, serverCandidate, StringComparison.OrdinalIgnoreCase);

        if (serverChanged && _controller.AccountStatus == VaultStatus.SignedIn)
        {
            _footerStatusText.Text = I18n.S("请先点击左下角「退出当前 Bitwarden 账号」，再切换服务器地址。", "Please sign out of your current Bitwarden account before changing the server URL.");
            return;
        }

        p.Server = serverCandidate;
        p.AutoLockMinutes = _autoLockCombo.SelectedIndex switch
        {
            0 => 1,
            1 => 5,
            2 => 15,
            3 => 30,
            4 => 60,
            _ => 0
        };
        p.ClipboardClearSeconds = (int)(_clipboardTtlInput.Value ?? 30);
        p.Delay = (int)(_tabDelayInput.Value ?? 120);
        p.KeyPressIntervalMs = (int)(_charIntervalInput.Value ?? 4);
        p.AutoSubmitEnter = _autoSubmitCheck.IsChecked == true;
        p.Save();

        _controller.RebuildVaultForSettings();
        if (serverChanged && !string.IsNullOrEmpty(_controller.CliPath))
        {
            await _controller.InitializeStatusAsync();
        }

        _footerStatusText.Text = I18n.S("偏好设置已保存并立即生效。", "Settings saved and applied immediately.");
    }

    private void OnLanguageChanged()
    {
        // 1. Update Navigation Rail
        _navVaultLabel.Text = I18n.S("保管库", "Vault");
        _navCoreLabel.Text = I18n.S("核心管理", "Core CLI");
        _navSettingsLabel.Text = I18n.S("偏好设置", "Settings");
        _railBottomTitle.Text = I18n.S("全局快捷填充", "Global Auto-Type");
        _railChangeHotkeyLabel.Text = I18n.S("修改快捷键 →", "Change shortcut →");

        // 2. Update Vault Master Toolbar
        _vaultMasterHeaderTitle.Text = I18n.S("登录条目", "Logins");
        _vaultSearchBox.Watermark = I18n.S("搜索名称、用户名或域名…", "Search name, username, or domain…");
        _newEntryBtn = UiControls.ActionButton(I18n.S("新建", "New"), UiIcons.Plus, primary: true, padding: new Thickness(12, 6));
        _newEntryBtn.Click += async (_, _) => await OpenEntryEditorAsync(existing: null);
        _syncVaultBtn = UiControls.ActionButton(I18n.S("同步", "Sync"), UiIcons.Refresh, padding: new Thickness(12, 6));
        _syncVaultBtn.Click += async (_, _) => await _controller.SyncVaultAsync();
        _vaultToolbarBtns.Children.Clear();
        _vaultToolbarBtns.Children.Add(_newEntryBtn);
        _vaultToolbarBtns.Children.Add(_syncVaultBtn);

        // Force master ListBox item templates to re-render badges
        _entriesListBox.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<LoginSummary>(BuildMasterListRow);

        // 3. Re-populate Core Manager & Settings pages
        PopulateCoreManagerPage(_corePage);
        PopulateSettingsPage(_settingsPage);

        // 4. Refresh live state across all panes
        OnControllerStateChanged();
        RenderInspectorPane();
        RefreshCoreLists();
        RefreshSettingsControls();
    }

    // =========================================================================
    // Hotkey Recording, Navigation & Lifecycle Sync
    // =========================================================================
    private void OnWindowPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        _controller.TouchActivity();

        if (!_recordingHotkey) return;

        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            _recordingHotkey = false;
            _hotkeyFeedbackText.Text = I18n.S("已取消修改快捷键。", "Shortcut change canceled.");
            RefreshSettingsControls();
            return;
        }

        // Ignore pure modifier presses while user is still holding Ctrl/Alt/Shift
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        var mods = HotkeyModifiers.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) mods |= HotkeyModifiers.Control;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) mods |= HotkeyModifiers.Alt;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) mods |= HotkeyModifiers.Shift;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) mods |= HotkeyModifiers.Win;

        uint vk = MapAvaloniaKeyToWin32Vk(e.Key);
        if (mods == HotkeyModifiers.None || vk == 0)
        {
            _hotkeyFeedbackText.Text = I18n.S(
                "请至少按住一个修饰键（Ctrl / Alt / Shift / Win）并搭配普通按键。",
                "Please hold at least one modifier key (Ctrl / Alt / Shift / Win) with a regular key.");
            return;
        }

        _recordingHotkey = false;
        string attemptedLabel = Preferences.FormatHotkey(mods, vk);
        bool registered = _controller.TryChangeGlobalHotkey(mods, vk);
        if (registered)
        {
            _hotkeyFeedbackText.Text = I18n.Format("已成功切换全局快捷键为 {0}。", "Global shortcut changed to {0}.", attemptedLabel);
        }
        else
        {
            _hotkeyFeedbackText.Text = I18n.Format(
                "组合键 {0} 已被其他程序占用，已自动保留原快捷键 {1}。",
                "Shortcut {0} is in use by another app; kept previous shortcut {1}.",
                attemptedLabel,
                _controller.Preferences.HotkeyLabel);
        }
        RefreshSettingsControls();
    }

    private static uint MapAvaloniaKeyToWin32Vk(Key key) => key switch
    {
        Key.Space => 0x20,
        Key.Tab => 0x09,
        Key.Enter => 0x0D,
        Key.OemTilde => 0xC0,
        Key.OemMinus => 0xBD,
        Key.OemPlus => 0xBB,
        Key.OemOpenBrackets => 0xDB,
        Key.OemCloseBrackets => 0xDD,
        Key.OemPipe => 0xDC,
        Key.OemSemicolon => 0xBA,
        Key.OemQuotes => 0xDE,
        Key.OemComma => 0xBC,
        Key.OemPeriod => 0xBE,
        Key.OemQuestion => 0xBF,
        >= Key.D0 and <= Key.D9 => (uint)('0' + (key - Key.D0)),
        >= Key.A and <= Key.Z => (uint)('A' + (key - Key.A)),
        >= Key.F1 and <= Key.F12 => (uint)(0x70 + (key - Key.F1)),
        _ => 0
    };

    private void SwitchPage(int index)
    {
        _activePageIndex = index;
        _vaultPage.IsVisible = index == 0;
        _corePage.IsVisible = index == 1;
        _settingsPage.IsVisible = index == 2;

        _navVaultBtn.Classes.Set("active", index == 0);
        _navCoreBtn.Classes.Set("active", index == 1);
        _navSettingsBtn.Classes.Set("active", index == 2);
        _navVaultBtn.Background = index == 0 ? UiPalette.RailActiveBg : Brushes.Transparent;
        _navCoreBtn.Background = index == 1 ? UiPalette.RailActiveBg : Brushes.Transparent;
        _navSettingsBtn.Background = index == 2 ? UiPalette.RailActiveBg : Brushes.Transparent;

        if (index == 1) RefreshCoreLists();
        if (index == 2) RefreshSettingsControls();
    }

    private async Task PrimaryAccountOrUnlockActionAsync()
    {
        if (_controller.IsUnlocked)
        {
            _controller.LockVault(I18n.S("已手动锁定保管库。", "Vault locked manually."), Clipboard);
            return;
        }

        if (string.IsNullOrEmpty(_controller.CliPath))
        {
            SwitchPage(1);
            return;
        }

        if (_controller.AccountStatus == VaultStatus.SignedIn)
        {
            // One-click automatic unlock if user stored local DPAPI credentials without a manual PIN/Hello gate
            if (_controller.SavedCredentials.HasSavedCredentials &&
                !_controller.QuickUnlock.HasPinConfigured &&
                !_controller.QuickUnlock.HasBiometricConfigured)
            {
                bool autoOk = await _controller.UnlockWithSavedCredentialsAsync();
                if (autoOk) return;
            }

            var dlg = new UnlockDialog(_controller);
            _activeSensitiveDialog = dlg;
            try
            {
                await dlg.ShowDialog<bool>(this);
            }
            finally
            {
                _activeSensitiveDialog = null;
            }
            return;
        }

        await OpenAccountLoginFormAsync();
    }

    private async Task OpenAccountLoginFormAsync()
    {
        if (string.IsNullOrEmpty(_controller.CliPath))
        {
            SwitchPage(1);
            _footerStatusText.Text = I18n.S("请先下载或选择官方 Bitwarden CLI 核心，再填写连接凭据。", "Please download or select the official Bitwarden CLI before connecting your account.");
            return;
        }

        var loginDlg = new AccountLoginDialog(_controller);
        _activeSensitiveDialog = loginDlg;
        try
        {
            await loginDlg.ShowDialog<bool>(this);
            RefreshSettingsControls();
        }
        finally
        {
            _activeSensitiveDialog = null;
        }
    }

    private async Task OpenEntryEditorAsync(LoginDetails? existing)
    {
        var dlg = new EntryEditorDialog(_controller, existing);
        _activeSensitiveDialog = dlg;
        try
        {
            var saved = await dlg.ShowDialog<LoginDetails?>(this);
            if (saved != null)
            {
                _inspectedDetails = saved;
                RefreshVaultMasterList(selectId: saved.Id);
                RenderInspectorPane();
            }
        }
        finally
        {
            _activeSensitiveDialog = null;
        }
    }

    private void OnVaultLocked()
    {
        _inspectedDetails = null;
        _inspectorPasswordVisible = false;
        _activeSensitiveDialog?.Close();
        _activeQuickAccess?.Close();
        _vaultSearchBox.Text = string.Empty;
        RefreshVaultMasterList();
        RenderInspectorPane();
    }

    private void OnControllerStateChanged()
    {
        bool unlocked = _controller.IsUnlocked;
        bool signedIn = _controller.AccountStatus == VaultStatus.SignedIn;
        bool noCore = string.IsNullOrEmpty(_controller.CliPath);

        _vaultStateDot.Background = unlocked
            ? UiPalette.EmeraldText
            : (signedIn ? UiPalette.AmberText : UiPalette.DangerText);

        _railVaultTitle.Text = unlocked
            ? I18n.S("保管库已解锁", "Vault Unlocked")
            : (noCore
                ? I18n.S("未配置核心", "CLI Missing")
                : (signedIn ? I18n.S("保管库已锁定", "Vault Locked") : I18n.S("尚未登录账号", "Not Signed In")));

        _railVaultSub.Text = unlocked
            ? I18n.Format("{0} 条登录记录", "{0} logins", _controller.Entries.Count)
            : (noCore
                ? I18n.S("需要下载 bw.exe", "Download bw.exe")
                : (signedIn
                    ? I18n.S("点击下方按钮解锁", "Click below to unlock")
                    : I18n.S("连接官方或自建服务", "Bitwarden / Vaultwarden")));

        _railVaultActionLabel.Text = unlocked
            ? I18n.S("锁定保管库", "Lock Vault")
            : (noCore
                ? I18n.S("配置核心", "Setup CLI")
                : (signedIn ? I18n.S("解锁保管库", "Unlock Vault") : I18n.S("连接账号", "Connect Account")));
        _railVaultActionBtn.IsEnabled = !_controller.IsBusy;

        _railHotkeyLabel.Text = _controller.HotkeyAvailable
            ? _controller.Preferences.HotkeyLabel
            : I18n.Format("{0} (冲突)", "{0} (Conflict)", _controller.Preferences.HotkeyLabel);

        _vaultSearchBox.IsEnabled = unlocked;
        _newEntryBtn.IsEnabled = unlocked && !_controller.IsBusy;
        _syncVaultBtn.IsEnabled = unlocked && !_controller.IsBusy;
        _entriesListBox.IsEnabled = unlocked;

        RefreshVaultMasterList();
        if (!unlocked || _inspectedDetails == null)
            RenderInspectorPane();
        if (_activePageIndex == 1)
            RefreshCoreLists();
        if (_activePageIndex == 2)
            RefreshSettingsControls();
    }

    private bool _suppressMasterSelectionEvent;

    private void RefreshVaultMasterList(string? selectId = null)
    {
        if (!_controller.IsUnlocked)
        {
            _suppressMasterSelectionEvent = true;
            try { _entriesListBox.ItemsSource = Array.Empty<LoginSummary>(); }
            finally { _suppressMasterSelectionEvent = false; }

            _listEmptyHint.Text = string.IsNullOrEmpty(_controller.CliPath)
                ? I18n.S("请先配置 Bitwarden CLI 核心。", "Please configure the Bitwarden CLI core first.")
                : (_controller.AccountStatus == VaultStatus.SignedIn
                    ? I18n.S("解锁后即可浏览和搜索条目。", "Unlock the vault to browse and search logins.")
                    : I18n.S("登录账号后即可同步保管库。", "Connect your account to sync the vault."));
            _listEmptyHint.IsVisible = true;
            return;
        }

        string targetId = selectId ?? (_entriesListBox.SelectedItem as LoginSummary)?.Id ?? string.Empty;
        string query = (_vaultSearchBox.Text ?? string.Empty).Trim();
        string[] words = string.IsNullOrEmpty(query)
            ? Array.Empty<string>()
            : query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        var filtered = _controller.Entries
            .Where(e => words.All(w =>
                e.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
                e.Username.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
                e.PrimaryWebsiteHost.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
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
                int idx = !string.IsNullOrEmpty(targetId) ? filtered.FindIndex(x => x.Id == targetId) : 0;
                _entriesListBox.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }
        finally
        {
            _suppressMasterSelectionEvent = false;
        }

        string? currentSelectedId = (_entriesListBox.SelectedItem as LoginSummary)?.Id;
        if (currentSelectedId == null)
        {
            if (_inspectedDetails != null)
            {
                _inspectedDetails = null;
                RenderInspectorPane();
            }
        }
        else if (!string.Equals(_inspectedDetails?.Id, currentSelectedId, StringComparison.Ordinal))
        {
            _ = LoadSelectedEntryIntoInspectorAsync();
        }
    }
}
