using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.StatusIncidents.Http.Tests;

internal sealed class RecordingAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal sealed class GrantingCaps : IStatusCapabilityChecker
{
    public HashSet<(string Actor, string Cap)> Grants { get; } = [];

    public void Grant(Principal who, params string[] caps)
    {
        foreach (var c in caps)
        {
            Grants.Add((who.ToString(), c));
        }
    }

    public ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct) =>
        ValueTask.FromResult(Grants.Contains((actor.ToString(), capability)));
}

internal sealed class StubGate : IPublishApprovalGate
{
    public ApprovalOutcome Outcome { get; set; } = ApprovalOutcome.Approved;

    public int Calls { get; private set; }

    public ValueTask<PublishApprovalDecision> RequestAsync(PublishApprovalRequest request, CancellationToken ct)
    {
        Calls++;
        return ValueTask.FromResult(new PublishApprovalDecision(Outcome, Outcome == ApprovalOutcome.Approved ? Principal.User("owner") : null));
    }
}

internal sealed class StubSink(string id, bool retainsHistory) : IStatusSink
{
    public string Id { get; } = id;

    public SinkCapabilities Capabilities { get; } = new(retainsHistory, true, false, 1_000_000, 100);

    public ValueTask<SinkProbeResult> ProbeAsync(CancellationToken ct) => ValueTask.FromResult(new SinkProbeResult(true));

    public ValueTask<SinkPublishResult> PublishAsync(SnapshotBundle bundle, CancellationToken ct) => ValueTask.FromResult(new SinkPublishResult(true, 0, 0));
}

internal sealed class FakeAuth : IConnectionAuthenticator
{
    public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
        ValueTask.FromResult(credential?.Value is { } token && StatusRig.Callers.TryGetValue(token, out var caller) ? AuthResult.Success(caller) : AuthResult.Fail("no"));
}

/// <summary>The real incident service, linter, aggregator and in-memory stores behind the real routes, with a fake bearer check and capability grants.</summary>
internal sealed class StatusRig : IAsyncDisposable
{
    public static readonly PrincipalRef Owner = new(Guid.Parse("00000000-0000-0000-0000-0000000000b1"), "owner");
    public static readonly PrincipalRef Publisher = new(Guid.Parse("00000000-0000-0000-0000-0000000000b2"), "human");
    public static readonly PrincipalRef Drafter = new(Guid.Parse("00000000-0000-0000-0000-0000000000b3"), "human");
    public static readonly PrincipalRef Viewer = new(Guid.Parse("00000000-0000-0000-0000-0000000000b4"), "human");
    public static readonly PrincipalRef Nobody = new(Guid.Parse("00000000-0000-0000-0000-0000000000b5"), "human");
    public static readonly PrincipalRef Agent = new(Guid.Parse("00000000-0000-0000-0000-0000000000b6"), "agent");
    public static readonly PrincipalRef ServiceCaller = new(Guid.Parse("00000000-0000-0000-0000-0000000000b7"), "service");

    public static readonly Dictionary<string, PrincipalRef> Callers = new(StringComparer.Ordinal)
    {
        ["owner"] = Owner,
        ["publisher"] = Publisher,
        ["drafter"] = Drafter,
        ["viewer"] = Viewer,
        ["nobody"] = Nobody,
        ["agent"] = Agent,
        ["service"] = ServiceCaller,
    };

    private WebApplication? _app;

    public static Principal P(PrincipalRef who) => Principal.User(who.Id.ToString("N"));

    public RecordingAudit Audit { get; } = new();

    public GrantingCaps Caps { get; } = new();

    public StubGate Gate { get; } = new();

    public InMemoryStatusComponentStore Components { get; } = new();

    public InMemoryStatusIncidentStore Incidents { get; } = new();

    public InMemoryStatusSnapshotStore Snapshots { get; } = new();

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public StatusIncidentsOptions Options { get; } = new()
    {
        Enabled = true,
        SignEnabled = false,
        EnabledSinks = new HashSet<string>(["a", "b"], StringComparer.Ordinal),
    };

    public IIncidentService Service { get; private set; } = null!;

    public HttpClient Client { get; private set; } = null!;

