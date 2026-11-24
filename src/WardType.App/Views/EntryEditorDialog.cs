using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Core.Security;

namespace WardType.App.Views;

/// <summary>
/// Full-featured Login Entry Editor with:
/// - Built-in cryptographic Password Generator drawer
/// - TOTP secret / otpauth:// field
/// - Website URIs preservation &amp; editing
/// - Desktop Auto-Type Rules list with Drag-to-Detect Rule Editor launch
/// - Dual-device optimistic concurrency revision tracking
/// </summary>
public sealed class EntryEditorDialog : Window
{
    private readonly AppController _controller;
    private readonly LoginDetails _workingCopy;
    private readonly string? _entryId;
    private readonly string? _expectedRevisionDate;

    private readonly TextBox _nameBox;
    private readonly CheckBox _favoriteCheck;
    private readonly TextBox _usernameBox;
    private readonly TextBox _passwordBox;
    private readonly TextBox _totpBox;
    private readonly TextBox _notesBox;
    private readonly StackPanel _websitesListPanel;
    private readonly TextBox _newWebsiteBox;
    private readonly StackPanel _rulesListPanel;
    private readonly Border _generatorPanel;
    private readonly Slider _lengthSlider;
    private readonly TextBlock _lengthValueText;
    private readonly CheckBox _genUpper;
    private readonly CheckBox _genLower;
    private readonly CheckBox _genDigits;
    private readonly CheckBox _genSymbols;
    private readonly TextBlock _errorText;
    private readonly Button _saveBtn;
    private bool _passwordRevealed;

    public LoginDetails? SavedEntry { get; private set; }

    public EntryEditorDialog(AppController controller, LoginDetails? existing)
    {
        _controller = controller;
        _entryId = existing?.Id;
        _expectedRevisionDate = existing?.RevisionDate;
        _workingCopy = existing != null
            ? new LoginDetails
            {
                Id = existing.Id,
                Name = existing.Name,
                Username = existing.Username,
                Password = existing.Password,
                Totp = existing.Totp,
                Notes = existing.Notes,
                Favorite = existing.Favorite,
                RevisionDate = existing.RevisionDate,
                WebsiteUris = new List<VaultUriEntry>(existing.WebsiteUris),
                DesktopRules = new List<DesktopUriRule>(existing.DesktopRules),
                CustomFields = new List<CustomFieldEntry>(existing.CustomFields)
            }
            : new LoginDetails();

        Title = existing == null ? "新建登录条目" : "编辑登录条目";
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 580;
        Height = 680;
        MinHeight = 520;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CanvasBg;

        _nameBox = new TextBox { Text = _workingCopy.Name, Watermark = "例如：企业微信 / Steam / 财务系统", Height = 36, CornerRadius = new CornerRadius(8) };
        _favoriteCheck = new CheckBox { Content = "设为收藏条目（优先排序）", IsChecked = _workingCopy.Favorite };
        _usernameBox = new TextBox { Text = _workingCopy.Username, Watermark = "用户名 / 邮箱 / 手机号", Height = 36, CornerRadius = new CornerRadius(8) };

        _passwordBox = new TextBox
        {
            Text = _workingCopy.Password,
            PasswordChar = '●',
            Watermark = "登录密码",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };

        var revealBtn = UiControls.ActionButton("显示", UiIcons.Eye, padding: new Thickness(10, 6));
        revealBtn.Click += (_, _) =>
        {
            _passwordRevealed = !_passwordRevealed;
            _passwordBox.PasswordChar = _passwordRevealed ? '\0' : '●';
        };

        var genToggleBtn = UiControls.ActionButton("生成密码", UiIcons.Sparkles, padding: new Thickness(10, 6));

        // Built-in Password Generator Drawer
        _lengthSlider = new Slider { Minimum = 8, Maximum = 48, Value = 20, Width = 220 };
        _lengthValueText = new TextBlock { Text = "20 位", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _genUpper = new CheckBox { Content = "A-Z", IsChecked = true };
        _genLower = new CheckBox { Content = "a-z", IsChecked = true };
        _genDigits = new CheckBox { Content = "0-9", IsChecked = true };
        _genSymbols = new CheckBox { Content = "!@#$", IsChecked = true };

        var regenNowBtn = UiControls.ActionButton("换一个", UiIcons.Refresh, primary: true, padding: new Thickness(12, 5));
        void FillGeneratedPassword()
        {
            string pwd = PasswordGenerator.Generate(new PasswordGeneratorOptions(
                Length: (int)Math.Round(_lengthSlider.Value),
                Uppercase: _genUpper.IsChecked == true,
                Lowercase: _genLower.IsChecked == true,
                Digits: _genDigits.IsChecked == true,
                Symbols: _genSymbols.IsChecked == true,
                AvoidAmbiguous: true));
            _passwordBox.Text = pwd;
            _passwordRevealed = true;
            _passwordBox.PasswordChar = '\0';
        }

        _lengthSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
                _lengthValueText.Text = $"{(int)Math.Round(_lengthSlider.Value)} 位";
        };
        regenNowBtn.Click += (_, _) => FillGeneratedPassword();

        var sliderGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto,10,Auto"),
            Children =
            {
                new TextBlock { Text = "长度", VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary }
            }
        };
        Grid.SetColumn(_lengthSlider, 2);
        Grid.SetColumn(_lengthValueText, 4);
        Grid.SetColumn(regenNowBtn, 6);
        sliderGrid.Children.Add(_lengthSlider);
        sliderGrid.Children.Add(_lengthValueText);
        sliderGrid.Children.Add(regenNowBtn);

