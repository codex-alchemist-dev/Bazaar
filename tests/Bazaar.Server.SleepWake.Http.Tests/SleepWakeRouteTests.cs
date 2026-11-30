using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Contracts.Monitor;
using Bazaar.Roles.Abstractions;
using Bazaar.Server.Wire.Connection;
using Cdax.Core.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Principal = Cdax.Core.Principal;

namespace Bazaar.Server.SleepWake.Http.Tests;

/// <summary>The sleep-wake routes over a recording coordinator and a fake permission checker (docs/design/75 section 5.3).</summary>
public sealed class SleepWakeRouteTests : IAsyncLifetime
{
    private static readonly Guid _aliceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _bobId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _ownerId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Coordinator : ISleepCoordinator
    {
        public List<(string Op, string Service, Principal By, string Reason)> Calls { get; } = [];

        public Exception? Throws { get; set; }

        public ValueTask EnsureAwakeAsync(string serviceId, WakeReason reason, Principal by, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask ForceWakeAsync(string serviceId, Principal by, string reason, CancellationToken ct) => Record("force_wake", serviceId, by, reason);

        public ValueTask SleepNowAsync(string serviceId, Principal by, string reason, CancellationToken ct) => Record("sleep_now", serviceId, by, reason);

        private ValueTask Record(string op, string serviceId, Principal by, string reason)
        {
            if (Throws is not null)
            {
                throw Throws;
            }

            Calls.Add((op, serviceId, by, reason));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Reader : ISleepStateReader
    {
        public SleepStatus Status(string serviceId) => All().FirstOrDefault(s => s.ServiceId == serviceId)
            ?? new SleepStatus(serviceId, SleepPolicy.Never, SleepState.NeverSleeps, null, null, 0, "no profile");

        public IReadOnlyList<SleepStatus> All() =>
        [
            new("llama", SleepPolicy.IdleTimeout, SleepState.Sleeping, new DateTimeOffset(2026, 11, 30, 11, 0, 0, TimeSpan.Zero), null, 2),
            new("auth", SleepPolicy.Never, SleepState.NeverSleeps, null, null, 0, "floor service"),
            new("embedder", SleepPolicy.ScheduledOnly, SleepState.Failed, null, new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), 0, "wake timed out"),
        ];
    }

    /// <summary>Allows exactly the (principal id, capability) pairs it was given and records every question.</summary>
    private sealed class Checker(params Guid[] allowed) : IPermissionChecker
    {
        public List<(Guid Id, string Capability, Scope Scope)> Asked { get; } = [];

        public Task<bool> IsAllowedAsync(Guid principalId, Bazaar.Roles.Abstractions.PrincipalKind kind, Capability capability, Scope scope, CancellationToken ct = default)
        {
            Asked.Add((principalId, capability.Value, scope));
            return Task.FromResult(allowed.Contains(principalId) && capability.Value == SleepWakeCapabilities.Control && scope == Scope.Instance);
        }
    }

    private sealed class ThrowingChecker : IPermissionChecker
    {
        public Task<bool> IsAllowedAsync(Guid principalId, Bazaar.Roles.Abstractions.PrincipalKind kind, Capability capability, Scope scope, CancellationToken ct = default) =>
            throw new InvalidOperationException("role store down");
    }

    private sealed class Sink : ISleepWakeEventSink
    {
        public List<SleepWakeEvent> Events { get; } = [];

        public bool Throws { get; set; }

        public ValueTask PublishAsync(SleepWakeEvent evt, CancellationToken ct)
        {
            if (Throws)
            {
                throw new InvalidOperationException("audit down");
            }

            Events.Add(evt);
            return ValueTask.CompletedTask;
        }
    }

    private readonly Coordinator _coordinator = new();
    private readonly Sink _sink = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        // Alice holds the control grant. The owner, Bob and the agent do not: the gate is the role, not the owner kind.
        _app = await BuildAsync(new Checker(_aliceId), withModule: true);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private async Task<WebApplication> BuildAsync(IPermissionChecker? checker, bool withModule)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        if (withModule)
        {
            builder.Services.AddSingleton<ISleepCoordinator>(_coordinator);
            builder.Services.AddSingleton<ISleepStateReader>(new Reader());
            builder.Services.AddSingleton<ISleepWakeEventSink>(_sink);
        }

        if (checker is not null)
        {
            builder.Services.AddSingleton(checker);
        }

        var app = builder.Build();
        app.MapBazaarSleepWakeRoutes(GuardAsync);
        await app.StartAsync(Ct);
        return app;
    }

    // Stands in for HttpCallerGuard.Guarded: a bearer name picks the principal, anything else is 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        PrincipalRef? principal = token switch
        {
            "alice" => new PrincipalRef(_aliceId, "human"),
            "bob" => new PrincipalRef(_bobId, "human"),
            "owner" => new PrincipalRef(_ownerId, "owner"),
            "agent" => new PrincipalRef(_aliceId, "agent"),
            _ => null,
        };
        return principal is null ? Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized)) : run(http, principal);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, string? reason = "restarting after a driver update", HttpClient? client = null, string? rawBody = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (method == HttpMethod.Post)
        {
            request.Content = rawBody is not null
                ? new StringContent(rawBody, System.Text.Encoding.UTF8, "application/json")
                : JsonContent.Create(new SleepActionRequestDto(reason!), MonitorJsonContext.Default.SleepActionRequestDto);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return (client ?? _client).SendAsync(request, Ct);
    }

    private static async Task<SleepActionReplyDto> ReplyAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync(MonitorJsonContext.Default.SleepActionReplyDto, Ct))!;

    [Fact]
    public void The_manifest_is_an_optional_adapter_over_sleep_wake()
    {
        var manifest = SleepWakeHttpComponent.ManifestDefinition;
        Assert.Equal("sleep-wake-http", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Adapter, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["sleep-wake"], manifest.DependsOn);
        Assert.Equal(["roles"], manifest.SoftDependsOn);
    }

    [Fact]
    public async Task An_anonymous_caller_is_unauthorised_and_an_agent_is_denied_on_every_route()
    {
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, SleepWakeRoutes.State),
            (HttpMethod.Post, SleepWakeRoutes.ForceWake("llama")),
            (HttpMethod.Post, SleepWakeRoutes.SleepNow("llama")),
        })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(method, path, null)).StatusCode);
            var denied = await SendAsync(method, path, "agent");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }

        Assert.Empty(_coordinator.Calls);
    }

    [Fact]
    public async Task The_state_lists_every_service_with_snake_case_names_and_tells_the_viewer_whether_they_may_force()
    {
        var response = await SendAsync(HttpMethod.Get, SleepWakeRoutes.State, "alice");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var snapshot = (await response.Content.ReadFromJsonAsync(MonitorJsonContext.Default.SleepSnapshotDto, Ct))!;
        Assert.True(snapshot.CanForce);
        Assert.Equal(["auth", "embedder", "llama"], snapshot.Rows.Select(r => r.ServiceId));
        var llama = snapshot.Rows.Single(r => r.ServiceId == "llama");
        Assert.Equal(("idle_timeout", "sleeping", 2), (llama.Policy, llama.State, llama.WakesLastHour));
        Assert.Equal(("never", "never_sleeps", "floor service"), (snapshot.Rows[0].Policy, snapshot.Rows[0].State, snapshot.Rows[0].Reason));
        Assert.Equal(("scheduled_only", "failed"), (snapshot.Rows[1].Policy, snapshot.Rows[1].State));

        var owner = (await (await SendAsync(HttpMethod.Get, SleepWakeRoutes.State, "owner")).Content.ReadFromJsonAsync(MonitorJsonContext.Default.SleepSnapshotDto, Ct))!;
        Assert.False(owner.CanForce);
        Assert.Equal(3, owner.Rows.Count);
    }

    [Fact]
    public async Task A_holder_of_the_grant_force_wakes_a_service_as_themselves_with_the_reason()
    {
        var response = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(MonitorOutcomes.Ok, (await ReplyAsync(response)).Outcome);
        var call = Assert.Single(_coordinator.Calls);
        Assert.Equal(("force_wake", "llama", "restarting after a driver update"), (call.Op, call.Service, call.Reason));
        Assert.Equal(Principal.User(_aliceId.ToString("N")), call.By);
    }

    [Fact]
    public async Task A_holder_of_the_grant_can_sleep_a_service_now()
    {
        var response = await SendAsync(HttpMethod.Post, SleepWakeRoutes.SleepNow("embedder"), "alice", reason: "  free the GPU  ");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(_coordinator.Calls);
        Assert.Equal(("sleep_now", "embedder", "free the GPU"), (call.Op, call.Service, call.Reason));
    }

    [Theory]
    [InlineData("bob")]
    [InlineData("owner")]
    public async Task A_member_without_the_grant_is_denied_both_actions_even_the_owner_kind(string caller)
    {
        foreach (var path in new[] { SleepWakeRoutes.ForceWake("llama"), SleepWakeRoutes.SleepNow("llama") })
        {
            var response = await SendAsync(HttpMethod.Post, path, caller);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(MonitorOutcomes.Denied, (await ReplyAsync(response)).Outcome);
        }

        Assert.Empty(_coordinator.Calls);
    }

    [Fact]
    public async Task The_grant_is_asked_at_instance_scope_under_the_documented_capability()
    {
        var checker = new Checker(_aliceId);
        await using var app = await BuildAsync(checker, withModule: true);

        await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice", client: app.GetTestClient());

        var asked = Assert.Single(checker.Asked);
        Assert.Equal((_aliceId, "kodo.control.restart", Scope.Instance), asked);
    }

    [Fact]
    public async Task With_no_permission_checker_bound_the_actions_are_denied_and_the_state_cannot_force()
    {
        await using var app = await BuildAsync(checker: null, withModule: true);
        var client = app.GetTestClient();

        var denied = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice", client: client);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var snapshot = (await (await SendAsync(HttpMethod.Get, SleepWakeRoutes.State, "alice", client: client)).Content.ReadFromJsonAsync(MonitorJsonContext.Default.SleepSnapshotDto, Ct))!;
        Assert.False(snapshot.CanForce);
        Assert.Empty(_coordinator.Calls);
    }

    [Fact]
    public async Task A_permission_checker_that_throws_means_no()
    {
        await using var app = await BuildAsync(new ThrowingChecker(), withModule: true);

        var response = await SendAsync(HttpMethod.Post, SleepWakeRoutes.SleepNow("llama"), "alice", client: app.GetTestClient());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_coordinator.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_action_needs_a_reason(string? reason)
    {
        var response = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice", reason ?? string.Empty, rawBody: reason is null ? "{}" : null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var reply = await ReplyAsync(response);
        Assert.Equal((MonitorOutcomes.Refused, "reason_required"), (reply.Outcome, reply.Reason));
        Assert.Empty(_coordinator.Calls);
    }

    [Fact]
    public async Task A_too_long_or_malformed_reason_is_refused()
    {
        var tooLong = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice", new string('x', SleepWakeEndpoints.MaxReasonLength + 1));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var junk = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice", rawBody: "{not json");
        Assert.Equal(HttpStatusCode.BadRequest, junk.StatusCode);
        Assert.Empty(_coordinator.Calls);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("Bad Id")]
    public async Task An_unknown_or_malformed_service_is_not_found_and_nothing_runs(string service)
    {
        var response = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake(service), "alice");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("unknown_service", (await ReplyAsync(response)).Reason);
        Assert.Empty(_coordinator.Calls);
    }

    [Fact]
    public async Task A_refused_sleep_is_data_with_the_modules_reason()
    {
        _coordinator.Throws = new SleepRefusedException("auth", "its policy is never.");

        var response = await SendAsync(HttpMethod.Post, SleepWakeRoutes.SleepNow("auth"), "alice");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var reply = await ReplyAsync(response);
        Assert.Equal((MonitorOutcomes.Refused, "its policy is never."), (reply.Outcome, reply.Reason));
    }

    [Fact]
    public async Task A_failed_wake_is_data_with_the_failure()
    {
        _coordinator.Throws = new WakeFailedException("llama", "did not become ready in 30 s");

        var response = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var reply = await ReplyAsync(response);
        Assert.Equal((MonitorOutcomes.Failed, "did not become ready in 30 s"), (reply.Outcome, reply.Reason));
    }

    private void AssertDenied(string principalToken, string action, string service, string code)
    {
        var evt = Assert.Single(_sink.Events);
        Assert.Equal(SleepWakeEventKinds.ActionDenied, evt.Kind);
        Assert.Equal("sleepwake.action.denied", AuditSleepWakeEventSink.AuditKind(evt.Kind));
        Assert.Equal((service, action, code), (evt.ServiceId, evt.Trigger, evt.Reason));
        Assert.Equal(principalToken, evt.Actor.ToString());
    }

    [Theory]
    [InlineData("bob", "force_wake")]
    [InlineData("owner", "sleep_now")]
    public async Task A_denied_action_is_audited_with_the_caller_service_and_action_but_never_the_reason_body(string caller, string action)
    {
        var path = action == "force_wake" ? SleepWakeRoutes.ForceWake("llama") : SleepWakeRoutes.SleepNow("llama");

        var response = await SendAsync(HttpMethod.Post, path, caller, reason: "a very private free-text reason");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var id = caller == "bob" ? _bobId : _ownerId;
        AssertDenied(Principal.User(id.ToString("N")).ToString(), action, "llama", "no_capability");
        Assert.DoesNotContain("private", _sink.Events[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_or_throwing_checker_and_a_non_member_are_audited_as_denied()
    {
        await using (var none = await BuildAsync(checker: null, withModule: true))
        {
            await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice", client: none.GetTestClient());
        }

        await using (var throwing = await BuildAsync(new ThrowingChecker(), withModule: true))
        {
            await SendAsync(HttpMethod.Post, SleepWakeRoutes.SleepNow("llama"), "alice", client: throwing.GetTestClient());
        }

        await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "agent");

        Assert.Equal(["no_capability", "no_capability", "not_member"], _sink.Events.Select(e => e.Reason));
        Assert.All(_sink.Events, e => Assert.Equal(SleepWakeEventKinds.ActionDenied, e.Kind));
        Assert.Empty(_coordinator.Calls);
    }

    [Fact]
    public async Task A_hostile_service_id_never_reaches_the_audit_entry()
    {
        await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("Bad Id%0A"), "bob");

        Assert.Equal("invalid", Assert.Single(_sink.Events).ServiceId);
    }

    [Fact]
    public async Task A_failing_audit_sink_does_not_change_the_refusal()
    {
        _sink.Throws = true;

        var response = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "bob");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(MonitorOutcomes.Denied, (await ReplyAsync(response)).Outcome);
    }

    [Fact]
    public async Task Allowed_actions_a_validation_failure_and_state_reads_are_not_denial_audits()
    {
        await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice");
        await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice", rawBody: "{}");
        await SendAsync(HttpMethod.Get, SleepWakeRoutes.State, "agent");

        Assert.Empty(_sink.Events);
    }

    [Fact]
    public void The_denied_kind_maps_to_the_documented_audit_kind_and_keeps_the_others()
    {
        Assert.Equal("sleepwake.action.denied", AuditSleepWakeEventSink.AuditKind(SleepWakeEventKinds.ActionDenied));
        Assert.Equal("sleepwake.policy.changed", AuditSleepWakeEventSink.AuditKind(SleepWakeEventKinds.PolicyChanged));
        Assert.Equal("sleepwake.force_wake", AuditSleepWakeEventSink.AuditKind(SleepWakeEventKinds.ForceWake));
    }

    [Fact]
    public async Task Without_the_sleep_wake_services_every_route_answers_unavailable()
    {
        await using var app = await BuildAsync(new Checker(_aliceId), withModule: false);
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(HttpMethod.Get, SleepWakeRoutes.State, "alice", client: client)).StatusCode);
        var action = await SendAsync(HttpMethod.Post, SleepWakeRoutes.ForceWake("llama"), "alice", client: client);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, action.StatusCode);
        Assert.Equal(MonitorOutcomes.Unavailable, (await ReplyAsync(action)).Outcome);
    }
}
