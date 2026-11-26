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

    private AppController? _controller;
    private MainWindow? _mainWindow;
    private TrayIcon? _trayIcon;
    private Action? _languageListener;
    private Action? _activateListener;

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
            desktop.MainWindow = _mainWindow;

            SetupSystemTray(desktop);

            _activateListener = () => Dispatcher.UIThread.Post(() => _mainWindow?.ShowFromTray());
            Program.ActivateExistingWindowRequested += _activateListener;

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
                // Initialize handle silently so global hotkey is active even when started in tray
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
                _controller.LockVault(I18n.S("已从系统托盘手动锁定保管库。", "Vault locked from system tray."));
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
            if (_controller != null)
                await _controller.PrepareForExitAsync();
            _mainWindow?.RequestRealExit();
            _controller?.Dispose();
            desktop.Shutdown();
        };

        void SyncTrayHeaders()
        {
            SyncSemiLocale();
            openItem.Header = I18n.S("打开主界面", "Open WardType");
            quickItem.Header = I18n.S("快捷填充 (Quick Auto-Type)", "Quick Auto-Type");
            lockItem.Header = I18n.S("立即锁定保管库", "Lock Vault Now");
            exitItem.Header = I18n.S("退出 WardType", "Quit WardType");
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
            ToolTipText = "WardType — Bitwarden Desktop Auto-Type",
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => _mainWindow?.ShowFromTray();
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
