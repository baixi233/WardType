using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.Localization;

namespace WardType.App.Views;

/// <summary>
/// Clean modal unlock &amp; PIN enrollment dialogs supporting:
/// - Unified Quick PIN (unlocks all PIN-enrolled vaults in parallel with one entry), and
/// - Per-account Master Password unlock (with explicit vault selector when multiple locked vaults exist).
/// </summary>
public sealed class UnlockDialog : Window
{
    private readonly AppController _controller;
    private readonly string? _fixedAccountId;
    private readonly StackPanel _accountPickerPanel;
    private readonly ComboBox _accountCombo;
    private readonly TextBox _secretBox;
    private readonly TextBlock _modeTitle;
    private readonly TextBlock _modeHint;
    private readonly TextBlock _errorText;
    private readonly Button _cancelBtn;
    private readonly Button _submitBtn;
    private readonly Button _toggleModeBtn;
    private bool _usingPinMode;
    private bool _isSubmitting;
    private bool _allowClose;

    private sealed record AccountChoice(string Id, string Label);

    public bool UnlockedSuccessfully { get; private set; }

    public UnlockDialog(AppController controller, string? targetAccountId = null)
    {
        _controller = controller;
        UiControls.TrackActivity(this, controller.TouchActivity);
        _fixedAccountId = string.IsNullOrWhiteSpace(targetAccountId) ? null : targetAccountId;
        // When user explicitly clicked Unlock on a specific locked vault, default to that vault's Master Password;
        // otherwise default to unified Quick PIN if configured.
        _usingPinMode = _fixedAccountId == null && controller.QuickUnlock.HasPinConfigured;

        Title = I18n.Get("security.unlock_wardtype");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CardBg;

        var badgeIcon = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(10),
            Background = UiPalette.AccentSoftBg,
            Child = UiIcons.Create(UiIcons.Shield, 22, UiPalette.Accent)
        };

        _modeTitle = new TextBlock
        {
            FontSize = 17,
            FontWeight = FontWeight.Bold,
            Foreground = UiPalette.InkPrimary
        };

        _modeHint = new TextBlock
        {
            FontSize = 12.5,
            Foreground = UiPalette.InkMuted,
            TextWrapping = TextWrapping.Wrap
        };

        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children =
            {
                badgeIcon,
                new StackPanel
                {
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { _modeTitle, _modeHint }
                }
            }
        };

        var lockedAccounts = controller.LockedSignedInAccounts;
        if (lockedAccounts.Count == 0)
            lockedAccounts = controller.Accounts.ToList();

        var choices = lockedAccounts
            .Select(a => new AccountChoice(a.Id, $"{a.DisplayLabel}  ({a.Server})"))
            .ToList();

        _accountCombo = UiControls.Accessible(new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 36,
            ItemsSource = choices,
            DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AccountChoice.Label))
        }, I18n.Get("a11y.select_account"));
        int selectedIdx = _fixedAccountId != null
            ? choices.FindIndex(c => string.Equals(c.Id, _fixedAccountId, StringComparison.OrdinalIgnoreCase))
            : 0;
        _accountCombo.SelectedIndex = selectedIdx >= 0 ? selectedIdx : 0;
        _accountCombo.SelectionChanged += (_, _) =>
        {
            if (!_usingPinMode) RefreshModeLabels();
        };

        _accountPickerPanel = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                UiControls.SectionLabel(I18n.Get("accounts.select_vault_to_unlock")),
                _accountCombo
            }
        };

        _secretBox = UiControls.PasswordBox(I18n.Get("settings.enter_secret"), height: 38);

        _errorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        _toggleModeBtn = UiControls.ActionButton(I18n.Get("quick_access.use_master_password"));
        _toggleModeBtn.IsVisible = controller.QuickUnlock.HasPinConfigured;
        _toggleModeBtn.Click += (_, _) =>
        {
            _usingPinMode = !_usingPinMode;
            _secretBox.Text = string.Empty;
            _errorText.IsVisible = false;
            RefreshModeLabels();
            _secretBox.Focus();
        };

        _cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        _cancelBtn.Click += (_, _) =>
        {
            if (!_isSubmitting) Close(false);
        };

        _submitBtn = UiControls.ActionButton(I18n.Get("security.unlock"), UiIcons.Unlock, primary: true);
        _submitBtn.Click += async (_, _) => await SubmitAsync();

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,8,Auto")
        };

        Grid.SetColumn(_toggleModeBtn, 0);
        Grid.SetColumn(_cancelBtn, 2);
        Grid.SetColumn(_submitBtn, 4);
        footer.Children.Add(_toggleModeBtn);
        footer.Children.Add(_cancelBtn);
        footer.Children.Add(_submitBtn);

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            Title,
            subtitle: null,
            body: new StackPanel
            {
                Spacing = 14,
                Children = { headerRow, _accountPickerPanel, _secretBox, _errorText }
            },
            footer: footer,
            onClose: () =>
            {
                if (!_isSubmitting) Close(false);
            });
        Closing += (_, e) =>
        {
            if (_isSubmitting && !_allowClose)
                e.Cancel = true;
        };

        _secretBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SubmitAsync();
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_isSubmitting && _submitBtn.IsEnabled)
            {
                e.Handled = true;
                Close(false);
            }
        };

        RefreshModeLabels();
        Opened += (_, _) => _secretBox.Focus();
    }

    private string? GetSelectedAccountId() =>
        _fixedAccountId ?? (_accountCombo.SelectedItem as AccountChoice)?.Id;

    private void RefreshModeLabels()
    {
        if (_usingPinMode)
        {
            int pinCount = _controller.QuickUnlock.EnrolledAccountCount;
            _accountPickerPanel.IsVisible = false;
            _modeTitle.Text = I18n.Get("security.enter_local_quick_pin");
            _modeHint.Text = pinCount > 1
                ? I18n.Format("accounts.unlocks_all_enrolled_vaults_parallel_pin_wipes_after", pinCount)
                : I18n.Get("security.restores_vault_session_immediately_pin_wipes_after_3");
            _secretBox.Watermark = I18n.Get("security.enter_quick_pin");
            _toggleModeBtn.Content = new TextBlock { Text = I18n.Get("quick_access.use_master_password"), Foreground = UiPalette.InkPrimary };
        }
        else
        {
            var selectedAcc = _controller.FindAccount(GetSelectedAccountId());
            _accountPickerPanel.IsVisible = _fixedAccountId == null && _controller.LockedSignedInAccounts.Count > 1;
            _modeTitle.Text = _controller.HasMultipleAccounts && selectedAcc != null
                ? I18n.Format("accounts.unlock_named_vault", selectedAcc.DisplayLabel)
                : I18n.Get("accounts.enter_bitwarden_master_password");
            _modeHint.Text = I18n.Get("security.used_locally_official_cli_obtain_memory_session_never");
            _secretBox.Watermark = I18n.Get("security.enter_master_password");
            _toggleModeBtn.Content = new TextBlock { Text = I18n.Get("quick_access.use_quick_pin"), Foreground = UiPalette.InkPrimary };
            _toggleModeBtn.IsVisible = _controller.QuickUnlock.HasPinConfigured;
        }
    }

    private async Task SubmitAsync()
    {
        if (_isSubmitting) return;
        string input = _secretBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(input))
        {
            ShowError(_usingPinMode
                ? I18n.Get("security.please_enter_your_quick_pin")
                : I18n.Get("security.please_enter_your_master_password"));
            return;
        }

        SetControlsEnabled(false);
        _errorText.IsVisible = false;
        string? capturedStatus = null;
        void OnStatus(string msg) => capturedStatus = msg;
        _controller.StatusMessageChanged += OnStatus;

        try
        {
            bool ok = _usingPinMode
                ? await _controller.UnlockWithPinAsync(input)
                : await _controller.UnlockWithMasterPasswordAsync(input, GetSelectedAccountId());

            if (ok && _controller.IsUnlocked)
            {
                UnlockedSuccessfully = true;
                _secretBox.Text = string.Empty;
                _allowClose = true;
                Close(true);
                return;
            }

            if (_usingPinMode && !_controller.QuickUnlock.HasPinConfigured)
            {
                _usingPinMode = false;
                RefreshModeLabels();
            }

            ShowError(capturedStatus ?? I18n.Get("security.unlock_failed_verify_input"));
        }
        finally
        {
            _controller.StatusMessageChanged -= OnStatus;
            SetControlsEnabled(true);
            _secretBox.SelectAll();
            _secretBox.Focus();
        }
    }

    private void ShowError(string message)
    {
        _errorText.Text = message;
        _errorText.IsVisible = true;
    }

    private void SetControlsEnabled(bool enabled)
    {
        _isSubmitting = !enabled;
        _accountCombo.IsEnabled = enabled;
        _secretBox.IsEnabled = enabled;
        _cancelBtn.IsEnabled = enabled;
        _submitBtn.IsEnabled = enabled;
        _toggleModeBtn.IsEnabled = enabled;
    }
}

