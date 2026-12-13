using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.PsychWard.Abstractions;
using Bazaar.Server.PsychWard;
using Bazaar.Server.Security.Audit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.PsychWard.Http.Tests;

/// <summary>Real Kestrel on loopback, the real ward service and the real owner-signature verifier. Only storage is in memory.</summary>
public sealed class WardOwnerRoutesTests : IAsyncLifetime
{
    private static readonly Guid _owner = Guid.Parse("0f0f0f0f-0000-4000-8000-000000000001");
    private static readonly Guid _agent = Guid.Parse("00000000-0000-7000-8000-00000000000a");

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly Audit _audit = new();
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private IPsychWardService _ward = null!;

    private sealed class Keys(OwnerDeviceKey key) : IOwnerKeyRegistry
    {
        public Task<OwnerDeviceKey?> FindAsync(string deviceId, CancellationToken ct = default) =>
            Task.FromResult<OwnerDeviceKey?>(deviceId == key.DeviceId ? key : null);
    }

    private sealed class Audit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            lock (Entries)
            {
                Entries.Add(e);
            }

            return Task.CompletedTask;
        }
    }

    public async ValueTask InitializeAsync()
    {
        var keys = new Keys(new OwnerDeviceKey(_owner.ToString("D"), "device-1", _key.ExportSubjectPublicKeyInfo()));
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<IOwnerSignatureVerifier>(sp => new OwnerSignatureVerifier(keys, new InMemoryOwnerNonceStore()));
        builder.Services.AddSingleton<IAuditLog>(_audit);
        builder.Services.AddSingleton<IWardStayStore, InMemoryWardStayStore>();
        builder.Services.AddSingleton<IVentStore, InMemoryVentStore>();
        builder.Services.AddSingleton(new PsychWardSettings { AdmissionMode = WardAdmissionMode.OwnerOnly });
        builder.Services.AddBazaarPsychWard();
        builder.Services.AddSingleton(sp => new WardOwnerActions(sp.GetRequiredService<IPsychWardService>(), sp.GetRequiredService<IOwnerSignatureVerifier>(), sp.GetRequiredService<IAuditLog>(), _time));

        _app = builder.Build();
        _app.MapBazaarWardOwnerRoutes(route => route);
        await _app.StartAsync();
        _ward = _app.Services.GetRequiredService<IPsychWardService>();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        _key.Dispose();
        _stranger.Dispose();
    }

    private string Body(string action, ECDsa signer, Guid? agent = null, string device = "device-1")
    {
        var now = _time.GetUtcNow();
        var payload = new OwnerPayload(action, Guid.NewGuid(), WardOwnerActions.ArgsHashFor(action, agent ?? _agent), null, _owner, device, now, now.AddMinutes(5), RandomNumberGenerator.GetBytes(OwnerSignedPayload.NonceLength));
        var sig = signer.SignData(OwnerSignedPayload.Build(payload), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.Serialize(new
        {
            action = payload.Action,
            approvalId = payload.ApprovalId,
            argsHashHex = Convert.ToHexString(payload.ArgsHash),
            humanId = payload.HumanId,
            deviceId = payload.DeviceId,
            issuedAtUnixMs = payload.IssuedAt.ToUnixTimeMilliseconds(),
            expiresAtUnixMs = payload.ExpiresAt.ToUnixTimeMilliseconds(),
            nonceHex = Convert.ToHexString(payload.Nonce),
            signatureBase64 = Convert.ToBase64String(sig),
        });
    }

    private Task<HttpResponseMessage> Post(string verb, string body) =>
        _http.PostAsync($"/ward/agents/{_agent:D}/{verb}", new StringContent(body, Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_owner_admits_even_when_admission_is_owner_only_and_the_admit_is_audited()
    {
        var response = await Post("admit", Body(WardOwnerActions.AdmitAction, _key));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False((await _ward.GetRestrictionsAsync(_agent, TestContext.Current.CancellationToken)).PushAllowed);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("ward.owner_action", entry.Kind);
        Assert.Equal(_owner.ToString("D"), entry.OnBehalfOf);
        Assert.Contains("\"result\":\"done\"", entry.Payload);
    }

    [Fact]
    public async Task A_signature_from_a_key_the_owner_never_registered_changes_nothing_and_is_audited()
    {
        var response = await Post("admit", Body(WardOwnerActions.AdmitAction, _stranger));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True((await _ward.GetRestrictionsAsync(_agent, TestContext.Current.CancellationToken)).PushAllowed);
        Assert.Contains("signature_refused", Assert.Single(_audit.Entries).Payload);
    }

    [Fact]
    public async Task An_unknown_device_is_refused()
    {
        var response = await Post("admit", Body(WardOwnerActions.AdmitAction, _key, device: "device-9"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True((await _ward.GetRestrictionsAsync(_agent, TestContext.Current.CancellationToken)).PushAllowed);
    }

    [Fact]
    public async Task A_payload_signed_for_another_agent_or_action_is_a_bad_request()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("admit", Body(WardOwnerActions.AdmitAction, _key, agent: Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("admit", Body(WardOwnerActions.DischargeAction, _key))).StatusCode);
        Assert.True((await _ward.GetRestrictionsAsync(_agent, TestContext.Current.CancellationToken)).PushAllowed);
    }

    [Fact]
    public async Task The_owner_discharges_after_the_minimum_stay_and_not_before()
    {
        Assert.Equal(HttpStatusCode.NoContent, (await Post("admit", Body(WardOwnerActions.AdmitAction, _key))).StatusCode);

        var early = await Post("discharge", Body(WardOwnerActions.DischargeAction, _key));
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Contains("minimum stay", await early.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False((await _ward.GetRestrictionsAsync(_agent, TestContext.Current.CancellationToken)).PushAllowed);

        _time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.NoContent, (await Post("discharge", Body(WardOwnerActions.DischargeAction, _key))).StatusCode);
        Assert.True((await _ward.GetRestrictionsAsync(_agent, TestContext.Current.CancellationToken)).PushAllowed);
    }

    [Fact]
    public async Task A_replayed_signed_request_is_refused()
    {
        var body = Body(WardOwnerActions.AdmitAction, _key);
        Assert.Equal(HttpStatusCode.NoContent, (await Post("admit", body)).StatusCode);

        _time.Advance(TimeSpan.FromMinutes(61));
        await _ward.DischargeAsync(_agent, new DischargeRequest(true), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, (await Post("admit", body)).StatusCode);
        Assert.True((await _ward.GetRestrictionsAsync(_agent, TestContext.Current.CancellationToken)).PushAllowed);
    }

    [Fact]
    public async Task Malformed_bodies_and_ids_are_bad_requests()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("admit", "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("admit", "not json")).StatusCode);
        var notGuid = await _http.PostAsync("/ward/agents/nope/admit", new StringContent("{}", Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, notGuid.StatusCode);
    }
}
