using Bazaar.Degradation;
using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker;

/// <summary>The default grant source: nobody has a grant, so every lease is refused until the owner of the permission set registers one.</summary>
public sealed class DenyAllAgentGrantSource : IAgentGrantSource
{
    /// <inheritdoc />
    public Task<AgentGrant?> GetGrantAsync(string agentId, string service, CancellationToken ct = default) => Task.FromResult<AgentGrant?>(null);
}

/// <summary>
/// <see cref="IBrokerRevocationStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). Reads and writes throw
/// <see cref="PartUnavailableException"/>, so the broker cannot confirm a lease is not revoked and refuses.
/// </summary>
public sealed class UnavailableBrokerRevocationStore(DegradedPart part) : IBrokerRevocationStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task RevokeLeaseAsync(LeaseId lease, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task RevokeSecretAsync(CredentialId credential, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<bool> IsLeaseRevokedAsync(LeaseId lease, CancellationToken ct = default) => Task.FromException<bool>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<bool> IsSecretRevokedAsync(CredentialId credential, CancellationToken ct = default) => Task.FromException<bool>(new PartUnavailableException(Part));
}

/// <summary><see cref="IRotationStateStore"/> for a host with no database. Throws, so a scheduled rotation cannot run on a guess.</summary>
public sealed class UnavailableRotationStateStore(DegradedPart part) : IRotationStateStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<DateTimeOffset?> GetLastRotatedAsync(string secretClass, CancellationToken ct = default) =>
        Task.FromException<DateTimeOffset?>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task SetLastRotatedAsync(string secretClass, DateTimeOffset at, CancellationToken ct = default) =>
        Task.FromException(new PartUnavailableException(Part));
}

/// <summary>
/// <see cref="ICredentialBroker"/> for a host that lacks a store or a service the broker needs. Every lease is refused with
/// <see cref="BrokerRefusal.Unavailable"/>, every check finds no active lease, and a revoke throws so the gap is visible.
/// </summary>
public sealed class UnavailableCredentialBroker(DegradedPart part) : ICredentialBroker
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<LeaseOutcome> LeaseAsync(BrokerLeaseRequest request, CancellationToken ct = default) =>
        Task.FromResult<LeaseOutcome>(new LeaseRefused(BrokerRefusal.Unavailable, Part.Name + " is " + Part.Reason));

    /// <inheritdoc />
    public Task<LeaseCheck> CheckAsync(string agentId, LeaseId lease, CancellationToken ct = default) =>
        Task.FromResult(new LeaseCheck(null, BrokerRefusal.Unavailable));

    /// <inheritdoc />
    public Task RevokeLeaseAsync(string agentId, LeaseId lease, string reason, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task RevokeAgentAsync(string agentId, string reason, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task RevokeSecretAsync(CredentialId credential, string reason, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task RevokeAllAsync(string reason, CancellationToken ct = default) => Task.FromException(new PartUnavailableException(Part));
}
