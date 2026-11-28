using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using WardType.App.Platform;
using WardType.App.Platform.MacOS;
using WardType.App.Platform.Windows;
using WardType.App.UI;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.CoreManagement;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using WardType.Core.Security;
using WardType.Core.Updates;
using WardType.Core.Vault;

namespace WardType.App.Services;

/// <summary>
/// Central application coordinator managing one or more parallel Bitwarden / Vaultwarden account sessions,
/// unified global Quick PIN unlocking, idle/system-lock auto-locking, global hotkey registration,
/// and per-account isolated async vault/Auto-Type operations.
/// </summary>
public sealed class AppController : IDisposable
{
    public Preferences Preferences { get; }
    public QuickUnlockStore QuickUnlock { get; }
    public PlatformServices Platform { get; }
    public ClipboardGuard ClipboardGuard { get; } = new();

    private readonly string _dataDirectory;
    private readonly Func<AccountProfile, string?, IVault>? _customVaultFactory;
    internal AppEdition Edition { get; }
    public bool IsProActive => Edition.IsProActive;
    private readonly List<AccountSession> _accounts = new();
    private readonly object _snapshotLock = new();
    private IReadOnlyList<LoginSummary> _entriesSnapshot = Array.Empty<LoginSummary>();
    private IReadOnlyList<VaultFolder> _foldersSnapshot = Array.Empty<VaultFolder>();

    private string? _cliPath;
    private IReadOnlyList<(string FilePath, Version? ExpectedVersion)> _pendingCliCandidates = [];
    private Version? _coreVersion;
    private readonly Stopwatch _activityWatch = Stopwatch.StartNew();
    private readonly Stopwatch _syncWatch = Stopwatch.StartNew();
    private readonly DispatcherTimer _idleTimer;
    private int _globalBusyCount;
    private bool _initializing;
    private bool _disposed;
    private bool _hotkeyAvailable;
    private long _vaultDataVersion;
    private long _vaultLockGeneration;
    private string _lastStatusMessage = string.Empty;
    private AppUpdateCheckResult? _latestUpdateCheck;

    public event Action? StateChanged;
    public event Action<string>? StatusMessageChanged;
    public event Action? VaultLocked;
    public event Action<string>? AccountLocked;
    public event Action? VaultDataReloaded;
    public event Action? UpdateCheckChanged;
    public event Action? QuickAccessRequested;

    public AppController(
        PlatformServices? customPlatform = null,
        IVault? customVault = null,
        Preferences? customPreferences = null,
        Func<AccountProfile, string?, IVault>? customVaultFactory = null,
        string? customDataDirectory = null)
        : this(customPlatform, customVault, customPreferences, customVaultFactory, customDataDirectory, null)
    {
    }

    internal AppController(
        PlatformServices? customPlatform, IVault? customVault, Preferences? customPreferences,
        Func<AccountProfile, string?, IVault>? customVaultFactory, string? customDataDirectory,
        AppEdition? edition)
    {
        _dataDirectory = string.IsNullOrWhiteSpace(customDataDirectory)
            ? Preferences.DataDirectory
            : customDataDirectory;
        _customVaultFactory = customVaultFactory;
        Edition = edition ?? AppEdition.Create(_dataDirectory);

        if (customVault == null && customVaultFactory == null)
        {
            Preferences.MigrateLegacySingleAccountIfNeeded(_dataDirectory);
        }

        Preferences = customPreferences ?? Preferences.Load();
        Preferences.Normalize();

        // Preserve existing single-account profiles after legacy upgrade or when injecting a single customVault in tests.
        if (Preferences.Accounts.Count == 0)
        {
            string defaultAccDir = Preferences.GetAccountDirectory(AccountProfile.DefaultAccountId, _dataDirectory);
            bool hasExistingDefaultData = Directory.Exists(Path.Combine(defaultAccDir, "vault")) ||
                                          File.Exists(Path.Combine(defaultAccDir, "credentials.bin"));
            if (customVault != null || hasExistingDefaultData)
            {
                Preferences.Accounts.Add(new AccountProfile
                {
                    Id = AccountProfile.DefaultAccountId,
                    Label = string.Empty,
                    Server = Preferences.Server,
                    BadgeColor = "Blue"
                });
            }
        }

        InitializeLanguagePacksOnStartup();
        I18n.Configure(Preferences.Language);
        QuickUnlock = new QuickUnlockStore(_dataDirectory);
        Platform = customPlatform ?? PlatformServices.CreateDefault();

        IReadOnlyList<(string FilePath, Version? ExpectedVersion)> cliCandidates =
            !string.IsNullOrWhiteSpace(Preferences.Cli) && File.Exists(Preferences.Cli)
            ? [(Preferences.Cli, (Version?)null)]
            : BitwardenCliVault.FindCliCandidates(_dataDirectory);

        if (customVault == null && customVaultFactory == null)
        {
            _pendingCliCandidates = cliCandidates;
            _initializing = _pendingCliCandidates.Count > 0;
        }
        else
        {
            _cliPath = cliCandidates.FirstOrDefault().FilePath;
        }

        foreach (var profile in Edition.SelectProfiles(Preferences.Accounts))
        {
            IVault vault = (_accounts.Count == 0 && customVault != null)
                ? customVault
                : CreateVaultForProfile(profile);
            _accounts.Add(CreateSession(profile, vault));
        }

        Platform.HotkeyService.HotkeyPressed += () =>
            Dispatcher.UIThread.Post(() => QuickAccessRequested?.Invoke());

        Platform.SessionMonitor.SessionLockedOrSuspended += () =>
            Dispatcher.UIThread.Post(() =>
            {
                LockVault(I18n.S("系统锁屏或挂起，保管库已自动锁定。", "System locked or suspended; vault locked automatically."));
            });

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _idleTimer.Tick += (_, _) =>
        {
            if (IsUnlocked && Preferences.AutoLockMinutes > 0 &&
                _activityWatch.Elapsed >= TimeSpan.FromMinutes(Preferences.AutoLockMinutes))
            {
                LockVault(I18n.S("保管库闲置超时，已自动锁定。", "Vault auto-locked due to inactivity."));
                return;
            }

            if (IsUnlocked && !IsBusy && Edition.ShouldSyncInBackground(Preferences, _syncWatch.Elapsed))
            {
                _ = TrySilentBackgroundSyncAsync();
            }
        };
        _idleTimer.Start();
    }

    private IVault CreateVaultForProfile(AccountProfile profile)
    {
        if (_customVaultFactory != null)
            return _customVaultFactory(profile, _cliPath);

        return new BitwardenCliVault(_cliPath, Preferences.GetAccountVaultDirectory(profile.Id, _dataDirectory),
            Preferences.UsePrivateCliPipe);
    }

    public void SetPrivateCliMode(bool enabled)
    {
        if (Preferences.UsePrivateCliPipe == enabled) return;
        Preferences.UsePrivateCliPipe = enabled;
        foreach (var account in _accounts)
        {
            if (account.Vault is BitwardenCliVault vault)
                vault.SetPrivatePipeEnabled(enabled);
        }
        Preferences.Save();
    }

    private AccountSession CreateSession(AccountProfile profile, IVault? vault = null) =>
        new(profile, vault ?? CreateVaultForProfile(profile),
            new SavedCredentialStore(Preferences.GetAccountDirectory(profile.Id, _dataDirectory)))
        {
            Status = string.IsNullOrEmpty(_cliPath) ? VaultStatus.Unknown : VaultStatus.SignedOut
        };

    internal async Task<bool> TryChangeEditionAsync(Func<bool> change)
    {
        if (_disposed || IsBusy || _initializing)
            return false;

        bool wasPro = IsProActive;
        if (!change())
            return false;
        if (wasPro == IsProActive)
            return true;

        var enabledProfiles = Edition.SelectProfiles(Preferences.Accounts).ToArray();
        var suspended = _accounts.Where(a => !enabledProfiles.Contains(a.Profile)).ToArray();
        foreach (var account in suspended)
        {
            account.Lock();
            AccountLocked?.Invoke(account.Id);
            _accounts.Remove(account);
            account.Dispose();
        }
        if (suspended.Length > 0)
        {
            _ = ClipboardGuard.ScrubImmediatelyAsync();
            if (!IsUnlocked)
                QuickUnlock.WipeMemoryCache();
        }

        foreach (var profile in enabledProfiles)
        {
            if (FindAccount(profile.Id) == null)
                _accounts.Add(CreateSession(profile));
        }

        RebuildAggregatedSnapshots();
        VaultDataReloaded?.Invoke();
        StateChanged?.Invoke();
        UpdateCheckChanged?.Invoke();
        if (IsProActive && _accounts.Count > 1)
            await InitializeStatusAsync();
        return true;
    }

    public IReadOnlyList<AccountSession> Accounts => _accounts;
    public IReadOnlyList<AccountProfile> AccountProfiles => Preferences.Accounts;
    public AccountSession? PrimaryAccount => _accounts.Count > 0 ? _accounts[0] : null;
    public SavedCredentialStore? SavedCredentials => PrimaryAccount?.SavedCredentials;

