using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.AuditAnomaly.Biometric;
using Bazaar.Server.Biometric;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.AuditAnomaly.Http.Tests;

public sealed class UndoRouteTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid _ownerId = Guid.NewGuid();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSignatures _signatures = new();
    private readonly FakeBiometricVerifier _verifier = new();
    private readonly RecordingPort _port = new();
    private readonly InMemoryContainmentStore _store = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _kind = "owner";
    private Guid _containment;

    private sealed class FakeSignatures : IOwnerSignatureVerifier
    {
        public OwnerSignatureVerdict Verdict { get; set; } = OwnerSignatureVerdict.Valid;
        public int Calls { get; private set; }

        public Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Verdict);
        }
    }

    private sealed class FakeBiometricVerifier : IBiometricAssertionVerifier
    {
        public BiometricVerdict Verdict { get; set; } = BiometricVerdict.Valid;
        public int Calls { get; private set; }

        public Task<BiometricVerdict> VerifyAsync(BiometricAssertion assertion, OwnerPayload payload, bool highRisk, DateTimeOffset now, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Verdict);
        }
    }

    private sealed class RecordingPort : IContainmentPort
    {
        public int Restores { get; private set; }
        public Task ApplyAsync(ContainmentTarget target, ContainmentActions actions, CancellationToken ct) => Task.CompletedTask;

        public Task RestoreAsync(ContainmentTarget target, ContainmentActions actions, CancellationToken ct)
        {
            Restores++;
            return Task.CompletedTask;
        }
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<IOwnerSignatureVerifier>(_signatures);
        builder.Services.AddSingleton<IBiometricAssertionVerifier>(_verifier);
        builder.Services.AddBazaarAuditAnomalyBiometric();
        builder.Services.AddSingleton<IContainmentPort>(_port);
        builder.Services.AddSingleton<IContainmentStore>(_store);
        builder.Services.AddSingleton<IAuditLog>(new NullAudit());
        builder.Services.AddSingleton(new AnomalySettings());
        builder.Services.AddSingleton<ContainmentService>();
        _app = builder.Build();
        _app.MapBazaarAuditAnomalyUndo((http, run) => run(http, new PrincipalRef(_ownerId, _kind)));
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();

        var contained = await _app.Services.GetRequiredService<ContainmentService>().ContainAsync(
            new ContainmentTarget(ContainmentScope.Agent, "agent-1"), ContainmentActions.BlockEgress, "test", new Requester("engine", false), Ct);
        _containment = contained.Record!.Id;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private UndoRequestDto Body(Guid? id = null, Guid? human = null, string action = ContainmentUndoArgs.Action) => new(
        new UndoPayloadDto(action, Guid.NewGuid(), Convert.ToBase64String(ContainmentUndoArgs.Hash(id ?? _containment)), human ?? _ownerId, "device-1",
            _time.GetUtcNow(), _time.GetUtcNow().AddMinutes(1), Convert.ToBase64String(new byte[16])),
        Convert.ToBase64String([1, 2, 3]),
        new UndoAssertionDto(1, Convert.ToBase64String([1]), Convert.ToBase64String([2]), Convert.ToBase64String([3]), Convert.ToBase64String([4])));

    private Task<HttpResponseMessage> PostAsync(UndoRequestDto body, Guid? id = null) =>
        _client.PostAsJsonAsync($"/anomaly/containments/{id ?? _containment}/undo", body, Ct);

    [Fact]
    public async Task A_signed_undo_with_a_valid_assertion_restores_the_containment()
    {
        var response = await PostAsync(Body());

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, _port.Restores);
        Assert.Equal(1, _verifier.Calls);
    }

    [Fact]
    public async Task An_invalid_assertion_is_refused_and_nothing_is_restored()
    {
        _verifier.Verdict = BiometricVerdict.SignCountReplay;

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(Body())).StatusCode);
        Assert.Equal(0, _port.Restores);
    }

    [Fact]
    public async Task A_bad_owner_signature_is_refused_before_the_assertion_is_looked_at()
    {
        _signatures.Verdict = OwnerSignatureVerdict.BadSignature;

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(Body())).StatusCode);
        Assert.Equal(0, _verifier.Calls);
    }

    [Fact]
    public async Task A_payload_for_another_containment_action_or_person_is_refused()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(Body(id: Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(Body(action: "pr.merge"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(Body(human: Guid.NewGuid()))).StatusCode);
        Assert.Equal(0, _signatures.Calls);
    }

    [Fact]
    public async Task A_missing_assertion_or_bad_base64_is_a_400()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(Body() with { Biometric = null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(Body() with { SignatureBase64 = "***" })).StatusCode);
    }

    [Fact]
    public async Task Only_the_owner_may_call_it()
    {
        _kind = "agent";

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(Body())).StatusCode);
        Assert.Equal(0, _port.Restores);
    }

    [Fact]
    public async Task Unknown_and_already_undone_containments_answer_404_and_409()
    {
        var unknown = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(Body(id: unknown), unknown)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(Body())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(Body())).StatusCode);
    }

    [Fact]
    public async Task An_elapsed_window_answers_410()
    {
        _time.Advance(TimeSpan.FromDays(2));

        Assert.Equal(HttpStatusCode.Gone, (await PostAsync(Body())).StatusCode);
    }

    [Fact]
    public async Task The_assertion_is_not_kept_after_the_request()
    {
        await PostAsync(Body());
        var source = _app.Services.GetRequiredService<AmbientUndoAssertionSource>();

        Assert.Null(await source.TakeAsync(_ownerId.ToString(), $"undo containment {_containment}", Ct));
    }
}
