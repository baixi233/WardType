using WardType.App.Platform.MacOS;
using WardType.Core.Configuration;
using Xunit;

namespace WardType.Tests;

public sealed class MacOsPlatformTests
{
    [Fact]
    public void MacKeyCodeMapper_Maps_Modifiers_And_Common_VirtualKeys()
    {
        uint mods = MacKeyCodeMapper.ToCarbonModifiers(
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win);
        Assert.Equal(
            MacKeyCodeMapper.ControlKey | MacKeyCodeMapper.OptionKey | MacKeyCodeMapper.ShiftKey | MacKeyCodeMapper.CmdKey,
            mods);

        Assert.True(MacKeyCodeMapper.TryMapHotkey(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20, out uint spaceMods, out ushort spaceKey));
        Assert.Equal(MacKeyCodeMapper.ControlKey | MacKeyCodeMapper.OptionKey, spaceMods);
        Assert.Equal(MacKeyCodeMapper.KeySpace, spaceKey);

        Assert.True(MacKeyCodeMapper.TryMapVirtualKeyToMacKeyCode(0x41, out ushort keyA)); // 'A'
        Assert.Equal((ushort)0x00, keyA);
        Assert.True(MacKeyCodeMapper.TryMapVirtualKeyToMacKeyCode(0x5A, out ushort keyZ)); // 'Z'
        Assert.Equal((ushort)0x06, keyZ);
        Assert.True(MacKeyCodeMapper.TryMapVirtualKeyToMacKeyCode(0x70, out ushort keyF1)); // F1
        Assert.Equal((ushort)0x7A, keyF1);
        Assert.True(MacKeyCodeMapper.TryMapVirtualKeyToMacKeyCode(0x7B, out ushort keyF12)); // F12
        Assert.Equal((ushort)0x6F, keyF12);

        // Reject missing modifiers or unmapped VK
        Assert.False(MacKeyCodeMapper.TryMapHotkey(HotkeyModifiers.None, 0x20, out _, out _));
        Assert.False(MacKeyCodeMapper.TryMapVirtualKeyToMacKeyCode(0xFF, out _));
    }

    [Fact]
    public void MacOsCodeSignVerifier_Validates_Leaf_Bitwarden_Authority_Only()
    {
        const string validCodesign = """
            Executable=/tmp/bw
            Identifier=com.bitwarden.cli
            Format=Mach-O thin (arm64)
            Authority=Developer ID Application: Bitwarden Inc. (LTZ2PFU5D6)
            Authority=Developer ID Certification Authority
            Authority=Apple Root CA
            """;

        const string spoofedCodesign = """
            Executable=/tmp/bw
            Authority=Developer ID Application: Evil Corp (XXXXXXXXXX)
            Authority=Bitwarden Inc. Intermediate Fake
            """;

        const string adHocCodesign = """
            Executable=/tmp/bw
            Signature=adhoc
            """;

        Assert.True(MacOsCodeSignVerifier.HasValidBitwardenAuthority(validCodesign));
        Assert.False(MacOsCodeSignVerifier.HasValidBitwardenAuthority(spoofedCodesign));
        Assert.False(MacOsCodeSignVerifier.HasValidBitwardenAuthority(adHocCodesign));
        Assert.False(MacOsCodeSignVerifier.HasValidBitwardenAuthority(string.Empty));
    }

    [Fact]
    public void Preferences_ResolveDataDirectory_Keeps_MacOs_AppBundle_Immutable()
    {
        string macBundleData = Preferences.ResolveDataDirectory(
            "/Applications/WardType.app/Contents/MacOS",
            isMacOs: true,
            userHomeDir: "/Users/alice");
        Assert.Equal(
            Path.Combine("/Users/alice", "Library", "Application Support", "WardType", "WardTypeData"),
            macBundleData);

        // Standalone non-bundle binary on macOS or Windows keeps portable <AppDir>/WardTypeData
        string standaloneMac = Preferences.ResolveDataDirectory("/opt/wardtype", isMacOs: true, userHomeDir: "/Users/alice");
        Assert.Equal(Path.Combine("/opt/wardtype", "WardTypeData"), standaloneMac);

        string winPortable = Preferences.ResolveDataDirectory(@"C:\Tools\WardType", isMacOs: false);
        Assert.Equal(Path.Combine(@"C:\Tools\WardType", "WardTypeData"), winPortable);
    }

    [Fact]
    public void Preferences_FormatHotkey_Supports_Mac_And_Windows_Labels()
    {
        var mods = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Win;
        Assert.Equal("Ctrl + Alt + Win + Space", Preferences.FormatHotkey(mods, 0x20, macStyle: false));
        Assert.Equal("Ctrl + Option + Cmd + Space", Preferences.FormatHotkey(mods, 0x20, macStyle: true));
    }

    [Fact]
    public void MacOsServices_Instantiate_Safely_Across_All_OperatingSystems()
    {
        var windowPlatform = new MacOsWindowPlatform();
        Assert.Equal(WardType.Core.Rules.DesktopPlatform.MacOS, windowPlatform.Platform);

        using var hotkeyAndSession = new MacOsHotkeyAndSessionService();
        if (!OperatingSystem.IsMacOS())
        {
            Assert.False(hotkeyAndSession.TryRegister(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20));
            Assert.False(hotkeyAndSession.IsRegistered);
            Assert.Null(windowPlatform.CaptureForegroundTarget());
            Assert.Null(windowPlatform.InspectWindowAtCursor());
        }
    }
}
