using System.Security.Cryptography;
using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.Identity.Tests.GitHubApp;

public sealed class GitHubAppKeyValidationTests
{
    [Theory]
    [InlineData("555", 555)]
    [InlineData("1", 1)]
    public void Parses_a_positive_app_id(string text, long expected)
    {
        Assert.Equal(expected, GitHubAppKeyValidation.ParseAppId(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-4")]
    [InlineData("12abc")]
    [InlineData("1.5")]
    public void Refuses_an_app_id_that_is_not_a_positive_whole_number(string? text)
    {
        Assert.Throws<ArgumentException>(() => GitHubAppKeyValidation.ParseAppId(text));
    }

    [Fact]
    public void Accepts_a_pkcs8_private_key_pem()
    {
        var pem = NewPem();

        Assert.Equal(pem, GitHubAppKeyValidation.ValidatePrivateKeyPem(pem));
    }

    [Fact]
    public void Refuses_a_public_key_or_plain_text()
    {
        using var rsa = RSA.Create(2048);
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();

        Assert.Throws<ArgumentException>(() => GitHubAppKeyValidation.ValidatePrivateKeyPem(publicPem));
        Assert.Throws<ArgumentException>(() => GitHubAppKeyValidation.ValidatePrivateKeyPem("not a key"));
    }

    [Fact]
    public void Refusal_messages_never_echo_the_key()
    {
        const string secretText = "-----BEGIN PRIVATE KEY-----\nSECRET-BODY\n-----END PRIVATE KEY-----";

        var ex = Assert.Throws<ArgumentException>(() => GitHubAppKeyValidation.ValidatePrivateKeyPem(secretText));

        Assert.DoesNotContain("SECRET-BODY", ex.Message);
    }

    private static string NewPem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportPkcs8PrivateKeyPem();
    }
}
