using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.AutoType;
using WardType.Core.Localization;
using WardType.Core.Platform;
using WardType.Core.Rules;

namespace WardType.App.Views;

/// <summary>
/// Edits a desktop rule and checks it against open windows.
/// </summary>
public sealed class RuleEditorDialog : Window
{
    private readonly AppController _controller;
    private readonly DesktopPlatform _platform;
    private readonly ISet<nint> _ignoredWindowHandles;
    internal WindowTargetOutline TargetOutline { private get; init; } = new();

    private readonly Border _dragPad;
    private readonly TextBlock _dragHintText;
    private readonly TextBlock _detectedSummaryText;
    private readonly Border _warningBanner;
    private readonly TextBlock _warningText;

    private readonly ComboBox _fieldCombo;
    private readonly RadioButton _exactRadio;
    private readonly RadioButton _regexRadio;
    private readonly DesktopUriRule? _existingRule;
    private readonly TextBox _patternBox;
    private readonly Button _checkWindowButton;
    private readonly TextBlock _windowCheckStatus;
    private readonly WindowTargetOutline _windowCheckOutline = new();
    private readonly TextBox _generatedUriBox;
    private readonly ComboBox _sequencePresetCombo;
    private readonly TextBox _customSequenceBox;
    private readonly TextBlock _validationErrorText;
    private readonly Button _saveButton;

    private WindowContext? _detectedContext;
    private IPointer? _probePointer;
    private string? _summaryBeforeProbe;
    private bool _ignoreEscapeUntilKeyUp;
    private bool _suppressFieldAutoFill;
    private CancellationTokenSource? _windowCheck;

    public DesktopUriRule? CreatedRule { get; private set; }

    private sealed record FieldOption(DesktopRuleField Field, string Label);

    public RuleEditorDialog(
        AppController controller,
        WindowContext? initialWindow = null,
        ISet<nint>? parentWindowHandles = null,
        DesktopUriRule? existingRule = null)
    {
        _controller = controller;
        UiControls.TrackActivity(this, controller.TouchActivity);
        _existingRule = existingRule;
        _platform = existingRule?.Platform ?? controller.Platform.WindowPlatform.Platform;
        _ignoredWindowHandles = parentWindowHandles != null
            ? new HashSet<nint>(parentWindowHandles)
            : new HashSet<nint>();

        Title = existingRule == null
            ? I18n.Get("rules.add_desktop_auto_type_rule")
            : I18n.Get("rules.edit_desktop_rule");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 620;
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
            var h = TryGetPlatformHandle()?.Handle ?? nint.Zero;
            if (h != nint.Zero) _ignoredWindowHandles.Add(h);
        };

        _dragHintText = new TextBlock
        {
            Text = I18n.Get("rules.press_hold_here_drag_cursor_onto_target_app"),
            FontWeight = FontWeight.SemiBold,
            Foreground = UiPalette.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };

