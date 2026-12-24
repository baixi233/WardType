using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using System.Runtime.InteropServices;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Localization;

namespace WardType.App.UI;

/// <summary>
/// Centralized Semi.Avalonia-aligned dynamic color tokens (Light &amp; Dark), deterministic avatar brushes,
/// and procedural HiDPI brand icon loader.
/// Reads official Semi Design semantic tokens (<c>SemiColor*</c>) from <see cref="Application.Current"/>
/// whenever <see cref="ApplyTheme"/> runs so all surfaces harmonize seamlessly with <c>SemiTheme</c>.
/// </summary>
public static class UiPalette
{
    public static readonly FontFamily MonoFont = new("Consolas, Cascadia Mono, Menlo, monospace");

    public static bool IsDarkMode { get; private set; }

    // Sidebar (Theme-adaptive Semi Design navigation rail: airy cool-light in Light mode, obsidian in Dark mode)
    public static readonly SolidColorBrush RailBg = new(Color.Parse("#F3F5F8"));
    public static readonly SolidColorBrush RailCardBg = new(Color.Parse("#FFFFFF"));
    public static readonly SolidColorBrush RailHoverBg = new(Color.Parse("#E6E8EA"));
    public static readonly SolidColorBrush RailActiveBg = new(Color.Parse("#EAF5FF"));
    public static readonly SolidColorBrush RailTextPrimary = new(Color.Parse("#1C1F23"));
    public static readonly SolidColorBrush RailTextMuted = new(Color.Parse("#6B7075"));
    public static readonly SolidColorBrush RailBorder = new(Color.Parse("#E6E8EA"));

    // Main Canvas & Surfaces (Derived from SemiColorBackground0/1, SemiGrey0, SemiColorFill0, SemiColorBorder)
    public static readonly SolidColorBrush CanvasBg = new(Color.Parse("#F5F6F8"));
    public static readonly SolidColorBrush ListPaneBg = new(Color.Parse("#FFFFFF"));
    public static readonly SolidColorBrush CardBg = new(Color.Parse("#FFFFFF"));
    public static readonly SolidColorBrush SubtleSurfaceBg = new(Color.Parse("#F9F9F9"));
    public static readonly SolidColorBrush BorderSubtle = new(Color.Parse("#E6E8EA"));
    public static readonly SolidColorBrush BorderStrong = new(Color.Parse("#C6CACD"));

    // Typography (Derived from SemiColorText0 / SemiColorText1 / SemiColorText2)
    public static readonly SolidColorBrush InkPrimary = new(Color.Parse("#1C1F23"));
    public static readonly SolidColorBrush InkSecondary = new(Color.Parse("#41464C"));
    public static readonly SolidColorBrush InkMuted = new(Color.Parse("#6B7075"));

    // Brand Accent (Derived from SemiColorPrimary / SemiColorPrimaryPointerover / SemiColorPrimaryLight)
    public static readonly SolidColorBrush Accent = new(Color.Parse("#0064FA"));
    public static readonly SolidColorBrush AccentHover = new(Color.Parse("#0062D6"));
    public static readonly SolidColorBrush AccentSoftBg = new(Color.Parse("#EAF5FF"));
    public static readonly SolidColorBrush AccentSoftBorder = new(Color.Parse("#98CDFD"));

    // Semantic Status & Match Badges (Derived from SemiGreen / SemiOrange / SemiBlue / SemiPurple / SemiRed)
    public static readonly SolidColorBrush EmeraldText = new(Color.Parse("#30953B"));
    public static readonly SolidColorBrush EmeraldBg = new(Color.Parse("#ECF7EC"));
    public static readonly SolidColorBrush EmeraldBorder = new(Color.Parse("#A4E0A7"));

    public static readonly SolidColorBrush AmberText = new(Color.Parse("#D26700"));
    public static readonly SolidColorBrush AmberBg = new(Color.Parse("#FFF8EA"));
    public static readonly SolidColorBrush AmberBorder = new(Color.Parse("#FED998"));

    public static readonly SolidColorBrush BlueText = new(Color.Parse("#0064FA"));
    public static readonly SolidColorBrush BlueBg = new(Color.Parse("#EAF5FF"));
    public static readonly SolidColorBrush BlueBorder = new(Color.Parse("#98CDFD"));

    public static readonly SolidColorBrush PurpleText = new(Color.Parse("#871E9E"));
    public static readonly SolidColorBrush PurpleBg = new(Color.Parse("#F7E9F7"));
    public static readonly SolidColorBrush PurpleBorder = new(Color.Parse("#DD9BE0"));

