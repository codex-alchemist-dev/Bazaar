using System.Buffers.Text;
using System.Text.Json;
using Bazaar.Server.DeviceEnrolment.WebAuthn;
using Bazaar.Server.SignIn.WebAuthn;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Bazaar.Server.SignIn.WebAuthn.Tests;

namespace Bazaar.Server.DeviceEnrolment.WebAuthn.Tests;

public sealed class WebAuthnCredentialAttestorTests
{
    private static readonly WebAuthnOptions _options = new() { RpId = TestAuthenticator.RpId, AllowedOrigins = [TestAuthenticator.Origin] };
    private readonly WebAuthnCredentialAttestor _attestor = new(new AttestationVerifier(_options));
    private readonly TestAuthenticator _auth = new();

    private static (byte[] RawId, byte[] AttObj, byte[] ClientData) Parts(string envelope)
    {
        using var doc = JsonDocument.Parse(envelope);
        var root = doc.RootElement;
        var response = root.GetProperty("response");
        return (
            Base64Url.DecodeFromChars(root.GetProperty("rawId").GetString()!),
            Base64Url.DecodeFromChars(response.GetProperty("attestationObject").GetString()!),
            Base64Url.DecodeFromChars(response.GetProperty("clientDataJSON").GetString()!));
    }

    [Fact]
    public async Task Valid_none_registration_is_proven_unattested_and_single_device()
    {
        var challenge = TestAuthenticator.NewChallenge();
        var (id, att, cd) = Parts(_auth.Attest(challenge));

        var reg = await _attestor.VerifyAsync(id, att, cd, Base64Url.DecodeFromChars(challenge), TestContext.Current.CancellationToken);

        Assert.True(reg.ProofValid);
        Assert.False(reg.Attested);
        Assert.Empty(reg.AttestedFactors);
        Assert.True(reg.SingleDevice);
        Assert.Equal(_auth.PublicKeySpki, reg.PublicKeySpki);
    }

    [Fact]
    public async Task Wrong_challenge_origin_or_type_is_refused()
    {
        var challenge = TestAuthenticator.NewChallenge();
        var expected = Base64Url.DecodeFromChars(challenge);

        foreach (var envelope in new[]
        {
            _auth.Attest(TestAuthenticator.NewChallenge()),
            _auth.Attest(challenge, origin: "https://evil.example"),
            _auth.Attest(challenge, type: "webauthn.get"),
            _auth.Attest(challenge, rpId: "evil.example"),
            _auth.Attest(challenge, flags: TestAuthenticator.UserPresent | TestAuthenticator.Attested),
        })
        {
            var (id, att, cd) = Parts(envelope);
            Assert.False((await _attestor.VerifyAsync(id, att, cd, expected, TestContext.Current.CancellationToken)).ProofValid);
        }
    }

    [Fact]
    public async Task Synced_credential_is_not_single_device()
    {
        var challenge = TestAuthenticator.NewChallenge();
        var flags = (byte)(TestAuthenticator.UserPresent | TestAuthenticator.UserVerified | TestAuthenticator.Attested | TestAuthenticator.BackupEligible);
        var (id, att, cd) = Parts(_auth.Attest(challenge, flags: flags));

        var reg = await _attestor.VerifyAsync(id, att, cd, Base64Url.DecodeFromChars(challenge), TestContext.Current.CancellationToken);

        Assert.True(reg.ProofValid);
        Assert.False(reg.SingleDevice);
    }

    [Fact]
    public async Task Garbage_and_unconfigured_options_never_throw_and_refuse()
    {
        var garbage = await _attestor.VerifyAsync([1], [2, 3], [4], [5], TestContext.Current.CancellationToken);
        Assert.False(garbage.ProofValid);

        var unconfigured = new WebAuthnCredentialAttestor(new AttestationVerifier(new WebAuthnOptions()));
        var challenge = TestAuthenticator.NewChallenge();
        var (id, att, cd) = Parts(_auth.Attest(challenge));
        Assert.False((await unconfigured.VerifyAsync(id, att, cd, Base64Url.DecodeFromChars(challenge), TestContext.Current.CancellationToken)).ProofValid);
    }
}
