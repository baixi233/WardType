using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WardType.App.Platform;
using WardType.App.Services;
using WardType.App.UI;
using WardType.App.Views;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using WardType.Core.Updates;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(WardType.Tests.HeadlessTestAppBuilder))]

namespace WardType.Tests;

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<WardType.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false
            });
}

[Collection("GlobalI18n")]
public sealed class UiHeadlessRenderTests
{
    [AvaloniaFact]
    public void ApplicationUsesWardTypeName()
    {
        Assert.Equal("WardType", Application.Current?.Name);
    }

    [AvaloniaFact]
    public async Task RuleEditorChecksOpenWindowsUsingTheCurrentRule()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-rule-check-");
        var windowPlatform = new TestRuleWindowPlatform
        {
            VisibleWindows =
            [
                CreateWindow("WeChat.exe", "First window", DesktopPlatform.Windows),
                CreateWindow("wechat.exe", "Second window", DesktopPlatform.Windows),
                CreateWindow("chrome.exe", "Web login", DesktopPlatform.Windows),
                CreateWindow("wechat.exe", "Other platform", DesktopPlatform.MacOS)
            ]
        };

        try
        {
            using var controller = new AppController(CreateRuleTestPlatform(windowPlatform), new InMemoryVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            var editor = new RuleEditorDialog(controller);
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                var check = FindButton("rules.check_window");
                var save = FindButton("rules.save_desktop_rule");
                var pattern = Assert.Single(editor.GetVisualDescendants().OfType<TextBox>(), box =>
                    Equals(box.Watermark, I18n.Get("rules.e_g_wechat_exe_or_finance")));
                Assert.False(check.IsEnabled);

                pattern.Text = "  WECHAT.exe  ";
                Dispatcher.UIThread.RunJobs();
                await CheckAsync(check);
                Assert.True(Shows(I18n.Format("rules.matching_open_windows", 2)));
                Assert.False(windowPlatform.ReadTitles);

                pattern.Text = "chrome.exe";
                Dispatcher.UIThread.RunJobs();
                Assert.False(Shows(I18n.Format("rules.matching_open_windows", 2)));
                await CheckAsync(check);
                Assert.True(Shows(I18n.Get("rules.no_matching_open_windows")));
                Assert.True(save.IsEnabled);

                var field = Assert.Single(editor.GetVisualDescendants().OfType<ComboBox>(), combo =>
                    combo.IsEffectivelyVisible && combo.Items.Count == 2);
                field.SelectedIndex = 1;
                pattern.Text = "Web login";
                Dispatcher.UIThread.RunJobs();
                await CheckAsync(check);
                Assert.True(windowPlatform.ReadTitles);
                Assert.True(Shows(I18n.Format("rules.matching_open_windows", 1)));
            }
            finally
            {
                editor.Close();
            }

            bool Shows(string text) => editor.GetVisualDescendants().OfType<TextBlock>()
                .Any(control => control.IsEffectivelyVisible && control.Text == text);

            Button FindButton(string key) => Assert.Single(editor.GetVisualDescendants().OfType<Button>(), button =>
                button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == I18n.Get(key)));
        }
        finally
        {
            dataDirectory.Delete(recursive: true);
        }

        static InspectedWindowInfo CreateWindow(string exe, string title, DesktopPlatform platform) => new()
        {
            Context = new WindowContext { Platform = platform, ExecutableName = exe, WindowTitle = title },
            Bounds = new DesktopWindowBounds(1500, 60, 400, 300)
        };

        static async Task CheckAsync(Button button)
        {
            Assert.True(button.IsEnabled);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property == InputElement.IsEnabledProperty && button.IsEnabled) finished.TrySetResult();
            }

            button.PropertyChanged += OnPropertyChanged;
            try
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                button.PropertyChanged -= OnPropertyChanged;
            }
        }
    }

    [AvaloniaFact]
    public void Vault_And_Settings_Controls_Expose_Accessible_Names()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-a11y-");
        try
        {
            using var controller = new AppController(CreateRuleTestPlatform(new TestRuleWindowPlatform()), new InMemoryVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            var main = new MainWindow(controller);
            try
            {
                main.Show();
                Dispatcher.UIThread.RunJobs();

                var search = Assert.Single(main.GetVisualDescendants().OfType<TextBox>(), box =>
                    box.Watermark == I18n.Get("vault.search_name_username_or_domain"));
                Assert.Equal(I18n.Get("vault.search_name_username_or_domain"), AutomationProperties.GetName(search));

                var entries = Assert.Single(main.GetVisualDescendants().OfType<ListBox>(), list => list.IsEffectivelyVisible);
                Assert.Equal(I18n.Get("vault.logins"), AutomationProperties.GetName(entries));

                // The Settings page is built on demand, so this also covers the lazy page path.
                main.SwitchPage(3);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(main.GetVisualDescendants().OfType<ComboBox>(),
                    combo => AutomationProperties.GetName(combo) == I18n.Get("a11y.interface_language"));
            }
            finally
            {
                // Close() is vetoed while the window can still fall back to the tray; RequestRealExit detaches
                // the controller and I18n handlers so a later test is not woken by a language change.
                main.RequestRealExit();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void Login_And_Entry_Editors_Name_Their_Fields()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-a11y-dialog-");
        try
        {
            using var controller = new AppController(CreateRuleTestPlatform(new TestRuleWindowPlatform()), new InMemoryVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);

            var login = new AccountLoginDialog(controller);
            try
            {
                login.Show();
                Dispatcher.UIThread.RunJobs();
                string[] names = login.GetVisualDescendants().OfType<TextBox>()
                    .Select(AutomationProperties.GetName)
                    .Where(name => name != null)
                    .Select(name => name!)
                    .ToArray();
                Assert.Contains(I18n.Get("a11y.server_url"), names);
                Assert.Contains(I18n.Get("a11y.email"), names);
            }
            finally
            {
                login.Close();
            }

            var editor = new EntryEditorDialog(controller, existing: null);
            try
            {
                editor.Show();
                Dispatcher.UIThread.RunJobs();
                string[] names = editor.GetVisualDescendants().OfType<TextBox>()
                    .Select(AutomationProperties.GetName)
                    .Where(name => name != null)
                    .Select(name => name!)
                    .ToArray();
                Assert.Contains(I18n.Get("a11y.entry_name"), names);
                Assert.Contains(I18n.Get("a11y.entry_username"), names);
                Assert.Contains(I18n.Get("a11y.entry_notes"), names);
            }
            finally
            {
                editor.Close();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task ExitIsBlockedWhileAnEditorHasUnsavedEdits()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-unsaved-exit-");
        try
        {
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()), new InMemoryVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");

            var main = new MainWindow(controller);
            try
            {
                main.Show();
                Dispatcher.UIThread.RunJobs();

                var newEntry = main.GetVisualDescendants().OfType<Button>().First(button =>
                    button.IsEffectivelyVisible &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == I18n.Get("vault.new")));
                newEntry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                var editor = Assert.Single(main.OwnedWindows.OfType<EntryEditorDialog>());
                var nameBox = Assert.Single(editor.GetVisualDescendants().OfType<TextBox>(),
                    box => AutomationProperties.GetName(box) == I18n.Get("a11y.entry_name"));
                nameBox.Text = "Unsaved draft";
                Dispatcher.UIThread.RunJobs();

                Assert.True(main.BlockExitForUnsavedEdits());
                Assert.True(main.IsVisible);
                // The editor is modal, so the reason must show inside it, not on the shell behind it.
                Assert.Contains(editor.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == I18n.Get("vault.unsaved_changes_before_exit") && text.IsEffectivelyVisible);
                Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == I18n.Get("vault.unsaved_changes_before_exit") && text.IsEffectivelyVisible);

                editor.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.False(main.BlockExitForUnsavedEdits());
            }
            finally
            {
                main.RequestRealExit();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task EscapeClosesThePasswordGeneratorOpenedFromTheShell()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-gen-escape-");
        try
        {
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()), new InMemoryVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");

            var main = new MainWindow(controller);
            try
            {
                main.Show();
                Dispatcher.UIThread.RunJobs();

                var navGenerator = Assert.Single(main.GetVisualDescendants().OfType<Button>(), button =>
                    button.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == I18n.Get("generator.password_generator")));
                navGenerator.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                var generator = Assert.Single(main.OwnedWindows.OfType<PasswordGeneratorDialog>());
                Assert.True(generator.IsVisible);

                generator.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.Escape
                });
                Dispatcher.UIThread.RunJobs();
                Assert.False(generator.IsVisible, "Escape must close the generator window.");
            }
            finally
            {
                main.RequestRealExit();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// macOS can leave an owned, non-modal window behind the shell without the keyboard focus, so the
    /// shell itself must be able to dismiss the generator with Escape.
    /// </summary>
    [AvaloniaFact]
    public async Task EscapeOnTheShellClosesTheDetachedPasswordGenerator()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-gen-shell-escape-");
        try
        {
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()), new InMemoryVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");

            var main = new MainWindow(controller);
            try
            {
                main.Show();
                Dispatcher.UIThread.RunJobs();

                var navGenerator = Assert.Single(main.GetVisualDescendants().OfType<Button>(), button =>
                    button.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == I18n.Get("generator.password_generator")));
                navGenerator.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var generator = Assert.Single(main.OwnedWindows.OfType<PasswordGeneratorDialog>());

                main.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.Escape
                });
                Dispatcher.UIThread.RunJobs();
                Assert.False(generator.IsVisible, "Escape on the shell must close the generator.");
            }
            finally
            {
                main.RequestRealExit();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task DeactivatingThePasswordGeneratorUsesPlatformAppropriateCloseTiming()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-gen-blur-close-");
        try
        {
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()), new InMemoryVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");

            var main = new MainWindow(controller);
            try
            {
                main.Show();
                Dispatcher.UIThread.RunJobs();

                var navGenerator = Assert.Single(main.GetVisualDescendants().OfType<Button>(), button =>
                    button.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == I18n.Get("generator.password_generator")));

                // macOS path: synchronous hide prevents AppKit child-window flicker before Close().
                navGenerator.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var macGenerator = Assert.Single(main.OwnedWindows.OfType<PasswordGeneratorDialog>());
                Assert.Equal(OperatingSystem.IsMacOS(), macGenerator.HideSynchronouslyOnDeactivate);
                macGenerator.HideSynchronouslyOnDeactivate = true;
                var macClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                macGenerator.Closed += (_, _) => macClosed.TrySetResult();

                var fakeNow = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
                macGenerator.SetClockForTest(() => fakeNow);

                // An immediate open-time bounce inside the 180 ms settle window must leave it visible.
                fakeNow = fakeNow.AddMilliseconds(50);
                macGenerator.HandleDeactivated();
                Assert.True(macGenerator.IsVisible);

                // Past the 180 ms open-settle window, macOS hides synchronously then closes.
                fakeNow = fakeNow.AddMilliseconds(200);
                macGenerator.HandleDeactivated();
                Assert.False(macGenerator.IsVisible);

                await macClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(main.OwnedWindows.OfType<PasswordGeneratorDialog>());

                // Windows/non-macOS path: never call Hide() synchronously inside Deactivated
                // (WM_ACTIVATE(WA_INACTIVE)) or Win32 can push the owner behind the next window.
                navGenerator.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var winGenerator = Assert.Single(main.OwnedWindows.OfType<PasswordGeneratorDialog>());
                winGenerator.HideSynchronouslyOnDeactivate = false;
                var winClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                winGenerator.Closed += (_, _) => winClosed.TrySetResult();

                // First verify that re-activating before the background turn cancels the deferred close.
                fakeNow = new DateTime(2026, 6, 1, 12, 5, 0, DateTimeKind.Utc);
                winGenerator.SetClockForTest(() => fakeNow);
                fakeNow = fakeNow.AddMilliseconds(250);
                winGenerator.IsWindowActiveForTest = () => true;
                winGenerator.HandleDeactivated();
                Assert.True(winGenerator.IsVisible);
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
                Assert.True(winGenerator.IsVisible);

                // Once inactive on the background turn, the dialog closes cleanly.
                winGenerator.IsWindowActiveForTest = () => false;
                winGenerator.HandleDeactivated();
                Assert.True(winGenerator.IsVisible);

                Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
                await winClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(main.OwnedWindows.OfType<PasswordGeneratorDialog>());
            }
            finally
            {
                main.RequestRealExit();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task EscapeCancelsWindowRuleDragsBeforeMouseRelease()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-rule-drag-");
        var windowPlatform = new TestRuleWindowPlatform();

        try
        {
            using var controller = new AppController(CreateRuleTestPlatform(windowPlatform), new InMemoryVault(), new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");
            var main = new MainWindow(controller);
            var editor = new RuleEditorDialog(controller, new WindowContext
            {
                Platform = DesktopPlatform.Windows,
                ExecutableName = "original.exe",
                WindowTitle = "Original target"
            });

            try
            {
                main.Show();
                Dispatcher.UIThread.RunJobs();
                var entries = Assert.Single(main.GetVisualDescendants().OfType<ListBox>(), list => list.IsEffectivelyVisible);
                entries.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                var entryDragButton = Assert.Single(main.GetVisualDescendants().OfType<Button>(), button =>
                    button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == I18n.Get("vault.drag_to_target_window")));
                CancelDrag(main, entryDragButton, entryDragButton);

                editor.Show();
                Dispatcher.UIThread.RunJobs();
                var hint = Assert.Single(editor.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == I18n.Get("rules.press_hold_here_drag_cursor_onto_target_app"));
                var dragPad = hint.GetVisualAncestors().OfType<Border>().First();
                var pattern = Assert.Single(editor.GetVisualDescendants().OfType<TextBox>(), box =>
                    box.Text == "original.exe" && Equals(box.Watermark, I18n.Get("rules.e_g_wechat_exe_or_finance")));
                CancelDrag(editor, dragPad, pattern);

                Assert.True(editor.IsVisible);
                Assert.Equal("original.exe", pattern.Text);
                Assert.Contains(editor.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Original target") == true);
                editor.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.False(editor.IsVisible);
            }
            finally
            {
                if (editor.IsVisible) editor.Close();
                main.RequestRealExit();
            }
        }
        finally
        {
            dataDirectory.Delete(recursive: true);
        }

        void CancelDrag(Window window, Control source, Control focusedControl)
        {
            Assert.True(focusedControl.Focus());
            var origin = source.TranslatePoint(new Point(source.Bounds.Width / 2, source.Bounds.Height / 2), window);
            Assert.True(origin.HasValue);
            int beforeHover = windowPlatform.Inspections;
            window.MouseDown(origin.Value, MouseButton.Left);
            var hover = origin.Value + new Vector(1, 0);
            window.MouseMove(hover, RawInputModifiers.LeftMouseButton);
            int afterHover = windowPlatform.Inspections;
            Assert.True(afterHover > beforeHover);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.LeftMouseButton);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.LeftMouseButton);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.LeftMouseButton);
            window.MouseUp(hover, MouseButton.Left);
            Assert.Equal(afterHover, windowPlatform.Inspections);
        }
    }

    [AvaloniaFact]
    public async Task NoticeToastShowsTheMessageWithoutTakingFocus()
    {
        var completed = new WardType.App.Views.NoticeToastWindow(
            null,
            WardType.Core.Localization.I18n.Get("auto_type.toast.completed"),
            WardType.App.Services.NoticeLevel.Success,
            TimeSpan.FromSeconds(2.5));
        completed.Show();
        try
        {
            Assert.Contains(completed.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == WardType.Core.Localization.I18n.Get("auto_type.toast.completed"));
        }
        finally { completed.Close(); }

        var toast = new WardType.App.Views.NoticeToastWindow(
            null,
            WardType.Core.Localization.I18n.Get("auto_type.toast.totp_copied"),
            WardType.App.Services.NoticeLevel.Success,
            TimeSpan.FromMilliseconds(600));
        toast.Show();
        try
        {
            Assert.False(toast.ShowActivated);
            Assert.False(toast.IsActive);
            Assert.False(toast.ShowInTaskbar);
            Assert.Contains(toast.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == WardType.Core.Localization.I18n.Get("auto_type.toast.totp_copied"));
            using var frame = toast.CaptureRenderedFrame();
            Assert.NotNull(frame);

            Assert.Equal(TimeSpan.FromMilliseconds(600), toast.Duration);
        }
        finally
        {
            if (toast.IsVisible) toast.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClipboardClearOnLockAndExitPreservesUnrelatedContent()
    {
        var window = new Window();
        window.Show();
        try
        {
            var clipboard = window.Clipboard;
            Assert.NotNull(clipboard);
            using var guard = new ClipboardGuard();

            Assert.True(await guard.CopyEphemeralAsync(clipboard, "first synthetic secret", 60));
            if (OperatingSystem.IsWindows())
            {
                var data = Assert.IsAssignableFrom<IDataObject>(await clipboard.GetDataAsync(DataFormats.Text));
                Assert.Equal("first synthetic secret", data.Get(DataFormats.Text));
                foreach (var format in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                    Assert.Equal(new byte[4], Assert.IsType<byte[]>(data.Get(format)));
            }

            await clipboard.SetTextAsync("unrelated text");
            await guard.ScrubImmediatelyAsync();
            Assert.Equal("unrelated text", await clipboard.GetTextAsync());
            Assert.False(await guard.CopyEphemeralAsync(clipboard, "cancelled synthetic secret", 60, new CancellationToken(true)));
            Assert.Equal("unrelated text", await clipboard.GetTextAsync());

            Assert.True(await guard.CopyEphemeralAsync(clipboard, "second synthetic secret", 60));
            // The headless clipboard stores text and data objects in separate fields.
            await clipboard.SetTextAsync("second synthetic secret");
            await guard.ClearForShutdownAsync();
            Assert.True(string.IsNullOrEmpty(await clipboard.GetTextAsync()));
            Assert.False(await guard.CopyEphemeralAsync(clipboard, "late synthetic secret", 60));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task MainWindow_RuleEditor_And_QuickAccess_Render_Cleanly_Without_Errors()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("vt-ui-prefs-");
        string tempSettings = Path.Combine(dataDirectory.FullName, "settings.json");
        var prefs = Preferences.Load(tempSettings);
        Assert.True(prefs.HideQuickAccessOnBlur);
        prefs.HideQuickAccessOnBlur = false;
        prefs.Save(tempSettings);
        Assert.False(Preferences.Load(tempSettings).HideQuickAccessOnBlur);
        prefs.HideQuickAccessOnBlur = true;
        prefs.Language = WardType.Core.Localization.I18n.ZhCnCode;
        prefs.ThemeMode = "light";
        prefs.Save(tempSettings);
        var fakeVault = new InMemoryVault();
        await fakeVault.UnlockAsync("demo", CancellationToken.None);

        using var controller = new AppController(
            PlatformServices.CreateDefault(),
            fakeVault,
            prefs,
            customDataDirectory: dataDirectory.FullName);

        string previousCode = WardType.Core.Localization.I18n.ConfiguredCode;
        MainWindow? mainWin = null;
        RuleEditorDialog? ruleDlg = null;
        QuickAccessWindow? quickWin = null;
        AccountLoginDialog? loginDlg = null;
        PasswordGeneratorDialog? genDlg = null;
        try
        {
        await controller.UnlockWithMasterPasswordAsync("demo");

        long vBeforeSync = controller.VaultDataVersion;
        bool reloadedFired = false;
        controller.VaultDataReloaded += () => reloadedFired = true;
        await controller.SyncVaultAsync();
        Assert.True(controller.VaultDataVersion > vBeforeSync);
        Assert.True(reloadedFired);

        mainWin = new MainWindow(controller);
        mainWin.Show();
        Dispatcher.UIThread.RunJobs();
        controller.ReportStatus("保管库已解锁（共 2 条登录记录）。");
        Dispatcher.UIThread.RunJobs();

        var frame = CaptureFrame(mainWin);
        Assert.NotNull(frame);
        Assert.True(frame!.PixelSize.Width >= 1000);

        mainWin.SwitchPage(1);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(mainWin.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == "保管库极速模式");
        Button ButtonWithLabel(Window window, string label) => Assert.Single(window.GetVisualDescendants()
            .OfType<Button>(), button => button.IsEffectivelyVisible &&
                button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == label));
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.True(ButtonWithLabel(mainWin, "获取可下载版本").IsEnabled);
        mainWin.SwitchPage(2);
        Dispatcher.UIThread.RunJobs();
        var shortcut = ButtonWithLabel(mainWin, controller.Preferences.GetShortcutLabel(ShortcutIds.QuickCopyPassword));
        Click(shortcut);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(shortcut.GetVisualAncestors().OfType<Border>(),
            border => border.Child is StackPanel row && row.Children.OfType<TextBlock>()
                .Any(text => text.IsEffectivelyVisible && text.Text?.Contains("Esc 取消", StringComparison.Ordinal) == true));
        mainWin.SwitchPage(1);
        Dispatcher.UIThread.RunJobs();

        Click(ButtonWithLabel(mainWin, "前往加速设置"));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(mainWin.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == "网络与维护");
        Assert.DoesNotContain(mainWin.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == "保管库极速模式");

        var defaultFillMode = Assert.Single(mainWin.GetVisualDescendants().OfType<ComboBox>(),
            combo => combo.IsEffectivelyVisible && combo.SelectedValue is FillPreset);
        Assert.Equal(FillPreset.SmartSequence, defaultFillMode.SelectedValue);
        defaultFillMode.SelectedValue = FillPreset.PasswordOnly;
        Assert.Equal(FillPreset.PasswordOnly, Preferences.Load(tempSettings).EffectiveDefaultFillPreset);

        var languagePacks = Assert.Single(mainWin.GetVisualDescendants().OfType<Expander>(),
            expander => expander.IsEffectivelyVisible && Equals(expander.Header, "自定义语言包"));
        languagePacks.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        if (WardTypeSite.LocalesPage is { } localesPage)
        {
            var downloadLanguages = ButtonWithLabel(mainWin, "下载其他语言");
            Assert.True(downloadLanguages.IsEnabled);
            Assert.Equal(localesPage.AbsoluteUri, ToolTip.GetTip(downloadLanguages));
        }
        else
        {
            Assert.DoesNotContain(mainWin.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "下载其他语言");
        }

        Directory.CreateDirectory(controller.LocalesDirectory);
        File.WriteAllText(Path.Combine(controller.LocalesDirectory, "it-IT.json"), """{"translations":{"保管库":"Archivio"}}""");
        Click(ButtonWithLabel(mainWin, "刷新语言包"));
        Dispatcher.UIThread.RunJobs();
        languagePacks = Assert.Single(mainWin.GetVisualDescendants().OfType<Expander>(),
            expander => expander.IsEffectivelyVisible && Equals(expander.Header, "自定义语言包"));
        Assert.True(languagePacks.IsExpanded);
        Assert.Contains(languagePacks.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text?.StartsWith("语言包异常", StringComparison.Ordinal) == true &&
                text.Text.Contains("it-IT.json", StringComparison.Ordinal));
        Assert.Equal("zh-CN", WardType.Core.Localization.I18n.ActiveCode);
        Assert.Equal("zh-CN", controller.Preferences.Language);
        Assert.DoesNotContain(WardType.Core.Localization.I18n.GetSupportedOptions(), option => option.Code == "it-IT");

        string englishTemplate = Path.Combine(controller.LocalesDirectory, "en-US.json");
        const string customEnglish = """{"translations":{"navigation.vault":"My vault"}}""";
        File.WriteAllText(englishTemplate, customEnglish);
        Click(ButtonWithLabel(mainWin, "导出参考模板"));
        Assert.Contains("已导出 3 份", controller.LastStatusMessage);
        Click(ButtonWithLabel(mainWin, "导出参考模板"));
        Assert.Contains("本次导出 0 份", controller.LastStatusMessage);
        Assert.Equal(customEnglish, File.ReadAllText(englishTemplate));
        languagePacks.IsExpanded = false;

        var addAccount = ButtonWithLabel(mainWin, "添加并行账号…");
        Click(addAccount);
        Dispatcher.UIThread.RunJobs();
        var prompt = Assert.Single(mainWin.OwnedWindows.OfType<Window>());
        Assert.Equal("并行账号需要 WardType Pro", prompt.Title);
        Click(ButtonWithLabel(prompt, controller.Edition.HasProActivationPage ? "暂不" : "关闭"));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(mainWin.OwnedWindows);
        Assert.True(addAccount.IsEffectivelyVisible);

        string? previewDir = Environment.GetEnvironmentVariable("WARDTYPE_PREVIEW_DIR");
        if (controller.Edition.HasProActivationPage && string.IsNullOrEmpty(previewDir))
        {
            mainWin.SwitchPage(4);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(mainWin.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "本机机器码");
            mainWin.SwitchPage(3);
            Dispatcher.UIThread.RunJobs();

            Click(addAccount);
            Dispatcher.UIThread.RunJobs();
            prompt = Assert.Single(mainWin.OwnedWindows.OfType<Window>());
            Click(ButtonWithLabel(prompt, "查看授权与机器码"));
            Dispatcher.UIThread.RunJobs();
            Assert.False(addAccount.IsEffectivelyVisible);
            Assert.Contains(mainWin.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "本机机器码");
        }
        mainWin.SwitchPage(0);
        Dispatcher.UIThread.RunJobs();

        if (!string.IsNullOrEmpty(previewDir))
        {
            Directory.CreateDirectory(previewDir);
            string zhDir = Path.Combine(previewDir, "zh");
            Directory.CreateDirectory(zhDir);
            frame.Save(Path.Combine(previewDir, "preview-main-vault.png"));
            frame.Save(Path.Combine(zhDir, "main-vault.png"));

            // Render About & Updates page (zh-CN)
            mainWin.SwitchPage(4);
            SaveAboutPreview(mainWin, Path.Combine(zhDir, "about-updates.png"));

            // Also render Settings page (scrolled to bottom in zh-CN + top in ja-JP)
            mainWin.SwitchPage(3);
            Dispatcher.UIThread.RunJobs();
            foreach (var sv in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(mainWin).OfType<ScrollViewer>())
            {
                if (sv.IsEffectivelyVisible)
                    sv.ScrollToEnd();
            }
            Dispatcher.UIThread.RunJobs();
            mainWin.CaptureRenderedFrame()?.Save(Path.Combine(previewDir, "preview-settings-bottom.png"));

            WardType.Core.Localization.I18n.Configure(WardType.Core.Localization.I18n.JaJpCode, forceNotify: true);
            mainWin.SwitchPage(3);
            Dispatcher.UIThread.RunJobs();
            mainWin.CaptureRenderedFrame()?.Save(Path.Combine(previewDir, "preview-settings-ja.png"));
            WardType.Core.Localization.I18n.Configure(WardType.Core.Localization.I18n.ZhCnCode, forceNotify: true);
            mainWin.SwitchPage(0);
            Dispatcher.UIThread.RunJobs();
        }
        else
        {
            mainWin.SwitchPage(4);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(CaptureFrame(mainWin));
            var licenses = Assert.Single(mainWin.GetVisualDescendants().OfType<Expander>(),
                expander => expander.IsEffectivelyVisible && Equals(expander.Header, "第三方许可"));
            licenses.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            var licenseBody = Assert.IsType<StackPanel>(licenses.Content);
            var links = Assert.Single(licenseBody.Children.OfType<WrapPanel>());
            Assert.NotEmpty(links.Children);
            Assert.All(links.Children, control =>
            {
                var button = Assert.IsType<Button>(control);
                Assert.True(button.IsEffectivelyVisible);
                var url = Assert.IsType<string>(ToolTip.GetTip(button));
                Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var uri));
                Assert.Equal(Uri.UriSchemeHttps, uri.Scheme);
            });
            mainWin.SwitchPage(0);
            Dispatcher.UIThread.RunJobs();
        }

        // Render RuleEditorDialog with pre-captured target window
        var sampleCtx = new WindowContext
        {
            Platform = DesktopPlatform.Windows,
            ExecutablePath = @"C:\Program Files\WeChat\WeChat.exe",
            ExecutableName = "WeChat.exe",
            WindowTitle = "微信登录"
        };
        ruleDlg = new RuleEditorDialog(controller, sampleCtx);
        ruleDlg.Show();
        Dispatcher.UIThread.RunJobs();
        var ruleFrame = CaptureFrame(ruleDlg);
        Assert.NotNull(ruleFrame);
        var advanced = Assert.Single(ruleDlg.GetVisualDescendants().OfType<Expander>());
        Assert.False(advanced.IsExpanded);
        advanced.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(advanced.GetVisualDescendants().OfType<TextBox>(),
            box => box.IsEffectivelyVisible && box.Text?.StartsWith("wardtype://", StringComparison.Ordinal) == true);
        if (!string.IsNullOrEmpty(previewDir))
        {
            ruleFrame!.Save(Path.Combine(previewDir, "preview-rule-editor.png"));
            ruleFrame.Save(Path.Combine(previewDir, "zh", "rule-editor.png"));
        }
        ruleDlg.Close();

        // Render QuickAccessWindow with ranked candidates
        quickWin = new QuickAccessWindow(controller, new CapturedWindowTarget
        {
            WindowHandle = 1001,
            FocusHandle = 1002,
            Context = sampleCtx
        });
        quickWin.Show();
        Dispatcher.UIThread.RunJobs();
        var presets = Assert.Single(quickWin.GetVisualDescendants().OfType<ComboBox>(),
            combo => combo.IsEffectivelyVisible && combo.Items.Count == 6);
        Assert.Equal(FillPreset.PasswordOnly, presets.SelectedValue);
        Assert.True(ButtonWithLabel(quickWin, "只填密码 ↵").IsEnabled);
        presets.SelectedIndex = 1;
        Assert.True(ButtonWithLabel(quickWin, "填充并登录 ↵").IsEnabled);
        presets.SelectedIndex = 4;
        Assert.True(ButtonWithLabel(quickWin, "只填验证码 ↵").IsEnabled);
        presets.SelectedIndex = 0;
        var more = ButtonWithLabel(quickWin, "更多");
        var menu = Assert.IsType<Flyout>(more.Flyout);
        var menuContents = Assert.IsType<StackPanel>(menu.Content);
        Assert.Contains(menuContents.Children.OfType<CheckBox>(),
            check => Equals(check.Content, "记住此条目（仅本机）"));
        menu.ShowAt(more);
        Dispatcher.UIThread.RunJobs();
        Assert.True(menu.IsOpen);
        menu.Hide();
        Dispatcher.UIThread.RunJobs();
        var quickFrame = CaptureFrame(quickWin);
        Assert.NotNull(quickFrame);
        if (!string.IsNullOrEmpty(previewDir))
        {
            // Headless frame export needs an opaque surface behind the floating panel's shadow.
            quickWin.Background = UiPalette.CanvasBg;
            Dispatcher.UIThread.RunJobs();
            var quickPreview = quickWin.CaptureRenderedFrame();
            Assert.NotNull(quickPreview);
            quickPreview!.Save(Path.Combine(previewDir, "preview-quick-access.png"));
            quickPreview.Save(Path.Combine(previewDir, "zh", "quick-access.png"));
        }
        quickWin.Close();
        Assert.Equal(FillPreset.PasswordOnly, prefs.EffectiveDefaultFillPreset);
        Assert.Equal(FillPreset.PasswordOnly, Preferences.Load(tempSettings).EffectiveDefaultFillPreset);

        WardType.Core.Localization.I18n.Configure(WardType.Core.Localization.I18n.JaJpCode);
        var japaneseQuick = new QuickAccessWindow(controller, new CapturedWindowTarget { Context = sampleCtx });
        japaneseQuick.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            string confirmKey = OperatingSystem.IsMacOS() ? "↩" : "Enter";
            Assert.Contains(japaneseQuick.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text?.StartsWith($"{confirmKey} 選んだモードで入力", StringComparison.Ordinal) == true);
        }
        finally
        {
            japaneseQuick.Close();
            WardType.Core.Localization.I18n.Configure(WardType.Core.Localization.I18n.ZhCnCode);
        }

        // Render pure English (en-US) screenshot suite for English README.md
        if (!string.IsNullOrEmpty(previewDir))
        {
            string enDir = Path.Combine(previewDir, "en");
            Directory.CreateDirectory(enDir);
            string enSettings = Path.Combine(Path.GetTempPath(), "vt-ui-prefs-en-" + Guid.NewGuid().ToString("N") + ".json");
            var enPrefs = Preferences.Load(enSettings);
            enPrefs.Language = WardType.Core.Localization.I18n.EnUsCode;
            enPrefs.ThemeMode = "light";
            enPrefs.Save(enSettings);
            var enVault = new InMemoryVault(englishSample: true);
            await enVault.UnlockAsync("demo", CancellationToken.None);
            using var enController = new AppController(PlatformServices.CreateDefault(), enVault, enPrefs);
            await enController.UnlockWithMasterPasswordAsync("demo");

            var enMain = new MainWindow(enController);
            enMain.Show();
            Dispatcher.UIThread.RunJobs();
            enController.ReportStatus("Vault unlocked (2 logins).");
            Dispatcher.UIThread.RunJobs();
            enMain.CaptureRenderedFrame()?.Save(Path.Combine(enDir, "main-vault.png"));

            enMain.SwitchPage(4);
            SaveAboutPreview(enMain, Path.Combine(enDir, "about-updates.png"));

            var enCtx = new WindowContext
            {
                Platform = DesktopPlatform.Windows,
                ExecutablePath = @"C:\Program Files\Slack\Slack.exe",
                ExecutableName = "Slack.exe",
                WindowTitle = "Slack - Workspace Sign In"
            };
            var enRuleDlg = new RuleEditorDialog(enController, enCtx);
            enRuleDlg.Show();
            Dispatcher.UIThread.RunJobs();
            enRuleDlg.CaptureRenderedFrame()?.Save(Path.Combine(enDir, "rule-editor.png"));
            enRuleDlg.Close();

            var enQuick = new QuickAccessWindow(enController, new CapturedWindowTarget
            {
                WindowHandle = 2001,
                FocusHandle = 2002,
                Context = enCtx
            });
            enQuick.Background = UiPalette.CanvasBg;
            enQuick.Show();
            Dispatcher.UIThread.RunJobs();
            enQuick.CaptureRenderedFrame()?.Save(Path.Combine(enDir, "quick-access.png"));
            enQuick.Close();

            enMain.RequestRealExit();
            if (File.Exists(enSettings)) File.Delete(enSettings);
            WardType.Core.Localization.I18n.Configure(WardType.Core.Localization.I18n.ZhCnCode, forceNotify: true);
        }

        // Verify official Semi.Avalonia ControlThemes & semantic tokens resolve in both Light & Dark
        var app = Application.Current!;
        foreach (var variant in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
        {
            foreach (string key in new[]
            {
                "SolidButton", "OutlineButton", "BorderlessButton",
                "CardBorder", "TagLabel", "ButtonRadioButton", "RadioButtonGroupBorder",
                "SemiColorPrimary", "SemiColorBackground0", "SemiColorBackground1",
                "SemiColorText0", "SemiColorBorder"
            })
            {
                Assert.True(app.TryFindResource(key, variant, out var res) && res != null,
                    $"Expected Semi.Avalonia resource '{key}' to resolve in {variant} theme.");
            }
        }

        // Render native AccountLoginDialog
        loginDlg = new AccountLoginDialog(controller);
        loginDlg.Show();
        Dispatcher.UIThread.RunJobs();
        var loginFrame = CaptureFrame(loginDlg);
        Assert.NotNull(loginFrame);
        if (!string.IsNullOrEmpty(previewDir))
            loginFrame!.Save(Path.Combine(previewDir, "preview-login.png"));
        loginDlg.Close();

        // Render the read-only third-party notices viewer backed by the embedded assembly resource.
        var noticesDlg = new ThirdPartyNoticesDialog();
        try
        {
            noticesDlg.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(CaptureFrame(noticesDlg));
            var noticesText = Assert.Single(noticesDlg.GetVisualDescendants().OfType<SelectableTextBlock>());
            Assert.False(string.IsNullOrEmpty(noticesText.Text));
        }
        finally
        {
            noticesDlg.Close();
        }

        // Render MainWindow & PasswordGeneratorDialog in Dark Mode + verify redacted diagnostics contain no secrets
        UiPalette.ApplyTheme("dark");
        Assert.True(UiPalette.IsDarkMode);
        Dispatcher.UIThread.RunJobs();
        var darkMainFrame = CaptureFrame(mainWin);
        Assert.NotNull(darkMainFrame);
        if (!string.IsNullOrEmpty(previewDir))
            darkMainFrame!.Save(Path.Combine(previewDir, "preview-main-dark.png"));

        genDlg = new PasswordGeneratorDialog(controller);
        genDlg.Show();
        Dispatcher.UIThread.RunJobs();
        var genFrame = CaptureFrame(genDlg);
        Assert.NotNull(genFrame);
        if (!string.IsNullOrEmpty(previewDir))
            genFrame!.Save(Path.Combine(previewDir, "preview-generator-dark.png"));
        var resultBox = Assert.Single(genDlg.GetVisualDescendants().OfType<TextBox>(), box => box.IsReadOnly);
        var displayedPassword = resultBox.Text;
        Assert.False(string.IsNullOrEmpty(displayedPassword));
        Click(ButtonWithLabel(genDlg, "安全复制"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(displayedPassword, resultBox.Text);
        var generatorClipboard = Assert.IsAssignableFrom<Avalonia.Input.Platform.IClipboard>(genDlg.Clipboard);
        string? copiedPassword = OperatingSystem.IsWindows()
            ? Assert.IsType<string>(Assert.IsAssignableFrom<IDataObject>(
                await generatorClipboard.GetDataAsync(DataFormats.Text)).Get(DataFormats.Text))
            : await generatorClipboard.GetTextAsync();
        Assert.Equal(displayedPassword, copiedPassword);
        await generatorClipboard.ClearAsync();
        genDlg.Close();

        string diag = controller.BuildRedactedDiagnosticReport();
        Assert.Contains("WardType Redacted Diagnostics", diag);
        Assert.DoesNotContain("SuperSecretPassword", diag);
        Assert.DoesNotContain("product@company.com", diag);
        UiPalette.ApplyTheme("light");

        mainWin.SwitchPage(3);
        controller.ReportStatus("status before reopening");
        mainWin.Close();
        Assert.False(mainWin.IsVisible);
        mainWin.ShowFromTray();
        Dispatcher.UIThread.RunJobs();
        Assert.True(mainWin.IsVisible);
        Assert.Equal("status before reopening", controller.LastStatusMessage);
        Assert.Contains(mainWin.GetVisualDescendants().OfType<TextBlock>(),
            text => text.IsEffectivelyVisible && text.Text == "网络与维护");

        mainWin.RequestRealExit();
        mainWin = null;
        }
        finally
        {
            genDlg?.Close();
            loginDlg?.Close();
            quickWin?.Close();
            ruleDlg?.Close();
            mainWin?.RequestRealExit();
            UiPalette.ApplyTheme("light");
            WardType.Core.Localization.I18n.Configure(previousCode, forceNotify: true);
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task SettingsAutoLockComboIncludesNeverLockAndPersistsSelection()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-ui-never-lock-");
        string settingsPath = Path.Combine(dataDirectory.FullName, "settings.json");
        MainWindow? mainWin = null;
        MainWindow? reopenedWin = null;

        try
        {
            var prefs = Preferences.Load(settingsPath);
            prefs.Language = I18n.ZhCnCode;
            prefs.ThemeMode = "light";
            prefs.Save(settingsPath);

            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                new InMemoryVault(),
                prefs,
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");

            mainWin = new MainWindow(controller);
            mainWin.Show();
            Dispatcher.UIThread.RunJobs();
            mainWin.SwitchPage(3);
            Dispatcher.UIThread.RunJobs();

            ComboBox FindAutoLockCombo(Window window) => Assert.Single(
                window.GetVisualDescendants().OfType<ComboBox>(),
                combo => combo.IsEffectivelyVisible &&
                         combo.Items.Cast<object?>().Any(item =>
                             Equals(item?.ToString(), I18n.Get("security.auto_lock.only_on_system_lock_or_sleep"))));

            var autoLockCombo = FindAutoLockCombo(mainWin);
            Assert.Equal(7, autoLockCombo.Items.Count);
            Assert.Equal(I18n.Get("security.auto_lock.never"), autoLockCombo.Items[6]?.ToString());

            autoLockCombo.SelectedIndex = 6;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Preferences.AutoLockNever, controller.Preferences.AutoLockMinutes);
            Assert.True(controller.Preferences.IsNeverLockEnabled);
            Assert.Equal(Preferences.AutoLockNever, Preferences.Load(settingsPath).AutoLockMinutes);

            mainWin.RequestRealExit();
            mainWin = null;

            var reloadedPrefs = Preferences.Load(settingsPath);
            using var reopenedController = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                new InMemoryVault(),
                reloadedPrefs,
                customDataDirectory: dataDirectory.FullName);
            await reopenedController.UnlockWithMasterPasswordAsync("demo");

            reopenedWin = new MainWindow(reopenedController);
            reopenedWin.Show();
            Dispatcher.UIThread.RunJobs();
            reopenedWin.SwitchPage(3);
            Dispatcher.UIThread.RunJobs();

            var reopenedCombo = FindAutoLockCombo(reopenedWin);
            Assert.Equal(6, reopenedCombo.SelectedIndex);
        }
        finally
        {
            mainWin?.RequestRealExit();
            reopenedWin?.RequestRealExit();
            try { dataDirectory.Delete(recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public void Changelog_Keeps_The_Requested_Release_When_The_List_Is_Replaced()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-changelog-swap-");
        string previousCode = I18n.ConfiguredCode;
        MainWindow? main = null;
        try
        {
            I18n.Configure(I18n.ZhCnCode, forceNotify: true);
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                new InMemoryVault(),
                new Preferences { Language = I18n.ZhCnCode },
                customDataDirectory: dataDirectory.FullName);

            main = new MainWindow(controller);
            main.Show();
            Dispatcher.UIThread.RunJobs();
            main.SwitchPage(4);
            Dispatcher.UIThread.RunJobs();

            static AppReleaseInfo Release(string tag, string body, int daysAgo) => new(
                tag, Version.Parse(tag.TrimStart('v')), $"WardType {tag}", body,
                $"https://github.com/test-owner/wardtype-builds/releases/tag/{tag}",
                DateTimeOffset.UtcNow.AddDays(-daysAgo), false, false, Array.Empty<AppUpdateAsset>(), null);

            // First load: the combo ends up holding v1.0.1.
            main.SetChangelogReleasesForTest([Release("v1.0.1", "Body 1", 0), Release("v1.0.0", "Body 0", 7)], "v1.0.1");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("v1.0.1", main.SelectedChangelogTagForTest);

            // Second load replaces the list without v1.0.1 and asks for v1.0.0. The combo still holds the
            // previous item, and looking that up in the new list used to fall back to the newest release.
            main.SetChangelogReleasesForTest([Release("v1.1.0", "Body 2", -1), Release("v1.0.0", "Body 0", 7)], "v1.0.0");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("v1.0.0", main.SelectedChangelogTagForTest);
        }
        finally
        {
            main?.RequestRealExit();
            I18n.Configure(previousCode, forceNotify: true);
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task AboutChangelogSwitchesDisplayedLanguageWithUiLocaleAndKeepsSelectedRelease()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-about-lang-");
        string previousCode = I18n.ConfiguredCode;
        MainWindow? mainWin = null;
        try
        {
            string settingsPath = Path.Combine(dataDirectory.FullName, "settings.json");
            var prefs = Preferences.Load(settingsPath);
            prefs.Language = I18n.ZhCnCode;
            prefs.ThemeMode = "light";
            prefs.Save(settingsPath);

            I18n.Configure(I18n.ZhCnCode, forceNotify: true);
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                new InMemoryVault(),
                prefs,
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");

            mainWin = new MainWindow(controller);
            mainWin.Show();
            Dispatcher.UIThread.RunJobs();
            mainWin.SwitchPage(4);
            Dispatcher.UIThread.RunJobs();

            const string bilingualBody = """
                ## English

                ### ✨ New Features
                - Added localized release note view.

                ---

                ## 简体中文

                ### ✨ 新增功能
                - 支持按界面语言区分展示更新日志。
                """;

            var releases = new AppReleaseInfo[]
            {
                new("v1.1.0", new Version(1, 1, 0), "WardType v1.1.0", "Latest single-language release",
                    "https://github.com/test-owner/wardtype-builds/releases/tag/v1.1.0",
                    DateTimeOffset.UtcNow, false, false, Array.Empty<AppUpdateAsset>(), null),
                new("v1.0.0", new Version(1, 0, 0), "WardType v1.0.0", bilingualBody,
                    "https://github.com/test-owner/wardtype-builds/releases/tag/v1.0.0",
                    DateTimeOffset.UtcNow.AddDays(-7), false, false, Array.Empty<AppUpdateAsset>(), null)
            };

            mainWin.SetChangelogReleasesForTest(releases, "v1.0.0");
            Dispatcher.UIThread.RunJobs();

            void AssertChineseDisplayed()
            {
                Assert.Equal("v1.0.0", mainWin.SelectedChangelogTagForTest);
                var texts = mainWin.GetRenderedChangelogTextsForTest();
                Assert.Contains("✨ 新增功能", texts);
                Assert.Contains("支持按界面语言区分展示更新日志。", texts);
                Assert.DoesNotContain("简体中文", texts);
                Assert.DoesNotContain("English", texts);
                Assert.DoesNotContain("✨ New Features", texts);
                Assert.DoesNotContain("Added localized release note view.", texts);
            }

            void AssertEnglishDisplayed()
            {
                Assert.Equal("v1.0.0", mainWin.SelectedChangelogTagForTest);
                var texts = mainWin.GetRenderedChangelogTextsForTest();
                Assert.Contains("✨ New Features", texts);
                Assert.Contains("Added localized release note view.", texts);
                Assert.DoesNotContain("English", texts);
                Assert.DoesNotContain("简体中文", texts);
                Assert.DoesNotContain("✨ 新增功能", texts);
                Assert.DoesNotContain("支持按界面语言区分展示更新日志。", texts);
            }

            AssertChineseDisplayed();

            I18n.Configure(I18n.ZhTwCode, forceNotify: true);
            Dispatcher.UIThread.RunJobs();
            AssertChineseDisplayed();

            I18n.Configure(I18n.EnUsCode, forceNotify: true);
            Dispatcher.UIThread.RunJobs();
            AssertEnglishDisplayed();

            I18n.Configure(I18n.JaJpCode, forceNotify: true);
            Dispatcher.UIThread.RunJobs();
            AssertEnglishDisplayed();
        }
        finally
        {
            mainWin?.RequestRealExit();
            I18n.Configure(previousCode, forceNotify: true);
            try { dataDirectory.Delete(recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_Hiding_Clears_Revealed_Secrets_And_LanguageChange_Updates_Tagline()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-hide-lang-");
        string previousCode = I18n.ConfiguredCode;
        MainWindow? mainWin = null;
        try
        {
            I18n.Configure(I18n.EnUsCode, forceNotify: true);
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                new InMemoryVault(englishSample: true),
                new Preferences { Language = I18n.EnUsCode },
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");

            mainWin = new MainWindow(controller);
            mainWin.Show();
            Dispatcher.UIThread.RunJobs();

            // Select the first entry and wait for its inspector to render
            var listBox = mainWin.GetVisualDescendants().OfType<ListBox>().First();
            listBox.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();

            // Reveal the item password via the UI toggle button
            var showBtn = mainWin.GetVisualDescendants().OfType<Button>().First(b =>
                b.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.Text == I18n.Get("vault.show")));
            showBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(mainWin.IsInspectorPasswordVisibleForTest);

            // Simulating user closing to tray hides and clears revealed password
            mainWin.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(mainWin.IsVisible);
            Assert.False(mainWin.IsInspectorPasswordVisibleForTest);

            mainWin.ShowFromTray();
            Dispatcher.UIThread.RunJobs();

            // Switching language updates even the rail tagline text dynamically
            string oldTagline = I18n.Get("navigation.brand_tagline");
            I18n.Configure(I18n.ZhCnCode, forceNotify: true);
            Dispatcher.UIThread.RunJobs();
            string newTagline = I18n.Get("navigation.brand_tagline");
            Assert.NotEqual(oldTagline, newTagline);
            Assert.Contains(mainWin.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == newTagline);
        }
        finally
        {
            mainWin?.RequestRealExit();
            I18n.Configure(previousCode, forceNotify: true);
            try { dataDirectory.Delete(recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task QuickAccessWindow_Closes_Safely_While_CopySelectedSecret_Is_Awaiting_Load()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-qa-copy-");
        try
        {
            var startedLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var vault = new InMemoryVault(englishSample: true)
            {
                BeforeGetLogin = async () =>
                {
                    startedLoad.TrySetResult();
                    await releaseLoad.Task;
                }
            };
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                vault,
                new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            await controller.UnlockWithMasterPasswordAsync("demo");

            var qa = new QuickAccessWindow(controller, new CapturedWindowTarget
            {
                Context = new WindowContext { Platform = DesktopPlatform.Windows, ExecutableName = "Slack.exe" }
            });
            qa.Show();
            Dispatcher.UIThread.RunJobs();

            // Trigger QuickCopyPassword hotkey inside QuickAccessWindow while vault detail lookup pauses
            qa.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.C,
                KeyModifiers = (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift
            });
            await startedLoad.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Close the window mid-await and then release LoadLoginDetailsAsync
            qa.Close();
            releaseLoad.SetResult();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            Assert.False(qa.IsVisible);
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch { }
        }
    }

    private static void SaveAboutPreview(MainWindow window, string path)
    {
        Dispatcher.UIThread.RunJobs();
        foreach (var expander in window.GetVisualDescendants().OfType<Expander>().Where(control => control.IsEffectivelyVisible).ToArray())
            expander.IsExpanded = false;
        foreach (var viewer in window.GetVisualDescendants().OfType<ScrollViewer>().Where(control => control.IsEffectivelyVisible))
            viewer.ScrollToHome();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(true, window.GetVisualDescendants().OfType<TextBox>()
            .Select(box => box.IsEffectivelyVisible && box.Text?.StartsWith("WTM1-", StringComparison.Ordinal) == true));
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame!.Save(path);
    }

    private static PlatformServices CreateRuleTestPlatform(IWindowPlatform windowPlatform)
    {
        var defaults = PlatformServices.CreateDefault();
        return new PlatformServices
        {
            WindowPlatform = windowPlatform,
            AutoTypeInjector = defaults.AutoTypeInjector,
            HotkeyService = defaults.HotkeyService,
            SessionMonitor = defaults.SessionMonitor,
            SignatureVerifier = defaults.SignatureVerifier
        };
    }

    private static Avalonia.Media.Imaging.WriteableBitmap? CaptureFrame(TopLevel window)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            var frame = window.CaptureRenderedFrame();
            if (frame != null) return frame;
        }
        return null;
    }

    private sealed class TestRuleWindowPlatform : IWindowPlatform
    {
        public DesktopPlatform Platform => DesktopPlatform.Windows;
        public int Inspections { get; private set; }
        public IReadOnlyList<InspectedWindowInfo> VisibleWindows { get; init; } = [];
        public bool ReadTitles { get; private set; }

        public IReadOnlyList<InspectedWindowInfo> ListVisibleWindows(bool readTitles, CancellationToken token)
        {
            ReadTitles = readTitles;
            return VisibleWindows;
        }

        public InspectedWindowInfo? InspectWindowAtCursor(ISet<nint>? ignoredWindows = null)
        {
            Inspections++;
            return new InspectedWindowInfo
            {
                Bounds = new DesktopWindowBounds(1500, 60, 450, 350),
                Context = new WindowContext { Platform = Platform, ExecutableName = "hover.exe", WindowTitle = "Hover target" }
            };
        }

        public CapturedWindowTarget? CaptureForegroundTarget(ISet<nint>? ignoredWindows = null) => null;
        public ValueTask<bool> RestoreTargetWindowAsync(CapturedWindowTarget target, nint? pickerWindowHandle, CancellationToken token) =>
            ValueTask.FromResult(false);
    }

    private sealed class InMemoryVault : IVault
    {
        private bool _unlocked;
        private readonly List<LoginDetails> _items = new();
        public Func<Task>? BeforeGetLogin { get; set; }
        public bool ThrowOnSave { get; set; }
        public LoginDetails? LastSaved { get; private set; }
        public List<LoginDetails> Items => _items;

        public InMemoryVault(bool englishSample = false)
        {
            if (englishSample)
            {
                DesktopUriRule.TryParse("wardtype://win/Slack.exe?field=exe", out var er1);
                DesktopUriRule.TryParse("wardtype://win/^Slack.*Sign In?field=title&match=regex", out var er2);
                _items.Add(new LoginDetails
                {
                    Id = "1",
                    Name = "Slack Enterprise",
                    Username = "product@company.com",
                    Password = "SuperSecretPassword!2026",
                    Totp = "JBSWY3DPEHPK3PXP",
                    Favorite = true,
                    FolderId = "f1",
                    FolderName = "Work Apps",
                    WebsiteUris = new List<VaultUriEntry> { new("https://company.slack.com", 0) },
                    DesktopRules = new List<DesktopUriRule> { er1!, er2! },
                    CustomFields = new List<CustomFieldEntry> { new("TenantCode", "US-001", 0), new("PinCode", "8899", 1) },
                    Notes = "Primary corporate workspace account"
                });
                _items.Add(new LoginDetails
                {
                    Id = "2",
                    Name = "Steam Desktop",
                    Username = "gamer_pro",
                    Password = "SteamPass#99",
                    Totp = "steam://JBSWY3DPEHPK3PXP"
                });
                return;
            }

            DesktopUriRule.TryParse("wardtype://win/WeChat.exe?field=exe", out var r1);
            DesktopUriRule.TryParse("wardtype://win/^微信.*?field=title&match=regex", out var r2);
            _items.Add(new LoginDetails
            {
                Id = "1",
                Name = "企业微信 / WeChat",
                Username = "product@company.com",
                Password = "SuperSecretPassword!2026",
                Totp = "JBSWY3DPEHPK3PXP",
                Favorite = true,
                FolderId = "f1",
                FolderName = "Work Apps",
                WebsiteUris = new List<VaultUriEntry> { new("https://work.weixin.qq.com", 0) },
                DesktopRules = new List<DesktopUriRule> { r1!, r2! },
                CustomFields = new List<CustomFieldEntry> { new("TenantCode", "CN-001", 0), new("PinCode", "8899", 1) },
                Notes = "内部办公主账号"
            });
            _items.Add(new LoginDetails
            {
                Id = "2",
                Name = "Steam Desktop",
                Username = "gamer_pro",
                Password = "SteamPass#99",
                Totp = "steam://JBSWY3DPEHPK3PXP"
            });
        }

        public bool Unlocked => _unlocked;
        public void Lock() => _unlocked = false;
        public string? ExportSessionKey() => _unlocked ? "mem_session" : null;
        public Task<VaultStatus> StatusAsync(CancellationToken token) => Task.FromResult(VaultStatus.SignedIn);
        public Task SetServerAsync(string server, CancellationToken token) => Task.CompletedTask;
        public Task SignInAsync(CancellationToken token) => Task.CompletedTask;
        public Task SignInAndUnlockWithPasswordAsync(string email, string masterPassword, string? totpCode, CancellationToken token) { _unlocked = true; return Task.CompletedTask; }
        public Task SignInAndUnlockWithApiKeyAsync(string clientId, string clientSecret, string masterPassword, CancellationToken token) { _unlocked = true; return Task.CompletedTask; }
        public Task UnlockAsync(string masterPassword, CancellationToken token) { _unlocked = true; return Task.CompletedTask; }
        public Task UnlockWithSessionAsync(string sessionKey, CancellationToken token) { _unlocked = true; return Task.CompletedTask; }
        public Task LogoutAsync(CancellationToken token) { _unlocked = false; return Task.CompletedTask; }
        public Task SyncAsync(CancellationToken token) => Task.CompletedTask;
        public Task<List<LoginSummary>> ListAsync(CancellationToken token) =>
            Task.FromResult(_items.Select(x => new LoginSummary
            {
                Id = x.Id!,
                Name = x.Name,
                Username = x.Username,
                HasPassword = true,
                HasTotp = !string.IsNullOrEmpty(x.Totp),
                Favorite = x.Favorite,
                WebsiteUris = x.WebsiteUris,
                DesktopRules = x.DesktopRules
            }).ToList());
        public async Task<LoginDetails> GetLoginAsync(string id, CancellationToken token)
        {
            if (BeforeGetLogin != null)
                await BeforeGetLogin();
            return _items.First(x => x.Id == id);
        }
        public Task<string> GetTotpAsync(string id, CancellationToken token) => Task.FromResult("123456");
        public Task<LoginDetails> SaveAsync(string? id, LoginDetails details, string? expectedRevisionDate, CancellationToken token)
        {
            if (ThrowOnSave)
                throw new WardType.Core.Models.VaultException("Simulated save failure.");
            LastSaved = details;
            return Task.FromResult(details);
        }
        public Task<LoginDetails> MutateDesktopRulesAsync(string id, IReadOnlyList<DesktopUriRule> rulesToAdd, IReadOnlyList<string> rawUrisToRemove, CancellationToken token) =>
            Task.FromResult(_items.First(x => x.Id == id));
        public Task TrashAsync(string id, CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
    }

    [AvaloniaFact]
    public void MainWindow_CorePage_Syncs_FastMode_Toggle_From_Preferences()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-core-toggle-");
        try
        {
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                new InMemoryVault(),
                new Preferences { UsePrivateCliPipe = true },
                customDataDirectory: dataDirectory.FullName);
            var main = new MainWindow(controller);
            try
            {
                main.Show();
                main.SwitchPage(1);
                Dispatcher.UIThread.RunJobs();
                var toggle = Assert.Single(main.GetVisualDescendants().OfType<ToggleSwitch>());
                Assert.True(toggle.IsChecked);
            }
            finally
            {
                main.RequestRealExit();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task EntryEditorDialog_TracksNewWebsiteDirty_And_RetainsPendingUriOnFailedSave()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-entry-dirty-");
        try
        {
            var vault = new InMemoryVault { ThrowOnSave = true };
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                vault,
                new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));
            var details = await controller.LoadLoginDetailsAsync(controller.PrimaryAccount!.Id, "1");
            Assert.NotNull(details);

            var dialog = new EntryEditorDialog(controller, details);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                Assert.False(dialog.HasUnsavedEdits);

                var websiteBox = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(),
                    box => box.Watermark == "https://example.com/login");
                websiteBox.Text = "https://pending.example.org";
                Dispatcher.UIThread.RunJobs();
                Assert.True(dialog.HasUnsavedEdits);

                var saveBtn = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                    btn => btn.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("entry.save_item")));
                saveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();

                Assert.True(dialog.IsVisible);
                Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.IsEffectivelyVisible && t.Text == "https://pending.example.org");
            }
            finally
            {
                dialog.Close();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public void RuleEditorDialog_Allows_Downgrading_Existing_Pro_Rule_Under_Free()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-rule-downgrade-");
        try
        {
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                new InMemoryVault(),
                new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            Assert.False(controller.IsProActive);

            Assert.True(DesktopUriRule.TryParse("wardtype://win/^notepad?field=title&match=regex", out var existing));
            var dialog = new RuleEditorDialog(controller, existingRule: existing);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                var saveBtn = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                    btn => btn.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("rules.save_desktop_rule")));
                Assert.False(saveBtn.IsEnabled);

                var exactRadio = Assert.Single(dialog.GetVisualDescendants().OfType<RadioButton>(),
                    r => Equals(r.Content, I18n.Get("rules.exact_match_recommended")) ||
                         r.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("rules.exact_match_recommended")));
                exactRadio.IsChecked = true;
                Dispatcher.UIThread.RunJobs();

                Assert.True(saveBtn.IsEnabled);
            }
            finally
            {
                dialog.Close();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task QuickAccessWindow_DoubleTap_Only_Fills_Clicked_Item()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-qa-dbltap-");
        try
        {
            int fillLookups = 0;
            var vault = new InMemoryVault();
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                vault,
                new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));
            vault.BeforeGetLogin = () =>
            {
                fillLookups++;
                return Task.CompletedTask;
            };

            var qa = new QuickAccessWindow(controller, new CapturedWindowTarget
            {
                WindowHandle = 42,
                Context = new WindowContext { AppName = "App", WindowTitle = "Sign In" }
            });
            try
            {
                qa.Show();
                Dispatcher.UIThread.RunJobs();

                var list = Assert.Single(qa.GetVisualDescendants().OfType<ListBox>());
                Assert.True(list.ItemCount >= 2);
                int initialIndex = list.SelectedIndex;

                // Double-tapping empty list background must not trigger fill or change selection.
                await qa.HandleCandidateDoubleTappedAsync(list);
                Dispatcher.UIThread.RunJobs();
                Assert.True(qa.IsVisible);
                Assert.Equal(initialIndex, list.SelectedIndex);
                Assert.Equal(0, fillLookups);

                // Double-tapping inside the second row selects it and triggers the Enter fill flow.
                var secondContainer = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
                var rowText = Assert.IsAssignableFrom<TextBlock>(secondContainer.GetVisualDescendants().OfType<TextBlock>().First());

                await qa.HandleCandidateDoubleTappedAsync(rowText);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(1, list.SelectedIndex);
                Assert.Equal(1, fillLookups);
            }
            finally
            {
                qa.Close();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task QuickAccessWindow_OpenMainButton_Closes_Panel_And_Requests_Main_Window()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-qa-open-main-");
        try
        {
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                new InMemoryVault(),
                new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));

            var qa = new QuickAccessWindow(controller, new CapturedWindowTarget
            {
                WindowHandle = 42,
                Context = new WindowContext { AppName = "Browser", ExecutableName = "chrome.exe", WindowTitle = "Login" }
            });
            try
            {
                int openCount = 0;
                qa.OpenMainWindowRequested += () => openCount++;
                qa.Show();
                Dispatcher.UIThread.RunJobs();

                var escBtn = Assert.Single(qa.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Esc"));
                var openMainBtn = Assert.Single(qa.GetVisualDescendants().OfType<Button>(),
                    b => AutomationProperties.GetName(b) == I18n.Get("tray.open_wardtype"));

                Assert.Same(escBtn.Parent, openMainBtn.Parent);
                Assert.True(Grid.GetColumn(openMainBtn) < Grid.GetColumn(escBtn));

                openMainBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(1, openCount);
                Assert.False(qa.IsVisible);
            }
            finally
            {
                qa.Close();
            }

            // Locked state must still expose the open-main button and close the panel cleanly.
            controller.LockVault();
            var lockedQa = new QuickAccessWindow(controller, new CapturedWindowTarget
            {
                WindowHandle = 42,
                Context = new WindowContext { AppName = "Notepad", ExecutableName = "notepad.exe", WindowTitle = "Doc" }
            });
            try
            {
                int lockedOpenCount = 0;
                lockedQa.OpenMainWindowRequested += () => lockedOpenCount++;
                lockedQa.Show();
                Dispatcher.UIThread.RunJobs();

                var lockedOpenBtn = Assert.Single(lockedQa.GetVisualDescendants().OfType<Button>(),
                    b => AutomationProperties.GetName(b) == I18n.Get("tray.open_wardtype"));
                Assert.True(lockedOpenBtn.IsEffectivelyVisible);
                lockedOpenBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(1, lockedOpenCount);
                Assert.False(lockedQa.IsVisible);
            }
            finally
            {
                lockedQa.Close();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_Inspector_AssociatedUris_Render_Selectable_Copy_And_SafeOpen()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-inspector-uri-");
        try
        {
            var vault = new InMemoryVault();
            vault.Items[0].WebsiteUris = new List<VaultUriEntry>
            {
                new("https://example.com/login", 0),
                new("androidapp://com.example.app", 0)
            };
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                vault,
                new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));

            var main = new MainWindow(controller);
            try
            {
                main.Show();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();

                var httpsText = Assert.Single(main.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.Text == "https://example.com/login");
                var appText = Assert.Single(main.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.Text == "androidapp://com.example.app");

                var httpsRow = Assert.IsType<Grid>(httpsText.Parent);
                var appRow = Assert.IsType<Grid>(appText.Parent);

                var copyBtn = Assert.Single(httpsRow.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("vault.copy")));
                var openHttpsBtn = Assert.Single(httpsRow.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("vault.open_in_browser")));
                var openAppBtn = Assert.Single(appRow.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("vault.open_in_browser")));

                Assert.True(copyBtn.IsEnabled);
                Assert.True(openHttpsBtn.IsEnabled);
                Assert.False(openAppBtn.IsEnabled);

                copyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();

                Assert.NotNull(main.Clipboard);
                Assert.Equal("https://example.com/login", await main.Clipboard!.GetTextAsync());

                // Verify manual selection works in the non-editing inspector view.
                httpsText.SelectionStart = 8;
                httpsText.SelectionEnd = 19;
                Assert.Equal("example.com", httpsText.SelectedText);

                // Non-http bare host must also keep Open disabled.
                vault.Items[0].WebsiteUris = new List<VaultUriEntry> { new("example.com", 0) };
                main.Show();
                await controller.SyncVaultAsync();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
                var bareText = Assert.Single(main.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.Text == "example.com");
                var bareRow = Assert.IsType<Grid>(bareText.Parent);
                var bareOpenBtn = Assert.Single(bareRow.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("vault.open_in_browser")));
                Assert.False(bareOpenBtn.IsEnabled);
            }
            finally
            {
                main.RequestRealExit();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task EntryEditorDialog_WebsiteUri_Selectable_And_InlineEditable_PreservesMatch()
    {
        var dataDirectory = Directory.CreateTempSubdirectory("wt-entry-edit-uri-");
        try
        {
            var vault = new InMemoryVault();
            vault.Items[0].WebsiteUris = new List<VaultUriEntry>
            {
                new("https://old.example.com/login", Match: 2)
            };
            using var controller = new AppController(
                CreateRuleTestPlatform(new TestRuleWindowPlatform()),
                vault,
                new Preferences(),
                customDataDirectory: dataDirectory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));
            var details = await controller.LoadLoginDetailsAsync(controller.PrimaryAccount!.Id, "1");
            Assert.NotNull(details);

            var dialog = new EntryEditorDialog(controller, details);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                // Non-editing state must use SelectableTextBlock so users can manually select & copy.
                var uriText = Assert.Single(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.Text == "https://old.example.com/login");
                uriText.SelectionStart = 8;
                uriText.SelectionEnd = 23;
                Assert.Equal("old.example.com", uriText.SelectedText);
                var uriRow = Assert.IsType<Grid>(uriText.Parent);

                var editBtn = Assert.Single(uriRow.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("common.edit")));
                editBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                var editBox = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(),
                    b => b.Text == "https://old.example.com/login");

                // Inline Cancel discards edits without marking the entry dirty.
                editBox.Text = "https://canceled.example.com";
                var cancelWebBtn = Assert.Single(((Grid)editBox.Parent!).GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("common.cancel")));
                cancelWebBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.False(dialog.HasUnsavedEdits);
                uriText = Assert.Single(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.Text == "https://old.example.com/login");

                // Pressing Escape inside the inline URL editor must only exit inline editing.
                uriRow = Assert.IsType<Grid>(uriText.Parent);
                editBtn = Assert.Single(uriRow.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("common.edit")));
                editBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                editBox = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(),
                    b => b.Text == "https://old.example.com/login");
                editBox.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.Escape
                });
                Dispatcher.UIThread.RunJobs();

                Assert.True(dialog.IsVisible);
                uriText = Assert.Single(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.Text == "https://old.example.com/login");

                // Empty inline Save refuses to overwrite the existing URL.
                uriRow = Assert.IsType<Grid>(uriText.Parent);
                editBtn = Assert.Single(uriRow.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("common.edit")));
                editBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                editBox = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(),
                    b => b.Text == "https://old.example.com/login");
                editBox.Text = "   ";
                var saveWebBtn = Assert.Single(((Grid)editBox.Parent!).GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("common.save")));
                saveWebBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(dialog.GetVisualDescendants().OfType<TextBox>(), b => b.Text == "   ");

                // Pressing Enter commits the inline edit and marks the dialog dirty.
                editBox.Text = "https://enter.example.com/login";
                editBox.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.Enter
                });
                Dispatcher.UIThread.RunJobs();
                Assert.True(dialog.HasUnsavedEdits);
                uriText = Assert.Single(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(),
                    t => t.Text == "https://enter.example.com/login");

                // Edit again and click outer Save directly to ensure active inline edits commit and preserve Match.
                uriRow = Assert.IsType<Grid>(uriText.Parent);
                editBtn = Assert.Single(uriRow.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("common.edit")));
                editBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                editBox = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(),
                    b => b.Text == "https://enter.example.com/login");
                editBox.Text = "https://new.example.com/login";
                Dispatcher.UIThread.RunJobs();

                var saveBtn = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                    b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == I18n.Get("entry.save_item")));
                saveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();

                Assert.NotNull(vault.LastSaved);
                var savedUri = Assert.Single(vault.LastSaved!.WebsiteUris);
                Assert.Equal("https://new.example.com/login", savedUri.Uri);
                Assert.Equal(2, savedUri.Match);
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
            }
        }
        finally
        {
            try { dataDirectory.Delete(recursive: true); } catch (IOException) { }
        }
    }
}
