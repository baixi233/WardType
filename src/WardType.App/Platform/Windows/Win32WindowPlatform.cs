using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WardType.Core.Localization;
using WardType.Core.Platform;
using WardType.Core.Rules;

namespace WardType.App.Platform.Windows;

/// <summary>
/// Windows window inspection &amp; target capture supporting:
/// - Foreground window + control focus capture for Auto-Type
/// - Cursor-point live window inspection for Drag-to-Detect (even on unfocused background windows!)
/// - UWP ApplicationFrameHost.exe child process unwrapping
/// - UIPI process elevation detection (warns when target runs as Administrator while WardType is standard user)
/// </summary>
public sealed class Win32WindowPlatform : IWindowPlatform
{
    public DesktopPlatform Platform => DesktopPlatform.Windows;

    private readonly bool _isCurrentProcessElevated = CheckCurrentProcessElevated();

    public CapturedWindowTarget? CaptureForegroundTarget(ISet<nint>? ignoredWindows = null)
    {
        if (!OperatingSystem.IsWindows()) return null;

        nint rootWindow = GetForegroundWindow();
        if (rootWindow == nint.Zero || rootWindow == GetShellWindow())
            return null;

        if (ignoredWindows != null && ignoredWindows.Contains(rootWindow))
            return null;

        uint threadId = GetWindowThreadProcessId(rootWindow, out uint pid);
        if (threadId == 0 || pid == 0 || pid == GetCurrentProcessId())
            return null;

        // Resolve UWP ApplicationFrameHost real child process for accurate EXE matching
        uint effectivePid = UnwrapApplicationFrameHostPid(rootWindow, pid);

        nint focusHwnd = GetFocusedControl(threadId, rootWindow);
        // Note: Modern Electron/WPF/UWP/Qt windows sometimes report rootWindow as active with focus==0 when custom rendered;
        // fall back to rootWindow if Active == rootWindow so modern single-surface apps still work!
        if (focusHwnd == nint.Zero)
            focusHwnd = rootWindow;

        string title = ReadWindowTitle(rootWindow);
        string exePath = QueryExecutablePath(effectivePid);
        string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);

