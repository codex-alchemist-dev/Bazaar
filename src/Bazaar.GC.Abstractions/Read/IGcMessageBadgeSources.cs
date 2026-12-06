namespace Bazaar.Server.Gc.Read;

/// <summary>An author whose badge is wanted: the principal id and the kind recorded on the message's first event.</summary>
/// <param name="AuthorId">The principal who wrote the message.</param>
/// <param name="Kind">The event's <c>author_kind</c>: <c>owner</c>, <c>human</c>, <c>agent</c>, <c>system</c> or <c>external_bridge</c>.</param>
public readonly record struct GcBadgeAuthor(Guid AuthorId, string Kind);

/// <summary>The role and model badge text of one author (doc 02, GC message badge fields). Each is null when unknown.</summary>
/// <param name="Role"><c>owner</c>, <c>human</c> or an agent's free-text role.</param>
/// <param name="Model">The agent's short model label such as <c>Haiku 5.5</c>; null for non-agents.</param>
public sealed record GcAuthorBadge(string? Role, string? Model, string? Name = null);

/// <summary>
/// Where the Gc module learns an author's role and model badge. Implemented outside the module over the agent store, so the
/// Gc module never references a feature module. A missing implementation leaves both fields null.
/// </summary>
public interface IGcAuthorBadgeSource
{
    /// <summary>The badge of each distinct author, keyed by author id. An author with no known badge may be left out.</summary>
    ValueTask<IReadOnlyDictionary<Guid, GcAuthorBadge>> GetBadgesAsync(IReadOnlyCollection<GcBadgeAuthor> authors, CancellationToken ct);
}

/// <summary>What the turn that wrote a message cost (doc 23 cost chip), in <see cref="Unit"/>.</summary>
/// <param name="Amount">The cost; never a stand-in zero for unknown.</param>
/// <param name="Unit">Unit of <paramref name="Amount"/>, such as <c>usd</c>.</param>
public sealed record GcMessageCost(decimal Amount, string Unit);

/// <summary>
/// Where the Gc module learns what a message cost. Doc 23 joins <c>gw_usage</c> on <c>turn_id</c>, which the message row carries for a message written by an agent
/// turn (doc 01 "Turn link on a message", PROPOSED). A message with no turn, or whose turn has no fully priced usage, is left out.
/// </summary>
public interface IGcMessageCostSource
{
    /// <summary>The cost of each given message that has a known one, keyed by message id.</summary>
    ValueTask<IReadOnlyDictionary<Guid, GcMessageCost>> GetCostsAsync(Guid gcId, IReadOnlyCollection<Guid> messageIds, CancellationToken ct);
}
