namespace Bazaar.Server.CredentialBroker.Wag.FakeAs;

/// <summary>
/// A WIdP the fake AS trusts: its issuer identifier and its public keys as a JWK Set, entered directly
/// (no discovery and no jwks_uri fetch).
/// </summary>
public sealed record FakeWagTrustedIssuer(string Issuer, string JwksJson);

/// <summary>An access token the fake AS issued. Clients see it as an opaque string; tests read the rest.</summary>
public sealed record FakeWagIssuedToken(
    string AccessToken,
    string Audience,
    string Issuer,
    string Subject,
    string? Scope,
    long ExpiresAtUnix);

/// <summary>Configuration and policy for one fake authorization server.</summary>
public sealed class FakeWagAsOptions
{
    /// <summary>This AS's own issuer identifier. An assertion must name it, or the token endpoint, as its single audience.</summary>
    public string Issuer { get; init; } = "https://as.fake.test";

    /// <summary>The WIdPs this AS trusts. Signatures are checked only under the keys of the matching issuer.</summary>
    public IReadOnlyList<FakeWagTrustedIssuer> TrustedIssuers { get; init; } = [];

    /// <summary>Scopes the policy allows. A request is granted the subset of its scopes that appear here.</summary>
    public IReadOnlySet<string> AllowedScopes { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Resources (RFC 8707) this AS serves. Empty means any absolute URI without a fragment.</summary>
    public IReadOnlyCollection<string> AcceptedResources { get; init; } = [];

    /// <summary>Largest allowed exp minus iat, in seconds. Assertions are meant to be short-lived.</summary>
    public int MaxAssertionLifetimeSeconds { get; init; } = 300;

    /// <summary>When true, a jti already used by the same issuer is refused.</summary>
    public bool RejectReplayedJti { get; init; } = true;

    /// <summary>Tolerance applied to iat and exp checks. Zero by default.</summary>
    public TimeSpan ClockSkew { get; init; } = TimeSpan.Zero;

    /// <summary>Upper bound on the access token lifetime. The token also never outlives its assertion by more than a few seconds.</summary>
    public TimeSpan TokenLifetime { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>When set, error responses carry error_uri as this base plus "#" and the error code.</summary>
    public string? ErrorUriBase { get; init; }

    /// <summary>Clock for iat, exp and token expiry. Tests may inject a fake clock.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
