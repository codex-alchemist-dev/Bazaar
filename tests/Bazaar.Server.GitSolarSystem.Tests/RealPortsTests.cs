using Bazaar.Server.Constellation.Layout;
using Bazaar.Server.Git;
using Bazaar.Server.GitSolarSystem.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.GitSolarSystem.Tests;

public class RealPortsTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_history_source_reads_branches_commits_and_picks_main_as_default()
    {
        var reader = new FakeReader(
            [new GitRefInfo("branch", "agent/wp-1", "c3"), new GitRefInfo("branch", "main", "c2"), new GitRefInfo("tag", "v1", "c1")],
            new Dictionary<string, GitHistoryCommit[]>
            {
                ["c2"] = [Commit("c2", "c1"), Commit("c1")],
                ["c3"] = [Commit("c3", "c1"), Commit("c1")],
            });

        var history = await new HistoryReaderSolarSource(reader, new GitSolarSettings()).ReadAsync("github", "o", "r", TestContext.Current.CancellationToken);

        Assert.NotNull(history);
        Assert.Equal("main", history.DefaultBranch);
        Assert.Equal(["agent/wp-1", "main"], history.Refs.Select(r => r.Name).Order(StringComparer.Ordinal));
        Assert.True(history.Refs.Single(r => r.Name == "agent/wp-1").IsAgentBranch);
        Assert.Equal(["c1", "c2", "c3"], history.Commits.Select(c => c.Sha).Order(StringComparer.Ordinal));
        Assert.Equal("o/r", reader.LastRepo!.FullName);
    }

    [Fact]
    public async Task A_branch_whose_tip_an_earlier_walk_reached_is_not_walked_again_and_unchanged_tips_reuse_the_result()
    {
        var reader = new FakeReader(
            [new GitRefInfo("branch", "main", "c2"), new GitRefInfo("branch", "merged", "c1")],
            new Dictionary<string, GitHistoryCommit[]> { ["c2"] = [Commit("c2", "c1"), Commit("c1")], ["c1"] = [Commit("c1")] });
        var source = new HistoryReaderSolarSource(reader, new GitSolarSettings());

        var first = await source.ReadAsync("github", "o", "r", TestContext.Current.CancellationToken);
        var second = await source.ReadAsync("github", "o", "r", TestContext.Current.CancellationToken);

        Assert.Equal(1, reader.Walks);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task A_moved_branch_tip_walks_again()
    {
        var history = new Dictionary<string, GitHistoryCommit[]> { ["c1"] = [Commit("c1")], ["c2"] = [Commit("c2", "c1"), Commit("c1")] };
        var reader = new FakeReader([new GitRefInfo("branch", "main", "c1")], history);
        var source = new HistoryReaderSolarSource(reader, new GitSolarSettings());
        await source.ReadAsync("github", "o", "r", TestContext.Current.CancellationToken);

        reader.Refs = [new GitRefInfo("branch", "main", "c2")];
        var after = await source.ReadAsync("github", "o", "r", TestContext.Current.CancellationToken);

        Assert.Equal(2, reader.Walks);
        Assert.Equal(2, after!.Commits.Count);
    }

    [Fact]
    public async Task An_unknown_repository_is_null()
    {
        var reader = new FakeReader([], new Dictionary<string, GitHistoryCommit[]>()) { Unknown = true };

        Assert.Null(await new HistoryReaderSolarSource(reader, new GitSolarSettings()).ReadAsync("github", "o", "r", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_layout_adapter_maps_the_options_onto_the_orbit_layout()
    {
        var orbit = new FakeOrbit();

        var xy = new OrbitLayoutAdapter(orbit).Layout(3, [(0, 1), (1, 2)], 0, new GitSolarLayoutOptions(Seed: 7, OrbitRadiusMode: GitSolarOrbitRadiusMode.Equal, ActivityAges: [0, 1, 2]));

        Assert.Equal(6, xy.Length);
        Assert.Equal(3, orbit.NodeCount);
        Assert.Equal(7, orbit.Options!.Seed);
        Assert.Equal(OrbitRadiusMode.Equal, orbit.Options.OrbitRadiusMode);
        Assert.NotNull(orbit.Ages);
        Assert.Equal([0d, 1, 2], orbit.Ages);
    }

    [Fact]
    public async Task The_module_resolves_a_working_feed_when_the_reader_and_layout_are_registered()
    {
        var services = new ServiceCollection()
            .AddSingleton<IGitHistoryReader>(new FakeReader([new GitRefInfo("branch", "main", "c1")], new Dictionary<string, GitHistoryCommit[]> { ["c1"] = [Commit("c1")] }))
            .AddSingleton<IConstellationOrbitLayout>(new FakeOrbit())
            .AddBazaarGitSolarSystem()
            .BuildServiceProvider();

        var result = await services.GetRequiredService<GitSolarFeedService>().GetFeedAsync("github", "o", "r", TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task Without_a_history_reader_every_repository_is_unknown()
    {
        var services = new ServiceCollection()
            .AddSingleton<IConstellationOrbitLayout>(new FakeOrbit())
            .AddBazaarGitSolarSystem()
            .BuildServiceProvider();

        var result = await services.GetRequiredService<GitSolarFeedService>().GetFeedAsync("github", "o", "r", TestContext.Current.CancellationToken);

        Assert.Null(result);
    }

    private static GitHistoryCommit Commit(string sha, params string[] parents) => new(sha, parents, "a", _t0, _t0, sha);

    private sealed class FakeReader(GitRefInfo[] initialRefs, Dictionary<string, GitHistoryCommit[]> history) : IGitHistoryReader
    {
        public GitRefInfo[] Refs { get; set; } = initialRefs;
        public int Walks { get; private set; }
        public bool Unknown { get; init; }
        public RepoRef? LastRepo { get; private set; }

        public Task<IReadOnlyList<GitRefInfo>> ListRefsAsync(RepoRef repo, CancellationToken cancellationToken)
        {
            LastRepo = repo;
            return Unknown ? throw new KeyNotFoundException() : Task.FromResult<IReadOnlyList<GitRefInfo>>(Refs);
        }

        public Task<IReadOnlyList<GitHistoryCommit>> ReadHistoryAsync(RepoRef repo, string tipSha, int limit, CancellationToken cancellationToken)
        {
            Walks++;
            return Task.FromResult<IReadOnlyList<GitHistoryCommit>>(history[tipSha]);
        }
    }

    private sealed class FakeOrbit : IConstellationOrbitLayout
    {
        public int NodeCount { get; private set; }
        public OrbitLayoutOptions? Options { get; private set; }
        public double[]? Ages { get; private set; }

        public float[] Layout(LayoutGraph graph, int coreIndex, OrbitLayoutOptions? options = null, double[]? activityAges = null)
        {
            NodeCount = graph.NodeIds.Count;
            Options = options;
            Ages = activityAges;
            return new float[graph.NodeIds.Count * 2];
        }
    }
}
