using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Security;

namespace WardType.App.Views;

/// <summary>
/// Native GUI Account Connection Dialog supporting both single-account login and adding parallel vaults:
/// - Optional vault alias &amp; badge color for clear multi-vault identification.
/// - Official Cloud (US / EU) and self-hosted Vaultwarden HTTPS URLs.
/// - Personal API Key (client_id + client_secret + master password) or Email + Master Password (+ optional TOTP).
/// - Encrypted local identity persistence via <see cref="SavedCredentialStore"/> (DPAPI + AES-256-GCM).
/// </summary>
public sealed class AccountLoginDialog : Window
{
    private readonly AppController _controller;
    private readonly string? _targetAccountId;
    private readonly bool _createNewAccount;

    private readonly TextBox _labelBox;
    private readonly ComboBox _colorCombo;
    private readonly TextBox _serverBox;
    private readonly RadioButton _apiKeyModeRadio;
    private readonly RadioButton _passwordModeRadio;

    private readonly StackPanel _apiKeyFieldsPanel;
    private readonly TextBox _clientIdBox;
    private readonly TextBox _clientSecretBox;

    private readonly StackPanel _emailFieldsPanel;
    private readonly StackPanel _totpFieldsPanel;
    private readonly TextBox _emailBox;
    private readonly TextBox _totpCodeBox;

    private readonly TextBox _masterPasswordBox;
    private readonly CheckBox _saveEncryptedCheck;
    private readonly TextBlock _errorText;
    private readonly Button _connectBtn;
    private readonly Button _terminalFallbackBtn;

    private sealed record ColorChoice(string Code, string Label);

    public bool ConnectedSuccessfully { get; private set; }
    public string? ConnectedAccountId { get; private set; }

    public AccountLoginDialog(AppController controller, string? targetAccountId = null, bool createNewAccount = false)
    {
        _controller = controller;
        _createNewAccount = createNewAccount;

        AccountSession? existingSession = createNewAccount
            ? null
            : controller.ResolveAccountOrPrimary(targetAccountId);
        if (existingSession == null)
            _createNewAccount = true;
        _targetAccountId = existingSession?.Id;

        var saved = existingSession?.SavedCredentials.TryLoad();

        Title = createNewAccount
            ? I18n.S("添加并行 Bitwarden 账号", "Add Parallel Bitwarden Account")
            : I18n.S("连接 Bitwarden 账号", "Connect Bitwarden Account");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CanvasBg;

        _labelBox = new TextBox
        {
            Text = existingSession?.Profile.Label ?? string.Empty,
            Watermark = I18n.S("选填，如：个人云库 / 公司自建库", "Optional, e.g. Personal / Work Vault"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _labelBox.Classes.Add("clearButton");

        string initialColor = createNewAccount
            ? AccountProfile.PickNextBadgeColor(controller.Preferences.Accounts)
            : (existingSession?.BadgeColor ?? "Blue");

        _colorCombo = new ComboBox { Height = 36, HorizontalAlignment = HorizontalAlignment.Stretch };
        var colorChoices = BuildColorChoices();
        _colorCombo.ItemsSource = colorChoices;
        _colorCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(ColorChoice.Label));
        int colorIdx = colorChoices.FindIndex(c => string.Equals(c.Code, initialColor, StringComparison.OrdinalIgnoreCase));
        _colorCombo.SelectedIndex = colorIdx >= 0 ? colorIdx : 0;

        var identityGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,10,130"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("保管库别名（多库同屏标识）", "Vault Alias (Multi-Vault Badge)")), _labelBox } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("徽标颜色", "Badge Color")), _colorCombo } }
            }
        };
        Grid.SetColumn((Control)identityGrid.Children[1], 2);

