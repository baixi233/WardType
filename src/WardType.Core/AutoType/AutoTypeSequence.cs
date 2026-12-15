using System.Globalization;
using System.Text;
using WardType.Core.Localization;
using WardType.Core.Models;

namespace WardType.Core.AutoType;

/// <summary>
/// Built-in Auto-Type execution presets selectable in the Quick Access bar or via hotkeys.
/// </summary>
public enum FillPreset
{
    /// <summary>Uses the matched rule's custom sequence if present; otherwise Username -&gt; Tab -&gt; Password.</summary>
    SmartSequence = 0,
    /// <summary>Types Username -&gt; Tab -&gt; Password -&gt; Enter.</summary>
    FillAndSubmit = 1,
    /// <summary>Types only the Username field.</summary>
    UsernameOnly = 2,
    /// <summary>Types only the Password field.</summary>
    PasswordOnly = 3,
    /// <summary>Resolves and types only the 2FA TOTP code.</summary>
    TotpOnly = 4,
    /// <summary>Types Username -&gt; Tab -&gt; Password using the built-in sequence.</summary>
    StandardSequence = 5
}

/// <summary>
/// Non-character navigation and submission keys supported inside Auto-Type sequences.
/// </summary>
public enum SpecialKey
{
    Tab,
    ShiftTab,
    Enter
}

/// <summary>Base record for a single compiled step in an Auto-Type execution plan.</summary>
public abstract record AutoTypeStep;

/// <summary>Types printable Unicode text; <paramref name="IsSensitive"/> marks buffers requiring extra care.</summary>
public sealed record TextAutoTypeStep(string Value, bool IsSensitive) : AutoTypeStep
{
    public bool IsTotp { get; init; }
}

/// <summary>Sends a virtual navigation or submission key (Tab, Shift+Tab, Enter).</summary>
public sealed record KeyAutoTypeStep(SpecialKey Key) : AutoTypeStep;

/// <summary>Pauses execution for <paramref name="Milliseconds"/> while continuing to monitor focus and user abort.</summary>
public sealed record DelayAutoTypeStep(int Milliseconds) : AutoTypeStep;

/// <summary>
/// Supplies resolved credentials for sequence compilation. TOTP and custom fields are resolved only when referenced.
/// </summary>
public sealed record ResolvedCredentials(
    string Username,
    string Password,
    Func<CancellationToken, Task<string>> FetchTotpAsync,
    IReadOnlyDictionary<string, string>? CustomFields = null);

/// <summary>
/// Validates and compiles Auto-Type sequence templates (e.g. "{USERNAME}{TAB}{PASSWORD}{ENTER}" or
/// two-step flows like "{USERNAME}{ENTER}{DELAY 500}{PASSWORD}{ENTER}") into executable steps.
/// </summary>
public static class AutoTypeSequence
{
    public const string DefaultSequence = "{USERNAME}{TAB}{PASSWORD}";

    public static bool TryValidateTemplate(string? template, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(template))
        {
            error = I18n.Get("auto_type.auto_type_sequence_cannot_be_empty");
            return false;
        }

