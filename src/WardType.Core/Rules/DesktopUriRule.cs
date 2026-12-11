using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using WardType.Core.Localization;

namespace WardType.Core.Rules;

public enum DesktopPlatform
{
    Windows,
    MacOS,
    Linux
}

public enum DesktopRuleField
{
    Unspecified,
    Exe,
    Bundle,
    App,
    Title
}

public enum RuleMatchKind
{
    Exact,
    Regex
}

public static class DesktopPlatformExtensions
{
    public static DesktopPlatform Current
    {
        get
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return DesktopPlatform.Windows;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return DesktopPlatform.MacOS;
            return DesktopPlatform.Linux;
        }
    }

    public static string ToSchemeHost(this DesktopPlatform platform) => platform switch
    {
        DesktopPlatform.Windows => "win",
        DesktopPlatform.MacOS => "mac",
        DesktopPlatform.Linux => "linux",
        _ => "win"
    };

    public static bool TryParsePlatform(string token, out DesktopPlatform platform)
    {
        switch (token.Trim().ToLowerInvariant())
        {
            case "win":
            case "windows":
                platform = DesktopPlatform.Windows;
                return true;
            case "mac":
            case "macos":
            case "osx":
                platform = DesktopPlatform.MacOS;
                return true;
            case "linux":
                platform = DesktopPlatform.Linux;
                return true;
            default:
                platform = default;
                return false;
        }
    }
}

/// <summary>
/// Represents a WardType desktop matching URI stored in Bitwarden login.uris with match=Never (5).
/// Format: wardtype://&lt;platform&gt;/&lt;percent-encoded-value&gt;[?field=exe|title|bundle|app&amp;match=regex&amp;seq=...]
/// </summary>
public sealed record DesktopUriRule
{
    public const string SchemePrefix = "wardtype://";
    public const int BitwardenNeverMatchType = 5;
    public static readonly TimeSpan RegexEvaluationTimeout = TimeSpan.FromMilliseconds(50);

    public required DesktopPlatform Platform { get; init; }
    public required string Value { get; init; }
    public DesktopRuleField Field { get; init; } = DesktopRuleField.Unspecified;
    public RuleMatchKind MatchKind { get; init; } = RuleMatchKind.Exact;
    public string? CustomSequence { get; init; }
    public string RawUri { get; init; } = string.Empty;

    public string CanonicalUri => string.IsNullOrEmpty(RawUri) ? BuildUri(Platform, Value, Field, MatchKind, CustomSequence) : RawUri;

    public string FieldDisplayName => Field switch
    {
        DesktopRuleField.Exe => I18n.Get("common.app_exe"),
        DesktopRuleField.Bundle => "Bundle ID",
        DesktopRuleField.App => I18n.Get("common.app_name"),
        DesktopRuleField.Title => I18n.Get("rules.window_title"),
        _ => I18n.Get("common.auto_app_title")
    };

    public string MatchDisplayName => MatchKind == RuleMatchKind.Regex
        ? I18n.Get("common.regex_match")
        : I18n.Get("rules.exact_match");

