namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>One assertion to mint. The assertion names one agent, one AS audience and one resource (doc 97 item 1).</summary>
/// <param name="AgentId">The opaque agent id; <c>sub</c> becomes <c>agent/&lt;AgentId&gt;</c>.</param>
/// <param name="Audience">The AS issuer identifier (an https URL); the <c>aud</c> claim.</param>
/// <param name="Resource">The RFC 8707 resource the token is for. Audited and bound to the request; not a claim.</param>
/// <param name="Scopes">Requested scopes, already bounded by the owner-approved grant. Null or empty writes no <c>scope</c> claim.</param>
/// <param name="IncludeNickname">Asks for <c>nickname</c>; written only when the option also allows it.</param>
/// <param name="IncludeRoles">Asks for <c>roles</c>; written only when the option also allows it.</param>
public sealed record WagIssueRequest(
    string AgentId,
    string Audience,
    string? Resource = null,
    IReadOnlyList<string>? Scopes = null,
    bool IncludeNickname = false,
    bool IncludeRoles = false);

/// <summary>The outcome of minting. <see cref="Assertion"/> is set only when <see cref="Refusal"/> is null; never log it.</summary>
public sealed record WagIssueResult
{
    /// <summary>The compact JWS, or null when refused.</summary>
    public string? Assertion { get; init; }

    /// <summary>Why nothing was minted, or null.</summary>
    public WagRefusal? Refusal { get; init; }

    /// <summary>A fixed text for the owner; never carries key or assertion bytes.</summary>
    public string? Reason { get; init; }

    /// <summary>The <c>jti</c> of the assertion.</summary>
    public string? JwtId { get; init; }

    /// <summary>The signing key version (the <c>kid</c>).</summary>
    public int? KeyVersion { get; init; }

    /// <summary>Lowercase hex SHA-256 of the assertion; what the audit records.</summary>
    public string? Digest { get; init; }

    /// <summary>The <c>exp</c> of the assertion.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>True when an assertion was minted.</summary>
    public bool Ok => Assertion is not null;

    /// <summary>A refusal.</summary>
    public static WagIssueResult Refused(WagRefusal refusal, string reason) => new() { Refusal = refusal, Reason = reason };
}

/// <summary>Mints a WAG assertion for one agent. The only signer of the <c>wag</c> purpose.</summary>
public interface IWagIssuer
{
    /// <summary>Mints one assertion, or refuses with a typed reason. Fails closed; never uses another key.</summary>
    ValueTask<WagIssueResult> IssueAsync(WagIssueRequest request, CancellationToken ct);
}

/// <summary>Optional claims for one agent (doc 97 item 4). Both are display-only to the AS and are written only when enabled twice.</summary>
/// <param name="Nickname">A display name, or null.</param>
/// <param name="Roles">Role names, or null.</param>
public sealed record WagOptionalClaims(string? Nickname = null, IReadOnlyList<string>? Roles = null)
{
    /// <summary>No optional claims.</summary>
    public static WagOptionalClaims None { get; } = new();
}

/// <summary>Supplies optional claims. The default supplies none.</summary>
public interface IWagClaimSource
{
    /// <summary>The optional claims for an agent.</summary>
    ValueTask<WagOptionalClaims> GetClaimsAsync(string agentId, CancellationToken ct);
}

/// <summary>The default claim source: no optional claims.</summary>
public sealed class NoWagClaims : IWagClaimSource
{
    /// <inheritdoc />
    public ValueTask<WagOptionalClaims> GetClaimsAsync(string agentId, CancellationToken ct) => ValueTask.FromResult(WagOptionalClaims.None);
}

/// <summary>An RFC 7523 token request.</summary>
/// <param name="TokenEndpoint">The AS token endpoint (https).</param>
/// <param name="Assertion">The compact JWS.</param>
/// <param name="Resource">The RFC 8707 resource, or null.</param>
public sealed record WagTokenRequest(Uri TokenEndpoint, string Assertion, string? Resource = null);

/// <summary>Why a token request failed.</summary>
public enum WagTokenFailure
{
    /// <summary>The AS answered with an OAuth error (RFC 6749 section 5.2).</summary>
    OAuthError = 1,

    /// <summary>The answer was not usable: not JSON, or no <c>access_token</c>.</summary>
    MalformedResponse = 2,

    /// <summary>The request could not be sent or the answer not read.</summary>
    Transport = 3,

    /// <summary>The request itself was refused locally (not https, empty assertion).</summary>
    InvalidRequest = 4,
}

/// <summary>The outcome of a token request. <see cref="AccessToken"/> is a secret; never log it.</summary>
public sealed record WagTokenResult
{
    /// <summary>The access token, or null on failure.</summary>
    public string? AccessToken { get; init; }

    /// <summary>The lifetime in seconds the AS stated, or null when it did not.</summary>
    public int? ExpiresInSeconds { get; init; }

    /// <summary>The <c>token_type</c> the AS stated, or null.</summary>
    public string? TokenType { get; init; }

    /// <summary>The failure kind, or null on success.</summary>
    public WagTokenFailure? Failure { get; init; }

    /// <summary>The OAuth <c>error</c> code, when the AS sent one.</summary>
    public string? Error { get; init; }

    /// <summary>The OAuth <c>error_description</c>, cut to a bounded length. Scan before showing it.</summary>
    public string? ErrorDescription { get; init; }

    /// <summary>The OAuth <c>error_uri</c>, when the AS sent one.</summary>
    public string? ErrorUri { get; init; }

    /// <summary>The HTTP status, when an answer arrived.</summary>
    public int? HttpStatus { get; init; }

    /// <summary>True when an access token was received.</summary>
    public bool Ok => AccessToken is not null;
}

/// <summary>Does the RFC 7523 token request. The only network seam of the module.</summary>
public interface IWagTokenClient
{
    /// <summary>POSTs <c>grant_type</c>, <c>assertion</c> and <c>resource</c> and reads the answer. Never throws for an AS answer.</summary>
    ValueTask<WagTokenResult> RequestTokenAsync(WagTokenRequest request, CancellationToken ct);
}