    public bool HasMultipleAccounts => _accounts.Count > 1;
    public int SignedInAccountCount => _accounts.Count(a => a.Status == VaultStatus.SignedIn);
    public int UnlockedAccountCount => _accounts.Count(a => a.IsUnlocked);
    public IReadOnlyList<AccountSession> UnlockedAccounts => _accounts.Where(a => a.IsUnlocked).ToList();
    public IReadOnlyList<AccountSession> LockedSignedInAccounts => _accounts.Where(a => a.Status == VaultStatus.SignedIn && !a.IsUnlocked).ToList();
    public bool AreAllSignedInUnlocked => SignedInAccountCount > 0 && UnlockedAccountCount >= SignedInAccountCount;

    public bool IsBusy => Volatile.Read(ref _globalBusyCount) > 0 || _accounts.Any(a => a.IsBusy);
    public bool IsInitializing => _initializing;
    public bool IsUnlocked => _accounts.Any(a => a.IsUnlocked);
    public long VaultDataVersion => _vaultDataVersion;
    public string LastStatusMessage => _lastStatusMessage;
    public AppUpdateCheckResult? LatestUpdateCheck => _latestUpdateCheck;
    public bool HasAvailableUpdate => _latestUpdateCheck?.HasUpdate == true;
    public VaultStatus AccountStatus
    {
        get
        {
            if (_accounts.Count == 0)
                return string.IsNullOrEmpty(_cliPath) && _customVaultFactory == null ? VaultStatus.Unknown : VaultStatus.SignedOut;
            if (_accounts.Any(a => a.Status == VaultStatus.SignedIn)) return VaultStatus.SignedIn;
            if (_accounts.Any(a => a.Status == VaultStatus.SignedOut)) return VaultStatus.SignedOut;
            return VaultStatus.Unknown;
        }
    }

    public string? CliPath => _cliPath;
    public Version? CoreVersion => _coreVersion;
    public bool HotkeyAvailable => _hotkeyAvailable;
    public IReadOnlyList<LoginSummary> Entries
    {
        get { lock (_snapshotLock) return _entriesSnapshot; }
    }
    public IReadOnlyList<VaultFolder> Folders
    {
        get { lock (_snapshotLock) return _foldersSnapshot; }
    }

    public AccountSession? FindAccount(string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return _accounts.Count > 0 ? _accounts[0] : null;
        return _accounts.FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
    }

    public AccountSession? ResolveAccountOrPrimary(string? accountId) =>
        FindAccount(accountId);

    public IReadOnlyList<VaultFolder> GetFoldersForAccount(string? accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            return Folders;
        var session = FindAccount(accountId);
        if (session == null || !session.IsUnlocked)
            return Array.Empty<VaultFolder>();
        lock (_snapshotLock)
            return session.Folders.ToList();
    }

    public void TouchActivity() => _activityWatch.Restart();

    private void RebuildAggregatedSnapshots(bool bumpVersion = true)
    {
        lock (_snapshotLock)
        {
            (_entriesSnapshot, _foldersSnapshot) = Edition.CollectUnlocked(_accounts);
            if (bumpVersion) _vaultDataVersion++;
        }
    }

    // =========================================================================
    // Account Profile Management (Add / Update / Remove)
    // =========================================================================
    public AccountSession AddAccountProfile(string? label, string server, string? badgeColor = null)
    {
        if (!IsProActive && Preferences.Accounts.Count > 0)
            throw new VaultException(AppEdition.ProRequired);

        string normalizedServer = string.IsNullOrWhiteSpace(server)
            ? "https://vault.bitwarden.com"
            : server.Trim().TrimEnd('/');

        var profile = new AccountProfile
        {
            Id = AccountProfile.CreateNewId(),
            Label = (label ?? string.Empty).Trim(),
            Server = normalizedServer,
            BadgeColor = string.IsNullOrWhiteSpace(badgeColor)
                ? AccountProfile.PickNextBadgeColor(Preferences.Accounts)
                : AccountProfile.NormalizeBadgeColor(badgeColor)
        };

        string previousServer = Preferences.Server;
        Preferences.Accounts.Add(profile);
        try
        {
            SaveAccountProfileSettings();
        }
        catch (VaultException)
        {
            Preferences.Accounts.Remove(profile);
            Preferences.Server = previousServer;
            throw;
        }

        var session = CreateSession(profile);
        _accounts.Add(session);
        StateChanged?.Invoke();
        return session;
    }

    public void UpdateAccountProfile(string accountId, string? label, string badgeColor, string? serverIfSignedOut = null)
    {
        var session = FindAccount(accountId);
        if (session == null) return;

        string previousLabel = session.Profile.Label;
        string previousColor = session.Profile.BadgeColor;
        string previousAccountServer = session.Profile.Server;
        string previousServer = Preferences.Server;
        session.Profile.Label = (label ?? string.Empty).Trim();
        session.Profile.BadgeColor = AccountProfile.NormalizeBadgeColor(badgeColor);
        if (session.Status != VaultStatus.SignedIn && !string.IsNullOrWhiteSpace(serverIfSignedOut))
        {
            session.Profile.Server = serverIfSignedOut.Trim().TrimEnd('/');
            if (ReferenceEquals(session, PrimaryAccount))
                Preferences.Server = session.Profile.Server;
        }
        try
        {
            SaveAccountProfileSettings();
        }
        catch (VaultException)
        {
            session.Profile.Label = previousLabel;
            session.Profile.BadgeColor = previousColor;
            session.Profile.Server = previousAccountServer;
            Preferences.Server = previousServer;
            throw;
        }

        lock (_snapshotLock)
        {
            session.RetagCachedItems();
        }
        RebuildAggregatedSnapshots(bumpVersion: true);
        VaultDataReloaded?.Invoke();
        StateChanged?.Invoke();
    }

