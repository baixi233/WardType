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

                if (!MacOsInterop.TryReadCfInt(dict, "kCGWindowOwnerPID", out int pid) || pid <= 0 || pid == selfPid)
                    continue;

                int winId = 0;
                MacOsInterop.TryReadCfInt(dict, "kCGWindowNumber", out winId);
                if (ignoredWindows != null && winId != 0 && ignoredWindows.Contains(winId))
                    continue;

                nint boundsKey = MacOsInterop.CreateCfString("kCGWindowBounds");
                if (boundsKey == nint.Zero) continue;
                bool inside = false;
                try
                {
                    nint boundsDict = MacOsInterop.CFDictionaryGetValue(dict, boundsKey);
                    if (boundsDict != nint.Zero &&
                        MacOsInterop.CGRectMakeWithDictionaryRepresentation(boundsDict, out var rect) &&
                        rect.Contains(cursor))
                    {
                        inside = true;
                    }
                }
                finally
                {
                    MacOsInterop.CFRelease(boundsKey);
                }

                if (!inside) continue;

                hitPid = pid;
                hitWindowId = winId;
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
                ? I18n.S(
                    "尚未授予「辅助功能」权限，无法读取窗口标题（Bundle ID 与应用名称仍可用；在系统设置授权后即可读取标题并自动填充）。",
                    "Accessibility permission is not granted, so the window title cannot be read yet (Bundle ID and App Name still work; grant Accessibility in System Settings to enable title reading and Auto-Type).")
                : I18n.S(
                    "目标窗口未公开窗口标题，建议使用 Bundle ID 或应用名称匹配。",
                    "Target window has no visible title; matching by Bundle ID or App Name is recommended.");
        }

        return new InspectedWindowInfo
        {
            WindowHandle = hitWindowId,
            ProcessId = (uint)hitPid,
            UnreadableFieldReason = unreadableReason,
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

    public bool RestoreTargetWindow(CapturedWindowTarget target, nint? pickerWindowHandle)
    {
        if (!OperatingSystem.IsMacOS() || target.ProcessId == 0 || target.WindowHandle == nint.Zero)
            return false;

        int targetPid = (int)target.ProcessId;
        if (IsFrontmostProcess(target.ProcessId))
            return IsCapturedWindowFrontmost(target);

        if (!MacOsInterop.ActivateApplication(targetPid))
            return false;

        // Wait briefly for macOS WindowServer to complete focus handoff
        for (int i = 0; i < 12; i++)
        {
            if (IsCapturedWindowFrontmost(target))
                return true;
            Thread.Sleep(15);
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
