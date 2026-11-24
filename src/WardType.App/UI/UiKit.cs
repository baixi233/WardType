using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace WardType.App.UI;

/// <summary>
/// Centralized dynamic color tokens (Light &amp; Dark), deterministic avatar brushes, and procedural HiDPI brand icon generator.
/// Mutating the shared <see cref="SolidColorBrush"/> instances in <see cref="ApplyTheme"/> updates every open window live.
/// </summary>
public static class UiPalette
{
    public static bool IsDarkMode { get; private set; }

    public static event Action<bool>? ThemeChanged;

    // Sidebar navigation palette
    public static readonly SolidColorBrush RailBg = new(Color.Parse("#0F172A"));
    public static readonly SolidColorBrush RailCardBg = new(Color.Parse("#1E293B"));
    public static readonly SolidColorBrush RailHoverBg = new(Color.Parse("#1E293B"));
    public static readonly SolidColorBrush RailActiveBg = new(Color.Parse("#2563EB"));
    public static readonly SolidColorBrush RailTextPrimary = new(Color.Parse("#F8FAFC"));
    public static readonly SolidColorBrush RailTextMuted = new(Color.Parse("#94A3B8"));
    public static readonly SolidColorBrush RailBorder = new(Color.Parse("#334155"));

    // Main Canvas & Surfaces (dynamic Light/Dark)
    public static readonly SolidColorBrush CanvasBg = new(Color.Parse("#F4F6FA"));
    public static readonly SolidColorBrush ListPaneBg = new(Color.Parse("#FFFFFF"));
    public static readonly SolidColorBrush CardBg = new(Color.Parse("#FFFFFF"));
    public static readonly SolidColorBrush SubtleSurfaceBg = new(Color.Parse("#F8FAFC"));
    public static readonly SolidColorBrush BorderSubtle = new(Color.Parse("#E2E8F0"));
    public static readonly SolidColorBrush BorderStrong = new(Color.Parse("#CBD5E1"));

    // Typography
    public static readonly SolidColorBrush InkPrimary = new(Color.Parse("#0F172A"));
    public static readonly SolidColorBrush InkSecondary = new(Color.Parse("#475569"));
    public static readonly SolidColorBrush InkMuted = new(Color.Parse("#64748B"));

    // Brand Accent
    public static readonly SolidColorBrush Accent = new(Color.Parse("#2563EB"));
    public static readonly SolidColorBrush AccentHover = new(Color.Parse("#1D4ED8"));
    public static readonly SolidColorBrush AccentSoftBg = new(Color.Parse("#EFF6FF"));
    public static readonly SolidColorBrush AccentSoftBorder = new(Color.Parse("#BFDBFE"));

    // Semantic Status & Match Badges
    public static readonly SolidColorBrush EmeraldText = new(Color.Parse("#15803D"));
    public static readonly SolidColorBrush EmeraldBg = new(Color.Parse("#DCFCE7"));
    public static readonly SolidColorBrush EmeraldBorder = new(Color.Parse("#BBF7D0"));

    public static readonly SolidColorBrush AmberText = new(Color.Parse("#B45309"));
    public static readonly SolidColorBrush AmberBg = new(Color.Parse("#FEF3C7"));
    public static readonly SolidColorBrush AmberBorder = new(Color.Parse("#FDE68A"));

    public static readonly SolidColorBrush BlueText = new(Color.Parse("#1D4ED8"));
    public static readonly SolidColorBrush BlueBg = new(Color.Parse("#DBEAFE"));
    public static readonly SolidColorBrush BlueBorder = new(Color.Parse("#BFDBFE"));

    public static readonly SolidColorBrush PurpleText = new(Color.Parse("#7E22CE"));
    public static readonly SolidColorBrush PurpleBg = new(Color.Parse("#F3E8FF"));
    public static readonly SolidColorBrush PurpleBorder = new(Color.Parse("#E9D5FF"));

    public static readonly SolidColorBrush DangerText = new(Color.Parse("#DC2626"));
    public static readonly SolidColorBrush DangerBg = new(Color.Parse("#FEF2F2"));
    public static readonly SolidColorBrush DangerBorder = new(Color.Parse("#FECACA"));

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

