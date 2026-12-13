using Bazaar.Contracts.Gateway;
using Bazaar.Server.Council;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Observatory;
using Bazaar.Server.Skimmer.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.PilotMetrics.Tests;

public sealed class AdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _from = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _until = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    private static ServiceProvider Provider(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    // Council ------------------------------------------------------------------------------------------------------------

    private sealed class FakeCouncilStore : ICouncilStore
    {
        public Dictionary<Guid, DateTimeOffset> DecidedAt { get; } = [];
        public Dictionary<Guid, List<StoredBallot>> Ballots { get; } = [];

        public Task<int> CountVotesOpenedByAsync(string proposerId, DateTimeOffset since, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListDecidedSinceAsync(DateTimeOffset since, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>(DecidedAt.Where(p => p.Value >= since).OrderBy(p => p.Value).Select(p => p.Key).Take(limit).ToList());

        public Task<IReadOnlyList<CouncilTransitionRecord>> ListTransitionsAsync(Guid voteId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CouncilTransitionRecord>>([new CouncilTransitionRecord(2, VoteState.Decided, "decided", DecidedAt[voteId])]);

        public Task<IReadOnlyList<StoredBallot>> ListBallotsAsync(Guid voteId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StoredBallot>>(Ballots[voteId]);

        public Task<CouncilVoteRecord?> FindVoteAsync(Guid voteId, CancellationToken ct) => throw new NotSupportedException();
        public Task InsertVoteAsync(CouncilVoteRecord vote, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryTransitionAsync(Guid voteId, long expectedVersion, VoteState target, string reason, DateTimeOffset at, DateTimeOffset? newDeadlineAt, int? newExtensions, CancellationToken ct) => throw new NotSupportedException();
        public Task SetVaultDecisionNoAsync(Guid voteId, int decisionNo, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListVotesDueAsync(DateTimeOffset now, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListUndeliveredMembershipDecisionsAsync(int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkMembershipOutcomeDeliveredAsync(Guid voteId, DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryInsertBallotAsync(StoredBallot ballot, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<SealedBallotReason>> ListSealedReasonsAsync(Guid voteId, CancellationToken ct) => throw new NotSupportedException();
    }

    private static StoredBallot Ballot(Guid vote, string voter, BallotPhase phase, string choice) =>
        new(vote, voter, phase, choice, $"{voter} reasons", false, _from);

    [Fact]
    public async Task Council_adapter_counts_flips_with_the_council_classifier_for_votes_decided_in_the_window()
    {
        var store = new FakeCouncilStore();
        var inWindow = Guid.NewGuid();
        var afterWindow = Guid.NewGuid();
        var beforeWindow = Guid.NewGuid();
        store.DecidedAt[inWindow] = _from.AddDays(2);
        store.DecidedAt[afterWindow] = _until.AddDays(1);
        store.DecidedAt[beforeWindow] = _from.AddDays(-5);
        // Independent: a yes, b yes, c no. Follow-up: a stays, b flips to no, c flips to yes. Three follow-up voters, two flips.
        store.Ballots[inWindow] =
        [
            Ballot(inWindow, "a", BallotPhase.Independent, "yes"),
            Ballot(inWindow, "b", BallotPhase.Independent, "yes"),
            Ballot(inWindow, "c", BallotPhase.Independent, "no"),
            Ballot(inWindow, "a", BallotPhase.FollowUp, "yes"),
            Ballot(inWindow, "b", BallotPhase.FollowUp, "no"),
            Ballot(inWindow, "c", BallotPhase.FollowUp, "yes"),
        ];
        store.Ballots[afterWindow] = [Ballot(afterWindow, "a", BallotPhase.Independent, "yes"), Ballot(afterWindow, "a", BallotPhase.FollowUp, "no")];
        store.Ballots[beforeWindow] = store.Ballots[afterWindow];
        using var provider = Provider(s => s.AddSingleton<ICouncilStore>(store));

        var reading = await new CouncilVoteFlipSource(provider).ReadAsync(_from, _until, 100, Ct);

        Assert.True(reading.IsAvailable);
        Assert.Equal(new VoteFlipFacts(1, 3, 2), reading.Value);
    }

    [Fact]
    public async Task Council_adapter_reports_truncation_at_the_vote_cap()
    {
        var store = new FakeCouncilStore();
        foreach (var day in new[] { 1, 2, 3 })
        {
            var id = Guid.NewGuid();
            store.DecidedAt[id] = _from.AddDays(day);
            store.Ballots[id] = [Ballot(id, "a", BallotPhase.Independent, "yes"), Ballot(id, "a", BallotPhase.FollowUp, "no")];
        }

        using var provider = Provider(s => s.AddSingleton<ICouncilStore>(store));

        var reading = await new CouncilVoteFlipSource(provider).ReadAsync(_from, _until, 2, Ct);

        Assert.Equal(new VoteFlipFacts(2, 2, 2, Truncated: true), reading.Value);
    }

    [Fact]
    public async Task Council_adapter_without_a_store_is_unavailable()
    {
        using var provider = Provider();

        var reading = await new CouncilVoteFlipSource(provider).ReadAsync(_from, _until, 10, Ct);

        Assert.False(reading.IsAvailable);
        Assert.Null(reading.Value);
        Assert.False(string.IsNullOrWhiteSpace(reading.UnavailableReason));
    }

    // Tokens -------------------------------------------------------------------------------------------------------------

    private sealed class FakeHours(params UsageHourRow[] rows) : IUsageHourReader
    {
        public ValueTask<IReadOnlyList<UsageHourRow>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<UsageHourRow>>(rows);
    }

    [Fact]
    public async Task Token_adapter_adds_every_token_kind_of_every_row()
    {
        var rows = new[]
        {
            new UsageHourRow(_from, "a1", "p", "m", GatewayIdentity.Native, 2, new GatewayTokenUsage(100, 10, 20, 30, 40, 50), 0, 0),
            new UsageHourRow(_from.AddHours(1), "a2", "p", "m", GatewayIdentity.Pooled, 1, new GatewayTokenUsage(1, 0, 0, 0, 2, 0), 0, 0),
        };
        using var provider = Provider(s => s.AddSingleton<IUsageHourReader>(new FakeHours(rows)));

        var reading = await new UsageHourTokenSource(provider).ReadAsync(_from, _until, Ct);

        Assert.Equal(new TokenFacts(253), reading.Value);
    }

    [Fact]
    public async Task Token_adapter_with_no_rows_is_available_with_zero_tokens()
    {
        using var provider = Provider(s => s.AddSingleton<IUsageHourReader>(new FakeHours()));

        var reading = await new UsageHourTokenSource(provider).ReadAsync(_from, _until, Ct);

        Assert.True(reading.IsAvailable);
        Assert.Equal(new TokenFacts(0), reading.Value);
    }

    [Fact]
    public async Task Token_adapter_without_a_reader_is_unavailable()
    {
        using var provider = Provider();

        var reading = await new UsageHourTokenSource(provider).ReadAsync(_from, _until, Ct);

        Assert.False(reading.IsAvailable);
    }

    // Skimmer ------------------------------------------------------------------------------------------------------------

    private sealed class FakeLabels(params LabelledWakeDecision[] rows) : IShadowLabelSource
    {
        public Task<IReadOnlyList<LabelledWakeDecision>> ListLabelledShadowAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<LabelledWakeDecision>>(rows);
    }

    private static LabelledWakeDecision Labelled(string decision, bool shouldWake, DateTimeOffset at) =>
        new(new WakeDecisionRecord(Guid.NewGuid(), Guid.NewGuid(), 1, Guid.NewGuid(), "scored", decision, true, 5000, null, null, "v1", at), shouldWake);

    [Fact]
    public async Task Skimmer_adapter_counts_deferred_should_wake_decisions_as_misses_inside_the_window_only()
    {
        var inside = _from.AddDays(1);
        var labels = new FakeLabels(
            Labelled("defer", true, inside),
            Labelled("defer", true, inside),
            Labelled("wake", true, inside),
            Labelled("wake", false, inside),
            Labelled("defer", false, inside),
            Labelled("defer", true, _from.AddDays(-1)),
            Labelled("defer", true, _until));
        using var provider = Provider(s => s.AddSingleton<IShadowLabelSource>(labels));

        var reading = await new SkimmerLabelMissSource(provider).ReadAsync(_from, _until, Ct);

        Assert.Equal(new SkimmerMissFacts(ShouldWake: 3, Misses: 2), reading.Value);
    }

    [Fact]
    public async Task Skimmer_adapter_without_labels_is_unavailable_and_with_no_rows_is_empty()
    {
        using var none = Provider();
        using var empty = Provider(s => s.AddSingleton<IShadowLabelSource>(new FakeLabels()));

        Assert.False((await new SkimmerLabelMissSource(none).ReadAsync(_from, _until, Ct)).IsAvailable);
        Assert.Equal(new SkimmerMissFacts(0, 0), (await new SkimmerLabelMissSource(empty).ReadAsync(_from, _until, Ct)).Value);
    }

    // Component ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_component_registers_a_service_whose_missing_sources_read_as_unavailable()
    {
        var services = new ServiceCollection();
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        new PilotMetricsComponent().AddServices(services, configuration);
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        await using var provider = services.BuildServiceProvider();

        var report = await provider.GetRequiredService<IPilotMetricsService>().ReportAsync(null, null, Ct);

        Assert.All(report.Metrics, m => Assert.False(m.Available, m.Key));
        Assert.Equal("pilot-metrics", PilotMetricsComponent.ManifestDefinition.Id);
        Assert.False(string.IsNullOrWhiteSpace(PilotMetricsComponent.ManifestDefinition.Description));
    }
}