    public static readonly SolidColorBrush DangerText = new(Color.Parse("#D52515"));
    public static readonly SolidColorBrush DangerBg = new(Color.Parse("#FEF2ED"));
    public static readonly SolidColorBrush DangerBorder = new(Color.Parse("#FDB7A5"));

    public static void ApplyTheme(string? mode)
    {
        string norm = (mode ?? "system").Trim().ToLowerInvariant();
        var app = Application.Current;

        if (app != null)
        {
            app.RequestedThemeVariant = norm switch
            {
                "light" => ThemeVariant.Light,
                "dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }

        bool dark = norm switch
        {
            "dark" => true,
            "light" => false,
            _ => app?.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark
        };

        IsDarkMode = dark;
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        Color Resolve(string key, string fallbackHex)
        {
            if (app != null && app.TryFindResource(key, variant, out var res))
            {
                if (res is Color c) return c;
                if (res is ISolidColorBrush sb) return sb.Color;
            }
            return Color.Parse(fallbackHex);
        }

        if (dark)
        {
            RailBg.Color = Resolve("SemiColorBackground0", "#16161A");
            RailCardBg.Color = Resolve("SemiColorBackground1", "#232429");
            RailHoverBg.Color = Resolve("SemiGrey1", "#2E3238");
            RailActiveBg.Color = Resolve("SemiColorPrimaryLight", "#1A325C");
            RailTextPrimary.Color = Resolve("SemiColorText0", "#F9F9F9");
            RailTextMuted.Color = Resolve("SemiGrey5", "#888D92");
            RailBorder.Color = Resolve("SemiGrey1", "#2E3238");

            CanvasBg.Color = Resolve("SemiColorBackground0", "#16161A");
            ListPaneBg.Color = Resolve("SemiGrey0", "#1C1F23");
            CardBg.Color = Resolve("SemiColorBackground1", "#232429");
            SubtleSurfaceBg.Color = Resolve("SemiColorBackground2", "#2B2D33");
            BorderSubtle.Color = Resolve("SemiGrey1", "#2E3238");
            BorderStrong.Color = Resolve("SemiGrey2", "#41464C");

            InkPrimary.Color = Resolve("SemiColorText0", "#F9F9F9");
            InkSecondary.Color = Resolve("SemiGrey7", "#C6CACD");
            InkMuted.Color = Resolve("SemiGrey5", "#888D92");

            Accent.Color = Resolve("SemiColorPrimary", "#54A9FF");
            AccentHover.Color = Resolve("SemiColorPrimaryPointerover", "#7FC1FF");
            AccentSoftBg.Color = Resolve("SemiBlue0", "#053170");
            AccentSoftBorder.Color = Resolve("SemiBlue2", "#135CB8");

            EmeraldText.Color = Resolve("SemiColorSuccess", "#5DC264");
            EmeraldBg.Color = Resolve("SemiGreen0", "#123C19");
            EmeraldBorder.Color = Resolve("SemiGreen2", "#277731");

            AmberText.Color = Resolve("SemiColorWarning", "#FFAE43");
            AmberBg.Color = Resolve("SemiOrange0", "#551F03");
            AmberBorder.Color = Resolve("SemiOrange2", "#AA500A");

            BlueText.Color = Resolve("SemiColorPrimary", "#54A9FF");
            BlueBg.Color = Resolve("SemiBlue0", "#053170");
            BlueBorder.Color = Resolve("SemiBlue2", "#135CB8");

            PurpleText.Color = Resolve("SemiPurple5", "#B553C2");
            PurpleBg.Color = Resolve("SemiPurple0", "#4A1061");
            PurpleBorder.Color = Resolve("SemiPurple2", "#731F8A");

            DangerText.Color = Resolve("SemiColorDanger", "#FC725A");
            DangerBg.Color = Resolve("SemiRed0", "#6C090B");
            DangerBorder.Color = Resolve("SemiRed2", "#B42019");
        }
        else
        {
            RailBg.Color = Color.Parse("#F3F5F8");
            RailCardBg.Color = Resolve("SemiColorBackground1", "#FFFFFF");
            RailHoverBg.Color = Resolve("SemiGrey1", "#E6E8EA");
            RailActiveBg.Color = Resolve("SemiColorPrimaryLight", "#EAF5FF");
            RailTextPrimary.Color = Resolve("SemiColorText0", "#1C1F23");
            RailTextMuted.Color = Resolve("SemiGrey5", "#6B7075");
            RailBorder.Color = Resolve("SemiGrey1", "#E6E8EA");

            CanvasBg.Color = Color.Parse("#F5F6F8");
            ListPaneBg.Color = Resolve("SemiColorBackground0", "#FFFFFF");
            CardBg.Color = Resolve("SemiColorBackground1", "#FFFFFF");
            SubtleSurfaceBg.Color = Resolve("SemiGrey0", "#F9F9F9");
            BorderSubtle.Color = Resolve("SemiGrey1", "#E6E8EA");
            BorderStrong.Color = Resolve("SemiGrey2", "#C6CACD");

            InkPrimary.Color = Resolve("SemiColorText0", "#1C1F23");
            InkSecondary.Color = Resolve("SemiGrey7", "#41464C");
            InkMuted.Color = Resolve("SemiGrey5", "#6B7075");

            Accent.Color = Resolve("SemiColorPrimary", "#0064FA");
            AccentHover.Color = Resolve("SemiColorPrimaryPointerover", "#0062D6");
            AccentSoftBg.Color = Resolve("SemiColorPrimaryLight", "#EAF5FF");
            AccentSoftBorder.Color = Resolve("SemiBlue2", "#98CDFD");

            EmeraldText.Color = Resolve("SemiGreen6", "#30953B");
            EmeraldBg.Color = Resolve("SemiColorSuccessLight", "#ECF7EC");
            EmeraldBorder.Color = Resolve("SemiGreen2", "#A4E0A7");

            AmberText.Color = Resolve("SemiOrange6", "#D26700");
            AmberBg.Color = Resolve("SemiColorWarningLight", "#FFF8EA");
            AmberBorder.Color = Resolve("SemiOrange2", "#FED998");

            BlueText.Color = Resolve("SemiColorPrimary", "#0064FA");
            BlueBg.Color = Resolve("SemiColorPrimaryLight", "#EAF5FF");
            BlueBorder.Color = Resolve("SemiBlue2", "#98CDFD");

            PurpleText.Color = Resolve("SemiPurple6", "#871E9E");
            PurpleBg.Color = Resolve("SemiPurple0", "#F7E9F7");
            PurpleBorder.Color = Resolve("SemiPurple2", "#DD9BE0");

            DangerText.Color = Resolve("SemiRed6", "#D52515");
            DangerBg.Color = Resolve("SemiColorDangerLight", "#FEF2ED");
            DangerBorder.Color = Resolve("SemiRed2", "#FDB7A5");
        }
    }

    private static readonly IBrush[] AvatarPalette =
    {
        new SolidColorBrush(Color.Parse("#0064FA")),
        new SolidColorBrush(Color.Parse("#3F51B5")),
        new SolidColorBrush(Color.Parse("#05A4B6")),
        new SolidColorBrush(Color.Parse("#3BB346")),
        new SolidColorBrush(Color.Parse("#FC8800")),
        new SolidColorBrush(Color.Parse("#6A3AC7")),
        new SolidColorBrush(Color.Parse("#E91E63"))
    };

    public static IBrush AvatarBrushFor(string seed)
    {
        if (string.IsNullOrEmpty(seed)) return AvatarPalette[0];
        uint hash = 2166136261;
        foreach (char ch in seed)
            hash = (hash ^ ch) * 16777619;
        return AvatarPalette[hash % (uint)AvatarPalette.Length];
    }

    private static readonly Lazy<WindowIcon> CachedBrandWindowIcon = new(() =>
    {
        using var iconStream = typeof(UiPalette).Assembly.GetManifestResourceStream("WardType.Assets.WardType.ico");
        if (iconStream != null)
        {
            return new WindowIcon(iconStream);
        }

        const int size = 32;
        using var bmp = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var ms = new MemoryStream();
        bmp.Save(ms);
        ms.Position = 0;
        return new WindowIcon(ms);
    });

    public static WindowIcon CreateBrandWindowIcon() => CachedBrandWindowIcon.Value;

    public static Bitmap? CreateBitmapFromBgra(int width, int height, byte[] bgra)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return null;

        var wb = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using (var fb = wb.Lock())
        {
            System.Runtime.InteropServices.Marshal.Copy(bgra, 0, fb.Address, width * height * 4);
        }
        return wb;
    }
}

public static class UiIcons
{
    public const string Check = "M9 16.2 4.8 12l-1.4 1.4L9 19 21 7l-1.4-1.4z";
    public const string Shield = "M12 2L4 5v6.09c0 5.05 3.41 9.76 8 10.91 4.59-1.15 8-5.86 8-10.91V5l-8-3zm0 5a3 3 0 0 1 3 3c0 1.3-.84 2.4-2 2.82V17h-2v-4.18A2.99 2.99 0 0 1 9 10a3 3 0 0 1 3-3z";
    public const string Vault = "M4 6a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6zm8 3a3 3 0 1 0 0 6 3 3 0 0 0 0-6zm-5 3a5 5 0 1 1 10 0 5 5 0 0 1-10 0z";
    public const string Cpu = "M9 3v2H7a2 2 0 0 0-2 2v2H3v2h2v2H3v2h2v2a2 2 0 0 0 2 2h2v2h2v-2h2v2h2v-2h2a2 2 0 0 0 2-2v-2h2v-2h-2v-2h2V9h-2V7a2 2 0 0 0-2-2h-2V3h-2v2h-2V3H9zm0 6h6v6H9V9z";
    public const string Settings = "M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58a.49.49 0 0 0 .12-.61l-1.92-3.32a.49.49 0 0 0-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54a.484.484 0 0 0-.48-.41h-3.84c-.24 0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96a.49.49 0 0 0-.59.22L2.74 8.87c-.12.21-.08.47.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58a.49.49 0 0 0-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6A3.6 3.6 0 1 1 12 8.4a3.6 3.6 0 0 1 0 7.2z";
    public const string Search = "M15.5 14h-.79l-.28-.27A6.471 6.471 0 0 0 16 9.5 6.5 6.5 0 1 0 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14z";
    public const string Plus = "M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z";
    public const string Refresh = "M17.65 6.35A7.958 7.958 0 0 0 12 4c-4.42 0-7.99 3.58-7.99 8s3.57 8 7.99 8c3.73 0 6.84-2.55 7.73-6h-2.08A5.99 5.99 0 0 1 12 18c-3.31 0-6-2.69-6-6s2.69-6 6-6c1.66 0 3.14.69 4.22 1.78L13 11h7V4l-2.35 2.35z";
    public const string Copy = "M16 1H4c-1.1 0-2 .9-2 2v14h2V3h12V1zm3 4H8c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h11c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm0 16H8V7h11v14z";
    public const string Eye = "M12 4.5C7 4.5 2.73 7.61 1 12c1.73 4.39 6 7.5 11 7.5s9.27-3.11 11-7.5c-1.73-4.39-6-7.5-11-7.5zM12 17c-2.76 0-5-2.24-5-5s2.24-5 5-5 5 2.24 5 5-2.24 5-5 5zm0-8c-1.66 0-3 1.34-3 3s1.34 3 3 3 3-1.34 3-3-1.34-3-3-3z";
    public const string Crosshair = "M12 2a1 1 0 0 1 1 1v2.07A7.002 7.002 0 0 1 18.93 11H21a1 1 0 1 1 0 2h-2.07A7.002 7.002 0 0 1 13 18.93V21a1 1 0 1 1-2 0v-2.07A7.002 7.002 0 0 1 5.07 13H3a1 1 0 1 1 0-2h2.07A7.002 7.002 0 0 1 11 5.07V3a1 1 0 0 1 1-1zm0 5a5 5 0 1 0 0 10 5 5 0 0 0 0-10zm0 3a2 2 0 1 1 0 4 2 2 0 0 1 0-4z";
    public const string Bolt = "M11 21h-1l1-7H7.5c-.58 0-.57-.32-.38-.66l.1-.16L12.5 3h1l-1 7h3.5c.49 0 .56.33.47.51l-.07.15L11 21z";
    public const string Lock = "M18 8h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm-6 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm3.1-9H8.9V6c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2z";
    public const string Unlock = "M12 17c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm6-9h-1V6c0-2.76-2.24-5-5-5-2.28 0-4.27 1.54-4.84 3.75-.14.54.18 1.08.72 1.22.53.14 1.08-.18 1.22-.72C9.44 3.93 10.63 3 12 3c1.65 0 3 1.35 3 3v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2z";
    public const string Trash = "M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z";
    public const string Edit = "M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04a.996.996 0 0 0 0-1.41l-2.34-2.34a.996.996 0 0 0-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z";
    public const string Key = "M12.65 10C11.83 7.67 9.61 6 7 6c-3.31 0-6 2.69-6 6s2.69 6 6 6c2.61 0 4.83-1.67 5.65-4H17v4h4v-4h2v-4H12.65zM7 14c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2z";
    public const string Globe = "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-1 17.93c-3.95-.49-7-3.85-7-7.93 0-.62.08-1.21.21-1.79L9 15v1c0 1.1.9 2 2 2v1.93zm6.9-2.54c-.26-.81-1-1.39-1.9-1.39h-1v-3c0-.55-.45-1-1-1H8v-2h2c.55 0 1-.45 1-1V7h2c1.1 0 2-.9 2-2v-.41c2.93 1.19 5 4.06 5 7.41 0 2.08-.8 3.97-2.1 5.39z";
    public const string Sparkles = "M19 9l1.25-2.75L23 5l-2.75-1.25L19 1l-1.25 2.75L15 5l2.75 1.25L19 9zm-7.5.5L9 4 6.5 9.5 1 12l5.5 2.5L9 20l2.5-5.5L17 12l-5.5-2.5zM19 15l-1.25 2.75L15 19l2.75 1.25L19 23l1.25-2.75L23 19l-2.75-1.25L19 15z";
    public const string Shuffle = "M10.59 9.17 5.41 4 4 5.41l5.17 5.17 1.42-1.41zM14.5 4l2.04 2.04L4 18.59 5.41 20 17.96 7.46 20 9.5V4h-5.5zm.33 9.41-1.41 1.41 3.13 3.13L14.5 20H20v-5.5l-2.04 2.04-3.13-3.13z";
    public const string Star = "M12 17.27L18.18 21l-1.64-7.03L22 9.24l-7.19-.61L12 2 9.19 8.63 2 9.24l5.46 4.73L5.82 21z";
    public const string Keyboard = "M20 5H4c-1.1 0-1.99.9-1.99 2L2 17c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm-9 3h2v2h-2V8zm0 3h2v2h-2v-2zM8 8h2v2H8V8zm0 3h2v2H8v-2zm-1 2H5v-2h2v2zm0-3H5V8h2v2zm9 7H8v-2h8v2zm0-4h-2v-2h2v2zm0-3h-2V8h2v2zm3 3h-2v-2h2v2zm0-3h-2V8h2v2z";
    public const string WinMin = "M4 12h16v1.5H4z";
    public const string WinMax = "M5 5h14v14H5V5zm1.5 1.5v11h11v-11h-11z";
    public const string WinRestore = "M7 5h12v12h-2v-1.5h.5v-9h-9V7H7V5zm-2 4h10v10H5V9zm1.5 1.5v7h7v-7h-7z";
    public const string WinClose = "M6.4 5L12 10.6 17.6 5 19 6.4 13.4 12 19 17.6 17.6 19 12 13.4 6.4 19 5 17.6 10.6 12 5 6.4 6.4 5z";
    public const string Sun = "M12 7a5 5 0 1 0 0 10 5 5 0 0 0 0-10zm0-5a1 1 0 0 1 1 1v2a1 1 0 1 1-2 0V3a1 1 0 0 1 1-1zm0 16a1 1 0 0 1 1 1v2a1 1 0 1 1-2 0v-2a1 1 0 0 1 1-1zM4.22 5.64a1 1 0 0 1 1.42-1.42l1.41 1.42a1 1 0 0 1-1.41 1.41L4.22 5.64zm12.73 12.73a1 1 0 0 1 1.41-1.41l1.42 1.41a1 1 0 0 1-1.42 1.42l-1.41-1.42zM2 12a1 1 0 0 1 1-1h2a1 1 0 1 1 0 2H3a1 1 0 0 1-1-1zm16 0a1 1 0 0 1 1-1h2a1 1 0 1 1 0 2h-2a1 1 0 0 1-1-1zM4.22 18.36l1.42-1.41a1 1 0 1 1 1.41 1.41l-1.41 1.42a1 1 0 0 1-1.42-1.42zm12.73-12.72 1.41-1.42a1 1 0 0 1 1.42 1.42l-1.42 1.41a1 1 0 1 1-1.41-1.41z";
    public const string Moon = "M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z";
    public const string Monitor = "M4 5h16a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2h-6v2h3v1.5H7V20h3v-2H4a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zm0 2v9h16V7H4z";
    public const string Info = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z";
    public const string Warning = "M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2v-4h2v4z";
    public const string Error = "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 15h-2v-2h2v2zm0-4h-2V7h2v6z";
    public const string Download = "M5 20h14v-2H5v2zm7-18v11.17l3.59-3.58L17 11l-5 5-5-5 1.41-1.41L11 13.17V2h1z";
    public const string ExternalLink = "M14 3h7v7h-2V6.41l-9.29 9.3-1.42-1.42 9.3-9.29H14V3zM5 5h6v2H7v10h10v-4h2v6H5V5z";

