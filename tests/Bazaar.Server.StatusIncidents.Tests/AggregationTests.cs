using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.StatusIncidents.Tests;

/// <summary>Doc 77 sections 8 and 15, and the manifest rows of section 4.</summary>
public sealed class AggregationTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;

    [Fact]
    public void Manifest_is_an_optional_first_party_module_with_the_documented_edges()
    {
        var m = StatusIncidentsComponent.ManifestDefinition;

        Assert.Equal("status-incidents", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["audit", "identity"], m.DependsOn);
        Assert.Equal(["kodo", "web-admin"], m.SoftDependsOn);
        Assert.Equal("status_incidents", m.MigrationNamespace);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.Tags!);
    }

    [Fact]
    public void Settings_have_the_documented_defaults_and_loosening_needs_approval()
    {
        Assert.False(StatusIncidentsSettings.Enabled.Default);
        Assert.Equal(PublishApprovalMode.Owner, StatusIncidentsSettings.PublishApproval.Default);
        Assert.Equal(FreeTextMode.Lint, StatusIncidentsSettings.FreeText.Default);
        Assert.True(StatusIncidentsSettings.SignEnabled.Default);
        Assert.False(StatusIncidentsSettings.AgentDraft.Default);
        Assert.False(StatusIncidentsSettings.PolicyAutoPublish.Default);
        Assert.Equal(300, StatusIncidentsSettings.SnapshotInterval.Default);
        Assert.Equal(1200, StatusIncidentsSettings.SnapshotValidFor.Default);
        Assert.Equal(90, StatusIncidentsSettings.UptimeWindowDays.Default);
        Assert.Equal("Service status", StatusIncidentsSettings.PageTitle.Default);

        var actor = new SettingActor(Cdax.Core.Principal.System("setup.plan"), SettingRole.Operator);
        Assert.Equal(SettingWriteOutcome.PendingApproval, Eval(StatusIncidentsSettings.PublishApproval, "\"capability\"", actor).Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(StatusIncidentsSettings.PublishApproval, "\"owner\"", actor).Outcome);
        Assert.Equal(SettingWriteOutcome.PendingApproval, Eval(StatusIncidentsSettings.Enabled, "true", actor).Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(StatusIncidentsSettings.SnapshotInterval, "30", actor).Outcome);
    }

    private static SettingEvaluation Eval(SettingDefinition definition, string json, SettingActor actor)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return definition.Evaluate(actor, doc.RootElement);
    }

    [Fact]
    public async Task A_blip_shorter_than_the_damping_time_never_becomes_public()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Signal("Messaging", SignalState.Degraded);

        Assert.Equal(ComponentState.Operational, await StateAsync(rig, "messaging"));
        rig.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(ComponentState.Operational, await StateAsync(rig, "messaging"));
        rig.SetSignal("Messaging", SignalState.Operational);
        rig.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(ComponentState.Operational, await StateAsync(rig, "messaging"));
    }

    [Fact]
    public async Task Degraded_holds_five_minutes_and_outage_ten_then_recovery_takes_five_of_green()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Signal("Messaging", SignalState.Outage);
        _ = await StateAsync(rig, "messaging");

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(ComponentState.Degraded, await StateAsync(rig, "messaging"));
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(ComponentState.Outage, await StateAsync(rig, "messaging"));

        rig.SetSignal("Messaging", SignalState.Operational);
        _ = await StateAsync(rig, "messaging");
        rig.Clock.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(ComponentState.Outage, await StateAsync(rig, "messaging"));
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(ComponentState.Operational, await StateAsync(rig, "messaging"));
    }

    [Fact]
    public async Task A_component_takes_the_worst_state_of_its_sources()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        await rig.Components.UpsertComponentAsync(
            new StatusComponent("messaging", "Messaging", 2),
            [
                new ComponentSource("messaging", ComponentSourceKinds.KodoCategory, "Messaging"),
                new ComponentSource("messaging", ComponentSourceKinds.KodoCategory, "Queues"),
            ],
            _ct);
        rig.Signal("Messaging", SignalState.Operational);
        rig.Signal("Queues", SignalState.Degraded);
        _ = await StateAsync(rig, "messaging");
        rig.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(ComponentState.Degraded, await StateAsync(rig, "messaging"));
    }

    [Fact]
    public async Task Unknown_or_missing_signal_is_degraded_with_a_reason_never_operational()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Signal("Core", SignalState.Operational);
        _ = await rig.Aggregator.EvaluateAsync(_ct);
        rig.Clock.Advance(TimeSpan.FromMinutes(6));

        var view = (await rig.Aggregator.EvaluateAsync(_ct)).Single(c => c.Component.Id == "messaging");

        Assert.Equal(ComponentState.Degraded, view.State);
        Assert.Equal(ComponentAggregator.UnknownReason, view.Reason);
        Assert.Equal(ComponentState.Operational, (await rig.Aggregator.EvaluateAsync(_ct)).Single(c => c.Component.Id == "core-service").State);
    }

    [Fact]
    public async Task Without_a_status_source_the_module_runs_on_manual_status_alone()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var aggregator = new ComponentAggregator(rig.Components, rig.Incidents, rig.Options, rig.Clock, null);

        var view = await aggregator.EvaluateAsync(_ct);

        Assert.All(view, c => Assert.Equal(ComponentState.Operational, c.State));
    }

    [Fact]
    public async Task A_manual_override_wins_until_it_expires_and_is_audited_with_its_principal()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Signal("Messaging", SignalState.Operational);
        var until = rig.Clock.GetUtcNow().AddMinutes(30);

        var outcome = await rig.Service.SetOverrideAsync("messaging", ComponentState.Outage, "planned", until, Rig.Owner, _ct);

        Assert.Equal(IncidentOutcome.Ok, outcome);
        Assert.Equal(ComponentState.Outage, await StateAsync(rig, "messaging"));
        rig.Clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal(ComponentState.Operational, await StateAsync(rig, "messaging"));
        var entry = Assert.Single(rig.Audit.Entries, e => e.Kind == StatusAuditKinds.ComponentOverride);
        Assert.Equal("user:owner", entry.Actor);
    }

    [Fact]
    public async Task Only_a_user_with_component_manage_may_override()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        var until = rig.Clock.GetUtcNow().AddHours(1);

        Assert.Equal(IncidentOutcome.Denied, await rig.Service.SetOverrideAsync("messaging", ComponentState.Outage, "x", until, Rig.Staff, _ct));
        Assert.Equal(IncidentOutcome.Denied, await rig.Service.SetOverrideAsync("messaging", ComponentState.Outage, "x", until, Rig.AgentP, _ct));
    }

    [Fact]
    public async Task A_published_maintenance_window_shows_maintenance_and_is_left_out_of_uptime()
    {
        var rig = new Rig();
        await rig.SeedComponentsAsync();
        rig.Signal("Messaging", SignalState.Operational);
        _ = await rig.Aggregator.EvaluateAsync(_ct);
        var start = rig.Clock.GetUtcNow().AddMinutes(1);
        var created = await rig.Service.CreateMaintenanceDraftAsync(new NewMaintenance("Planned upgrade", start, start.AddMinutes(10), ["messaging"]), Rig.Staff, _ct);
        Assert.True((await rig.Service.PublishMaintenanceAsync(created.Maintenance!.Id, Rig.Staff, _ct)).IsOk);

        for (var i = 0; i < 12; i++)
        {
            rig.Clock.Advance(TimeSpan.FromMinutes(1));
            _ = await rig.Aggregator.EvaluateAsync(_ct);
        }

        var samples = await rig.Components.ListSamplesAsync(DateTimeOffset.MinValue, _ct);
        Assert.Contains(samples, s => s.ComponentId == "messaging" && s.State == ComponentState.Maintenance);
        var uptime = UptimeCalculator.Compute(DefaultStatusComponents.All, samples, rig.Clock.GetUtcNow(), 90);
        Assert.Equal(10000, uptime.Single(u => u.ComponentId == "messaging").Permyriad);
    }

    [Fact]
    public void Uptime_counts_outage_and_missing_minutes_as_down_and_no_samples_as_null()
    {
        var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var comp = new[] { new StatusComponent("a", "A", 1), new StatusComponent("b", "B", 2) };
        var samples = Enumerable.Range(0, 10)
            .Select(i => new ComponentSample("a", now.AddMinutes(-9 + i), i < 2 ? ComponentState.Outage : ComponentState.Operational))
            .ToList();

        var result = UptimeCalculator.Compute(comp, samples, now, 90);

        Assert.Equal(8000, result.Single(u => u.ComponentId == "a").Permyriad);
        Assert.Null(result.Single(u => u.ComponentId == "b").Permyriad);
    }

    [Fact]
    public void Uptime_is_computed_from_the_modules_own_samples_not_from_an_external_journal()
    {
        // The calculator's only inputs are the component list and ComponentSample rows (doc 77 section 8.3).
        var parameters = typeof(UptimeCalculator).GetMethod(nameof(UptimeCalculator.Compute))!.GetParameters().Select(p => p.ParameterType).ToArray();

        Assert.Equal(
            [typeof(IReadOnlyList<StatusComponent>), typeof(IReadOnlyList<ComponentSample>), typeof(DateTimeOffset), typeof(int)],
            parameters);
    }

    private static async Task<ComponentState> StateAsync(Rig rig, string id) =>
        (await rig.Aggregator.EvaluateAsync(_ct)).Single(c => c.Component.Id == id).State;
}