        _serverBox = new TextBox
        {
            Text = saved?.Server ?? existingSession?.Server ?? "https://vault.bitwarden.com",
            Watermark = "https://vault.bitwarden.com",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _serverBox.Classes.Add("clearButton");

        var usBtn = UiControls.ActionButton(I18n.S("官方美国云 (US)", "Official US"), padding: new Thickness(10, 4));
        var euBtn = UiControls.ActionButton(I18n.S("官方欧洲云 (EU)", "Official EU"), padding: new Thickness(10, 4));
        var selfBtn = UiControls.ActionButton(I18n.S("自建 Vaultwarden", "Self-Hosted"), padding: new Thickness(10, 4));

        bool startInApiKey = saved == null || saved.Mode == AccountLoginMode.ApiKey;
        _apiKeyModeRadio = new RadioButton
        {
            Content = I18n.S("API Key + 主密码（官方云推荐，免邮件设备验证）", "API Key + Master Password (Recommended for Cloud)"),
            IsChecked = startInApiKey,
            GroupName = "LoginMode"
        };
        _passwordModeRadio = new RadioButton
        {
            Content = I18n.S("邮箱 + 主密码（适合自建 Vaultwarden）", "Email + Master Password (Self-Hosted / 2FA)"),
            IsChecked = !startInApiKey,
            GroupName = "LoginMode"
        };

        _clientIdBox = new TextBox
        {
            Text = saved?.ClientId ?? string.Empty,
            Watermark = I18n.S("例如：user.xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx", "e.g. user.xxxxxxxx-xxxx-..."),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _clientIdBox.Classes.Add("clearButton");
        _clientSecretBox = UiControls.PasswordBox(
            I18n.S("粘贴 Personal API Key 的 client_secret", "Paste Personal API Key client_secret"),
            height: 36,
            initialText: saved?.ClientSecret);

        var apiKeyGuide = new Border
        {
            Background = UiPalette.AccentSoftBg,
            BorderBrush = UiPalette.AccentSoftBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            Child = new TextBlock
            {
                Text = I18n.S(
                    "获取位置：登录网页保管库 → 设置 (Settings) → 安全 (Security) → 密钥 (Keys) → 查看 API Key。",
                    "Where to find: Web Vault → Settings → Security → Keys → View API Key."),
                FontSize = 11.5,
                Foreground = UiPalette.Accent,
                TextWrapping = TextWrapping.Wrap
            }
        };

        _apiKeyFieldsPanel = new StackPanel
        {
            Spacing = 10,
            IsVisible = startInApiKey,
            Children =
            {
                apiKeyGuide,
                new StackPanel { Children = { UiControls.SectionLabel("Client ID *"), _clientIdBox } },
                new StackPanel { Children = { UiControls.SectionLabel("Client Secret *"), _clientSecretBox } }
            }
        };

        _emailBox = new TextBox
        {
            Text = saved?.Email ?? string.Empty,
            Watermark = "name@example.com",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _totpCodeBox = UiControls.DisableImeAndBlockNonAscii(new TextBox
        {
            Watermark = I18n.S("选填：若开启了两步验证 (2FA)，输入当前 6 位验证码", "Optional: 6-digit TOTP code if 2FA is enabled"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        });

        _emailFieldsPanel = new StackPanel
        {
            Spacing = 10,
            IsVisible = !startInApiKey,
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("账号邮箱 *", "Email Address *")), _emailBox } }
            }
        };

