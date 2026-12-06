using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Leases;

/// <summary>Names the identity lease part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class IdentityLeaseDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = "identity";

    /// <summary>What the durable store needs: a database, through the Identity Postgres provider.</summary>
    public const string DurableStoreNeed = "a database (NpgsqlDataSource) and the Identity Postgres provider";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new(Module, part, [DurableStoreNeed]);
        sp.GetService<IDegradedParts>()?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="ICredentialLeaseStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback; doc 14 section "Replay,
/// restart, quarantine": leases persist across restarts). No lease can exist, so an issue throws <see cref="PartUnavailableException"/>
/// (the identity service hands out nothing), reads find no lease, an approval counts as already used (never reusable), and a
/// revoke has nothing to revoke.
/// </summary>
public sealed class UnavailableCredentialLeaseStore(DegradedPart part) : ICredentialLeaseStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<CredentialLease?> IssueAsync(LeaseId id, string agentId, CredentialId credentialId, string scope, DateTimeOffset expiresAt, Guid? approvalId, CancellationToken ct = default) =>
        Task.FromException<CredentialLease?>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<CredentialLease?> GetAsync(LeaseId id, string agentId, CancellationToken ct = default) => Task.FromResult<CredentialLease?>(null);

    /// <inheritdoc />
    public Task<IReadOnlyList<CredentialLease>> ListActiveAsync(string agentId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CredentialLease>>([]);

    /// <inheritdoc />
    public Task<bool> IsApprovalUsedAsync(Guid approvalId, CancellationToken ct = default) => Task.FromResult(true);

    /// <inheritdoc />
    public Task RevokeAsync(RevocationScope scope, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task RevokeAgentAsync(string agentId, CancellationToken ct = default) => Task.CompletedTask;
}
