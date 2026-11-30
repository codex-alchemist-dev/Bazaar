using Bazaar.Server.Skimmer.Data;
using Bazaar.Server.Skimmer.Labels;

namespace Bazaar.Server.Tests.Skimmer.Labels;

/// <summary>The <c>outcome</c> label writer (doc 13, "Measurement"), over in-memory fakes.</summary>
public sealed class OutcomeLabelServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task An_attended_decision_gets_should_wake_and_an_unattended_one_should_defer_both_with_the_outcome_source()
    {
        var attended = new OutcomeCandidate(Guid.NewGuid(), Guid.NewGuid(), true);
        var ignored = new OutcomeCandidate(Guid.NewGuid(), Guid.NewGuid(), false);
        var labels = new Labels();

        var written = await new OutcomeLabelService(labels, new Outcomes(attended, ignored)).RunOnceAsync(Guid.NewGuid(), _now, 10, Ct);

        Assert.Equal(2, written);
        Assert.Equal(["should_wake", "should_defer"], labels.Written.Select(l => l.Label));
        Assert.All(labels.Written, l => Assert.Equal(GateLabelValues.SourceOutcome, l.Source));
        Assert.Equal([attended.DecisionId, ignored.DecisionId], labels.Written.Select(l => l.DecisionId));
        Assert.Equal([attended.AgentId, ignored.AgentId], labels.Written.Select(l => l.Labeller));
    }

    [Fact]
    public async Task The_window_is_sixty_minutes_by_default_and_the_limit_is_passed_through()
    {
        var outcomes = new Outcomes();

        await new OutcomeLabelService(new Labels(), outcomes).RunOnceAsync(Guid.NewGuid(), _now, 7, Ct);

        Assert.Equal(TimeSpan.FromMinutes(60), outcomes.Window);
        Assert.Equal((_now, 7), (outcomes.Now, outcomes.Limit));
    }

    [Fact]
    public async Task Without_either_store_nothing_is_written_and_nothing_throws()
    {
        var outcomes = new Outcomes(new OutcomeCandidate(Guid.NewGuid(), Guid.NewGuid(), true));
        var labels = new Labels();

        Assert.Equal(0, await new OutcomeLabelService(null, outcomes).RunOnceAsync(Guid.NewGuid(), _now, 5, Ct));
        Assert.Equal(0, await new OutcomeLabelService(labels, null).RunOnceAsync(Guid.NewGuid(), _now, 5, Ct));
        Assert.Null(outcomes.Now);
        Assert.Empty(labels.Written);
    }

    [Fact]
    public async Task A_limit_below_one_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new OutcomeLabelService(new Labels(), new Outcomes()).RunOnceAsync(Guid.NewGuid(), _now, 0, Ct));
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

    private sealed class Outcomes(params OutcomeCandidate[] due) : IShadowOutcomeSource
    {
        public TimeSpan? Window { get; private set; }

        public DateTimeOffset? Now { get; private set; }

        public int? Limit { get; private set; }

        public Task<IReadOnlyList<OutcomeCandidate>> ListDueAsync(Guid gcId, TimeSpan window, DateTimeOffset now, int limit, CancellationToken ct)
        {
            (Window, Now, Limit) = (window, now, limit);
            return Task.FromResult<IReadOnlyList<OutcomeCandidate>>(due);
        }
    }
}
