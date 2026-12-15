using WardType.Core.Configuration;
using WardType.Core.Models;
using WardType.Core.Security;

namespace WardType.App.Services;

/// <summary>
/// Isolated runtime session for a single Bitwarden / Vaultwarden account.
/// Each session owns its own <see cref="IVault"/> with a separate BITWARDENCLI_APPDATA_DIR,
/// encrypted <see cref="SavedCredentialStore"/>, operation semaphore, cancellation lifetime, and cached items,
/// so slow or unreachable self-hosted servers never block other parallel accounts.
/// </summary>
public sealed class AccountSession : IDisposable
{
    public AccountProfile Profile { get; }
    public SavedCredentialStore SavedCredentials { get; }
    public SemaphoreSlim OperationLock { get; } = new(1, 1);

    private readonly object _snapshotLock;
    private IVault _vault;
    private CancellationTokenSource _lifetimeCts = new();
    private bool _disposed;

    public AccountSession(AccountProfile profile, IVault vault, SavedCredentialStore savedCredentials, object? snapshotLock = null)
    {
        Profile = profile;
        _vault = vault;
        SavedCredentials = savedCredentials;
        _snapshotLock = snapshotLock ?? new object();
    }

    public string Id => Profile.Id;
    public string DisplayLabel => Profile.GetDisplayLabel();
    public string BadgeColor => AccountProfile.NormalizeBadgeColor(Profile.BadgeColor);
    public string Server => Profile.Server;

    public IVault Vault => _vault;
    public VaultStatus Status { get; set; } = VaultStatus.Unknown;
    public bool IsUnlocked => _vault.Unlocked;
    public bool IsBusy { get; set; }
    internal bool IsForegroundBusy { get; set; }
    internal CancellationTokenSource? BackgroundSync { get; set; }
    public string? LastError { get; set; }
    public List<LoginSummary> Entries { get; } = new();
    public List<VaultFolder> Folders { get; } = new();

    public CancellationToken LifetimeToken => _lifetimeCts.Token;

    public void Lock()
    {
        var prior = _lifetimeCts;
        _lifetimeCts = new CancellationTokenSource();
        // Cancel only (never dispose prior here): in-flight callers reading LifetimeToken may still create linked tokens.
        try { prior.Cancel(); } catch { }

        _vault.Lock();
        lock (_snapshotLock)
        {
            Entries.Clear();
            Folders.Clear();
        }
    }

    public void ReplaceVault(IVault nextVault)
    {
        var prior = _lifetimeCts;
        _lifetimeCts = new CancellationTokenSource();
        try { prior.Cancel(); } catch { }

        var old = _vault;
        _vault = nextVault;
        lock (_snapshotLock)
        {
            Entries.Clear();
            Folders.Clear();
        }
        old.Dispose();
    }

    public void ApplyEntriesAndFolders(List<LoginSummary> rawEntries, List<VaultFolder> rawFolders)
    {
        string label = DisplayLabel;
        string color = BadgeColor;

        lock (_snapshotLock)
        {
            Folders.Clear();
            foreach (var f in rawFolders)
            {
                Folders.Add(new VaultFolder(f.Id, f.Name, Id, label));
            }

            Entries.Clear();
            foreach (var e in rawEntries)
            {
                Entries.Add(e.WithAccount(Id, label, color));
            }
        }
    }

    public void RetagCachedItems()
    {
        string label = DisplayLabel;
        string color = BadgeColor;

        lock (_snapshotLock)
        {
            for (int i = 0; i < Folders.Count; i++)
            {
                var f = Folders[i];
                Folders[i] = new VaultFolder(f.Id, f.Name, Id, label);
            }

            for (int i = 0; i < Entries.Count; i++)
            {
                Entries[i] = Entries[i].WithAccount(Id, label, color);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _lifetimeCts.Cancel(); } catch { }
        try { _lifetimeCts.Dispose(); } catch { }
        _vault.Dispose();
        OperationLock.Dispose();
    }
}
