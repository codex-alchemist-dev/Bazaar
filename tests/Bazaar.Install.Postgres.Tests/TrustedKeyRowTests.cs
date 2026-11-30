using System.Security.Cryptography;

namespace Bazaar.Install.Postgres.Tests;

public sealed class TrustedKeyRowTests
{
    private static readonly DateTimeOffset _notBefore = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _notAfter = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_p256_public_key_becomes_a_trusted_key_with_its_fields()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = key.ExportSubjectPublicKeyInfo();

        var trusted = TrustedKeyRow.TryToKey("key-1", "publisher-1", spki, _notBefore, _notAfter, false, ["bazaar"]);

        Assert.NotNull(trusted);
        Assert.Equal("key-1", trusted.KeyId);
        Assert.Equal("publisher-1", trusted.PublisherId);
        Assert.Equal(_notBefore, trusted.NotBefore);
        Assert.Equal(_notAfter, trusted.NotAfter);
        Assert.False(trusted.Revoked);
        Assert.Equal(["bazaar"], trusted.ModuleIdScopes);
        Assert.Equal<byte[]>(spki, trusted.PublicKey.ExportSubjectPublicKeyInfo());
        trusted.PublicKey.Dispose();
    }

    [Fact]
    public void A_revoked_row_stays_revoked()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var trusted = TrustedKeyRow.TryToKey("key-1", "publisher-1", key.ExportSubjectPublicKeyInfo(), _notBefore, _notAfter, true, []);

        Assert.NotNull(trusted);
        Assert.True(trusted.Revoked);
        trusted.PublicKey.Dispose();
    }

    [Fact]
    public void A_key_that_is_not_p256_is_refused()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);

        var trusted = TrustedKeyRow.TryToKey("key-1", "publisher-1", key.ExportSubjectPublicKeyInfo(), _notBefore, _notAfter, false, []);

        Assert.Null(trusted);
    }

    [Fact]
    public void Malformed_spki_bytes_are_refused()
    {
        var trusted = TrustedKeyRow.TryToKey("key-1", "publisher-1", [1, 2, 3, 4, 5], _notBefore, _notAfter, false, []);

        Assert.Null(trusted);
    }

    [Fact]
    public void Trailing_bytes_after_a_valid_spki_are_refused()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = key.ExportSubjectPublicKeyInfo();
        var padded = new byte[spki.Length + 1];
        spki.CopyTo(padded, 0);

        var trusted = TrustedKeyRow.TryToKey("key-1", "publisher-1", padded, _notBefore, _notAfter, false, []);

        Assert.Null(trusted);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void An_empty_or_inverted_validity_window_is_refused(int hoursAfterStart)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var notAfter = _notBefore.AddHours(hoursAfterStart);

        var trusted = TrustedKeyRow.TryToKey("key-1", "publisher-1", key.ExportSubjectPublicKeyInfo(), _notBefore, notAfter, false, []);

        Assert.Null(trusted);
    }

    [Fact]
    public void IsNistP256_tells_the_curves_apart()
    {
        using var p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);

        Assert.True(TrustedKeyRow.IsNistP256(p256));
        Assert.False(TrustedKeyRow.IsNistP256(p384));
    }
}
