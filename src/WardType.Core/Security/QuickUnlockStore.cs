using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WardType.Core.Configuration;
using WardType.Core.Localization;

namespace WardType.Core.Security;

/// <summary>
/// Manages built-in cross-platform Quick PIN wrapped vault session keys (supporting both legacy single-session
/// and multi-account session maps unlocked simultaneously with one global PIN).
/// Session blobs are encrypted locally via PBKDF2-SHA256 (210,000 iterations) + AES-256-GCM
/// (with optional Windows DPAPI outer envelope) and automatically wiped after 3 failed PIN attempts or logout.
/// </summary>
public sealed class QuickUnlockStore
{
    private const int Pbkdf2Iterations = 210_000;
    private const int MaxPinFailures = 3;
    private static readonly byte[] ProtectionEntropy = "WardType.QuickUnlock.v1"u8.ToArray();
    private static readonly byte[] MemoryPinEntropy = "WardType.QuickUnlock.MemPin.v1"u8.ToArray();
    private readonly string _pinFilePath;
    private byte[]? _activeSessionPinBlob;

    public QuickUnlockStore(string dataDirectory)
    {
        _pinFilePath = Path.Combine(dataDirectory, "quick-pin.bin");
    }

    public bool HasActiveSessionPin => Volatile.Read(ref _activeSessionPinBlob) != null;

    private void CacheActivePin(string pin)
    {
        WipeMemoryCache();
        if (string.IsNullOrEmpty(pin)) return;
        byte[] raw = Encoding.UTF8.GetBytes(pin);
        try
        {
            _activeSessionPinBlob = OsSecretProtection.Protect(raw, MemoryPinEntropy);
        }
        catch
        {
            _activeSessionPinBlob = null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    /// <summary>
    /// Wipes the in-memory protected PIN cache (called immediately when locking all vaults or exiting).
    /// </summary>
    public void WipeMemoryCache()
    {
        var blob = Interlocked.Exchange(ref _activeSessionPinBlob, null);
        if (blob != null)
            CryptographicOperations.ZeroMemory(blob);
    }

    /// <summary>
    /// When a user has already unlocked via PIN (or enrolled a PIN) during the current unlocked session,
    /// seamlessly merges newly unlocked or rotated vault session keys into <c>quick-pin.bin</c> so the
    /// next Quick PIN unlock covers all vaults without requiring manual re-enrollment.
    /// </summary>
    public bool TryRefreshSessions(
        IReadOnlyDictionary<string, string> freshUnlockedSessions,
        IReadOnlySet<string>? validAccountIds = null)
    {
        var blob = Volatile.Read(ref _activeSessionPinBlob);
        if (blob == null || !HasPinConfigured || freshUnlockedSessions == null || freshUnlockedSessions.Count == 0)
            return false;

        byte[]? rawPin = null;
        try
        {
            rawPin = OsSecretProtection.Unprotect(blob, MemoryPinEntropy);
            string pin = Encoding.UTF8.GetString(rawPin);

            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in UnlockAllWithPin(pin))
            {
                if (!string.IsNullOrWhiteSpace(kv.Value) &&
                    (validAccountIds == null || validAccountIds.Contains(kv.Key)))
                {
                    merged[kv.Key] = kv.Value;
                }
            }

            bool changed = false;
            foreach (var kv in freshUnlockedSessions)
            {
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                string safeId = AccountProfile.SanitizeId(kv.Key);
                if (!merged.TryGetValue(safeId, out var existing) || !string.Equals(existing, kv.Value, StringComparison.Ordinal))
                {
                    merged[safeId] = kv.Value;
                    changed = true;
                }
            }

            if (!changed || merged.Count == 0) return false;
            EnrollPin(pin, merged);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (rawPin != null) CryptographicOperations.ZeroMemory(rawPin);
        }
    }

    /// <summary>
    /// Removes a signed-out account's enrollment. Clears the full PIN if it cannot be safely rewritten.
    /// </summary>
    public bool TryRemoveAccountEnrollment(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return false;

        return TryPruneAccount(accountId) || TryClearPin();
    }

    private bool TryPruneAccount(string accountId)
    {
        var blob = Volatile.Read(ref _activeSessionPinBlob);
        if (blob == null || !HasPinConfigured || string.IsNullOrWhiteSpace(accountId))
            return false;

        byte[]? rawPin = null;
        try
        {
            rawPin = OsSecretProtection.Unprotect(blob, MemoryPinEntropy);
            string pin = Encoding.UTF8.GetString(rawPin);
            string safeId = AccountProfile.SanitizeId(accountId);

            var remaining = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool removed = false;
            foreach (var kv in UnlockAllWithPin(pin))
            {
                if (string.Equals(kv.Key, safeId, StringComparison.OrdinalIgnoreCase))
                {
                    removed = true;
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(kv.Value))
                    remaining[kv.Key] = kv.Value;
            }

            if (!removed) return true;
            if (remaining.Count == 0)
                return TryClearPin();
            else
                EnrollPin(pin, remaining);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (rawPin != null) CryptographicOperations.ZeroMemory(rawPin);
        }
    }

    public bool HasPinConfigured => File.Exists(_pinFilePath);

    /// <summary>
    /// Non-secret metadata reporting how many vaults were enrolled under the current PIN (at least 1 when configured).
    /// </summary>
    public int EnrolledAccountCount
    {
        get
        {
            if (!File.Exists(_pinFilePath)) return 0;
            var record = ReadProtectedJson<PinEnvelope>(_pinFilePath);
            if (record == null) return 0;
            return record.AccountCount > 0 ? record.AccountCount : 1;
        }
    }

    public void EnrollPin(string pin, string sessionKey)
    {
        if (string.IsNullOrWhiteSpace(sessionKey))
            throw new ArgumentException(I18n.S("无效的会话密钥。", "Invalid session key."), nameof(sessionKey));

        EnrollPin(pin, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [AccountProfile.DefaultAccountId] = sessionKey
        });
    }

