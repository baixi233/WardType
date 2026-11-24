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
    private readonly string _pinFilePath;
    private readonly string _legacyBiometricFilePath;

    public QuickUnlockStore(string dataDirectory)
    {
        _pinFilePath = Path.Combine(dataDirectory, "quick-pin.bin");
        _legacyBiometricFilePath = Path.Combine(dataDirectory, "quick-bio.bin");
    }

    public bool HasPinConfigured => File.Exists(_pinFilePath);

    public void EnrollPin(string pin, string sessionKey)
    {
        if (string.IsNullOrWhiteSpace(pin) || pin.Length < 4)
            throw new ArgumentException(I18n.S("快捷 PIN 长度至少为 4 位。", "Quick PIN must be at least 4 characters."), nameof(pin));
        if (string.IsNullOrWhiteSpace(sessionKey))
            throw new ArgumentException(I18n.S("无效的会话密钥。", "Invalid session key."), nameof(sessionKey));

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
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

        byte[] salt = Convert.FromBase64String(record.Salt);
        byte[] nonce = Convert.FromBase64String(record.Nonce);
        byte[] cipher = Convert.FromBase64String(record.Cipher);
        byte[] tag = Convert.FromBase64String(record.Tag);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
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
            throw new InvalidOperationException(I18n.S($"PIN 不正确（还可重试 {left} 次）。", $"Incorrect PIN ({left} attempt(s) remaining)."));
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

    public void ClearAll()
    {
        ClearPin();
        if (File.Exists(_legacyBiometricFilePath))
        {
            try { File.Delete(_legacyBiometricFilePath); } catch { }
        }
    }

    private static void WriteProtectedJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(value);
        byte[] stored = ProtectOsBytes(raw);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, stored);
        File.Move(tmp, path, overwrite: true);
    }

    private static T? ReadProtectedJson<T>(string path)
    {
        try
        {
            byte[] stored = File.ReadAllBytes(path);
            byte[] raw = UnprotectOsBytes(stored);
            return JsonSerializer.Deserialize<T>(raw);
        }
        catch
        {
            return default;
        }
    }

    private static byte[] ProtectOsBytes(byte[] plain)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProtectedData.Protect(plain, optionalEntropy: "WardType.QuickUnlock.v1"u8.ToArray(), DataProtectionScope.CurrentUser);
        }
        return plain;
    }

    private static byte[] UnprotectOsBytes(byte[] encrypted)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProtectedData.Unprotect(encrypted, optionalEntropy: "WardType.QuickUnlock.v1"u8.ToArray(), DataProtectionScope.CurrentUser);
        }
        return encrypted;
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
