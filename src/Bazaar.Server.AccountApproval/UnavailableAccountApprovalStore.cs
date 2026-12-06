using Bazaar.Degradation;
using Bazaar.Server.AccountApproval.Abstractions;

namespace Bazaar.Server.AccountApproval;

/// <summary>Names the account-approval part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class AccountApprovalDegradation
{
    /// <summary>What the approval store needs: a database, through the account-approval Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the account-approval Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new("account-approval", part, [DurableStoreNeed]);
        (sp.GetService(typeof(IDegradedParts)) as IDegradedParts)?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="IAccountApprovalStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback in a default install).
/// No request or vote is remembered, so no approval can be granted: reads find nothing, and creating a request, recording a vote or
/// deciding throws <see cref="PartUnavailableException"/>. Nothing is ever approved.
/// </summary>
public sealed class UnavailableAccountApprovalStore(DegradedPart part) : IAccountApprovalStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<AccountApprovalRecord?> GetAsync(string requestId, CancellationToken ct = default) => Task.FromResult<AccountApprovalRecord?>(null);

    /// <inheritdoc />
    public Task<bool> TryCreateAsync(AccountApprovalRequest request, AccountApprovalDecision decision, CancellationToken ct = default) =>
        Task.FromException<bool>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<StoredVoteOutcome> TryAppendVoteAsync(PeerVote vote, AccountApprovalDecision decision, CancellationToken ct = default) =>
        Task.FromException<StoredVoteOutcome>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<bool> TryDecideAsync(string requestId, AccountApprovalDecision decision, CancellationToken ct = default) =>
        Task.FromException<bool>(new PartUnavailableException(Part));
}
