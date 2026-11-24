using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using WardType.App.Services;
using WardType.App.UI;
using WardType.App.Views;

namespace WardType.App;

public partial class App : Application
{
    public static bool StartInTrayMode { get; set; }

    private AppController? _controller;
    private MainWindow? _mainWindow;
    private TrayIcon? _trayIcon;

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
                _trayIcon?.Dispose();
                _controller?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupSystemTray(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var openItem = new NativeMenuItem("打开 WardType 主窗口");
        openItem.Click += (_, _) => _mainWindow?.ShowFromTray();

        var quickItem = new NativeMenuItem("打开快捷填充");
        quickItem.Click += (_, _) => _mainWindow?.ShowOrActivateQuickAccess();

        var lockItem = new NativeMenuItem("锁定保管库");
        lockItem.Click += (_, _) => _controller?.LockVault("已从系统托盘锁定保管库。");

        var exitItem = new NativeMenuItem("退出 WardType");
        exitItem.Click += (_, _) =>
        {
            _mainWindow?.RequestRealExit();
            desktop.Shutdown();
        };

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
