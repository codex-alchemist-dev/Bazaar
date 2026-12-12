using Bazaar.Contracts.Gateway;
using Bazaar.Server.Dashboard.AgentsKanban;
using Bazaar.Server.Dashboard.AwaitingYou;
using Bazaar.Server.Dashboard.BuildUsage;
using Bazaar.Server.Health;
using Bazaar.Server.Observatory;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Dashboard.Sections.Tests;

public class SectionSourceTests
{
    private static readonly DashboardViewer _owner = new(Guid.NewGuid(), "owner");
    private static readonly DashboardViewer _agent = new(Guid.NewGuid(), "agent");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Value(DashboardSectionResult s, string label) => s.Items.Single(i => i.Label == label).Value;

    private sealed class Awaiting(AwaitingYouFigures f) : IAwaitingYouReader
    {
        public Task<AwaitingYouFigures> ReadAsync(CancellationToken ct) => Task.FromResult(f);
    }

    private sealed class Board(AgentsKanbanFigures f) : IAgentsKanbanReader
    {
        public DateTimeOffset? Since { get; private set; }

        public Task<AgentsKanbanFigures> ReadAsync(DateTimeOffset since, CancellationToken ct)
        {
            Since = since;
            return Task.FromResult(f);
        }
    }

    [Fact]
    public async Task Awaiting_you_is_owner_only_and_counts_only()
    {
        var source = new AwaitingYouSource(new Awaiting(new AwaitingYouFigures(2, 1, 3, 0)));

        var section = await source.ReadAsync(_owner, null, Ct);

        Assert.NotNull(section);
        Assert.Equal("Awaiting you", section.Title);
        Assert.Equal("2", Value(section, "Approvals pending"));
        Assert.Equal("3", Value(section, "Cards in Review"));
        Assert.Equal("0", Value(section, "Agents in the Psych Ward"));
        Assert.Null(await source.ReadAsync(_agent, null, Ct));
    }

    [Fact]
    public async Task Awaiting_you_leaves_out_an_item_whose_module_is_not_installed_and_the_section_when_all_are_missing()
    {
        var some = await new AwaitingYouSource(new Awaiting(new AwaitingYouFigures(1, null, null, null))).ReadAsync(_owner, null, Ct);
        Assert.Equal(["Approvals pending"], some!.Items.Select(i => i.Label));

        Assert.Null(await new AwaitingYouSource(new Awaiting(new AwaitingYouFigures(null, null, null, null))).ReadAsync(_owner, null, Ct));
        Assert.Null(await new AwaitingYouSource().ReadAsync(_owner, null, Ct));
    }

    [Fact]
    public async Task Agents_kanban_uses_the_clients_since_or_the_last_24_hours()
    {
        var now = new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);
        var board = new Board(new AgentsKanbanFigures(3, 2, 4, 1, 0, 5, 1));
        var source = new AgentsKanbanSource(board, new FakeTimeProvider(now));

        var section = await source.ReadAsync(_agent, null, Ct);

