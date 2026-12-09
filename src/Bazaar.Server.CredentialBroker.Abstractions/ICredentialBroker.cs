using Bazaar.Secrets;
using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker;

/// <summary>
/// What a lease gives the agent (doc 48 section 10, lease-kind registry): an id string, served by one <see cref="IBrokerLeaseKindHandler"/>.
/// The two built kinds are the named constants. A module adds a kind by registering a handler with its own id.
/// </summary>
/// <param name="Id">The kind id. It is the text written to the audit entry, so it never changes once shipped.</param>
public readonly record struct BrokerLeaseKind(string Id)
{
    /// <summary>A GitHub App installation token narrowed to exactly one repository. The value stays host-side and never enters a VM.</summary>
    public static BrokerLeaseKind GitHubRepositoryToken { get; } = new("GitHubRepositoryToken");

    /// <summary>A reference to a cookie the proxy injects. The cookie value never enters the lease, the VM or the agent.</summary>
    public static BrokerLeaseKind InjectedCookie { get; } = new("InjectedCookie");

    /// <summary>
    /// A reference to a header, Basic or cookie credential the proxy injects into plain HTTP requests (doc 14, PROPOSED). The shape, name and
    /// host set are in <see cref="InjectedHeaderLease"/>. The value never enters the lease, the VM or the agent.
    /// </summary>
    public static BrokerLeaseKind InjectedHeader { get; } = new("InjectedHeader");

    /// <summary>The id, which is what the audit entry records.</summary>
    public override string ToString() => Id ?? string.Empty;
}

/// <summary>Why the broker refused. Typed, so a caller can tell an over-wide request from an outage.</summary>
public enum BrokerRefusal
{
    /// <summary>The request is malformed (blank agent, service or purpose, a non-positive ttl, no permissions named).</summary>
    Malformed,

    /// <summary>More than one repository was asked for. A lease covers exactly one.</summary>
    MultipleRepositories,

    /// <summary>No repository, a wildcard, or a name that is not one bare repository name.</summary>
    RepositoryNotSingle,

    /// <summary>The ttl is above the effective ceiling (<see cref="BrokerLimits.MaxLease"/>). The broker refuses, it does not clamp.</summary>
    TtlAboveCeiling,

    /// <summary>The repository, or a permission or its level, is not in the agent's grant.</summary>
    ExceedsGrant,

    /// <summary>An owner-class credential (the owner merge credential). Never leased to an agent.</summary>
    OwnerClassCredential,

    /// <summary>The agent has no grant for the service.</summary>
    NoGrant,

    /// <summary>The agent has no account for the service. A person must create it.</summary>
    NoAccount,

    /// <summary>The kill switch froze the agent (or everything). The agent's leases were revoked.</summary>
    KillSwitch,

    /// <summary>The agent is quarantined or its session is hard-tainted.</summary>
    AgentRestricted,

    /// <summary>The lease or the secret behind it was revoked, or the lease is not active (unknown, expired, or another agent's).</summary>
    NotActive,

    /// <summary>The broker or a store it needs is unavailable (no database). Nothing is leased.</summary>
    Unavailable,

    /// <summary>The audit entry could not be written, so nothing was leased (audit first).</summary>
    AuditFailed,

    /// <summary>The token port could not mint the token.</summary>
    MintFailed,
}

/// <summary>
/// One lease request. <see cref="Repositories"/> and <see cref="Permissions"/> apply to <see cref="BrokerLeaseKind.GitHubRepositoryToken"/>.
/// </summary>
/// <param name="AgentId">The one agent the lease is for.</param>
/// <param name="Service">The service (the Passport entry), for example <c>github</c>.</param>
/// <param name="Purpose">The stated purpose, recorded in the audit entry.</param>
/// <param name="Ttl">The wanted lifetime, or null for the default. Above the ceiling the broker refuses.</param>
/// <param name="Kind">What is leased.</param>
/// <param name="Repositories">Bare repository names. Exactly one is allowed.</param>
/// <param name="Permissions">GitHub permission name to access level. Must be named, and never wider than the agent's grant.</param>
public sealed record BrokerLeaseRequest(
    string AgentId,
    string Service,
    string Purpose,
    TimeSpan? Ttl,
    BrokerLeaseKind Kind,
    IReadOnlyList<string> Repositories,
    IReadOnlyDictionary<string, string> Permissions);

