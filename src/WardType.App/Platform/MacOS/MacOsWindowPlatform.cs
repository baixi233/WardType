using System.Diagnostics;
using System.Runtime.InteropServices;
using WardType.Core.Localization;
using WardType.Core.Platform;
using WardType.Core.Rules;

namespace WardType.App.Platform.MacOS;

/// <summary>
/// Native macOS window inspection, foreground capture, and activation service using:
/// - AppKit <c>NSWorkspace</c> / <c>NSRunningApplication</c> (Bundle ID, App Name, Executable Path, Icon PNG, Activation)
/// - Accessibility API (<c>AXUIElement</c>) for focused window title &amp; input element presence
/// - CoreGraphics (<c>CGWindowListCopyWindowInfo</c> + <c>CGEventGetLocation</c>) for Z-ordered Drag-to-Detect cursor probing
/// </summary>
public sealed class MacOsWindowPlatform : IWindowPlatform
{
    public DesktopPlatform Platform => DesktopPlatform.MacOS;

    /// <summary>
    /// Checks whether macOS Accessibility permission is granted to WardType.
    /// When <paramref name="promptIfMissing"/> is true, asks macOS to present the native Accessibility prompt.
    /// </summary>
    public static bool IsAccessibilityTrusted(bool promptIfMissing = false)
    {
        if (!OperatingSystem.IsMacOS()) return false;

        if (!promptIfMissing)
            return MacOsInterop.AXIsProcessTrusted();

        nint keyPrompt = MacOsInterop.CreateCfString("AXTrustedCheckOptionPrompt");
        nint kCFBooleanTruePtr = MacOsInterop.GetCoreFoundationSymbol("kCFBooleanTrue");
        nint keyCallbacks = MacOsInterop.GetCoreFoundationSymbol("kCFTypeDictionaryKeyCallBacks");
        nint valCallbacks = MacOsInterop.GetCoreFoundationSymbol("kCFTypeDictionaryValueCallBacks");

        if (keyPrompt == nint.Zero || kCFBooleanTruePtr == nint.Zero)
            return MacOsInterop.AXIsProcessTrusted();

        nint cfTrue = Marshal.ReadIntPtr(kCFBooleanTruePtr);
        nint dict = nint.Zero;
        try
        {
            dict = MacOsInterop.CFDictionaryCreate(
                nint.Zero,
                new[] { keyPrompt },
                new[] { cfTrue },
                1,
                keyCallbacks,
                valCallbacks);

            return dict != nint.Zero
                ? MacOsInterop.AXIsProcessTrustedWithOptions(dict)
                : MacOsInterop.AXIsProcessTrusted();
        }
        finally
        {
            if (dict != nint.Zero) MacOsInterop.CFRelease(dict);
            MacOsInterop.CFRelease(keyPrompt);
        }
    }

