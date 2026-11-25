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
    /// Raised whenever the effective language or loaded language packs change so open windows and tray menus hot-reload immediately.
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
        Seed("界面语言已切换。", "Interface language updated.", "表示言語を切り替えました。");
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
        Seed("需要下载 bw.exe", "Download bw.exe", "bw.exe の取得が必要");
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
        Seed("通过 CLI 动态生成", "Generated via CLI", "CLI 経由で動的生成");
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
        Seed("选择官方 Bitwarden CLI 可执行文件", "Select Official Bitwarden CLI Executable", "公式 Bitwarden CLI 実行ファイルを選択");
        Seed("切换启用该版本", "Activate Selected Version", "選択バージョンを有効化");
        Seed("本机已下载管理的核心版本", "Managed Local CLI Versions", "ダウンロード済みのローカル CLI バージョン");
        Seed("尚未配置 Bitwarden CLI 核心", "Bitwarden CLI Not Configured", "Bitwarden CLI コアが未設定です");
        Seed("当前启用  ·  Bitwarden CLI v{0}", "Active  ·  Bitwarden CLI v{0}", "現在有効  ·  Bitwarden CLI v{0}");
        Seed("当前启用  ·  Bitwarden CLI", "Active  ·  Bitwarden CLI", "現在有効  ·  Bitwarden CLI");
        Seed("请在下方在线下载，或手动指定已安装的本地 bw 可执行文件。",
            "Download a release below or browse to an existing local bw executable.",
            "下からオンライン取得するか、インストール済みのローカル bw 実行ファイルを指定してください。");
        Seed("从 GitHub Releases 在线下载核心", "Download Official CLI from GitHub Releases", "GitHub Releases から公式 CLI をダウンロード");
        Seed("安装前强制校验 ZIP 大小与 SHA-256 摘要；通过加速站获取元数据时，额外使用 Windows Authenticode 验证 Bitwarden Inc. 官方数字签名。",
            "Verifies ZIP size and SHA-256 digest before installation; when metadata comes via a mirror, also enforces Windows Authenticode signature verification for Bitwarden Inc.",
            "導入前に ZIP サイズと SHA-256 ハッシュを強制検証します。ミラー経由時は Windows Authenticode で Bitwarden Inc. の公式署名も検証します。");
        Seed("GitHub HTTPS 加速前缀（可选）", "GitHub HTTPS Mirror Prefix (Optional)", "GitHub HTTPS ミラープレフィックス（任意）");
        Seed("例如 https://proxy.example.com/ （留空则直连 GitHub，查询失败自动回退直连）",
            "e.g. https://proxy.example.com/ (leave blank for direct GitHub; auto-falls back on error)",
            "例: https://proxy.example.com/ （空欄で GitHub 直接接続、失敗時は自動的に直接接続へフォールバック）");
        Seed("保存前缀", "Save Mirror", "プレフィックス保存");
        Seed("已设为直连 GitHub。", "Configured for direct GitHub connection.", "GitHub 直接接続に設定しました。");
        Seed("已保存加速前缀：{0}", "Saved mirror prefix: {0}", "ミラープレフィックスを保存しました：{0}");
        Seed("可下载的官方 CLI 稳定版本", "Available Official Stable CLI Releases", "ダウンロード可能な公式安定版 CLI");
        Seed("获取版本列表", "Fetch Releases", "一覧を取得");
        Seed("下载并启用", "Download & Activate", "ダウンロードして有効化");
        Seed("取消", "Cancel", "キャンセル");
        Seed("加速通道", "Mirror", "ミラー経由");
        Seed("GitHub 直连", "Direct GitHub", "GitHub 直接接続");
        Seed("{0}查询成功，共找到 {1} 个稳定版本。", "Fetched {1} stable releases via {0}.", "{0}で取得成功：{1} 件の安定版が見つかりました。");
        Seed("下载完成，正在执行 SHA-256 与发布者签名核验…", "Download complete. Verifying SHA-256 and publisher signature…", "ダウンロード完了。SHA-256 と発行元署名を検証しています…");
        Seed("正在下载 Bitwarden CLI v{0} · {1}%", "Downloading Bitwarden CLI v{0} · {1}%", "Bitwarden CLI v{0} をダウンロード中 · {1}%");

        // Settings Page & Language Pack Management
        Seed("自定义全局快捷键、界面语言包、内置快捷 PIN 解锁、输入节奏及服务器地址。",
            "Configure interface language packs, global shortcut, built-in Quick PIN unlock, Auto-Type timing, and server URL.",
            "表示言語パック、グローバルホットキー、内蔵クイック PIN 解除、自動入力タイミング、サーバー URL を設定します。");
        Seed("界面语言与单语言包扩展 (i18n)", "Interface Language & Single-Language Packs (i18n)", "表示言語と単一言語パック拡張 (i18n)");
        Seed("默认自动跟随系统语言。支持将独立的单语言 JSON 包放入 WardTypeData/locales/ 目录扩展更多语言。",
            "Defaults to your OS language. Drop standalone single-language JSON files into the WardTypeData/locales/ folder to add or customize languages.",
            "既定では OS のシステム言語に自動追従します。WardTypeData/locales/ フォルダに単一言語 JSON ファイルを配置して言語を追加・カスタマイズできます。");
        Seed("刷新语言包", "Reload Packs", "言語パックを再読込");
        Seed("导出参考模板", "Export Templates", "テンプレート出力");
        Seed("打开语言包目录", "Open Locales Folder", "フォルダを開く");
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
        Seed("全局快捷填充热键", "Global Auto-Type Shortcut", "グローバル自動入力ホットキー");
        Seed("请直接按下新组合键（Esc 取消）…", "Press new key combination now (Esc to cancel)…", "新しいキーの組み合わせを押してください（Esc でキャンセル）…");
        Seed("支持 Ctrl / Alt / Shift / Win 搭配任意字母、数字、空格或功能键。",
            "Hold Ctrl / Alt / Shift / Win with any letter, number, Space, or function key.",
            "Ctrl / Alt / Shift / Win と任意の英数字・スペース・ファンクションキーを組み合わせられます。");
        Seed("恢复默认 (Ctrl + Alt + Space)", "Reset Default (Ctrl + Alt + Space)", "既定に戻す (Ctrl + Alt + Space)");
        Seed("已恢复默认全局快捷键。", "Restored default global shortcut.", "既定のグローバルショートカットに戻しました。");
        Seed("Ctrl + Alt + Space 当前被其他软件占用。", "Ctrl + Alt + Space is currently used by another application.", "Ctrl + Alt + Space は現在他のアプリで使用されています。");
        Seed("当前热键：{0}（点击更换）", "Active shortcut: {0} (Click to change)", "現在のホットキー：{0}（クリックで変更）");
        Seed("{0}（被占用，点击更换）", "{0} (Occupied, click to change)", "{0}（競合中・クリックで変更）");
        Seed("已取消修改快捷键。", "Shortcut change canceled.", "ショートカットの変更をキャンセルしました。");
        Seed("请至少按住一个修饰键（Ctrl / Alt / Shift / Win）并搭配普通按键。",
            "Please hold at least one modifier key (Ctrl / Alt / Shift / Win) with a regular key.",
            "少なくとも 1 つの修飾キー (Ctrl / Alt / Shift / Win) と通常キーを同時に押してください。");
        Seed("已成功切换全局快捷键为 {0}。", "Global shortcut changed to {0}.", "グローバルホットキーを {0} に変更しました。");
        Seed("组合键 {0} 已被其他程序占用，已自动保留原快捷键 {1}。",
            "Shortcut {0} is in use by another app; kept previous shortcut {1}.",
            "{0} は他のプログラムで使用中のため、元のショートカット {1} を維持しました。");

        // Security & Quick Unlock Card
        Seed("账号凭据、快捷解锁与安全防护", "Account Credentials, Quick Unlock & Security", "アカウント資格情報・クイック解除・セキュリティ");
        Seed("配置 / 更新账号凭据…", "Configure / Update Account…", "アカウント資格情報を設定・更新…");
        Seed("清除本机凭据", "Clear Saved Credentials", "保存済み資格情報を消去");
        Seed("已清除本机加密保存的登录凭据。", "Cleared locally encrypted login credentials.", "ローカルに暗号化保存されたログイン資格情報を消去しました。");
        Seed("本机加密凭据：已保存（{0}）", "Saved Credentials: Encrypted ({0})", "ローカル暗号化資格情報：保存済み（{0}）");
        Seed("本机加密凭据：未保存", "Saved Credentials: Not saved", "ローカル暗号化資格情報：未保存");
        Seed("设置 / 修改快捷 PIN", "Set / Change Quick PIN", "クイック PIN の設定・変更");
        Seed("请先解锁保管库，再设置本地快捷 PIN。", "Please unlock the vault before setting a Quick PIN.", "先に保管庫のロックを解除してからクイック PIN を設定してください。");
        Seed("清除 PIN", "Clear PIN", "PIN を消去");
        Seed("已清除本地快捷 PIN。", "Cleared local Quick PIN.", "ローカルのクイック PIN を消去しました。");
        Seed("快捷 PIN：已启用", "Quick PIN: Enabled", "クイック PIN：有効");
        Seed("快捷 PIN：未设置", "Quick PIN: Not set", "クイック PIN：未設定");
        Seed("自动锁定策略", "Auto-Lock Policy", "自動ロックポリシー");
        Seed("后台定时自动同步", "Background Auto-Sync", "バックグラウンド自動同期");
        Seed("关闭自动同步（仅手动）", "Off (Manual Sync Only)", "オフ（手動同期のみ）");
        Seed("每 15 分钟自动同步", "Every 15 minutes", "15 分ごとに自動同期");
        Seed("每 30 分钟自动同步", "Every 30 minutes", "30 分ごとに自動同期");
        Seed("每 60 分钟自动同步", "Every 60 minutes", "60 分ごとに自動同期");
        Seed("界面主题 (Dark / Light)", "Appearance Theme (Dark / Light)", "外観テーマ (Dark / Light)");
        Seed("跟随系统主题", "Follow System Theme", "システム設定に従う");
        Seed("浅色模式 (Light)", "Light Mode", "ライトモード");
        Seed("深色模式 (Dark)", "Dark Mode", "ダークモード");
        Seed("开机自动启动（静默最小化到系统托盘）", "Launch silently to system tray at Windows startup", "Windows 起動時にトレイへ最小化して自動起動");
        Seed("已开启 Windows 开机自启（最小化至系统托盘）。", "Enabled Windows startup (minimized to tray).", "Windows 自動起動（トレイ最小化）を有効にしました。");
        Seed("已关闭 Windows 开机自启。", "Disabled Windows startup.", "Windows 自動起動を無効にしました。");
        Seed("无法修改开机自启设置（请通过打包后的 WardType.exe 运行）。", "Could not update startup entry (run from packaged WardType.exe).", "自動起動設定を変更できませんでした（ビルド済み WardType.exe から実行してください）。");
        Seed("自动填充密码后，若条目包含 2FA 则自动复制动态验证码 (TOTP)", "Copy TOTP verification code automatically after autofilling a 2FA login", "2FA 項目の自動入力後、ワンタイムコード (TOTP) を自動コピーする");
        Seed("已复制动态验证码 {0} 到剪贴板（{1} 秒后清空）", "TOTP {0} copied to clipboard (clears in {1}s)", "ワンタイムコード {0} をコピーしました（{1} 秒後に消去）");
        Seed("以管理员身份重启（支持管理员权限软件填充）", "Restart as Administrator (Support Elevated Apps)", "管理者として再起動（昇格アプリの自動入力対応）");
        Seed("当前已运行在管理员权限下", "Currently running with Administrator privileges", "現在管理者権限で実行中");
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
        Seed("生成并安全复制", "Generate & Copy", "生成してコピー");
        Seed("复制结果", "Copy Result", "結果をコピー");
        Seed("已生成并安全复制（{0} 秒后自动清空剪贴板）。", "Copied generated secret (clipboard clears in {0}s).", "生成したパスワードをコピーしました（{0} 秒後に消去）。");

        // Elevated App Restart in Quick Access
        Seed("以管理员身份重启以支持填充", "Restart as Admin to Autofill", "管理者として再起動して入力対応");
        Seed("管理员窗口 · 建议按 Ctrl+Shift+C 安全复制，或提权后自动填充",
            "Elevated App · Press Ctrl+Shift+C to Copy, or Restart as Admin",
            "管理者権限ウィンドウ · Ctrl+Shift+C でコピー、または管理者として再起動してください");

        // Tray Header Alignment
        Seed("打开 WardType 主窗口", "Open WardType", "メイン画面を開く");
        Seed("打开快捷填充", "Quick Access Autofill", "クイック自動入力を開く");
        Seed("已从系统托盘锁定保管库。", "Vault locked from system tray.", "システムトレイから保管庫をロックしました。");

        // Auto-Lock Policies
        Seed("1 分钟闲置后锁定", "After 1 minute of inactivity", "1 分間のアイドル後にロック");
        Seed("5 分钟闲置后锁定", "After 5 minutes of inactivity", "5 分間のアイドル後にロック");
        Seed("15 分钟闲置后锁定（推荐）", "After 15 minutes of inactivity (Recommended)", "15 分間のアイドル後にロック（推奨）");
        Seed("30 分钟闲置后锁定", "After 30 minutes of inactivity", "30 分間のアイドル後にロック");
        Seed("60 分钟闲置后锁定", "After 60 minutes of inactivity", "60 分間のアイドル後にロック");
        Seed("仅在系统锁屏或睡眠时锁定", "Only on system lock or sleep", "OS ロック画面またはスリープ時のみ");
        Seed("剪贴板密码自动清空（秒）", "Clear Clipboard After (seconds)", "クリップボード自動消去（秒）");

        // Auto-Type & Server Card
        Seed("Auto-Type 行为与服务器", "Auto-Type Behavior & Server", "Auto-Type 動作とサーバー設定");
        Seed("Tab 切换输入框后等待（毫秒）", "Delay After Tab Key (ms)", "Tab キー移動後の待機時間（ミリ秒）");
        Seed("单字符输入间隔（毫秒，防丢字）", "Per-Character Interval (ms)", "文字入力間隔（ミリ秒・文字落ち防止）");
        Seed("默认在填充密码后自动发送 Enter 键提交登录", "Automatically press Enter after typing password by default", "パスワード自動入力後に既定で Enter キーを送信してログインする");
        Seed("Bitwarden 服务器地址（官方云 US / EU 或自建 Vaultwarden HTTPS 地址）", "Bitwarden Server URL (Official US / EU Cloud or self-hosted Vaultwarden HTTPS URL)", "Bitwarden サーバー URL（公式クラウド US / EU または自前 Vaultwarden HTTPS URL）");
        Seed("退出当前 Bitwarden 账号", "Sign Out of Bitwarden Account", "現在の Bitwarden アカウントからログアウト");
        Seed("保存全部偏好设置", "Save All Settings", "すべての設定を保存");
        Seed("请输入有效的 HTTPS 服务器地址，例如 https://vault.bitwarden.com 。", "Please enter a valid HTTPS server URL, e.g. https://vault.bitwarden.com.", "有効な HTTPS サーバー URL（例: https://vault.bitwarden.com）を入力してください。");
        Seed("请先点击左下角「退出当前 Bitwarden 账号」，再切换服务器地址。", "Please sign out of your current Bitwarden account before changing the server URL.", "サーバー URL を変更する前に「現在の Bitwarden アカウントからログアウト」をクリックしてください。");
        Seed("偏好设置已保存并立即生效。", "Settings saved and applied immediately.", "環境設定を保存し、即時反映しました。");

        // Matching & Badges
        Seed("本机记忆", "Remembered", "ローカル記憶");
        Seed("应用匹配", "App Match", "アプリ一致");
        Seed("标题匹配", "Title Match", "タイトル一致");
        Seed("应用 EXE 名称", "App EXE Name", "アプリ EXE 名");
        Seed("macOS Bundle ID", "macOS Bundle ID", "macOS Bundle ID");
        Seed("Linux 窗口 Class", "Linux Window Class", "Linux ウィンドウ Class");
        Seed("窗口标题", "Window Title", "ウィンドウタイトル");
        Seed("精确", "Exact", "完全一致");
        Seed("账号 + Tab + 密码", "Username + Tab + Password", "ユーザー名 + Tab + パスワード");
        Seed("仅输入密码", "Password Only", "パスワードのみ");
        Seed("仅输入账号", "Username Only", "ユーザー名のみ");
        Seed("仅输入验证码 (TOTP)", "TOTP Code Only", "ワンタイムコード (TOTP) のみ");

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
        Seed("立即锁定保管库", "Lock Vault Immediately", "今すぐ保管庫をロック");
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
        Seed("填充密码后自动发送 Enter 提交登录", "Auto-Submit with Enter", "パスワード入力後に自動で Enter を送信");
        Seed("默认在自动输入密码完毕后紧接按下回车键", "Automatically press Enter after typing password by default", "デフォルトでパスワード入力完了後に自動で Enter キーを押します");
        Seed("自动填充后接力复制 2FA 验证码 (TOTP)", "Copy TOTP After Autofill", "自動入力後に 2FA コード (TOTP) をコピー");
        Seed("若登录条目包含两步验证，填充后自动安全复制动态码", "Automatically copy live TOTP code to clipboard for 2FA entries", "2FA 付きの項目では自動入力後にワンタイムコードを自動で安全コピーします");
        Seed("检测到保管库已同步，该条目内容在远端已有更新。", "Vault sync detected newer remote changes for this item.", "保管庫の同期により、この項目の最新データが検出されました。");
        Seed("载入最新数据", "Load Latest", "最新データを読み込む");
        Seed("加密记住服务器与账号连接信息到本机（重新登录时免重复填写；解锁保管库仍需输入主密码或快捷 PIN）",
            "Remember encrypted server & account details locally (unlocking still requires Master Password or Quick PIN)",
            "サーバーとアカウント接続情報を暗号化して保存（ロック解除時は引き続きマスターパスワードまたは PIN が必要）");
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
        Seed("面向 Bitwarden 与 Vaultwarden 的轻量桌面客户端与 Auto-Type 快捷填充工具（零遥测、端到端加密同步）。",
            "Lightweight, zero-telemetry desktop client and Auto-Type companion for Bitwarden and Vaultwarden.",
            "Bitwarden / Vaultwarden 向けの軽量・ゼロテレメトリなデスクトップクライアント＆ 自動入力ツール。");
        Seed("启动时静默检查更新", "Check for Updates Silently on Startup", "起動時にバックグラウンドで更新を確認");
        Seed("每 24 小时最多查询一次公开 GitHub Releases（复用加速前缀、零遥测，发现新版仅在侧栏轻提示）",
            "Checks public GitHub Releases at most once every 24h (reuses mirror prefix, zero telemetry; sidebar badge only)",
            "24 時間に最大 1 回公開 GitHub Releases を確認します（ミラー設定を共用・ゼロテレメトリ・サイドバー通知のみ）");
        Seed("便携数据目录：{0}", "Portable Data Directory: {0}", "ポータブルデータフォルダ: {0}");
        Seed("软件更新（SHA-256 完整性校验）", "Software Update (SHA-256 Verified)", "ソフトウェア更新（SHA-256 検証付き）");
        Seed("支持通过全局 GitHub 加速前缀加速查询与下载（失败自动回退直连）。安装前强制核验文件大小与 SHA-256 摘要，Windows 自动备份旧版本并安全替换重启。",
            "Supports the global GitHub mirror prefix for faster checks and downloads (auto-falls back to direct). Enforces file size and SHA-256 verification before Windows atomic self-replacement or macOS DMG opening.",
            "グローバル GitHub ミラー設定で高速に確認・ダウンロード可能（失敗時は直接接続へ切替）。SHA-256 とサイズを検証後、Windows は安全に自動置換・再起動します。");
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
        Seed("输入至少 4 位快捷 PIN（仅限字母和数字）",
            "At least 4 letters or digits",
            "4 文字以上の半角英数字を入力");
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
        Seed("点击上方「检查更新」以查询 GitHub Releases 最新版本与完整更新日志。",
            "Click 'Check for Updates' above to query GitHub Releases and fetch full changelogs.",
            "上の「更新を確認」をクリックすると GitHub Releases から最新版と更新履歴を取得します。");
        Seed("发布于 {0:yyyy-MM-dd}  ·  {1}", "Published {0:yyyy-MM-dd}  ·  {1}", "公開日 {0:yyyy-MM-dd}  ·  {1}");
        Seed("内置版本摘要  ·  {0}", "Built-in Summary  ·  {0}", "内蔵リリース概要  ·  {0}");
        Seed("已开启启动时静默检查更新（每 24 小时最多一次）。", "Enabled silent startup update checks (at most once per 24h).", "起動時の自動更新確認を有効にしました（24 時間に最大 1 回）。");
        Seed("已关闭自动检查更新，仅在手动点击时检查。", "Disabled automatic update checks (manual check only).", "自動更新確認を無効にしました（手動確認のみ）。");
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
        ("文件", "檔案"), ("目录", "目錄"), ("文件夹", "資料夾"), ("路径", "路徑"),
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
        ("标准", "標準"), ("语言", "語言"), ("界面", "介面"), ("自动", "自動"),
        ("手动", "手動"), ("立即", "立即"), ("扩展", "擴充"), ("单语言包", "單語言包"),
        ("语言包", "語言包"), ("导出", "匯出"), ("刷新", "重新整理"), ("加载", "載入"),
        ("请", "請"), ("未", "未"), ("已", "已"), ("无", "無"), ("与", "與"),
        ("或", "或"), ("从", "從"), ("到", "到"), ("后", "後"), ("前", "前"),
        ("为", "為"), ("个", "個"), ("条", "條"), ("项", "項"), ("次", "次"),
        ("位", "位"), ("秒", "秒"), ("没", "沒"), ("还", "還"), ("这", "這"),
        ("里", "裡"), ("选", "選"), ("点", "點"), ("击", "擊"), ("栏", "欄"),
        ("页", "頁"), ("盘", "碟"), ("缓", "快"), ("存", "取"), ("更", "更"),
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
