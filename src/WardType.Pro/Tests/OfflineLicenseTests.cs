using System.Security.Cryptography;
using System.Text.Json;
using WardType.App.Services;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.Models;
using WardType.Core.Rules;
using Xunit;

namespace WardType.Pro.Licensing;

internal sealed class TestLicenseSigner : IDisposable
{
    private readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    internal OfflineLicenseVerifier Verifier => VerifierFor(new DateOnly(2026, 11, 26));
    internal OfflineLicenseVerifier VerifierFor(DateOnly release) => new(_signer.ExportSubjectPublicKeyInfo(), release);

    internal string CreateKey(string updatesUntil = "2026-11-26", string tier = "pro")
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1, licenseId = "test-license", email = "sample@example.test", tier,
            issuedAt = "2026-11-25T00:00:00Z", updatesUntil
        });
        var signature = _signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"WT1.{Encode(payload)}.{Encode(signature)}";
    }

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public void Dispose() => _signer.Dispose();
}

public sealed class OfflineLicenseTests
{
    [Fact]
    public void EditionUsesExistingPreferencesAndRulesOnlyWhenActive()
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

            Assert.Equal(MatchTier.Unmatched, Assert.Single(edition.Rank(new[] { entry }, context, bindings, null)).Tier);
            Assert.Equal(uri, Assert.Single(entry.DesktopRules).RawUri);
            Assert.Equal(AutoTypeSequence.DefaultSequence, edition.DefaultSequence(preferences));
            Assert.False(edition.ShouldSyncInBackground(preferences, elapsed));
            Assert.False(edition.ShouldCopyTotp(preferences, FillPreset.SmartSequence, sequence));

            Assert.Equal(LicenseStatus.Valid, edition.LicenseStore.Activate(signer.CreateKey()).Status);
            Assert.Equal(MatchTier.RegexWindowTitle, Assert.Single(edition.Rank(new[] { entry }, context, bindings, null)).Tier);
            Assert.Equal(sequence, edition.DefaultSequence(preferences));
            Assert.True(edition.ShouldSyncInBackground(preferences, elapsed));
            Assert.True(edition.ShouldCopyTotp(preferences, FillPreset.SmartSequence, sequence));
            Assert.False(edition.ShouldCopyTotp(preferences, FillPreset.SmartSequence, "{TOTP}"));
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
