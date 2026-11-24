using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.Security;

namespace WardType.App.Views;

/// <summary>
/// Native GUI Account Connection Dialog replacing the raw console window:
/// - Supports Official Cloud (US / EU) and custom self-hosted Vaultwarden HTTPS URLs.
/// - Supports both Personal API Key (client_id + client_secret + master password, bypassing New Device Email blocks)
///   and standard Email + Master Password (+ optional 6-digit TOTP code).
/// - Optionally encrypts and saves credentials locally via <see cref="SavedCredentialStore"/> (DPAPI + AES-256-GCM)
///   for zero-prompt automatic connection and quick unlock across restarts.
/// </summary>
public sealed class AccountLoginDialog : Window
{
    private readonly AppController _controller;

    private readonly TextBox _serverBox;
    private readonly RadioButton _apiKeyModeRadio;
    private readonly RadioButton _passwordModeRadio;

    private readonly StackPanel _apiKeyFieldsPanel;
    private readonly TextBox _clientIdBox;
    private readonly TextBox _clientSecretBox;

    private readonly StackPanel _emailFieldsPanel;
    private readonly TextBox _emailBox;
    private readonly TextBox _totpCodeBox;

    private readonly TextBox _masterPasswordBox;
    private readonly CheckBox _saveEncryptedCheck;
    private readonly TextBlock _errorText;
    private readonly Button _connectBtn;
    private readonly Button _terminalFallbackBtn;
    private bool _revealSecrets;

    public bool ConnectedSuccessfully { get; private set; }

