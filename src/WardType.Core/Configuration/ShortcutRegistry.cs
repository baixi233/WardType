using System.Text.Json.Serialization;
using WardType.Core.Localization;

namespace WardType.Core.Configuration;

public enum ShortcutScope
{
    Global = 0,
    QuickAccess = 1,
    MainWindow = 2
}

public static class ShortcutIds
{
    // Global system-wide shortcut
    public const string GlobalQuickAccess = "global.quick_access";

    // Quick Access floating panel shortcuts
    public const string QuickFillSubmit = "quick.fill_submit";
    public const string QuickTypeUsername = "quick.type_username";
    public const string QuickTypePassword = "quick.type_password";
    public const string QuickTypeTotp = "quick.type_totp";
    public const string QuickCopyPassword = "quick.copy_password";
    public const string QuickBindRule = "quick.bind_rule";

    // Main vault window productivity shortcuts
    public const string MainSearch = "main.search";
    public const string MainNewEntry = "main.new_entry";
    public const string MainSyncVault = "main.sync_vault";
    public const string MainLockVault = "main.lock_vault";
    public const string MainPasswordGenerator = "main.password_generator";
}

/// <summary>
/// Serializable modifier + portable virtual-key pair representing a single keyboard shortcut binding.
/// </summary>
public sealed class ShortcutBinding
{
    public uint ModifiersRaw { get; set; }
    public uint VirtualKey { get; set; }

    public ShortcutBinding() { }

    public ShortcutBinding(HotkeyModifiers modifiers, uint virtualKey)
    {
        ModifiersRaw = (uint)modifiers;
        VirtualKey = virtualKey;
    }

    [JsonIgnore]
    public HotkeyModifiers Modifiers
    {
        get => (HotkeyModifiers)ModifiersRaw;
        set => ModifiersRaw = (uint)value;
    }

    [JsonIgnore]
    public bool IsValid => ModifiersRaw != 0 && VirtualKey != 0;

    public string FormatLabel(bool? macStyle = null) =>
        Preferences.FormatHotkey(Modifiers, VirtualKey, macStyle);

    public bool Matches(HotkeyModifiers modifiers, uint virtualKey) =>
        Modifiers == modifiers && VirtualKey == virtualKey;
}

public sealed record ShortcutDefinition(
    string Id,
    ShortcutScope Scope,
    HotkeyModifiers DefaultModifiers,
    uint DefaultVirtualKey,
    string TitleZh,
    string TitleEn,
    string DescriptionZh,
    string DescriptionEn)
{
    public string DisplayTitle => I18n.S(TitleZh, TitleEn);
    public string DisplayDescription => I18n.S(DescriptionZh, DescriptionEn);
    public ShortcutBinding DefaultBinding => new(DefaultModifiers, DefaultVirtualKey);
}

/// <summary>
/// Central registry of all configurable WardType keyboard shortcuts across Global, Quick Access, and Main Window scopes.
/// </summary>
public static class ShortcutCatalog
{
    public static readonly IReadOnlyList<ShortcutDefinition> All = new[]
    {
        // Global
        new ShortcutDefinition(
            ShortcutIds.GlobalQuickAccess,
            ShortcutScope.Global,
            HotkeyModifiers.Control | HotkeyModifiers.Alt,
            0x20, // Space
            "唤起全局快捷填充面板",
            "Open Global Quick Access Panel",
            "在任意桌面应用中全局捕获当前窗口焦点并弹出快捷搜索填充面板。",
            "Capture foreground window focus from any desktop app and open Spotlight Quick Access."),

        // Quick Access Panel
        new ShortcutDefinition(
            ShortcutIds.QuickFillSubmit,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x0D, // Enter
            "填充并自动回车提交",
            "Fill & Submit (Append Enter)",
            "自动输入用户名与密码后，追加按下 Enter 键提交登录。",
            "Type username and password, then automatically press Enter to submit."),

        new ShortcutDefinition(
            ShortcutIds.QuickTypeUsername,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x55, // U
            "仅填充用户名",
            "Type Username Only",
            "仅向当前目标输入框键入所选条目的用户名。",
            "Type only the selected item's username into the focused field."),

        new ShortcutDefinition(
            ShortcutIds.QuickTypePassword,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x50, // P
            "仅填充密码",
            "Type Password Only",
            "仅向当前目标输入框键入所选条目的密码。",
            "Type only the selected item's password into the focused field."),

        new ShortcutDefinition(
            ShortcutIds.QuickTypeTotp,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x54, // T
            "仅填充动态验证码 (TOTP)",
            "Type 2FA TOTP Code Only",
            "即时生成并键入所选条目的 2FA 动态验证码。",
            "Generate and type the selected item's live 2FA TOTP code."),

        new ShortcutDefinition(
            ShortcutIds.QuickCopyPassword,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control | HotkeyModifiers.Shift,
            0x43, // C
            "安全复制密码（限时清空）",
            "Ephemeral Secure Copy Password",
            "复制所选条目密码到剪贴板，并在设定秒数后自动校验清空。",
            "Copy the selected password to clipboard and auto-clear after the configured TTL."),

        new ShortcutDefinition(
            ShortcutIds.QuickBindRule,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x42, // B
            "关联当前窗口为桌面规则",
            "Bind Current Window as Desktop Rule",
            "将捕获到的目标窗口快速绑定为当前选中条目的加密同步桌面规则。",
            "Bind the captured target window as an encrypted synced rule for the selected item."),

        // Main Window
        new ShortcutDefinition(
            ShortcutIds.MainSearch,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x46, // F
            "聚焦保管库搜索框",
            "Focus Vault Search",
            "快速切换到保管库页面并定位光标到搜索框。",
            "Switch to Vault and focus the search input immediately."),

        new ShortcutDefinition(
            ShortcutIds.MainNewEntry,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x4E, // N
            "新建登录条目",
            "New Login Item",
            "在保管库已解锁状态下打开新建登录条目窗口。",
            "Open the New Login Item dialog while the vault is unlocked."),

        new ShortcutDefinition(
            ShortcutIds.MainSyncVault,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x52, // R
            "立即同步保管库",
            "Sync Vault Now",
            "向 Bitwarden / Vaultwarden 服务器拉取最新条目与文件夹。",
            "Sync latest logins and folders from your Bitwarden / Vaultwarden server."),

        new ShortcutDefinition(
            ShortcutIds.MainLockVault,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x4C, // L
            "立即锁定保管库",
            "Lock Vault Immediately",
            "立即销毁内存会话、终止 CLI 工作进程并清空已复制敏感剪贴板。",
            "Wipe in-memory session, stop the CLI worker, and scrub tracked sensitive clipboard."),

        new ShortcutDefinition(
            ShortcutIds.MainPasswordGenerator,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x47, // G
            "打开密码生成器",
            "Open Password Generator",
            "打开独立强密码与随机短语 (Passphrase) 生成器弹窗。",
            "Open the standalone cryptographic Password & Passphrase Generator.")
    };

    private static readonly Dictionary<string, ShortcutDefinition> Lookup =
        All.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

    public static ShortcutDefinition? Find(string actionId) =>
        !string.IsNullOrWhiteSpace(actionId) && Lookup.TryGetValue(actionId, out var def) ? def : null;

    public static IReadOnlyList<ShortcutDefinition> GetByScope(ShortcutScope scope) =>
        All.Where(d => d.Scope == scope).ToList();
}
