using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WardType.Core.Localization;

/// <summary>
/// Resolved language family for built-in fallback rendering when a key is not overridden in an external pack.
/// </summary>
public enum ResolvedLanguage
{
    ZhCn = 0,
    ZhTw = 1,
    EnUs = 2,
    JaJp = 3,
    Custom = 4
}

/// <summary>
/// Represents a selectable language option in the Preferences UI.
/// </summary>
public sealed record LanguageOption(string Code, string NativeLabel, bool IsExternalPack = false);

/// <summary>
/// Standalone Single-Language Pack JSON schema (<c>locales/&lt;code&gt;.json</c>).
/// Each language pack is stored in its own JSON file and can be dropped into the <c>locales/</c> directory
/// to extend WardType with additional languages or customize existing translations.
/// </summary>
public sealed class LocalePack
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("translations")]
    public Dictionary<string, string> Translations { get; set; } = new(StringComparer.Ordinal);

    [JsonIgnore]
    public bool IsBuiltIn { get; set; }
}

/// <summary>
/// Extensible single-language-pack internationalization (i18n) engine:
/// <list type="bullet">
/// <item><description>Defaults to <c>"auto"</c> (follows current OS UI language via <see cref="CultureInfo.CurrentUICulture"/>).</description></item>
/// <item><description>Provides 4 common built-in single-language packs out of the box: <c>zh-CN</c> (简体中文), <c>zh-TW</c> (繁體中文), <c>en-US</c> (English), and <c>ja-JP</c> (日本語).</description></item>
/// <item><description>Loads standalone single-language JSON packs (<c>locales/*.json</c>) for effortless community extension (e.g. <c>de-DE.json</c>, <c>fr-FR.json</c>, <c>ko-KR.json</c>).</description></item>
/// </list>
/// </summary>
public static class I18n
{
    public const string AutoCode = "auto";
    public const string ZhCnCode = "zh-CN";
    public const string ZhTwCode = "zh-TW";
    public const string EnUsCode = "en-US";
    public const string JaJpCode = "ja-JP";

    private static readonly object SyncRoot = new();
    private static readonly Dictionary<string, LocalePack> Packs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (string EnUs, string ZhTw, string JaJp)> BuiltInCatalog = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> EnToZhKeyMap = new(StringComparer.Ordinal);

    private static string _configuredCode = AutoCode;
    private static string _activeCode = ZhCnCode;
    private static ResolvedLanguage _current = ResolvedLanguage.ZhCn;

    private static readonly JsonSerializerOptions PackJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    static I18n()
    {
        InitializeSeedCatalog();
        RegisterBuiltInPacksLocked();
        _activeCode = DetectCodeFromCultureLocked(CultureInfo.CurrentUICulture);
        _current = MapCodeToFamily(_activeCode);
    }

    /// <summary>
    /// Raised when the effective language or loaded language packs change so subscribers can refresh their text.
    /// </summary>
    public static event Action? LanguageChanged;

    /// <summary>Gets the user's configured preference code (<c>"auto"</c>, <c>"zh-CN"</c>, <c>"en-US"</c>, <c>"ja-JP"</c>, or any custom pack code).</summary>
    public static string ConfiguredCode
    {
        get { lock (SyncRoot) return _configuredCode; }
    }

    /// <summary>Gets the resolved active language pack code (e.g. <c>"zh-CN"</c>, <c>"en-US"</c>, <c>"zh-TW"</c>, <c>"ja-JP"</c>, <c>"de-DE"</c>).</summary>
    public static string ActiveCode
    {
        get { lock (SyncRoot) return _activeCode; }
    }

    /// <summary>Gets the active language family enum.</summary>
    public static ResolvedLanguage Current
    {
        get { lock (SyncRoot) return _current; }
    }

    public static bool IsEnglish => Current is ResolvedLanguage.EnUs or ResolvedLanguage.Custom;

