namespace Bazaar.Contracts.Graph;

/// <summary>
/// The kind of a graph node (doc 19, node kinds). <see cref="Unspecified"/> is the default for nodes that do not carry a kind yet,
/// so existing producers keep their wire shape. Clients draw by kind and never parse id prefixes.
/// </summary>
public enum GraphNodeKind
{
    Unspecified = 0,
    Objective = 1,
    Phase = 2,
    /// <summary>A Vault document (doc 19: Vault nodes).</summary>
    Vault = 3,
    /// <summary>A group chat, keyed by GC ID (doc 19: gc nodes; DM nodes are visible to members and the owner only).</summary>
    Gc = 4,
    /// <summary>A Kanban task, keyed by task ID (doc 19: task nodes).</summary>
    Task = 5,
    /// <summary>A pull request, keyed by owner/repo#n (doc 19: pr nodes).</summary>
    Pr = 6,
    /// <summary>A git commit, keyed by sha (doc 19: Git DAG index).</summary>
    Commit = 7,
    /// <summary>A git branch, keyed by ref (doc 19: Git DAG index).</summary>
    Branch = 8,
    /// <summary>A screenshot, keyed by asset ID (doc 19: screenshot nodes).</summary>
    Screenshot = 9,
}

/// <summary>
/// The kind of a directed graph edge (doc 19, edge kinds). <see cref="Unspecified"/> is the default for edges that do not carry a kind yet.
/// </summary>
public enum GraphEdgeKind
{
    Unspecified = 0,
    /// <summary>An objective depends on another objective (<c>depends_on</c> in the front matter).</summary>
    DependsOn = 1,
    /// <summary>An objective belongs to a phase (the <c>phase</c> front-matter key).</summary>
    PhaseMembership = 2,
    /// <summary>A resolved [[wiki-link]] between two Vault documents.</summary>
    WikiLink = 3,
    /// <summary>A GC message mentions a node (doc 19: <c>mentions</c>, from <c>gc_mention</c>).</summary>
    Mentions = 4,
    /// <summary>A pull request implements a task (doc 19: <c>implements</c>).</summary>
    Implements = 5,
    /// <summary>A GC is nested under another, including Thinking GCs (doc 19: <c>parent</c>).</summary>
    Parent = 6,
    /// <summary>A merge commit joins its parent commits (doc 19: <c>merges</c>, git).</summary>
    Merges = 7,
}
