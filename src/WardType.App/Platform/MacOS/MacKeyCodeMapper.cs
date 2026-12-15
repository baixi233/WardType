using WardType.Core.Configuration;

namespace WardType.App.Platform.MacOS;

/// <summary>
/// Translates WardType's portable virtual key codes and modifier flags into
/// macOS Carbon / CoreGraphics virtual key codes (<c>kVK_*</c>) and HIToolbox modifier masks.
/// Kept pure-managed so the full mapping table is unit-tested across Windows, macOS, and Linux CI.
/// </summary>
public static class MacKeyCodeMapper
{
    // Carbon HIToolbox modifier bitmasks (Events.h)
    public const uint CmdKey = 1u << 8;     // 0x0100 (Command / Meta)
    public const uint ShiftKey = 1u << 9;   // 0x0200
    public const uint OptionKey = 1u << 11; // 0x0800 (Alt / Option)
    public const uint ControlKey = 1u << 12;// 0x1000

    // Frequently used macOS hardware virtual key codes (HIToolbox/Events.h)
    public const ushort KeyReturn = 0x24;
    public const ushort KeyKeypadEnter = 0x4C;
    public const ushort KeyTab = 0x30;
    public const ushort KeySpace = 0x31;
    public const ushort KeyDelete = 0x33;   // Backspace
    public const ushort KeyForwardDelete = 0x75;
    public const ushort KeyEscape = 0x35;

    /// <summary>
    /// Converts WardType portable <see cref="HotkeyModifiers"/> to Carbon <c>RegisterEventHotKey</c> flags.
    /// Maps <see cref="HotkeyModifiers.Win"/> to macOS Command (<c>cmdKey</c>) and <see cref="HotkeyModifiers.Alt"/> to Option (<c>optionKey</c>).
    /// </summary>
    public static uint ToCarbonModifiers(HotkeyModifiers modifiers)
    {
        uint result = 0;
        if (modifiers.HasFlag(HotkeyModifiers.Control)) result |= ControlKey;
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) result |= OptionKey;
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) result |= ShiftKey;
        if (modifiers.HasFlag(HotkeyModifiers.Win)) result |= CmdKey;
        return result;
    }

    /// <summary>
    /// Maps a WardType portable Win32-style virtual key code (stored in settings.json)
    /// into its corresponding macOS ANSI virtual key code (<c>kVK_*</c>).
    /// </summary>
    public static bool TryMapVirtualKeyToMacKeyCode(uint portableVk, out ushort macKeyCode)
    {
        switch (portableVk)
        {
            // Letters A-Z (0x41..0x5A)
            case 0x41: macKeyCode = 0x00; return true; // A
            case 0x42: macKeyCode = 0x0B; return true; // B
            case 0x43: macKeyCode = 0x08; return true; // C
            case 0x44: macKeyCode = 0x02; return true; // D
            case 0x45: macKeyCode = 0x0E; return true; // E
            case 0x46: macKeyCode = 0x03; return true; // F
            case 0x47: macKeyCode = 0x05; return true; // G
            case 0x48: macKeyCode = 0x04; return true; // H
            case 0x49: macKeyCode = 0x22; return true; // I
            case 0x4A: macKeyCode = 0x26; return true; // J
            case 0x4B: macKeyCode = 0x28; return true; // K
            case 0x4C: macKeyCode = 0x25; return true; // L
            case 0x4D: macKeyCode = 0x2E; return true; // M
            case 0x4E: macKeyCode = 0x2D; return true; // N
            case 0x4F: macKeyCode = 0x1F; return true; // O
            case 0x50: macKeyCode = 0x23; return true; // P
            case 0x51: macKeyCode = 0x0C; return true; // Q
            case 0x52: macKeyCode = 0x0F; return true; // R
            case 0x53: macKeyCode = 0x01; return true; // S
            case 0x54: macKeyCode = 0x11; return true; // T
            case 0x55: macKeyCode = 0x20; return true; // U
            case 0x56: macKeyCode = 0x09; return true; // V
            case 0x57: macKeyCode = 0x0D; return true; // W
            case 0x58: macKeyCode = 0x07; return true; // X
            case 0x59: macKeyCode = 0x10; return true; // Y
            case 0x5A: macKeyCode = 0x06; return true; // Z

            // Digits 0-9 (0x30..0x39)
            case 0x30: macKeyCode = 0x1D; return true; // 0
            case 0x31: macKeyCode = 0x12; return true; // 1
            case 0x32: macKeyCode = 0x13; return true; // 2
            case 0x33: macKeyCode = 0x14; return true; // 3
            case 0x34: macKeyCode = 0x15; return true; // 4
            case 0x35: macKeyCode = 0x17; return true; // 5
            case 0x36: macKeyCode = 0x16; return true; // 6
            case 0x37: macKeyCode = 0x1A; return true; // 7
            case 0x38: macKeyCode = 0x1C; return true; // 8
            case 0x39: macKeyCode = 0x19; return true; // 9

            // Common keys
            case 0x20: macKeyCode = KeySpace; return true;  // Space
            case 0x09: macKeyCode = KeyTab; return true;    // Tab
            case 0x0D: macKeyCode = KeyReturn; return true; // Return
            case 0xC0: macKeyCode = 0x32; return true;      // ` (Grave)
            case 0xBD: macKeyCode = 0x1B; return true;      // - (Minus)
            case 0xBB: macKeyCode = 0x18; return true;      // = (Equal)
            case 0xDB: macKeyCode = 0x21; return true;      // [ (LeftBracket)
            case 0xDD: macKeyCode = 0x1E; return true;      // ] (RightBracket)
            case 0xDC: macKeyCode = 0x2A; return true;      // \ (Backslash)
            case 0xBA: macKeyCode = 0x29; return true;      // ; (Semicolon)
            case 0xDE: macKeyCode = 0x27; return true;      // ' (Quote)
            case 0xBC: macKeyCode = 0x2B; return true;      // , (Comma)
            case 0xBE: macKeyCode = 0x2F; return true;      // . (Period)
            case 0xBF: macKeyCode = 0x2C; return true;      // / (Slash)

            // Function keys F1-F12 (0x70..0x7B)
            case 0x70: macKeyCode = 0x7A; return true; // F1
            case 0x71: macKeyCode = 0x78; return true; // F2
            case 0x72: macKeyCode = 0x63; return true; // F3
            case 0x73: macKeyCode = 0x76; return true; // F4
            case 0x74: macKeyCode = 0x60; return true; // F5
            case 0x75: macKeyCode = 0x61; return true; // F6
            case 0x76: macKeyCode = 0x62; return true; // F7
            case 0x77: macKeyCode = 0x64; return true; // F8
            case 0x78: macKeyCode = 0x65; return true; // F9
            case 0x79: macKeyCode = 0x6D; return true; // F10
            case 0x7A: macKeyCode = 0x67; return true; // F11
            case 0x7B: macKeyCode = 0x6F; return true; // F12

            default:
                macKeyCode = 0;
                return false;
        }
    }

    public static bool TryMapHotkey(HotkeyModifiers modifiers, uint portableVk, out uint carbonModifiers, out ushort macKeyCode)
    {
        carbonModifiers = ToCarbonModifiers(modifiers);
        if (carbonModifiers == 0)
        {
            macKeyCode = 0;
            return false;
        }

        return TryMapVirtualKeyToMacKeyCode(portableVk, out macKeyCode);
    }
}
