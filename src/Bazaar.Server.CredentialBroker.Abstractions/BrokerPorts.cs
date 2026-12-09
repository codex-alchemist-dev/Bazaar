using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker;

/// <summary>What an agent may be leased for one service. Supplied by whoever owns the agent's permission set (doc 15, doc 14).</summary>
/// <param name="CredentialKind">The kind of the Passport credential behind the service. <see cref="CredentialKind.Owner"/> is never leased.</param>
/// <param name="InstallationId">The GitHub App installation that holds the repositories (GitHub leases).</param>
/// <param name="Repositories">The bare repository names the agent may be leased a token for.</param>
/// <param name="Permissions">The widest GitHub permissions (name to level: read, write, admin) the agent may hold.</param>
public sealed record AgentGrant(
    CredentialKind CredentialKind,
    long InstallationId,
    IReadOnlyCollection<string> Repositories,
    IReadOnlyDictionary<string, string> Permissions);

/// <summary>The agent's grant for a service. With none registered, every agent has no grant and every lease is refused.</summary>
public interface IAgentGrantSource
{
    /// <summary>Returns the grant, or null when the agent has none for the service.</summary>
    Task<AgentGrant?> GetGrantAsync(string agentId, string service, CancellationToken ct = default);
}

/// <summary>
/// Durable revocations the lease store cannot express (one lease, one secret). Read on every broker call. The store fails closed:
/// when it cannot answer, it throws, and the broker refuses.
/// </summary>
public interface IBrokerRevocationStore
{
    /// <summary>Records that the lease is revoked.</summary>
    Task RevokeLeaseAsync(LeaseId lease, CancellationToken ct = default);

    /// <summary>Records that the credential is revoked.</summary>
    Task RevokeSecretAsync(CredentialId credential, CancellationToken ct = default);

    /// <summary>True when the lease was revoked.</summary>
    Task<bool> IsLeaseRevokedAsync(LeaseId lease, CancellationToken ct = default);

    /// <summary>True when the credential was revoked.</summary>
    Task<bool> IsSecretRevokedAsync(CredentialId credential, CancellationToken ct = default);
}
