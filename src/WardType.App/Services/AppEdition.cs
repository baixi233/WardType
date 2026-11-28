using Avalonia.Controls;
using Avalonia.Input.Platform;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;

namespace WardType.App.Services;

internal class AppEdition
{
    internal virtual bool IsProActive => false;
    internal virtual bool HasProActivationPage => false;
    internal virtual string LicenseLabel => I18n.Get("pro.personal_use");
    internal virtual Expander? BuildLicenseCard(AppController controller) => null;
    internal virtual bool IsOutsideUpdatePeriod(DateOnly? releaseDate) => false;

    internal static string ProRequired => I18n.Get("pro.feature_requires_wardtype_pro_open_about_updates_view");

    internal static AppEdition Create(string dataDirectory)
    {
#if WARDTYPE_PRO
        return new ProEdition(dataDirectory);
#else
        return new AppEdition();
#endif
    }

    internal virtual IEnumerable<AccountProfile> SelectProfiles(IReadOnlyList<AccountProfile> profiles) => profiles.Take(1);

    internal virtual async Task RunAcrossAccountsAsync<T>(IEnumerable<T> items, Func<T, Task> run)
    {
        foreach (var item in items)
            await run(item);
    }

    internal virtual (IReadOnlyList<LoginSummary>, IReadOnlyList<VaultFolder>) CollectUnlocked(
        IReadOnlyList<AccountSession> accounts)
    {
        var account = accounts.FirstOrDefault();
        return account?.IsUnlocked == true
            ? (account.Entries.ToArray(), account.Folders.ToArray())
            : (Array.Empty<LoginSummary>(), Array.Empty<VaultFolder>());
    }

    internal virtual List<RankedCandidate> Rank(
        IEnumerable<LoginSummary> entries, WindowContext? context, IReadOnlyDictionary<string, string> bindings, string? query) =>
        CandidateRanker.RankAndFilter(entries, context, bindings, query, includeRegex: false);

    internal virtual string DefaultSequence(Preferences preferences) => AutoTypeSequence.DefaultSequence;
    internal virtual string? RuleSequence(RankedCandidate candidate) => null;

    internal virtual bool ShouldSyncInBackground(Preferences preferences, TimeSpan elapsed) => false;

    internal virtual Task<bool> TryHandoffTotpAsync(AppController controller, AccountSession session,
        LoginSummary entry, IClipboard? clipboard, FillPreset preset, string sequence, CancellationToken token) =>
        Task.FromResult(false);

    internal static bool IsProRule(DesktopUriRule rule) =>
        rule.MatchKind == RuleMatchKind.Regex || !string.IsNullOrWhiteSpace(rule.CustomSequence);

    internal static bool IsProRuleUri(string uri) =>
        DesktopUriRule.TryParse(uri, out var rule) && rule != null && IsProRule(rule);
}
