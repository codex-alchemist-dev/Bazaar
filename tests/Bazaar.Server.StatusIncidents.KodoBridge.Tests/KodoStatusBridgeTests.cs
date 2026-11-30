using Bazaar.Server.Kodo;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Server.StatusIncidents.KodoBridge;
using Cdax.Core;
using Cdax.Kodo.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.StatusIncidents.KodoBridge.Tests;

public sealed class KodoStatusBridgeTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeKodo : IKodoStatusSource
    {
        public bool Enabled { get; set; } = true;

        public KodoStatusSnapshotDto? Latest { get; set; }

        public IReadOnlyList<KodoJournalEntryView> RecentJournal(int limit) => [];

        public KodoJournalProofView? JournalProof(long sequence) => null;
    }

    private static KodoStatusSnapshotDto Snapshot(string state, string? underlying, DateTimeOffset asOf, params (string Id, string Wire)[] components) =>
        new(1, 1, new KodoStatusDto(state, underlying, 50, asOf, []), null,
            components.Select(c => new KodoComponentDto(c.Id, c.Wire, c.Wire == "green" ? null : "SECRET internal cause text", asOf)).ToList());

    private static (KodoStatusBridge Bridge, FakeKodo Kodo, FakeTimeProvider Clock) Make()
    {
        var kodo = new FakeKodo();
        var clock = new FakeTimeProvider(_now);
        return (new KodoStatusBridge(kodo, clock), kodo, clock);
    }

    [Fact]
    public void Manifest_is_an_optional_adapter_that_depends_on_status_incidents_and_kodo()
    {
        var m = KodoBridgeComponent.ManifestDefinition;

        Assert.Equal("status-incidents-kodo-bridge", m.Id);
        Assert.Equal(ComponentKind.Adapter, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["status-incidents", "kodo"], m.DependsOn);
        Assert.Empty(m.SoftDependsOn ?? []);
    }

    [Fact]
    public void Registration_binds_both_ports_to_one_bridge()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IKodoStatusSource>(new FakeKodo());
        new KodoBridgeComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();

        Assert.Same(sp.GetRequiredService<IPublicStatusSource>(), sp.GetRequiredService<IIncidentSuggestionSource>());
    }

    [Theory]
    [InlineData("green", SignalState.Operational)]
    [InlineData("amber", SignalState.Degraded)]
    [InlineData("red", SignalState.Outage)]
    [InlineData("unknown", SignalState.Unknown)]
    [InlineData("purple", SignalState.Unknown)]
    [InlineData(null, SignalState.Unknown)]
    public void Wire_colours_map_and_unrecognised_is_never_operational(string? wire, SignalState expected) =>
        Assert.Equal(expected, KodoStatusBridge.MapState(wire));

    [Fact]
    public async Task Signals_follow_the_components_of_a_fresh_snapshot()
    {
        var (bridge, kodo, _) = Make();
        kodo.Latest = Snapshot("degraded", null, _now, ("Messaging", "green"), ("Core", "red"), ("Auto", "amber"));

        var signals = await bridge.ReadSignalsAsync(_ct);

        Assert.Equal(3, signals.Count);
        Assert.All(signals, s => Assert.Equal(ComponentSourceKinds.KodoCategory, s.SourceKind));
        Assert.Equal(SignalState.Outage, signals.Single(s => s.SourceRef == "Core").State);
        Assert.Equal(SignalState.Degraded, signals.Single(s => s.SourceRef == "Auto").State);
    }

    [Fact]
    public async Task Disabled_missing_or_stale_kodo_gives_no_signals_and_no_suggestions()
    {
        var (bridge, kodo, clock) = Make();
        kodo.Enabled = false;
        kodo.Latest = Snapshot("frozen", "failing", _now, ("Core", "red"));
        Assert.Empty(await bridge.ReadSignalsAsync(_ct));
        Assert.Empty(await bridge.ReadSuggestionsAsync(_ct));

        kodo.Enabled = true;
        kodo.Latest = null;
        Assert.Empty(await bridge.ReadSignalsAsync(_ct));

        kodo.Latest = Snapshot("frozen", "failing", _now, ("Core", "red"));
        clock.Advance(KodoAdminViews.DefaultStaleAfter + TimeSpan.FromSeconds(1));
        Assert.Empty(await bridge.ReadSignalsAsync(_ct));
        Assert.Empty(await bridge.ReadSuggestionsAsync(_ct));
    }

    [Fact]
    public async Task Incident_mode_suggests_one_draft_naming_only_unhealthy_categories()
    {
        var (bridge, kodo, _) = Make();
        kodo.Latest = Snapshot("frozen", "failing", _now, ("Messaging", "green"), ("Core", "red"), ("Auto", "amber"));

        var suggestions = await bridge.ReadSuggestionsAsync(_ct);

        var s = Assert.Single(suggestions);
        Assert.False(s.Resolved);
        Assert.Equal(["Auto", "Core"], s.Categories);
        Assert.Equal(IncidentImpact.Critical, s.Severity);
        Assert.Equal(KodoStatusBridge.IncidentRef, s.KodoIncidentRef);
    }

    [Fact]
    public async Task A_suggestion_carries_no_kodo_text()
    {
        var (bridge, kodo, _) = Make();
        kodo.Latest = Snapshot("frozen", "failing", _now, ("Core", "red"));

        var s = Assert.Single(await bridge.ReadSuggestionsAsync(_ct));

        var all = string.Join('|', s.Fingerprint, s.KodoIncidentRef, string.Join(',', s.Categories));
        Assert.DoesNotContain("SECRET", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_incident_mode_means_no_suggestion()
    {
        var (bridge, kodo, _) = Make();
        kodo.Latest = Snapshot("degraded", null, _now, ("Core", "amber"));

        Assert.Empty(await bridge.ReadSuggestionsAsync(_ct));
    }

    [Fact]
    public async Task Leaving_incident_mode_suggests_resolved_with_the_same_identity_until_the_next_incident()
    {
        var (bridge, kodo, _) = Make();
        kodo.Latest = Snapshot("frozen", "degraded", _now, ("Core", "amber"));
        var open = Assert.Single(await bridge.ReadSuggestionsAsync(_ct));

        kodo.Latest = Snapshot("healthy", null, _now, ("Core", "green"));
        var closed = Assert.Single(await bridge.ReadSuggestionsAsync(_ct));
        var again = Assert.Single(await bridge.ReadSuggestionsAsync(_ct));

        Assert.True(closed.Resolved);
        Assert.Equal(open.Fingerprint, closed.Fingerprint);
        Assert.Equal(open.KodoIncidentRef, closed.KodoIncidentRef);
        Assert.Equal(open.Categories, closed.Categories);
        Assert.Equal(closed, again with { });
    }

    [Fact]
    public async Task A_stale_snapshot_never_resolves_an_open_incident()
    {
        var (bridge, kodo, clock) = Make();
        kodo.Latest = Snapshot("frozen", "failing", _now, ("Core", "red"));
        _ = await bridge.ReadSuggestionsAsync(_ct);

        clock.Advance(TimeSpan.FromMinutes(10));

        Assert.Empty(await bridge.ReadSuggestionsAsync(_ct));
    }

    [Fact]
    public async Task A_new_incident_replaces_the_remembered_resolution()
    {
        var (bridge, kodo, _) = Make();
        kodo.Latest = Snapshot("frozen", "degraded", _now, ("Core", "amber"));
        _ = await bridge.ReadSuggestionsAsync(_ct);
        kodo.Latest = Snapshot("healthy", null, _now, ("Core", "green"));
        _ = await bridge.ReadSuggestionsAsync(_ct);

        kodo.Latest = Snapshot("frozen", "failing", _now, ("Messaging", "red"));
        var s = Assert.Single(await bridge.ReadSuggestionsAsync(_ct));

        Assert.False(s.Resolved);
        Assert.Equal(["Messaging"], s.Categories);
    }

    [Fact]
    public async Task Severity_is_minor_when_nothing_is_red_and_the_underlying_state_is_not_failing()
    {
        var (bridge, kodo, _) = Make();
        kodo.Latest = Snapshot("frozen", "degraded", _now, ("Core", "amber"));

        Assert.Equal(IncidentImpact.Minor, Assert.Single(await bridge.ReadSuggestionsAsync(_ct)).Severity);
    }
}
