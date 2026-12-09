using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker;

/// <summary>The built <see cref="BrokerLeaseKind.InjectedCookie"/> kind: a reference the proxy resolves. No secret leaves the host.</summary>
internal sealed class CookieLeaseKindHandler : IBrokerLeaseKindHandler
{
    /// <inheritdoc />
    public BrokerLeaseKind Kind => BrokerLeaseKind.InjectedCookie;

    /// <inheritdoc />
    public string ScopePrefix => "cookie-ref:";

    /// <inheritdoc />
    public BrokerKindRefusal? ValidateRequest(BrokerLeaseRequest request) => null;

    /// <inheritdoc />
    public BrokerKindRefusal? ValidateAgainstGrant(BrokerLeaseRequest request, AgentGrant grant)
    {
        if (request.Repositories is { Count: > 0 })
        {
            return new(BrokerRefusal.Malformed, "a cookie lease names no repository");
        }

        return grant.CredentialKind == CredentialKind.Cookie ? null : new(BrokerRefusal.ExceedsGrant, "the grant is not a cookie credential");
    }

    /// <inheritdoc />
    public Task<BrokerMintResult> MintAsync(BrokerMintContext context, CancellationToken ct = default) =>
        Task.FromResult(new BrokerMintResult(context.Request.Service + "/" + context.LeaseId.Value.ToString("N"), null, null));
}
