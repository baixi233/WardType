using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WardType.Core.Localization;

namespace WardType.Core.Security;

/// <summary>
/// Supported non-interactive authentication modes for connecting a Bitwarden / Vaultwarden account.
/// </summary>
public enum AccountLoginMode
{
    /// <summary>Personal API Key (client_id + client_secret) + Master Password. Recommended for Official Cloud.</summary>
    ApiKey = 0,
    /// <summary>Email + Master Password (+ optional 6-digit TOTP). Convenient for self-hosted Vaultwarden.</summary>
    Password = 1
}

/// <summary>
/// Decrypted account login credentials held transiently in memory during authentication or unlock.
/// </summary>
public sealed class SavedAccountCredentials
{
    public AccountLoginMode Mode { get; set; } = AccountLoginMode.ApiKey;
    public string Server { get; set; } = "https://vault.bitwarden.com";
    public string Email { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string MasterPassword { get; set; } = string.Empty;

    public string DisplayIdentity =>
        Mode == AccountLoginMode.ApiKey
            ? (string.IsNullOrWhiteSpace(ClientId) ? I18n.Get("common.api_key_credentials") : ClientId)
            : (string.IsNullOrWhiteSpace(Email) ? I18n.Get("common.account_credentials") : Email);
}

/// <summary>
/// Encrypts and persists user login credentials locally in portable 'credentials.bin' using:
/// 1. A random 256-bit per-save AES-256-GCM Data Encryption Key (DEK) with authenticated tag verification;
/// 2. Windows DPAPI (<see cref="DataProtectionScope.CurrentUser"/>) wrapping so the file is cryptographically
///    bound to the current Windows user login on this specific machine and unreadable if copied elsewhere.
/// </summary>
public sealed class SavedCredentialStore
{
    private static readonly byte[] DpapiEntropy = "WardType.SavedCredentials.v1"u8.ToArray();
    private readonly string _filePath;

    public SavedCredentialStore(string dataDirectory)
    {
        _filePath = Path.Combine(dataDirectory, "credentials.bin");
    }

    public bool HasSavedCredentials => File.Exists(_filePath);

    public void Save(SavedAccountCredentials credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (string.IsNullOrWhiteSpace(credentials.Server))
            throw new ArgumentException(I18n.Get("common.server_url_cannot_be_empty"), nameof(credentials));
        if (credentials.Mode == AccountLoginMode.ApiKey && string.IsNullOrWhiteSpace(credentials.ClientId))
            throw new ArgumentException(I18n.Get("common.client_id_cannot_be_empty"), nameof(credentials));
        if (credentials.Mode == AccountLoginMode.Password && string.IsNullOrWhiteSpace(credentials.Email))
            throw new ArgumentException(I18n.Get("common.email_address_cannot_be_empty"), nameof(credentials));

        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(credentials);
        try
        {
            byte[] protectedBytes = OsSecretProtection.Protect(plaintext, DpapiEntropy);
            OsSecretProtection.WriteRestrictedBytesAtomic(_filePath, protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public SavedAccountCredentials? TryLoad()
    {
        if (!File.Exists(_filePath))
            return null;

        byte[]? unprotected = null;
        byte[]? dek = null;
        byte[]? legacyPlaintext = null;
        try
        {
            byte[] stored = File.ReadAllBytes(_filePath);
            unprotected = OsSecretProtection.Unprotect(stored, DpapiEntropy);
            if (((ReadOnlySpan<byte>)unprotected).TrimStart(" \t\r\n"u8).StartsWith("{\"WrappedKey\":"u8))
            {
                var envelope = JsonSerializer.Deserialize<EncryptedCredentialEnvelope>(unprotected);
                if (envelope == null) return null;

                byte[] wrappedDek = Convert.FromBase64String(envelope.WrappedKey);
                byte[] nonce = Convert.FromBase64String(envelope.Nonce);
                byte[] cipher = Convert.FromBase64String(envelope.Cipher);
                byte[] tag = Convert.FromBase64String(envelope.Tag);

                dek = OsSecretProtection.Unprotect(wrappedDek, DpapiEntropy);
                legacyPlaintext = new byte[cipher.Length];

                using var aes = new AesGcm(dek, 16);
                aes.Decrypt(nonce, cipher, tag, legacyPlaintext);
                return JsonSerializer.Deserialize<SavedAccountCredentials>(legacyPlaintext);
            }

            return JsonSerializer.Deserialize<SavedAccountCredentials>(unprotected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or FormatException)
        {
            // Decryption fails if moved to a different machine/OS user, tampered with, or locked.
            return null;
        }
        finally
        {
            if (unprotected != null) CryptographicOperations.ZeroMemory(unprotected);
            if (dek != null) CryptographicOperations.ZeroMemory(dek);
            if (legacyPlaintext != null) CryptographicOperations.ZeroMemory(legacyPlaintext);
        }
    }

    public bool TryClear()
    {
        try
        {
            File.Delete(_filePath + ".tmp");
            File.Delete(_filePath);
            return true;
        }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private sealed class EncryptedCredentialEnvelope
    {
        public string WrappedKey { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        public string Cipher { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
    }
}
