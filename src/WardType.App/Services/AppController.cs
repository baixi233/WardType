using System.Globalization;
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

internal enum AutoTypeResult { Failed, Completed, TotpCopied }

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
    private bool _hotkeyWarningShown;
    private bool _backgroundSyncFailureNotified;
    private bool _lastAutoTypeStartedTyping;
    private readonly INoticeSink? _notices;
    private long _vaultDataVersion;
    private long _vaultLockGeneration;
    private string _lastStatusMessage = string.Empty;
    private IReadOnlyList<string> _invalidLanguagePackFiles = [];
    private string? _languagePackReadError;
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
        string? customDataDirectory = null,
        INoticeSink? notices = null)
        : this(customPlatform, customVault, customPreferences, customVaultFactory, customDataDirectory, null, notices)
    {
    }

    internal AppController(
        PlatformServices? customPlatform, IVault? customVault, Preferences? customPreferences,
        Func<AccountProfile, string?, IVault>? customVaultFactory, string? customDataDirectory,
        AppEdition? edition, INoticeSink? notices = null)
    {
        _notices = notices;
        _dataDirectory = string.IsNullOrWhiteSpace(customDataDirectory)
            ? Preferences.DataDirectory
            : customDataDirectory;
        _customVaultFactory = customVaultFactory;
        Edition = edition ?? AppEdition.Create(_dataDirectory);

        if (customVault == null && customVaultFactory == null)
        {
            Preferences.MigrateLegacySingleAccountIfNeeded(_dataDirectory);
        }

        Preferences = customPreferences ?? Preferences.Load(SettingsFilePath);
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

        if (Directory.Exists(LocalesDirectory))
            LoadLanguagePacks(notify: false);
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

        RefreshAccountAggregates();

        Platform.HotkeyService.HotkeyPressed += () =>
            Dispatcher.UIThread.Post(() => QuickAccessRequested?.Invoke());

        Platform.SessionMonitor.SessionLockedOrSuspended += () =>
            Dispatcher.UIThread.Post(() =>
            {
                if (Preferences.IsNeverLockEnabled)
                    return;
                string locked = I18n.Get("vault.system_locked_or_suspended_vault_locked_automatically");
                LockVault(locked);
                _notices?.ShowWhenUnattended(locked, NoticeLevel.Info);
            });

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _idleTimer.Tick += (_, _) =>
        {
            if (IsUnlocked && Preferences.AutoLockMinutes > 0 &&
                _activityWatch.Elapsed >= TimeSpan.FromMinutes(Preferences.AutoLockMinutes))
            {
                string locked = I18n.Get("vault.vault_auto_locked_due_inactivity");
                LockVault(locked);
                _notices?.ShowWhenUnattended(locked, NoticeLevel.Info);
                return;
            }

            if (IsUnlocked && !IsBusy && Edition.ShouldSyncInBackground(Preferences, _syncWatch.Elapsed))
            {
                _ = TrySilentBackgroundSyncSafeAsync();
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

    internal string SettingsFilePath => Path.Combine(_dataDirectory, "settings.json");

    public bool SavePreferences()
    {
        try
        {
            Preferences.Save(SettingsFilePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportStatus(I18n.Get("settings.could_not_save"));
            return false;
        }
    }

    public void SetPrivateCliMode(bool enabled)
    {
        bool previous = Preferences.UsePrivateCliPipe;
        if (previous == enabled) return;
        Preferences.UsePrivateCliPipe = enabled;
        foreach (var account in _accounts)
        {
            if (account.Vault is BitwardenCliVault vault)
                vault.SetPrivatePipeEnabled(enabled);
        }
        if (!SavePreferences())
        {
            Preferences.UsePrivateCliPipe = previous;
            foreach (var account in _accounts)
            {
                if (account.Vault is BitwardenCliVault vault)
                    vault.SetPrivatePipeEnabled(previous);
            }
            RaiseStateChanged();
        }
    }

    private AccountSession CreateSession(AccountProfile profile, IVault? vault = null) =>
        new(profile, vault ?? CreateVaultForProfile(profile),
            new SavedCredentialStore(Preferences.GetAccountDirectory(profile.Id, _dataDirectory)),
            _snapshotLock)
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
        RaiseStateChanged();
        UpdateCheckChanged?.Invoke();
        if (IsProActive && _accounts.Count > 1)
            await InitializeStatusAsync();
        return true;
    }

    public IReadOnlyList<AccountSession> Accounts => _accounts;
    public IReadOnlyList<AccountProfile> AccountProfiles => Preferences.Accounts;
    public AccountSession? PrimaryAccount => _accounts.Count > 0 ? _accounts[0] : null;
    public SavedCredentialStore? SavedCredentials => PrimaryAccount?.SavedCredentials;

    // Derived account state is recomputed once per StateChanged instead of on every UI read
    // (the shell reads these dozens of times per render). IsBusy/IsUnlocked stay live because
    // they gate safety-sensitive actions.
    private volatile IReadOnlyList<AccountSession> _unlockedAccounts = Array.Empty<AccountSession>();
    private volatile IReadOnlyList<AccountSession> _lockedSignedInAccounts = Array.Empty<AccountSession>();
    private int _signedInAccountCount;
    private int _unlockedAccountCount;
    private bool _hasMultipleAccounts;

    public bool HasMultipleAccounts => _hasMultipleAccounts;
    public int SignedInAccountCount => Volatile.Read(ref _signedInAccountCount);
    public int UnlockedAccountCount => Volatile.Read(ref _unlockedAccountCount);
    public IReadOnlyList<AccountSession> UnlockedAccounts => _unlockedAccounts;
    public IReadOnlyList<AccountSession> LockedSignedInAccounts => _lockedSignedInAccounts;
    public bool AreAllSignedInUnlocked => SignedInAccountCount > 0 && UnlockedAccountCount >= SignedInAccountCount;

    private void RefreshAccountAggregates()
    {
        int signedIn = 0;
        var unlocked = new List<AccountSession>();
        var locked = new List<AccountSession>();
        foreach (var account in _accounts)
        {
            bool isSignedIn = account.Status == VaultStatus.SignedIn;
            if (isSignedIn) signedIn++;
            if (account.IsUnlocked)
                unlocked.Add(account);
            else if (isSignedIn)
                locked.Add(account);
        }

        _signedInAccountCount = signedIn;
        _unlockedAccountCount = unlocked.Count;
        _unlockedAccounts = unlocked;
        _lockedSignedInAccounts = locked;
        _hasMultipleAccounts = _accounts.Count > 1;
    }

    private void RaiseStateChanged()
    {
        RefreshAccountAggregates();
        StateChanged?.Invoke();
    }

    public bool IsBusy => Volatile.Read(ref _globalBusyCount) > 0 || _accounts.Any(a => a.IsBusy);
    public bool IsForegroundBusy => Volatile.Read(ref _globalBusyCount) > 0 || _accounts.Any(a => a.IsForegroundBusy);
    public bool IsInitializing => _initializing;
    public bool IsUnlocked => _accounts.Any(a => a.IsUnlocked);
    public long VaultDataVersion => _vaultDataVersion;
    internal TimeSpan InactivityElapsed => _activityWatch.Elapsed;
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
        RaiseStateChanged();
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
        RaiseStateChanged();
    }

    private void SaveAccountProfileSettings()
    {
        try { Preferences.Save(SettingsFilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new VaultException(I18n.Get("pro.could_not_save_account_settings_close_any_app"), ex);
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
            Preferences.Save(SettingsFilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!Preferences.Accounts.Contains(profile))
                Preferences.Accounts.Insert(index, profile);
            Preferences.Normalize();
            ReportStatus(I18n.Get("accounts.could_not_remove_vaults_local_profile_or_data"));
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
        ReportStatus(I18n.Format("accounts.removed_vault", profile.GetDisplayLabel()));
        RaiseStateChanged();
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
        if (!_hotkeyAvailable && !_hotkeyWarningShown)
        {
            // The shell can be reopened many times; warn once until the hotkey works again.
            _hotkeyWarningShown = true;
            _notices?.Show(I18n.Get("shortcuts.default_global_shortcut_currently_occupied"), NoticeLevel.Warning);
        }
        else if (_hotkeyAvailable)
        {
            _hotkeyWarningShown = false;
        }
        RaiseStateChanged();
    }

    public bool TryChangeGlobalHotkey(HotkeyModifiers modifiers, uint virtualKey)
    {
        if (modifiers == HotkeyModifiers.None || virtualKey == 0)
            return false;

        if (!Platform.HotkeyService.TryRegister(modifiers, virtualKey))
        {
            _hotkeyAvailable = Platform.HotkeyService.IsRegistered;
            RaiseStateChanged();
            return false;
        }

        var previousModifiers = Preferences.Modifiers;
        uint previousVirtualKey = Preferences.HotkeyVirtualKey;
        Preferences.SetGlobalHotkey(modifiers, virtualKey);
        if (!SavePreferences())
        {
            Preferences.SetGlobalHotkey(previousModifiers, previousVirtualKey);
            Platform.HotkeyService.TryRegister(previousModifiers, previousVirtualKey);
            _hotkeyAvailable = Platform.HotkeyService.IsRegistered;
            RaiseStateChanged();
            return false;
        }
        _hotkeyAvailable = true;
        _hotkeyWarningShown = false;
        ReportStatus(I18n.Format("vault.global_shortcut_updated_to", Preferences.HotkeyLabel));
        RaiseStateChanged();
        return true;
    }

    public bool TryChangeShortcut(string actionId, HotkeyModifiers modifiers, uint virtualKey, out string? errorMessage)
    {
        errorMessage = null;
        var def = ShortcutCatalog.Find(actionId);
        if (def == null)
        {
            errorMessage = I18n.Get("vault.unknown_shortcut_action");
            return false;
        }

        if (modifiers == HotkeyModifiers.None || virtualKey == 0)
        {
            errorMessage = I18n.Get("shortcuts.modifier_required");
            return false;
        }

        string label = Preferences.FormatHotkey(modifiers, virtualKey);

        if (def.Scope == ShortcutScope.Global)
        {
            if (TryChangeGlobalHotkey(modifiers, virtualKey))
                return true;

            errorMessage = string.Equals(_lastStatusMessage, I18n.Get("settings.could_not_save"), StringComparison.Ordinal)
                ? _lastStatusMessage
                : I18n.Format(
                    "shortcuts.global.previous_shortcut_retained",
                    label,
                    Preferences.HotkeyLabel);
            return false;
        }

        var conflict = Preferences.FindConflictingShortcut(actionId, modifiers, virtualKey);
        if (conflict != null)
        {
            errorMessage = I18n.Format(
                "vault.shortcut_conflicts_same_scope_choose_another_combination",
                label,
                conflict.DisplayTitle);
            return false;
        }

        var previousBinding = Preferences.GetShortcut(actionId);
        Preferences.SetAppShortcut(actionId, modifiers, virtualKey);
        if (!SavePreferences())
        {
            Preferences.SetAppShortcut(actionId, previousBinding.Modifiers, previousBinding.VirtualKey);
            errorMessage = _lastStatusMessage;
            RaiseStateChanged();
            return false;
        }
        ReportStatus(I18n.Format("vault.updated_shortcut_to", def.DisplayTitle, label));
        RaiseStateChanged();
        return true;
    }

    public bool TryResetShortcut(string actionId, out string? errorMessage)
    {
        errorMessage = null;
        var def = ShortcutCatalog.Find(actionId);
        if (def == null) return false;

        var binding = def.DefaultBinding;
        return TryChangeShortcut(actionId, binding.Modifiers, binding.VirtualKey, out errorMessage);
    }

    public bool ResetAllShortcuts(out string? warningMessage)
    {
        warningMessage = null;
        Preferences.ResetAllAppShortcuts();

        var globalDefault = ShortcutCatalog.GlobalQuickAccess.DefaultBinding;
        bool globalOk = TryChangeGlobalHotkey(globalDefault.Modifiers, globalDefault.VirtualKey);
        if (!globalOk)
        {
            bool clearedShortcutsSaved = SavePreferences();
            warningMessage = clearedShortcutsSaved
                ? I18n.Format(
                    "shortcuts.reset_global_conflict",
                    globalDefault.FormatLabel())
                : _lastStatusMessage;
            if (clearedShortcutsSaved)
                ReportStatus(warningMessage);
            RaiseStateChanged();
            return false;
        }

        ReportStatus(I18n.Get("shortcuts.all_shortcuts_have_been_restored_defaults"));
        RaiseStateChanged();
        return true;
    }

    public bool ChangeLanguage(string languageCode)
    {
        string previous = Preferences.Language;
        Preferences.Language = I18n.NormalizeCode(languageCode);
        if (!SavePreferences())
        {
            Preferences.Language = previous;
            RaiseStateChanged();
            return false;
        }
        I18n.Configure(Preferences.Language, forceNotify: true);
        RaiseStateChanged();
        return true;
    }

    public bool ChangeTheme(string themeMode)
    {
        string previous = Preferences.ThemeMode;
        Preferences.ThemeMode = themeMode;
        if (!SavePreferences())
        {
            Preferences.ThemeMode = previous;
            RaiseStateChanged();
            return false;
        }
        UiPalette.ApplyTheme(Preferences.ThemeMode);
        RaiseStateChanged();
        return true;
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
            try { SavePreferences(); } catch { }

            if (silent && result.HasUpdate && result.LatestRelease != null)
            {
                _notices?.Show(
                    I18n.Format(
                        "updates.update_available_wardtype_v_current_v",
                        result.LatestRelease.Version,
                        result.CurrentVersion),
                    NoticeLevel.Info);
            }

            if (!silent)
            {
                if (result.HasUpdate && result.LatestRelease != null)
                {
                    ReportStatus(I18n.Format(
                        "updates.new_wardtype_update_available_v_current_v",
                        result.LatestRelease.Version,
                        result.CurrentVersion));
                }
                else if (result.LatestRelease == null)
                {
                    ReportStatus(I18n.Get("updates.no_versions_have_been_published_on_github_releases"));
                }
                else
                {
                    ReportStatus(I18n.Format(
                        "updates.wardtype_v_up_date",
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
                ReportStatus(I18n.Format("updates.update_check_failed", ex.Message));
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
            Preferences.Save(SettingsFilePath);
        }
        catch
        {
            Preferences.DefaultFillPreset = previous;
            Preferences.AutoSubmitEnter = previous == FillPreset.FillAndSubmit;
            throw;
        }
    }

    public bool SetAutoLockPolicy(int minutes)
    {
        int normalized = minutes == Preferences.AutoLockNever
            ? Preferences.AutoLockNever
            : Math.Clamp(minutes, 0, 240);
        if (normalized == Preferences.AutoLockMinutes)
            return false;

        int previous = Preferences.AutoLockMinutes;
        Preferences.AutoLockMinutes = normalized;
        try
        {
            Preferences.Save(SettingsFilePath);
        }
        catch
        {
            Preferences.AutoLockMinutes = previous;
            throw;
        }

        TouchActivity();
        return true;
    }

    public string BuildRedactedDiagnosticReport()
    {
        var asmVer = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";
        var sb = new StringBuilder();
        sb.AppendLine("=== WardType Redacted Diagnostics ===");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"AppVersion: {asmVer}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Runtime: {RuntimeInformation.FrameworkDescription}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Elevated: {StartupAndElevationService.IsRunningAsAdministrator}"));
        if (OperatingSystem.IsMacOS())
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"MacAccessibilityTrusted: {MacOsWindowPlatform.IsAccessibilityTrusted()}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"AutoStart: {StartupAndElevationService.IsAutoStartEnabled()}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Language: config={Preferences.Language}, active={I18n.ActiveCode}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"ThemeMode: {Preferences.ThemeMode} (isDark={UiPalette.IsDarkMode})"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"CliConfigured: {!string.IsNullOrEmpty(_cliPath)}, Version={_coreVersion?.ToString() ?? "N/A"}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Accounts: total={_accounts.Count}, signedIn={SignedInAccountCount}, unlocked={UnlockedAccountCount}, entries={Entries.Count}, folders={Folders.Count}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"CustomMirrorConfigured: {!string.IsNullOrEmpty(Preferences.GitHubMirror)}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"AutoLockMinutes: {Preferences.AutoLockMinutes}, AutoSyncMinutes: {Preferences.AutoSyncMinutes}, ClipboardClearSeconds: {Preferences.ClipboardClearSeconds}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"TabDelayMs: {Preferences.Delay}, CharIntervalMs: {Preferences.KeyPressIntervalMs}, DefaultFillMode: {Preferences.EffectiveDefaultFillPreset}, CopyTotpAfterFill: {Preferences.CopyTotpAfterAutofill}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Hotkey: {Preferences.HotkeyLabel} (registered={_hotkeyAvailable})"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"QuickUnlock: pin={QuickUnlock.HasPinConfigured} (accounts={QuickUnlock.EnrolledAccountCount}), savedCreds={_accounts.Count(a => a.SavedCredentials.HasSavedCredentials)}"));

        string logTail = DiagnosticsLog.Default.Tail();
        if (logTail.Length > 0)
        {
            sb.AppendLine("=== Recent log (last 40 lines) ===");
            sb.AppendLine(logTail);
        }
        return sb.ToString();
    }

    internal string LocalesDirectory => Path.Combine(_dataDirectory, "locales");

    internal string? LanguagePackWarning => _languagePackReadError != null
        ? I18n.Format("settings.language_packs.read_failed", _languagePackReadError)
        : _invalidLanguagePackFiles.Count > 0
            ? I18n.Format("settings.language_packs.invalid_files", string.Join(", ", _invalidLanguagePackFiles))
            : null;

    public int ReloadExternalLanguagePacks()
    {
        int count = LoadLanguagePacks(notify: true);
        ReportStatus(LanguagePackWarning ?? (count > 0
            ? I18n.Format("settings.language_packs.loaded_count", count)
            : I18n.Get("settings.language_packs.no_external_packs")));
        RaiseStateChanged();
        return count;
    }

    public int ExportTemplateLanguagePacks()
    {
        int count = I18n.ExportDefaultLanguagePacks(LocalesDirectory).Count;
        ReportStatus(count == 0
            ? I18n.Get("settings.language_packs.templates_already_exist")
            : I18n.Format("settings.language_packs.exported_templates", count, LocalesDirectory));
        RaiseStateChanged();
        return count;
    }

    private int LoadLanguagePacks(bool notify)
    {
        try
        {
            var result = I18n.LoadExternalLanguagePacks(LocalesDirectory, notify);
            _invalidLanguagePackFiles = result.InvalidFiles;
            _languagePackReadError = null;
            return result.LoadedCount;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _languagePackReadError = ex.Message;
            _invalidLanguagePackFiles = [];
            return 0;
        }
    }

    // =========================================================================
    // Initialization & Parallel Status Check
    // =========================================================================
    private Task? _startupInitialization;

    /// <summary>
    /// Runs the startup CLI/session check exactly once, from whichever gets there first: the app shell
    /// (so a tray-only launch still validates the CLI and reads the vault state without any window) or
    /// the main window's first open.
    /// </summary>
    public Task EnsureStartupInitializedAsync()
    {
        _startupInitialization ??= RunStartupInitializationAsync();
        return _startupInitialization;
    }

    private async Task RunStartupInitializationAsync()
    {
        try
        {
            await InitializeStatusAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Startup must never surface an unobserved task exception; windows report failures inline.
            Debug.WriteLine($"Startup initialization failed: {ex}");
        }
    }

    public async Task InitializeStatusAsync()
    {
        if (_pendingCliCandidates.Count == 0 && string.IsNullOrEmpty(_cliPath) && _customVaultFactory == null &&
            (PrimaryAccount == null || PrimaryAccount.Vault is BitwardenCliVault))
        {
            _initializing = false;
            foreach (var acc in _accounts) acc.Status = VaultStatus.Unknown;
            ReportStatus(I18n.Get("vault.welcome_open_core_cli_download_or_select_bw"));
            RaiseStateChanged();
            return;
        }

        _initializing = true;
        ReportStatus(I18n.Get("settings.checking_bitwarden_cli_vault_session"));
        RaiseStateChanged();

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
                        var version = await CoreManager.ValidateExecutableVersionAsync(
                            candidate.FilePath, candidate.ExpectedVersion, token, Platform.SignatureVerifier);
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
                    if (_cliPath == null && firstError != null) ReportStatus(firstError.Message);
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
                ReportStatus(I18n.Get("onboarding.cli_ready"));
            }
            else if (QuickUnlock.HasPinConfigured)
            {
                ReportStatus(HasMultipleAccounts
                    ? I18n.Format("accounts.connected_vaults_enter_quick_pin_unlock_all_parallel", SignedInAccountCount)
                    : I18n.Get("settings.account_connected_enter_quick_pin_or_master_password"));
            }
            else
            {
                ReportStatus(HasMultipleAccounts
                    ? I18n.Format("accounts.unlock_selected_vault_hint", SignedInAccountCount)
                    : I18n.Get("settings.account_connected_enter_master_password_unlock"));
            }
        }
        finally
        {
            _initializing = false;
            if (!_disposed) RaiseStateChanged();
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

            ReportStatus(I18n.Get("vault.configuring_server_verifying_credentials_bitwarden_cli"));
            session.Profile.Server = credentials.Server.Trim().TrimEnd('/');
            if (ReferenceEquals(session, PrimaryAccount))
                Preferences.Server = session.Profile.Server;
            Preferences.Save(SettingsFilePath);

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
                    throw new VaultException(I18n.Get("pro.signed_but_encrypted_login_details_could_not_be"));
                }
            }

            ok = true;
            bool pinRefreshed = TryAutoRefreshQuickPinWithUnlockedSessions();
            ReportStatus(HasMultipleAccounts
                ? (pinRefreshed
                    ? I18n.Format("accounts.quick_pin_unlock_synced", session.DisplayLabel, Entries.Count)
                    : I18n.Format("accounts.connected_and_unlocked_items_total", session.DisplayLabel, session.Entries.Count, Entries.Count))
                : I18n.Format("vault.account_connected_and_unlocked_logins", Entries.Count));
        }, reportBusy: true, waitForBackgroundSync: true);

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
            ReportStatus(I18n.Get("vault.complete_sign_official_bitwarden_cli_terminal_window"));
            await session.Vault.SignInAsync(token);
            session.Status = await session.Vault.StatusAsync(token);
            ReportStatus(session.Status == VaultStatus.SignedIn
                ? I18n.Get("vault.signed_unlock_vault")
                : I18n.Get("vault.sign_in_was_not_completed"));
        }, reportBusy: true, waitForBackgroundSync: true);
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
                    ? I18n.Format("accounts.unlocked_quick_pin_session_updated_total_logins", session.DisplayLabel, Entries.Count)
                    : I18n.Format("accounts.unlocked_items_total", session.DisplayLabel, session.Entries.Count, Entries.Count))
                : I18n.Format("vault.vault_unlocked_logins", Entries.Count));
        }, reportBusy: true, waitForBackgroundSync: true);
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
            RaiseStateChanged();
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
            ReportStatus(I18n.Get("accounts.all_enrolled_vaults_are_already_unlocked"));
            return true;
        }

        if (targets.Count == 0)
        {
            ReportStatus(I18n.Get("accounts.quick_pin_does_not_cover_current_account_s"));
            return false;
        }

        Interlocked.Increment(ref _globalBusyCount);
        RaiseStateChanged();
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
                acc.IsForegroundBusy = true;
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
                    acc.IsForegroundBusy = false;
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
                        "accounts.unlocked_vault_s_quick_pin_session_expired_unlock",
                        unlockedNow,
                        string.Join(" / ", failedLabels)));
                }
                else
                {
                    ReportStatus(unlockedNow > 1
                        ? I18n.Format("accounts.unlocked_vaults_parallel_quick_pin_logins", unlockedNow, Entries.Count)
                        : I18n.Get("vault.vault_unlocked_with_quick_pin"));
                }
                return true;
            }

            ReportStatus(firstFailureMsg ?? I18n.Get("accounts.quick_pin_session_expired_unlock_master_password"));
            if (!QuickUnlock.HasPinConfigured && firstFailureMsg != null)
                _notices?.Show(firstFailureMsg, NoticeLevel.Error);
            return false;
        }
        finally
        {
            Interlocked.Decrement(ref _globalBusyCount);
            if (!_disposed) RaiseStateChanged();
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
            throw new VaultException(I18n.Get("accounts.unlock_at_least_one_vault_before_setting_quick"));

        QuickUnlock.EnrollPin(pin, sessions);
        ReportStatus(sessions.Count > 1
            ? I18n.Format("accounts.local_quick_pin_enabled_covers_unlocked_vaults_one", sessions.Count)
            : I18n.Get("vault.local_quick_pin_enabled"));
        RaiseStateChanged();
    }

    public bool ClearQuickPin()
    {
        bool cleared = QuickUnlock.TryClearPin();
        if (!cleared)
            ReportStatus(PinCleanupError);
        RaiseStateChanged();
        return cleared;
    }

    private static string PinCleanupError =>
        I18n.Get("vault.could_not_clear_local_quick_pin_file_check");

    private static string CredentialCleanupError =>
        I18n.Get("pro.could_not_clear_saved_login_information_close_any");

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
        ReportStatus(reason ?? I18n.Format("accounts.vault_locked", session.DisplayLabel));
        VaultDataReloaded?.Invoke();
        if (!IsUnlocked)
        {
            QuickUnlock.WipeMemoryCache();
            VaultLocked?.Invoke();
        }
        RaiseStateChanged();
    }

    public void LockVault(string? reason = null)
    {
        _ = ClipboardGuard.ScrubImmediatelyAsync();
        if (!IsUnlocked && !IsBusy && AccountStatus != VaultStatus.SignedIn)
            return;

        Interlocked.Increment(ref _vaultLockGeneration);
        reason ??= I18n.Get("vault.vault_locked");
        QuickUnlock.WipeMemoryCache();
        foreach (var acc in _accounts) acc.Lock();
        foreach (var acc in _accounts) AccountLocked?.Invoke(acc.Id);
        RebuildAggregatedSnapshots(bumpVersion: true);

        ReportStatus(reason);
        VaultLocked?.Invoke();
        VaultDataReloaded?.Invoke();
        RaiseStateChanged();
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
            Preferences.Save(SettingsFilePath);

            string message = !isOnlyProfile
                ? I18n.Format("accounts.signed_out_cleared_its_saved_credentials", profile.GetDisplayLabel())
                : I18n.Get("settings.signed_out_cleared_saved_local_credentials_quick_pin");
            if (!isOnlyProfile && hadPin && !QuickUnlock.HasPinConfigured)
                message += " " + I18n.Get("accounts.set_up_quick_pin_again_remaining_accounts");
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
        RaiseStateChanged();

        await RunForAccountAsync(session, SignOutAsync);
        VaultDataReloaded?.Invoke();
        if (!IsUnlocked)
            QuickUnlock.WipeMemoryCache();
        return signedOut;
    }

    public async Task ResetApplicationAsync(bool deleteDownloadedCores)
    {
        if (_disposed) return;
        // Atomically reserve the global busy slot so no concurrent foreground/background op races into Dispose().
        if (Interlocked.Increment(ref _globalBusyCount) != 1 || _accounts.Any(a => a.IsBusy))
        {
            Interlocked.Decrement(ref _globalBusyCount);
            ReportStatus(I18n.Get("accounts.vault_busy_another_operation_retry_auto_type_shortly"));
            return;
        }

        RaiseStateChanged();

        try
        {
            if (!QuickUnlock.TryClearPin())
            {
                ReportStatus(PinCleanupError);
                return;
            }
            // Include the legacy root credential if an earlier migration left it behind.
            if (!new SavedCredentialStore(_dataDirectory).TryClear())
            {
                ReportStatus(CredentialCleanupError);
                return;
            }

            LockVault(I18n.Get("settings.resetting_application"));
            foreach (var acc in _accounts)
            {
                if (acc.Status == VaultStatus.SignedIn && !string.IsNullOrEmpty(_cliPath))
                {
                    try { await acc.Vault.LogoutAsync(acc.LifetimeToken); } catch { }
                }
                acc.Status = VaultStatus.SignedOut;
                acc.LastError = null;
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
            Preferences.Save(SettingsFilePath);

            RebuildAggregatedSnapshots(bumpVersion: true);

            I18n.Configure(Preferences.Language, forceNotify: true);
            UI.UiPalette.ApplyTheme(Preferences.ThemeMode);
            _hotkeyAvailable = Platform.HotkeyService.TryRegister(Preferences.Modifiers, Preferences.HotkeyVirtualKey);

            VaultDataReloaded?.Invoke();
            ReportStatus(deleteDownloadedCores
                ? I18n.Get("settings.reset_complete_with_cli")
                : I18n.Get("settings.reset_complete_keep_cli"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportStatus(I18n.Get("pro.reset_could_not_finish_close_any_app_using"));
        }
        finally
        {
            Interlocked.Decrement(ref _globalBusyCount);
            if (!_disposed) RaiseStateChanged();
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

    private async Task TrySilentBackgroundSyncSafeAsync()
    {
        try
        {
            await TrySilentBackgroundSyncAsync();
        }
        catch (OperationCanceledException)
        {
            // Expected when the vault locks or the app exits mid-sync.
        }
        catch (Exception ex)
        {
            // Scheduled background work must never surface as an unobserved task exception.
            Debug.WriteLine($"Background sync failed: {ex}");
            if (!_backgroundSyncFailureNotified)
            {
                // A recurring failure must not turn into a toast every interval; the next success
                // re-arms the warning.
                _backgroundSyncFailureNotified = true;
                _notices?.ShowWhenUnattended(I18n.Format("vault.failed_to_sync", "WardType"), NoticeLevel.Warning);
            }
        }
    }

    public Task SyncVaultAsync() => SyncVaultInternalAsync(silentStatus: false);

    public async Task SyncAccountAsync(string accountId)
    {
        var session = FindAccount(accountId);
        if (session == null || !session.IsUnlocked) return;

        await RunForAccountAsync(session, async token =>
        {
            ReportStatus(I18n.Format("accounts.syncing", session.DisplayLabel));
            await session.Vault.SyncAsync(token);
            await ReloadAccountEntriesCoreAsync(session, token);
            ReportStatus(I18n.Format("accounts.sync_complete_items_total", session.DisplayLabel, session.Entries.Count, Entries.Count));
        }, reportBusy: true, waitForBackgroundSync: true);
    }

    private async Task SyncVaultInternalAsync(bool silentStatus)
    {
        var unlocked = UnlockedAccounts;
        if (unlocked.Count == 0 || _disposed) return;

        if (!silentStatus)
            ReportStatus(I18n.Get("vault.syncing_vault_with_server"));

        int succeeded = 0;
        var failedLabels = new List<string>();

        await Edition.RunAcrossAccountsAsync(unlocked, acc => RunForAccountAsync(acc, async token =>
        {
            using var background = silentStatus ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
            if (silentStatus) acc.BackgroundSync = background;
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
                if (silentStatus) acc.BackgroundSync = null;
            }
        }, silentStatus: true, onError: _ =>
        {
            lock (failedLabels) failedLabels.Add(acc.DisplayLabel);
        }, countsAsActivity: !silentStatus, reportBusy: !silentStatus, waitForBackgroundSync: !silentStatus, isBackgroundSync: silentStatus));

        _syncWatch.Restart();
        if (failedLabels.Count == 0)
            _backgroundSyncFailureNotified = false;

        // A silent sync never throws on a server error; it collects failed accounts instead.
        if (silentStatus && failedLabels.Count > 0 && !_backgroundSyncFailureNotified)
        {
            _backgroundSyncFailureNotified = true;
            _notices?.ShowWhenUnattended(
                I18n.Format("vault.failed_to_sync", string.Join(" / ", failedLabels)),
                NoticeLevel.Warning);
        }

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
                    "accounts.synced_vault_s_logins_failed_sync",
                    succeeded,
                    Entries.Count,
                    string.Join(" / ", failedLabels)));
            }
            else if (succeeded > 0 && failedLabels.Count == 0)
            {
                ReportStatus(I18n.Format(
                    "vault.synced_vault_s_logins", succeeded, unlocked.Count, Entries.Count));
            }
            else if (failedLabels.Count > 0)
            {
                ReportStatus(I18n.Format("vault.failed_to_sync", string.Join(" / ", failedLabels)));
            }
            else
            {
                ReportStatus(I18n.Get("vault.no_vaults_synced_try_again_when_vault_unlocked"));
            }
        }
        RaiseStateChanged();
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
            ReportStatus(I18n.Get("accounts.encrypting_and_saving_item"));
            saved = await session.Vault.SaveAsync(id, details, revision, token);
            saved.AccountId = session.Id;
            ApplySavedEntry(session, saved);
            ReportStatus(I18n.Get("accounts.item_saved_to_vault"));
        }, reportBusy: true, waitForBackgroundSync: true);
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
            ReportStatus(I18n.Get("vault.syncing_latest_item_merging_desktop_rules"));
            updated = await session.Vault.MutateDesktopRulesAsync(entryId, toAdd, rawUrisToRemove, token);
            updated.AccountId = session.Id;
            ApplySavedEntry(session, updated);
            ReportStatus(I18n.Get("vault.desktop_auto_type_rules_updated_synced"));
        }, reportBusy: true, waitForBackgroundSync: true);
        return updated;
    }

    public async Task<bool> TrashEntryAsync(LoginSummary entry)
    {
        var session = ResolveAccountOrPrimary(entry.AccountId);
        if (session == null) return false;
        bool trashed = false;
        await RunForAccountAsync(session, async token =>
        {
            await session.Vault.TrashAsync(entry.Id, token);
            lock (_snapshotLock)
            {
                session.Entries.RemoveAll(x => string.Equals(x.Id, entry.Id, StringComparison.Ordinal));
            }
            RebuildAggregatedSnapshots(bumpVersion: true);
            VaultDataReloaded?.Invoke();
            ReportStatus(I18n.Format("vault.moved_to_trash", entry.Name));
            trashed = true;
        }, reportBusy: true, waitForBackgroundSync: true);
        return trashed;
    }

    public async Task ActivateCoreAsync(string exePath, Version? expectedVersion)
    {
        string expectedName = BitwardenCliVault.CliExecutableName;
        if (!File.Exists(exePath) || !string.Equals(Path.GetFileName(exePath), expectedName, StringComparison.OrdinalIgnoreCase))
            throw new CoreException(I18n.Format("vault.please_select_a_valid_file", expectedName));

        var actualVersion = await CoreManager.ValidateExecutableVersionAsync(
            exePath,
            expectedVersion,
            PrimaryAccount?.LifetimeToken ?? CancellationToken.None,
            Platform.SignatureVerifier);

        if (_disposed) return;

        var acquiredLocks = new List<AccountSession>();
        Interlocked.Increment(ref _globalBusyCount);
        RaiseStateChanged();
        try
        {
            foreach (var acc in _accounts.ToArray())
            {
                CancelBackgroundSyncSafely(acc);
                if (!await acc.OperationLock.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None))
                    throw new CoreException(I18n.Get("accounts.vault_busy_another_operation_retry_auto_type_shortly"));
                acquiredLocks.Add(acc);
            }

            string? previousCli = Preferences.Cli;
            Preferences.Cli = exePath;
            try
            {
                Preferences.Save(SettingsFilePath);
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
                RaiseStateChanged();
            }

            foreach (var acc in _accounts)
            {
                try { acc.Status = await acc.Vault.StatusAsync(acc.LifetimeToken); }
                catch { acc.Status = VaultStatus.Unknown; }
            }

            RebuildAggregatedSnapshots(bumpVersion: true);
            ReportStatus(I18n.Format("vault.activated_bitwarden_cli_v", actualVersion));
            VaultDataReloaded?.Invoke();
        }
        finally
        {
            foreach (var acc in acquiredLocks)
            {
                try { acc.OperationLock.Release(); } catch (ObjectDisposedException) { }
            }
            Interlocked.Decrement(ref _globalBusyCount);
            if (!_disposed) RaiseStateChanged();
        }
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

    /// <summary>True when the last fill reached its first step, so a failure left partial input behind.</summary>
    internal bool LastAutoTypeStartedTyping => _lastAutoTypeStartedTyping;

    internal async Task<AutoTypeResult> PerformAutoTypeAsync(
        CapturedWindowTarget target,
        RankedCandidate candidate,
        FillPreset preset,
        bool rememberLocalExe,
        nint? pickerHwnd,
        CancellationToken externalCancel,
        IClipboard? clipboard = null)
    {
        _lastAutoTypeStartedTyping = false;
        if (_disposed || externalCancel.IsCancellationRequested) return AutoTypeResult.Failed;
        var session = ResolveAccountOrPrimary(candidate.Entry.AccountId);
        if (session?.IsUnlocked != true) return AutoTypeResult.Failed;
        var result = AutoTypeResult.Failed;
        using var fillLifetime = CancellationTokenSource.CreateLinkedTokenSource(session.LifetimeToken, externalCancel);
        bool hadBackgroundSync = session.BackgroundSync != null;
        CancelBackgroundSyncSafely(session);
        bool typingStarted = false;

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
            if (!await Platform.WindowPlatform.RestoreTargetWindowAsync(target, pickerHwnd, ct))
                throw new AutoTypeException(I18n.Get("vault.could_not_restore_focus_target_window_click_input"));

            await Task.Delay(40, ct);
            await Platform.AutoTypeInjector.ExecuteAsync(
                target,
                steps,
                new AutoTypeExecutionOptions(
                    TabDelayMs: Preferences.Delay,
                    KeyPressIntervalMs: Preferences.KeyPressIntervalMs,
                    AbortOnUserInput: true,
                    OnTypingStarted: () => typingStarted = true),
                ct);

            if (rememberLocalExe && !target.Context.IsBrowser && !string.IsNullOrWhiteSpace(target.Context.ExecutablePath))
            {
                Preferences.Bindings[target.Context.ExecutablePath] = candidate.Entry.CompositeKey;
                try { SavePreferences(); } catch { }
            }

            result = AutoTypeResult.Completed;

            if (await Edition.TryHandoffTotpAsync(this, session, candidate.Entry, clipboard, steps, ct))
            {
                result = AutoTypeResult.TotpCopied;
                return;
            }
            if (ct.IsCancellationRequested) return;

            ReportStatus(I18n.Format("vault.completed_auto_type_into", target.DisplayApp));
        }, reportBusy: true, waitForBackgroundSync: hadBackgroundSync, cancellationToken: fillLifetime.Token);
        _lastAutoTypeStartedTyping = typingStarted;
        return result;
    }

    private static void CancelBackgroundSyncSafely(AccountSession session)
    {
        var background = session.BackgroundSync;
        if (background == null) return;
        try { background.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task RunForAccountAsync(
        AccountSession session,
        Func<CancellationToken, Task> action,
        bool silentStatus = false,
        Action<Exception>? onError = null,
        bool countsAsActivity = true,
        bool reportBusy = false,
        bool waitForBackgroundSync = false,
        bool isBackgroundSync = false,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested) return;
        try
        {
            if (waitForBackgroundSync)
                CancelBackgroundSyncSafely(session);
            var wait = waitForBackgroundSync ? TimeSpan.FromSeconds(2) : TimeSpan.Zero;
            if (!await session.OperationLock.WaitAsync(wait, cancellationToken))
            {
                if (reportBusy)
                    ReportStatus(I18n.Get("accounts.vault_busy_another_operation_retry_auto_type_shortly"));
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        session.IsBusy = true;
        session.IsForegroundBusy = !isBackgroundSync;
        if (countsAsActivity)
            TouchActivity();
        if (!silentStatus) ReportStatus(I18n.Get("navigation.working"));
        RaiseStateChanged();

        CancellationToken token = session.LifetimeToken;
        try
        {
            await action(token);
            session.LastError = null;
        }
        catch (Exception ex)
        {
            HandleExecutionException(ex, session, onError, token, cancellationToken);
        }
        finally
        {
            session.IsBusy = false;
            session.IsForegroundBusy = false;
            session.OperationLock.Release();
            if (!_disposed) RaiseStateChanged();
        }
    }

    public async Task RunExclusiveAsync(Func<CancellationToken, Task> action, bool silentStatus = false)
    {
        if (_disposed || IsBusy) return;
        Interlocked.Increment(ref _globalBusyCount);
        TouchActivity();
        if (!silentStatus) ReportStatus(I18n.Get("navigation.working"));
        RaiseStateChanged();

        CancellationToken token = PrimaryAccount?.LifetimeToken ?? CancellationToken.None;
        try
        {
            await action(token);
        }
        catch (Exception ex)
        {
            HandleExecutionException(ex, lifetimeToken: token);
        }
        finally
        {
            Interlocked.Decrement(ref _globalBusyCount);
            if (!_disposed) RaiseStateChanged();
        }
    }

    private void HandleExecutionException(
        Exception ex,
        AccountSession? session = null,
        Action<Exception>? onError = null,
        CancellationToken lifetimeToken = default,
        CancellationToken callerToken = default)
    {
        onError?.Invoke(ex);

        void ApplyError(string message)
        {
            if (session != null) session.LastError = message;
            ReportStatus(message);
        }

        if (ex is ConcurrencyConflictException conflict)
        {
            ApplyError(conflict.Message);
            return;
        }

        if (lifetimeToken.IsCancellationRequested ||
            (ex is OperationCanceledException && callerToken.IsCancellationRequested))
            return;

        string message = ex switch
        {
            OperationCanceledException => I18n.Get("accounts.operation_canceled_or_timed_out"),
            VaultException or AutoTypeException or CoreException => ex.Message,
            HttpRequestException => I18n.Get("accounts.network_error_check_connection_or_mirror_url"),
            _ => I18n.Format("accounts.operation_failed", ex.Message)
        };
        ApplyError(message);
    }

    public void ReportStatus(string message)
    {
        _lastStatusMessage = message;
        StatusMessageChanged?.Invoke(message);
    }

    /// <summary>
    /// Refreshes a single cached entry after a write instead of reloading the whole vault.
    /// A full reload costs an extra folders/items round trip and, after a CLI write, a fresh
    /// <c>bw serve</c> worker start (≈2s) on top of the save itself.
    /// </summary>
    private void ApplySavedEntry(AccountSession session, LoginDetails saved)
    {
        if (string.IsNullOrEmpty(saved.Id))
        {
            // Should not happen for a persisted item, but never leave the list stale.
            _ = ReloadAccountEntriesCoreAsync(session, session.LifetimeToken);
            return;
        }

        string folderName = string.Empty;
        if (!string.IsNullOrEmpty(saved.FolderId))
        {
            lock (_snapshotLock)
            {
                folderName = session.Folders.FirstOrDefault(
                    f => string.Equals(f.Id, saved.FolderId, StringComparison.Ordinal))?.Name ?? string.Empty;
            }
        }

        var summary = new LoginSummary
        {
            Id = saved.Id,
            AccountId = session.Id,
            AccountLabel = session.DisplayLabel,
            AccountBadgeColor = session.BadgeColor,
            Name = saved.Name,
            Username = saved.Username,
            HasPassword = !string.IsNullOrEmpty(saved.Password),
            HasTotp = !string.IsNullOrEmpty(saved.Totp),
            Favorite = saved.Favorite,
            FolderId = saved.FolderId,
            FolderName = folderName,
            RevisionDate = saved.RevisionDate,
            WebsiteUris = saved.WebsiteUris,
            DesktopRules = saved.DesktopRules
        };

        lock (_snapshotLock)
        {
            int index = session.Entries.FindIndex(e => string.Equals(e.Id, saved.Id, StringComparison.Ordinal));
            if (index >= 0)
                session.Entries[index] = summary;
            else
                session.Entries.Add(summary);
        }

        RebuildAggregatedSnapshots(bumpVersion: true);
        VaultDataReloaded?.Invoke();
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