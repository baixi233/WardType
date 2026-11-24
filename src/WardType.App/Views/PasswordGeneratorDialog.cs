using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.Localization;
using WardType.Core.Security;

namespace WardType.App.Views;

/// <summary>
/// Standalone cryptographic Password &amp; Passphrase Generator accessible directly from the main shell.
/// </summary>
public sealed class PasswordGeneratorDialog : Window
{
    private readonly AppController _controller;
    private readonly TextBox _outputBox;
    private readonly RadioButton _passwordModeRadio;
    private readonly RadioButton _passphraseModeRadio;

    private readonly StackPanel _passwordOptionsPanel;
    private readonly Slider _lengthSlider;
    private readonly TextBlock _lengthLabel;
    private readonly CheckBox _upperCheck;
    private readonly CheckBox _lowerCheck;
    private readonly CheckBox _digitsCheck;
    private readonly CheckBox _symbolsCheck;
    private readonly CheckBox _avoidAmbiguousCheck;

    private readonly StackPanel _passphraseOptionsPanel;
    private readonly Slider _wordCountSlider;
    private readonly TextBlock _wordCountLabel;
    private readonly TextBox _separatorBox;
    private readonly CheckBox _capitalizeCheck;
    private readonly CheckBox _includeNumberCheck;

    private readonly TextBlock _statusLabel;