        Assert.Equal(now.AddHours(-24), board.Since);
        Assert.Equal("Agents and Kanban", section!.Title);
        Assert.Equal("5", Value(section, "Done since last seen"));
        Assert.Equal("1", Value(section, "Loop-guard trips since last seen"));
        var seen = now.AddHours(-3);
        await source.ReadAsync(_agent, seen, Ct);
        Assert.Equal(seen, board.Since);
        Assert.Null(await new AgentsKanbanSource().ReadAsync(_agent, null, Ct));
    }

    private sealed class Reports(params string[] projects) : IHealthReportStore
    {
        public Task PutAsync(HealthReport report, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<HealthReport>> ListAsync(string projectId, DateOnly day, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HealthReport>>([]);

        public Task<IReadOnlyList<string>> ListProjectsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(projects);

        public Task<int> PruneBeforeAsync(DateOnly cutoff, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class Health(Dictionary<string, (int Runs, int Passed, int Alerts)> byProject) : IProjectHealthService
    {
        public Task<ProjectHealthReport> GetAsync(string projectId, CancellationToken cancellationToken = default)
        {
            var (runs, passed, alerts) = byProject[projectId];
            return Task.FromResult(new ProjectHealthReport(
                projectId, new DateOnly(2026, 12, 13), 30, alerts > 0 ? ProjectHealthStatus.Alert : ProjectHealthStatus.Healthy,
                [.. Enumerable.Range(0, alerts).Select(i => new HealthAlert("coverage_drop", "x" + i))],
                [], new BuildReading(runs, passed, runs == 0 ? null : (double)passed / runs),
                new TechDebtReading(null, null, null), []));
        }
    }

    private sealed class Sources(params string[] ids) : IHealthProjectSource
    {
        public Task<IReadOnlyList<string>> ListProjectsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(ids);
    }

    [Fact]
    public async Task Build_health_lists_every_project_any_source_knows_once()
    {
        var health = new Health(new() { ["a"] = (4, 4, 0), ["board-only"] = (0, 0, 0), ["council-only"] = (0, 0, 0) });
        var section = await new BuildHealthSource(new Reports("a"), health, [new Sources("a", "board-only"), new Sources("council-only")]).ReadAsync(_agent, null, Ct);

        Assert.Equal("3", Value(section!, "Projects tracked"));
        Assert.Equal("100%", Value(section!, "Build pass rate"));
    }

    [Fact]
    public async Task Build_health_aggregates_projects_and_never_reads_no_builds_as_a_pass()
    {
        var health = new Health(new() { ["a"] = (10, 9, 0), ["b"] = (10, 6, 2), ["c"] = (0, 0, 0) });
        var section = await new BuildHealthSource(new Reports("a", "b", "c"), health).ReadAsync(_agent, null, Ct);

        Assert.Equal("Build health", section!.Title);
        Assert.Equal("3", Value(section, "Projects tracked"));
        Assert.Equal("1", Value(section, "Projects with alerts"));
        Assert.Equal("20", Value(section, "Builds in window"));
        Assert.Equal("75%", Value(section, "Build pass rate"));

        var none = await new BuildHealthSource(new Reports("c"), health).ReadAsync(_agent, null, Ct);
        Assert.Equal("no builds recorded", Value(none!, "Build pass rate"));
        Assert.Null(await new BuildHealthSource().ReadAsync(_agent, null, Ct));
    }

    private sealed class Observatory(UsageGroup total, params LaneView[] lanes) : IObservatoryService
    {
        public DateTimeOffset? From { get; private set; }

        public ValueTask<UsageSummary> SummarizeAsync(DateTimeOffset start, DateTimeOffset until, CancellationToken ct)
        {
            From = start;
            return ValueTask.FromResult(new UsageSummary(start, until, total, [], [], []));
        }

        public ValueTask<CostChip?> ChipAsync(string turnId, CancellationToken ct) => ValueTask.FromResult<CostChip?>(null);

        public ValueTask<IReadOnlyList<LaneView>> LanesAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<LaneView>>(lanes);

        public ValueTask<ObservatoryCard> CardAsync(CancellationToken ct) => ValueTask.FromResult(new ObservatoryCard([]));
    }

    private static LaneView Lane(bool near) => new("p", "m", QuotaState.Available, null, near ? 5 : 90, near);

    [Fact]
    public async Task Usage_today_is_owner_only_labels_cost_as_an_estimate_and_counts_lanes_near_limit()
    {
        var now = new DateTimeOffset(2026, 12, 13, 15, 30, 0, TimeSpan.Zero);
        var total = new UsageGroup("all", 12, new GatewayTokenUsage(1000, 0, 0, 200, 300, 50), 0, 0, 1.2345m, 0);
        var obs = new Observatory(total, Lane(true), Lane(false), Lane(true));
        var source = new UsageTodaySource(obs, new FakeTimeProvider(now));

        var section = await source.ReadAsync(_owner, null, Ct);

        Assert.Equal(new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero), obs.From);
        Assert.Equal("12", Value(section!, "Calls today"));
        Assert.Equal("1550", Value(section!, "Tokens today"));
        Assert.Equal("$1.23 est.", Value(section!, "Estimated cost today"));
        Assert.Equal("2", Value(section!, "Lanes near limit"));
        Assert.Null(await source.ReadAsync(_agent, null, Ct));
    }

    [Theory]
    [InlineData(0, 0, "$0.00 est.")]
    [InlineData(4, 4, "unknown")]
    [InlineData(4, 1, "$2.00 est. (partial)")]
    public async Task Usage_cost_text_says_unknown_or_partial_when_calls_are_unpriced(int calls, int unpriced, string expected)
    {
        var total = new UsageGroup("all", calls, new GatewayTokenUsage(0, 0, 0, 0, 0, 0), 0, 0, 2m, unpriced);

        var section = await new UsageTodaySource(new Observatory(total), new FakeTimeProvider()).ReadAsync(_owner, null, Ct);

        Assert.Equal(expected, Value(section!, "Estimated cost today"));
    }

    [Fact]
    public async Task All_sources_assemble_in_the_doc_27_order()
    {
        var total = new UsageGroup("all", 1, new GatewayTokenUsage(1, 0, 0, 0, 1, 0), 0, 0, 0.01m, 0);
        var assembler = new DashboardAssembler([
            new BuildHealthSource(new Reports("a"), new Health(new() { ["a"] = (1, 1, 0) })),
            new UsageTodaySource(new Observatory(total)),
            new AgentsKanbanSource(new Board(new AgentsKanbanFigures(1, 0, 0, 0, 0, 0, 0))),
            new AwaitingYouSource(new Awaiting(new AwaitingYouFigures(1, 0, 0, 0))),
        ]);

        var sections = await assembler.AssembleAsync(_owner, null, Ct);

        Assert.Equal(["Awaiting you", "Agents and Kanban", "Build health", "Usage today"], sections.Select(s => s.Title));
    }
}
