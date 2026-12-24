using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    private string? _targetAccountId;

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
    private readonly ScrollViewer _errorScroll;
    private readonly Button _cancelBtn;
    private readonly Button _connectBtn;
    private readonly Button _terminalFallbackBtn;
    private bool _isSubmitting;
    private bool _allowClose;

    private sealed record ColorChoice(string Code, string Label);

    public bool ConnectedSuccessfully { get; private set; }
    public string? ConnectedAccountId { get; private set; }

    public AccountLoginDialog(AppController controller, string? targetAccountId = null, bool createNewAccount = false)
    {
        _controller = controller;
        UiControls.TrackActivity(this, controller.TouchActivity);

        AccountSession? existingSession = createNewAccount
            ? null
            : controller.ResolveAccountOrPrimary(targetAccountId);
        _targetAccountId = existingSession?.Id;

        var saved = existingSession?.SavedCredentials.TryLoad();

        Title = createNewAccount
            ? I18n.Get("accounts.add_parallel_bitwarden_account")
            : I18n.Get("accounts.connect_bitwarden");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 560;
        MaxHeight = 680;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CardBg;
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is { } screen)
            {
                double availableHeight = screen.WorkingArea.Height / screen.Scaling - 24;
                if (availableHeight > 0)
                    MaxHeight = Math.Min(MaxHeight, availableHeight);
            }
        };

        _labelBox = UiControls.Accessible(new TextBox
        {
            Text = existingSession?.Profile.Label ?? string.Empty,
            Watermark = I18n.Get("accounts.optional_e_g_personal_work_vault"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.vault_alias"));
        _labelBox.Classes.Add("clearButton");

        string initialColor = createNewAccount
            ? AccountProfile.PickNextBadgeColor(controller.Preferences.Accounts)
            : (existingSession?.BadgeColor ?? "Blue");

        _colorCombo = UiControls.Accessible(
            new ComboBox { Height = 36, HorizontalAlignment = HorizontalAlignment.Stretch },
            I18n.Get("a11y.badge_color"));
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
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("accounts.vault_alias_multi_vault_badge")), _labelBox } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("accounts.badge_color")), _colorCombo } }
            }
        };
        Grid.SetColumn((Control)identityGrid.Children[1], 2);

        _serverBox = UiControls.Accessible(new TextBox
        {
            Text = saved?.Server ?? existingSession?.Server ?? "https://vault.bitwarden.com",
            Watermark = "https://vault.bitwarden.com",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.server_url"));
        _serverBox.Classes.Add("clearButton");

        var usBtn = UiControls.ActionButton(I18n.Get("accounts.official_us"), padding: new Thickness(10, 4));
        var euBtn = UiControls.ActionButton(I18n.Get("accounts.official_eu"), padding: new Thickness(10, 4));
        var selfBtn = UiControls.ActionButton(I18n.Get("accounts.self_hosted"), padding: new Thickness(10, 4));

        bool startInApiKey = saved == null || saved.Mode == AccountLoginMode.ApiKey;
        _apiKeyModeRadio = new RadioButton
        {
            Content = I18n.Get("accounts.api_key_master_password_recommended_cloud"),
            IsChecked = startInApiKey,
            GroupName = "LoginMode"
        };
        _passwordModeRadio = new RadioButton
        {
            Content = I18n.Get("accounts.email_master_password_self_hosted_2fa"),
            IsChecked = !startInApiKey,
            GroupName = "LoginMode"
        };

        _clientIdBox = UiControls.Accessible(new TextBox
        {
            Text = saved?.ClientId ?? string.Empty,
            Watermark = I18n.Get("accounts.e_g_user_xxxxxxxx_xxxx"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("accounts.client_id"));
        _clientIdBox.Classes.Add("clearButton");
        _clientSecretBox = UiControls.PasswordBox(
            I18n.Get("accounts.paste_personal_api_key_client_secret"),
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
                Text = I18n.Get("accounts.where_find_web_vault_settings_security_keys_view"),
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
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("accounts.client_id")), _clientIdBox } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("accounts.client_secret")), _clientSecretBox } }
            }
        };

        _emailBox = UiControls.Accessible(new TextBox
        {
            Text = saved?.Email ?? string.Empty,
            Watermark = "name@example.com",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.email"));
        _totpCodeBox = UiControls.DisableImeAndBlockNonAscii(UiControls.Accessible(new TextBox
        {
            Watermark = I18n.Get("accounts.optional_6_digit_totp_code_if_2fa_enabled"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.totp_secret")));

        _emailFieldsPanel = new StackPanel
        {
            Spacing = 10,
            IsVisible = !startInApiKey,
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("accounts.email_address")), _emailBox } }
            }
        };

        _totpFieldsPanel = new StackPanel
        {
            Spacing = 10,
            IsVisible = !startInApiKey,
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("accounts.2fa_totp_code_optional")), _totpCodeBox } }
            }
        };

        _masterPasswordBox = UiControls.PasswordBox(
            I18n.Get("accounts.master_password_for_local_decryption"),
            height: 36);

        _saveEncryptedCheck = new CheckBox
        {
            Content = new TextBlock
            {
                Text = I18n.Get("accounts.login.save_credentials_description"),
                TextWrapping = TextWrapping.Wrap
            },
            IsChecked = true,
            FontSize = 12
        };

        _errorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        _errorScroll = new ScrollViewer
        {
            Content = _errorText,
            MaxHeight = 104,
            Margin = new Thickness(0, 8, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsVisible = false
        };

        _terminalFallbackBtn = UiControls.ActionButton(I18n.Get("accounts.cli_terminal_login"), padding: new Thickness(10, 6));
        ToolTip.SetTip(_terminalFallbackBtn, I18n.Get("accounts.login.interactive_fallback"));
        _terminalFallbackBtn.Click += async (_, _) =>
        {
            if (!TryValidateServerUrl(_serverBox.Text, out string server))
            {
                ShowError(I18n.Get("settings.auto_type.enter_valid_https_server_url_e_g_https"));
                return;
            }

            string chosenColor = (_colorCombo.SelectedItem as ColorChoice)?.Code ?? "Blue";
            string chosenLabel = (_labelBox.Text ?? string.Empty).Trim();

            AccountSession target;
            try
            {
                target = GetOrCreateTargetAccount(chosenLabel, server, chosenColor, updateServer: true);
            }
            catch (VaultException ex)
            {
                ShowError(ex.Message);
                return;
            }

            Hide();
            await _controller.InteractiveTerminalSignInAsync(target.Id);
            bool signedIn = target.Status == VaultStatus.SignedIn;
            ConnectedSuccessfully = signedIn;
            ConnectedAccountId = signedIn ? target.Id : null;
            Close(signedIn);
        };

        _cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        _cancelBtn.Click += (_, _) =>
        {
            if (!_isSubmitting) Close(false);
        };

        _connectBtn = UiControls.ActionButton(I18n.Get("accounts.connect_and_unlock"), UiIcons.Unlock, primary: true);
        _connectBtn.Click += async (_, _) => await SubmitConnectAsync();

        void ApplyAuthMode(bool apiKeyMode)
        {
            _apiKeyModeRadio.IsChecked = apiKeyMode;
            _passwordModeRadio.IsChecked = !apiKeyMode;
            _apiKeyFieldsPanel.IsVisible = apiKeyMode;
            _emailFieldsPanel.IsVisible = !apiKeyMode;
            _totpFieldsPanel.IsVisible = !apiKeyMode;
            _errorScroll.IsVisible = false;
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
        Grid.SetColumn(_cancelBtn, 2);
        Grid.SetColumn(_connectBtn, 4);
        footerGrid.Children.Add(_terminalFallbackBtn);
        footerGrid.Children.Add(_cancelBtn);
        footerGrid.Children.Add(_connectBtn);

        var formContent = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(0, 0, 4, 0),
            Children =
            {
                identityGrid,
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        UiControls.SectionLabel(I18n.Get("accounts.server_url_https")),
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { usBtn, euBtn, selfBtn } },
                        _serverBox
                    }
                },
                new StackPanel
                {
                    Spacing = 5,
                    Children =
                    {
                        UiControls.SectionLabel(I18n.Get("accounts.authentication_method")),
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
                        UiControls.SectionLabel(I18n.Get("accounts.master_password")),
                        _masterPasswordBox
                    }
                },
                _totpFieldsPanel,
                _saveEncryptedCheck
            }
        };

        var body = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children =
            {
                new ScrollViewer
                {
                    Content = formContent,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                },
                _errorScroll
            }
        };
        Grid.SetRow(_errorScroll, 1);

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            createNewAccount
                ? I18n.Get("accounts.add_parallel_bitwarden_vaultwarden_account")
                : I18n.Get("accounts.connect_bitwarden_vaultwarden"),
            I18n.Get("accounts.login.uses_local_cli"),
            body: body,
            footer: footerGrid,
            onClose: () =>
            {
                if (!_isSubmitting) Close(false);
            });
        Closing += (_, e) =>
        {
            if (_isSubmitting && !_allowClose)
                e.Cancel = true;
        };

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
            if (e.Key == Key.Escape && !_isSubmitting && _connectBtn.IsEnabled)
            {
                e.Handled = true;
                Close(false);
            }
        };
    }

    private static List<ColorChoice> BuildColorChoices() => new()
    {
        new("Blue", I18n.Get("accounts.blue")),
        new("Green", I18n.Get("accounts.green")),
        new("Purple", I18n.Get("accounts.purple")),
        new("Amber", I18n.Get("accounts.amber")),
        new("Cyan", I18n.Get("accounts.cyan")),
        new("Orange", I18n.Get("accounts.orange"))
    };

    private async Task SubmitConnectAsync()
    {
        if (_isSubmitting) return;
        if (!TryValidateServerUrl(_serverBox.Text, out string server))
        {
            ShowError(I18n.Get("settings.auto_type.enter_valid_https_server_url_e_g_https"));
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
                ShowError(I18n.Get("cli.api_credentials_required"));
                return;
            }
        }
        else
        {
            if (string.IsNullOrEmpty(email))
            {
                ShowError(I18n.Get("accounts.enter_bitwarden_account_email"));
                return;
            }
        }

        if (string.IsNullOrEmpty(masterPassword))
        {
            ShowError(I18n.Get("accounts.master_password_required"));
            return;
        }

        SetBusyState(true);
        _errorScroll.IsVisible = false;
        string? latestMsg = null;
        void OnMsg(string m) => latestMsg = m;
        _controller.StatusMessageChanged += OnMsg;

        try
        {
            var target = GetOrCreateTargetAccount(chosenLabel, server, chosenColor);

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
                _allowClose = true;
                Close(true);
                return;
            }

            ShowError(latestMsg ?? I18n.Get("accounts.login.connection_failed"));
        }
        catch (VaultException ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _controller.StatusMessageChanged -= OnMsg;
            SetBusyState(false);
        }
    }

    private AccountSession GetOrCreateTargetAccount(string label, string server, string color, bool updateServer = false)
    {
        if (_targetAccountId == null)
        {
            var added = _controller.AddAccountProfile(label, server, color);
            _targetAccountId = added.Id;
            return added;
        }

        var target = _controller.FindAccount(_targetAccountId) ?? throw new VaultException(I18n.Get("pro.account_no_longer_available_close_window_select_account"));
        _controller.UpdateAccountProfile(target.Id, label, color, updateServer ? server : null);
        return target;
    }

    internal static bool TryValidateServerUrl(string? raw, out string server)
    {
        server = (raw ?? string.Empty).Trim().TrimEnd('/');
        return Uri.TryCreate(server, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            string.IsNullOrEmpty(uri.UserInfo) &&
            string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.Fragment);
    }

    private void ShowError(string message)
    {
        _errorText.Text = message;
        _errorScroll.IsVisible = true;
        _errorScroll.ScrollToHome();
    }

    private void SetBusyState(bool busy)
    {
        _isSubmitting = busy;
        _cancelBtn.IsEnabled = !busy;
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
        UiControls.TrackActivity(this, controller.TouchActivity);
        Title = I18n.Get("accounts.edit_vault_profile");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CardBg;

        var labelBox = new TextBox
        {
            Text = session.Profile.Label,
            Watermark = I18n.Get("accounts.e_g_personal_work_vault"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        labelBox.Classes.Add("clearButton");

        var colorChoices = new List<ColorChoice>
        {
            new("Blue", I18n.Get("accounts.blue")),
            new("Green", I18n.Get("accounts.green")),
            new("Purple", I18n.Get("accounts.purple")),
            new("Amber", I18n.Get("accounts.amber")),
            new("Cyan", I18n.Get("accounts.cyan")),
            new("Orange", I18n.Get("accounts.orange"))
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

        var cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        cancelBtn.Click += (_, _) => Close(false);

        var saveBtn = UiControls.ActionButton(I18n.Get("common.save"), primary: true);
        void Submit()
        {
            string? nextServer = null;
            if (!signedIn)
            {
                string cand = (serverBox.Text ?? string.Empty).Trim().TrimEnd('/');
                if (!AccountLoginDialog.TryValidateServerUrl(cand, out cand))
                {
                    errorText.Text = I18n.Get("settings.auto_type.enter_valid_https_server_url_e_g_https");
                    errorText.IsVisible = true;
                    return;
                }
                nextServer = cand;
            }

            string color = (colorCombo.SelectedItem as ColorChoice)?.Code ?? "Blue";
            try
            {
                controller.UpdateAccountProfile(session.Id, labelBox.Text, color, nextServer);
            }
            catch (VaultException ex)
            {
                errorText.Text = ex.Message;
                errorText.IsVisible = true;
                return;
            }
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

        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("accounts.vault_alias")), labelBox } },
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("accounts.badge_color")), colorCombo } },
                new StackPanel
                {
                    Children =
                    {
                        UiControls.SectionLabel(signedIn
                            ? I18n.Get("accounts.server_url_sign_out_account_first_change")
                            : I18n.Get("accounts.server_url_https")),
                        serverBox
                    }
                },
                errorText
            }
        };

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            I18n.Get("accounts.edit_vault_profile"),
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
