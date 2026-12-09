using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// The writer side of agent grants (doc 48 section 10). A grant is the owner's decision, so every write carries the id of the
/// owner approval behind it (capability class <c>grant-scope</c>, doc 15) and records an audit entry in the same transaction. This
/// interface is for the owner-approved action path only: its only caller is the owner-approved grant route in Bazaar.Server.CredentialBroker.Grants, and agents never receive it.
/// </summary>
public interface IAgentGrantAdmin
{
    /// <summary>
    /// Registers the grant, replacing the agent's active one for the service (the old row is kept, retired). Refuses owner-class
    /// credential kinds, an empty approval id, and malformed repositories or permissions with <see cref="ArgumentException"/>. Returns the id of the new grant row.
    /// </summary>
    Task<Guid> GrantAsync(string agentId, string service, AgentGrant grant, Guid approvalId, CancellationToken ct = default);

    /// <summary>Retires the agent's active grant for the service. Returns false when there was none.</summary>
    Task<bool> RevokeGrantAsync(string agentId, string service, Guid approvalId, CancellationToken ct = default);
}