        _totpFieldsPanel = new StackPanel
        {
            Spacing = 10,
            IsVisible = !startInApiKey,
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("两步验证码 (TOTP，未开启请留空)", "2FA TOTP Code (Optional)")), _totpCodeBox } }
            }
        };

        _masterPasswordBox = UiControls.PasswordBox(
            I18n.S("输入 Bitwarden 主密码（用于本地解密保管库）", "Enter Bitwarden Master Password"),
            height: 36);

        _saveEncryptedCheck = new CheckBox
        {
            Content = new TextBlock
            {
                Text = I18n.S(
                    "加密保存服务器和账号信息（API Key 登录时也保存 Client Secret）。解锁仍需主密码或快捷 PIN。",
                    "Save encrypted server and account details (including the Client Secret for API Key sign-in). Unlocking requires the Master Password or Quick PIN.",
                    "加密儲存伺服器和帳號資訊（使用 API Key 登入時也會儲存 Client Secret）。解鎖仍需主密碼或快捷 PIN。",
                    "サーバーとアカウント情報を暗号化して保存します（API キーでのログイン時は Client Secret も保存）。ロック解除にはマスターパスワードまたはクイック PIN が必要です。"),
                TextWrapping = TextWrapping.Wrap
            },
            IsChecked = true,
            FontSize = 12
        };

        _errorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        _terminalFallbackBtn = UiControls.ActionButton(I18n.S("命令行交互登录…", "CLI Terminal Login…"), padding: new Thickness(10, 6));
        ToolTip.SetTip(_terminalFallbackBtn, I18n.S(
            "遇到硬件密钥或特殊两步验证时，可打开官方 CLI 交互终端登录",
            "Fallback interactive terminal login for hardware keys or custom SSO"));
        _terminalFallbackBtn.Click += async (_, _) =>
        {
            string server = (_serverBox.Text ?? string.Empty).Trim().TrimEnd('/');
            if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                server = "https://vault.bitwarden.com";

            string chosenColor = (_colorCombo.SelectedItem as ColorChoice)?.Code ?? "Blue";
            string chosenLabel = (_labelBox.Text ?? string.Empty).Trim();

            AccountSession target;
            bool createdNow = false;
            if (_createNewAccount || _controller.ResolveAccountOrPrimary(_targetAccountId) == null)
            {
                target = _controller.AddAccountProfile(chosenLabel, server, chosenColor);
                createdNow = true;
            }
            else
            {
                target = _controller.ResolveAccountOrPrimary(_targetAccountId)!;
                _controller.UpdateAccountProfile(target.Id, chosenLabel, chosenColor, server);
            }

            Hide();
            await _controller.InteractiveTerminalSignInAsync(target.Id);
            bool signedIn = target.Status == VaultStatus.SignedIn;
            if (!signedIn && createdNow)
            {
                await _controller.RemoveAccountAsync(target.Id);
            }
            ConnectedSuccessfully = signedIn;
            ConnectedAccountId = signedIn ? target.Id : null;
            Close(signedIn);
        };

        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        cancelBtn.Click += (_, _) => Close(false);

        _connectBtn = UiControls.ActionButton(I18n.S("连接并解锁", "Connect & Unlock"), UiIcons.Unlock, primary: true);
        _connectBtn.Click += async (_, _) => await SubmitConnectAsync();

        void ApplyAuthMode(bool apiKeyMode)
        {
            _apiKeyModeRadio.IsChecked = apiKeyMode;
            _passwordModeRadio.IsChecked = !apiKeyMode;
            _apiKeyFieldsPanel.IsVisible = apiKeyMode;
            _emailFieldsPanel.IsVisible = !apiKeyMode;
            _totpFieldsPanel.IsVisible = !apiKeyMode;
            _errorText.IsVisible = false;
        }

        usBtn.Click += (_, _) =>
        {
            _serverBox.Text = "https://vault.bitwarden.com";
            if (string.IsNullOrWhiteSpace(_emailBox.Text))
                ApplyAuthMode(apiKeyMode: true);
        };
        euBtn.Click += (_, _) =>
        {
            _serverBox.Text = "https://vault.bitwarden.eu";
            if (string.IsNullOrWhiteSpace(_emailBox.Text))
                ApplyAuthMode(apiKeyMode: true);
        };
        selfBtn.Click += (_, _) =>
        {
            if (_serverBox.Text?.Contains("bitwarden.", StringComparison.OrdinalIgnoreCase) == true)
                _serverBox.Text = "https://";
            ApplyAuthMode(apiKeyMode: false);
            _serverBox.Focus();
            _serverBox.CaretIndex = (_serverBox.Text ?? string.Empty).Length;
        };

        _apiKeyModeRadio.IsCheckedChanged += (_, _) =>
        {
            if (_apiKeyModeRadio.IsChecked == true)
                ApplyAuthMode(apiKeyMode: true);
        };
        _passwordModeRadio.IsCheckedChanged += (_, _) =>
        {
            if (_passwordModeRadio.IsChecked == true)
                ApplyAuthMode(apiKeyMode: false);
        };

        var footerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,8,Auto")
        };
        Grid.SetColumn(_terminalFallbackBtn, 0);
        Grid.SetColumn(cancelBtn, 2);
        Grid.SetColumn(_connectBtn, 4);
        footerGrid.Children.Add(_terminalFallbackBtn);
        footerGrid.Children.Add(cancelBtn);
        footerGrid.Children.Add(_connectBtn);

        var formCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                identityGrid,
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        UiControls.SectionLabel(I18n.S("服务器地址 (HTTPS)", "Server URL (HTTPS)")),
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { usBtn, euBtn, selfBtn } },
                        _serverBox
                    }
                },
                new StackPanel
                {
                    Spacing = 5,
                    Children =
                    {
                        UiControls.SectionLabel(I18n.S("认证方式", "Authentication Method")),
                        _apiKeyModeRadio,
                        _passwordModeRadio
                    }
                },
                _apiKeyFieldsPanel,
                _emailFieldsPanel,
                new StackPanel
                {
                    Children =
                    {
                        UiControls.SectionLabel(I18n.S("主密码 (Master Password) *", "Master Password *")),
                        _masterPasswordBox
                    }
                },
                _totpFieldsPanel,
                _saveEncryptedCheck,
                _errorText
            }
        });

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            createNewAccount
                ? I18n.S("添加并行 Bitwarden / Vaultwarden 账号", "Add Parallel Bitwarden / Vaultwarden Account")
                : I18n.S("连接 Bitwarden / Vaultwarden 账号", "Connect Bitwarden / Vaultwarden"),
            I18n.S(
                "在后台通过本地官方 CLI 静默认证并直接解锁保管库，全程无需打开命令行窗口。",
                "Authenticates and unlocks silently via the official local CLI without opening a terminal window."),
            body: formCard,
            footer: footerGrid,
            onClose: () => Close(false));

        _masterPasswordBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SubmitConnectAsync();
            }
        };
        _totpCodeBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SubmitConnectAsync();
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _connectBtn.IsEnabled)
            {
                e.Handled = true;
                Close(false);
            }
        };
    }

    private static List<ColorChoice> BuildColorChoices() => new()
    {
        new("Blue", I18n.S("蓝色 (Blue)", "Blue")),
        new("Green", I18n.S("绿色 (Green)", "Green")),
        new("Purple", I18n.S("紫色 (Purple)", "Purple")),
        new("Amber", I18n.S("琥珀 (Amber)", "Amber")),
        new("Cyan", I18n.S("青色 (Cyan)", "Cyan")),
        new("Orange", I18n.S("橙色 (Orange)", "Orange"))
    };

    private async Task SubmitConnectAsync()
    {
        string server = (_serverBox.Text ?? string.Empty).Trim().TrimEnd('/');
        if (!Uri.TryCreate(server, UriKind.Absolute, out var serverUri) ||
            serverUri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(serverUri.UserInfo) ||
            !string.IsNullOrEmpty(serverUri.Query) ||
            !string.IsNullOrEmpty(serverUri.Fragment))
        {
            ShowError(I18n.S(
                "请输入有效的 HTTPS 服务器地址，例如 https://vault.bitwarden.com 。",
                "Please enter a valid HTTPS server URL, e.g. https://vault.bitwarden.com."));
            return;
        }

        bool isApiKey = _apiKeyModeRadio.IsChecked == true;
        string clientId = (_clientIdBox.Text ?? string.Empty).Trim();
        string clientSecret = (_clientSecretBox.Text ?? string.Empty).Trim();
        string email = (_emailBox.Text ?? string.Empty).Trim();
        string totpCode = (_totpCodeBox.Text ?? string.Empty).Trim();
        string masterPassword = _masterPasswordBox.Text ?? string.Empty;
        string chosenLabel = (_labelBox.Text ?? string.Empty).Trim();
        string chosenColor = (_colorCombo.SelectedItem as ColorChoice)?.Code ?? "Blue";

        if (isApiKey)
        {
            if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
            {
                ShowError(I18n.S("请完整填写 Client ID 和 Client Secret。", "Please enter both Client ID and Client Secret."));
                return;
            }
        }
        else
        {
            if (string.IsNullOrEmpty(email))
            {
                ShowError(I18n.S("请输入 Bitwarden 账号邮箱。", "Please enter your Bitwarden email address."));
                return;
            }
        }

        if (string.IsNullOrEmpty(masterPassword))
        {
            ShowError(I18n.S("请输入 Bitwarden 主密码。", "Please enter your Bitwarden Master Password."));
            return;
        }

        SetBusyState(true);
        _errorText.IsVisible = false;
        string? latestMsg = null;
        void OnMsg(string m) => latestMsg = m;
        _controller.StatusMessageChanged += OnMsg;

        AccountSession? newlyCreated = null;
        try
        {
            AccountSession target;
            if (_createNewAccount || _controller.ResolveAccountOrPrimary(_targetAccountId) == null)
            {
                target = _controller.AddAccountProfile(chosenLabel, server, chosenColor);
                newlyCreated = target;
            }
            else
            {
                target = _controller.ResolveAccountOrPrimary(_targetAccountId)!;
                _controller.UpdateAccountProfile(target.Id, chosenLabel, chosenColor);
            }

            var creds = new SavedAccountCredentials
            {
                Mode = isApiKey ? AccountLoginMode.ApiKey : AccountLoginMode.Password,
                Server = server,
                ClientId = clientId,
                ClientSecret = clientSecret,
                Email = email,
                MasterPassword = masterPassword
            };

            bool ok = await _controller.ConnectAndUnlockWithFormAsync(
                target.Id,
                creds,
                string.IsNullOrEmpty(totpCode) ? null : totpCode,
                saveEncryptedLocally: _saveEncryptedCheck.IsChecked == true);

            if (ok && target.IsUnlocked)
            {
                ConnectedSuccessfully = true;
                ConnectedAccountId = target.Id;
                _masterPasswordBox.Text = string.Empty;
                _clientSecretBox.Text = string.Empty;
                Close(true);
                return;
            }

            if (newlyCreated != null && newlyCreated.Status != VaultStatus.SignedIn)
            {
                await _controller.RemoveAccountAsync(newlyCreated.Id);
                newlyCreated = null;
            }

            ShowError(latestMsg ?? I18n.S(
                "连接未能完成，请核对服务器地址、凭据与网络连接。",
                "Connection failed. Please verify your server URL, credentials, and network."));
        }
        finally
        {
            _controller.StatusMessageChanged -= OnMsg;
            SetBusyState(false);
        }
    }

    private void ShowError(string message)
    {
        _errorText.Text = message;
        _errorText.IsVisible = true;
    }

    private void SetBusyState(bool busy)
    {
        _connectBtn.IsEnabled = !busy;
        _terminalFallbackBtn.IsEnabled = !busy;
        _labelBox.IsEnabled = !busy;
        _colorCombo.IsEnabled = !busy;
        _serverBox.IsEnabled = !busy;
        _apiKeyModeRadio.IsEnabled = !busy;
        _passwordModeRadio.IsEnabled = !busy;
        _clientIdBox.IsEnabled = !busy;
        _clientSecretBox.IsEnabled = !busy;
        _emailBox.IsEnabled = !busy;
        _totpCodeBox.IsEnabled = !busy;
        _masterPasswordBox.IsEnabled = !busy;
        _saveEncryptedCheck.IsEnabled = !busy;
    }
}

