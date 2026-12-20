using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace WardType.App.Platform.MacOS;

/// <summary>
/// Typed P/Invoke interop layer for macOS native frameworks (Objective-C runtime, AppKit NSWorkspace/NSRunningApplication,
/// CoreFoundation, CoreGraphics, ApplicationServices Accessibility API, and Carbon HIToolbox).
/// Uses explicit non-variadic P/Invoke signatures so ABI calling conventions remain identical on both
/// Apple Silicon (osx-arm64) and Intel (osx-x64).
/// </summary>
internal static class MacOsInterop
{
    private const string LibObjC = "/usr/lib/libobjc.A.dylib";
    private const string CoreFoundationLib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CoreGraphicsLib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string ApplicationServicesLib = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string CarbonLib = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const string AppKitLib = "/System/Library/Frameworks/AppKit.framework/AppKit";

    // Ensure AppKit is loaded when Objective-C classes like NSWorkspace / NSBitmapImageRep are queried
    private static int _appKitLoaded;

    internal static void EnsureAppKitLoaded()
    {
        if (!OperatingSystem.IsMacOS()) return;
        if (Interlocked.Exchange(ref _appKitLoaded, 1) == 0)
        {
            NativeLibrary.TryLoad(AppKitLib, out _);
        }
    }

    #region Objective-C Runtime

    // CA2101 wants a CharSet on every string parameter; these must stay UTF-8 (the runtime's C strings)
    // and a declared CharSet would change the symbol lookup, so marshalling stays explicit instead.
    [SuppressMessage("Interoperability", "CA2101", Justification = "Objective-C runtime takes UTF-8 C strings; LPUTF8Str is explicit.")]
    [DllImport(LibObjC)]
    internal static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [SuppressMessage("Interoperability", "CA2101", Justification = "Objective-C runtime takes UTF-8 C strings; LPUTF8Str is explicit.")]
    [DllImport(LibObjC)]
    internal static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern nint SendIntPtr(nint receiver, nint selector);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern nint SendIntPtr(nint receiver, nint selector, nint arg1);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern nint SendIntPtr(nint receiver, nint selector, int arg1);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern nint SendIntPtr(nint receiver, nint selector, nuint arg1, nint arg2);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern int SendInt(nint receiver, nint selector);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern nuint SendUIntPtr(nint receiver, nint selector);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern void SendVoid(nint receiver, nint selector);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern void SendVoid(nint receiver, nint selector, nint arg1);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    internal static extern void SendVoid(nint receiver, nint selector, [MarshalAs(UnmanagedType.I1)] bool arg1);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SendBool(nint receiver, nint selector, nuint arg1);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SendBool(nint receiver, nint selector, nint arg1);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SendBool(nint receiver, nint selector, nint arg1, nint arg2);

