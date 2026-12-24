using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using WardType.App.Platform.MacOS;
using WardType.App.Services;
using WardType.App.UI;

namespace WardType.App.Views;

/// <summary>
/// A short, non-interactive notification shown near the bottom of a screen. It never takes focus
/// (a tray action must not steal the caret from the window the user is typing into) and closes itself;
/// <see cref="Services.NoticeCenter"/> owns the single instance.
/// </summary>
internal sealed class NoticeToastWindow : Window
{
    private const int ExtendedWindowStyle = -20;
    private const int NoActivateStyle = 0x08000000;
    private const double MinToastWidth = 204;
    private const double MaxToastWidth = 420;
    private const double BottomOffset = 36;

    private readonly TimeSpan _duration;
    private readonly CancellationTokenSource _dismissCts = new();
    private readonly object _dismissLock = new();
    private bool _dismissDisposed;

    public NoticeToastWindow(Screen? screen, string message, NoticeLevel level, TimeSpan duration)
    {
        Title = "WardType";
        Width = MinToastWidth;
        // SizeToContent ignores Width, so the minimum has to be enforced separately; without it a
        // three-character message shrinks into a 95 px pill.
        MinWidth = MinToastWidth;
        MinHeight = 52;
        MaxWidth = MaxToastWidth;
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        Focusable = false;
        IsHitTestVisible = false;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;

        var (icon, accent) = level switch
        {
            NoticeLevel.Success => (UiIcons.Check, UiPalette.EmeraldText),
            NoticeLevel.Warning => (UiIcons.Warning, UiPalette.AmberText),
            NoticeLevel.Error => (UiIcons.Error, UiPalette.DangerText),
            _ => (UiIcons.Info, UiPalette.Accent)
        };

        var text = new TextBlock
        {
            [Grid.ColumnProperty] = 1,
            Margin = new Thickness(8, 0, 0, 0),
            Text = message,
            Foreground = UiPalette.InkPrimary,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = level is NoticeLevel.Error or NoticeLevel.Warning ? 6 : 2,
            MaxWidth = MaxToastWidth - 40
        };
        // Screen readers cannot focus this window, so announce it as a live region instead.
        AutomationProperties.SetLiveSetting(text,
            level is NoticeLevel.Error or NoticeLevel.Warning
                ? AutomationLiveSetting.Assertive
                : AutomationLiveSetting.Polite);

        Content = new Border
        {
            // Window MinWidth/MinHeight are ignored while SizeToContent is active, so the minimum is
            // carried by the content (minus the border padding on each side).
            MinWidth = MinToastWidth,
            MinHeight = 52,
            Background = UiPalette.CardBg,
            BorderBrush = UiPalette.BorderStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(26),
            Padding = new Thickness(14, 7),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Children = { UiIcons.Create(icon, 17, accent), text }
            }
        };

        _duration = duration;

        // Place it before the first frame so the window never flashes at the OS default position,
        // and switch to Manual so Show() does not snap it back to the centre of the screen.
        screen ??= Screens?.Primary;
        if (screen != null)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = BottomCentered(screen, MinToastWidth, 52);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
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

        Opened += (_, _) =>
        {
            // Re-centre with the measured size.
            if (screen != null) Position = BottomCentered(screen, Bounds.Width, Bounds.Height);
        };
        // Dismiss on a plain delay rather than a DispatcherTimer: the timer only advances while a
        // dispatcher loop runs, and a missed tick would leave the toast on screen forever.
        _ = DismissAfterAsync(duration);
        Closed += (_, _) =>
        {
            lock (_dismissLock)
            {
                if (!_dismissDisposed && !_dismissCts.IsCancellationRequested)
                    _dismissCts.Cancel();
            }
        };
    }

    /// <summary>Exposed for tests: how long this toast stays up.</summary>
    internal TimeSpan Duration => _duration;

    private async Task DismissAfterAsync(TimeSpan delay)
    {
        CancellationToken token;
        lock (_dismissLock)
        {
            if (_dismissDisposed) return;
            token = _dismissCts.Token;
        }

        try
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;

            if (Dispatcher.UIThread.CheckAccess())
            {
                Close();
            }
            else
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!token.IsCancellationRequested) Close();
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Toast closed before timeout elapsed.
        }
        finally
        {
            lock (_dismissLock)
            {
                _dismissDisposed = true;
                _dismissCts.Dispose();
            }
        }
    }

    private static PixelPoint BottomCentered(Screen screen, double width, double height)
    {
        var area = screen.WorkingArea;
        double scaling = screen.Scaling > 0 ? screen.Scaling : 1;
        int widthInPixels = (int)Math.Round(width * scaling);
        int offsetFromBottom = (int)Math.Round((height + BottomOffset) * scaling);
        return new PixelPoint(
            area.X + (area.Width - widthInPixels) / 2,
            Math.Max(area.Y, area.Bottom - offsetFromBottom));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);
}
