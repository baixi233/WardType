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

        nint list = MacOsInterop.CGWindowListCopyWindowInfo(
            MacOsInterop.kCGWindowListOptionOnScreenOnly | MacOsInterop.kCGWindowListExcludeDesktopElements,
            0);
        if (list == nint.Zero) return null;

        int selfPid = Environment.ProcessId;
        int hitPid = 0;
        nint hitWindowId = nint.Zero;
        DesktopWindowBounds? hitBounds = null;
        string cgTitle = string.Empty;
        string cgOwnerName = string.Empty;

        try
        {
            nint count = MacOsInterop.CFArrayGetCount(list);
            for (nint i = 0; i < count; i++)
            {
                nint dict = MacOsInterop.CFArrayGetValueAtIndex(list, i);
                if (dict == nint.Zero) continue;

                // Normal application windows sit at layer 0 (skip menubar, dock, overlays, desktop wallpaper)
                if (!MacOsInterop.TryReadCfInt(dict, "kCGWindowLayer", out int layer) || layer != 0)
                    continue;

                if (!MacOsInterop.TryReadCfInt(dict, "kCGWindowOwnerPID", out int pid) || pid <= 0)
                    continue;

                int winId = 0;
                MacOsInterop.TryReadCfInt(dict, "kCGWindowNumber", out winId);
                nint boundsKey = MacOsInterop.CreateCfString("kCGWindowBounds");
                if (boundsKey == nint.Zero) continue;
                MacOsInterop.CGRect rect;
                try
                {
                    nint boundsDict = MacOsInterop.CFDictionaryGetValue(dict, boundsKey);
                    if (boundsDict == nint.Zero ||
                        !MacOsInterop.CGRectMakeWithDictionaryRepresentation(boundsDict, out rect) ||
                        !rect.Contains(cursor))
                        continue;
                }
                finally
                {
                    MacOsInterop.CFRelease(boundsKey);
                }

                // The outline is above the normal window layer. A normal WardType window
                // still blocks inspection of any app behind it.
                if (pid == selfPid || (winId != 0 && ignoredWindows?.Contains(winId) == true))
                    return null;

                hitPid = pid;
                hitWindowId = winId;
                hitBounds = new DesktopWindowBounds(rect.Origin.X, rect.Origin.Y, rect.Size.Width, rect.Size.Height);
                cgTitle = MacOsInterop.ReadCfDictString(dict, "kCGWindowName");
                cgOwnerName = MacOsInterop.ReadCfDictString(dict, "kCGWindowOwnerName");
                break;
            }
        }
        finally
        {
            MacOsInterop.CFRelease(list);
        }

        if (hitPid <= 0)
            return null;

        var appInfo = MacOsInterop.GetRunningApplication(hitPid);
        string bundleId = appInfo?.BundleId ?? string.Empty;
        string appName = !string.IsNullOrWhiteSpace(appInfo?.LocalizedName) ? appInfo!.Value.LocalizedName : cgOwnerName;
        string exePath = appInfo?.ExecutablePath ?? string.Empty;
        string exeName = appInfo?.ExecutableName ?? string.Empty;

        string title = !string.IsNullOrWhiteSpace(cgTitle) ? cgTitle : ReadFocusedWindowTitleViaAx(hitPid);
        string? unreadableReason = null;

        if (string.IsNullOrEmpty(title))
        {
            unreadableReason = !IsAccessibilityTrusted()
                ? I18n.Get("macos.window_title_permission_required")
                : I18n.Get("macos.target_window_has_no_visible_title_matching_by");
        }

        return new InspectedWindowInfo
        {
            WindowHandle = hitWindowId,
            ProcessId = (uint)hitPid,
            UnreadableFieldReason = unreadableReason,
            Bounds = hitBounds,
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