/// <summary>An issued lease. It holds ids and timing only, never a secret value.</summary>
/// <param name="Id">The lease id (the Identity lease store's).</param>
/// <param name="AgentId">The one agent it belongs to.</param>
/// <param name="CredentialId">The credential it refers to.</param>
/// <param name="Kind">What was leased.</param>
/// <param name="Target">The one repository (GitHub), or the cookie reference the proxy resolves.</param>
/// <param name="IssuedAt">When it was issued.</param>
/// <param name="ExpiresAt">When it stops being valid.</param>
public sealed record BrokerLease(
    LeaseId Id,
    string AgentId,
    CredentialId CredentialId,
    BrokerLeaseKind Kind,
    string Target,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);

/// <summary>The answer to a lease request.</summary>
public abstract record LeaseOutcome;

/// <summary>
/// Granted. <see cref="Token"/> is the GitHub token for a host-side caller, and null for a cookie lease. The caller disposes it as soon as it
/// has been used. Its text form is redacted.
/// </summary>
/// <param name="Lease">The lease (ids and timing).</param>
/// <param name="Token">The host-side token, or null.</param>
public sealed record LeaseGranted(BrokerLease Lease, SecretValue? Token) : LeaseOutcome
{
    /// <summary>Shows the lease and never the token.</summary>
    public override string ToString() => $"LeaseGranted(Lease={Lease}, Token=[redacted])";
}

/// <summary>Refused, with a typed reason and a short secret-free detail.</summary>
/// <param name="Reason">The typed reason.</param>
/// <param name="Detail">A short human-readable detail.</param>
public sealed record LeaseRefused(BrokerRefusal Reason, string Detail) : LeaseOutcome;

/// <summary>The answer to a lease check.</summary>
/// <param name="Lease">The active lease, or null when it is not valid.</param>
/// <param name="Refusal">Why it is not valid, or null.</param>
public sealed record LeaseCheck(BrokerLease? Lease, BrokerRefusal? Refusal)
{
    /// <summary>True when the lease is active for this agent.</summary>
    public bool IsValid => Lease is not null;
}

/// <summary>
/// The credential broker (doc 15, doc 48 section 10). Every call re-checks the kill switch and revocation before it returns anything, so a
/// revoke takes effect at the next call. Leases are per agent: a lookup under another agent finds nothing.
/// </summary>
public interface ICredentialBroker
{
    /// <summary>Issues one lease, or refuses with a typed reason. Every issue and refusal is audited.</summary>
    Task<LeaseOutcome> LeaseAsync(BrokerLeaseRequest request, CancellationToken ct = default);

    /// <summary>Checks that the lease is active for exactly this agent. Re-checks the kill switch and revocation first.</summary>
    Task<LeaseCheck> CheckAsync(string agentId, LeaseId lease, CancellationToken ct = default);

    /// <summary>Revokes one lease.</summary>
    Task RevokeLeaseAsync(string agentId, LeaseId lease, string reason, CancellationToken ct = default);

    /// <summary>Revokes every lease of one agent (the kill-switch step).</summary>
    Task RevokeAgentAsync(string agentId, string reason, CancellationToken ct = default);

    /// <summary>Revokes every lease that refers to the credential, and refuses new ones for it until it is reinstated.</summary>
    Task RevokeSecretAsync(CredentialId credential, string reason, CancellationToken ct = default);

    /// <summary>Revokes every lease of every agent.</summary>
    Task RevokeAllAsync(string reason, CancellationToken ct = default);
}

/// <summary>The effective limits after the shipped floor has been applied.</summary>
/// <param name="DefaultLease">The lifetime used when the request names none.</param>
/// <param name="MaxLease">The ceiling. A larger ttl is refused.</param>
public sealed record BrokerLimits(TimeSpan DefaultLease, TimeSpan MaxLease);