    /// <summary>
    /// Returns all available language options: System Default (<c>auto</c>), built-in common packs, and any external single-language packs loaded from <c>locales/*.json</c>.
    /// </summary>
    public static IReadOnlyList<LanguageOption> GetSupportedOptions()
    {
        var list = new List<LanguageOption>
        {
            new(AutoCode, S(
                "跟随系统语言 (Auto)",
                "System Default (Auto)",
                "跟隨系統語言 (Auto)"))
        };

        lock (SyncRoot)
        {
            string[] preferredOrder = { ZhCnCode, ZhTwCode, EnUsCode, JaJpCode };
            foreach (string code in preferredOrder)
            {
                if (Packs.TryGetValue(code, out var pack))
                {
                    list.Add(new LanguageOption(pack.Code, pack.Name, !pack.IsBuiltIn));
                }
            }

            foreach (var pack in Packs.Values
                         .Where(p => !preferredOrder.Contains(p.Code, StringComparer.OrdinalIgnoreCase))
                         .OrderBy(p => p.Code, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(new LanguageOption(pack.Code, pack.Name, !pack.IsBuiltIn));
            }
        }

        return list;
    }

    /// <summary>
    /// Gets a snapshot of all currently registered single-language packs (built-in + external).
    /// </summary>
    public static IReadOnlyList<LocalePack> GetRegisteredPacks()
    {
        lock (SyncRoot)
        {
            return Packs.Values
                .Select(p => new LocalePack
                {
                    Code = p.Code,
                    Name = p.Name,
                    IsBuiltIn = p.IsBuiltIn,
                    Translations = new Dictionary<string, string>(p.Translations, StringComparer.Ordinal)
                })
                .ToList();
        }
    }

    /// <summary>
    /// Normalizes a raw language code to a canonical identifier while preserving custom external language pack codes.
    /// </summary>
    public static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return AutoCode;

        string trimmed = code.Trim().Replace('_', '-');
        if (trimmed.Equals(AutoCode, StringComparison.OrdinalIgnoreCase))
            return AutoCode;

        if (trimmed.Equals(ZhCnCode, StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("zh-SG", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("zh", StringComparison.OrdinalIgnoreCase))
            return ZhCnCode;

        if (trimmed.Equals(ZhTwCode, StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("zh-MO", StringComparison.OrdinalIgnoreCase))
            return ZhTwCode;

        if (trimmed.Equals(EnUsCode, StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("en", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("en-GB", StringComparison.OrdinalIgnoreCase))
            return EnUsCode;

        if (trimmed.Equals(JaJpCode, StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("ja", StringComparison.OrdinalIgnoreCase))
            return JaJpCode;

        lock (SyncRoot)
        {
            foreach (var existing in Packs.Keys)
            {
                if (existing.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                    return existing;
            }
        }

        // Preserve valid BCP-47 style custom language pack codes (e.g. "de-DE", "fr-FR", "ko-KR")
        if (trimmed.Length is >= 2 and <= 16 && trimmed.All(c => char.IsLetterOrDigit(c) || c == '-'))
            return trimmed;

        return AutoCode;
    }

    /// <summary>
    /// Resolves which registered language pack code matches a given OS <see cref="CultureInfo"/>.
    /// </summary>
    public static string DetectCodeFromCulture(CultureInfo? culture)
    {
        lock (SyncRoot)
        {
            return DetectCodeFromCultureLocked(culture);
        }
    }

    /// <summary>
    /// Resolves the language family for a given OS <see cref="CultureInfo"/>.
    /// </summary>
    public static ResolvedLanguage DetectFromCulture(CultureInfo? culture) =>
        MapCodeToFamily(DetectCodeFromCulture(culture));

    private static string DetectCodeFromCultureLocked(CultureInfo? culture)
    {
        if (culture == null || string.IsNullOrWhiteSpace(culture.Name))
            return EnUsCode;

        string name = culture.Name.Trim();

        // 1. Exact match against any registered pack (including external packs like de-DE, fr-FR, ko-KR)
        foreach (var packCode in Packs.Keys)
        {
            if (packCode.Equals(name, StringComparison.OrdinalIgnoreCase))
                return packCode;
        }

        // 2. Chinese script / region disambiguation
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("HK", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("MO", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Hant", StringComparison.OrdinalIgnoreCase))
            {
                return ZhTwCode;
            }
            return ZhCnCode;
        }

        // 3. Two-letter ISO prefix match against registered packs (e.g., "ja" -> "ja-JP", "de" -> "de-DE", "en" -> "en-US")
        string twoLetter = culture.TwoLetterISOLanguageName;
        if (!string.IsNullOrWhiteSpace(twoLetter))
        {
            if (twoLetter.Equals("en", StringComparison.OrdinalIgnoreCase))
                return EnUsCode;
            if (twoLetter.Equals("ja", StringComparison.OrdinalIgnoreCase))
                return JaJpCode;

            var prefixMatch = Packs.Keys.FirstOrDefault(k =>
                k.Equals(twoLetter, StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith(twoLetter + "-", StringComparison.OrdinalIgnoreCase));
            if (prefixMatch != null)
                return prefixMatch;
        }

        return EnUsCode;
    }

    private static ResolvedLanguage MapCodeToFamily(string code)
    {
        if (code.Equals(ZhCnCode, StringComparison.OrdinalIgnoreCase)) return ResolvedLanguage.ZhCn;
        if (code.Equals(ZhTwCode, StringComparison.OrdinalIgnoreCase)) return ResolvedLanguage.ZhTw;
        if (code.Equals(EnUsCode, StringComparison.OrdinalIgnoreCase)) return ResolvedLanguage.EnUs;
        if (code.Equals(JaJpCode, StringComparison.OrdinalIgnoreCase)) return ResolvedLanguage.JaJp;
        return ResolvedLanguage.Custom;
    }

    /// <summary>
    /// Registers or merges a single-language pack in memory.
    /// External packs with a built-in code (e.g. zh-CN, zh-TW, en-US, ja-JP) cleanly override matching keys
    /// whether keyed by Chinese source string or English string, while keeping unspecified keys on built-in defaults.
    /// </summary>
    public static void RegisterLanguagePack(LocalePack pack)
    {
        if (pack == null || string.IsNullOrWhiteSpace(pack.Code))
            throw new ArgumentException("Language pack code cannot be empty.", nameof(pack));

        string normalized = NormalizeCode(pack.Code);
        string code = normalized.Equals(AutoCode, StringComparison.OrdinalIgnoreCase)
            ? pack.Code.Trim().Replace('_', '-')
            : normalized;
        string? explicitName = string.IsNullOrWhiteSpace(pack.Name) ? null : pack.Name.Trim();

        lock (SyncRoot)
        {
            if (Packs.TryGetValue(code, out var existing))
            {
                if (explicitName != null && !string.Equals(explicitName, code, StringComparison.OrdinalIgnoreCase))
                    existing.Name = explicitName;
                existing.IsBuiltIn = existing.IsBuiltIn && pack.IsBuiltIn;
                foreach (var kv in pack.Translations)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                    existing.Translations[kv.Key] = kv.Value;
                    if (EnToZhKeyMap.TryGetValue(kv.Key, out var canonicalZhKey))
                        existing.Translations[canonicalZhKey] = kv.Value;
                }
            }
            else
            {
                var copy = new LocalePack
                {
                    Code = code,
                    Name = explicitName ?? code,
                    IsBuiltIn = pack.IsBuiltIn,
                    Translations = new Dictionary<string, string>(StringComparer.Ordinal)
                };
                foreach (var kv in pack.Translations)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                    copy.Translations[kv.Key] = kv.Value;
                    if (EnToZhKeyMap.TryGetValue(kv.Key, out var canonicalZhKey))
                        copy.Translations[canonicalZhKey] = kv.Value;
                }
                Packs[code] = copy;
            }
        }
    }

    /// <summary>
    /// Loads all standalone single-language JSON files (<c>*.json</c>) from <paramref name="localesDirectory"/>.
    /// Returns the number of external language pack files loaded.
    /// </summary>
    public static int LoadExternalLanguagePacks(string localesDirectory, bool notify = false)
    {
        if (string.IsNullOrWhiteSpace(localesDirectory) || !Directory.Exists(localesDirectory))
            return 0;

        int loadedCount = 0;
        foreach (string file in Directory.EnumerateFiles(localesDirectory, "*.json", SearchOption.TopDirectoryOnly)
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string json = File.ReadAllText(file, Encoding.UTF8);
                var pack = JsonSerializer.Deserialize<LocalePack>(json, PackJsonOptions);
                if (pack == null) continue;

                if (string.IsNullOrWhiteSpace(pack.Code))
                    pack.Code = Path.GetFileNameWithoutExtension(file);

                pack.IsBuiltIn = false;
                RegisterLanguagePack(pack);
                loadedCount++;
            }
            catch
            {
                // Ignore malformed third-party JSON files so startup never crashes.
            }
        }

        if (loadedCount > 0)
        {
            Configure(ConfiguredCode, forceNotify: notify);
        }

        return loadedCount;
    }

    /// <summary>
    /// Exports the built-in common single-language packs (<c>zh-CN.json</c>, <c>zh-TW.json</c>, <c>en-US.json</c>, <c>ja-JP.json</c>)
    /// as standalone JSON files in <paramref name="localesDirectory"/> so users can inspect, customize, or copy them to create new language packs.
    /// </summary>
    public static IReadOnlyList<string> ExportDefaultLanguagePacks(string localesDirectory, bool overwrite = false)
    {
        Directory.CreateDirectory(localesDirectory);
        var exportedFiles = new List<string>(4);

        LocalePack[] defaults;
        lock (SyncRoot)
        {
            defaults = new[]
            {
                BuildCompletePackSnapshotLocked(ZhCnCode, "简体中文 (Simplified Chinese)"),
                BuildCompletePackSnapshotLocked(ZhTwCode, "繁體中文 (Traditional Chinese)"),
                BuildCompletePackSnapshotLocked(EnUsCode, "English (US)"),
                BuildCompletePackSnapshotLocked(JaJpCode, "日本語 (Japanese)")
            };
        }

        foreach (var pack in defaults)
        {
            string filePath = Path.Combine(localesDirectory, $"{pack.Code}.json");
            if (!overwrite && File.Exists(filePath))
            {
                exportedFiles.Add(filePath);
                continue;
            }

            string json = JsonSerializer.Serialize(pack, PackJsonOptions);
            File.WriteAllText(filePath, json, new UTF8Encoding(false));
            exportedFiles.Add(filePath);
        }

        return exportedFiles;
    }

    /// <summary>
    /// Resets loaded language packs back to the 4 built-in common languages (useful for isolated unit tests).
    /// </summary>
    public static void ResetToBuiltInPacks()
    {
        lock (SyncRoot)
        {
            Packs.Clear();
            RegisterBuiltInPacksLocked();
        }
    }

    /// <summary>
    /// Applies the specified preference code (<c>"auto"</c>, <c>"zh-CN"</c>, <c>"zh-TW"</c>, <c>"en-US"</c>, <c>"ja-JP"</c>, or external pack code)
    /// and notifies subscribers when changed.
    /// </summary>
    public static void Configure(string? preferenceCode, CultureInfo? systemCultureOverride = null, bool forceNotify = false)
    {
        string normalized = NormalizeCode(preferenceCode);
        bool notify;

        lock (SyncRoot)
        {
            string resolvedCode = normalized.Equals(AutoCode, StringComparison.OrdinalIgnoreCase)
                ? DetectCodeFromCultureLocked(systemCultureOverride ?? CultureInfo.CurrentUICulture)
                : normalized;

            // If user configured a custom pack code that does not exist yet, fall back to system/en-US
            if (!Packs.ContainsKey(resolvedCode) &&
                !resolvedCode.Equals(ZhCnCode, StringComparison.OrdinalIgnoreCase) &&
                !resolvedCode.Equals(ZhTwCode, StringComparison.OrdinalIgnoreCase) &&
                !resolvedCode.Equals(EnUsCode, StringComparison.OrdinalIgnoreCase) &&
                !resolvedCode.Equals(JaJpCode, StringComparison.OrdinalIgnoreCase))
            {
                var prefixPack = Packs.Keys.FirstOrDefault(k =>
                    k.StartsWith(resolvedCode.Split('-')[0] + "-", StringComparison.OrdinalIgnoreCase));
                resolvedCode = prefixPack ?? DetectCodeFromCultureLocked(systemCultureOverride ?? CultureInfo.CurrentUICulture);
            }

            ResolvedLanguage family = MapCodeToFamily(resolvedCode);
            notify = forceNotify ||
                     _current != family ||
                     !string.Equals(_activeCode, resolvedCode, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(_configuredCode, normalized, StringComparison.OrdinalIgnoreCase);

            _configuredCode = normalized;
            _activeCode = resolvedCode;
            _current = family;
        }

        if (notify)
        {
            LanguageChanged?.Invoke();
        }
    }

    /// <summary>
    /// Resolves a localized string from the active single-language pack (<see cref="ActiveCode"/>),
    /// with zero-dependency fallback to built-in translations.
    /// </summary>
    public static string S(string zhCn, string enUs, string? zhTw = null, string? jaJp = null)
    {
        if (string.IsNullOrEmpty(zhCn))
            return enUs;

        lock (SyncRoot)
        {
            // Keep catalog updated so exporting a language pack includes every string used across the app
            if (!BuiltInCatalog.TryGetValue(zhCn, out var existing))
            {
                string resolvedTw = zhTw ?? ConvertToTraditional(zhCn);
                string resolvedJa = jaJp ?? TranslateToJapaneseFallback(zhCn, enUs);
                BuiltInCatalog[zhCn] = (enUs, resolvedTw, resolvedJa);
                if (!string.IsNullOrEmpty(enUs) && !EnToZhKeyMap.ContainsKey(enUs))
                    EnToZhKeyMap[enUs] = zhCn;
            }
            else if ((zhTw != null && existing.ZhTw != zhTw) || (jaJp != null && existing.JaJp != jaJp))
            {
                BuiltInCatalog[zhCn] = (
                    enUs,
                    zhTw ?? existing.ZhTw,
                    jaJp ?? existing.JaJp);
            }

            // 1. Check active single-language pack translations dictionary (supports both zh-CN key and en-US key)
            if (Packs.TryGetValue(_activeCode, out var activePack))
            {
                if (activePack.Translations.TryGetValue(zhCn, out string? byZh) && !string.IsNullOrEmpty(byZh))
                    return byZh;
                if (!string.IsNullOrEmpty(enUs) && activePack.Translations.TryGetValue(enUs, out string? byEn) && !string.IsNullOrEmpty(byEn))
                    return byEn;
            }

            // 2. Built-in fallback by language family
            return _current switch
            {
                ResolvedLanguage.ZhCn => zhCn,
                ResolvedLanguage.ZhTw => zhTw ?? (BuiltInCatalog.TryGetValue(zhCn, out var catTw) ? catTw.ZhTw : ConvertToTraditional(zhCn)),
                ResolvedLanguage.JaJp => jaJp ?? (BuiltInCatalog.TryGetValue(zhCn, out var catJa) ? catJa.JaJp : enUs),
                _ => enUs
            };
        }
    }

    /// <summary>
    /// Resolves a parameterized template string from the active single-language pack and formats it with <paramref name="args"/>.
    /// </summary>
    public static string Format(string zhCnTemplate, string enUsTemplate, params object?[] args)
    {
        string template = S(zhCnTemplate, enUsTemplate);
        try
        {
            return string.Format(CultureInfo.InvariantCulture, template, args);
        }
        catch (FormatException)
        {
            return string.Format(CultureInfo.InvariantCulture, enUsTemplate, args);
        }
    }

    private static LocalePack BuildCompletePackSnapshotLocked(string code, string displayName)
    {
        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        Packs.TryGetValue(code, out var registered);

        foreach (var (zhKey, tuple) in BuiltInCatalog)
        {
            string val = code switch
            {
                ZhCnCode => zhKey,
                ZhTwCode => tuple.ZhTw,
                EnUsCode => tuple.EnUs,
                JaJpCode => tuple.JaJp,
                _ => tuple.EnUs
            };

            if (registered != null)
            {
                if (registered.Translations.TryGetValue(zhKey, out var customZh) && !string.IsNullOrEmpty(customZh))
                    val = customZh;
                else if (registered.Translations.TryGetValue(tuple.EnUs, out var customEn) && !string.IsNullOrEmpty(customEn))
                    val = customEn;
            }

            translations[zhKey] = val;
        }

        if (registered != null)
        {
            foreach (var kv in registered.Translations)
            {
                if (!translations.ContainsKey(kv.Key))
                    translations[kv.Key] = kv.Value;
            }
        }

        return new LocalePack
        {
            Code = code,
            Name = registered?.Name ?? displayName,
            IsBuiltIn = true,
            Translations = translations
        };
    }

    private static void RegisterBuiltInPacksLocked()
    {
        var zhCnPack = new LocalePack { Code = ZhCnCode, Name = "简体中文 (Simplified Chinese)", IsBuiltIn = true };
        var zhTwPack = new LocalePack { Code = ZhTwCode, Name = "繁體中文 (Traditional Chinese)", IsBuiltIn = true };
        var enUsPack = new LocalePack { Code = EnUsCode, Name = "English (US)", IsBuiltIn = true };
        var jaJpPack = new LocalePack { Code = JaJpCode, Name = "日本語 (Japanese)", IsBuiltIn = true };

        foreach (var (zhKey, tuple) in BuiltInCatalog)
        {
            zhCnPack.Translations[zhKey] = zhKey;
            zhTwPack.Translations[zhKey] = tuple.ZhTw;
            enUsPack.Translations[zhKey] = tuple.EnUs;
            jaJpPack.Translations[zhKey] = tuple.JaJp;
        }

        Packs[ZhCnCode] = zhCnPack;
        Packs[ZhTwCode] = zhTwPack;
        Packs[EnUsCode] = enUsPack;
        Packs[JaJpCode] = jaJpPack;
    }

    private static void Seed(string zhCn, string enUs, string jaJp, string? zhTw = null)
    {
        BuiltInCatalog[zhCn] = (enUs, zhTw ?? ConvertToTraditional(zhCn), jaJp);
        if (!string.IsNullOrEmpty(enUs) && !EnToZhKeyMap.ContainsKey(enUs))
            EnToZhKeyMap[enUs] = zhCn;
    }

    private static void InitializeSeedCatalog()
    {
        // Language & Navigation Rail
        Seed("跟随系统语言 (Auto)", "System Default (Auto)", "システム言語に従う (Auto)", "跟隨系統語言 (Auto)");
        Seed("保管库", "Vault", "保管庫 (Vault)");
        Seed("核心管理", "Core CLI", "コア管理 (CLI)");
        Seed("偏好设置", "Settings", "環境設定");
        Seed("全局快捷填充", "Global Auto-Type", "グローバル自動入力");
        Seed("修改快捷键 →", "Change shortcut →", "ショートカット変更 →");
        Seed("未解锁", "Locked", "ロック中");
        Seed("正在检查状态…", "Checking status…", "状態を確認中…");
        Seed("连接账号", "Connect Account", "アカウント接続");
        Seed("保管库已解锁", "Vault Unlocked", "ロック解除済み");
        Seed("未配置核心", "CLI Missing", "CLI 未設定");
        Seed("保管库已锁定", "Vault Locked", "ロック中");
        Seed("尚未登录账号", "Not Signed In", "未ログイン");
        Seed("{0} 条登录记录", "{0} logins", "{0} 件のログイン");
        Seed("点击下方按钮解锁", "Click below to unlock", "下のボタンでロック解除");
        Seed("连接官方或自建服务", "Bitwarden / Vaultwarden", "公式・自前サーバー接続");
        Seed("锁定保管库", "Lock Vault", "保管庫をロック");
        Seed("配置核心", "Setup CLI", "CLI を設定");
        Seed("解锁保管库", "Unlock Vault", "ロック解除");
        Seed("{0} (冲突)", "{0} (Conflict)", "{0} (競合)");
        Seed("就绪", "Ready", "準備完了");
        Seed("处理中…", "Working…", "処理中…");

        // Tray Menu
        Seed("快捷填充 (Quick Auto-Type)", "Quick Auto-Type", "クイック自動入力 (Quick Auto-Type)");
        Seed("打开主界面", "Open WardType", "メイン画面を開く");
        Seed("立即锁定保管库", "Lock Vault Now", "今すぐロック");
        Seed("退出 WardType", "Quit WardType", "WardType を終了");
        Seed("已从系统托盘手动锁定保管库。", "Vault locked from system tray.", "システムトレイから保管庫をロックしました。");

        // Vault Master-Detail
        Seed("登录条目", "Logins", "ログイン項目");
        Seed("搜索名称、用户名或域名…", "Search name, username, or domain…", "名前、ユーザー名、ドメインを検索…");
        Seed("新建", "New", "新規");
        Seed("同步", "Sync", "同期");
        Seed("（无用户名）", "(No username)", "（ユーザー名なし）");
        Seed("{0} 规则", "{0} rules", "{0} ルール");
        Seed("请先配置 Bitwarden CLI 核心。", "Please configure the Bitwarden CLI core first.", "先に Bitwarden CLI コアを設定してください。");
        Seed("解锁后即可浏览和搜索条目。", "Unlock the vault to browse and search logins.", "ロックを解除すると項目を検索・閲覧できます。");
        Seed("登录账号后即可同步保管库。", "Connect your account to sync the vault.", "アカウントに接続すると保管庫を同期できます。");
        Seed("还没有登录记录，点击右上角「新建」或「同步」。", "No logins yet. Click 'New' or 'Sync' above.", "ログイン項目がありません。右上の「新規」または「同期」をクリックしてください。");
        Seed("没有符合搜索关键词的条目。", "No logins match your search.", "検索条件に一致する項目がありません。");
        Seed("保管库中还没有登录条目", "Your vault has no login items yet", "保管庫にログイン項目がまだありません");
        Seed("在左侧选择一条记录查看详情或配置桌面规则", "Select an item on the left to view details or configure desktop rules", "左側のリストから項目を選択すると詳細表示やデスクトップルールを設定できます");

        // Inspector Pane
        Seed("编辑条目", "Edit", "編集");
        Seed("回收站", "Trash", "ゴミ箱");
        Seed("桌面与通用登录凭据", "Desktop & Web Login", "デスクトップ＆汎用ログイン資格情報");
        Seed("复制", "Copy", "コピー");
        Seed("已复制用户名。", "Username copied.", "ユーザー名をコピーしました。");
        Seed("用户名", "Username", "ユーザー名");
        Seed("（未设置）", "(Not set)", "（未設定）");
        Seed("密码", "Password", "パスワード");
        Seed("显示", "Show", "表示");
        Seed("隐藏", "Hide", "隠す");
        Seed("安全复制", "Copy Securely", "安全にコピー");
        Seed("已复制密码（{0} 秒后自动清空剪贴板）。", "Password copied (clipboard clears in {0}s).", "パスワードをコピーしました（{0} 秒後にクリップボードを自動消去）。");
        Seed("复制验证码", "Copy Code", "コードをコピー");
        Seed("已复制动态验证码 (TOTP)。", "TOTP verification code copied.", "ワンタイムコード (TOTP) をコピーしました。");
        Seed("动态验证码 (2FA / TOTP)", "Verification Code (2FA / TOTP)", "ワンタイムコード (2FA / TOTP)");
        Seed("按住拖到目标窗口", "Drag to Target Window", "対象ウィンドウへドラッグ");
        Seed("手动添加…", "Add Rule…", "手動追加…");
        Seed("尚未配置桌面匹配规则。按住右上角「按住拖到目标窗口」拖向软件界面即可一键完成绑定，规则自动跨设备加密同步。",
            "No desktop Auto-Type rules configured yet. Drag 'Drag to Target Window' onto any desktop app to bind it and sync across devices.",
            "デスクトップ自動入力ルールが未設定です。右上の「対象ウィンドウへドラッグ」をアプリのウィンドウへドラッグするとワンクリックで紐付け・暗号化同期されます。");
        Seed("正则", "Regex", "正規表現");
        Seed("移除", "Remove", "削除");
        Seed("专属序列：{0}", "Sequence: {0}", "専用シーケンス：{0}");
        Seed("桌面 Auto-Type 匹配规则", "Desktop Auto-Type Matching Rules", "デスクトップ Auto-Type 一致ルール");
        Seed("在 Bitwarden 中设为「永不匹配」，不影响网页扩展填充", "Saved as 'Never match' in Bitwarden so browser autofill is unaffected", "Bitwarden 側では「一致しない (Never)」として保存され、ブラウザ拡張機能に影響しません");
        Seed("关联网站 URI", "Website URIs", "関連ウェブサイト URI");
        Seed("安全备注", "Secure Notes", "セキュリティメモ");
        Seed("正在捕获窗口：按住鼠标拖到目标桌面软件窗口上松开…", "Capturing window: drag onto the target desktop window and release…", "ウィンドウ検出中：対象アプリのウィンドウ上でマウスを離してください…");
        Seed("瞄准窗口：{0}  ·  {1}（松开鼠标打开规则预览）", "Target: {0}  ·  {1} (release to preview rule)", "ターゲット：{0}  ·  {1}（マウスを離すとルールプレビューを開きます）");

        // Guided Empty State Card
        Seed("安装或选择 Bitwarden 官方 CLI 核心", "Install or Select Official Bitwarden CLI", "公式 Bitwarden CLI コアの導入・選択");
        Seed("保管库已安全锁定", "Vault is Securely Locked", "保管庫は安全にロックされています");
        Seed("连接你的 Bitwarden 账号", "Connect Your Bitwarden Account", "Bitwarden アカウントに接続");
        Seed("WardType 通过官方 Bitwarden CLI 完成端到端加密同步，支持加速镜像一键下载并校验数字签名。",
            "WardType uses the official Bitwarden CLI for end-to-end encrypted sync, with one-click download, SHA-256 verification, and Authenticode signature checks.",
            "WardType は公式 Bitwarden CLI を通じてエンドツーエンド暗号化同期を行い、ワンクリック取得・SHA-256 検証・電子署名確認に対応しています。");
        Seed("解锁后可使用 {0} 在任意桌面软件中秒级搜索并自动输入账号密码。",
            "Once unlocked, press {0} in any desktop app to search and Auto-Type credentials in milliseconds.",
            "ロック解除後、任意のデスクトップアプリで {0} を押すと瞬時に検索・自動入力できます。");
        Seed("支持 Bitwarden 官方云（US / EU）及自建 Vaultwarden 服务器。",
            "Supports Bitwarden Official Cloud (US / EU) and self-hosted Vaultwarden servers.",
            "Bitwarden 公式クラウド (US / EU) および自前 Vaultwarden サーバーに対応しています。");
        Seed("前往核心管理", "Open Core CLI Manager", "コア管理を開く");
        Seed("立即解锁保管库", "Unlock Vault Now", "今すぐロック解除");
        Seed("登录 Bitwarden 账号", "Connect Bitwarden Account", "Bitwarden アカウントに接続");

        // Core Manager Page
        Seed("Bitwarden 核心管理", "Bitwarden Core CLI Manager", "Bitwarden コア CLI 管理");
        Seed("下载、校验与切换驱动保管库加密同步的官方 Bitwarden CLI。",
            "Download, verify, and switch the official Bitwarden CLI powering encrypted vault sync.",
            "保管庫の暗号化同期を担う公式 Bitwarden CLI のダウンロード・検証・切り替えを行います。");
        Seed("选择本地 {0}…", "Browse local {0}…", "ローカルの {0} を選択…");
        Seed("切换启用该版本", "Activate Selected Version", "選択バージョンを有効化");
        Seed("本机已下载管理的核心版本", "Managed Local CLI Versions", "ダウンロード済みのローカル CLI バージョン");
        Seed("尚未配置 Bitwarden CLI 核心", "Bitwarden CLI Not Configured", "Bitwarden CLI コアが未設定です");
        Seed("当前启用  ·  Bitwarden CLI v{0}", "Active  ·  Bitwarden CLI v{0}", "現在有効  ·  Bitwarden CLI v{0}");
        Seed("当前启用  ·  Bitwarden CLI", "Active  ·  Bitwarden CLI", "現在有効  ·  Bitwarden CLI");
        Seed("从 GitHub Releases 在线下载核心", "Download Official CLI from GitHub Releases", "GitHub Releases から公式 CLI をダウンロード");
        Seed("例如 https://proxy.example.com/ （留空则直连 GitHub，查询失败自动回退直连）",
            "e.g. https://proxy.example.com/ (leave blank for direct GitHub; auto-falls back on error)",
            "例: https://proxy.example.com/ （空欄で GitHub 直接接続、失敗時は自動的に直接接続へフォールバック）");
        Seed("已设为直连 GitHub。", "Configured for direct GitHub connection.", "GitHub 直接接続に設定しました。");
        Seed("可下载的官方 OSS 稳定版", "Available Official OSS Releases", "ダウンロード可能な公式 OSS 安定版");
        Seed("下载并启用", "Download & Activate", "ダウンロードして有効化");
        Seed("取消", "Cancel", "キャンセル");
        Seed("加速通道", "Mirror", "ミラー経由");
        Seed("GitHub 直连", "Direct GitHub", "GitHub 直接接続");
        Seed("已找到 {0}/{1} 个 OSS 版本。", "Found {0}/{1} OSS releases.", "OSS 版を {0}/{1} 件取得しました。");
        Seed("已加载 {0} 个 OSS 版本。", "Loaded {0} OSS releases.", "OSS 版を {0} 件読み込みました。");
        Seed("已查完发布记录，共找到 {0} 个符合条件的 OSS 版本。",
            "Reached the end of the release list and found {0} eligible OSS releases.", "リリース一覧の末尾まで検索し、条件を満たす OSS 版を {0} 件取得しました。");
        Seed("下载完成，正在执行 SHA-256 与发布者签名核验…", "Download complete. Verifying SHA-256 and publisher signature…", "ダウンロード完了。SHA-256 と発行元署名を検証しています…");
        Seed("正在下载 Bitwarden CLI v{0} · {1}%", "Downloading Bitwarden CLI v{0} · {1}%", "Bitwarden CLI v{0} をダウンロード中 · {1}%");

        // Settings Page & Language Pack Management
        Seed("界面语言与单语言包扩展 (i18n)", "Interface Language & Single-Language Packs (i18n)", "表示言語と単一言語パック拡張 (i18n)");
        Seed("默认自动跟随系统语言。支持将独立的单语言 JSON 包放入 WardTypeData/locales/ 目录扩展更多语言。",
            "Defaults to your OS language. Drop standalone single-language JSON files into the WardTypeData/locales/ folder to add or customize languages.",
            "既定では OS のシステム言語に自動追従します。WardTypeData/locales/ フォルダに単一言語 JSON ファイルを配置して言語を追加・カスタマイズできます。");
        Seed("刷新语言包", "Reload Packs", "言語パックを再読込");
        Seed("导出参考模板", "Export Templates", "テンプレート出力");
        Seed("打开语言包目录", "Open Locales Folder", "フォルダを開く");
        Seed("下载其他语言", "Download More Languages", "他の言語をダウンロード", "下載其他語言");
        Seed("语言包目录：{0}", "Locales folder: {0}", "言語パックフォルダ：{0}");
        Seed("已打开语言包目录：{0}", "Opened locales folder: {0}", "言語パックフォルダを開きました：{0}");
        Seed("无法打开目录：{0}", "Unable to open folder: {0}", "フォルダを開けませんでした：{0}");
        Seed("如何加载或扩展单语言包", "How to Load or Add Custom Single-Language Packs", "カスタム単一言語パックの読み込み・拡張方法");
        Seed("1. 程序已内置简中 / 繁中 / 英文 / 日文 4 套常用语言，默认不会在硬盘生成 WardTypeData/locales/ 目录。",
            "1. Four common languages (zh-CN, zh-TW, en-US, ja-JP) are built directly into WardType; no WardTypeData/locales/ folder is created until needed.",
            "1. 簡体字・繁体字・英語・日本語の 4 言語が内蔵されており、通常は WardTypeData/locales/ フォルダを作成しません。");
        Seed("2. 如需扩展其他语言，点击「打开语言包目录」（自动创建目录）或手动新建 WardTypeData/locales/，放入单语言 .json 文件（推荐 BCP-47 命名如 ko-KR.json、de-DE.json，含 code、name、translations 字段；如需参考结构可点右上角「导出参考模板」）。",
            "2. To add another language, click 'Open Locales Folder' (creates the folder on demand) or create WardTypeData/locales/ manually, and drop a standalone .json pack inside (BCP-47 names like ko-KR.json / de-DE.json recommended, with 'code', 'name', 'translations'; click 'Export Templates' if you want a sample).",
            "2. 他の言語を追加する場合は「フォルダを開く」をクリック（自動作成）するか手動で WardTypeData/locales/ を作成し、単一言語 .json ファイル（例: ko-KR.json、de-DE.json）を配置します。雛形が必要な場合は右上の「テンプレート出力」を使用できます。");
        Seed("3. 点击「刷新语言包」（或重启软件），新语言会自动出现在上方下拉菜单中，选中即可实时生效；未翻译词条自动回退英文。",
            "3. Click 'Reload Packs' (or restart WardType). The new language appears in the selector above and switches live; untranslated entries fall back to English.",
            "3. 「言語パックを再読込」をクリック（または再起動）すると上のドロップダウンに追加され即時切替できます。未翻訳項目は英語にフォールバックします。");
        Seed("已从 WardTypeData/locales/ 目录加载 {0} 个外部单语言包。",
            "Loaded {0} external language pack(s) from WardTypeData/locales/.",
            "WardTypeData/locales/ フォルダから {0} 個の外部言語パックを読み込みました。");
        Seed("未发现外部语言包文件，当前使用内置 4 套语言包。",
            "No external language packs found; using the 4 built-in languages.",
            "外部言語パックは見つかりませんでした。内蔵の 4 言語を使用しています。");
        Seed("已导出 {0} 份默认单语言包模板至：{1}",
            "Exported {0} default language pack template(s) to: {1}",
            "{0} 件の既定言語パックテンプレートを出力しました：{1}");
        Seed("请至少按住一个修饰键（Ctrl / Alt / Shift / Win）并搭配普通按键。",
            "Please hold at least one modifier key (Ctrl / Alt / Shift / Win) with a regular key.",
            "少なくとも 1 つの修飾キー (Ctrl / Alt / Shift / Win) と通常キーを同時に押してください。");
        Seed("组合键 {0} 已被其他程序占用，已自动保留原快捷键 {1}。",
            "Shortcut {0} is in use by another app; kept previous shortcut {1}.",
            "{0} は他のプログラムで使用中のため、元のショートカット {1} を維持しました。");

        // Security & Quick Unlock Card
        Seed("账号凭据、快捷解锁与安全防护", "Account Credentials, Quick Unlock & Security", "アカウント資格情報・クイック解除・セキュリティ");
        Seed("设置 / 修改快捷 PIN", "Set / Change Quick PIN", "クイック PIN の設定・変更");
        Seed("请先解锁保管库，再设置本地快捷 PIN。", "Please unlock the vault before setting a Quick PIN.", "先に保管庫のロックを解除してからクイック PIN を設定してください。");
        Seed("清除 PIN", "Clear PIN", "PIN を消去");
        Seed("已清除本地快捷 PIN。", "Cleared local Quick PIN.", "ローカルのクイック PIN を消去しました。");
        Seed("快捷 PIN：已启用", "Quick PIN: Enabled", "クイック PIN：有効");
        Seed("自动锁定策略", "Auto-Lock Policy", "自動ロックポリシー");
        Seed("关闭自动同步（仅手动）", "Off (Manual Sync Only)", "オフ（手動同期のみ）");
        Seed("每 15 分钟自动同步", "Every 15 minutes", "15 分ごとに自動同期");
        Seed("每 30 分钟自动同步", "Every 30 minutes", "30 分ごとに自動同期");
        Seed("每 60 分钟自动同步", "Every 60 minutes", "60 分ごとに自動同期");
        Seed("界面主题 (Dark / Light)", "Appearance Theme (Dark / Light)", "外観テーマ (Dark / Light)");
        Seed("跟随系统主题", "Follow System Theme", "システム設定に従う");
        Seed("浅色模式 (Light)", "Light Mode", "ライトモード");
        Seed("深色模式 (Dark)", "Dark Mode", "ダークモード");
        Seed("已开启 Windows 开机自启（最小化至系统托盘）。", "Enabled Windows startup (minimized to tray).", "Windows 自動起動（トレイ最小化）を有効にしました。");
        Seed("已关闭 Windows 开机自启。", "Disabled Windows startup.", "Windows 自動起動を無効にしました。");
        Seed("无法修改开机自启设置（请通过打包后的 WardType.exe 运行）。", "Could not update startup entry (run from packaged WardType.exe).", "自動起動設定を変更できませんでした（ビルド済み WardType.exe から実行してください）。");
        Seed("以管理员身份重启（支持管理员权限软件填充）", "Restart as Administrator (Support Elevated Apps)", "管理者として再起動（昇格アプリの自動入力対応）");
        Seed("复制脱敏诊断报告", "Copy Redacted Diagnostics", "診断レポートをコピー（匿名化済み）");
        Seed("已复制脱敏诊断报告到剪贴板（不含任何密码、邮箱或网址）。", "Redacted diagnostic report copied to clipboard (no secrets, emails, or URLs).", "匿名化済みの診断レポートをコピーしました（パスワードやURL等は含みません）。");

        // Vault Filters, Trash Confirmation & Custom Fields
        Seed("全部", "All", "すべて");
        Seed("★ 收藏", "★ Favorites", "★ お気に入り");
        Seed("已绑规则", "With Rules", "ルール付き");
        Seed("全部文件夹", "All Folders", "すべてのフォルダ");
        Seed("未分类", "No Folder", "フォルダなし");
        Seed("确认移至回收站", "Move to Trash?", "ゴミ箱に移動しますか？");
        Seed("确定要将「{0}」移至 Bitwarden 回收站吗？", "Are you sure you want to move '{0}' to the Bitwarden trash?", "「{0}」を Bitwarden のゴミ箱に移動してもよろしいですか？");
        Seed("自定义字段 (Custom Fields)", "Custom Fields", "カスタムフィールド");
        Seed("可在规则序列中使用 {FIELD:字段名} 自动输入", "Reference in custom sequences with {FIELD:FieldName}", "カスタムシーケンス内で {FIELD:フィールド名} として自動入力可能");
        Seed("已复制字段「{0}」。", "Copied field '{0}'.", "フィールド「{0}」をコピーしました。");
        Seed("隐藏字段", "Hidden", "隠しフィールド");
        Seed("文本字段", "Text", "テキスト");
        Seed("添加自定义字段", "Add Custom Field", "カスタムフィールドを追加");
        Seed("字段名（如：企业编码 / 二级密码）", "Field Name (e.g. TenantID / PIN)", "フィールド名（例: 企業コード / 第二パスワード）");
        Seed("字段值", "Field Value", "値");
        Seed("所属文件夹", "Folder", "フォルダ");

        // Standalone Password Generator
        Seed("密码生成器", "Password Generator", "パスワード生成");
        Seed("密码学随机生成强密码或高熵短语（支持一键安全复制）。", "Generate cryptographically random passwords or passphrases with secure copy.", "暗号論的に安全なランダムパスワードまたはパスフレーズを生成します。");
        Seed("随机密码", "Password", "ランダム文字列");
        Seed("随机短语 (Passphrase)", "Passphrase", "パスフレーズ");
        Seed("单词数量", "Words", "単語数");
        Seed("分隔符", "Separator", "区切り文字");
        Seed("首字母大写", "Capitalize", "先頭を大文字");
        Seed("附加数字", "Include Number", "数字を含める");

        // Elevated App Restart in Quick Access
        Seed("以管理员身份重启以支持填充", "Restart as Admin to Autofill", "管理者として再起動して入力対応");
        Seed("管理员窗口 · 建议按 Ctrl+Shift+C 安全复制，或提权后自动填充",
            "Elevated App · Press Ctrl+Shift+C to Copy, or Restart as Admin",
            "管理者権限ウィンドウ · Ctrl+Shift+C でコピー、または管理者として再起動してください");

        // Tray Header Alignment

        // Auto-Lock Policies
        Seed("1 分钟闲置后锁定", "After 1 minute of inactivity", "1 分間のアイドル後にロック");
        Seed("5 分钟闲置后锁定", "After 5 minutes of inactivity", "5 分間のアイドル後にロック");
        Seed("15 分钟闲置后锁定（推荐）", "After 15 minutes of inactivity (Recommended)", "15 分間のアイドル後にロック（推奨）");
        Seed("30 分钟闲置后锁定", "After 30 minutes of inactivity", "30 分間のアイドル後にロック");
        Seed("60 分钟闲置后锁定", "After 60 minutes of inactivity", "60 分間のアイドル後にロック");
        Seed("仅在系统锁屏或睡眠时锁定", "Only on system lock or sleep", "OS ロック画面またはスリープ時のみ");
        Seed("剪贴板密码自动清空（秒）", "Clear Clipboard After (seconds)", "クリップボード自動消去（秒）");

        // Auto-Type & Server Card
        Seed("Tab 切换输入框后等待（毫秒）", "Delay After Tab Key (ms)", "Tab キー移動後の待機時間（ミリ秒）");
        Seed("单字符输入间隔（毫秒，防丢字）", "Per-Character Interval (ms)", "文字入力間隔（ミリ秒・文字落ち防止）");
        Seed("Bitwarden 服务器地址（官方云 US / EU 或自建 Vaultwarden HTTPS 地址）", "Bitwarden Server URL (Official US / EU Cloud or self-hosted Vaultwarden HTTPS URL)", "Bitwarden サーバー URL（公式クラウド US / EU または自前 Vaultwarden HTTPS URL）");
        Seed("请输入有效的 HTTPS 服务器地址，例如 https://vault.bitwarden.com 。", "Please enter a valid HTTPS server URL, e.g. https://vault.bitwarden.com.", "有効な HTTPS サーバー URL（例: https://vault.bitwarden.com）を入力してください。");

        // Matching & Badges
        Seed("本机记忆", "Remembered", "ローカル記憶");
        Seed("应用匹配", "App Match", "アプリ一致");
        Seed("标题匹配", "Title Match", "タイトル一致");
        Seed("窗口标题", "Window Title", "ウィンドウタイトル");

        // macOS Accessibility & CodeSign
        Seed("前往辅助功能授权", "Grant Accessibility", "アクセシビリティを許可");
        Seed("未授予 macOS「辅助功能」权限 · 授权后即可读取窗口标题并自动填充，或按 Ctrl+Shift+C 安全复制",
            "macOS Accessibility Permission Required · Grant access for Auto-Type & window titles, or press Ctrl+Shift+C to copy",
            "macOS アクセシビリティ権限が必要です · 許可すると自動入力とウィンドウタイトル取得が有効になります（Ctrl+Shift+C で安全コピー可）");
        Seed("已授予 macOS 辅助功能权限", "macOS Accessibility Permission Granted", "macOS アクセシビリティ権限は許可済み");
        Seed("授权 macOS 辅助功能（启用自动填充）", "Grant macOS Accessibility Permission", "macOS アクセシビリティを許可（自動入力を有効化）");
        Seed("已打开「系统设置 → 隐私与安全性 → 辅助功能」，勾选 WardType 后立即生效。",
            "Opened System Settings → Privacy & Security → Accessibility; enable WardType to activate Auto-Type.",
            "「システム設定 → プライバシーとセキュリティ → アクセシビリティ」を開きました。WardType をオンにすると即時有効になります。");
        Seed("macOS 尚未授予 WardType「辅助功能」权限，无法模拟按键。请前往「系统设置 → 隐私与安全性 → 辅助功能」勾选 WardType，或暂时使用安全复制密码。",
            "macOS Accessibility permission is required to simulate keystrokes. Enable WardType in System Settings → Privacy & Security → Accessibility, or use ephemeral Copy Password.",
            "キー入力を送信するには macOS のアクセシビリティ権限が必要です。「システム設定 → プライバシーとセキュリティ → アクセシビリティ」で WardType を許可するか、安全コピーをご利用ください。");
        Seed("尚未授予「辅助功能」权限，无法读取窗口标题（Bundle ID 与应用名称仍可用；在系统设置授权后即可读取标题并自动填充）。",
            "Accessibility permission is not granted, so the window title cannot be read yet (Bundle ID and App Name still work; grant Accessibility in System Settings to enable title reading and Auto-Type).",
            "アクセシビリティ権限が未許可のためウィンドウタイトルを読み取れません（Bundle ID とアプリ名は利用可能です。システム設定で許可するとタイトル取得と自動入力が有効になります）。");
        Seed("目标窗口未公开窗口标题，建议使用 Bundle ID 或应用名称匹配。",
            "Target window has no visible title; matching by Bundle ID or App Name is recommended.",
            "対象ウィンドウにタイトルがありません。Bundle ID またはアプリ名での一致をおすすめします。");
        Seed("检测到修饰键（Ctrl/Option/Shift/Cmd）仍处于按下状态，已安全中止填充。",
            "Modifier keys (Ctrl/Option/Shift/Cmd) are still held down; autofill aborted safely.",
            "修飾キー（Ctrl/Option/Shift/Cmd）が押されたままのため、自動入力を安全に中止しました。");
        Seed("macOS codesign 未能验证 bw 的代码签名，核心已拒绝安装。",
            "macOS codesign could not verify the signature of bw; installation refused.",
            "macOS codesign による bw のコード署名検証に失敗したため、インストールを中止しました。");
        Seed("bw 的 macOS 代码签名发布者与 Bitwarden Inc. 不符，核心已拒绝安装。",
            "bw macOS code signing authority does not match Bitwarden Inc.; installation refused.",
            "bw の macOS 署名発行者が Bitwarden Inc. と一致しないため、インストールを中止しました。");

        // Shortcut Manager Page
        Seed("快捷键", "Shortcuts", "ショートカット");
        Seed("快捷键管理", "Shortcut Manager", "ショートカット管理");
        Seed("全部恢复默认", "Reset All Defaults", "すべて既定に戻す");
        Seed("集中查看、自定义与重置全局唤起、快捷填充面板与主窗口的全部快捷键；支持冲突自动检测。",
            "View, customize, and reset all Global, Quick Access, and Main Window shortcuts in one place with automatic conflict checks.",
            "グローバル起動・クイック入力パネル・メインウィンドウの全ショートカットを一元管理し、競合を自動検出します。");
        Seed("全局系统快捷键", "Global System Shortcut", "グローバルシステムショートカット");
        Seed("在任意桌面软件前台按下均可唤起，与其他软件冲突时会自动保留原热键。",
            "Active system-wide across all apps; automatically rolls back if occupied by another app.",
            "どのデスクトップアプリからでも起動可能。他アプリと競合時は元のキーを自動保持します。");
        Seed("快捷填充面板快捷键", "Quick Access Panel Shortcuts", "クイック入力パネルのショートカット");
        Seed("在 Spotlight 快捷填充面板打开时生效，点击右侧按键块即可直接录制修改。",
            "Active while Quick Access is open. Click any shortcut badge on the right to record a new key combo.",
            "クイック入力パネル表示中に有効です。右側のキー表示をクリックして変更できます。");
        Seed("主窗口效率快捷键", "Main Window Shortcuts", "メインウィンドウのショートカット");
        Seed("在 WardType 主界面聚焦时生效，加快搜索、新建、同步与锁定操作。",
            "Active while the WardType main window is focused for faster search, sync, and locking.",
            "WardType メインウィンドウがアクティブな時に有効です。検索・新規・同期・ロックを高速化します。");
        Seed("固定导航键：", "Fixed navigation: ", "固定ナビゲーションキー：");
        Seed("智能填充", "Smart Fill", "スマート入力");
        Seed("切换候选", "Select Item", "候補を選択");
        Seed("关闭 / 中止填充", "Close / Abort", "閉じる / 中止");
        Seed("已生效", "Active", "有効");
        Seed("被占用", "Conflict", "競合");
        Seed("重置", "Reset", "リセット");
        Seed("按下新组合键 (Esc 取消)…", "Press keys (Esc to cancel)…", "キーを入力 (Esc でキャンセル)…");
        Seed("已取消录制快捷键。", "Shortcut recording canceled.", "ショートカットの録音をキャンセルしました。");
        Seed("所有快捷键已恢复默认设置。", "All shortcuts have been restored to defaults.", "すべてのショートカットを既定値に戻しました。");
        Seed("唤起全局快捷填充面板", "Open Global Quick Access Panel", "グローバルクイック入力を開く");
        Seed("填充并自动回车提交", "Fill & Submit (Append Enter)", "入力して Enter 送信");
        Seed("仅填充用户名", "Type Username Only", "ユーザー名のみ入力");
        Seed("仅填充密码", "Type Password Only", "パスワードのみ入力");
        Seed("仅填充动态验证码 (TOTP)", "Type 2FA TOTP Code Only", "2FA ワンタイムコード (TOTP) のみ入力");
        Seed("安全复制密码（限时清空）", "Ephemeral Secure Copy Password", "パスワードを安全コピー（自動消去）");
        Seed("关联当前窗口为桌面规则", "Bind Current Window as Desktop Rule", "現在のウィンドウをデスクトップルールに関連付け");
        Seed("聚焦保管库搜索框", "Focus Vault Search", "保管庫検索にフォーカス");
        Seed("新建登录条目", "New Login Item", "ログイン項目を新規作成");
        Seed("立即同步保管库", "Sync Vault Now", "今すぐ保管庫を同期");
        Seed("打开密码生成器", "Open Password Generator", "パスワード生成器を開く");

        // Privilege & macOS Secure Input Indicators
        Seed("WardType (管理员)", "WardType (Admin)", "WardType (管理者)");
        Seed("管理员模式", "Administrator", "管理者モード");
        Seed("辅助功能已授权", "Accessibility Ready", "アクセシビリティ有効");
        Seed("点击授权辅助功能", "Grant Accessibility", "アクセシビリティを許可");
        Seed("检测到当前处于 macOS 安全输入模式（Secure Input，常见于系统密码框或开启安全键盘输入的终端），系统已屏蔽模拟按键，请使用安全复制粘贴。",
            "macOS Secure Event Input is active (e.g., system password prompt or Terminal Secure Keyboard Entry), which blocks simulated keystrokes. Use ephemeral Copy Password instead.",
            "macOS のセキュア入力モード（Secure Input）が有効なためキー送信がブロックされています。安全コピーをご利用ください。");

        // Startup Loading, Theme Switcher, Lock/Unlock Policy, Blur-Hide & Sync Refresh
        Seed("亮色模式", "Light Theme", "ライトテーマ");
        Seed("暗色模式", "Dark Theme", "ダークテーマ");
        Seed("跟随系统", "Follow System", "システムに従う");
        Seed("正在加载保管库数据…", "Loading Vault Data…", "保管庫データを読み込み中…");
        Seed("正在加载数据…", "Loading Vault…", "データを読み込み中…");
        Seed("加载中…", "Loading…", "読み込み中…");
        Seed("正在检测核心与加密会话", "Checking CLI & session", "CLI とセッションを確認中");
        Seed("正在检测 Bitwarden 核心与登录会话…", "Checking Bitwarden CLI and vault session…", "Bitwarden CLI とログイン状態を確認中…");
        Seed("正在检测核心并加载本地保管库会话，请稍候…", "Checking CLI core and restoring vault session, please wait…", "CLI と保管庫セッションを確認しています。しばらくお待ちください…");
        Seed("核心就绪。请点击「连接账号」登录 Bitwarden / Vaultwarden。", "CLI ready. Click 'Connect Account' to sign in to Bitwarden / Vaultwarden.", "CLI 準備完了。「アカウント接続」をクリックしてログインしてください。");
        Seed("账号已连接，请输入快捷 PIN 或主密码解锁保管库。", "Account connected. Enter Quick PIN or Master Password to unlock.", "アカウント接続済み。クイック PIN またはマスターパスワードを入力してロック解除してください。");
        Seed("账号已连接，请输入主密码解锁保管库。", "Account connected. Enter your Master Password to unlock.", "アカウント接続済み。マスターパスワードを入力してロック解除してください。");
        Seed("快捷 PIN 与自动锁定：请先登录 Bitwarden 账号", "Quick PIN & Auto-Lock: Sign in to enable", "クイック PIN・自動ロック: アカウントにログインすると有効になります");
        Seed("快捷 PIN：未设置（解锁时输入服务端主密码）", "Quick PIN: Not set (Master Password required to unlock)", "クイック PIN: 未設定（解除時にマスターパスワードを入力）");
        Seed("快捷填充面板失焦时自动隐藏", "Auto-Hide Quick Access on Blur", "フォーカス喪失時にクイック入力を自動で隠す");
        Seed("点击面板外部或切换到其他窗口时自动关闭悬浮填充面板", "Automatically dismiss the floating Quick Access panel when clicking outside or switching windows", "パネル外をクリックするか他ウィンドウへ切り替えると自動で閉じます");
        Seed("已开启：快捷填充面板失焦时自动隐藏。", "Enabled: Quick Access auto-hides when unfocused.", "有効化: フォーカス喪失時にクイック入力パネルを自動で閉じます。");
        Seed("已关闭：快捷填充面板失焦后保持显示（按 Esc 关闭）。", "Disabled: Quick Access stays visible until dismissed with Esc.", "無効化: Esc で閉じるまでクイック入力パネルを表示し続けます。");
        Seed("开机自动启动", "Launch at Windows Startup", "Windows 起動時に自動起動");
        Seed("登录系统后静默最小化到系统托盘，不打扰桌面", "Start minimized to the system tray automatically", "サインイン後にタスクトレイへ静かに最小化して起動します");
        Seed("若登录条目包含两步验证，填充后自动安全复制动态码", "Automatically copy live TOTP code to clipboard for 2FA entries", "2FA 付きの項目では自動入力後にワンタイムコードを自動で安全コピーします");
        Seed("检测到保管库已同步，该条目内容在远端已有更新。", "Vault sync detected newer remote changes for this item.", "保管庫の同期により、この項目の最新データが検出されました。");
        Seed("载入最新数据", "Load Latest", "最新データを読み込む");
        Seed("尚未登录 Bitwarden 账号", "Not Signed In to Bitwarden", "Bitwarden アカウントに未ログイン");
        Seed("输入密码…", "Enter secret…", "パスワードを入力…");

        // About, Self-Update & Changelog
        Seed("关于与更新", "About & Updates", "バージョン情報と更新");
        Seed("检查更新", "Check for Updates", "更新を確認");
        Seed("GitHub 仓库", "GitHub Repo", "GitHub リポジトリ");
        Seed("反馈问题", "Report Issue", "問題を報告");
        Seed("打开数据目录", "Open Data Folder", "データフォルダを開く");
        Seed("独立版", "Standalone", "スタンドアロン版");
        Seed("便携版", "Portable", "ポータブル版");
        Seed("桌面应用", "Desktop App", "デスクトップアプリ");
        Seed("面向 Bitwarden 与 Vaultwarden 的轻量桌面客户端，支持 Auto-Type 快捷填充、端到端加密同步，不收集遥测数据。",
            "Lightweight desktop client for Bitwarden and Vaultwarden with Auto-Type, end-to-end encrypted sync, and zero telemetry.",
            "Bitwarden と Vaultwarden 向けの軽量デスクトップクライアント。自動入力とエンドツーエンド暗号化同期に対応し、テレメトリは収集しません。",
            "適用於 Bitwarden 與 Vaultwarden 的輕量桌面用戶端，支援 Auto-Type 快捷填寫、端對端加密同步，且不收集遙測資料。");
        Seed("启动时静默检查更新", "Check for Updates Silently on Startup", "起動時にバックグラウンドで更新を確認");
        Seed("每 24 小时最多直连 GitHub 查询一次公开发行记录，发现新版时在侧栏提示",
            "Checks official GitHub releases at most once every 24 hours and shows new versions in the sidebar",
            "公式 GitHub リリースを 24 時間に最大 1 回確認し、新版をサイドバーに表示します");
        Seed("便携数据目录：{0}", "Portable Data Directory: {0}", "ポータブルデータフォルダ: {0}");
        Seed("软件更新（SHA-256 完整性校验）", "Software Update (SHA-256 Verified)", "ソフトウェア更新（SHA-256 検証付き）");
        Seed("直接从 GitHub 获取发行信息和 SHA-256 摘要。镜像可加速安装包下载，安装前始终核对官方摘要。",
            "Release information and SHA-256 checksums come directly from GitHub. Mirrors can speed up package downloads, which are always checked against the official checksum.",
            "リリース情報と SHA-256 チェックサムは GitHub から直接取得します。ミラーはダウンロードの高速化に使用でき、インストール前には公式チェックサムを必ず検証します。");
        Seed("Auto-Type 行为、服务器与网络", "Auto-Type Behavior, Server & Network", "自動入力の動作・サーバー・ネットワーク");
        Seed("GitHub HTTPS 加速前缀（可选，全局应用于核心下载与软件更新）",
            "GitHub HTTPS Mirror Prefix (Optional, shared by Core CLI & App Updates)",
            "GitHub HTTPS ミラー接頭辞（任意・コア管理とアプリ更新で共用）");
        Seed("配置加速…", "Configure Mirror…", "ミラー設定…");
        Seed("GitHub 通道：直连 GitHub（网络受限时可点击右侧配置加速前缀）",
            "GitHub Route: Direct GitHub (click Configure Mirror if needed)",
            "GitHub 経路: 直接接続（必要に応じて右側からミラー設定可能）");
        Seed("GitHub 通道：{0}（失败自动回退直连）",
            "GitHub Route: {0} (auto-falls back to direct)",
            "GitHub 経路: {0}（失敗時は直接接続へ自動切替）");
        Seed("配置 GitHub HTTPS 加速前缀", "Configure GitHub HTTPS Mirror", "GitHub HTTPS ミラー接頭辞を設定");
        Seed("例如 https://proxy.example.com/ （留空则直连 GitHub）",
            "e.g. https://proxy.example.com/ (leave blank for direct GitHub)",
            "例: https://proxy.example.com/ （空欄で GitHub 直接接続）");
        Seed("全局同步应用于「核心管理」与「关于与更新」（等同于偏好设置中的同名配置）。留空则直连 GitHub；若加速节点超时或不可用，系统会自动回退直连。",
            "Shared globally by both Core CLI and About & Updates (synced with Settings). Leave blank for direct GitHub; failed mirror requests automatically fall back to direct.",
            "コア管理とアプリ更新でグローバル共用されます（設定画面と連動）。空欄で直接接続し、ミラー障害時は自動で直接接続へ切り替わります。");
        Seed("恢复直连", "Use Direct", "直接接続に戻す");
        Seed("已保存全局加速前缀：{0}", "Saved global mirror prefix: {0}", "グローバルミラー接頭辞を保存しました: {0}");
        Seed("验证码密钥格式无效，无法解析生成动态码（请点击右上角「编辑条目」修正）",
            "Invalid authenticator key format; unable to generate code (click Edit to fix)",
            "認証キーの形式が無効なためコードを生成できません（右上の「編集」から修正してください）");
        Seed("快捷 PIN 仅支持英文字母和数字。",
            "Quick PIN supports ASCII letters and digits only.",
            "クイック PIN には半角英数字のみ使用できます。");
        Seed("下载并自动更新", "Download & Update", "ダウンロードして自動更新");
        Seed("下载并打开安装包", "Download Installer", "インストーラーをダウンロード");
        Seed("打开发布页", "Open Release Page", "リリースページを開く");
        Seed("更新日志 (Changelog)", "Release Notes & Changelog", "更新履歴 (Changelog)");
        Seed("查看当前版本信息、检查并安全安装 WardType 新版本，以及浏览各版本更新日志。",
            "Inspect build details, verify and install WardType updates securely, and browse release notes.",
            "現在のバージョン確認、WardType の安全な更新、および各バージョンの更新履歴を閲覧できます。");
        Seed("当前版本：WardType v{0}", "Current Version: WardType v{0}", "現在のバージョン: WardType v{0}");
        Seed("发现新版本：WardType v{0}（当前 v{1}）", "Update Available: WardType v{0} (current v{1})", "新しいバージョンが利用可能: WardType v{0}（現在 v{1}）");
        Seed("当前已是最新版本（v{0}）", "You're Up to Date (v{0})", "最新バージョンです（v{0}）");
        Seed("点击「检查更新」以查询 GitHub Releases 上的最新版。",
            "Select 'Check for Updates' to look for the latest version on GitHub Releases.",
            "「更新を確認」を押して GitHub Releases の最新版を確認してください。",
            "點擊「檢查更新」以查詢 GitHub Releases 上的最新版。");
        Seed("发布于 {0:yyyy-MM-dd}  ·  {1}", "Published {0:yyyy-MM-dd}  ·  {1}", "公開日 {0:yyyy-MM-dd}  ·  {1}");
        Seed("刷新日志", "Refresh Notes", "更新履歴を再取得", "重新整理日誌");
        Seed("正在从 GitHub Releases 获取更新日志…", "Loading release notes from GitHub Releases…",
            "GitHub Releases から更新履歴を取得しています…", "正在從 GitHub Releases 取得更新日誌…");
        Seed("GitHub Releases 暂无已发布的版本。", "No versions have been published on GitHub Releases yet.",
            "GitHub Releases に公開済みのバージョンはまだありません。", "GitHub Releases 暫無已發行的版本。");
        Seed("暂时无法获取 GitHub 更新日志，请点击「刷新日志」重试。", "Could not load GitHub release notes. Select 'Refresh Notes' to try again.",
            "GitHub の更新履歴を取得できませんでした。「更新履歴を再取得」を押して再試行してください。",
            "暫時無法取得 GitHub 更新日誌，請點擊「重新整理日誌」重試。");
        Seed("已开启启动时静默检查更新（每 24 小时最多一次）。", "Enabled silent startup update checks (at most once per 24h).", "起動時の自動更新確認を有効にしました（24 時間に最大 1 回）。");
        Seed("已关闭自动检查更新，仅在手动点击时检查。", "Disabled automatic update checks (manual check only).", "自動更新確認を無効にしました（手動確認のみ）。");

        // Complete Dialog, Rule Editor, Entry Editor, Quick Access, Core & Security Coverage
        Seed("API Key + 主密码（官方云推荐，免邮件设备验证）", "API Key + Master Password (Recommended for Cloud)", "API キー + マスターパスワード（公式クラウド推奨・メール認証不要）");
        Seed("API Key 凭据", "API Key Credentials", "API キー資格情報");
        Seed("Base32 密钥或 otpauth://totp/...（留空则无动态验证码）", "Base32 secret or otpauth://totp/... (optional)", "Base32 キーまたは otpauth://totp/...（空欄で TOTP 無効）");
        Seed("Bitwarden CLI 操作失败（{0}）：{1}", "Bitwarden CLI command failed ({0}): {1}", "Bitwarden CLI コマンドに失敗しました ({0}): {1}");
        Seed("Bundle ID（应用包标识）", "Bundle ID", "Bundle ID（アプリ識別子）");
        Seed("Client ID 不能为空。", "Client ID cannot be empty.", "Client ID を入力してください。");
        Seed("DELAY 毫秒数需在 10 到 5000 之间，例如 {DELAY 200}。", "DELAY must be between 10 and 5000 ms, e.g. {DELAY 200}.", "DELAY は 10〜5000 ミリ秒の範囲で指定してください（例: {DELAY 200}）。");
        Seed("GitHub 直连失败：{0}", "Direct GitHub query failed: {0}", "GitHub への直接接続に失敗しました: {0}");
        Seed("PIN 不正确（还可重试 {0} 次）。", "Incorrect PIN ({0} attempt(s) remaining).", "PIN が正しくありません（残り {0} 回）。");
        Seed("PIN 连续错误已达上限，已清除快捷解锁，请输入主密码。", "Too many failed PIN attempts. Quick PIN has been wiped; please enter your master password.", "PIN の入力失敗が上限に達したためクイック解除を削除しました。マスターパスワードを入力してください。");
        Seed("WardType v{0} 已是最新版本。", "WardType v{0} is up to date.", "WardType v{0} は最新バージョンです。");
        Seed("WardType 快捷填充", "WardType Quick Access", "WardType クイック入力");
        Seed("Windows 未能验证 bw.exe 的 Authenticode 数字签名，核心已拒绝安装。", "Windows could not verify the Authenticode signature of bw.exe; installation refused.", "bw.exe の Windows Authenticode 署名を検証できなかったため、インストールを中止しました。");
        Seed("Windows 阻止了模拟按键（目标窗口可能处于高权限隔离状态），已停止填充。", "Windows blocked simulated input (target window may run at higher integrity). Autofill stopped.", "Windows がキー送信をブロックしました（対象ウィンドウが管理者権限の可能性があります）。入力を中止しました。");
        Seed("bw.exe 的证书发布者与 Bitwarden Inc. 不符，核心已拒绝安装。", "bw.exe certificate publisher does not match Bitwarden Inc.; installation refused.", "bw.exe の署名発行者が Bitwarden Inc. と一致しないため、インストールを中止しました。");
        Seed("macOS 无法创建键盘输入事件，已停止填充。", "macOS failed to allocate a keyboard event; autofill stopped.", "macOS でキーボードイベントを作成できなかったため、自動入力を中止しました。");
        Seed("macOS 无法发送功能键事件，已停止填充。", "macOS failed to post special key event; autofill stopped.", "macOS で特殊キーイベントを送信できなかったため、自動入力を中止しました。");
        Seed("✓ 样本匹配命中", "✓ Matched", "✓ サンプル一致");
        Seed("✕ 样本未命中", "✕ No Match", "✕ 一致しません");
        Seed("「{0}」包含控制字符，无法通过模拟键盘输入，请使用安全复制。", "'{0}' contains control characters that cannot be typed via keyboard simulation. Use Secure Copy instead.", "「{0}」に制御文字が含まれているため自動入力できません。安全コピーをご利用ください。");
        Seed("上次检查时间：{0:yyyy-MM-dd HH:mm}。", "Last checked: {0:yyyy-MM-dd HH:mm}.", "最終確認: {0:yyyy-MM-dd HH:mm}。");
        Seed("下载体积超出 GitHub 发布声明大小，已中止。", "Downloaded size exceeded the published GitHub asset size; aborted.", "ダウンロードサイズが GitHub リリース情報の上限を超えたため中止しました。");
        Seed("下载地址跳转次数过多。", "Too many redirects while downloading archive.", "ダウンロード URL のリダイレクト回数が上限を超えました。");
        Seed("下载地址返回了无效的 HTTPS 跳转。", "Download URL returned an invalid HTTPS redirect.", "ダウンロード URL から無効な HTTPS リダイレクトが返されました。");
        Seed("下载完成，正在核验 SHA-256 完整性…", "Download complete. Verifying SHA-256 integrity…", "ダウンロード完了。SHA-256 の整合性を検証中…");
        Seed("下载完成，正在核验 SHA-256 摘要…", "Download complete. Verifying SHA-256 checksum…", "ダウンロード完了。SHA-256 チェックサムを検証中…");
        Seed("下载服务器返回 HTTP {0}。", "Download server returned HTTP {0}.", "ダウンロードサーバーが HTTP {0} を返しました。");
        Seed("不支持的序列占位符 '{{{0}}}'。支持 {{USERNAME}}、{{PASSWORD}}、{{TOTP}}、{{FIELD:字段名}}、{{TAB}}、{{SHIFT+TAB}}、{{ENTER}}、{{DELAY 200}}。", "Unsupported token '{{{0}}}'. Supported: {{USERNAME}}, {{PASSWORD}}, {{TOTP}}, {{FIELD:Name}}, {{TAB}}, {{SHIFT+TAB}}, {{ENTER}}, {{DELAY 200}}.", "未対応のトークン '{{{0}}}' です。対応: {{USERNAME}}, {{PASSWORD}}, {{TOTP}}, {{FIELD:項目名}}, {{TAB}}, {{SHIFT+TAB}}, {{ENTER}}, {{DELAY 200}}。");
        Seed("专属按键序列（可选）", "Custom Keystroke Sequence (Optional)", "専用キー入力シーケンス（任意）");
        Seed("两次输入的 PIN 不一致。", "The two PIN entries do not match.", "入力された 2 つの PIN が一致しません。");
        Seed("两步登录（{USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER}）", "Two-Step Login ({USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER})", "2 段階ログイン（{USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER}）");
        Seed("两步验证码 (TOTP，未开启请留空)", "2FA TOTP Code (Optional)", "2FA ワンタイムコード（未設定なら空欄）");
        Seed("两步验证码密钥 (TOTP)", "Authenticator Key (TOTP)", "2FA 認証キー (TOTP)");
        Seed("主密码 (Master Password) *", "Master Password *", "マスターパスワード *");
        Seed("主密码不正确，或账号登录已过期。", "Incorrect master password, or account session has expired.", "マスターパスワードが正しくないか、セッションの有効期限が切れています。");
        Seed("主密码仅用于向本地官方 CLI 换取内存会话，不会明文写入磁盘。", "Used locally with the official CLI to obtain an in-memory session; never stored in plaintext.", "ローカルの公式 CLI からメモリ内セッションを取得するためだけに使用され、平文で保存されません。");
        Seed("仅密码并回车（{PASSWORD}{ENTER}）", "Password + Enter ({PASSWORD}{ENTER})", "パスワードのみ + Enter（{PASSWORD}{ENTER}）");
        Seed("以「永不匹配」保存在条目 URI 中，跨设备自动同步。", "Stored as 'Never Match' URIs and synced across devices.", "「一致しない」URI として保存され、デバイス間で暗号化同期されます。");
        Seed("例如：user.xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx", "e.g. user.xxxxxxxx-xxxx-...", "例: user.xxxxxxxx-xxxx-...");
        Seed("例如：wechat.exe 或 ^财务系统.*", "e.g. wechat.exe or ^Finance.*", "例: slack.exe または ^社内システム.*");
        Seed("例如：企业微信 / Steam / 财务系统", "e.g. WeChat / Steam / Finance ERP", "例: Slack / Steam / 社内システム");
        Seed("保存", "Save", "保存");
        Seed("保存到保管库", "Save Item", "保管庫に保存");
        Seed("保存失败，请检查网络连接或同步后重试。", "Failed to save. Check your connection or sync first.", "保存に失敗しました。ネットワーク接続を確認するか同期後に再試行してください。");
        Seed("保存桌面规则", "Save Desktop Rule", "デスクトップルールを保存");
        Seed("保管库已解锁（共 {0} 条登录记录）。", "Vault unlocked ({0} logins).", "保管庫のロックを解除しました（全 {0} 件）。");
        Seed("保管库已锁定。", "Vault locked.", "保管庫をロックしました。");
        Seed("保管库已锁定，请先解锁。", "Vault is locked. Please unlock first.", "保管庫はロックされています。先にロック解除してください。");
        Seed("保管库当前已锁定，验证后将直接返回此填充面板。", "Vault is locked. Unlock to continue autofill.", "保管庫はロック中です。認証後そのまま自動入力を続行できます。");
        Seed("保管库闲置超时，已自动锁定。", "Vault auto-locked due to inactivity.", "一定時間操作がなかったため保管庫を自動ロックしました。");
        Seed("全局快捷键已更新为 {0}。", "Global shortcut updated to {0}.", "グローバルショートカットを {0} に更新しました。");
        Seed("关联窗口", "Bind App", "ウィンドウ関連付け");
        Seed("切换主密码", "Master Password", "マスターパスワードへ");
        Seed("加速查询失败（{0}）；回退直连也失败（{1}）。", "Mirror failed ({0}); fallback direct connection also failed ({1}).", "ミラー経由の取得に失敗 ({0}) し、直接接続への切替も失敗しました ({1})。");
        Seed("匹配值 / 正则表达式", "Match Value / Regex Pattern", "一致値 / 正規表現パターン");
        Seed("匹配字段", "Target Field", "対象フィールド");
        Seed("匹配方式", "Match Mode", "一致モード");
        Seed("压缩包内未找到有效的 {0} 可执行文件。", "Valid {0} executable was not found in the archive.", "アーカイブ内に有効な {0} 実行ファイルが見つかりませんでした。");
        Seed("发现 WardType 新版本 v{0}（当前 v{1}）。", "New WardType update available: v{0} (current v{1}).", "WardType の新バージョン v{0} が利用可能です（現在 v{1}）。");
        Seed("可执行文件名", "Executable Name", "実行ファイル名");
        Seed("命令行交互登录…", "CLI Terminal Login…", "CLI ターミナルログイン…");
        Seed("在后台通过本地官方 CLI 静默认证并直接解锁保管库，全程无需打开命令行窗口。", "Authenticates and unlocks silently via the official local CLI without opening a terminal window.", "ターミナル画面を開かず、バックグラウンドの公式 CLI で安全に認証・ロック解除します。");
        Seed("填充并登录（附 Enter）", "Fill & Submit (Enter)", "入力して送信（Enter 付き）");
        Seed("填充序列不能为空。", "Auto-Type sequence cannot be empty.", "入力シーケンスを空にすることはできません。");
        Seed("填充序列没有可执行的操作。", "Auto-Type sequence has no executable steps.", "入力シーケンスに実行可能な手順が含まれていません。");
        Seed("备注", "Notes", "メモ");
        Seed("复制密码", "Copy Pass", "パスワードコピー");
        Seed("复制密码并在 {0} 秒后自动清空剪贴板 ({1})", "Copy password and auto-clear clipboard after {0}s ({1})", "パスワードをコピーし {0} 秒後にクリップボードを自動消去 ({1})");
        Seed("安全备注（随 Bitwarden 加密同步）", "Encrypted notes (synced with Bitwarden)", "暗号化メモ（Bitwarden と同期）");
        Seed("安装前强制校验 ZIP 大小与 SHA-256 摘要；通过加速站获取元数据时，额外调用系统签名校验（Windows Authenticode / macOS codesign）核验 Bitwarden Inc. 官方发布者。", "Verifies ZIP size and SHA-256 digest before installation; when metadata comes via a mirror, also enforces OS code signature verification (Windows Authenticode / macOS codesign) for Bitwarden Inc.", "インストール前に ZIP サイズと SHA-256 を検証します。ミラー経由の場合は OS のコード署名（Windows Authenticode / macOS codesign）で Bitwarden Inc. を追加検証します。");
        Seed("完整窗口标题", "Window Title", "ウィンドウタイトル");
        Seed("官方云触发了新设备邮件或验证码拦截。请改选上方「API Key + 主密码」方式登录（网页端 Settings → Security → Keys 查看 API Key，可免新设备验证直接连接）。", "Bitwarden Cloud triggered new-device verification or CAPTCHA. Please switch to 'API Key + Master Password' mode above (Web Vault -> Settings -> Security -> Keys) to connect directly.", "公式クラウドで新デバイス確認または CAPTCHA が発生しました。上の「API キー + マスターパスワード」方式（Web 保管庫の Settings → Security → Keys）をご利用ください。");
        Seed("官方欧洲云 (EU)", "Official EU", "公式 EU クラウド");
        Seed("官方美国云 (US)", "Official US", "公式 US クラウド");
        Seed("尚未捕获窗口（可直接拖动上方瞄准器，或在下方手动填写）", "No window captured yet (drag crosshair above or enter manually below)", "ウィンドウ未取得（上の照準をドラッグするか、下に手動入力してください）");
        Seed("尚未配置可用的 Bitwarden CLI，请前往「核心管理」下载或选择本地核心。", "Bitwarden CLI is not configured. Open 'Core CLI' to download or select bw.exe.", "Bitwarden CLI が未設定です。「コア管理」からダウンロードまたはローカルファイルを選択してください。");
        Seed("尚未配置快捷 PIN。", "Quick PIN is not configured.", "クイック PIN は未設定です。");
        Seed("已为「{0}」绑定当前窗口规则并同步。", "Window rule bound to '{0}' and synced.", "「{0}」に現在のウィンドウのルールを関連付けて同期しました。");
        Seed("已取消软件更新下载。", "Software update download canceled.", "ソフトウェア更新のダウンロードをキャンセルしました。");
        Seed("已启用 Bitwarden CLI v{0}。", "Activated Bitwarden CLI v{0}.", "Bitwarden CLI v{0} を有効にしました。");
        Seed("已复制用户名（{0} 秒后自动清空剪贴板）。", "Username copied (auto-clears in {0}s).", "ユーザー名をコピーしました（{0} 秒後に自動消去）。");
        Seed("已完成向「{0}」的自动填充。", "Completed Auto-Type into '{0}'.", "「{0}」への自動入力が完了しました。");
        Seed("已完成自动填充，并安全复制动态验证码到剪贴板（{0} 秒后自动清空）。", "Auto-Type complete; live 2FA code copied securely (clears in {0}s).", "自動入力を完了し、2FA コードを安全コピーしました（{0} 秒後に自動消去）。");
        Seed("已将「{0}」快捷键更新为 {1}。", "Updated '{0}' shortcut to {1}.", "「{0}」のショートカットを {1} に更新しました。");
        Seed("已将「{0}」恢复默认快捷键 {1}。", "Restored '{0}' to default ({1}).", "「{0}」を既定のショートカット ({1}) に戻しました。");
        Seed("已将「{0}」移至回收站。", "Moved '{0}' to trash.", "「{0}」をゴミ箱に移動しました。");
        Seed("已手动锁定保管库。", "Vault locked manually.", "保管庫を手動ロックしました。");
        Seed("已捕获", "Captured", "取得済み");
        Seed("已授予 macOS 辅助功能权限，可读取窗口标题并自动填充。", "macOS Accessibility permission is granted for window titles and Auto-Type.", "macOS アクセシビリティ権限が許可されています（タイトル取得・自動入力が有効）。");
        Seed("已自动匹配当前平台安装包：{0}（{1}）。下载后将自动核验 SHA-256 摘要。", "Matched package for this platform: {0} ({1}). SHA-256 integrity is verified before installation.", "現在の環境用パッケージを検出しました: {0}（{1}）。ダウンロード後に SHA-256 を検証します。");
        Seed("已通过{0}核对 GitHub Releases，云端最新稳定版为 v{1}。", "Verified via {0}; latest published release is v{1}.", "{0}経由で GitHub Releases を確認しました。最新安定版は v{1} です。");
        Seed("已通过快捷 PIN 解锁保管库。", "Vault unlocked with Quick PIN.", "クイック PIN で保管庫のロックを解除しました。");
        Seed("已通过快捷键锁定保管库。", "Vault locked via keyboard shortcut.", "ショートカットキーで保管庫をロックしました。");
        Seed("已阻止打开无效或非 HTTP(S) 链接。", "Blocked opening an invalid or non-HTTP(S) link.", "無効または HTTP(S) 以外のリンクを開く操作をブロックしました。");
        Seed("序列", "Seq", "シーケンス");
        Seed("序列中存在多余的 '}'。", "Unexpected '}' in Auto-Type sequence.", "入力シーケンスに余分な '}' があります。");
        Seed("序列中存在未闭合的 '{'。", "Unclosed '{' in Auto-Type sequence.", "入力シーケンスに閉じられていない '{' があります。");
        Seed("序列字面量不能包含控制字符。", "Auto-Type literals cannot contain control characters.", "入力シーケンスのリテラルに制御文字は使用できません。");
        Seed("序列语法有误", "Invalid Sequence", "シーケンス構文エラー");
        Seed("应用 EXE", "App EXE", "アプリ EXE");
        Seed("应用 EXE 文件名（推荐）", "EXE Filename (Preferred)", "アプリ EXE ファイル名（推奨）");
        Seed("应用内快捷键已全部恢复默认，但默认全局快捷键 {0} 当前被其他程序占用。", "In-app shortcuts restored to defaults, but default global shortcut {0} is currently occupied by another app.", "アプリ内ショートカットを既定値に戻しましたが、グローバルショートカット {0} は他アプリに使用されています。");
        Seed("应用名称", "App Name", "アプリ名");
        Seed("应用显示名称", "App Display Name", "アプリ表示名");
        Seed("当前平台暂未启用原生键盘输入注入。", "Native keyboard injection is not enabled on this platform.", "このプラットフォームではネイティブキー入力注入がまだ有効ではありません。");
        Seed("当前环境无法访问系统剪贴板。", "System clipboard is unavailable.", "現在の環境ではクリップボードにアクセスできません。");
        Seed("当前瞄准", "Target", "照準中");
        Seed("快捷 PIN 数据已损坏，请使用主密码重新解锁。", "Quick PIN data is corrupted. Please unlock with your master password.", "クイック PIN データが破損しています。マスターパスワードでロック解除してください。");
        Seed("快捷 PIN 长度至少为 4 位。", "Quick PIN must be at least 4 characters.", "クイック PIN は 4 文字以上にしてください。");
        Seed("快捷解锁会话已失效，请使用主密码重新解锁。", "Quick unlock session expired. Please unlock with your master password.", "クイック解除セッションの有効期限が切れました。マスターパスワードでロック解除してください。");
        Seed("快捷键 {0} 与同一作用域下的「{1}」冲突，请更换其他组合键。", "Shortcut {0} conflicts with '{1}' in the same scope. Choose another combination.", "ショートカット {0} は同じスコープの「{1}」と競合しています。別のキーを選択してください。");
        Seed("所有快捷键已恢复为默认组合。", "All shortcuts restored to defaults.", "すべてのショートカットを既定値に戻しました。");
        Seed("执行 Windows 数字签名检查失败，核心未安装。", "Windows Authenticode signature check failed; CLI was not installed.", "Windows デジタル署名の検証に失敗したため、CLI をインストールしませんでした。");
        Seed("把当前捕获的窗口添加为该条目的同步桌面规则 ({0})", "Bind current window as a synced desktop rule for this item ({0})", "現在のウィンドウをこの項目の同期ルールとして関連付け ({0})");
        Seed("按住此处不放，拖动鼠标到目标应用窗口上松开", "Press & hold here, drag cursor onto target app window, and release", "ここを押したまま対象アプリウィンドウ上へドラッグして離します");
        Seed("换一个", "Regenerate", "再生成");
        Seed("排除易混淆字符 (O/0/l/1)", "Avoid ambiguous characters (O/0/l/1)", "紛らわしい文字を除外 (O/0/l/1)");
        Seed("提示：目标窗口为管理员权限，建议使用 Ctrl+Shift+C 安全复制密码。", "Note: Target runs as Administrator. Use Ctrl+Shift+C to copy password.", "注意: 対象ウィンドウは管理者権限です。Ctrl+Shift+C の安全コピーをご利用ください。");
        Seed("搜索名称、用户名或网站域名…", "Search name, username, or website domain…", "項目名・ユーザー名・ドメインを検索…");
        Seed("操作已取消或超时。", "Operation canceled or timed out.", "操作がキャンセルまたはタイムアウトしました。");
        Seed("操作未能完成：{0}", "Operation failed: {0}", "操作を完了できませんでした: {0}");
        Seed("改用主密码", "Master Password", "マスターパスワードを使う");
        Seed("改用快捷 PIN", "Use Quick PIN", "クイック PIN を使う");
        Seed("文件下载不完整，字节数与发布元数据不一致。", "Incomplete download: byte count does not match release metadata.", "ダウンロードが不完全です（ファイルサイズがリリース情報と一致しません）。");
        Seed("无效的会话密钥。", "Invalid session key.", "無効なセッションキーです。");
        Seed("无标题", "Untitled", "無題");
        Seed("无标题窗口", "Untitled", "無題のウィンドウ");
        Seed("无法切回原目标窗口，请将光标重新放回输入框后再试。", "Could not restore focus to the target window. Click the input field and try again.", "元の対象ウィンドウへフォーカスを戻せませんでした。入力欄をクリックして再試行してください。");
        Seed("无法启动 macOS codesign 校验进程。", "Unable to launch macOS codesign verifier.", "macOS codesign 検証プロセスを起動できませんでした。");
        Seed("无法打开 macOS 终端应用。", "Unable to launch macOS Terminal.", "macOS ターミナルを起動できませんでした。");
        Seed("无法更新快捷键。", "Unable to update shortcut.", "ショートカットを更新できませんでした。");
        Seed("无法编辑这个登录条目（可能已被移入回收站）。", "Cannot edit this login item (it may have been moved to trash).", "このログイン項目は編集できません（ゴミ箱へ移動された可能性があります）。");
        Seed("无法识别 Bitwarden CLI 的版本号。", "Unable to parse Bitwarden CLI version number.", "Bitwarden CLI のバージョン番号を読み取れませんでした。");
        Seed("无法识别保管库的登录状态。", "Unable to determine vault authentication status.", "保管庫のログイン状態を判別できませんでした。");
        Seed("无法读取 GitHub 版本列表。", "Could not read GitHub release list.", "GitHub リリース一覧を読み取れませんでした。");
        Seed("无法读取目标应用标识，请使用窗口标题或手动填写。", "Could not read target app identity; use Window Title or enter manually.", "対象アプリの識別子を取得できませんでした。ウィンドウタイトルを使用するか手動入力してください。");
        Seed("暂无网站 URI。", "No website URIs.", "Web サイト URI はありません。");
        Seed("暂未绑定桌面应用规则。", "No desktop application rules bound yet.", "デスクトップアプリルールはまだ設定されていません。");
        Seed("更新包 SHA-256 摘要校验失败，文件可能已损坏或被篡改，已拒绝安装。", "SHA-256 digest verification failed. Installation aborted.", "更新パッケージの SHA-256 検証に失敗したためインストールを中止しました。");
        Seed("更新包下载地址不在官方 GitHub Release 白名单内，已拒绝下载。", "Update download URL is outside the official GitHub Releases allowlist; download refused.", "更新パッケージのダウンロード URL が公式 GitHub Releases 許可リスト外のため中止しました。");
        Seed("更新包体积超出安全上限。", "Update package exceeds safety size limit.", "更新パッケージのサイズが安全上限を超えています。");
        Seed("更新包体积超出安全上限，已取消下载。", "Update package exceeds safety size limit.", "更新パッケージのサイズが安全上限を超えたためダウンロードを中止しました。");
        Seed("更新包大小异常，已拒绝安装。", "Update package size is invalid.", "更新パッケージのサイズが不正なためインストールを中止しました。");
        Seed("更新包字节大小与发布清单不一致，已拒绝安装。", "Downloaded file size does not match release metadata.", "ファイルサイズがリリース情報と一致しないためインストールを中止しました。");
        Seed("更新包已下载并校验通过：{0}", "Update downloaded and verified: {0}", "更新パッケージのダウンロードと検証が完了しました: {0}");
        Seed("更新包文件不存在。", "Downloaded update file does not exist.", "ダウンロードされた更新ファイルが見つかりません。");
        Seed("更新包文件名非法，已取消下载。", "Invalid update asset filename; download refused.", "更新パッケージのファイル名が不正なためダウンロードを中止しました。");
        Seed("更新压缩包内未找到有效的 WardType.exe。", "Valid WardType.exe was not found inside the update archive.", "更新アーカイブ内に有効な WardType.exe が見つかりませんでした。");
        Seed("更新失败：{0}", "Update failed: {0}", "更新に失敗しました: {0}");
        Seed("服务器地址 (HTTPS)", "Server URL (HTTPS)", "サーバー URL (HTTPS)");
        Seed("服务器地址不能为空。", "Server URL cannot be empty.", "サーバー URL を入力してください。");
        Seed("未找到该更新包的官方 SHA-256 摘要，已取消更新。", "No official SHA-256 digest is available for this update. Installation was canceled.", "公式 SHA-256 チェックサムが取得できないため、更新を中止しました。");
        Seed("未捕获到外部应用窗口（可重试拖动，或直接在下方输入）。", "No external window captured (drag again or enter manually below).", "外部アプリウィンドウを取得できませんでした（再度ドラッグするか下に入力してください）。");
        Seed("未检测到可填充的外部目标窗口（请先激活要输入的软件窗口再按快捷键）。", "No external target window detected. Focus the target application window before pressing the shortcut.", "対象ウィンドウが検出されませんでした。入力先のアプリ画面をアクティブにしてからショートカットを押してください。");
        Seed("未知大小", "Unknown size", "サイズ不明");
        Seed("未知应用", "Unknown App", "不明なアプリ");
        Seed("未知的快捷键操作项。", "Unknown shortcut action.", "不明なショートカット操作です。");
        Seed("未知进程", "Unknown", "不明なプロセス");
        Seed("本地快捷 PIN 已启用。", "Local Quick PIN enabled.", "ローカル クイック PIN を有効にしました。");
        Seed("条目名称 *", "Item Name *", "項目名 *");
        Seed("条目已保存到保管库。", "Item saved to vault.", "項目を保管庫に保存しました。");
        Seed("校验通过并已打开安装包，请将新版 WardType.app 拖入应用程序目录。", "Verified and opened update package. Drag WardType.app into Applications.", "検証に成功しパッケージを開きました。新しい WardType.app をアプリケーションフォルダへドラッグしてください。");
        Seed("校验通过，正在自动替换并重启 WardType…", "Verified! Applying update and restarting WardType…", "検証成功。WardType を自動置換して再起動しています…");
        Seed("核心压缩包 SHA-256 校验不匹配，已拒绝安装。", "CLI archive SHA-256 mismatch; installation refused.", "CLI アーカイブの SHA-256 が一致しないためインストールを中止しました。");
        Seed("桌面 Auto-Type 规则", "Desktop Auto-Type Rules", "デスクトップ自動入力ルール");
        Seed("桌面匹配规则已更新并同步。", "Desktop Auto-Type rules updated and synced.", "デスクトップ自動入力ルールを更新・同期しました。");
        Seed("检查更新失败：{0}", "Update check failed: {0}", "更新の確認に失敗しました: {0}");
        Seed("检测到修饰键（Ctrl/Alt/Shift/Win）仍处于按下状态，已安全中止填充。", "Modifier keys (Ctrl/Alt/Shift/Win) are still held down; autofill aborted safely.", "修飾キー（Ctrl/Alt/Shift/Win）が押されたままのため、自動入力を安全に中止しました。");
        Seed("检测到其他设备刚刚修改了该条目（版本冲突）。为避免覆盖远端密码或字段，已停止保存；请刷新查看最新内容后重试。", "Concurrent edit conflict detected: another device modified this item. Save aborted to prevent overwriting remote changes; please refresh and try again.", "他デバイスによる同時編集（バージョン競合）を検出しました。上書き防止のため保存を中止しました。同期後に再試行してください。");
        Seed("检测到按下 Esc，已中止填充。", "Esc pressed; autofill aborted.", "Esc キーが押されたため自動入力を中止しました。");
        Seed("检测到新版本，但未匹配到当前架构的预构建包，请点击「打开发布页」手动选择下载。", "A newer release was found, but no matching prebuilt asset for this architecture was detected. Open the Release page to download manually.", "新バージョンが見つかりましたが、この環境向けパッケージが自動一致しませんでした。「リリースページを開く」から手動取得してください。");
        Seed("检测到浏览器进程（{0}）。网页登录建议继续使用 Bitwarden 浏览器扩展按网址填充；WardType 不会按浏览器应用身份泛化匹配，已自动切换为「窗口标题」。", "Detected browser ({0}). Use the Bitwarden browser extension for websites; switched target field to Window Title.", "ブラウザ（{0}）を検出しました。Web サイトは公式ブラウザ拡張をご利用ください。対象フィールドを「ウィンドウタイトル」へ自動切替しました。");
        Seed("检测到版本冲突：远端条目已被其他设备更新，请先同步后再重试。", "Version conflict detected: remote item was updated by another device. Please sync and try again.", "バージョン競合を検出しました。他デバイスで更新されたため、同期後に再試行してください。");
        Seed("检测到物理按键干预，已安全中止填充。", "Physical keyboard input detected; autofill aborted safely.", "物理キー入力を検出したため、自動入力を安全に中止しました。");
        Seed("检测到目标输入框在开始前已改变，已中止自动输入。", "Focused input control changed before typing started; auto-type aborted.", "入力開始前に対象フィールドが変更されたため、自動入力を中止しました。");
        Seed("检测到鼠标点击，已安全中止填充。", "Mouse click detected; autofill aborted safely.", "マウスクリックを検出したため、自動入力を安全に中止しました。");
        Seed("正则匹配", "Regex Match", "正規表現一致");
        Seed("正则无效", "Invalid Regex", "無効な正規表現");
        Seed("正则表达式语法错误：{0}", "Invalid regex syntax: {0}", "正規表現の構文エラー: {0}");
        Seed("正在下载 WardType v{0} · {1}%", "Downloading WardType v{0} · {1}%", "WardType v{0} をダウンロード中 · {1}%");
        Seed("正在下载 WardType v{0}…", "Downloading WardType v{0}…", "WardType v{0} をダウンロード中…");
        Seed("正在与服务器同步保管库…", "Syncing vault with server…", "サーバーと保管庫を同期中…");
        Seed("正在加密保存条目…", "Encrypting and saving item…", "項目を暗号化して保存中…");
        Seed("正在同步最新条目并合并桌面规则…", "Syncing latest item and merging desktop rules…", "最新データを同期してデスクトップルールをマージ中…");
        Seed("正在录制「{0}」：请直接按下新组合键（支持 Ctrl / Alt / Shift / Win + 字母、数字、空格、回车或功能键；按 Esc 取消）。", "Recording '{0}': press a new key combination now (Ctrl / Alt / Shift / Win + key; press Esc to cancel).", "「{0}」を録音中: 新しいキーの組み合わせを押してください（Esc でキャンセル）。");
        Seed("正在探测… 将指针移到目标应用窗口上松开鼠标！", "Detecting… Move cursor over target window and release!", "検出中… 対象アプリウィンドウ上へ移動してマウスを離してください！");
        Seed("正在从官方 GitHub 检查 WardType 更新…", "Checking for WardType updates on GitHub…", "公式 GitHub で WardType の更新を確認中…");
        Seed("正在直连 GitHub 查询 CLI 版本…", "Querying CLI releases directly from GitHub…", "GitHub から直接 CLI バージョン一覧を取得中…");
        Seed("正在获取发布校验文件 SHA256SUMS.txt…", "Fetching SHA256SUMS.txt…", "チェックサムファイル SHA256SUMS.txt を取得中…");
        Seed("正在通过 GitHub 加速地址查询 CLI 版本…", "Querying CLI releases via GitHub mirror…", "GitHub ミラー経由で CLI バージョン一覧を取得中…");
        Seed("正在配置服务器并向 Bitwarden CLI 验证凭据…", "Configuring server and verifying credentials with Bitwarden CLI…", "サーバーを設定し Bitwarden CLI で認証中…");
        Seed("没有匹配的登录条目。", "No matching login items found.", "一致するログイン項目がありません。");
        Seed("浏览器 EXE 不参与应用匹配", "Browser EXE Ignored", "ブラウザ EXE は除外");
        Seed("浏览器 · 网页推荐用官方扩展", "Browser · Use Browser Extension for Sites", "ブラウザ · Web サイトは公式拡張を推奨");
        Seed("浏览器进程名代表整个浏览器，请改选「窗口标题」或使用官方浏览器扩展。", "Browser process names match all tabs. Select 'Window Title' or use the browser extension.", "ブラウザ実行ファイルは全タブに一致するため、「ウィンドウタイトル」を選ぶか公式ブラウザ拡張をご利用ください。");
        Seed("添加 / 拖动捕获窗口规则…", "Add / Drag Window Rule…", "ウィンドウルールを追加 / ドラッグ取得…");
        Seed("添加桌面 Auto-Type 匹配规则", "Add Desktop Auto-Type Rule", "デスクトップ自動入力ルールを追加");
        Seed("添加网址", "Add URI", "URI を追加");
        Seed("点击打开「系统设置 → 隐私与安全性 → 辅助功能」授权 WardType。", "Click to open System Settings → Privacy & Security → Accessibility.", "クリックして「システム設定 → プライバシーとセキュリティ → アクセシビリティ」を開きます。");
        Seed("版本接口返回了不安全的跳转地址。", "Release API returned an unsafe redirect URL.", "リリース API から安全でないリダイレクト先が返されました。");
        Seed("版本查询重定向次数过多。", "Too many redirects while querying releases.", "リリース確認時のリダイレクト回数が上限を超えました。");
        Seed("生成密码", "Generate", "生成");
        Seed("生成的桌面规则 URI（以「永不匹配」随 Bitwarden 加密同步）", "Generated Desktop URI (Synced with 'Never Match' in Bitwarden)", "生成されたデスクトップルール URI（「一致しない」で Bitwarden 同期）");
        Seed("用户名 / 邮箱 / 手机号", "Username / Email / Phone", "ユーザー名 / メール / 電話番号");
        Seed("登录密码", "Password", "パスワード");
        Seed("登录尚未完成。", "Sign-in was not completed.", "サインインが完了していません。");
        Seed("登录成功！请解锁保管库。", "Signed in! Please unlock your vault.", "サインイン完了！保管庫のロックを解除してください。");
        Seed("目标应用", "Target App", "対象アプリ");
        Seed("目标窗口以管理员权限运行（Windows UIPI 隔离），普通进程无法直接注入按键。请使用面板上的「复制密码」（30 秒自动清空剪贴板）或以管理员身份运行 WardType。", "Target window is running as Administrator (Windows UIPI isolation). Use 'Copy Password' (auto-clears clipboard) or run WardType as Administrator.", "対象ウィンドウは管理者権限（Windows UIPI 保護）のためキー送信できません。「パスワードコピー」を使うか WardType を管理者として実行してください。");
        Seed("目标窗口未公开窗口标题，建议使用应用 EXE 名称匹配。", "Target window has no visible title; matching by App EXE Name is recommended.", "対象ウィンドウにタイトルがありません。アプリ EXE 名での一致をおすすめします。");
        Seed("目标窗口权限较高或受系统保护，无法读取其 EXE 名称（可手动输入或改用窗口标题）。", "Target window is elevated or protected by the OS; EXE name cannot be read (enter manually or match by window title).", "対象ウィンドウが保護されているため EXE 名を読み取れません（手動入力するかタイトル一致を使用してください）。");
        Seed("目标窗口焦点已切换，已立即中止自动输入以保护密码。", "Target window lost focus; auto-type aborted immediately to protect credentials.", "対象ウィンドウからフォーカスが外れたため、保護のため自動入力を中止しました。");
        Seed("等待输入规则值", "Enter Pattern", "パターンを入力");
        Seed("粘贴 Personal API Key 的 client_secret", "Paste Personal API Key client_secret", "Personal API Key の client_secret を貼り付け");
        Seed("精确匹配", "Exact Match", "完全一致");
        Seed("精确匹配（推荐）", "Exact Match", "完全一致（推奨）");
        Seed("系统锁屏或挂起，保管库已自动锁定。", "System locked or suspended; vault locked automatically.", "画面ロックまたはスリープを検出したため保管庫を自動ロックしました。");
        Seed("绑定桌面应用的 EXE 身份或窗口标题，按快捷键时自动将该条目置顶推荐。", "Bind desktop app executable or window title to prioritize this login in Quick Access.", "デスクトップアプリの EXE 名やウィンドウタイトルを紐付け、クイック入力で最上位に表示します。");
        Seed("编辑", "Edit", "編集");
        Seed("编辑桌面匹配规则", "Edit Desktop Rule", "デスクトップルールを編集");
        Seed("编辑登录条目", "Edit Login Item", "ログイン項目を編集");
        Seed("网站 URI（供浏览器扩展使用，原样保留匹配方式）", "Website URIs (Preserved for Browser Extension)", "Web サイト URI（ブラウザ拡張用に一致設定を保持）");
        Seed("网络连接失败", "Network connection failed", "ネットワーク接続に失敗しました");
        Seed("网络连接失败，请检查网络或加速地址配置。", "Network error. Please check your connection or mirror URL.", "ネットワークエラーが発生しました。接続状態またはミラー設定を確認してください。");
        Seed("自动提交登录（{USERNAME}{TAB}{PASSWORD}{ENTER}）", "Auto-Submit ({USERNAME}{TAB}{PASSWORD}{ENTER})", "自動送信ログイン（{USERNAME}{TAB}{PASSWORD}{ENTER}）");
        Seed("自动（应用/标题）", "Auto (App / Title)", "自動（アプリ / タイトル）");
        Seed("自定义填充序列无效。", "Invalid custom keystroke sequence.", "カスタムキー入力シーケンスが無効です。");
        Seed("自建 Vaultwarden", "Self-Hosted", "セルフホスト");
        Seed("获取位置：登录网页保管库 → 设置 (Settings) → 安全 (Security) → 密钥 (Keys) → 查看 API Key。", "Where to find: Web Vault → Settings → Security → Keys → View API Key.", "取得手順: Web 保管庫 → Settings → Security → Keys → View API Key。");
        Seed("解压出的 WardType.exe 文件头无效，已取消替换。", "Extracted WardType.exe has an invalid PE header.", "展開された WardType.exe のヘッダーが無効なため置換を中止しました。");
        Seed("解锁", "Unlock", "ロック解除");
        Seed("解锁 WardType 保管库", "Unlock WardType", "WardType のロック解除");
        Seed("解锁并继续", "Unlock", "解除して続行");
        Seed("解锁未成功，请核对输入。", "Unlock failed. Please verify your input.", "ロック解除に失敗しました。入力内容を確認してください。");
        Seed("认证方式", "Authentication Method", "認証方式");
        Seed("设为收藏条目（优先排序）", "Favorite (prioritize in lists)", "お気に入りに登録（優先表示）");
        Seed("设置本地快捷 PIN", "Set Local Quick PIN", "ローカル クイック PIN の設定");
        Seed("试匹配样本（可修改文本测试边界情况）", "Sample Input (Editable for Live Preview)", "テストサンプル（編集して一致確認可能）");
        Seed("该条目没有保存密码。", "No password saved on this item.", "この項目にはパスワードが保存されていません。");
        Seed("该条目没有保存用户名。", "No username saved on this item.", "この項目にはユーザー名が保存されていません。");
        Seed("该条目的「{0}」为空，请改用其他填充方式或先补充条目内容。", "The '{0}' field is empty on this entry. Choose another fill mode or edit the entry first.", "この項目の「{0}」は空です。別の入力方式を選ぶか先に内容を編集してください。");
        Seed("该版本未填写详细更新日志，可点击上方「打开发布页」查看完整提交记录。", "No detailed release notes provided for this version. Open the Release page to view commits.", "このバージョンの詳細な変更履歴はありません。上の「リリースページを開く」から確認できます。");
        Seed("该账号开启了两步验证 (2FA)，请填入当前 6 位动态验证码，或改用「API Key + 主密码」方式登录。", "This account requires Two-Step Login (2FA). Please enter your 6-digit TOTP code or use 'API Key + Master Password' mode.", "このアカウントでは 2 段階認証 (2FA) が有効です。6 桁の TOTP コードを入力するか、「API キー + マスターパスワード」をご利用ください。");
        Seed("请先下载或选择官方 Bitwarden CLI 核心，再填写连接凭据。", "Please download or select the official Bitwarden CLI before connecting your account.", "アカウントを接続する前に、公式 Bitwarden CLI をダウンロードまたは選択してください。");
        Seed("请先在 WardType 主窗口连接 Bitwarden 账号。", "Connect your Bitwarden account in the main window first.", "先に WardType メインウィンドウで Bitwarden アカウントに接続してください。");
        Seed("请在弹出的官方 Bitwarden CLI 终端窗口完成登录…", "Please complete sign-in in the official Bitwarden CLI terminal window…", "開いた公式 Bitwarden CLI ターミナルでログインを完了してください…");
        Seed("请在终端设置 BITWARDENCLI_APPDATA_DIR=\"{0}\" 后运行 bw login，或使用界面表单登录。", "Run 'BITWARDENCLI_APPDATA_DIR=\"{0}\" bw login' in a terminal, or use the in-app login form.", "ターミナルで BITWARDENCLI_APPDATA_DIR=\"{0}\" を設定して bw login を実行するか、アプリのログイン画面をご利用ください。");
        Seed("请填写完整的 Client ID 与 Client Secret。", "Please enter both Client ID and Client Secret.", "Client ID と Client Secret の両方を入力してください。");
        Seed("请完整填写 Client ID 和 Client Secret。", "Please enter both Client ID and Client Secret.", "Client ID と Client Secret の両方を入力してください。");
        Seed("请指定自定义字段名称，例如 {FIELD:企业编码}。", "Specify a custom field name, e.g. {FIELD:TenantID}.", "カスタムフィールド名を指定してください（例: {FIELD:TenantID}）。");
        Seed("请检查登录状态或网络连接。", "Please check your login status or network connection.", "ログイン状態またはネットワーク接続を確認してください。");
        Seed("请求超时", "Request timed out", "リクエストがタイムアウトしました");
        Seed("请确认目标输入框已有光标，按 Enter 执行自动输入。", "Ensure target input field is focused, then press Enter to autofill.", "対象入力欄にカーソルがあることを確認し、Enter で自動入力します。");
        Seed("请移动到 WardType 以外的目标软件窗口…", "Move cursor onto an external application window…", "WardType 以外の対象アプリウィンドウへカーソルを移動してください…");
        Seed("请输入 Bitwarden 主密码。", "Please enter your Bitwarden master password.", "Bitwarden マスターパスワードを入力してください。");
        Seed("请输入 Bitwarden 账号邮箱。", "Please enter your Bitwarden account email.", "Bitwarden アカウントのメールアドレスを入力してください。");
        Seed("请输入主密码。", "Please enter your Master Password.", "マスターパスワードを入力してください。");
        Seed("请输入快捷 PIN。", "Please enter your Quick PIN.", "クイック PIN を入力してください。");
        Seed("请输入有效的 HTTPS 加速前缀，例如 https://proxy.example.com/ 。", "Please enter a valid HTTPS mirror prefix, e.g. https://proxy.example.com/.", "有効な HTTPS ミラー接頭辞を入力してください（例: https://proxy.example.com/）。");
        Seed("请输入条目名称。", "Please enter an item name.", "項目名を入力してください。");
        Seed("请选择有效的 {0} 文件。", "Please select a valid {0} file.", "有効な {0} ファイルを選択してください。");
        Seed("账号凭据验证未通过，请核对服务器地址、API Key / 邮箱与主密码是否正确。", "Authentication failed. Please check your Server URL, API Key / Email, and Master Password.", "認証に失敗しました。サーバー URL・API キー / メール・マスターパスワードを確認してください。");
        Seed("账号密码凭据", "Account Credentials", "アカウント資格情報");
        Seed("账号已连接并解锁（共 {0} 条登录记录）。", "Account connected and unlocked ({0} logins).", "アカウントに接続しロック解除しました（全 {0} 件）。");
        Seed("账号邮箱 *", "Email Address *", "メールアドレス *");
        Seed("账号邮箱不能为空。", "Email address cannot be empty.", "メールアドレスを入力してください。");
        Seed("输入 4 位以上快捷 PIN…", "Enter Quick PIN…", "4 文字以上のクイック PIN を入力…");
        Seed("输入 Bitwarden 主密码", "Enter Bitwarden Master Password", "Bitwarden マスターパスワードを入力");
        Seed("输入 Bitwarden 主密码…", "Enter Master Password…", "マスターパスワードを入力…");
        Seed("输入 Bitwarden 主密码解锁", "Unlock with Master Password", "マスターパスワードでロック解除");
        Seed("输入 Bitwarden 主密码（用于本地解密保管库）", "Enter Bitwarden Master Password", "Bitwarden マスターパスワードを入力");
        Seed("输入主密码按 Enter…", "Enter Master Password and press Enter…", "マスターパスワードを入力して Enter…");
        Seed("输入快捷 PIN 按 Enter…", "Enter Quick PIN and press Enter…", "クイック PIN を入力して Enter…");
        Seed("输入快捷 PIN 解锁", "Unlock with Quick PIN", "クイック PIN でロック解除");
        Seed("输入或使用检测到的窗口属性值进行实时试匹配…", "Enter sample text to test matching live…", "サンプルテキストを入力してリアルタイムで一致テスト…");
        Seed("输入本地快捷 PIN", "Enter Local Quick PIN", "ローカル クイック PIN を入力");
        Seed("输入样本可预览命中", "Enter Sample", "サンプルを入力");
        Seed("返回内容不是有效的 GitHub Release JSON。", "Response is not valid GitHub Release JSON.", "応答が有効な GitHub Release JSON ではありません。");
        Seed("这个条目不是登录类型记录。", "This item is not a login record.", "この項目はログイン形式のレコードではありません。");
        Seed("这个条目没有可用的动态验证码 (TOTP)。", "This item does not have a valid TOTP verification code.", "この項目には有効な 2FA コード (TOTP) がありません。");
        Seed("远端保管库版本已更新（检测到并发冲突），请先同步后再重试。", "Remote vault revision changed (concurrent edit conflict). Please sync and try again.", "リモートの保管庫が更新されています（競合検出）。同期後に再試行してください。");
        Seed("连接 Bitwarden / Vaultwarden 账号", "Connect Bitwarden / Vaultwarden", "Bitwarden / Vaultwarden に接続");
        Seed("连接 Bitwarden 账号", "Connect Bitwarden Account", "Bitwarden アカウントに接続");
        Seed("连接并解锁", "Connect & Unlock", "接続してロック解除");
        Seed("连接未能完成，请核对服务器地址、凭据与网络连接。", "Connection failed. Please verify your server URL, credentials, and network.", "接続できませんでした。サーバー URL・資格情報・ネットワーク接続を確認してください。");
        Seed("选填：若开启了两步验证 (2FA)，输入当前 6 位验证码", "Optional: 6-digit TOTP code if 2FA is enabled", "任意: 2FA 有効時は現在の 6 桁コードを入力");
        Seed("遇到硬件密钥或特殊两步验证时，可打开官方 CLI 交互终端登录", "Fallback interactive terminal login for hardware keys or custom SSO", "ハードウェアキーや特殊な 2FA の場合は公式 CLI ターミナルでログインできます");
        Seed("邮箱 + 主密码（适合自建 Vaultwarden）", "Email + Master Password (Self-Hosted / 2FA)", "メール + マスターパスワード（セルフホスト / 2FA 向け）");
        Seed("部分全局快捷键被其他软件占用。", "Default global shortcut is currently occupied.", "既定のグローバルショートカットが他のアプリに使用されています。");
        Seed("镜像下载失败，正在自动回退直连 GitHub 下载…", "Mirror download failed; falling back to direct GitHub…", "ミラーからのダウンロードに失敗しました。GitHub 直接接続へ切り替えています…");
        Seed("长度", "Length", "長さ");
        Seed("需要下载 {0}", "Download {0}", "{0} をダウンロード");
        Seed("首次使用：请前往「核心管理」一键下载或选择本地 bw.exe。", "Welcome! Open 'Core CLI' to download or select bw.exe.", "初回設定:「コア管理」から公式 bw CLI をダウンロードまたは選択してください。");
        Seed("验证 Bitwarden macOS 数字签名超时，核心未安装。", "macOS Bitwarden signature check timed out; CLI was not installed.", "macOS 署名の検証がタイムアウトしたため CLI をインストールしませんでした。");
        Seed("验证码 (TOTP)", "Authenticator Code (TOTP)", "認証コード (TOTP)");
        Seed("验证通过后立即恢复保管库会话（连续输错 3 次将自动清除 PIN）。", "Restores your vault session immediately (PIN wipes after 3 failed attempts).", "認証後すぐに保管庫セッションを復元します（3 回連続失敗で PIN を自動削除）。");
        Seed("（无窗口标题）", "(No Title)", "（タイトルなし）");
        Seed("（未读取到应用标识）", "(No App ID)", "（アプリ識別子なし）");

        // Sign Out & Reset Application Dialogs
        Seed("退出登录", "Sign Out", "サインアウト");
        Seed("重置应用", "Reset App", "アプリをリセット");
        Seed("已退出登录并清除本机账号凭据与快捷 PIN。", "Signed out and cleared saved local credentials and Quick PIN.", "サインアウトし、保存済み資格情報とクイック PIN を消去しました。");
        Seed("正在重置应用…", "Resetting application…", "アプリをリセット中…");
        Seed("应用已彻底重置（含已下载的 Bitwarden CLI 核心）。", "Application reset complete (including downloaded Bitwarden CLI cores).", "アプリを完全にリセットしました（ダウンロード済み Bitwarden CLI も削除）。");
        Seed("应用已重置为默认状态（保留已下载的 Bitwarden CLI 核心）。", "Application reset to factory defaults (downloaded Bitwarden CLI core preserved).", "アプリを初期状態にリセットしました（ダウンロード済み Bitwarden CLI は保持）。");
        Seed("确认退出登录", "Confirm Sign Out", "サインアウトの確認");
        Seed("退出 Bitwarden 账号", "Sign Out of Bitwarden", "Bitwarden アカウントからサインアウト");
        Seed("退出登录后将注销当前 Bitwarden 会话，并清除本机保管库缓存、已保存的登录信息、快捷 PIN 与本机窗口记忆；语言、主题、快捷键及已下载的 CLI 核心会保留。",
            "Signing out logs out your Bitwarden session and clears local vault cache, saved login info, Quick PIN, and local window bindings. Language, theme, shortcuts, and downloaded CLI core are preserved.",
            "サインアウトすると Bitwarden セッションを終了し、ローカルキャッシュ・保存済みログイン情報・クイック PIN・ウィンドウ関連付けを消去します。言語・テーマ・ショートカット・CLI は保持されます。");
        Seed("同时删除已下载的 Bitwarden CLI 核心（core/）", "Also delete downloaded Bitwarden CLI cores (core/)", "ダウンロード済みの Bitwarden CLI (core/) も削除する");
        Seed("确认重置应用", "Confirm App Reset", "アプリリセットの確認");
        Seed("重置 WardType 到出厂默认", "Reset WardType to Defaults", "WardType を初期状態にリセット");
        Seed("重置应用将退出当前 Bitwarden 账号，清除本机缓存、快捷 PIN 与已保存凭据，并将语言、主题、全部快捷键、服务器地址、GitHub 加速前缀及开机自启恢复为出厂默认状态。",
            "Resetting the app signs out your Bitwarden account, wipes local cache, Quick PIN, and saved credentials, and restores language, theme, shortcuts, server URL, GitHub mirror, and auto-start to factory defaults.",
            "アプリをリセットすると Bitwarden アカウントからサインアウトし、ローカルキャッシュ・クイック PIN・資格情報を消去したうえ、言語・テーマ・ショートカット・サーバー URL・GitHub ミラー・自動起動を初期設定へ戻します。");
        Seed("请先在上方点击「退出登录」，再切换服务器地址。", "Please click 'Sign Out' above before changing the server URL.", "サーバー URL を変更する前に、上の「サインアウト」をクリックしてください。");

        // Global Default Auto-Type Sequence
        Seed("无效的自动填充序列。", "Invalid Auto-Type sequence.", "自動入力シーケンスが無効です。");
        Seed("恢复默认", "Reset", "既定に戻す");
        Seed("默认（跟随全局：{0}）", "Default (Global: {0})", "既定（グローバル: {0}）");

        // Instant Auto-Save Settings & Transient Footer Notifications
        Seed("修改选项立即生效，输入框失焦或按回车自动保存；支持自定义语言包、快捷 PIN、输入节奏及服务器地址。",
            "Selectors and switches apply immediately; text fields save on blur or Enter. Configure languages, Quick PIN, Auto-Type timing, and server URL.",
            "選択項目やスイッチは即時反映され、入力欄はフォーカス移動または Enter で自動保存されます。言語・クイック PIN・入力速度・サーバー URL を設定できます。");
        Seed("已生效：界面语言已切换为「{0}」。", "Applied: Interface language switched to '{0}'.", "反映済み: 表示言語を「{0}」に切り替えました。");
        Seed("已生效：界面主题已切换为「{0}」。", "Applied: Theme switched to '{0}'.", "反映済み: テーマを「{0}」に切り替えました。");
        Seed("已生效：自动锁定策略已设为「{0}」。", "Applied: Auto-lock policy set to '{0}'.", "反映済み: 自動ロックを「{0}」に設定しました。");
        Seed("已生效：后台定时自动同步已设为「{0}」。", "Applied: Background auto-sync set to '{0}'.", "反映済み: バックグラウンド自動同期を「{0}」に設定しました。");
        Seed("已生效：剪贴板密码自动清空已设为 {0} 秒。", "Applied: Clipboard auto-clear set to {0}s.", "反映済み: クリップボード自動消去を {0} 秒に設定しました。");
        Seed("已生效：Tab 切换输入框后等待已设为 {0} 毫秒。", "Applied: Delay after Tab set to {0} ms.", "反映済み: Tab 移動後の待機時間を {0} ミリ秒に設定しました。");
        Seed("已生效：单字符输入间隔已设为 {0} 毫秒。", "Applied: Per-character interval set to {0} ms.", "反映済み: 文字入力間隔を {0} ミリ秒に設定しました。");
        Seed("已开启：自动填充后接力复制 2FA 验证码 (TOTP)。", "Enabled: Copy 2FA TOTP code automatically after autofill.", "有効化: 自動入力後に 2FA コード (TOTP) を自動コピーします。");
        Seed("已关闭：自动填充后不再自动复制 2FA 验证码。", "Disabled: Do not copy 2FA TOTP code after autofill.", "無効化: 自動入力後に 2FA コードを自動コピーしません。");
        Seed("已生效：Bitwarden 服务器地址已更新为 {0}", "Applied: Bitwarden server URL updated to {0}", "反映済み: Bitwarden サーバー URL を {0} に更新しました");
        Seed("已生效：全局默认按键序列已更新为 {0}", "Applied: Global default sequence updated to {0}", "反映済み: グローバル既定シーケンスを {0} に更新しました");

        // Persistent Administrator Launch & Standard User Switch
        Seed("已开启 Windows 开机自启（管理员模式，静默最小化至系统托盘）。",
            "Enabled Windows startup (Administrator mode, minimized to tray).",
            "Windows 起動時の自動起動を有効にしました（管理者モード・トレイ最小化）。");
        Seed("无法以管理员身份重启（请通过打包后的 WardType.exe 运行）。",
            "Could not restart as Administrator (run from packaged WardType.exe).",
            "管理者として再起動できませんでした（パッケージ版の WardType.exe から実行してください）。");
        Seed("切换为普通权限重启", "Restart as Standard User", "標準権限で再起動");
        Seed("已取消管理员授权。", "Administrator prompt canceled.", "管理者権限の昇格をキャンセルしました。");
        Seed("无法以普通权限重启（请通过打包后的 WardType.exe 运行）。",
            "Could not restart as standard user (run from packaged WardType.exe).",
            "標準権限で再起動できませんでした（パッケージ版の WardType.exe から実行してください）。");
        Seed("当前以 Windows 管理员权限运行，可直接向管理员权限软件自动填充（可在偏好设置中切换为普通权限重启）。",
            "Running as Windows Administrator; Auto-Type into elevated windows is enabled (switch back to standard privileges in Settings).",
            "Windows 管理者権限で実行中です。管理者アプリへの自動入力が有効です（設定から標準権限へ切り替え可能）。");

        // Parallel Multi-Account / Multi-Vault Support
        Seed("主保管库", "Primary Vault", "メイン保管庫");
        Seed("全部保管库", "All Vaults", "すべての保管庫");
        Seed("保管库别名", "Vault Alias", "保管庫の別名");
        Seed("保管库别名（多库同屏标识）", "Vault Alias (Multi-Vault Badge)", "保管庫の別名（複数保管庫の識別用）");
        Seed("选填，如：个人云库 / 公司自建库", "Optional, e.g. Personal / Work Vault", "任意（例: 個人クラウド / 社内サーバー）");
        Seed("如：个人云库 / 公司自建库", "e.g. Personal / Work Vault", "例: 個人クラウド / 社内サーバー");
        Seed("徽标颜色", "Badge Color", "バッジの色");
        Seed("蓝色 (Blue)", "Blue", "ブルー");
        Seed("绿色 (Green)", "Green", "グリーン");
        Seed("紫色 (Purple)", "Purple", "パープル");
        Seed("琥珀 (Amber)", "Amber", "アンバー");
        Seed("青色 (Cyan)", "Cyan", "シアン");
        Seed("橙色 (Orange)", "Orange", "オレンジ");
        Seed("添加并行账号…", "Add Parallel Account…", "並列アカウントを追加…");
        Seed("添加并行 Bitwarden 账号", "Add Parallel Bitwarden Account", "並列 Bitwarden アカウントを追加");
        Seed("添加并行 Bitwarden / Vaultwarden 账号", "Add Parallel Bitwarden / Vaultwarden Account", "並列 Bitwarden / Vaultwarden アカウントを追加");
        Seed("编辑保管库信息", "Edit Vault Profile", "保管庫プロファイルを編集");
        Seed("服务器地址（如需修改请先退出该账号登录）", "Server URL (sign out of this account first to change)", "サーバー URL（変更するには先にこのアカウントからサインアウトしてください）");
        Seed("已更新保管库「{0}」信息。", "Updated vault '{0}' profile.", "保管庫「{0}」の情報を更新しました。");
        Seed("已移除保管库「{0}」。", "Removed vault '{0}'.", "保管庫「{0}」を削除しました。");
        Seed("移除「{0}」", "Remove '{0}'", "「{0}」を削除");
        Seed("确认移除", "Remove Vault", "削除を確認");
        Seed("确认移除保管库「{0}」（{1}）？将退出该账号并删除其本机独立缓存目录，不会删除远端服务器上的任何数据。",
            "Remove vault '{0}' ({1})? This signs out the account and deletes its isolated local cache folder without affecting any remote server data.",
            "保管庫「{0}」（{1}）を削除しますか？このアカウントからサインアウトしローカルキャッシュのみ削除します（リモートデータは削除されません）。");
        Seed("退出「{0}」", "Sign Out of '{0}'", "「{0}」からサインアウト");
        Seed("「{0}」已退出登录并清除本机账号凭据。", "Signed out of '{0}' and cleared its saved credentials.", "「{0}」からサインアウトし、保存済み資格情報を消去しました。");
        Seed("「{0}」已连接并解锁（{1} 条，共 {2} 条登录记录）。", "'{0}' connected and unlocked ({1} items, {2} total).", "「{0}」に接続してロック解除しました（{1} 件 / 合計 {2} 件）。");
        Seed("「{0}」已解锁（{1} 条，共 {2} 条登录记录）。", "'{0}' unlocked ({1} items, {2} total).", "「{0}」のロックを解除しました（{1} 件 / 合計 {2} 件）。");
        Seed("正在同步「{0}」…", "Syncing '{0}'…", "「{0}」を同期中…");
        Seed("「{0}」同步完成（{1} 条，共 {2} 条登录记录）。", "'{0}' sync complete ({1} items, {2} total).", "「{0}」の同期が完了しました（{1} 件 / 合計 {2} 件）。");
        Seed("已完成 {0} 个保管库同步（共 {1} 条）；「{2}」同步失败。",
            "Synced {0} vault(s) ({1} logins); failed to sync '{2}'.",
            "{0} 個の保管庫を同期しました（合計 {1} 件）。「{2}」の同期に失敗しました。");
        Seed("保管库「{0}」已锁定。", "Vault '{0}' locked.", "保管庫「{0}」をロックしました。");
        Seed("保管库已解锁 ({0}/{1})", "Vaults Unlocked ({0}/{1})", "保管庫ロック解除済み ({0}/{1})");
        Seed("部分已解锁 ({0}/{1})", "Partially Unlocked ({0}/{1})", "一部ロック解除済み ({0}/{1})");
        Seed("锁定全部保管库", "Lock All Vaults", "すべての保管庫をロック");
        Seed("已解锁 · {0} 条", "Unlocked · {0}", "解除済み · {0} 件");
        Seed("已锁定", "Locked", "ロック中");
        Seed("未登录", "Signed Out", "未サインイン");
        Seed("连接登录…", "Connect…", "接続…");
        Seed("解锁…", "Unlock…", "解除…");
        Seed("锁定", "Lock", "ロック");
        Seed("登录", "Sign In", "ログイン");
        Seed("所属保管库：", "Vault:", "保管庫：");
        Seed("选择要解锁的保管库", "Select Vault to Unlock", "ロック解除する保管庫を選択");
        Seed("解锁「{0}」", "Unlock '{0}'", "「{0}」のロックを解除");
        Seed("输入「{0}」主密码解锁", "Unlock '{0}' with Master Password", "「{0}」のマスターパスワードを入力");
        Seed("仍有未解锁保管库：{0}", "Locked vault(s): {0}", "未解除の保管庫: {0}");
        Seed("解锁更多", "Unlock More", "他の保管庫を解除");
        Seed("返回检索", "Back to Search", "検索に戻る");
        Seed("已连接 {0} 个保管库，请输入快捷 PIN 一键并行解锁，或选择单个保管库输入主密码。",
            "Connected {0} vaults. Enter Quick PIN to unlock all in parallel, or unlock individually with Master Password.",
            "{0} 個の保管庫が接続済みです。クイック PIN で一括解除するか、個別にマスターパスワードを入力してください。");
        Seed("已连接 {0} 个保管库，请选择保管库输入主密码解锁。",
            "Connected {0} vaults. Select a vault and enter its Master Password to unlock.",
            "{0} 個の保管庫が接続済みです。保管庫を選択してマスターパスワードでロック解除してください。");
        Seed("输入快捷 PIN 并行解锁（{0} 个保管库）", "Enter Quick PIN to Unlock {0} Vaults", "クイック PIN で {0} 個の保管庫を一括解除");
        Seed("验证通过后并行解锁已绑定的 {0} 个保管库（连续输错 3 次将自动清除 PIN）。",
            "Unlocks all {0} enrolled vaults in parallel (PIN wipes after 3 failed attempts).",
            "認証後、登録済みの {0} 個の保管庫を一括解除します（3 回連続失敗で PIN を自動削除）。");
        Seed("已通过快捷 PIN 并行解锁 {0} 个保管库（共 {1} 条登录记录）。",
            "Unlocked {0} vaults in parallel with Quick PIN ({1} logins).",
            "クイック PIN で {0} 個の保管庫を一括解除しました（合計 {1} 件）。");
        Seed("已通过快捷 PIN 解锁 {0} 个保管库；「{1}」会话已失效，请使用该库主密码解锁。",
            "Unlocked {0} vault(s) with Quick PIN; '{1}' session expired, please unlock it with its Master Password.",
            "クイック PIN で {0} 個の保管庫を解除しました。「{1}」はセッション期限切れのためマスターパスワードで解除してください。");
        Seed("所有已绑定保管库均已解锁。", "All enrolled vaults are already unlocked.", "登録済みの保管庫はすべて解除済みです。");
        Seed("快捷 PIN 未包含当前账号的会话，请使用主密码解锁后重新设置 PIN。",
            "Quick PIN does not cover the current account(s). Unlock with Master Password and re-enroll PIN.",
            "現在のアカウントはクイック PIN に未登録です。マスターパスワードで解除後、PIN を再設定してください。");
        Seed("快捷 PIN 会话已失效，请使用主密码重新解锁。",
            "Quick PIN session expired. Please unlock with your master password.",
            "クイック PIN のセッションが期限切れです。マスターパスワードで再解除してください。");
        Seed("请先解锁至少一个保管库，再设置快捷 PIN。",
            "Please unlock at least one vault before setting a Quick PIN.",
            "クイック PIN を設定する前に、少なくとも 1 つの保管庫をロック解除してください。");
        Seed("本地快捷 PIN 已启用（已绑定 {0} 个已解锁保管库，后续输一次即可并行解锁）。",
            "Local Quick PIN enabled (covers {0} unlocked vaults for one-step parallel unlock).",
            "ローカルクイック PIN を有効にしました（解除済み {0} 個の保管庫を一括解除可能）。");
        Seed("快捷 PIN：已启用（已绑定 {0} 个保管库，输一次即可并行解锁；新增库后可重新设置 PIN 以纳入）",
            "Quick PIN: Enabled ({0} vault(s) bound for parallel unlock; re-set PIN after unlocking additional vaults)",
            "クイック PIN: 有効（{0} 個の保管庫を一括解除対象に登録済み。追加後は PIN を再設定してください）");
        Seed("快捷 PIN：未设置（未设 PIN 时需按各自保管库的主密码分别解锁；设置 PIN 后可一键并行全解）",
            "Quick PIN: Not set (unlock each vault with its own Master Password, or set one PIN to unlock all in parallel)",
            "クイック PIN: 未設定（未設定時は各保管庫のマスターパスワードで個別解除、設定すると一括解除可能）");
        Seed("当前已解锁 {0} 个保管库。本 PIN 将使用 PBKDF2-SHA256 + AES-256-GCM 加密包裹这 {0} 个库的会话，后续输一次即可一键并行解锁。",
            "{0} vaults are currently unlocked. This PIN wraps all {0} sessions with PBKDF2-SHA256 + AES-256-GCM for one-step parallel unlock.",
            "現在 {0} 個の保管庫が解除済みです。PBKDF2-SHA256 + AES-256-GCM で一括保護し、次回から 1 回の PIN 入力ですべて解除できます。");
        Seed("快捷 PIN 使用 PBKDF2-SHA256 + AES-256-GCM 加密保管本地会话密钥，连续输错 3 次自动销毁。",
            "Quick PIN wraps your local session key using PBKDF2-SHA256 + AES-256-GCM and wipes itself after 3 failed attempts.",
            "クイック PIN は PBKDF2-SHA256 + AES-256-GCM でセッション鍵を保護し、3 回連続失敗で自動消去されます。");
        Seed("输入 4 位以上英文或数字 PIN", "Enter PIN (4+ letters or digits)", "4 文字以上の英数字 PIN を入力");
        Seed("再次确认快捷 PIN", "Confirm Quick PIN", "クイック PIN を再入力");
        Seed("保存 PIN", "Save PIN", "PIN を保存");
        Seed("账号登录已退出，请重新连接账号。", "Account is signed out. Please connect your account again.", "アカウントからサインアウトされています。再度接続してください。");
        Seed("「{0}」已连接并解锁，且已自动同步至快捷 PIN（共 {1} 条登录记录）。",
            "'{0}' connected and unlocked; Quick PIN synced automatically ({1} total logins).",
            "「{0}」に接続してロック解除し、クイック PIN に自動同期しました（合計 {1} 件）。");
        Seed("「{0}」已解锁并自动更新快捷 PIN 会话（共 {1} 条登录记录）。",
            "'{0}' unlocked and Quick PIN session updated ({1} total logins).",
            "「{0}」のロックを解除し、クイック PIN のセッションを自動更新しました（合計 {1} 件）。");

        // Shortcut Descriptions
        Seed("在任意桌面应用中全局捕获当前窗口焦点并弹出快捷搜索填充面板。", "Capture foreground window focus from any desktop app and open Spotlight Quick Access.", "任意のデスクトップアプリからアクティブウィンドウのフォーカスを取得し、Spotlight クイックアクセスを開きます。", "在任意桌面應用程式中全域擷取目前視窗焦點，並彈出快捷搜尋填寫面板。");
        Seed("自动输入用户名与密码后，追加按下 Enter 键提交登录。", "Type username and password, then automatically press Enter to submit.", "ユーザー名とパスワードを入力した後、自動的に Enter キーを押してログインを送信します。", "自動輸入使用者名稱與密碼後，追加按下 Enter 鍵提交登入。");
        Seed("仅向当前目标输入框键入所选条目的用户名。", "Type only the selected item's username into the focused field.", "選択した項目のユーザー名のみを対象の入力欄に入力します。", "僅向目前目標輸入框鍵入所選項目的使用者名稱。");
        Seed("仅向当前目标输入框键入所选条目的密码。", "Type only the selected item's password into the focused field.", "選択した項目のパスワードのみを対象の入力欄に入力します。", "僅向目前目標輸入框鍵入所選項目的密碼。");
        Seed("即时生成并键入所选条目的 2FA 动态验证码。", "Generate and type the selected item's live 2FA TOTP code.", "選択した項目の 2FA ワンタイムコード (TOTP) を即時生成して入力します。", "即時產生並鍵入所選項目的 2FA 動態驗證碼。");
        Seed("复制所选条目密码到剪贴板，并在设定秒数后自动校验清空。", "Copy the selected password to clipboard and auto-clear after the configured TTL.", "選択した項目のパスワードをクリップボードにコピーし、設定秒数後に検証して自動消去します。", "複製所選項目密碼到剪貼簿，並在設定秒數後自動核對清空。");
        Seed("将捕获到的目标窗口快速绑定为当前选中条目的加密同步桌面规则。", "Bind the captured target window as an encrypted synced rule for the selected item.", "取得した対象ウィンドウを選択項目の暗号化同期デスクトップルールとして素早く紐付けます。", "將擷取到的目標視窗快速綁定為目前選取項目的加密同步桌面規則。");
        Seed("快速切换到保管库页面并定位光标到搜索框。", "Switch to Vault and focus the search input immediately.", "保管庫画面へ素早く切り替え、検索ボックスにフォーカスを移動します。", "快速切換至保管庫頁面並將游標定位到搜尋框。");
        Seed("在保管库已解锁状态下打开新建登录条目窗口。", "Open the New Login Item dialog while the vault is unlocked.", "保管庫のロック解除中に新規ログイン項目ダイアログを開きます。", "在保管庫已解鎖狀態下開啟新增登入項目視窗。");
        Seed("向 Bitwarden / Vaultwarden 服务器拉取最新条目与文件夹。", "Sync latest logins and folders from your Bitwarden / Vaultwarden server.", "Bitwarden / Vaultwarden サーバーから最新のログイン項目とフォルダーを同期します。", "向 Bitwarden / Vaultwarden 伺服器拉取最新項目與資料夾。");
        Seed("清除内存会话、取消保管库操作并清理已复制的敏感内容。", "Clear in-memory sessions, cancel vault operations, and scrub the tracked clipboard.", "メモリ上のセッションを消去し、保管庫の操作を中止して、コピー済みの機密内容をクリップボードから消去します。", "清除記憶體工作階段、取消保管庫操作並清理已複製的敏感內容。");
        Seed("打开独立强密码与随机短语 (Passphrase) 生成器弹窗。", "Open the standalone cryptographic Password & Passphrase Generator.", "独立した強力なパスワード・パスフレーズ生成器ウィンドウを開きます。", "開啟獨立強密碼與隨機片語 (Passphrase) 產生器視窗。");

        // Core CLI, Sync, Updates & Vault Messages
        Seed("目标保管库", "Target Vault", "保存先の保管庫", "目標保管庫");
        Seed("Bitwarden CLI v{0} 版本过旧。请选择或下载 v{1} 或更新版本。", "Bitwarden CLI v{0} is too old. Select or download v{1} or newer.", "Bitwarden CLI v{0} は古すぎます。v{1} 以降を選択またはダウンロードしてください。", "Bitwarden CLI v{0} 版本過舊。請選擇或下載 v{1} 或更新版本。");
        Seed("Bitwarden CLI 报告版本 v{0}，应为 v{1}。已拒绝使用此文件。", "Bitwarden CLI reported v{0}. Expected v{1}. This file was rejected.", "Bitwarden CLI の報告バージョンは v{0} ですが、v{1} が必要です。このファイルは拒否されました。", "Bitwarden CLI 回報版本為 v{0}，應為 v{1}。已拒絕使用此檔案。");
        Seed("「{0}」同步失败。", "Failed to sync '{0}'.", "「{0}」の同期に失敗しました。", "「{0}」同步失敗。");
        Seed("保管库正在处理另一项操作，请稍后重试填充。", "The vault is busy with another operation. Retry Auto-Type shortly.", "保管庫で別の操作を処理中です。しばらくしてから自動入力を再試行してください。", "保管庫正在處理另一項操作，請稍後重試填寫。");
        Seed("加速查询未取齐版本，正在回退直连 GitHub…", "The mirror did not return all requested releases. Falling back to direct GitHub…", "ミラーからすべてのリリースを取得できなかったため、GitHub へ直接接続します…", "加速查詢未取得完整版本列表，正在回退直連 GitHub…");
        Seed("已同步 {0}/{1} 个保管库（共 {2} 条登录记录）。", "Synced {0}/{1} vault(s) ({2} logins).", "{0}/{1} 個の保管庫を同期しました（合計 {2} 件のログイン）。", "已同步 {0}/{1} 個保管庫（共 {2} 筆登入記錄）。");
        Seed("无法清除本机快捷 PIN 文件，请检查数据目录的写入权限后重试。", "Could not clear the local Quick PIN file. Check write permissions for the data directory and try again.", "ローカルのクイック PIN ファイルを削除できませんでした。データフォルダーの書き込み権限を確認してから再試行してください。", "無法清除本機快捷 PIN 檔案，請檢查資料目錄的寫入權限後重試。");
        Seed("无法移除保管库的本地配置或数据，请关闭占用文件的程序后重试。", "Could not remove the vault's local profile or data. Close any program using those files and try again.", "保管庫のローカル設定またはデータを削除できませんでした。ファイルを使用しているアプリを閉じてから再試行してください。", "無法移除保管庫的本機設定或資料，請關閉占用檔案的程式後重試。");
        Seed("无法读取 Bitwarden CLI 的版本。请选择或下载 v{0} 或更新版本。", "Unable to read the Bitwarden CLI version. Select or download v{0} or newer.", "Bitwarden CLI のバージョンを読み取れませんでした。v{0} 以降を選択またはダウンロードしてください。", "無法讀取 Bitwarden CLI 的版本。請選擇或下載 v{0} 或更新版本。");
        Seed("更新包中的许可文件无效。", "The update package contains invalid license files.", "更新パッケージに含まれるライセンスファイルが無効です。", "更新套件中的授權檔案無效。");
        Seed("未找到支持当前平台、附带 SHA-256 摘要的稳定版 Bitwarden CLI OSS v{0} 或更新版本。", "No stable Bitwarden CLI OSS v{0} or newer with a SHA-256 digest was found for this platform.", "現在のプラットフォーム向けで SHA-256 ダイジェスト付きの安定版 Bitwarden CLI OSS v{0} 以降が見つかりませんでした。", "未找到支援目前平台、附帶 SHA-256 摘要的穩定版 Bitwarden CLI OSS v{0} 或更新版本。");
        Seed("本次没有完成同步。请在保管库空闲并解锁时重试。", "No vaults synced. Try again when a vault is unlocked and idle.", "同期は完了しませんでした。保管庫がロック解除済みで待機状態のときに再試行してください。", "本次沒有完成同步。請在保管庫閒置且已解鎖時重試。");
        Seed("版本接口返回了重复的分页内容。", "The release API returned a repeated page.", "リリース API が重複したページを返しました。", "版本介面回傳了重複的分頁內容。");
        Seed("移除保管库", "Remove Vault", "保管庫を削除", "移除保管庫");
        Seed("缺少有效的 SHA-256 摘要。", "A valid SHA-256 digest is required.", "有効な SHA-256 ダイジェストが必要です。", "缺少有效的 SHA-256 摘要。");
        Seed("请下载或选择 Bitwarden CLI OSS v{0} 或更新版本。", "Download or select Bitwarden CLI OSS v{0} or newer.", "Bitwarden CLI OSS v{0} 以降をダウンロードまたは選択してください。", "請下載或選擇 Bitwarden CLI OSS v{0} 或更新版本。");
        Seed("请为其余账号重新设置快捷 PIN。", "Set up Quick PIN again for the remaining accounts.", "残りのアカウント用にクイック PIN を再設定してください。", "請為其餘帳號重新設定快捷 PIN。");
        Seed("请选择或下载官方 Bitwarden CLI OSS 开源版（bw-oss-*）。", "Select or download the official Bitwarden CLI OSS build (bw-oss-*).", "公式 Bitwarden CLI OSS ビルド（bw-oss-*）を選択またはダウンロードしてください。", "請選擇或下載官方 Bitwarden CLI OSS 開源版（bw-oss-*）。");
        Seed("退出「{0}」会清除该账号的本地保管库缓存、已保存的登录信息与本机窗口记忆，并保留账号配置。", "Signing out of '{0}' clears its local vault cache, saved login, and local window bindings. Its profile stays on the list.", "「{0}」からサインアウトすると、ローカルの保管庫キャッシュ、保存済みログイン情報、端末のウィンドウ紐付けが消去され、アカウント設定は一覧に残ります。", "登出「{0}」會清除該帳號的本機保管庫快取、已儲存的登入資訊與本機視窗記憶，並保留帳號設定。");
        Seed("选择官方 Bitwarden CLI OSS 可执行文件", "Select Official Bitwarden CLI OSS Executable", "公式 Bitwarden CLI OSS 実行ファイルを選択", "選擇官方 Bitwarden CLI OSS 執行檔");

        // Pro Edition, Fast Mode & Additional UI Strings
        Seed("Free · 等待激活", "Free · Awaiting activation", "Free · 有効化待ち", "Free · 等待啟用");
        Seed("Free 支持一个保管库。激活 Pro 后，可同时连接多个账号并跨库搜索。", "Free supports one vault. Activate Pro to connect multiple accounts and search across vaults.", "Free では保管庫を1つ利用できます。Pro を有効にすると、複数のアカウントに接続して保管庫を横断検索できます。", "Free 支援一個保管庫。啟用 Pro 後，可同時連線多個帳號並跨保管庫搜尋。");
        Seed("GitHub 发布源无法访问（404）。请确认仓库地址正确且对公众开放。", "GitHub Releases is unavailable (404). Check that the repository address is correct and publicly accessible.", "GitHub リリースにアクセスできません（404）。リポジトリの URL が正しく、公開されていることを確認してください。", "GitHub 發行來源無法存取（404）。請確認儲存庫網址正確並已公開。");
        Seed("Pro 已激活", "Pro activated", "Pro 有効", "Pro 已啟用");
        Seed("个人使用 / Pro 商业许可", "Personal Use / Pro License", "個人利用 / Pro ライセンス", "個人使用 / Pro 商業授權");
        Seed("仅限个人使用", "Personal Use", "個人利用", "僅限個人使用");
        Seed("使用中", "In Use", "使用中", "使用中");
        Seed("保管库极速模式", "Vault Fast Mode", "保管庫の高速モード", "保管庫極速模式");
        Seed("全局默认按键序列 · Pro（规则未指定专属序列时生效）", "Global Default Keystroke Sequence · Pro (used when a rule has no custom sequence)", "既定のキーシーケンス · Pro（ルールにシーケンスがない場合に使用）", "全域預設按鍵序列 · Pro（規則未指定專屬序列時生效）");
        Seed("关闭", "Close", "閉じる", "關閉");
        Seed("加密保存服务器和账号信息（API Key 登录时也保存 Client Secret）。解锁仍需主密码或快捷 PIN。", "Save encrypted server and account details (including the Client Secret for API Key sign-in). Unlocking requires the Master Password or Quick PIN.", "サーバーとアカウント情報を暗号化して保存します（API キーでのログイン時は Client Secret も保存）。ロック解除にはマスターパスワードまたはクイック PIN が必要です。", "加密儲存伺服器和帳號資訊（使用 API Key 登入時也會儲存 Client Secret）。解鎖仍需主密碼或快捷 PIN。");
        Seed("后台定时自动同步 · Pro", "Background Auto-Sync · Pro", "バックグラウンド自動同期 · Pro", "背景定時自動同步 · Pro");
        Seed("基础填充（用户 → 密码）", "Standard Fill (User → Pass)", "標準入力（ユーザー名 → パスワード）", "基本填寫（使用者 → 密碼）");
        Seed("复制机器码", "Copy Machine Code", "マシンコードをコピー", "複製機器碼");
        Seed("导入 WardType 激活码", "Import WardType Activation Key", "WardType ライセンスキーの読み込み", "匯入 WardType 啟用碼");
        Seed("导入激活码", "Import Activation Key", "ライセンスキーの読み込み", "匯入啟用碼");
        Seed("已复制到剪贴板。", "Copied to clipboard.", "クリップボードにコピーしました。", "已複製到剪貼簿。");
        Seed("并行账号需要 WardType Pro", "Parallel Accounts Require WardType Pro", "複数アカウントには WardType Pro が必要です", "並行帳號需要 WardType Pro");
        Seed("应用重置未完成。请关闭占用文件的程序或检查数据目录权限后重试。", "Reset could not finish. Close any app using the data files or check data folder permissions, then try again.", "アプリのリセットを完了できませんでした。ファイルを使用しているアプリを閉じるか、データフォルダーの権限を確認してから再試行してください。", "應用程式重設尚未完成。請關閉占用檔案的程式或檢查資料目錄權限後再試。");
        Seed("当前是独立 Free 构建。请使用包含 Pro 的发行版来申请和激活授权。", "This is the standalone Free build. Use a release that includes Pro to request and activate a license.", "これは単独の Free ビルドです。ライセンスの申請と有効化には Pro を含むリリースを使用してください。", "目前是獨立 Free 組建。請使用包含 Pro 的發行版申請並啟用授權。");
        Seed("当前版本超出授权更新期。", "This release is outside your license's update period.", "このリリースはライセンスの更新期間外です。", "目前版本超出授權更新期。");
        Seed("无法保存账号配置。请关闭占用设置文件的程序或检查数据目录权限后重试。", "Could not save the account settings. Close any app using the settings file or check data folder permissions, then try again.", "アカウント設定を保存できませんでした。設定ファイルを使用しているアプリを閉じるか、データフォルダーの権限を確認してから再試行してください。", "無法儲存帳號設定。請關閉占用設定檔的程式或檢查資料目錄權限後再試。");
        Seed("无法打开浏览器，请手动访问 {0}。", "Could not open the browser. Visit {0} manually.", "ブラウザーを開けませんでした。{0} に直接アクセスしてください。", "無法開啟瀏覽器，請手動瀏覽 {0}。");
        Seed("无法清除本机保存的登录信息。请关闭占用文件的程序或检查数据目录权限后重试。", "Could not clear saved login information. Close any app using the file or check data folder permissions, then try again.", "保存済みのログイン情報を削除できませんでした。ファイルを使用しているアプリを閉じるか、データフォルダーの権限を確認してから再試行してください。", "無法清除本機儲存的登入資訊。請關閉占用檔案的程式或檢查資料目錄權限後再試。");
        Seed("无法确认新版本是否在当前 Pro 更新期内。", "Could not confirm whether this release is covered by your Pro license.", "このリリースが現在の Pro 更新期間内か確認できません。", "無法確認新版是否在目前 Pro 更新期內。");
        Seed("无法获取机器码", "Machine code unavailable", "マシンコードを取得できません", "無法取得機器碼");
        Seed("无法访问本机授权文件。", "Could not access the local license file.", "ローカルのライセンスファイルにアクセスできません。", "無法存取本機授權檔案。");
        Seed("无法读取本机机器码，暂时无法验证此授权。", "The local machine code is unavailable. This license cannot be verified.", "マシンコードを取得できないため、このライセンスを確認できません。", "無法讀取本機機器碼，暫時無法驗證此授權。");
        Seed("暂不", "Not Now", "後で", "暫不");
        Seed("更换激活码", "Replace Activation Key", "ライセンスキーを変更", "更換啟用碼");
        Seed("更新权至 {0:yyyy-MM-dd}", "Updates through {0:yyyy-MM-dd}", "更新期限 {0:yyyy-MM-dd}", "更新權至 {0:yyyy-MM-dd}");
        Seed("未启用", "Inactive", "無効", "未啟用");
        Seed("本机机器码", "Machine Code", "この端末のマシンコード", "本機機器碼");
        Seed("查看授权与机器码", "View License & Machine Code", "ライセンスとマシンコードを表示", "查看授權與機器碼");
        Seed("正则表达式 · Pro", "Regular Expression · Pro", "正規表現 · Pro", "正規表示式 · Pro");
        Seed("此功能需要 WardType Pro。请在「关于与更新」中查看授权。", "This feature requires WardType Pro. Open About & Updates to view your license.", "この機能には WardType Pro が必要です。「情報とアップデート」でライセンスを確認してください。", "此功能需要 WardType Pro。請在「關於與更新」中查看授權。");
        Seed("此授权属于另一台设备。请用上方机器码申请授权。", "This license belongs to another device. Request a license with the machine code above.", "このライセンスは別の端末用です。上のマシンコードで申請してください。", "此授權屬於另一台裝置。請使用上方機器碼申請授權。");
        Seed("此构建未配置 WardType 的 GitHub 发布源。", "This build has no GitHub release source configured for WardType.", "このビルドには WardType の GitHub リリース元が設定されていません。", "此組建未設定 WardType 的 GitHub 發行來源。");
        Seed("此构建缺少有效的 Pro 验签配置。请使用支持 Pro 激活的发行版。", "This build lacks valid Pro verification settings. Use a release that supports Pro activation.", "このビルドには有効な Pro の署名検証設定がありません。Pro を有効化できるリリースを使用してください。", "此組建缺少有效的 Pro 驗簽設定。請使用支援 Pro 啟用的發行版。");
        Seed("此版本超出当前 Pro 更新期，升级后将以 Free 模式运行。", "This release is outside your Pro update period and will run in Free mode.", "このリリースは Pro の更新期間外のため、更新後は Free モードで動作します。", "此版本超出目前 Pro 更新期，升級後將以 Free 模式執行。");
        Seed("激活", "Activate", "有効化", "啟用");
        Seed("激活 WardType Pro", "Activate WardType Pro", "WardType Pro を有効化", "啟用 WardType Pro");
        Seed("激活码无效。", "Invalid activation key.", "ライセンスキーが無効です。", "啟用碼無效。");
        Seed("用专用管道复用 Bitwarden CLI。不支持时按次调用。", "Reuse Bitwarden CLI over a private pipe. Fall back to individual commands when unavailable.", "専用パイプで Bitwarden CLI を再利用します。利用できない場合はコマンドごとに実行します。", "使用專用管道重複使用 Bitwarden CLI。不支援時按次呼叫。");
        Seed("申请授权时请准备本机机器码。收到激活码后，在下方粘贴或导入。", "Have your machine code ready when requesting a license. Paste or import the activation key below once you receive it.", "ライセンスの申請にはマシンコードを用意してください。受け取ったキーを下に貼り付けるか読み込んでください。", "申請授權時請準備本機機器碼。收到啟用碼後，在下方貼上或匯入。");
        Seed("第三方许可", "Third-Party Licenses", "サードパーティライセンス", "第三方授權");
        Seed("粘贴激活码", "Paste activation key", "ライセンスキーを貼り付け", "貼上啟用碼");
        Seed("自动填充后复制验证码 · Pro", "Copy TOTP After Autofill · Pro", "自動入力後に TOTP をコピー · Pro", "自動填寫後複製驗證碼 · Pro");
        Seed("自定义按键序列 · Pro", "Custom Keystroke Sequence · Pro", "カスタムキーシーケンス · Pro", "自訂按鍵序列 · Pro");
        Seed("获取 GitHub 发布信息超时，请重试。", "Loading GitHub release information timed out. Please try again.", "GitHub リリース情報の取得がタイムアウトしました。もう一度お試しください。", "取得 GitHub 發行資訊逾時，請再試。");
        Seed("获取激活码", "Get an Activation Key", "ライセンスキーを取得", "取得啟用碼");
        Seed("请先连接一个 Bitwarden 或 Vaultwarden 账号。", "Connect a Bitwarden or Vaultwarden account to get started.", "最初に Bitwarden または Vaultwarden のアカウントに接続してください。", "請先連線至 Bitwarden 或 Vaultwarden 帳號。");
        Seed("请等待当前操作完成后重试。", "Wait for the current operation to finish and try again.", "現在の操作が完了してからもう一度お試しください。", "請等待目前操作完成後再試。");
        Seed("账号已登录，但无法加密保存登录信息。请检查数据目录权限或关闭占用文件的程序后重试。", "Signed in, but the encrypted login details could not be saved. Check data folder permissions or close any app using the file, then try again.", "ログインしましたが、ログイン情報を暗号化して保存できませんでした。データフォルダーの権限を確認するか、ファイルを使用しているアプリを閉じてから再試行してください。", "帳號已登入，但無法加密儲存登入資訊。請檢查資料目錄權限或關閉占用檔案的程式後再試。");
        Seed("这个账号已不可用。请关闭登录窗口，再从账号列表选择。", "This account is no longer available. Close this window and select an account from the list.", "このアカウントは現在使用できません。ウィンドウを閉じて、一覧からアカウントを選択してください。", "這個帳號已無法使用。請關閉登入視窗，再從帳號清單選擇。");
        Seed("连接账号…", "Connect Account…", "アカウントに接続…", "連線帳號…");
        Seed("退出本机激活", "Deactivate on This Device", "この端末で無効化", "取消本機啟用");

        // Quick Access, desktop rules, and the current desktop pages.
        Seed("智能填充（使用规则序列）", "Smart Fill (Rule Sequence)", "スマート入力（ルールのキーシーケンス）", "智慧填寫（使用規則序列）");
        Seed("只填用户名", "Username Only", "ユーザー名のみ", "只填使用者名稱");
        Seed("只填密码", "Password Only", "パスワードのみ", "只填密碼");
        Seed("只填验证码", "TOTP Only", "認証コードのみ", "只填驗證碼");
        Seed("软件更新", "Software Update", "ソフトウェア更新", "軟體更新");
        Seed("启动时检查更新", "Check for Updates on Startup", "起動時に更新を確認", "啟動時檢查更新");
        Seed("每 24 小时最多检查一次，发现新版时在侧栏提示。", "Checks at most once every 24 hours and shows new versions in the sidebar.", "24 時間に一度まで確認し、新しいバージョンがある場合はサイドバーに表示します。", "每 24 小時最多檢查一次，發現新版時在側欄提示。");
        Seed("支持与许可", "Support & Licenses", "サポートとライセンス", "支援與授權");
        Seed("移到回收站", "Move to Trash", "ごみ箱に移動", "移到資源回收筒");
        Seed("专属序列", "Custom Sequence", "カスタムシーケンス", "專屬序列");
        Seed("已下载版本", "Downloaded Versions", "ダウンロード済みバージョン", "已下載版本");
        Seed("本机版本与性能", "Local Versions & Performance", "ローカルバージョンとパフォーマンス", "本機版本與效能");
        Seed("获取可下载版本", "Find Available Versions", "ダウンロード可能なバージョンを取得", "取得可下載版本");
        Seed("配置 Bitwarden CLI", "Set Up Bitwarden CLI", "Bitwarden CLI の設定", "設定 Bitwarden CLI");
        Seed("点击右侧的组合键即可重新录制。", "Click a key combination to record a new one.", "右側のキーの組み合わせをクリックすると、新しく設定できます。", "點擊右側的組合鍵即可重新錄製。");
        Seed("执行所选填充模式", "Run Selected Fill Mode", "選択した入力モードを実行", "執行所選填寫模式");
        Seed("点击录制快捷键", "Click to Record Shortcut", "クリックしてショートカットを設定", "點擊錄製快速鍵");
        Seed("按住 Ctrl、Alt、Shift 或系统键，再按一个普通键；Esc 取消。", "Hold Ctrl, Alt, Shift, or the system key and press another key. Esc cancels.", "Ctrl、Alt、Shift、またはシステムキーを押しながら別のキーを押してください。Esc でキャンセルします。", "按住 Ctrl、Alt、Shift 或系統鍵，再按另一個鍵；Esc 取消。");
        Seed("界面语言", "Interface Language", "表示言語", "介面語言");
        Seed("界面主题", "Theme", "テーマ", "介面主題");
        Seed("常规", "General", "一般", "一般");
        Seed("自定义语言包", "Custom Language Packs", "カスタム言語パック", "自訂語言套件");
        Seed("账号", "Accounts", "アカウント", "帳號");
        Seed("应用于所有已解锁的账号。", "Applies to all unlocked accounts.", "ロック解除中のすべてのアカウントに適用されます。", "套用至所有已解鎖的帳號。");
        Seed("安全与解锁", "Security & Unlock", "セキュリティとロック解除", "安全與解鎖");
        Seed("已保存默认填充模式。", "Default fill mode saved.", "既定の入力モードを保存しました。", "已儲存預設填寫模式。");
        Seed("无法保存默认填充模式，请检查数据目录的写入权限。", "Could not save the default fill mode. Check that the data folder is writable.", "既定の入力モードを保存できませんでした。データフォルダーへの書き込み権限を確認してください。", "無法儲存預設填寫模式，請檢查資料目錄的寫入權限。");
        Seed("输入节奏与默认序列", "Typing Timing & Default Sequence", "入力間隔と既定のキーシーケンス", "輸入節奏與預設序列");
        Seed("自动填充", "Auto-Type", "自動入力", "自動填寫");
        Seed("默认填充模式", "Default Fill Mode", "既定の入力モード", "預設填寫模式");
        Seed("每次打开快捷填充面板时使用。面板里切换的模式仅在本次打开时有效。", "Used each time Quick Access opens. Switching modes in the panel applies only until it closes.", "クイックアクセスを開くたびに使用します。パネル内での切り替えは閉じるまで有効です。", "每次開啟快捷填寫面板時使用。面板內切換的模式僅在本次開啟時有效。");
        Seed("网络与维护", "Network & Maintenance", "ネットワークとメンテナンス", "網路與維護");
        Seed("GitHub 加速前缀", "GitHub Mirror Prefix", "GitHub ミラー接頭辞", "GitHub 加速前綴");
        Seed("用于 CLI 下载、软件更新下载和更新日志。", "Used for CLI downloads, app update downloads, and release notes.", "CLI とアプリの更新のダウンロード、およびリリースノートに適用されます。", "用於 CLI 下載、軟體更新下載和更新日誌。");
        Seed("前往加速设置", "Open Mirror Settings", "ミラー設定を開く", "前往加速設定");
        Seed("GitHub 下载通道：直连", "GitHub download route: direct", "GitHub ダウンロード経路：直接接続", "GitHub 下載通道：直連");
        Seed("无法写入系统剪贴板，请重试。", "Could not write to the clipboard. Please try again.", "クリップボードに書き込めませんでした。もう一度お試しください。", "無法寫入系統剪貼簿，請再試。");
        Seed("记住此条目（仅本机）", "Remember This Item (This Device Only)", "この項目を記憶（この端末のみ）", "記住此項目（僅本機）");
        Seed("关联窗口（同步规则）", "Bind Window (Sync Rule)", "ウィンドウに関連付け（同期）", "關聯視窗（同步規則）");
        Seed("更多", "More", "その他", "更多");
        Seed("填充并登录 ↵", "Fill & Submit ↵", "入力して送信 ↵", "填寫並登入 ↵");
        Seed("只填用户名 ↵", "Fill Username ↵", "ユーザー名のみ入力 ↵", "只填使用者名稱 ↵");
        Seed("只填密码 ↵", "Fill Password ↵", "パスワードのみ入力 ↵", "只填密碼 ↵");
        Seed("只填验证码 ↵", "Fill Code ↵", "認証コードのみ入力 ↵", "只填驗證碼 ↵");
        Seed("基础填充 ↵", "Standard Fill ↵", "標準入力 ↵", "基本填寫 ↵");
        Seed("智能填充 ↵", "Smart Fill ↵", "スマート入力 ↵", "智慧填寫 ↵");
        Seed("{USERNAME}{TAB}{FIELD:企业编码}{TAB}{PASSWORD}{ENTER}", "{USERNAME}{TAB}{FIELD:TenantCode}{TAB}{PASSWORD}{ENTER}", "{USERNAME}{TAB}{FIELD:企業コード}{TAB}{PASSWORD}{ENTER}", "{USERNAME}{TAB}{FIELD:企業代碼}{TAB}{PASSWORD}{ENTER}");
        Seed("高级选项", "Advanced Options", "詳細オプション", "進階選項");
        Seed("WardType Pro · 已激活", "WardType Pro · Active", "WardType Pro · 有効", "WardType Pro · 已啟用");
        Seed("激活 Pro", "Activate Pro", "Pro を有効化", "啟用 Pro");
        Seed("管理授权", "Manage License", "ライセンスを管理", "管理授權");
        Seed("GitHub 下载通道：{0}", "GitHub download route: {0}", "GitHub ダウンロード経路：{0}", "GitHub 下載通道：{0}");
        Seed("已安全复制（{0} 秒后自动清空剪贴板）。", "Copied securely (clipboard clears in {0}s).", "安全にコピーしました（{0} 秒後にクリップボードを自動消去します）。", "已安全複製（{0} 秒後自動清空剪貼簿）。");
        Seed("Enter 执行所选模式  ·  ↑↓ 切换条目  ·  {0} 填充并提交",
            "Enter runs the selected mode  ·  ↑↓ selects an item  ·  {0} fills and submits",
            "Enter 選んだモードで入力  ·  ↑↓ 項目を選択  ·  {0} 入力して送信",
            "Enter 執行所選模式  ·  ↑↓ 切換項目  ·  {0} 填寫並送出");
    }

    private static string TranslateToJapaneseFallback(string zhCn, string enUs) =>
        BuiltInCatalog.TryGetValue(zhCn, out var tuple) && !string.IsNullOrEmpty(tuple.JaJp)
            ? tuple.JaJp
            : enUs;

    private static readonly (string Cn, string Tw)[] TermReplacements =
    {
        ("保管库", "保管庫"), ("登录", "登入"), ("设置", "設定"), ("偏好设置", "偏好設定"),
        ("快捷键", "快捷鍵"), ("热键", "熱鍵"), ("剪贴板", "剪貼簿"), ("服务器", "伺服器"),
        ("验证码", "驗證碼"), ("两步验证", "兩步驗證"), ("动态", "動態"), ("密码", "密碼"),
        ("用户名", "使用者名稱"), ("用户", "使用者"), ("账号", "帳號"), ("账户", "帳戶"),
        ("窗口", "視窗"), ("标题", "標題"), ("应用", "應用程式"), ("程序", "程式"),
        ("文件夹", "資料夾"), ("文件", "檔案"), ("目录", "目錄"), ("路径", "路徑"),
        ("核心管理", "核心管理"), ("下载", "下載"), ("启用", "啟用"), ("切换", "切換"),
        ("获取", "取得"), ("版本", "版本"), ("校验", "校驗"), ("验证", "驗證"),
        ("数字签名", "數位簽章"), ("证书", "憑證"), ("凭据", "憑證"), ("加密", "加密"),
        ("解锁", "解鎖"), ("锁定", "鎖定"), ("同步", "同步"), ("编辑", "編輯"),
        ("新建", "新增"), ("删除", "刪除"), ("移除", "移除"), ("回收站", "回收桶"),
        ("规则", "規則"), ("匹配", "比對"), ("正则", "正則"), ("表达式", "運算式"),
        ("样本", "樣本"), ("预览", "預覽"), ("检测", "偵測"), ("探测", "探測"),
        ("捕获", "擷取"), ("拖动", "拖曳"), ("按住", "按住"), ("松开", "放開"),
        ("鼠标", "滑鼠"), ("键盘", "鍵盤"), ("输入", "輸入"), ("填充", "填入"),
        ("复制", "複製"), ("清空", "清空"), ("显示", "顯示"), ("隐藏", "隱藏"),
        ("取消", "取消"), ("保存", "儲存"), ("确认", "確認"), ("关闭", "關閉"),
        ("退出", "結束"), ("打开", "開啟"), ("连接", "連線"), ("直连", "直連"),
        ("失败", "失敗"), ("成功", "成功"), ("错误", "錯誤"), ("无效", "無效"),
        ("超时", "逾時"), ("网络", "網路"), ("终端", "終端機"), ("命令行", "命令列"),
        ("管理员", "管理員"), ("权限", "權限"), ("浏览器", "瀏覽器"), ("扩展", "擴充功能"),
        ("网站", "網站"), ("网址", "網址"), ("域名", "網域"), ("备注", "備註"),
        ("收藏", "收藏"), ("条目", "項目"), ("记录", "記錄"), ("列表", "清單"),
        ("搜索", "搜尋"), ("本机", "本機"), ("记忆", "記憶"), ("优先", "優先"),
        ("关联", "關聯"), ("绑定", "綁定"), ("序列", "序列"), ("默认", "預設"),
        ("推荐", "推薦"), ("当前", "目前"), ("状态", "狀態"), ("就绪", "就緒"),
        ("处理中", "處理中"), ("系统", "系統"), ("锁屏", "鎖定畫面"), ("睡眠", "睡眠"),
        ("闲置", "閒置"), ("分钟", "分鐘"), ("毫秒", "毫秒"), ("字符", "字元"),
        ("长度", "長度"), ("生成", "產生"), ("随机", "隨機"), ("开源", "開源"),
        ("标准", "標準"), ("单语言包", "單語言包"), ("语言", "語言"), ("界面", "介面"),
        ("自动", "自動"), ("手动", "手動"), ("立即", "立即"), ("导出", "匯出"),
        ("刷新", "重新整理"), ("加载", "載入"), ("设备", "裝置"), ("缓存", "快取"),
        ("检查", "檢查"), ("暂存", "暫存"), ("磁盘", "磁碟"), ("硬盘", "硬碟"),
        ("请", "請"), ("未", "未"), ("已", "已"), ("无", "無"), ("与", "與"),
        ("或", "或"), ("从", "從"), ("到", "到"), ("后", "後"), ("前", "前"),
        ("为", "為"), ("个", "個"), ("条", "條"), ("项", "項"), ("次", "次"),
        ("位", "位"), ("秒", "秒"), ("没", "沒"), ("还", "還"), ("这", "這"),
        ("里", "裡"), ("选", "選"), ("点", "點"), ("击", "擊"), ("栏", "欄"),
        ("页", "頁"), ("更", "更"),
        ("改", "改"), ("换", "換"), ("试", "試"), ("重", "重"), ("突", "突"),
        ("冲", "衝"), ("占", "佔")
    };

    private static string ConvertToTraditional(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string result = text;
        foreach (var (cn, tw) in TermReplacements)
        {
            result = result.Replace(cn, tw, StringComparison.Ordinal);
        }
        return result;
    }
}
