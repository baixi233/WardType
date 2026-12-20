using System.Diagnostics;
using Avalonia.Input;
using WardType.App.Platform.MacOS;
using WardType.App.UI;
using WardType.Core.Configuration;
using WardType.Core.Vault;
using Xunit;

namespace WardType.Tests;

public sealed class MacOsPlatformTests
{
    [Fact]
    public async Task MacTerminalLogin_Reports_Cli_Exit_And_Quotes_Arguments()
    {
        if (OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory("wardtype-terminal-login-");
        try
        {
            string cli = Path.Combine(directory.FullName, "test 'cli'");
            string profile = Path.Combine(directory.FullName, "profile's data");
            string status = Path.Combine(directory.FullName, "login exit status");
            await File.WriteAllTextAsync(cli, """
                #!/bin/sh
                [ "$1" = login ] && [ -z "${BW_SESSION+x}" ] || exit 10
                printf '%s' "$BITWARDENCLI_APPDATA_DIR" > "$PROFILE_CHECK"
                exit 7
                """);
            File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string receivedProfile = Path.Combine(directory.FullName, "profile used by CLI");
            var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(MacTerminalLogin.BuildCommand(cli, profile, status));
            start.Environment["BW_SESSION"] = "fake-inherited-session";
            start.Environment["PROFILE_CHECK"] = receivedProfile;
            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(profile, await File.ReadAllTextAsync(receivedProfile));
            Assert.Equal("7", (await File.ReadAllTextAsync(status)).Trim());
            Assert.False(File.Exists(status + ".tmp"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
            TeamIdentifier=LTZ2PFU5D6
            Authority=Developer ID Application: Bitwarden Inc. (LTZ2PFU5D6)
            Authority=Developer ID Certification Authority
            Authority=Apple Root CA
            """;

        const string missingTeamIdCodesign = """
            Executable=/tmp/bw
            Identifier=com.bitwarden.cli
            Authority=Developer ID Application: Bitwarden Inc. (LTZ2PFU5D6)
            Authority=Developer ID Certification Authority
            """;

        const string wrongTeamIdCodesign = """
            Executable=/tmp/bw
            Identifier=com.bitwarden.cli
            TeamIdentifier=WRONGTEAM1
            Authority=Developer ID Application: Bitwarden Inc. (LTZ2PFU5D6)
            Authority=Developer ID Certification Authority
            """;

        const string substringSpoofCodesign = """
            Executable=/tmp/bw
            TeamIdentifier=LTZ2PFU5D6
            Authority=Developer ID Application: Evil Bitwarden Inc Clone (LTZ2PFU5D6)
            Authority=Developer ID Certification Authority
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
        Assert.True(MacOsCodeSignVerifier.HasValidBitwardenAuthority(validCodesign, requireTeamIdentifier: true));
        Assert.True(MacOsCodeSignVerifier.HasValidBitwardenAuthority(missingTeamIdCodesign));
        Assert.False(MacOsCodeSignVerifier.HasValidBitwardenAuthority(missingTeamIdCodesign, requireTeamIdentifier: true));
        Assert.False(MacOsCodeSignVerifier.HasValidBitwardenAuthority(wrongTeamIdCodesign));
        Assert.False(MacOsCodeSignVerifier.HasValidBitwardenAuthority(substringSpoofCodesign));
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
        Assert.Equal("⌃⌥⌘Space", Preferences.FormatHotkey(mods, 0x20, macStyle: true));
        Assert.Equal("⌘↩", Preferences.FormatHotkey(HotkeyModifiers.Win, 0x0D, macStyle: true));
    }

    [Fact]
    public void ShortcutDefaultsUseMacKeysAndMatchTheirDisplayedModifiers()
    {
        var global = ShortcutCatalog.GlobalQuickAccess;
        var macGlobal = global.GetDefaultBinding(macOS: true);
        Assert.Equal("⌃⌘K", macGlobal.FormatLabel(macStyle: true));
        Assert.Equal("Ctrl + Alt + Space", global.GetDefaultBinding(macOS: false).FormatLabel(macStyle: false));
        Assert.True(MacKeyCodeMapper.TryMapHotkey(macGlobal.Modifiers, macGlobal.VirtualKey, out uint mods, out _));
        Assert.Equal(MacKeyCodeMapper.ControlKey | MacKeyCodeMapper.CmdKey, mods);

        var copy = ShortcutCatalog.Find(ShortcutIds.QuickCopyPassword)!.GetDefaultBinding(macOS: true);
        Assert.Equal("⇧⌘C", copy.FormatLabel(macStyle: true));
        Assert.True(AvaloniaShortcutHelper.Matches(copy, new KeyEventArgs { Key = Key.C, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift }));
        Assert.False(AvaloniaShortcutHelper.Matches(copy, new KeyEventArgs { Key = Key.C, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift }));
        Assert.Equal("⌘F", ShortcutCatalog.Find(ShortcutIds.MainSearch)!.GetDefaultBinding(macOS: true).FormatLabel(macStyle: true));
    }

    [Fact]
    public void ShortcutPreferencesMigrateOriginalDefaultAndKeepCustomBindings()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-shortcut-defaults-");
        try
        {
            string path = Path.Combine(directory.FullName, "settings.json");
            var original = ShortcutCatalog.GlobalQuickAccess.GetDefaultBinding(macOS: false);
            var systemDefault = ShortcutCatalog.GlobalQuickAccess.DefaultBinding;
            File.WriteAllText(path, """
                { "HotkeyModifiersRaw": 3, "HotkeyVirtualKey": 32, "HotkeyLabel": "Stale label" }
                """);
            var preferences = Preferences.Load(path);
            Assert.Equal(systemDefault.FormatLabel(), preferences.HotkeyLabel);
            Assert.False(preferences.IsShortcutCustomized(ShortcutIds.GlobalQuickAccess));

            File.WriteAllText(path, """
                { "HotkeyModifiersRaw": 9, "HotkeyVirtualKey": 74 }
                """);
            preferences = Preferences.Load(path);
            Assert.True(preferences.GetShortcut(ShortcutIds.GlobalQuickAccess).Matches(HotkeyModifiers.Alt | HotkeyModifiers.Win, 0x4A));
            Assert.True(preferences.IsShortcutCustomized(ShortcutIds.GlobalQuickAccess));

            preferences.SetGlobalHotkey(original.Modifiers, original.VirtualKey);
            preferences.Save(path);
            Assert.Equal(original.FormatLabel(), Preferences.Load(path).HotkeyLabel);
            preferences.ResetToDefaults(clearCliPath: false);
            Assert.Equal(systemDefault.FormatLabel(), preferences.HotkeyLabel);
        }
        finally { directory.Delete(recursive: true); }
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
