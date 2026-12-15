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
    private readonly object _detailsCacheLock = new();
    private readonly Dictionary<string, LoginDetails> _cachedDetails = new(StringComparer.Ordinal);
    private string? _cachedDetailsSession;
    private long _detailsGeneration;
    private long _sessionGeneration;
    private Version? _knownVersion;
    private BitwardenPrivatePipe? _privatePipe;
    private bool _privatePipeEnabled;
    private bool _pipeFailed;
    private long _pipeGeneration;

    private string? _sessionKey;
    private List<VaultFolder>? _cachedFolders;
    private DateTimeOffset _cachedFoldersAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSyncAt = DateTimeOffset.MinValue;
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
        ClearVaultCaches(resetLastSync: true);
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
            throw new CoreException(I18n.Get("cli.unable_parse_bitwarden_cli_version_number"));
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
            ClearVaultCaches(resetLastSync: true);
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
        HttpMethod method, string path, string key, CancellationToken token, JsonNode? body = null)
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
            bool writeRequest = method != HttpMethod.Get;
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
                budget.CancelAfter(TimeSpan.FromSeconds(syncRequest ? 30 : (writeRequest ? 15 : 5)));
                var result = await pipe.SendAsync(method, path, budget.Token, body).ConfigureAwait(false);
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
            _ => throw new VaultException(I18n.Get("cli.unable_determine_vault_authentication_status"))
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
            string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            const string loginScript = """
                & $env:WARDTYPE_CLI_PATH 'login'
                Write-Host ''
                Write-Host $env:WARDTYPE_LOGIN_PROMPT
                try { $null = $Host.UI.RawUI.ReadKey('NoEcho,IncludeKeyDown') } catch { try { Read-Host | Out-Null } catch { } }
                """;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(loginScript));
            var psi = new ProcessStartInfo(psExe)
            {
                UseShellExecute = false,
                CreateNoWindow = false
            };
            foreach (string arg in new[] { "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded })
                psi.ArgumentList.Add(arg);
            ScrubAndConfigureEnv(psi, _profileDirectory);
            psi.Environment["WARDTYPE_CLI_PATH"] = _cliPath!;
            psi.Environment["WARDTYPE_LOGIN_PROMPT"] = I18n.Get("cli.login_finished_press_key_to_return");

            using var proc = Process.Start(psi)
                ?? throw new VaultException(I18n.Get("cli.could_not_open_login_terminal"));
            WindowsChildProcessJob.Attach(proc);
            int pid = proc.Id;
            _activeCliProcesses[pid] = proc;
            try
            {
                await proc.WaitForExitAsync(token);
            }
            finally
            {
                _activeCliProcesses.TryRemove(pid, out _);
            }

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
            await MacTerminalLogin.RunAsync(_cliPath!, _profileDirectory, token);
            return;
        }

        throw new VaultException(I18n.Format(
            "cli.run_bitwardencli_appdata_dir_bw_login_terminal_or",
            _profileDirectory));
    }

    public async Task SignInAndUnlockWithPasswordAsync(
        string email,
        string masterPassword,
        string? totpCode,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(email))
            throw new VaultException(I18n.Get("accounts.enter_bitwarden_account_email"));
        if (string.IsNullOrEmpty(masterPassword))
            throw new VaultException(I18n.Get("accounts.master_password_required"));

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
            throw new VaultException(I18n.Get("accounts.api_credentials_required"));
        if (string.IsNullOrEmpty(masterPassword))
            throw new VaultException(I18n.Get("accounts.master_password_required"));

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
            throw new VaultException(I18n.Get("accounts.master_password_required"));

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
            throw new VaultException(I18n.Get("accounts.account_signed_out_connect_account_again"));

        if (!string.Equals(status, "unlocked", StringComparison.OrdinalIgnoreCase))
        {
            // Fallback check for Bitwarden CLI versions where 'bw status' falsely reports 'locked'
            // despite a valid BW_SESSION: verify directly via 'bw unlock --check'.
            bool verified = await CheckUnlockWithCliAsync(sessionKey, token);
            if (!verified)
                throw new VaultException(I18n.Get("cli.quick_unlock_session_expired_unlock_master_password"));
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
        ClearVaultCaches(resetLastSync: false);
        long syncGeneration = ReadSessionGeneration();
        if ((await TryPrivateRequestAsync(HttpMethod.Post, "/sync", key, token)).Success)
        {
            RecordLastSync(key, syncGeneration);
            return;
        }
        await RunCliAsync(new[] { "sync" }, token, sessionKey: key);
        RecordLastSync(key, syncGeneration);
    }

    public async Task<List<VaultFolder>> ListFoldersAsync(CancellationToken token)
    {
        string key = RequireSession();
        long folderGeneration = ReadSessionGeneration();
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
        CacheFolders(key, folderGeneration, folders);
        return folders;
    }

    public async Task<List<LoginSummary>> ListAsync(CancellationToken token)
    {
        string key = RequireSession();
        var folderMap = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var folders = TryGetRecentFolders(key) ?? await ListFoldersAsync(token);
            foreach (var f in folders)
                folderMap[f.Id] = f.Name;
        }
        catch
        {
            // Non-fatal if folders fail to enumerate
        }

        long detailsGeneration = ReadDetailsGeneration();
        var itemsArray = (await TryPrivateRequestAsync(HttpMethod.Get, "/list/object/items", key, token)).Data as JsonArray;
        itemsArray ??= JsonNode.Parse(await RunCliAsync(new[] { "list", "items" }, token, sessionKey: key)) as JsonArray
            ?? throw new VaultException(I18n.Get("cli.could_not_parse_vault_items"));

        var list = new List<LoginSummary>(itemsArray.Count);
        var freshDetails = new Dictionary<string, LoginDetails>(itemsArray.Count, StringComparer.Ordinal);
        foreach (var node in itemsArray)
        {
            if (node is not JsonObject item) continue;
            if (GetInt(item, "type") != 1) continue;
            if (!string.IsNullOrEmpty(GetString(item, "deletedDate"))) continue;

            string id = GetString(item, "id");
            if (string.IsNullOrEmpty(id)) continue;
            if (item["login"] is not JsonObject) continue;

            string rawFolderId = GetString(item, "folderId");
            string? folderId = string.IsNullOrEmpty(rawFolderId) ? null : rawFolderId;
            string folderName = folderId != null && folderMap.TryGetValue(folderId, out var fn) ? fn : string.Empty;

            var details = MapItemToLoginDetails(item);
            details.FolderName = folderName;
            freshDetails[id] = details;

            list.Add(new LoginSummary
            {
                Id = id,
                Name = details.Name,
                Username = details.Username,
                HasPassword = !string.IsNullOrEmpty(details.Password),
                HasTotp = !string.IsNullOrEmpty(details.Totp),
                Favorite = details.Favorite,
                FolderId = folderId,
                FolderName = folderName,
                RevisionDate = details.RevisionDate,
                WebsiteUris = details.WebsiteUris,
                DesktopRules = details.DesktopRules
            });
        }

        // Reuse the full payloads that `bw list items` already decrypted so entry switching
        // stays instant on platforms without the persistent pipe (macOS/Linux).
        ReplaceDetailsCache(key, freshDetails, detailsGeneration);

        return list
            .OrderByDescending(x => x.Favorite)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<LoginDetails> GetLoginAsync(string id, CancellationToken token)
    {
        string key = RequireSession();
        if (TryGetCachedDetails(key, id, out var cached, out long detailsGeneration))
            return cached;

        var item = await FetchItemObjectAsync(id, key, token);
        var details = MapItemToLoginDetails(item);
        CacheDetails(key, details, detailsGeneration);
        return CloneDetails(details);
    }

    public async Task<string> GetTotpAsync(string id, CancellationToken token)
    {
        string key = RequireSession();
        var fast = await TryPrivateRequestAsync(HttpMethod.Get, $"/object/totp/{Uri.EscapeDataString(id)}", key, token);
        if (fast.Data is JsonValue value && value.TryGetValue<string>(out var result) && !string.IsNullOrWhiteSpace(result))
            return result.Trim();
        string code = (await RunCliAsync(new[] { "get", "totp", id }, token, sessionKey: key)).Trim();
        if (string.IsNullOrEmpty(code))
            throw new VaultException(I18n.Get("cli.item_does_not_have_valid_totp_verification_code"));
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
            await SyncBeforeWriteAsync(token);
            item = await FetchItemObjectAsync(id!, key, token);

            if (!string.IsNullOrEmpty(expectedRevisionDate))
            {
                string latestRevision = GetString(item, "revisionDate");
                if (!string.Equals(latestRevision, expectedRevisionDate, StringComparison.Ordinal))
                {
                    throw new ConcurrencyConflictException(I18n.Get("vault.concurrent_edit_conflict"));
                }
            }
        }

        if (!string.IsNullOrEmpty(GetString(item, "deletedDate")) || item["login"] is not JsonObject login)
            throw new VaultException(I18n.Get("cli.cannot_edit_login_item_may_have_been_moved"));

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
        var mapped = MapItemToLoginDetails(saved);
        mapped.FolderName = ResolveCachedFolderName(mapped.FolderId);
        CacheDetails(key, mapped);
        return CloneDetails(mapped);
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
        try
        {
            return await MergeDesktopRulesCoreAsync(id, rulesToAdd, rawUrisToRemove, key, forceSync: false, token);
        }
        catch (ConcurrencyConflictException)
        {
            // The pre-write sync is skipped when it ran recently, so a write from another device
            // can surface as a revision conflict. Sync once and re-merge before giving up.
            return await MergeDesktopRulesCoreAsync(id, rulesToAdd, rawUrisToRemove, key, forceSync: true, token);
        }
    }

    private async Task<LoginDetails> MergeDesktopRulesCoreAsync(
        string id,
        IReadOnlyList<DesktopUriRule> rulesToAdd,
        IReadOnlyList<string> rawUrisToRemove,
        string key,
        bool forceSync,
        CancellationToken token)
    {
        await SyncBeforeWriteAsync(token, forceSync);

        var latestItem = await FetchItemObjectAsync(id, key, token);
        if (!string.IsNullOrEmpty(GetString(latestItem, "deletedDate")) || latestItem["login"] is not JsonObject login)
            throw new VaultException(I18n.Get("cli.cannot_edit_rule_item_missing_or_trashed"));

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
        var mapped = MapItemToLoginDetails(saved);
        CacheDetails(key, mapped);
        return CloneDetails(mapped);
    }

    public async Task TrashAsync(string id, CancellationToken token)
    {
        string key = RequireSession();
        await RunCliAsync(new[] { "delete", "item", id }, token, sessionKey: key);
        RemoveCachedDetails(id);
    }

    private void ClearVaultCaches(bool resetLastSync)
    {
        lock (_detailsCacheLock)
        {
            _detailsGeneration++;
            if (resetLastSync)
            {
                _sessionGeneration++;
                _lastSyncAt = DateTimeOffset.MinValue;
            }
            _cachedDetails.Clear();
            _cachedDetailsSession = null;
            _cachedFolders = null;
            _cachedFoldersAt = DateTimeOffset.MinValue;
        }
    }

    private long ReadSessionGeneration()
    {
        lock (_detailsCacheLock)
            return _sessionGeneration;
    }

    private long ReadDetailsGeneration()
    {
        lock (_detailsCacheLock)
            return _detailsGeneration;
    }

    private void RecordLastSync(string key, long expectedSessionGeneration)
    {
        lock (_detailsCacheLock)
        {
            if (_sessionGeneration == expectedSessionGeneration &&
                ReferenceEquals(Volatile.Read(ref _sessionKey), key))
            {
                _lastSyncAt = DateTimeOffset.UtcNow;
            }
        }
    }

    private void CacheFolders(string key, long expectedSessionGeneration, List<VaultFolder> folders)
    {
        lock (_detailsCacheLock)
        {
            if (_sessionGeneration == expectedSessionGeneration &&
                ReferenceEquals(Volatile.Read(ref _sessionKey), key))
            {
                _cachedFolders = folders;
                _cachedFoldersAt = DateTimeOffset.UtcNow;
            }
        }
    }

    private List<VaultFolder>? TryGetRecentFolders(string key)
    {
        lock (_detailsCacheLock)
        {
            if (ReferenceEquals(Volatile.Read(ref _sessionKey), key) &&
                _cachedFolders != null &&
                (DateTimeOffset.UtcNow - _cachedFoldersAt) < TimeSpan.FromSeconds(5))
            {
                return _cachedFolders;
            }
            return null;
        }
    }

    private string ResolveCachedFolderName(string? folderId)
    {
        if (string.IsNullOrEmpty(folderId)) return string.Empty;
        lock (_detailsCacheLock)
        {
            if (_cachedFolders == null) return string.Empty;
            foreach (var f in _cachedFolders)
            {
                if (string.Equals(f.Id, folderId, StringComparison.Ordinal))
                    return f.Name;
            }
            return string.Empty;
        }
    }

    private void ReplaceDetailsCache(string key, Dictionary<string, LoginDetails> fresh, long expectedGeneration)
    {
        lock (_detailsCacheLock)
        {
            if (_detailsGeneration != expectedGeneration) return;
            if (!ReferenceEquals(Volatile.Read(ref _sessionKey), key)) return;
            _cachedDetails.Clear();
            foreach (var (id, details) in fresh)
                _cachedDetails[id] = details;
            _cachedDetailsSession = key;
        }
    }

    private bool TryGetCachedDetails(string key, string id, out LoginDetails details, out long generation)
    {
        lock (_detailsCacheLock)
        {
            generation = _detailsGeneration;
            if (ReferenceEquals(Volatile.Read(ref _sessionKey), key) &&
                ReferenceEquals(_cachedDetailsSession, key) &&
                _cachedDetails.TryGetValue(id, out var cached))
            {
                details = CloneDetails(cached);
                return true;
            }
        }
        details = null!;
        return false;
    }

    private void CacheDetails(string key, LoginDetails details, long? expectedGeneration = null)
    {
        if (string.IsNullOrEmpty(details.Id)) return;
        lock (_detailsCacheLock)
        {
            if (expectedGeneration.HasValue && _detailsGeneration != expectedGeneration.Value) return;
            if (!ReferenceEquals(Volatile.Read(ref _sessionKey), key)) return;
            if (!ReferenceEquals(_cachedDetailsSession, key))
            {
                _cachedDetails.Clear();
                _cachedDetailsSession = key;
            }
            _cachedDetails[details.Id] = CloneDetails(details);
        }
    }

    private void RemoveCachedDetails(string id)
    {
        lock (_detailsCacheLock)
        {
            _detailsGeneration++;
            _cachedDetails.Remove(id);
        }
    }

    private static LoginDetails CloneDetails(LoginDetails source) => new()
    {
        Id = source.Id,
        AccountId = source.AccountId,
        Name = source.Name,
        Username = source.Username,
        Password = source.Password,
        Totp = source.Totp,
        Notes = source.Notes,
        Favorite = source.Favorite,
        FolderId = source.FolderId,
        FolderName = source.FolderName,
        RevisionDate = source.RevisionDate,
        WebsiteUris = new List<VaultUriEntry>(source.WebsiteUris),
        DesktopRules = new List<DesktopUriRule>(source.DesktopRules),
        CustomFields = new List<CustomFieldEntry>(source.CustomFields)
    };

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
        // Prefer the long-lived worker: the one-shot `bw edit` path has to kill the worker and pay
        // a fresh ~2s process start for every save.
        string? pipePath = string.IsNullOrEmpty(id)
            ? "/object/item"
            : $"/object/item/{Uri.EscapeDataString(id!)}";
        var pipeMethod = string.IsNullOrEmpty(id) ? HttpMethod.Post : HttpMethod.Put;
        var fast = await TryPrivateRequestAsync(pipeMethod, pipePath!, key, token, item);
        if (fast.Success && fast.Data is JsonObject savedItem && savedItem["login"] is JsonObject)
            return savedItem;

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
            throw new ConcurrencyConflictException(I18n.Get("cli.remote_vault_updated_concurrent_conflict"));
        }
    }

    private async Task SyncBeforeWriteAsync(CancellationToken token, bool force = false)
    {
        // A full sync of a large vault costs seconds. Skip it when a recent sync already ran and
        // let the item revision check surface a genuine concurrent edit.
        bool recentlySynced;
        lock (_detailsCacheLock)
            recentlySynced = !force && (DateTimeOffset.UtcNow - _lastSyncAt) < TimeSpan.FromSeconds(60);
        if (recentlySynced)
            return;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            await SyncAsync(deadline.Token);
        }
        catch (Exception ex) when (ex is VaultException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new VaultException(I18n.Get("vault.sync_required_before_write"), ex);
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
            ?? throw new VaultException(I18n.Get("cli.item_not_login_record"));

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
                throw new VaultException(I18n.Get("cli.vault_locked_unlock_first"));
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
            ?? throw new VaultException(I18n.Get("cli.could_not_start_process"));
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
            throw new VaultException(I18n.Get("cli.response_timed_out_check_network"));
        }
        catch (IOException)
        {
            deadline.Token.ThrowIfCancellationRequested();
            throw new VaultException(I18n.Get("cli.closed_input_channel_early"));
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
                    throw new VaultException(I18n.Get("accounts.login.device_verification_required"));
                }

                if (combined.Contains("two-step", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("Two-step", StringComparison.Ordinal) ||
                    combined.Contains("code is required", StringComparison.OrdinalIgnoreCase))
                {
                    throw new VaultException(I18n.Get("cli.account_requires_two_step_login_2fa_enter_6"));
                }

                if (combined.Contains("Username or password", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("client_id", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("client_secret", StringComparison.OrdinalIgnoreCase))
                {
                    throw new VaultException(I18n.Get("cli.authentication_failed_check_server_url_api_key_email"));
                }
            }

            if (args[0] == "unlock")
                throw new VaultException(I18n.Get("cli.incorrect_master_password_or_account_session_has_expired"));

            if (combined.Contains("out of date", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("revision", StringComparison.OrdinalIgnoreCase))
            {
                throw new ConcurrencyConflictException(I18n.Get("cli.version_conflict_detected_remote_item_updated_by_another"));
            }

            string detail = string.IsNullOrWhiteSpace(stderr)
                ? I18n.Get("cli.check_login_status_or_network_connection")
                : stderr.Trim();
            throw new VaultException(I18n.Format(
                "cli.bitwarden_cli_command_failed",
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
        psi.Environment.Remove("WARDTYPE_CLI_PATH");
        psi.Environment.Remove("WARDTYPE_LOGIN_PROMPT");
    }

    private void EnsureCliAvailable()
    {
        if (string.IsNullOrWhiteSpace(_cliPath) || !File.Exists(_cliPath))
            throw new VaultException(I18n.Get("cli.bitwarden_cli_not_configured_open_core_cli_download"));
    }

    private string RequireSession()
    {
        string? key = Volatile.Read(ref _sessionKey);
        if (string.IsNullOrEmpty(key))
            throw new VaultException(I18n.Get("cli.vault_locked_unlock_first"));
        return key!;
    }

    private static void ValidateSessionFormat(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.IndexOfAny(new[] { ' ', '\r', '\n', '\t' }) >= 0)
            throw new VaultException(I18n.Get("cli.invalid_unlock_session_key"));
    }

    private static JsonObject ParseObject(string json) =>
        JsonNode.Parse(json) as JsonObject
        ?? throw new VaultException(I18n.Get("cli.unparseable_json_response"));

    private static string GetString(JsonObject obj, string prop) =>
        obj[prop] is JsonValue v && v.TryGetValue<string>(out var s) ? (s ?? string.Empty) : string.Empty;

    private static int GetInt(JsonObject obj, string prop) =>
        obj[prop] is JsonValue v && v.TryGetValue<int>(out int i) ? i : 0;

    private static bool GetBool(JsonObject obj, string prop) =>
        obj[prop] is JsonValue v && v.TryGetValue<bool>(out bool b) && b;
}
