namespace WardType.Core.Models;

/// <summary>
/// Represents the authentication state of the underlying Bitwarden vault profile.
/// </summary>
public enum VaultStatus
{
    /// <summary>Core is not configured or status has not been queried yet.</summary>
    Unknown,
    /// <summary>No active account session exists in the local CLI profile.</summary>
    SignedOut,
    /// <summary>An account is authenticated locally (may currently be locked or unlocked).</summary>
    SignedIn
}

/// <summary>
/// Domain exception thrown when a Bitwarden vault operation fails or returns invalid data.
/// </summary>
public class VaultException : Exception
{
    public VaultException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Thrown when an item update detects that the remote vault revision has changed concurrently on another device.
/// </summary>
public sealed class ConcurrencyConflictException : VaultException
{
    public ConcurrencyConflictException(string message) : base(message) { }
}

/// <summary>
/// Thrown when downloading, verifying, or activating the Bitwarden CLI core fails.
/// </summary>
public sealed class CoreException : Exception
{
    public CoreException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Thrown when window target verification or simulated keystroke injection must abort safely.
/// </summary>
public sealed class AutoTypeException : Exception
{
    public AutoTypeException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Represents a standard website URI entry in a Bitwarden login item along with its original match mode
/// (e.g., Domain=0, Host=1, StartsWith=2, Exact=3, Regex=4, Never=5, or null for vault default).
/// </summary>
public sealed record VaultUriEntry(string Uri, int? Match = null);

/// <summary>
/// Represents a Bitwarden vault folder used for organizing and filtering login items.
/// </summary>
public sealed record VaultFolder(
    string Id,
    string Name,
    string AccountId = "default",
    string AccountLabel = "");

/// <summary>
/// Represents a user-defined custom field stored on a Bitwarden cipher item.
/// </summary>
public sealed record CustomFieldEntry(string Name, string Value, int Type = 0, int? LinkedId = null);

/// <summary>
/// Lightweight, password-scrubbed login metadata cached in memory while the vault is unlocked
/// to power instant search and desktop rule ranking without holding plaintext passwords in list models.
/// </summary>
public sealed class LoginSummary
{
    public required string Id { get; init; }
    public string AccountId { get; init; } = "default";
    public string AccountLabel { get; init; } = string.Empty;
    public string AccountBadgeColor { get; init; } = "Blue";
    public required string Name { get; init; }
    public string Username { get; init; } = string.Empty;
    public bool HasPassword { get; init; }
    public bool HasTotp { get; init; }
    public bool Favorite { get; init; }
    public string? FolderId { get; init; }
    public string FolderName { get; init; } = string.Empty;
    public string RevisionDate { get; init; } = string.Empty;
    public IReadOnlyList<VaultUriEntry> WebsiteUris { get; init; } = Array.Empty<VaultUriEntry>();
    public IReadOnlyList<Rules.DesktopUriRule> DesktopRules { get; init; } = Array.Empty<Rules.DesktopUriRule>();

    public string CompositeKey => FormatCompositeKey(AccountId, Id);

    public static string FormatCompositeKey(string? accountId, string itemId) =>
        $"{(string.IsNullOrWhiteSpace(accountId) ? "default" : accountId)}:{itemId}";

    public LoginSummary WithAccount(string accountId, string accountLabel, string badgeColor) => new()
    {
        Id = Id,
        AccountId = accountId,
        AccountLabel = accountLabel,
        AccountBadgeColor = badgeColor,
        Name = Name,
        Username = Username,
        HasPassword = HasPassword,
        HasTotp = HasTotp,
        Favorite = Favorite,
        FolderId = FolderId,
        FolderName = FolderName,
        RevisionDate = RevisionDate,
        WebsiteUris = WebsiteUris,
        DesktopRules = DesktopRules
    };

    /// <summary>
    /// Extracts the host name of the first valid website URI (e.g., "github.com") for subtitle display and search.
    /// </summary>
    public string PrimaryWebsiteHost
    {
        get
        {
            foreach (var entry in WebsiteUris)
            {
                if (Uri.TryCreate(entry.Uri, UriKind.Absolute, out var parsed) && !string.IsNullOrEmpty(parsed.Host))
                    return parsed.Host;
            }
            return string.Empty;
        }
    }

