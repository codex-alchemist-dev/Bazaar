using System.Text.Json;
using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Retention;
using Bazaar.Server.Skimmer.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Skimmer.Retention;

/// <summary>The Skimmer retention sweep over fakes (doc 13, "Retention" [PROPOSED]): keep-forever default, floor, batches, degrade.</summary>
public sealed class SkimmerRetentionJobHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeStore(params int[] labelBatches) : ISkimmerRetentionStore
    {
        private readonly Queue<int> _labels = new(labelBatches);
        public List<(DateTimeOffset Cutoff, int Batch)> LabelCalls { get; } = [];
        public List<(DateTimeOffset Cutoff, int Batch)> DecisionCalls { get; } = [];
        public int DecisionsToDelete { get; set; }

        public Task<int> PruneLabelsAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct)
        {
            LabelCalls.Add((cutoff, batchSize));
            return Task.FromResult(_labels.Count > 0 ? _labels.Dequeue() : 0);
        }

        public Task<int> PruneDecisionsAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct)
        {
            DecisionCalls.Add((cutoff, batchSize));
            var n = Math.Min(DecisionsToDelete, batchSize);
            DecisionsToDelete -= n;
            return Task.FromResult(n);
        }
    }

    private sealed class FakeSettings(int labelDays, int decisionDays) : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            object value = key.Name == SkimmerSettings.GateLabelsRetentionDaysKey.Name ? labelDays
                : key.Name == SkimmerSettings.WakeDecisionsRetentionDaysKey.Name ? decisionDays
                : throw new InvalidOperationException("unexpected key " + key.Name);
            return Task.FromResult((T)value);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static SkimmerRetentionJobHandler Handler(ISkimmerRetentionStore? store, ISettingStore? settings) =>
        new(store, settings, new FixedTime(_now));

    [Fact]
    public void The_defaults_keep_every_row()
    {
        Assert.Equal(0, SkimmerSettings.GateLabelsRetentionDaysKey.Default);
        Assert.Equal(0, SkimmerSettings.WakeDecisionsRetentionDaysKey.Default);
        Assert.Contains(SkimmerSettings.GateLabelsRetentionDaysKey, SkimmerSettings.All);
        Assert.Contains(SkimmerSettings.WakeDecisionsRetentionDaysKey, SkimmerSettings.All);
    }

    [Fact]
    public async Task Zero_days_deletes_nothing_and_never_calls_the_store()
    {
        var store = new FakeStore();
        var result = await Handler(store, new FakeSettings(0, 0)).SweepAsync(Ct);

        Assert.Equal((0, 0), result);
        Assert.Empty(store.LabelCalls);
        Assert.Empty(store.DecisionCalls);
    }

    [Fact]
    public async Task A_value_below_the_floor_is_clamped_up_to_the_floor()
    {
        var store = new FakeStore();
        await Handler(store, new FakeSettings(3, 10)).SweepAsync(Ct);

        var expected = _now.AddDays(-SkimmerRetention.MinDays);
        Assert.Equal(expected, Assert.Single(store.LabelCalls).Cutoff);
        Assert.Equal(expected, Assert.Single(store.DecisionCalls).Cutoff);
    }

    [Fact]
    public async Task Each_table_uses_its_own_cutoff()
    {
        var store = new FakeStore();
        await Handler(store, new FakeSettings(90, 45)).SweepAsync(Ct);

        Assert.Equal(_now.AddDays(-90), Assert.Single(store.LabelCalls).Cutoff);
        Assert.Equal(_now.AddDays(-45), Assert.Single(store.DecisionCalls).Cutoff);
    }

    [Fact]
    public async Task Deletes_run_in_bounded_batches_until_a_short_batch()
    {
        var full = SkimmerRetentionJobHandler.BatchSize;
        var store = new FakeStore(full, full, 7) { DecisionsToDelete = full + 3 };
        var (labels, decisions) = await Handler(store, new FakeSettings(60, 60)).SweepAsync(Ct);

        Assert.Equal((2 * full) + 7, labels);
        Assert.Equal(full + 3, decisions);
        Assert.Equal(3, store.LabelCalls.Count);
        Assert.All(store.LabelCalls, c => Assert.Equal(full, c.Batch));
        Assert.Equal(2, store.DecisionCalls.Count);
    }

    [Fact]
    public async Task One_run_stops_at_the_batch_cap()
    {
        var store = new FakeStore(Enumerable.Repeat(SkimmerRetentionJobHandler.BatchSize, 1000).ToArray());
        await Handler(store, new FakeSettings(60, 0)).SweepAsync(Ct);

        Assert.Equal(SkimmerRetentionJobHandler.MaxBatchesPerRun, store.LabelCalls.Count);
    }

    [Fact]
    public async Task Without_a_settings_store_or_a_retention_store_the_sweep_does_nothing()
    {
        var store = new FakeStore(5) { DecisionsToDelete = 5 };

        Assert.Equal((0, 0), await Handler(store, null).SweepAsync(Ct));
        Assert.Empty(store.LabelCalls);
        Assert.Empty(store.DecisionCalls);
        Assert.Equal((0, 0), await Handler(null, new FakeSettings(60, 60)).SweepAsync(Ct));
    }
}