        int i = 0;
        int tokenCount = 0;
        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                int close = template.IndexOf('}', i + 1);
                if (close < 0)
                {
                    error = I18n.Get("auto_type.unclosed_in_auto_type_sequence");
                    return false;
                }
                string rawToken = template.Substring(i + 1, close - i - 1).Trim();
                if (!IsValidToken(rawToken, out error))
                    return false;
                tokenCount++;
                i = close + 1;
            }
            else if (template[i] == '}')
            {
                error = I18n.Get("auto_type.unexpected_in_auto_type_sequence");
                return false;
            }
            else
            {
                if (char.IsControl(template[i]))
                {
                    error = I18n.Get("auto_type.auto_type_literals_cannot_contain_control_characters");
                    return false;
                }
                tokenCount++;
                i++;
            }
        }

        if (tokenCount == 0)
        {
            error = I18n.Get("auto_type.auto_type_sequence_has_no_executable_steps");
            return false;
        }

        return true;
    }

    public static async Task<IReadOnlyList<AutoTypeStep>> CompileAsync(
        FillPreset preset,
        string? customRuleSequence,
        bool autoSubmitByDefault,
        ResolvedCredentials credentials,
        CancellationToken token,
        string? globalDefaultSequence = null)
    {
        string resolvedDefault = !string.IsNullOrWhiteSpace(globalDefaultSequence)
            ? globalDefaultSequence.Trim()
            : DefaultSequence;
        static string AppendEnterIfMissing(string seq)
        {
            string trimmed = seq.TrimEnd();
            if (trimmed.EndsWith('}'))
            {
                int open = trimmed.LastIndexOf('{');
                if (open >= 0)
                {
                    string lastToken = trimmed.Substring(open + 1, trimmed.Length - open - 2).Trim();
                    if (lastToken.Equals("ENTER", StringComparison.OrdinalIgnoreCase) ||
                        lastToken.Equals("RETURN", StringComparison.OrdinalIgnoreCase))
                    {
                        return seq;
                    }
                }
            }
            return seq + "{ENTER}";
        }

        string template = preset switch
        {
            FillPreset.SmartSequence => !string.IsNullOrWhiteSpace(customRuleSequence)
                ? customRuleSequence!
                : (autoSubmitByDefault ? AppendEnterIfMissing(resolvedDefault) : resolvedDefault),
            FillPreset.FillAndSubmit => AppendEnterIfMissing(
                !string.IsNullOrWhiteSpace(customRuleSequence) ? customRuleSequence! : resolvedDefault),
            FillPreset.UsernameOnly => "{USERNAME}",
            FillPreset.PasswordOnly => "{PASSWORD}",
            FillPreset.TotpOnly => "{TOTP}",
            FillPreset.StandardSequence => DefaultSequence,
            _ => resolvedDefault
        };

        if (!TryValidateTemplate(template, out var err))
            throw new AutoTypeException(err ?? I18n.Get("settings.auto_type.invalid_auto_type_sequence"));

        var steps = new List<AutoTypeStep>();
        var literal = new StringBuilder();
        string? cachedTotp = null;

        void FlushLiteral()
        {
            if (literal.Length > 0)
            {
                steps.Add(new TextAutoTypeStep(literal.ToString(), IsSensitive: false));
                literal.Clear();
            }
        }

        int i = 0;
        while (i < template.Length)
        {
            if (template[i] != '{')
            {
                literal.Append(template[i]);
                i++;
                continue;
            }

            FlushLiteral();
            int close = template.IndexOf('}', i + 1);
            string rawToken = template.Substring(i + 1, close - i - 1).Trim();
            i = close + 1;

            string upper = rawToken.ToUpperInvariant();
            if (upper == "USERNAME" || upper == "USER")
            {
                ValidatePrintableField(credentials.Username, I18n.Get("vault.username"));
                steps.Add(new TextAutoTypeStep(credentials.Username, IsSensitive: false));
            }
            else if (upper == "PASSWORD" || upper == "PASS")
            {
                ValidatePrintableField(credentials.Password, I18n.Get("vault.password"));
                steps.Add(new TextAutoTypeStep(credentials.Password, IsSensitive: true));
            }
            else if (upper == "TOTP" || upper == "OTP")
            {
                cachedTotp ??= await credentials.FetchTotpAsync(token).ConfigureAwait(false);
                ValidatePrintableField(cachedTotp, I18n.Get("auto_type.authenticator_code_totp"));
                steps.Add(new TextAutoTypeStep(cachedTotp, IsSensitive: true) { IsTotp = true });
            }
            else if (upper == "TAB")
            {
                steps.Add(new KeyAutoTypeStep(SpecialKey.Tab));
            }
            else if (upper == "SHIFT+TAB" || upper == "SHIFTTAB")
            {
                steps.Add(new KeyAutoTypeStep(SpecialKey.ShiftTab));
            }
            else if (upper == "ENTER" || upper == "RETURN")
            {
                steps.Add(new KeyAutoTypeStep(SpecialKey.Enter));
            }
            else if (upper.StartsWith("DELAY ", StringComparison.Ordinal) || upper.StartsWith("DELAY=", StringComparison.Ordinal))
            {
                string msPart = rawToken.Substring(6).Trim();
                int ms = int.Parse(msPart, NumberStyles.Integer, CultureInfo.InvariantCulture);
                steps.Add(new DelayAutoTypeStep(Math.Clamp(ms, 10, 5000)));
            }
            else if (upper.StartsWith("FIELD:", StringComparison.Ordinal) || upper.StartsWith("FIELD ", StringComparison.Ordinal))
            {
                string fieldName = rawToken.Substring(6).Trim();
                string? fieldVal = ResolveCustomFieldValue(credentials.CustomFields, fieldName);
                ValidatePrintableField(fieldVal ?? string.Empty, fieldName);
                steps.Add(new TextAutoTypeStep(fieldVal!, IsSensitive: true));
            }
        }

        FlushLiteral();
        return steps;
    }

    public static bool TemplateUsesToken(string? template, string tokenName)
    {
        if (string.IsNullOrWhiteSpace(template)) return false;
        return template.Contains("{" + tokenName + "}", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveCustomFieldValue(IReadOnlyDictionary<string, string>? fields, string name)
    {
        if (fields == null || string.IsNullOrWhiteSpace(name)) return null;
        if (fields.TryGetValue(name, out var exact)) return exact;
        foreach (var kv in fields)
        {
            if (string.Equals(kv.Key.Trim(), name, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return null;
    }

    private static void ValidatePrintableField(string value, string fieldName)
    {
        if (string.IsNullOrEmpty(value))
            throw new AutoTypeException(I18n.Format(
                "auto_type.field_empty_on_entry_choose_another_fill_mode",
                fieldName));

        foreach (char ch in value)
        {
            if (char.IsControl(ch))
                throw new AutoTypeException(I18n.Format(
                    "auto_type.unsupported_control_characters",
                    fieldName));
        }
    }

    private static bool IsValidToken(string rawToken, out string? error)
    {
        error = null;
        string upper = rawToken.ToUpperInvariant();
        if (upper is "USERNAME" or "USER" or "PASSWORD" or "PASS" or "TOTP" or "OTP"
            or "TAB" or "SHIFT+TAB" or "SHIFTTAB" or "ENTER" or "RETURN")
        {
            return true;
        }

        if (upper.StartsWith("DELAY ", StringComparison.Ordinal) || upper.StartsWith("DELAY=", StringComparison.Ordinal))
        {
            string arg = rawToken.Substring(6).Trim();
            if (int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms) && ms >= 10 && ms <= 5000)
                return true;

            error = I18n.Get("auto_type.delay_must_be_between_10_5000_ms_e");
            return false;
        }

        if (upper.StartsWith("FIELD:", StringComparison.Ordinal) || upper.StartsWith("FIELD ", StringComparison.Ordinal))
        {
            string fieldName = rawToken.Substring(6).Trim();
            if (!string.IsNullOrEmpty(fieldName))
                return true;

            error = I18n.Get("auto_type.specify_custom_field_name_e_g_field_tenantid");
            return false;
        }

        error = I18n.Format(
            "auto_type.unsupported_token",
            rawToken);
        return false;
    }
}
