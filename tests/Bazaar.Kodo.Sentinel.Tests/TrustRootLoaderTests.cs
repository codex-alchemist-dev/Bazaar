using System.Security.Cryptography;
using Cdax.Kodo.Runtime;

namespace Bazaar.Kodo.Sentinel.Tests;

public sealed class TrustRootLoaderTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Write(string json)
    {
        string path = _dir.Combine("keys.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void A_valid_file_pins_its_keys()
    {
        using var rsa = RSA.Create(2048);
        string key = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
        string path = Write($$"""{"keys":[{"keyId":"release-2026","algorithm":"rsa-pkcs1-sha256","publicKey":"{{key}}","notBefore":"2026-01-01T00:00:00Z","notAfter":"2027-01-01T00:00:00Z"}]}""");

        RuntimeTrustRoot root = TrustRootLoader.Load(path);

        TrustedKey found = Assert.IsType<TrustedKey>(root.Find("release-2026"));
        Assert.Equal("rsa-pkcs1-sha256", found.Algorithm);
        Assert.Equal(rsa.ExportSubjectPublicKeyInfo(), found.PublicKey);
        Assert.Null(root.Find("other"));
    }

    [Fact]
    public void A_missing_file_is_an_error_not_an_empty_trust_root()
    {
        Assert.Throws<InvalidDataException>(() => TrustRootLoader.Load(_dir.Combine("nope.json")));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"keys":[]}""")]
    [InlineData("""{"keys":[{"keyId":"a"}]}""")]
    [InlineData("""{"keys":[{"keyId":"a","algorithm":"x","publicKey":"!!","notBefore":"2026-01-01T00:00:00Z","notAfter":"2027-01-01T00:00:00Z"}]}""")]
    public void A_malformed_or_empty_file_is_an_error(string json)
    {
        Assert.Throws<InvalidDataException>(() => TrustRootLoader.Load(Write(json)));
    }
}
