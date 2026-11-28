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
    string TitleKey,
    string DescriptionKey,
    HotkeyModifiers? MacModifiers = null,
    uint? MacVirtualKey = null)
{
    public string DisplayTitle => I18n.Get(TitleKey);
    public string DisplayDescription => I18n.Get(DescriptionKey);
    public ShortcutBinding DefaultBinding => GetDefaultBinding();

    public ShortcutBinding GetDefaultBinding(bool? macOS = null)
    {
        if (!(macOS ?? OperatingSystem.IsMacOS()))
            return new(DefaultModifiers, DefaultVirtualKey);

        var modifiers = DefaultModifiers.HasFlag(HotkeyModifiers.Control)
            ? (DefaultModifiers & ~HotkeyModifiers.Control) | HotkeyModifiers.Win
            : DefaultModifiers;
        return new(MacModifiers ?? modifiers, MacVirtualKey ?? DefaultVirtualKey);
    }
}

/// <summary>
/// Central registry of all configurable WardType keyboard shortcuts across Global, Quick Access, and Main Window scopes.
/// </summary>
public static class ShortcutCatalog
{
    public static readonly ShortcutDefinition GlobalQuickAccess = new(
        ShortcutIds.GlobalQuickAccess,
        ShortcutScope.Global,
        HotkeyModifiers.Control | HotkeyModifiers.Alt,
        0x20, // Space
        "shortcuts.global.quick_access.title",
        "shortcuts.global.quick_access.description",
        HotkeyModifiers.Control | HotkeyModifiers.Win,
        0x4B); // K

    public static readonly IReadOnlyList<ShortcutDefinition> All = new[]
    {
        GlobalQuickAccess,

        // Quick Access Panel
        new ShortcutDefinition(
            ShortcutIds.QuickFillSubmit,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x0D, // Enter
            "shortcuts.quick_access.fill_and_submit.title",
            "shortcuts.quick_access.fill_and_submit.description"),

        new ShortcutDefinition(
            ShortcutIds.QuickTypeUsername,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x55, // U
            "shortcuts.quick_access.type_username.title",
            "shortcuts.quick_access.type_username.description"),

        new ShortcutDefinition(
            ShortcutIds.QuickTypePassword,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x50, // P
            "shortcuts.quick_access.type_password.title",
            "shortcuts.quick_access.type_password.description"),

        new ShortcutDefinition(
            ShortcutIds.QuickTypeTotp,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x54, // T
            "shortcuts.quick_access.type_totp.title",
            "shortcuts.quick_access.type_totp.description"),

        new ShortcutDefinition(
            ShortcutIds.QuickCopyPassword,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control | HotkeyModifiers.Shift,
            0x43, // C
            "shortcuts.quick_access.copy_password.title",
            "shortcuts.quick_access.copy_password.description"),

        new ShortcutDefinition(
            ShortcutIds.QuickBindRule,
            ShortcutScope.QuickAccess,
            HotkeyModifiers.Control,
            0x42, // B
            "shortcuts.quick_access.bind_rule.title",
            "shortcuts.quick_access.bind_rule.description"),

        // Main Window
        new ShortcutDefinition(
            ShortcutIds.MainSearch,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x46, // F
            "shortcuts.vault.focus_search.title",
            "shortcuts.vault.focus_search.description"),

        new ShortcutDefinition(
            ShortcutIds.MainNewEntry,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x4E, // N
            "shortcuts.vault.new_entry.title",
            "shortcuts.vault.new_entry.description"),

        new ShortcutDefinition(
            ShortcutIds.MainSyncVault,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x52, // R
            "shortcuts.vault.sync.title",
            "shortcuts.vault.sync.description"),

        new ShortcutDefinition(
            ShortcutIds.MainLockVault,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x4C, // L
            "shortcuts.vault.lock.title",
            "shortcuts.vault.lock.description"),

        new ShortcutDefinition(
            ShortcutIds.MainPasswordGenerator,
            ShortcutScope.MainWindow,
            HotkeyModifiers.Control,
            0x47, // G
            "shortcuts.vault.open_password_generator.title",
            "shortcuts.vault.open_password_generator.description")
    };

    private static readonly Dictionary<string, ShortcutDefinition> Lookup =
        All.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

    public static ShortcutDefinition? Find(string actionId) =>
        !string.IsNullOrWhiteSpace(actionId) && Lookup.TryGetValue(actionId, out var def) ? def : null;

    public static IReadOnlyList<ShortcutDefinition> GetByScope(ShortcutScope scope) =>
        All.Where(d => d.Scope == scope).ToList();
}
