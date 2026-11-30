using Bazaar.RyuseiFuda.Orrery;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Ryusei;

/// <summary>The door that feeds Vault and PR events to the event bridge (doc 38, WP-R6): validation, scoping and the clock.</summary>
public sealed class RyuseiExternalEventSinkTests
{
    private static readonly Guid _project = Guid.Parse("33333333-0000-4000-8000-000000000001");
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_vault_event_becomes_a_project_scoped_envelope_with_its_path_and_the_fire_count_comes_back()
    {
        var store = new RecordingStore { Fired = 2 };
        var sink = Sink(store);

        var fired = await sink.PublishAsync(new RyuseiExternalEvent(RyuseiExternalEventKinds.VaultChanged, _project, "projects/alpha/Plan.md"), Ct);

        Assert.Equal(2, fired);
        var (envelope, now) = Assert.Single(store.Applied);
        Assert.Equal(("vault.changed", _project, "projects/alpha/Plan.md", "{}"), (envelope.Kind, envelope.ProjectId, envelope.VaultPath, envelope.PayloadJson));
        Assert.Null(envelope.GcId);
        Assert.Equal(_now, now);
        Assert.True(RyuseiEventRules.IsInScope(new RyuseiPredicate { Kind = "vault.changed", PathGlob = "**" }, envelope));
        Assert.Equal("vault.changed", envelope.ToMatchEvent().Kind);
        Assert.Equal("projects/alpha/Plan.md", envelope.ToMatchEvent().VaultPath);
    }

    [Theory]
    [InlineData(RyuseiExternalEventKinds.PrMerged)]
    [InlineData(RyuseiExternalEventKinds.PrClosed)]
    [InlineData(RyuseiExternalEventKinds.PrReviewRequested)]
    public async Task A_pull_request_event_carries_its_payload_and_no_vault_path(string kind)
    {
        var store = new RecordingStore();

        await Sink(store).PublishAsync(new RyuseiExternalEvent(kind, _project, VaultPath: "ignored.md", PayloadJson: "{\"pr\":7}"), Ct);

        var (envelope, _) = Assert.Single(store.Applied);
        Assert.Equal((kind, "{\"pr\":7}"), (envelope.Kind, envelope.PayloadJson));
        Assert.Null(envelope.VaultPath);
    }

    [Fact]
    public async Task An_unknown_kind_an_empty_project_and_a_vault_event_without_a_path_are_refused_before_the_store()
    {
        var store = new RecordingStore();
        var sink = Sink(store);

        await Assert.ThrowsAsync<ArgumentException>(() => sink.PublishAsync(new RyuseiExternalEvent("task.transitioned", _project), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => sink.PublishAsync(new RyuseiExternalEvent(RyuseiExternalEventKinds.PrMerged, Guid.Empty), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => sink.PublishAsync(new RyuseiExternalEvent(RyuseiExternalEventKinds.VaultChanged, _project, " "), Ct));

        Assert.Empty(store.Applied);
    }

    private static RyuseiExternalEventSink Sink(RecordingStore store) =>
        new(new RyuseiEventBridge(store), new FakeTimeProvider(_now));

    private sealed class RecordingStore : IRyuseiEventStore
    {
        public int Fired { get; init; }

        public List<(RyuseiEventEnvelope Envelope, DateTimeOffset Now)> Applied { get; } = [];

        public Task<RyuseiEventApplyResult> ApplyAsync(RyuseiEventEnvelope evt, DateTimeOffset now, RyuseiLimits limits, CancellationToken ct)
        {
            Applied.Add((evt, now));
            return Task.FromResult(new RyuseiEventApplyResult(new RyuseiBridgeResult(Fired, 0, 0), [], []));
        }
    }
}
