using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using WardType.App.UI;
using WardType.Core.Localization;
using WardType.Pro.Licensing;

namespace WardType.App.Services;

internal sealed partial class ProEdition
{
    private Expander CreateLicenseCard(AppController controller)
    {
        bool activationAvailable = _licenses.Current.Status != LicenseStatus.Unconfigured;
        var state = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var key = new TextBox
        {
            Watermark = I18n.Get("pro.paste_activation_key"),
            PasswordChar = '●',
            MaxLength = OfflineLicenseVerifier.MaxKeyLength
        };
        var activate = UiControls.ActionButton(I18n.Get("pro.activate"), primary: true);
        activate.Margin = new Thickness(0, 2, 8, 2);
        var import = UiControls.ActionButton(I18n.Get("pro.import_activation_key"));
        import.Margin = new Thickness(0, 2, 0, 2);
        var deactivate = UiControls.ActionButton(
            I18n.Get("pro.deactivate_on_this_device"), borderless: true);
        var detailsHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        detailsHeader.Children.Add(state);
        Grid.SetColumn(deactivate, 2);
        detailsHeader.Children.Add(deactivate);

        var headline = new TextBlock
        {
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var licenseAction = new TextBlock
        {
            Foreground = UiPalette.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        headline.Margin = new Thickness(0, 0, 12, 0);
        var licenseHeader = new WrapPanel { Children = { headline, licenseAction } };

        var licenseRequest = BuildLicenseRequest(message, activationAvailable);
        var activationForm = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = activationAvailable ? new StackPanel
            {
                Spacing = 10,
                Children = { licenseRequest, key, new WrapPanel { Children = { activate, import } } }
            } : null
        };
        bool? wasActive = null;

        void Refresh(bool resetForm = false)
        {
            var current = _licenses.Current;
            bool isActive = current.Status == LicenseStatus.Valid;
            if (wasActive != isActive || resetForm)
            {
                activationForm.Header = isActive
                    ? I18n.Get("pro.replace_activation_key")
                    : I18n.Get("pro.activate_wardtype_pro");
                activationForm.IsExpanded = !isActive;
                wasActive = isActive;
            }
            headline.Text = isActive
                ? I18n.Get("pro.wardtype_pro_active")
                : "WardType Pro · Free";
            licenseAction.Text = activationAvailable && !isActive
                ? I18n.Get("pro.activate_pro")
                : I18n.Get("pro.manage_license");
            state.Text = Describe(current);
            if (current.UpdatesUntil is { } updatesUntil)
            {
                state.Text += " · " + I18n.Format("pro.updates_through", updatesUntil);
                if (current.MaskedEmail != null)
                    state.Text += " · " + current.MaskedEmail;
            }
            activate.IsEnabled = activationAvailable && !string.IsNullOrWhiteSpace(key.Text);
            deactivate.IsVisible = current.Status is LicenseStatus.Valid or LicenseStatus.UpdatesExpired or
                LicenseStatus.Invalid or LicenseStatus.WrongMachine or LicenseStatus.MachineUnavailable;
        }

        async Task ChangeAsync(Func<LicenseResult> change, LicenseStatus expected)
        {
            LicenseResult? result = null;
            bool changed = await controller.TryChangeEditionAsync(() =>
            {
                result = change();
                return result.Status == expected;
            });

            if (changed)
                key.Text = string.Empty;
            message.IsVisible = !changed;
            message.Text = result != null ? Describe(result) : I18n.Get("pro.wait_current_operation_finish_try_again");
            Refresh(resetForm: changed);
        }

        key.TextChanged += (_, _) => Refresh();
        activate.Click += async (_, _) => await ChangeAsync(() => _licenses.Activate(key.Text ?? ""), LicenseStatus.Valid);
        import.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(import)?.StorageProvider is not { CanOpen: true } storage)
                return;

            try
            {
                var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = I18n.Get("pro.import_wardtype_activation_key")
                });
                if (files.Count == 0) return;

