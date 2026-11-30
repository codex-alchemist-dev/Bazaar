using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Git;
using Bazaar.Server.GitSolarSystem;
using Bazaar.Server.GitSolarSystem.Abstractions;

namespace Bazaar.Server.GitSolarSystem.Tests;

public sealed class GitGraphContributorTests
{
    private static GitGraphContributor Make() => new(new History(), new Directory());

    [Fact]
    public async Task Owner_gets_commit_and_branch_nodes_with_parent_and_merges_edges()
    {
        var result = await Make().GetContributionAsync(GraphViewer.Owner, TestContext.Current.CancellationToken);

        Assert.Equal(4, result.Nodes.Count(n => n.Kind == GraphNodeKind.Commit));
        Assert.Contains(result.Nodes, n => n.Kind == GraphNodeKind.Branch && n.Id == "o/r@refs/heads/main");
        Assert.Contains(result.Edges, e => e is { Kind: GraphEdgeKind.Parent, From: "c2", To: "c1" });
        Assert.Contains(result.Edges, e => e is { Kind: GraphEdgeKind.Merges, From: "m", To: "c3" });
        Assert.Contains(result.Edges, e => e is { Kind: GraphEdgeKind.Parent, From: "o/r@refs/heads/main", To: "m" });
    }

    [Fact]
    public async Task A_non_owner_sees_no_git_nodes()
    {
        var viewer = new GraphViewer(IsOwner: false, AgentOwner: "agent:00000000-0000-0000-0000-000000000001");
        var result = await Make().GetContributionAsync(viewer, TestContext.Current.CancellationToken);

        Assert.Empty(result.Nodes);
        Assert.Empty(result.Edges);
    }

    private sealed class Directory : IGitRepositoryDirectory
    {
        public Task<GitRepositoryInfo?> FindAsync(string repositoryId, CancellationToken cancellationToken) => Task.FromResult<GitRepositoryInfo?>(null);

        public Task<IReadOnlyList<GitRepositoryInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitRepositoryInfo>>([new GitRepositoryInfo("r1", new RepoRef("github", "o/r"), "/tmp/x", null, null)]);
    }

    private sealed class History : IGitSolarHistorySource
    {
        public Task<GitSolarHistory?> ReadAsync(string provider, string owner, string repo, CancellationToken ct)
        {
            var t = DateTimeOffset.UnixEpoch;
            GitSolarHistoryCommit[] commits =
            [
                new("c1", [], t),
                new("c2", ["c1"], t),
                new("c3", ["c1"], t),
                new("m", ["c2", "c3"], t),
            ];
            return Task.FromResult<GitSolarHistory?>(new GitSolarHistory("main", [new GitSolarRef("main", "m", false)], commits));
        }
    }
}
