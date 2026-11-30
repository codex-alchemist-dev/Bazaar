using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Contracts.Alerts;
using Bazaar.Server.Dashboard;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Alerts.Http.Tests;

/// <summary>The alert routes over the real alert service and life cycle, with a test-only in-memory store.</summary>
public sealed class AlertRouteTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeAuth : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
            ValueTask.FromResult(credential?.Value switch
            {
                "owner" => AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "owner")),
                "human" => AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "human")),
                "agent" => AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "agent")),
                _ => AuthResult.Fail("no"),
            });
    }

    private readonly TestAlertStore _store = new();
    private readonly FakeTimeProvider _time = new(_now);
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _app = await BuildAsync(withStore: true);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task<WebApplication> BuildAsync(bool withStore)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new FakeAuth());
        if (withStore)
        {
            var tiers = AlertTierRegistry.Default;
            var lifecycle = new AlertLifecycle(tiers, k => AlertDefaultPolicies.For(k, tiers), TimeSpan.FromHours(24));
            builder.Services.AddSingleton(tiers);
            builder.Services.AddSingleton(lifecycle);
            builder.Services.AddSingleton<IAlertStore>(_store);
            builder.Services.AddSingleton(new AlertService(lifecycle, _store, [], _time));
            builder.Services.AddSingleton<IAlertActions>(sp => sp.GetRequiredService<AlertService>());
        }

        var app = builder.Build();
        app.MapBazaarAlertRoutes(GuardAsync);
        await app.StartAsync(Ct);
        return app;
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

    private AlertRecord Add(string tier, string fingerprint, AlertState state = AlertState.Open, AlertSourceTrust trust = AlertSourceTrust.Clean, TimeSpan? age = null)
    {
        var alert = new AlertRecord(
            Guid.NewGuid(), "council", "council.escalation", fingerprint, tier, state, "vote:" + fingerprint,
            new Dictionary<string, string> { ["vote"] = fingerprint }, trust, "owner", null,
            _now - (age ?? TimeSpan.Zero), null, null, null, null, null, null, 0, _now);
        _store.Alerts[alert.AlertId] = alert;
        return alert;
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, HttpContent? body = null, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return (client ?? _client).SendAsync(request, Ct);
    }

    private static JsonContent Snooze(DateTimeOffset until) => JsonContent.Create(new AlertSnoozeDto(until), AlertContractsJsonContext.Default.AlertSnoozeDto);

    [Fact]
    public async Task The_owner_lists_live_alerts_as_content_free_rows()
    {
        var yellow = Add("yellow", "a", age: TimeSpan.FromHours(2));
        var red = Add("red", "b");
        Add("green", "c", AlertState.Resolved);

        var response = await SendAsync(HttpMethod.Get, AlertRoutes.List, "owner");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = await response.Content.ReadFromJsonAsync(AlertContractsJsonContext.Default.AlertDtoArray, Ct);
        Assert.NotNull(rows);
        Assert.Equal(new[] { yellow.AlertId, red.AlertId }.Order(), rows.Select(r => r.Id).Order());
        var redRow = rows.Single(r => r.Id == red.AlertId);
        Assert.Equal(("red", "Red", 3, "Bazaar.brush.alert.red", "open", "clean", true), (redRow.TierKey, redRow.TierName, redRow.TierRank, redRow.ThemeToken, redRow.State, redRow.SourceTrust, redRow.CanAct));
        Assert.Equal("council.escalation", redRow.Kind);
        Assert.Equal("b", redRow.PayloadIds["vote"]);
    }

    [Fact]
    public async Task Everyone_but_the_owner_is_refused_and_an_anonymous_caller_is_unauthorised()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, AlertRoutes.List, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, AlertRoutes.List, "human")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, AlertRoutes.List, "agent")).StatusCode);
        var alert = Add("yellow", "a");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, AlertRoutes.Acknowledge(alert.AlertId), "agent")).StatusCode);
        Assert.Equal(AlertState.Open, _store.Alerts[alert.AlertId].State);
    }

    [Fact]
    public async Task Acknowledge_moves_the_alert_and_records_who()
    {
        var alert = Add("yellow", "a");

        var response = await SendAsync(HttpMethod.Post, AlertRoutes.Acknowledge(alert.AlertId), "owner");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = await response.Content.ReadFromJsonAsync(AlertContractsJsonContext.Default.AlertDto, Ct);
        Assert.Equal("acknowledged", row!.State);
        Assert.Equal(AlertState.Acknowledged, _store.Alerts[alert.AlertId].State);
        Assert.Equal("acknowledged", Assert.Single(_store.Events).Kind);
        Assert.Equal(AlertActorKind.Owner, _store.Events[0].ActorKind);
    }

    [Fact]
    public async Task A_hard_tainted_top_tier_alert_is_acknowledged_by_the_owner_only()
    {
        var alert = Add("red", "a", trust: AlertSourceTrust.Hard);

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, AlertRoutes.Acknowledge(alert.AlertId), "agent")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, AlertRoutes.Acknowledge(alert.AlertId), "owner")).StatusCode);
    }

    [Fact]
    public async Task The_top_tier_cannot_be_snoozed_until_acknowledged()
    {
        var alert = Add("red", "a");
        var until = _now.AddHours(2);

        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, AlertRoutes.Snooze(alert.AlertId), "owner", Snooze(until))).StatusCode);
        Assert.Equal(AlertState.Open, _store.Alerts[alert.AlertId].State);

        await SendAsync(HttpMethod.Post, AlertRoutes.Acknowledge(alert.AlertId), "owner");
        var response = await SendAsync(HttpMethod.Post, AlertRoutes.Snooze(alert.AlertId), "owner", Snooze(until));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = await response.Content.ReadFromJsonAsync(AlertContractsJsonContext.Default.AlertDto, Ct);
        Assert.Equal(("snoozed", until), (row!.State, row.SnoozedUntil));
    }

    [Fact]
    public async Task A_snooze_past_the_cap_or_in_the_past_is_refused_and_a_bad_body_is_a_bad_request()
    {
        var alert = Add("yellow", "a");

        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, AlertRoutes.Snooze(alert.AlertId), "owner", Snooze(_now.AddHours(48)))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, AlertRoutes.Snooze(alert.AlertId), "owner", Snooze(_now.AddMinutes(-5)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, AlertRoutes.Snooze(alert.AlertId), "owner", new StringContent("not json"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, AlertRoutes.Snooze(alert.AlertId), "owner")).StatusCode);
        Assert.Equal(AlertState.Open, _store.Alerts[alert.AlertId].State);
    }

    [Fact]
    public async Task Resolve_closes_the_alert_and_it_leaves_the_list()
    {
        var alert = Add("yellow", "a");

        var response = await SendAsync(HttpMethod.Post, AlertRoutes.Resolve(alert.AlertId), "owner");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(AlertState.Resolved, _store.Alerts[alert.AlertId].State);
        var rows = await (await SendAsync(HttpMethod.Get, AlertRoutes.List, "owner")).Content.ReadFromJsonAsync(AlertContractsJsonContext.Default.AlertDtoArray, Ct);
        Assert.Empty(rows!);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Post, AlertRoutes.Resolve(alert.AlertId), "owner")).StatusCode);
    }

    [Fact]
    public async Task An_unknown_alert_is_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, AlertRoutes.Acknowledge(Guid.NewGuid()), "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, AlertRoutes.Resolve(Guid.NewGuid()), "owner")).StatusCode);
    }

    [Fact]
    public async Task Without_an_alert_store_every_route_answers_503()
    {
        await using var bare = await BuildAsync(withStore: false);
        var client = bare.GetTestClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(HttpMethod.Get, AlertRoutes.List, "owner", client: client)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(HttpMethod.Post, AlertRoutes.Acknowledge(Guid.NewGuid()), "owner", client: client)).StatusCode);
    }

    [Fact]
    public void A_tier_the_operator_removed_keeps_its_key_and_the_conventional_token()
    {
        var alert = Add("blue", "z");

        var row = AlertDtoMapper.ToDto(alert, AlertTierRegistry.Default, canAct: false);

        Assert.Equal(("blue", "blue", 0, "Bazaar.brush.alert.blue", false), (row.TierKey, row.TierName, row.TierRank, row.ThemeToken, row.CanAct));
    }

    [Fact]
    public async Task The_dashboard_section_counts_open_alerts_per_tier_for_the_owner_only()
    {
        Add("red", "a");
        Add("yellow", "b");
        Add("yellow", "c");
        Add("yellow", "d", AlertState.Acknowledged);
        var source = new AlertDashboardSource(_store, AlertTierRegistry.Default);

        var owner = await source.ReadAsync(new DashboardViewer(Guid.NewGuid(), "owner"), null, Ct);
        var human = await source.ReadAsync(new DashboardViewer(Guid.NewGuid(), "human"), null, Ct);

        Assert.Equal("Open alerts", owner!.Title);
        Assert.Equal(new[] { ("Red", "1"), ("Yellow", "2"), ("Green", "0") }, owner.Items.Select(i => (i.Label, i.Value)).ToArray());
        Assert.Null(human);
    }

    [Fact]
    public async Task The_dashboard_section_is_left_out_when_nothing_is_open_or_there_is_no_store()
    {
        Add("yellow", "a", AlertState.Acknowledged);

        Assert.Null(await new AlertDashboardSource(_store, AlertTierRegistry.Default).ReadAsync(new DashboardViewer(Guid.NewGuid(), "owner"), null, Ct));
        Assert.Null(await new AlertDashboardSource(null, AlertTierRegistry.Default).ReadAsync(new DashboardViewer(Guid.NewGuid(), "owner"), null, Ct));
    }

    [Fact]
    public void The_component_needs_the_alert_module_and_provides_the_adapter()
    {
        var manifest = AlertsHttpComponent.ManifestDefinition;

        Assert.Equal("alerts-http", manifest.Id);
        Assert.Equal(["alerts"], manifest.DependsOn);
        Assert.Contains("feature:alerts-http", manifest.Provides);
    }
}

