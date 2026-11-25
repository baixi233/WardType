using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WardType.Core.Localization;

namespace WardType.Core.Security;

/// <summary>
/// Manages built-in cross-platform Quick PIN wrapped vault session keys.
/// Session blobs are encrypted locally via PBKDF2-SHA256 (210,000 iterations) + AES-256-GCM
/// (with optional Windows DPAPI outer envelope) and automatically wiped after 3 failed PIN attempts or logout.
/// </summary>
public sealed class QuickUnlockStore
{
    private const int Pbkdf2Iterations = 210_000;
    private const int MaxPinFailures = 3;
    private static readonly byte[] ProtectionEntropy = "WardType.QuickUnlock.v1"u8.ToArray();
    private readonly string _pinFilePath;

    public QuickUnlockStore(string dataDirectory)
    {
        _pinFilePath = Path.Combine(dataDirectory, "quick-pin.bin");
    }

    public bool HasPinConfigured => File.Exists(_pinFilePath);

    public void EnrollPin(string pin, string sessionKey)
    {
        if (string.IsNullOrWhiteSpace(pin) || pin.Length < 4)
            throw new ArgumentException(I18n.S("快捷 PIN 长度至少为 4 位。", "Quick PIN must be at least 4 characters."), nameof(pin));
        foreach (char ch in pin)
        {
            if (!char.IsAsciiLetterOrDigit(ch))
                throw new ArgumentException(
                    I18n.S("快捷 PIN 仅支持英文字母和数字。", "Quick PIN supports ASCII letters and digits only."),
                    nameof(pin));
        }
        if (string.IsNullOrWhiteSpace(sessionKey))
            throw new ArgumentException(I18n.S("无效的会话密钥。", "Invalid session key."), nameof(sessionKey));

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] pinBytes = Encoding.UTF8.GetBytes(pin);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(pinBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        CryptographicOperations.ZeroMemory(pinBytes);
        byte[] plaintext = Encoding.UTF8.GetBytes(sessionKey);
        byte[] cipher = new byte[plaintext.Length];
        byte[] tag = new byte[16];

        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plaintext, cipher, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }

        var record = new PinEnvelope
        {
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
            Cipher = Convert.ToBase64String(cipher),
            Tag = Convert.ToBase64String(tag),
            Failures = 0
        };

        WriteProtectedJson(_pinFilePath, record);
    }

    public string UnlockWithPin(string pin)
    {
        if (!File.Exists(_pinFilePath))
            throw new InvalidOperationException(I18n.S("尚未配置快捷 PIN。", "Quick PIN is not configured."));

        var record = ReadProtectedJson<PinEnvelope>(_pinFilePath)
            ?? throw new InvalidOperationException(I18n.S("快捷 PIN 数据已损坏，请使用主密码重新解锁。", "Quick PIN data is corrupted. Please unlock with your master password."));

        byte[] salt;
        byte[] nonce;
        byte[] cipher;
        byte[] tag;
        try
        {
            salt = Convert.FromBase64String(record.Salt);
            nonce = Convert.FromBase64String(record.Nonce);
            cipher = Convert.FromBase64String(record.Cipher);
            tag = Convert.FromBase64String(record.Tag);
            if (salt.Length == 0 || nonce.Length != 12 || tag.Length != 16)
                throw new FormatException("Invalid PIN envelope parameters.");
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            ClearPin();
            throw new InvalidOperationException(I18n.S("快捷 PIN 数据已损坏，请使用主密码重新解锁。", "Quick PIN data is corrupted. Please unlock with your master password."));
        }

        byte[] pinBytes = Encoding.UTF8.GetBytes(pin);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(pinBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        CryptographicOperations.ZeroMemory(pinBytes);
        byte[] plain = new byte[cipher.Length];

        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);

            if (record.Failures > 0)
            {
                record.Failures = 0;
                WriteProtectedJson(_pinFilePath, record);
            }

            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            record.Failures++;
            if (record.Failures >= MaxPinFailures)
            {
                ClearPin();
                throw new InvalidOperationException(I18n.S("PIN 连续错误已达上限，已清除快捷解锁，请输入主密码。", "Too many failed PIN attempts. Quick PIN has been wiped; please enter your master password."));
            }
            WriteProtectedJson(_pinFilePath, record);
            int left = MaxPinFailures - record.Failures;
            throw new InvalidOperationException(I18n.Format("PIN 不正确（还可重试 {0} 次）。", "Incorrect PIN ({0} attempt(s) remaining).", left));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public void ClearPin()
    {
        if (File.Exists(_pinFilePath))
        {
            try { File.Delete(_pinFilePath); } catch { }
        }
    }

    public void ClearAll() => ClearPin();

    private static void WriteProtectedJson<T>(string path, T value)
    {
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            byte[] stored = OsSecretProtection.Protect(raw, ProtectionEntropy);
            OsSecretProtection.WriteRestrictedBytesAtomic(path, stored);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    private static T? ReadProtectedJson<T>(string path)
    {
        byte[]? raw = null;
        try
        {
            byte[] stored = File.ReadAllBytes(path);
            raw = OsSecretProtection.Unprotect(stored, ProtectionEntropy);
            return JsonSerializer.Deserialize<T>(raw);
        }
        catch
        {
            return default;
        }
        finally
        {
            if (raw != null) CryptographicOperations.ZeroMemory(raw);
        }
    }

    private sealed class PinEnvelope
    {
        public string Salt { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        public string Cipher { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public int Failures { get; set; }
    }
}
