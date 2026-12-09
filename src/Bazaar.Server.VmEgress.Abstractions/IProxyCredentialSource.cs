namespace Bazaar.Server.VmEgress;

/// <summary>How an injected credential is carried on a plain HTTP request (doc 14, injection beyond cookies).</summary>
public enum InjectionShape
{
    /// <summary><c>Authorization: Bearer &lt;value&gt;</c>.</summary>
    Bearer = 1,

    /// <summary>A named header (an API key) set to the value.</summary>
    ApiKeyHeader = 2,

    /// <summary><c>Authorization: Basic base64(value)</c>, where the value is <c>user:password</c>.</summary>
    Basic = 3,

    /// <summary>One named cookie in the <c>Cookie</c> header, for one browser session.</summary>
    Cookie = 4,
}

/// <summary>
/// One credential the proxy may inject for an agent. The value stays on the host: it is never written to the guest, to an audit row or
/// to a log, and <see cref="ToString"/> redacts it.
/// </summary>
/// <param name="LeaseId">The lease behind the credential. Safe to audit.</param>
/// <param name="Shape">How it is carried.</param>
/// <param name="Name">Header name (<see cref="InjectionShape.ApiKeyHeader"/>) or cookie name (<see cref="InjectionShape.Cookie"/>). Ignored for the other shapes.</param>
/// <param name="Hosts">The host set. The value is injected only when the request's host equals one of these (exact, lower case).</param>
/// <param name="Value">The secret value, host-side only.</param>
/// <param name="Placeholder">When set, the guest holds this text where the secret would go and the proxy replaces it in header values on a matching host. When null, the proxy strips the caller's value for the name and sets the leased one.</param>
public sealed record ResolvedInjection(string LeaseId, InjectionShape Shape, string Name, IReadOnlyList<string> Hosts, string Value, string? Placeholder = null)
{
    /// <summary>Shows the lease and never the value.</summary>
    public override string ToString() => $"ResolvedInjection(Lease={LeaseId}, Shape={Shape}, Name={Name}, Value=[redacted])";
}

/// <summary>
/// Where the proxy gets the credentials it may inject (doc 14). The credential broker side implements it over active leases. It must
/// return only credentials for active, non-revoked leases of this agent. When it throws, the request is refused.
/// </summary>
public interface IProxyCredentialSource
{
    /// <summary>The credentials that may be injected into plain HTTP requests of this agent.</summary>
    ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsAsync(string agentId, CancellationToken ct);
}

/// <summary>
/// A credential source that can answer for one destination host. The proxy prefers it: it reads only the secrets whose host set names
/// the request's host, and it can tell the egress decider which lease a request would use without reading any secret.
/// </summary>
public interface IHostScopedCredentialSource : IProxyCredentialSource
{
    /// <summary>The credentials of this agent whose host set names <paramref name="host"/>.</summary>
    ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsForHostAsync(string agentId, string host, CancellationToken ct);

    /// <summary>The id of the lease a request to <paramref name="host"/> would inject, or null when none applies. Reads no secret value.</summary>
    ValueTask<string?> FindLeaseIdAsync(string agentId, string host, CancellationToken ct);
}
