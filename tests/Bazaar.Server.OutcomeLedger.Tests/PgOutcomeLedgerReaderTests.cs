using Bazaar.Server.OutcomeLedger.Abstractions;
using Bazaar.Server.OutcomeLedger.Postgres;

namespace Bazaar.Server.OutcomeLedger.Tests;

/// <summary>The reader's SQL against a real Postgres (needs Docker, like the store tests). Each test uses its own PR refs and agents, and a window of its own.</summary>
public class PgOutcomeLedgerReaderTests(LedgerDb db) : IClassFixture<LedgerDb>
{
    private static readonly DateTimeOffset _from = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _until = _from.AddDays(1);

    private Task<Guid?> Add(OutcomeKind kind, string pr, decimal x, DateTimeOffset at, params string[] agents) =>
        new PgOutcomeLedgerStore(db.DataSource).AppendAsync(
            new OutcomeRecord(kind, pr, x, "t:" + Guid.NewGuid().ToString("N"), at, [.. agents.Select(a => new OutcomeAttribution(a, "author", "csharp", 1m))], 1m),
            at, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Counts_distinct_prs_and_ci_runs_in_a_half_open_window_for_all_agents()
    {
        await Add(OutcomeKind.OwnerAccept, "r#1", 1m, _from, "all-a");
        await Add(OutcomeKind.OwnerAccept, "r#1", 1m, _from.AddHours(1), "all-a"); // same PR twice: counts once
        await Add(OutcomeKind.OwnerAccept, "r#2", 1m, _from.AddHours(2), "all-b");
        await Add(OutcomeKind.OwnerReject, "r#3", 0m, _from.AddHours(3), "all-a");
        await Add(OutcomeKind.Revert, "r#2", 0m, _from.AddHours(4), "all-b");
        await Add(OutcomeKind.CiFirstRun, "r#1", 1m, _from.AddHours(5), "all-a");
        await Add(OutcomeKind.CiFirstRun, "r#2", 0m, _from.AddHours(6), "all-b");
        await Add(OutcomeKind.OwnerAccept, "r#9", 1m, _until, "all-a"); // at the upper bound: excluded
        await Add(OutcomeKind.OwnerAccept, "r#8", 1m, _from.AddTicks(-1), "all-a"); // before the window: excluded

        var reader = new PgOutcomeLedgerReader(db.DataSource);
        var expected = new OutcomeCounts(2, 1, 1, 2, 1);
        Assert.Equal(expected, await reader.CountsAsync(null, _from, _until, TestContext.Current.CancellationToken));
        Assert.Equal(expected, await reader.CountsAsync([], _from, _until, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task With_agents_only_outcomes_attributed_to_them_count()
    {
        var from = _from.AddDays(10);
        var until = from.AddDays(1);
        await Add(OutcomeKind.OwnerAccept, "s#1", 1m, from, "x1");
        await Add(OutcomeKind.OwnerAccept, "s#2", 1m, from.AddHours(1), "x1", "x2"); // two attributions, still one PR
        await Add(OutcomeKind.OwnerAccept, "s#3", 1m, from.AddHours(2), "other");
        await Add(OutcomeKind.OwnerReject, "s#4", 0m, from.AddHours(3), "x2");
        await Add(OutcomeKind.CiFirstRun, "s#1", 1m, from.AddHours(4), "x1");
        await Add(OutcomeKind.CiFirstRun, "s#5", 1m, from.AddHours(5), "other");

        var reader = new PgOutcomeLedgerReader(db.DataSource);
        Assert.Equal(new OutcomeCounts(2, 1, 0, 1, 1), await reader.CountsAsync(["x1", "x2"], from, until, TestContext.Current.CancellationToken));
        Assert.Equal(new OutcomeCounts(2, 0, 0, 1, 1), await reader.CountsAsync(["x1"], from, until, TestContext.Current.CancellationToken));
        Assert.Equal(new OutcomeCounts(0, 0, 0, 0, 0), await reader.CountsAsync(["nobody"], from, until, TestContext.Current.CancellationToken));
    }
}
