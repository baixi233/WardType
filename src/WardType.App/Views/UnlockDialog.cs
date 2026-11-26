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
    private readonly Button _submitBtn;
    private readonly Button _toggleModeBtn;
    private bool _usingPinMode;

    private sealed record AccountChoice(string Id, string Label);

    public bool UnlockedSuccessfully { get; private set; }

    public UnlockDialog(AppController controller, string? targetAccountId = null)
    {
        _controller = controller;
        _fixedAccountId = string.IsNullOrWhiteSpace(targetAccountId) ? null : targetAccountId;
        // When user explicitly clicked Unlock on a specific locked vault, default to that vault's Master Password;
        // otherwise default to unified Quick PIN if configured.
        _usingPinMode = _fixedAccountId == null && controller.QuickUnlock.HasPinConfigured;

        Title = I18n.S("解锁 WardType 保管库", "Unlock WardType");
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

        _accountCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 36,
            ItemsSource = choices,
            DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AccountChoice.Label))
        };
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
                UiControls.SectionLabel(I18n.S("选择要解锁的保管库", "Select Vault to Unlock")),
                _accountCombo
            }
        };

        _secretBox = UiControls.PasswordBox(I18n.S("输入密码…", "Enter secret…"), height: 38);

        _errorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        _toggleModeBtn = UiControls.ActionButton(I18n.S("改用主密码", "Master Password"));
        _toggleModeBtn.IsVisible = controller.QuickUnlock.HasPinConfigured;
        _toggleModeBtn.Click += (_, _) =>
        {
            _usingPinMode = !_usingPinMode;
            _secretBox.Text = string.Empty;
            _errorText.IsVisible = false;
            RefreshModeLabels();
            _secretBox.Focus();
        };

        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        cancelBtn.Click += (_, _) => Close(false);

        _submitBtn = UiControls.ActionButton(I18n.S("解锁", "Unlock"), UiIcons.Unlock, primary: true);
        _submitBtn.Click += async (_, _) => await SubmitAsync();

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,8,Auto")
        };

        Grid.SetColumn(_toggleModeBtn, 0);
        Grid.SetColumn(cancelBtn, 2);
        Grid.SetColumn(_submitBtn, 4);
        footer.Children.Add(_toggleModeBtn);
        footer.Children.Add(cancelBtn);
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
            onClose: () => Close(false));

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
            if (e.Key == Key.Escape && _submitBtn.IsEnabled)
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
            _modeTitle.Text = I18n.S("输入本地快捷 PIN", "Enter Local Quick PIN");
            _modeHint.Text = pinCount > 1
                ? I18n.Format("验证通过后并行解锁已绑定的 {0} 个保管库（连续输错 3 次将自动清除 PIN）。", "Unlocks all {0} enrolled vaults in parallel (PIN wipes after 3 failed attempts).", pinCount)
                : I18n.S("验证通过后立即恢复保管库会话（连续输错 3 次将自动清除 PIN）。", "Restores your vault session immediately (PIN wipes after 3 failed attempts).");
            _secretBox.Watermark = I18n.S("输入 4 位以上快捷 PIN…", "Enter Quick PIN…");
            _toggleModeBtn.Content = new TextBlock { Text = I18n.S("改用主密码", "Master Password"), Foreground = UiPalette.InkPrimary };
        }
        else
        {
            var selectedAcc = _controller.FindAccount(GetSelectedAccountId());
            _accountPickerPanel.IsVisible = _fixedAccountId == null && _controller.LockedSignedInAccounts.Count > 1;
            _modeTitle.Text = _controller.HasMultipleAccounts && selectedAcc != null
                ? I18n.Format("解锁「{0}」", "Unlock '{0}'", selectedAcc.DisplayLabel)
                : I18n.S("输入 Bitwarden 主密码", "Enter Bitwarden Master Password");
            _modeHint.Text = I18n.S(
                "主密码仅用于向本地官方 CLI 换取内存会话，不会明文写入磁盘。",
                "Used locally with the official CLI to obtain an in-memory session; never stored in plaintext.");
            _secretBox.Watermark = I18n.S("输入 Bitwarden 主密码…", "Enter Master Password…");
            _toggleModeBtn.Content = new TextBlock { Text = I18n.S("改用快捷 PIN", "Use Quick PIN"), Foreground = UiPalette.InkPrimary };
            _toggleModeBtn.IsVisible = _controller.QuickUnlock.HasPinConfigured;
        }
    }

    private async Task SubmitAsync()
    {
        string input = _secretBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(input))
        {
            ShowError(_usingPinMode
                ? I18n.S("请输入快捷 PIN。", "Please enter your Quick PIN.")
                : I18n.S("请输入主密码。", "Please enter your Master Password."));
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
                Close(true);
                return;
            }

            if (_usingPinMode && !_controller.QuickUnlock.HasPinConfigured)
            {
                _usingPinMode = false;
                RefreshModeLabels();
            }

            ShowError(capturedStatus ?? I18n.S("解锁未成功，请核对输入。", "Unlock failed. Please verify your input."));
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
        _accountCombo.IsEnabled = enabled;
        _secretBox.IsEnabled = enabled;
        _submitBtn.IsEnabled = enabled;
        _toggleModeBtn.IsEnabled = enabled;
    }
}

public sealed class SetPinDialog : Window
{
    public string? ConfiguredPin { get; private set; }

    public SetPinDialog(int unlockedVaultCount = 1)
    {
        Title = I18n.S("设置本地快捷 PIN", "Set Local Quick PIN");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CardBg;

        var pin1 = UiControls.PasswordBox(I18n.S("输入 4 位以上英文或数字 PIN", "Enter PIN (4+ letters or digits)"), height: 36);
        var pin2 = UiControls.PasswordBox(I18n.S("再次确认快捷 PIN", "Confirm Quick PIN"), height: 36);
        var err = new TextBlock { Foreground = UiPalette.DangerText, FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap };

        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        cancelBtn.Click += (_, _) => Close(false);

        var saveBtn = UiControls.ActionButton(I18n.S("保存 PIN", "Save PIN"), UiIcons.Key, primary: true);
        void Confirm()
        {
            string a = pin1.Text ?? string.Empty;
            string b = pin2.Text ?? string.Empty;
            if (a.Length < 4)
            {
                err.Text = I18n.S("快捷 PIN 长度至少为 4 位。", "Quick PIN must be at least 4 characters.");
                err.IsVisible = true;
                return;
            }
            if (!a.All(char.IsAsciiLetterOrDigit))
            {
                err.Text = I18n.S("快捷 PIN 仅支持英文字母和数字。", "Quick PIN supports ASCII letters and digits only.");
                err.IsVisible = true;
                return;
            }
            if (!string.Equals(a, b, StringComparison.Ordinal))
            {
                err.Text = I18n.S("两次输入的 PIN 不一致。", "The two PIN entries do not match.");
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
                "当前已解锁 {0} 个保管库。本 PIN 将使用 PBKDF2-SHA256 + AES-256-GCM 加密包裹这 {0} 个库的会话，后续输一次即可一键并行解锁。",
                "{0} vaults are currently unlocked. This PIN wraps all {0} sessions with PBKDF2-SHA256 + AES-256-GCM for one-step parallel unlock.",
                unlockedVaultCount)
            : I18n.S(
                "快捷 PIN 使用 PBKDF2-SHA256 + AES-256-GCM 加密保管本地会话密钥，连续输错 3 次自动销毁。",
                "Quick PIN wraps your local session key using PBKDF2-SHA256 + AES-256-GCM and wipes itself after 3 failed attempts.");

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
