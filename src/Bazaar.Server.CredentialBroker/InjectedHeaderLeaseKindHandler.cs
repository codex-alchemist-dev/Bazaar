using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker;

/// <summary>
/// The <see cref="BrokerLeaseKind.InjectedHeader"/> kind (doc 14 "Injection beyond cookies", PROPOSED): a bearer, API-key, Basic or cookie
/// credential the proxy sets on plain HTTP requests to a named host set. The broker's cross-kind rules still apply first (kill switch,
/// hard taint and quarantine, ttl ceiling, owner-class refusal, audit before store). This handler adds the shape and host-set checks and
/// refuses a grant that is not a credential an agent may use. It mints no secret; the value stays with the host-side source.
/// </summary>
internal sealed class InjectedHeaderLeaseKindHandler : IBrokerLeaseKindHandler
{
    /// <inheritdoc />
    public BrokerLeaseKind Kind => BrokerLeaseKind.InjectedHeader;

    /// <inheritdoc />
    public string ScopePrefix => "header-ref:";

    /// <inheritdoc />
    public BrokerKindRefusal? ValidateRequest(BrokerLeaseRequest request)
    {
        if (request.Repositories is { Count: > 0 })
        {
            return new(BrokerRefusal.Malformed, "an injected-header lease names no repository");
        }

        return InjectedHeaderLease.TryFromPermissions(request.Permissions, out var problem) is null
            ? new(BrokerRefusal.Malformed, problem ?? "malformed injection lease")
            : null;
    }

    /// <inheritdoc />
    public BrokerKindRefusal? ValidateAgainstGrant(BrokerLeaseRequest request, AgentGrant grant)
    {
        var shape = InjectedHeaderLease.TryFromPermissions(request.Permissions, out _)?.Shape;
        var allowed = shape == InjectedHeaderLease.Cookie
            ? grant.CredentialKind == CredentialKind.Cookie
            : grant.CredentialKind is CredentialKind.ProviderKey or CredentialKind.AppKey or CredentialKind.OAuth;
        return allowed ? null : new(BrokerRefusal.ExceedsGrant, "the grant is not a credential that can be injected in this shape");
    }

    /// <inheritdoc />
    public Task<BrokerMintResult> MintAsync(BrokerMintContext context, CancellationToken ct = default)
    {
        var shape = InjectedHeaderLease.TryFromPermissions(context.Request.Permissions, out _)
            ?? throw new InvalidOperationException("the injection lease was not validated");
        return Task.FromResult(new BrokerMintResult(shape.Encode(context.Request.Service, context.LeaseId.Value.ToString("N")), null, null));
    }
}
