using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using WardType.App.Platform.MacOS;
using WardType.App.UI;
using WardType.Core.Platform;

namespace WardType.App.Views;

internal sealed class WindowTargetOutline
{
    private Window? _window;
    private DesktopWindowBounds? _visibleBounds;
    private IDisposable? _confirmation;

    public void Update(InspectedWindowInfo? target)
    {
        _confirmation?.Dispose();
        _confirmation = null;

        if (target?.Bounds is not { Width: > 0, Height: > 0 } bounds)
        {
            _window?.Hide();
            _visibleBounds = null;
            return;
        }

        var window = _window ??= CreateWindow();
        if (window.Content is Border border)
            border.Opacity = 1;

        if (_visibleBounds == bounds && window.IsVisible)
            return;

        window.Position = new PixelPoint((int)Math.Round(bounds.X), (int)Math.Round(bounds.Y));
        // Avalonia's Cocoa backend uses desktop points even on Retina displays.
        double scaling = 1;
        if (OperatingSystem.IsWindows())
        {
            var center = new PixelPoint(
                (int)Math.Round(bounds.X + bounds.Width / 2),
                (int)Math.Round(bounds.Y + bounds.Height / 2));
            double screenScale = window.Screens?.ScreenFromPoint(center)?.Scaling ?? window.RenderScaling;
            scaling = screenScale > 0 ? screenScale : 1;
        }
        window.Width = bounds.Width / scaling;
        window.Height = bounds.Height / scaling;
        if (!window.IsVisible)
        {
            window.Show();
            var handle = window.TryGetPlatformHandle();
            if (OperatingSystem.IsMacOS() && handle is { HandleDescriptor: "NSWindow" })
                MacOsInterop.SendVoid(handle.Handle, MacOsInterop.sel_registerName("orderFrontRegardless"));
        }

        _visibleBounds = bounds;
    }

    public void ConfirmCapture(InspectedWindowInfo? target)
    {
        Update(target);
        if (_visibleBounds == null || _window?.Content is not Border border)
        {
            Clear();
            return;
        }

        _confirmation?.Dispose();
        // Hide the outline first to separate the confirmation flashes from the steady drag outline.
        border.Opacity = 0;
        const int flashCount = 3;
        int step = 0;
        _confirmation = DispatcherTimer.Run(() =>
        {
            if (++step == flashCount * 2)
            {
                Clear();
                return false;
            }

            border.Opacity = step % 2;
            return true;
        }, TimeSpan.FromMilliseconds(150));
    }

    public void Clear()
    {
        _confirmation?.Dispose();
        _confirmation = null;
        _window?.Close();
        _window = null;
        _visibleBounds = null;
    }

    private static Window CreateWindow()
    {
        var window = new Window
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            CanResize = false,
            Focusable = false,
            IsHitTestVisible = false,
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = true,
            SystemDecorations = SystemDecorations.None,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Background = Brushes.Transparent,
            Content = new Border
            {
                BorderBrush = UiPalette.Accent,
                BorderThickness = new Thickness(4),
                CornerRadius = new CornerRadius(6)
            }
        };

        if (OperatingSystem.IsWindows())
        {
            const uint noActivate = 0x08000000;
            Win32Properties.AddWindowStylesCallback(window, (style, exStyle) => (style, exStyle | noActivate));
            Win32Properties.AddWndProcHookCallback(window, HitTestOutline);
        }
        else if (OperatingSystem.IsMacOS() && window.TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } handle)
        {
            MacOsInterop.SendVoid(handle.Handle, MacOsInterop.sel_registerName("setIgnoresMouseEvents:"), true);
            MacOsInterop.SendVoid(handle.Handle, MacOsInterop.sel_registerName("setHasShadow:"), false);
        }

        return window;
    }

    private static nint HitTestOutline(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        const uint nonClientHitTest = 0x0084;
        const int hitTransparent = -1;
        if (message != nonClientHitTest) return nint.Zero;

        // The drag probe's WindowFromPoint call runs on this window's UI thread.
        handled = true;
        return hitTransparent;
    }
}
