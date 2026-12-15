using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WardType.Core.AutoType;

namespace WardType.Core.Configuration;

/// <summary>
/// Metadata describing a connected Bitwarden / Vaultwarden account profile stored inside <see cref="Preferences.Accounts"/>.
/// Each account owns an isolated runtime directory under <c>WardTypeData/accounts/&lt;Id&gt;/</c>.
/// </summary>
public sealed class AccountProfile
{
    public const string DefaultAccountId = "default";

    public static readonly string[] AvailableBadgeColors =
    {
        "Blue", "Green", "Purple", "Amber", "Cyan", "Orange"
    };

    public string Id { get; set; } = DefaultAccountId;
    public string Label { get; set; } = string.Empty;
    public string Server { get; set; } = "https://vault.bitwarden.com";
    public string BadgeColor { get; set; } = "Blue";

    public string GetDisplayLabel()
    {
        if (!string.IsNullOrWhiteSpace(Label))
            return Label.Trim();
        if (Uri.TryCreate(Server, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            return uri.Host;
        return Localization.I18n.Get("accounts.primary_vault");
    }

    public static string SanitizeId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return DefaultAccountId;
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw.Trim())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.Length > 0 ? sb.ToString() : DefaultAccountId;
    }

    public static string NormalizeBadgeColor(string? color)
    {
        if (!string.IsNullOrWhiteSpace(color))
        {
            foreach (var c in AvailableBadgeColors)
            {
                if (string.Equals(c, color.Trim(), StringComparison.OrdinalIgnoreCase))
                    return c;
            }
        }
        return "Blue";
    }

    public static string CreateNewId() => "acc-" + Guid.NewGuid().ToString("N")[..8];

    public static string PickNextBadgeColor(IEnumerable<AccountProfile> existing)
    {
        var used = new HashSet<string>(
            existing.Select(a => NormalizeBadgeColor(a.BadgeColor)),
            StringComparer.OrdinalIgnoreCase);
        foreach (var c in AvailableBadgeColors)
        {
            if (!used.Contains(c)) return c;
        }
        return AvailableBadgeColors[used.Count % AvailableBadgeColors.Length];
    }
}

[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008
}

/// <summary>
/// Persists user settings inside the unified 'WardTypeData/' directory alongside WardType.exe
/// (settings.json, quick-pin.bin, core/, accounts/&lt;id&gt;/, updates/, and optional locales/).
/// Each account has its own CLI data and optional saved login under accounts/&lt;id&gt;/.
/// </summary>
public sealed class Preferences
{
    public string? Cli { get; set; }
    public string Language { get; set; } = Localization.I18n.AutoCode;
    public string ThemeMode { get; set; } = "system";
    public string Server { get; set; } = "https://vault.bitwarden.com";
    public List<AccountProfile> Accounts { get; set; } = new();
    public string GitHubMirror { get; set; } = string.Empty;

    /// <summary>Delay after Tab in milliseconds (kept as 'Delay' for 0.2.1 compatibility).</summary>
    public int Delay { get; set; } = 120;

    public int KeyPressIntervalMs { get; set; } = 4;
    public string DefaultAutoTypeSequence { get; set; } = AutoType.AutoTypeSequence.DefaultSequence;
    public bool HideQuickAccessOnBlur { get; set; } = true;
    public FillPreset? DefaultFillPreset { get; set; }
    // Retained for settings written or read by older builds.
    public bool AutoSubmitEnter { get; set; } = false;

    [JsonIgnore]
    public FillPreset EffectiveDefaultFillPreset => DefaultFillPreset switch
    {
        null when AutoSubmitEnter => FillPreset.FillAndSubmit,
        FillPreset preset when Enum.IsDefined(preset) => preset,
        _ => FillPreset.SmartSequence
    };

    public const int AutoLockNever = -1;

    public bool CopyTotpAfterAutofill { get; set; } = false;
    public int AutoLockMinutes { get; set; } = 15;

