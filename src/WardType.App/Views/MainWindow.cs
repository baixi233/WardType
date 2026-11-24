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
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Core.Security;
using WardType.Core.Vault;

namespace WardType.App.Views;

/// <summary>
/// Primary desktop shell featuring a navigation rail and three workspaces:
/// 1. Master-Detail Vault Browser (instant search, live 30s TOTP indicator, direct Drag-to-Detect rule binding)
/// 2. Official Bitwarden CLI Core Manager (GitHub release feed, HTTPS mirror routing, SHA-256 &amp; Authenticode check)
/// 3. Preferences &amp; Security (interactive hotkey recorder, Quick PIN / Windows Hello enrollment, Auto-Type tuning)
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
    private readonly Button _navCoreBtn;
    private readonly Button _navSettingsBtn;
    private readonly TextBlock _railHotkeyLabel;
    private int _activePageIndex; // 0=Vault, 1=Core, 2=Settings

    // Pages
    private readonly Grid _vaultPage;
    private readonly ScrollViewer _corePage;
    private readonly ScrollViewer _settingsPage;
    private readonly TextBlock _footerStatusText;

    // Vault Master-Detail Controls
    private readonly TextBox _vaultSearchBox;
    private readonly Button _newEntryBtn;
    private readonly Button _syncVaultBtn;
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
            out _navCoreBtn,
            out _navSettingsBtn,
            out _railHotkeyLabel);

        // Build 3 Main Pages
        _vaultSearchBox = new TextBox
        {
            Watermark = "搜索名称、用户名或域名…",
            Height = 36,
            CornerRadius = new CornerRadius(8),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        _newEntryBtn = UiControls.ActionButton("新建", UiIcons.Plus, primary: true, padding: new Thickness(12, 6));
        _syncVaultBtn = UiControls.ActionButton("同步", UiIcons.Refresh, padding: new Thickness(12, 6));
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
            Text = "就绪",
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
            _footerStatusText.Text = "未检测到可填充的外部目标窗口（请先激活要输入的软件窗口再按快捷键）。";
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
        out Button navCore,
        out Button navSettings,
        out TextBlock hotkeyLabel)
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
        vaultTitle = new TextBlock { Text = "未解锁", FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = UiPalette.RailTextPrimary };
        vaultSub = new TextBlock { Text = "正在检查状态…", FontSize = 11, Foreground = UiPalette.RailTextMuted, TextTrimming = TextTrimming.CharacterEllipsis };
        vaultActionLabel = new TextBlock
        {
            Text = "连接账号",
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

        navVault = CreateRailNavButton("保管库", UiIcons.Vault, () => SwitchPage(0));
        navCore = CreateRailNavButton("核心管理", UiIcons.Cpu, () => SwitchPage(1));
        navSettings = CreateRailNavButton("偏好设置", UiIcons.Settings, () => SwitchPage(2));

        hotkeyLabel = new TextBlock
        {
            Text = _controller.Preferences.HotkeyLabel,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = UiPalette.RailTextPrimary
        };

        var changeHkBtn = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 2),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new TextBlock { Text = "修改快捷键 →", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#60A5FA")) }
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
                    new TextBlock { Text = "全局快捷填充", FontSize = 11, Foreground = UiPalette.RailTextMuted },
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

    private static Button CreateRailNavButton(string text, string iconData, Action onClick)
    {
        var icon = UiIcons.Create(iconData, 16, Brushes.White);
        var label = new TextBlock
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
                Children = { icon, label }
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
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _newEntryBtn, _syncVaultBtn } };
        Grid.SetColumn(leftBtns, 2);
        toolbar.Children.Add(new TextBlock
        {
            Text = "登录条目",
            FontSize = 16,
            FontWeight = FontWeight.Bold,
            Foreground = UiPalette.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center
        });
        toolbar.Children.Add(leftBtns);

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
                    Text = string.IsNullOrEmpty(sub) ? "（无用户名）" : sub,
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
            badges.Children.Add(UiControls.Pill($"{item.DesktopRules.Count} 规则", UiPalette.EmeraldBg, UiPalette.EmeraldBorder, UiPalette.EmeraldText, 10.5));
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
                            Text = _controller.Entries.Count == 0 ? "保管库中还没有登录条目" : "在左侧选择一条记录查看详情或配置桌面规则",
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

        var editBtn = UiControls.ActionButton("编辑条目", UiIcons.Edit);
        editBtn.Click += async (_, _) => await OpenEntryEditorAsync(d);

        var trashBtn = UiControls.ActionButton("回收站", UiIcons.Trash, danger: true);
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
                    Text = !string.IsNullOrEmpty(summary?.PrimaryWebsiteHost) ? summary!.PrimaryWebsiteHost : "桌面与通用登录凭据",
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
        var copyUserBtn = UiControls.ActionButton("复制", UiIcons.Copy, padding: new Thickness(10, 5));
        copyUserBtn.IsEnabled = !string.IsNullOrEmpty(d.Username);
        copyUserBtn.Click += async (_, _) =>
        {
            if (Clipboard != null) await Clipboard.SetTextAsync(d.Username);
            _footerStatusText.Text = "已复制用户名。";
        };
        credRows.Children.Add(BuildFieldDisplayRow("用户名", string.IsNullOrEmpty(d.Username) ? "（未设置）" : d.Username, monospace: false, copyUserBtn));

        // Password row
        var pwdValueLabel = new TextBlock
        {
            Text = string.IsNullOrEmpty(d.Password) ? "（未设置）" : (_inspectorPasswordVisible ? d.Password : "••••••••••••••••"),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            FontSize = 14,
            Foreground = UiPalette.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var togglePwdBtn = UiControls.ActionButton(_inspectorPasswordVisible ? "隐藏" : "显示", UiIcons.Eye, padding: new Thickness(10, 5));
        togglePwdBtn.IsEnabled = !string.IsNullOrEmpty(d.Password);
        togglePwdBtn.Click += (_, _) =>
        {
            _inspectorPasswordVisible = !_inspectorPasswordVisible;
            pwdValueLabel.Text = _inspectorPasswordVisible ? d.Password : "••••••••••••••••";
            togglePwdBtn.Content = new TextBlock { Text = _inspectorPasswordVisible ? "隐藏" : "显示", Foreground = UiPalette.InkPrimary };
        };
        var copyPwdBtn = UiControls.ActionButton("安全复制", UiIcons.Copy, padding: new Thickness(10, 5));
        copyPwdBtn.IsEnabled = !string.IsNullOrEmpty(d.Password);
        copyPwdBtn.Click += async (_, _) =>
        {
            await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, d.Password, _controller.Preferences.ClipboardClearSeconds);
            _footerStatusText.Text = $"已复制密码（{_controller.Preferences.ClipboardClearSeconds} 秒后自动清空剪贴板）。";
        };
        credRows.Children.Add(BuildCustomFieldRow("密码", pwdValueLabel, togglePwdBtn, copyPwdBtn));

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

            var copyTotpBtn = UiControls.ActionButton("复制验证码", UiIcons.Copy, padding: new Thickness(10, 5));
            copyTotpBtn.Click += async (_, _) =>
            {
                if (TotpGenerator.TryCompute(d.Totp, DateTimeOffset.UtcNow, out var snap) && snap != null)
                {
                    await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, snap.Code, _controller.Preferences.ClipboardClearSeconds);
                    _footerStatusText.Text = "已复制动态验证码 (TOTP)。";
                }
            };

            var totpLeft = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                Children = { _liveTotpCodeText, _liveTotpProgressBar, _liveTotpCountdownText }
            };
            credRows.Children.Add(BuildCustomFieldRow("动态验证码 (2FA / TOTP)", totpLeft, copyTotpBtn));
            UpdateLiveTotpDisplay();
        }

        // 3. Desktop Auto-Type Rules Card (with direct Drag-to-Detect!)
        var dragQuickBtn = UiControls.ActionButton("按住拖到目标窗口", UiIcons.Crosshair, primary: true, padding: new Thickness(12, 6));
        dragQuickBtn.Cursor = new Cursor(StandardCursorType.Cross);
        WireDirectInspectorDragToDetect(dragQuickBtn, d.Id!);

        var manualRuleBtn = UiControls.ActionButton("手动添加…", UiIcons.Plus, padding: new Thickness(12, 6));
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
                    Text = "尚未配置桌面匹配规则。按住右上角「按住拖到目标窗口」拖向软件界面即可一键完成绑定，规则自动跨设备加密同步。",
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
                    badgesRow.Children.Add(UiControls.Pill("正则", UiPalette.PurpleBg, UiPalette.PurpleBorder, UiPalette.PurpleText, 11));

                var rmBtn = UiControls.ActionButton("移除", danger: true, padding: new Thickness(10, 4));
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
                                : $"{rule.CanonicalUri}   ·   专属序列：{rule.CustomSequence}",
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
                new TextBlock { Text = "桌面 Auto-Type 匹配规则", FontSize = 14.5, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new TextBlock
                {
                    Text = "在 Bitwarden 中设为「永不匹配」，不影响网页扩展填充",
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
            extraStack.Children.Add(UiControls.SectionLabel("关联网站 URI"));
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
            extraStack.Children.Add(UiControls.SectionLabel("安全备注"));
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
            _footerStatusText.Text = "正在捕获窗口：按住鼠标拖到目标桌面软件窗口上松开…";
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
                _footerStatusText.Text = $"瞄准窗口：{hit.Context.ExecutableName}  ·  {hit.Context.WindowTitle}（松开鼠标打开规则预览）";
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
            ? "安装或选择 Bitwarden 官方 CLI 核心"
            : (signedIn ? "保管库已安全锁定" : "连接你的 Bitwarden 账号");

        string subtitle = noCore
            ? "WardType 通过官方 Bitwarden CLI 完成端到端加密同步，支持加速镜像一键下载并校验数字签名。"
            : (signedIn
                ? $"解锁后可使用 {_controller.Preferences.HotkeyLabel} 在任意桌面软件中秒级搜索并自动输入账号密码。"
                : "支持 Bitwarden 官方云（US / EU）及自建 Vaultwarden 服务器。");

        var primaryCta = UiControls.ActionButton(
            noCore ? "前往核心管理" : (signedIn ? "立即解锁保管库" : "登录 Bitwarden 账号"),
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
            _liveTotpCodeText.Text = "通过 CLI 动态生成";
            _liveTotpCountdownText.Text = "";
        }
    }

    // =========================================================================
    // Page 2: Core Manager
    // =========================================================================
    private ScrollViewer BuildCoreManagerPage()
    {
        _coreActiveLabel = new TextBlock { FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary };
        _corePathLabel = new TextBlock { FontSize = 12, Foreground = UiPalette.InkMuted, TextTrimming = TextTrimming.CharacterEllipsis };

        var browseBtn = UiControls.ActionButton($"选择本地 {BitwardenCliVault.CliExecutableName}…");
        browseBtn.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择官方 Bitwarden CLI 可执行文件",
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
        _switchCoreBtn = UiControls.ActionButton("切换启用该版本");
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
                UiControls.SectionLabel("本机已下载管理的核心版本"),
                switchGrid
            }
        });
        Grid.SetColumn((Control)((Grid)((StackPanel)installedCard.Child!).Children[0]).Children[1], 1);

        // GitHub Download & Mirror Card
        _mirrorUrlBox = new TextBox
        {
            Text = _controller.Preferences.GitHubMirror,
            Watermark = "例如 https://proxy.example.com/ （留空则直连 GitHub，查询失败自动回退直连）",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        var saveMirrorBtn = UiControls.ActionButton("保存前缀");
        saveMirrorBtn.Click += (_, _) =>
        {
            try
            {
                string norm = CoreManager.NormalizeMirror(_mirrorUrlBox.Text);
                _controller.Preferences.GitHubMirror = norm;
                _controller.Preferences.Save();
                _mirrorUrlBox.Text = norm;
                _footerStatusText.Text = string.IsNullOrEmpty(norm) ? "已设为直连 GitHub。" : $"已保存加速前缀：{norm}";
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
        _fetchReleasesBtn = UiControls.ActionButton("获取版本列表", UiIcons.Refresh);
        _installReleaseBtn = UiControls.ActionButton("下载并启用", UiIcons.Bolt, primary: true);
        _coreProgressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, IsVisible = false };
        _cancelCoreTransferBtn = UiControls.ActionButton("取消", danger: true, padding: new Thickness(12, 5));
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
                new TextBlock { Text = "从 GitHub Releases 在线下载核心", FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new TextBlock
                {
                    Text = "安装前强制校验 ZIP 大小与 SHA-256 摘要；通过加速站获取元数据时，额外使用 Windows Authenticode 验证 Bitwarden Inc. 官方数字签名。",
                    FontSize = 12,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                },
                UiControls.SectionLabel("GitHub HTTPS 加速前缀（可选）"),
                mirrorGrid,
                UiControls.SectionLabel("可下载的官方 CLI 稳定版本"),
                releaseRow,
                progressRow
            }
        });

        return new ScrollViewer
        {
            Padding = new Thickness(28, 22),
            Content = new StackPanel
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
                            new TextBlock { Text = "Bitwarden 核心管理", FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                            new TextBlock { Text = "下载、校验与切换驱动保管库加密同步的官方 Bitwarden CLI。", FontSize = 13, Foreground = UiPalette.InkMuted }
                        }
                    },
                    installedCard,
                    downloadCard
                }
            }
        };
    }

    private void RefreshCoreLists()
    {
        _coreActiveLabel.Text = string.IsNullOrEmpty(_controller.CliPath)
            ? "尚未配置 Bitwarden CLI 核心"
            : (_controller.CoreVersion != null ? $"当前启用  ·  Bitwarden CLI v{_controller.CoreVersion}" : "当前启用  ·  Bitwarden CLI");
        _corePathLabel.Text = _controller.CliPath ?? "请在下方在线下载，或手动指定已安装的本地 bw 可执行文件。";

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
                string route = list.Count > 0 && list[0].FromMirror ? "加速通道" : "GitHub 直连";
                _footerStatusText.Text = $"{route}查询成功，共找到 {list.Count} 个稳定版本。";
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
                    ? "下载完成，正在执行 SHA-256 与发布者签名核验…"
                    : $"正在下载 Bitwarden CLI v{release.Version} · {pct}%";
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
    // Page 3: Settings, Hotkey Recorder & Quick Unlock
    // =========================================================================
    private ScrollViewer BuildSettingsPage()
    {
        // 1. Global Hotkey Recorder Card
        _recordHotkeyBtn = UiControls.ActionButton(_controller.Preferences.HotkeyLabel, UiIcons.Bolt);
        _recordHotkeyBtn.MinWidth = 220;
        _recordHotkeyBtn.Click += (_, _) =>
        {
            _recordingHotkey = !_recordingHotkey;
            if (_recordingHotkey)
            {
                _recordHotkeyBtn.Content = new TextBlock { Text = "请直接按下新组合键（Esc 取消）…", Foreground = UiPalette.Accent, FontWeight = FontWeight.SemiBold };
                _hotkeyFeedbackText.Text = "支持 Ctrl / Alt / Shift / Win 搭配任意字母、数字、空格或功能键。";
            }
            else
            {
                RefreshSettingsControls();
            }
        };

        var resetHotkeyBtn = UiControls.ActionButton("恢复默认 (Ctrl + Alt + Space)");
        resetHotkeyBtn.Click += (_, _) =>
        {
            _recordingHotkey = false;
            bool ok = _controller.TryChangeGlobalHotkey(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20);
            _hotkeyFeedbackText.Text = ok ? "已恢复默认全局快捷键。" : "Ctrl + Alt + Space 当前被其他软件占用。";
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
                new TextBlock { Text = "全局快捷填充热键", FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _recordHotkeyBtn, resetHotkeyBtn } },
                _hotkeyFeedbackText
            }
        });

        // 2. Quick Unlock & Security Card
        _pinStatusLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary };
        var setPinBtn = UiControls.ActionButton("设置 / 修改快捷 PIN", UiIcons.Key);
        setPinBtn.Click += async (_, _) =>
        {
            if (!_controller.IsUnlocked)
            {
                _footerStatusText.Text = "请先解锁保管库，再设置本地快捷 PIN。";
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

        _clearPinBtn = UiControls.ActionButton("清除 PIN", danger: true);
        _clearPinBtn.Click += (_, _) =>
        {
            _controller.QuickUnlock.ClearPin();
            _footerStatusText.Text = "已清除本地快捷 PIN。";
            RefreshSettingsControls();
        };

        _helloStatusLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary };
        _toggleHelloBtn = UiControls.ActionButton("开启 Windows Hello");
        _toggleHelloBtn.IsVisible = _controller.Platform.BiometricConsent.IsSupported;
        _toggleHelloBtn.Click += async (_, _) =>
        {
            if (_controller.QuickUnlock.HasBiometricConfigured)
            {
                _controller.QuickUnlock.ClearBiometric();
                _footerStatusText.Text = "已关闭 Windows Hello 快捷解锁。";
            }
            else
            {
                if (!_controller.IsUnlocked)
                {
                    _footerStatusText.Text = "请先解锁保管库，再开启 Windows Hello 快捷解锁。";
                    return;
                }
                await _controller.EnrollBiometricAsync();
            }
            RefreshSettingsControls();
        };

        _autoLockCombo = new ComboBox { Width = 240, Height = 35 };
        _autoLockCombo.Items.Add("1 分钟闲置后锁定");
        _autoLockCombo.Items.Add("5 分钟闲置后锁定");
        _autoLockCombo.Items.Add("15 分钟闲置后锁定（推荐）");
        _autoLockCombo.Items.Add("30 分钟闲置后锁定");
        _autoLockCombo.Items.Add("60 分钟闲置后锁定");
        _autoLockCombo.Items.Add("仅在系统锁屏或睡眠时锁定");

        _clipboardTtlInput = new NumericUpDown { Minimum = 5, Maximum = 300, Increment = 5, Width = 150, FormatString = "0" };

        _savedCredStatusLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary };
        var editCredFormBtn = UiControls.ActionButton("配置 / 更新账号凭据…", UiIcons.Key);
        editCredFormBtn.Click += async (_, _) => await OpenAccountLoginFormAsync();
        _clearSavedCredBtn = UiControls.ActionButton("清除本机凭据", danger: true);
        _clearSavedCredBtn.Click += (_, _) =>
        {
            _controller.SavedCredentials.Clear();
            _footerStatusText.Text = "已清除本机加密保存的登录凭据。";
            RefreshSettingsControls();
        };

        var lockGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,16,*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel("自动锁定策略"), _autoLockCombo } },
                new StackPanel { Children = { UiControls.SectionLabel("剪贴板密码自动清空（秒）"), _clipboardTtlInput } }
            }
        };
        Grid.SetColumn((Control)lockGrid.Children[1], 2);

        var securityCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "账号凭据、快捷解锁与安全防护", FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _savedCredStatusLabel, editCredFormBtn, _clearSavedCredBtn } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _pinStatusLabel, setPinBtn, _clearPinBtn } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _helloStatusLabel, _toggleHelloBtn } },
                lockGrid
            }
        });

        // 3. Auto-Type & Server Card
        _tabDelayInput = new NumericUpDown { Minimum = 50, Maximum = 3000, Increment = 20, Width = 150, FormatString = "0" };
        _charIntervalInput = new NumericUpDown { Minimum = 0, Maximum = 50, Increment = 1, Width = 150, FormatString = "0" };
        _autoSubmitCheck = new CheckBox { Content = "默认在填充密码后自动发送 Enter 键提交登录" };
        _serverUrlBox = new TextBox { Watermark = "https://vault.bitwarden.com", Height = 36, CornerRadius = new CornerRadius(8) };

        var savePrefsBtn = UiControls.ActionButton("保存全部偏好设置", UiIcons.Vault, primary: true);
        savePrefsBtn.Click += async (_, _) => await SaveSettingsPageAsync();

        _logoutAccountBtn = UiControls.ActionButton("退出当前 Bitwarden 账号", danger: true);
        _logoutAccountBtn.Click += async (_, _) => await _controller.LogoutAsync();

        var timingGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,16,*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel("Tab 切换输入框后等待（毫秒）"), _tabDelayInput } },
                new StackPanel { Children = { UiControls.SectionLabel("单字符输入间隔（毫秒，防丢字）"), _charIntervalInput } }
            }
        };
        Grid.SetColumn((Control)timingGrid.Children[1], 2);

        var behaviorCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Auto-Type 行为与服务器", FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                timingGrid,
                _autoSubmitCheck,
                new StackPanel
                {
                    Children =
                    {
                        UiControls.SectionLabel("Bitwarden 服务器地址（官方云 US / EU 或自建 Vaultwarden HTTPS 地址）"),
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

        return new ScrollViewer
        {
            Padding = new Thickness(28, 22),
            Content = new StackPanel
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
                            new TextBlock { Text = "偏好设置", FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                            new TextBlock { Text = "自定义全局快捷键、Windows Hello / PIN 快捷解锁、输入节奏及服务器地址。", FontSize = 13, Foreground = UiPalette.InkMuted }
                        }
                    },
                    hotkeyCard,
                    securityCard,
                    behaviorCard
                }
            }
        };
    }

    private void RefreshSettingsControls()
    {
        var p = _controller.Preferences;
        _recordHotkeyBtn.Content = new TextBlock
        {
            Text = _controller.HotkeyAvailable ? $"当前热键：{p.HotkeyLabel}（点击更换）" : $"{p.HotkeyLabel}（被占用，点击更换）",
            Foreground = _controller.HotkeyAvailable ? UiPalette.InkPrimary : UiPalette.DangerText,
            FontWeight = FontWeight.SemiBold
        };

        bool hasSavedCreds = _controller.SavedCredentials.HasSavedCredentials;
        var loadedCred = hasSavedCreds ? _controller.SavedCredentials.TryLoad() : null;
        _savedCredStatusLabel.Text = loadedCred != null
            ? $"本机加密凭据：已保存（{loadedCred.DisplayIdentity}）"
            : "本机加密凭据：未保存";
        _clearSavedCredBtn.IsVisible = hasSavedCreds;

        bool hasPin = _controller.QuickUnlock.HasPinConfigured;
        _pinStatusLabel.Text = hasPin ? "快捷 PIN：已启用" : "快捷 PIN：未设置";
        _clearPinBtn.IsVisible = hasPin;

        bool hasBio = _controller.QuickUnlock.HasBiometricConfigured;
        _helloStatusLabel.Text = hasBio ? "Windows Hello：已开启" : "Windows Hello：未开启";
        _toggleHelloBtn.Content = new TextBlock
        {
            Text = hasBio ? "关闭 Windows Hello" : "开启 Windows Hello",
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
            _footerStatusText.Text = "请输入有效的 HTTPS 服务器地址，例如 https://vault.bitwarden.com 。";
            return;
        }

        var p = _controller.Preferences;
        bool serverChanged = !string.Equals(p.Server, serverCandidate, StringComparison.OrdinalIgnoreCase);

        if (serverChanged && _controller.AccountStatus == VaultStatus.SignedIn)
        {
            _footerStatusText.Text = "请先点击左下角「退出当前 Bitwarden 账号」，再切换服务器地址。";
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

        _footerStatusText.Text = "偏好设置已保存并立即生效。";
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
            _hotkeyFeedbackText.Text = "已取消修改快捷键。";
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
            _hotkeyFeedbackText.Text = "请至少按住一个修饰键（Ctrl / Alt / Shift / Win）并搭配普通按键。";
            return;
        }

        _recordingHotkey = false;
        string attemptedLabel = Preferences.FormatHotkey(mods, vk);
        bool registered = _controller.TryChangeGlobalHotkey(mods, vk);
        if (registered)
        {
            _hotkeyFeedbackText.Text = $"已成功切换全局快捷键为 {attemptedLabel}。";
        }
        else
        {
            _hotkeyFeedbackText.Text = $"组合键 {attemptedLabel} 已被其他程序占用，已自动保留原快捷键 {_controller.Preferences.HotkeyLabel}。";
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
            _controller.LockVault("已手动锁定保管库。", Clipboard);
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
            _footerStatusText.Text = "请先下载或选择官方 Bitwarden CLI 核心，再填写连接凭据。";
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

        _railVaultTitle.Text = unlocked ? "保管库已解锁" : (noCore ? "未配置核心" : (signedIn ? "保管库已锁定" : "尚未登录账号"));
        _railVaultSub.Text = unlocked
            ? $"{_controller.Entries.Count} 条登录记录"
            : (noCore ? "需要下载 bw.exe" : (signedIn ? "点击下方按钮解锁" : "连接官方或自建服务"));

        _railVaultActionLabel.Text = unlocked ? "锁定保管库" : (noCore ? "配置核心" : (signedIn ? "解锁保管库" : "连接账号"));
        _railVaultActionBtn.IsEnabled = !_controller.IsBusy;

        _railHotkeyLabel.Text = _controller.HotkeyAvailable
            ? _controller.Preferences.HotkeyLabel
            : $"{_controller.Preferences.HotkeyLabel} (冲突)";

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
                ? "请先配置 Bitwarden CLI 核心。"
                : (_controller.AccountStatus == VaultStatus.SignedIn ? "解锁后即可浏览和搜索条目。" : "登录账号后即可同步保管库。");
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
                ? "还没有登录记录，点击右上角「新建」或「同步」。"
                : "没有符合搜索关键词的条目。";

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
