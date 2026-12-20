using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WardType.App.Platform;
using WardType.App.Services;
using WardType.App.Views;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using WardType.Core.Security;
using Xunit;

namespace WardType.Tests;

[Collection("GlobalI18n")]
public sealed class MultiAccountVaultTests
{
    [AvaloniaFact]
    public async Task QuickAccessEnterShowsFocusFailureAndCanRetry()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-fill-retry-");
        try
        {
            var restoreFocus = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var windowPlatform = new DummyWindowPlatform { PendingFocus = restoreFocus.Task };
            var injector = new DummyAutoTypeInjector();
            var vault = new InMemoryTestVault("synthetic", "session", new()
            {
                new() { Id = "item", Name = "Example", Username = "demo" }
            });
            var preferences = new Preferences { DefaultFillPreset = FillPreset.UsernameOnly };
            using var controller = new AppController(CreateTestPlatform(injector, windowPlatform), vault, preferences,
                customDataDirectory: directory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));

            var picker = new QuickAccessWindow(controller, new CapturedWindowTarget
            {
                Context = new WindowContext { Platform = DesktopPlatform.MacOS, AppName = "Test Target" }
            });
            var completions = new List<bool>();
            picker.FillCompleted += (_, copied) => completions.Add(copied);
            picker.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var search = Assert.Single(picker.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible);
                void PressEnter()
                {
                    var enter = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
                    search.RaiseEvent(enter);
                    Assert.True(enter.Handled);
                }

                PressEnter();
                Assert.Equal(0, picker.Opacity);
                Assert.Empty(injector.Steps);
                restoreFocus.SetResult(false);
                for (int i = 0; i < 100 && picker.Opacity == 0; i++)
                    await Task.Delay(20);
                Assert.True(picker.IsVisible);
                Assert.Equal(1, picker.Opacity);
                Assert.Empty(injector.Steps);
                Assert.Empty(completions);
                Assert.Contains(picker.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible &&
                    text.Text == I18n.Get("vault.could_not_restore_focus_target_window_click_input"));

