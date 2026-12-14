using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Semi.Avalonia;
using WardType.App.Services;
using WardType.App.UI;
using WardType.App.Views;
using WardType.Core.Localization;

namespace WardType.App;

public partial class App : Application
{
    public static bool StartInTrayMode { get; set; }

    /// <summary>
    /// The single main window instance. Kept separate from <see cref="IClassicDesktopStyleApplicationLifetime.MainWindow"/>
    /// so tray startup can opt out of the lifetime's automatic <c>Show()</c>.
    /// </summary>
    internal static MainWindow? CurrentWindow { get; private set; }

    private AppController? _controller;
    private MainWindow? _mainWindow;
    private QuickAccessCoordinator? _quickAccess;
    private TrayIcon? _trayIcon;
    private Action? _languageListener;
    private Action? _activateListener;
    private Task? _shutdownPreparation;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // Listen as early as possible: the single-instance pipe is already running, and an activation
        // that arrives during startup must be replayed once the shell and window factory exist.
        _activateListener = () =>
        {
            if (_controller == null)
            {
                _activationPending = true;
                return;
            }
            Dispatcher.UIThread.Post(ActivateFromTray);
        };
        Program.ActivateExistingWindowRequested += _activateListener;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // Notices must work before any window exists, so the center is enabled with the app,
            // not with the shell.
            NoticeCenter.Default.Enabled = true;
            _controller = new AppController(notices: NoticeCenter.Default);
            SyncSemiLocale();
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Services.DiagnosticsLog.Default.Error("ui-thread", e.Exception);
                // A failed layout or command must not close the tray app as a whole.
                e.Handled = true;
            };

            UiPalette.ApplyTheme(_controller.Preferences.ThemeMode);

            // Hotkeys, session locking and the Quick Access panel must work before, and without, the
            // main window. The platform hooks grow their own hidden host window, so registering here
            // (with no window handle) is enough; the main window is created on first demand.
            _quickAccess = new QuickAccessCoordinator(
                _controller,
                () => CurrentWindow?.TryGetPlatformHandle()?.Handle ?? nint.Zero,
                () => CurrentWindow?.HasVisibleSensitiveDialog == true);
            _controller.AttachMainWindowHandle(nint.Zero);

            Services.DiagnosticsLog.Default.Info("startup", $"mode={(StartInTrayMode ? "tray" : "window")}, version={System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}");

            // Tray startup creates no window, so the CLI/session check and the silent update check
            // must be kicked off here instead of from MainWindow.Opened.
            Dispatcher.UIThread.Post(() =>
            {
                _ = _controller?.EnsureStartupInitializedAsync();
                _ = _controller?.TrySilentStartupUpdateCheckAsync();
            }, DispatcherPriority.Background);

            // Avalonia's ClassicDesktopStyleApplicationLifetime calls MainWindow.Show() right after
            // OnFrameworkInitializationCompleted. In tray mode no window exists yet, so the lifetime
            // gets nothing to show.
            desktop.MainWindow = StartInTrayMode ? null : EnsureMainWindow();

            SetupSystemTray(desktop);


            void OnReopenRequested(object? sender, ActivatedEventArgs e)
            {
                if (e.Kind == ActivationKind.Reopen)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_shutdownPreparation == null)
                            ActivateFromTray();
                    });
                }
            }

            void OnMacShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
            {
                if (e.Cancel) return;
                if (CurrentWindow?.BlockExitForUnsavedEdits() == true)
                {
                    e.Cancel = true;
                    return;
                }
                if (_shutdownPreparation != null)
                {
                    e.Cancel = true;
                    return;
                }

                var preparation = _shutdownPreparation = _controller.PrepareForExitAsync();
                NoticeCenter.Default.SetShuttingDown();
                if (preparation.IsCompletedSuccessfully) return;

                // The native quit callback is synchronous. Finish cleanup after it returns.
                e.Cancel = true;
                Dispatcher.UIThread.Post(async () => await FinishShutdownAsync(desktop, preparation));
            }

            var macActivation = OperatingSystem.IsMacOS()
                ? TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime
                : null;
            if (macActivation != null)
                macActivation.Activated += OnReopenRequested;
            if (OperatingSystem.IsMacOS())
                desktop.ShutdownRequested += OnMacShutdownRequested;

            EventHandler<Avalonia.Platform.PlatformColorValues>? systemThemeHandler = null;
            if (PlatformSettings != null)
            {
                systemThemeHandler = (_, _) =>
                {
                    if (string.Equals(_controller?.Preferences.ThemeMode, "system", StringComparison.OrdinalIgnoreCase))
                    {
                        Dispatcher.UIThread.Post(() => UiPalette.ApplyTheme("system"));
                    }
                };
                PlatformSettings.ColorValuesChanged += systemThemeHandler;
            }

            if (!StartInTrayMode)
                _mainWindow?.Show();
            else if (_activationPending)
            {
                _activationPending = false;
                ActivateFromTray();
            }

            Dispatcher.UIThread.Post(() => Program.SignalWindowsUpdateReady(desktop.Args), DispatcherPriority.Background);

            EventHandler? processExitHandler = (_, _) => _controller?.Dispose();
            AppDomain.CurrentDomain.ProcessExit += processExitHandler;

            desktop.Exit += (_, _) =>
            {
                AppDomain.CurrentDomain.ProcessExit -= processExitHandler;
                if (macActivation != null)
                    macActivation.Activated -= OnReopenRequested;
                desktop.ShutdownRequested -= OnMacShutdownRequested;
                if (systemThemeHandler != null && PlatformSettings != null)
                    PlatformSettings.ColorValuesChanged -= systemThemeHandler;
                if (_activateListener != null)
                    Program.ActivateExistingWindowRequested -= _activateListener;
                if (_languageListener != null)
                    I18n.LanguageChanged -= _languageListener;
                Services.DiagnosticsLog.Default.Info("exit", "shutting down");
                _trayIcon?.Dispose();
                _quickAccess?.Dispose();
                _controller?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupSystemTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var openItem = new NativeMenuItem();
        openItem.Click += (_, _) => ActivateFromTray();

        var quickItem = new NativeMenuItem();
        quickItem.Click += (_, _) => _quickAccess?.ShowOrActivate();

        var lockItem = new NativeMenuItem();
        lockItem.Click += (_, _) =>
        {
            if (_controller?.AccountStatus == WardType.Core.Models.VaultStatus.SignedIn && _controller.IsUnlocked)
                _controller.LockVault(I18n.Get("tray.vault_locked_from_system_tray"));
        };

        void SyncTrayLockAvailability()
        {
            lockItem.IsEnabled = _controller != null &&
                                 _controller.AccountStatus == WardType.Core.Models.VaultStatus.SignedIn &&
                                 _controller.IsUnlocked;
        }
        SyncTrayLockAvailability();
        if (_controller != null)
            _controller.StateChanged += SyncTrayLockAvailability;

        var exitItem = new NativeMenuItem();
        exitItem.Click += async (_, _) =>
        {
            if (_shutdownPreparation != null) return;
            if (CurrentWindow?.BlockExitForUnsavedEdits() == true) return;
            if (_quickAccess != null) _quickAccess.IsShuttingDown = true;
            NoticeCenter.Default.SetShuttingDown();
            var preparation = _shutdownPreparation = _controller?.PrepareForExitAsync() ?? Task.CompletedTask;
            await FinishShutdownAsync(desktop, preparation);
        };

        void SyncTrayHeaders()
        {
            SyncSemiLocale();
            openItem.Header = I18n.Get("tray.open_wardtype");
            quickItem.Header = I18n.Get("tray.quick_auto_type");
            lockItem.Header = I18n.Get("shortcuts.vault.lock.title");
            exitItem.Header = I18n.Get("tray.quit_wardtype");
            if (_trayIcon != null)
                _trayIcon.ToolTipText = I18n.Get("tray.app_tooltip");
        }

        SyncTrayHeaders();
        _languageListener = SyncTrayHeaders;
        I18n.LanguageChanged += _languageListener;

        var menu = new NativeMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(quickItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(lockItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            Icon = UiPalette.CreateBrandWindowIcon(),
            ToolTipText = I18n.Get("tray.app_tooltip"),
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => ActivateFromTray();
    }

    private static async Task FinishShutdownAsync(IClassicDesktopStyleApplicationLifetime desktop, Task preparation)
    {
        try { await preparation; }
        finally { desktop.Shutdown(); }
    }

    /// <summary>
    /// Creates the main window on first demand (tray startup, tray click, second-instance wake-up).
    /// Kept lazy so a silent startup never creates a visible window at all.
    /// </summary>
    private long _lastActivationTicks;
    private bool _creatingMainWindow;
    // Set from the activation pipe thread and read on the UI thread, so keep the write visible.
    private volatile bool _activationPending;

    /// <summary>
    /// Single entry point for tray/menu/pipe activations. A double click on the tray icon raises two
    /// clicks hundreds of milliseconds apart; coalescing them guarantees exactly one window is created
    /// and shown.
    /// </summary>
    private void ActivateFromTray()
    {
        if (_controller == null)
        {
            // Activation can arrive before the shell is wired up (the pipe listener starts first).
            _activationPending = true;
            return;
        }

        long now = Environment.TickCount64;
        if (_mainWindow != null && now - _lastActivationTicks < 400)
            return;

        if (EnsureMainWindow() is not { } window)
        {
            // A re-entrant activation arrived while the window was still being built; show it once
            // the creation finishes instead of building a second window.
            _activationPending = true;
            return;
        }

        window.ShowFromTray();
        // Timed after the (expensive) first creation so the second click of a double click is always
        // swallowed instead of activating a window that is still being laid out.
        _lastActivationTicks = Environment.TickCount64;
    }

    private MainWindow? EnsureMainWindow()
    {
        if (_mainWindow != null) return _mainWindow;
        if (_creatingMainWindow) return null;

        _creatingMainWindow = true;
        try
        {
            _mainWindow = new MainWindow(_controller!, _quickAccess);
            CurrentWindow = _mainWindow;
            return _mainWindow;
        }
        finally
        {
            _creatingMainWindow = false;
            if (_activationPending)
            {
                _activationPending = false;
                Dispatcher.UIThread.Post(ActivateFromTray);
            }
        }
    }

    /// <summary>
    /// Synchronizes <see cref="SemiTheme.Locale"/> with the active WardType language so built-in
    /// Semi controls (context menus, clear buttons, date/time strings) match the user's selected locale.
    /// </summary>
    private void SyncSemiLocale()
    {
        var semiTheme = Styles.OfType<SemiTheme>().FirstOrDefault();
        if (semiTheme == null) return;

        string code = I18n.ActiveCode switch
        {
            "zh-TW" => "zh-TW",
            "ja-JP" => "ja-JP",
            "en-US" => "en-US",
            _ => "zh-CN"
        };
        try
        {
            semiTheme.Locale = new CultureInfo(code);
        }
        catch
        {
            // Keep existing locale on unsupported culture
        }
    }
}
