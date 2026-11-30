using System.Text.Json;
using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Labels;
using Bazaar.Server.Skimmer.Settings;
using Bazaar.Server.Skimmer.Shadow;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Skimmer.Labels;

/// <summary>Owner review labels and the promotion-gate report (doc 13, "Measurement"), over in-memory fakes.</summary>
public sealed class ShadowMeasurementTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WakeDecisionRecord Decision(string path, string decision, bool shadow = true) =>
        new(Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), path, decision, shadow, 8000, "update", "m", "v1", DateTimeOffset.UnixEpoch);

    [Fact]
    public void Label_values_say_which_way_they_point()
    {
        Assert.True(GateLabelValues.ShouldWakeOf(GateLabelValues.Missed));
        Assert.True(GateLabelValues.ShouldWakeOf(GateLabelValues.ShouldWake));
        Assert.False(GateLabelValues.ShouldWakeOf(GateLabelValues.FalseWake));
        Assert.False(GateLabelValues.ShouldWakeOf(GateLabelValues.ShouldDefer));
        Assert.Null(GateLabelValues.ShouldWakeOf("whatever"));
    }

    [Fact]
    public async Task The_owner_labels_a_correct_decision_too_and_the_label_has_the_owner_review_source()
    {
        var decision = Decision("scored", "defer");
        var labels = new Labels();

        var result = await new OwnerReviewService(labels, new Decisions(decision)).LabelAsync(decision.AgentId, decision.GcId, decision.Seq, shouldWake: false, Guid.NewGuid(), Ct);

        Assert.True(result.Recorded);
        var written = Assert.Single(labels.Written);
        Assert.Equal(decision.Id, written.DecisionId);
        Assert.Equal("should_defer", written.Label);
        Assert.Equal("owner_review", written.Source);
    }

    [Fact]
    public async Task A_label_for_an_unknown_decision_is_not_recorded()
    {
        var labels = new Labels();

        var result = await new OwnerReviewService(labels, new Decisions()).LabelAsync(Guid.NewGuid(), Guid.NewGuid(), 4, true, Guid.NewGuid(), Ct);

        Assert.False(result.Recorded);
        Assert.Empty(labels.Written);
    }

    [Fact]
    public async Task The_report_uses_the_stored_limits_and_stays_advisory()
    {
        // 3 labelled should-wake decisions, none missed; with min_labels lowered to 3 and a loose bound the report says ready.
        var rows = Enumerable.Range(0, 3).Select(_ => new LabelledWakeDecision(Decision("scored", "wake"), true)).ToList();
        var settings = new Limits(minLabels: 3, maxBoundBp: 10000);

        var ready = await new ShadowMetricsReport(new Source(rows), settings).ComputeAsync(Ct);
        var notReady = await new ShadowMetricsReport(new Source(rows), new Limits(minLabels: 150, maxBoundBp: 200)).ComputeAsync(Ct);

        Assert.Equal(3, ready.Labelled);
        Assert.Equal(0, ready.Misses);
        Assert.True(ready.ReadyForPromotion);
        Assert.False(notReady.ReadyForPromotion);
    }

    [Fact]
    public async Task A_deferred_should_wake_decision_counts_as_a_miss_and_non_shadow_rows_do_not_count()
    {
        var rows = new List<LabelledWakeDecision>
        {
            new(Decision("scored", "defer"), true),
            new(Decision("scored", "wake"), true),
            new(Decision("scored", "defer", shadow: false), true),
        };

        var metrics = await new ShadowMetricsReport(new Source(rows), new Limits(150, 200)).ComputeAsync(Ct);

        Assert.Equal(2, metrics.Labelled);
        Assert.Equal(1, metrics.Misses);
    }

    private sealed class Labels : IGateLabelStore
    {
        public List<NewGateLabel> Written { get; } = [];

        public Task InsertAsync(NewGateLabel label, CancellationToken ct)
        {
            Written.Add(label);
            return Task.CompletedTask;
        }
    }

    private sealed class Decisions(params WakeDecisionRecord[] rows) : IWakeDecisionReader
    {
        public Task<WakeDecisionRecord?> FindLatestAsync(Guid gcId, long seq, Guid agentId, CancellationToken ct) =>
            Task.FromResult(rows.FirstOrDefault(r => r.GcId == gcId && r.Seq == seq && r.AgentId == agentId));
    }

    private sealed class Source(IReadOnlyList<LabelledWakeDecision> rows) : IShadowLabelSource
    {
        public Task<IReadOnlyList<LabelledWakeDecision>> ListLabelledShadowAsync(CancellationToken ct) => Task.FromResult(rows);
    }

    private sealed class Limits(int minLabels, int maxBoundBp) : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            object value = key.Name == SkimmerSettings.PromotionMinLabelsKey.Name ? minLabels : maxBoundBp;
            return Task.FromResult((T)value);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