    public AccountLoginDialog(AppController controller)
    {
        _controller = controller;
        var saved = controller.SavedCredentials.TryLoad();

        Title = "连接 Bitwarden 账号";
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 540;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CanvasBg;

        // 1. Server URL + Presets
        _serverBox = new TextBox
        {
            Text = saved?.Server ?? controller.Preferences.Server,
            Watermark = "https://vault.bitwarden.com",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };

        var usBtn = UiControls.ActionButton("官方美国云 (US)", padding: new Thickness(10, 4));
        var euBtn = UiControls.ActionButton("官方欧洲云 (EU)", padding: new Thickness(10, 4));
        var selfBtn = UiControls.ActionButton("自建 Vaultwarden", padding: new Thickness(10, 4));
        usBtn.Click += (_, _) => _serverBox.Text = "https://vault.bitwarden.com";
        euBtn.Click += (_, _) => _serverBox.Text = "https://vault.bitwarden.eu";
        selfBtn.Click += (_, _) =>
        {
            if (_serverBox.Text?.Contains("bitwarden.", StringComparison.OrdinalIgnoreCase) == true)
                _serverBox.Text = "https://";
            _serverBox.Focus();
            _serverBox.CaretIndex = (_serverBox.Text ?? string.Empty).Length;
        };

        // 2. Login Mode Selector
        bool startInApiKey = saved == null || saved.Mode == AccountLoginMode.ApiKey;
        _apiKeyModeRadio = new RadioButton
        {
            Content = "API Key + 主密码（官方云推荐，免邮件设备验证）",
            IsChecked = startInApiKey,
            GroupName = "LoginMode"
        };
        _passwordModeRadio = new RadioButton
        {
            Content = "邮箱 + 主密码（适合自建 Vaultwarden）",
            IsChecked = !startInApiKey,
            GroupName = "LoginMode"
        };

        // API Key inputs
        _clientIdBox = new TextBox
        {
            Text = saved?.ClientId ?? string.Empty,
            Watermark = "例如：user.xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _clientSecretBox = new TextBox
        {
            Text = saved?.ClientSecret ?? string.Empty,
            PasswordChar = '●',
            Watermark = "粘贴 Personal API Key 的 client_secret",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };

        var apiKeyGuide = new Border
        {
            Background = UiPalette.AccentSoftBg,
            BorderBrush = UiPalette.AccentSoftBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            Child = new TextBlock
            {
                Text = "获取位置：登录网页保管库 → 设置 (Settings) → 安全 (Security) → 密钥 (Keys) → 查看 API Key。",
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

        // Email + Password (+ optional TOTP) inputs
        _emailBox = new TextBox
        {
            Text = saved?.Email ?? string.Empty,
            Watermark = "name@example.com",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _totpCodeBox = new TextBox
        {
            Watermark = "选填：若开启了两步验证 (2FA)，输入当前 6 位验证码",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };

        _emailFieldsPanel = new StackPanel
        {
            Spacing = 10,
            IsVisible = !startInApiKey,
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel("账号邮箱 *"), _emailBox } },
                new StackPanel { Children = { UiControls.SectionLabel("两步验证码 (TOTP，未开启请留空)"), _totpCodeBox } }
            }
        };

        // Shared Master Password input
        _masterPasswordBox = new TextBox
        {
            Text = saved?.MasterPassword ?? string.Empty,
            PasswordChar = '●',
            Watermark = "输入 Bitwarden 主密码（用于本地解密保管库）",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };

        var revealBtn = UiControls.ActionButton("显示", UiIcons.Eye, padding: new Thickness(10, 6));
        revealBtn.Click += (_, _) =>
        {
            _revealSecrets = !_revealSecrets;
            char mask = _revealSecrets ? '\0' : '●';
            _masterPasswordBox.PasswordChar = mask;
            _clientSecretBox.PasswordChar = mask;
        };

        var pwdGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(_masterPasswordBox, 0);
        Grid.SetColumn(revealBtn, 2);
        pwdGrid.Children.Add(_masterPasswordBox);
        pwdGrid.Children.Add(revealBtn);

        _saveEncryptedCheck = new CheckBox
        {
            Content = "加密保存凭据到本机（DPAPI + AES-256 绑定当前系统账户，后续免输密码一键连接解锁）",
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

        _terminalFallbackBtn = UiControls.ActionButton("命令行交互登录…", padding: new Thickness(10, 6));
        ToolTip.SetTip(_terminalFallbackBtn, "遇到硬件密钥或特殊两步验证时，可打开官方 CLI 交互终端登录");
        _terminalFallbackBtn.Click += async (_, _) =>
        {
            Hide();
            await _controller.InteractiveTerminalSignInAsync();
            Close(_controller.AccountStatus == WardType.Core.Models.VaultStatus.SignedIn);
        };

        var cancelBtn = UiControls.ActionButton("取消");
        cancelBtn.Click += (_, _) => Close(false);

        _connectBtn = UiControls.ActionButton("连接并解锁", UiIcons.Unlock, primary: true);
        _connectBtn.Click += async (_, _) => await SubmitConnectAsync();

        _apiKeyModeRadio.IsCheckedChanged += (_, _) =>
        {
            bool apiMode = _apiKeyModeRadio.IsChecked == true;
            _apiKeyFieldsPanel.IsVisible = apiMode;
            _emailFieldsPanel.IsVisible = !apiMode;
            _errorText.IsVisible = false;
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
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        UiControls.SectionLabel("服务器地址 (HTTPS)"),
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { usBtn, euBtn, selfBtn } },
                        _serverBox
                    }
                },
                new StackPanel
                {
                    Spacing = 5,
                    Children =
                    {
                        UiControls.SectionLabel("认证方式"),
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
                        UiControls.SectionLabel("主密码 (Master Password) *"),
                        pwdGrid
                    }
                },
                _saveEncryptedCheck,
                _errorText
            }
        });

        Content = new Border
        {
            Padding = new Thickness(22, 20),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = "连接 Bitwarden / Vaultwarden 账号",
                                FontSize = 18,
                                FontWeight = FontWeight.Bold,
                                Foreground = UiPalette.InkPrimary
                            },
                            new TextBlock
                            {
                                Text = "在后台通过本地官方 CLI 静默认证并直接解锁保管库，全程无需打开命令行窗口。",
                                FontSize = 12.5,
                                Foreground = UiPalette.InkMuted
                            }
                        }
                    },
                    formCard,
                    footerGrid
                }
            }
        };

        _masterPasswordBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SubmitConnectAsync();
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(false);
            }
        };
    }

    private async Task SubmitConnectAsync()
    {
        string server = (_serverBox.Text ?? string.Empty).Trim().TrimEnd('/');
        if (!Uri.TryCreate(server, UriKind.Absolute, out var serverUri) ||
            serverUri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(serverUri.UserInfo) ||
            !string.IsNullOrEmpty(serverUri.Query) ||
            !string.IsNullOrEmpty(serverUri.Fragment))
        {
            ShowError("请输入有效的 HTTPS 服务器地址，例如 https://vault.bitwarden.com 。");
            return;
        }

        bool isApiKey = _apiKeyModeRadio.IsChecked == true;
        string clientId = (_clientIdBox.Text ?? string.Empty).Trim();
        string clientSecret = (_clientSecretBox.Text ?? string.Empty).Trim();
        string email = (_emailBox.Text ?? string.Empty).Trim();
        string totpCode = (_totpCodeBox.Text ?? string.Empty).Trim();
        string masterPassword = _masterPasswordBox.Text ?? string.Empty;

        if (isApiKey)
        {
            if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
            {
                ShowError("请完整填写 Client ID 和 Client Secret。");
                return;
            }
        }
        else
        {
            if (string.IsNullOrEmpty(email))
            {
                ShowError("请输入 Bitwarden 账号邮箱。");
                return;
            }
        }

        if (string.IsNullOrEmpty(masterPassword))
        {
            ShowError("请输入 Bitwarden 主密码。");
            return;
        }

        SetBusyState(true);
        _errorText.IsVisible = false;
        string? latestMsg = null;
        void OnMsg(string m) => latestMsg = m;
        _controller.StatusMessageChanged += OnMsg;

        try
        {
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
                creds,
                string.IsNullOrEmpty(totpCode) ? null : totpCode,
                saveEncryptedLocally: _saveEncryptedCheck.IsChecked == true);

            if (ok && _controller.IsUnlocked)
            {
                ConnectedSuccessfully = true;
                _masterPasswordBox.Text = string.Empty;
                _clientSecretBox.Text = string.Empty;
                Close(true);
                return;
            }

            ShowError(latestMsg ?? "连接未能完成，请核对服务器地址、凭据与网络连接。");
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
