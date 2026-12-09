namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>
/// The strings of <c>draft-carleton-workload-authz-grant-02</c> (doc 97 item 7), in one place so a later revision changes one file. The
/// draft is an individual Internet-Draft and may change or be withdrawn.
/// </summary>
public static class WagConstants
{
    /// <summary>The draft revision this module implements; recorded in every audit entry.</summary>
    public const string SpecRevision = "draft-carleton-workload-authz-grant-02";

    /// <summary>The JOSE <c>typ</c> header of an assertion.</summary>
    public const string AssertionType = "oauth-wag+jwt";

    /// <summary>The RFC 7523 grant type of the token request.</summary>
    public const string JwtBearerGrantType = "urn:ietf:params:oauth:grant-type:jwt-bearer";

    /// <summary>The token type URN of a workload authorization grant.</summary>
    public const string TokenType = "urn:ietf:params:oauth:token-type:wag";

    /// <summary>The value an AS lists in <c>authorization_grant_profiles_supported</c>.</summary>
    public const string GrantProfile = "urn:ietf:params:oauth:grant-profile:wag";

    /// <summary>The only JWS algorithm this module signs with (<c>EcdsaP256Sha256</c>, IEEE P1363 signature).</summary>
    public const string Algorithm = "ES256";

    /// <summary>The Identity signing purpose of the issuer key (doc 14, doc 97 item 2).</summary>
    public const string SigningPurpose = "wag";

    /// <summary>The configuration section holding <see cref="WagOptions"/>.</summary>
    public const string ConfigurationSection = "Bazaar:Wag";

    /// <summary>The prefix of the <c>sub</c> claim; the agent id follows.</summary>
    public const string SubjectPrefix = "agent/";

    /// <summary>The lease kind id of a WAG access token (written to the audit entry, so it never changes).</summary>
    public const string LeaseKindId = "WagAccessToken";

    /// <summary>The scope prefix of a WAG lease in the lease store.</summary>
    public const string LeaseScopePrefix = "wag-token:";
}