    /// <summary>
    /// Computes a single-character monogram used to render the item's avatar badge.
    /// </summary>
    public string Monogram
    {
        get
        {
            var trimmed = Name.Trim();
            if (string.IsNullOrEmpty(trimmed)) return "?";
            foreach (var ch in trimmed)
            {
                if (char.IsLetterOrDigit(ch))
                    return char.ToUpperInvariant(ch).ToString();
            }
            return trimmed[0].ToString().ToUpperInvariant();
        }
    }
}

/// <summary>
/// Full decrypted login item payload retrieved on demand for viewing, editing, or executing Auto-Type.
/// </summary>
public sealed class LoginDetails
{
    public string? Id { get; set; }
    public string AccountId { get; set; } = "default";
    public string Name { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Totp { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public bool Favorite { get; set; }
    public string? FolderId { get; set; }
    public string FolderName { get; set; } = string.Empty;
    public string RevisionDate { get; set; } = string.Empty;
    public List<VaultUriEntry> WebsiteUris { get; set; } = new();
    public List<Rules.DesktopUriRule> DesktopRules { get; set; } = new();
    public List<CustomFieldEntry> CustomFields { get; set; } = new();
}

/// <summary>
/// Abstraction boundary isolating WardType's UI and Auto-Type engine from the underlying vault backend.
/// </summary>
public interface IVault : IDisposable
{
    /// <summary>Indicates whether a valid unlocked session key is currently held in memory.</summary>
    bool Unlocked { get; }

    /// <summary>Immediately clears the in-memory session key.</summary>
    void Lock();

    /// <summary>Exports the active session token solely for wrapping in local Quick Unlock storage.</summary>
    string? ExportSessionKey();

    Task<VaultStatus> StatusAsync(CancellationToken token);
    Task SetServerAsync(string server, CancellationToken token);
    Task SignInAsync(CancellationToken token);

    /// <summary>
    /// Non-interactively authenticates and unlocks the vault using Email + Master Password (+ optional TOTP code)
    /// without spawning any console window.
    /// </summary>
    Task SignInAndUnlockWithPasswordAsync(string email, string masterPassword, string? totpCode, CancellationToken token);

    /// <summary>
    /// Non-interactively authenticates via Bitwarden Personal API Key (BW_CLIENTID / BW_CLIENTSECRET)
    /// and immediately unlocks the vault using the Master Password without spawning any console window.
    /// </summary>
    Task SignInAndUnlockWithApiKeyAsync(string clientId, string clientSecret, string masterPassword, CancellationToken token);

    Task UnlockAsync(string masterPassword, CancellationToken token);
    Task UnlockWithSessionAsync(string sessionKey, CancellationToken token);
    Task LogoutAsync(CancellationToken token);
    Task SyncAsync(CancellationToken token);
    Task<List<VaultFolder>> ListFoldersAsync(CancellationToken token) => Task.FromResult(new List<VaultFolder>());
    Task<List<LoginSummary>> ListAsync(CancellationToken token);
    Task<LoginDetails> GetLoginAsync(string id, CancellationToken token);
    Task<string> GetTotpAsync(string id, CancellationToken token);

    /// <summary>
    /// Creates or updates a login entry. When <paramref name="expectedRevisionDate"/> is provided,
    /// verifies that the remote item has not been modified concurrently on another device before writing.
    /// </summary>
    Task<LoginDetails> SaveAsync(string? id, LoginDetails details, string? expectedRevisionDate, CancellationToken token);

    /// <summary>
    /// Safely merges desktop rule additions and removals onto the latest synced copy of the item
    /// without clobbering concurrent password, website URI, or custom-field edits made on other devices.
    /// </summary>
    Task<LoginDetails> MutateDesktopRulesAsync(
        string id,
        IReadOnlyList<Rules.DesktopUriRule> rulesToAdd,
        IReadOnlyList<string> rawUrisToRemove,
        CancellationToken token);

    Task TrashAsync(string id, CancellationToken token);
}
