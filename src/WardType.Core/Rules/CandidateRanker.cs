using WardType.Core.Localization;
using WardType.Core.Models;

namespace WardType.Core.Rules;

/// <summary>
/// Deterministic candidate priority tiers (lower numeric value = higher priority in Quick Access).
/// Follows the specification: LocalMemory &gt; ExactAppIdentity &gt; ExactAppName &gt; ExactWindowTitle &gt; Regex &gt; Unmatched.
/// </summary>
public enum MatchTier
{
    LocalMemory = 0,
    ExactAppIdentity = 1,
    ExactAppName = 2,
    ExactWindowTitle = 3,
    RegexAppIdentity = 4,
    RegexAppName = 5,
    RegexWindowTitle = 6,
    Unmatched = 99
}

/// <summary>
/// Normalized cross-platform window attributes used by the desktop rule matcher and browser filter.
/// </summary>
public sealed record WindowContext
{
    public DesktopPlatform Platform { get; init; } = DesktopPlatformExtensions.Current;
    public string ExecutablePath { get; init; } = string.Empty;
    public string ExecutableName { get; init; } = string.Empty;
    public string BundleId { get; init; } = string.Empty;
    public string AppName { get; init; } = string.Empty;
    public string WindowTitle { get; init; } = string.Empty;
    public bool IsElevated { get; init; }
    public bool IsBrowser => BrowserDetector.IsBrowser(ExecutableName, BundleId);
}

public static class BrowserDetector
{
    private static readonly HashSet<string> KnownWindowsLinuxExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe",
        "vivaldi.exe", "arc.exe", "iexplore.exe", "waterfox.exe", "librewolf.exe",
        "thorium.exe", "zen.exe", "floorp.exe", "360se.exe", "360chrome.exe", "qqbrowser.exe",
        "chromium", "google-chrome", "firefox", "microsoft-edge", "brave-browser"
    };

    private static readonly HashSet<string> KnownMacBundleIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.google.Chrome", "com.apple.Safari", "org.mozilla.firefox",
        "com.microsoft.edgemac", "com.brave.Browser", "com.operasoftware.Opera",
        "com.vivaldi.Vivaldi", "company.thebrowser.Browser", "app.zen-browser.zen"
    };

    public static bool IsBrowser(string? exeNameOrPath, string? bundleId = null)
    {
        if (!string.IsNullOrWhiteSpace(bundleId) && KnownMacBundleIds.Contains(bundleId.Trim()))
            return true;

        if (!string.IsNullOrWhiteSpace(exeNameOrPath))
        {
            string fileName = Path.GetFileName(exeNameOrPath.Trim());
            if (KnownWindowsLinuxExes.Contains(fileName))
                return true;
        }

        return false;
    }
}

public sealed record RankedCandidate
{
    public required LoginSummary Entry { get; init; }
    public required MatchTier Tier { get; init; }
    public DesktopUriRule? MatchedRule { get; init; }

    public bool IsMatched => Tier != MatchTier.Unmatched;

    public bool IsRegex => Tier is MatchTier.RegexAppIdentity or MatchTier.RegexAppName or MatchTier.RegexWindowTitle;

    /// <summary>
    /// Localized source badge label: 「应用匹配」「标题匹配」or「本机记忆」 (and English equivalents).
    /// </summary>
    public string? PrimaryBadge => Tier switch
    {
        MatchTier.LocalMemory => I18n.Get("rules.remembered"),
        MatchTier.ExactAppIdentity or MatchTier.ExactAppName or MatchTier.RegexAppIdentity or MatchTier.RegexAppName => I18n.Get("rules.app_match"),
        MatchTier.ExactWindowTitle or MatchTier.RegexWindowTitle => I18n.Get("rules.title_match"),
        _ => null
    };

    public string? SecondaryBadge => IsRegex ? I18n.Get("vault.regex") : null;

    public string? CustomSequence => MatchedRule?.CustomSequence;
}

