using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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
            _mainWindow = new MainWindow(_controller);
            desktop.MainWindow = _mainWindow;

            SetupSystemTray(desktop);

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

            desktop.Exit += (_, _) =>
            {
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
        lockItem.Click += (_, _) => _controller?.LockVault(I18n.S("已从系统托盘锁定保管库。", "Vault locked from system tray."));

        var exitItem = new NativeMenuItem();
        exitItem.Click += (_, _) =>
        {
            _mainWindow?.RequestRealExit();
            desktop.Shutdown();
        };

        void SyncTrayHeaders()
        {
            openItem.Header = I18n.S("打开 WardType 主窗口", "Open WardType");
            quickItem.Header = I18n.S("打开快捷填充", "Quick Access Autofill");
            lockItem.Header = I18n.S("锁定保管库", "Lock Vault");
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
}
