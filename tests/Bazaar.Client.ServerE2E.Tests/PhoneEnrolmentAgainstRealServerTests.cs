using System.Buffers.Text;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Approvals.Db;
using Bazaar.Client.DeviceEnrolment;
using Bazaar.Client.OwnerId;
using Bazaar.Client.SignIn;
using Bazaar.DeviceApproval;
using Bazaar.Server.DeviceEnrolment.Android.Tests;
using Bazaar.Server.SignIn.WebAuthn.Tests;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// The phone enrolment ceremony against a real host process (doc 32 section 5b, doc 29 Approvals): sign in as an <c>android</c> device
/// through the real handoff, take the one-time code from the host's own <c>enrol-code</c> command, and enrol through the real routes. The host
/// runs the real Android key-attestation verifier (<c>device-enrolment-android</c>) over a test trust root and the real WebAuthn credential
/// check. Stand-ins, all test-only: a software key and software authenticator in place of the phone's hardware, and an Android-shaped
/// attestation chain from a test authority. A software-level or untrusted attestation is refused by the host; a trusted one is accepted,
/// and the key then signs an approval that the owner-signature verifier accepts from the host's own database, while a device that never
/// enrolled is refused.
/// </summary>
public sealed class PhoneEnrolmentAgainstRealServerTests(PhoneEnrolmentAgainstRealServerTests.AndroidFixture server) : IClassFixture<PhoneEnrolmentAgainstRealServerTests.AndroidFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    /// <summary>A host that trusts one test attestation root and runs the sign-in relying party on localhost.</summary>
    public sealed class AndroidFixture : FreshCompanyFixture
    {
        public AttestationChain.Authority Authority { get; } = new();

        protected override IReadOnlyDictionary<string, string> ExtraEnvironment => new Dictionary<string, string>
        {
            ["Bazaar__DeviceEnrolment__Android__TrustRootsDirectory"] = Path.Combine(DataRoot, "android-roots"),
            ["Bazaar__SealedVault__MountRootAttested"] = "true",
            ["signin__rpId"] = "localhost",
            ["signin__webauthn__origins"] = Origin,
        };

        protected override void PrepareDataRoot(string dataRoot)
        {
            var roots = Path.Combine(dataRoot, "android-roots");
            Directory.CreateDirectory(roots);
            File.WriteAllBytes(Path.Combine(roots, "test-root.der"), Authority.RootDer);
        }
    }

    private sealed class SoftwareKeys(ECDsa key, AttestationChain.Authority authority, AttestationChain.Shape shape) : IApprovalKeyProvisioner
    {
        public ValueTask<ProvisionedApprovalKey> ProvisionAsync(string keyName, ReadOnlyMemory<byte> nonce, CancellationToken cancellationToken)
        {
            var chain = authority.Issue(shape, attestedKey: key);
            return ValueTask.FromResult(new ProvisionedApprovalKey(chain.ApprovalSpki, chain.Chain, keyName));
        }
    }

    private sealed class SoftwareCredentials(TestAuthenticator authenticator, string origin) : IPlatformCredentialCreator
    {
        public ValueTask<PlatformCredential?> CreateAsync(byte[] challenge, Guid humanId, Guid deviceId, CancellationToken cancellationToken)
        {
            using var document = JsonDocument.Parse(authenticator.Attest(Base64Url.EncodeToString(challenge), origin: origin, rpId: "localhost"));
            var root = document.RootElement;
            var response = root.GetProperty("response");
            return ValueTask.FromResult<PlatformCredential?>(new PlatformCredential(
                Base64Url.DecodeFromChars(root.GetProperty("rawId").GetString()!),
                Base64Url.DecodeFromChars(response.GetProperty("attestationObject").GetString()!),
                Base64Url.DecodeFromChars(response.GetProperty("clientDataJSON").GetString()!)));
        }
    }

    private sealed class Store : IApprovalDeviceStore
    {
        public string? Owner { get; private set; }
        public string? Device { get; private set; }
        public string? LoadDeviceId() => Device;
        public bool Save(string ownerHumanId, string approvalDeviceId) { Owner = ownerHumanId; Device = approvalDeviceId; return true; }
    }

    /// <summary>The owner's first phone: the company is created and the first passkey signs in as an <c>android</c> device.</summary>
    private async Task<(HttpClient Http, InMemorySessionStore Sessions, SignedInPerson Person)> FirstPhoneAsync()
    {
        var (http, service, _) = await server.CreateCompanyAndSignInAsync("Phone Co", "Phone Owner", _ct, deviceClass: "android");
        var session = (await service.CurrentSessionAsync(_ct))!;
        var sessions = new InMemorySessionStore();
        await sessions.SaveAsync(session, _ct);
        var who = await new HttpWhoAmIClient(http).WhoAmIAsync(session, _ct);
        Assert.Equal(WhoAmIOutcome.Found, who.Outcome);
        return (http, sessions, who.Person!);
    }

    /// <summary>A second phone: a second passkey registered by the signed-in owner, so it signs in as its own <c>android</c> device.</summary>
    private async Task<SignedInPerson> SecondPhoneAsync(HttpClient http, InMemorySessionStore firstPhone)
    {
        var ceremony = new Bazaar.EndToEnd.Tests.Harness.SignInCeremony(http, server.Origin, "localhost");
        var (begin, finish) = await ceremony.RegisterAsync(null, (await firstPhone.LoadAsync(_ct))!.AccessToken, _ct);
        Assert.True(begin == System.Net.HttpStatusCode.OK && finish == System.Net.HttpStatusCode.OK, $"{begin} {finish}\n{server.HostOutput}");
        var service = new HttpSignInService(http, new InMemorySessionStore(), "android", "e2e");
        Assert.True((await service.RedeemHandoffAsync((await ceremony.AssertAsync(_ct))!, _ct)).Succeeded);
        return (await new HttpWhoAmIClient(http).WhoAmIAsync((await service.CurrentSessionAsync(_ct))!, _ct)).Person!;
    }

    private SessionEnrolmentClient Client(HttpClient http, InMemorySessionStore sessions, ECDsa key, AttestationChain.Shape shape, string code, Store local) =>
        new(() => new HttpClient { BaseAddress = new Uri(server.Origin + "/") }, sessions, new HttpWhoAmIClient(http), "android",
            new SoftwareKeys(key, server.Authority, shape), new SoftwareCredentials(new TestAuthenticator(), server.Origin),
            new TypedConsoleCodeStarter { Code = code }, "test-key", local);

    [Fact]
    public async Task A_phone_enrols_through_a_real_host_and_its_key_signs_an_approval_the_server_accepts()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var (http, sessions, person) = await FirstPhoneAsync();
        using var _ = http;

        var (exit, output) = await server.RunHostCommandAsync("enrol-code");
        Assert.True(exit == 0, output);
        var code = output.Split('\n').Single(l => l.StartsWith("Enrolment code: ", StringComparison.Ordinal))["Enrolment code: ".Length..].Trim();

        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var local = new Store();

        // A key the phone says is software-only, and a chain from an authority the host does not trust, are both refused, and nothing is stored.
        var software = await Client(http, sessions, key, new AttestationChain.Shape(AttestationLevel: 0, KeyMintLevel: 0), code, local).EnrolAsync(_ct);
        var rows = new StringBuilder();
        await using (var cmd = server.DataSource.CreateCommand("SELECT id, human_id, class, revoked_at FROM device"))
        await using (var reader = await cmd.ExecuteReaderAsync(_ct))
        {
            while (await reader.ReadAsync(_ct)) { rows.AppendLine(string.Join(" ", reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetValue(3))); }
        }

        Assert.True((EnrolmentClientOutcome.Refused, "approval_key_not_hardware") == (software.Outcome, software.Reason), $"{software.Reason}; whoami device {person.DeviceId} human {person.HumanId}\n{rows}");
        using var stranger = new AttestationChain.Authority();
        var untrusted = new SessionEnrolmentClient(() => new HttpClient { BaseAddress = new Uri(server.Origin + "/") }, sessions, new HttpWhoAmIClient(http), "android",
            new SoftwareKeys(key, stranger, new AttestationChain.Shape()), new SoftwareCredentials(new TestAuthenticator(), server.Origin), new TypedConsoleCodeStarter { Code = code }, "test-key", local);
        Assert.Equal("approval_key_not_hardware", (await untrusted.EnrolAsync(_ct)).Reason);
        Assert.Null(local.Device);

        // A wrong code is refused too, and does not burn the real one.
        Assert.Equal(EnrolmentClientOutcome.Refused, (await Client(http, sessions, key, new AttestationChain.Shape(), "AAAAAAAAAA", local).EnrolAsync(_ct)).Outcome);

        var result = await Client(http, sessions, key, new AttestationChain.Shape(), code, local).EnrolAsync(_ct);
        Assert.True(result.Succeeded, result.Reason + "\n" + server.HostOutput);
        Assert.Equal(person.HumanId.ToString("D"), local.Owner);
        Assert.Equal(person.DeviceId.ToString("D"), local.Device);

        // The host wrote the key; an approval signed with it is accepted once by the owner-signature verifier over the host's own database.
        var verifier = new OwnerSignatureVerifier(new PostgresOwnerKeyRegistry(server.DataSource), new InMemoryOwnerNonceStore());
        OwnerPayload Payload(Guid device) => new("pr.merge", Guid.NewGuid(), SHA256.HashData([1]), new string('a', 40), person.HumanId, device.ToString("D"),
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(2), RandomNumberGenerator.GetBytes(OwnerSignedPayload.NonceLength));
        byte[] Sign(OwnerPayload p) => key.SignData(OwnerSignedPayload.Build(p), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        var approval = Payload(person.DeviceId);
        Assert.Equal(OwnerSignatureVerdict.Valid, await verifier.VerifyAsync(approval, Sign(approval), DateTimeOffset.UtcNow, _ct));
        Assert.Equal(OwnerSignatureVerdict.NonceReplayed, await verifier.VerifyAsync(approval, Sign(approval), DateTimeOffset.UtcNow, _ct));

        // A second phone signs in as its own device and never enrols: its signature is refused as an unknown device.
        var second = await SecondPhoneAsync(http, sessions);
        Assert.NotEqual(person.DeviceId, second.DeviceId);
        var unenrolled = Payload(second.DeviceId);
        Assert.Equal(OwnerSignatureVerdict.UnknownDevice, await verifier.VerifyAsync(unenrolled, Sign(unenrolled), DateTimeOffset.UtcNow, _ct));

        // The first phone cannot enrol a second time.
        Assert.Equal("already_enrolled", (await Client(http, sessions, key, new AttestationChain.Shape(), code, local).EnrolAsync(_ct)).Reason);
    }
}