    private void SaveAccountProfileSettings()
    {
        try { Preferences.Save(Path.Combine(_dataDirectory, "settings.json")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new VaultException(I18n.S(
                "无法保存账号配置。请关闭占用设置文件的程序或检查数据目录权限后重试。",
                "Could not save the account settings. Close any app using the settings file or check data folder permissions, then try again.",
                "無法儲存帳號設定。請關閉占用設定檔的程式或檢查資料目錄權限後再試。",
                "アカウント設定を保存できませんでした。設定ファイルを使用しているアプリを閉じるか、データフォルダーの権限を確認してから再試行してください。"), ex);
        }
    }

    public async Task RemoveAccountAsync(string accountId)
    {
        var profile = AccountProfiles.FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
        if (profile == null) return;
        var session = FindAccount(profile.Id);
        if (!await LogoutAccountAsync(profile.Id))
            return;

        int index = Preferences.Accounts.IndexOf(profile);
        if (index < 0) return;
        try
        {
            if (session != null) DeleteAccountData(profile.Id);
            Preferences.Accounts.RemoveAt(index);
            Preferences.Save(Path.Combine(_dataDirectory, "settings.json"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!Preferences.Accounts.Contains(profile))
                Preferences.Accounts.Insert(index, profile);
            Preferences.Normalize();
            ReportStatus(I18n.S("无法移除保管库的本地配置或数据，请关闭占用文件的程序后重试。",
                "Could not remove the vault's local profile or data. Close any program using those files and try again."));
            return;
        }

        if (session != null)
        {
            _accounts.Remove(session);
            session.Dispose();
        }

        if (_accounts.Count == 0 && Preferences.Accounts.Count > 0)
        {
            _accounts.Add(CreateSession(Preferences.Accounts[0]));
            await InitializeStatusAsync();
        }

        RebuildAggregatedSnapshots(bumpVersion: true);
        VaultDataReloaded?.Invoke();
        ReportStatus(I18n.Format("已移除保管库「{0}」。", "Removed vault '{0}'.", profile.GetDisplayLabel()));
        StateChanged?.Invoke();
    }

    private void DeleteAccountData(string accountId)
    {
        string accountsRoot = Path.GetFullPath(Path.Combine(_dataDirectory, "accounts"));
        string accountDir = Path.GetFullPath(Preferences.GetAccountDirectory(accountId, _dataDirectory));
        if (!string.Equals(Path.GetDirectoryName(accountDir), accountsRoot,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("The account data folder is outside the accounts directory.");

        try { Directory.Delete(accountDir, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    // =========================================================================
    // Hotkeys, Shortcuts, Theme, Language & Updates
    // =========================================================================
    public void AttachMainWindowHandle(nint hwnd)
    {
        Platform.BindMainWindowHandle?.Invoke(hwnd);
        _hotkeyAvailable = Platform.HotkeyService.TryRegister(Preferences.Modifiers, Preferences.HotkeyVirtualKey);
        StateChanged?.Invoke();
    }

    public bool TryChangeGlobalHotkey(HotkeyModifiers modifiers, uint virtualKey)
    {
        if (modifiers == HotkeyModifiers.None || virtualKey == 0)
            return false;

        if (!Platform.HotkeyService.TryRegister(modifiers, virtualKey))
        {
            _hotkeyAvailable = Platform.HotkeyService.IsRegistered;
            StateChanged?.Invoke();
            return false;
        }

        Preferences.Modifiers = modifiers;
        Preferences.HotkeyVirtualKey = virtualKey;
        Preferences.HotkeyLabel = Preferences.FormatHotkey(modifiers, virtualKey);
        Preferences.Save();
        _hotkeyAvailable = true;
        ReportStatus(I18n.Format("全局快捷键已更新为 {0}。", "Global shortcut updated to {0}.", Preferences.HotkeyLabel));
        StateChanged?.Invoke();
        return true;
    }

    public bool TryChangeShortcut(string actionId, HotkeyModifiers modifiers, uint virtualKey, out string? errorMessage)
    {
        errorMessage = null;
        var def = ShortcutCatalog.Find(actionId);
        if (def == null)
        {
            errorMessage = I18n.S("未知的快捷键操作项。", "Unknown shortcut action.");
            return false;
        }

        if (modifiers == HotkeyModifiers.None || virtualKey == 0)
        {
            errorMessage = I18n.S(
                "请至少按住一个修饰键（Ctrl / Alt / Shift / Win）并搭配普通按键。",
                "Please hold at least one modifier key (Ctrl / Alt / Shift / Win) with a regular key.");
            return false;
        }

        string label = Preferences.FormatHotkey(modifiers, virtualKey);

        if (def.Scope == ShortcutScope.Global)
        {
            if (TryChangeGlobalHotkey(modifiers, virtualKey))
                return true;

            errorMessage = I18n.Format(
                "组合键 {0} 已被其他程序占用，已自动保留原快捷键 {1}。",
                "Shortcut {0} is in use by another app; kept previous shortcut {1}.",
                label,
                Preferences.HotkeyLabel);
            return false;
        }

        var conflict = Preferences.FindConflictingShortcut(actionId, modifiers, virtualKey);
        if (conflict != null)
        {
            errorMessage = I18n.Format(
                "快捷键 {0} 与同一作用域下的「{1}」冲突，请更换其他组合键。",
                "Shortcut {0} conflicts with '{1}' in the same scope. Choose another combination.",
                label,
                conflict.DisplayTitle);
            return false;
        }

        Preferences.SetAppShortcut(actionId, modifiers, virtualKey);
        Preferences.Save();
        ReportStatus(I18n.Format("已将「{0}」快捷键更新为 {1}。", "Updated '{0}' shortcut to {1}.", def.DisplayTitle, label));
        StateChanged?.Invoke();
        return true;
    }

    public bool TryResetShortcut(string actionId, out string? errorMessage)
    {
        errorMessage = null;
        var def = ShortcutCatalog.Find(actionId);
        if (def == null) return false;

        return TryChangeShortcut(actionId, def.DefaultModifiers, def.DefaultVirtualKey, out errorMessage);
    }

    public bool ResetAllShortcuts(out string? warningMessage)
    {
        warningMessage = null;
        Preferences.ResetAllAppShortcuts();

        var globalDef = ShortcutCatalog.Find(ShortcutIds.GlobalQuickAccess)!;
        bool globalOk = TryChangeGlobalHotkey(globalDef.DefaultModifiers, globalDef.DefaultVirtualKey);
        Preferences.Save();

        if (!globalOk)
        {
            warningMessage = I18n.Format(
                "应用内快捷键已全部恢复默认，但默认全局快捷键 {0} 当前被其他程序占用。",
                "In-app shortcuts restored to defaults, but default global shortcut {0} is currently occupied by another app.",
                globalDef.DefaultBinding.FormatLabel());
            ReportStatus(warningMessage);
            StateChanged?.Invoke();
            return false;
        }

        ReportStatus(I18n.S("所有快捷键已恢复默认设置。", "All shortcuts have been restored to defaults."));
        StateChanged?.Invoke();
        return true;
    }

    public void ChangeLanguage(string languageCode)
    {
        Preferences.Language = I18n.NormalizeCode(languageCode);
        Preferences.Save();
        I18n.Configure(Preferences.Language, forceNotify: true);
        StateChanged?.Invoke();
    }

    public void ChangeTheme(string themeMode)
    {
        Preferences.ThemeMode = themeMode;
        Preferences.Save();
        UiPalette.ApplyTheme(Preferences.ThemeMode);
        StateChanged?.Invoke();
    }

    public async Task<AppUpdateCheckResult?> CheckForAppUpdatesAsync(bool silent = false, CancellationToken externalToken = default)
    {
        if (_disposed) return null;
        try
        {
            var result = await AppUpdateManager.CheckForUpdatesAsync(
                AppUpdateManager.GetCurrentVersion(),
                silent ? null : msg => Dispatcher.UIThread.Post(() => ReportStatus(msg)),
                externalToken);

            _latestUpdateCheck = result;
            Preferences.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            try { Preferences.Save(); } catch { }

            if (!silent)
            {
                if (result.HasUpdate && result.LatestRelease != null)
                {
                    ReportStatus(I18n.Format(
                        "发现 WardType 新版本 v{0}（当前 v{1}）。",
                        "New WardType update available: v{0} (current v{1}).",
                        result.LatestRelease.Version,
                        result.CurrentVersion));
                }
                else if (result.LatestRelease == null)
                {
                    ReportStatus(I18n.S("GitHub Releases 暂无已发布的版本。", "No versions have been published on GitHub Releases yet.",
                        "GitHub Releases 暫無已發行的版本。", "GitHub Releases に公開済みのバージョンはまだありません。"));
                }
                else
                {
                    ReportStatus(I18n.Format(
                        "WardType v{0} 已是最新版本。",
                        "WardType v{0} is up to date.",
                        result.CurrentVersion));
                }
            }

            Dispatcher.UIThread.Post(() => UpdateCheckChanged?.Invoke());
            return result;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            if (!silent)
                ReportStatus(I18n.Format("检查更新失败：{0}", "Update check failed: {0}", ex.Message));
            return null;
        }
    }

    public async Task TrySilentStartupUpdateCheckAsync()
    {
        if (_disposed || AppUpdateManager.RepositoryUrl == null ||
            !Preferences.AutoCheckUpdates || !Preferences.IsRunningStandaloneExecutable)
            return;

        if (Preferences.LastUpdateCheckUtc.HasValue &&
            (DateTimeOffset.UtcNow - Preferences.LastUpdateCheckUtc.Value) < TimeSpan.FromHours(24))
            return;

        await CheckForAppUpdatesAsync(silent: true);
    }

    internal void SaveDefaultFillPreset(FillPreset preset)
    {
        var previous = Preferences.EffectiveDefaultFillPreset;
        Preferences.DefaultFillPreset = preset;
        try
        {
            Preferences.Save(Path.Combine(_dataDirectory, "settings.json"));
        }
        catch
        {
            Preferences.DefaultFillPreset = previous;
            Preferences.AutoSubmitEnter = previous == FillPreset.FillAndSubmit;
            throw;
        }
    }

    public string BuildRedactedDiagnosticReport()
    {
        var asmVer = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";
        var sb = new StringBuilder();
        sb.AppendLine("=== WardType Redacted Diagnostics ===");
        sb.AppendLine($"AppVersion: {asmVer}");
        sb.AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Elevated: {StartupAndElevationService.IsRunningAsAdministrator}");
        if (OperatingSystem.IsMacOS())
            sb.AppendLine($"MacAccessibilityTrusted: {MacOsWindowPlatform.IsAccessibilityTrusted()}");
        sb.AppendLine($"AutoStart: {StartupAndElevationService.IsAutoStartEnabled()}");
        sb.AppendLine($"Language: config={Preferences.Language}, active={I18n.ActiveCode}");
        sb.AppendLine($"ThemeMode: {Preferences.ThemeMode} (isDark={UiPalette.IsDarkMode})");
        sb.AppendLine($"CliConfigured: {!string.IsNullOrEmpty(_cliPath)}, Version={_coreVersion?.ToString() ?? "N/A"}");
        sb.AppendLine($"Accounts: total={_accounts.Count}, signedIn={SignedInAccountCount}, unlocked={UnlockedAccountCount}, entries={Entries.Count}, folders={Folders.Count}");
        sb.AppendLine($"CustomMirrorConfigured: {!string.IsNullOrEmpty(Preferences.GitHubMirror)}");
        sb.AppendLine($"AutoLockMinutes: {Preferences.AutoLockMinutes}, AutoSyncMinutes: {Preferences.AutoSyncMinutes}, ClipboardClearSeconds: {Preferences.ClipboardClearSeconds}");
        sb.AppendLine($"TabDelayMs: {Preferences.Delay}, CharIntervalMs: {Preferences.KeyPressIntervalMs}, DefaultFillMode: {Preferences.EffectiveDefaultFillPreset}, CopyTotpAfterFill: {Preferences.CopyTotpAfterAutofill}");
        sb.AppendLine($"Hotkey: {Preferences.HotkeyLabel} (registered={_hotkeyAvailable})");
        sb.AppendLine($"QuickUnlock: pin={QuickUnlock.HasPinConfigured} (accounts={QuickUnlock.EnrolledAccountCount}), savedCreds={_accounts.Count(a => a.SavedCredentials.HasSavedCredentials)}");
        return sb.ToString();
    }

    public int ReloadExternalLanguagePacks()
    {
        string localesDir = Preferences.LocalesDirectory;
        I18n.ResetToBuiltInPacks();
        int count = Directory.Exists(localesDir)
            ? I18n.LoadExternalLanguagePacks(localesDir, notify: true)
            : 0;
        I18n.Configure(Preferences.Language, forceNotify: true);
        ReportStatus(count > 0
            ? I18n.Format("已从 WardTypeData/locales/ 目录加载 {0} 个外部单语言包。", "Loaded {0} external language pack(s) from WardTypeData/locales/.", count)
            : I18n.S("未发现外部语言包文件，当前使用内置 4 套语言包。", "No external language packs found; using the 4 built-in languages."));
        StateChanged?.Invoke();
        return count;
    }

    public int ExportTemplateLanguagePacks()
    {
        string localesDir = Preferences.LocalesDirectory;
        var exported = I18n.ExportDefaultLanguagePacks(localesDir, overwrite: false);
        int count = I18n.LoadExternalLanguagePacks(localesDir, notify: true);
        ReportStatus(I18n.Format(
            "已导出 {0} 份默认单语言包模板至：{1}",
            "Exported {0} default language pack template(s) to: {1}",
            exported.Count,
            localesDir));
        StateChanged?.Invoke();
        return count;
    }

    private static void InitializeLanguagePacksOnStartup()
    {
        try
        {
            if (Directory.Exists(Preferences.LocalesDirectory))
            {
                I18n.LoadExternalLanguagePacks(Preferences.LocalesDirectory, notify: false);
            }
        }
        catch
        {
            // Built-in language packs remain available even if disk is read-only.
        }
    }

    // =========================================================================
    // Initialization & Parallel Status Check
    // =========================================================================
    public async Task InitializeStatusAsync()
    {
        if (_pendingCliCandidates.Count == 0 && string.IsNullOrEmpty(_cliPath) && _customVaultFactory == null &&
            (PrimaryAccount == null || PrimaryAccount.Vault is BitwardenCliVault))
        {
            _initializing = false;
            foreach (var acc in _accounts) acc.Status = VaultStatus.Unknown;
            ReportStatus(I18n.S("首次使用：请前往「核心管理」一键下载或选择本地 bw.exe。", "Welcome! Open 'Core CLI' to download or select bw.exe."));
            StateChanged?.Invoke();
            return;
        }

        _initializing = true;
        ReportStatus(I18n.S("正在检测 Bitwarden 核心与登录会话…", "Checking Bitwarden CLI and vault session…"));
        StateChanged?.Invoke();

        try
        {
            var candidates = _pendingCliCandidates;
            if (candidates.Count > 0)
            {
                CoreException? firstError = null;
                var token = PrimaryAccount?.LifetimeToken ?? CancellationToken.None;
                foreach (var candidate in candidates)
                {
                    if (_disposed || !ReferenceEquals(candidates, _pendingCliCandidates)) break;
                    try
                    {
                        var version = await CoreManager.ValidateExecutableVersionAsync(candidate.FilePath, candidate.ExpectedVersion, token);
                        if (!_disposed && ReferenceEquals(candidates, _pendingCliCandidates))
                            SetActiveCore(candidate.FilePath, version);
                        break;
                    }
                    catch (OperationCanceledException) { return; }
                    catch (CoreException ex)
                    {
                        firstError ??= ex;
                    }
                }

                if (ReferenceEquals(candidates, _pendingCliCandidates))
                {
                    _pendingCliCandidates = [];
                    if (firstError != null) ReportStatus(firstError.Message);
                }
                if (_disposed || _cliPath == null) return;
            }

            await Edition.RunAcrossAccountsAsync(_accounts.ToArray(), acc => RunForAccountAsync(acc, async token =>
            {
                acc.Status = await acc.Vault.StatusAsync(token);
                acc.LastError = null;
            }, silentStatus: true, countsAsActivity: false));

            if (SignedInAccountCount == 0)
            {
                ReportStatus(I18n.S("核心就绪。请点击「连接账号」登录 Bitwarden / Vaultwarden。", "CLI ready. Click 'Connect Account' to sign in to Bitwarden / Vaultwarden."));
            }
            else if (QuickUnlock.HasPinConfigured)
            {
                ReportStatus(HasMultipleAccounts
                    ? I18n.Format("已连接 {0} 个保管库，请输入快捷 PIN 一键并行解锁，或选择单个保管库输入主密码。", "Connected {0} vaults. Enter Quick PIN to unlock all in parallel, or unlock individually with Master Password.", SignedInAccountCount)
                    : I18n.S("账号已连接，请输入快捷 PIN 或主密码解锁保管库。", "Account connected. Enter Quick PIN or Master Password to unlock."));
            }
            else
            {
                ReportStatus(HasMultipleAccounts
                    ? I18n.Format("已连接 {0} 个保管库，请选择保管库输入主密码解锁。", "Connected {0} vaults. Select a vault and enter its Master Password to unlock.", SignedInAccountCount)
                    : I18n.S("账号已连接，请输入主密码解锁保管库。", "Account connected. Enter your Master Password to unlock."));
            }
        }
        finally
        {
            _initializing = false;
            if (!_disposed) StateChanged?.Invoke();
        }
    }

    // =========================================================================
    // Connect, Unlock (Master Password & Unified Multi-Account Quick PIN), Lock
    // =========================================================================
    public Task<bool> ConnectAndUnlockWithFormAsync(
        SavedAccountCredentials credentials,
        string? totpCode,
        bool saveEncryptedLocally)
    {
        var target = PrimaryAccount ?? AddAccountProfile(label: null, credentials.Server);
        return ConnectAndUnlockWithFormAsync(target.Id, credentials, totpCode, saveEncryptedLocally);
    }

    public async Task<bool> ConnectAndUnlockWithFormAsync(
        string accountId,
        SavedAccountCredentials credentials,
        string? totpCode,
        bool saveEncryptedLocally)
    {
        var session = ResolveAccountOrPrimary(accountId);
        if (session == null) return false;
        bool ok = false;

        await RunForAccountAsync(session, async token =>
        {
            if (!saveEncryptedLocally && !session.SavedCredentials.TryClear())
                throw new VaultException(CredentialCleanupError);

            ReportStatus(I18n.S("正在配置服务器并向 Bitwarden CLI 验证凭据…", "Configuring server and verifying credentials with Bitwarden CLI…"));
            session.Profile.Server = credentials.Server.Trim().TrimEnd('/');
            if (ReferenceEquals(session, PrimaryAccount))
                Preferences.Server = session.Profile.Server;
            Preferences.Save(Path.Combine(_dataDirectory, "settings.json"));

            await SignInAndUnlockFromFormAsync(session, credentials, totpCode, token);

            if (saveEncryptedLocally)
            {
                try
                {
                    session.SavedCredentials.Save(new SavedAccountCredentials
                    {
                        Mode = credentials.Mode,
                        Server = session.Profile.Server,
                        ClientId = credentials.ClientId,
                        ClientSecret = credentials.ClientSecret,
                        Email = credentials.Email,
                        MasterPassword = string.Empty
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    throw new VaultException(I18n.S(
                        "账号已登录，但无法加密保存登录信息。请检查数据目录权限或关闭占用文件的程序后重试。",
                        "Signed in, but the encrypted login details could not be saved. Check data folder permissions or close any app using the file, then try again.",
                        "帳號已登入，但無法加密儲存登入資訊。請檢查資料目錄權限或關閉占用檔案的程式後再試。",
                        "ログインしましたが、ログイン情報を暗号化して保存できませんでした。データフォルダーの権限を確認するか、ファイルを使用しているアプリを閉じてから再試行してください。"));
                }
            }

            ok = true;
            bool pinRefreshed = TryAutoRefreshQuickPinWithUnlockedSessions();
            ReportStatus(HasMultipleAccounts
                ? (pinRefreshed
                    ? I18n.Format("「{0}」已连接并解锁，且已自动同步至快捷 PIN（共 {1} 条登录记录）。", "'{0}' connected and unlocked; Quick PIN synced automatically ({1} total logins).", session.DisplayLabel, Entries.Count)
                    : I18n.Format("「{0}」已连接并解锁（{1} 条，共 {2} 条登录记录）。", "'{0}' connected and unlocked ({1} items, {2} total).", session.DisplayLabel, session.Entries.Count, Entries.Count))
                : I18n.Format("账号已连接并解锁（共 {0} 条登录记录）。", "Account connected and unlocked ({0} logins).", Entries.Count));
        });

        return ok;
    }

    private async Task SignInAndUnlockFromFormAsync(
        AccountSession session,
        SavedAccountCredentials creds,
        string? totpCode,
        CancellationToken token)
    {
        try
        {
            if (session.Status == VaultStatus.SignedIn)
            {
                // A retry may follow a successful CLI login. The CLI requires logout before system configuration.
                await session.Vault.LogoutAsync(token);
                session.Status = VaultStatus.SignedOut;
            }

            await session.Vault.SetServerAsync(creds.Server, token);
            if (creds.Mode == AccountLoginMode.ApiKey)
                await session.Vault.SignInAndUnlockWithApiKeyAsync(creds.ClientId, creds.ClientSecret, creds.MasterPassword, token);
            else
                await session.Vault.SignInAndUnlockWithPasswordAsync(creds.Email, creds.MasterPassword, totpCode, token);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // The CLI can persist a successful sign-in before unlocking fails.
            try { session.Status = await session.Vault.StatusAsync(token); }
            catch { }
            throw;
        }

        session.Status = VaultStatus.SignedIn;
        session.LastError = null;
        try { await session.Vault.SyncAsync(token); } catch { }
        await ReloadAccountEntriesCoreAsync(session, token);
    }

    public async Task InteractiveTerminalSignInAsync(string? accountId = null)
    {
        var session = ResolveAccountOrPrimary(accountId);
        if (session == null) return;
        await RunForAccountAsync(session, async token =>
        {
            await session.Vault.SetServerAsync(session.Server, token);
            ReportStatus(I18n.S("请在弹出的官方 Bitwarden CLI 终端窗口完成登录…", "Please complete sign-in in the official Bitwarden CLI terminal window…"));
            await session.Vault.SignInAsync(token);
            session.Status = await session.Vault.StatusAsync(token);
            ReportStatus(session.Status == VaultStatus.SignedIn
                ? I18n.S("登录成功！请解锁保管库。", "Signed in! Please unlock your vault.")
                : I18n.S("登录尚未完成。", "Sign-in was not completed."));
        });
    }

    public async Task<bool> UnlockWithMasterPasswordAsync(string masterPassword, string? accountId = null)
    {
        var session = !string.IsNullOrWhiteSpace(accountId)
            ? ResolveAccountOrPrimary(accountId)
            : (LockedSignedInAccounts.FirstOrDefault() ?? PrimaryAccount);
        if (session == null) return false;

        bool ok = false;
        await RunForAccountAsync(session, async token =>
        {
            await session.Vault.UnlockAsync(masterPassword, token);
            session.Status = VaultStatus.SignedIn;
            session.LastError = null;
            try
            {
                await ReloadAccountEntriesCoreAsync(session, token);
            }
            catch
            {
                session.Lock();
                RebuildAggregatedSnapshots(bumpVersion: true);
                throw;
            }

            ok = true;
            bool pinRefreshed = TryAutoRefreshQuickPinWithUnlockedSessions();
            ReportStatus(HasMultipleAccounts
                ? (pinRefreshed
                    ? I18n.Format("「{0}」已解锁并自动更新快捷 PIN 会话（共 {1} 条登录记录）。", "'{0}' unlocked and Quick PIN session updated ({1} total logins).", session.DisplayLabel, Entries.Count)
                    : I18n.Format("「{0}」已解锁（{1} 条，共 {2} 条登录记录）。", "'{0}' unlocked ({1} items, {2} total).", session.DisplayLabel, session.Entries.Count, Entries.Count))
                : I18n.Format("保管库已解锁（共 {0} 条登录记录）。", "Vault unlocked ({0} logins).", Entries.Count));
        });
        return ok;
    }

    /// <summary>
    /// Decrypts the unified global Quick PIN and unlocks all enrolled accounts in parallel.
    /// If one vault's cached session expired (e.g. remote master password change), other valid vaults still unlock cleanly.
    /// </summary>
    public async Task<bool> UnlockWithPinAsync(string pin)
    {
        if (_disposed) return false;
        long lockGeneration = Volatile.Read(ref _vaultLockGeneration);
        TouchActivity();

        IReadOnlyDictionary<string, string> sessionMap;
        try
        {
            sessionMap = QuickUnlock.UnlockAllWithPin(pin);
        }
        catch (InvalidOperationException ex)
        {
            ReportStatus(ex.Message);
            StateChanged?.Invoke();
            return false;
        }

        var targets = new List<(AccountSession Session, string SessionKey, CancellationToken Token)>();
        foreach (var acc in _accounts)
        {
            if (acc.IsUnlocked) continue;
            if (sessionMap.TryGetValue(acc.Id, out var key) && !string.IsNullOrWhiteSpace(key))
            {
                targets.Add((acc, key, acc.LifetimeToken));
            }
        }

        if (targets.Count == 0 && IsUnlocked)
        {
            ReportStatus(I18n.S("所有已绑定保管库均已解锁。", "All enrolled vaults are already unlocked."));
            return true;
        }

        if (targets.Count == 0)
        {
            ReportStatus(I18n.S("快捷 PIN 未包含当前账号的会话，请使用主密码解锁后重新设置 PIN。", "Quick PIN does not cover the current account(s). Unlock with Master Password and re-enroll PIN."));
            return false;
        }

        Interlocked.Increment(ref _globalBusyCount);
        StateChanged?.Invoke();
        int unlockedNow = 0;
        var failedLabels = new List<string>();
        string? firstFailureMsg = null;

        try
        {
            await Edition.RunAcrossAccountsAsync(targets, async pair =>
            {
                var acc = pair.Session;
                await acc.OperationLock.WaitAsync();
                acc.IsBusy = true;
                try
                {
                    var token = pair.Token;
                    token.ThrowIfCancellationRequested();
                    await acc.Vault.UnlockWithSessionAsync(pair.SessionKey, token);
                    token.ThrowIfCancellationRequested();
                    acc.Status = VaultStatus.SignedIn;
                    acc.LastError = null;
                    await ReloadAccountEntriesCoreAsync(acc, token, emitEvents: false);
                    Interlocked.Increment(ref unlockedNow);
                }
                catch (OperationCanceledException) when (pair.Token.IsCancellationRequested)
                {
                    acc.Lock();
                }
                catch (Exception ex)
                {
                    acc.Lock();
                    acc.LastError = ex.Message;
                    lock (failedLabels)
                    {
                        failedLabels.Add(acc.DisplayLabel);
                        firstFailureMsg ??= ex.Message;
                    }
                }
                finally
                {
                    acc.IsBusy = false;
                    acc.OperationLock.Release();
                }
            });

            RebuildAggregatedSnapshots(bumpVersion: true);
            VaultDataReloaded?.Invoke();

            if (lockGeneration != Volatile.Read(ref _vaultLockGeneration))
                return false;

            if (unlockedNow > 0)
            {
                if (failedLabels.Count > 0)
                {
                    ReportStatus(I18n.Format(
                        "已通过快捷 PIN 解锁 {0} 个保管库；「{1}」会话已失效，请使用该库主密码解锁。",
                        "Unlocked {0} vault(s) with Quick PIN; '{1}' session expired, please unlock it with its Master Password.",
                        unlockedNow,
                        string.Join(" / ", failedLabels)));
                }
                else
                {
                    ReportStatus(unlockedNow > 1
                        ? I18n.Format("已通过快捷 PIN 并行解锁 {0} 个保管库（共 {1} 条登录记录）。", "Unlocked {0} vaults in parallel with Quick PIN ({1} logins).", unlockedNow, Entries.Count)
                        : I18n.S("已通过快捷 PIN 解锁保管库。", "Vault unlocked with Quick PIN."));
                }
                return true;
            }

            ReportStatus(firstFailureMsg ?? I18n.S("快捷 PIN 会话已失效，请使用主密码重新解锁。", "Quick PIN session expired. Please unlock with your master password."));
            return false;
        }
        finally
        {
            Interlocked.Decrement(ref _globalBusyCount);
            if (!_disposed) StateChanged?.Invoke();
        }
    }

    /// <summary>
    /// Enrolls a single global Quick PIN wrapping the active session keys of ALL currently unlocked accounts.
    /// </summary>
    public void EnrollQuickPin(string pin)
    {
        var sessions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var acc in _accounts)
        {
            if (!acc.IsUnlocked) continue;
            string? key = acc.Vault.ExportSessionKey();
            if (!string.IsNullOrWhiteSpace(key))
                sessions[acc.Id] = key;
        }

        if (sessions.Count == 0)
            throw new VaultException(I18n.S("请先解锁至少一个保管库，再设置快捷 PIN。", "Please unlock at least one vault before setting a Quick PIN."));

        QuickUnlock.EnrollPin(pin, sessions);
        ReportStatus(sessions.Count > 1
            ? I18n.Format("本地快捷 PIN 已启用（已绑定 {0} 个已解锁保管库，后续输一次即可并行解锁）。", "Local Quick PIN enabled (covers {0} unlocked vaults for one-step parallel unlock).", sessions.Count)
            : I18n.S("本地快捷 PIN 已启用。", "Local Quick PIN enabled."));
        StateChanged?.Invoke();
    }

    public void ClearQuickPin()
    {
        if (!QuickUnlock.TryClearPin())
            ReportStatus(PinCleanupError);
        StateChanged?.Invoke();
    }

    private static string PinCleanupError =>
        I18n.S("无法清除本机快捷 PIN 文件，请检查数据目录的写入权限后重试。",
            "Could not clear the local Quick PIN file. Check write permissions for the data directory and try again.");

    private static string CredentialCleanupError =>
        I18n.S("无法清除本机保存的登录信息。请关闭占用文件的程序或检查数据目录权限后重试。",
            "Could not clear saved login information. Close any app using the file or check data folder permissions, then try again.",
            "無法清除本機儲存的登入資訊。請關閉占用檔案的程式或檢查資料目錄權限後再試。",
            "保存済みのログイン情報を削除できませんでした。ファイルを使用しているアプリを閉じるか、データフォルダーの権限を確認してから再試行してください。");

    private bool TryAutoRefreshQuickPinWithUnlockedSessions()
    {
        if (!QuickUnlock.HasPinConfigured || !QuickUnlock.HasActiveSessionPin)
            return false;

        var fresh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var validIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in Preferences.Accounts)
            validIds.Add(profile.Id);
        foreach (var acc in _accounts)
        {
            if (!acc.IsUnlocked) continue;
            string? key = acc.Vault.ExportSessionKey();
            if (!string.IsNullOrWhiteSpace(key))
                fresh[acc.Id] = key;
        }
        return QuickUnlock.TryRefreshSessions(fresh, validIds);
    }

    public void LockAccount(string accountId, string? reason = null)
    {
        var session = FindAccount(accountId);
        if (session == null || !session.IsUnlocked) return;

        session.Lock();
        AccountLocked?.Invoke(session.Id);
        _ = ClipboardGuard.ScrubImmediatelyAsync();
        RebuildAggregatedSnapshots(bumpVersion: true);
        ReportStatus(reason ?? I18n.Format("保管库「{0}」已锁定。", "Vault '{0}' locked.", session.DisplayLabel));
        VaultDataReloaded?.Invoke();
        if (!IsUnlocked)
        {
            QuickUnlock.WipeMemoryCache();
            VaultLocked?.Invoke();
        }
        StateChanged?.Invoke();
    }

    public void LockVault(string? reason = null)
    {
        _ = ClipboardGuard.ScrubImmediatelyAsync();
        if (!IsUnlocked && !IsBusy && AccountStatus != VaultStatus.SignedIn)
            return;

        Interlocked.Increment(ref _vaultLockGeneration);
        reason ??= I18n.S("保管库已锁定。", "Vault locked.");
        QuickUnlock.WipeMemoryCache();
        foreach (var acc in _accounts) acc.Lock();
        foreach (var acc in _accounts) AccountLocked?.Invoke(acc.Id);
        RebuildAggregatedSnapshots(bumpVersion: true);

        ReportStatus(reason);
        VaultLocked?.Invoke();
        VaultDataReloaded?.Invoke();
        StateChanged?.Invoke();
    }

    public Task LogoutAsync() => PrimaryAccount != null ? LogoutAccountAsync(PrimaryAccount.Id) : Task.CompletedTask;

    public async Task<bool> LogoutAccountAsync(string accountId)
    {
        if (_disposed || _initializing || IsBusy) return false;
        var profile = AccountProfiles.FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
        if (profile == null) return false;
        var session = FindAccount(profile.Id);
        bool signedOut = false;

        async Task SignOutAsync(CancellationToken token)
        {
            bool hadPin = QuickUnlock.HasPinConfigured;
            bool isOnlyProfile = AccountProfiles.Count <= 1;
            if (!(isOnlyProfile ? QuickUnlock.TryClearPin() : QuickUnlock.TryRemoveAccountEnrollment(profile.Id)))
                throw new VaultException(PinCleanupError);

            if (session == null)
            {
                // Inactive accounts have no running vault session. Remove their isolated CLI state and saved login locally.
                DeleteAccountData(profile.Id);
            }
            else
            {
                if (session.Status == VaultStatus.SignedIn)
                    await session.Vault.LogoutAsync(token);
                session.Status = VaultStatus.SignedOut;
                if (!session.SavedCredentials.TryClear())
                    throw new VaultException(CredentialCleanupError);
            }

            string prefix = profile.Id + ":";
            var keysToRemove = Preferences.Bindings
                .Where(kv => kv.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                             (profile == AccountProfiles[0] && !kv.Value.Contains(':')))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in keysToRemove) Preferences.Bindings.Remove(key);
            Preferences.Save(Path.Combine(_dataDirectory, "settings.json"));

            string message = !isOnlyProfile
                ? I18n.Format("「{0}」已退出登录并清除本机账号凭据。", "Signed out of '{0}' and cleared its saved credentials.", profile.GetDisplayLabel())
                : I18n.S("已退出登录并清除本机账号凭据与快捷 PIN。", "Signed out and cleared saved local credentials and Quick PIN.");
            if (!isOnlyProfile && hadPin && !QuickUnlock.HasPinConfigured)
                message += " " + I18n.S("请为其余账号重新设置快捷 PIN。", "Set up Quick PIN again for the remaining accounts.");
            ReportStatus(message);
            signedOut = true;
        }

        if (session == null)
        {
            await RunExclusiveAsync(SignOutAsync);
            return signedOut;
        }

        session.Lock();
        AccountLocked?.Invoke(session.Id);
        _ = ClipboardGuard.ScrubImmediatelyAsync();
        RebuildAggregatedSnapshots(bumpVersion: true);
        if (!IsUnlocked) VaultLocked?.Invoke();
        StateChanged?.Invoke();

        await RunForAccountAsync(session, SignOutAsync);
        VaultDataReloaded?.Invoke();
        if (!IsUnlocked)
            QuickUnlock.WipeMemoryCache();
        return signedOut;
    }

    public async Task ResetApplicationAsync(bool deleteDownloadedCores)
    {
        LockVault(I18n.S("正在重置应用…", "Resetting application…"));
        Interlocked.Increment(ref _globalBusyCount);
        StateChanged?.Invoke();

        try
        {
            if (!QuickUnlock.TryClearPin())
            {
                ReportStatus(PinCleanupError);
                return;
            }
            foreach (var acc in _accounts)
            {
                if (acc.Status == VaultStatus.SignedIn && !string.IsNullOrEmpty(_cliPath))
                {
                    try { await acc.Vault.LogoutAsync(acc.LifetimeToken); } catch { }
                }
                acc.Status = VaultStatus.SignedOut;
                acc.LastError = null;
            }

            // Include the legacy root credential if an earlier migration left it behind.
            if (!new SavedCredentialStore(_dataDirectory).TryClear())
            {
                ReportStatus(CredentialCleanupError);
                return;
            }
            DeleteDirectoryIfPresent(Path.Combine(_dataDirectory, "accounts"));
            DeleteDirectoryIfPresent(Path.Combine(_dataDirectory, "vault"));
            DeleteDirectoryIfPresent(Path.Combine(_dataDirectory, "updates"));
            if (deleteDownloadedCores)
                DeleteDirectoryIfPresent(Path.Combine(_dataDirectory, "core"));

            foreach (var acc in _accounts)
                acc.Dispose();
            _accounts.Clear();

            if (StartupAndElevationService.IsSupported)
            {
                try { StartupAndElevationService.SetAutoStartEnabled(false); } catch { }
            }

            if (deleteDownloadedCores)
            {
                _pendingCliCandidates = [];
                _cliPath = null;
                _coreVersion = null;
            }

            Preferences.ResetToDefaults(clearCliPath: deleteDownloadedCores);
            Preferences.Save(Path.Combine(_dataDirectory, "settings.json"));

            RebuildAggregatedSnapshots(bumpVersion: true);

            I18n.Configure(Preferences.Language, forceNotify: true);
            UI.UiPalette.ApplyTheme(Preferences.ThemeMode);
            _hotkeyAvailable = Platform.HotkeyService.TryRegister(Preferences.Modifiers, Preferences.HotkeyVirtualKey);

            VaultDataReloaded?.Invoke();
            ReportStatus(deleteDownloadedCores
                ? I18n.S("应用已彻底重置（含已下载的 Bitwarden CLI 核心）。", "Application reset complete (including downloaded Bitwarden CLI cores).")
                : I18n.S("应用已重置为默认状态（保留已下载的 Bitwarden CLI 核心）。", "Application reset to factory defaults (downloaded Bitwarden CLI core preserved)."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportStatus(I18n.S(
                "应用重置未完成。请关闭占用文件的程序或检查数据目录权限后重试。",
                "Reset could not finish. Close any app using the data files or check data folder permissions, then try again.",
                "應用程式重設尚未完成。請關閉占用檔案的程式或檢查資料目錄權限後再試。",
                "アプリのリセットを完了できませんでした。ファイルを使用しているアプリを閉じるか、データフォルダーの権限を確認してから再試行してください。"));
        }
        finally
        {
            Interlocked.Decrement(ref _globalBusyCount);
            if (!_disposed) StateChanged?.Invoke();
        }
    }

    private static void DeleteDirectoryIfPresent(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    // =========================================================================
    // Sync, Item CRUD & Auto-Type (Parallel & Account-Routed)
    // =========================================================================
    internal async Task TrySilentBackgroundSyncAsync()
    {
        _syncWatch.Restart();
        await SyncVaultInternalAsync(silentStatus: true);
    }

    public Task SyncVaultAsync() => SyncVaultInternalAsync(silentStatus: false);

    public async Task SyncAccountAsync(string accountId)
    {
        var session = FindAccount(accountId);
        if (session == null || !session.IsUnlocked) return;

        await RunForAccountAsync(session, async token =>
        {
            ReportStatus(I18n.Format("正在同步「{0}」…", "Syncing '{0}'…", session.DisplayLabel));
            await session.Vault.SyncAsync(token);
            await ReloadAccountEntriesCoreAsync(session, token);
            ReportStatus(I18n.Format("「{0}」同步完成（{1} 条，共 {2} 条登录记录）。", "'{0}' sync complete ({1} items, {2} total).", session.DisplayLabel, session.Entries.Count, Entries.Count));
        });
    }

    private async Task SyncVaultInternalAsync(bool silentStatus)
    {
        var unlocked = UnlockedAccounts;
        if (unlocked.Count == 0 || _disposed) return;

        if (!silentStatus)
            ReportStatus(I18n.S("正在与服务器同步保管库…", "Syncing vault with server…"));

        int succeeded = 0;
        var failedLabels = new List<string>();

        await Edition.RunAcrossAccountsAsync(unlocked, acc => RunForAccountAsync(acc, async token =>
        {
            using var background = silentStatus ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
            acc.BackgroundSync = background;
            var syncToken = background?.Token ?? token;
            try
            {
                await acc.Vault.SyncAsync(syncToken);
                await ReloadAccountEntriesCoreAsync(acc, syncToken, emitEvents: false);
                Interlocked.Increment(ref succeeded);
            }
            catch (OperationCanceledException) when (background?.IsCancellationRequested == true)
            {
                // A foreground fill or vault lock interrupted this background sync.
            }
            finally
            {
                acc.BackgroundSync = null;
            }
        }, silentStatus: true, onError: _ =>
        {
            lock (failedLabels) failedLabels.Add(acc.DisplayLabel);
        }, countsAsActivity: !silentStatus));

        _syncWatch.Restart();
        if (succeeded > 0)
        {
            RebuildAggregatedSnapshots(bumpVersion: true);
            VaultDataReloaded?.Invoke();
        }

        if (!silentStatus)
        {
            if (failedLabels.Count > 0 && succeeded > 0)
            {
                ReportStatus(I18n.Format(
                    "已完成 {0} 个保管库同步（共 {1} 条）；「{2}」同步失败。",
                    "Synced {0} vault(s) ({1} logins); failed to sync '{2}'.",
                    succeeded,
                    Entries.Count,
                    string.Join(" / ", failedLabels)));
            }
            else if (succeeded > 0 && failedLabels.Count == 0)
            {
                ReportStatus(I18n.Format(
                    "已同步 {0}/{1} 个保管库（共 {2} 条登录记录）。",
                    "Synced {0}/{1} vault(s) ({2} logins).", succeeded, unlocked.Count, Entries.Count));
            }
            else if (failedLabels.Count > 0)
            {
                ReportStatus(I18n.Format("「{0}」同步失败。", "Failed to sync '{0}'.", string.Join(" / ", failedLabels)));
            }
            else
            {
                ReportStatus(I18n.S("本次没有完成同步。请在保管库空闲并解锁时重试。", "No vaults synced. Try again when a vault is unlocked and idle."));
            }
        }
        StateChanged?.Invoke();
    }

    public Task<LoginDetails?> LoadLoginDetailsAsync(string id)
    {
        var match = Entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        string? accId = match?.AccountId ?? PrimaryAccount?.Id;
        return accId != null ? LoadLoginDetailsAsync(accId, id) : Task.FromResult<LoginDetails?>(null);
    }

    public async Task<LoginDetails?> LoadLoginDetailsAsync(string accountId, string id, bool countsAsActivity = true)
    {
        var session = ResolveAccountOrPrimary(accountId);
        if (_disposed || session == null || !session.IsUnlocked) return null;
        if (countsAsActivity)
            TouchActivity();
        CancellationToken token = session.LifetimeToken;
        try
        {
            var details = await session.Vault.GetLoginAsync(id, token);
            token.ThrowIfCancellationRequested();
            details.AccountId = session.Id;
            return details;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                ReportStatus(ex.Message);
            return null;
        }
    }

    public Task<LoginDetails?> SaveLoginDetailsAsync(string? id, LoginDetails details, string? expectedRevisionDate) =>
        SaveLoginDetailsAsync(details.AccountId, id, details, expectedRevisionDate);

    public async Task<LoginDetails?> SaveLoginDetailsAsync(
        string accountId,
        string? id,
        LoginDetails details,
        string? expectedRevisionDate)
    {
        var session = ResolveAccountOrPrimary(accountId);
        if (session?.IsUnlocked != true) return null;
        var lifetime = session.LifetimeToken;
        LoginDetails? saved = null;
        await RunForAccountAsync(session, async token =>
        {
            string? revision = expectedRevisionDate;
            if (!IsProActive)
            {
                var existing = string.IsNullOrEmpty(id) ? null : await session.Vault.GetLoginAsync(id, token);
                token.ThrowIfCancellationRequested();
                if (!GetProRuleUris(details).SequenceEqual(GetProRuleUris(existing), StringComparer.Ordinal))
                    throw new VaultException(AppEdition.ProRequired);
                revision ??= existing?.RevisionDate;
            }
            ReportStatus(I18n.S("正在加密保存条目…", "Encrypting and saving item…"));
            saved = await session.Vault.SaveAsync(id, details, revision, token);
            saved.AccountId = session.Id;
            await ReloadAccountEntriesCoreAsync(session, token);
            ReportStatus(I18n.S("条目已保存到保管库。", "Item saved to vault."));
        });
        return lifetime.IsCancellationRequested ? null : saved;
    }

    private static IEnumerable<string> GetProRuleUris(LoginDetails? details) =>
        details == null ? Array.Empty<string>() :
        details.DesktopRules.Where(AppEdition.IsProRule).Select(rule => rule.CanonicalUri)
            .Concat(details.WebsiteUris.Select(entry => entry.Uri).Where(AppEdition.IsProRuleUri))
            .OrderBy(uri => uri, StringComparer.Ordinal);

    public Task<LoginDetails?> MutateDesktopRulesAsync(
        string entryId,
        IReadOnlyList<DesktopUriRule> toAdd,
        IReadOnlyList<string> rawUrisToRemove)
    {
        var match = Entries.FirstOrDefault(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
        string? accId = match?.AccountId ?? PrimaryAccount?.Id;
        return accId != null
            ? MutateDesktopRulesAsync(accId, entryId, toAdd, rawUrisToRemove)
            : Task.FromResult<LoginDetails?>(null);
    }

    public async Task<LoginDetails?> MutateDesktopRulesAsync(
        string accountId,
        string entryId,
        IReadOnlyList<DesktopUriRule> toAdd,
        IReadOnlyList<string> rawUrisToRemove)
    {
        if (!IsProActive && (toAdd.Any(AppEdition.IsProRule) || rawUrisToRemove.Any(AppEdition.IsProRuleUri)))
        {
            ReportStatus(AppEdition.ProRequired);
            return null;
        }
        var session = ResolveAccountOrPrimary(accountId);
        if (session == null) return null;
        LoginDetails? updated = null;
        await RunForAccountAsync(session, async token =>
        {
            ReportStatus(I18n.S("正在同步最新条目并合并桌面规则…", "Syncing latest item and merging desktop rules…"));
            updated = await session.Vault.MutateDesktopRulesAsync(entryId, toAdd, rawUrisToRemove, token);
            updated.AccountId = session.Id;
            await ReloadAccountEntriesCoreAsync(session, token);
            ReportStatus(I18n.S("桌面匹配规则已更新并同步。", "Desktop Auto-Type rules updated and synced."));
        });
        return updated;
    }

    public async Task TrashEntryAsync(LoginSummary entry)
    {
        var session = ResolveAccountOrPrimary(entry.AccountId);
        if (session == null) return;
        await RunForAccountAsync(session, async token =>
        {
            await session.Vault.TrashAsync(entry.Id, token);
            lock (_snapshotLock)
            {
                session.Entries.RemoveAll(x => string.Equals(x.Id, entry.Id, StringComparison.Ordinal));
            }
            RebuildAggregatedSnapshots(bumpVersion: true);
            VaultDataReloaded?.Invoke();
            ReportStatus(I18n.Format("已将「{0}」移至回收站。", "Moved '{0}' to trash.", entry.Name));
        });
    }

    public async Task ActivateCoreAsync(string exePath, Version? expectedVersion)
    {
        string expectedName = BitwardenCliVault.CliExecutableName;
        if (!File.Exists(exePath) || !string.Equals(Path.GetFileName(exePath), expectedName, StringComparison.OrdinalIgnoreCase))
            throw new CoreException(I18n.Format("请选择有效的 {0} 文件。", "Please select a valid {0} file.", expectedName));

        var actualVersion = await CoreManager.ValidateExecutableVersionAsync(exePath, expectedVersion,
            PrimaryAccount?.LifetimeToken ?? CancellationToken.None);

        string? previousCli = Preferences.Cli;
        Preferences.Cli = exePath;
        try
        {
            Preferences.Save(Path.Combine(_dataDirectory, "settings.json"));
        }
        catch
        {
            Preferences.Cli = previousCli;
            throw;
        }

        bool wasUnlocked = IsUnlocked;
        SetActiveCore(exePath, actualVersion);
        if (wasUnlocked)
        {
            _ = ClipboardGuard.ScrubImmediatelyAsync();
            QuickUnlock.WipeMemoryCache();
            RebuildAggregatedSnapshots(bumpVersion: true);
            foreach (var acc in _accounts) AccountLocked?.Invoke(acc.Id);
            VaultLocked?.Invoke();
            StateChanged?.Invoke();
        }

        foreach (var acc in _accounts)
        {
            try { acc.Status = await acc.Vault.StatusAsync(acc.LifetimeToken); }
            catch { acc.Status = VaultStatus.Unknown; }
        }

        RebuildAggregatedSnapshots(bumpVersion: true);
        ReportStatus(I18n.Format("已启用 Bitwarden CLI v{0}。", "Activated Bitwarden CLI v{0}.", actualVersion));
        VaultDataReloaded?.Invoke();
        StateChanged?.Invoke();
    }

    private void SetActiveCore(string exePath, Version version)
    {
        _pendingCliCandidates = [];
        _cliPath = exePath;
        _coreVersion = version;
        foreach (var acc in _accounts)
        {
            acc.ReplaceVault(CreateVaultForProfile(acc.Profile));
            acc.Status = VaultStatus.Unknown;
        }
    }

    public void RebuildVaultForSettings()
    {
        if (IsBusy || _disposed) return;
        foreach (var acc in _accounts)
        {
            if (acc.Vault is BitwardenCliVault && !acc.IsUnlocked)
            {
                acc.ReplaceVault(CreateVaultForProfile(acc.Profile));
            }
        }
    }

    public async Task<bool> PerformAutoTypeAsync(
        CapturedWindowTarget target,
        RankedCandidate candidate,
        FillPreset preset,
        bool rememberLocalExe,
        nint? pickerHwnd,
        CancellationToken externalCancel,
        IClipboard? clipboard = null)
    {
        if (_disposed || externalCancel.IsCancellationRequested) return false;
        var session = ResolveAccountOrPrimary(candidate.Entry.AccountId);
        if (session?.IsUnlocked != true) return false;
        bool succeeded = false;
        using var fillLifetime = CancellationTokenSource.CreateLinkedTokenSource(session.LifetimeToken, externalCancel);
        var background = session.BackgroundSync;
        background?.Cancel();

        await RunForAccountAsync(session, async _ =>
        {
            CancellationToken ct = fillLifetime.Token;
            ct.ThrowIfCancellationRequested();

            string username = string.Empty;
            string password = string.Empty;
            Dictionary<string, string>? customFieldsMap = null;

            if (preset != FillPreset.TotpOnly)
            {
                var details = await session.Vault.GetLoginAsync(candidate.Entry.Id, ct);
                ct.ThrowIfCancellationRequested();
                username = details.Username;
                password = details.Password;
                if (details.CustomFields.Count > 0)
                {
                    customFieldsMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var cf in details.CustomFields)
                    {
                        if (!string.IsNullOrWhiteSpace(cf.Name) && !customFieldsMap.ContainsKey(cf.Name.Trim()))
                            customFieldsMap[cf.Name.Trim()] = cf.Value;
                    }
                }
            }

            string globalDefaultSeq = Edition.DefaultSequence(Preferences);
            string? ruleSequence = Edition.RuleSequence(candidate);
            var steps = await AutoTypeSequence.CompileAsync(
                preset,
                ruleSequence,
                autoSubmitByDefault: false,
                new ResolvedCredentials(
                    username,
                    password,
                    t => session.Vault.GetTotpAsync(candidate.Entry.Id, t),
                    customFieldsMap),
                ct,
                globalDefaultSeq);

            ct.ThrowIfCancellationRequested();
            if (!Platform.WindowPlatform.RestoreTargetWindow(target, pickerHwnd))
                throw new AutoTypeException(I18n.S("无法切回原目标窗口，请将光标重新放回输入框后再试。", "Could not restore focus to the target window. Click the input field and try again."));

            await Task.Delay(40, ct);
            await Platform.AutoTypeInjector.ExecuteAsync(
                target,
                steps,
                new AutoTypeExecutionOptions(
                    TabDelayMs: Preferences.Delay,
                    KeyPressIntervalMs: Preferences.KeyPressIntervalMs,
                    AbortOnUserInput: true),
                ct);

            if (rememberLocalExe && !target.Context.IsBrowser && !string.IsNullOrWhiteSpace(target.Context.ExecutablePath))
            {
                Preferences.Bindings[target.Context.ExecutablePath] = candidate.Entry.CompositeKey;
                try { Preferences.Save(); } catch { }
            }

            succeeded = true;

            string activeSeq = string.IsNullOrWhiteSpace(ruleSequence) ? globalDefaultSeq : ruleSequence;
            if (await Edition.TryHandoffTotpAsync(this, session, candidate.Entry, clipboard, preset, activeSeq, ct))
                return;
            if (ct.IsCancellationRequested) return;

            ReportStatus(I18n.Format("已完成向「{0}」的自动填充。", "Completed Auto-Type into '{0}'.", target.DisplayApp));
        }, reportBusy: true, waitForBackgroundSync: background != null, cancellationToken: fillLifetime.Token);
        return succeeded;
    }

    private async Task RunForAccountAsync(
        AccountSession session,
        Func<CancellationToken, Task> action,
        bool silentStatus = false,
        Action<Exception>? onError = null,
        bool countsAsActivity = true,
        bool reportBusy = false,
        bool waitForBackgroundSync = false,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested) return;
        try
        {
            var wait = waitForBackgroundSync ? TimeSpan.FromSeconds(2) : TimeSpan.Zero;
            if (!await session.OperationLock.WaitAsync(wait, cancellationToken))
            {
                if (reportBusy)
                    ReportStatus(I18n.S("保管库正在处理另一项操作，请稍后重试填充。", "The vault is busy with another operation. Retry Auto-Type shortly."));
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        session.IsBusy = true;
        if (countsAsActivity)
            TouchActivity();
        if (!silentStatus) ReportStatus(I18n.S("处理中…", "Working…"));
        StateChanged?.Invoke();

        CancellationToken token = session.LifetimeToken;
        try
        {
            await action(token);
            session.LastError = null;
        }
        catch (OperationCanceledException ex)
        {
            onError?.Invoke(ex);
            if (!token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                session.LastError = I18n.S("操作已取消或超时。", "Operation canceled or timed out.");
                ReportStatus(session.LastError);
            }
        }
        catch (ConcurrencyConflictException conflict)
        {
            onError?.Invoke(conflict);
            session.LastError = conflict.Message;
            ReportStatus(conflict.Message);
        }
        catch (VaultException vex)
        {
            onError?.Invoke(vex);
            if (!token.IsCancellationRequested)
            {
                session.LastError = vex.Message;
                ReportStatus(vex.Message);
            }
        }
        catch (AutoTypeException aex)
        {
            onError?.Invoke(aex);
            if (!token.IsCancellationRequested)
            {
                session.LastError = aex.Message;
                ReportStatus(aex.Message);
            }
        }
        catch (CoreException cex)
        {
            onError?.Invoke(cex);
            if (!token.IsCancellationRequested)
            {
                session.LastError = cex.Message;
                ReportStatus(cex.Message);
            }
        }
        catch (HttpRequestException hex)
        {
            onError?.Invoke(hex);
            if (!token.IsCancellationRequested)
            {
                session.LastError = I18n.S("网络连接失败，请检查网络或加速地址配置。", "Network error. Please check your connection or mirror URL.");
                ReportStatus(session.LastError);
            }
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
            if (!token.IsCancellationRequested)
            {
                session.LastError = I18n.Format("操作未能完成：{0}", "Operation failed: {0}", ex.Message);
                ReportStatus(session.LastError);
            }
        }
        finally
        {
            session.IsBusy = false;
            session.OperationLock.Release();
            if (!_disposed) StateChanged?.Invoke();
        }
    }

    public async Task RunExclusiveAsync(Func<CancellationToken, Task> action, bool silentStatus = false)
    {
        if (_disposed || IsBusy) return;
        Interlocked.Increment(ref _globalBusyCount);
        TouchActivity();
        if (!silentStatus) ReportStatus(I18n.S("处理中…", "Working…"));
        StateChanged?.Invoke();

        CancellationToken token = PrimaryAccount?.LifetimeToken ?? CancellationToken.None;
        try
        {
            await action(token);
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                ReportStatus(I18n.S("操作已取消或超时。", "Operation canceled or timed out."));
        }
        catch (ConcurrencyConflictException conflict)
        {
            ReportStatus(conflict.Message);
        }
        catch (VaultException vex)
        {
            if (!token.IsCancellationRequested)
                ReportStatus(vex.Message);
        }
        catch (AutoTypeException aex)
        {
            if (!token.IsCancellationRequested)
                ReportStatus(aex.Message);
        }
        catch (CoreException cex)
        {
            if (!token.IsCancellationRequested)
                ReportStatus(cex.Message);
        }
        catch (HttpRequestException)
        {
            if (!token.IsCancellationRequested)
                ReportStatus(I18n.S("网络连接失败，请检查网络或加速地址配置。", "Network error. Please check your connection or mirror URL."));
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                ReportStatus(I18n.Format("操作未能完成：{0}", "Operation failed: {0}", ex.Message));
        }
        finally
        {
            Interlocked.Decrement(ref _globalBusyCount);
            if (!_disposed) StateChanged?.Invoke();
        }
    }

    public void ReportStatus(string message)
    {
        _lastStatusMessage = message;
        StatusMessageChanged?.Invoke(message);
    }

    private async Task ReloadAccountEntriesCoreAsync(AccountSession session, CancellationToken token, bool emitEvents = true)
    {
        List<VaultFolder> folders = new();
        try
        {
            folders = await session.Vault.ListFoldersAsync(token);
        }
        catch { }

        var list = await session.Vault.ListAsync(token);
        token.ThrowIfCancellationRequested();

        lock (_snapshotLock)
        {
            session.ApplyEntriesAndFolders(list, folders);
        }

        if (emitEvents)
        {
            RebuildAggregatedSnapshots(bumpVersion: true);
            _syncWatch.Restart();
            VaultDataReloaded?.Invoke();
        }
    }

    internal async Task PrepareForExitAsync()
    {
        try { await ClipboardGuard.ClearForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        QuickUnlock.WipeMemoryCache();
        _idleTimer.Stop();
        foreach (var acc in _accounts)
        {
            acc.Dispose();
        }
        ClipboardGuard.Dispose();
        Platform.Dispose();
    }
}
