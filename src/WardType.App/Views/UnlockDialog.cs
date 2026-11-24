using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.Models;

namespace WardType.App.Views;

/// <summary>
/// Clean modal unlock &amp; PIN enrollment dialogs supporting Master Password, Quick PIN, and Windows Hello.
/// </summary>
public sealed class UnlockDialog : Window
{
    private readonly AppController _controller;
    private readonly TextBox _secretBox;
    private readonly TextBlock _modeTitle;
    private readonly TextBlock _modeHint;
    private readonly TextBlock _errorText;
    private readonly Button _submitBtn;
    private readonly Button _toggleModeBtn;
    private readonly Button _helloBtn;
    private bool _usingPinMode;

    public bool UnlockedSuccessfully { get; private set; }

    public UnlockDialog(AppController controller)
    {
        _controller = controller;
        _usingPinMode = controller.QuickUnlock.HasPinConfigured;

        Title = "解锁 WardType 保管库";
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 430;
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

        _secretBox = new TextBox
        {
            PasswordChar = '●',
            Height = 38,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8)
        };

        _errorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        _helloBtn = UiControls.ActionButton("Windows Hello", UiIcons.Key);
        _helloBtn.IsVisible = controller.QuickUnlock.HasBiometricConfigured && controller.Platform.BiometricConsent.IsSupported;
        _helloBtn.Click += async (_, _) => await TryWindowsHelloAsync();

        var savedCredBtn = UiControls.ActionButton("已存凭据解锁", UiIcons.Bolt);
        savedCredBtn.IsVisible = controller.SavedCredentials.HasSavedCredentials;
        savedCredBtn.Click += async (_, _) =>
        {
            SetControlsEnabled(false);
            _errorText.IsVisible = false;
            string? capturedStatus = null;
            void OnStatus(string msg) => capturedStatus = msg;
            _controller.StatusMessageChanged += OnStatus;
            try
            {
                bool ok = await _controller.UnlockWithSavedCredentialsAsync();
                if (ok && _controller.IsUnlocked)
                {
                    UnlockedSuccessfully = true;
                    Close(true);
                    return;
                }
                ShowError(capturedStatus ?? "已存凭据解锁未成功。");
            }
            finally
            {
                _controller.StatusMessageChanged -= OnStatus;
                SetControlsEnabled(true);
            }
        };

        _toggleModeBtn = UiControls.ActionButton("改用主密码");
        _toggleModeBtn.IsVisible = controller.QuickUnlock.HasPinConfigured;
        _toggleModeBtn.Click += (_, _) =>
        {
            _usingPinMode = !_usingPinMode;
            _secretBox.Text = string.Empty;
            _errorText.IsVisible = false;
            RefreshModeLabels();
            _secretBox.Focus();
        };

        var cancelBtn = UiControls.ActionButton("取消");
        cancelBtn.Click += (_, _) => Close(false);

