namespace Bazaar.Server.RepoMap;

/// <summary>
/// Host-side source of the repo workspace for one agent's worktree (doc 17, "Worktree-keyed repo workspace"). The key is never
/// model-chosen: the runner passes the agent and worktree key of the session. A null result means the agent holds no such worktree
/// (or its files cannot be reached), and the tool call is refused (fail closed).
/// </summary>
public interface IRepoWorkspaceSource
{
    /// <summary>Returns the workspace for the agent's worktree, or null when the key names none for this agent.</summary>
    ValueTask<IRepoWorkspace?> ForWorktreeAsync(string agentId, string worktreeKey, CancellationToken cancellationToken);
}

/// <summary>Builds the search tool and the repo map builder over one worktree's workspace, so a handler can use them per call.</summary>
public interface IRepoToolFactory
{
    /// <summary>The search tool over <paramref name="workspace"/>.</summary>
    ISearchTool CreateSearch(IRepoWorkspace workspace);

    /// <summary>The repo map builder over <paramref name="workspace"/>.</summary>
    IRepoMapBuilder CreateRepoMap(IRepoWorkspace workspace);
}