        if (dark)
        {
            CanvasBg.Color = Color.Parse("#0B1120");
            ListPaneBg.Color = Color.Parse("#111827");
            CardBg.Color = Color.Parse("#1E293B");
            SubtleSurfaceBg.Color = Color.Parse("#0F172A");
            BorderSubtle.Color = Color.Parse("#334155");
            BorderStrong.Color = Color.Parse("#475569");

            InkPrimary.Color = Color.Parse("#F8FAFC");
            InkSecondary.Color = Color.Parse("#CBD5E1");
            InkMuted.Color = Color.Parse("#94A3B8");

            Accent.Color = Color.Parse("#3B82F6");
            AccentHover.Color = Color.Parse("#2563EB");
            AccentSoftBg.Color = Color.Parse("#172554");
            AccentSoftBorder.Color = Color.Parse("#1D4ED8");

            EmeraldText.Color = Color.Parse("#4ADE80");
            EmeraldBg.Color = Color.Parse("#052E16");
            EmeraldBorder.Color = Color.Parse("#166534");

            AmberText.Color = Color.Parse("#FBBF24");
            AmberBg.Color = Color.Parse("#451A03");
            AmberBorder.Color = Color.Parse("#92400E");

            BlueText.Color = Color.Parse("#60A5FA");
            BlueBg.Color = Color.Parse("#172554");
            BlueBorder.Color = Color.Parse("#1E40AF");

            PurpleText.Color = Color.Parse("#C084FC");
            PurpleBg.Color = Color.Parse("#2E1065");
            PurpleBorder.Color = Color.Parse("#6B21A8");

            DangerText.Color = Color.Parse("#F87171");
            DangerBg.Color = Color.Parse("#450A0A");
            DangerBorder.Color = Color.Parse("#991B1B");
        }
        else
        {
            CanvasBg.Color = Color.Parse("#F4F6FA");
            ListPaneBg.Color = Color.Parse("#FFFFFF");
            CardBg.Color = Color.Parse("#FFFFFF");
            SubtleSurfaceBg.Color = Color.Parse("#F8FAFC");
            BorderSubtle.Color = Color.Parse("#E2E8F0");
            BorderStrong.Color = Color.Parse("#CBD5E1");

            InkPrimary.Color = Color.Parse("#0F172A");
            InkSecondary.Color = Color.Parse("#475569");
            InkMuted.Color = Color.Parse("#64748B");

            Accent.Color = Color.Parse("#2563EB");
            AccentHover.Color = Color.Parse("#1D4ED8");
            AccentSoftBg.Color = Color.Parse("#EFF6FF");
            AccentSoftBorder.Color = Color.Parse("#BFDBFE");

            EmeraldText.Color = Color.Parse("#15803D");
            EmeraldBg.Color = Color.Parse("#DCFCE7");
            EmeraldBorder.Color = Color.Parse("#BBF7D0");

            AmberText.Color = Color.Parse("#B45309");
            AmberBg.Color = Color.Parse("#FEF3C7");
            AmberBorder.Color = Color.Parse("#FDE68A");

            BlueText.Color = Color.Parse("#1D4ED8");
            BlueBg.Color = Color.Parse("#DBEAFE");
            BlueBorder.Color = Color.Parse("#BFDBFE");

            PurpleText.Color = Color.Parse("#7E22CE");
            PurpleBg.Color = Color.Parse("#F3E8FF");
            PurpleBorder.Color = Color.Parse("#E9D5FF");

            DangerText.Color = Color.Parse("#DC2626");
            DangerBg.Color = Color.Parse("#FEF2F2");
            DangerBorder.Color = Color.Parse("#FECACA");
        }