/// <summary>
/// Evaluates login summaries against the active target window and user search query,
/// producing a deterministically ordered candidate list with match-source badges.
/// </summary>
public static class CandidateRanker
{
    /// <summary>
    /// Filters entries by space-delimited search keywords (matching Name, Username, or Website Host)
    /// and orders them by desktop rule match tier, favorite flag, and display name.
    /// </summary>
    public static List<RankedCandidate> RankAndFilter(
        IEnumerable<LoginSummary> entries,
        WindowContext? context,
        IReadOnlyDictionary<string, string>? localBindings,
        string? searchQuery,
        bool includeRegex = true)
    {
        string? preferredId = null;
        if (context != null &&
            !context.IsBrowser &&
            !string.IsNullOrWhiteSpace(context.ExecutablePath) &&
            localBindings != null &&
            localBindings.TryGetValue(context.ExecutablePath, out var boundId))
        {
            preferredId = boundId;
        }

        string[] keywords = string.IsNullOrWhiteSpace(searchQuery)
            ? Array.Empty<string>()
            : searchQuery.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        var results = new List<RankedCandidate>();

        foreach (var entry in entries)
        {
            if (keywords.Length > 0 && !MatchesQuery(entry, keywords))
                continue;

            var (tier, matchedRule) = EvaluateEntry(entry, context, preferredId, includeRegex);
            results.Add(new RankedCandidate
            {
                Entry = entry,
                Tier = tier,
                MatchedRule = matchedRule
            });
        }

        return results
            .OrderBy(c => (int)c.Tier)
            .ThenByDescending(c => c.Entry.Favorite)
            // Ordinal keeps the "deterministically ordered" contract stable across UI languages.
            .ThenBy(c => c.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Entry.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool MatchesQuery(LoginSummary entry, string[] keywords)
    {
        string host = entry.PrimaryWebsiteHost;
        foreach (var word in keywords)
        {
            bool hit =
                entry.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                entry.Username.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(host) && host.Contains(word, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(entry.AccountLabel) && entry.AccountLabel.Contains(word, StringComparison.OrdinalIgnoreCase));
            if (!hit) return false;
        }
        return true;
    }

    private static (MatchTier Tier, DesktopUriRule? Rule) EvaluateEntry(
        LoginSummary entry,
        WindowContext? context,
        string? preferredId,
        bool includeRegex)
    {
        if (context == null)
            return (MatchTier.Unmatched, null);

        var bestTier = MatchTier.Unmatched;
        var bestRuleTier = MatchTier.Unmatched;
        DesktopUriRule? bestRule = null;

        if (preferredId != null &&
            (string.Equals(entry.CompositeKey, preferredId, StringComparison.Ordinal) ||
             (!preferredId.Contains(':') && string.Equals(entry.Id, preferredId, StringComparison.Ordinal))))
        {
            bestTier = MatchTier.LocalMemory;
        }

        foreach (var rule in entry.DesktopRules)
        {
            // Only evaluate rules belonging to the current desktop platform.
            if (rule.Platform != context.Platform || (!includeRegex && rule.MatchKind == RuleMatchKind.Regex))
                continue;

            var tier = EvaluateRuleAgainstWindow(rule, context);
            if (tier < bestTier)
            {
                bestTier = tier;
                bestRuleTier = tier;
                bestRule = rule;
            }
            else if (bestTier == MatchTier.LocalMemory && tier != MatchTier.Unmatched && tier < bestRuleTier)
            {
                // Preserve custom sequence from the highest-tier matched desktop rule even when pinned by local memory.
                bestRuleTier = tier;
                bestRule = rule;
            }
        }

        return (bestTier, bestRule);
    }

    public static MatchTier EvaluateRuleAgainstWindow(DesktopUriRule rule, WindowContext context)
    {
        bool isRegex = rule.MatchKind == RuleMatchKind.Regex;
        string exeName = string.IsNullOrWhiteSpace(context.ExecutableName)
            ? Path.GetFileName(context.ExecutablePath)
            : context.ExecutableName;

        // Browser guard: never match browser executable / bundle / app name as an application identity!
        // Websites are handled by the Bitwarden browser extension via website URIs.
        bool allowAppMatch = !context.IsBrowser;

        switch (rule.Field)
        {
            case DesktopRuleField.Exe:
                if (!allowAppMatch || string.IsNullOrEmpty(exeName)) return MatchTier.Unmatched;
                return DesktopUriRule.EvaluateText(exeName, rule.Value, rule.MatchKind, ignoreCase: true)
                    ? (isRegex ? MatchTier.RegexAppIdentity : MatchTier.ExactAppIdentity)
                    : MatchTier.Unmatched;

            case DesktopRuleField.Bundle:
                if (!allowAppMatch || string.IsNullOrEmpty(context.BundleId)) return MatchTier.Unmatched;
                return DesktopUriRule.EvaluateText(context.BundleId, rule.Value, rule.MatchKind, ignoreCase: true)
                    ? (isRegex ? MatchTier.RegexAppIdentity : MatchTier.ExactAppIdentity)
                    : MatchTier.Unmatched;

            case DesktopRuleField.App:
                if (!allowAppMatch || string.IsNullOrEmpty(context.AppName)) return MatchTier.Unmatched;
                return DesktopUriRule.EvaluateText(context.AppName, rule.Value, rule.MatchKind, ignoreCase: false)
                    ? (isRegex ? MatchTier.RegexAppName : MatchTier.ExactAppName)
                    : MatchTier.Unmatched;

            case DesktopRuleField.Title:
                if (string.IsNullOrEmpty(context.WindowTitle)) return MatchTier.Unmatched;
                return DesktopUriRule.EvaluateText(context.WindowTitle, rule.Value, rule.MatchKind, ignoreCase: false)
                    ? (isRegex ? MatchTier.RegexWindowTitle : MatchTier.ExactWindowTitle)
                    : MatchTier.Unmatched;

            case DesktopRuleField.Unspecified:
                if (isRegex) return MatchTier.Unmatched; // Regex requires explicit field

                if (allowAppMatch)
                {
                    if (context.Platform is DesktopPlatform.Windows or DesktopPlatform.Linux &&
                        !string.IsNullOrEmpty(exeName) &&
                        DesktopUriRule.EvaluateText(exeName, rule.Value, RuleMatchKind.Exact, ignoreCase: true))
                    {
                        return MatchTier.ExactAppIdentity;
                    }

                    if (context.Platform == DesktopPlatform.MacOS &&
                        !string.IsNullOrEmpty(context.BundleId) &&
                        DesktopUriRule.EvaluateText(context.BundleId, rule.Value, RuleMatchKind.Exact, ignoreCase: true))
                    {
                        return MatchTier.ExactAppIdentity;
                    }

                    if (context.Platform is DesktopPlatform.MacOS or DesktopPlatform.Linux &&
                        !string.IsNullOrEmpty(context.AppName) &&
                        DesktopUriRule.EvaluateText(context.AppName, rule.Value, RuleMatchKind.Exact, ignoreCase: false))
                    {
                        return MatchTier.ExactAppName;
                    }
                }

                if (!string.IsNullOrEmpty(context.WindowTitle) &&
                    DesktopUriRule.EvaluateText(context.WindowTitle, rule.Value, RuleMatchKind.Exact, ignoreCase: false))
                {
                    return MatchTier.ExactWindowTitle;
                }

                return MatchTier.Unmatched;

            default:
                return MatchTier.Unmatched;
        }
    }
}