    /// <summary>
    /// Writes plain UTF-8 text to the macOS general pasteboard marked as concealed and transient
    /// (per nspasteboard.org conventions) so clipboard history managers and Universal Clipboard avoid storing it.
    /// </summary>
    internal static bool TryCopyConcealedText(string text)
    {
        if (!OperatingSystem.IsMacOS()) return false;
        EnsureAppKitLoaded();
        nint pool = CreateAutoreleasePool();
        nint nsText = nint.Zero;
        nint nsUtf8Type = nint.Zero;
        nint nsConcealedType = nint.Zero;
        nint nsTransientType = nint.Zero;
        try
        {
            nint pasteboardCls = objc_getClass("NSPasteboard");
            nint dataCls = objc_getClass("NSData");
            if (pasteboardCls == nint.Zero || dataCls == nint.Zero)
                return false;

            nint pasteboard = SendIntPtr(pasteboardCls, sel_registerName("generalPasteboard"));
            if (pasteboard == nint.Zero)
                return false;

            nsText = CreateCfString(text);
            nsUtf8Type = CreateCfString("public.utf8-plain-text");
            nsConcealedType = CreateCfString("org.nspasteboard.ConcealedType");
            nsTransientType = CreateCfString("org.nspasteboard.TransientType");
            if (nsText == nint.Zero || nsUtf8Type == nint.Zero || nsConcealedType == nint.Zero || nsTransientType == nint.Zero)
                return false;

            SendIntPtr(pasteboard, sel_registerName("clearContents"));
            bool textOk = SendBool(pasteboard, sel_registerName("setString:forType:"), nsText, nsUtf8Type);
            if (!textOk) return false;

            nint emptyData = SendIntPtr(dataCls, sel_registerName("data"));
            if (emptyData != nint.Zero)
            {
                nint setDataSel = sel_registerName("setData:forType:");
                _ = SendBool(pasteboard, setDataSel, emptyData, nsConcealedType);
                _ = SendBool(pasteboard, setDataSel, emptyData, nsTransientType);
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (nsTransientType != nint.Zero) CFRelease(nsTransientType);
            if (nsConcealedType != nint.Zero) CFRelease(nsConcealedType);
            if (nsUtf8Type != nint.Zero) CFRelease(nsUtf8Type);
            if (nsText != nint.Zero) CFRelease(nsText);
            DrainAutoreleasePool(pool);
        }
    }

    internal static string ReadNsString(nint nsString)
    {
        if (nsString == nint.Zero) return string.Empty;
        nint utf8Ptr = SendIntPtr(nsString, sel_registerName("UTF8String"));
        return utf8Ptr != nint.Zero ? (Marshal.PtrToStringUTF8(utf8Ptr) ?? string.Empty) : string.Empty;
    }

    internal static nint CreateAutoreleasePool()
    {
        nint poolCls = objc_getClass("NSAutoreleasePool");
        if (poolCls == nint.Zero) return nint.Zero;
        nint alloc = SendIntPtr(poolCls, sel_registerName("alloc"));
        return alloc != nint.Zero ? SendIntPtr(alloc, sel_registerName("init")) : nint.Zero;
    }

    internal static void DrainAutoreleasePool(nint pool)
    {
        if (pool != nint.Zero)
        {
            SendIntPtr(pool, sel_registerName("drain"));
        }
    }

    #endregion

    #region CoreFoundation

    internal const uint kCFStringEncodingUTF8 = 0x08000100;
    internal const int kCFNumberSInt32Type = 3;
    internal const int kCFNumberSInt64Type = 4;

    [DllImport(CoreFoundationLib)] internal static extern void CFRelease(nint cf);
    [DllImport(CoreFoundationLib)] internal static extern nint CFStringCreateWithCString(nint alloc, byte[] cStr, uint encoding);
    [DllImport(CoreFoundationLib)] internal static extern nint CFStringGetLength(nint theString);
    [DllImport(CoreFoundationLib)] internal static extern nint CFStringGetMaximumSizeForEncoding(nint length, uint encoding);
    [DllImport(CoreFoundationLib)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CFStringGetCString(nint theString, byte[] buffer, nint bufferSize, uint encoding);
    [DllImport(CoreFoundationLib)] internal static extern nint CFArrayGetCount(nint theArray);
    [DllImport(CoreFoundationLib)] internal static extern nuint CFArrayGetTypeID();
    [DllImport(CoreFoundationLib)] internal static extern nint CFArrayGetValueAtIndex(nint theArray, nint idx);
    [DllImport(CoreFoundationLib)] internal static extern nint CFDictionaryGetValue(nint theDict, nint key);
    [DllImport(CoreFoundationLib)] internal static extern nint CFDictionaryCreate(nint allocator, nint[] keys, nint[] values, nint numValues, nint keyCallBacks, nint valueCallBacks);
    [DllImport(CoreFoundationLib)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CFNumberGetValue(nint number, int theType, out int valuePtr);
    [DllImport(CoreFoundationLib)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CFNumberGetValue(nint number, int theType, out long valuePtr);
    [DllImport(CoreFoundationLib)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CFBooleanGetValue(nint boolean);
    [DllImport(CoreFoundationLib)] internal static extern nuint CFGetTypeID(nint cf);
    [DllImport(CoreFoundationLib)] internal static extern nuint CFStringGetTypeID();
    [DllImport(CoreFoundationLib)] internal static extern nuint CFBooleanGetTypeID();
    [DllImport(CoreFoundationLib)] internal static extern nuint CFNumberGetTypeID();

    internal static nint CreateCfString(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text + "\0");
        return CFStringCreateWithCString(nint.Zero, utf8, kCFStringEncodingUTF8);
    }

    internal static string ReadCfString(nint cfString)
    {
        if (cfString == nint.Zero || CFGetTypeID(cfString) != CFStringGetTypeID())
            return string.Empty;

        nint length = CFStringGetLength(cfString);
        if (length <= 0) return string.Empty;

        nint maxSize = CFStringGetMaximumSizeForEncoding(length, kCFStringEncodingUTF8) + 1;
        if (maxSize <= 1 || maxSize > 1024 * 1024) return string.Empty;

        byte[] buffer = new byte[(int)maxSize];
        if (!CFStringGetCString(cfString, buffer, maxSize, kCFStringEncodingUTF8))
            return string.Empty;

        int nullIdx = Array.IndexOf(buffer, (byte)0);
        return Encoding.UTF8.GetString(buffer, 0, nullIdx >= 0 ? nullIdx : buffer.Length);
    }

    internal static bool TryReadCfInt(nint cfDict, string key, out int value)
    {
        value = 0;
        if (cfDict == nint.Zero) return false;
        nint cfKey = CreateCfString(key);
        if (cfKey == nint.Zero) return false;
        try
        {
            nint val = CFDictionaryGetValue(cfDict, cfKey);
            if (val == nint.Zero || CFGetTypeID(val) != CFNumberGetTypeID())
                return false;
            return CFNumberGetValue(val, kCFNumberSInt32Type, out value);
        }
        finally
        {
            CFRelease(cfKey);
        }
    }

    internal static string ReadCfDictString(nint cfDict, string key)
    {
        if (cfDict == nint.Zero) return string.Empty;
        nint cfKey = CreateCfString(key);
        if (cfKey == nint.Zero) return string.Empty;
        try
        {
            nint val = CFDictionaryGetValue(cfDict, cfKey);
            return ReadCfString(val);
        }
        finally
        {
            CFRelease(cfKey);
        }
    }

    internal static bool TryReadCfBool(nint cfDict, string key, out bool value)
    {
        value = false;
        if (cfDict == nint.Zero) return false;
        nint cfKey = CreateCfString(key);
        if (cfKey == nint.Zero) return false;
        try
        {
            nint val = CFDictionaryGetValue(cfDict, cfKey);
            if (val == nint.Zero) return false;
            nuint typeId = CFGetTypeID(val);
            if (typeId == CFBooleanGetTypeID())
            {
                value = CFBooleanGetValue(val);
                return true;
            }
            if (typeId == CFNumberGetTypeID() && CFNumberGetValue(val, kCFNumberSInt32Type, out int intVal))
            {
                value = intVal != 0;
                return true;
            }
            return false;
        }
        finally
        {
            CFRelease(cfKey);
        }
    }

    internal static nint GetCoreFoundationSymbol(string symbolName)
    {
        if (!NativeLibrary.TryLoad(CoreFoundationLib, out nint handle))
            return nint.Zero;
        return NativeLibrary.TryGetExport(handle, symbolName, out nint sym) ? sym : nint.Zero;
    }

    #endregion

    #region CoreGraphics

    internal const uint kCGWindowListOptionOnScreenOnly = 1u << 0;
    internal const uint kCGWindowListExcludeDesktopElements = 1u << 4;

    internal const int kCGEventSourceStateHIDSystemState = 1;
    internal const int kCGEventSourceStatePrivate = -1;
    internal const uint kCGHIDEventTap = 0;

    internal const uint kCGMouseButtonLeft = 0;
    internal const uint kCGMouseButtonRight = 1;
    internal const uint kCGMouseButtonCenter = 2;

    internal const ulong kCGEventFlagMaskShift = 0x00020000;
    internal const ulong kCGEventFlagMaskControl = 0x00040000;
    internal const ulong kCGEventFlagMaskAlternate = 0x00080000;
    internal const ulong kCGEventFlagMaskCommand = 0x00100000;

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGPoint
    {
        public double X;
        public double Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGSize
    {
        public double Width;
        public double Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGRect
    {
        public CGPoint Origin;
        public CGSize Size;

        public bool Contains(CGPoint pt) =>
            Size.Width > 0 && Size.Height > 0 &&
            pt.X >= Origin.X && pt.X <= Origin.X + Size.Width &&
            pt.Y >= Origin.Y && pt.Y <= Origin.Y + Size.Height;
    }

    [DllImport(CoreGraphicsLib)] internal static extern nint CGWindowListCopyWindowInfo(uint option, uint relativeToWindow);
    [DllImport(CoreGraphicsLib)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGRectMakeWithDictionaryRepresentation(nint dictRef, out CGRect rect);
    [DllImport(CoreGraphicsLib)] internal static extern nint CGEventCreate(nint source);
    [DllImport(CoreGraphicsLib)] internal static extern CGPoint CGEventGetLocation(nint ev);
    [DllImport(CoreGraphicsLib)] internal static extern nint CGEventSourceCreate(int stateId);
    [DllImport(CoreGraphicsLib)] internal static extern nint CGEventCreateKeyboardEvent(nint source, ushort virtualKey, [MarshalAs(UnmanagedType.I1)] bool keyDown);
    [DllImport(CoreGraphicsLib)] internal static extern void CGEventKeyboardSetUnicodeString(nint ev, nuint stringLength, ushort[] unicodeString);
    [DllImport(CoreGraphicsLib)] internal static extern void CGEventSetFlags(nint ev, ulong flags);
    [DllImport(CoreGraphicsLib)] internal static extern void CGEventPost(uint tap, nint ev);
    [DllImport(CoreGraphicsLib)] internal static extern ulong CGEventSourceFlagsState(int stateId);
    [DllImport(CoreGraphicsLib)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGEventSourceKeyState(int stateId, ushort keyCode);
    [DllImport(CoreGraphicsLib)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGEventSourceButtonState(int stateId, uint button);
    [DllImport(CoreGraphicsLib)] internal static extern nint CGSessionCopyCurrentDictionary();

    #endregion

    #region ApplicationServices (Accessibility API)

    internal const int kAXErrorSuccess = 0;

    [DllImport(ApplicationServicesLib)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool AXIsProcessTrusted();

    [DllImport(ApplicationServicesLib)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool AXIsProcessTrustedWithOptions(nint options);

    [DllImport(ApplicationServicesLib)]
    internal static extern nint AXUIElementCreateApplication(int pid);

    [DllImport(ApplicationServicesLib)]
    internal static extern int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint value);

    [DllImport(ApplicationServicesLib)]
    internal static extern int AXUIElementSetMessagingTimeout(nint element, float seconds);

    [DllImport(ApplicationServicesLib)]
    internal static extern nuint AXValueGetTypeID();

    [DllImport(ApplicationServicesLib, EntryPoint = "AXValueGetValue")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool AXValueGetPoint(nint value, int type, out CGPoint point);

    [DllImport(ApplicationServicesLib, EntryPoint = "AXValueGetValue")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool AXValueGetSize(nint value, int type, out CGSize size);

    #endregion

    #region Carbon HIToolbox (System-Wide Hotkeys)

    internal const uint kEventClassKeyboard = 0x6B657962; // 'keyb'
    internal const uint kEventHotKeyPressed = 5;
    internal const uint HotKeySignature = 0x5654484B;     // 'VTHK'

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventTypeSpec
    {
        public uint EventClass;
        public uint EventKind;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventHotKeyID
    {
        public uint Signature;
        public uint Id;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int EventHandlerProc(nint nextHandler, nint theEvent, nint userData);

    [DllImport(CarbonLib)] internal static extern nint GetApplicationEventTarget();
    [DllImport(CarbonLib)] internal static extern int InstallEventHandler(nint target, EventHandlerProc handler, nuint numTypes, ref EventTypeSpec list, nint userData, out nint outRef);
    [DllImport(CarbonLib)] internal static extern int RemoveEventHandler(nint handlerRef);
    [DllImport(CarbonLib)] internal static extern int RegisterEventHotKey(uint inHotKeyCode, uint inHotKeyModifiers, EventHotKeyID inHotKeyID, nint inTarget, uint inOptions, out nint outRef);
    [DllImport(CarbonLib)] internal static extern int UnregisterEventHotKey(nint inHotKey);
    [DllImport(CarbonLib)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool IsSecureEventInputEnabled();

    #endregion

    #region NSWorkspace / NSRunningApplication Helpers

    internal readonly record struct RunningAppInfo(
        int Pid,
        string BundleId,
        string LocalizedName,
        string ExecutablePath,
        string ExecutableName);

    internal static RunningAppInfo? GetFrontmostApplication()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        EnsureAppKitLoaded();
        nint pool = CreateAutoreleasePool();
        try
        {
            nint workspaceCls = objc_getClass("NSWorkspace");
            if (workspaceCls == nint.Zero) return null;
            nint workspace = SendIntPtr(workspaceCls, sel_registerName("sharedWorkspace"));
            if (workspace == nint.Zero) return null;

            nint frontApp = SendIntPtr(workspace, sel_registerName("frontmostApplication"));
            return frontApp != nint.Zero ? ReadRunningApplication(frontApp) : null;
        }
        finally
        {
            DrainAutoreleasePool(pool);
        }
    }

    internal static RunningAppInfo? GetRunningApplication(int pid)
    {
        if (!OperatingSystem.IsMacOS() || pid <= 0) return null;
        EnsureAppKitLoaded();
        nint pool = CreateAutoreleasePool();
        try
        {
            nint appCls = objc_getClass("NSRunningApplication");
            if (appCls == nint.Zero) return null;
            nint app = SendIntPtr(appCls, sel_registerName("runningApplicationWithProcessIdentifier:"), pid);
            return app != nint.Zero ? ReadRunningApplication(app) : null;
        }
        finally
        {
            DrainAutoreleasePool(pool);
        }
    }

    internal static bool ActivateApplication(int pid)
    {
        if (!OperatingSystem.IsMacOS() || pid <= 0) return false;
        EnsureAppKitLoaded();
        nint pool = CreateAutoreleasePool();
        try
        {
            nint appCls = objc_getClass("NSRunningApplication");
            if (appCls == nint.Zero) return false;
            nint app = SendIntPtr(appCls, sel_registerName("runningApplicationWithProcessIdentifier:"), pid);
            if (app == nint.Zero) return false;

            nint applicationClass = objc_getClass("NSApplication");
            if (applicationClass != nint.Zero)
            {
                nint currentApplication = SendIntPtr(applicationClass, sel_registerName("sharedApplication"));
                nint yieldSelector = sel_registerName("yieldActivationToApplication:");
                if (currentApplication != nint.Zero &&
                    SendBool(currentApplication, sel_registerName("respondsToSelector:"), yieldSelector))
                {
                    SendVoid(currentApplication, yieldSelector, app);
                }
            }
            return SendBool(app, sel_registerName("activateWithOptions:"), 0);
        }
        finally
        {
            DrainAutoreleasePool(pool);
        }
    }

    /// <summary>
    /// Extracts the native macOS application icon as PNG bytes using AppKit's NSRunningApplication.icon
    /// -> TIFFRepresentation -> NSBitmapImageRep -> representationUsingType:NSPNGFileType.
    /// </summary>
    internal static byte[]? TryExtractAppIconPng(int pid)
    {
        if (!OperatingSystem.IsMacOS() || pid <= 0) return null;
        EnsureAppKitLoaded();
        nint pool = CreateAutoreleasePool();
        try
        {
            nint appCls = objc_getClass("NSRunningApplication");
            if (appCls == nint.Zero) return null;
            nint app = SendIntPtr(appCls, sel_registerName("runningApplicationWithProcessIdentifier:"), pid);
            if (app == nint.Zero) return null;

            nint nsImage = SendIntPtr(app, sel_registerName("icon"));
            if (nsImage == nint.Zero) return null;

            nint tiffData = SendIntPtr(nsImage, sel_registerName("TIFFRepresentation"));
            if (tiffData == nint.Zero) return null;

            nint repCls = objc_getClass("NSBitmapImageRep");
            if (repCls == nint.Zero) return null;
            nint rep = SendIntPtr(repCls, sel_registerName("imageRepWithData:"), tiffData);
            if (rep == nint.Zero) return null;

            // NSBitmapImageFileTypePNG = 4
            nint pngData = SendIntPtr(rep, sel_registerName("representationUsingType:properties:"), 4, nint.Zero);
            if (pngData == nint.Zero) return null;

            nuint length = SendUIntPtr(pngData, sel_registerName("length"));
            if (length == 0 || length > 2 * 1024 * 1024) return null;

            nint bytesPtr = SendIntPtr(pngData, sel_registerName("bytes"));
            if (bytesPtr == nint.Zero) return null;

            byte[] result = new byte[(int)length];
            Marshal.Copy(bytesPtr, result, 0, result.Length);
            return result;
        }
        catch
        {
            return null;
        }
        finally
        {
            DrainAutoreleasePool(pool);
        }
    }

    private static RunningAppInfo ReadRunningApplication(nint nsRunningApp)
    {
        int pid = SendInt(nsRunningApp, sel_registerName("processIdentifier"));
        string bundleId = ReadNsString(SendIntPtr(nsRunningApp, sel_registerName("bundleIdentifier")));
        string localizedName = ReadNsString(SendIntPtr(nsRunningApp, sel_registerName("localizedName")));

        string exePath = string.Empty;
        nint exeUrl = SendIntPtr(nsRunningApp, sel_registerName("executableURL"));
        if (exeUrl != nint.Zero)
        {
            exePath = ReadNsString(SendIntPtr(exeUrl, sel_registerName("path")));
        }

        string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);
        return new RunningAppInfo(pid, bundleId, localizedName, exePath, exeName);
    }

    #endregion
}
