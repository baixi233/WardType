using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Core.Security;

namespace WardType.App.Views;

/// <summary>
/// Full-featured Login Entry Editor with built-in Password Generator, TOTP, Website URIs, and Desktop Auto-Type Rules.
/// </summary>
public sealed class EntryEditorDialog : Window
{
    private readonly AppController _controller;
    private LoginDetails _workingCopy;
    private readonly string? _entryId;
    private string _targetAccountId;
    private string? _expectedRevisionDate;
    private bool _hasLocalEdits;
    private bool _isApplyingExternalReload;
    private LoginDetails? _pendingSyncedDetails;
    private readonly Border _syncNoticeBanner;
    private readonly TextBlock _syncNoticeText;

    private readonly ComboBox? _accountCombo;
    private readonly TextBox _nameBox;
    private readonly ComboBox _folderCombo;
    private readonly CheckBox _favoriteCheck;
    private readonly TextBox _usernameBox;
    private readonly TextBox _passwordBox;
    private readonly TextBox _totpBox;
    private readonly TextBox _notesBox;
    private readonly StackPanel _customFieldsListPanel;
    private readonly TextBox _newFieldNameBox;
    private readonly TextBox _newFieldValueBox;
    private readonly CheckBox _newFieldHiddenCheck;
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

    private sealed record FolderChoice(string? Id, string Label);
    private sealed record AccountChoice(string Id, string Label);

    public LoginDetails? SavedEntry { get; private set; }

