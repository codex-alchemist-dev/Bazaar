using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Approvals.Db;
using Bazaar.Client.OwnerId;
using Bazaar.Client.SignIn;
using Bazaar.DeviceApproval;
using Bazaar.Server.Biometric;
using Bazaar.Server.DeviceEnrolment;
using Bazaar.Server.DeviceEnrolment.Http;
using Bazaar.Server.DeviceEnrolment.Postgres;
using Bazaar.Server.DeviceEnrolment.Postgres.Tests;
using Bazaar.Server.DeviceEnrolment.WebAuthn;
using Bazaar.Server.SignIn.WebAuthn;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Bazaar.Server.SignIn.WebAuthn.Tests;
using Bazaar.Server.Security.Audit.Db;
using Bazaar.Server.Wire.Connection;
using Bazaar.Testing.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Client.DeviceEnrolment.ServerTests;

/// <summary>
/// The phone's enrolment ceremony end to end in one process (doc 32 section 5b, doc 29 Approvals): the real client over the real
/// enrolment routes, the real ceremony, the real WebAuthn credential check and the real PostgreSQL store. Then an approval signed with
/// the new key is accepted by the real owner-signature verifier and a device that never enrolled is refused. The only stand-ins
/// are named and test-only: a software approval key and authenticator in place of the phone's hardware, and
/// <see cref="TestOnlyKeyAttestor"/> in place of the Android attestation verifier (which has its own module and its own real-host test).
/// </summary>
public sealed class PhoneEnrolmentCeremonyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Test only. Accepts the key as hardware-backed; never registered in a host.</summary>
    private sealed class TestOnlyKeyAttestor : IApprovalKeyAttestor
    {
        public Task<ApprovalKeyAttestationResult> VerifyAsync(DeviceClass deviceClass, byte[] spki, IReadOnlyList<byte[]> attestation, CancellationToken ct = default) =>
            Task.FromResult(new ApprovalKeyAttestationResult(Verified: attestation.Count > 0, HardwareBacked: true, UserAuthPerUse: true));
    }

    private sealed class RefusingBiometric : IBiometricAssertionVerifier
    {
        public Task<BiometricVerdict> VerifyAsync(BiometricAssertion assertion, OwnerPayload payload, bool highRisk, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult(BiometricVerdict.Malformed);
    }

    private sealed class TokenAuth(Guid human, Guid device) : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo info, CancellationToken cancellationToken) =>
            ValueTask.FromResult(credential?.Value == "owner-token" ? AuthResult.Success(new PrincipalRef(human, "owner"), device.ToString("D")) : AuthResult.Fail("no"));
    }

    private sealed class Sessions : ISessionStore
    {
        public Task<ClientSession?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult<ClientSession?>(new ClientSession("owner-token", "r", DateTimeOffset.MaxValue));
        public Task SaveAsync(ClientSession session, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class WhoAmI(Guid human, Guid device) : IWhoAmIClient
    {
        public Task<WhoAmIResult> WhoAmIAsync(ClientSession session, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WhoAmIResult(WhoAmIOutcome.Found, new SignedInPerson(human, "Owner", "owner", device)));
    }

    /// <summary>Test only: a software key that stands in for the Keystore key, with a one-element "attestation" so the attestor has something to look at.</summary>
    private sealed class SoftwareKeys(ECDsa key) : IApprovalKeyProvisioner
    {
        public ValueTask<ProvisionedApprovalKey> ProvisionAsync(string keyName, ReadOnlyMemory<byte> nonce, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ProvisionedApprovalKey(key.ExportSubjectPublicKeyInfo(), [nonce.ToArray()], keyName));
    }

    /// <summary>Test only: a software authenticator answering with a real WebAuthn "none" registration over the enrolment challenge.</summary>
    private sealed class SoftwareCredentials(TestAuthenticator authenticator) : IPlatformCredentialCreator
    {
        public ValueTask<PlatformCredential?> CreateAsync(byte[] challenge, Guid humanId, Guid deviceId, CancellationToken cancellationToken)
        {
            using var document = JsonDocument.Parse(authenticator.Attest(Base64Url.EncodeToString(challenge)));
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

    private static OwnerPayload Payload(Guid human, Guid device) =>
        new("pr.merge", Guid.NewGuid(), SHA256.HashData([1, 2, 3]), new string('a', 40), human, device.ToString("D"),
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(2), RandomNumberGenerator.GetBytes(OwnerSignedPayload.NonceLength));

    private static byte[] Sign(ECDsa key, OwnerPayload payload) =>
        key.SignData(OwnerSignedPayload.Build(payload), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    [Fact]
    public async Task An_enrolled_phone_key_signs_an_approval_the_server_accepts_and_an_unenrolled_device_is_refused()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await EnrolmentDb.CreateAsync(Ct);
        var (human, device) = await EnrolmentDb.InsertDeviceAsync(db.DataSource, "android", Ct);
        var strangerDevice = Guid.NewGuid();
        await EnrolmentDb.Exec(db.DataSource, "INSERT INTO device (id, human_id, label, class) VALUES ($1, $2, 'other phone', 'android')", Ct, strangerDevice, human);

        var authenticator = new TestAuthenticator();
        var keys = new PostgresOwnerKeyRegistry(db.DataSource);
        var ownerSignature = new OwnerSignatureVerifier(keys, new InMemoryOwnerNonceStore());
        var audit = new PostgresAuditLog(db.DataSource);
        var enrolment = new Bazaar.Server.DeviceEnrolment.DeviceEnrolment(
            new PostgresEnrolmentStore(db.DataSource, audit),
            new TestOnlyKeyAttestor(),
            new WebAuthnCredentialAttestor(new AttestationVerifier(new WebAuthnOptions { RpId = TestAuthenticator.RpId, AllowedOrigins = [TestAuthenticator.Origin] })),
            ownerSignature, new RefusingBiometric(), new NoRefusalAudit());

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddOptions<WireOptions>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new TokenAuth(human, device));
        builder.Services.AddSingleton<IEnrolmentAudit>(new NoRefusalAudit());
        builder.Services.AddSingleton<IDeviceEnrolment>(enrolment);
        await using var app = builder.Build();
        app.MapBazaarDeviceEnrolmentRoutes();
        await app.StartAsync(Ct);

        var consoleCode = await enrolment.IssueConsoleCodeAsync(human, DateTimeOffset.UtcNow, Ct);
        var approvalKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var local = new Store();
        var starter = new TypedConsoleCodeStarter { Code = consoleCode };
        var client = new SessionEnrolmentClient(
            () => new HttpClient(app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://localhost") },
            new Sessions(), new WhoAmI(human, device), "android", new SoftwareKeys(approvalKey), new SoftwareCredentials(authenticator), starter, "test-key", local);

        // Before enrolment: the server has no key for the device, so a signature from the phone's key is refused.
        var before = Payload(human, device);
        Assert.Equal(OwnerSignatureVerdict.UnknownDevice, await ownerSignature.VerifyAsync(before, Sign(approvalKey, before), DateTimeOffset.UtcNow, Ct));

        var result = await client.EnrolAsync(Ct);

        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal(human.ToString("D"), local.Owner);
        Assert.Equal(device.ToString("D"), local.Device);
        Assert.Equal(1, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM approval_key WHERE device_id = $1 AND human_id = $2 AND revoked_at IS NULL", Ct, device, human));
        Assert.Equal(1, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM biometric_credential WHERE device_id = $1", Ct, device));

        // After: an approval signed with the new key is accepted once, and the same nonce is not accepted twice.
        var approval = Payload(human, device);
        var signature = Sign(approvalKey, approval);
        Assert.Equal(OwnerSignatureVerdict.Valid, await ownerSignature.VerifyAsync(approval, signature, DateTimeOffset.UtcNow, Ct));
        Assert.Equal(OwnerSignatureVerdict.NonceReplayed, await ownerSignature.VerifyAsync(approval, signature, DateTimeOffset.UtcNow, Ct));

        // A key the server never enrolled (another key on the same device id) and a device that never enrolled are both refused.
        var forged = Payload(human, device);
        Assert.Equal(OwnerSignatureVerdict.BadSignature, await ownerSignature.VerifyAsync(forged, Sign(ECDsa.Create(ECCurve.NamedCurves.nistP256), forged), DateTimeOffset.UtcNow, Ct));
        var stranger = Payload(human, strangerDevice);
        Assert.Equal(OwnerSignatureVerdict.UnknownDevice, await ownerSignature.VerifyAsync(stranger, Sign(approvalKey, stranger), DateTimeOffset.UtcNow, Ct));

        // The console code worked once: a second run on the same device is refused before anything is sent.
        starter.Code = consoleCode;
        Assert.Equal("already_enrolled", (await client.EnrolAsync(Ct)).Reason);
    }

    [Fact]
    public async Task A_wrong_console_code_enrols_nothing_and_stores_nothing_on_the_phone()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await EnrolmentDb.CreateAsync(Ct);
        var (human, device) = await EnrolmentDb.InsertDeviceAsync(db.DataSource, "android", Ct);
        var enrolment = new Bazaar.Server.DeviceEnrolment.DeviceEnrolment(
            new PostgresEnrolmentStore(db.DataSource, new PostgresAuditLog(db.DataSource)),
            new TestOnlyKeyAttestor(),
            new WebAuthnCredentialAttestor(new AttestationVerifier(new WebAuthnOptions { RpId = TestAuthenticator.RpId, AllowedOrigins = [TestAuthenticator.Origin] })),
            new OwnerSignatureVerifier(new PostgresOwnerKeyRegistry(db.DataSource), new InMemoryOwnerNonceStore()), new RefusingBiometric(), new NoRefusalAudit());
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddOptions<WireOptions>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new TokenAuth(human, device));
        builder.Services.AddSingleton<IEnrolmentAudit>(new NoRefusalAudit());
        builder.Services.AddSingleton<IDeviceEnrolment>(enrolment);
        await using var app = builder.Build();
        app.MapBazaarDeviceEnrolmentRoutes();
        await app.StartAsync(Ct);
        await enrolment.IssueConsoleCodeAsync(human, DateTimeOffset.UtcNow, Ct);

        var local = new Store();
        var client = new SessionEnrolmentClient(
            () => new HttpClient(app.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://localhost") },
            new Sessions(), new WhoAmI(human, device), "android", new SoftwareKeys(ECDsa.Create(ECCurve.NamedCurves.nistP256)),
            new SoftwareCredentials(new TestAuthenticator()), new TypedConsoleCodeStarter { Code = "AAAAAAAAAA" }, "test-key", local);

        var result = await client.EnrolAsync(Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(EnrolmentClientOutcome.Refused, result.Outcome);
        Assert.Null(local.Device);
        Assert.Equal(0, await EnrolmentDb.Count(db.DataSource, "SELECT count(*) FROM approval_key WHERE device_id = $1", Ct, device));
    }

    private sealed class NoRefusalAudit : IEnrolmentAudit
    {
        public Task RefusedAsync(Guid humanId, Guid deviceId, EnrolmentVerdict verdict, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
    }
}