                windowPlatform.PendingFocus = null;
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                picker.Closed += (_, _) => closed.TrySetResult();
                PressEnter();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.Equal("demo", Assert.IsType<TextAutoTypeStep>(Assert.Single(injector.Steps)).Value);
                Assert.False(Assert.Single(completions));
            }
            finally
            {
                if (picker.IsVisible) picker.Close();
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task QuickAccessEnterClosesPickerAndReportsFailureWhenTypingAlreadyStarted()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-fill-partial-");
        try
        {
            var injector = new DummyAutoTypeInjector { FailAfterTyping = true };
            var vault = new InMemoryTestVault("synthetic", "session", new()
            {
                new() { Id = "item", Name = "Example", Username = "demo" }
            });
            var preferences = new Preferences { DefaultFillPreset = FillPreset.UsernameOnly };
            using var controller = new AppController(CreateTestPlatform(injector, new DummyWindowPlatform()), vault, preferences,
                customDataDirectory: directory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));

            var picker = new QuickAccessWindow(controller, new CapturedWindowTarget
            {
                Context = new WindowContext { Platform = DesktopPlatform.Windows, AppName = "Test Target" }
            });
            var failures = new List<string>();
            picker.FillFailed += (_, message) => failures.Add(message);
            picker.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var search = Assert.Single(picker.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible);
                search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                picker.Closed += (_, _) => closed.TrySetResult();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.True(controller.LastAutoTypeStartedTyping);
                Assert.False(picker.IsVisible);
                Assert.Equal("typed then aborted", Assert.Single(failures));
            }
            finally
            {
                if (picker.IsVisible) picker.Close();
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task QuickAccessInlineUnlockFailureKeepsRealErrorMessageVisible()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-quick-unlock-error-");
        try
        {
            var vault = new InMemoryTestVault("synthetic", "session", new());
            using var controller = new AppController(CreateTestPlatform(), vault,
                new Preferences { Language = "en-US" }, customDataDirectory: directory.FullName);
            await controller.InitializeStatusAsync();

            var picker = new QuickAccessWindow(controller, new CapturedWindowTarget
            {
                Context = new WindowContext { Platform = DesktopPlatform.Windows, AppName = "Test Target" }
            });
            picker.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var unlockBox = Assert.Single(picker.GetVisualDescendants().OfType<TextBox>(),
                    box => box.IsEffectivelyVisible && box.PasswordChar == '●');
                unlockBox.Text = "wrong password";
                unlockBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                for (int i = 0; i < 100 && !string.IsNullOrEmpty(unlockBox.Text); i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(string.Empty, unlockBox.Text);
                Assert.Contains(picker.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == "Invalid master password.");
            }
            finally
            {
                if (picker.IsVisible) picker.Close();
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ClearQuickPinReturnsFalseAndReportsErrorWhenFileCannotBeDeleted()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-clear-pin-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "quick-pin.bin"));
            using var controller = new AppController(CreateTestPlatform(),
                new InMemoryTestVault("synthetic", "session", new()),
                new Preferences { Language = "en-US" }, customDataDirectory: directory.FullName);

            Assert.False(controller.ClearQuickPin());
            Assert.Equal(I18n.Get("vault.could_not_clear_local_quick_pin_file_check"), controller.LastStatusMessage);
        }
        finally { directory.Delete(recursive: true); }
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task ResetApplicationIsRefusedWhileAccountOperationIsInFlight()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-reset-busy-");
        try
        {
            var vault = new InMemoryTestVault("synthetic", "session", new());
            using var controller = new AppController(CreateTestPlatform(), vault,
                new Preferences { Language = "en-US" }, customDataDirectory: directory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));

            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vault.BeforeSync = async ct => await release.Task.WaitAsync(ct);
            var syncTask = controller.SyncVaultAsync();
            Assert.True(controller.IsBusy);

            await controller.ResetApplicationAsync(deleteDownloadedCores: false);

            Assert.Equal(I18n.Get("accounts.vault_busy_another_operation_retry_auto_type_shortly"),
                controller.LastStatusMessage);
            Assert.Single(controller.Accounts);
            Assert.True(controller.IsUnlocked);
            release.SetResult();
            await syncTask;
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task SavePreferencesReportsErrorWhenSettingsCannotBeWritten()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-save-prefs-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "settings.json"));
            using var controller = new AppController(CreateTestPlatform(),
                new InMemoryTestVault("synthetic", "session", new()),
                new Preferences { Language = "en-US" }, customDataDirectory: directory.FullName);

            Assert.False(controller.SavePreferences());
            Assert.Equal(I18n.Get("settings.could_not_save"), controller.LastStatusMessage);
        }
        finally { directory.Delete(recursive: true); }
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("https://vault.bitwarden.com", true, "https://vault.bitwarden.com")]
    [InlineData("  https://vault.bitwarden.com/  ", true, "https://vault.bitwarden.com")]
    [InlineData("https://vault.example.com/prefix", true, "https://vault.example.com/prefix")]
    [InlineData("http://vault.bitwarden.com", false, "")]
    [InlineData("https://user:pass@vault.bitwarden.com", false, "")]
    [InlineData("https://vault.bitwarden.com/?next=1", false, "")]
    [InlineData("https://vault.bitwarden.com/#section", false, "")]
    [InlineData("", false, "")]
    public void AccountLoginServerUrlValidationRejectsUnsafeComponents(string input, bool expectedValid, string expectedServer)
    {
        Assert.Equal(expectedValid, AccountLoginDialog.TryValidateServerUrl(input, out string server));
        if (expectedValid)
            Assert.Equal(expectedServer, server);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MacAccessibilityRefreshesAndHidesAuthorizationButton(bool checkOnClick)
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-accessibility-");
        try
        {
            bool trusted = false;
            int settingsOpened = 0;
            using var controller = new AppController(CreateTestPlatform(
                checkAccessibility: () => trusted,
                openAccessibility: () => { settingsOpened++; return true; }),
                customPreferences: new Preferences { Language = "en-US" }, customDataDirectory: directory.FullName);
            var window = new MainWindow(controller);
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var authorization = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                    button => button.IsEffectivelyVisible && button.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == I18n.Get("permissions.grant_accessibility")));

                authorization.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, settingsOpened);
                trusted = true;
                if (checkOnClick)
                    authorization.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                    for (int i = 0; i < 40 && authorization.IsVisible; i++)
                        await Task.Delay(100);

                Assert.False(authorization.IsVisible);
                Assert.Equal(1, settingsOpened);
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == I18n.Get("permissions.accessibility_ready"));

                window.SwitchPage(3);
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == I18n.Get("macos.macos_accessibility_permission_granted"));
                Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                    button => button.IsEffectivelyVisible && button.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == I18n.Get("macos.grant_macos_accessibility_permission")));
            }
            finally { window.RequestRealExit(); }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void Preferences_MigrateLegacySingleAccount_MovesVaultAndCredentialsIntoDefaultAccount()
    {
        string tempData = Path.Combine(Path.GetTempPath(), "vt-migrate-" + Guid.NewGuid().ToString("N"));
        try
        {
            string legacyVault = Path.Combine(tempData, "vault");
            Directory.CreateDirectory(legacyVault);
            File.WriteAllText(Path.Combine(legacyVault, "data.json"), "{\"migrated\":true}");
            File.WriteAllBytes(Path.Combine(tempData, "credentials.bin"), new byte[] { 1, 2, 3, 4 });

            Preferences.MigrateLegacySingleAccountIfNeeded(tempData);

            string newVaultFile = Path.Combine(Preferences.GetAccountVaultDirectory(AccountProfile.DefaultAccountId, tempData), "data.json");
            string newCredFile = Path.Combine(Preferences.GetAccountDirectory(AccountProfile.DefaultAccountId, tempData), "credentials.bin");

            Assert.True(File.Exists(newVaultFile));
            Assert.True(File.Exists(newCredFile));
            Assert.False(Directory.Exists(legacyVault));
            Assert.False(File.Exists(Path.Combine(tempData, "credentials.bin")));
        }
        finally
        {
            if (Directory.Exists(tempData)) Directory.Delete(tempData, recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewAccountWithEncryptedSavingSurvivesAnErrorAndCanBeRetried(bool failWhileSaving)
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-form-login-");
        try
        {
            int unlockAttempts = 0;
            string? credentialTempPath = null;
            string connectionError = "Synthetic unlock failure after sign-in.\n" +
                string.Join('\n', Enumerable.Repeat("Synthetic network diagnostic line", 60));
            var vault = new InMemoryTestVault("synthetic", "SESSION_TEST", new())
            {
                SignedIn = false,
                BeforeUnlock = _ =>
                {
                    if (++unlockAttempts == 1)
                    {
                        if (!failWhileSaving)
                            throw new VaultException(connectionError);
                        Directory.CreateDirectory(credentialTempPath!);
                    }
                    return Task.CompletedTask;
                }
            };
            var prefs = new Preferences { Language = "en-US" };
            using var controller = new AppController(CreateTestPlatform(),
                customPreferences: prefs, customVaultFactory: (profile, _) =>
                {
                    credentialTempPath = Path.Combine(Preferences.GetAccountDirectory(profile.Id, directory.FullName),
                        "credentials.bin");
                    return vault;
                }, customDataDirectory: directory.FullName);
            var dialog = new AccountLoginDialog(controller, createNewAccount: true);
            dialog.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var boxes = dialog.GetVisualDescendants().OfType<TextBox>().ToArray();
                Assert.Single(boxes, box => Equals(box.Watermark, "e.g. user.xxxxxxxx-xxxx-...")).Text = "user.test";
                Assert.Single(boxes, box => Equals(box.Watermark, "Paste Personal API Key client_secret")).Text = "synthetic-secret";
                Assert.Single(boxes, box => Equals(box.Watermark, "Enter Bitwarden Master Password")).Text = "synthetic";
                Assert.True(Assert.Single(dialog.GetVisualDescendants().OfType<CheckBox>()).IsChecked);
                var connect = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                    button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Connect & Unlock"));

                connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                string accountId = Assert.Single(controller.AccountProfiles).Id;
                Assert.True(dialog.IsVisible);
                Assert.Equal(VaultStatus.SignedIn, Assert.Single(controller.Accounts).Status);
                Assert.Equal(failWhileSaving, vault.Unlocked);
                string expectedError = failWhileSaving
                    ? "Signed in, but the encrypted login details could not be saved."
                    : "Synthetic unlock failure after sign-in.";
                var errorText = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text?.StartsWith(expectedError, StringComparison.Ordinal) == true);

                if (!failWhileSaving)
                {
                    var errorScroll = errorText.GetVisualAncestors().OfType<ScrollViewer>().First();
                    Assert.True(errorScroll.Extent.Height > errorScroll.Viewport.Height);
                    Assert.True(errorScroll.Bounds.Height <= 104);
                    errorScroll.ScrollToEnd();
                    Assert.True(errorScroll.Offset.Y > 0);

                    var cancel = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                        button => button.Content is TextBlock { Text: "Cancel" });
                    foreach (var button in new[] { connect, cancel })
                    {
                        Assert.True(button.IsEnabled && button.IsEffectivelyVisible);
                        Assert.True(button.TranslatePoint(new Point(0, button.Bounds.Height), dialog) is { } bottom &&
                            bottom.Y <= dialog.Bounds.Height);
                    }
                }

                if (failWhileSaving)
                    Directory.Delete(credentialTempPath!);

                connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.True(dialog.ConnectedSuccessfully);
                Assert.Equal(accountId, dialog.ConnectedAccountId);
                Assert.Equal(accountId, Assert.Single(controller.AccountProfiles).Id);
                var saved = Assert.Single(controller.Accounts).SavedCredentials.TryLoad();
                Assert.NotNull(saved);
                Assert.Equal("user.test", saved.ClientId);
                Assert.Equal("synthetic-secret", saved.ClientSecret);
                Assert.Empty(saved.MasterPassword);
                Assert.Equal(accountId, Assert.Single(Preferences.Load(Path.Combine(directory.FullName, "settings.json")).Accounts).Id);
            }
            finally { dialog.Close(); }
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public void AccountSettingsWriteFailureCanBeRetriedWithoutLeavingAnUnsavedAccount()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-account-settings-");
        try
        {
            var prefs = new Preferences { Language = "en-US" };
            using var controller = new AppController(CreateTestPlatform(), customPreferences: prefs,
                customVaultFactory: (_, _) => new InMemoryTestVault("synthetic", "SESSION_TEST", new()),
                customDataDirectory: directory.FullName);
            string settingsPath = Path.Combine(directory.FullName, "settings.json");
            Directory.CreateDirectory(settingsPath);

            var error = Assert.Throws<VaultException>(() => controller.AddAccountProfile("Test", "https://example.invalid"));
            Assert.StartsWith("Could not save the account settings.", error.Message);
            Assert.Empty(controller.AccountProfiles);
            Assert.Empty(controller.Accounts);

            Directory.Delete(settingsPath);
            var account = controller.AddAccountProfile("Test", "https://example.invalid", "Blue");
            var originalDirMode = !OperatingSystem.IsWindows() ? File.GetUnixFileMode(directory.FullName) : default;
            if (OperatingSystem.IsWindows())
                File.SetAttributes(settingsPath, FileAttributes.ReadOnly);
            else
                File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            try
            {
                Assert.Throws<VaultException>(() => controller.UpdateAccountProfile(account.Id, "Other", "Green", "https://other.invalid"));
            }
            finally
            {
                if (OperatingSystem.IsWindows())
                    File.SetAttributes(settingsPath, FileAttributes.Normal);
                else
                    File.SetUnixFileMode(directory.FullName, originalDirMode);
            }
            Assert.Equal("Test", account.Profile.Label);
            Assert.Equal("Blue", account.Profile.BadgeColor);
            Assert.Equal("https://example.invalid", account.Profile.Server);
            Assert.Equal("https://example.invalid", prefs.Server);
            Assert.Equal(account.Id, Assert.Single(Preferences.Load(Path.Combine(directory.FullName, "settings.json")).Accounts).Id);
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ConnectingWithoutSavingCanRetryAfterCredentialCleanupFails()
    {
        if (!OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory("wardtype-credential-cleanup-");
        try
        {
            const string id = AccountProfile.DefaultAccountId;
            var vault = new InMemoryTestVault("synthetic", "SESSION_TEST", new()) { SignedIn = false };
            var prefs = new Preferences { Language = "en-US", Accounts = [new() { Id = id }] };
            using var controller = new AppController(CreateTestPlatform(), vault, prefs, customDataDirectory: directory.FullName);

            string accountDirectory = Preferences.GetAccountDirectory(id, directory.FullName);
            Directory.CreateDirectory(accountDirectory);
            string credentialPath = Path.Combine(accountDirectory, "credentials.bin");
            File.WriteAllText(credentialPath, "synthetic fixture");

            var credentials = new SavedAccountCredentials
            {
                Mode = AccountLoginMode.Password,
                Email = "test@example.invalid",
                MasterPassword = "synthetic"
            };
            using (File.Open(credentialPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(await controller.ConnectAndUnlockWithFormAsync(id, credentials, null, saveEncryptedLocally: false));
                Assert.False(vault.Unlocked);
                Assert.True(File.Exists(credentialPath));
                Assert.StartsWith("Could not clear saved login information.", controller.LastStatusMessage);
            }

            File.WriteAllText(credentialPath + ".tmp", "synthetic temporary fixture");
            Assert.True(await controller.ConnectAndUnlockWithFormAsync(id, credentials, null, saveEncryptedLocally: false));
            Assert.True(vault.Unlocked);
            Assert.False(File.Exists(credentialPath));
            Assert.False(File.Exists(credentialPath + ".tmp"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task ResetReportsFailureForLockedLocalDataOfAnInactiveAccount()
    {
        if (!OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory("wardtype-reset-cleanup-");
        try
        {
            var prefs = new Preferences
            {
                Language = "en-US",
                Accounts = [new() { Id = AccountProfile.DefaultAccountId }, new() { Id = "inactive" }]
            };
            using var controller = new AppController(CreateTestPlatform(),
                new InMemoryTestVault("synthetic", "SESSION_TEST", new()), prefs, null, directory.FullName, new AppEdition());

            string inactiveDirectory = Preferences.GetAccountDirectory("inactive", directory.FullName);
            Directory.CreateDirectory(inactiveDirectory);
            string credentialPath = Path.Combine(inactiveDirectory, "credentials.bin");
            string legacyPath = Path.Combine(directory.FullName, "credentials.bin");
            File.WriteAllText(credentialPath, "synthetic inactive account fixture");
            File.WriteAllText(legacyPath, "synthetic legacy fixture");

            using (File.Open(credentialPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await controller.ResetApplicationAsync(deleteDownloadedCores: false);

                Assert.StartsWith("Reset could not finish.", controller.LastStatusMessage);
                Assert.False(controller.IsBusy);
                Assert.Equal(2, controller.AccountProfiles.Count);
                Assert.Single(controller.Accounts);
                Assert.True(File.Exists(credentialPath));
                Assert.False(File.Exists(legacyPath));
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void QuickUnlockStore_MultiAccountPin_WrapsAndRestoresMultipleSessions()
    {
        string tempData = Path.Combine(Path.GetTempPath(), "vt-mpin-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempData);
            var store = new QuickUnlockStore(tempData);

            store.EnrollPin("a1b2c3", new Dictionary<string, string>
            {
                ["default"] = "SESSION_PERSONAL_111",
                ["acc-work"] = "SESSION_WORK_222"
            });

            Assert.True(store.HasPinConfigured);
            Assert.Equal(2, store.EnrolledAccountCount);

            var unlocked = store.UnlockAllWithPin("a1b2c3");
            Assert.Equal(2, unlocked.Count);
            Assert.Equal("SESSION_PERSONAL_111", unlocked["default"]);
            Assert.Equal("SESSION_WORK_222", unlocked["acc-work"]);

            // Backward-compatible single-session API returns primary
            Assert.Equal("SESSION_PERSONAL_111", store.UnlockWithPin("a1b2c3"));
        }
        finally
        {
            if (Directory.Exists(tempData)) Directory.Delete(tempData, recursive: true);
        }
    }

    [Fact]
    public void QuickPin_RemovingAnAccountWithoutTheCachedPinClearsTheEnvelope()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-prune-pin-");
        try
        {
            var store = new QuickUnlockStore(directory.FullName);
            store.EnrollPin("a1b2c3", new Dictionary<string, string>
            {
                ["default"] = "SESSION_PERSONAL",
                ["acc-work"] = "SESSION_WORK"
            });
            store.WipeMemoryCache();

            Assert.True(store.TryRemoveAccountEnrollment("acc-work"));
            Assert.False(new QuickUnlockStore(directory.FullName).HasPinConfigured);
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task SystemLockCancelsAnUnlockThatHasNotCompleted()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-lock-");
        try
        {
            var monitor = new DummySessionMonitor();
            var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var vault = new InMemoryTestVault("synthetic", "SESSION_TEST", new())
            {
                BeforeUnlock = token =>
                {
                    started.TrySetResult(token);
                    return Task.Delay(Timeout.Infinite, token);
                }
            };
            using var controller = new AppController(
                customPlatform: new PlatformServices
                {
                    WindowPlatform = new DummyWindowPlatform(),
                    AutoTypeInjector = new DummyAutoTypeInjector(),
                    HotkeyService = new DummyHotkeyService(),
                    SessionMonitor = monitor,
                    SignatureVerifier = null
                },
                customVault: vault,
                customPreferences: new Preferences(),
                customDataDirectory: directory.FullName);

            var unlock = controller.UnlockWithMasterPasswordAsync("synthetic");
            var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(controller.IsUnlocked);
            monitor.LockSession();
            Dispatcher.UIThread.RunJobs();
            Assert.True(token.IsCancellationRequested);
            Assert.False(await unlock.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(controller.IsUnlocked);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void CandidateRanker_MatchesAccountLabelAndCompositeLocalBinding()
    {
        var entries = new[]
        {
            new LoginSummary
            {
                Id = "item-1",
                AccountId = "default",
                AccountLabel = "个人云库",
                AccountBadgeColor = "Blue",
                Name = "GitHub",
                Username = "personal@example.com"
            },
            new LoginSummary
            {
                Id = "item-1", // Same raw item ID in a second vault!
                AccountId = "acc-corp",
                AccountLabel = "公司自建",
                AccountBadgeColor = "Green",
                Name = "GitHub",
                Username = "work@corp.internal"
            }
        };

        var ctx = new WindowContext
        {
            Platform = DesktopPlatform.Windows,
            ExecutablePath = @"C:\Tools\git-gui.exe",
            ExecutableName = "git-gui.exe",
            WindowTitle = "Git GUI"
        };

        var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [ctx.ExecutablePath] = "acc-corp:item-1"
        };

        // Composite binding pins specifically the corporate account item
        var ranked = CandidateRanker.RankAndFilter(entries, ctx, bindings, searchQuery: null);
        Assert.Equal(2, ranked.Count);
        Assert.Equal("acc-corp", ranked[0].Entry.AccountId);
        Assert.Equal(MatchTier.LocalMemory, ranked[0].Tier);
        Assert.Equal("default", ranked[1].Entry.AccountId);
        Assert.Equal(MatchTier.Unmatched, ranked[1].Tier);

        // Search query filters by vault alias ("公司自建")
        var byVault = CandidateRanker.RankAndFilter(entries, ctx, bindings, searchQuery: "公司自建 github");
        Assert.Single(byVault);
        Assert.Equal("acc-corp", byVault[0].Entry.AccountId);
    }

#if WARDTYPE_PRO
    [Fact]
    public async Task AppController_ParallelMultiVault_UnlockPinSyncAndErrorIsolation()
    {
        string tempData = Path.Combine(Path.GetTempPath(), "vt-ctrl-multi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempData);

        var vaultsByAccount = new Dictionary<string, InMemoryTestVault>(StringComparer.OrdinalIgnoreCase);

        var prefs = new Preferences
        {
            Accounts = new List<AccountProfile>
            {
                new() { Id = "default", Label = "个人云库", Server = "https://vault.bitwarden.com", BadgeColor = "Blue" },
                new() { Id = "acc-work", Label = "公司自建", Server = "https://vw.corp.example", BadgeColor = "Green" }
            }
        };
        prefs.Normalize();

        var dummyPlatform = new PlatformServices
        {
            WindowPlatform = new DummyWindowPlatform(),
            AutoTypeInjector = new DummyAutoTypeInjector(),
            HotkeyService = new DummyHotkeyService(),
            SessionMonitor = new DummySessionMonitor(),
            SignatureVerifier = null
        };

        try
        {
            using var signer = new WardType.Pro.Licensing.TestLicenseSigner();
            var edition = new ProEdition(tempData, signer.Verifier);
            using var controller = new AppController(
                customPlatform: dummyPlatform,
                customVault: null,
                customPreferences: prefs,
                customVaultFactory: (profile, _) =>
                {
                    var v = new InMemoryTestVault(
                        expectedMasterPassword: profile.Id == "default" ? "personal-pw" : "corp-pw",
                        sessionToken: "SESSION_" + profile.Id,
                        initialItems: new List<LoginSummary>
                        {
                            new()
                            {
                                Id = "id-" + profile.Id,
                                Name = profile.Id == "default" ? "Steam" : "Jira Corp",
                                Username = profile.Id == "default" ? "me@home.com" : "me@corp.com"
                            }
                        });
                    vaultsByAccount[profile.Id] = v;
                    return v;
                },
                customDataDirectory: tempData,
                edition: edition);

            await controller.InitializeStatusAsync();
            Assert.Single(controller.Accounts);
            Assert.Single(vaultsByAccount);
            Assert.Equal(2, controller.AccountProfiles.Count);
            Assert.Null(controller.ResolveAccountOrPrimary("acc-work"));
            Assert.Throws<VaultException>(() => controller.AddAccountProfile("Extra", "https://example.test"));
            Assert.True(await controller.TryChangeEditionAsync(() => edition.LicenseStore.Activate(signer.CreateKey()).Status == WardType.Pro.Licensing.LicenseStatus.Valid));
            Assert.Equal(2, controller.Accounts.Count);
            Assert.Equal(2, controller.SignedInAccountCount);
            Assert.False(controller.IsUnlocked);

            // 1. Partial unlock: unlock only personal vault using its own Master Password
            Assert.True(await controller.UnlockWithMasterPasswordAsync("personal-pw", "default"));
            Assert.True(controller.IsUnlocked);
            Assert.Equal(1, controller.UnlockedAccountCount);
            Assert.Single(controller.Entries);
            Assert.Equal("个人云库", controller.Entries[0].AccountLabel);

            // 2. Unlock second vault with its own Master Password -> merged view!
            Assert.True(await controller.UnlockWithMasterPasswordAsync("corp-pw", "acc-work"));
            Assert.Equal(2, controller.UnlockedAccountCount);
            Assert.Equal(2, controller.Entries.Count);

            // 3. Enroll single global Quick PIN covering BOTH unlocked vaults
            controller.EnrollQuickPin("2026");
            Assert.Equal(2, controller.QuickUnlock.EnrolledAccountCount);

            // 4. Lock all vaults and unlock BOTH in parallel with one PIN
            controller.LockVault();
            Assert.False(controller.IsUnlocked);
            Assert.Empty(controller.Entries);

            Assert.True(await controller.UnlockWithPinAsync("2026"));
            Assert.Equal(2, controller.UnlockedAccountCount);
            Assert.Equal(2, controller.Entries.Count);

            // 5. Isolation: corporate vault sync throws network error, personal vault still syncs cleanly
            vaultsByAccount["acc-work"].ThrowOnSync = true;
            await controller.SyncVaultAsync();
            Assert.Equal(2, controller.Entries.Count);
            Assert.NotNull(controller.FindAccount("acc-work")!.LastError);
            Assert.Null(controller.FindAccount("default")!.LastError);

            // 6. Routing: save a new item specifically to corporate vault
            var created = await controller.SaveLoginDetailsAsync(
                "acc-work",
                id: null,
                new LoginDetails { AccountId = "acc-work", Name = "GitLab Corp", Username = "dev@corp.com", Password = "secret" },
                expectedRevisionDate: null);
            Assert.NotNull(created);
            Assert.Equal("acc-work", created!.AccountId);
            Assert.Equal(3, controller.Entries.Count);
            Assert.Equal(2, controller.FindAccount("acc-work")!.Entries.Count);
            Assert.Single(controller.FindAccount("default")!.Entries);

            // 7. Auto-refresh Quick PIN when a stale vault is re-unlocked via Master Password:
            // Simulate corporate vault rotating its session token so PIN unlock partially fails for acc-work
            vaultsByAccount["acc-work"].RotateSessionToken("SESSION_acc-work_ROTATED");
            controller.LockVault();
            Assert.True(await controller.UnlockWithPinAsync("2026"));
            Assert.Equal(1, controller.UnlockedAccountCount); // personal unlocked, corp expired

            // User unlocks corp with its master password -> automatically refreshes Quick PIN!
            Assert.True(await controller.UnlockWithMasterPasswordAsync("corp-pw", "acc-work"));
            Assert.Equal(2, controller.UnlockedAccountCount);

            // Lock all and unlock with PIN again -> BOTH vaults unlock cleanly now!
            controller.LockVault();
            Assert.True(await controller.UnlockWithPinAsync("2026"));
            Assert.Equal(2, controller.UnlockedAccountCount);

            // 8. Profile edit persists through Preferences.Save() (verifies Normalize mutates in place!)
            controller.UpdateAccountProfile("acc-work", "研发内网", "Purple");
            Assert.Equal("研发内网", prefs.Accounts.First(a => a.Id == "acc-work").Label);
            Assert.Equal("Purple", prefs.Accounts.First(a => a.Id == "acc-work").BadgeColor);
            // Save again to confirm live AccountSession.Profile is NOT detached by Normalize()
            prefs.Save(Path.Combine(tempData, "settings-check.json"));
            controller.UpdateAccountProfile("acc-work", "研发内网V2", "Orange");
            Assert.Equal("研发内网V2", prefs.Accounts.First(a => a.Id == "acc-work").Label);

            // Downgrading removes the active session, but keeps the profile and stored PIN enrollment.
            Assert.True(await controller.TryChangeEditionAsync(() => edition.LicenseStore.Deactivate().Status == WardType.Pro.Licensing.LicenseStatus.Inactive));
            Assert.Single(controller.Accounts);
            Assert.Equal(2, prefs.Accounts.Count);
            Assert.Equal(2, controller.QuickUnlock.EnrolledAccountCount);
            Assert.Null(controller.FindAccount("acc-work"));
            Assert.True(await controller.TryChangeEditionAsync(() => edition.LicenseStore.Activate(signer.CreateKey()).Status == WardType.Pro.Licensing.LicenseStatus.Valid));
            Assert.Equal(2, controller.Accounts.Count);

            // 9. Remove one account prunes PIN to 1 vault; removing the LAST account succeeds cleanly (0-account state + PIN wiped!)
            await controller.RemoveAccountAsync("acc-work");
            Assert.Single(controller.Accounts);
            Assert.Equal(1, controller.QuickUnlock.EnrolledAccountCount);

            await controller.RemoveAccountAsync("default");
            Assert.Empty(controller.Accounts);
            Assert.False(controller.QuickUnlock.HasPinConfigured);
            Assert.False(controller.IsUnlocked);
        }
        finally
        {
            if (Directory.Exists(tempData)) Directory.Delete(tempData, recursive: true);
        }
    }
#endif

    [AvaloniaFact]
    public async Task FreeKeepsSavedAccountsVisibleAndPromotesTheNextAfterRemoval()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-free-accounts-");
        try
        {
            var prefs = new Preferences
            {
                Language = "en-US",
                Accounts =
                [
                    new() { Id = "default", Label = "Primary test vault" },
                    new() { Id = "second", Label = "Second test vault" },
                    new() { Id = "third", Label = "Third test vault" }
                ],
                Bindings = new() { ["first.exe"] = "default:first", ["second.exe"] = "second:one" }
            };
            string secondData = Preferences.GetAccountDirectory("second", directory.FullName);
            string thirdData = Preferences.GetAccountDirectory("third", directory.FullName);
            Directory.CreateDirectory(secondData);
            Directory.CreateDirectory(thirdData);
            var startedVaults = new List<string>();
            using var controller = new AppController(CreateTestPlatform(), null, prefs, (profile, _) =>
            {
                startedVaults.Add(profile.Id);
                return new InMemoryTestVault("synthetic", "session-" + profile.Id, new())
                {
                    SignedIn = profile.Id == "default" || Directory.Exists(Preferences.GetAccountDirectory(profile.Id, directory.FullName))
                };
            }, directory.FullName, new AppEdition());

            await controller.InitializeStatusAsync();
            Assert.Equal(new[] { "default", "second", "third" }, controller.AccountProfiles.Select(a => a.Id));
            Assert.Equal("default", Assert.Single(controller.Accounts).Id);
            Assert.False(await controller.UnlockWithMasterPasswordAsync("synthetic", "second"));
            Assert.Throws<VaultException>(() => controller.AddAccountProfile("Extra", "https://example.test"));

            var main = new WardType.App.Views.MainWindow(controller);
            main.Show();
            try
            {
                main.SwitchPage(3);
                Dispatcher.UIThread.RunJobs();
                foreach (string theme in new[] { "light", "dark", "system" })
                {
                    WardType.App.UI.UiPalette.ApplyTheme(theme);
                    Dispatcher.UIThread.RunJobs();
                    var tags = main.GetVisualDescendants().OfType<Label>()
                        .Where(label => label.IsEffectivelyVisible).Select(label => label.Content).OfType<string>().ToArray();
                    Assert.Contains("Primary test vault", tags);
                    Assert.Contains("Second test vault", tags);
                    Assert.Contains("Third test vault", tags);
                    Assert.Contains("In Use", tags);
                    Assert.Contains("Inactive", tags);
                }

                Assert.True(await controller.LogoutAccountAsync("second"));
                Assert.False(Directory.Exists(secondData));
                Assert.Contains(controller.AccountProfiles, a => a.Id == "second");
                Assert.DoesNotContain("second.exe", prefs.Bindings.Keys);
                Assert.Contains("first.exe", prefs.Bindings.Keys);
                await controller.RemoveAccountAsync("third");
                Assert.False(Directory.Exists(thirdData));
                Assert.DoesNotContain(controller.AccountProfiles, a => a.Id == "third");
                Assert.Equal(new[] { "default" }, startedVaults);

                Assert.True(await controller.LogoutAccountAsync("default"));
                Assert.Equal("default", controller.PrimaryAccount?.Id);
                await controller.RemoveAccountAsync("default");
                Assert.Equal("second", Assert.Single(controller.Accounts).Id);
                Assert.Equal(VaultStatus.SignedOut, controller.PrimaryAccount?.Status);
                Assert.Equal(new[] { "default", "second" }, startedVaults);
                Assert.Equal("second", Assert.Single(Preferences.Load(Path.Combine(directory.FullName, "settings.json")).Accounts).Id);

                Dispatcher.UIThread.RunJobs();
                var promotedTags = main.GetVisualDescendants().OfType<Label>().Where(label => label.IsEffectivelyVisible)
                    .Select(label => label.Content).OfType<string>();
                Assert.Contains("In Use", promotedTags);
                Assert.DoesNotContain("Inactive", promotedTags);
                Assert.DoesNotContain("Primary test vault", promotedTags);
            }
            finally { main.RequestRealExit(); main.Close(); }
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task AccountLockDiscardsAnInFlightReadAndClosesOnlyItsEditor()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-editor-lock-");
        try
        {
            var personal = new InMemoryTestVault("synthetic", "session", new() { new() { Id = "item", Name = "Test" } });
            using var controller = new AppController(
                CreateTestPlatform(), null,
                new Preferences { Accounts = [new() { Id = "default" }, new() { Id = "other" }] },
                (profile, _) => profile.Id == "default" ? personal : new InMemoryTestVault("synthetic", "other-session", new()),
                directory.FullName, new ParallelTestEdition());
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic", "default"));
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic", "other"));

            var details = await controller.LoadLoginDetailsAsync("default", "item");
            Assert.NotNull(details);
            var owner = new Window();
            owner.Show();
            try
            {
                var editor = new WardType.App.Views.EntryEditorDialog(controller, details);
                var opened = editor.ShowDialog<LoginDetails?>(owner);
                Assert.True(editor.IsVisible);
                var respond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                personal.BeforeRead = () => respond.Task;
                var pending = controller.LoadLoginDetailsAsync("default", "item");
                controller.LockAccount("default");
                respond.SetResult();

                Assert.True(controller.FindAccount("other")!.IsUnlocked);
                Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Null(await opened.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.False(editor.IsVisible);
            }
            finally { owner.Close(); }
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task AutoTypePreemptsBackgroundSyncAndReportsOtherBusyOperations()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-autotype-sync-");
        try
        {
            var vault = new InMemoryTestVault("synthetic", "session", new()
            {
                new() { Id = "item", Name = "Test", Username = "demo" }
            });
            using var controller = new AppController(CreateTestPlatform(), vault, new Preferences(), customDataDirectory: directory.FullName);
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));
            var entry = Assert.Single(controller.Entries);
            var candidate = new RankedCandidate { Entry = entry, Tier = MatchTier.Unmatched };
            Task<AutoTypeResult> Fill() => controller.PerformAutoTypeAsync(new CapturedWindowTarget { Context = new WindowContext() },
                candidate, FillPreset.UsernameOnly, false, null, CancellationToken.None);

            var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            vault.BeforeSync = token =>
            {
                started.SetResult(token);
                return Task.Delay(Timeout.Infinite, token);
            };
            var sync = controller.TrySilentBackgroundSyncAsync();
            var syncToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AutoTypeResult.Completed, await Fill().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(syncToken.IsCancellationRequested);
            await sync.WaitAsync(TimeSpan.FromSeconds(5));

            var operationLock = controller.FindAccount(entry.AccountId)!.OperationLock;
            Assert.True(operationLock.Wait(0));
            try
            {
                string before = controller.LastStatusMessage;
                Assert.Equal(AutoTypeResult.Failed, await Fill());
                Assert.NotEqual(before, controller.LastStatusMessage);
            }
            finally { operationLock.Release(); }
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task FreeAutoTypeUsesBuiltInSequenceWithSavedProCustomization()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-free-autotype-");
        try
        {
            var vault = new InMemoryTestVault("synthetic", "session", new()
            {
                new() { Id = "item", Name = "Test", Username = "demo" }
            });
            var preferences = new Preferences
            {
                DefaultAutoTypeSequence = "{PASSWORD}",
                DefaultFillPreset = FillPreset.FillAndSubmit
            };
            var injector = new DummyAutoTypeInjector();
            var restoration = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var windowPlatform = new DummyWindowPlatform { PendingFocus = restoration.Task };
            using var controller = new AppController(CreateTestPlatform(injector, windowPlatform), vault, preferences,
                customVaultFactory: null, customDataDirectory: directory.FullName, edition: new AppEdition());
            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));

            var target = new CapturedWindowTarget { Context = new WindowContext() };
            var candidate = new RankedCandidate { Entry = Assert.Single(controller.Entries), Tier = MatchTier.Unmatched };
            var blockedFill = controller.PerformAutoTypeAsync(target, candidate, FillPreset.SmartSequence, false, null, CancellationToken.None);
            Assert.False(blockedFill.IsCompleted);
            Assert.Empty(injector.Steps);
            restoration.SetResult(false);
            Assert.Equal(AutoTypeResult.Failed, await blockedFill);
            Assert.Empty(injector.Steps);

            windowPlatform.PendingFocus = null;
            Assert.Equal(AutoTypeResult.Completed,
                await controller.PerformAutoTypeAsync(target, candidate, FillPreset.SmartSequence, false, null, CancellationToken.None));
            Assert.Equal(new SpecialKey[] { SpecialKey.Tab }, injector.Steps.OfType<KeyAutoTypeStep>().Select(step => step.Key));
            Assert.Equal(new[] { "demo", "pw" }, injector.Steps.OfType<TextAutoTypeStep>().Select(step => step.Value));

            Assert.Equal(AutoTypeResult.Completed,
                await controller.PerformAutoTypeAsync(target, candidate, FillPreset.FillAndSubmit, false, null, CancellationToken.None));
            Assert.Equal(new SpecialKey[] { SpecialKey.Tab, SpecialKey.Enter }, injector.Steps.OfType<KeyAutoTypeStep>().Select(step => step.Key));
            Assert.Equal("{PASSWORD}", preferences.DefaultAutoTypeSequence);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task TrashEntryAsync_ReturnsFalse_WhenVaultFails_And_ForegroundWritePreemptsBackgroundSync()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-trash-bg-");
        try
        {
            var entry = new LoginSummary { Id = "item-1", Name = "GitHub", Username = "alice" };
            var vault = new InMemoryTestVault("pw", "SESSION", new List<LoginSummary> { entry })
            {
                ThrowOnTrash = true
            };

            var prefs = new Preferences();
            prefs.Accounts.Add(new AccountProfile { Id = AccountProfile.DefaultAccountId, Label = "alice@example.com" });

            using var controller = new AppController(
                CreateTestPlatform(),
                vault,
                prefs,
                customVaultFactory: (_, _) => vault,
                edition: new ParallelTestEdition(),
                customDataDirectory: directory.FullName);

            Assert.True(await controller.UnlockWithMasterPasswordAsync("pw"));
            Assert.False(await controller.TrashEntryAsync(entry));
            Assert.Single(controller.Entries);

            // Now verify foreground mutation cancels a stuck background sync instead of deadlocking
            var syncStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var syncCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vault.BeforeSync = async token =>
            {
                syncStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    syncCanceled.TrySetResult();
                    throw;
                }
            };

            var bgTask = controller.TrySilentBackgroundSyncAsync();
            await syncStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            vault.ThrowOnTrash = false;
            Assert.True(await controller.TrashEntryAsync(entry));
            await syncCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await bgTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(controller.Entries);
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task BackgroundSync_DoesNotBlock_QuickAccess_Or_Dispose_PriorLifetimeToken_And_SettingsStayIsolated()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-bgsync-qa-");
        try
        {
            var syncStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var syncRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var vault = new InMemoryTestVault("synthetic", "session-1", new()
            {
                new() { Id = "entry-1", Name = "Sample", Username = "alice" }
            })
            {
                BeforeSync = async token =>
                {
                    syncStarted.TrySetResult();
                    await syncRelease.Task.WaitAsync(token);
                }
            };

            var windowPlatform = new DummyWindowPlatform();
            var hotkeys = new DummyHotkeyService();
            var platform = new PlatformServices
            {
                WindowPlatform = windowPlatform,
                AutoTypeInjector = new DummyAutoTypeInjector(),
                HotkeyService = hotkeys,
                SessionMonitor = new DummySessionMonitor(),
                SignatureVerifier = null
            };

            using var controller = new AppController(platform, vault, new Preferences(),
                (_, _) => vault, customDataDirectory: directory.FullName);
            controller.SetPrivateCliMode(false);
            Assert.False(controller.Preferences.UsePrivateCliPipe);
            Assert.True(File.Exists(Path.Combine(directory.FullName, "settings.json")));

            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));
            var session = Assert.Single(controller.Accounts);
            CancellationToken priorToken = session.LifetimeToken;
            controller.LockAccount(session.Id);
            // Linking to a token issued before Lock() must not throw ObjectDisposedException.
            using (CancellationTokenSource.CreateLinkedTokenSource(priorToken)) { }

            Assert.True(await controller.UnlockWithMasterPasswordAsync("synthetic"));
            using var coordinator = new QuickAccessCoordinator(controller, () => nint.Zero, () => false);
            var bgTask = controller.TrySilentBackgroundSyncAsync();
            await syncStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(controller.IsBusy);
            Assert.False(controller.IsForegroundBusy);

            // Global hotkey runs through ShowOrActivate and reaches window capture while background sync is running.
            hotkeys.RaiseHotkey();
            Dispatcher.UIThread.RunJobs();
            Assert.True(windowPlatform.CapturedForeground);
            coordinator.CloseActivePanel();
            Dispatcher.UIThread.RunJobs();

            syncRelease.TrySetResult();
            await bgTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ChangeLanguage_And_ChangeTheme_RollBack_When_SavePreferences_Fails()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-lang-theme-save-fail-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "settings.json"));
            var prefs = new Preferences { Language = "zh-CN", ThemeMode = "system" };
            var vault = new InMemoryTestVault("synthetic", "session", new());
            using var controller = new AppController(CreateTestPlatform(), vault, prefs,
                customDataDirectory: directory.FullName);

            Assert.False(controller.ChangeLanguage("en-US"));
            Assert.Equal("zh-CN", controller.Preferences.Language);
            Assert.Equal(I18n.Get("settings.could_not_save"), controller.LastStatusMessage);

            Assert.False(controller.ChangeTheme("dark"));
            Assert.Equal("system", controller.Preferences.ThemeMode);
            Assert.Equal(I18n.Get("settings.could_not_save"), controller.LastStatusMessage);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static PlatformServices CreateTestPlatform(
        DummyAutoTypeInjector? injector = null,
        DummyWindowPlatform? windowPlatform = null,
        Func<bool>? checkAccessibility = null,
        Func<bool>? openAccessibility = null) => new()
    {
        WindowPlatform = windowPlatform ?? new DummyWindowPlatform(),
        AutoTypeInjector = injector ?? new DummyAutoTypeInjector(),
        HotkeyService = new DummyHotkeyService(),
        SessionMonitor = new DummySessionMonitor(),
        SignatureVerifier = null,
        CheckAccessibilityTrust = checkAccessibility,
        OpenAccessibilitySettings = openAccessibility
    };

    private sealed class ParallelTestEdition : AppEdition
    {
        internal override bool IsProActive => true;
        internal override IEnumerable<AccountProfile> SelectProfiles(IReadOnlyList<AccountProfile> profiles) => profiles;
    }

    private sealed class InMemoryTestVault : IVault
    {
        private readonly string _expectedPassword;
        private string _sessionToken;
        private readonly List<LoginSummary> _items;
        private string? _activeSession;

        public bool ThrowOnSync { get; set; }
        public bool ThrowOnTrash { get; set; }
        public bool SignedIn { get; set; } = true;
        public Func<CancellationToken, Task>? BeforeUnlock { get; init; }
        public Func<CancellationToken, Task>? BeforeSync { get; set; }
        public Func<Task>? BeforeRead { get; set; }
        public void RotateSessionToken(string nextToken) => _sessionToken = nextToken;

        public InMemoryTestVault(string expectedMasterPassword, string sessionToken, List<LoginSummary> initialItems)
        {
            _expectedPassword = expectedMasterPassword;
            _sessionToken = sessionToken;
            _items = initialItems;
        }

        public bool Unlocked => _activeSession != null;
        public void Lock() => _activeSession = null;
        public string? ExportSessionKey() => _activeSession;
        public Task<VaultStatus> StatusAsync(CancellationToken token) => Task.FromResult(SignedIn ? VaultStatus.SignedIn : VaultStatus.SignedOut);
        public Task SetServerAsync(string server, CancellationToken token) => Task.CompletedTask;
        public Task SignInAsync(CancellationToken token) => Task.CompletedTask;
        public Task SignInAndUnlockWithPasswordAsync(string email, string masterPassword, string? totpCode, CancellationToken token) => SignInAndUnlockAsync(masterPassword, token);
        public Task SignInAndUnlockWithApiKeyAsync(string clientId, string clientSecret, string masterPassword, CancellationToken token) => SignInAndUnlockAsync(masterPassword, token);

        private Task SignInAndUnlockAsync(string masterPassword, CancellationToken token)
        {
            SignedIn = true;
            return UnlockAsync(masterPassword, token);
        }

        public async Task UnlockAsync(string masterPassword, CancellationToken token)
        {
            if (!string.Equals(masterPassword, _expectedPassword, StringComparison.Ordinal))
                throw new VaultException("Invalid master password.");
            if (BeforeUnlock != null)
                await BeforeUnlock(token);
            _activeSession = _sessionToken;
        }

        public Task UnlockWithSessionAsync(string sessionKey, CancellationToken token)
        {
            if (!string.Equals(sessionKey, _sessionToken, StringComparison.Ordinal))
                throw new VaultException("Session expired.");
            _activeSession = sessionKey;
            return Task.CompletedTask;
        }

        public Task LogoutAsync(CancellationToken token)
        {
            _activeSession = null;
            SignedIn = false;
            return Task.CompletedTask;
        }

        public Task SyncAsync(CancellationToken token)
        {
            if (ThrowOnSync) throw new HttpRequestException("Corporate VPN unreachable");
            return BeforeSync?.Invoke(token) ?? Task.CompletedTask;
        }

        public Task<List<LoginSummary>> ListAsync(CancellationToken token) => Task.FromResult(_items.ToList());

        public async Task<LoginDetails> GetLoginAsync(string id, CancellationToken token)
        {
            var item = _items.First(i => i.Id == id);
            if (BeforeRead != null) await BeforeRead();
            return new LoginDetails { Id = item.Id, Name = item.Name, Username = item.Username, Password = "pw" };
        }

        public Task<string> GetTotpAsync(string id, CancellationToken token) => Task.FromResult("123456");

        public Task<LoginDetails> SaveAsync(string? id, LoginDetails details, string? expectedRevisionDate, CancellationToken token)
        {
            string finalId = id ?? "new-" + Guid.NewGuid().ToString("N")[..6];
            _items.RemoveAll(i => i.Id == finalId);
            _items.Add(new LoginSummary { Id = finalId, Name = details.Name, Username = details.Username });
            details.Id = finalId;
            return Task.FromResult(details);
        }

        public Task<LoginDetails> MutateDesktopRulesAsync(string id, IReadOnlyList<DesktopUriRule> rulesToAdd, IReadOnlyList<string> rawUrisToRemove, CancellationToken token) =>
            GetLoginAsync(id, token);

        public Task TrashAsync(string id, CancellationToken token)
        {
            if (ThrowOnTrash) throw new InvalidOperationException("Simulated trash failure.");
            _items.RemoveAll(i => i.Id == id);
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }

    private sealed class DummyWindowPlatform : IWindowPlatform
    {
        public DesktopPlatform Platform => DesktopPlatform.Windows;
        public Task<bool>? PendingFocus { get; set; }
        public bool CapturedForeground { get; private set; }
        public CapturedWindowTarget? CaptureForegroundTarget(ISet<nint>? ignoredWindows = null)
        {
            CapturedForeground = true;
            return null;
        }
        public InspectedWindowInfo? InspectWindowAtCursor(ISet<nint>? ignoredWindows = null) => null;
        public IReadOnlyList<InspectedWindowInfo> ListVisibleWindows(bool readTitles, CancellationToken token) => [];
        public ValueTask<bool> RestoreTargetWindowAsync(CapturedWindowTarget target, nint? pickerWindowHandle, CancellationToken token) =>
            PendingFocus is { } pending ? new(pending.WaitAsync(token)) : ValueTask.FromResult(true);
    }

    private sealed class DummyAutoTypeInjector : IAutoTypeInjector
    {
        public IReadOnlyList<AutoTypeStep> Steps { get; private set; } = Array.Empty<AutoTypeStep>();
        public bool FailAfterTyping { get; set; }

        public Task ExecuteAsync(CapturedWindowTarget target, IReadOnlyList<AutoTypeStep> steps, AutoTypeExecutionOptions options, CancellationToken token)
        {
            Steps = steps;
            if (FailAfterTyping)
            {
                options.OnTypingStarted?.Invoke();
                throw new AutoTypeException("typed then aborted");
            }
            return Task.CompletedTask;
        }
    }

    private sealed class DummyHotkeyService : IGlobalHotkeyPlatform
    {
        public bool IsRegistered => true;
        public event Action? HotkeyPressed;
        public void RaiseHotkey() => HotkeyPressed?.Invoke();
        public bool TryRegister(HotkeyModifiers modifiers, uint virtualKey) => true;
        public void Unregister() { }
        public void Dispose() { }
    }

    private sealed class DummySessionMonitor : ISessionLockMonitor
    {
        public event Action? SessionLockedOrSuspended;
        public void LockSession() => SessionLockedOrSuspended?.Invoke();
        public void Start() { }
        public void Dispose() { }
    }
}