    /// <summary>
    /// Returns true when macOS Secure Event Input is currently enabled by the system or another app
    /// (e.g. macOS password prompts, Keychain, sudo terminal, or Terminal "Secure Keyboard Entry").
    /// </summary>
    public static bool IsSecureInputActive()
    {
        if (!OperatingSystem.IsMacOS()) return false;
        try
        {
            return MacOsInterop.IsSecureEventInputEnabled();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Opens macOS System Settings directly to Privacy &amp; Security -> Accessibility.
    /// </summary>
    public static bool OpenAccessibilitySettings()
    {
        if (!OperatingSystem.IsMacOS()) return false;
        try
        {
            // Trigger native prompt once so WardType is automatically listed in the Accessibility table
            _ = IsAccessibilityTrusted(promptIfMissing: true);
            Process.Start(new ProcessStartInfo
            {
                FileName = "/usr/bin/open",
                Arguments = "\"x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility\"",
                UseShellExecute = false
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public CapturedWindowTarget? CaptureForegroundTarget(ISet<nint>? ignoredWindows = null)
    {
        if (!OperatingSystem.IsMacOS()) return null;

        var frontApp = MacOsInterop.GetFrontmostApplication();
        if (frontApp is not { } app || app.Pid <= 0 || app.Pid == Environment.ProcessId)
            return null;

        var (windowNumber, cgTitle) = FindFrontmostWindowForPid(app.Pid);
        if (ignoredWindows != null && windowNumber != 0 && ignoredWindows.Contains(windowNumber))
            return null;

        string axTitle = ReadFocusedWindowTitleViaAx(app.Pid);
        string title = !string.IsNullOrWhiteSpace(axTitle) ? axTitle : cgTitle;

        if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(app.BundleId) && string.IsNullOrEmpty(app.LocalizedName))
            return null;

        byte[]? iconPng = MacOsInterop.TryExtractAppIconPng(app.Pid);

        return new CapturedWindowTarget
        {
            WindowHandle = windowNumber,
            FocusHandle = nint.Zero,
            ThreadId = 0,
            ProcessId = (uint)app.Pid,
            AppIconPng = iconPng,
            Context = new WindowContext
            {
                Platform = DesktopPlatform.MacOS,
                BundleId = app.BundleId,
                AppName = app.LocalizedName,
                ExecutablePath = app.ExecutablePath,
                ExecutableName = app.ExecutableName,
                WindowTitle = title,
                IsElevated = false
            }
        };
    }

    public InspectedWindowInfo? InspectWindowAtCursor(ISet<nint>? ignoredWindows = null)
    {
        if (!OperatingSystem.IsMacOS()) return null;

        nint ev = MacOsInterop.CGEventCreate(nint.Zero);
        if (ev == nint.Zero) return null;
        MacOsInterop.CGPoint cursor;
        try
        {
            cursor = MacOsInterop.CGEventGetLocation(ev);
        }
        finally
        {
            MacOsInterop.CFRelease(ev);
        }

        foreach (var window in EnumerateVisibleWindows(readTitles: true, cursor))
        {
            // A normal WardType window blocks probing any app behind it.
            if (window.Pid == Environment.ProcessId || ignoredWindows?.Contains(window.Id) == true)
                return null;

            string title = string.IsNullOrWhiteSpace(window.Title) ? ReadFocusedWindowTitleViaAx(window.Pid) : window.Title;
            return CreateInspectedWindow(window, MacOsInterop.GetRunningApplication(window.Pid), title, readTitle: true);
        }

        return null;
    }

    public IReadOnlyList<InspectedWindowInfo> ListVisibleWindows(bool readTitles, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS()) return [];

        var apps = new Dictionary<int, MacOsInterop.RunningAppInfo?>();
        var accessibleTitles = new Dictionary<int, List<(DesktopWindowBounds Bounds, string Title)>>();
        bool canReadAxTitles = readTitles && IsAccessibilityTrusted();
        var windows = new List<InspectedWindowInfo>();
        foreach (var window in EnumerateVisibleWindows(readTitles))
        {
            token.ThrowIfCancellationRequested();
            if (window.Pid == Environment.ProcessId) continue;

            if (!apps.TryGetValue(window.Pid, out var app))
                apps.Add(window.Pid, app = MacOsInterop.GetRunningApplication(window.Pid));

            string title = window.Title;
            if (canReadAxTitles)
            {
                if (!accessibleTitles.TryGetValue(window.Pid, out var titles))
                    accessibleTitles.Add(window.Pid, titles = ReadWindowTitlesViaAx(window.Pid, token));
                string accessibleTitle = ResolveWindowTitle(window.Bounds, titles);
                if (!string.IsNullOrWhiteSpace(accessibleTitle)) title = accessibleTitle;
            }

            windows.Add(CreateInspectedWindow(window, app, title, readTitle: false));
        }
        return windows;
    }

    private readonly record struct VisibleWindow(int Pid, int Id, DesktopWindowBounds Bounds, string Title, string OwnerName);

    private static IEnumerable<VisibleWindow> EnumerateVisibleWindows(bool readTitles, MacOsInterop.CGPoint? cursor = null)
    {
        nint list = MacOsInterop.CGWindowListCopyWindowInfo(
            MacOsInterop.kCGWindowListOptionOnScreenOnly | MacOsInterop.kCGWindowListExcludeDesktopElements, 0);
        if (list == nint.Zero) yield break;

        nint boundsKey = MacOsInterop.CreateCfString("kCGWindowBounds");
        try
        {
            if (boundsKey == nint.Zero) yield break;
            nint count = MacOsInterop.CFArrayGetCount(list);
            for (nint index = 0; index < count; index++)
            {
                nint dict = MacOsInterop.CFArrayGetValueAtIndex(list, index);
                if (dict == nint.Zero ||
                    !MacOsInterop.TryReadCfInt(dict, "kCGWindowLayer", out int layer) || layer != 0 ||
                    !MacOsInterop.TryReadCfInt(dict, "kCGWindowOwnerPID", out int pid) || pid <= 0 ||
                    !MacOsInterop.TryReadCfInt(dict, "kCGWindowNumber", out int id) || id == 0)
                    continue;

                nint boundsDict = MacOsInterop.CFDictionaryGetValue(dict, boundsKey);
                if (boundsDict == nint.Zero ||
                    !MacOsInterop.CGRectMakeWithDictionaryRepresentation(boundsDict, out var rect) ||
                    rect.Size.Width <= 0 || rect.Size.Height <= 0 ||
                    (cursor is { } point && !rect.Contains(point)))
                    continue;

                yield return new VisibleWindow(pid, id,
                    new DesktopWindowBounds(rect.Origin.X, rect.Origin.Y, rect.Size.Width, rect.Size.Height),
                    readTitles ? MacOsInterop.ReadCfDictString(dict, "kCGWindowName") : string.Empty,
                    MacOsInterop.ReadCfDictString(dict, "kCGWindowOwnerName"));
            }
        }
        finally
        {
            if (boundsKey != nint.Zero) MacOsInterop.CFRelease(boundsKey);
            MacOsInterop.CFRelease(list);
        }
    }

    private static InspectedWindowInfo CreateInspectedWindow(VisibleWindow window,
        MacOsInterop.RunningAppInfo? appInfo, string title, bool readTitle)
    {
        string bundleId = appInfo?.BundleId ?? string.Empty;
        string appName = appInfo is { LocalizedName.Length: > 0 } app ? app.LocalizedName : window.OwnerName;
        string exePath = appInfo?.ExecutablePath ?? string.Empty;
        string exeName = appInfo?.ExecutableName ?? string.Empty;

        string? unreadableReason = null;

        if (readTitle && string.IsNullOrEmpty(title))
        {
            unreadableReason = !IsAccessibilityTrusted()
                ? I18n.Get("macos.window_title_permission_required")
                : I18n.Get("macos.target_window_has_no_visible_title_matching_by");
        }

        return new InspectedWindowInfo
        {
            WindowHandle = window.Id,
            ProcessId = (uint)window.Pid,
            UnreadableFieldReason = unreadableReason,
            Bounds = window.Bounds,
            Context = new WindowContext
            {
                Platform = DesktopPlatform.MacOS,
                BundleId = bundleId,
                AppName = appName,
                ExecutablePath = exePath,
                ExecutableName = exeName,
                WindowTitle = title,
                IsElevated = false
            }
        };
    }

    public async ValueTask<bool> RestoreTargetWindowAsync(CapturedWindowTarget target, nint? pickerWindowHandle, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS() || target.ProcessId == 0 || target.WindowHandle == nint.Zero)
            return false;

        token.ThrowIfCancellationRequested();
        int targetPid = (int)target.ProcessId;
        int? frontmostPid = MacOsInterop.GetFrontmostApplication()?.Pid;
        if (frontmostPid != targetPid &&
            (frontmostPid != Environment.ProcessId || !MacOsInterop.ActivateApplication(targetPid)))
            return false;

        // Give AppKit's main run loop time to finish switching the active window.
        for (int i = 0; i < 20; i++)
        {
            if (IsCapturedWindowFrontmost(target))
                return true;
            await Task.Delay(20, token);
        }

        return IsCapturedWindowFrontmost(target);
    }

    internal static bool IsCapturedWindowFrontmost(CapturedWindowTarget target)
    {
        if (target.WindowHandle == nint.Zero || !IsFrontmostProcess(target.ProcessId))
            return false;

        var (windowNumber, _) = FindFrontmostWindowForPid((int)target.ProcessId);
        return windowNumber == target.WindowHandle && IsFrontmostProcess(target.ProcessId);
    }

    internal static bool IsFrontmostProcess(uint expectedPid)
    {
        var fg = MacOsInterop.GetFrontmostApplication();
        return fg is { Pid: int pid } && pid == (int)expectedPid;
    }

    private static List<(DesktopWindowBounds Bounds, string Title)> ReadWindowTitlesViaAx(int pid, CancellationToken token)
    {
        var titles = new List<(DesktopWindowBounds, string)>();
        nint app = MacOsInterop.AXUIElementCreateApplication(pid);
        if (app == nint.Zero) return titles;

        nint windowsKey = MacOsInterop.CreateCfString("AXWindows");
        nint titleKey = MacOsInterop.CreateCfString("AXTitle");
        nint positionKey = MacOsInterop.CreateCfString("AXPosition");
        nint sizeKey = MacOsInterop.CreateCfString("AXSize");
        nint windows = nint.Zero;
        try
        {
            if (windowsKey == nint.Zero || titleKey == nint.Zero || positionKey == nint.Zero || sizeKey == nint.Zero)
                return titles;

            const float timeoutSeconds = 0.15f;
            MacOsInterop.AXUIElementSetMessagingTimeout(app, timeoutSeconds);
            windows = CopyAxAttribute(app, windowsKey);
            if (windows == nint.Zero || MacOsInterop.CFGetTypeID(windows) != MacOsInterop.CFArrayGetTypeID())
                return titles;

            nint count = MacOsInterop.CFArrayGetCount(windows);
            for (nint index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                nint window = MacOsInterop.CFArrayGetValueAtIndex(windows, index);
                if (window == nint.Zero) continue;
                MacOsInterop.AXUIElementSetMessagingTimeout(window, timeoutSeconds);
                if (ReadAxWindowBounds(window, positionKey, sizeKey) is not { } bounds) continue;

                nint title = CopyAxAttribute(window, titleKey);
                try
                {
                    titles.Add((bounds, MacOsInterop.ReadCfString(title)));
                }
                finally
                {
                    if (title != nint.Zero) MacOsInterop.CFRelease(title);
                }
            }
            return titles;
        }
        finally
        {
            if (windows != nint.Zero) MacOsInterop.CFRelease(windows);
            if (sizeKey != nint.Zero) MacOsInterop.CFRelease(sizeKey);
            if (positionKey != nint.Zero) MacOsInterop.CFRelease(positionKey);
            if (titleKey != nint.Zero) MacOsInterop.CFRelease(titleKey);
            if (windowsKey != nint.Zero) MacOsInterop.CFRelease(windowsKey);
            MacOsInterop.CFRelease(app);
        }
    }

    private static nint CopyAxAttribute(nint element, nint key) =>
        MacOsInterop.AXUIElementCopyAttributeValue(element, key, out nint value) == MacOsInterop.kAXErrorSuccess
            ? value
            : nint.Zero;

    private static DesktopWindowBounds? ReadAxWindowBounds(nint window, nint positionKey, nint sizeKey)
    {
        const int pointType = 1;
        const int sizeType = 2;
        nint position = CopyAxAttribute(window, positionKey);
        nint size = CopyAxAttribute(window, sizeKey);
        try
        {
            nuint valueType = MacOsInterop.AXValueGetTypeID();
            if (position == nint.Zero || size == nint.Zero ||
                MacOsInterop.CFGetTypeID(position) != valueType || MacOsInterop.CFGetTypeID(size) != valueType ||
                !MacOsInterop.AXValueGetPoint(position, pointType, out var point) ||
                !MacOsInterop.AXValueGetSize(size, sizeType, out var dimensions))
                return null;

            return new DesktopWindowBounds(point.X, point.Y, dimensions.Width, dimensions.Height);
        }
        finally
        {
            if (size != nint.Zero) MacOsInterop.CFRelease(size);
            if (position != nint.Zero) MacOsInterop.CFRelease(position);
        }
    }

    private static string ResolveWindowTitle(DesktopWindowBounds bounds, List<(DesktopWindowBounds Bounds, string Title)> titles)
    {
        // Core Graphics and Accessibility can round the same window's geometry differently.
        const double roundingTolerance = 1;
        string? title = null;
        foreach (var (candidate, candidateTitle) in titles)
        {
            if (Math.Abs(bounds.X - candidate.X) > roundingTolerance || Math.Abs(bounds.Y - candidate.Y) > roundingTolerance ||
                Math.Abs(bounds.Width - candidate.Width) > roundingTolerance || Math.Abs(bounds.Height - candidate.Height) > roundingTolerance)
                continue;

            if (title != null && title != candidateTitle) return string.Empty;
            title = candidateTitle;
        }
        return title ?? string.Empty;
    }

    private static string ReadFocusedWindowTitleViaAx(int pid)
    {
        if (pid <= 0 || !MacOsInterop.AXIsProcessTrusted())
            return string.Empty;

        nint appElem = MacOsInterop.AXUIElementCreateApplication(pid);
        if (appElem == nint.Zero) return string.Empty;

        nint attrFocusedWindow = MacOsInterop.CreateCfString("AXFocusedWindow");
        nint attrTitle = MacOsInterop.CreateCfString("AXTitle");
        nint focusedWindow = nint.Zero;
        nint titleVal = nint.Zero;
        try
        {
            if (MacOsInterop.AXUIElementCopyAttributeValue(appElem, attrFocusedWindow, out focusedWindow) != MacOsInterop.kAXErrorSuccess ||
                focusedWindow == nint.Zero)
            {
                return string.Empty;
            }

            if (MacOsInterop.AXUIElementCopyAttributeValue(focusedWindow, attrTitle, out titleVal) != MacOsInterop.kAXErrorSuccess ||
                titleVal == nint.Zero)
            {
                return string.Empty;
            }

            return MacOsInterop.ReadCfString(titleVal);
        }
        finally
        {
            if (titleVal != nint.Zero) MacOsInterop.CFRelease(titleVal);
            if (focusedWindow != nint.Zero) MacOsInterop.CFRelease(focusedWindow);
            if (attrTitle != nint.Zero) MacOsInterop.CFRelease(attrTitle);
            if (attrFocusedWindow != nint.Zero) MacOsInterop.CFRelease(attrFocusedWindow);
            MacOsInterop.CFRelease(appElem);
        }
    }

    private static (nint WindowNumber, string Title) FindFrontmostWindowForPid(int targetPid)
    {
        nint list = MacOsInterop.CGWindowListCopyWindowInfo(
            MacOsInterop.kCGWindowListOptionOnScreenOnly | MacOsInterop.kCGWindowListExcludeDesktopElements,
            0);
        if (list == nint.Zero) return (nint.Zero, string.Empty);

        try
        {
            nint count = MacOsInterop.CFArrayGetCount(list);
            for (nint i = 0; i < count; i++)
            {
                nint dict = MacOsInterop.CFArrayGetValueAtIndex(list, i);
                if (dict == nint.Zero) continue;

                if (!MacOsInterop.TryReadCfInt(dict, "kCGWindowOwnerPID", out int pid) || pid != targetPid)
                    continue;
                if (!MacOsInterop.TryReadCfInt(dict, "kCGWindowLayer", out int layer) || layer != 0)
                    continue;

                MacOsInterop.TryReadCfInt(dict, "kCGWindowNumber", out int winId);
                string title = MacOsInterop.ReadCfDictString(dict, "kCGWindowName");
                return (winId, title);
            }
        }
        finally
        {
            MacOsInterop.CFRelease(list);
        }

        return (nint.Zero, string.Empty);
    }
}