        ThemeChanged?.Invoke(dark);
    }

    private static readonly IBrush[] AvatarPalette =
    {
        new SolidColorBrush(Color.Parse("#2563EB")),
        new SolidColorBrush(Color.Parse("#4F46E5")),
        new SolidColorBrush(Color.Parse("#0891B2")),
        new SolidColorBrush(Color.Parse("#059669")),
        new SolidColorBrush(Color.Parse("#D97706")),
        new SolidColorBrush(Color.Parse("#7C3AED")),
        new SolidColorBrush(Color.Parse("#DB2777"))
    };

    public static IBrush AvatarBrushFor(string seed)
    {
        if (string.IsNullOrEmpty(seed)) return AvatarPalette[0];
        uint hash = 2166136261;
        foreach (char ch in seed)
            hash = (hash ^ ch) * 16777619;
        return AvatarPalette[hash % (uint)AvatarPalette.Length];
    }

    public static WindowIcon CreateBrandWindowIcon()
    {
        const int size = 64;
        using var bmp = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            byte[] pixels = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // Rounded super-ellipse mask
                    double nx = (x + 0.5 - size / 2.0) / (size / 2.0 - 2.0);
                    double ny = (y + 0.5 - size / 2.0) / (size / 2.0 - 2.0);
                    double dist = Math.Pow(Math.Abs(nx), 3.6) + Math.Pow(Math.Abs(ny), 3.6);
                    if (dist > 1.0) continue;

                    // Gradient from #3B82F6 (top-left) to #1D4ED8 (bottom-right)
                    double t = (x + y) / (double)(2 * size);
                    byte r = (byte)(59 * (1 - t) + 29 * t);
                    byte g = (byte)(130 * (1 - t) + 78 * t);
                    byte b = (byte)(246 * (1 - t) + 216 * t);

                    // Draw crisp white lock/key glyph inside
                    bool white = false;
                    // Shackle arc
                    double sx = x - 32.0;
                    double sy = y - 24.0;
                    double sr = Math.Sqrt(sx * sx + sy * sy);
                    if (y <= 27 && sr >= 8.5 && sr <= 12.5) white = true;
                    if (y >= 23 && y <= 29 && ((x >= 20 && x <= 24) || (x >= 40 && x <= 44))) white = true;

                    // Lock body rounded box
                    if (x >= 16 && x <= 48 && y >= 28 && y <= 49)
                    {
                        bool cornerCut = (x < 19 && y < 31) || (x > 45 && y < 31) || (x < 19 && y > 46) || (x > 45 && y > 46);
                        if (!cornerCut) white = true;
                    }

                    // Keyhole cutout inside lock body
                    double kx = x - 32.0;
                    double ky = y - 36.5;
                    if (kx * kx + ky * ky <= 11.0) white = false;
                    if (x >= 30 && x <= 34 && y >= 37 && y <= 44) white = false;

                    int idx = (y * size + x) * 4;
                    if (white)
                    {
                        pixels[idx] = 255;
                        pixels[idx + 1] = 255;
                        pixels[idx + 2] = 255;
                        pixels[idx + 3] = 255;
                    }
                    else
                    {
                        pixels[idx] = b;
                        pixels[idx + 1] = g;
                        pixels[idx + 2] = r;
                        pixels[idx + 3] = 255;
                    }
                }
            }
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        }

        using var ms = new MemoryStream();
        bmp.Save(ms);
        ms.Position = 0;
        return new WindowIcon(ms);
    }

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
    public const string Star = "M12 17.27L18.18 21l-1.64-7.03L22 9.24l-7.19-.61L12 2 9.19 8.63 2 9.24l5.46 4.73L5.82 21z";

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
    public static Border Card(Control child, Thickness? padding = null, double radius = 12) => new()
    {
        Background = UiPalette.CardBg,
        BorderBrush = UiPalette.BorderSubtle,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(radius),
        Padding = padding ?? new Thickness(18),
        BoxShadow = BoxShadows.Parse("0 2 8 0 #080F172A"),
        Child = child
    };

    public static Border Pill(string text, IBrush bg, IBrush border, IBrush fg, double fontSize = 11.5) => new()
    {
        Background = bg,
        BorderBrush = border,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(7, 2),
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            Foreground = fg,
            FontSize = fontSize,
            FontWeight = FontWeight.SemiBold
        }
    };

    public static Button ActionButton(
        string label,
        string? iconData = null,
        bool primary = false,
        bool danger = false,
        Thickness? padding = null)
    {
        IBrush bg = primary ? UiPalette.Accent : (danger ? UiPalette.DangerBg : UiPalette.CardBg);
        IBrush fg = primary ? Brushes.White : (danger ? UiPalette.DangerText : UiPalette.InkPrimary);
        IBrush border = primary ? UiPalette.Accent : (danger ? UiPalette.DangerBorder : UiPalette.BorderStrong);

        Control content;
        if (iconData != null)
        {
            var row = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 7,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            row.Children.Add(UiIcons.Create(iconData, 14, fg));
            row.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = fg,
                FontWeight = primary ? FontWeight.SemiBold : FontWeight.Medium,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            });
            content = row;
        }
        else
        {
            content = new TextBlock
            {
                Text = label,
                Foreground = fg,
                FontWeight = primary ? FontWeight.SemiBold : FontWeight.Medium,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
        }

        var btn = new Button
        {
            Background = bg,
            Foreground = fg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = padding ?? new Thickness(14, 7),
            Content = content,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
        };
        if (primary) btn.Classes.Add("primary");
        else if (danger) btn.Classes.Add("danger");
        else btn.Classes.Add("neutral");
        return btn;
    }

    public static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
        Foreground = UiPalette.InkSecondary,
        Margin = new Thickness(0, 0, 0, 5)
    };
}