/// <summary>Test-only in-memory store with the Postgres store's contract: one live alert per fingerprint, append-only events.</summary>
internal sealed class TestAlertStore : IAlertStore
{
    public Dictionary<Guid, AlertRecord> Alerts { get; } = [];

    public List<AlertEvent> Events { get; } = [];

    public ValueTask<AlertRecord?> FindOpenByFingerprintAsync(string fingerprint, CancellationToken ct = default) =>
        ValueTask.FromResult(Alerts.Values.FirstOrDefault(a => a.Fingerprint == fingerprint && a.State is not (AlertState.Resolved or AlertState.Expired)));

    public ValueTask<AlertRecord?> GetAsync(Guid alertId, CancellationToken ct = default) => ValueTask.FromResult(Alerts.GetValueOrDefault(alertId));

    public ValueTask SaveAsync(AlertRecord alert, AlertEvent change, CancellationToken ct = default)
    {
        Alerts[alert.AlertId] = alert;
        Events.Add(change);
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<AlertRecord>> ListLiveAsync(int limit, CancellationToken ct = default) =>
        ValueTask.FromResult<IReadOnlyList<AlertRecord>>(Alerts.Values.Where(a => a.State is not (AlertState.Resolved or AlertState.Expired)).OrderBy(a => a.OpenedAt).Take(limit).ToList());

    public ValueTask<IReadOnlyList<AlertEvent>> ListEventsAsync(Guid alertId, CancellationToken ct = default) =>
        ValueTask.FromResult<IReadOnlyList<AlertEvent>>(Events.Where(e => e.AlertId == alertId).ToList());
}