    public static PathIcon Create(string pathData, double size = 15, IBrush? foreground = null)
    {
        var icon = new PathIcon
        {
            Data = StreamGeometry.Parse(pathData),
            Width = size,
            Height = size
        };
        if (foreground != null)
            icon.Foreground = foreground;
        return icon;
    }
}

public static class UiControls
{
    private sealed record FillPresetChoice(FillPreset Preset, string Label)
    {
        public override string ToString() => Label;
    }

    internal static ComboBox CreateFillPresetCombo(Preferences? shortcutSource = null)
    {
        string WithShortcut(string label, string shortcutId) => shortcutSource == null
            ? label
            : $"{label} ({shortcutSource.GetShortcutLabel(shortcutId)})";

        return new ComboBox
        {
            ItemsSource = new FillPresetChoice[]
            {
                new(FillPreset.SmartSequence, I18n.Get("auto_type.mode.smart")),
                new(FillPreset.FillAndSubmit, I18n.Get("auto_type.mode.fill_and_submit")),
                new(FillPreset.UsernameOnly, WithShortcut(I18n.Get("auto_type.mode.username_only"), ShortcutIds.QuickTypeUsername)),
                new(FillPreset.PasswordOnly, WithShortcut(I18n.Get("auto_type.mode.password_only"), ShortcutIds.QuickTypePassword)),
                new(FillPreset.TotpOnly, WithShortcut(I18n.Get("auto_type.mode.totp_only"), ShortcutIds.QuickTypeTotp)),
                new(FillPreset.StandardSequence, I18n.Get("pro.standard_fill_user_pass"))
            },
            SelectedValueBinding = new Binding(nameof(FillPresetChoice.Preset))
        };
    }

