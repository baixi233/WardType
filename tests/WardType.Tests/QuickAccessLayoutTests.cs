using Avalonia;
using WardType.App.Views;
using WardType.Core.Platform;
using Xunit;

namespace WardType.Tests;

public sealed class QuickAccessLayoutTests
{
    [Fact]
    public void Panel_Stays_Centred_On_The_Working_Area_Without_Target_Bounds()
    {
        var position = QuickAccessWindow.ComputePanelPosition(
            targetBounds: null,
            workingArea: new PixelRect(0, 0, 1920, 1080),
            scaling: 1.0,
            panelWidth: 716);

        Assert.Equal(602, position.X); // (1920 - 716) / 2
        Assert.Equal(194, position.Y); // 18% of the working area height
    }

    [Fact]
    public void Panel_Follows_The_Target_Window_To_Its_Own_Display()
    {
        // Target window lives on the secondary display to the right (physical pixels).
        var bounds = new DesktopWindowBounds(2200, 120, 1200, 800);
        var position = QuickAccessWindow.ComputePanelPosition(
            bounds,
            workingArea: new PixelRect(1920, 0, 1920, 1080),
            scaling: 1.0,
            panelWidth: 716);

        Assert.Equal(2442, position.X); // centred on the window centre (2800) minus half the panel
        Assert.Equal(194, position.Y);
    }

    [Fact]
    public void Panel_Is_Clamped_Inside_The_Display_Working_Area()
    {
        // Target centre (3600) would push the panel past the right edge of the display (3124).
        var bounds = new DesktopWindowBounds(3400, 200, 400, 300);
        var position = QuickAccessWindow.ComputePanelPosition(
            bounds,
            workingArea: new PixelRect(1920, 0, 1920, 1080),
            scaling: 1.0,
            panelWidth: 716);

        Assert.Equal(1920 + 1920 - 716, position.X);
    }

    [Fact]
    public void Panel_Accounts_For_Display_Scaling_And_Offset_Working_Area()
    {
        var bounds = new DesktopWindowBounds(600, 300, 800, 600);
        var position = QuickAccessWindow.ComputePanelPosition(
            bounds,
            workingArea: new PixelRect(0, 40, 2880, 1620),
            scaling: 1.5,
            panelWidth: 716);

        Assert.Equal(463, position.X); // 1000 centre - 537 half of 716*1.5
        Assert.Equal(331, position.Y); // 40 + 18% of 1620
    }
}
