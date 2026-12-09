using Bazaar.Secrets;
using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker;

/// <summary>A kind-specific refusal: the typed reason and a short secret-free detail.</summary>
/// <param name="Reason">The typed reason.</param>
/// <param name="Detail">A short human-readable detail.</param>
public sealed record BrokerKindRefusal(BrokerRefusal Reason, string Detail);

/// <summary>What the broker hands a handler to mint with, after every cross-kind check has passed.</summary>
/// <param name="Request">The request.</param>
/// <param name="Grant">The agent's grant for the service.</param>
/// <param name="LeaseId">The id the lease will carry.</param>
/// <param name="Ttl">The accepted lifetime (at or below the ceiling).</param>
public sealed record BrokerMintContext(BrokerLeaseRequest Request, AgentGrant Grant, LeaseId LeaseId, TimeSpan Ttl);

/// <summary>What a handler minted. A handler that fails throws; the broker maps the exception to a typed refusal.</summary>
/// <param name="Target">What the lease points at (a repository, a cookie reference). Appended to the scope prefix in the lease store.</param>
/// <param name="Secret">A host-side secret value for the caller, or null. The broker disposes it on any later failure.</param>
/// <param name="ExpiresAtCap">The latest the lease may live (for example the upstream token's expiry), or null for no cap.</param>
public sealed record BrokerMintResult(string Target, SecretValue? Secret, DateTimeOffset? ExpiresAtCap)
{
    /// <summary>Shows the target and never the secret.</summary>
    public override string ToString() => $"BrokerMintResult(Target={Target}, Secret=[redacted], ExpiresAtCap={ExpiresAtCap})";
}

/// <summary>
/// Serves one lease kind (doc 48 section 10, lease-kind registry). The broker keeps every check that applies to all kinds (kill switch,
/// quarantine and taint, ttl ceiling, owner-class refusal, grant, account, revocation, audit first, lease store); the handler holds only
/// what is specific to its kind. Handlers are registered in the host's service collection; two handlers for one id fail at start-up.
/// </summary>
public interface IBrokerLeaseKindHandler
{
    /// <summary>The kind this handler serves.</summary>
    BrokerLeaseKind Kind { get; }

    /// <summary>The prefix its leases carry in the lease store scope. <c>CheckAsync</c> decodes the kind and target from it. Must be unique and not overlap another prefix.</summary>
    string ScopePrefix { get; }

    /// <summary>Kind-specific shape rules, run before the grant is read. Returns a refusal, or null when the request is well formed.</summary>
    BrokerKindRefusal? ValidateRequest(BrokerLeaseRequest request);

    /// <summary>Checks the request against the agent's grant. Returns a refusal, or null when the grant covers it.</summary>
    BrokerKindRefusal? ValidateAgainstGrant(BrokerLeaseRequest request, AgentGrant grant);

    /// <summary>
    /// Async form of <see cref="ValidateAgainstGrant"/>, for a kind whose grant detail lives in its own store. The broker calls this one. The default
    /// runs the synchronous check, so a handler with nothing to await need not override it; a handler that overrides it keeps the synchronous method
    /// as the same check for callers that cannot await.
    /// </summary>
    Task<BrokerKindRefusal?> ValidateAgainstGrantAsync(BrokerLeaseRequest request, AgentGrant grant, CancellationToken ct = default) =>
        Task.FromResult(ValidateAgainstGrant(request, grant));

    /// <summary>Mints the lease's target and optional secret. Throws on failure (a <c>PartUnavailableException</c> means unavailable, anything else a mint failure).</summary>
    Task<BrokerMintResult> MintAsync(BrokerMintContext context, CancellationToken ct = default);
}
