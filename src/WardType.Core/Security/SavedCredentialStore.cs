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
            ? (string.IsNullOrWhiteSpace(ClientId) ? I18n.S("API Key 凭据", "API Key Credentials") : ClientId)
            : (string.IsNullOrWhiteSpace(Email) ? I18n.S("账号密码凭据", "Account Credentials") : Email);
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
            throw new ArgumentException(I18n.S("服务器地址不能为空。", "Server URL cannot be empty."), nameof(credentials));
        if (credentials.Mode == AccountLoginMode.ApiKey && string.IsNullOrWhiteSpace(credentials.ClientId))
            throw new ArgumentException(I18n.S("Client ID 不能为空。", "Client ID cannot be empty."), nameof(credentials));
        if (credentials.Mode == AccountLoginMode.Password && string.IsNullOrWhiteSpace(credentials.Email))
            throw new ArgumentException(I18n.S("账号邮箱不能为空。", "Email address cannot be empty."), nameof(credentials));

        byte[] dek = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(credentials);
        byte[] cipher = new byte[plaintext.Length];
        byte[] tag = new byte[16];

        try
        {
            using var aes = new AesGcm(dek, 16);
            aes.Encrypt(nonce, plaintext, cipher, tag);

            byte[] wrappedDek = OsSecretProtection.Protect(dek, DpapiEntropy);
            var envelope = new EncryptedCredentialEnvelope
            {
                WrappedKey = Convert.ToBase64String(wrappedDek),
                Nonce = Convert.ToBase64String(nonce),
                Cipher = Convert.ToBase64String(cipher),
                Tag = Convert.ToBase64String(tag)
            };

            byte[] serialized = JsonSerializer.SerializeToUtf8Bytes(envelope);
            try
            {
                byte[] outerProtected = OsSecretProtection.Protect(serialized, DpapiEntropy);
                OsSecretProtection.WriteRestrictedBytesAtomic(_filePath, outerProtected);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(serialized);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public SavedAccountCredentials? TryLoad()
    {
        if (!File.Exists(_filePath))
            return null;

        byte[]? serialized = null;
        byte[]? dek = null;
        byte[]? plaintext = null;
        try
        {
            byte[] outerProtected = File.ReadAllBytes(_filePath);
            serialized = OsSecretProtection.Unprotect(outerProtected, DpapiEntropy);
            var envelope = JsonSerializer.Deserialize<EncryptedCredentialEnvelope>(serialized);
            if (envelope == null) return null;

            byte[] wrappedDek = Convert.FromBase64String(envelope.WrappedKey);
            byte[] nonce = Convert.FromBase64String(envelope.Nonce);
            byte[] cipher = Convert.FromBase64String(envelope.Cipher);
            byte[] tag = Convert.FromBase64String(envelope.Tag);

            dek = OsSecretProtection.Unprotect(wrappedDek, DpapiEntropy);
            plaintext = new byte[cipher.Length];

            using var aes = new AesGcm(dek, 16);
            aes.Decrypt(nonce, cipher, tag, plaintext);

            return JsonSerializer.Deserialize<SavedAccountCredentials>(plaintext);
        }
        catch
        {
            // Decryption fails if moved to a different machine/OS user or tampered with.
            return null;
        }
        finally
        {
            if (serialized != null) CryptographicOperations.ZeroMemory(serialized);
            if (dek != null) CryptographicOperations.ZeroMemory(dek);
            if (plaintext != null) CryptographicOperations.ZeroMemory(plaintext);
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
