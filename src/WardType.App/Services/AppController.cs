using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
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
/// Central application coordinator managing vault session lifecycle, idle/system-lock auto-locking,
/// global hotkey registration, Quick Unlock enrollment, and serialized async vault/Auto-Type operations.
/// </summary>
public sealed class AppController : IDisposable
{
    public Preferences Preferences { get; }
    public QuickUnlockStore QuickUnlock { get; }
    public SavedCredentialStore SavedCredentials { get; }
    public PlatformServices Platform { get; }
    public ClipboardGuard ClipboardGuard { get; } = new();

    private IVault _vault;
    private string? _cliPath;
    private Version? _coreVersion;
    private VaultStatus _accountStatus = VaultStatus.Unknown;
    private readonly List<LoginSummary> _entries = new();
    private readonly List<VaultFolder> _folders = new();
    private readonly Stopwatch _activityWatch = Stopwatch.StartNew();
    private readonly Stopwatch _syncWatch = Stopwatch.StartNew();
    private readonly DispatcherTimer _idleTimer;
    private CancellationTokenSource _vaultLifetime = new();
    private bool _busy;
    private bool _initializing;
    private bool _disposed;
    private bool _hotkeyAvailable;
    private long _vaultDataVersion;
    private string _lastStatusMessage = string.Empty;
    private AppUpdateCheckResult? _latestUpdateCheck;

    public event Action? StateChanged;
    public event Action<string>? StatusMessageChanged;
    public event Action? VaultLocked;
    public event Action? VaultDataReloaded;
    public event Action? UpdateCheckChanged;
    public event Action? QuickAccessRequested;

    public AppController(PlatformServices? customPlatform = null, IVault? customVault = null, Preferences? customPreferences = null)
    {
        Preferences = customPreferences ?? Preferences.Load();
        InitializeLanguagePacksOnStartup();
        I18n.Configure(Preferences.Language);
        QuickUnlock = new QuickUnlockStore(Preferences.DataDirectory);
        SavedCredentials = new SavedCredentialStore(Preferences.DataDirectory);
        Platform = customPlatform ?? PlatformServices.CreateDefault();

        _cliPath = !string.IsNullOrWhiteSpace(Preferences.Cli) && File.Exists(Preferences.Cli)
            ? Preferences.Cli
            : BitwardenCliVault.LocateCli();

        _initializing = !string.IsNullOrEmpty(_cliPath) && customVault == null;
        _vault = customVault ?? new BitwardenCliVault(_cliPath, Preferences.CliDataDirectory);

        Platform.HotkeyService.HotkeyPressed += () =>
            Dispatcher.UIThread.Post(() => QuickAccessRequested?.Invoke());

        Platform.SessionMonitor.SessionLockedOrSuspended += () =>
            Dispatcher.UIThread.Post(() =>
            {
                if (_accountStatus == VaultStatus.SignedIn && _vault.Unlocked)
                    LockVault(I18n.S("系统锁屏或挂起，保管库已自动锁定。", "System locked or suspended; vault locked automatically."));
            });

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _idleTimer.Tick += (_, _) =>
        {
            if (_accountStatus == VaultStatus.SignedIn && _vault.Unlocked && Preferences.AutoLockMinutes > 0 &&
                _activityWatch.Elapsed >= TimeSpan.FromMinutes(Preferences.AutoLockMinutes))
            {
                LockVault(I18n.S("保管库闲置超时，已自动锁定。", "Vault auto-locked due to inactivity."));
                return;
            }

            if (_vault.Unlocked && !_busy && Preferences.AutoSyncMinutes > 0 &&
                _syncWatch.Elapsed >= TimeSpan.FromMinutes(Preferences.AutoSyncMinutes))
            {
                _ = TrySilentBackgroundSyncAsync();
            }
        };
        _idleTimer.Start();
    }

    public bool IsBusy => _busy;
    public bool IsInitializing => _initializing;
    public bool IsUnlocked => _vault.Unlocked;
    public long VaultDataVersion => _vaultDataVersion;
    public string LastStatusMessage => _lastStatusMessage;
    public AppUpdateCheckResult? LatestUpdateCheck => _latestUpdateCheck;
    public bool HasAvailableUpdate => _latestUpdateCheck?.HasUpdate == true;
    public VaultStatus AccountStatus => _accountStatus;
    public string? CliPath => _cliPath;
    public Version? CoreVersion => _coreVersion;
    public bool HotkeyAvailable => _hotkeyAvailable;
    public IReadOnlyList<LoginSummary> Entries => _entries;
    public IReadOnlyList<VaultFolder> Folders => _folders;

