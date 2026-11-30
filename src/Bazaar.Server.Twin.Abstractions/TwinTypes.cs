using Bazaar.Server.Twin.Prose;

namespace Bazaar.Server.Twin;

/// <summary>Lifecycle of a stored Twin fact (doc 25 pane model: <c>active</c>, <c>stale</c>, <c>superseded</c>).</summary>
public enum TwinFactState
{
    /// <summary>The fact matches its sources as of the last rebuild.</summary>
    Active,

    /// <summary>A source changed after the fact was written. The pane labels it stale until the next rebuild.</summary>
    Stale,

    /// <summary>A later rebuild no longer produced the fact.</summary>
    Superseded,
}

/// <summary>
/// One row of the <c>twin_facts</c> index (doc 25 Digital Twin). The index is rebuildable and never authoritative. The identity
/// is <c>(ProjectId, Kind, Subject)</c>; a newer observation of the same identity replaces the older one.
/// </summary>
/// <param name="ProjectId">The project slug the fact is about.</param>
/// <param name="Kind">Fact kind such as <c>dependency</c> or <c>pr-state</c>.</param>
/// <param name="Subject">What the fact is about. Stable across rebuilds.</param>
/// <param name="Value">The fact's value. Untrusted text: only ever shown or quoted as data.</param>
/// <param name="Confidence">0 to 1.</param>
/// <param name="State">Active, stale or superseded.</param>
/// <param name="Trust">Doc 08 tier. Derived output takes the lowest trust of its inputs.</param>
/// <param name="OriginKind">Origin label from doc 15's provenance enum, as text.</param>
/// <param name="SourceRefs">The inputs the fact was read from. Never empty for an active fact.</param>
/// <param name="ObservedAt">When the source says it happened, or null.</param>
/// <param name="ExtractedAt">When the extractor produced the fact.</param>
public sealed record TwinFactEntry(
    string ProjectId,
    string Kind,
    string Subject,
    string Value,
    double Confidence,
    TwinFactState State,
    TwinTrust Trust,
    string OriginKind,
    IReadOnlyList<TwinSourceRef> SourceRefs,
    DateTimeOffset? ObservedAt,
    DateTimeOffset ExtractedAt)
{
    /// <summary>The identity key of the fact.</summary>
    public string Key => $"{ProjectId}\u001f{Kind}\u001f{Subject}";

    /// <summary>A stable id the pane and prose sentences can cite: <c>tf-</c> and 16 hex characters of the identity's SHA-256.</summary>
    public string FactId => TwinFactIds.For(ProjectId, Kind, Subject);
}

/// <summary>Computes the stable fact id.</summary>
public static class TwinFactIds
{
    /// <summary>The id of the fact with this identity.</summary>
    public static string For(string projectId, string kind, string subject)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{projectId}\u001f{kind}\u001f{subject}"));
        return "tf-" + Convert.ToHexStringLower(hash.AsSpan(0, 8));
    }
}

/// <summary>The Twin fact index (doc 25 <c>twin_facts</c>). A rebuildable index over sources, never authoritative.</summary>
public interface ITwinFactStore
{
    /// <summary>Inserts the facts, or replaces the stored fact with the same identity. Facts are normalised: a blank project, kind or subject throws.</summary>
    Task UpsertAsync(IReadOnlyList<TwinFactEntry> facts, CancellationToken ct);

    /// <summary>
    /// Applies a full rebuild of one project: the given facts are stored as active, and every other fact of the project that is not
    /// already superseded becomes superseded. Every fact must name <paramref name="projectId"/>.
    /// </summary>
    Task ReplaceProjectAsync(string projectId, IReadOnlyList<TwinFactEntry> facts, CancellationToken ct);

    /// <summary>Marks every active fact of the project stale (a source changed and the rebuild has not run yet).</summary>
    Task MarkProjectStaleAsync(string projectId, CancellationToken ct);

    /// <summary>The facts of one project, ordered by kind then subject (ordinal). Empty for an unknown project.</summary>
    Task<IReadOnlyList<TwinFactEntry>> ListAsync(string projectId, CancellationToken ct);

    /// <summary>The ids of every project that has at least one stored fact, ordinal order.</summary>
    Task<IReadOnlyList<string>> ListProjectsAsync(CancellationToken ct);
}

/// <summary>One generated prose sentence of a Twin page and the source it cites.</summary>
public sealed record TwinSentenceView(string Text, string? SourceRef);

/// <summary>One generated prose page of a project (a Vault file under <c>twin/&lt;project&gt;/</c>).</summary>
public sealed record TwinPageView(string Page, IReadOnlyList<TwinSentenceView> Sentences);