        _submitBtn = UiControls.ActionButton("解锁", UiIcons.Unlock, primary: true);
        _submitBtn.Click += async (_, _) => await SubmitAsync();

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,8,Auto")
        };

        var leftActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        leftActions.Children.Add(savedCredBtn);
        leftActions.Children.Add(_helloBtn);
        leftActions.Children.Add(_toggleModeBtn);
        Grid.SetColumn(leftActions, 0);
        Grid.SetColumn(cancelBtn, 2);
        Grid.SetColumn(_submitBtn, 4);
        footer.Children.Add(leftActions);
        footer.Children.Add(cancelBtn);
        footer.Children.Add(_submitBtn);

        Content = new Border
        {
            Padding = new Thickness(24),
            Child = new StackPanel
            {
                Spacing = 16,
                Children = { headerRow, _secretBox, _errorText, footer }
            }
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
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(false);
            }
        };

        RefreshModeLabels();
        Opened += (_, _) => _secretBox.Focus();
    }

    private void RefreshModeLabels()
    {
        if (_usingPinMode)
        {
            _modeTitle.Text = "输入本地快捷 PIN";
            _modeHint.Text = "验证通过后立即恢复保管库会话（连续输错 3 次将自动清除 PIN）。";
            _secretBox.Watermark = "输入 4 位以上快捷 PIN…";
            _toggleModeBtn.Content = new TextBlock { Text = "改用主密码", Foreground = UiPalette.InkPrimary };
        }
        else
        {
            _modeTitle.Text = "输入 Bitwarden 主密码";
            _modeHint.Text = "主密码仅用于向本地官方 CLI 换取内存会话，不会写入磁盘。";
            _secretBox.Watermark = "输入 Bitwarden 主密码…";
            _toggleModeBtn.Content = new TextBlock { Text = "改用快捷 PIN", Foreground = UiPalette.InkPrimary };
            _toggleModeBtn.IsVisible = _controller.QuickUnlock.HasPinConfigured;
        }
    }

    private async Task SubmitAsync()
    {
        string input = _secretBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(input))
        {
            ShowError(_usingPinMode ? "请输入快捷 PIN。" : "请输入主密码。");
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
                : await _controller.UnlockWithMasterPasswordAsync(input);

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

            ShowError(capturedStatus ?? "解锁未成功，请核对输入。");
        }
        finally
        {
            _controller.StatusMessageChanged -= OnStatus;
            SetControlsEnabled(true);
            _secretBox.SelectAll();
            _secretBox.Focus();
        }
    }

    private async Task TryWindowsHelloAsync()
    {
        SetControlsEnabled(false);
        _errorText.IsVisible = false;
        string? capturedStatus = null;
        void OnStatus(string msg) => capturedStatus = msg;
        _controller.StatusMessageChanged += OnStatus;

        try
        {
            bool ok = await _controller.UnlockWithBiometricAsync();
            if (ok && _controller.IsUnlocked)
            {
                UnlockedSuccessfully = true;
                Close(true);
                return;
            }
            ShowError(capturedStatus ?? "Windows Hello 验证未通过。");
        }
        finally
        {
            _controller.StatusMessageChanged -= OnStatus;
            SetControlsEnabled(true);
        }
    }

    private void ShowError(string message)
    {
        _errorText.Text = message;
        _errorText.IsVisible = true;
    }

    private void SetControlsEnabled(bool enabled)
    {
        _secretBox.IsEnabled = enabled;
        _submitBtn.IsEnabled = enabled;
        _toggleModeBtn.IsEnabled = enabled;
        _helloBtn.IsEnabled = enabled;
    }
}

public sealed class SetPinDialog : Window
{
    public string? ConfiguredPin { get; private set; }

    public SetPinDialog()
    {
        Title = "设置本地快捷 PIN";
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CardBg;

        var pin1 = new TextBox { PasswordChar = '●', Watermark = "输入至少 4 位快捷 PIN", Height = 36, CornerRadius = new CornerRadius(8) };
        var pin2 = new TextBox { PasswordChar = '●', Watermark = "再次输入确认 PIN", Height = 36, CornerRadius = new CornerRadius(8) };
        var err = new TextBlock { Foreground = UiPalette.DangerText, FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap };

        var cancel = UiControls.ActionButton("取消");
        var save = UiControls.ActionButton("保存快捷 PIN", UiIcons.Key, primary: true);

        void TryCommit()
        {
            string p1 = pin1.Text ?? string.Empty;
            string p2 = pin2.Text ?? string.Empty;
            if (p1.Length < 4)
            {
                err.Text = "快捷 PIN 长度至少需要 4 个字符。";
                err.IsVisible = true;
                return;
            }
            if (!string.Equals(p1, p2, StringComparison.Ordinal))
            {
                err.Text = "两次输入的 PIN 不一致。";
                err.IsVisible = true;
                return;
            }
            ConfiguredPin = p1;
            Close(true);
        }

        cancel.Click += (_, _) => Close(false);
        save.Click += (_, _) => TryCommit();
        pin2.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; TryCommit(); } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(false); };

        Content = new Border
        {
            Padding = new Thickness(24),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "启用本地快捷 PIN 解锁", FontSize = 16, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                    new TextBlock
                    {
                        Text = "使用 PBKDF2-SHA256 与系统凭据保护加密当前解锁会话。闲置锁定后无需反复输入冗长主密码，连续输错 3 次自动销毁。",
                        FontSize = 12,
                        Foreground = UiPalette.InkMuted,
                        TextWrapping = TextWrapping.Wrap
                    },
                    UiControls.SectionLabel("设置 PIN"),
                    pin1,
                    UiControls.SectionLabel("确认 PIN"),
                    pin2,
                    err,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Margin = new Thickness(0, 6, 0, 0),
                        Children = { cancel, save }
                    }
                }
            }
        };

        Opened += (_, _) => pin1.Focus();
    }
}
