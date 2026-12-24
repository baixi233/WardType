using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
    private int _editingWebsiteIndex = -1;
    private TextBox? _editingWebsiteBox;
    private readonly StackPanel _rulesListPanel;
    private readonly Border _generatorPanel;
    private readonly Slider _lengthSlider;
    private readonly TextBlock _lengthValueText;
    private readonly CheckBox _genUpper;
    private readonly CheckBox _genLower;
    private readonly CheckBox _genDigits;
    private readonly CheckBox _genSymbols;
    private readonly TextBlock _errorText;
    private readonly Button _cancelBtn;
    private readonly Button _saveBtn;
    private bool _isSubmitting;
    private bool _allowClose;

    private sealed record FolderChoice(string? Id, string Label);
    private sealed record AccountChoice(string Id, string Label);

    public LoginDetails? SavedEntry { get; private set; }

    /// <summary>True while the dialog holds edits the user has not saved yet.</summary>
    internal bool HasUnsavedEdits => _hasLocalEdits;

    /// <summary>
    /// Shows why an action was refused inside this dialog. The editor is modal, so a notice on the
    /// shell behind it would be hidden; the message has to appear where the user is looking.
    /// </summary>
    internal void ShowBlockingNotice(string message)
    {
        _errorText.Text = message;
        _errorText.IsVisible = true;
        _errorText.BringIntoView();
    }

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
            ? I18n.Get("shortcuts.vault.new_entry.title")
            : I18n.Get("entry.edit_login_item");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 580;
        Height = 680;
        MinHeight = 520;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiPalette.CanvasBg;

        _nameBox = UiControls.Accessible(new TextBox
        {
            Text = _workingCopy.Name,
            Watermark = I18n.Get("entry.e_g_wechat_steam_finance_erp"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.entry_name"));
        _nameBox.Classes.Add("clearButton");
        _folderCombo = UiControls.Accessible(
            new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Height = 35 },
            I18n.Get("vault.folder"));
        _folderCombo.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(FolderChoice.Label));

        if (existing == null && unlockedAccounts.Count > 1)
        {
            var accChoices = unlockedAccounts.Select(a => new AccountChoice(a.Id, $"{a.DisplayLabel}  ({a.Server})")).ToList();
            _accountCombo = UiControls.Accessible(new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 35,
                ItemsSource = accChoices,
                DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AccountChoice.Label))
            }, I18n.Get("a11y.select_account"));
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

        _favoriteCheck = new CheckBox { Content = I18n.Get("entry.favorite_prioritize_in_lists"), IsChecked = _workingCopy.Favorite };
        _usernameBox = UiControls.Accessible(new TextBox
        {
            Text = _workingCopy.Username,
            Watermark = I18n.Get("entry.username_email_phone"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.entry_username"));
        _usernameBox.Classes.Add("clearButton");

        _passwordBox = UiControls.PasswordBox(
            I18n.Get("entry.login_password"),
            height: 36,
            initialText: _workingCopy.Password);

        var genToggleBtn = UiControls.ActionButton(I18n.Get("entry.generate"), UiIcons.Shuffle, padding: new Thickness(10, 6));

        _lengthSlider = new Slider { Minimum = 8, Maximum = 48, Value = 20, Width = 220 };
        _lengthSlider.Classes.Add("ToolTip");
        _lengthValueText = new TextBlock { Text = "20", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _genUpper = new CheckBox { Content = "A-Z", IsChecked = true };
        _genLower = new CheckBox { Content = "a-z", IsChecked = true };
        _genDigits = new CheckBox { Content = "0-9", IsChecked = true };
        _genSymbols = new CheckBox { Content = "!@#$", IsChecked = true };

        var regenNowBtn = UiControls.ActionButton(I18n.Get("entry.regenerate"), UiIcons.Refresh, primary: true, padding: new Thickness(12, 5));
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
                new TextBlock { Text = I18n.Get("entry.length"), VerticalAlignment = VerticalAlignment.Center, Foreground = UiPalette.InkSecondary }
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

        _totpBox = UiControls.DisableImeAndBlockNonAscii(UiControls.Accessible(new TextBox
        {
            Text = _workingCopy.Totp,
            Watermark = I18n.Get("entry.base32_secret_or_otpauth_totp_optional"),
            Height = 36,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.totp_secret")));
        _totpBox.Classes.Add("clearButton");

        _rulesListPanel = new StackPanel { Spacing = 6 };
        var addRuleBtn = UiControls.ActionButton(I18n.Get("entry.add_drag_window_rule"), UiIcons.Crosshair, padding: new Thickness(12, 6));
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
        _newWebsiteBox = UiControls.Accessible(
            new TextBox { Watermark = "https://example.com/login", Height = 34, CornerRadius = new CornerRadius(8) },
            I18n.Get("a11y.entry_uri"));
        var addWebBtn = UiControls.ActionButton(I18n.Get("entry.add_uri"), UiIcons.Plus, padding: new Thickness(12, 5));
        void AddWebsiteFromInput()
        {
            string raw = (_newWebsiteBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw)) return;
            if (_editingWebsiteIndex >= 0)
                CommitWebsiteEdit(cancelIfEmpty: true);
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

        _notesBox = UiControls.Accessible(new TextBox
        {
            Text = _workingCopy.Notes,
            Watermark = I18n.Get("entry.encrypted_notes_synced_with_bitwarden"),
            AcceptsReturn = true,
            Height = 82,
            TextWrapping = TextWrapping.Wrap,
            CornerRadius = new CornerRadius(8)
        }, I18n.Get("a11y.entry_notes"));
        _notesBox.Classes.Add("TextArea");

        _customFieldsListPanel = new StackPanel { Spacing = 6 };
        _newFieldNameBox = UiControls.Accessible(new TextBox { Watermark = I18n.Get("vault.field_name_e_g_tenantid_pin"), Height = 34, CornerRadius = new CornerRadius(8) }, I18n.Get("a11y.custom_field_name"));
        _newFieldValueBox = UiControls.Accessible(new TextBox { Watermark = I18n.Get("vault.field_value"), Height = 34, CornerRadius = new CornerRadius(8) }, I18n.Get("a11y.custom_field_value"));
        _newFieldHiddenCheck = new CheckBox { Content = I18n.Get("vault.hidden"), VerticalAlignment = VerticalAlignment.Center };
        _newFieldHiddenCheck.IsCheckedChanged += (_, _) =>
        {
            bool hidden = _newFieldHiddenCheck.IsChecked == true;
            _newFieldValueBox.PasswordChar = hidden ? '●' : '\0';
            InputMethod.SetIsInputMethodEnabled(_newFieldValueBox, !hidden);
        };
        var addFieldBtn = UiControls.ActionButton(I18n.Get("vault.add_custom_field"), UiIcons.Plus, padding: new Thickness(12, 5));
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

        _cancelBtn = UiControls.ActionButton(I18n.Get("cli.cancel"));
        _cancelBtn.Click += (_, _) =>
        {
            if (!_isSubmitting) Close(null);
        };

        _saveBtn = UiControls.ActionButton(I18n.Get("entry.save_item"), UiIcons.Vault, primary: true);
        _saveBtn.Click += async (_, _) => await SaveAsync();

        RebuildRulesList();
        RebuildWebsitesList();
        RebuildCustomFieldsList();

        var addRuleHolder = new Border { Child = addRuleBtn, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(addRuleHolder, 1);

        _syncNoticeText = new TextBlock
        {
            Text = I18n.Get("settings.vault_sync_detected_newer_remote_changes_item"),
            FontSize = 12.5,
            Foreground = UiPalette.AmberText,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var applySyncedBtn = UiControls.ActionButton(I18n.Get("settings.load_latest"), UiIcons.Refresh, padding: new Thickness(10, 4));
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
                Children = { UiControls.SectionLabel(I18n.Get("entry.target_vault")), _accountCombo }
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
                    new TextBlock { Text = I18n.Get("accounts.vault"), FontSize = 12, Foreground = UiPalette.InkMuted, VerticalAlignment = VerticalAlignment.Center },
                    UiControls.SemiTag(targetAcc.DisplayLabel, targetAcc.BadgeColor, 11.5)
                }
            });
        }
        primaryCardChildren.Children.Add(new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("entry.item_name")), _nameBox } });
        primaryCardChildren.Children.Add(new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("vault.folder")), _folderCombo } });
        primaryCardChildren.Children.Add(_favoriteCheck);
        primaryCardChildren.Children.Add(new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("vault.username")), _usernameBox } });
        primaryCardChildren.Children.Add(new StackPanel { Spacing = 6, Children = { UiControls.SectionLabel(I18n.Get("vault.password")), passwordRow, _generatorPanel } });
        primaryCardChildren.Children.Add(new StackPanel { Children = { UiControls.SectionLabel(I18n.Get("entry.authenticator_key_totp")), _totpBox } });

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
                                        new TextBlock { Text = I18n.Get("entry.desktop_auto_type_rules"), FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkPrimary },
                                        new TextBlock { Text = I18n.Get("entry.stored_as_never_match_uris_synced_across_devices"), FontSize = 11.5, Foreground = UiPalette.InkMuted }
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
                        new TextBlock { Text = I18n.Get("vault.custom_fields"), FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkPrimary },
                        new TextBlock { Text = I18n.Get("vault.reference_custom_sequences_field_fieldname"), FontSize = 11.5, Foreground = UiPalette.InkMuted },
                        _customFieldsListPanel,
                        addFieldGrid
                    }
                }),
                UiControls.Card(new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock { Text = I18n.Get("entry.website_uris_preserved_browser_extension"), FontWeight = FontWeight.SemiBold, Foreground = UiPalette.InkPrimary },
                        _websitesListPanel,
                        addWebGrid,
                        UiControls.SectionLabel(I18n.Get("entry.notes")),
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
                    Children = { _cancelBtn, _saveBtn }
                }
            }
        };

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            Title,
            subtitle: null,
            body: scroller,
            footer: bottomBar,
            onClose: () =>
            {
                if (!_isSubmitting) Close(null);
            });
        Closing += (_, e) =>
        {
            if (_isSubmitting && !_allowClose)
                e.Cancel = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_isSubmitting && _saveBtn.IsEnabled)
            {
                e.Handled = true;
                Close(null);
            }
        };

        _nameBox.TextChanged += (_, _) => MarkDirty();
        _folderCombo.SelectionChanged += (_, _) => MarkDirty();
        _favoriteCheck.IsCheckedChanged += (_, _) => MarkDirty();
        _usernameBox.TextChanged += (_, _) => MarkDirty();
        _passwordBox.TextChanged += (_, _) => MarkDirty();
        _totpBox.TextChanged += (_, _) => MarkDirty();
        _notesBox.TextChanged += (_, _) => MarkDirty();
        _newWebsiteBox.TextChanged += (_, _) => MarkDirty();
        _newFieldNameBox.TextChanged += (_, _) => MarkDirty();
        _newFieldValueBox.TextChanged += (_, _) => MarkDirty();
        // Reset any initial template/selection events raised while the dialog finishes loading.
        Loaded += (_, _) => _hasLocalEdits = false;
        UiControls.TrackActivity(this, _controller.TouchActivity);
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
        _allowClose = true;
        Close(null);
    }

    private void PopulateFolderCombo(string? selectedFolderId)
    {
        bool previousSuppression = _isApplyingExternalReload;
        _isApplyingExternalReload = true;
        try
        {
            _folderCombo.Items.Clear();
            _folderCombo.Items.Add(new FolderChoice(null, I18n.Get("vault.no_folder")));
            int folderIdx = 0;
            foreach (var f in _controller.GetFoldersForAccount(_targetAccountId))
            {
                _folderCombo.Items.Add(new FolderChoice(f.Id, f.Name));
                if (!string.IsNullOrEmpty(selectedFolderId) && string.Equals(f.Id, selectedFolderId, StringComparison.Ordinal))
                    folderIdx = _folderCombo.Items.Count - 1;
            }
            _folderCombo.SelectedIndex = folderIdx;
        }
        finally
        {
            _isApplyingExternalReload = previousSuppression;
        }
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
                !string.Equals(latest.FolderId, _workingCopy.FolderId, StringComparison.Ordinal) ||
                !latest.WebsiteUris.SequenceEqual(_workingCopy.WebsiteUris) ||
                !latest.DesktopRules.SequenceEqual(_workingCopy.DesktopRules) ||
                !latest.CustomFields.SequenceEqual(_workingCopy.CustomFields);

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
            _editingWebsiteIndex = -1;
            _editingWebsiteBox = null;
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
                Text = I18n.Get("entry.no_desktop_application_rules_bound_yet"),
                FontSize = 12,
                Foreground = UiPalette.InkMuted
            });
            return;
        }

        foreach (var rule in _workingCopy.DesktopRules.ToList())
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,8,*,8,Auto") };
            row.Children.Add(UiControls.Pill(
                $"{rule.Platform.ToSchemeHost()} / {rule.FieldDisplayName}",
                UiPalette.BlueBg, UiPalette.BlueBorder, UiPalette.BlueText));

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock
            {
                Text = rule.Value + (rule.MatchKind == RuleMatchKind.Regex ? $"  [{I18n.Get("vault.regex")}]" : ""),
                FontWeight = FontWeight.Medium,
                Foreground = UiPalette.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(rule.CustomSequence))
            {
                mid.Children.Add(new TextBlock
                {
                    Text = $"{I18n.Get("entry.seq")}: {rule.CustomSequence}",
                    FontSize = 11,
                    Foreground = UiPalette.InkMuted
                });
            }
            Grid.SetColumn(mid, 2);
            row.Children.Add(mid);

            var editBtn = UiControls.ActionButton(I18n.Get("common.edit"), UiIcons.Edit, padding: new Thickness(8, 3));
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
                        bool duplicate = _workingCopy.DesktopRules
                            .Where((_, i) => i != idx)
                            .Any(r => string.Equals(r.CanonicalUri, edited.CanonicalUri, StringComparison.Ordinal));
                        if (duplicate)
                        {
                            _errorText.Text = I18n.Get("entry.duplicate_desktop_rule");
                            _errorText.IsVisible = true;
                        }
                        else
                        {
                            _workingCopy.DesktopRules[idx] = edited;
                            _errorText.IsVisible = false;
                            MarkDirty();
                            RebuildRulesList();
                        }
                    }
                }
            };

            var removeBtn = UiControls.ActionButton(I18n.Get("vault.remove"), danger: true, padding: new Thickness(8, 3));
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

    private void CommitWebsiteEdit(bool cancelIfEmpty = false)
    {
        if (_editingWebsiteIndex < 0 || _editingWebsiteIndex >= _workingCopy.WebsiteUris.Count || _editingWebsiteBox == null)
        {
            CancelWebsiteEdit();
            return;
        }

        string trimmed = (_editingWebsiteBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            if (cancelIfEmpty)
                CancelWebsiteEdit();
            else
                _editingWebsiteBox.Focus();
            return;
        }

        var existing = _workingCopy.WebsiteUris[_editingWebsiteIndex];
        if (!string.Equals(trimmed, existing.Uri, StringComparison.Ordinal))
        {
            _workingCopy.WebsiteUris[_editingWebsiteIndex] = existing with { Uri = trimmed };
            MarkDirty();
        }

        _editingWebsiteIndex = -1;
        _editingWebsiteBox = null;
        RebuildWebsitesList();
    }

    private void CancelWebsiteEdit()
    {
        _editingWebsiteIndex = -1;
        _editingWebsiteBox = null;
        RebuildWebsitesList();
    }

    private void RebuildWebsitesList()
    {
        _websitesListPanel.Children.Clear();
        _editingWebsiteBox = null;
        if (_workingCopy.WebsiteUris.Count == 0)
        {
            _websitesListPanel.Children.Add(new TextBlock
            {
                Text = I18n.Get("entry.no_website_uris"),
                FontSize = 12,
                Foreground = UiPalette.InkMuted
            });
            return;
        }

        for (int i = 0; i < _workingCopy.WebsiteUris.Count; i++)
        {
            int index = i;
            var web = _workingCopy.WebsiteUris[i];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };

            if (i == _editingWebsiteIndex)
            {
                var editBox = UiControls.Accessible(
                    new TextBox
                    {
                        Text = web.Uri,
                        Height = 34,
                        CornerRadius = new CornerRadius(8)
                    },
                    I18n.Get("a11y.entry_uri"));
                _editingWebsiteBox = editBox;
                editBox.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        e.Handled = true;
                        CommitWebsiteEdit();
                    }
                    else if (e.Key == Key.Escape)
                    {
                        e.Handled = true;
                        CancelWebsiteEdit();
                    }
                };

                var saveWebBtn = UiControls.ActionButton(I18n.Get("common.save"), primary: true, padding: new Thickness(10, 3));
                saveWebBtn.Click += (_, _) => CommitWebsiteEdit();
                var cancelWebBtn = UiControls.ActionButton(I18n.Get("common.cancel"), padding: new Thickness(8, 3));
                cancelWebBtn.Click += (_, _) => CancelWebsiteEdit();

                var editActions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { saveWebBtn, cancelWebBtn }
                };

                Grid.SetColumn(editBox, 0);
                Grid.SetColumn(editActions, 2);
                row.Children.Add(editBox);
                row.Children.Add(editActions);

                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_editingWebsiteBox, editBox))
                    {
                        editBox.Focus();
                        editBox.SelectAll();
                    }
                });
            }
            else
            {
                var uriText = new SelectableTextBlock
                {
                    Text = web.Uri,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = UiPalette.InkPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                ToolTip.SetTip(uriText, web.Uri);

                var editBtn = UiControls.ActionButton(I18n.Get("common.edit"), UiIcons.Edit, padding: new Thickness(8, 3));
                editBtn.Click += (_, _) =>
                {
                    _editingWebsiteIndex = index;
                    RebuildWebsitesList();
                };

                var del = UiControls.ActionButton(I18n.Get("vault.remove"), danger: true, padding: new Thickness(8, 3));
                del.Click += (_, _) =>
                {
                    if (_editingWebsiteIndex >= 0)
                    {
                        _editingWebsiteIndex = -1;
                        _editingWebsiteBox = null;
                    }
                    _workingCopy.WebsiteUris.RemoveAt(index);
                    MarkDirty();
                    RebuildWebsitesList();
                };

                var actionBtns = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { editBtn, del }
                };

                Grid.SetColumn(uriText, 0);
                Grid.SetColumn(actionBtns, 2);
                row.Children.Add(uriText);
                row.Children.Add(actionBtns);
            }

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
                cf.Type == 1 ? I18n.Get("vault.hidden") : I18n.Get("vault.text"),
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

            var del = UiControls.ActionButton(I18n.Get("vault.remove"), danger: true, padding: new Thickness(8, 3));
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
        if (_isSubmitting) return;
        string entryName = (_nameBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(entryName))
        {
            _errorText.Text = I18n.Get("entry.please_enter_an_item_name");
            _errorText.IsVisible = true;
            _nameBox.Focus();
            return;
        }

        if (_editingWebsiteIndex >= 0)
            CommitWebsiteEdit(cancelIfEmpty: true);

        string pendingWeb = (_newWebsiteBox.Text ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(pendingWeb))
        {
            _workingCopy.WebsiteUris.Add(new VaultUriEntry(pendingWeb, null));
            _newWebsiteBox.Text = string.Empty;
            RebuildWebsitesList();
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
            _newFieldHiddenCheck.IsChecked = false;
            RebuildCustomFieldsList();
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

        _isSubmitting = true;
        _saveBtn.IsEnabled = false;
        _cancelBtn.IsEnabled = false;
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
                _allowClose = true;
                Close(saved);
                return;
            }
            _errorText.Text = lastMsg ?? I18n.Get("entry.failed_save_check_connection_or_sync_first");
            _errorText.IsVisible = true;
        }
        finally
        {
            _controller.StatusMessageChanged -= Capture;
            _isSubmitting = false;
            _saveBtn.IsEnabled = true;
            _cancelBtn.IsEnabled = true;
        }
    }
}
