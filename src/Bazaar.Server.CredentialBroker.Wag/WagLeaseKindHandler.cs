using Bazaar.Degradation;
using Bazaar.Secrets;
using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>
/// The <c>WagAccessToken</c> lease kind (doc 97 items 3, 4 and 6). A lease names the authorization server (<see cref="BrokerLeaseRequest.Service"/>),
/// exactly one resource (the single entry of <see cref="BrokerLeaseRequest.Repositories"/>, an absolute URI) and optionally scopes (the keys of
/// <see cref="BrokerLeaseRequest.Permissions"/>; the values are ignored). The resource and scopes must be within the agent's WAG grant detail, and
/// with no scope named the grant's scopes are used (never wider). The assertion is minted, sent to the token endpoint and dropped inside
/// <see cref="MintAsync"/>: it is never returned, stored or logged. The access token is the lease's secret, held host-side only.
/// </summary>
/// <remarks>
/// The base grant row of a WAG grant must be an OAuth credential. The grant detail is read in <see cref="ValidateAgainstGrantAsync"/> (no blocking wait).
/// </remarks>
public sealed class WagLeaseKindHandler(
    IWagGrantStore grants,
    IWagIssuer issuer,
    IWagTokenClient tokens,
    TimeProvider? clock = null) : IBrokerLeaseKindHandler
{
    private const int _maxErrorText = 200;
    private static readonly DegradedPart _unavailable = new("credential-broker-wag", "token", ["the WAG signing service, audit log and authorization server"]);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The kind this handler serves.</summary>
    public static BrokerLeaseKind LeaseKind { get; } = new(WagConstants.LeaseKindId);

    /// <inheritdoc />
    public BrokerLeaseKind Kind => LeaseKind;

    /// <inheritdoc />
    public string ScopePrefix => WagConstants.LeaseScopePrefix;

    /// <inheritdoc />
    public BrokerKindRefusal? ValidateRequest(BrokerLeaseRequest request)
    {
        if (request.Repositories is not { Count: 1 })
        {
            return new(BrokerRefusal.Malformed, "name exactly one resource");
        }

        if (!Uri.TryCreate(request.Repositories[0], UriKind.Absolute, out var resource) || resource.Scheme is not ("https" or "http") || resource.Fragment.Length > 0 || request.Repositories[0].Any(char.IsWhiteSpace))
        {
            return new(BrokerRefusal.Malformed, "the resource must be one absolute http(s) URI with no fragment");
        }

        if (request.Permissions is { Count: > 0 } && request.Permissions.Keys.Any(s => !IsScopeToken(s)))
        {
            return new(BrokerRefusal.Malformed, "a scope must be a non-empty token with no whitespace");
        }

        return null;
    }

    /// <remarks>
    /// The grant detail is in the module's own store and can only be read asynchronously, so this synchronous form checks the base row's kind and
    /// then refuses <see cref="BrokerRefusal.Unavailable"/>: it never passes a request it could not check. The broker calls
    /// <see cref="ValidateAgainstGrantAsync"/>.
    /// </remarks>
    /// <inheritdoc />
    public BrokerKindRefusal? ValidateAgainstGrant(BrokerLeaseRequest request, AgentGrant grant) =>
        grant.CredentialKind != CredentialKind.OAuth
            ? new(BrokerRefusal.ExceedsGrant, "the grant is not an OAuth credential")
            : new(BrokerRefusal.Unavailable, "the WAG grant detail needs the asynchronous check");

    /// <inheritdoc />
    public async Task<BrokerKindRefusal?> ValidateAgainstGrantAsync(BrokerLeaseRequest request, AgentGrant grant, CancellationToken ct = default)
    {
        if (grant.CredentialKind != CredentialKind.OAuth)
        {
            return new(BrokerRefusal.ExceedsGrant, "the grant is not an OAuth credential");
        }

        WagGrantDetail? detail;
        try
        {
            detail = await grants.GetAsync(request.AgentId, request.Service, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new(BrokerRefusal.Unavailable, "the WAG grant detail could not be read");
        }

        return Check(request, detail);
    }

    /// <inheritdoc />
    public async Task<BrokerMintResult> MintAsync(BrokerMintContext context, CancellationToken ct = default)
    {
        var request = context.Request;

        // Read again: the grant may have changed since the check, and a refusal here must never mint.
        var detail = await grants.GetAsync(request.AgentId, request.Service, ct).ConfigureAwait(false);
        if (Check(request, detail) is { } refused)
        {
            throw new WagMintException(refused.Detail);
        }

        var resource = request.Repositories[0];
        IReadOnlyList<string> scopes = request.Permissions is { Count: > 0 } ? [.. request.Permissions.Keys] : detail!.Scopes;
        var assertion = await issuer.IssueAsync(
            new WagIssueRequest(request.AgentId, detail!.AsIssuer, resource, scopes, detail.IncludeNickname, detail.IncludeRoles), ct).ConfigureAwait(false);
        if (!assertion.Ok)
        {
            throw assertion.Refusal is WagRefusal.Disabled or WagRefusal.IssuerInvalid or WagRefusal.OptionsInvalid or WagRefusal.SigningUnavailable
                ? new PartUnavailableException(_unavailable)
                : new WagMintException("the assertion was refused (" + assertion.Refusal + ")");
        }

        var result = await tokens.RequestTokenAsync(new WagTokenRequest(detail.TokenEndpoint, assertion.Assertion!, resource), ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            throw result.Failure switch
            {
                WagTokenFailure.Transport => new PartUnavailableException(_unavailable),
                WagTokenFailure.OAuthError => new WagMintException("the authorization server refused: " + Clean(result.Error) + " " + Clean(result.ErrorDescription)),
                _ => new WagMintException("the token request failed (" + result.Failure + ")"),
            };
        }

        DateTimeOffset? cap = result.ExpiresInSeconds is { } seconds ? _clock.GetUtcNow().AddSeconds(seconds) : null;
        return new BrokerMintResult(resource, SecretValue.FromText(result.AccessToken!), cap);
    }

    private static BrokerKindRefusal? Check(BrokerLeaseRequest request, WagGrantDetail? detail)
    {
        if (detail is null)
        {
            return new(BrokerRefusal.ExceedsGrant, "the agent has no WAG grant detail for the service");
        }

        if (!detail.Resources.Contains(request.Repositories[0], StringComparer.Ordinal))
        {
            return new(BrokerRefusal.ExceedsGrant, "the resource is not in the agent's grant");
        }

        if (request.Permissions is { Count: > 0 } && request.Permissions.Keys.Any(s => !detail.Scopes.Contains(s, StringComparer.Ordinal)))
        {
            return new(BrokerRefusal.ExceedsGrant, "a scope is beyond the agent's grant");
        }

        return null;
    }

    private static bool IsScopeToken(string scope) => !string.IsNullOrEmpty(scope) && scope.All(c => c > ' ' && c <= '~' && c is not '"' and not '\\');

    // Error text from an AS is data, not a message for the owner as written: keep only printable characters and a short length.
    private static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var kept = new string([.. text.Where(c => !char.IsControl(c))]);
        return kept.Length > _maxErrorText ? kept[.._maxErrorText] : kept;
    }
}

/// <summary>A WAG mint failure with a short, secret-free message (an AS error code and a truncated description, never an assertion or token).</summary>
public sealed class WagMintException(string message) : InvalidOperationException(message)
{
}
