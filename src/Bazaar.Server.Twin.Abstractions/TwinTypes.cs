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

/// <summary>What changed in a Twin source (doc 25 Digital Twin row: PR merged, tag created, CI done, Kanban edit).</summary>
public enum TwinChangeKind
{
    /// <summary>A pull request was merged.</summary>
    PullRequestMerged,

    /// <summary>A tag or release was created.</summary>
    TagCreated,

    /// <summary>A CI run finished.</summary>
    CiCompleted,

    /// <summary>A Kanban card changed. Rebuilds for these are debounced (default 10 minutes), because boards change in bursts.</summary>
    KanbanEdited,

    /// <summary>A Vault file the Twin reads changed.</summary>
    VaultChanged,

    /// <summary>A rebuild was asked for by hand.</summary>
    Manual,
}

/// <summary>
/// A source of Twin facts: one deterministic extractor over one kind of input (repo files, forge events, CI runs, the Kanban graph).
/// A producer is optional; the Twin works with the producers that are installed and does not require any one of them.
/// </summary>
public interface ITwinFactProducer
{
    /// <summary>A stable name for logs and rebuild results, such as <c>repo-dependencies</c>.</summary>
    string Name { get; }

    /// <summary>The facts this source currently yields for the project. Throws when the source cannot be read; the builder records a gap.</summary>
    Task<IReadOnlyList<TwinFactEntry>> ProduceAsync(string projectId, CancellationToken ct);
}

/// <summary>Why a rebuild did or did not replace the project's facts.</summary>
public enum TwinRebuildOutcome
{
    /// <summary>No producer is installed. The store was not touched.</summary>
    NoProducers,

    /// <summary>Every producer answered. The project's facts were replaced; facts no producer yields are superseded.</summary>
    Replaced,

    /// <summary>At least one producer failed. The facts of the producers that answered were upserted and nothing was superseded, because a failed source's facts must not look gone.</summary>
    Partial,
}

/// <summary>The result of one rebuild.</summary>
/// <param name="Outcome">What the rebuild did.</param>
/// <param name="FactCount">Facts written.</param>
/// <param name="FailedProducers">Names of producers that threw.</param>
public sealed record TwinRebuildResult(TwinRebuildOutcome Outcome, int FactCount, IReadOnlyList<string> FailedProducers);

/// <summary>Rebuilds the fact index of a project from the installed producers (doc 25 <c>ITwinBuilder</c>).</summary>
public interface ITwinBuilder
{
    /// <summary>Rebuilds one project. Never throws for a failing producer; cancellation propagates.</summary>
    Task<TwinRebuildResult> RebuildAsync(string projectId, CancellationToken ct);
}

/// <summary>
/// The event side: a forge, Kanban or Vault adapter calls this when a source changed. The Twin marks the project's facts stale at once
/// and schedules a rebuild (debounced for <see cref="TwinChangeKind.KanbanEdited"/>). Adapters never call the builder directly.
/// </summary>
public interface ITwinChangeSignal
{
    /// <summary>Records that a source of <paramref name="projectId"/> changed.</summary>
    Task NotifyAsync(string projectId, TwinChangeKind kind, CancellationToken ct);
}
