using Bazaar.Server.AgentSafety.AutoContainment;
using Bazaar.Server.Alerts;
using Bazaar.Server.AuditAnomaly.Alerts;
using Bazaar.Server.AuditAnomaly.KillSwitch;
using Bazaar.Server.AuditAnomaly.Postgres;
using Bazaar.Server.Security.KillSwitch;

namespace Bazaar.Server.AuditAnomaly.Adapters.Tests;

public sealed class AdapterTests
{
    private sealed class Publisher : IAlertPublisher
    {
        public List<AlertPublication> Seen { get; } = [];

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default) => ValueTask.CompletedTask;

        public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default)
        {
            Seen.Add(publication);
            return ValueTask.FromResult<AlertPublishResult?>(null);
        }
    }

    private sealed class Stop : IAgentStop
    {
        public List<string> Engaged { get; } = [];

        public ContainmentReleaseOutcome Outcome { get; set; } = ContainmentReleaseOutcome.Denied;

        public Task EngageAsync(string agentId, string actorId, string reason, CancellationToken ct = default)
        {
            Engaged.Add(agentId);
            return Task.CompletedTask;
        }

        public Task<ContainmentReleaseResult> ResumeAsync(string agentId, string reason, ContainmentReleaseRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContainmentReleaseResult(Outcome));
    }

    private static readonly ContainmentActions _any = ContainmentActions.RevokeLeases;

    [Fact]
    public async Task Alert_goes_out_with_tier_and_ids_only()
    {
        var pub = new Publisher();
        var sink = new AlertsAnomalySink(pub, new AnomalyTierMap());
        var alert = new AnomalyAlert(Guid.NewGuid(), DateTimeOffset.UtcNow, "r1", default, AnomalySeverity.High, "agent-1", "s1", 9, 5, TimeSpan.FromMinutes(1), null);
        await sink.NotifyAsync(alert, AlertAudience.OwnerDevices, TestContext.Current.CancellationToken);
        var p = Assert.Single(pub.Seen);
        Assert.Equal("red", p.TierKey);
        Assert.Equal("owner", p.OwningRole);
        Assert.Equal("agent-1", p.PayloadIds["principal"]);
    }

    [Fact]
    public void Severity_maps_to_tiers() => Assert.Equal("green", new AnomalyTierMap().For(AnomalySeverity.Low));

    [Fact]
    public async Task Agent_scope_engages_the_stop()
    {
        var stop = new Stop();
        var port = new KillSwitchContainmentPort(stop, null!, new AmbientReleaseRequestSource());
        await port.ApplyAsync(new ContainmentTarget(ContainmentScope.Agent, "a1"), _any, TestContext.Current.CancellationToken);
        Assert.Equal(["a1"], stop.Engaged);
    }

    [Fact]
    public async Task Session_scope_is_refused()
    {
        var port = new KillSwitchContainmentPort(new Stop(), null!, new AmbientReleaseRequestSource());
        await Assert.ThrowsAsync<NotSupportedException>(() => port.ApplyAsync(new ContainmentTarget(ContainmentScope.Session, "s1"), _any, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Restore_needs_a_presented_release()
    {
        var port = new KillSwitchContainmentPort(new Stop(), null!, new AmbientReleaseRequestSource());
        await Assert.ThrowsAsync<InvalidOperationException>(() => port.RestoreAsync(new ContainmentTarget(ContainmentScope.Agent, "a1"), _any, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Restore_fails_when_the_switch_denies_and_passes_when_it_releases()
    {
        var releases = new AmbientReleaseRequestSource();
        var stop = new Stop();
        var port = new KillSwitchContainmentPort(stop, null!, releases);
        using var _ = releases.Present(new ContainmentReleaseRequest("a1", "d", [1], DateTimeOffset.UtcNow.AddMinutes(1), [2]));
        var target = new ContainmentTarget(ContainmentScope.Agent, "a1");
        await Assert.ThrowsAsync<InvalidOperationException>(() => port.RestoreAsync(target, _any, TestContext.Current.CancellationToken));
        stop.Outcome = ContainmentReleaseOutcome.Released;
        await port.RestoreAsync(target, _any, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Release_for_another_agent_is_not_handed_out()
    {
        var releases = new AmbientReleaseRequestSource();
        using var _ = releases.Present(new ContainmentReleaseRequest("a1", "d", [1], DateTimeOffset.UtcNow, [2]));
        Assert.Null(releases.For("a2"));
    }

    [Fact]
    public void Data_read_payload_maps_to_an_event()
    {
        var e = PostgresAnomalyEventSource.Map(DateTimeOffset.UnixEpoch, """{"principal":"p","session":"s","object_type":"doc","object_id":"1","result_count":4}""");
        Assert.NotNull(e);
        Assert.Equal(4, e.Count);
        Assert.Equal("p", e.Principal);
    }

    [Fact]
    public void Payload_without_principal_is_skipped()
    {
        Assert.Null(PostgresAnomalyEventSource.Map(DateTimeOffset.UnixEpoch, """{"object_type":"doc"}"""));
        Assert.Null(PostgresAnomalyEventSource.Map(DateTimeOffset.UnixEpoch, "not json"));
    }
}
