using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using WardType.App.UI;
using WardType.Core.Localization;

namespace WardType.App.Views;

/// <summary>
/// Read-only viewer for the consolidated third-party notices embedded in the executable, so the
/// license obligation survives any packaging or extraction method.
/// </summary>
public sealed class ThirdPartyNoticesDialog : Window
{
    internal const string NoticesResourceName = "WardType.Assets.ThirdPartyNotices.txt";

    public ThirdPartyNoticesDialog(Action? onActivity = null)
    {
        if (onActivity != null)
            UiControls.TrackActivity(this, onActivity);
        Title = I18n.Get("pro.third_party_licenses");
        Icon = UiPalette.CreateBrandWindowIcon();
        Width = 760;
        Height = 620;
        MinWidth = 520;
        MinHeight = 360;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = UiPalette.CanvasBg;

        var notices = new SelectableTextBlock
        {
            Text = LoadNotices(),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = UiPalette.InkPrimary
        };

        var scroller = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(18, 14), Child = notices },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        Content = UiControls.WrapImmersiveDialogChrome(
            this,
            Title,
            null,
            body: UiControls.Card(scroller, padding: new Thickness(0)));

        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }

    private static string LoadNotices()
    {
        // The resource is part of every build, so a null stream means the build itself is broken.
        using var stream = typeof(ThirdPartyNoticesDialog).Assembly
            .GetManifestResourceStream(NoticesResourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource {NoticesResourceName}.");

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
