using Avalonia.Controls;
using Avalonia.Input.Platform;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;
using WardType.Pro.Licensing;

namespace WardType.App.Services;

internal sealed partial class ProEdition : AppEdition
{
    private readonly ProLicenseStore _licenses;

    internal ProEdition(string dataDirectory)
        : this(dataDirectory, OfflineLicenseVerifier.FromBuild()) { }

    internal ProEdition(string dataDirectory, OfflineLicenseVerifier? verifier)
    {
        _licenses = new ProLicenseStore(dataDirectory, verifier);
    }

    internal override bool IsProActive => _licenses.Current.Status == LicenseStatus.Valid;
    internal override bool HasProActivationPage => true;
    internal ProLicenseStore LicenseStore => _licenses;
    internal override string LicenseLabel => I18n.S(
        "个人使用 / Pro 商业许可", "Personal Use / Pro License", "個人使用 / Pro 商業授權", "個人利用 / Pro ライセンス");

    internal override bool IsOutsideUpdatePeriod(DateTimeOffset? publishedAt) =>
        IsProActive && publishedAt.HasValue &&
        DateOnly.FromDateTime(publishedAt.Value.UtcDateTime) > _licenses.Current.UpdatesUntil;

    internal override IEnumerable<AccountProfile> SelectProfiles(IReadOnlyList<AccountProfile> profiles) =>
        IsProActive ? profiles : base.SelectProfiles(profiles);

    internal override Task RunAcrossAccountsAsync<T>(IEnumerable<T> items, Func<T, Task> run) =>
        IsProActive ? Task.WhenAll(items.Select(run)) : base.RunAcrossAccountsAsync(items, run);

    internal override (IReadOnlyList<LoginSummary>, IReadOnlyList<VaultFolder>) CollectUnlocked(
        IReadOnlyList<AccountSession> accounts)
    {
        if (!IsProActive)
            return base.CollectUnlocked(accounts);

        var entries = new List<LoginSummary>();
        var folders = new List<VaultFolder>();
        foreach (var account in accounts.Where(a => a.IsUnlocked))
        {
            entries.AddRange(account.Entries);
            folders.AddRange(account.Folders);
        }
        return (entries, folders);
    }

    internal override List<RankedCandidate> Rank(
        IEnumerable<LoginSummary> entries, WindowContext? context, IReadOnlyDictionary<string, string> bindings, string? query) =>
        IsProActive ? CandidateRanker.RankAndFilter(entries, context, bindings, query) : base.Rank(entries, context, bindings, query);

    internal override string DefaultSequence(Preferences preferences) =>
        IsProActive ? preferences.GetEffectiveDefaultAutoTypeSequence() : base.DefaultSequence(preferences);

    internal override string? RuleSequence(RankedCandidate candidate) =>
        IsProActive ? candidate.CustomSequence : null;

    internal override bool ShouldSyncInBackground(Preferences preferences, TimeSpan elapsed) =>
        IsProActive && preferences.AutoSyncMinutes > 0 && elapsed >= TimeSpan.FromMinutes(preferences.AutoSyncMinutes);

    internal bool ShouldCopyTotp(Preferences preferences, FillPreset preset, string activeSequence) =>
        IsProActive && preferences.CopyTotpAfterAutofill &&
        preset != FillPreset.TotpOnly &&
        (!(preset is FillPreset.SmartSequence or FillPreset.FillAndSubmit) ||
         !AutoTypeSequence.TemplateUsesToken(activeSequence, "TOTP"));

    internal override async Task<bool> TryHandoffTotpAsync(AppController controller, AccountSession session,
        LoginSummary entry, IClipboard? clipboard, FillPreset preset, string sequence, CancellationToken token)
    {
        var preferences = controller.Preferences;
        if (clipboard == null || !entry.HasTotp || !ShouldCopyTotp(preferences, preset, sequence))
            return false;

        try
        {
            string totp = await session.Vault.GetTotpAsync(entry.Id, token);
            if (string.IsNullOrWhiteSpace(totp))
                return false;

            await controller.ClipboardGuard.CopyEphemeralAsync(clipboard, totp, preferences.ClipboardClearSeconds);
            controller.ReportStatus(I18n.Format(
                "已完成自动填充，并安全复制动态验证码到剪贴板（{0} 秒后自动清空）。",
                "Auto-Type complete; live 2FA code copied securely (clears in {0}s).",
                preferences.ClipboardClearSeconds));
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal override Control BuildLicenseCard(AppController controller) => CreateLicenseCard(controller);
}
