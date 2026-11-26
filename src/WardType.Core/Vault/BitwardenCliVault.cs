using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WardType.Core.CoreManagement;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;

namespace WardType.Core.Vault;

/// <summary>
/// Bitwarden CLI vault adapter with:
/// Bitwarden CLI commands, private Windows IPC for reads and sync, and concurrency checks for desktop rules.
/// </summary>
public sealed class BitwardenCliVault : IVault
{
    private readonly string? _cliPath;
    private readonly string _profileDirectory;
    private readonly ConcurrentDictionary<int, Process> _activeCliProcesses = new();
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly object _pipeState = new();
    private Version? _knownVersion;
    private BitwardenPrivatePipe? _privatePipe;
    private bool _privatePipeEnabled;
    private bool _pipeFailed;
    private long _pipeGeneration;

    private string? _sessionKey;
    private List<VaultFolder>? _cachedFolders;
    private DateTimeOffset _cachedFoldersAt = DateTimeOffset.MinValue;
    private bool _disposed;

    public BitwardenCliVault(string? cliPath, string profileDirectory, bool usePrivatePipe = false)
    {
        _cliPath = cliPath;
        _profileDirectory = profileDirectory;
        _privatePipeEnabled = usePrivatePipe;
    }

    public bool Unlocked => Volatile.Read(ref _sessionKey) != null;

    public static string CliExecutableName =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "bw.exe" : "bw";

    public static string? LocateCli() =>
        FindCliCandidates(Configuration.Preferences.DataDirectory).FirstOrDefault().FilePath;