    public void EnrollPin(string pin, IReadOnlyDictionary<string, string> accountSessions)
    {
        ValidatePin(pin);
        if (accountSessions == null || accountSessions.Count == 0)
            throw new ArgumentException(I18n.S("无效的会话密钥。", "Invalid session key."), nameof(accountSessions));

        var cleanMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in accountSessions)
        {
            if (!string.IsNullOrWhiteSpace(kv.Value))
                cleanMap[AccountProfile.SanitizeId(kv.Key)] = kv.Value;
        }
        if (cleanMap.Count == 0)
            throw new ArgumentException(I18n.S("无效的会话密钥。", "Invalid session key."), nameof(accountSessions));

        var payloadObj = new MultiSessionPayload
        {
            Version = 2,
            Sessions = cleanMap
        };

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] pinBytes = Encoding.UTF8.GetBytes(pin);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(pinBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        CryptographicOperations.ZeroMemory(pinBytes);
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(payloadObj);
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
            Failures = 0,
            AccountCount = cleanMap.Count
        };

        WriteProtectedJson(_pinFilePath, record);
        CacheActivePin(pin);
    }

    public string UnlockWithPin(string pin)
    {
        var sessions = UnlockAllWithPin(pin);
        if (sessions.TryGetValue(AccountProfile.DefaultAccountId, out var primary) && !string.IsNullOrWhiteSpace(primary))
            return primary;
        foreach (var val in sessions.Values)
        {
            if (!string.IsNullOrWhiteSpace(val)) return val;
        }
        throw new InvalidOperationException(I18n.S("快捷 PIN 数据已损坏，请使用主密码重新解锁。", "Quick PIN data is corrupted. Please unlock with your master password."));
    }

    /// <summary>
    /// Decrypts the wrapped session map for all accounts enrolled under this Quick PIN.
    /// Transparently supports legacy v1 single-session envelopes (mapped to <see cref="AccountProfile.DefaultAccountId"/>).
    /// </summary>
    public IReadOnlyDictionary<string, string> UnlockAllWithPin(string pin)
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

            string decoded = Encoding.UTF8.GetString(plain);
            CacheActivePin(pin);
            return ParseDecodedSessions(decoded);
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

    private static IReadOnlyDictionary<string, string> ParseDecodedSessions(string decoded)
    {
        if (decoded.StartsWith("{", StringComparison.Ordinal))
        {
            try
            {
                var multi = JsonSerializer.Deserialize<MultiSessionPayload>(decoded);
                if (multi is { Version: >= 2, Sessions.Count: > 0 })
                {
                    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in multi.Sessions)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Value))
                            result[AccountProfile.SanitizeId(kv.Key)] = kv.Value;
                    }
                    if (result.Count > 0) return result;
                }
            }
            catch
            {
                // Fall back to treating raw string as a legacy v1 session key.
            }
        }

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [AccountProfile.DefaultAccountId] = decoded
        };
    }

    private static void ValidatePin(string pin)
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
    }

    public void ClearPin() => TryClearPin();

    public bool TryClearPin()
    {
        WipeMemoryCache();
        try
        {
            File.Delete(_pinFilePath);
            return true;
        }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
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

    private sealed class MultiSessionPayload
    {
        public int Version { get; set; } = 2;
        public Dictionary<string, string> Sessions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class PinEnvelope
    {
        public string Salt { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        public string Cipher { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public int Failures { get; set; }
        public int AccountCount { get; set; } = 1;
    }
}