    public static async Task<StatusRig> StartAsync(bool storesBound = true)
    {
        var rig = new StatusRig();
        rig.Caps.Grant(P(Owner), StatusCapabilities.IncidentPublish, StatusCapabilities.IncidentDraft, StatusCapabilities.ComponentManage);
        rig.Caps.Grant(P(Publisher), StatusCapabilities.IncidentPublish, StatusCapabilities.SinkManage);
        rig.Caps.Grant(P(Drafter), StatusCapabilities.IncidentDraft);
        rig.Caps.Grant(P(Viewer), StatusCapabilities.View);
        foreach (var c in DefaultStatusComponents.All)
        {
            await rig.Components.UpsertComponentAsync(c, [], CancellationToken.None);
        }

        var options = new FixedOptions(rig.Options);
        var deny = new StaticDenySetSource(new Dictionary<string, IReadOnlyList<string>>
        {
            [LintRules.AgentName] = ["Zorblax"],
            [LintRules.InternalId] = ["vm-7731"],
        });
        var linter = new PublicTextLinter(deny, options);
        var statusAudit = new StatusAudit(rig.Audit, rig.Clock);
        rig.Service = new IncidentService(rig.Incidents, rig.Components, linter, options, rig.Caps, rig.Gate, statusAudit, rig.Clock);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<TimeProvider>(rig.Clock);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new FakeAuth());
        builder.Services.AddSingleton<IStatusCapabilityChecker>(rig.Caps);
        builder.Services.AddSingleton<IStatusOptionsProvider>(options);
        builder.Services.AddSingleton<IPublicTextLinter>(linter);
        builder.Services.AddSingleton(statusAudit);
        builder.Services.AddSingleton(rig.Service);
        builder.Services.AddSingleton<IStatusSink>(new StubSink("a", false));
        builder.Services.AddSingleton<IStatusSink>(new StubSink("b", true));
        builder.Services.AddSingleton<IStatusSink>(new StubSink("off", false));
        if (storesBound)
        {
            builder.Services.AddSingleton<IStatusIncidentStore>(rig.Incidents);
            builder.Services.AddSingleton<IStatusComponentStore>(rig.Components);
            builder.Services.AddSingleton<IStatusSnapshotStore>(rig.Snapshots);
            builder.Services.AddSingleton(new ComponentAggregator(rig.Components, rig.Incidents, options, rig.Clock));
        }
        else
        {
            builder.Services.AddSingleton<IStatusIncidentStore>(_ => throw new InvalidOperationException("No IStatusIncidentStore is bound."));
            builder.Services.AddSingleton<IStatusComponentStore>(_ => throw new InvalidOperationException("No IStatusComponentStore is bound."));
            builder.Services.AddSingleton<IStatusSnapshotStore>(_ => throw new InvalidOperationException("No IStatusSnapshotStore is bound."));
            builder.Services.AddSingleton<ComponentAggregator>(_ => throw new InvalidOperationException("No stores bound."));
        }

        var app = builder.Build();
        app.MapBazaarStatusIncidentRoutes(GuardAsync);
        await app.StartAsync(TestContext.Current.CancellationToken);
        rig._app = app;
        rig.Client = app.GetTestClient();
        return rig;
    }

    private sealed class FixedOptions(StatusIncidentsOptions value) : IStatusOptionsProvider
    {
        public StatusIncidentsOptions Current => value;
    }

    // Stands in for HttpCallerGuard.Guarded: bearer check through the authenticator, 401 otherwise.
    private static async Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var auth = await http.RequestServices.GetRequiredService<IConnectionAuthenticator>()
            .AuthenticateAsync(token is null ? null : new HelloCredential(token), new DeviceInfo("http", "http", string.Empty), http.RequestAborted);
        return auth.Ok && auth.Principal is not null ? await run(http, auth.Principal) : Results.StatusCode(StatusCodes.Status401Unauthorized);
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, HttpContent? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static JsonContent Json<T>(T value, JsonTypeInfo<T> info) => JsonContent.Create(value, info);

    /// <summary>A draft incident made through the service by the drafter, on the messaging component.</summary>
    public async Task<StatusIncident> DraftAsync(string title = "Delays", string message = "We are looking into delays.")
    {
        var created = await Service.CreateDraftAsync(new NewIncident(title, IncidentImpact.Minor, ["messaging"], message), P(Owner), CancellationToken.None);
        Assert.True(created.IsOk, created.Outcome.ToString());
        return created.Incident!;
    }

    /// <summary>Plants an update straight in the store, as if the deny set had grown after the text was written.</summary>
    public ValueTask PlantUpdateAsync(Guid incidentId, int seq, string message) =>
        Incidents.AppendUpdateAsync(
            new IncidentUpdate(incidentId, seq, 1, IncidentPhase.Identified, message, UpdateState.Draft, P(Owner), Clock.GetUtcNow(), "planted"), CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}
