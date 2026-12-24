using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WardType.App.Services;
using WardType.App.Views;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// The toast is the only feedback channel that survives a hidden shell, so its single-instance,
/// replacement, de-duplication and shutdown behaviour is pinned here.
/// </summary>
[Collection("GlobalI18n")]
public sealed class NoticeCenterTests
{
    private static string TextOf(NoticeToastWindow toast) =>
        string.Join("|", toast.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    [AvaloniaFact]
    public void ShowsOneToastAndReplacesItWithTheNextMessage()
    {
        var center = new NoticeCenter();
        try
        {
            center.Show("first", NoticeLevel.Success);
            Dispatcher.UIThread.RunJobs();
            var first = Assert.IsType<NoticeToastWindow>(center.ActiveToast);
            Assert.Contains("first", TextOf(first));

            center.Show("second", NoticeLevel.Error);
            Dispatcher.UIThread.RunJobs();
            var second = Assert.IsType<NoticeToastWindow>(center.ActiveToast);
            Assert.NotSame(first, second);
            Assert.Contains("second", TextOf(second));
            Assert.False(first.IsVisible);
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void RepeatedMessageKeepsTheVisibleToast()
    {
        var center = new NoticeCenter();
        try
        {
            center.Show("same", NoticeLevel.Warning);
            Dispatcher.UIThread.RunJobs();
            var toast = Assert.IsType<NoticeToastWindow>(center.ActiveToast);

            center.Show("same", NoticeLevel.Warning);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(toast, center.ActiveToast);
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ShutdownSuppressesFurtherToasts()
    {
        var center = new NoticeCenter();
        center.SetShuttingDown();
        center.Show("ignored", NoticeLevel.Info);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(center.ActiveToast);
    }

    [AvaloniaFact]
    public void LevelsUseDistinctDurations()
    {
        var center = new NoticeCenter();
        try
        {
            center.Show("ok", NoticeLevel.Success);
            Dispatcher.UIThread.RunJobs();
            var toast = Assert.IsType<NoticeToastWindow>(center.ActiveToast);
            // SizeToContent ignores MinWidth on the window, so the content carries it; a short
            // message must still render as a readable pill instead of a 95 px sliver.
            Assert.True(toast.Bounds.Width >= 204 - 2, $"short toast width was {toast.Bounds.Width}");
            Assert.True(toast.Bounds.Height >= 52 - 2, $"short toast height was {toast.Bounds.Height}");
            Assert.Equal(TimeSpan.FromSeconds(2.5), toast.Duration);

            center.Show("bad", NoticeLevel.Error);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(TimeSpan.FromSeconds(5.5), center.ActiveToast!.Duration);
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }


    [AvaloniaFact]
    public void UnattendedNoticesStaySilentWhileTheShellIsActive()
    {
        var center = new NoticeCenter();
        try
        {
            center.ShellActiveProvider = () => true;
            center.ShowWhenUnattended("lock state is visible", NoticeLevel.Info);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(center.ActiveToast);

            center.ShellActiveProvider = () => false;
            center.ShowWhenUnattended("nobody is watching", NoticeLevel.Warning);
            Dispatcher.UIThread.RunJobs();
            var toast = Assert.IsType<NoticeToastWindow>(center.ActiveToast);
            Assert.Contains("nobody is watching", TextOf(toast));
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void LongMessagesStayWithinTheToastWidthAndTwoLines()
    {
        var center = new NoticeCenter();
        try
        {
            center.Show(
                "这是一条很长的通知，用来确认提示框不会超出最大宽度，并且最多显示两行，超出部分以省略号结束。" +
                "这是一条很长的通知，用来确认提示框不会超出最大宽度。",
                NoticeLevel.Warning);
            Dispatcher.UIThread.RunJobs();
            var toast = Assert.IsType<NoticeToastWindow>(center.ActiveToast);
            Assert.True(toast.Bounds.Width <= 420 + 2, $"toast width was {toast.Bounds.Width}");
            Assert.True(toast.Bounds.Width >= 204 - 2, $"toast width was {toast.Bounds.Width}");
            Assert.True(toast.Bounds.Height >= 52 - 2, $"toast height was {toast.Bounds.Height}");
            var text = Assert.Single(toast.GetVisualDescendants().OfType<TextBlock>());
            Assert.Equal(6, text.MaxLines);

            center.Show("short info message", NoticeLevel.Info);
            Dispatcher.UIThread.RunJobs();
            var infoText = Assert.Single(center.ActiveToast!.GetVisualDescendants().OfType<TextBlock>());
            Assert.Equal(2, infoText.MaxLines);
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task ToastDismissesItselfAfterItsDuration()
    {
        var center = new NoticeCenter();
        try
        {
            // A direct window with a short duration keeps the test fast; the centre only maps
            // level to duration, so this exercises the same dismissal path.
            var shortToast = new NoticeToastWindow(null, "expires soon", NoticeLevel.Info,
                TimeSpan.FromMilliseconds(300));
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            shortToast.Closed += (_, _) => closed.TrySetResult();
            shortToast.Show();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(shortToast.IsVisible);
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void WarningsAreAnnouncedAssertivelyAndSuccessPolitely()
    {
        var center = new NoticeCenter();
        try
        {
            var samples = new[]
            {
                (NoticeLevel.Success, AutomationLiveSetting.Polite),
                (NoticeLevel.Info, AutomationLiveSetting.Polite),
                (NoticeLevel.Warning, AutomationLiveSetting.Assertive),
                (NoticeLevel.Error, AutomationLiveSetting.Assertive)
            };
            foreach (var (level, expected) in samples)
            {
                center.Show($"live {level}", level);
                Dispatcher.UIThread.RunJobs();
                var text = Assert.Single(center.ActiveToast!.GetVisualDescendants().OfType<TextBlock>());
                Assert.Equal(expected, AutomationProperties.GetLiveSetting(text));
            }
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void RepeatedReplacementsLeaveNoToastBehind()
    {
        var center = new NoticeCenter();
        try
        {
            NoticeToastWindow? previous = null;
            for (int i = 0; i < 40; i++)
            {
                center.Show($"message {i}", i % 2 == 0 ? NoticeLevel.Info : NoticeLevel.Error);
                Dispatcher.UIThread.RunJobs();
                var current = Assert.IsType<NoticeToastWindow>(center.ActiveToast);
                if (previous != null)
                {
                    Assert.NotSame(previous, current);
                    Assert.False(previous.IsVisible, $"toast {i - 1} was left open");
                }
                previous = current;
            }
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void EveryLevelRendersWithoutTakingFocus()
    {
        var center = new NoticeCenter();
        try
        {
            foreach (var level in new[]
                     {
                         NoticeLevel.Success, NoticeLevel.Info, NoticeLevel.Warning, NoticeLevel.Error
                     })
            {
                center.Show($"level {level}", level);
                Dispatcher.UIThread.RunJobs();
                var toast = Assert.IsType<NoticeToastWindow>(center.ActiveToast);
                Assert.False(toast.ShowActivated, $"{level} must not take focus");
                Assert.False(toast.ShowInTaskbar, $"{level} must stay out of the taskbar");
                using var frame = toast.CaptureRenderedFrame();
                Assert.NotNull(frame);
            }
        }
        finally
        {
            center.SetShuttingDown();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
