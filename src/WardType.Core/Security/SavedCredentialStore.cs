using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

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
            ? (string.IsNullOrWhiteSpace(ClientId) ? "API Key 凭据" : ClientId)
            : (string.IsNullOrWhiteSpace(Email) ? "账号密码凭据" : Email);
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
        if (string.IsNullOrEmpty(credentials.MasterPassword))
            throw new ArgumentException("主密码不能为空。", nameof(credentials));

        byte[] dek = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(credentials);
        byte[] cipher = new byte[plaintext.Length];
        byte[] tag = new byte[16];

        try
        {
            using var aes = new AesGcm(dek, 16);
            aes.Encrypt(nonce, plaintext, cipher, tag);

            byte[] wrappedDek = ProtectBytes(dek);
            var envelope = new EncryptedCredentialEnvelope
            {
                WrappedKey = Convert.ToBase64String(wrappedDek),
                Nonce = Convert.ToBase64String(nonce),
                Cipher = Convert.ToBase64String(cipher),
                Tag = Convert.ToBase64String(tag)
            };

            byte[] serialized = JsonSerializer.SerializeToUtf8Bytes(envelope);
            byte[] outerProtected = ProtectBytes(serialized);

            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            string tmp = _filePath + ".tmp";
            File.WriteAllBytes(tmp, outerProtected);
            File.Move(tmp, _filePath, overwrite: true);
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

        byte[]? dek = null;
        byte[]? plaintext = null;
        try
        {
            byte[] outerProtected = File.ReadAllBytes(_filePath);
            byte[] serialized = UnprotectBytes(outerProtected);
            var envelope = JsonSerializer.Deserialize<EncryptedCredentialEnvelope>(serialized);
            if (envelope == null) return null;

            byte[] wrappedDek = Convert.FromBase64String(envelope.WrappedKey);
            byte[] nonce = Convert.FromBase64String(envelope.Nonce);
            byte[] cipher = Convert.FromBase64String(envelope.Cipher);
            byte[] tag = Convert.FromBase64String(envelope.Tag);

            dek = UnprotectBytes(wrappedDek);
            plaintext = new byte[cipher.Length];

            using var aes = new AesGcm(dek, 16);
            aes.Decrypt(nonce, cipher, tag, plaintext);

            return JsonSerializer.Deserialize<SavedAccountCredentials>(plaintext);
        }
        catch
        {
            // Decryption fails if moved to a different machine/Windows user or tampered with.
            return null;
        }
        finally
        {
            if (dek != null) CryptographicOperations.ZeroMemory(dek);
            if (plaintext != null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public void Clear()
    {
        if (File.Exists(_filePath))
        {
            try { File.Delete(_filePath); } catch { }
        }
    }

    private static byte[] ProtectBytes(byte[] plain)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProtectedData.Protect(plain, DpapiEntropy, DataProtectionScope.CurrentUser);
        }
        return plain;
    }

    private static byte[] UnprotectBytes(byte[] encrypted)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProtectedData.Unprotect(encrypted, DpapiEntropy, DataProtectionScope.CurrentUser);
        }
        return encrypted;
    }

    private sealed class EncryptedCredentialEnvelope
    {
        public string WrappedKey { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        public string Cipher { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
    }
}
