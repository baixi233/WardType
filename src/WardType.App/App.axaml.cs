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
    private TrayIcon? _trayIcon;
    private Action? _languageListener;
    private Action? _activateListener;
    private Task? _shutdownPreparation;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _controller = new AppController();
            SyncSemiLocale();
            UiPalette.ApplyTheme(_controller.Preferences.ThemeMode);
            _mainWindow = new MainWindow(_controller);
            CurrentWindow = _mainWindow;
            // Avalonia's ClassicDesktopStyleApplicationLifetime calls MainWindow.Show() right after
            // OnFrameworkInitializationCompleted. Handing it the window in tray mode would immediately
            // undo the Hide() below, so tray startup keeps the lifetime's MainWindow unset.
            desktop.MainWindow = StartInTrayMode ? null : _mainWindow;

            SetupSystemTray(desktop);

            _activateListener = () => Dispatcher.UIThread.Post(() => _mainWindow?.ShowFromTray());
            Program.ActivateExistingWindowRequested += _activateListener;

            void OnReopenRequested(object? sender, ActivatedEventArgs e)
            {
                if (e.Kind == ActivationKind.Reopen)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_shutdownPreparation == null)
                            _mainWindow?.ShowFromTray();
                    });
                }
            }

            void OnMacShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
            {
                if (e.Cancel) return;
                if (_shutdownPreparation != null)
                {
                    e.Cancel = true;
                    return;
                }

                var preparation = _shutdownPreparation = _controller.PrepareForExitAsync();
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

            if (StartInTrayMode)
            {
                // Create the platform handle silently: the global hotkey, session-lock monitor and
                // power notifications are attached to the main window WndProc in MainWindow.Opened.
                // Opacity/ShowActivated/ShowInTaskbar keep the unavoidable Show() invisible and unfocused.
                _mainWindow.Opacity = 0;
                _mainWindow.ShowInTaskbar = false;
                _mainWindow.ShowActivated = false;
                _mainWindow.Show();
                _mainWindow.Hide();
            }
            else
            {
                _mainWindow.Show();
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
                _trayIcon?.Dispose();
                _controller?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupSystemTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var openItem = new NativeMenuItem();
        openItem.Click += (_, _) => _mainWindow?.ShowFromTray();

        var quickItem = new NativeMenuItem();
        quickItem.Click += (_, _) => _mainWindow?.ShowOrActivateQuickAccess();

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
        _trayIcon.Clicked += (_, _) => _mainWindow?.ShowFromTray();
    }

    private static async Task FinishShutdownAsync(IClassicDesktopStyleApplicationLifetime desktop, Task preparation)
    {
        try { await preparation; }
        finally { desktop.Shutdown(); }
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