public sealed class SetPinDialog : Window
{
    public string? ConfiguredPin { get; private set; }

    public SetPinDialog(int unlockedVaultCount = 1, Action? onActivity = null)
    {
        if (onActivity != null)
            UiControls.TrackActivity(this, onActivity);
        Title = I18n.Get("security.set_local_quick_pin");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CardBg;

        var pin1 = UiControls.PasswordBox(I18n.Get("accounts.enter_pin_4_letters_or_digits"), height: 36, alphanumericOnly: true);
        var pin2 = UiControls.PasswordBox(I18n.Get("accounts.confirm_quick_pin"), height: 36, alphanumericOnly: true);
        var err = new TextBlock { Foreground = UiPalette.DangerText, FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap };

        var cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        cancelBtn.Click += (_, _) => Close(false);

        var saveBtn = UiControls.ActionButton(I18n.Get("accounts.save_pin"), UiIcons.Key, primary: true);
        void Confirm()
        {
            string a = pin1.Text ?? string.Empty;
            string b = pin2.Text ?? string.Empty;
            if (a.Length < 4)
            {
                err.Text = I18n.Get("security.quick_pin_must_be_at_least_4_characters");
                err.IsVisible = true;
                return;
            }
            if (!a.All(char.IsAsciiLetterOrDigit))
            {
                err.Text = I18n.Get("updates.quick_pin_supports_ascii_letters_digits_only");
                err.IsVisible = true;
                return;
            }
            if (!string.Equals(a, b, StringComparison.Ordinal))
            {
                err.Text = I18n.Get("security.two_pin_entries_do_not_match");
                err.IsVisible = true;
                return;
            }
            ConfiguredPin = a;
            Close(true);
        }
        saveBtn.Click += (_, _) => Confirm();
        pin2.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Confirm(); } };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, saveBtn }
        };

        string desc = unlockedVaultCount > 1
            ? I18n.Format(
                "accounts.vaults_are_currently_unlocked_pin_wraps_all_sessions",
                unlockedVaultCount)
            : I18n.Get("accounts.quick_pin_wraps_local_session_key_using_pbkdf2");

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            Title,
            subtitle: null,
            body: new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = desc, FontSize = 12.5, Foreground = UiPalette.InkSecondary, TextWrapping = TextWrapping.Wrap },
                    pin1,
                    pin2,
                    err
                }
            },
            footer: footer,
            onClose: () => Close(false));

        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(false); } };
        Opened += (_, _) => pin1.Focus();
    }
}