        _detectedSummaryText = new TextBlock
        {
            Text = I18n.Get("rules.no_window_captured_yet_drag_crosshair_above_or"),
            FontSize = 12,
            Foreground = UiPalette.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _dragPad = new Border
        {
            Background = UiPalette.AccentSoftBg,
            BorderBrush = UiPalette.AccentSoftBorder,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12),
            Cursor = new Cursor(StandardCursorType.Cross),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            UiIcons.Create(UiIcons.Crosshair, 18, UiPalette.Accent),
                            _dragHintText
                        }
                    },
                    _detectedSummaryText
                }
            }
        };

        _dragPad.PointerPressed += OnDragProbePressed;
        _dragPad.PointerMoved += OnDragProbeMoved;
        _dragPad.PointerReleased += OnDragProbeReleased;
        _dragPad.PointerCaptureLost += (_, e) =>
        {
            if (_probePointer == e.Pointer) StopDragProbe();
        };
        Closed += (_, _) =>
        {
            StopDragProbe();
            TargetOutline.Clear();
            ResetWindowCheck();
        };

        _warningText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiPalette.AmberText,
            TextWrapping = TextWrapping.Wrap
        };
        _warningBanner = new Border
        {
            Background = UiPalette.AmberBg,
            BorderBrush = UiPalette.AmberBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            IsVisible = false,
            Child = _warningText
        };

        _fieldCombo = UiControls.Accessible(
            new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 34 },
            I18n.Get("a11y.rule_target_field"));
        foreach (var opt in GetPlatformFieldOptions(_platform))
            _fieldCombo.Items.Add(opt);
        _fieldCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(FieldOption.Label));
        _fieldCombo.SelectedIndex = 0;

        _exactRadio = new RadioButton { Content = I18n.Get("rules.exact_match_recommended"), IsChecked = true, GroupName = "MatchMode" };
        UiControls.WithSemiTheme(_exactRadio, "ButtonRadioButton");
        _regexRadio = new RadioButton { Content = I18n.Get("pro.regular_expression_pro"), GroupName = "MatchMode" };
        UiControls.WithSemiTheme(_regexRadio, "ButtonRadioButton");

        _patternBox = UiControls.Accessible(new TextBox
        {
            Watermark = I18n.Get("rules.e_g_wechat_exe_or_finance"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.rule_match_value"));
        _patternBox.Classes.Add("clearButton");

        _checkWindowButton = UiControls.ActionButton(I18n.Get("rules.check_window"), UiIcons.Search);
        _checkWindowButton.Click += async (_, _) => await CheckWindowsAsync();
        _windowCheckStatus = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        _generatedUriBox = UiControls.Accessible(new TextBox
        {
            IsReadOnly = true,
            FontFamily = UiPalette.MonoFont,
            FontSize = 12,
            Background = UiPalette.SubtleSurfaceBg,
            Height = 34,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.generated_rule_uri"));

        _sequencePresetCombo = UiControls.Accessible(
            new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 34 },
            I18n.Get("a11y.rule_sequence_preset"));
        _sequencePresetCombo.Items.Add(I18n.Format(
            "settings.auto_type.default_global",
            _controller.Edition.DefaultSequence(_controller.Preferences)));
        _sequencePresetCombo.Items.Add(I18n.Get("rules.auto_submit_username_tab_password_enter"));
        _sequencePresetCombo.Items.Add(I18n.Get("rules.two_step_login_username_enter_delay_500_password"));
        _sequencePresetCombo.Items.Add(I18n.Get("rules.password_enter_password_enter"));
        _sequencePresetCombo.Items.Add(I18n.Get("pro.custom_keystroke_sequence_pro"));
        _sequencePresetCombo.SelectedIndex = 0;

        _customSequenceBox = UiControls.Accessible(new TextBox
        {
            Watermark = I18n.Get("rules.sample_custom_sequence"),
            FontFamily = UiPalette.MonoFont,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            IsVisible = false
        }, I18n.Get("a11y.custom_sequence"));

        _validationErrorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        cancelBtn.Click += (_, _) => Close(null);

        _saveButton = UiControls.ActionButton(I18n.Get("rules.save_desktop_rule"), UiIcons.Bolt, primary: true);
        _saveButton.Click += (_, _) => CommitRule();

        _fieldCombo.SelectionChanged += (_, _) =>
        {
            if (!_suppressFieldAutoFill && _detectedContext != null)
                ApplyDetectedFieldToInputs(_detectedContext, convertToRegexAnchor: _regexRadio.IsChecked == true);
            UpdatePreview();
        };

        _exactRadio.IsCheckedChanged += (_, _) =>
        {
            if (_exactRadio.IsChecked == true && _detectedContext != null && !_suppressFieldAutoFill)
            {
                string detectedValue = GetDetectedValueForSelectedField(_detectedContext);
                if (!string.IsNullOrEmpty(detectedValue))
                    _patternBox.Text = detectedValue;
            }
            UpdatePreview();
        };

        _regexRadio.IsCheckedChanged += (_, _) =>
        {
            if (_regexRadio.IsChecked == true && _exactRadio.IsChecked != true && !_suppressFieldAutoFill)
            {
                string current = _patternBox.Text ?? string.Empty;
                if (!string.IsNullOrEmpty(current) && !current.StartsWith('^'))
                {
                    _patternBox.Text = "^" + System.Text.RegularExpressions.Regex.Escape(current) + "$";
                }
            }
            UpdatePreview();
        };

        _patternBox.TextChanged += (_, _) => UpdatePreview();
        _sequencePresetCombo.SelectionChanged += (_, _) =>
        {
            int idx = _sequencePresetCombo.SelectedIndex;
            _customSequenceBox.IsVisible = idx == 4;
            if (idx == 1) _customSequenceBox.Text = "{USERNAME}{TAB}{PASSWORD}{ENTER}";
            else if (idx == 2) _customSequenceBox.Text = "{USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER}";
            else if (idx == 3) _customSequenceBox.Text = "{PASSWORD}{ENTER}";
            else if (idx == 4)
            {
                if (string.IsNullOrWhiteSpace(_customSequenceBox.Text))
                    _customSequenceBox.Text = _controller.Edition.DefaultSequence(_controller.Preferences);
                _customSequenceBox.Focus();
                _customSequenceBox.SelectAll();
            }
            UpdatePreview();
        };
        _customSequenceBox.TextChanged += (_, _) => UpdatePreview();

        var modeGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("0.92*,16,1.08*"),
            Children =
            {
                new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("rules.target_field")), _fieldCombo } }
            }
        };
        var matchRadios = new StackPanel
        {
            Children =
            {
                UiControls.SectionLabel(I18n.Get("rules.match_mode")),
                UiControls.WithSemiTheme(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _exactRadio, _regexRadio } }
                }, "RadioButtonGroupBorder")
            }
        };
        Grid.SetColumn(matchRadios, 2);
        modeGrid.Children.Add(matchRadios);

        var windowCheckRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,10,*"),
            Children = { _checkWindowButton, _windowCheckStatus }
        };
        Grid.SetColumn(_windowCheckStatus, 2);

        var advanced = new Expander
        {
            Header = I18n.Get("rules.advanced_options"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 6,
                        Children =
                        {
                            UiControls.SectionLabel(I18n.Get("rules.custom_keystroke_sequence_optional")),
                            _sequencePresetCombo,
                            _customSequenceBox
                        }
                    },
                    new StackPanel
                    {
                        Children =
                        {
                            UiControls.SectionLabel(I18n.Get("rules.generated_desktop_uri_synced_never_match_bitwarden")),
                            _generatedUriBox
                        }
                    }
                }
            }
        };

        var formContent = new StackPanel
        {
            Spacing = 13,
            Margin = new Thickness(0, 0, 4, 0),
            Children =
            {
                _dragPad,
                _warningBanner,
                modeGrid,
                new StackPanel
                {
                    Spacing = 6,
                    Children = { UiControls.SectionLabel(I18n.Get("rules.match_value_regex_pattern")), _patternBox, _validationErrorText, windowCheckRow }
                },
                advanced
            }
        };

        var ruleFooter = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Children = { cancelBtn, _saveButton }
        };

        var bodyScroll = new ScrollViewer
        {
            Content = formContent,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            Title,
            I18n.Get("rules.bind_desktop_app_executable_or_window_title_prioritize"),
            body: bodyScroll,
            footer: ruleFooter,
            onClose: () => Close(null));

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || (_probePointer == null && !_ignoreEscapeUntilKeyUp)) return;
            e.Handled = true;
            _ignoreEscapeUntilKeyUp = true;
            StopDragProbe();
        }, RoutingStrategies.Tunnel);

        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) _ignoreEscapeUntilKeyUp = false;
        }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => _ignoreEscapeUntilKeyUp = false;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close(null);
            }
        };

        if (existingRule != null)
        {
            PopulateFromExistingRule(existingRule);
        }
        else if (initialWindow != null)
        {
            bool missingPrimaryIdentity = _platform == DesktopPlatform.MacOS
                ? (string.IsNullOrEmpty(initialWindow.BundleId) && string.IsNullOrEmpty(initialWindow.AppName))
                : string.IsNullOrEmpty(initialWindow.ExecutableName);
            ApplyInspectedWindow(new InspectedWindowInfo
            {
                Context = initialWindow,
                UnreadableFieldReason = missingPrimaryIdentity
                    ? I18n.Get("rules.could_not_read_target_app_identity_use_window")
                    : null
            });
        }
        else
        {
            UpdatePreview();
        }
    }

    private void OnDragProbePressed(object? sender, PointerPressedEventArgs e)
    {
        if (_probePointer != null || e.GetCurrentPoint(_dragPad).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        TargetOutline.Clear();
        UpdatePreview();
        _summaryBeforeProbe = _detectedSummaryText.Text;
        _probePointer = e.Pointer;
        e.Pointer.Capture(_dragPad);
        _dragPad.BorderBrush = UiPalette.Accent;
        _dragHintText.Text = I18n.Get("rules.detecting_move_cursor_over_target_window_release");
        e.Handled = true;
    }

    private void OnDragProbeMoved(object? sender, PointerEventArgs e)
    {
        if (_probePointer != e.Pointer) return;
        var inspected = _controller.Platform.WindowPlatform.InspectWindowAtCursor(_ignoredWindowHandles);
        TargetOutline.Update(inspected);
        if (inspected != null)
        {
            string appPart = GetPrimaryIdentityLabel(inspected.Context, I18n.Get("rules.unknown"));
            string titlePart = string.IsNullOrEmpty(inspected.Context.WindowTitle) ? I18n.Get("quick_access.untitled_window") : inspected.Context.WindowTitle;
            _detectedSummaryText.Text = $"{I18n.Get("rules.target")}: {appPart} / {titlePart}";
        }
        else
        {
            _detectedSummaryText.Text = I18n.Get("rules.move_cursor_onto_external_application_window");
        }
    }

    private void OnDragProbeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_probePointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        var inspected = _controller.Platform.WindowPlatform.InspectWindowAtCursor(_ignoredWindowHandles);
        StopDragProbe(inspected);

        if (inspected != null)
        {
            ApplyInspectedWindow(inspected);
        }
        else
        {
            _detectedSummaryText.Text = I18n.Get("rules.no_external_window_captured_drag_again_or_enter");
        }
        e.Handled = true;
    }

    private void StopDragProbe(InspectedWindowInfo? capturedWindow = null)
    {
        if (_probePointer is not { } pointer) return;
        _probePointer = null;
        if (pointer.Captured == _dragPad)
            pointer.Capture(null);
        TargetOutline.ConfirmCapture(capturedWindow);
        _dragPad.BorderBrush = UiPalette.AccentSoftBorder;
        _dragHintText.Text = I18n.Get("rules.press_hold_here_drag_cursor_onto_target_app");
        _detectedSummaryText.Text = _summaryBeforeProbe;
        _summaryBeforeProbe = null;
    }

    private void ApplyInspectedWindow(InspectedWindowInfo inspected)
    {
        _detectedContext = inspected.Context;
        string appPart = GetPrimaryIdentityLabel(inspected.Context, I18n.Get("rules.no_app_id"));
        string titlePart = string.IsNullOrEmpty(inspected.Context.WindowTitle) ? I18n.Get("rules.no_title") : inspected.Context.WindowTitle;
        _detectedSummaryText.Text = $"{I18n.Get("rules.captured")}: {appPart} / {titlePart}";

        if (inspected.Context.IsBrowser)
        {
            _warningText.Text = I18n.Format(
                "rules.browser_title_match_only",
                appPart);
            _warningBanner.IsVisible = true;
            SelectFieldOption(DesktopRuleField.Title);
        }
        else if (!string.IsNullOrEmpty(inspected.UnreadableFieldReason))
        {
            _warningText.Text = inspected.UnreadableFieldReason;
            _warningBanner.IsVisible = true;
            if (_platform == DesktopPlatform.MacOS)
            {
                if (!string.IsNullOrEmpty(inspected.Context.BundleId)) SelectFieldOption(DesktopRuleField.Bundle);
                else if (!string.IsNullOrEmpty(inspected.Context.AppName)) SelectFieldOption(DesktopRuleField.App);
                else if (!string.IsNullOrEmpty(inspected.Context.WindowTitle)) SelectFieldOption(DesktopRuleField.Title);
            }
            else if (string.IsNullOrEmpty(inspected.Context.ExecutableName) && !string.IsNullOrEmpty(inspected.Context.WindowTitle))
            {
                SelectFieldOption(DesktopRuleField.Title);
            }
        }
        else
        {
            _warningBanner.IsVisible = false;
            if (_platform == DesktopPlatform.MacOS)
                SelectFieldOption(!string.IsNullOrEmpty(inspected.Context.BundleId) ? DesktopRuleField.Bundle : DesktopRuleField.App);
            else
                SelectFieldOption(DesktopRuleField.Exe);
        }

        ApplyDetectedFieldToInputs(inspected.Context, convertToRegexAnchor: _regexRadio.IsChecked == true);
        UpdatePreview();
    }

    private string GetPrimaryIdentityLabel(WindowContext ctx, string fallback)
    {
        if (_platform == DesktopPlatform.MacOS)
        {
            if (!string.IsNullOrEmpty(ctx.BundleId)) return ctx.BundleId;
            if (!string.IsNullOrEmpty(ctx.AppName)) return ctx.AppName;
        }
        if (!string.IsNullOrEmpty(ctx.ExecutableName)) return ctx.ExecutableName;
        if (!string.IsNullOrEmpty(ctx.AppName)) return ctx.AppName;
        return fallback;
    }

    private void ApplyDetectedFieldToInputs(WindowContext ctx, bool convertToRegexAnchor)
    {
        string val = GetDetectedValueForSelectedField(ctx);
        if (!string.IsNullOrEmpty(val))
        {
            _patternBox.Text = convertToRegexAnchor
                ? "^" + System.Text.RegularExpressions.Regex.Escape(val) + "$"
                : val;
        }
    }

    private string GetDetectedValueForSelectedField(WindowContext ctx)
    {
        var field = (_fieldCombo.SelectedItem as FieldOption)?.Field ?? DesktopRuleField.Exe;
        return field switch
        {
            DesktopRuleField.Exe => ctx.ExecutableName,
            DesktopRuleField.Bundle => ctx.BundleId,
            DesktopRuleField.App => ctx.AppName,
            DesktopRuleField.Title => ctx.WindowTitle,
            _ => ctx.ExecutableName
        };
    }

    private void PopulateFromExistingRule(DesktopUriRule rule)
    {
        _suppressFieldAutoFill = true;
        try
        {
            SelectFieldOption(rule.Field == DesktopRuleField.Unspecified
                ? (_platform == DesktopPlatform.MacOS ? DesktopRuleField.Bundle : DesktopRuleField.Exe)
                : rule.Field);
            _exactRadio.IsChecked = rule.MatchKind == RuleMatchKind.Exact;
            _regexRadio.IsChecked = rule.MatchKind == RuleMatchKind.Regex;
            _patternBox.Text = rule.Value;

            if (!string.IsNullOrWhiteSpace(rule.CustomSequence))
            {
                string seq = rule.CustomSequence.Trim();
                if (string.Equals(seq, "{USERNAME}{TAB}{PASSWORD}{ENTER}", StringComparison.OrdinalIgnoreCase))
                {
                    _sequencePresetCombo.SelectedIndex = 1;
                }
                else if (string.Equals(seq, "{USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER}", StringComparison.OrdinalIgnoreCase))
                {
                    _sequencePresetCombo.SelectedIndex = 2;
                }
                else if (string.Equals(seq, "{PASSWORD}{ENTER}", StringComparison.OrdinalIgnoreCase))
                {
                    _sequencePresetCombo.SelectedIndex = 3;
                }
                else
                {
                    _sequencePresetCombo.SelectedIndex = 4;
                    _customSequenceBox.Text = seq;
                    _customSequenceBox.IsVisible = true;
                }
            }
        }
        finally
        {
            _suppressFieldAutoFill = false;
        }
        UpdatePreview();
    }

    private void SelectFieldOption(DesktopRuleField targetField)
    {
        for (int i = 0; i < _fieldCombo.Items.Count; i++)
        {
            if (_fieldCombo.Items[i] is FieldOption opt && opt.Field == targetField)
            {
                _fieldCombo.SelectedIndex = i;
                return;
            }
        }
    }

    private string? GetSelectedCustomSequence() => _sequencePresetCombo.SelectedIndex switch
    {
        1 => "{USERNAME}{TAB}{PASSWORD}{ENTER}",
        2 => "{USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER}",
        3 => "{PASSWORD}{ENTER}",
        4 => (_customSequenceBox.Text ?? string.Empty).Trim(),
        _ => null
    };

    private void UpdatePreview()
    {
        ResetWindowCheck();
        _checkWindowButton.IsEnabled = false;
        var selectedField = (_fieldCombo.SelectedItem as FieldOption)?.Field ?? DesktopRuleField.Exe;
        var matchKind = _regexRadio.IsChecked == true ? RuleMatchKind.Regex : RuleMatchKind.Exact;
        string pattern = (_patternBox.Text ?? string.Empty).Trim();
        string? customSeq = GetSelectedCustomSequence();

        _validationErrorText.IsVisible = false;

        if (!_controller.IsProActive &&
            (matchKind == RuleMatchKind.Regex || _sequencePresetCombo.SelectedIndex > 0))
        {
            _validationErrorText.Text = AppEdition.ProRequired;
            _validationErrorText.IsVisible = true;
            _generatedUriBox.Text = _existingRule?.RawUri ?? string.Empty;
            _saveButton.IsEnabled = false;
            return;
        }

        if (_detectedContext is { IsBrowser: true } && selectedField is DesktopRuleField.Exe or DesktopRuleField.Bundle or DesktopRuleField.App)
        {
            _validationErrorText.Text = I18n.Get("rules.browser_process_names_match_all_tabs_select_window");
            _validationErrorText.IsVisible = true;
            _generatedUriBox.Text = string.Empty;
            _saveButton.IsEnabled = false;
            return;
        }

        if (string.IsNullOrEmpty(pattern))
        {
            _generatedUriBox.Text = string.Empty;
            _saveButton.IsEnabled = false;
            return;
        }

        if (matchKind == RuleMatchKind.Regex && !DesktopUriRule.IsValidRegex(pattern, out var regexErr))
        {
            _validationErrorText.Text = I18n.Format("rules.invalid_regex_syntax", regexErr ?? string.Empty);
            _validationErrorText.IsVisible = true;
            _generatedUriBox.Text = string.Empty;
            _saveButton.IsEnabled = false;
            return;
        }

        if (_sequencePresetCombo.SelectedIndex == 4 && !AutoTypeSequence.TryValidateTemplate(customSeq, out var seqErr))
        {
            _validationErrorText.Text = seqErr ?? I18n.Get("rules.invalid_custom_keystroke_sequence");
            _validationErrorText.IsVisible = true;
            // Preserve the base desktop rule URI preview while the user edits an incomplete/invalid custom sequence
            _generatedUriBox.Text = DesktopUriRule.BuildUri(_platform, pattern, selectedField, matchKind, customSequence: null);
            _saveButton.IsEnabled = false;
            return;
        }

        string uri = DesktopUriRule.BuildUri(_platform, pattern, selectedField, matchKind, customSeq);
        _generatedUriBox.Text = uri;
        _saveButton.IsEnabled = true;
        _checkWindowButton.IsEnabled = _platform == _controller.Platform.WindowPlatform.Platform &&
            _platform is DesktopPlatform.Windows or DesktopPlatform.MacOS;
        if (!_checkWindowButton.IsEnabled)
            ShowWindowCheckStatus(I18n.Get("rules.check_window_platform_unavailable"), UiPalette.InkMuted);
    }

    private async Task CheckWindowsAsync()
    {
        if (!_checkWindowButton.IsEnabled || _probePointer != null ||
            !DesktopUriRule.TryParse(_generatedUriBox.Text, out var rule) || rule == null)
            return;

        TargetOutline.Clear();
        ResetWindowCheck();
        using var check = new CancellationTokenSource();
        _windowCheck = check;
        _checkWindowButton.IsEnabled = false;
        ShowWindowCheckStatus(I18n.Get("rules.checking_open_windows"), UiPalette.InkMuted);

        var windowPlatform = _controller.Platform.WindowPlatform;
        bool readTitles = rule.Field is DesktopRuleField.Title or DesktopRuleField.Unspecified;
        var token = check.Token;
        try
        {
            var result = await Task.Run(() =>
            {
                var windows = windowPlatform.ListVisibleWindows(readTitles, token);
                int matchCount = 0;
                InspectedWindowInfo? firstMatch = null;
                bool hasUnreadableTitle = false;
                foreach (var window in windows)
                {
                    token.ThrowIfCancellationRequested();
                    hasUnreadableTitle |= string.IsNullOrWhiteSpace(window.Context.WindowTitle);
                    if (window.Context.Platform == rule.Platform && window.Bounds is { Width: > 0, Height: > 0 } &&
                        CandidateRanker.EvaluateRuleAgainstWindow(rule, window.Context) != MatchTier.Unmatched)
                    {
                        matchCount++;
                        firstMatch ??= window;
                    }
                }
                return (FirstMatch: firstMatch, MatchCount: matchCount, HasUnreadableTitle: hasUnreadableTitle);
            }, token);
            token.ThrowIfCancellationRequested();

            if (result.FirstMatch is { } firstMatch)
            {
                _windowCheckOutline.ConfirmCapture(firstMatch);
                ShowWindowCheckStatus(I18n.Format("rules.matching_open_windows", result.MatchCount), UiPalette.EmeraldText);
            }
            else if (readTitles && _platform == DesktopPlatform.MacOS && result.HasUnreadableTitle &&
                _controller.Platform.CheckAccessibilityTrust?.Invoke() == false)
            {
                ShowWindowCheckStatus(I18n.Get("rules.no_matching_windows_check_mac_permission"), UiPalette.AmberText);
            }
            else
            {
                ShowWindowCheckStatus(I18n.Get("rules.no_matching_open_windows"), UiPalette.AmberText);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
                ShowWindowCheckStatus(I18n.Get("rules.check_window_failed"), UiPalette.DangerText);
        }
        finally
        {
            if (_windowCheck == check)
            {
                _windowCheck = null;
                _checkWindowButton.IsEnabled = true;
            }
        }
    }

    private void ResetWindowCheck()
    {
        _windowCheck?.Cancel();
        _windowCheck = null;
        _windowCheckOutline.Clear();
        _windowCheckStatus.IsVisible = false;
    }

    private void ShowWindowCheckStatus(string text, IBrush foreground)
    {
        _windowCheckStatus.Text = text;
        _windowCheckStatus.Foreground = foreground;
        _windowCheckStatus.IsVisible = true;
    }

    private void CommitRule()
    {
        if (!_saveButton.IsEnabled) return;
        string rawUri = _generatedUriBox.Text ?? string.Empty;
        if (DesktopUriRule.TryParse(rawUri, out var rule) && rule != null)
        {
            CreatedRule = rule;
            Close(rule);
        }
    }

    private static IReadOnlyList<FieldOption> GetPlatformFieldOptions(DesktopPlatform platform) => platform switch
    {
        DesktopPlatform.MacOS => new[]
        {
            new FieldOption(DesktopRuleField.Bundle, I18n.Get("rules.bundle_id")),
            new FieldOption(DesktopRuleField.App, I18n.Get("rules.app_display_name")),
            new FieldOption(DesktopRuleField.Title, I18n.Get("rules.full_window_title"))
        },
        DesktopPlatform.Linux => new[]
        {
            new FieldOption(DesktopRuleField.Exe, I18n.Get("rules.executable_name")),
            new FieldOption(DesktopRuleField.App, I18n.Get("rules.app_display_name")),
            new FieldOption(DesktopRuleField.Title, I18n.Get("rules.full_window_title"))
        },
        _ => new[]
        {
            new FieldOption(DesktopRuleField.Exe, I18n.Get("rules.exe_filename_preferred")),
            new FieldOption(DesktopRuleField.Title, I18n.Get("rules.window_title"))
        }
    };
}
