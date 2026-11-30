using System.Buffers.Binary;
using System.Security.Cryptography;
using Bazaar.Updates;
using Xunit;

namespace Bazaar.Client.Core.Tests.Updates;

public sealed class EcdsaEnvelopeSignatureVerifierTests
{
    private static byte[] Sign(ECDsa key, byte[] package, int version = 1)
    {
        var digest = SHA256.HashData(package);
        var sig = key.SignData(digest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var envelope = new byte[6 + sig.Length];
        envelope[0] = 1;
        envelope[1] = 1;
        BinaryPrimitives.WriteInt32BigEndian(envelope.AsSpan(2), version);
        sig.CopyTo(envelope, 6);
        return envelope;
    }

    [Fact]
    public void A_package_signed_by_the_pinned_key_verifies_and_the_fingerprint_matches_the_key()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = key.ExportSubjectPublicKeyInfo();
        var verifier = new EcdsaEnvelopeSignatureVerifier(spki);
        var package = "package bytes"u8.ToArray();

        Assert.True(verifier.Verify(package, Sign(key, package)));
        Assert.True(verifier.Verify(package, Sign(key, package, version: 7)));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(spki)), verifier.Fingerprint);
    }

    [Fact]
    public void Tampered_wrong_key_and_malformed_inputs_are_refused_without_throwing()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = new EcdsaEnvelopeSignatureVerifier(key.ExportSubjectPublicKeyInfo());
        var package = "package bytes"u8.ToArray();
        var good = Sign(key, package);

        Assert.False(verifier.Verify("other bytes"u8, good));
        Assert.False(verifier.Verify(package, Sign(other, package)));
        Assert.False(verifier.Verify(package, []));
        Assert.False(verifier.Verify(package, good.AsSpan(..^1)));
        var badAlgorithm = (byte[])good.Clone();
        badAlgorithm[1] = 2;
        Assert.False(verifier.Verify(package, badAlgorithm));
    }

    [Fact]
    public void A_key_that_is_not_p256_is_refused()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Throws<ArgumentException>(() => new EcdsaEnvelopeSignatureVerifier(p384.ExportSubjectPublicKeyInfo()));
        Assert.Throws<ArgumentException>(() => new EcdsaEnvelopeSignatureVerifier([1, 2, 3]));
    }
}