                using var file = files[0];
                using var reader = new StreamReader(await file.OpenReadAsync());
                char[] buffer = new char[OfflineLicenseVerifier.MaxKeyLength + 1];
                int count = await reader.ReadBlockAsync(buffer.AsMemory());
                string imported = new(buffer, 0, count);
                await ChangeAsync(() => _licenses.Activate(imported), LicenseStatus.Valid);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                message.Text = Describe(new(LicenseStatus.StorageError));
                message.IsVisible = true;
            }
        };
        deactivate.Click += async (_, _) => await ChangeAsync(_licenses.Deactivate, LicenseStatus.Inactive);
        Refresh();

        return new Expander
        {
            Header = licenseHeader,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    detailsHeader,
                    activationAvailable ? activationForm : licenseRequest,
                    message
                }
            }
        };
    }

    private static Control BuildLicenseRequest(TextBlock message, bool activationAvailable)
    {
        string? machineCode = MachineCode.Local;
        var row = new WrapPanel();
        var panel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                UiControls.SectionLabel(I18n.Get("pro.machine_code")),
                new TextBox
                {
                    Text = machineCode ?? I18n.Get("pro.machine_code_unavailable"),
                    IsReadOnly = true
                }
            }
        };

        var copy = UiControls.ActionButton(I18n.Get("pro.copy_machine_code"));
        copy.IsEnabled = machineCode != null;
        copy.Click += async (_, _) =>
        {
            if (machineCode == null || TopLevel.GetTopLevel(copy)?.Clipboard is not { } clipboard)
                return;
            try
            {
                await clipboard.SetTextAsync(machineCode);
                message.Text = I18n.Get("pro.copied_to_clipboard");
            }
            catch (Exception ex)
            {
                message.Text = ex.Message;
            }
            message.IsVisible = true;
        };
        row.Children.Add(copy);

        if (activationAvailable)
        {
            panel.Children.Add(new TextBlock
            {
                Text = I18n.Get("pro.have_machine_code_ready_when_requesting_license_paste"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        panel.Children.Add(row);

        if (activationAvailable && WardTypeSite.ActivationRequestPage is { } requestUrl)
        {
            copy.Margin = new Thickness(0, 2, 8, 2);
            var open = UiControls.ActionButton(
                I18n.Get("pro.get_an_activation_key"), UiIcons.ExternalLink);
            open.Margin = new Thickness(0, 2, 0, 2);
            ToolTip.SetTip(open, requestUrl.AbsoluteUri);
            open.Click += async (_, _) =>
            {
                try
                {
                    if (TopLevel.GetTopLevel(open) is { } topLevel && await topLevel.Launcher.LaunchUriAsync(requestUrl))
                        return;
                }
                catch
                {
                    // Fall through to manual URL hint below.
                }

                message.Text = I18n.Format("pro.could_not_open_browser_visit_manually", requestUrl.AbsoluteUri);
                message.IsVisible = true;
            };
            row.Children.Add(open);
        }

        return panel;
    }

    private static string Describe(LicenseResult license) => license.Status switch
    {
        LicenseStatus.Valid => I18n.Get("pro.pro_activated"),
        LicenseStatus.UpdatesExpired => I18n.Get("pro.release_outside_licenses_update_period"),
        LicenseStatus.Invalid => I18n.Get("pro.invalid_activation_key"),
        LicenseStatus.WrongMachine => I18n.Get("pro.wrong_machine"),
        LicenseStatus.MachineUnavailable => I18n.Get("pro.local_machine_code_unavailable_license_cannot_be_verified"),
        LicenseStatus.Unconfigured => I18n.Get("pro.build_lacks_valid_pro_verification_settings_use_release"),
        LicenseStatus.StorageError => I18n.Get("pro.could_not_access_local_license_file"),
        _ => I18n.Get("pro.free_awaiting_activation")
    };
}
