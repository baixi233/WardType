using System.Runtime.InteropServices;
using WardType.App.Platform.Windows;
using WardType.Core.Configuration;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// Global hotkeys and session/power notifications are hosted on the service's own hidden window,
/// so they must work before any (visible) main window exists.
/// </summary>
public sealed class HotkeyHostWindowTests
{
    private const uint VirtualKeyF13 = 0x7C;

    [Fact]
    public void Host_Window_Is_Created_Hidden_Without_Attaching_A_Main_Window()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var service = new Win32HotkeyAndSessionService();
        service.Start();

        nint host = service.HostWindowHandle;
        Assert.NotEqual(nint.Zero, host);
        Assert.True(IsWindow(host));
        Assert.False(IsWindowVisible(host));
        Assert.True(service.TryRegister(HotkeyModifiers.Control, VirtualKeyF13));
        Assert.True(service.IsRegistered);

        service.Unregister();
        Assert.False(service.IsRegistered);
    }

    [Fact]
    public void Disposing_The_Service_Destroys_The_Host_Window()
    {
        if (!OperatingSystem.IsWindows()) return;

        nint host;
        using (var service = new Win32HotkeyAndSessionService())
        {
            service.Start();
            host = service.HostWindowHandle;
            Assert.NotEqual(nint.Zero, host);
        }

        Assert.False(IsWindow(host));
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hWnd);
}
