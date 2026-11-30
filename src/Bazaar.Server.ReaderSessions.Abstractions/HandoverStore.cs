using System.Collections.Immutable;
using Bazaar.Server.Security.Readers;

namespace Bazaar.Server.ReaderSessions;

/// <summary>
/// One stored hand-over (the <c>handover</c> row of doc 15). <see cref="PayloadJson"/> holds only validated fields for an accepted
/// row and is empty (<c>{}</c>) for a quarantined one; the rejected text is never kept here.
/// </summary>
public sealed record HandoverRecord(
    Guid HandoverId,
    Guid ReaderSessionId,
    string ReaderAgentId,
    string SchemaId,
    HandoverStatus Status,
    string PayloadJson,
    ImmutableArray<Guid> SourceRefs,
    QuarantineRecord? Quarantine,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeliveredAt = null);

/// <summary>Durable hand-over rows. Written by intake only; read by delivery.</summary>
public interface IHandoverStore
{
    /// <summary>Stores a new row. The id must not exist yet.</summary>
    Task SaveAsync(HandoverRecord record, CancellationToken ct);

    /// <summary>Reads a row, or null.</summary>
    Task<HandoverRecord?> GetAsync(Guid handoverId, CancellationToken ct);

    /// <summary>Accepted rows of an agent that were not delivered yet, oldest first.</summary>
    Task<IReadOnlyList<HandoverRecord>> ListUndeliveredAsync(string agentId, int limit, CancellationToken ct);

    /// <summary>Records the first delivery time of an accepted row. A later call keeps the first time.</summary>
    Task MarkDeliveredAsync(Guid handoverId, DateTimeOffset at, CancellationToken ct);

    /// <summary>Lifts the hold on a quarantined row. Owner only; the row still never delivers. Returns false when it is not quarantined.</summary>
    Task<bool> ReleaseAsync(Guid handoverId, OwnerPrincipal owner, CancellationToken ct);
}
