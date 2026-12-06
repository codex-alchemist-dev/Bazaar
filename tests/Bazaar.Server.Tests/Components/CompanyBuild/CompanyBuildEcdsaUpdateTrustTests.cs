using System.Security.Cryptography;
using Bazaar.CompanyIdentity;

namespace Bazaar.Server.Tests.Components.CompanyBuild;

public sealed class CompanyBuildEcdsaUpdateTrustTests
{
    private static readonly Uri _manifest = new("https://company.example/updates/latest");

    private static (string Pem, string Fingerprint) Key(ECCurve curve)
    {
        using var ecdsa = ECDsa.Create(curve);
        return (ecdsa.ExportSubjectPublicKeyInfoPem(), Convert.ToHexStringLower(SHA256.HashData(ecdsa.ExportSubjectPublicKeyInfo())));
    }

    [Fact]
    public void A_p256_key_with_the_matching_spki_fingerprint_is_accepted()
    {
        var (pem, fingerprint) = Key(ECCurve.NamedCurves.nistP256);

        var trust = UpdateTrust.Create(fingerprint, pem, _manifest);

        Assert.Equal(fingerprint, trust.UpdateSigningKeyFingerprint);
    }

    [Fact]
    public void A_fingerprint_that_does_not_match_the_key_is_refused()
    {
        var (pem, _) = Key(ECCurve.NamedCurves.nistP256);

        Assert.Throws<ArgumentException>(() => UpdateTrust.Create(new string('a', 64), pem, _manifest));
    }

    [Fact]
    public void A_key_on_another_curve_and_a_garbled_block_are_refused()
    {
        var (pem, fingerprint) = Key(ECCurve.NamedCurves.nistP384);
        Assert.Throws<ArgumentException>(() => UpdateTrust.Create(fingerprint, pem, _manifest));

        var garbled = "-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----";
        Assert.Throws<ArgumentException>(() => UpdateTrust.Create(new string('a', 64), garbled, _manifest));
    }
}