    public static bool IsWardTypeUri(string? rawUri) =>
        !string.IsNullOrWhiteSpace(rawUri) &&
        rawUri.Trim().StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase);

    public static string BuildUri(
        DesktopPlatform platform,
        string value,
        DesktopRuleField field = DesktopRuleField.Unspecified,
        RuleMatchKind matchKind = RuleMatchKind.Exact,
        string? customSequence = null)
    {
        if (string.IsNullOrEmpty(value))
            throw new ArgumentException(I18n.Get("rules.match_value_required"), nameof(value));

        if (matchKind == RuleMatchKind.Regex && field == DesktopRuleField.Unspecified)
            throw new ArgumentException(I18n.Get("rules.field_required_for_regex"), nameof(field));

        if (!IsFieldSupportedOnPlatform(platform, field))
            throw new ArgumentException(I18n.Format("rules.platform_does_not_support_field", platform, field), nameof(field));

        if (matchKind == RuleMatchKind.Regex && !IsValidRegex(value, out var error))
            throw new ArgumentException(I18n.Format("rules.invalid_regex_syntax", error ?? string.Empty), nameof(value));

        var sb = new StringBuilder();
        sb.Append(SchemePrefix);
        sb.Append(platform.ToSchemeHost());
        sb.Append('/');
        sb.Append(EscapePathSegmentReadable(value));

        var queryParts = new List<string>(3);
        if (field != DesktopRuleField.Unspecified)
            queryParts.Add("field=" + FieldToToken(field));
        if (matchKind == RuleMatchKind.Regex)
            queryParts.Add("match=regex");
        if (!string.IsNullOrWhiteSpace(customSequence))
            queryParts.Add("seq=" + EscapeQueryValueReadable(customSequence.Trim()));

        if (queryParts.Count > 0)
        {
            sb.Append('?');
            sb.Append(string.Join("&", queryParts));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Human-readable IRI minimal escaping for path values:
    /// preserves Unicode (e.g. CJK titles) and common regex/title symbols in plaintext for easy reading/editing
    /// in Bitwarden/Vaultwarden Web Vault, while strictly percent-encoding URI structural delimiters
    /// ('%', '/', '?', '#'), control characters, and leading/trailing whitespace.
    /// </summary>
    private static string EscapePathSegmentReadable(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            bool isEdgeWhitespace = (i == 0 || i == value.Length - 1) && char.IsWhiteSpace(ch);
            bool mustEscape = ch is '%' or '/' or '?' or '#' ||
                              ch < 0x20 || ch == 0x7F ||
                              (char.IsWhiteSpace(ch) && ch != ' ') ||
                              isEdgeWhitespace;

            if (mustEscape)
                AppendPercentEncodedChar(sb, ch);
            else
                sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Human-readable minimal escaping for query parameter values (e.g. custom Auto-Type sequences):
    /// keeps tokens like '{USERNAME}{TAB}{FIELD:企业编码}{ENTER}' readable while encoding '%', '&amp;', '#',
    /// control characters, and edge whitespace.
    /// </summary>
    private static string EscapeQueryValueReadable(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            bool isEdgeWhitespace = (i == 0 || i == value.Length - 1) && char.IsWhiteSpace(ch);
            bool mustEscape = ch is '%' or '&' or '#' ||
                              ch < 0x20 || ch == 0x7F ||
                              (char.IsWhiteSpace(ch) && ch != ' ') ||
                              isEdgeWhitespace;

            if (mustEscape)
                AppendPercentEncodedChar(sb, ch);
            else
                sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void AppendPercentEncodedChar(StringBuilder sb, char ch)
    {
        Span<byte> utf8 = stackalloc byte[4];
        int count = Encoding.UTF8.GetBytes(new ReadOnlySpan<char>(ref ch), utf8);
        for (int b = 0; b < count; b++)
        {
            sb.Append('%');
            sb.Append(utf8[b].ToString("X2", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Raw string parser that avoids System.Uri path normalization so encoded '%2F' ('/'), '%5E' ('^'),
    /// spaces, and CJK characters round-trip without loss.
    /// </summary>
    public static bool TryParse(string? rawUri, out DesktopUriRule? rule)
    {
        rule = null;
        if (string.IsNullOrWhiteSpace(rawUri)) return false;

        string trimmed = rawUri.Trim();
        if (!trimmed.StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        string remainder = trimmed.Substring(SchemePrefix.Length);
        int slashIndex = remainder.IndexOf('/');
        if (slashIndex <= 0) return false;

        string hostPart = remainder.Substring(0, slashIndex);
        if (!DesktopPlatformExtensions.TryParsePlatform(hostPart, out var platform))
            return false;

        string pathAndQuery = remainder.Substring(slashIndex + 1);
        int fragmentIndex = pathAndQuery.IndexOf('#');
        if (fragmentIndex >= 0)
            pathAndQuery = pathAndQuery.Substring(0, fragmentIndex);

        string rawValuePart;
        string? queryPart = null;
        int questionIndex = pathAndQuery.IndexOf('?');
        if (questionIndex >= 0)
        {
            rawValuePart = pathAndQuery.Substring(0, questionIndex);
            queryPart = pathAndQuery.Substring(questionIndex + 1);
        }
        else
        {
            rawValuePart = pathAndQuery;
        }

        if (string.IsNullOrEmpty(rawValuePart))
            return false;

        string decodedValue;
        try
        {
            decodedValue = Uri.UnescapeDataString(rawValuePart);
        }
        catch (UriFormatException)
        {
            return false;
        }

        if (string.IsNullOrEmpty(decodedValue))
            return false;

        var field = DesktopRuleField.Unspecified;
        var matchKind = RuleMatchKind.Exact;
        string? customSequence = null;

        if (!string.IsNullOrEmpty(queryPart))
        {
            foreach (var pair in queryPart.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                string key = eq >= 0 ? pair.Substring(0, eq) : pair;
                string val = eq >= 0 ? pair.Substring(eq + 1) : string.Empty;

                try
                {
                    key = Uri.UnescapeDataString(key).Trim().ToLowerInvariant();
                    val = Uri.UnescapeDataString(val).Trim();
                }
                catch (UriFormatException)
                {
                    return false;
                }

                switch (key)
                {
                    case "field":
                        if (!TryParseField(val, out field)) return false;
                        break;
                    case "match":
                        if (string.Equals(val, "regex", StringComparison.OrdinalIgnoreCase))
                            matchKind = RuleMatchKind.Regex;
                        else if (string.Equals(val, "exact", StringComparison.OrdinalIgnoreCase) || val.Length == 0)
                            matchKind = RuleMatchKind.Exact;
                        else
                            return false;
                        break;
                    case "seq":
                        if (!string.IsNullOrWhiteSpace(val))
                            customSequence = val;
                        break;
                }
            }
        }

        if (!IsFieldSupportedOnPlatform(platform, field))
            return false;

        // Per specification: regex rules MUST explicitly specify field and attach match=regex.
        if (matchKind == RuleMatchKind.Regex && field == DesktopRuleField.Unspecified)
            return false;

        // Runtime safety: invalid regex expressions are rejected at parse/evaluation time.
        if (matchKind == RuleMatchKind.Regex && !IsValidRegex(decodedValue, out _))
            return false;

        rule = new DesktopUriRule
        {
            Platform = platform,
            Value = decodedValue,
            Field = field,
            MatchKind = matchKind,
            CustomSequence = customSequence,
            RawUri = trimmed
        };
        return true;
    }

    public static bool IsFieldSupportedOnPlatform(DesktopPlatform platform, DesktopRuleField field) => (platform, field) switch
    {
        (_, DesktopRuleField.Unspecified) => true,
        (DesktopPlatform.Windows, DesktopRuleField.Exe or DesktopRuleField.Title) => true,
        (DesktopPlatform.MacOS, DesktopRuleField.Bundle or DesktopRuleField.App or DesktopRuleField.Title) => true,
        (DesktopPlatform.Linux, DesktopRuleField.Exe or DesktopRuleField.App or DesktopRuleField.Title) => true,
        _ => false
    };

    public static bool IsValidRegex(string pattern, out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(pattern))
        {
            error = I18n.Get("rules.regex_required");
            return false;
        }
        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant, RegexEvaluationTimeout);
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool EvaluateText(string candidateValue, string rulePattern, RuleMatchKind matchKind, bool ignoreCase)
    {
        if (string.IsNullOrEmpty(candidateValue) || string.IsNullOrEmpty(rulePattern))
            return false;

        if (matchKind == RuleMatchKind.Exact)
        {
            return string.Equals(
                candidateValue,
                rulePattern,
                ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        try
        {
            var options = RegexOptions.CultureInvariant;
            if (ignoreCase) options |= RegexOptions.IgnoreCase;
            return Regex.IsMatch(candidateValue, rulePattern, options, RegexEvaluationTimeout);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string FieldToToken(DesktopRuleField field) => field switch
    {
        DesktopRuleField.Exe => "exe",
        DesktopRuleField.Bundle => "bundle",
        DesktopRuleField.App => "app",
        DesktopRuleField.Title => "title",
        _ => string.Empty
    };

    private static bool TryParseField(string value, out DesktopRuleField field)
    {
        switch (value.ToLowerInvariant())
        {
            case "exe":
                field = DesktopRuleField.Exe;
                return true;
            case "bundle":
                field = DesktopRuleField.Bundle;
                return true;
            case "app":
                field = DesktopRuleField.App;
                return true;
            case "title":
                field = DesktopRuleField.Title;
                return true;
            default:
                field = DesktopRuleField.Unspecified;
                return false;
        }
    }
}
