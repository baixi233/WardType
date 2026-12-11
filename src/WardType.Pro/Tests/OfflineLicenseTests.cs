using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WardType.App.Services;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Rules;
using Xunit;

namespace WardType.Pro.Licensing;

internal sealed class TestLicenseSigner : IDisposable
{
    private readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    internal OfflineLicenseVerifier Verifier => VerifierFor(new DateOnly(2026, 11, 26));
    internal OfflineLicenseVerifier VerifierFor(DateOnly release, Func<string?>? machine = null) =>
        new(_signer.ExportSubjectPublicKeyInfo(), release, machine);

    internal string CreateKey(string updatesUntil = "2026-11-26", string tier = "pro", string? machineCode = null)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1, licenseId = "test-license", email = "sample@example.test", tier,
            issuedAt = "2026-11-25T00:00:00Z", updatesUntil, machineCode
        });
        var signature = _signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"WT1.{Encode(payload)}.{Encode(signature)}";
    }

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public void Dispose() => _signer.Dispose();
}

[Collection("GlobalI18n")]
public sealed class OfflineLicenseTests
{
    [AvaloniaFact]
    public void ActivationCardCollapsesTheFormAndKeepsDeactivationInTheHeader()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-license-card-");
        try
        {
            string locales = Directory.CreateDirectory(Path.Combine(directory.FullName, "locales")).FullName;
            File.WriteAllText(Path.Combine(locales, "en-US.json"), """
                {
                  "translations": {
                    "pro.updates_through": "Updates through {date}",
                    "pro.could_not_open_browser_visit_manually": "Visit {address} manually"
                  }
                }
                """);
            using var signer = new TestLicenseSigner();
            var edition = new ProEdition(directory.FullName, signer.Verifier);
            using var controller = new AppController(null, null, new Preferences { Language = "en-US" },
                (_, _) => throw new InvalidOperationException("The test has no vault accounts."), directory.FullName, edition);
            var card = edition.BuildLicenseCard(controller);
            var window = new Window { Content = card };
            window.Show();
            try
            {
                Assert.False(card.IsExpanded);
                card.IsExpanded = true;
                Dispatcher.UIThread.RunJobs();
                var form = Assert.Single(card.GetLogicalDescendants().OfType<Expander>());
                var key = Assert.Single(card.GetLogicalDescendants().OfType<TextBox>(), box => box.PasswordChar == '●');
                Button FindButton(string label) => Assert.Single(card.GetLogicalDescendants().OfType<Button>(),
                    button => button.Content is TextBlock text && text.Text == label);
                bool Shows(Control control) => card.GetVisualDescendants().Contains(control) && control.IsEffectivelyVisible;

                Assert.True(form.IsExpanded);
                var activate = FindButton("Activate");
                var import = FindButton("Import Activation Key");
                var deactivate = FindButton("Deactivate on This Device");
                Assert.True(key.IsEnabled);
                Assert.True(import.IsEnabled);
                Assert.False(activate.IsEnabled);
                Assert.True(import.Bounds.Left - activate.Bounds.Right >= 8);
                Assert.False(deactivate.IsVisible);

                key.Text = signer.CreateKey();
                Dispatcher.UIThread.RunJobs();
                Assert.True(activate.IsEnabled);
                activate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.True(edition.IsProActive);
                Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text?.Contains("Updates through 2026-11-26", StringComparison.Ordinal) == true);
                Assert.Equal("Could not open the browser. Visit https://example.com/ manually.",
                    I18n.Format("pro.could_not_open_browser_visit_manually", "https://example.com/"));
                Assert.Equal("Replace Activation Key", form.Header);
                Assert.False(form.IsExpanded);
                Assert.False(Shows(key));
                Assert.False(Shows(activate));
                Assert.False(Shows(import));
                Assert.True(Shows(deactivate));
                Assert.Equal(2, Grid.GetColumn(deactivate));

                form.IsExpanded = true;
                key.Text = signer.CreateKey();
                Dispatcher.UIThread.RunJobs();
                Assert.True(Shows(key));
                activate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.True(edition.IsProActive);
                Assert.False(form.IsExpanded);

                deactivate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.False(edition.IsProActive);
                Assert.True(form.IsExpanded);
                Assert.True(Shows(key));
                Assert.False(deactivate.IsVisible);
            }
            finally { window.Close(); }
        }
        finally
        {
            I18n.ResetToBuiltInPacks();
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public void UnconfiguredActivationCardExplainsTheBuildAndKeepsTheMachineCode()
    {
        var directory = Directory.CreateTempSubdirectory("wardtype-license-card-");
        try
        {
            var edition = new ProEdition(directory.FullName, verifier: null);
            using var controller = new AppController(null, null, new Preferences { Language = "en-US" },
                (_, _) => throw new InvalidOperationException("The test has no vault accounts."), directory.FullName, edition);
            var card = edition.BuildLicenseCard(controller);
            var text = card.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
            Assert.Contains("This build lacks valid Pro verification settings. Use a release that supports Pro activation.", text);
            Assert.Contains("Machine Code", text);
            Assert.Contains("Copy Machine Code", text);
            Assert.DoesNotContain("Get an Activation Key", text);
            Assert.DoesNotContain("Import Activation Key", text);
            Assert.Empty(card.GetLogicalDescendants().OfType<Expander>());
            Assert.True(Assert.Single(card.GetLogicalDescendants().OfType<TextBox>()).IsReadOnly);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("http://example.test/activate", null)]
    [InlineData("https://example.test/activate", "https://example.test/activate")]
    public void ActivationLinkRequiresAConfiguredHttpsPage(string? configuredUrl, string? expected)
    {
        Assert.Equal(expected, WardTypeSite.ParseRequestUrl(configuredUrl)?.AbsoluteUri);
    }

    [Fact]
    public void ADeviceBoundLicenseOnlyWorksWithTheMatchingMachineCode()
    {
        using var signer = new TestLicenseSigner();
        const string systemId = "3F6CB2C1-3E63-455A-9542-FEE267775046";
        string machine = MachineCode.FromSystemId("windows", systemId)!;
        string other = MachineCode.FromSystemId("macos", systemId)!;
        Assert.True(MachineCode.IsValid(machine));
        Assert.Equal(machine, MachineCode.FromSystemId("windows", "{" + systemId.ToLowerInvariant() + "}"));
        Assert.NotEqual(machine, other);
        Assert.Null(MachineCode.FromSystemId("windows", "unavailable"));

        var release = new DateOnly(2026, 11, 26);
        string bound = signer.CreateKey(machineCode: machine);
        Assert.Equal(LicenseStatus.Valid, signer.VerifierFor(release, () => machine).Verify(bound).Status);
        Assert.Equal(LicenseStatus.WrongMachine, signer.VerifierFor(release, () => other).Verify(bound).Status);
        Assert.Equal(LicenseStatus.MachineUnavailable, signer.VerifierFor(release, () => null).Verify(bound).Status);
        Assert.Equal(LicenseStatus.Invalid,
            signer.VerifierFor(release, () => machine).Verify(signer.CreateKey(machineCode: "WTM1-invalid")).Status);
        Assert.Equal(LicenseStatus.Valid,
            signer.VerifierFor(release, () => null).Verify(signer.CreateKey()).Status);
    }

    [Fact]
    public async Task EditionUsesExistingPreferencesAndRulesOnlyWhenActive()
    {
        using var signer = new TestLicenseSigner();
        var directory = Directory.CreateTempSubdirectory("wardtype-edition-");
        try
        {
            var edition = new ProEdition(directory.FullName, signer.Verifier);
            const string sequence = "{USERNAME}{TAB}{DELAY 100}{PASSWORD}";
            var preferences = new Preferences
            {
                DefaultAutoTypeSequence = sequence,
                AutoSyncMinutes = 15,
                CopyTotpAfterAutofill = true
            };
            var context = new WindowContext { Platform = DesktopPlatform.Windows, WindowTitle = "Work Login" };
            string uri = DesktopUriRule.BuildUri(DesktopPlatform.Windows, "^Work", DesktopRuleField.Title, RuleMatchKind.Regex, sequence);
            Assert.True(DesktopUriRule.TryParse(uri, out var regex));
            var entry = new LoginSummary { Id = "demo", Name = "Demo", DesktopRules = new[] { regex! } };
            var bindings = new Dictionary<string, string>();
            var elapsed = TimeSpan.FromMinutes(15);
            var credentials = new ResolvedCredentials("demo", "password", _ => Task.FromResult("123456"));
            var standardSteps = await AutoTypeSequence.CompileAsync(
                FillPreset.SmartSequence, sequence, false, credentials, CancellationToken.None);

            Assert.Equal(MatchTier.Unmatched, Assert.Single(edition.Rank(new[] { entry }, context, bindings, null)).Tier);
            Assert.Equal(uri, Assert.Single(entry.DesktopRules).RawUri);
            Assert.Equal(AutoTypeSequence.DefaultSequence, edition.DefaultSequence(preferences));
            Assert.False(edition.ShouldSyncInBackground(preferences, elapsed));
            Assert.False(edition.ShouldCopyTotp(preferences, standardSteps));

            Assert.Equal(LicenseStatus.Valid, edition.LicenseStore.Activate(signer.CreateKey()).Status);
            Assert.Equal(MatchTier.RegexWindowTitle, Assert.Single(edition.Rank(new[] { entry }, context, bindings, null)).Tier);
            Assert.Equal(sequence, edition.DefaultSequence(preferences));
            Assert.True(edition.ShouldSyncInBackground(preferences, elapsed));
            Assert.True(edition.ShouldCopyTotp(preferences, standardSteps));
            foreach (string totpToken in new[] { "{TOTP}", "{OTP}", "{ TOTP }", "{ otp }" })
            {
                var totpSteps = await AutoTypeSequence.CompileAsync(
                    FillPreset.SmartSequence, totpToken, false, credentials, CancellationToken.None);
                Assert.False(edition.ShouldCopyTotp(preferences, totpSteps));
            }
            var passwordOnly = await AutoTypeSequence.CompileAsync(
                FillPreset.PasswordOnly, "{OTP}", false, credentials, CancellationToken.None);
            Assert.True(edition.ShouldCopyTotp(preferences, passwordOnly));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void VerifiesSignatureAndUsesReleaseDateRatherThanClock()
    {
        using var signer = new TestLicenseSigner();
        using var otherSigner = new TestLicenseSigner();
        string key = signer.CreateKey();
        var valid = signer.Verifier.Verify(key);
        Assert.Equal(LicenseStatus.Valid, valid.Status);
        Assert.Equal("s***@e***", valid.MaskedEmail);
        Assert.Equal(LicenseStatus.UpdatesExpired, signer.VerifierFor(new DateOnly(2026, 11, 27)).Verify(key).Status);
        Assert.Equal(LicenseStatus.Invalid, otherSigner.Verifier.Verify(key).Status);
        Assert.Equal(LicenseStatus.Invalid, signer.Verifier.Verify(signer.CreateKey(tier: "free")).Status);
        Assert.Equal(LicenseStatus.Invalid, signer.Verifier.Verify("WT1.*.*").Status);
    }

    [Fact]
    public void AnInvalidReplacementDoesNotDiscardTheStoredLicense()
    {
        using var signer = new TestLicenseSigner();
        var directory = Directory.CreateTempSubdirectory("wardtype-license-");
        try
        {
            var store = new ProLicenseStore(directory.FullName, signer.Verifier);
            Assert.Equal(LicenseStatus.Inactive, store.Current.Status);
            Assert.Equal(LicenseStatus.Valid, store.Activate(signer.CreateKey()).Status);
            Assert.Equal(LicenseStatus.Invalid, store.Activate("invalid").Status);
            Assert.Equal(LicenseStatus.Valid, new ProLicenseStore(directory.FullName, signer.Verifier).Current.Status);
            Assert.Equal(LicenseStatus.UpdatesExpired,
                new ProLicenseStore(directory.FullName, signer.VerifierFor(new DateOnly(2026, 11, 27))).Current.Status);
            Assert.Equal(LicenseStatus.Inactive, store.Deactivate().Status);
            Assert.Equal(LicenseStatus.Inactive, new ProLicenseStore(directory.FullName, signer.Verifier).Current.Status);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