    /// <summary>
    /// Binds an official Semi.Avalonia <see cref="ControlTheme"/> resource key dynamically so it responds to Light/Dark switches.
    /// </summary>
    public static T WithSemiTheme<T>(T control, string themeResourceKey) where T : StyledElement
    {
        control[!StyledElement.ThemeProperty] = new DynamicResourceExtension(themeResourceKey);
        return control;
    }

    /// <summary>
    /// Semi.Avalonia <c>CardBorder</c> with subtle elevation (<c>Shadow</c>) and optional hover state.
    /// </summary>
    public static Border Card(Control child, Thickness? padding = null, double radius = 12, bool hover = false)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(radius),
            Padding = padding ?? new Thickness(20),
            Margin = new Thickness(0),
            Child = child
        };
        WithSemiTheme(border, "CardBorder");
        border.Classes.Add("Shadow");
        if (hover) border.Classes.Add("Hover");
        return border;
    }

    public static Grid SettingToggleRow(string title, string? subtitle, ToggleSwitch toggle)
    {
        toggle.OnContent = null;
        toggle.OffContent = null;
        toggle.VerticalAlignment = VerticalAlignment.Center;
        Accessible(toggle, title);

        var textStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 13,
                    FontWeight = FontWeight.Medium,
                    Foreground = UiPalette.InkPrimary,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                Foreground = UiPalette.InkMuted,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,14,Auto"),
            Margin = new Thickness(0, 2)
        };
        Grid.SetColumn(textStack, 0);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(textStack);
        row.Children.Add(toggle);
        return row;
    }

    /// <summary>
    /// Semi.Avalonia native <c>TagLabel</c> badge (supports official color classes: Green, Blue, Purple, Amber, Red, Grey, etc.).
    /// </summary>
    public static Label SemiTag(string text, string colorClass = "Grey", double fontSize = 11.5, bool solid = false)
    {
        var label = new Label
        {
            Content = text,
            FontSize = fontSize,
            VerticalAlignment = VerticalAlignment.Center
        };
        WithSemiTheme(label, "TagLabel");
        if (!string.IsNullOrWhiteSpace(colorClass))
            label.Classes.Add(colorClass);
        if (solid)
            label.Classes.Add("Solid");
        return label;
    }

    public static Border Pill(string text, IBrush bg, IBrush border, IBrush fg, double fontSize = 11.5) => new()
    {
        Background = bg,
        BorderBrush = border,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            Foreground = fg,
            FontSize = fontSize,
            FontWeight = FontWeight.SemiBold
        }
    };

    /// <summary>
    /// Counts any pointer, wheel or keyboard interaction with <paramref name="window"/> as user activity
    /// so the idle auto-lock timer is not driven by keyboard events alone.
    /// </summary>
    public static void TrackActivity(Window window, Action touch)
    {
        long lastMoveTicks = 0;
        window.AddHandler(InputElement.PointerPressedEvent, (_, _) => touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerMovedEvent, (_, _) =>
        {
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref lastMoveTicks) < 1000) return;
            Volatile.Write(ref lastMoveTicks, now);
            touch();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.KeyDownEvent, (_, _) => touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>
    /// Gives a control an accessible name. Screen readers otherwise announce a TextBox, ComboBox or ListBox
    /// only by type, which leaves a password manager's fields unnamed.
    /// </summary>
    public static T Accessible<T>(T control, string name) where T : Control
    {
        Avalonia.Automation.AutomationProperties.SetName(control, name);
        return control;
    }

    /// <summary>
    /// Semi.Avalonia native search input featuring <c>clearButton</c> and leading search icon.
    /// </summary>
    public static TextBox SearchBox(string watermark, double height = 36)
    {
        var box = new TextBox
        {
            Watermark = watermark,
            Height = height,
            CornerRadius = new CornerRadius(8),
            VerticalContentAlignment = VerticalAlignment.Center,
            InnerLeftContent = new Border
            {
                Padding = new Thickness(10, 0, 2, 0),
                Child = UiIcons.Create(UiIcons.Search, 14, UiPalette.InkMuted)
            }
        };
        box.Classes.Add("clearButton");
        return Accessible(box, watermark);
    }

    [DllImport("imm32.dll", SetLastError = true)]
    private static extern bool ImmAssociateContextEx(IntPtr hWnd, IntPtr hIMC, uint dwFlags);

    private const uint IaceDefault = 0x0010;

    private static void SetWindowsImeEnabled(Control control, bool enabled, ref IntPtr cachedHwnd)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var currentHwnd = TopLevel.GetTopLevel(control)?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (currentHwnd != IntPtr.Zero)
                cachedHwnd = currentHwnd;

            IntPtr hwnd = currentHwnd != IntPtr.Zero ? currentHwnd : cachedHwnd;
            if (hwnd != IntPtr.Zero)
                ImmAssociateContextEx(hwnd, IntPtr.Zero, enabled ? IaceDefault : 0u);
        }
        catch
        {
            // Headless / non-Win32 backends have no native IMM context.
        }
    }

    /// <summary>
    /// Disables OS IME composition (Avalonia TSF/Cocoa + Windows IMM32) while focused
    /// and blocks non-ASCII / CJK keyboard text input on sensitive fields (passwords, PINs, TOTP codes).
    /// When <paramref name="alphanumericOnly"/> is true, only ASCII letters and digits (<c>A-Z, a-z, 0-9</c>) are accepted.
    /// </summary>
    public static TextBox DisableImeAndBlockNonAscii(TextBox box, bool alphanumericOnly = false)
    {
        InputMethod.SetIsInputMethodEnabled(box, false);
        IntPtr cachedHwnd = IntPtr.Zero;

        box.GotFocus += (_, _) => SetWindowsImeEnabled(box, enabled: false, ref cachedHwnd);
        box.LostFocus += (_, _) => SetWindowsImeEnabled(box, enabled: true, ref cachedHwnd);
        box.AttachedToVisualTree += (_, _) =>
        {
            var handle = TopLevel.GetTopLevel(box)?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle != IntPtr.Zero)
                cachedHwnd = handle;
            if (box.IsFocused)
                SetWindowsImeEnabled(box, enabled: false, ref cachedHwnd);
        };
        box.DetachedFromVisualTree += (_, _) =>
        {
            SetWindowsImeEnabled(box, enabled: true, ref cachedHwnd);
            cachedHwnd = IntPtr.Zero;
        };

        box.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Text)) return;
            foreach (char ch in e.Text)
            {
                bool allowed = alphanumericOnly
                    ? char.IsAsciiLetterOrDigit(ch)
                    : (ch >= 0x20 && ch <= 0x7E);
                if (!allowed)
                {
                    e.Handled = true;
                    return;
                }
            }
        }, RoutingStrategies.Tunnel);

        return box;
    }

    /// <summary>
    /// Semi.Avalonia native password input featuring built-in <c>revealPasswordButton</c>
    /// and OS IME suppression so Chinese/CJK IMEs cannot interfere with passwords or PINs.
    /// </summary>
    public static TextBox PasswordBox(string watermark, double height = 36, string? initialText = null, bool alphanumericOnly = false)
    {
        var box = new TextBox
        {
            Text = initialText ?? string.Empty,
            PasswordChar = '●',
            Watermark = watermark,
            Height = height,
            CornerRadius = new CornerRadius(8),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        box.Classes.Add("revealPasswordButton");
        Accessible(box, watermark);
        return DisableImeAndBlockNonAscii(box, alphanumericOnly);
    }

    /// <summary>
    /// Creates a button styled strictly with official Semi.Avalonia ControlThemes (<c>SolidButton</c>,
    /// <c>OutlineButton</c>, <c>BorderlessButton</c>) and official classes (<c>Primary</c>, <c>Danger</c>, <c>Tertiary</c>).
    /// </summary>
    public static Button ActionButton(
        string label,
        string? iconData = null,
        bool primary = false,
        bool danger = false,
        Thickness? padding = null,
        bool borderless = false)
    {
        Control content;
        if (iconData != null)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(UiIcons.Create(iconData, 14));
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontWeight = primary ? FontWeight.SemiBold : FontWeight.Medium,
                VerticalAlignment = VerticalAlignment.Center
            });
            content = row;
        }
        else
        {
            content = new TextBlock
            {
                Text = label,
                FontWeight = primary ? FontWeight.SemiBold : FontWeight.Medium,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        var btn = new Button
        {
            CornerRadius = new CornerRadius(8),
            Padding = padding ?? new Thickness(14, 7),
            MinHeight = 30,
            Content = content,
            Cursor = new Cursor(StandardCursorType.Hand)
        };

        if (primary)
        {
            WithSemiTheme(btn, "SolidButton");
            btn.Classes.Add(danger ? "Danger" : "Primary");
        }
        else if (borderless)
        {
            WithSemiTheme(btn, "BorderlessButton");
            btn.Classes.Add(danger ? "Danger" : "Tertiary");
        }
        else
        {
            WithSemiTheme(btn, "OutlineButton");
            btn.Classes.Add(danger ? "Danger" : "Tertiary");
        }

        return btn;
    }

    public static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
        Foreground = UiPalette.InkSecondary,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 5)
    };

    /// <summary>
    /// Applies unified Semi.Avalonia borderless immersive chrome to any modal dialog window:
    /// draggable top header with optional subtitle and crisp close button on Windows/Linux,
    /// and native traffic-light spacing on macOS.
    /// </summary>
    public static Border WrapImmersiveDialogChrome(
        Window window,
        string title,
        string? subtitle,
        Control body,
        Control? footer = null,
        Action? onClose = null,
        Thickness? bodyPadding = null)
    {
        bool isMac = OperatingSystem.IsMacOS();
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaChromeHints = isMac
            ? ExtendClientAreaChromeHints.PreferSystemChrome
            : ExtendClientAreaChromeHints.NoChrome;
        window.ExtendClientAreaTitleBarHeightHint = isMac ? 34 : 0;

        var titleStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 16,
                    FontWeight = FontWeight.Bold,
                    Foreground = UiPalette.InkPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        };
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 12,
                Foreground = UiPalette.InkMuted,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = isMac ? new Thickness(20, 26, 16, 12) : new Thickness(20, 14, 10, 12)
        };
        Grid.SetColumn(titleStack, 0);
        headerGrid.Children.Add(titleStack);

        if (!isMac)
        {
            var closeBtn = new Button
            {
                Content = UiIcons.Create(UiIcons.WinClose, 11),
                Width = 32,
                Height = 32,
                MinHeight = 32,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            WithSemiTheme(closeBtn, "BorderlessButton");
            closeBtn.Classes.Add("Tertiary");
            string closeLabel = I18n.Get("a11y.close_dialog");
            Accessible(closeBtn, closeLabel);
            ToolTip.SetTip(closeBtn, closeLabel);
            closeBtn.Click += (_, _) =>
            {
                if (onClose != null) onClose();
                else window.Close();
            };
            Grid.SetColumn(closeBtn, 1);
            headerGrid.Children.Add(closeBtn);
        }

        var headerBar = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid
        };
        headerBar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(headerBar).Properties.IsLeftButtonPressed) return;
            if (e.Source is Control src && HasButtonAncestor(src)) return;
            window.BeginMoveDrag(e);
        };

        var rootGrid = new Grid
        {
            RowDefinitions = footer != null
                ? new RowDefinitions("Auto,*,Auto")
                : new RowDefinitions("Auto,*")
        };
        Grid.SetRow(headerBar, 0);
        rootGrid.Children.Add(headerBar);

        var bodyHost = new Border
        {
            Padding = bodyPadding ?? new Thickness(20, 16, 20, footer != null ? 14 : 20),
            Child = body
        };
        Grid.SetRow(bodyHost, 1);
        rootGrid.Children.Add(bodyHost);

        if (footer != null)
        {
            var footerBar = new Border
            {
                Background = UiPalette.ListPaneBg,
                BorderBrush = UiPalette.BorderSubtle,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(20, 12),
                Child = footer
            };
            Grid.SetRow(footerBar, 2);
            rootGrid.Children.Add(footerBar);
        }

        return new Border
        {
            Background = window.Background ?? UiPalette.CanvasBg,
            BorderBrush = UiPalette.BorderStrong,
            BorderThickness = new Thickness(1),
            Child = rootGrid
        };
    }

    private static bool HasButtonAncestor(Control? c)
    {
        while (c != null)
        {
            if (c is Button) return true;
            c = c.Parent as Control;
        }
        return false;
    }
}
