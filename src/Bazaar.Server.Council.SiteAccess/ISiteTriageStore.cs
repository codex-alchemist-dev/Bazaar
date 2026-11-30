using System.Collections.Concurrent;
using Bazaar.Server.AccountApproval.Abstractions;

namespace Bazaar.Server.Council.SiteAccess;

/// <summary>Keeps the triage report of an open <c>site_allowlist</c> vote, keyed by vote id. The Council tables do not hold it.</summary>
public interface ISiteTriageStore
{
    /// <summary>Stores the triage for a vote. A second save for the same vote replaces the first.</summary>
    Task SaveAsync(Guid voteId, SiteTriage triage, CancellationToken ct);

    /// <summary>Finds the triage for a vote, or null when none was stored.</summary>
    Task<SiteTriage?> FindAsync(Guid voteId, CancellationToken ct);
}

/// <summary>
/// In-memory triage store, the default when no durable one is registered. A restart loses the triage of open votes, and a vote
/// without triage decides nothing, so the site stays Deny (fail closed).
/// </summary>
public sealed class InMemorySiteTriageStore : ISiteTriageStore
{
    private readonly ConcurrentDictionary<Guid, SiteTriage> _items = new();

    /// <inheritdoc />
    public Task SaveAsync(Guid voteId, SiteTriage triage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(triage);
        _items[voteId] = triage;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<SiteTriage?> FindAsync(Guid voteId, CancellationToken ct) =>
        Task.FromResult(_items.TryGetValue(voteId, out var triage) ? triage : null);
}