        _generatorPanel = new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            IsVisible = false,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    sliderGrid,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 16,
                        Children = { _genUpper, _genLower, _genDigits, _genSymbols }
                    }
                }
            }
        };

        genToggleBtn.Click += (_, _) =>
        {
            _generatorPanel.IsVisible = !_generatorPanel.IsVisible;
            if (_generatorPanel.IsVisible && string.IsNullOrEmpty(_passwordBox.Text))
                FillGeneratedPassword();
        };

        var passwordRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,8,Auto,8,Auto")
        };
        Grid.SetColumn(_passwordBox, 0);
        Grid.SetColumn(revealBtn, 2);
        Grid.SetColumn(genToggleBtn, 4);
        passwordRow.Children.Add(_passwordBox);
        passwordRow.Children.Add(revealBtn);
        passwordRow.Children.Add(genToggleBtn);

        _totpBox = new TextBox
        {
            Text = _workingCopy.Totp,
            Watermark = "Base32 密钥或 otpauth://totp/...（留空则无动态验证码）",
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };

        // Desktop Rules Editor Section
        _rulesListPanel = new StackPanel { Spacing = 6 };
        var addRuleBtn = UiControls.ActionButton("添加 / 拖动捕获窗口规则…", UiIcons.Crosshair, padding: new Thickness(12, 6));
        addRuleBtn.Click += async (_, _) =>
        {
            var handles = new HashSet<nint>();
            if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) handles.Add(h);
            if (Owner is Window ownerWin && ownerWin.TryGetPlatformHandle()?.Handle is { } oh && oh != nint.Zero) handles.Add(oh);

            var dlg = new RuleEditorDialog(_controller, initialWindow: null, parentWindowHandles: handles);
            var created = await dlg.ShowDialog<DesktopUriRule?>(this);
            if (created != null && !_workingCopy.DesktopRules.Any(r => r.CanonicalUri == created.CanonicalUri))
            {
                _workingCopy.DesktopRules.Add(created);
                RebuildRulesList();
            }
        };

        // Website URIs Section
        _websitesListPanel = new StackPanel { Spacing = 6 };
        _newWebsiteBox = new TextBox { Watermark = "https://example.com/login", Height = 34, CornerRadius = new CornerRadius(8) };
        var addWebBtn = UiControls.ActionButton("添加网址", UiIcons.Plus, padding: new Thickness(12, 5));
        addWebBtn.Click += (_, _) =>
        {
            string raw = (_newWebsiteBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw)) return;
            _workingCopy.WebsiteUris.Add(new VaultUriEntry(raw, Match: null));
            _newWebsiteBox.Text = string.Empty;
            RebuildWebsitesList();
        };
        var addWebGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(_newWebsiteBox, 0);
        Grid.SetColumn(addWebBtn, 2);
        addWebGrid.Children.Add(_newWebsiteBox);
        addWebGrid.Children.Add(addWebBtn);

        _notesBox = new TextBox
        {
            Text = _workingCopy.Notes,
            Watermark = "安全备注（随 Bitwarden 加密同步）",
            AcceptsReturn = true,
            Height = 76,
            TextWrapping = TextWrapping.Wrap,
            CornerRadius = new CornerRadius(8)
        };

        _errorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var cancelBtn = UiControls.ActionButton("取消");
        cancelBtn.Click += (_, _) => Close(null);

        _saveBtn = UiControls.ActionButton("保存到保管库", UiIcons.Vault, primary: true);
        _saveBtn.Click += async (_, _) => await SaveAsync();

        RebuildRulesList();
        RebuildWebsitesList();

        var addRuleHolder = new Border { Child = addRuleBtn, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(addRuleHolder, 1);

        var scrollContent = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                UiControls.Card(new StackPanel
                {
                    Spacing = 11,
                    Children =
                    {
                        new StackPanel { Children = { UiControls.SectionLabel("条目名称 *"), _nameBox } },
                        _favoriteCheck,
                        new StackPanel { Children = { UiControls.SectionLabel("用户名"), _usernameBox } },
                        new StackPanel { Spacing = 6, Children = { UiControls.SectionLabel("密码"), passwordRow, _generatorPanel } },
                        new StackPanel { Children = { UiControls.SectionLabel("两步验证码密钥 (TOTP)"), _totpBox } }
                    }
                }),
                UiControls.Card(new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                            Children =
                            {
                                new StackPanel
                                {
                                    Children =
                                    {
                                        new TextBlock { Text = "桌面 Auto-Type 规则", FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkPrimary },
                                        new TextBlock { Text = "以「永不匹配」保存在条目 URI 中，跨设备自动同步。", FontSize = 11.5, Foreground = UiPalette.InkMuted }
                                    }
                                },
                                addRuleHolder
                            }
                        },
                        _rulesListPanel
                    }
                }),
                UiControls.Card(new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock { Text = "网站 URI（供浏览器扩展使用，原样保留匹配方式）", FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkPrimary },
                        _websitesListPanel,
                        addWebGrid,
                        UiControls.SectionLabel("备注"),
                        _notesBox
                    }
                })
            }
        };

        var rootGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(20)
        };

        rootGrid.Children.Add(new TextBlock
        {
            Text = Title,
            FontSize = 18,
            FontWeight = FontWeight.Bold,
            Foreground = UiPalette.InkPrimary,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var scroller = new ScrollViewer { Content = scrollContent, Padding = new Thickness(0, 0, 6, 0) };
        Grid.SetRow(scroller, 1);
        rootGrid.Children.Add(scroller);

        var bottomBar = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                _errorText,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10,
                    Children = { cancelBtn, _saveBtn }
                }
            }
        };
        Grid.SetRow(bottomBar, 2);
        rootGrid.Children.Add(bottomBar);

        Content = rootGrid;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(null); };
    }

    private void RebuildRulesList()
    {
        _rulesListPanel.Children.Clear();
        if (_workingCopy.DesktopRules.Count == 0)
        {
            _rulesListPanel.Children.Add(new TextBlock
            {
                Text = "暂未绑定桌面应用规则。",
                FontSize = 12,
                Foreground = UiPalette.InkMuted
            });
            return;
        }

        foreach (var rule in _workingCopy.DesktopRules.ToList())
        {
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,8,*,8,Auto")
            };
            row.Children.Add(UiControls.Pill(
                $"{rule.Platform.ToSchemeHost()} · {rule.FieldDisplayName}",
                UiPalette.BlueBg, UiPalette.BlueBorder, UiPalette.BlueText));

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock
            {
                Text = rule.Value + (rule.MatchKind == RuleMatchKind.Regex ? "  [正则]" : ""),
                FontWeight = FontWeight.Medium,
                Foreground = UiPalette.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(rule.CustomSequence))
            {
                mid.Children.Add(new TextBlock
                {
                    Text = $"序列：{rule.CustomSequence}",
                    FontSize = 11,
                    Foreground = UiPalette.InkMuted
                });
            }
            Grid.SetColumn(mid, 2);
            row.Children.Add(mid);

            var removeBtn = UiControls.ActionButton("移除", danger: true, padding: new Thickness(8, 3));
            removeBtn.Click += (_, _) =>
            {
                _workingCopy.DesktopRules.Remove(rule);
                RebuildRulesList();
            };
            Grid.SetColumn(removeBtn, 4);
            row.Children.Add(removeBtn);

            _rulesListPanel.Children.Add(new Border
            {
                Background = UiPalette.SubtleSurfaceBg,
                BorderBrush = UiPalette.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7),
                Child = row
            });
        }
    }

    private void RebuildWebsitesList()
    {
        _websitesListPanel.Children.Clear();
        if (_workingCopy.WebsiteUris.Count == 0)
        {
            _websitesListPanel.Children.Add(new TextBlock
            {
                Text = "暂无网站 URI。",
                FontSize = 12,
                Foreground = UiPalette.InkMuted
            });
            return;
        }

        foreach (var web in _workingCopy.WebsiteUris.ToList())
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
            row.Children.Add(new TextBlock
            {
                Text = web.Uri,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = UiPalette.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var del = UiControls.ActionButton("移除", padding: new Thickness(8, 3));
            del.Click += (_, _) =>
            {
                _workingCopy.WebsiteUris.Remove(web);
                RebuildWebsitesList();
            };
            Grid.SetColumn(del, 2);
            row.Children.Add(del);

            _websitesListPanel.Children.Add(new Border
            {
                Background = UiPalette.SubtleSurfaceBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 5),
                Child = row
            });
        }
    }

    private async Task SaveAsync()
    {
        string entryName = (_nameBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(entryName))
        {
            _errorText.Text = "请输入条目名称。";
            _errorText.IsVisible = true;
            _nameBox.Focus();
            return;
        }

        string pendingWeb = (_newWebsiteBox.Text ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(pendingWeb))
        {
            _workingCopy.WebsiteUris.Add(new VaultUriEntry(pendingWeb, null));
            _newWebsiteBox.Text = string.Empty;
        }

        _workingCopy.Name = entryName;
        _workingCopy.Favorite = _favoriteCheck.IsChecked == true;
        _workingCopy.Username = _usernameBox.Text ?? string.Empty;
        _workingCopy.Password = _passwordBox.Text ?? string.Empty;
        _workingCopy.Totp = (_totpBox.Text ?? string.Empty).Trim();
        _workingCopy.Notes = _notesBox.Text ?? string.Empty;

        _saveBtn.IsEnabled = false;
        _errorText.IsVisible = false;
        string? lastMsg = null;
        void Capture(string m) => lastMsg = m;
        _controller.StatusMessageChanged += Capture;

        try
        {
            var saved = await _controller.SaveLoginDetailsAsync(_entryId, _workingCopy, _expectedRevisionDate);
            if (saved != null)
            {
                SavedEntry = saved;
                Close(saved);
                return;
            }
            _errorText.Text = lastMsg ?? "保存失败，请检查网络连接或同步后重试。";
            _errorText.IsVisible = true;
        }
        finally
        {
            _controller.StatusMessageChanged -= Capture;
            _saveBtn.IsEnabled = true;
        }
    }
}
