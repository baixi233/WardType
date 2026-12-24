using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
    private bool _closeOnDeactivate;
    private DateTime _openedUtc;
    private bool _isClosing;

    internal Func<DateTime> UtcNow { private get; set; } = () => DateTime.UtcNow;
    internal bool HideSynchronouslyOnDeactivate { get; set; } = OperatingSystem.IsMacOS();
    internal Func<bool>? IsWindowActiveForTest { private get; set; }

    internal void SetClockForTest(Func<DateTime> utcNow)
    {
        UtcNow = utcNow;
        _openedUtc = utcNow();
    }

    public PasswordGeneratorDialog(AppController controller)
    {
        _controller = controller;
        UiControls.TrackActivity(this, controller.TouchActivity);
        _openedUtc = UtcNow();

        Title = I18n.Get("generator.password_generator");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = UiPalette.CanvasBg;

        _outputBox = UiControls.Accessible(new TextBox
        {
            IsReadOnly = true,
            FontFamily = UiPalette.MonoFont,
            FontSize = 15.5,
            Height = 44,
            CornerRadius = new CornerRadius(9),
            VerticalContentAlignment = VerticalAlignment.Center
        }, I18n.Get("a11y.generated_password"));

        _passwordModeRadio = new RadioButton { Content = I18n.Get("generator.random_password"), IsChecked = true, GroupName = "GenMode" };
        UiControls.WithSemiTheme(_passwordModeRadio, "ButtonRadioButton");
        _passphraseModeRadio = new RadioButton { Content = I18n.Get("generator.passphrase"), GroupName = "GenMode" };
        UiControls.WithSemiTheme(_passphraseModeRadio, "ButtonRadioButton");

        // Password options
        _lengthSlider = UiControls.Accessible(
            new Slider { Minimum = 8, Maximum = 64, Value = 20, VerticalAlignment = VerticalAlignment.Center },
            I18n.Get("a11y.password_length"));
        _lengthSlider.Classes.Add("ToolTip");
        _lengthLabel = new TextBlock { Text = "20", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 24, TextAlignment = TextAlignment.Right };
        _upperCheck = new CheckBox { Content = "A-Z", IsChecked = true };
        _lowerCheck = new CheckBox { Content = "a-z", IsChecked = true };
        _digitsCheck = new CheckBox { Content = "0-9", IsChecked = true };
        _symbolsCheck = new CheckBox { Content = "!@#$", IsChecked = true };
        _avoidAmbiguousCheck = new CheckBox { Content = I18n.Get("generator.avoid_ambiguous_characters_o_0_l_1"), IsChecked = true };

        var lenGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto") };
        lenGrid.Children.Add(new TextBlock { Text = I18n.Get("entry.length"), VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary });
        Grid.SetColumn(_lengthSlider, 2);
        Grid.SetColumn(_lengthLabel, 4);
        lenGrid.Children.Add(_lengthSlider);
        lenGrid.Children.Add(_lengthLabel);

        var charChecksWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var chk in new[] { _upperCheck, _lowerCheck, _digitsCheck, _symbolsCheck })
        {
            chk.Margin = new Thickness(0, 0, 16, 4);
            charChecksWrap.Children.Add(chk);
        }

        _passwordOptionsPanel = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                lenGrid,
                charChecksWrap,
                _avoidAmbiguousCheck
            }
        };

        // Passphrase options
        _wordCountSlider = UiControls.Accessible(
            new Slider { Minimum = 3, Maximum = 10, Value = 5, VerticalAlignment = VerticalAlignment.Center },
            I18n.Get("a11y.passphrase_words"));
        _wordCountSlider.Classes.Add("ToolTip");
        _wordCountLabel = new TextBlock { Text = "5", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 24, TextAlignment = TextAlignment.Right };
        _separatorBox = UiControls.Accessible(
            new TextBox { Text = "-", Width = 60, MaxLength = 3, Height = 32, CornerRadius = new CornerRadius(7) },
            I18n.Get("a11y.passphrase_separator"));
        _capitalizeCheck = new CheckBox { Content = I18n.Get("generator.capitalize"), IsChecked = true };
        _includeNumberCheck = new CheckBox { Content = I18n.Get("generator.include_number"), IsChecked = true };

        var wordsGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto") };
        wordsGrid.Children.Add(new TextBlock { Text = I18n.Get("generator.words"), VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary });
        Grid.SetColumn(_wordCountSlider, 2);
        Grid.SetColumn(_wordCountLabel, 4);
        wordsGrid.Children.Add(_wordCountSlider);
        wordsGrid.Children.Add(_wordCountLabel);

        var sepLabel = new TextBlock { Text = I18n.Get("generator.separator"), VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary, Margin = new Thickness(0, 0, 8, 4) };
        _separatorBox.Margin = new Thickness(0, 0, 12, 4);
        _capitalizeCheck.Margin = new Thickness(0, 0, 12, 4);
        _includeNumberCheck.Margin = new Thickness(0, 0, 0, 4);
        var phraseOptionsWrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { sepLabel, _separatorBox, _capitalizeCheck, _includeNumberCheck }
        };

        _passphraseOptionsPanel = new StackPanel
        {
            Spacing = 10,
            IsVisible = false,
            Children =
            {
                wordsGrid,
                phraseOptionsWrap
            }
        };

        var regenBtn = UiControls.ActionButton(I18n.Get("entry.regenerate"), UiIcons.Refresh);
        regenBtn.Click += (_, _) => Regenerate();

        var copyBtn = UiControls.ActionButton(
            I18n.Get("vault.copy_securely"), UiIcons.Copy, primary: true);
        copyBtn.Click += async (_, _) => await CopyCurrentAsync();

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
                    _lengthLabel.Text = ((int)Math.Round(_lengthSlider.Value)).ToString(CultureInfo.InvariantCulture);
                    Regenerate();
                }
            };
            _wordCountSlider.PropertyChanged += (_, e) =>
            {
                if (e.Property == Slider.ValueProperty)
                {
                    _wordCountLabel.Text = ((int)Math.Round(_wordCountSlider.Value)).ToString(CultureInfo.InvariantCulture);
                    Regenerate();
                }
            };

            foreach (var chk in new[] { _upperCheck, _lowerCheck, _digitsCheck, _symbolsCheck, _avoidAmbiguousCheck, _capitalizeCheck, _includeNumberCheck })
                chk.IsCheckedChanged += (_, _) => Regenerate();

            _separatorBox.TextChanged += (_, _) => Regenerate();
        }

        WireUpdates();
        Regenerate();

        var modeSegment = UiControls.WithSemiTheme(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { _passwordModeRadio, _passphraseModeRadio }
            }
        }, "RadioButtonGroupBorder");

        var genFooter = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { regenBtn, copyBtn }
        };

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            Title,
            I18n.Get("generator.description"),
            body: UiControls.Card(new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    _outputBox,
                    modeSegment,
                    new Border { Height = 1, Background = UiPalette.BorderSubtle },
                    _passwordOptionsPanel,
                    _passphraseOptionsPanel,
                    _statusLabel
                }
            }),
            footer: genFooter);

        // Escape must work wherever focus sits: as a tunnel handler it also fires when a child
        // (a TextBox in the dialog) handles the key itself, and it keeps working on macOS where an
        // owned, non-modal window does not always stay the key window.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

        // The generator is a transient credential surface, like the quick-access panel: losing focus
        // must end it instead of leaving a password-bearing window behind the main shell. A dialog
        // without an owner (and the headless render tests) keeps the explicit close behaviour.
        Opened += (_, _) =>
        {
            _openedUtc = UtcNow();
            _closeOnDeactivate = Owner != null;
            // macOS can leave an owned window behind the shell unless it is re-activated once the
            // window has been mapped, so the first Escape (or any key) reaches this window.
            Dispatcher.UIThread.Post(() =>
            {
                if (!_isClosing && IsVisible && !IsActive) Activate();
            });
        };

        Closing += (_, _) => _isClosing = true;
        Deactivated += (_, _) => HandleDeactivated();
    }

    internal void HandleDeactivated()
    {
        if (!_closeOnDeactivate || _isClosing) return;
        // macOS reports a deactivation while the window is still settling into place; ignoring
        // the first moments avoids closing on the activation that opened it.
        if ((UtcNow() - _openedUtc).TotalMilliseconds < 180) return;

        if (HideSynchronouslyOnDeactivate)
        {
            // Hide synchronously so macOS AppKit / child-window z-order callbacks cannot flash the
            // owned window back to the front while Close() runs on the next dispatcher turn.
            _isClosing = true;
            Hide();
            Dispatcher.UIThread.Post(Close);
            return;
        }

        // On Windows, hiding an owned window synchronously inside WM_ACTIVATE(WA_INACTIVE) runs
        // before the clicked owner finishes becoming active, so Win32 falls back to the next
        // top-level window in z-order and pushes the main window behind it. Let activation settle
        // first, then close the already-inactive dialog (same pattern as QuickAccessWindow).
        Dispatcher.UIThread.Post(() =>
        {
            bool active = IsWindowActiveForTest?.Invoke() ?? IsActive;
            if (!_closeOnDeactivate || _isClosing || !IsVisible || active) return;
            Close();
        }, DispatcherPriority.Background);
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
        bool copied = await _controller.ClipboardGuard.CopyEphemeralAsync(Clipboard, value, _controller.Preferences.ClipboardClearSeconds);
        _statusLabel.Foreground = copied ? UiPalette.EmeraldText : UiPalette.DangerText;
        _statusLabel.Text = copied
            ? I18n.Format("generator.copied_securely_clipboard_clears_s", _controller.Preferences.ClipboardClearSeconds)
            : I18n.Get("generator.could_not_write_clipboard_try_again");
        _statusLabel.IsVisible = true;
    }
}
