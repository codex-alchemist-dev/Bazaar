using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Git;
using Bazaar.Server.GitSolarSystem.Abstractions;

namespace Bazaar.Server.GitSolarSystem;

/// <summary>
/// The git part of the Constellation graph (doc 19, Data and interfaces): one <c>commit</c> node per commit, one <c>branch</c>
/// node per branch, a <c>parent</c> edge from a commit to its first parent, a <c>merges</c> edge from a merge commit to each
/// further parent, and a <c>parent</c> edge from a branch to its tip commit. Ids: the commit SHA, and
/// <c>&lt;owner/repo&gt;@refs/heads/&lt;branch&gt;</c> for a branch. It reads history through <see cref="IGitSolarHistorySource"/> for
/// each repo in <see cref="IGitRepositoryDirectory"/> (no directory registered: no git nodes), so it never touches git itself. Visibility [PROPOSED, reversible]: no
/// repository-to-project access rule exists yet, so only the owner sees git nodes (fail closed); a repo that cannot be read
/// contributes nothing.
/// </summary>
public sealed class GitGraphContributor(IGitSolarHistorySource history, IGitRepositoryDirectory? directory = null) : IConstellationGraphContributor
{
    /// <inheritdoc />
    public async Task<GraphContribution> GetContributionAsync(GraphViewer viewer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (!viewer.IsOwner)
        {
            return GraphContribution.Empty;
        }

        var nodes = new Dictionary<string, GraphNode>(StringComparer.Ordinal);
        var edges = new List<GraphEdge>();
        if (directory is null)
        {
            return GraphContribution.Empty;
        }

        var repos = await directory.ListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var info in repos)
        {
            var slash = info.Repo.FullName.IndexOf('/', StringComparison.Ordinal);
            if (slash <= 0 || slash == info.Repo.FullName.Length - 1)
            {
                continue;
            }

            var read = await history.ReadAsync(
                info.Repo.Provider, info.Repo.FullName[..slash], info.Repo.FullName[(slash + 1)..], cancellationToken).ConfigureAwait(false);
            if (read is null)
            {
                continue;
            }

            foreach (var commit in read.Commits)
            {
                nodes.TryAdd(commit.Sha, new GraphNode(commit.Sha, GraphNodeKind.Commit, commit.Sha.Length > 7 ? commit.Sha[..7] : commit.Sha));
                for (var i = 0; i < commit.ParentShas.Count; i++)
                {
                    edges.Add(new GraphEdge(commit.Sha, commit.ParentShas[i], i == 0 ? GraphEdgeKind.Parent : GraphEdgeKind.Merges));
                }
            }

            foreach (var branch in read.Refs)
            {
                var id = $"{info.Repo.FullName}@refs/heads/{branch.Name}";
                nodes.TryAdd(id, new GraphNode(id, GraphNodeKind.Branch, branch.Name));
                edges.Add(new GraphEdge(id, branch.TipSha, GraphEdgeKind.Parent));
            }
        }

        // The merge drops edges whose ends are not nodes (a parent beyond the commit cap), so a cut history stays consistent.
        return new GraphContribution(nodes.Values.ToArray(), edges);
    }
}
