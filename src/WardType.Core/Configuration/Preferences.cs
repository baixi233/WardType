using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WardType.Core.Configuration;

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
/// (WardTypeData/settings.json, WardTypeData/credentials.bin, WardTypeData/quick-pin.bin,
/// WardTypeData/core/, WardTypeData/vault/, WardTypeData/locales/),
/// so backing up or migrating the entire WardType state only requires copying the single 'WardTypeData/' folder.
/// </summary>
public sealed class Preferences
{
    public string? Cli { get; set; }
    public string Language { get; set; } = Localization.I18n.AutoCode;
    public string ThemeMode { get; set; } = "system";
    public string Server { get; set; } = "https://vault.bitwarden.com";
    public string GitHubMirror { get; set; } = string.Empty;

    /// <summary>Delay after Tab in milliseconds (kept as 'Delay' for 0.2.1 compatibility).</summary>
    public int Delay { get; set; } = 120;

    public int KeyPressIntervalMs { get; set; } = 4;
    public bool AutoSubmitEnter { get; set; } = false;
    public bool CopyTotpAfterAutofill { get; set; } = false;
    public int AutoLockMinutes { get; set; } = 15;
    public int AutoSyncMinutes { get; set; } = 15;
    public int ClipboardClearSeconds { get; set; } = 30;

    public uint HotkeyModifiersRaw { get; set; } = (uint)(HotkeyModifiers.Control | HotkeyModifiers.Alt);
    public uint HotkeyVirtualKey { get; set; } = 0x20; // VK_SPACE
    public string HotkeyLabel { get; set; } = "Ctrl + Alt + Space";

    public Dictionary<string, string> Bindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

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

    public static string CliDataDirectory => Path.Combine(DataDirectory, "vault");

    public static string CoreDirectory => Path.Combine(DataDirectory, "core");

    public static string LocalesDirectory => Path.Combine(DataDirectory, "locales");

    public static string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static Preferences Load(string? customPath = null)
    {
        string path = Path.GetFullPath(customPath ?? SettingsFilePath);
        string baseDir = Path.GetDirectoryName(path) ?? DataDirectory;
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
        catch
        {
            // Fall back to clean defaults if settings file is unreadable.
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
        Directory.CreateDirectory(dir);

        // Store managed CLI paths inside the portable directory as relative paths so moving the folder never breaks core config.
        string? originalCli = Cli;
        try
        {
            if (!string.IsNullOrWhiteSpace(originalCli) && Path.IsPathRooted(originalCli))
            {
                string fullCli = Path.GetFullPath(originalCli);
                string dirPrefix = Path.TrimEndingDirectorySeparator(dir) + Path.DirectorySeparatorChar;
                if (fullCli.StartsWith(dirPrefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    Cli = Path.GetRelativePath(dir, fullCli);
                }
            }

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            Cli = originalCli;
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

        GitHubMirror ??= string.Empty;
        Delay = Math.Clamp(Delay, 50, 3000);
        KeyPressIntervalMs = Math.Clamp(KeyPressIntervalMs, 0, 50);
        AutoLockMinutes = Math.Clamp(AutoLockMinutes, 0, 240);
        AutoSyncMinutes = Math.Clamp(AutoSyncMinutes, 0, 240);
        ClipboardClearSeconds = Math.Clamp(ClipboardClearSeconds, 5, 300);

        if (HotkeyModifiersRaw == 0 || HotkeyVirtualKey == 0)
        {
            HotkeyModifiersRaw = (uint)(HotkeyModifiers.Control | HotkeyModifiers.Alt);
            HotkeyVirtualKey = 0x20;
            HotkeyLabel = "Ctrl + Alt + Space";
        }
        else if (string.IsNullOrWhiteSpace(HotkeyLabel))
        {
            HotkeyLabel = FormatHotkey(Modifiers, HotkeyVirtualKey);
        }

        Bindings = new Dictionary<string, string>(
            Bindings ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase);
    }

    public static string FormatHotkey(HotkeyModifiers modifiers, uint virtualKey, bool? macStyle = null)
    {
        bool useMacNames = macStyle ?? OperatingSystem.IsMacOS();
        var parts = new List<string>(5);
        if (modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add(useMacNames ? "Option" : "Alt");
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add(useMacNames ? "Cmd" : "Win");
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