    public PasswordGeneratorDialog(AppController controller)
    {
        _controller = controller;

        Title = I18n.S("密码生成器", "Password Generator");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CanvasBg;

        _outputBox = new TextBox
        {
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            FontSize = 15.5,
            Height = 44,
            CornerRadius = new CornerRadius(9),
            VerticalContentAlignment = VerticalAlignment.Center
        };

        _passwordModeRadio = new RadioButton { Content = I18n.S("随机密码", "Password"), IsChecked = true, GroupName = "GenMode" };
        _passphraseModeRadio = new RadioButton { Content = I18n.S("随机短语 (Passphrase)", "Passphrase"), GroupName = "GenMode" };

        // Password options
        _lengthSlider = new Slider { Minimum = 8, Maximum = 64, Value = 20, VerticalAlignment = VerticalAlignment.Center };
        _lengthLabel = new TextBlock { Text = "20", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Width = 30 };
        _upperCheck = new CheckBox { Content = "A-Z", IsChecked = true };
        _lowerCheck = new CheckBox { Content = "a-z", IsChecked = true };
        _digitsCheck = new CheckBox { Content = "0-9", IsChecked = true };
        _symbolsCheck = new CheckBox { Content = "!@#$", IsChecked = true };
        _avoidAmbiguousCheck = new CheckBox { Content = I18n.S("排除易混淆字符 (O/0/l/1)", "Avoid ambiguous characters (O/0/l/1)"), IsChecked = true };

        var lenGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto") };
        lenGrid.Children.Add(new TextBlock { Text = I18n.S("长度", "Length"), VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary });
        Grid.SetColumn(_lengthSlider, 2);
        Grid.SetColumn(_lengthLabel, 4);
        lenGrid.Children.Add(_lengthSlider);
        lenGrid.Children.Add(_lengthLabel);

        _passwordOptionsPanel = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                lenGrid,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _upperCheck, _lowerCheck, _digitsCheck, _symbolsCheck } },
                _avoidAmbiguousCheck
            }
        };

        // Passphrase options
        _wordCountSlider = new Slider { Minimum = 3, Maximum = 10, Value = 5, VerticalAlignment = VerticalAlignment.Center };
        _wordCountLabel = new TextBlock { Text = "5", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Width = 30 };
        _separatorBox = new TextBox { Text = "-", Width = 60, MaxLength = 3, Height = 32, CornerRadius = new CornerRadius(7) };
        _capitalizeCheck = new CheckBox { Content = I18n.S("首字母大写", "Capitalize"), IsChecked = true };
        _includeNumberCheck = new CheckBox { Content = I18n.S("附加数字", "Include Number"), IsChecked = true };

        var wordsGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto") };
        wordsGrid.Children.Add(new TextBlock { Text = I18n.S("单词数量", "Words"), VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary });
        Grid.SetColumn(_wordCountSlider, 2);
        Grid.SetColumn(_wordCountLabel, 4);
        wordsGrid.Children.Add(_wordCountSlider);
        wordsGrid.Children.Add(_wordCountLabel);

        _passphraseOptionsPanel = new StackPanel
        {
            Spacing = 10,
            IsVisible = false,
            Children =
            {
                wordsGrid,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = I18n.S("分隔符", "Separator"), VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary },
                        _separatorBox,
                        _capitalizeCheck,
                        _includeNumberCheck
                    }
                }
            }
        };

        var regenBtn = UiControls.ActionButton(I18n.S("换一个", "Regenerate"), UiIcons.Refresh);
        regenBtn.Click += (_, _) => Regenerate();

        var copyBtn = UiControls.ActionButton(I18n.S("生成并安全复制", "Generate & Copy"), UiIcons.Copy, primary: true);
        copyBtn.Click += async (_, _) =>
        {
            Regenerate();
            await CopyCurrentAsync();
        };

        var copyOnlyBtn = UiControls.ActionButton(I18n.S("复制结果", "Copy Result"), UiIcons.Copy);
        copyOnlyBtn.Click += async (_, _) => await CopyCurrentAsync();

        _statusLabel = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.EmeraldText,
            IsVisible = false
        };

        void WireUpdates()
        {
            _passwordModeRadio.IsCheckedChanged += (_, _) =>
            {
                bool isPassphrase = _passphraseModeRadio.IsChecked == true;
                _passwordOptionsPanel.IsVisible = !isPassphrase;
                _passphraseOptionsPanel.IsVisible = isPassphrase;
                Regenerate();
            };
            _passphraseModeRadio.IsCheckedChanged += (_, _) =>
            {
                bool isPassphrase = _passphraseModeRadio.IsChecked == true;
                _passwordOptionsPanel.IsVisible = !isPassphrase;
                _passphraseOptionsPanel.IsVisible = isPassphrase;
                Regenerate();
            };

            _lengthSlider.PropertyChanged += (_, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                {
                    _lengthLabel.Text = ((int)Math.Round(_lengthSlider.Value)).ToString();
                    Regenerate();
                }
            };
            _wordCountSlider.PropertyChanged += (_, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                {
                    _wordCountLabel.Text = ((int)Math.Round(_wordCountSlider.Value)).ToString();
                    Regenerate();
                }
            };

            foreach (var chk in new[] { _upperCheck, _lowerCheck, _digitsCheck, _symbolsCheck, _avoidAmbiguousCheck, _capitalizeCheck, _includeNumberCheck })
                chk.IsCheckedChanged += (_, _) => Regenerate();

            _separatorBox.TextChanged += (_, _) => Regenerate();
        }

        WireUpdates();
        Regenerate();

        Content = new Border
        {
            Padding = new Thickness(20),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 3,
                        Children =
                        {
                            new TextBlock { Text = Title, FontSize = 18, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                            new TextBlock
                            {
                                Text = I18n.S("密码学随机生成强密码或高熵短语（支持一键安全复制）。", "Generate cryptographically random passwords or passphrases with secure copy."),
                                FontSize = 12.5,
                                Foreground = UiPalette.InkMuted
                            }
                        }
                    },
                    UiControls.Card(new StackPanel
                    {
                        Spacing = 12,
                        Children =
                        {
                            _outputBox,
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _passwordModeRadio, _passphraseModeRadio } },
                            new Border { Height = 1, Background = UiPalette.BorderSubtle },
                            _passwordOptionsPanel,
                            _passphraseOptionsPanel,
                            _statusLabel
                        }
                    }),
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { regenBtn, copyOnlyBtn, copyBtn }
                    }
                }
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    private void Regenerate()
    {
        if (_passphraseModeRadio.IsChecked == true)
        {
            _outputBox.Text = PasswordGenerator.GeneratePassphrase(new PassphraseOptions(
                WordCount: (int)Math.Round(_wordCountSlider.Value),
                Separator: _separatorBox.Text ?? "-",
                Capitalize: _capitalizeCheck.IsChecked == true,
                IncludeNumber: _includeNumberCheck.IsChecked == true));
        }
        else
        {
            _outputBox.Text = PasswordGenerator.Generate(new PasswordGeneratorOptions(
                Length: (int)Math.Round(_lengthSlider.Value),
                Uppercase: _upperCheck.IsChecked == true,
                Lowercase: _lowerCheck.IsChecked == true,
                Digits: _digitsCheck.IsChecked == true,
                Symbols: _symbolsCheck.IsChecked == true,
                AvoidAmbiguous: _avoidAmbiguousCheck.IsChecked == true));
        }
    }

    private async Task CopyCurrentAsync()
    {
        string value = _outputBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(value)) return;
        await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, value, _controller.Preferences.ClipboardClearSeconds);
        _statusLabel.Text = I18n.Format(
            "已生成并安全复制（{0} 秒后自动清空剪贴板）。",
            "Copied generated secret (clipboard clears in {0}s).",
            _controller.Preferences.ClipboardClearSeconds);
        _statusLabel.IsVisible = true;
    }
}