/// <summary>
/// Compact dialog for editing an existing vault's display alias, badge color, and (when signed out) server URL.
/// </summary>
public sealed class AccountProfileEditDialog : Window
{
    private sealed record ColorChoice(string Code, string Label);

    public bool Saved { get; private set; }

    public AccountProfileEditDialog(AppController controller, AccountSession session)
    {
        Title = I18n.S("编辑保管库信息", "Edit Vault Profile");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CanvasBg;

        var labelBox = new TextBox
        {
            Text = session.Profile.Label,
            Watermark = I18n.S("如：个人云库 / 公司自建库", "e.g. Personal / Work Vault"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        labelBox.Classes.Add("clearButton");

        var colorChoices = new List<ColorChoice>
        {
            new("Blue", I18n.S("蓝色 (Blue)", "Blue")),
            new("Green", I18n.S("绿色 (Green)", "Green")),
            new("Purple", I18n.S("紫色 (Purple)", "Purple")),
            new("Amber", I18n.S("琥珀 (Amber)", "Amber")),
            new("Cyan", I18n.S("青色 (Cyan)", "Cyan")),
            new("Orange", I18n.S("橙色 (Orange)", "Orange"))
        };
        var colorCombo = new ComboBox
        {
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = colorChoices,
            DisplayMemberBinding = new Avalonia.Data.Binding(nameof(ColorChoice.Label))
        };
        int cIdx = colorChoices.FindIndex(c => string.Equals(c.Code, session.BadgeColor, StringComparison.OrdinalIgnoreCase));
        colorCombo.SelectedIndex = cIdx >= 0 ? cIdx : 0;

        bool signedIn = session.Status == VaultStatus.SignedIn;
        var serverBox = new TextBox
        {
            Text = session.Server,
            IsEnabled = !signedIn,
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };

        var errorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        cancelBtn.Click += (_, _) => Close(false);

        var saveBtn = UiControls.ActionButton(I18n.S("保存", "Save"), primary: true);
        void Submit()
        {
            string? nextServer = null;
            if (!signedIn)
            {
                string cand = (serverBox.Text ?? string.Empty).Trim().TrimEnd('/');
                if (!Uri.TryCreate(cand, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps ||
                    !string.IsNullOrEmpty(uri.UserInfo) ||
                    !string.IsNullOrEmpty(uri.Query) ||
                    !string.IsNullOrEmpty(uri.Fragment))
                {
                    errorText.Text = I18n.S("请输入有效的 HTTPS 服务器地址，例如 https://vault.bitwarden.com 。", "Please enter a valid HTTPS server URL, e.g. https://vault.bitwarden.com.");
                    errorText.IsVisible = true;
                    return;
                }
                nextServer = cand;
            }

            string color = (colorCombo.SelectedItem as ColorChoice)?.Code ?? "Blue";
            controller.UpdateAccountProfile(session.Id, labelBox.Text, color, nextServer);
            Saved = true;
            Close(true);
        }
        saveBtn.Click += (_, _) => Submit();

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, saveBtn }
        };

        var body = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("保管库别名", "Vault Alias")), labelBox } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("徽标颜色", "Badge Color")), colorCombo } },
                new StackPanel
                {
                    Children =
                    {
                        UiControls.SectionLabel(signedIn
                            ? I18n.S("服务器地址（如需修改请先退出该账号登录）", "Server URL (sign out of this account first to change)")
                            : I18n.S("服务器地址 (HTTPS)", "Server URL (HTTPS)")),
                        serverBox
                    }
                },
                errorText
            }
        });

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            I18n.S("编辑保管库信息", "Edit Vault Profile"),
            subtitle: null,
            body: body,
            footer: footer,
            onClose: () => Close(false));

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(false); e.Handled = true; }
            else if (e.Key == Key.Enter) { Submit(); e.Handled = true; }
        };
    }
}
