using System.Security.Cryptography;
using Bazaar.Client.LocalInference.Models;

namespace Bazaar.Client.LocalInference.Tests.Models;

public class EcdsaManifestVerifierTests
{
    private static readonly ModelManifest _manifest = new("phi", "1.0.0", "MIT",
        [new ManifestFile("model.onnx", new string('a', 64), 10)], "1.0.0", null);

    private static string PublicKey(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    private static (ECDsa Key, EcdsaManifestVerifier Verifier) Setup(DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null, TimeProvider? time = null)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var root = new ManifestTrustRoot([new TrustedManifestKey("k1", PublicKey(key), notBefore, notAfter)]);
        return (key, new EcdsaManifestVerifier(root, time));
    }

    [Fact]
    public void Valid_signature_verifies()
    {
        var (key, verifier) = Setup();
        Assert.True(verifier.Verify(_manifest, ManifestSigning.Sign(_manifest, key, "k1")));
    }

    [Fact]
    public void Signature_is_independent_of_the_signature_field()
    {
        var (key, verifier) = Setup();
        var signature = ManifestSigning.Sign(_manifest, key, "k1");
        Assert.True(verifier.Verify(_manifest with { Signature = signature }, signature));
    }

    [Fact]
    public void Forged_signature_from_another_key_is_rejected()
    {
        var (_, verifier) = Setup();
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False(verifier.Verify(_manifest, ManifestSigning.Sign(_manifest, attacker, "k1")));
    }

    [Fact]
    public void Unknown_key_id_is_rejected()
    {
        var (key, verifier) = Setup();
        Assert.False(verifier.Verify(_manifest, ManifestSigning.Sign(_manifest, key, "other")));
    }

    [Fact]
    public void Tampered_manifest_is_rejected()
    {
        var (key, verifier) = Setup();
        var signature = ManifestSigning.Sign(_manifest, key, "k1");
        Assert.False(verifier.Verify(_manifest with { Version = "1.0.1" }, signature));
        Assert.False(verifier.Verify(_manifest with { Files = [new ManifestFile("model.onnx", new string('b', 64), 10)] }, signature));
    }

    [Theory]
    [InlineData("")]
    [InlineData("k1")]
    [InlineData("k1.")]
    [InlineData(".abc")]
    [InlineData("k1.!!!!")]
    [InlineData("k1.AAAA")]
    public void Malformed_signatures_are_rejected_without_throwing(string signature)
    {
        var (_, verifier) = Setup();
        Assert.False(verifier.Verify(_manifest, signature));
    }

    [Fact]
    public void Empty_trust_root_rejects_everything()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = new EcdsaManifestVerifier(ManifestTrustRoot.Empty);
        Assert.False(verifier.Verify(_manifest, ManifestSigning.Sign(_manifest, key, "k1")));
    }

    [Fact]
    public void Key_outside_its_validity_window_is_rejected()
    {
        var now = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
        var time = new FixedTime(now);
        var (early, earlyVerifier) = Setup(notBefore: now.AddDays(1), time: time);
        var (expired, expiredVerifier) = Setup(notAfter: now.AddDays(-1), time: time);
        var (current, currentVerifier) = Setup(now.AddDays(-1), now.AddDays(1), time);

        Assert.False(earlyVerifier.Verify(_manifest, ManifestSigning.Sign(_manifest, early, "k1")));
        Assert.False(expiredVerifier.Verify(_manifest, ManifestSigning.Sign(_manifest, expired, "k1")));
        Assert.True(currentVerifier.Verify(_manifest, ManifestSigning.Sign(_manifest, current, "k1")));
    }

    [Fact]
    public async Task Store_installs_a_signed_model_and_refuses_a_forged_one()
    {
        using var temp = new TempDirectory();
        var (key, verifier) = Setup();
        var policy = new ManifestPolicy(RequireSignature: true);
        var source = temp.Combine("src");
        var manifest = ModelFixtures.WriteSource(source, "m", "1.0.0", ("model.onnx", ModelFixtures.Text("weights")));
        ModelFixtures.WriteManifest(source, manifest with { Signature = ManifestSigning.Sign(manifest, key, "k1") });

        var store = new LocalModelStore(temp.Combine("store"), policy, verifier);
        Assert.Equal("m", (await store.InstallAsync(source, TestContext.Current.CancellationToken)).Manifest.Model);

        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forgedSource = temp.Combine("forged");
        var forged = ModelFixtures.WriteSource(forgedSource, "m", "2.0.0", ("model.onnx", ModelFixtures.Text("weights")));
        ModelFixtures.WriteManifest(forgedSource, forged with { Signature = ManifestSigning.Sign(forged, attacker, "k1") });
        var error = await Assert.ThrowsAsync<ModelIntegrityException>(() => store.InstallAsync(forgedSource, TestContext.Current.CancellationToken));
        Assert.Equal(ModelIntegrityFailure.SignatureInvalid, error.Failure);
    }

    [Fact]
    public void Trust_root_round_trips_and_a_missing_file_is_empty()
    {
        using var temp = new TempDirectory();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var path = temp.Combine(ManifestTrustRoot.FileName);
        Assert.Empty(ManifestTrustRoot.Load(path).Keys);

        new ManifestTrustRoot([new TrustedManifestKey("k1", PublicKey(key))]).Save(path);
        Assert.True(ManifestTrustRoot.Load(path).TryGet("k1", out _));
    }

    [Fact]
    public void Trust_root_rejects_bad_keys_and_duplicates()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<ModelFormatException>(() => new ManifestTrustRoot([new TrustedManifestKey("k1", PublicKey(p384))]));
        Assert.Throws<ModelFormatException>(() => new ManifestTrustRoot([new TrustedManifestKey("k1", "not base64!")]));
        Assert.Throws<ModelFormatException>(() => new ManifestTrustRoot([new TrustedManifestKey("bad id", PublicKey(p256))]));
        Assert.Throws<ModelFormatException>(() => new ManifestTrustRoot([new TrustedManifestKey("k1", PublicKey(p256)), new TrustedManifestKey("k1", PublicKey(p256))]));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