    [JsonIgnore]
    public bool IsNeverLockEnabled => AutoLockMinutes == AutoLockNever;
    public int AutoSyncMinutes { get; set; } = 15;
    public int ClipboardClearSeconds { get; set; } = 30;
    public bool UsePrivateCliPipe { get; set; } = true;
    public bool AlwaysRunAsAdmin { get; set; } = false;
    public bool AutoCheckUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }

    public uint HotkeyModifiersRaw { get; set; } = ShortcutCatalog.GlobalQuickAccess.DefaultBinding.ModifiersRaw;
    public uint HotkeyVirtualKey { get; set; } = ShortcutCatalog.GlobalQuickAccess.DefaultBinding.VirtualKey;
    public bool? UseDefaultGlobalHotkey { get; set; }

    [JsonIgnore]
    public string HotkeyLabel => FormatHotkey(Modifiers, HotkeyVirtualKey);

    public Dictionary<string, string> Bindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// User-customized in-app shortcuts keyed by <see cref="ShortcutIds"/> (only non-default overrides are stored).
    /// </summary>
    public Dictionary<string, ShortcutBinding> Shortcuts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public HotkeyModifiers Modifiers
    {
        get => (HotkeyModifiers)HotkeyModifiersRaw;
        set => HotkeyModifiersRaw = (uint)value;
    }

    public const string DataFolderName = "WardTypeData";

    /// <summary>
    /// True when running as a standalone WardType executable (not under dotnet / testhost).
    /// </summary>
    public static bool IsRunningStandaloneExecutable
    {
        get
        {
            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(processPath)) return false;
            string fileName = Path.GetFileNameWithoutExtension(processPath);
            return !string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase) &&
                   !fileName.StartsWith("testhost", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Directory containing the running WardType executable.
    /// When running under dotnet test / testhost, falls back to <see cref="AppContext.BaseDirectory"/>.
    /// </summary>
    public static string AppDirectory
    {
        get
        {
            if (IsRunningStandaloneExecutable)
            {
                string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
                if (!string.IsNullOrEmpty(exeDir))
                    return Path.TrimEndingDirectorySeparator(Path.GetFullPath(exeDir));
            }
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        }
    }

    /// <summary>
    /// Unified portable data directory storing settings.json, credentials.bin, quick-pin.bin,
    /// core/, vault/, and optional locales/:
    /// - Windows / Linux / standalone binary: <c>&lt;AppDirectory&gt;/WardTypeData</c>
    /// - macOS <c>.app</c> bundle (<c>.../WardType.app/Contents/MacOS</c>):
    ///   <c>~/Library/Application Support/WardType/WardTypeData</c> (keeps the signed .app bundle immutable).
    /// </summary>
    public static string DataDirectory => ResolveDataDirectory(AppDirectory, OperatingSystem.IsMacOS());

    public static string ResolveDataDirectory(string appDir, bool isMacOs, string? userHomeDir = null)
    {
        string normalized = appDir.Replace('\\', '/').TrimEnd('/');
        if (isMacOs && normalized.EndsWith(".app/Contents/MacOS", StringComparison.OrdinalIgnoreCase))
        {
            string home = !string.IsNullOrWhiteSpace(userHomeDir)
                ? userHomeDir
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
                return Path.Combine(home, "Library", "Application Support", "WardType", DataFolderName);
        }

        return Path.Combine(appDir, DataFolderName);
    }

    public static string AccountsDirectory => Path.Combine(DataDirectory, "accounts");

    public static string GetAccountDirectory(string accountId, string? customDataDirectory = null)
    {
        string baseData = string.IsNullOrWhiteSpace(customDataDirectory) ? DataDirectory : customDataDirectory;
        string safeId = AccountProfile.SanitizeId(accountId);
        return Path.Combine(baseData, "accounts", safeId);
    }

    public static string GetAccountVaultDirectory(string accountId, string? customDataDirectory = null) =>
        Path.Combine(GetAccountDirectory(accountId, customDataDirectory), "vault");

    /// <summary>
    /// Seamlessly migrates a legacy single-account layout (<c>WardTypeData/vault/</c> and
    /// <c>WardTypeData/credentials.bin</c>) into <c>WardTypeData/accounts/default/</c> on first launch
    /// after upgrading to multi-account support, without requiring re-login or losing local cache.
    /// </summary>
    public static void MigrateLegacySingleAccountIfNeeded(string? customDataDirectory = null)
    {
        string baseData = string.IsNullOrWhiteSpace(customDataDirectory) ? DataDirectory : customDataDirectory;
        string defaultAccDir = GetAccountDirectory(AccountProfile.DefaultAccountId, baseData);
        string defaultVaultDir = Path.Combine(defaultAccDir, "vault");
        string defaultCredFile = Path.Combine(defaultAccDir, "credentials.bin");

        string legacyVaultDir = Path.Combine(baseData, "vault");
        string legacyCredFile = Path.Combine(baseData, "credentials.bin");

        bool hasLegacyVault = Directory.Exists(legacyVaultDir) && !Directory.Exists(defaultVaultDir);
        bool hasLegacyCred = File.Exists(legacyCredFile) && !File.Exists(defaultCredFile);
        if (!hasLegacyVault && !hasLegacyCred)
            return;

        try
        {
            Directory.CreateDirectory(defaultAccDir);

            if (hasLegacyVault)
            {
                try
                {
                    Directory.Move(legacyVaultDir, defaultVaultDir);
                }
                catch
                {
                    CopyDirectoryRecursive(legacyVaultDir, defaultVaultDir);
                    try { Directory.Delete(legacyVaultDir, recursive: true); } catch { }
                }
            }

            if (hasLegacyCred)
            {
                try
                {
                    File.Move(legacyCredFile, defaultCredFile, overwrite: false);
                }
                catch
                {
                    File.Copy(legacyCredFile, defaultCredFile, overwrite: false);
                    try { File.Delete(legacyCredFile); } catch { }
                }
            }
        }
        catch
        {
            // Non-fatal: best-effort migration; do not block startup.
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }
        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string destSub = Path.Combine(destinationDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub);
        }
    }

    public static string CoreDirectory => Path.Combine(DataDirectory, "core");

    public static string LocalesDirectory => Path.Combine(DataDirectory, "locales");

    public static string UpdatesDirectory => Path.Combine(DataDirectory, "updates");

    public static string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");

    private static readonly object FileGate = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static Preferences Load(string? customPath = null)
    {
        string path = Path.GetFullPath(customPath ?? SettingsFilePath);
        string baseDir = Path.GetDirectoryName(path) ?? DataDirectory;
        lock (FileGate)
        {
            try
            {
                if (File.Exists(path))
                {
                    var loaded = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path), JsonOptions);
                    if (loaded != null)
                    {
                        loaded.Normalize();
                        if (!string.IsNullOrWhiteSpace(loaded.Cli) && !Path.IsPathRooted(loaded.Cli))
                        {
                            loaded.Cli = Path.GetFullPath(Path.Combine(baseDir, loaded.Cli));
                        }
                        return loaded;
                    }
                }
            }
            catch (JsonException)
            {
                try
                {
                    string backup = path + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}";
                    if (File.Exists(path) && !File.Exists(backup))
                        File.Move(path, backup);
                }
                catch { }
            }
            catch
            {
                // Fall back to clean defaults if settings file is unreadable.
            }
        }

        var fresh = new Preferences();
        fresh.Normalize();
        return fresh;
    }

    public void Save(string? customPath = null)
    {
        Normalize();
        string path = Path.GetFullPath(customPath ?? SettingsFilePath);
        string dir = Path.GetDirectoryName(path)!;

        // Store managed CLI paths inside the portable directory as relative paths without mutating in-memory Cli.
        string? cliToWrite = Cli;
        if (!string.IsNullOrWhiteSpace(cliToWrite) && Path.IsPathRooted(cliToWrite))
        {
            string fullCli = Path.GetFullPath(cliToWrite);
            string dirPrefix = Path.TrimEndingDirectorySeparator(dir) + Path.DirectorySeparatorChar;
            if (fullCli.StartsWith(dirPrefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                cliToWrite = Path.GetRelativePath(dir, fullCli);
            }
        }

        lock (FileGate)
        {
            Directory.CreateDirectory(dir);
            var payloadNode = JsonSerializer.SerializeToNode(this, JsonOptions)!.AsObject();
            payloadNode[nameof(Cli)] = cliToWrite == null ? null : System.Text.Json.Nodes.JsonValue.Create(cliToWrite);
            string tmp = Path.Combine(dir, $".{Path.GetFileName(path)}-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(tmp, payloadNode.ToJsonString(JsonOptions), new UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    public void Normalize()
    {
        Language = Localization.I18n.NormalizeCode(Language);
        ThemeMode = ThemeMode?.Trim().ToLowerInvariant() switch
        {
            "light" => "light",
            "dark" => "dark",
            _ => "system"
        };
        if (string.IsNullOrWhiteSpace(Server))
            Server = "https://vault.bitwarden.com";
        else
            Server = Server.Trim().TrimEnd('/');

        // Normalize AccountProfile objects IN PLACE so live AccountSession.Profile references never detach on Save()!
        Accounts ??= new List<AccountProfile>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = Accounts.Count - 1; i >= 0; i--)
        {
            var acc = Accounts[i];
            if (acc == null)
            {
                Accounts.RemoveAt(i);
                continue;
            }
            string safeId = AccountProfile.SanitizeId(acc.Id);
            if (!seenIds.Add(safeId))
            {
                Accounts.RemoveAt(i);
                continue;
            }
            acc.Id = safeId;
            acc.Label = (acc.Label ?? string.Empty).Trim();
            acc.Server = string.IsNullOrWhiteSpace(acc.Server)
                ? "https://vault.bitwarden.com"
                : acc.Server.Trim().TrimEnd('/');
            acc.BadgeColor = AccountProfile.NormalizeBadgeColor(acc.BadgeColor);
        }

        if (Accounts.Count > 0)
            Server = Accounts[0].Server;

        GitHubMirror ??= string.Empty;
        DefaultFillPreset = EffectiveDefaultFillPreset;
        AutoSubmitEnter = DefaultFillPreset == FillPreset.FillAndSubmit;
        Delay = Math.Clamp(Delay, 50, 3000);
        KeyPressIntervalMs = Math.Clamp(KeyPressIntervalMs, 0, 50);
        AutoLockMinutes = AutoLockMinutes == AutoLockNever
            ? AutoLockNever
            : Math.Clamp(AutoLockMinutes, 0, 240);
        AutoSyncMinutes = Math.Clamp(AutoSyncMinutes, 0, 240);
        ClipboardClearSeconds = Math.Clamp(ClipboardClearSeconds, 5, 300);

        var globalDefault = ShortcutCatalog.GlobalQuickAccess.DefaultBinding;
        // Older settings did not distinguish the original default from a custom binding.
        UseDefaultGlobalHotkey ??= globalDefault.Matches(Modifiers, HotkeyVirtualKey) ||
            ShortcutCatalog.GlobalQuickAccess.GetDefaultBinding(macOS: false).Matches(Modifiers, HotkeyVirtualKey);
        if (UseDefaultGlobalHotkey == true || HotkeyModifiersRaw == 0 || HotkeyVirtualKey == 0)
            SetGlobalHotkey(globalDefault.Modifiers, globalDefault.VirtualKey);

        Bindings = new Dictionary<string, string>(
            Bindings ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase);

        var cleanShortcuts = new Dictionary<string, ShortcutBinding>(StringComparer.OrdinalIgnoreCase);
        if (Shortcuts != null)
        {
            foreach (var kv in Shortcuts)
            {
                if (ShortcutCatalog.Find(kv.Key) != null && kv.Value is { IsValid: true })
                {
                    cleanShortcuts[kv.Key] = new ShortcutBinding(kv.Value.Modifiers, kv.Value.VirtualKey);
                }
            }
        }
        Shortcuts = cleanShortcuts;
    }

    public ShortcutBinding GetShortcut(string actionId)
    {
        if (string.Equals(actionId, ShortcutIds.GlobalQuickAccess, StringComparison.OrdinalIgnoreCase))
            return new ShortcutBinding(Modifiers, HotkeyVirtualKey);

        if (Shortcuts.TryGetValue(actionId, out var custom) && custom is { IsValid: true })
            return new ShortcutBinding(custom.Modifiers, custom.VirtualKey);

        var def = ShortcutCatalog.Find(actionId);
        return def != null ? def.DefaultBinding : new ShortcutBinding();
    }

    public string GetShortcutLabel(string actionId, bool? macStyle = null)
    {
        if (string.Equals(actionId, ShortcutIds.GlobalQuickAccess, StringComparison.OrdinalIgnoreCase))
            return FormatHotkey(Modifiers, HotkeyVirtualKey, macStyle);

        return GetShortcut(actionId).FormatLabel(macStyle);
    }

    public bool IsShortcutCustomized(string actionId)
    {
        var def = ShortcutCatalog.Find(actionId);
        if (def == null) return false;
        var active = GetShortcut(actionId);
        return !def.DefaultBinding.Matches(active.Modifiers, active.VirtualKey);
    }

    public bool HasAnyCustomizedShortcut() =>
        ShortcutCatalog.All.Any(d => IsShortcutCustomized(d.Id));

    public ShortcutDefinition? FindConflictingShortcut(string actionId, HotkeyModifiers modifiers, uint virtualKey)
    {
        var targetDef = ShortcutCatalog.Find(actionId);
        if (targetDef == null || targetDef.Scope == ShortcutScope.Global)
            return null;

        foreach (var peer in ShortcutCatalog.GetByScope(targetDef.Scope))
        {
            if (string.Equals(peer.Id, actionId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (GetShortcut(peer.Id).Matches(modifiers, virtualKey))
                return peer;
        }

        return null;
    }

    public void SetAppShortcut(string actionId, HotkeyModifiers modifiers, uint virtualKey)
    {
        var def = ShortcutCatalog.Find(actionId);
        if (def == null || def.Scope == ShortcutScope.Global) return;

        if (def.DefaultBinding.Matches(modifiers, virtualKey))
            Shortcuts.Remove(actionId);
        else
            Shortcuts[actionId] = new ShortcutBinding(modifiers, virtualKey);
    }

    public void ResetAppShortcut(string actionId) => Shortcuts.Remove(actionId);

    public void ResetAllAppShortcuts() => Shortcuts.Clear();

    public void SetGlobalHotkey(HotkeyModifiers modifiers, uint virtualKey)
    {
        Modifiers = modifiers;
        HotkeyVirtualKey = virtualKey;
        UseDefaultGlobalHotkey = ShortcutCatalog.GlobalQuickAccess.DefaultBinding.Matches(modifiers, virtualKey);
    }

    public string GetEffectiveDefaultAutoTypeSequence() =>
        string.IsNullOrWhiteSpace(DefaultAutoTypeSequence)
            ? AutoType.AutoTypeSequence.DefaultSequence
            : DefaultAutoTypeSequence.Trim();

    /// <summary>
    /// Resets all preferences back to factory defaults, optionally preserving the configured CLI path.
    /// </summary>
    public void ResetToDefaults(bool clearCliPath)
    {
        if (clearCliPath) Cli = null;
        Language = Localization.I18n.AutoCode;
        ThemeMode = "system";
        Server = "https://vault.bitwarden.com";
        Accounts.Clear();
        GitHubMirror = string.Empty;
        Delay = 120;
        KeyPressIntervalMs = 4;
        DefaultAutoTypeSequence = AutoType.AutoTypeSequence.DefaultSequence;
        HideQuickAccessOnBlur = true;
        DefaultFillPreset = FillPreset.SmartSequence;
        AutoSubmitEnter = false;
        CopyTotpAfterAutofill = false;
        AutoLockMinutes = 15;
        AutoSyncMinutes = 15;
        ClipboardClearSeconds = 30;
        UsePrivateCliPipe = true;
        AlwaysRunAsAdmin = false;
        AutoCheckUpdates = true;
        LastUpdateCheckUtc = null;
        var globalDefault = ShortcutCatalog.GlobalQuickAccess.DefaultBinding;
        SetGlobalHotkey(globalDefault.Modifiers, globalDefault.VirtualKey);
        Bindings.Clear();
        Shortcuts.Clear();
    }

    public static string FormatHotkey(HotkeyModifiers modifiers, uint virtualKey, bool? macStyle = null)
    {
        if (macStyle ?? OperatingSystem.IsMacOS())
        {
            string control = modifiers.HasFlag(HotkeyModifiers.Control) ? "⌃" : "";
            string option = modifiers.HasFlag(HotkeyModifiers.Alt) ? "⌥" : "";
            string shift = modifiers.HasFlag(HotkeyModifiers.Shift) ? "⇧" : "";
            string command = modifiers.HasFlag(HotkeyModifiers.Win) ? "⌘" : "";
            return control + option + shift + command + (virtualKey == 0x0D ? "↩" : VirtualKeyName(virtualKey));
        }

        var parts = new List<string>(5);
        if (modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(VirtualKeyName(virtualKey));
        return string.Join(" + ", parts);
    }

    public static string VirtualKeyName(uint vk) => vk switch
    {
        0x20 => "Space",
        0x09 => "Tab",
        0x0D => "Enter",
        0xC0 => "`",
        0xBD => "-",
        0xBB => "=",
        0xDB => "[",
        0xDD => "]",
        0xDC => "\\",
        0xBA => ";",
        0xDE => "'",
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        _ => $"Key(0x{vk:X2})"
    };
}