/// <summary>Reads the generated prose pages of a project. Pages are Vault Markdown (doc 18, doc 25); this is a read-only view.</summary>
public interface ITwinPageReader
{
    /// <summary>The pages of the project, ordered by page name (ordinal). Empty when there are none.</summary>
    Task<IReadOnlyList<TwinPageView>> ReadPagesAsync(string projectId, CancellationToken ct);
}

/// <summary>Gives a project its display title. The Twin pane shows the slug when the project module cannot answer.</summary>
public interface ITwinProjectTitles
{
    /// <summary>The project's title, or null when unknown.</summary>
    Task<string?> TitleAsync(string projectId, CancellationToken ct);
}

/// <summary>Who is looking at the Twin. Anyone but the owner sees only the projects they are a member of (fail closed).</summary>
/// <param name="Kind">The principal kind.</param>
/// <param name="Id">The principal id in its canonical text form; empty for <see cref="TwinViewerKind.None"/>.</param>
public sealed record TwinViewer(TwinViewerKind Kind, string Id)
{
    /// <summary>A viewer that sees nothing.</summary>
    public static TwinViewer None { get; } = new(TwinViewerKind.None, string.Empty);

    /// <summary>The owner.</summary>
    public static TwinViewer Owner { get; } = new(TwinViewerKind.Owner, string.Empty);
}

/// <summary>Kinds of Twin viewer.</summary>
public enum TwinViewerKind
{
    /// <summary>Unknown or unsupported principal: sees nothing.</summary>
    None,

    /// <summary>The owner: sees every project.</summary>
    Owner,

    /// <summary>An agent: sees the projects it is a member of.</summary>
    Agent,

    /// <summary>A human member who is not the owner: sees the projects they are a member of.</summary>
    Member,
}

/// <summary>Produces the <c>bazaar.twin</c> pane payload (doc 25 pane models) for a viewer.</summary>
public interface ITwinPane
{
    /// <summary>The pane. A viewer with no visible project gets an empty <c>projects</c> list, never an error.</summary>
    Task<Bazaar.Contracts.Panes.PaneDescriptor> BuildAsync(TwinViewer viewer, CancellationToken ct);
}

/// <summary>Fact kinds written by the Twin extractors in this slice of doc 25 WP3.</summary>
public static class TwinFactKinds
{
    /// <summary>A package version pinned in a repo's central package file. Subject is the package id, value the version as written.</summary>
    public const string Dependency = "dependency";

    /// <summary>The state of a pull request. Subject is the PR node id; value is <c>open</c>, <c>merged</c> or <c>closed</c>.</summary>
    public const string PullRequestState = "pr-state";

    /// <summary>The result of a CI run. Subject is the run id; value is <c>passed</c> or <c>failed</c>.</summary>
    public const string CiRun = "ci-run";
}

/// <summary>Source kinds a <see cref="TwinSourceRef"/> can name.</summary>
public static class TwinSourceKinds
{
    /// <summary>A text file at a commit in a repo, read through <c>IGitProvider</c>. Ref is the repo path.</summary>
    public const string RepoFile = "repo-file";

    /// <summary>A forge event (doc 21). Ref is the event id.</summary>
    public const string ForgeEvent = "forge-event";

    /// <summary>A completed CI run (doc 21). Ref is the run id.</summary>
    public const string CiRun = "ci-run";
}

/// <summary>
/// A pull request event as the Twin receives it. The forge adapter (doc 21) maps its own event type into this record, so the Twin
/// does not depend on the GitHub assembly. <paramref name="Action"/> is the forge action such as <c>opened</c> or <c>closed</c>.
/// </summary>
/// <param name="EventId">The forge's event id. Used as the source reference.</param>
/// <param name="PrNodeId">The PR's stable node id. Used as the fact subject.</param>
/// <param name="Action">The forge action name.</param>
/// <param name="Merged">True when a <c>closed</c> PR was merged rather than closed.</param>
/// <param name="At">When the event happened, UTC.</param>
/// <param name="HeadSha">The head commit at the event, when known.</param>
public sealed record PullRequestEventFact(string EventId, string PrNodeId, string Action, bool Merged, DateTimeOffset At, string? HeadSha = null);

/// <summary>A completed CI run as the Twin receives it. The forge adapter maps its own run type into this record.</summary>
/// <param name="RunId">The run id. Used as the fact subject and the source reference.</param>
/// <param name="CompletedAt">When the run finished, UTC.</param>
/// <param name="Passed">True when the run concluded successfully.</param>
public sealed record TwinCiRun(string RunId, DateTimeOffset CompletedAt, bool Passed);