    public void TouchActivity() => _activityWatch.Restart();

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
            // Previous hotkey was automatically restored by Win32HotkeyAndSessionService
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
        ReportStatus(I18n.S("界面语言已切换。", "Interface language updated."));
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
                Preferences.GitHubMirror,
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
        if (_disposed || !Preferences.AutoCheckUpdates || !Preferences.IsRunningStandaloneExecutable)
            return;

        if (Preferences.LastUpdateCheckUtc.HasValue &&
            (DateTimeOffset.UtcNow - Preferences.LastUpdateCheckUtc.Value) < TimeSpan.FromHours(24))
            return;

        await CheckForAppUpdatesAsync(silent: true);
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
        sb.AppendLine($"AccountStatus: {_accountStatus}, Unlocked={IsUnlocked}, Entries={_entries.Count}, Folders={_folders.Count}");
        sb.AppendLine($"CustomMirrorConfigured: {!string.IsNullOrEmpty(Preferences.GitHubMirror)}");
        sb.AppendLine($"AutoLockMinutes: {Preferences.AutoLockMinutes}, AutoSyncMinutes: {Preferences.AutoSyncMinutes}, ClipboardClearSeconds: {Preferences.ClipboardClearSeconds}");
        sb.AppendLine($"TabDelayMs: {Preferences.Delay}, CharIntervalMs: {Preferences.KeyPressIntervalMs}, AutoSubmit: {Preferences.AutoSubmitEnter}, CopyTotpAfterFill: {Preferences.CopyTotpAfterAutofill}");
        sb.AppendLine($"Hotkey: {Preferences.HotkeyLabel} (registered={_hotkeyAvailable})");
        sb.AppendLine($"QuickUnlock: pin={QuickUnlock.HasPinConfigured}, savedCred={SavedCredentials.HasSavedCredentials}");
        return sb.ToString();
    }

    private async Task TrySilentBackgroundSyncAsync()
    {
        _syncWatch.Restart();
        await RunExclusiveAsync(async token =>
        {
            await _vault.SyncAsync(token);
            await ReloadVaultEntriesCoreAsync(token);
        }, silentStatus: true);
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

    public async Task InitializeStatusAsync()
    {
        if (string.IsNullOrEmpty(_cliPath))
        {
            _initializing = false;
            _accountStatus = VaultStatus.Unknown;
            ReportStatus(I18n.S("首次使用：请前往「核心管理」一键下载或选择本地 bw.exe。", "Welcome! Open 'Core CLI' to download or select bw.exe."));
            StateChanged?.Invoke();
            return;
        }

        _initializing = true;
        ReportStatus(I18n.S("正在检测 Bitwarden 核心与登录会话…", "Checking Bitwarden CLI and vault session…"));
        StateChanged?.Invoke();

        try
        {
            await RunExclusiveAsync(async token =>
            {
                if (_vault is BitwardenCliVault cliVault && _coreVersion == null)
                {
                    try { _coreVersion = await cliVault.GetVersionAsync(token); }
                    catch { }
                }

                _accountStatus = await _vault.StatusAsync(token);

                ReportStatus(_accountStatus == VaultStatus.SignedOut
                    ? I18n.S("核心就绪。请点击「连接账号」登录 Bitwarden / Vaultwarden。", "CLI ready. Click 'Connect Account' to sign in to Bitwarden / Vaultwarden.")
                    : (QuickUnlock.HasPinConfigured
                        ? I18n.S("账号已连接，请输入快捷 PIN 或主密码解锁保管库。", "Account connected. Enter Quick PIN or Master Password to unlock.")
                        : I18n.S("账号已连接，请输入主密码解锁保管库。", "Account connected. Enter your Master Password to unlock.")));
            }, silentStatus: true);
        }
        finally
        {
            _initializing = false;
            if (!_disposed) StateChanged?.Invoke();
        }
    }

    public async Task<bool> ConnectAndUnlockWithFormAsync(
        SavedAccountCredentials credentials,
        string? totpCode,
        bool saveEncryptedLocally)
    {
        bool ok = false;
        await RunExclusiveAsync(async token =>
        {
            ReportStatus(I18n.S("正在配置服务器并向 Bitwarden CLI 验证凭据…", "Configuring server and verifying credentials with Bitwarden CLI…"));
            Preferences.Server = credentials.Server;
            Preferences.Save();

            await AuthenticateOrUnlockWithSavedCoreAsync(credentials, totpCode, forceFreshLogin: true, token);

            if (saveEncryptedLocally)
            {
                // Only remember server & account identity locally; never persist Master Password for silent unlock bypass.
                SavedCredentials.Save(new SavedAccountCredentials
                {
                    Mode = credentials.Mode,
                    Server = credentials.Server,
                    ClientId = credentials.ClientId,
                    ClientSecret = credentials.ClientSecret,
                    Email = credentials.Email,
                    MasterPassword = string.Empty
                });
            }
            else
                SavedCredentials.Clear();

            ok = true;
            ReportStatus(I18n.Format("账号已连接并解锁（共 {0} 条登录记录）。", "Account connected and unlocked ({0} logins).", _entries.Count));
        });
        return ok;
    }

    private async Task AuthenticateOrUnlockWithSavedCoreAsync(
        SavedAccountCredentials creds,
        string? totpCode,
        bool forceFreshLogin,
        CancellationToken token)
    {
        if (forceFreshLogin)
        {
            await _vault.SetServerAsync(creds.Server, token);
            if (creds.Mode == AccountLoginMode.ApiKey)
            {
                await _vault.SignInAndUnlockWithApiKeyAsync(creds.ClientId, creds.ClientSecret, creds.MasterPassword, token);
            }
            else
            {
                await _vault.SignInAndUnlockWithPasswordAsync(creds.Email, creds.MasterPassword, totpCode, token);
            }
        }
        else
        {
            try
            {
                await _vault.UnlockAsync(creds.MasterPassword, token);
            }
            catch (VaultException)
            {
                // Session on CLI may have expired; fall back to full silent re-login once
                await _vault.SetServerAsync(creds.Server, token);
                if (creds.Mode == AccountLoginMode.ApiKey)
                    await _vault.SignInAndUnlockWithApiKeyAsync(creds.ClientId, creds.ClientSecret, creds.MasterPassword, token);
                else
                    await _vault.SignInAndUnlockWithPasswordAsync(creds.Email, creds.MasterPassword, totpCode, token);
            }
        }

        _accountStatus = VaultStatus.SignedIn;
        try
        {
            await _vault.SyncAsync(token);
        }
        catch
        {
            // Allow offline cached vault access if sync cannot reach server transiently
        }
        await ReloadVaultEntriesCoreAsync(token);
    }

    public async Task InteractiveTerminalSignInAsync()
    {
        await RunExclusiveAsync(async token =>
        {
            await _vault.SetServerAsync(Preferences.Server, token);
            ReportStatus(I18n.S("请在弹出的官方 Bitwarden CLI 终端窗口完成登录…", "Please complete sign-in in the official Bitwarden CLI terminal window…"));
            await _vault.SignInAsync(token);
            _accountStatus = await _vault.StatusAsync(token);
            ReportStatus(_accountStatus == VaultStatus.SignedIn
                ? I18n.S("登录成功！请解锁保管库。", "Signed in! Please unlock your vault.")
                : I18n.S("登录尚未完成。", "Sign-in was not completed."));
        });
    }

    public async Task<bool> UnlockWithMasterPasswordAsync(string masterPassword)
    {
        bool ok = false;
        await RunExclusiveAsync(async token =>
        {
            await _vault.UnlockAsync(masterPassword, token);
            _accountStatus = VaultStatus.SignedIn;
            try
            {
                await ReloadVaultEntriesCoreAsync(token);
            }
            catch
            {
                _vault.Lock();
                throw;
            }

            ok = true;
            ReportStatus(I18n.Format("保管库已解锁（共 {0} 条登录记录）。", "Vault unlocked ({0} logins).", _entries.Count));
        });
        return ok;
    }

    public async Task<bool> UnlockWithPinAsync(string pin)
    {
        bool ok = false;
        await RunExclusiveAsync(async token =>
        {
            string sessionKey;
            try
            {
                sessionKey = QuickUnlock.UnlockWithPin(pin);
            }
            catch (InvalidOperationException ex)
            {
                throw new VaultException(ex.Message);
            }

            await _vault.UnlockWithSessionAsync(sessionKey, token);
            _accountStatus = VaultStatus.SignedIn;
            try
            {
                await ReloadVaultEntriesCoreAsync(token);
            }
            catch
            {
                _vault.Lock();
                _entries.Clear();
                _folders.Clear();
                throw;
            }
            ok = true;
            ReportStatus(I18n.S("已通过快捷 PIN 解锁保管库。", "Vault unlocked with Quick PIN."));
        });
        return ok;
    }

    public void EnrollQuickPin(string pin)
    {
        string? session = _vault.ExportSessionKey()
            ?? throw new VaultException(I18n.S("请先解锁保管库，再设置快捷 PIN。", "Please unlock the vault before setting a Quick PIN."));
        QuickUnlock.EnrollPin(pin, session);
        ReportStatus(I18n.S("本地快捷 PIN 已启用。", "Local Quick PIN enabled."));
        StateChanged?.Invoke();
    }

    public void LockVault(string? reason = null, IClipboard? clipboardToScrub = null)
    {
        if (_accountStatus != VaultStatus.SignedIn && !_vault.Unlocked)
            return;

        reason ??= I18n.S("保管库已锁定。", "Vault locked.");
        var prior = _vaultLifetime;
        _vaultLifetime = new CancellationTokenSource();
        try { prior.Cancel(); } catch { }
        try { prior.Dispose(); } catch { }

        _vault.Lock();
        _entries.Clear();
        _folders.Clear();
        if (clipboardToScrub != null)
            _ = ClipboardGuard.ScrubImmediatelyAsync(clipboardToScrub);

        ReportStatus(reason);
        VaultLocked?.Invoke();
        StateChanged?.Invoke();
    }

    public async Task LogoutAsync()
    {
        LockVault(I18n.S("正在退出登录…", "Signing out…"));
        await RunExclusiveAsync(async token =>
        {
            if (_accountStatus == VaultStatus.SignedIn && !string.IsNullOrEmpty(_cliPath))
            {
                try { await _vault.LogoutAsync(token); } catch { }
            }
            _accountStatus = VaultStatus.SignedOut;
            _entries.Clear();
            _folders.Clear();
            _vaultDataVersion++;
            Preferences.Bindings.Clear();
            Preferences.Save();
            QuickUnlock.ClearAll();
            SavedCredentials.Clear();
            VaultDataReloaded?.Invoke();
            ReportStatus(I18n.S("已退出登录并清除本机账号凭据与快捷 PIN。", "Signed out and cleared saved local credentials and Quick PIN."));
        });
    }

    public async Task ResetApplicationAsync(bool deleteDownloadedCores)
    {
        LockVault(I18n.S("正在重置应用…", "Resetting application…"));
        await RunExclusiveAsync(async token =>
        {
            if (_accountStatus == VaultStatus.SignedIn && !string.IsNullOrEmpty(_cliPath))
            {
                try { await _vault.LogoutAsync(token); } catch { }
            }

            _accountStatus = VaultStatus.SignedOut;
            _entries.Clear();
            _folders.Clear();
            _vaultDataVersion++;

            QuickUnlock.ClearAll();
            SavedCredentials.Clear();

            if (StartupAndElevationService.IsSupported)
            {
                try { StartupAndElevationService.SetAutoStartEnabled(false); } catch { }
            }

            // Release CLI processes before cleaning local runtime folders
            var oldVault = _vault;
            if (deleteDownloadedCores)
            {
                _cliPath = null;
                _coreVersion = null;
                _vault = new BitwardenCliVault(null, Preferences.CliDataDirectory);
            }
            else
            {
                _vault = new BitwardenCliVault(_cliPath, Preferences.CliDataDirectory);
            }
            oldVault.Dispose();

            TryDeleteDirectory(Preferences.CliDataDirectory);
            TryDeleteDirectory(Preferences.UpdatesDirectory);
            if (deleteDownloadedCores)
                TryDeleteDirectory(Preferences.CoreDirectory);

            Preferences.ResetToDefaults(clearCliPath: deleteDownloadedCores);
            Preferences.Save();

            I18n.Configure(Preferences.Language, forceNotify: true);
            UI.UiPalette.ApplyTheme(Preferences.ThemeMode);
            _hotkeyAvailable = Platform.HotkeyService.TryRegister(Preferences.Modifiers, Preferences.HotkeyVirtualKey);

            VaultDataReloaded?.Invoke();
            ReportStatus(deleteDownloadedCores
                ? I18n.S("应用已彻底重置（含已下载的 Bitwarden CLI 核心）。", "Application reset complete (including downloaded Bitwarden CLI cores).")
                : I18n.S("应用已重置为默认状态（保留已下载的 Bitwarden CLI 核心）。", "Application reset to factory defaults (downloaded Bitwarden CLI core preserved)."));
        });
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup; ignore locked files.
        }
    }

    public async Task SyncVaultAsync()
    {
        await RunExclusiveAsync(async token =>
        {
            ReportStatus(I18n.S("正在与服务器同步保管库…", "Syncing vault with server…"));
            await _vault.SyncAsync(token);
            await ReloadVaultEntriesCoreAsync(token);
            ReportStatus(I18n.Format("同步完成（共 {0} 条登录记录）。", "Sync complete ({0} logins).", _entries.Count));
        });
    }

    public async Task<LoginDetails?> LoadLoginDetailsAsync(string id)
    {
        if (_disposed || !_vault.Unlocked) return null;
        TouchActivity();
        CancellationToken token = _vaultLifetime.Token;
        try
        {
            return await _vault.GetLoginAsync(id, token);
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

    public async Task<LoginDetails?> SaveLoginDetailsAsync(string? id, LoginDetails details, string? expectedRevisionDate)
    {
        LoginDetails? saved = null;
        await RunExclusiveAsync(async token =>
        {
            ReportStatus(I18n.S("正在加密保存条目…", "Encrypting and saving item…"));
            saved = await _vault.SaveAsync(id, details, expectedRevisionDate, token);
            await ReloadVaultEntriesCoreAsync(token);
            ReportStatus(I18n.S("条目已保存到保管库。", "Item saved to vault."));
        });
        return saved;
    }

    public async Task<LoginDetails?> MutateDesktopRulesAsync(
        string entryId,
        IReadOnlyList<DesktopUriRule> toAdd,
        IReadOnlyList<string> rawUrisToRemove)
    {
        LoginDetails? updated = null;
        await RunExclusiveAsync(async token =>
        {
            ReportStatus(I18n.S("正在同步最新条目并合并桌面规则…", "Syncing latest item and merging desktop rules…"));
            updated = await _vault.MutateDesktopRulesAsync(entryId, toAdd, rawUrisToRemove, token);
            await ReloadVaultEntriesCoreAsync(token);
            ReportStatus(I18n.S("桌面匹配规则已更新并同步。", "Desktop Auto-Type rules updated and synced."));
        });
        return updated;
    }

    public async Task TrashEntryAsync(LoginSummary entry)
    {
        await RunExclusiveAsync(async token =>
        {
            await _vault.TrashAsync(entry.Id, token);
            _entries.RemoveAll(x => x.Id == entry.Id);
            _vaultDataVersion++;
            VaultDataReloaded?.Invoke();
            ReportStatus(I18n.Format("已将「{0}」移至回收站。", "Moved '{0}' to trash.", entry.Name));
        });
    }

    public async Task ActivateCoreAsync(string exePath, Version? expectedVersion)
    {
        string expectedName = BitwardenCliVault.CliExecutableName;
        if (!File.Exists(exePath) || !string.Equals(Path.GetFileName(exePath), expectedName, StringComparison.OrdinalIgnoreCase))
            throw new CoreException(I18n.Format("请选择有效的 {0} 文件。", "Please select a valid {0} file.", expectedName));

        var candidateVault = new BitwardenCliVault(exePath, Preferences.CliDataDirectory);
        Version actualVersion;
        VaultStatus nextStatus;
        try
        {
            actualVersion = await candidateVault.GetVersionAsync(_vaultLifetime.Token);
            if (expectedVersion != null && actualVersion != expectedVersion)
                throw new CoreException(I18n.S("核心报告的版本与 GitHub 发布版本不一致，已拒绝启用。", "CLI reported version does not match the GitHub release; activation refused."));

            nextStatus = await candidateVault.StatusAsync(_vaultLifetime.Token);
        }
        catch
        {
            candidateVault.Dispose();
            throw;
        }

        string? previousCli = Preferences.Cli;
        Preferences.Cli = exePath;
        try
        {
            Preferences.Save();
        }
        catch
        {
            Preferences.Cli = previousCli;
            candidateVault.Dispose();
            throw;
        }

        var priorLifetime = _vaultLifetime;
        _vaultLifetime = new CancellationTokenSource();
        try { priorLifetime.Cancel(); } catch { }
        try { priorLifetime.Dispose(); } catch { }

        bool wasUnlocked = _vault.Unlocked;
        var oldVault = _vault;
        _entries.Clear();
        _folders.Clear();
        _vaultDataVersion++;
        _vault = candidateVault;
        oldVault.Dispose();

        _cliPath = exePath;
        _coreVersion = actualVersion;
        _accountStatus = nextStatus;
        ReportStatus(I18n.Format("已启用 Bitwarden CLI v{0}。", "Activated Bitwarden CLI v{0}.", actualVersion));
        if (wasUnlocked)
            VaultLocked?.Invoke();
        VaultDataReloaded?.Invoke();
        StateChanged?.Invoke();
    }

    public void RebuildVaultForSettings()
    {
        if (_busy || _disposed) return;
        if (_vault is BitwardenCliVault && !_vault.Unlocked)
        {
            var old = _vault;
            _vault = new BitwardenCliVault(_cliPath, Preferences.CliDataDirectory);
            old.Dispose();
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
        bool succeeded = false;
        await RunExclusiveAsync(async token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, externalCancel);
            CancellationToken ct = linked.Token;

            string username = string.Empty;
            string password = string.Empty;
            Dictionary<string, string>? customFieldsMap = null;

            if (preset != FillPreset.TotpOnly)
            {
                var details = await _vault.GetLoginAsync(candidate.Entry.Id, ct);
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

            string globalDefaultSeq = Preferences.GetEffectiveDefaultAutoTypeSequence();
            var steps = await AutoTypeSequence.CompileAsync(
                preset,
                candidate.CustomSequence,
                Preferences.AutoSubmitEnter,
                new ResolvedCredentials(
                    username,
                    password,
                    t => _vault.GetTotpAsync(candidate.Entry.Id, t),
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
                Preferences.Bindings[target.Context.ExecutablePath] = candidate.Entry.Id;
                try { Preferences.Save(); } catch { }
            }

            succeeded = true;

            // Post-Autofill 2FA TOTP Handoff: copy live TOTP to clipboard so 2nd-step verification screens take 1 Ctrl+V!
            string activeSeq = !string.IsNullOrWhiteSpace(candidate.CustomSequence)
                ? candidate.CustomSequence!
                : globalDefaultSeq;
            bool alreadyTypedTotp = preset == FillPreset.TotpOnly ||
                (preset is FillPreset.SmartSequence or FillPreset.FillAndSubmit && AutoTypeSequence.TemplateUsesToken(activeSeq, "TOTP"));
            if (!alreadyTypedTotp && Preferences.CopyTotpAfterAutofill && candidate.Entry.HasTotp && clipboard != null)
            {
                try
                {
                    string totp = await _vault.GetTotpAsync(candidate.Entry.Id, ct);
                    if (!string.IsNullOrWhiteSpace(totp))
                    {
                        await ClipboardGuard.CopyEphemeralAsync(clipboard, totp, Preferences.ClipboardClearSeconds);
                        ReportStatus(I18n.Format(
                            "已完成自动填充，并安全复制动态验证码到剪贴板（{0} 秒后自动清空）。",
                            "Auto-Type complete; live 2FA code copied securely (clears in {0}s).",
                            Preferences.ClipboardClearSeconds));
                        return;
                    }
                }
                catch
                {
                    // Non-fatal: Auto-Type itself succeeded.
                }
            }

            ReportStatus(I18n.Format("已完成向「{0}」的自动填充。", "Completed Auto-Type into '{0}'.", target.DisplayApp));
        });
        return succeeded;
    }

    public async Task RunExclusiveAsync(Func<CancellationToken, Task> action, bool silentStatus = false)
    {
        if (_busy || _disposed) return;
        _busy = true;
        TouchActivity();
        if (!silentStatus) ReportStatus(I18n.S("处理中…", "Working…"));
        StateChanged?.Invoke();

        CancellationToken token = _vaultLifetime.Token;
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
            _busy = false;
            if (!_disposed) StateChanged?.Invoke();
        }
    }

    public void ReportStatus(string message)
    {
        _lastStatusMessage = message;
        StatusMessageChanged?.Invoke(message);
    }

    private async Task ReloadVaultEntriesCoreAsync(CancellationToken token)
    {
        List<VaultFolder> folders = new();
        try
        {
            folders = await _vault.ListFoldersAsync(token);
        }
        catch
        {
            // Non-fatal
        }

        var list = await _vault.ListAsync(token);
        token.ThrowIfCancellationRequested();
        _folders.Clear();
        _folders.AddRange(folders);
        _entries.Clear();
        _entries.AddRange(list);
        _vaultDataVersion++;
        _syncWatch.Restart();
        VaultDataReloaded?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _idleTimer.Stop();
        _vaultLifetime.Cancel();
        _vaultLifetime.Dispose();
        _vault.Dispose();
        ClipboardGuard.Dispose();
        Platform.Dispose();
    }
}
