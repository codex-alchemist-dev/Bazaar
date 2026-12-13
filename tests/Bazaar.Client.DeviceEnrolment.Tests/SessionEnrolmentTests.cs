using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Client.OwnerId;
using Bazaar.Client.SignIn;
using Bazaar.Contracts.Enrolment;
using Bazaar.DeviceApproval;

namespace Bazaar.Client.DeviceEnrolment.Tests;

public sealed class SessionEnrolmentTests
{
    private static readonly Guid _human = Guid.Parse("0197a000-0000-7000-8000-000000000001");
    private static readonly Guid _device = Guid.Parse("0197a000-0000-7000-8000-0000000000d1");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Store(bool fails = false, string? device = null) : IApprovalDeviceStore
    {
        public string? Owner { get; private set; }
        public string? Device { get; private set; } = device;
        public int Saves { get; private set; }
        public string? LoadDeviceId() => Device;
        public bool Save(string ownerHumanId, string approvalDeviceId)
        {
            Saves++;
            if (fails) { return false; }
            Owner = ownerHumanId;
            Device = approvalDeviceId;
            return true;
        }
    }

    private sealed class Sessions(ClientSession? session) : ISessionStore
    {
        public Task<ClientSession?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(session);
        public Task SaveAsync(ClientSession value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class WhoAmI(WhoAmIResult result) : IWhoAmIClient
    {
        public Task<WhoAmIResult> WhoAmIAsync(ClientSession session, CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private sealed class Keys : IApprovalKeyProvisioner
    {
        public ValueTask<ProvisionedApprovalKey> ProvisionAsync(string keyName, ReadOnlyMemory<byte> nonce, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ProvisionedApprovalKey(ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportSubjectPublicKeyInfo(), [[1]], keyName));
    }

    private sealed class Credentials : IPlatformCredentialCreator
    {
        public ValueTask<PlatformCredential?> CreateAsync(byte[] challenge, Guid humanId, Guid deviceId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<PlatformCredential?>(new PlatformCredential([9], [8], [7]));
    }

    private sealed class Server(HttpStatusCode complete) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public EnrolmentCompleteDto? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath == EnrolmentRoutes.Challenge)
            {
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new EnrolmentChallengeDto(Convert.ToBase64String(new byte[32]), DateTimeOffset.UnixEpoch), EnrolmentContractsJsonContext.Default.EnrolmentChallengeDto));
            }

            Body = JsonSerializer.Deserialize(await request.Content!.ReadAsStringAsync(cancellationToken), EnrolmentContractsJsonContext.Default.EnrolmentCompleteDto);
            return Json(complete, complete == HttpStatusCode.OK ? """{"enrolled":true,"reason":"enrolled","credentialAttested":false}""" : """{"enrolled":false,"reason":"starter_refused"}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode code, string body) => new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static SessionEnrolmentClient Client(Server server, Store store, ClientSession? session, WhoAmIResult who, string code = "ABCDEFGHJK")
    {
        var starter = new TypedConsoleCodeStarter { Code = code };
        return new SessionEnrolmentClient(
            () => new HttpClient(server) { BaseAddress = new Uri("http://localhost") },
            new Sessions(session), new WhoAmI(who), "android", new Keys(), new Credentials(), starter, "bazaar.approval.key", store);
    }

    private static readonly ClientSession _signedIn = new("tok", "ref", DateTimeOffset.MaxValue);
    private static readonly WhoAmIResult _found = new(WhoAmIOutcome.Found, new SignedInPerson(_human, "Owner", "owner", _device));

    [Fact]
    public async Task A_run_takes_both_ids_from_whoami_and_stores_them_only_after_the_server_accepts()
    {
        var server = new Server(HttpStatusCode.OK);
        var store = new Store();

        var result = await Client(server, store, _signedIn, _found).EnrolAsync(Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(_device, server.Body!.DeviceId);
        Assert.Equal("android", server.Body.DeviceClass);
        Assert.Equal("ABCDEFGHJK", server.Body.ConsoleCode);
        Assert.Equal(_human.ToString("D"), store.Owner);
        Assert.Equal(_device.ToString("D"), store.Device);
    }

    [Fact]
    public async Task A_refused_enrolment_stores_nothing()
    {
        var store = new Store();
        var result = await Client(new Server(HttpStatusCode.Forbidden), store, _signedIn, _found).EnrolAsync(Ct);

        Assert.Equal(EnrolmentClientOutcome.Refused, result.Outcome);
        Assert.Equal("starter_refused", result.Reason);
        Assert.Equal(0, store.Saves);
        Assert.Null(store.Device);
    }

    [Fact]
    public async Task A_server_acceptance_that_cannot_be_stored_is_not_reported_as_success()
    {
        var result = await Client(new Server(HttpStatusCode.OK), new Store(fails: true), _signedIn, _found).EnrolAsync(Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(RecordingEnrolmentClient.NotRecordedReason, result.Reason);
    }

    [Fact]
    public async Task No_session_or_an_unknown_person_sends_nothing()
    {
        var none = new Server(HttpStatusCode.OK);
        Assert.Equal("unauthorized", (await Client(none, new Store(), null, _found).EnrolAsync(Ct)).Reason);
        Assert.Empty(none.Paths);

        var invalid = new Server(HttpStatusCode.OK);
        Assert.Equal("unauthorized", (await Client(invalid, new Store(), _signedIn, new WhoAmIResult(WhoAmIOutcome.InvalidToken)).EnrolAsync(Ct)).Reason);
        Assert.Empty(invalid.Paths);

        var down = new Server(HttpStatusCode.OK);
        Assert.Equal(EnrolmentClientOutcome.Unavailable, (await Client(down, new Store(), _signedIn, new WhoAmIResult(WhoAmIOutcome.Unavailable)).EnrolAsync(Ct)).Outcome);
        Assert.Empty(down.Paths);
    }

    [Fact]
    public async Task A_device_that_already_holds_an_accepted_key_does_not_enrol_twice()
    {
        var server = new Server(HttpStatusCode.OK);
        var result = await Client(server, new Store(device: _device.ToString("D")), _signedIn, _found).EnrolAsync(Ct);

        Assert.Equal("already_enrolled", result.Reason);
        Assert.Empty(server.Paths);
    }

    [Fact]
    public async Task A_stored_id_of_an_older_device_does_not_block_a_new_device_row()
    {
        var store = new Store(device: Guid.NewGuid().ToString("D"));
        var result = await Client(new Server(HttpStatusCode.OK), store, _signedIn, _found).EnrolAsync(Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(_device.ToString("D"), store.Device);
    }

    [Fact]
    public async Task A_blank_console_code_is_no_starter_and_nothing_is_posted()
    {
        var server = new Server(HttpStatusCode.OK);
        var result = await Client(server, new Store(), _signedIn, _found, code: "  ").EnrolAsync(Ct);

        Assert.Equal(EnrolmentClientOutcome.Cancelled, result.Outcome);
        Assert.Equal([EnrolmentRoutes.Challenge], server.Paths);
    }
}
