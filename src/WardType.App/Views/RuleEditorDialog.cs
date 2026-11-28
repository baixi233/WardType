using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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
/// Implements the Drag-to-Detect Crosshair + Live Regex / Exact Rule Preview &amp; URI Builder.
/// </summary>
public sealed class RuleEditorDialog : Window
{
    private readonly AppController _controller;
    private readonly DesktopPlatform _platform;
    private readonly ISet<nint> _ignoredWindowHandles;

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
    private readonly TextBox _sampleBox;
    private readonly Border _matchResultBadge;
    private readonly TextBlock _matchResultText;
    private readonly TextBox _generatedUriBox;
    private readonly ComboBox _sequencePresetCombo;
    private readonly TextBox _customSequenceBox;
    private readonly TextBlock _validationErrorText;
    private readonly Button _saveButton;

    private WindowContext? _detectedContext;
    private bool _isDraggingProbe;
    private bool _suppressFieldAutoFill;

    public DesktopUriRule? CreatedRule { get; private set; }

    private sealed record FieldOption(DesktopRuleField Field, string Label);

    public RuleEditorDialog(
        AppController controller,
        WindowContext? initialWindow = null,
        ISet<nint>? parentWindowHandles = null,
        DesktopUriRule? existingRule = null)
    {
        _controller = controller;
        _existingRule = existingRule;
        _platform = existingRule?.Platform ?? controller.Platform.WindowPlatform.Platform;
        _ignoredWindowHandles = parentWindowHandles != null
            ? new HashSet<nint>(parentWindowHandles)
            : new HashSet<nint>();

        Title = existingRule == null
            ? I18n.S("添加桌面 Auto-Type 匹配规则", "Add Desktop Auto-Type Rule")
            : I18n.S("编辑桌面匹配规则", "Edit Desktop Rule");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 620;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CanvasBg;

        Opened += (_, _) =>
        {
            var h = TryGetPlatformHandle()?.Handle ?? nint.Zero;
            if (h != nint.Zero) _ignoredWindowHandles.Add(h);
        };

        _dragHintText = new TextBlock
        {
            Text = I18n.S("按住此处不放，拖动鼠标到目标应用窗口上松开", "Press & hold here, drag cursor onto target app window, and release"),
            FontWeight = FontWeight.SemiBold,
            Foreground = UiPalette.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };

        _detectedSummaryText = new TextBlock
        {
            Text = I18n.S("尚未捕获窗口（可直接拖动上方瞄准器，或在下方手动填写）", "No window captured yet (drag crosshair above or enter manually below)"),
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
        _dragPad.PointerCaptureLost += (_, _) =>
        {
            if (!_isDraggingProbe) return;
            _isDraggingProbe = false;
            _dragPad.BorderBrush = UiPalette.AccentSoftBorder;
            _dragHintText.Text = I18n.S("按住此处不放，拖动鼠标到目标应用窗口上松开", "Press & hold here, drag cursor onto target app window, and release");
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

        _fieldCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 34 };
        foreach (var opt in GetPlatformFieldOptions(_platform))
            _fieldCombo.Items.Add(opt);
        _fieldCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(FieldOption.Label));
        _fieldCombo.SelectedIndex = 0;

        _exactRadio = new RadioButton { Content = I18n.S("精确匹配（推荐）", "Exact Match"), IsChecked = true, GroupName = "MatchMode" };
        UiControls.WithSemiTheme(_exactRadio, "ButtonRadioButton");
        _regexRadio = new RadioButton { Content = I18n.S("正则表达式 · Pro", "Regular Expression · Pro", "正規表示式 · Pro", "正規表現 · Pro"), GroupName = "MatchMode" };
        UiControls.WithSemiTheme(_regexRadio, "ButtonRadioButton");

        _patternBox = new TextBox
        {
            Watermark = I18n.S("例如：wechat.exe 或 ^财务系统.*", "e.g. wechat.exe or ^Finance.*"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _patternBox.Classes.Add("clearButton");

        _sampleBox = new TextBox
        {
            Watermark = I18n.S("输入或使用检测到的窗口属性值进行实时试匹配…", "Enter sample text to test matching live…"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _sampleBox.Classes.Add("clearButton");

        _matchResultText = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold };
        _matchResultBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 3),
            BorderThickness = new Thickness(1),
            Child = _matchResultText
        };

        _generatedUriBox = new TextBox
        {
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            FontSize = 12,
            Background = UiPalette.SubtleSurfaceBg,
            Height = 34,
            CornerRadius = new CornerRadius(8)
        };

        _sequencePresetCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 34 };
        _sequencePresetCombo.Items.Add(I18n.Format(
            "默认（跟随全局：{0}）",
            "Default (Global: {0})",
            _controller.Edition.DefaultSequence(_controller.Preferences)));
        _sequencePresetCombo.Items.Add(I18n.S("自动提交登录（{USERNAME}{TAB}{PASSWORD}{ENTER}）", "Auto-Submit ({USERNAME}{TAB}{PASSWORD}{ENTER})"));
        _sequencePresetCombo.Items.Add(I18n.S("两步登录（{USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER}）", "Two-Step Login ({USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER})"));
        _sequencePresetCombo.Items.Add(I18n.S("仅密码并回车（{PASSWORD}{ENTER}）", "Password + Enter ({PASSWORD}{ENTER})"));
        _sequencePresetCombo.Items.Add(I18n.S("自定义按键序列 · Pro", "Custom Keystroke Sequence · Pro", "自訂按鍵序列 · Pro", "カスタムキーシーケンス · Pro"));
        _sequencePresetCombo.SelectedIndex = 0;

        _customSequenceBox = new TextBox
        {
            Watermark = I18n.S("{USERNAME}{TAB}{FIELD:企业编码}{TAB}{PASSWORD}{ENTER}",
                "{USERNAME}{TAB}{FIELD:TenantCode}{TAB}{PASSWORD}{ENTER}",
                "{USERNAME}{TAB}{FIELD:企業代碼}{TAB}{PASSWORD}{ENTER}",
                "{USERNAME}{TAB}{FIELD:企業コード}{TAB}{PASSWORD}{ENTER}"),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
            Height = 34,
            CornerRadius = new CornerRadius(8),
            IsVisible = false
        };

        _validationErrorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        cancelBtn.Click += (_, _) => Close(null);

        _saveButton = UiControls.ActionButton(I18n.S("保存桌面规则", "Save Desktop Rule"), UiIcons.Bolt, primary: true);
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
                string sample = GetDetectedValueForSelectedField(_detectedContext);
                if (!string.IsNullOrEmpty(sample))
                    _patternBox.Text = sample;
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
        _sampleBox.TextChanged += (_, _) => UpdatePreview();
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
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("匹配字段", "Target Field")), _fieldCombo } }
            }
        };
        var matchRadios = new StackPanel
        {
            Children =
            {
                UiControls.SectionLabel(I18n.S("匹配方式", "Match Mode")),
                UiControls.WithSemiTheme(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _exactRadio, _regexRadio } }
                }, "RadioButtonGroupBorder")
            }
        };
        Grid.SetColumn(matchRadios, 2);
        modeGrid.Children.Add(matchRadios);

        var previewHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { UiControls.SectionLabel(I18n.S("试匹配样本（可修改文本测试边界情况）", "Sample Input (Editable for Live Preview)")) }
        };
        Grid.SetColumn(_matchResultBadge, 1);
        previewHeader.Children.Add(_matchResultBadge);

        var advanced = new Expander
        {
            Header = I18n.S("高级选项", "Advanced Options", "進階選項", "詳細オプション"),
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
                            UiControls.SectionLabel(I18n.S("专属按键序列（可选）", "Custom Keystroke Sequence (Optional)")),
                            _sequencePresetCombo,
                            _customSequenceBox
                        }
                    },
                    new StackPanel
                    {
                        Children =
                        {
                            UiControls.SectionLabel(I18n.S("生成的桌面规则 URI（以「永不匹配」随 Bitwarden 加密同步）", "Generated Desktop URI (Synced with 'Never Match' in Bitwarden)")),
                            _generatedUriBox
                        }
                    }
                }
            }
        };

        var mainCard = UiControls.Card(new StackPanel
        {
            Spacing = 13,
            Children =
            {
                _dragPad,
                _warningBanner,
                modeGrid,
                new StackPanel { Children = { UiControls.SectionLabel(I18n.S("匹配值 / 正则表达式", "Match Value / Regex Pattern")), _patternBox } },
                new StackPanel { Spacing = 5, Children = { previewHeader, _sampleBox } },
                advanced,
                _validationErrorText
            }
        });

        var ruleFooter = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Children = { cancelBtn, _saveButton }
        };

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            Title,
            I18n.S(
                "绑定桌面应用的 EXE 身份或窗口标题，按快捷键时自动将该条目置顶推荐。",
                "Bind desktop app executable or window title to prioritize this login in Quick Access."),
            body: mainCard,
            footer: ruleFooter,
            onClose: () => Close(null));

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
                    ? I18n.S("无法读取目标应用标识，请使用窗口标题或手动填写。", "Could not read target app identity; use Window Title or enter manually.")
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
        if (!e.GetCurrentPoint(_dragPad).Properties.IsLeftButtonPressed) return;
        _isDraggingProbe = true;
        e.Pointer.Capture(_dragPad);
        _dragPad.BorderBrush = UiPalette.Accent;
        _dragHintText.Text = I18n.S("正在探测… 将指针移到目标应用窗口上松开鼠标！", "Detecting… Move cursor over target window and release!");
        e.Handled = true;
    }

    private void OnDragProbeMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDraggingProbe) return;
        var inspected = _controller.Platform.WindowPlatform.InspectWindowAtCursor(_ignoredWindowHandles);
        if (inspected != null)
        {
            string appPart = GetPrimaryIdentityLabel(inspected.Context, I18n.S("未知进程", "Unknown"));
            string titlePart = string.IsNullOrEmpty(inspected.Context.WindowTitle) ? I18n.S("无标题窗口", "Untitled") : inspected.Context.WindowTitle;
            _detectedSummaryText.Text = $"{I18n.S("当前瞄准", "Target")}: {appPart}  ·  {titlePart}";
        }
        else
        {
            _detectedSummaryText.Text = I18n.S("请移动到 WardType 以外的目标软件窗口…", "Move cursor onto an external application window…");
        }
    }

    private void OnDragProbeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingProbe) return;
        _isDraggingProbe = false;
        e.Pointer.Capture(null);
        _dragPad.BorderBrush = UiPalette.AccentSoftBorder;
        _dragHintText.Text = I18n.S("按住此处不放，拖动鼠标到目标应用窗口上松开", "Press & hold here, drag cursor onto target app window, and release");

        var inspected = _controller.Platform.WindowPlatform.InspectWindowAtCursor(_ignoredWindowHandles);
        if (inspected != null)
        {
            ApplyInspectedWindow(inspected);
        }
        else
        {
            _detectedSummaryText.Text = I18n.S("未捕获到外部应用窗口（可重试拖动，或直接在下方输入）。", "No external window captured (drag again or enter manually below).");
        }
        e.Handled = true;
    }

    private void ApplyInspectedWindow(InspectedWindowInfo inspected)
    {
        _detectedContext = inspected.Context;
        string appPart = GetPrimaryIdentityLabel(inspected.Context, I18n.S("（未读取到应用标识）", "(No App ID)"));
        string titlePart = string.IsNullOrEmpty(inspected.Context.WindowTitle) ? I18n.S("（无窗口标题）", "(No Title)") : inspected.Context.WindowTitle;
        _detectedSummaryText.Text = $"{I18n.S("已捕获", "Captured")}: {appPart}  ·  {titlePart}";

        if (inspected.Context.IsBrowser)
        {
            _warningText.Text = I18n.Format(
                "检测到浏览器进程（{0}）。网页登录建议继续使用 Bitwarden 浏览器扩展按网址填充；WardType 不会按浏览器应用身份泛化匹配，已自动切换为「窗口标题」。",
                "Detected browser ({0}). Use the Bitwarden browser extension for websites; switched target field to Window Title.",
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
        _sampleBox.Text = val;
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
            _sampleBox.Text = rule.Value;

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
        var selectedField = (_fieldCombo.SelectedItem as FieldOption)?.Field ?? DesktopRuleField.Exe;
        var matchKind = _regexRadio.IsChecked == true ? RuleMatchKind.Regex : RuleMatchKind.Exact;
        string pattern = (_patternBox.Text ?? string.Empty).Trim();
        string sample = _sampleBox.Text ?? string.Empty;
        string? customSeq = GetSelectedCustomSequence();

        _validationErrorText.IsVisible = false;

        if (!_controller.IsProActive &&
            (matchKind == RuleMatchKind.Regex || _sequencePresetCombo.SelectedIndex > 0 ||
             (_existingRule != null && AppEdition.IsProRule(_existingRule))))
        {
            SetMatchBadge("Pro", UiPalette.SubtleSurfaceBg, UiPalette.BorderStrong, UiPalette.InkMuted);
            _validationErrorText.Text = AppEdition.ProRequired;
            _validationErrorText.IsVisible = true;
            _generatedUriBox.Text = _existingRule?.RawUri ?? string.Empty;
            _saveButton.IsEnabled = false;
            return;
        }

        if (_detectedContext is { IsBrowser: true } && selectedField is DesktopRuleField.Exe or DesktopRuleField.Bundle or DesktopRuleField.App)
        {
            SetMatchBadge(I18n.S("浏览器 EXE 不参与应用匹配", "Browser EXE Ignored"), UiPalette.AmberBg, UiPalette.AmberBorder, UiPalette.AmberText);
            _validationErrorText.Text = I18n.S(
                "浏览器进程名代表整个浏览器，请改选「窗口标题」或使用官方浏览器扩展。",
                "Browser process names match all tabs. Select 'Window Title' or use the browser extension.");
            _validationErrorText.IsVisible = true;
            _generatedUriBox.Text = string.Empty;
            _saveButton.IsEnabled = false;
            return;
        }

        if (string.IsNullOrEmpty(pattern))
        {
            SetMatchBadge(I18n.S("等待输入规则值", "Enter Pattern"), UiPalette.SubtleSurfaceBg, UiPalette.BorderStrong, UiPalette.InkMuted);
            _generatedUriBox.Text = string.Empty;
            _saveButton.IsEnabled = false;
            return;
        }

        if (matchKind == RuleMatchKind.Regex && !DesktopUriRule.IsValidRegex(pattern, out var regexErr))
        {
            SetMatchBadge(I18n.S("正则无效", "Invalid Regex"), UiPalette.DangerBg, UiPalette.DangerBorder, UiPalette.DangerText);
            _validationErrorText.Text = I18n.Format("正则表达式语法错误：{0}", "Invalid regex syntax: {0}", regexErr ?? string.Empty);
            _validationErrorText.IsVisible = true;
            _generatedUriBox.Text = string.Empty;
            _saveButton.IsEnabled = false;
            return;
        }

        if (_sequencePresetCombo.SelectedIndex == 4 && !AutoTypeSequence.TryValidateTemplate(customSeq, out var seqErr))
        {
            SetMatchBadge(I18n.S("序列语法有误", "Invalid Sequence"), UiPalette.DangerBg, UiPalette.DangerBorder, UiPalette.DangerText);
            _validationErrorText.Text = seqErr ?? I18n.S("自定义填充序列无效。", "Invalid custom keystroke sequence.");
            _validationErrorText.IsVisible = true;
            // Preserve the base desktop rule URI preview while the user edits an incomplete/invalid custom sequence
            _generatedUriBox.Text = DesktopUriRule.BuildUri(_platform, pattern, selectedField, matchKind, customSequence: null);
            _saveButton.IsEnabled = false;
            return;
        }

        string uri = DesktopUriRule.BuildUri(_platform, pattern, selectedField, matchKind, customSeq);
        _generatedUriBox.Text = uri;
        _saveButton.IsEnabled = true;

        if (string.IsNullOrEmpty(sample))
        {
            SetMatchBadge(I18n.S("输入样本可预览命中", "Enter Sample"), UiPalette.SubtleSurfaceBg, UiPalette.BorderStrong, UiPalette.InkMuted);
        }
        else
        {
            bool ignoreCase = selectedField is DesktopRuleField.Exe or DesktopRuleField.Bundle;
            bool matched = DesktopUriRule.EvaluateText(sample, pattern, matchKind, ignoreCase);
            if (matched)
                SetMatchBadge(I18n.S("✓ 样本匹配命中", "✓ Matched"), UiPalette.EmeraldBg, UiPalette.EmeraldBorder, UiPalette.EmeraldText);
            else
                SetMatchBadge(I18n.S("✕ 样本未命中", "✕ No Match"), UiPalette.AmberBg, UiPalette.AmberBorder, UiPalette.AmberText);
        }
    }

    private void SetMatchBadge(string text, IBrush bg, IBrush border, IBrush fg)
    {
        _matchResultText.Text = text;
        _matchResultText.Foreground = fg;
        _matchResultBadge.Background = bg;
        _matchResultBadge.BorderBrush = border;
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
            new FieldOption(DesktopRuleField.Bundle, I18n.S("Bundle ID（应用包标识）", "Bundle ID")),
            new FieldOption(DesktopRuleField.App, I18n.S("应用显示名称", "App Display Name")),
            new FieldOption(DesktopRuleField.Title, I18n.S("完整窗口标题", "Window Title"))
        },
        DesktopPlatform.Linux => new[]
        {
            new FieldOption(DesktopRuleField.Exe, I18n.S("可执行文件名", "Executable Name")),
            new FieldOption(DesktopRuleField.App, I18n.S("应用显示名称", "App Display Name")),
            new FieldOption(DesktopRuleField.Title, I18n.S("完整窗口标题", "Window Title"))
        },
        _ => new[]
        {
            new FieldOption(DesktopRuleField.Exe, I18n.S("应用 EXE 文件名（推荐）", "EXE Filename (Preferred)")),
            new FieldOption(DesktopRuleField.Title, I18n.S("窗口标题", "Window Title"))
        }
    };
}