    public EntryEditorDialog(AppController controller, LoginDetails? existing, string? defaultAccountId = null)
    {
        _controller = controller;
        _entryId = existing?.Id;
        var unlockedAccounts = controller.UnlockedAccounts;
        _targetAccountId = existing != null
            ? existing.AccountId
            : (!string.IsNullOrWhiteSpace(defaultAccountId) && unlockedAccounts.Any(a => string.Equals(a.Id, defaultAccountId, StringComparison.OrdinalIgnoreCase))
                ? defaultAccountId!
                : (unlockedAccounts.FirstOrDefault()?.Id ?? controller.PrimaryAccount?.Id ?? WardType.Core.Configuration.AccountProfile.DefaultAccountId));

        _expectedRevisionDate = existing?.RevisionDate;
        _workingCopy = existing != null
            ? new LoginDetails
            {
                Id = existing.Id,
                AccountId = existing.AccountId,
                Name = existing.Name,
                Username = existing.Username,
                Password = existing.Password,
                Totp = existing.Totp,
                Notes = existing.Notes,
                Favorite = existing.Favorite,
                FolderId = existing.FolderId,
                FolderName = existing.FolderName,
                RevisionDate = existing.RevisionDate,
                WebsiteUris = new List<VaultUriEntry>(existing.WebsiteUris),
                DesktopRules = new List<DesktopUriRule>(existing.DesktopRules),
                CustomFields = new List<CustomFieldEntry>(existing.CustomFields)
            }
            : new LoginDetails { AccountId = _targetAccountId };

        Title = existing == null
            ? I18n.S("新建登录条目", "New Login Item")
            : I18n.S("编辑登录条目", "Edit Login Item");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 580;
        Height = 680;
        MinHeight = 520;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CanvasBg;

        _nameBox = new TextBox
        {
            Text = _workingCopy.Name,
            Watermark = I18n.S("例如：企业微信 / Steam / 财务系统", "e.g. WeChat / Steam / Finance ERP"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _nameBox.Classes.Add("clearButton");
        _folderCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 35 };
        _folderCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(FolderChoice.Label));

        if (existing == null && unlockedAccounts.Count > 1)
        {
            var accChoices = unlockedAccounts.Select(a => new AccountChoice(a.Id, $"{a.DisplayLabel}  ({a.Server})")).ToList();
            _accountCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 35,
                ItemsSource = accChoices,
                DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AccountChoice.Label))
            };
            int accIdx = accChoices.FindIndex(a => string.Equals(a.Id, _targetAccountId, StringComparison.OrdinalIgnoreCase));
            _accountCombo.SelectedIndex = accIdx >= 0 ? accIdx : 0;
            _accountCombo.SelectionChanged += (_, _) =>
            {
                if (_accountCombo.SelectedItem is AccountChoice chosen)
                {
                    _targetAccountId = chosen.Id;
                    _workingCopy.AccountId = chosen.Id;
                    PopulateFolderCombo(selectedFolderId: null);
                }
            };
        }

        PopulateFolderCombo(_workingCopy.FolderId);

        _favoriteCheck = new CheckBox { Content = I18n.S("设为收藏条目（优先排序）", "Favorite (prioritize in lists)"), IsChecked = _workingCopy.Favorite };
        _usernameBox = new TextBox
        {
            Text = _workingCopy.Username,
            Watermark = I18n.S("用户名 / 邮箱 / 手机号", "Username / Email / Phone"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        };
        _usernameBox.Classes.Add("clearButton");

        _passwordBox = UiControls.PasswordBox(
            I18n.S("登录密码", "Password"),
            height: 36,
            initialText: _workingCopy.Password);

        var genToggleBtn = UiControls.ActionButton(I18n.S("生成密码", "Generate"), UiIcons.Sparkles, padding: new Thickness(10, 6));

        _lengthSlider = new Slider { Minimum = 8, Maximum = 48, Value = 20, Width = 220 };
        _lengthSlider.Classes.Add("ToolTip");
        _lengthValueText = new TextBlock { Text = "20", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _genUpper = new CheckBox { Content = "A-Z", IsChecked = true };
        _genLower = new CheckBox { Content = "a-z", IsChecked = true };
        _genDigits = new CheckBox { Content = "0-9", IsChecked = true };
        _genSymbols = new CheckBox { Content = "!@#$", IsChecked = true };

        var regenNowBtn = UiControls.ActionButton(I18n.S("换一个", "Regenerate"), UiIcons.Refresh, primary: true, padding: new Thickness(12, 5));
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
            _passwordBox.RevealPassword = true;
        }

        _lengthSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
                _lengthValueText.Text = $"{(int)Math.Round(_lengthSlider.Value)}";
        };
        regenNowBtn.Click += (_, _) => FillGeneratedPassword();

        var sliderGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,10,*,10,Auto,10,Auto"),
            Children =
            {
                new TextBlock { Text = I18n.S("长度", "Length"), VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary }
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

        var passwordRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(_passwordBox, 0);
        Grid.SetColumn(genToggleBtn, 2);
        passwordRow.Children.Add(_passwordBox);
        passwordRow.Children.Add(genToggleBtn);

        _totpBox = UiControls.DisableImeAndBlockNonAscii(new TextBox
        {
            Text = _workingCopy.Totp,
            Watermark = I18n.S("Base32 密钥或 otpauth://totp/...（留空则无动态验证码）", "Base32 secret or otpauth://totp/... (optional)"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        });
        _totpBox.Classes.Add("clearButton");

        _rulesListPanel = new StackPanel { Spacing = 6 };
        var addRuleBtn = UiControls.ActionButton(I18n.S("添加 / 拖动捕获窗口规则…", "Add / Drag Window Rule…"), UiIcons.Crosshair, padding: new Thickness(12, 6));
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
                MarkDirty();
                RebuildRulesList();
            }
        };

        _websitesListPanel = new StackPanel { Spacing = 6 };
        _newWebsiteBox = new TextBox { Watermark = "https://example.com/login", Height = 34, CornerRadius = new CornerRadius(8) };
        var addWebBtn = UiControls.ActionButton(I18n.S("添加网址", "Add URI"), UiIcons.Plus, padding: new Thickness(12, 5));
        void AddWebsiteFromInput()
        {
            string raw = (_newWebsiteBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw)) return;
            _workingCopy.WebsiteUris.Add(new VaultUriEntry(raw, Match: null));
            _newWebsiteBox.Text = string.Empty;
            MarkDirty();
            RebuildWebsitesList();
        }
        addWebBtn.Click += (_, _) => AddWebsiteFromInput();
        _newWebsiteBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddWebsiteFromInput(); e.Handled = true; } };
        var addWebGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(_newWebsiteBox, 0);
        Grid.SetColumn(addWebBtn, 2);
        addWebGrid.Children.Add(_newWebsiteBox);
        addWebGrid.Children.Add(addWebBtn);

        _notesBox = new TextBox
        {
            Text = _workingCopy.Notes,
            Watermark = I18n.S("安全备注（随 Bitwarden 加密同步）", "Encrypted notes (synced with Bitwarden)"),
            AcceptsReturn = true,
            Height = 82,
            TextWrapping = TextWrapping.Wrap,
            CornerRadius = new CornerRadius(8)
        };
        _notesBox.Classes.Add("TextArea");

        _customFieldsListPanel = new StackPanel { Spacing = 6 };
        _newFieldNameBox = new TextBox { Watermark = I18n.S("字段名（如：企业编码 / 二级密码）", "Field Name (e.g. TenantID / PIN)"), Height = 34, CornerRadius = new CornerRadius(8) };
        _newFieldValueBox = new TextBox { Watermark = I18n.S("字段值", "Field Value"), Height = 34, CornerRadius = new CornerRadius(8) };
        _newFieldHiddenCheck = new CheckBox { Content = I18n.S("隐藏字段", "Hidden"), VerticalAlignment = VerticalAlignment.Center };
        _newFieldHiddenCheck.IsCheckedChanged += (_, _) =>
        {
            bool hidden = _newFieldHiddenCheck.IsChecked == true;
            _newFieldValueBox.PasswordChar = hidden ? '●' : '\0';
            InputMethod.SetIsInputMethodEnabled(_newFieldValueBox, !hidden);
        };
        var addFieldBtn = UiControls.ActionButton(I18n.S("添加自定义字段", "Add Custom Field"), UiIcons.Plus, padding: new Thickness(12, 5));
        void AddCustomFieldFromInput()
        {
            string fn = (_newFieldNameBox.Text ?? string.Empty).Trim();
            string fv = _newFieldValueBox.Text ?? string.Empty;
            if (string.IsNullOrEmpty(fn)) return;
            _workingCopy.CustomFields.Add(new CustomFieldEntry(fn, fv, _newFieldHiddenCheck.IsChecked == true ? 1 : 0));
            _newFieldNameBox.Text = string.Empty;
            _newFieldValueBox.Text = string.Empty;
            _newFieldHiddenCheck.IsChecked = false;
            MarkDirty();
            RebuildCustomFieldsList();
        }
        addFieldBtn.Click += (_, _) => AddCustomFieldFromInput();
        _newFieldValueBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddCustomFieldFromInput(); e.Handled = true; } };
        var addFieldGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("0.9*,8,*,8,Auto,8,Auto") };
        Grid.SetColumn(_newFieldNameBox, 0);
        Grid.SetColumn(_newFieldValueBox, 2);
        Grid.SetColumn(_newFieldHiddenCheck, 4);
        Grid.SetColumn(addFieldBtn, 6);
        addFieldGrid.Children.Add(_newFieldNameBox);
        addFieldGrid.Children.Add(_newFieldValueBox);
        addFieldGrid.Children.Add(_newFieldHiddenCheck);
        addFieldGrid.Children.Add(addFieldBtn);

        _errorText = new TextBlock
        {
            Foreground = UiPalette.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var cancelBtn = UiControls.ActionButton(I18n.S("取消", "Cancel"));
        cancelBtn.Click += (_, _) => Close(null);

        _saveBtn = UiControls.ActionButton(I18n.S("保存到保管库", "Save Item"), UiIcons.Vault, primary: true);
        _saveBtn.Click += async (_, _) => await SaveAsync();

        RebuildRulesList();
        RebuildWebsitesList();
        RebuildCustomFieldsList();

        var addRuleHolder = new Border { Child = addRuleBtn, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(addRuleHolder, 1);

        _syncNoticeText = new TextBlock
        {
            Text = I18n.S("检测到保管库已同步，该条目内容在远端已有更新。", "Vault sync detected newer remote changes for this item."),
            FontSize = 12.5,
            Foreground = UiPalette.AmberText,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var applySyncedBtn = UiControls.ActionButton(I18n.S("载入最新数据", "Load Latest"), UiIcons.Refresh, padding: new Thickness(10, 4));
        var syncNoticeGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto") };
        syncNoticeGrid.Children.Add(_syncNoticeText);
        Grid.SetColumn(applySyncedBtn, 2);
        syncNoticeGrid.Children.Add(applySyncedBtn);
        _syncNoticeBanner = new Border
        {
            Background = UiPalette.AmberBg,
            BorderBrush = UiPalette.AmberBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8),
            IsVisible = false,
            Child = syncNoticeGrid
        };
        applySyncedBtn.Click += (_, _) =>
        {
            if (_pendingSyncedDetails != null)
            {
                ApplySyncedDetails(_pendingSyncedDetails);
                _pendingSyncedDetails = null;
                _syncNoticeBanner.IsVisible = false;
            }
        };

        var primaryCardChildren = new StackPanel { Spacing = 11 };
        if (_accountCombo != null)
        {
            primaryCardChildren.Children.Add(new StackPanel
            {
                Children = { UiControls.SectionLabel(I18n.S("保存到保管库", "Target Vault")), _accountCombo }
            });
        }
        else if (controller.HasMultipleAccounts && controller.FindAccount(_targetAccountId) is { } targetAcc)
        {
            primaryCardChildren.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = I18n.S("所属保管库：", "Vault:"), FontSize = 12, Foreground = UiPalette.InkMuted, VerticalAlignment = VerticalAlignment.Center },
                    UiControls.SemiTag(targetAcc.DisplayLabel, targetAcc.BadgeColor, 11.5)
                }
            });
        }
        primaryCardChildren.Children.Add(new StackPanel { Children = { UiControls.SectionLabel(I18n.S("条目名称 *", "Item Name *")), _nameBox } });
        primaryCardChildren.Children.Add(new StackPanel { Children = { UiControls.SectionLabel(I18n.S("所属文件夹", "Folder")), _folderCombo } });
        primaryCardChildren.Children.Add(_favoriteCheck);
        primaryCardChildren.Children.Add(new StackPanel { Children = { UiControls.SectionLabel(I18n.S("用户名", "Username")), _usernameBox } });
        primaryCardChildren.Children.Add(new StackPanel { Spacing = 6, Children = { UiControls.SectionLabel(I18n.S("密码", "Password")), passwordRow, _generatorPanel } });
        primaryCardChildren.Children.Add(new StackPanel { Children = { UiControls.SectionLabel(I18n.S("两步验证码密钥 (TOTP)", "Authenticator Key (TOTP)")), _totpBox } });

        var scrollContent = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                _syncNoticeBanner,
                UiControls.Card(primaryCardChildren),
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
                                        new TextBlock { Text = I18n.S("桌面 Auto-Type 规则", "Desktop Auto-Type Rules"), FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkPrimary },
                                        new TextBlock { Text = I18n.S("以「永不匹配」保存在条目 URI 中，跨设备自动同步。", "Stored as 'Never Match' URIs and synced across devices."), FontSize = 11.5, Foreground = UiPalette.InkMuted }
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
                        new TextBlock { Text = I18n.S("自定义字段 (Custom Fields)", "Custom Fields"), FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkPrimary },
                        new TextBlock { Text = I18n.S("可在规则序列中使用 {FIELD:字段名} 自动输入", "Reference in custom sequences with {FIELD:FieldName}"), FontSize = 11.5, Foreground = UiPalette.InkMuted },
                        _customFieldsListPanel,
                        addFieldGrid
                    }
                }),
                UiControls.Card(new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock { Text = I18n.S("网站 URI（供浏览器扩展使用，原样保留匹配方式）", "Website URIs (Preserved for Browser Extension)"), FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkPrimary },
                        _websitesListPanel,
                        addWebGrid,
                        UiControls.SectionLabel(I18n.S("备注", "Notes")),
                        _notesBox
                    }
                })
            }
        };

        scrollContent.Margin = new Thickness(0, 0, 6, 8);
        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = scrollContent
        };

        var bottomBar = new StackPanel
        {
            Spacing = 8,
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

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            Title,
            subtitle: null,
            body: scroller,
            footer: bottomBar,
            onClose: () => Close(null));
        KeyDown += (_, e) => { if (e.Key == Key.Escape && _saveBtn.IsEnabled) Close(null); };

        _nameBox.TextChanged += (_, _) => MarkDirty();
        _folderCombo.SelectionChanged += (_, _) => MarkDirty();
        _favoriteCheck.IsCheckedChanged += (_, _) => MarkDirty();
        _usernameBox.TextChanged += (_, _) => MarkDirty();
        _passwordBox.TextChanged += (_, _) => MarkDirty();
        _totpBox.TextChanged += (_, _) => MarkDirty();
        _notesBox.TextChanged += (_, _) => MarkDirty();
        Opened += (_, _) => _controller.AccountLocked += OnAccountLocked;
        Closed += (_, _) => _controller.AccountLocked -= OnAccountLocked;

        if (!string.IsNullOrEmpty(_entryId))
        {
            _controller.VaultDataReloaded += OnVaultDataReloaded;
            Closed += (_, _) => _controller.VaultDataReloaded -= OnVaultDataReloaded;
        }
    }

    private void OnAccountLocked(string accountId)
    {
        if (!string.Equals(_targetAccountId, accountId, StringComparison.OrdinalIgnoreCase))
            return;

        _workingCopy = new LoginDetails();
        _pendingSyncedDetails = null;
        _usernameBox.Text = _passwordBox.Text = _totpBox.Text = _notesBox.Text = _newFieldValueBox.Text = string.Empty;
        _customFieldsListPanel.Children.Clear();
        Close(null);
    }

    private void PopulateFolderCombo(string? selectedFolderId)
    {
        _folderCombo.Items.Clear();
        _folderCombo.Items.Add(new FolderChoice(null, I18n.S("未分类", "No Folder")));
        int folderIdx = 0;
        foreach (var f in _controller.GetFoldersForAccount(_targetAccountId))
        {
            _folderCombo.Items.Add(new FolderChoice(f.Id, f.Name));
            if (!string.IsNullOrEmpty(selectedFolderId) && string.Equals(f.Id, selectedFolderId, StringComparison.Ordinal))
                folderIdx = _folderCombo.Items.Count - 1;
        }
        _folderCombo.SelectedIndex = folderIdx;
    }

    private void MarkDirty()
    {
        if (!_isApplyingExternalReload) _hasLocalEdits = true;
    }

    private async void OnVaultDataReloaded()
    {
        if (string.IsNullOrEmpty(_entryId) || !_saveBtn.IsEnabled) return;
        try
        {
            var latest = await _controller.LoadLoginDetailsAsync(_targetAccountId, _entryId, countsAsActivity: false);
            if (latest == null || !IsVisible) return;

            bool changed =
                !string.Equals(latest.RevisionDate, _expectedRevisionDate, StringComparison.Ordinal) ||
                !string.Equals(latest.Name, _workingCopy.Name, StringComparison.Ordinal) ||
                !string.Equals(latest.Username, _workingCopy.Username, StringComparison.Ordinal) ||
                !string.Equals(latest.Password, _workingCopy.Password, StringComparison.Ordinal) ||
                !string.Equals(latest.Totp, _workingCopy.Totp, StringComparison.Ordinal) ||
                !string.Equals(latest.Notes, _workingCopy.Notes, StringComparison.Ordinal) ||
                latest.Favorite != _workingCopy.Favorite ||
                !string.Equals(latest.FolderId, _workingCopy.FolderId, StringComparison.Ordinal);

            if (!changed) return;

            if (!_hasLocalEdits)
            {
                ApplySyncedDetails(latest);
            }
            else
            {
                _pendingSyncedDetails = latest;
                _syncNoticeBanner.IsVisible = true;
            }
        }
        catch
        {
            // Ignore transient reload errors while editing
        }
    }

    private void ApplySyncedDetails(LoginDetails latest)
    {
        _isApplyingExternalReload = true;
        try
        {
            _expectedRevisionDate = latest.RevisionDate;
            _workingCopy.Name = latest.Name;
            _workingCopy.Username = latest.Username;
            _workingCopy.Password = latest.Password;
            _workingCopy.Totp = latest.Totp;
            _workingCopy.Notes = latest.Notes;
            _workingCopy.Favorite = latest.Favorite;
            _workingCopy.FolderId = latest.FolderId;
            _workingCopy.FolderName = latest.FolderName;
            _workingCopy.RevisionDate = latest.RevisionDate;
            _workingCopy.WebsiteUris = new List<VaultUriEntry>(latest.WebsiteUris);
            _workingCopy.DesktopRules = new List<DesktopUriRule>(latest.DesktopRules);
            _workingCopy.CustomFields = new List<CustomFieldEntry>(latest.CustomFields);

            _nameBox.Text = latest.Name;
            _usernameBox.Text = latest.Username;
            _passwordBox.Text = latest.Password;
            _totpBox.Text = latest.Totp;
            _notesBox.Text = latest.Notes;
            _favoriteCheck.IsChecked = latest.Favorite;

            PopulateFolderCombo(latest.FolderId);

            RebuildRulesList();
            RebuildWebsitesList();
            RebuildCustomFieldsList();
            _hasLocalEdits = false;
        }
        finally
        {
            _isApplyingExternalReload = false;
        }
    }

    private void RebuildRulesList()
    {
        _rulesListPanel.Children.Clear();
        if (_workingCopy.DesktopRules.Count == 0)
        {
            _rulesListPanel.Children.Add(new TextBlock
            {
                Text = I18n.S("暂未绑定桌面应用规则。", "No desktop application rules bound yet."),
                FontSize = 12,
                Foreground = UiPalette.InkMuted
            });
            return;
        }

        foreach (var rule in _workingCopy.DesktopRules.ToList())
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,8,*,8,Auto") };
            row.Children.Add(UiControls.Pill(
                $"{rule.Platform.ToSchemeHost()} · {rule.FieldDisplayName}",
                UiPalette.BlueBg, UiPalette.BlueBorder, UiPalette.BlueText));

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock
            {
                Text = rule.Value + (rule.MatchKind == RuleMatchKind.Regex ? $"  [{I18n.S("正则", "Regex")}]" : ""),
                FontWeight = FontWeight.Medium,
                Foreground = UiPalette.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(rule.CustomSequence))
            {
                mid.Children.Add(new TextBlock
                {
                    Text = $"{I18n.S("序列", "Seq")}: {rule.CustomSequence}",
                    FontSize = 11,
                    Foreground = UiPalette.InkMuted
                });
            }
            Grid.SetColumn(mid, 2);
            row.Children.Add(mid);

            var editBtn = UiControls.ActionButton(I18n.S("编辑", "Edit"), UiIcons.Edit, padding: new Thickness(8, 3));
            editBtn.Click += async (_, _) =>
            {
                var handles = new HashSet<nint>();
                if (TryGetPlatformHandle()?.Handle is { } h && h != nint.Zero) handles.Add(h);
                if (Owner is Window ownerWin && ownerWin.TryGetPlatformHandle()?.Handle is { } oh && oh != nint.Zero) handles.Add(oh);

                var dlg = new RuleEditorDialog(_controller, initialWindow: null, parentWindowHandles: handles, existingRule: rule);
                var edited = await dlg.ShowDialog<DesktopUriRule?>(this);
                if (edited != null)
                {
                    int idx = _workingCopy.DesktopRules.IndexOf(rule);
                    if (idx >= 0)
                    {
                        _workingCopy.DesktopRules.RemoveAt(idx);
                        if (!_workingCopy.DesktopRules.Any(r => string.Equals(r.CanonicalUri, edited.CanonicalUri, StringComparison.Ordinal)))
                        {
                            _workingCopy.DesktopRules.Insert(idx, edited);
                        }
                        MarkDirty();
                        RebuildRulesList();
                    }
                }
            };

            var removeBtn = UiControls.ActionButton(I18n.S("移除", "Remove"), danger: true, padding: new Thickness(8, 3));
            removeBtn.Click += (_, _) =>
            {
                _workingCopy.DesktopRules.Remove(rule);
                MarkDirty();
                RebuildRulesList();
            };

            var actionBtns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { editBtn, removeBtn }
            };
            Grid.SetColumn(actionBtns, 4);
            row.Children.Add(actionBtns);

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
                Text = I18n.S("暂无网站 URI。", "No website URIs."),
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
            var del = UiControls.ActionButton(I18n.S("移除", "Remove"), padding: new Thickness(8, 3));
            del.Click += (_, _) =>
            {
                _workingCopy.WebsiteUris.Remove(web);
                MarkDirty();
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

    private void RebuildCustomFieldsList()
    {
        _customFieldsListPanel.Children.Clear();
        if (_workingCopy.CustomFields.Count == 0) return;

        foreach (var cf in _workingCopy.CustomFields.ToList())
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,8,*,8,Auto") };
            row.Children.Add(UiControls.Pill(
                cf.Type == 1 ? I18n.S("隐藏字段", "Hidden") : I18n.S("文本字段", "Text"),
                UiPalette.SubtleSurfaceBg, UiPalette.BorderStrong, UiPalette.InkSecondary, 10.5));

            var textCol = new TextBlock
            {
                Text = cf.Type == 1 ? $"{cf.Name}: ••••••••" : $"{cf.Name}: {cf.Value}",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = UiPalette.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(textCol, 2);
            row.Children.Add(textCol);

            var del = UiControls.ActionButton(I18n.S("移除", "Remove"), danger: true, padding: new Thickness(8, 3));
            del.Click += (_, _) =>
            {
                _workingCopy.CustomFields.Remove(cf);
                MarkDirty();
                RebuildCustomFieldsList();
            };
            Grid.SetColumn(del, 4);
            row.Children.Add(del);

            _customFieldsListPanel.Children.Add(new Border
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
            _errorText.Text = I18n.S("请输入条目名称。", "Please enter an item name.");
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

        string pendingField = (_newFieldNameBox.Text ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(pendingField))
        {
            _workingCopy.CustomFields.Add(new CustomFieldEntry(
                pendingField,
                _newFieldValueBox.Text ?? string.Empty,
                _newFieldHiddenCheck.IsChecked == true ? 1 : 0));
            _newFieldNameBox.Text = string.Empty;
            _newFieldValueBox.Text = string.Empty;
        }

        _workingCopy.Name = entryName;
        var chosenFolder = _folderCombo.SelectedItem as FolderChoice;
        _workingCopy.FolderId = chosenFolder?.Id;
        _workingCopy.FolderName = chosenFolder?.Id != null ? chosenFolder.Label : string.Empty;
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
            _workingCopy.AccountId = _targetAccountId;
            var saved = await _controller.SaveLoginDetailsAsync(_targetAccountId, _entryId, _workingCopy, _expectedRevisionDate);
            if (!IsVisible) return;
            if (saved != null)
            {
                SavedEntry = saved;
                Close(saved);
                return;
            }
            _errorText.Text = lastMsg ?? I18n.S("保存失败，请检查网络连接或同步后重试。", "Failed to save. Check your connection or sync first.");
            _errorText.IsVisible = true;
        }
        finally
        {
            _controller.StatusMessageChanged -= Capture;
            _saveBtn.IsEnabled = true;
        }
    }
}
