using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using WardType.App.Platform.MacOS;
using WardType.App.UI;
using WardType.Core.Localization;

namespace WardType.App.Views;

internal sealed class AutoTypeToastWindow : Window
{
    private const int ExtendedWindowStyle = -20;
    private const int NoActivateStyle = 0x08000000;

    public AutoTypeToastWindow(Screen? screen, bool totpCopied)
    {
        Title = "WardType";
        Width = totpCopied ? 302 : 204;
        Height = 52;
        CanResize = false;
        Focusable = false;
        IsHitTestVisible = false;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;

        Content = new Border
        {
            Background = UiPalette.CardBg,
            BorderBrush = UiPalette.BorderStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(26),
            Padding = new Thickness(14, 7),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    UiIcons.Create(UiIcons.Check, 17, UiPalette.EmeraldText),
                    new TextBlock
                    {
                        [Grid.ColumnProperty] = 1,
                        Margin = new Thickness(8, 0, 0, 0),
                        Text = I18n.Get(totpCopied ? "auto_type.toast.totp_copied" : "auto_type.toast.completed"),
                        Foreground = UiPalette.InkPrimary,
                        FontSize = 13,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 2
                    }
                }
            }
        };

        if (screen != null)
        {
            var area = screen.WorkingArea;
            double scaling = screen.Scaling > 0 ? screen.Scaling : 1;
            Width = Math.Min(Width, Math.Max(1, area.Width / scaling - 24));
            int widthInPixels = (int)Math.Round(Width * scaling);
            int offsetFromBottom = (int)Math.Round((Height + 36) * scaling);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(area.X + (area.Width - widthInPixels) / 2,
                Math.Max(area.Y, area.Bottom - offsetFromBottom));
        }

        var handle = TryGetPlatformHandle();
        if (OperatingSystem.IsWindows() && handle is { HandleDescriptor: "HWND" })
        {
            int styles = GetWindowLong(handle.Handle, ExtendedWindowStyle);
            _ = SetWindowLong(handle.Handle, ExtendedWindowStyle, styles | NoActivateStyle);
        }
        else if (OperatingSystem.IsMacOS() && handle is { HandleDescriptor: "NSWindow" })
        {
            MacOsInterop.SendVoid(handle.Handle, MacOsInterop.sel_registerName("setIgnoresMouseEvents:"), true);
            Opened += (_, _) => MacOsInterop.SendVoid(handle.Handle, MacOsInterop.sel_registerName("orderFrontRegardless"));
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) => Close();
        Opened += (_, _) => timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);
}