    public static List<(string FilePath, Version? ExpectedVersion)> FindCliCandidates(string dataDirectory)
    {
        string exeName = CliExecutableName;
        var candidates = new List<(string FilePath, Version? ExpectedVersion)>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        void AddCandidate(string path, Version? version = null)
        {
            if (File.Exists(path) && seen.Add(path))
                candidates.Add((path, version));
        }

        AddCandidate(Path.Combine(dataDirectory, exeName));
        foreach (var core in CoreManager.GetInstalled(Path.Combine(dataDirectory, "core")))
            AddCandidate(core.FilePath, core.Version);
        AddCandidate(Path.Combine(Configuration.Preferences.AppDirectory, exeName));

        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string trimmed = dir.Trim().Trim('"');
                if (Path.IsPathRooted(trimmed))
                    AddCandidate(Path.Combine(trimmed, exeName));
            }
            catch (ArgumentException) { }
        }

        return candidates;
    }

    public string? ExportSessionKey() => Volatile.Read(ref _sessionKey);

    public void Lock()
    {
        lock (_pipeState)
        {
            Volatile.Write(ref _sessionKey, null);
            StopPrivatePipe();
            _pipeFailed = false;
        }
        _cachedFolders = null;
        _cachedFoldersAt = DateTimeOffset.MinValue;
    }

    public async Task<Version> GetVersionAsync(CancellationToken token)
    {
        string raw = await RunCliAsync(new[] { "--version" }, token);
        var version = ParseVersion(raw);
        Volatile.Write(ref _knownVersion, version);
        return version;
    }

    internal Task<string> GetHelpAsync(CancellationToken token) => RunCliAsync(new[] { "--help" }, token);

    private static Version ParseVersion(string text)
    {
        string raw = text.Trim();
        int dash = raw.IndexOf('-');
        if (dash > 0) raw = raw.Substring(0, dash);
        if (!Version.TryParse(raw, out var version))
            throw new CoreException(I18n.S("无法识别 Bitwarden CLI 的版本号。", "Unable to parse Bitwarden CLI version number."));
        return version;
    }

    public void SetPrivatePipeEnabled(bool enabled)
    {
        lock (_pipeState)
        {
            if (_privatePipeEnabled == enabled) return;
            _privatePipeEnabled = enabled;
            _pipeFailed = false;
            StopPrivatePipe();
        }
    }

    private void SetSessionKey(string key, CancellationToken token)
    {
        lock (_pipeState)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopPrivatePipe();
            _pipeFailed = false;
            Volatile.Write(ref _sessionKey, key);
        }
    }

    // Called while _pipeState is held. A launch that hasn't published its job checks this generation.
    private void StopPrivatePipe()
    {
        _pipeGeneration++;
        _privatePipe?.Dispose();
        _privatePipe = null;
    }

    private async Task<(bool Success, JsonNode? Data)> TryPrivateRequestAsync(
        HttpMethod method, string path, string key, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return (false, null);

        await _commandGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            BitwardenPrivatePipe? pipe;
            long generation;
            lock (_pipeState)
            {
                if (_disposed || !_privatePipeEnabled || _pipeFailed || !ReferenceEquals(_sessionKey, key))
                    return (false, null);
                generation = _pipeGeneration;
                pipe = _privatePipe;
            }

            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(10));
            bool syncRequest = method == HttpMethod.Post && path == "/sync";
            bool sendingRequest = false;
            try
            {
                if (pipe == null)
                {
                    var version = Volatile.Read(ref _knownVersion) ?? ParseVersion(
                        await RunCliCoreAsync(new[] { "--version" }, budget.Token).ConfigureAwait(false));
                    Volatile.Write(ref _knownVersion, version);
                    if (version < CoreManager.MinimumSupportedVersion)
                    {
                        lock (_pipeState)
                            if (_pipeGeneration == generation) _pipeFailed = true;
                        return (false, null);
                    }

                    var startInfo = CreateCliStartInfo(Array.Empty<string>());
                    startInfo.Environment["BW_SESSION"] = key;
                    startInfo.Environment["BW_NOINTERACTION"] = "true";
                    // Keep the environment out of diagnostics and discard our extra reference after launch.
                    try
                    {
                        pipe = await BitwardenPrivatePipe.StartAsync(startInfo.FileName, startInfo.Environment, budget.Token)
                            .ConfigureAwait(false);
                    }
                    finally { startInfo.Environment.Remove("BW_SESSION"); }

                    lock (_pipeState)
                    {
                        if (_pipeGeneration != generation || budget.IsCancellationRequested)
                        {
                            pipe.Dispose();
                            token.ThrowIfCancellationRequested();
                            return (false, null);
                        }
                        _privatePipe = pipe;
                    }

                    var status = await pipe.SendAsync(HttpMethod.Get, "/status", budget.Token).ConfigureAwait(false);
                    if (!status.Success || status.Data is not JsonObject value || GetString(value, "status") != "unlocked")
                        throw new IOException("The private Bitwarden worker could not open the active session.");
                }

                sendingRequest = true;
                budget.CancelAfter(TimeSpan.FromSeconds(syncRequest ? 30 : 5));
                var result = await pipe.SendAsync(method, path, budget.Token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return result;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or Win32Exception or
                JsonException or InvalidOperationException or UnauthorizedAccessException or
                OperationCanceledException or CoreException or VaultException)
            {
                lock (_pipeState)
                {
                    if (_pipeGeneration == generation)
                    {
                        StopPrivatePipe();
                        bool syncTimedOut = syncRequest && sendingRequest &&
                            ex is OperationCanceledException && budget.IsCancellationRequested;
                        _pipeFailed = !token.IsCancellationRequested && !syncTimedOut;
                    }
                }
                token.ThrowIfCancellationRequested();
                return (false, null);
            }
        }
        finally { _commandGate.Release(); }
    }

    public async Task<VaultStatus> StatusAsync(CancellationToken token)
    {
        var obj = ParseObject(await RunCliAsync(new[] { "status" }, token));
        string status = GetString(obj, "status");
        return status switch
        {
            "unauthenticated" => VaultStatus.SignedOut,
            "locked" or "unlocked" => VaultStatus.SignedIn,
            _ => throw new VaultException(I18n.S("无法识别保管库的登录状态。", "Unable to determine vault authentication status."))
        };
    }

    public Task SetServerAsync(string server, CancellationToken token)
    {
        if (string.Equals(server, "https://vault.bitwarden.com", StringComparison.OrdinalIgnoreCase))
        {
            return RunCliAsync(new[]
            {
                "config", "server",
                "--web-vault", server,
                "--api", "https://api.bitwarden.com",
                "--identity", "https://identity.bitwarden.com"
            }, token);
        }

        return RunCliAsync(new[] { "config", "server", server }, token);
    }

    public async Task SignInAsync(CancellationToken token)
    {
        EnsureCliAvailable();
        Directory.CreateDirectory(_profileDirectory);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string cmdArgs = $"/c \"\"{EscapeCmd(_cliPath!)}\" login & echo. & echo 登录流程已结束，按任意键返回 WardType... & pause >nul\"";
            var psi = new ProcessStartInfo("cmd.exe", cmdArgs)
            {
                UseShellExecute = false,
                CreateNoWindow = false
            };
            ScrubAndConfigureEnv(psi, _profileDirectory);

            using var proc = Process.Start(psi)
                ?? throw new VaultException("无法打开 Bitwarden CLI 登录终端。");
            await proc.WaitForExitAsync(token);

            // Lock immediately after CLI login so WardType manages session lifecycle explicitly.
            try
            {
                await RunCliAsync(new[] { "lock", "--quiet" }, token);
            }
            catch { }
            return;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            string escapedDir = _profileDirectory.Replace("'", "'\\''");
            string escapedCli = _cliPath!.Replace("'", "'\\''");
            string shellCmd = $"BITWARDENCLI_APPDATA_DIR='{escapedDir}' '{escapedCli}' login; echo ''; echo 'Done. You may close this terminal and return to WardType.'";
            string appleScriptCmd = shellCmd.Replace("\\", "\\\\").Replace("\"", "\\\"");

            var psi = new ProcessStartInfo("/usr/bin/osascript")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add($"tell application \"Terminal\" to do script \"{appleScriptCmd}\"");
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add("tell application \"Terminal\" to activate");

            using var proc = Process.Start(psi)
                ?? throw new VaultException(I18n.S("无法打开 macOS 终端应用。", "Unable to launch macOS Terminal."));
            await proc.WaitForExitAsync(token);
            return;
        }

        throw new VaultException(I18n.Format(
            "请在终端设置 BITWARDENCLI_APPDATA_DIR=\"{0}\" 后运行 bw login，或使用界面表单登录。",
            "Run 'BITWARDENCLI_APPDATA_DIR=\"{0}\" bw login' in a terminal, or use the in-app login form.",
            _profileDirectory));
    }

    public async Task SignInAndUnlockWithPasswordAsync(
        string email,
        string masterPassword,
        string? totpCode,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(email))
            throw new VaultException(I18n.S("请输入 Bitwarden 账号邮箱。", "Please enter your Bitwarden account email."));
        if (string.IsNullOrEmpty(masterPassword))
            throw new VaultException(I18n.S("请输入 Bitwarden 主密码。", "Please enter your Bitwarden master password."));

        Lock();
        if (await StatusAsync(token) == VaultStatus.SignedIn)
        {
            await RunCliAsync(new[] { "logout" }, token);
        }

        var loginArgs = new List<string>
        {
            "login",
            email.Trim(),
            "--passwordenv",
            "WARDTYPE_LOGIN_PASSWORD",
            "--raw"
        };

        if (!string.IsNullOrWhiteSpace(totpCode))
        {
            loginArgs.Add("--method");
            loginArgs.Add("0");
            loginArgs.Add("--code");
            loginArgs.Add(totpCode!.Trim());
        }

        string rawSession = (await RunCliAsync(
            loginArgs.ToArray(),
            token,
            extraEnv: new Dictionary<string, string>
            {
                ["WARDTYPE_LOGIN_PASSWORD"] = masterPassword
            })).Trim();

        if (!string.IsNullOrEmpty(rawSession) && rawSession.IndexOfAny(new[] { ' ', '\r', '\n', '\t' }) < 0)
        {
            // Verify that the session key returned by 'bw login --raw' is accepted by subsequent CLI invocations
            // (so Quick PIN session wrapping is guaranteed to work after lock/restart); otherwise run 'bw unlock --raw'.
            if (await IsSessionAcceptedByCliAsync(rawSession, token))
            {
                SetSessionKey(rawSession, token);
                return;
            }
        }

        await UnlockAsync(masterPassword, token);
    }

    public async Task SignInAndUnlockWithApiKeyAsync(
        string clientId,
        string clientSecret,
        string masterPassword,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            throw new VaultException(I18n.S("请填写完整的 Client ID 与 Client Secret。", "Please enter both Client ID and Client Secret."));
        if (string.IsNullOrEmpty(masterPassword))
            throw new VaultException(I18n.S("请输入 Bitwarden 主密码。", "Please enter your Bitwarden master password."));

        Lock();
        if (await StatusAsync(token) == VaultStatus.SignedIn)
        {
            await RunCliAsync(new[] { "logout" }, token);
        }

        await RunCliAsync(
            new[] { "login", "--apikey" },
            token,
            extraEnv: new Dictionary<string, string>
            {
                ["BW_CLIENTID"] = clientId.Trim(),
                ["BW_CLIENTSECRET"] = clientSecret.Trim()
            });

        await UnlockAsync(masterPassword, token);
    }

    public async Task UnlockAsync(string masterPassword, CancellationToken token)
    {
        if (string.IsNullOrEmpty(masterPassword))
            throw new VaultException(I18n.S("请输入 Bitwarden 主密码。", "Please enter your Bitwarden master password."));

        string key = (await RunCliAsync(
            new[] { "unlock", "--passwordenv", "WARDTYPE_UNLOCK_PASSWORD", "--raw" },
            token,
            passwordEnvValue: masterPassword)).Trim();

        ValidateSessionFormat(key);
        SetSessionKey(key, token);
    }

    public async Task UnlockWithSessionAsync(string sessionKey, CancellationToken token)
    {
        ValidateSessionFormat(sessionKey);

        // Verify the session is still accepted by Bitwarden CLI (e.g., user hasn't logged out or rotated session).
        var statusObj = ParseObject(await RunCliAsync(new[] { "status" }, token, sessionKey: sessionKey));
        string status = GetString(statusObj, "status");
        if (string.Equals(status, "unauthenticated", StringComparison.OrdinalIgnoreCase))
            throw new VaultException(I18n.S("账号登录已退出，请重新连接账号。", "Account is signed out. Please connect your account again."));

        if (!string.Equals(status, "unlocked", StringComparison.OrdinalIgnoreCase))
        {
            // Fallback check for Bitwarden CLI versions where 'bw status' falsely reports 'locked'
            // despite a valid BW_SESSION: verify directly via 'bw unlock --check'.
            bool verified = await CheckUnlockWithCliAsync(sessionKey, token);
            if (!verified)
                throw new VaultException(I18n.S("快捷解锁会话已失效，请使用主密码重新解锁。", "Quick unlock session expired. Please unlock with your master password."));
        }

        SetSessionKey(sessionKey, token);
    }

    private async Task<bool> IsSessionAcceptedByCliAsync(string sessionKey, CancellationToken token)
    {
        try
        {
            var statusObj = ParseObject(await RunCliAsync(new[] { "status" }, token, sessionKey: sessionKey));
            if (string.Equals(GetString(statusObj, "status"), "unlocked", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        catch
        {
            // Fall through to unlock --check
        }
        return await CheckUnlockWithCliAsync(sessionKey, token);
    }

    private async Task<bool> CheckUnlockWithCliAsync(string sessionKey, CancellationToken token)
    {
        try
        {
            await RunCliAsync(new[] { "unlock", "--check" }, token, sessionKey: sessionKey);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task LogoutAsync(CancellationToken token)
    {
        Lock();
        await RunCliAsync(new[] { "logout" }, token);
    }

    public async Task SyncAsync(CancellationToken token)
    {
        string key = RequireSession();
        _cachedFolders = null;
        _cachedFoldersAt = DateTimeOffset.MinValue;
        if ((await TryPrivateRequestAsync(HttpMethod.Post, "/sync", key, token)).Success)
            return;
        await RunCliAsync(new[] { "sync" }, token, sessionKey: key);
    }

    public async Task<List<VaultFolder>> ListFoldersAsync(CancellationToken token)
    {
        string key = RequireSession();
        var foldersArray = (await TryPrivateRequestAsync(HttpMethod.Get, "/list/object/folders", key, token)).Data as JsonArray;
        foldersArray ??= JsonNode.Parse(await RunCliAsync(new[] { "list", "folders" }, token, sessionKey: key)) as JsonArray;

        var folders = new List<VaultFolder>();
        if (foldersArray != null)
        {
            foreach (var node in foldersArray)
            {
                if (node is not JsonObject f) continue;
                string id = GetString(f, "id");
                string name = GetString(f, "name");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                    folders.Add(new VaultFolder(id, name));
            }
        }
        _cachedFolders = folders;
        _cachedFoldersAt = DateTimeOffset.UtcNow;
        return folders;
    }

    public async Task<List<LoginSummary>> ListAsync(CancellationToken token)
    {
        string key = RequireSession();
        var folderMap = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var folders = _cachedFolders != null && (DateTimeOffset.UtcNow - _cachedFoldersAt) < TimeSpan.FromSeconds(5)
                ? _cachedFolders
                : await ListFoldersAsync(token);
            foreach (var f in folders)
                folderMap[f.Id] = f.Name;
        }
        catch
        {
            // Non-fatal if folders fail to enumerate
        }

        var itemsArray = (await TryPrivateRequestAsync(HttpMethod.Get, "/list/object/items", key, token)).Data as JsonArray;
        itemsArray ??= JsonNode.Parse(await RunCliAsync(new[] { "list", "items" }, token, sessionKey: key)) as JsonArray
            ?? throw new VaultException("无法解析保管库条目列表。");

        var list = new List<LoginSummary>(itemsArray.Count);
        foreach (var node in itemsArray)
        {
            if (node is not JsonObject item) continue;
            if (GetInt(item, "type") != 1) continue;
            if (!string.IsNullOrEmpty(GetString(item, "deletedDate"))) continue;

            string id = GetString(item, "id");
            if (string.IsNullOrEmpty(id)) continue;
            if (item["login"] is not JsonObject login) continue;

            string rawFolderId = GetString(item, "folderId");
            string? folderId = string.IsNullOrEmpty(rawFolderId) ? null : rawFolderId;
            string folderName = folderId != null && folderMap.TryGetValue(folderId, out var fn) ? fn : string.Empty;

            var (websites, rules) = ExtractUris(login["uris"] as JsonArray);
            list.Add(new LoginSummary
            {
                Id = id,
                Name = GetString(item, "name"),
                Username = GetString(login, "username"),
                HasPassword = !string.IsNullOrEmpty(GetString(login, "password")),
                HasTotp = !string.IsNullOrEmpty(GetString(login, "totp")),
                Favorite = GetBool(item, "favorite"),
                FolderId = folderId,
                FolderName = folderName,
                RevisionDate = GetString(item, "revisionDate"),
                WebsiteUris = websites,
                DesktopRules = rules
            });
        }

        return list
            .OrderByDescending(x => x.Favorite)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<LoginDetails> GetLoginAsync(string id, CancellationToken token)
    {
        string key = RequireSession();
        var item = await FetchItemObjectAsync(id, key, token);
        return MapItemToLoginDetails(item);
    }

    public async Task<string> GetTotpAsync(string id, CancellationToken token)
    {
        string key = RequireSession();
        var fast = await TryPrivateRequestAsync(HttpMethod.Get, $"/object/totp/{Uri.EscapeDataString(id)}", key, token);
        if (fast.Data is JsonValue value && value.TryGetValue<string>(out var result) && !string.IsNullOrWhiteSpace(result))
            return result.Trim();
        string code = (await RunCliAsync(new[] { "get", "totp", id }, token, sessionKey: key)).Trim();
        if (string.IsNullOrEmpty(code))
            throw new VaultException(I18n.S("这个条目没有可用的动态验证码 (TOTP)。", "This item does not have a valid TOTP verification code."));
        return code;
    }

    public async Task<LoginDetails> SaveAsync(
        string? id,
        LoginDetails details,
        string? expectedRevisionDate,
        CancellationToken token)
    {
        string key = RequireSession();
        JsonObject item;

        if (string.IsNullOrEmpty(id))
        {
            item = ParseObject(await RunCliAsync(new[] { "get", "template", "item" }, token, sessionKey: key));
            item["type"] = 1;
            item["login"] = ParseObject(await RunCliAsync(new[] { "get", "template", "item.login" }, token, sessionKey: key));
        }
        else
        {
            // Pull latest server state when possible to detect dual-device concurrent edits!
            await TrySyncBestEffortAsync(key, token);
            item = await FetchItemObjectAsync(id!, key, token);

            if (!string.IsNullOrEmpty(expectedRevisionDate))
            {
                string latestRevision = GetString(item, "revisionDate");
                if (!string.IsNullOrEmpty(latestRevision) &&
                    !string.Equals(latestRevision, expectedRevisionDate, StringComparison.Ordinal))
                {
                    throw new ConcurrencyConflictException(I18n.S(
                        "检测到其他设备刚刚修改了该条目（版本冲突）。为避免覆盖远端密码或字段，已停止保存；请刷新查看最新内容后重试。",
                        "Concurrent edit conflict detected: another device modified this item. Save aborted to prevent overwriting remote changes; please refresh and try again."));
                }
            }
        }

        if (!string.IsNullOrEmpty(GetString(item, "deletedDate")) || item["login"] is not JsonObject login)
            throw new VaultException(I18n.S("无法编辑这个登录条目（可能已被移入回收站）。", "Cannot edit this login item (it may have been moved to trash)."));

        item["name"] = details.Name.Trim();
        item["favorite"] = details.Favorite;
        item["folderId"] = string.IsNullOrWhiteSpace(details.FolderId) ? null : details.FolderId;
        item["notes"] = string.IsNullOrEmpty(details.Notes) ? null : details.Notes;

        login["username"] = string.IsNullOrEmpty(details.Username) ? null : details.Username;
        login["password"] = string.IsNullOrEmpty(details.Password) ? null : details.Password;
        login["totp"] = string.IsNullOrWhiteSpace(details.Totp) ? null : details.Totp.Trim();
        login["uris"] = BuildUrisJsonArray(details.WebsiteUris, details.DesktopRules);

        if (details.CustomFields.Count > 0 || item["fields"] is JsonArray)
        {
            var fieldsArray = new JsonArray();
            foreach (var f in details.CustomFields)
            {
                var fieldObj = new JsonObject
                {
                    ["name"] = f.Name,
                    ["value"] = f.Value,
                    ["type"] = f.Type
                };
                if (f.LinkedId.HasValue)
                    fieldObj["linkedId"] = f.LinkedId.Value;
                fieldsArray.Add(fieldObj);
            }
            item["fields"] = fieldsArray;
        }

        var saved = await PersistItemObjectAsync(id, item, key, token);
        return MapItemToLoginDetails(saved);
    }

    /// <summary>
    /// Dual-device safe desktop rule mutation:
    /// Syncs with server first, reads the latest item JSON (preserving any password/URI/custom-field edits
    /// made concurrently on another device), merges desktop rule additions/removals, and writes back.
    /// </summary>
    public async Task<LoginDetails> MutateDesktopRulesAsync(
        string id,
        IReadOnlyList<DesktopUriRule> rulesToAdd,
        IReadOnlyList<string> rawUrisToRemove,
        CancellationToken token)
    {
        string key = RequireSession();
        await TrySyncBestEffortAsync(key, token);

        var latestItem = await FetchItemObjectAsync(id, key, token);
        if (!string.IsNullOrEmpty(GetString(latestItem, "deletedDate")) || latestItem["login"] is not JsonObject login)
            throw new VaultException("无法修改规则：该条目不存在或已在回收站中。");

        var (websites, existingRules) = ExtractUris(login["uris"] as JsonArray);
        var removeSet = new HashSet<string>(rawUrisToRemove, StringComparer.Ordinal);

        var mergedRules = existingRules
            .Where(r => !removeSet.Contains(r.CanonicalUri) && !removeSet.Contains(r.RawUri))
            .ToList();

        foreach (var add in rulesToAdd)
        {
            string canonical = add.CanonicalUri;
            if (!mergedRules.Any(r => string.Equals(r.CanonicalUri, canonical, StringComparison.Ordinal)))
            {
                mergedRules.Add(add with { RawUri = canonical });
            }
        }

        login["uris"] = BuildUrisJsonArray(websites, mergedRules);
        var saved = await PersistItemObjectAsync(id, latestItem, key, token);
        return MapItemToLoginDetails(saved);
    }

    public async Task TrashAsync(string id, CancellationToken token)
    {
        string key = RequireSession();
        await RunCliAsync(new[] { "delete", "item", id }, token, sessionKey: key);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Lock();
        KillAllActiveCliProcesses();
    }

    private async Task<JsonObject> FetchItemObjectAsync(string id, string key, CancellationToken token)
    {
        var fast = await TryPrivateRequestAsync(HttpMethod.Get, $"/object/item/{Uri.EscapeDataString(id)}", key, token);
        if (fast.Data is JsonObject item && item["login"] is JsonObject)
            return item;
        string raw = await RunCliAsync(new[] { "get", "item", id }, token, sessionKey: key);
        return ParseObject(raw);
    }

    private async Task<JsonObject> PersistItemObjectAsync(string? id, JsonObject item, string key, CancellationToken token)
    {
        // Bitwarden accepts base64-encoded UTF-8 JSON on stdin.
        byte[] utf8 = Encoding.UTF8.GetBytes(item.ToJsonString());
        string encoded;
        try
        {
            encoded = Convert.ToBase64String(utf8);
        }
        finally
        {
            Array.Clear(utf8, 0, utf8.Length);
        }

        string[] args = string.IsNullOrEmpty(id)
            ? new[] { "create", "item" }
            : new[] { "edit", "item", id! };

        try
        {
            string response = await RunCliAsync(args, token, sessionKey: key, standardInput: encoded);
            return ParseObject(response);
        }
        catch (VaultException ex) when (
            ex.Message.Contains("out of date", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("revision", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase))
        {
            throw new ConcurrencyConflictException("远端保管库版本已更新（检测到并发冲突），请先同步后再重试。");
        }
    }

    private async Task TrySyncBestEffortAsync(string key, CancellationToken token)
    {
        try
        {
            using var shortCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            shortCts.CancelAfter(TimeSpan.FromSeconds(10));
            if ((await TryPrivateRequestAsync(HttpMethod.Post, "/sync", key, shortCts.Token)).Success)
                return;
            await RunCliAsync(new[] { "sync" }, shortCts.Token, sessionKey: key);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // Offline or slow network: allow proceeding against local cache unless server rejects revisionDate.
        }
        catch (VaultException)
        {
            // Offline mode fallback; server conflict check on write will still guard if online.
        }
    }

    private static (List<VaultUriEntry> Websites, List<DesktopUriRule> Rules) ExtractUris(JsonArray? urisArray)
    {
        var websites = new List<VaultUriEntry>();
        var rules = new List<DesktopUriRule>();

        if (urisArray == null)
            return (websites, rules);

        foreach (var node in urisArray)
        {
            if (node is not JsonObject u) continue;
            string uriStr = GetString(u, "uri");
            if (string.IsNullOrWhiteSpace(uriStr)) continue;

            int? matchVal = u["match"] is JsonValue mv && mv.TryGetValue<int>(out int m) ? m : null;

            if (DesktopUriRule.IsWardTypeUri(uriStr))
            {
                if (DesktopUriRule.TryParse(uriStr, out var parsed) && parsed != null)
                {
                    rules.Add(parsed);
                }
                else
                {
                    // Keep unrecognized/future-platform wardtype:// URIs intact inside Websites list so we never drop user data!
                    websites.Add(new VaultUriEntry(uriStr, matchVal ?? DesktopUriRule.BitwardenNeverMatchType));
                }
            }
            else
            {
                websites.Add(new VaultUriEntry(uriStr, matchVal));
            }
        }

        return (websites, rules);
    }

    private static JsonArray BuildUrisJsonArray(
        IEnumerable<VaultUriEntry> websites,
        IEnumerable<DesktopUriRule> desktopRules)
    {
        var arr = new JsonArray();

        foreach (var web in websites)
        {
            if (string.IsNullOrWhiteSpace(web.Uri)) continue;
            var obj = new JsonObject
            {
                ["uri"] = web.Uri.Trim(),
                ["match"] = web.Match.HasValue ? JsonValue.Create(web.Match.Value) : null
            };
            arr.Add(obj);
        }

        foreach (var rule in desktopRules)
        {
            // Per specification: generated desktop URIs are always saved with Bitwarden 'Never match' (5).
            arr.Add(new JsonObject
            {
                ["uri"] = rule.CanonicalUri,
                ["match"] = DesktopUriRule.BitwardenNeverMatchType
            });
        }

        return arr;
    }

    private static LoginDetails MapItemToLoginDetails(JsonObject item)
    {
        var login = item["login"] as JsonObject
            ?? throw new VaultException(I18n.S("这个条目不是登录类型记录。", "This item is not a login record."));

        var (websites, rules) = ExtractUris(login["uris"] as JsonArray);
        var fields = new List<CustomFieldEntry>();
        if (item["fields"] is JsonArray fieldsArr)
        {
            foreach (var fNode in fieldsArr)
            {
                if (fNode is not JsonObject fObj) continue;
                int? linkedId = fObj["linkedId"] is JsonValue lv && lv.TryGetValue<int>(out int lid) ? lid : null;
                fields.Add(new CustomFieldEntry(
                    GetString(fObj, "name"),
                    GetString(fObj, "value"),
                    GetInt(fObj, "type"),
                    linkedId));
            }
        }

        string rawFolder = GetString(item, "folderId");
        return new LoginDetails
        {
            Id = GetString(item, "id"),
            Name = GetString(item, "name"),
            Username = GetString(login, "username"),
            Password = GetString(login, "password"),
            Totp = GetString(login, "totp"),
            Notes = GetString(item, "notes"),
            Favorite = GetBool(item, "favorite"),
            FolderId = string.IsNullOrEmpty(rawFolder) ? null : rawFolder,
            RevisionDate = GetString(item, "revisionDate"),
            WebsiteUris = websites,
            DesktopRules = rules,
            CustomFields = fields
        };
    }

    private void KillAllActiveCliProcesses()
    {
        foreach (var kv in _activeCliProcesses)
        {
            if (_activeCliProcesses.TryRemove(kv.Key, out var proc))
            {
                TerminateProcessTree(proc, disposeProcess: false);
            }
        }
    }

    private static void TerminateProcessTree(Process proc, bool disposeProcess = true)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(1500);
            }
        }
        catch { }
        finally
        {
            if (disposeProcess)
            {
                try { proc.Dispose(); } catch { }
            }
        }
    }

    private async Task<string> RunCliAsync(
        string[] args, CancellationToken token, string? sessionKey = null, string? passwordEnvValue = null,
        string? standardInput = null, IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        await _commandGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (sessionKey != null && args[0] is ("sync" or "list" or "get" or "create" or "edit" or "delete") &&
                !ReferenceEquals(Volatile.Read(ref _sessionKey), sessionKey))
                throw new VaultException(I18n.S("保管库已锁定，请先解锁。", "Vault is locked. Please unlock first."));
            if (args[0] is "login" or "logout" or "unlock" or "lock" or "config" or "sync" or "create" or "edit" or "delete")
            {
                lock (_pipeState) StopPrivatePipe();
            }
            return await RunCliCoreAsync(args, token, sessionKey, passwordEnvValue, standardInput, extraEnv)
                .ConfigureAwait(false);
        }
        finally { _commandGate.Release(); }
    }

    private async Task<string> RunCliCoreAsync(
        string[] args,
        CancellationToken token,
        string? sessionKey = null,
        string? passwordEnvValue = null,
        string? standardInput = null,
        IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        token.ThrowIfCancellationRequested();
        EnsureCliAvailable();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(75));

        var psi = CreateCliStartInfo(args.Concat(new[] { "--nointeraction" }).ToArray());
        if (sessionKey != null) psi.Environment["BW_SESSION"] = sessionKey;
        if (passwordEnvValue != null) psi.Environment["WARDTYPE_UNLOCK_PASSWORD"] = passwordEnvValue;
        if (extraEnv != null)
        {
            foreach (var kv in extraEnv)
                psi.Environment[kv.Key] = kv.Value;
        }

        using var process = Process.Start(psi)
            ?? throw new VaultException("无法启动 Bitwarden CLI 进程。");
        WindowsChildProcessJob.Attach(process);
        int pid = 0;
        try { pid = process.Id; } catch { }
        if (pid > 0) _activeCliProcesses[pid] = process;

        using var reg = deadline.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        });

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            if (_disposed)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new OperationCanceledException();
            }

            if (standardInput != null)
                await process.StandardInput.WriteAsync(standardInput);
            process.StandardInput.Close();

            await Task.WhenAll(stdoutTask, stderrTask);
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new VaultException("Bitwarden CLI 响应超时，请检查网络连接。");
        }
        catch (IOException)
        {
            deadline.Token.ThrowIfCancellationRequested();
            throw new VaultException("Bitwarden CLI 提前关闭了输入通道。");
        }
        finally
        {
            if (pid > 0) _activeCliProcesses.TryRemove(pid, out _);
        }

        string stdout = stdoutTask.Result;
        string stderr = stderrTask.Result;

        if (process.ExitCode != 0)
        {
            string combined = $"{stderr} {stdout}".Trim();
            if (args[0] == "login")
            {
                if (combined.Contains("device", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("verification", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("captcha", StringComparison.OrdinalIgnoreCase))
                {
                    throw new VaultException(I18n.S(
                        "官方云触发了新设备邮件或验证码拦截。请改选上方「API Key + 主密码」方式登录（网页端 Settings → Security → Keys 查看 API Key，可免新设备验证直接连接）。",
                        "Bitwarden Cloud triggered new-device verification or CAPTCHA. Please switch to 'API Key + Master Password' mode above (Web Vault -> Settings -> Security -> Keys) to connect directly."));
                }

                if (combined.Contains("two-step", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("Two-step", StringComparison.Ordinal) ||
                    combined.Contains("code is required", StringComparison.OrdinalIgnoreCase))
                {
                    throw new VaultException(I18n.S(
                        "该账号开启了两步验证 (2FA)，请填入当前 6 位动态验证码，或改用「API Key + 主密码」方式登录。",
                        "This account requires Two-Step Login (2FA). Please enter your 6-digit TOTP code or use 'API Key + Master Password' mode."));
                }

                if (combined.Contains("Username or password", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("client_id", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("client_secret", StringComparison.OrdinalIgnoreCase))
                {
                    throw new VaultException(I18n.S(
                        "账号凭据验证未通过，请核对服务器地址、API Key / 邮箱与主密码是否正确。",
                        "Authentication failed. Please check your Server URL, API Key / Email, and Master Password."));
                }
            }

            if (args[0] == "unlock")
                throw new VaultException(I18n.S("主密码不正确，或账号登录已过期。", "Incorrect master password, or account session has expired."));

            if (combined.Contains("out of date", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("revision", StringComparison.OrdinalIgnoreCase))
            {
                throw new ConcurrencyConflictException(I18n.S("检测到版本冲突：远端条目已被其他设备更新，请先同步后再重试。", "Version conflict detected: remote item was updated by another device. Please sync and try again."));
            }

            string detail = string.IsNullOrWhiteSpace(stderr)
                ? I18n.S("请检查登录状态或网络连接。", "Please check your login status or network connection.")
                : stderr.Trim();
            throw new VaultException(I18n.Format(
                "Bitwarden CLI 操作失败（{0}）：{1}",
                "Bitwarden CLI command failed ({0}): {1}",
                args[0],
                detail));
        }

        return stdout;
    }

    private ProcessStartInfo CreateCliStartInfo(string[] args)
    {
        EnsureCliAvailable();
        Directory.CreateDirectory(_profileDirectory);

        var psi = new ProcessStartInfo(_cliPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        ScrubAndConfigureEnv(psi, _profileDirectory);
        return psi;
    }

    private static void ScrubAndConfigureEnv(ProcessStartInfo psi, string profileDir)
    {
        psi.Environment["BITWARDENCLI_APPDATA_DIR"] = profileDir;
        psi.Environment.Remove("BW_SESSION");
        psi.Environment.Remove("BW_CLIENTID");
        psi.Environment.Remove("BW_CLIENTSECRET");
        psi.Environment.Remove("BITWARDENCLI_DEBUG");
        psi.Environment.Remove("WARDTYPE_UNLOCK_PASSWORD");
        psi.Environment.Remove("WARDTYPE_LOGIN_PASSWORD");
    }

    private void EnsureCliAvailable()
    {
        if (string.IsNullOrWhiteSpace(_cliPath) || !File.Exists(_cliPath))
            throw new VaultException(I18n.S("尚未配置可用的 Bitwarden CLI，请前往「核心管理」下载或选择本地核心。", "Bitwarden CLI is not configured. Open 'Core CLI' to download or select bw.exe."));
    }

    private string RequireSession()
    {
        string? key = Volatile.Read(ref _sessionKey);
        if (string.IsNullOrEmpty(key))
            throw new VaultException(I18n.S("保管库已锁定，请先解锁。", "Vault is locked. Please unlock first."));
        return key!;
    }

    private static void ValidateSessionFormat(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.IndexOfAny(new[] { ' ', '\r', '\n', '\t' }) >= 0)
            throw new VaultException("没有收到有效的解锁会话密钥。");
    }

    private static string EscapeCmd(string path) => path.Replace("\"", "");

    private static JsonObject ParseObject(string json) =>
        JsonNode.Parse(json) as JsonObject
        ?? throw new VaultException("Bitwarden CLI 返回了无法解析的 JSON 数据。");

    private static string GetString(JsonObject obj, string prop) =>
        obj[prop] is JsonValue v && v.TryGetValue<string>(out var s) ? (s ?? string.Empty) : string.Empty;

    private static int GetInt(JsonObject obj, string prop) =>
        obj[prop] is JsonValue v && v.TryGetValue<int>(out int i) ? i : 0;

    private static bool GetBool(JsonObject obj, string prop) =>
        obj[prop] is JsonValue v && v.TryGetValue<bool>(out bool b) && b;
}
