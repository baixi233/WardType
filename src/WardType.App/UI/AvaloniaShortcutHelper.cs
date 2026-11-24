using Avalonia.Input;
using WardType.Core.Configuration;

namespace WardType.App.UI;

/// <summary>
/// Converts Avalonia keyboard events to WardType portable modifier + virtual-key bindings
/// and evaluates live key presses against user-configured shortcuts.
/// </summary>
public static class AvaloniaShortcutHelper
{
    public static bool IsPureModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin;

    public static bool TryExtractShortcut(KeyEventArgs e, out HotkeyModifiers modifiers, out uint virtualKey)
    {
        modifiers = HotkeyModifiers.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= HotkeyModifiers.Control;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= HotkeyModifiers.Alt;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= HotkeyModifiers.Win;

        virtualKey = MapKeyToPortableVk(e.Key);
        return modifiers != HotkeyModifiers.None && virtualKey != 0;
    }

    public static bool Matches(ShortcutBinding binding, KeyEventArgs e)
    {
        if (!binding.IsValid || !TryExtractShortcut(e, out var pressedMods, out uint pressedVk))
            return false;

        if (pressedVk != binding.VirtualKey)
            return false;

        if (pressedMods == binding.Modifiers)
            return true;

        // Ergonomic macOS support: when a binding uses Ctrl (without Cmd), also accept Cmd with the same key.
        if (OperatingSystem.IsMacOS() &&
            binding.Modifiers.HasFlag(HotkeyModifiers.Control) &&
            !binding.Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            var macAliasMods = (binding.Modifiers & ~HotkeyModifiers.Control) | HotkeyModifiers.Win;
            if (pressedMods == macAliasMods)
                return true;
        }

        return false;
    }

    public static uint MapKeyToPortableVk(Key key) => key switch
    {
        Key.Space => 0x20,
        Key.Tab => 0x09,
        Key.Enter or Key.Return => 0x0D,
        Key.OemTilde => 0xC0,
        Key.OemMinus => 0xBD,
        Key.OemPlus => 0xBB,
        Key.OemOpenBrackets => 0xDB,
        Key.OemCloseBrackets => 0xDD,
        Key.OemPipe => 0xDC,
        Key.OemSemicolon => 0xBA,
        Key.OemQuotes => 0xDE,
        Key.OemComma => 0xBC,
        Key.OemPeriod => 0xBE,
        Key.OemQuestion => 0xBF,
        >= Key.D0 and <= Key.D9 => (uint)('0' + (key - Key.D0)),
        >= Key.A and <= Key.Z => (uint)('A' + (key - Key.A)),
        >= Key.F1 and <= Key.F12 => (uint)(0x70 + (key - Key.F1)),
        _ => 0
    };
}
