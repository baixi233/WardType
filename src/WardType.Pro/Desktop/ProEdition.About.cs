using System.Reflection;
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
            Watermark = I18n.S("粘贴激活码", "Paste activation key", "貼上啟用碼", "ライセンスキーを貼り付け"),
            PasswordChar = '●',
            MaxLength = OfflineLicenseVerifier.MaxKeyLength
        };
        var activate = UiControls.ActionButton(I18n.S("激活", "Activate", "啟用", "有効化"), primary: true);
        activate.Margin = new Thickness(0, 2, 8, 2);
        var import = UiControls.ActionButton(I18n.S("导入激活码", "Import Activation Key", "匯入啟用碼", "ライセンスキーの読み込み"));
        import.Margin = new Thickness(0, 2, 0, 2);
        var deactivate = UiControls.ActionButton(
            I18n.S("退出本机激活", "Deactivate on This Device", "取消本機啟用", "この端末で無効化"), borderless: true);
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
                    ? I18n.S("更换激活码", "Replace Activation Key", "更換啟用碼", "ライセンスキーを変更")
                    : I18n.S("激活 WardType Pro", "Activate WardType Pro", "啟用 WardType Pro", "WardType Pro を有効化");
                activationForm.IsExpanded = !isActive;
                wasActive = isActive;
            }
            headline.Text = isActive
                ? I18n.S("WardType Pro · 已激活", "WardType Pro · Active", "WardType Pro · 已啟用", "WardType Pro · 有効")
                : "WardType Pro · Free";
            licenseAction.Text = activationAvailable && !isActive
                ? I18n.S("激活 Pro", "Activate Pro", "啟用 Pro", "Pro を有効化")
                : I18n.S("管理授权", "Manage License", "管理授權", "ライセンスを管理");
            state.Text = Describe(current);
            if (current.UpdatesUntil is { } updatesUntil)
            {
                state.Text += " · " + string.Format(I18n.S(
                    "更新权至 {0:yyyy-MM-dd}", "Updates through {0:yyyy-MM-dd}",
                    "更新權至 {0:yyyy-MM-dd}", "更新期限 {0:yyyy-MM-dd}"), updatesUntil);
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
            message.Text = result != null ? Describe(result) : I18n.S(
                "请等待当前操作完成后重试。", "Wait for the current operation to finish and try again.",
                "請等待目前操作完成後再試。", "現在の操作が完了してからもう一度お試しください。");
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
                    Title = I18n.S("导入 WardType 激活码", "Import WardType Activation Key",
                        "匯入 WardType 啟用碼", "WardType ライセンスキーの読み込み")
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
                UiControls.SectionLabel(I18n.S("本机机器码", "Machine Code", "本機機器碼", "この端末のマシンコード")),
                new TextBox
                {
                    Text = machineCode ?? I18n.S("无法获取机器码", "Machine code unavailable", "無法取得機器碼", "マシンコードを取得できません"),
                    IsReadOnly = true
                }
            }
        };

        var copy = UiControls.ActionButton(I18n.S("复制机器码", "Copy Machine Code", "複製機器碼", "マシンコードをコピー"));
        copy.IsEnabled = machineCode != null;
        copy.Click += async (_, _) =>
        {
            if (machineCode == null || TopLevel.GetTopLevel(copy)?.Clipboard is not { } clipboard)
                return;
            await clipboard.SetTextAsync(machineCode);
            message.Text = I18n.S("已复制到剪贴板。", "Copied to clipboard.", "已複製到剪貼簿。", "クリップボードにコピーしました。");
            message.IsVisible = true;
        };
        row.Children.Add(copy);

        if (activationAvailable)
        {
            panel.Children.Add(new TextBlock
            {
                Text = I18n.S("申请授权时请准备本机机器码。收到激活码后，在下方粘贴或导入。",
                    "Have your machine code ready when requesting a license. Paste or import the activation key below once you receive it.",
                    "申請授權時請準備本機機器碼。收到啟用碼後，在下方貼上或匯入。",
                    "ライセンスの申請にはマシンコードを用意してください。受け取ったキーを下に貼り付けるか読み込んでください。"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        panel.Children.Add(row);

        var request = activationAvailable
            ? typeof(MachineCode).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(metadata => metadata.Key == "ProRequestUrl")?.Value
            : null;
        if (ResolveLicenseRequestUrl(request) is { } requestUrl)
        {
            copy.Margin = new Thickness(0, 2, 8, 2);
            var open = UiControls.ActionButton(
                I18n.S("获取激活码", "Get an Activation Key", "取得啟用碼", "ライセンスキーを取得"), UiIcons.ExternalLink);
            open.Margin = new Thickness(0, 2, 0, 2);
            ToolTip.SetTip(open, requestUrl.AbsoluteUri);
            open.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(open) is { } topLevel && await topLevel.Launcher.LaunchUriAsync(requestUrl))
                    return;

                message.Text = string.Format(I18n.S(
                    "无法打开浏览器，请手动访问 {0}。", "Could not open the browser. Visit {0} manually.",
                    "無法開啟瀏覽器，請手動瀏覽 {0}。", "ブラウザーを開けませんでした。{0} に直接アクセスしてください。"), requestUrl.AbsoluteUri);
                message.IsVisible = true;
            };
            row.Children.Add(open);
        }

        return panel;
    }

    internal static Uri? ResolveLicenseRequestUrl(string? configuredUrl) =>
        Uri.TryCreate(configuredUrl, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
        url.Host.Length > 0 && url.UserInfo.Length == 0
            ? url
            : null;

    private static string Describe(LicenseResult license) => license.Status switch
    {
        LicenseStatus.Valid => I18n.S("Pro 已激活", "Pro activated", "Pro 已啟用", "Pro 有効"),
        LicenseStatus.UpdatesExpired => I18n.S(
            "当前版本超出授权更新期。", "This release is outside your license's update period.",
            "目前版本超出授權更新期。", "このリリースはライセンスの更新期間外です。"),
        LicenseStatus.Invalid => I18n.S("激活码无效。", "Invalid activation key.", "啟用碼無效。", "ライセンスキーが無効です。"),
        LicenseStatus.WrongMachine => I18n.S(
            "此授权属于另一台设备。请用上方机器码申请授权。",
            "This license belongs to another device. Request a license with the machine code above.",
            "此授權屬於另一台裝置。請使用上方機器碼申請授權。",
            "このライセンスは別の端末用です。上のマシンコードで申請してください。"),
        LicenseStatus.MachineUnavailable => I18n.S(
            "无法读取本机机器码，暂时无法验证此授权。",
            "The local machine code is unavailable. This license cannot be verified.",
            "無法讀取本機機器碼，暫時無法驗證此授權。",
            "マシンコードを取得できないため、このライセンスを確認できません。"),
        LicenseStatus.Unconfigured => I18n.S(
            "此构建缺少有效的 Pro 验签配置。请使用支持 Pro 激活的发行版。",
            "This build lacks valid Pro verification settings. Use a release that supports Pro activation.",
            "此組建缺少有效的 Pro 驗簽設定。請使用支援 Pro 啟用的發行版。",
            "このビルドには有効な Pro の署名検証設定がありません。Pro を有効化できるリリースを使用してください。"),
        LicenseStatus.StorageError => I18n.S(
            "无法访问本机授权文件。", "Could not access the local license file.",
            "無法存取本機授權檔案。", "ローカルのライセンスファイルにアクセスできません。"),
        _ => I18n.S("Free · 等待激活", "Free · Awaiting activation", "Free · 等待啟用", "Free · 有効化待ち")
    };
}