        if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(exeName))
            return null;

        bool targetElevated = IsProcessElevated(effectivePid);
        bool uipiBlocked = targetElevated && !_isCurrentProcessElevated;

        return new CapturedWindowTarget
        {
            WindowHandle = rootWindow,
            FocusHandle = focusHwnd,
            ThreadId = threadId,
            ProcessId = pid,
            Bounds = ReadVisibleBounds(rootWindow),
            Context = new WindowContext
            {
                Platform = DesktopPlatform.Windows,
                ExecutablePath = exePath,
                ExecutableName = exeName,
                AppName = GetFriendlyAppName(exePath, exeName),
                WindowTitle = title,
                IsElevated = uipiBlocked
            }
        };
    }

    public InspectedWindowInfo? InspectWindowAtCursor(ISet<nint>? ignoredWindows = null)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!GetCursorPos(out var pt)) return null;

        nint hit = WindowFromPoint(pt);
        if (hit == nint.Zero) return null;

        nint root = GetAncestor(hit, GA_ROOT);
        if (root == nint.Zero) root = hit;
        if (root == GetShellWindow() || ignoredWindows?.Contains(root) == true) return null;
        return InspectWindow(root, readTitle: true);
    }

    public IReadOnlyList<InspectedWindowInfo> ListVisibleWindows(bool readTitles, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return [];

        const int cloakedAttribute = 14;
        const uint monitorDefaultToNull = 0;
        nint shell = GetShellWindow();
        var windows = new List<InspectedWindowInfo>();
        EnumWindows((window, _) =>
        {
            if (token.IsCancellationRequested) return false;
            if (window == shell || !IsWindowVisible(window) || IsIconic(window) ||
                MonitorFromWindow(window, monitorDefaultToNull) == nint.Zero ||
                (DwmGetWindowAttribute(window, cloakedAttribute, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                return true;

            var inspected = InspectWindow(window, readTitles);
            if (inspected?.Bounds is { Width: > 0, Height: > 0 })
                windows.Add(inspected);
            return true;
        }, nint.Zero);
        token.ThrowIfCancellationRequested();
        return windows;
    }

    private InspectedWindowInfo? InspectWindow(nint root, bool readTitle)
    {
        uint threadId = GetWindowThreadProcessId(root, out uint pid);
        if (threadId == 0 || pid == 0 || pid == GetCurrentProcessId())
            return null;

        uint effectivePid = UnwrapApplicationFrameHostPid(root, pid);
        string title = readTitle ? ReadWindowTitle(root) : string.Empty;
        string exePath = QueryExecutablePath(effectivePid);
        string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);

        string? unreadableReason = null;
        if (string.IsNullOrEmpty(exeName))
            unreadableReason = I18n.Get("windows.target_window_elevated_or_protected_by_os_exe");
        else if (readTitle && string.IsNullOrEmpty(title))
            unreadableReason = I18n.Get("windows.target_window_has_no_visible_title_matching_by");

        bool targetElevated = IsProcessElevated(effectivePid);
        return new InspectedWindowInfo
        {
            WindowHandle = root,
            ProcessId = effectivePid,
            UnreadableFieldReason = unreadableReason,
            Bounds = ReadVisibleBounds(root),
            Context = new WindowContext
            {
                Platform = DesktopPlatform.Windows,
                ExecutablePath = exePath,
                ExecutableName = exeName,
                AppName = GetFriendlyAppName(exePath, exeName),
                WindowTitle = title,
                IsElevated = targetElevated && !_isCurrentProcessElevated
            }
        };
    }

    private static DesktopWindowBounds? ReadVisibleBounds(nint window)
    {
        const int extendedFrameBounds = 9;
        if (DwmGetWindowAttribute(window, extendedFrameBounds, out RECT rect, Marshal.SizeOf<RECT>()) != 0 &&
            !GetWindowRect(window, out rect))
            return null;

        return new DesktopWindowBounds(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    public ValueTask<bool> RestoreTargetWindowAsync(CapturedWindowTarget target, nint? pickerWindowHandle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return ValueTask.FromResult(false);
        return new ValueTask<bool>(RestoreTargetWindowCoreAsync(target, DefaultRestoreOps, token));
    }

    internal static async Task<bool> RestoreTargetWindowCoreAsync(
        CapturedWindowTarget target,
        RestoreFocusOps ops,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (target.WindowHandle == nint.Zero ||
            !ops.IsSameWindowProcess(target.WindowHandle, target.ThreadId, target.ProcessId))
            return false;

        bool alreadyForeground = ops.GetForegroundWindow() == target.WindowHandle;
        if (!alreadyForeground)
        {
            bool wasIconic = ops.IsIconic(target.WindowHandle);
            if (wasIconic)
                ops.RestoreIconicWindow(target.WindowHandle);

            bool requested = ops.SetForegroundWindow(target.WindowHandle);
            if (ops.GetForegroundWindow() != target.WindowHandle)
            {
                if (!requested && !wasIconic)
                    return false;

                for (int i = 0; i < 10; i++)
                {
                    token.ThrowIfCancellationRequested();
                    await ops.DelayAsync(15, token);
                    if (!ops.IsSameWindowProcess(target.WindowHandle, target.ThreadId, target.ProcessId))
                        return false;
                    if (ops.GetForegroundWindow() == target.WindowHandle)
                        break;
                }
            }

            if (ops.GetForegroundWindow() != target.WindowHandle)
                return false;
        }

        await RestoreControlFocusIfNeededAsync(target, justActivated: !alreadyForeground, ops, token);
        return ops.IsSameWindowProcess(target.WindowHandle, target.ThreadId, target.ProcessId) &&
               ops.GetForegroundWindow() == target.WindowHandle;
    }

    private static async Task RestoreControlFocusIfNeededAsync(
        CapturedWindowTarget target,
        bool justActivated,
        RestoreFocusOps ops,
        CancellationToken token)
    {
        nint focusHandle = target.FocusHandle;
        if (focusHandle == nint.Zero || focusHandle == target.WindowHandle)
            return;

        if (justActivated)
        {
            // Flush synchronous WM_ACTIVATE handlers, then let brief deferred focus resets settle.
            ops.FlushWindowMessages(target.WindowHandle);
            await ops.DelayAsync(35, token);
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (ops.GetForegroundWindow() != target.WindowHandle)
                return;

            if (ops.GetFocusedControl(target.ThreadId, target.WindowHandle) == focusHandle)
                return;

            if (!CanRestoreControlFocus(target, focusHandle, ops, out uint focusThreadId))
                return;

            if (!ops.FlushWindowMessages(focusHandle))
                return;

            if (!TrySetControlFocus(target.WindowHandle, focusHandle, focusThreadId, ops))
                return;

            ops.FlushWindowMessages(focusHandle);
            if (ops.GetFocusedControl(target.ThreadId, target.WindowHandle) == focusHandle)
                return;

            if (attempt < 2)
                await ops.DelayAsync(20, token);
        }
    }

    private static bool CanRestoreControlFocus(
        CapturedWindowTarget target,
        nint focusHandle,
        RestoreFocusOps ops,
        out uint focusThreadId)
    {
        focusThreadId = 0;
        if (focusHandle == nint.Zero || focusHandle == target.WindowHandle)
            return false;

        if (!ops.IsSameWindowProcess(target.WindowHandle, target.ThreadId, target.ProcessId) ||
            !ops.IsWindowEnabled(target.WindowHandle) ||
            !ops.IsWindow(focusHandle) ||
            !ops.IsWindowVisible(focusHandle) ||
            !ops.IsWindowEnabled(focusHandle) ||
            ops.GetRootAncestor(focusHandle) != target.WindowHandle)
        {
            return false;
        }

        var (threadId, pid) = ops.GetWindowThreadProcessId(focusHandle);
        if (threadId == 0 || pid == 0 || pid == ops.GetCurrentProcessId())
            return false;

        focusThreadId = threadId;
        return true;
    }

    private static bool TrySetControlFocus(
        nint rootWindow,
        nint focusHandle,
        uint focusThreadId,
        RestoreFocusOps ops)
    {
        uint currentThreadId = ops.GetCurrentThreadId();
        bool attached = false;
        if (currentThreadId != focusThreadId)
        {
            // Ensure the calling thread has a message queue before AttachThreadInput.
            ops.EnsureThreadMessageQueue();
            attached = ops.AttachThreadInput(currentThreadId, focusThreadId, true);
            if (!attached)
                return false;
        }

        try
        {
            if (ops.GetForegroundWindow() != rootWindow)
                return false;

            ops.SetFocus(focusHandle);
            return true;
        }
        finally
        {
            if (attached)
                ops.AttachThreadInput(currentThreadId, focusThreadId, false);
        }
    }

    internal readonly record struct RestoreFocusOps(
        Func<nint, uint, uint, bool> IsSameWindowProcess,
        Func<nint> GetForegroundWindow,
        Func<nint, bool> IsIconic,
        Func<nint, bool> RestoreIconicWindow,
        Func<nint, bool> SetForegroundWindow,
        Func<nint, bool> FlushWindowMessages,
        Func<uint, nint, nint> GetFocusedControl,
        Func<nint, bool> IsWindow,
        Func<nint, bool> IsWindowVisible,
        Func<nint, bool> IsWindowEnabled,
        Func<nint, nint> GetRootAncestor,
        Func<nint, (uint ThreadId, uint ProcessId)> GetWindowThreadProcessId,
        Func<uint> GetCurrentProcessId,
        Func<uint> GetCurrentThreadId,
        Func<bool> EnsureThreadMessageQueue,
        Func<uint, uint, bool, bool> AttachThreadInput,
        Func<nint, nint> SetFocus,
        Func<int, CancellationToken, Task> DelayAsync);

    internal static readonly RestoreFocusOps DefaultRestoreOps = new(
        IsSameWindowProcess: IsSameWindowProcess,
        GetForegroundWindow: GetForegroundWindow,
        IsIconic: IsIconic,
        RestoreIconicWindow: static h => ShowWindow(h, SW_RESTORE),
        SetForegroundWindow: SetForegroundWindow,
        FlushWindowMessages: static h => SendMessageTimeoutW(h, WM_NULL, nint.Zero, nint.Zero, SMTO_ABORTIFHUNG | SMTO_BLOCK, 200, out _) != nint.Zero,
        GetFocusedControl: GetFocusedControl,
        IsWindow: IsWindow,
        IsWindowVisible: IsWindowVisible,
        IsWindowEnabled: IsWindowEnabled,
        GetRootAncestor: static h => GetAncestor(h, GA_ROOT),
        GetWindowThreadProcessId: static h =>
        {
            uint tid = GetWindowThreadProcessId(h, out uint pid);
            return (tid, pid);
        },
        GetCurrentProcessId: GetCurrentProcessId,
        GetCurrentThreadId: GetCurrentThreadId,
        EnsureThreadMessageQueue: static () => PeekMessageW(out _, nint.Zero, WM_USER, WM_USER, PM_NOREMOVE | PM_NOYIELD),
        AttachThreadInput: AttachThreadInput,
        SetFocus: SetFocus,
        DelayAsync: static (ms, ct) => Task.Delay(ms, ct));

    public static (int Width, int Height, byte[] BgraPixels)? TryExtractExeIconBgra(string? exePath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return null;

        var shfi = new SHFILEINFO();
        nint res = SHGetFileInfoW(
            exePath,
            0,
            ref shfi,
            (uint)Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_ICON | SHGFI_LARGEICON);

        if (res == nint.Zero || shfi.hIcon == nint.Zero)
            return null;

        try
        {
            if (!GetIconInfo(shfi.hIcon, out var iconInfo))
                return null;

            try
            {
                nint bmpHandle = iconInfo.hbmColor != nint.Zero ? iconInfo.hbmColor : iconInfo.hbmMask;
                if (bmpHandle == nint.Zero) return null;

                var bmp = new BITMAP();
                if (GetObjectW(bmpHandle, Marshal.SizeOf<BITMAP>(), ref bmp) == 0 || bmp.bmWidth <= 0 || bmp.bmHeight <= 0)
                    return null;

                bool isMonochromeMask = iconInfo.hbmColor == nint.Zero;
                int w = bmp.bmWidth;
                int h = isMonochromeMask && bmp.bmHeight >= 2 ? bmp.bmHeight / 2 : bmp.bmHeight;
                var bmi = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                };

                byte[] pixels = new byte[w * h * 4];
                nint hdc = GetDC(nint.Zero);
                if (hdc == nint.Zero) return null;
                try
                {
                    if (GetDIBits(hdc, bmpHandle, 0, (uint)h, pixels, ref bmi, 0) == 0)
                        return null;
                }
                finally
                {
                    _ = ReleaseDC(nint.Zero, hdc);
                }

                return (w, h, pixels);
            }
            finally
            {
                if (iconInfo.hbmColor != nint.Zero) DeleteObject(iconInfo.hbmColor);
                if (iconInfo.hbmMask != nint.Zero) DeleteObject(iconInfo.hbmMask);
            }
        }
        finally
        {
            DestroyIcon(shfi.hIcon);
        }
    }

    internal static bool IsSameWindowProcess(nint window, uint expectedThread, uint expectedPid)
    {
        uint actualPid;
        return GetWindowThreadProcessId(window, out actualPid) == expectedThread && actualPid == expectedPid;
    }

    internal static nint GetFocusedControl(uint threadId, nint rootWindow)
    {
        var gui = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(threadId, ref gui) || gui.Focus == nint.Zero)
            return nint.Zero;

        if (gui.Focus == rootWindow || GetAncestor(gui.Focus, GA_ROOT) == rootWindow)
            return gui.Focus;

        return nint.Zero;
    }

    private static uint UnwrapApplicationFrameHostPid(nint rootWindow, uint outerPid)
    {
        string outerPath = QueryExecutablePath(outerPid);
        if (!string.Equals(Path.GetFileName(outerPath), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            return outerPid;

        uint childPid = outerPid;
        EnumChildWindows(rootWindow, (hwnd, lParam) =>
        {
            _ = GetWindowThreadProcessId(hwnd, out uint cPid);
            if (cPid != 0 && cPid != outerPid)
            {
                childPid = cPid;
                return false;
            }
            return true;
        }, nint.Zero);

        return childPid;
    }

    private static string ReadWindowTitle(nint hwnd)
    {
        var sb = new StringBuilder(512);
        int len = GetWindowTextW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }

    private static string QueryExecutablePath(uint pid)
    {
        nint hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == nint.Zero) return string.Empty;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(hProc, 0, sb, ref size) ? sb.ToString() : string.Empty;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    private static string GetFriendlyAppName(string exePath, string exeName)
    {
        if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                    return info.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(info.ProductName))
                    return info.ProductName.Trim();
            }
            catch { }
        }
        return Path.GetFileNameWithoutExtension(exeName);
    }

    private static bool CheckCurrentProcessElevated() =>
        StartupAndElevationService.IsRunningAsAdministrator;

    private static bool IsProcessElevated(uint pid) =>
        IsProcessElevatedCore(
            pid,
            id => OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, id),
            hProc => OpenProcessToken(hProc, TOKEN_QUERY, out nint hToken) ? hToken : nint.Zero,
            hToken =>
            {
                int elevation = 0;
                return GetTokenInformation(hToken, TokenElevationClass, ref elevation, sizeof(int), out _)
                    ? elevation != 0
                    : null;
            },
            h => _ = CloseHandle(h));

    internal static bool IsProcessElevatedCore(
        uint pid,
        Func<uint, nint> openProcess,
        Func<nint, nint> openProcessToken,
        Func<nint, bool?> readElevation,
        Action<nint> closeHandle)
    {
        nint hProc = openProcess(pid);
        if (hProc == nint.Zero) return true; // If OpenProcess limited info fails, assume higher integrity
        try
        {
            nint hToken = openProcessToken(hProc);
            if (hToken == nint.Zero)
                return true; // Fail closed: an inaccessible token may belong to a higher-privilege/protected process.
            try
            {
                return readElevation(hToken) ?? true;
            }
            finally
            {
                closeHandle(hToken);
            }
        }
        finally
        {
            closeHandle(hProc);
        }
    }

    private const uint GA_ROOT = 2;
    private const int SW_RESTORE = 9;
    private const uint WM_NULL = 0x0000;
    private const uint WM_USER = 0x0400;
    private const uint PM_NOREMOVE = 0x0000;
    private const uint PM_NOYIELD = 0x0002;
    private const uint SMTO_BLOCK = 0x0001;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenElevationClass = 20;
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public POINT Pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public nint bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out RECT value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out RECT rect);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint gaFlags);
    [DllImport("user32.dll")] internal static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo lpgui);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint hWndParent, EnumWindowsProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hWnd);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint hWnd);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hWnd, uint msg, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint hIcon);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(nint hIcon, out ICONINFO piconinfo);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hWnd, nint hDC);
    [DllImport("gdi32.dll")] private static extern int GetObjectW(nint h, int c, ref BITMAP pv);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint hdc, nint hbm, uint start, uint cLines, [Out] byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint ho);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfoW(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint hObject);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(nint ProcessHandle, uint DesiredAccess, out nint TokenHandle);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(nint TokenHandle, int TokenInformationClass, ref int TokenInformation, int TokenInformationLength, out int ReturnLength);
}
