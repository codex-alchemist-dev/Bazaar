namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// The event kinds a module outside RyuseiFuda may publish (doc 38, closed predicate set). They are the wire names of the
/// predicates they match, so a trigger on <c>vault.changed</c> or <c>pr.merged</c> reads exactly these.
/// </summary>
public static class RyuseiExternalEventKinds
{
    /// <summary>A Vault document changed (doc 18). Carries the document path.</summary>
    public const string VaultChanged = "vault.changed";

    /// <summary>A pull request was merged (doc 21).</summary>
    public const string PrMerged = "pr.merged";

    /// <summary>A pull request was closed without a merge (doc 21).</summary>
    public const string PrClosed = "pr.closed";

    /// <summary>A review was requested on a pull request (doc 21).</summary>
    public const string PrReviewRequested = "pr.review_requested";

    /// <summary>True when <paramref name="kind"/> is one of the kinds above, compared exactly.</summary>
    public static bool IsKnown(string? kind) =>
        kind is VaultChanged or PrMerged or PrClosed or PrReviewRequested;
}

/// <summary>
/// One event from another module. <see cref="ProjectId"/> is required: RyuseiFuda scopes triggers to their project, so an
/// event no project owns matches nothing and the source must not publish it.
/// </summary>
/// <param name="Kind">One of <see cref="RyuseiExternalEventKinds"/>.</param>
/// <param name="ProjectId">The project the event belongs to.</param>
/// <param name="VaultPath">The Vault path of a changed document, for <c>vault.changed</c>; otherwise null.</param>
/// <param name="PayloadJson">A small JSON object the fire record keeps, or null. Never raw external text.</param>
public sealed record RyuseiExternalEvent(string Kind, Guid ProjectId, string? VaultPath = null, string? PayloadJson = null);

/// <summary>
/// The door through which the Vault and GitHub modules (and any later source) feed RyuseiFuda triggers (doc 38). RyuseiFuda
/// implements it; a source takes it as an optional dependency and publishes nothing when it is absent.
/// </summary>
public interface IRyuseiExternalEventSink
{
    /// <summary>Applies one event to every matching active trigger. Returns the number of triggers that wrote a fire row.</summary>
    /// <exception cref="ArgumentException">The kind is not one of <see cref="RyuseiExternalEventKinds"/>, the project is empty, or a <c>vault.changed</c> event has no path.</exception>
    Task<int> PublishAsync(RyuseiExternalEvent evt, CancellationToken ct);
}
